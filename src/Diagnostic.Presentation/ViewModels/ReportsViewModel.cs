using System.ComponentModel;
using Diagnostic.Presentation.Mvvm;
using Diagnostic.Presentation.Reports;
using Diagnostic.Presentation.Services;

namespace Diagnostic.Presentation.ViewModels;

/// <summary>
/// Reports screen: saves the current session as an HTML report or, when a PDF renderer is supplied, as a PDF, and
/// the trouble codes of the last scan as CSV when an export service is supplied.
/// A report holds only what the engine returned (see <see cref="ReportBuilder"/> and <see cref="ReportModelBuilder"/>).
/// </summary>
public sealed class ReportsViewModel : ViewModelBase
{
    private readonly IReportFileService _files;
    private readonly IReportPdfRenderer? _pdf;
    private readonly IExportFileService? _export;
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
        IReportPdfRenderer? pdf = null,
        IExportFileService? export = null)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        _files = files ?? throw new ArgumentNullException(nameof(files));
        _localize = localize ?? throw new ArgumentNullException(nameof(localize));
        _isRtl = isRtl ?? throw new ArgumentNullException(nameof(isRtl));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _pdf = pdf;
        _export = export;

        SaveCommand = new RelayCommand(_ => Save(), _ => Session.IsActive);
        SavePdfCommand = new RelayCommand(_ => SavePdf(), _ => Session.IsActive && _pdf is not null);
        ExportDtcCsvCommand = new RelayCommand(_ => ExportDtcCsv(), _ => HasDtcs);
        Session.PropertyChanged += OnSessionChanged;
    }

    public AppSession Session { get; }

    public RelayCommand SaveCommand { get; }

    /// <summary>Saves the PDF report. Disabled without a session, and when no PDF renderer was supplied.</summary>
    public RelayCommand SavePdfCommand { get; }

    /// <summary>Saves the trouble codes of the last scan as CSV. Disabled until a scan found at least one code.</summary>
    public RelayCommand ExportDtcCsvCommand { get; }

    /// <summary>True when a PDF renderer is available, so the screen can hide the button where it cannot work.</summary>
    public bool CanSavePdf => _pdf is not null;

    /// <summary>True when an export service is available, so the screen can hide the CSV button where it cannot work.</summary>
    public bool CanExportCsv => _export is not null;

    private bool HasDtcs => _export is not null && Session.IsActive && Session.LastScan.Any(ecu => ecu.Dtcs.Count > 0);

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

    private void ExportDtcCsv()
    {
        if (_export is null)
        {
            return;
        }

        var now = _clock();
        var path = _export.PickCsvSavePath($"dtc-{now.UtcDateTime:yyyyMMdd-HHmmss}.csv");
        if (path is null)
        {
            StatusKey = "LiveExportCancelled";
            StatusDetail = string.Empty;
            return;
        }

        try
        {
            _export.WriteText(path, DtcCsvBuilder.Build(Session.LastScan, Session.IsSimulated));
            StatusKey = "LiveExportSaved";
            StatusDetail = path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusKey = "LiveExportFailed";
            StatusDetail = ex.Message;
        }
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        SaveCommand.RaiseCanExecuteChanged();
        SavePdfCommand.RaiseCanExecuteChanged();
        ExportDtcCsvCommand.RaiseCanExecuteChanged();
    }
}
