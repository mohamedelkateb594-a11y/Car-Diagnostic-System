namespace Diagnostic.Presentation.Reports;

/// <summary>
/// A table of the report. With <see cref="FirstColumnIsLabel"/> the first column holds labels (key/value tables);
/// otherwise <see cref="Header"/> names the columns.
/// </summary>
public sealed record ReportTable(
    IReadOnlyList<string> Header,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    bool FirstColumnIsLabel = false);

/// <summary>One section: a heading, optionally a text line, optionally a table.</summary>
public sealed record ReportSection(string Heading, string? Text = null, ReportTable? Table = null);

/// <summary>
/// Format-neutral content of a report, already localized. The PDF renderer draws it; it holds only what the
/// services returned (a value that was not read is <see cref="ReportBuilder.Unknown"/>).
/// </summary>
/// <param name="Banner">Set for a simulated session, so a simulated report can never be mistaken for a real one.</param>
/// <param name="Notice">Set when there is no session; the report then has no sections.</param>
public sealed record ReportModel(
    string Title,
    bool IsRtl,
    string? Banner,
    string GeneratedText,
    string? Notice,
    IReadOnlyList<ReportSection> Sections);
