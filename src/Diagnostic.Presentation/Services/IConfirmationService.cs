namespace Diagnostic.Presentation.Services;

/// <summary>
/// Asks the user a yes/no question before something that cannot be undone. Keys are localization keys; the
/// implementation resolves them in the current language. "No" is the default answer.
/// </summary>
public interface IConfirmationService
{
    bool Confirm(string messageKey, string titleKey);
}
