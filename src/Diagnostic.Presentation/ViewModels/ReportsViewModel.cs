using System.ComponentModel;
using Diagnostic.Presentation.Mvvm;
using Diagnostic.Presentation.Reports;

namespace Diagnostic.Presentation.ViewModels;

/// <summary>
/// Reports screen: saves the current session as an HTML report.
/// The report holds only what the engine returned (see <see cref="ReportBuilder"/>).
/// </summary>
public sealed class ReportsViewModel : ViewModelBase
{
    private readonly IReportFileService _files;
    private readonly Func<string, string> _localize;
    private readonly Func<bool> _isRtl;
    private readonly Func<DateTimeOffset> _clock;
    private string _statusKey = "RepHint";
    private string _statusDetail = string.Empty;

    public ReportsViewModel(
        AppSession session,
        IReportFileService files,
        Func<string, string> localize,
        Func<bool> isRtl,
        Func<DateTimeOffset>? clock = null)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _localize = localize ?? throw new ArgumentNullException(nameof(localize));
        _isRtl = isRtl ?? throw new ArgumentNullException(nameof(isRtl));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

        SaveCommand = new RelayCommand(_ => Save(), _ => Session.IsActive);
        Session.PropertyChanged += OnSessionChanged;
    }

    public AppSession Session { get; }

    public RelayCommand SaveCommand { get; }

    /// <summary>Localization key of the last outcome (hint, saved, cancelled, failed).</summary>
    public string StatusKey
    {
        get => _statusKey;
        private set => SetProperty(ref _statusKey, value);
    }

    /// <summary>File path on success, or the system error message on failure.</summary>
    public string StatusDetail
    {
        get => _statusDetail;
        private set => SetProperty(ref _statusDetail, value);
    }

    private void Save()
    {
        var now = _clock();
        var suggestedName = $"diagnostic-report-{now.UtcDateTime:yyyyMMdd-HHmm}.html";
        var path = _files.PickSavePath(suggestedName);
        if (path is null)
        {
            StatusKey = "RepCancelled";
            StatusDetail = string.Empty;
            return;
        }

        try
        {
            var html = ReportBuilder.BuildHtml(Session, _localize, _isRtl(), now);
            _files.Write(path, html);
            StatusKey = "RepSaved";
            StatusDetail = path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusKey = "RepFailed";
            StatusDetail = ex.Message;
        }
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
        => SaveCommand.RaiseCanExecuteChanged();
}
