using System.Text.Json.Nodes;

namespace VehicleData.Import;

public enum ImportFormat { Json, Xlsx, CsvZip, SignedPackage }

/// <summary>What happens when an imported record differs from an installed one.</summary>
public enum ImportPolicy
{
    /// <summary>Any conflict blocks the whole import.</summary>
    AbortOnConflict,

    /// <summary>Conflicting records are skipped; new records are added.</summary>
    KeepExisting,

    /// <summary>Conflicting records that were user imported are replaced. Reviewed records are never replaced.</summary>
    ReplaceImported,
}

public enum ImportAction { Add, Duplicate, KeptExisting, Replace, Blocked, Remove }

/// <param name="Kind">"vehicle" or "dtc".</param>
public sealed record ImportRow(string Kind, string Name, ImportAction Action, string Detail);

public sealed class ImportException : Exception
{
    public ImportException(string code, string message, Exception? inner = null)
        : base(message, inner) => Code = code;

    public string Code { get; }
}

/// <summary>A file that was read and parsed. Nothing has been installed.</summary>
public sealed record ImportDocument(
    ImportFormat Format,
    string FileName,
    string Sha256,
    JsonObject? Payload,
    IReadOnlyDictionary<string, byte[]>? PackageFiles);

/// <summary>The exact outcome of an import: <c>Apply</c> writes the bytes this preview was computed from.</summary>
public sealed class ImportPlan
{
    internal ImportPlan(
        ImportDocument document, ImportPolicy policy, IReadOnlyList<ImportRow> rows, int ignoredDiagnosticEntries,
        byte[] result, string baseSha)
    {
        Document = document;
        Policy = policy;
        Rows = rows;
        IgnoredDiagnosticEntries = ignoredDiagnosticEntries;
        Result = result;
        BaseSha = baseSha;
    }

    public ImportDocument Document { get; }

    public ImportPolicy Policy { get; }

    public IReadOnlyList<ImportRow> Rows { get; }

    /// <summary>ECU / PID / DID / service entries found in a user file. They are never imported.</summary>
    public int IgnoredDiagnosticEntries { get; }

    internal byte[] Result { get; }

    internal string BaseSha { get; }

    public int Count(ImportAction action) => Rows.Count(r => r.Action == action);

    public int Conflicts => Count(ImportAction.KeptExisting) + Count(ImportAction.Replace) + Count(ImportAction.Blocked);

    public bool CanApply => Document.Format == ImportFormat.SignedPackage
        || (Count(ImportAction.Blocked) == 0 && Count(ImportAction.Add) + Count(ImportAction.Replace) > 0);
}

public sealed record ImportResult(bool Success, string Code, string Message, int Added, int Replaced, int Skipped);
