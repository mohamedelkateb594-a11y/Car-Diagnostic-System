namespace VehicleData;

public enum DefinitionUpdateOutcome
{
    Installed,
    AlreadyCurrent,
    Rejected,
}

/// <summary>
/// Result of an update or rollback. <see cref="Code"/> is stable: UPDATE_INSTALLED, UPDATE_ALREADY_CURRENT,
/// UPDATE_ROLLED_BACK, UPDATE_NOT_NEWER, UPDATE_SAMPLE_DATA, UPDATE_NO_BACKUP, UPDATE_IO_ERROR, or any
/// <see cref="VehicleDefinitionFormatException.Code"/> (DEFS_*) when the candidate file is invalid.
/// </summary>
public sealed record DefinitionUpdateResult(
    DefinitionUpdateOutcome Outcome,
    string Code,
    string Message,
    int? PreviousDataVersion,
    int? NewDataVersion,
    string? BackupPath);

/// <summary>
/// Installs a new definition file without rebuilding the application. The candidate is fully validated by
/// <see cref="VehicleDefinitionLoader"/> BEFORE anything is written, the exact validated bytes are written to a
/// temporary file next to the target, re-validated, and then swapped in (the previous file is kept as
/// "&lt;target&gt;.bak"). A failure at any step leaves the current target untouched.
///
/// <see cref="Install"/> on its own does NOT prove who produced the file. Authenticity comes from
/// <see cref="SignedPackageInstaller"/> (Ed25519, see docs/vehicle-data/PACKAGE_SIGNING_DESIGN.md), which calls
/// <see cref="InstallBytes"/> only after the signature, hash and version checks passed.
/// </summary>
public static class DefinitionDataUpdater
{
    public const string BackupSuffix = ".bak";

    /// <param name="candidatePath">The new definition file (e.g. a downloaded or copied file).</param>
    /// <param name="targetPath">The file the application loads (see <see cref="DefinitionDataLocator"/>).</param>
    /// <param name="allowDowngrade">Permit an equal or lower meta.data_version (default: refuse).</param>
    /// <param name="allowSampleData">Permit a file with sample_unverified sources to replace reviewed data.</param>
    public static DefinitionUpdateResult Install(
        string candidatePath, string targetPath, bool allowDowngrade = false, bool allowSampleData = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(candidatePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        byte[] bytes;
        try
        {
            var info = new FileInfo(candidatePath);
            if (!info.Exists)
                return Rejected("DEFS_NOT_FOUND", "Update file was not found.", null, null);
            if (info.Length > VehicleDefinitionLoader.MaxFileBytes)
                return Rejected("DEFS_TOO_LARGE", "Update file is too large.", null, null);

            // Read once; validate and write these same bytes so the file cannot change in between.
            bytes = File.ReadAllBytes(candidatePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Rejected("UPDATE_IO_ERROR", "Could not read the update file: " + ex.Message, null, null);
        }

        return InstallBytes(bytes, targetPath, allowDowngrade, allowSampleData);
    }

    /// <summary>Same as <see cref="Install"/> for bytes already in memory (e.g. a signature-verified payload).</summary>
    public static DefinitionUpdateResult InstallBytes(
        byte[] bytes, string targetPath, bool allowDowngrade = false, bool allowSampleData = false)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        try
        {
            var candidate = VehicleDefinitionLoader.Parse(bytes);

            VehicleDefinitionSet? current = null;
            if (File.Exists(targetPath))
            {
                try
                {
                    current = VehicleDefinitionLoader.LoadFile(targetPath);
                }
                catch (VehicleDefinitionFormatException)
                {
                    current = null; // unusable current file: a valid update is allowed to replace it
                }
            }

            if (current is not null)
            {
                if (string.Equals(current.ContentSha256, candidate.ContentSha256, StringComparison.Ordinal))
                    return new DefinitionUpdateResult(DefinitionUpdateOutcome.AlreadyCurrent, "UPDATE_ALREADY_CURRENT",
                        "The installed definition file is already identical.", current.DataVersion, candidate.DataVersion, null);

                if (!allowDowngrade && candidate.DataVersion <= current.DataVersion)
                    return Rejected("UPDATE_NOT_NEWER",
                        $"Update data version {candidate.DataVersion} is not newer than installed version {current.DataVersion}.",
                        current.DataVersion, candidate.DataVersion);
            }

            if (candidate.ContainsSampleData && !allowSampleData && (current is null || !current.ContainsSampleData))
                return Rejected("UPDATE_SAMPLE_DATA",
                    "Update contains sample_unverified data and cannot replace reviewed data.",
                    current?.DataVersion, candidate.DataVersion);

            var fullTarget = Path.GetFullPath(targetPath);
            var dir = Path.GetDirectoryName(fullTarget) ?? Directory.GetCurrentDirectory();
            Directory.CreateDirectory(dir);
            var temp = Path.Combine(dir, Path.GetFileName(fullTarget) + "." + Guid.NewGuid().ToString("N") + ".tmp");

            string? backup = null;
            try
            {
                File.WriteAllBytes(temp, bytes);
                var written = VehicleDefinitionLoader.LoadFile(temp);
                if (!string.Equals(written.ContentSha256, candidate.ContentSha256, StringComparison.Ordinal))
                    throw new IOException("Written file does not match the validated update.");

                if (File.Exists(fullTarget))
                {
                    backup = fullTarget + BackupSuffix;
                    File.Replace(temp, fullTarget, backup);
                }
                else
                {
                    File.Move(temp, fullTarget);
                }
            }
            catch
            {
                TryDelete(temp);
                throw;
            }

            return new DefinitionUpdateResult(DefinitionUpdateOutcome.Installed, "UPDATE_INSTALLED",
                "Definition file installed.", current?.DataVersion, candidate.DataVersion, backup);
        }
        catch (VehicleDefinitionFormatException ex)
        {
            return Rejected(ex.Code, ex.Message, null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Rejected("UPDATE_IO_ERROR", "Could not install the update: " + ex.Message, null, null);
        }
    }

    /// <summary>Restores "&lt;target&gt;.bak" (validated first) as the active file.</summary>
    public static DefinitionUpdateResult Rollback(string targetPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);

        try
        {
            var fullTarget = Path.GetFullPath(targetPath);
            var backup = fullTarget + BackupSuffix;
            if (!File.Exists(backup))
                return Rejected("UPDATE_NO_BACKUP", "No backup file exists to roll back to.", null, null);

            var bytes = File.ReadAllBytes(backup);
            var restored = VehicleDefinitionLoader.Parse(bytes);

            var dir = Path.GetDirectoryName(fullTarget) ?? Directory.GetCurrentDirectory();
            var temp = Path.Combine(dir, Path.GetFileName(fullTarget) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                File.WriteAllBytes(temp, bytes);
                if (File.Exists(fullTarget))
                    File.Replace(temp, fullTarget, null);
                else
                    File.Move(temp, fullTarget);
            }
            catch
            {
                TryDelete(temp);
                throw;
            }

            return new DefinitionUpdateResult(DefinitionUpdateOutcome.Installed, "UPDATE_ROLLED_BACK",
                "Previous definition file restored.", null, restored.DataVersion, backup);
        }
        catch (VehicleDefinitionFormatException ex)
        {
            return Rejected(ex.Code, "Backup file is not usable: " + ex.Message, null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Rejected("UPDATE_IO_ERROR", "Could not roll back: " + ex.Message, null, null);
        }
    }

    private static DefinitionUpdateResult Rejected(string code, string message, int? previous, int? candidate) =>
        new(DefinitionUpdateOutcome.Rejected, code, message, previous, candidate, null);

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
            // Best effort cleanup of our own temporary file.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
