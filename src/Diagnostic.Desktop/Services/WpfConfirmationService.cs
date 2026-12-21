using System.Windows;
using Diagnostic.Presentation.Services;

namespace Diagnostic.Desktop.Services;

/// <summary>WPF implementation: a Yes/No message box in the current language, with "No" as the default answer.</summary>
public sealed class WpfConfirmationService : IConfirmationService
{
    private readonly LocalizationService _localization;

    public WpfConfirmationService(LocalizationService localization)
    {
        _localization = localization ?? throw new ArgumentNullException(nameof(localization));
    }

    public bool Confirm(string messageKey, string titleKey)
    {
        var options = _localization.FlowDirection == FlowDirection.RightToLeft
            ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign
            : MessageBoxOptions.None;

        var answer = MessageBox.Show(
            _localization[messageKey],
            _localization[titleKey],
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No,
            options);

        return answer == MessageBoxResult.Yes;
    }
}
