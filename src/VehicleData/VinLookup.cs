namespace VehicleData;

/// <param name="Manufacturer">Row from the documented WMI table, or null when the table is missing or has no row for this WMI.</param>
/// <param name="ManufacturerTableLoaded">False when no WMI table was supplied: the UI must not imply the make is unknown or known.</param>
public sealed record VinLookup(VinInfo Vin, WmiEntry? Manufacturer, bool ManufacturerTableLoaded);
