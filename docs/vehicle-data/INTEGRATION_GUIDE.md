# VehicleDataService: integration guide (for Developers A and C)

`VehicleData.VehicleDataService` is the **only** entry point to vehicle definition data. Do not use
`JsonVehicleDefinitionRepository`, `VehicleDefinitionLoader` or the SQLite classes directly from the application.

Owner: Developer B. Nothing here changes a shared contract (`src/Contracts`); `OperationResult<T>`, `OperationStatus`,
`DtcRecord`, `VehicleIdentity` are used as they are.

## 1. Wire it in (Developer C: Windows app; Developer A: diagnostic engine if it needs definitions)
1. Add a project reference to `src/VehicleData/VehicleData.csproj` from the consuming project (new reference only; no
   edit of VehicleData files).
2. Create ONE instance at application start and share it (reads and reloads are thread-safe):
   ```csharp
   var vehicleData = VehicleDataService.CreateDefault();   // %LOCALAPPDATA%\CarDiagnosticSystem\VehicleData\vehicle-definitions.json
   var seed = Path.Combine(AppContext.BaseDirectory, "vehicle-definitions.json");   // the file the installer ships
   var loaded = vehicleData.LoadOrSeed(seed);               // copies the seed on first run only; never throws for bad data
   ```
3. Handle the result by `loaded.ErrorCode`: `DB_SEED_NOT_FOUND`, `DB_SEED_INVALID`, `DB_SEED_COPY_FAILED` (first run),
   `DB_NOT_FOUND`, `DB_SCHEMA_UNSUPPORTED`, `DB_UNREADABLE` (existing user file; it is never replaced automatically).
   In every failure case the UI must say that vehicle data is unavailable; it must not invent data.
4. Read through `vehicleData.Reader` (`IVehicleDefinitionReader`, null until a load succeeded) and show
   `vehicleData.Definitions.ContainsSampleData` to the user when true (sample data is not verified).
5. Updates: `vehicleData.ApplyPackage(folder, verifier)` with a `DefinitionPackageVerifier` built from the embedded root
   public key(s) (section 4). After `Installed` the new data is already loaded; re-query the reader.

Tested in CI: file loading, validation, reload, failed reload keeps old data, first-run seeding (including the real
bundled seed answering a Toyota Corolla search), signed package verification and install, rollback, interoperability
with the release tool. **Not tested:** any real vehicle, a real installer, the UI.

## 2. First-run seed file (agreement needed with Developer C)
The app reads a per-user writable file, not the install folder (Program Files is read-only for normal users, so updates
would fail there). Implemented in `LoadOrSeed`; what C must do:
1. The installer ships `data/vehicle-definitions/sources/seed_data.json` as `vehicle-definitions.json` next to the
   executable (copy-to-output in the Desktop project, or an installer file entry). The bundled seed has no `meta`
   block, so its `data_version` is 0; every signed package (data_version >= 1) is therefore newer.
2. Call `LoadOrSeed(thatPath)` at start-up as in section 1.
3. Never overwrite the user file at start-up or on upgrade; only `ApplyPackage` changes it.

## 3. Release key ceremony (owner action, no code)
Tool: `tools/package-signing/pkgsign.py` (needs Python 3 and the `cryptography` package). Run on an offline/trusted
machine, with the output folder OUTSIDE any git repository (the tool refuses otherwise).
1. `python pkgsign.py keygen --out-dir <safe-folder> --name root-2026` (use `--passphrase-env` or the prompt: the
   private key should be encrypted). Repeat for the backup root `root-2026-backup` and the first release key
   `release-2026-1`.
2. Store the private keys offline (encrypted backup in two places). They never go into the app, the repository,
   CI secrets or messages.
3. Send only the **public** keys (the `.public.b64` files, 44 characters) to Developer B for embedding.
4. Build a keyset, then a package, then check it:
   ```
   python pkgsign.py keyset --root-key root-2026.private.pem --keyset-version 1 \
       --key "release-2026-1|<release public b64>|2026-12-01T00:00:00Z|2027-12-01T00:00:00Z" --out-dir keyset
   python pkgsign.py package --payload vehicle-definitions.json --package-version 1 \
       --release-key release-2026-1.private.pem --key-id release-2026-1 --keyset-dir keyset --out-dir package-1
   python pkgsign.py verify --package-dir package-1 --root-public <root public b64>
   ```
   The payload needs `meta.data_version >= 1` (add a `meta` block to the seed before the first release).
5. Revocation: issue a new keyset with a higher `--keyset-version` and `--revoke <key id>`.

## 4. Embedding the root public keys (Developer B, after step 3 above)
`DefinitionPackageVerifier` takes the root public keys as a constructor argument. Until the owner provides real public
keys, **no verifier with real keys exists and no update can be applied in the product**; this is intentional (there
is no unsigned or developer mode). The tests use throw-away keys that exist only in memory or whose private half was
deleted.

## 5. Remaining B work after MVP wiring
- Embedding the real root public keys (needs the public keys from the owner).
- Removing the SQLite code (deferred by the project owner; do not remove now).
