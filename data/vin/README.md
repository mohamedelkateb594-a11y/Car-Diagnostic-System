# VIN sources (Developer B)

`vin_sources.json` is the documented list of where VIN knowledge comes from, with the licence statement and review
date of each source, plus the table of World Manufacturer Identifiers (WMI, VIN positions 1-3).
`src/VehicleData/WmiRegistry.cs` loads and validates it; `VehicleSelectionService.DecodeVin` uses it.

| source | use | what we take | licence status |
|---|---|---|---|
| NHTSA vPIC API / standalone DB | **data** | WMI to manufacturer name rows (not imported yet) | U.S. Government information, rate-controlled API; **owner licence review pending** |
| 49 CFR Part 565 (eCFR) | reference only | VIN has 17 characters and a check digit | federal regulation, facts only |
| WMI assignments by SAE | reference only | nothing copied | registry holder's terms, not reviewed |
| ISO 3779 | reference only | nothing (not read) | ISO copyright |

## Current state

**No WMI rows are in the table.** I could not fetch vPIC data in this environment and I did not write manufacturer
codes from memory. Until rows are added, `DecodeVin` returns the structure check and the model-year candidates, and the
UI must not show a manufacturer.

## Adding rows

A row is `{ "wmi": "XXX", "manufacturer": "...", "country": null, "source": "nhtsa-vpic-api", "retrieved_on": "yyyy-MM-dd" }`.
The loader rejects the whole file when a row has no listed `data` source, a `reference_only` source, no retrieval
date, a duplicate or malformed WMI (3 characters, 0-9 and A-Z without I, O, Q), or when a source has no licence text,
no https URL or no review date. Set `license_reviewed` to true only after the owner has reviewed the terms.

A source marked `reference_only` can never provide rows: add a new `data` source with its own licence instead.
