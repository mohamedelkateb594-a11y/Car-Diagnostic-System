using System.ComponentModel;
using Diagnostic.Presentation.Mvvm;
using Diagnostic.Presentation.Reports;

namespace Diagnostic.Presentation.ViewModels;

/// <summary>
/// Reports screen: saves the current session as an HTML report or, when a PDF renderer is supplied, as a PDF.
/// A report holds only what the engine returned (see <see cref="ReportBuilder"/> and <see cref="ReportModelBuilder"/>).
/// </summary>
public sealed class ReportsViewModel : ViewModelBase
{
    private readonly IReportFileService _files;
    private readonly IReportPdfRenderer? _pdf;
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
        Func<DateTimeOffset>? clock = null,
        IReportPdfRenderer? pdf = null)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _localize = localize ?? throw new ArgumentNullException(nameof(localize));
        _isRtl = isRtl ?? throw new ArgumentNullException(nameof(isRtl));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _pdf = pdf;

        SaveCommand = new RelayCommand(_ => Save(), _ => Session.IsActive);
        SavePdfCommand = new RelayCommand(_ => SavePdf(), _ => Session.IsActive && _pdf is not null);
        Session.PropertyChanged += OnSessionChanged;
    }

    public AppSession Session { get; }

    public RelayCommand SaveCommand { get; }

    /// <summary>Saves the PDF report. Disabled without a session, and when no PDF renderer was supplied.</summary>
    public RelayCommand SavePdfCommand { get; }

    /// <summary>True when a PDF renderer is available, so the screen can hide the button where it cannot work.</summary>
    public bool CanSavePdf => _pdf is not null;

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

    private void SavePdf()
    {
        if (_pdf is null)
        {
            return;
        }

        var now = _clock();
        var suggestedName = $"diagnostic-report-{now.UtcDateTime:yyyyMMdd-HHmm}.pdf";
        var path = _files.PickPdfSavePath(suggestedName);
        if (path is null)
        {
            StatusKey = "RepCancelled";
            StatusDetail = string.Empty;
            return;
        }

        try
        {
            var model = ReportModelBuilder.Build(Session, _localize, _isRtl(), now);
            _files.WriteBytes(path, _pdf.Render(model));
            StatusKey = "RepSaved";
            StatusDetail = path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PdfRenderException)
        {
            StatusKey = "RepFailed";
            StatusDetail = ex.Message;
        }
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        SaveCommand.RaiseCanExecuteChanged();
        SavePdfCommand.RaiseCanExecuteChanged();
    }
}
