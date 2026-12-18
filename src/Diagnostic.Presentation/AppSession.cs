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

    public DiagnosticSessionInfo? Info => _info;

    public VehicleIdentity? Vehicle => _vehicle;

    /// <summary>
    /// A vehicle definition the user picked by hand. It is reference data only: it is never merged into
    /// <see cref="Vehicle"/> and is not verified against the connected car.
    /// </summary>
    public VehicleVariantInfo? ReferenceVehicle => _referenceVehicle;

    public IReadOnlyList<EcuScanResult> LastScan => _lastScan;

    public bool IsActive => _info is not null;

    public bool IsSimulated => _info?.IsSimulated ?? false;

    public void SetSession(DiagnosticSessionInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        _info = info;
        _vehicle = info.Vehicle;
        _lastScan = Array.Empty<EcuScanResult>();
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

    public void SetScan(IReadOnlyList<EcuScanResult> scan)
    {
        ArgumentNullException.ThrowIfNull(scan);
        _lastScan = scan;
        OnPropertyChanged(nameof(LastScan));
    }

    public void Clear()
    {
        _info = null;
        _vehicle = null;
        // The next car must not inherit the choice made for this one.
        _referenceVehicle = null;
        _lastScan = Array.Empty<EcuScanResult>();
        NotifyAll();
    }

    private void NotifyAll()
    {
        OnPropertyChanged(nameof(Info));
        OnPropertyChanged(nameof(Vehicle));
        OnPropertyChanged(nameof(ReferenceVehicle));
        OnPropertyChanged(nameof(LastScan));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(IsSimulated));
    }
}
