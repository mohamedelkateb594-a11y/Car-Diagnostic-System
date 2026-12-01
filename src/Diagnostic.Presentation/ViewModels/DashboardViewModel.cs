using System.ComponentModel;
using System.Globalization;
using Contracts;

namespace Diagnostic.Presentation.ViewModels;

/// <summary>
/// Read-only overview of the current session. It only reflects what services already returned
/// (through <see cref="AppSession"/>); it never calls the engine and never invents a value.
/// Anything not read yet is shown as <see cref="Unknown"/>.
/// </summary>
public sealed class DashboardViewModel : ViewModelBase
{
    public const string Unknown = "\u2014";

    public DashboardViewModel(AppSession session)
    {
        Session = session ?? throw new ArgumentNullException(nameof(session));
        Session.PropertyChanged += OnSessionChanged;
    }

    public AppSession Session { get; }

    public string AdapterText => Session.Info?.Adapter.DisplayName ?? Unknown;

    public string ProtocolsText =>
        Session.Info is { } info && info.Adapter.SupportedProtocols.Count > 0
            ? string.Join(", ", info.Adapter.SupportedProtocols)
            : Unknown;

    public string StartedText =>
        Session.Info is { } info
            ? info.StartedAtUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)
            : Unknown;

    public string VehicleText
    {
        get
        {
            var vehicle = Session.Vehicle;
            if (vehicle is null)
            {
                return Unknown;
            }

            var parts = new[] { vehicle.Make, vehicle.Model, vehicle.ModelYear?.ToString(CultureInfo.InvariantCulture) }
                .Where(part => !string.IsNullOrWhiteSpace(part));
            var text = string.Join(" ", parts);
            return text.Length > 0 ? text : Unknown;
        }
    }

    public string VinText =>
        string.IsNullOrWhiteSpace(Session.Vehicle?.Vin) ? Unknown : Session.Vehicle!.Vin!;

    public bool HasScan => Session.LastScan.Count > 0;

    public int EcusRespondedCount => Session.LastScan.Count(ecu => ecu.Status == EcuScanStatus.Responded);

    public int DtcTotal => Session.LastScan.Sum(ecu => ecu.Dtcs.Count);

    public string EcusRespondedText =>
        HasScan
            ? string.Create(CultureInfo.CurrentCulture, $"{EcusRespondedCount} / {Session.LastScan.Count}")
            : Unknown;

    public string DtcTotalText =>
        HasScan ? DtcTotal.ToString(CultureInfo.CurrentCulture) : Unknown;

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(AdapterText));
        OnPropertyChanged(nameof(ProtocolsText));
        OnPropertyChanged(nameof(StartedText));
        OnPropertyChanged(nameof(VehicleText));
        OnPropertyChanged(nameof(VinText));
        OnPropertyChanged(nameof(HasScan));
        OnPropertyChanged(nameof(EcusRespondedCount));
        OnPropertyChanged(nameof(DtcTotal));
        OnPropertyChanged(nameof(EcusRespondedText));
        OnPropertyChanged(nameof(DtcTotalText));
    }
}
