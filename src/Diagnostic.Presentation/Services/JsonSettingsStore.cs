using System.Text.Json;

namespace Diagnostic.Presentation.Services;

/// <summary>Loads and saves <see cref="AppSettings"/>. Neither call throws: settings are a convenience, never a reason to stop the app.</summary>
public interface ISettingsStore
{
    /// <summary>Returns <see cref="AppSettings.Empty"/> when there is no file, or it cannot be read or understood.</summary>
    AppSettings Load();

    /// <summary>Returns false when the settings could not be written (disk full, no permission, ...).</summary>
    bool Save(AppSettings settings);
}

/// <summary>Keeps the settings in one JSON file. The file is replaced in one step, so a crash never leaves half a file.</summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly string _path;

    public JsonSettingsStore(string path)
    {
        _path = string.IsNullOrWhiteSpace(path) ? throw new ArgumentException("A file path is required.", nameof(path)) : path;
    }

    /// <summary>The per-user file: %LOCALAPPDATA%\CarDiagnosticSystem\settings.json.</summary>
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "CarDiagnosticSystem",
        "settings.json");

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return AppSettings.Empty;
            }

            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path), Options) ?? AppSettings.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return AppSettings.Empty;
        }
    }

    public bool Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var temporary = _path + ".tmp";
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(_path));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, Options));
            File.Move(temporary, _path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }
}
