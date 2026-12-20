namespace Diagnostic.Presentation.Services;

/// <summary>
/// What the user chose and the app should remember between runs. A value is null when the user never chose,
/// so the app falls back to the system setting. Stored as names (for example "Arabic", "Dark"), not numbers,
/// so the file stays readable and survives a reordering of the enums.
/// </summary>
public sealed record AppSettings(string? Language = null, string? Theme = null)
{
    public static AppSettings Empty { get; } = new();
}
