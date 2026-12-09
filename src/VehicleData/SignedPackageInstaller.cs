using System.Text.Json;

namespace VehicleData;

/// <summary>
/// Installs a signed package folder: verify (no writes) -> install the verified payload bytes through
/// <see cref="DefinitionDataUpdater"/> -> raise the anti-rollback counter -> append an audit line.
/// Folder files: vehicle-definitions.json, manifest.json, manifest.sig, keyset.json, keyset.sig.
/// The active data file is untouched on any failure. The audit log is best effort: a failure to write it never
/// changes the result.
/// </summary>
public static class SignedPackageInstaller
{
    public static DefinitionUpdateResult Install(
        string packageDirectory,
        string targetPath,
        string statePath,
        string auditPath,
        DefinitionPackageVerifier verifier,
        DateTimeOffset? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(statePath);
        ArgumentNullException.ThrowIfNull(verifier);

        var store = new PackageTrustStateStore(statePath);
        VerifiedPackage? verified = null;
        DefinitionUpdateResult result;

        try
        {
            PackageTrustState state;
            try
            {
                state = store.Load();
            }
            catch (InvalidDataException ex)
            {
                result = Rejected("PACKAGE_STATE_UNREADABLE", ex.Message);
                Audit(auditPath, result, null);
                return result;
            }

            var content = ReadPackage(packageDirectory, out var readFailure);
            if (content is null)
            {
                result = readFailure!;
                Audit(auditPath, result, null);
                return result;
            }

            var check = verifier.Verify(content, state, now ?? DateTimeOffset.UtcNow);
            if (!check.Ok)
            {
                result = Rejected(check.Code, check.Message);
                Audit(auditPath, result, null);
                return result;
            }

            verified = check.Package!;
            result = DefinitionDataUpdater.InstallBytes(
                verified.Payload, targetPath, allowDowngrade: false, allowSampleData: verifier.AllowSampleData);

            if (result.Outcome == DefinitionUpdateOutcome.Installed)
            {
                try
                {
                    store.Raise(new PackageTrustState(verified.PackageVersion, verified.KeysetVersion));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    result = result with
                    {
                        Code = "UPDATE_INSTALLED_STATE_NOT_SAVED",
                        Message = "Definition file installed, but the anti-rollback counter could not be saved: " + ex.Message,
                    };
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result = Rejected("UPDATE_IO_ERROR", "Could not read the package: " + ex.Message);
        }

        Audit(auditPath, result, verified);
        return result;
    }

    private static SignedPackageContent? ReadPackage(string dir, out DefinitionUpdateResult? failure)
    {
        failure = null;
        var manifest = ReadFile(dir, "manifest.json", DefinitionPackageVerifier.MaxMetaBytes, out failure);
        var manifestSig = ReadFile(dir, "manifest.sig", DefinitionPackageVerifier.MaxMetaBytes, out var f2);
        var keyset = ReadFile(dir, "keyset.json", DefinitionPackageVerifier.MaxMetaBytes, out var f3);
        var keysetSig = ReadFile(dir, "keyset.sig", DefinitionPackageVerifier.MaxMetaBytes, out var f4);
        var payload = ReadFile(dir, DefinitionPackageVerifier.ExpectedPayloadFile,
            (int)Math.Min(int.MaxValue, VehicleDefinitionLoader.MaxFileBytes), out var f5);

        failure ??= f2 ?? f3 ?? f4 ?? f5;
        if (failure is not null || manifest is null || manifestSig is null || keyset is null || keysetSig is null
            || payload is null)
            return null;

        return new SignedPackageContent(
            manifest, System.Text.Encoding.UTF8.GetString(manifestSig),
            payload, keyset, System.Text.Encoding.UTF8.GetString(keysetSig));
    }

    private static byte[]? ReadFile(string dir, string name, int maxBytes, out DefinitionUpdateResult? failure)
    {
        failure = null;
        var info = new FileInfo(Path.Combine(dir, name));
        if (!info.Exists)
        {
            failure = Rejected("PACKAGE_FILE_MISSING", "Package file is missing: " + name);
            return null;
        }

        if (info.Length > maxBytes)
        {
            failure = Rejected("PACKAGE_SIZE_INVALID", "Package file is too large: " + name);
            return null;
        }

        return File.ReadAllBytes(info.FullName);
    }

    private static DefinitionUpdateResult Rejected(string code, string message) =>
        new(DefinitionUpdateOutcome.Rejected, code, message, null, null, null);

    private static void Audit(string auditPath, DefinitionUpdateResult result, VerifiedPackage? package)
    {
        if (string.IsNullOrWhiteSpace(auditPath))
            return;

        try
        {
            var line = JsonSerializer.Serialize(new
            {
                time = DateTimeOffset.UtcNow.ToString("O"),
                outcome = result.Outcome.ToString(),
                code = result.Code,
                package_version = package?.PackageVersion,
                key_id = package?.KeyId,
                payload_sha256 = package?.PayloadSha256,
            });
            var dir = Path.GetDirectoryName(Path.GetFullPath(auditPath));
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.AppendAllText(auditPath, line + Environment.NewLine);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
