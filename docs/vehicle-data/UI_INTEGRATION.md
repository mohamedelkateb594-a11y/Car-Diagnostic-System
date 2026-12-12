# Connecting the vehicle data to the UI (for Developer C)

All of this is in the `VehicleData` project. Nothing here talks to a vehicle: it answers "what do the definitions say".
The shared contract types are used as they are (`OperationResult<T>`, `VehicleVariantInfo`, `DtcRecord`); no new shared
interface was added.

## Start-up

    var data = VehicleDataService.CreateDefault();
    var loaded = data.LoadOrSeed(seedFilePath);          // seed_data.json shipped next to the app
    // loaded.Status != Success -> show loaded.Message; the lists below then return DATA_NOT_LOADED

    WmiRegistry? wmi = null;                             // optional
    try { wmi = WmiRegistry.LoadFile(vinSourcesPath); }  // data/vin/vin_sources.json
    catch (VehicleDefinitionFormatException) { }         // the VIN check still works without it

    var vehicles = new VehicleSelectionService(data, wmi);

Show `data.Definitions?.ContainsSampleData` to the user when it is true (sample data is not verified).

## Vehicle picker (each step feeds the next)

| step | call | returns |
|---|---|---|
| make | `vehicles.GetMakesAsync(ct)` | sorted names |
| model | `GetModelsAsync(make, ct)` | sorted names |
| year | `GetYearsAsync(make, model, ct)` | model years, newest first |
| engine | `GetEnginesAsync(make, model, year, ct)` | engines; an **empty list means not recorded**, let the user continue without one |
| result | `SearchVehiclesAsync(make, model, year, engine, ct)` | variants with `Confidence`, `MatchBasis`, `Verification` |

Show the verification level of the result; do not present `SampleUnverified` or `CrossChecked` data as confirmed.

## VIN field

    var r = vehicles.DecodeVin(text);        // synchronous, works offline
    // r.ErrorCode == "INVALID_VIN" -> tell the user what a VIN looks like
    // r.Data.Vin.ModelYearCandidates -> offer them as suggestions; the user confirms the year
    // r.Data.Vin.CheckDigitMatches == false -> warn only: the check digit is mandatory in North America only
    // r.Data.Manufacturer != null -> show it; null with ManufacturerTableLoaded == true -> "unknown WMI"

The WMI table currently has **no rows** (see `data/vin/README.md`), so do not show a manufacturer from a VIN yet.

## Trouble code search box

    var r = vehicles.SearchDtcs(text, limit: 50);   // code prefix first, then description words

These are generic definitions, not codes read from the car. Call it on each keystroke; it is a fast in-memory filter.

## Error codes

`DATA_NOT_LOADED` (call `LoadOrSeed` / `Load` first), `INVALID_ARGUMENT` (a required selection is blank), `INVALID_VIN`.

## Signed updates

    var keys = TrustedRootKeys.LoadFile(rootKeysPath);   // data/trust/root-public-keys.json (public keys only)
    if (keys.HasKeys) data.ApplyPackage(packageFolder, keys.CreateVerifier());
    else { /* no keys provisioned yet: updates are refused, show that */ }

Public keys are added by the owner following `KEY_MANAGEMENT.md`. Until then the app cannot install updates.

## Files the installer must ship

`data/vehicle-definitions/sources/seed_data.json`, `data/vin/vin_sources.json`, `data/trust/root-public-keys.json`.
The application project that references `VehicleData` decides how they are copied (for example an MSBuild `Content`
item with `CopyToOutputDirectory`). That project belongs to Developer C, so it was not changed here.
