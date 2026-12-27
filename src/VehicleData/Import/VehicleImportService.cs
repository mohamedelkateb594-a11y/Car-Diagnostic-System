using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Contracts;

namespace VehicleData.Import;

/// <summary>
/// Preview and installation of imported vehicle data through the existing pipeline: user files are merged into the
/// active definition file and installed with <see cref="DefinitionDataUpdater"/>; .carpkg files go through
/// <see cref="VehicleDataService.ApplyPackage"/>. User data is always stored as sample_unverified.
/// </summary>
public sealed class VehicleImportService
{
    public const string BackupSuffix = ".before-import";

    private readonly VehicleDataService _data;
    private readonly Func<DefinitionPackageVerifier?> _verifier;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _lock = new();
    private (byte[] Before, string AfterSha)? _undo;

    /// <param name="verifier">Null result = no trusted root keys: signed packages are refused.</param>
    public VehicleImportService(
        VehicleDataService data, Func<DefinitionPackageVerifier?> verifier, Func<DateTimeOffset>? clock = null)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public bool CanUndo
    {
        get { lock (_lock) return _undo is not null; }
    }

    public ImportPlan Plan(ImportDocument document, ImportPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(document);
        try
        {
            var active = ReadActive();
            return document.Format == ImportFormat.SignedPackage
                ? PlanPackage(document, policy, active)
                : PlanUserFile(document, policy, active);
        }
        catch (VehicleDefinitionFormatException ex)
        {
            throw new ImportException(ex.Code, ex.Message, ex);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or FormatException
            or KeyNotFoundException or JsonException or InvalidDataException)
        {
            throw new ImportException("IMPORT_MALFORMED", ex.Message, ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ImportException("IMPORT_IO_ERROR", ex.Message, ex);
        }
    }

    private byte[] ReadActive()
    {
        var path = _data.DefinitionFilePath;
        if (!File.Exists(path)) throw new ImportException("IMPORT_NO_ACTIVE_DATA", "No vehicle data is installed.");
        var bytes = File.ReadAllBytes(path);
        VehicleDefinitionLoader.Parse(bytes);
        return bytes;
    }

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static byte[] Serialize(JsonNode node) => Encoding.UTF8.GetBytes(node.ToJsonString());

    private ImportPlan PlanUserFile(ImportDocument document, ImportPolicy policy, byte[] active)
    {
        var incoming = (JsonObject)document.Payload!.DeepClone();
        foreach (var dtc in ImportMerger.Items(incoming, "dtcs"))
            if (ImportMerger.Text(dtc, "code") is { } code) dtc["code"] = code.Trim().ToUpperInvariant();

        // Same rules as the application loader: the whole file is valid or nothing is imported.
        VehicleDefinitionLoader.Parse(Serialize(incoming));

        var ignored = new[] { "generic_ecus", "pids", "dids", "services" }.Sum(n => ImportMerger.Items(incoming, n).Count())
            + ImportMerger.Items(incoming, "manufacturers").SelectMany(m => ImportMerger.Items(m, "models"))
                .SelectMany(m => ImportMerger.Items(m, "variants")).Sum(v => ImportMerger.Items(v, "ecus").Count());

        var date = _clock().UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var target = UserFileReader.ParseObject(active);
        var rows = ImportMerger.Merge(target, incoming, policy, source =>
        {
            var copy = (JsonObject)source.DeepClone();
            var key = $"{ImportMerger.UserPrefix}{document.Sha256[..8]}:{ImportMerger.Text(source, "key")}";
            copy["key"] = key;
            copy["verification"] = "sample_unverified";
            copy["notes"] = $"User import on {date} from '{document.FileName}' (SHA-256 {document.Sha256}). "
                + $"Declared verification: {ImportMerger.Text(source, "verification")}. Not reviewed. "
                + ImportMerger.Text(source, "notes");
            return (key, copy);
        });

        var result = Serialize(target);
        VehicleDefinitionLoader.Parse(result);
        return new ImportPlan(document, policy, rows, ignored, result, Sha(active));
    }

    private ImportPlan PlanPackage(ImportDocument document, ImportPolicy policy, byte[] active)
    {
        var verifier = _verifier()
            ?? throw new ImportException("TRUST_NO_KEYS", "No trusted root keys are provisioned: signed packages are refused.");
        var files = document.PackageFiles!;
        var statePath = Path.Combine(Path.GetDirectoryName(_data.DefinitionFilePath)!, "package-state.json");
        var content = new SignedPackageContent(
            files["manifest.json"], Encoding.UTF8.GetString(files["manifest.sig"]), files["vehicle-definitions.json"],
            files["keyset.json"], Encoding.UTF8.GetString(files["keyset.sig"]));
        var check = verifier.Verify(content, new PackageTrustStateStore(statePath).Load(), _clock());
        if (!check.Ok) throw new ImportException(check.Code, check.Message);

        var payload = check.Package!.Payload;
        var candidate = VehicleDefinitionLoader.Parse(payload);
        var current = VehicleDefinitionLoader.Parse(active);
        if (candidate.DataVersion <= current.DataVersion)
            throw new ImportException("UPDATE_NOT_NEWER",
                $"Package data version {candidate.DataVersion} is not newer than installed version {current.DataVersion}.");

        var final = UserFileReader.ParseObject(payload);
        var userRows = KeepUserRecords(final, UserFileReader.ParseObject(active));
        var result = Serialize(final);
        VehicleDefinitionLoader.Parse(result);

        var before = Vehicles(current);
        var after = Vehicles(VehicleDefinitionLoader.Parse(result));
        var rows = after.Except(before).Select(n => new ImportRow("vehicle", n, ImportAction.Add, string.Empty))
            .Concat(before.Except(after).Select(n => new ImportRow("vehicle", n, ImportAction.Remove, string.Empty)))
            .Concat(after.Intersect(before).Select(n => new ImportRow("vehicle", n, ImportAction.Duplicate, string.Empty)))
            .Concat(userRows.Where(r => r.Action == ImportAction.KeptExisting))
            .ToList();
        return new ImportPlan(document, policy, rows, 0, result, Sha(active));
    }

    private static HashSet<string> Vehicles(VehicleDefinitionSet set) =>
        set.Variants.Select(v => $"{v.Make} {v.Model} {v.YearFrom}-{v.YearTo} {v.Engine} {v.Market}".Trim()).ToHashSet();

    /// <summary>Carries user-imported records over into a new official payload; official records win.</summary>
    private static List<ImportRow> KeepUserRecords(JsonObject official, JsonObject active)
    {
        static bool User(JsonObject r) => ImportMerger.Text(r, "source")?.StartsWith(ImportMerger.UserPrefix, StringComparison.Ordinal) == true;
        var user = (JsonObject)active.DeepClone();
        foreach (var model in ImportMerger.Items(user, "manufacturers").SelectMany(m => ImportMerger.Items(m, "models")))
            model["variants"] = new JsonArray(ImportMerger.Items(model, "variants").Where(User).Select(v => v.DeepClone()).ToArray());
        user["dtcs"] = new JsonArray(ImportMerger.Items(user, "dtcs").Where(User).Select(d => d.DeepClone()).ToArray());

        // Manufacturers and models keep their own source; its record must travel with them.
        return ImportMerger.Merge(official, user, ImportPolicy.KeepExisting,
            source => (ImportMerger.Text(source, "key")!, (JsonObject)source.DeepClone()));
    }

    public ImportResult Apply(ImportPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        lock (_lock)
        {
            if (!plan.CanApply) return Failed("IMPORT_NOTHING_TO_APPLY", "There is nothing to import, or a conflict blocks it.");
            var path = _data.DefinitionFilePath;
            try
            {
                var before = File.ReadAllBytes(path);
                if (Sha(before) != plan.BaseSha)
                    return Failed("IMPORT_PREVIEW_STALE", "The installed data changed after the preview. Analyze the file again.");
                File.WriteAllBytes(path + BackupSuffix, before);

                var outcome = plan.Document.Format == ImportFormat.SignedPackage
                    ? ApplyPackage(plan)
                    : DefinitionDataUpdater.InstallBytes(plan.Result, path, allowDowngrade: true, allowSampleData: true);
                if (outcome.Outcome != DefinitionUpdateOutcome.Installed) return Failed(outcome.Code, outcome.Message);

                if (_data.Load().Status != OperationStatus.Success)
                {
                    File.Copy(path + BackupSuffix, path, overwrite: true);
                    _data.Load();
                    return Failed("IMPORT_LOAD_FAILED_ROLLED_BACK", "The new data could not be loaded; the previous data was restored.");
                }

                // A signed package is protected against rollback, so it cannot be undone here.
                _undo = plan.Document.Format == ImportFormat.SignedPackage ? null : (before, Sha(File.ReadAllBytes(path)));
                Audit("imported", plan.Document);
                return new ImportResult(true, "IMPORT_DONE", "Import completed.", plan.Count(ImportAction.Add),
                    plan.Count(ImportAction.Replace), plan.Count(ImportAction.Duplicate) + plan.Count(ImportAction.KeptExisting));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Failed("IMPORT_IO_ERROR", ex.Message);
            }
        }
    }

    private DefinitionUpdateResult ApplyPackage(ImportPlan plan)
    {
        var temp = Path.Combine(Path.GetTempPath(), "cardiag-pkg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            // Names come from the fixed list, never from the archive.
            foreach (var name in UserFileReader.PackageFileNames)
                File.WriteAllBytes(Path.Combine(temp, name), plan.Document.PackageFiles![name]);
            var installed = _data.ApplyPackage(temp, _verifier()!, _clock());
            if (installed.Outcome != DefinitionUpdateOutcome.Installed) return installed;
            if (Sha(plan.Result) == Sha(File.ReadAllBytes(_data.DefinitionFilePath))) return installed;

            var merged = DefinitionDataUpdater.InstallBytes(
                plan.Result, _data.DefinitionFilePath, allowDowngrade: true, allowSampleData: true);
            return merged.Outcome == DefinitionUpdateOutcome.Rejected ? merged : installed;
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    /// <summary>Restores the data that was active before the last user-file import of this session.</summary>
    public ImportResult Undo()
    {
        lock (_lock)
        {
            if (_undo is not { } undo) return Failed("IMPORT_NO_UNDO", "There is no import to undo.");
            try
            {
                var path = _data.DefinitionFilePath;
                if (Sha(File.ReadAllBytes(path)) != undo.AfterSha)
                    return Failed("IMPORT_UNDO_STALE", "The data changed after that import; it was not overwritten.");
                var outcome = DefinitionDataUpdater.InstallBytes(undo.Before, path, allowDowngrade: true, allowSampleData: true);
                if (outcome.Outcome == DefinitionUpdateOutcome.Rejected) return Failed(outcome.Code, outcome.Message);
                _data.Load();
                _undo = null;
                return new ImportResult(true, "IMPORT_UNDONE", "The import was undone.", 0, 0, 0);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Failed("IMPORT_IO_ERROR", ex.Message);
            }
        }
    }

    private void Audit(string outcome, ImportDocument document)
    {
        try
        {
            var line = JsonSerializer.Serialize(new
            {
                time = _clock().ToString("O"),
                outcome,
                file = document.FileName,
                format = document.Format.ToString(),
                sha256 = document.Sha256,
            });
            File.AppendAllText(
                Path.Combine(Path.GetDirectoryName(_data.DefinitionFilePath)!, "audit.log"), line + Environment.NewLine);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The audit log is best effort and never changes the result (same rule as the package installer).
        }
    }

    private static ImportResult Failed(string code, string message) => new(false, code, message, 0, 0, 0);
}
