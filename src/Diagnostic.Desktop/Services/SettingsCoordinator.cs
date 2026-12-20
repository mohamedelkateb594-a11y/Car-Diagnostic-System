using Diagnostic.Presentation.Services;

namespace Diagnostic.Desktop.Services;

/// <summary>
/// Applies the saved language and theme at start-up (the system setting when nothing was saved) and saves every
/// later change. A save that fails is ignored: the choice then simply applies for this run only.
/// </summary>
public sealed class SettingsCoordinator
{
    private readonly ISettingsStore _store;
    private readonly ThemeService _theme;
    private readonly LocalizationService _localization;

    public SettingsCoordinator(ISettingsStore store, ThemeService theme, LocalizationService localization)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _theme = theme ?? throw new ArgumentNullException(nameof(theme));
        _localization = localization ?? throw new ArgumentNullException(nameof(localization));
    }

    /// <summary>Applies the saved (or detected) language and theme, then starts saving changes. Call once, on the UI thread.</summary>
    public void Start()
    {
        var saved = _store.Load();
        _localization.Apply(ResolveLanguage(saved, LocalizationService.DetectSystemLanguage));
        _theme.Apply(ResolveTheme(saved, ThemeService.DetectSystemTheme));

        // Subscribed after the first apply, so starting the app does not write the file.
        _theme.Changed += _ => Save();
        _localization.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LocalizationService.Current))
            {
                Save();
            }
        };
    }

    /// <summary>The saved language when it is a known one, otherwise what <paramref name="detect"/> returns.</summary>
    public static AppLanguage ResolveLanguage(AppSettings settings, Func<AppLanguage> detect)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(detect);
        return Enum.TryParse<AppLanguage>(settings.Language, ignoreCase: true, out var language) && Enum.IsDefined(language)
            ? language
            : detect();
    }

    /// <summary>The saved theme when it is a known one, otherwise what <paramref name="detect"/> returns.</summary>
    public static AppTheme ResolveTheme(AppSettings settings, Func<AppTheme> detect)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(detect);
        return Enum.TryParse<AppTheme>(settings.Theme, ignoreCase: true, out var theme) && Enum.IsDefined(theme)
            ? theme
            : detect();
    }

    public static AppSettings ToSettings(AppLanguage language, AppTheme theme)
        => new(language.ToString(), theme.ToString());

    private void Save() => _store.Save(ToSettings(_localization.Current, _theme.Current));
}
