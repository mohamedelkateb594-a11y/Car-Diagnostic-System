# Vehicle data import

Screen: **Import vehicle data**. Steps: choose or drop one file, read the preview, pick a conflict policy, tick the confirmation, import. Nothing is written before **Import**.

## Formats (schema version 1)

| Format | Contents |
|---|---|
| `.json` | The definition payload used by `tools/data-import` and the application (`meta.format_version` 1). |
| `.xlsx` | Sheet `manifest` (`key`,`value`; row `schema_version` = 1) plus the table sheets below. Formulas are refused. |
| CSV `.zip` | `manifest.json` = `{"format":"cardiag-vehicle-csv","schema_version":1,"files":["sources.csv",...]}` plus the listed UTF-8 files. No folders, no other entries. |
| `.carpkg` | A ZIP holding exactly `vehicle-definitions.json`, `manifest.json`, `manifest.sig`, `keyset.json`, `keyset.sig` (the existing signed package folder). |

Not supported: `.xls`, `.xlsm` features, SQLite files, single CSV files.

Templates for JSON, XLSX and CSV ZIP can be saved from the screen. Their rows are invented; replace them.

## Tables (XLSX sheets / CSV files)

| Table | Columns |
|---|---|
| sources (required) | key, name, url, license, license_url, retrieved_at, verification, notes |
| manufacturers | name, country, source |
| models | manufacturer, name, generation, source |
| variants | manufacturer, model, generation, year_from, year_to, engine_code, engine_desc, displacement_cc, fuel, market, source |
| dtcs | code, description, is_generic, source |

A model needs its manufacturer in the same file, and a variant needs its model. A blank `year_to` means still in production.

## Limits

16 MB per file, 32 MB unpacked, 64 archive entries, 20,000 rows per table. One invalid record rejects the whole file.

## Provenance

- Records from `.json`, `.xlsx` and CSV are stored as `sample_unverified`, whatever they declare. The declared value, file name, SHA-256 and import date are kept in the source notes; source keys start with `user-import:`.
- ECU, PID, DID and service entries are ignored and counted. A user-imported vehicle gets no ECU, not even the generic ones.
- Unverified trouble code descriptions are not shown as confirmed engine descriptions.

## Duplicates and conflicts

A vehicle is identified by make, model, generation (a blank one matches any), first year, engine code and market; a trouble code by its code. Identical records are skipped. For different ones: **stop** (default), **keep installed**, or **replace my imports**. Reviewed records are never replaced by user files.

## Safety and recovery

- The new file is validated and swapped in atomically. The previous file is saved as `<data file>.before-import`.
- **Undo** restores it for user-file imports of the current session, if nothing else changed the data since.
- A preview is refused if the installed data changed after it was computed.
- A signed package replaces the official data (the preview lists removed vehicles); user-imported records are carried over. It cannot be undone, because of anti-rollback protection. Without trusted root keys, packages are refused.

## Known limitations

- Manufacturers or models imported without any variant are not added.
- After an import the selected reference vehicle is cleared.
- Not tested with real Excel files or by hand on Windows.

## Imported vehicles and diagnostics

An imported vehicle is identification data only. No ECU, protocol, PID, DID or service is attached to it, and while it
is the selected reference vehicle the application refuses scans, ECU discovery, trouble code, live data, freeze frame
and ECU information reads, and Clear DTC (error code `NoCompatibilityProfile`). Connecting and reading the car's own
identity stay available. Deselecting the vehicle restores the generic functions.
