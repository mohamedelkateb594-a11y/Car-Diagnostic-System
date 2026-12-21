using Contracts;
using Diagnostic.Presentation.Mvvm;
using VehicleData;

namespace Diagnostic.Presentation;

/// <summary>
/// Shared state of the current diagnostic session, observed by all screens.
/// Holds only what services returned or what the user explicitly chose; nothing here is invented by the UI.
/// </summary>
public sealed class AppSession : ObservableObject
{
    private DiagnosticSessionInfo? _info;
    private VehicleIdentity? _vehicle;
    private VehicleVariantInfo? _referenceVehicle;
    private IReadOnlyList<EcuScanResult> _lastScan = Array.Empty<EcuScanResult>();
    private string? _selectedEcuId;

    public DiagnosticSessionInfo? Info => _info;

    public VehicleIdentity? Vehicle => _vehicle;

    /// <summary>
    /// A vehicle definition the user picked by hand. It is reference data only: it is never merged into
    /// <see cref="Vehicle"/> and is not verified against the connected car.
    /// </summary>
    public VehicleVariantInfo? ReferenceVehicle => _referenceVehicle;

    public IReadOnlyList<EcuScanResult> LastScan => _lastScan;

    /// <summary>
    /// The ECU the user works with, shared by every screen that acts on one ECU (trouble codes, live data, freeze
    /// frame, ECU info). It is always one that responded in <see cref="LastScan"/>, or null when there is none.
    /// </summary>
    public string? SelectedEcuId => _selectedEcuId;

    public bool IsActive => _info is not null;

    public bool IsSimulated => _info?.IsSimulated ?? false;

    public void SetSession(DiagnosticSessionInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        _info = info;
        _vehicle = info.Vehicle;
        _lastScan = Array.Empty<EcuScanResult>();
        _selectedEcuId = null;
        NotifyAll();
    }

    public void SetVehicle(VehicleIdentity vehicle)
    {
        ArgumentNullException.ThrowIfNull(vehicle);
        _vehicle = vehicle;
        OnPropertyChanged(nameof(Vehicle));
    }

    /// <summary>Sets or (with null) removes the hand-picked reference vehicle.</summary>
    public void SetReferenceVehicle(VehicleVariantInfo? variant)
    {
        _referenceVehicle = variant;
        OnPropertyChanged(nameof(ReferenceVehicle));
    }

    /// <summary>
    /// Stores a scan. The ECU that was selected stays selected while it still responds; otherwise the first ECU that
    /// responded is selected, and none when nothing responded.
    /// </summary>
    public void SetScan(IReadOnlyList<EcuScanResult> scan)
    {
        ArgumentNullException.ThrowIfNull(scan);
        _lastScan = scan;

        var responded = scan.Where(ecu => ecu.Status == EcuScanStatus.Responded).Select(ecu => ecu.EcuId).ToList();
        var previous = _selectedEcuId;
        _selectedEcuId = previous is not null && responded.Contains(previous) ? previous : responded.FirstOrDefault();

        OnPropertyChanged(nameof(LastScan));
        if (_selectedEcuId != previous)
        {
            OnPropertyChanged(nameof(SelectedEcuId));
        }
    }

    /// <summary>
    /// Selects an ECU for every screen. Only an ECU that responded in the last scan can be selected;
    /// returns false (and changes nothing) for any other id.
    /// </summary>
    public bool SelectEcu(string? ecuId)
    {
        if (ecuId is not null
            && !_lastScan.Any(ecu => ecu.EcuId == ecuId && ecu.Status == EcuScanStatus.Responded))
        {
            return false;
        }

        if (_selectedEcuId != ecuId)
        {
            _selectedEcuId = ecuId;
            OnPropertyChanged(nameof(SelectedEcuId));
        }

        return true;
    }

    public void Clear()
    {
        _info = null;
        _vehicle = null;
        // The next car must not inherit the choice made for this one.
        _referenceVehicle = null;
        _lastScan = Array.Empty<EcuScanResult>();
        _selectedEcuId = null;
        NotifyAll();
    }

    private void NotifyAll()
    {
        OnPropertyChanged(nameof(Info));
        OnPropertyChanged(nameof(Vehicle));
        OnPropertyChanged(nameof(ReferenceVehicle));
        OnPropertyChanged(nameof(LastScan));
        OnPropertyChanged(nameof(SelectedEcuId));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(IsSimulated));
    }
}
