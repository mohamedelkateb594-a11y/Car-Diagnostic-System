"""Coverage report: what the reviewed data covers and, as importantly, what it does not.
Everything is computed from the database content; nothing is estimated or compared with outside totals.
Coverage is not a compatibility claim: data about a vehicle does not mean it was tested with a VCI."""

# Same definition of "confirmed" as confirmed_only in search.py.
CONFIRMED = ("cross_checked", "verified")
TABLES = ("manufacturers", "vehicle_models", "vehicle_variants", "ecu_definitions", "dtc_definitions",
          "pid_definitions", "did_definitions", "supported_services", "data_sources")
SYSTEMS = {"P": "powertrain", "B": "body", "C": "chassis", "U": "network"}
RISKS = ("read", "write", "actuate")


def collect(conn):
    """Return the coverage statistics as plain JSON-friendly data."""
    rows = lambda sql, *a: [dict(r) for r in conn.execute(sql, a)]
    one = lambda sql, *a: conn.execute(sql, a).fetchone()[0]
    confirmed = ",".join(f"'{v}'" for v in CONFIRMED)

    sources = rows("SELECT key, name, verification, retrieved_at, license_url, notes FROM data_sources ORDER BY key")
    for s in sources:
        notes = s.pop("notes") or ""
        s["unchecked"] = notes.startswith("UNCHECKED")
        s["conflict"] = "CONFLICT" in notes
        s["has_license_url"] = bool(s.pop("license_url"))

    vehicles = rows(f"""
        SELECT mf.name AS make, COALESCE(mf.country, '') AS country,
               COUNT(DISTINCT mo.id) AS models, COUNT(v.id) AS variants,
               MIN(v.year_from) AS year_from, MAX(v.year_to) AS year_to,
               COALESCE(SUM(v.year_to IS NULL), 0) AS open_ended,
               COALESCE(SUM(v.engine_status = 'known'), 0) AS engines_known,
               COALESCE(SUM(v.engine_status != 'known'), 0) AS engines_unavailable,
               COALESCE(SUM(s.verification IN ({confirmed}) AND v.engine_status = 'known'), 0) AS confirmed,
               COALESCE(SUM(v.market = ''), 0) AS no_market
        FROM manufacturers mf
        LEFT JOIN vehicle_models mo ON mo.manufacturer_id = mf.id
        LEFT JOIN vehicle_variants v ON v.model_id = mo.id
        LEFT JOIN data_sources s ON s.id = v.source_id
        GROUP BY mf.id ORDER BY mf.name""")

    by_system = {}
    for system in SYSTEMS:
        by_system[system] = {
            "total": one("SELECT COUNT(*) FROM dtc_definitions WHERE system = ?", system),
            "generic_confirmed": one(
                f"""SELECT COUNT(*) FROM dtc_definitions d JOIN data_sources s ON s.id = d.source_id
                    WHERE d.system = ? AND d.is_generic = 1 AND s.verification IN ({confirmed})""", system)}
    dtc_total = one("SELECT COUNT(*) FROM dtc_definitions")
    dtc_generic = one("SELECT COUNT(*) FROM dtc_definitions WHERE is_generic = 1")
    dtcs = {
        "total": dtc_total, "generic": dtc_generic, "oem_specific": dtc_total - dtc_generic,
        "tied_to_a_manufacturer": one("SELECT COUNT(*) FROM dtc_definitions WHERE manufacturer_id IS NOT NULL"),
        "confirmed": one(f"""SELECT COUNT(*) FROM dtc_definitions d JOIN data_sources s ON s.id = d.source_id
                             WHERE s.verification IN ({confirmed})"""),
        "by_system": by_system}

    services = {}
    for r in rows("SELECT protocol_family AS family, risk_level AS risk, COUNT(*) AS n FROM supported_services GROUP BY 1, 2"):
        services.setdefault(r["family"], {k: 0 for k in RISKS})[r["risk"]] = r["n"]

    did_range = conn.execute("SELECT MIN(did), MAX(did) FROM did_definitions").fetchone()
    stats = {
        "data_version": int(one("SELECT value FROM schema_meta WHERE key = 'data_version'")),
        "counts": {t: one(f"SELECT COUNT(*) FROM {t}") for t in TABLES},
        "sources": sources,
        "sources_by_verification": {r["verification"]: r["n"] for r in rows(
            "SELECT verification, COUNT(*) AS n FROM data_sources GROUP BY verification ORDER BY verification")},
        "vehicles": vehicles,
        "dtcs": dtcs,
        "pids_by_service": {str(r["service"]): r["n"] for r in rows(
            "SELECT service, COUNT(*) AS n FROM pid_definitions GROUP BY service ORDER BY service")},
        "dids": {"total": one("SELECT COUNT(*) FROM did_definitions"), "min": did_range[0], "max": did_range[1]},
        "services": services,
        "ecus": {
            "generic": rows("SELECT name, protocol, tx_id, rx_id FROM ecu_definitions WHERE variant_id IS NULL ORDER BY name"),
            "variant_specific": one("SELECT COUNT(*) FROM ecu_definitions WHERE variant_id IS NOT NULL")},
    }
    stats["gaps"] = _gaps(stats)
    return stats


def _gaps(s):
    """What the data does not cover, derived only from the statistics above."""
    gaps = []
    if s["ecus"]["variant_specific"] == 0:
        gaps.append("No ECU definitions specific to a vehicle variant: only the generic OBD-II ECU addresses are defined.")
    d = s["dtcs"]
    if d["tied_to_a_manufacturer"] == 0:
        gaps.append(f"No DTC definition is tied to a manufacturer; {d['oem_specific']} code(s) are flagged OEM-specific "
                    "and carry no confirmed generic meaning.")
    for system, label in SYSTEMS.items():
        if d["by_system"][system]["generic_confirmed"] == 0:
            gaps.append(f"No confirmed generic DTC for system {system} ({label}).")
    unchecked = [x["key"] for x in s["sources"] if x["unchecked"]]
    if unchecked:
        gaps.append("Sources marked UNCHECKED in their notes: " + ", ".join(unchecked) + ".")
    conflicts = [x["key"] for x in s["sources"] if x["conflict"]]
    if conflicts:
        gaps.append("Sources whose notes record a conflict between references: " + ", ".join(conflicts) + ".")
    standard = [x["key"] for x in s["sources"] if x["verification"] == "standard"]
    if standard:
        gaps.append("Sources at verification 'standard' (identifiers only, no cross-check): " + ", ".join(standard) + ".")
    unavailable = sum(v["engines_unavailable"] for v in s["vehicles"])
    if unavailable:
        gaps.append(f"{unavailable} vehicle variant(s) have no engine data from their source.")
    no_market = sum(v["no_market"] for v in s["vehicles"])
    if no_market:
        gaps.append(f"{no_market} vehicle variant(s) have no market recorded, so a market-specific engine code cannot be told apart.")
    if s["sources"] and not any(x["has_license_url"] for x in s["sources"]):
        gaps.append("No source records a licence URL; licence terms are described in text only.")
    if s["dids"]["total"] and 0xF100 <= s["dids"]["min"] and s["dids"]["max"] <= 0xF1FF:
        gaps.append("UDS data identifiers are limited to the standardized F1xx range; none is manufacturer-specific.")
    if set(s["pids_by_service"]) <= {"1"}:
        gaps.append("PID definitions exist for Mode 01 only; there are no manufacturer-specific parameter definitions.")
    return gaps


def _years(v):
    if v["year_from"] is None:
        return "-"
    end = "open" if v["open_ended"] else v["year_to"]
    return f"{v['year_from']}-{end}"


def render_markdown(s):
    """The report as Markdown. Deterministic: the same statistics always give the same text."""
    c = s["counts"]
    out = ["# Vehicle data coverage", "",
           "Generated by `python -m vehicle_db coverage` from the reviewed data in `data/vehicle-definitions/sources`. "
           "Do not edit by hand: a test fails when this file is out of date.", "",
           f"Data version: {s['data_version']}", "",
           "## Counts", "", "| Item | Count |", "| --- | --- |",
           f"| Manufacturers | {c['manufacturers']} |", f"| Vehicle models | {c['vehicle_models']} |",
           f"| Vehicle variants | {c['vehicle_variants']} |", f"| ECU definitions | {c['ecu_definitions']} |",
           f"| DTC definitions | {c['dtc_definitions']} |", f"| PID definitions | {c['pid_definitions']} |",
           f"| DID definitions | {c['did_definitions']} |", f"| Supported services | {c['supported_services']} |",
           f"| Data sources | {c['data_sources']} |", "",
           "## Vehicles", "", "| Manufacturer | Models | Variants | Model years | Engine known | Confirmed |",
           "| --- | --- | --- | --- | --- | --- |"]
    for v in s["vehicles"]:
        out.append(f"| {v['make']} | {v['models']} | {v['variants']} | {_years(v)} | {v['engines_known']} | {v['confirmed']} |")
    d = s["dtcs"]
    out += ["", "Confirmed = the source is cross-checked or verified and the engine is known (the `confirmed_only` filter).", "",
            "## Trouble codes", "", f"- Total: {d['total']} ({d['generic']} generic, {d['oem_specific']} flagged OEM-specific)",
            f"- From cross-checked or verified sources: {d['confirmed']}", "",
            "| System | Definitions | Confirmed generic |", "| --- | --- | --- |"]
    for system, label in SYSTEMS.items():
        out.append(f"| {system} ({label}) | {d['by_system'][system]['total']} | {d['by_system'][system]['generic_confirmed']} |")
    out += ["", "## Parameters, identifiers and services", ""]
    for service, n in s["pids_by_service"].items():
        out.append(f"- Mode {service} PIDs: {n}")
    out.append(f"- Data identifiers: {s['dids']['total']}")
    for family, risks in sorted(s["services"].items()):
        out.append(f"- {family} services: " + ", ".join(f"{risks[k]} {k}" for k in RISKS))
    out += ["", "## ECUs", ""]
    for e in s["ecus"]["generic"]:
        out.append(f"- {e['name']}: {e['protocol']}, tx {e['tx_id'] or '-'}, rx {e['rx_id'] or '-'}")
    out.append(f"- Variant-specific ECU definitions: {s['ecus']['variant_specific']}")
    out += ["", "## Sources", "", "| Key | Verification | Retrieved | Name |", "| --- | --- | --- | --- |"]
    for x in s["sources"]:
        out.append(f"| {x['key']} | {x['verification']} | {x['retrieved_at'] or '-'} | {x['name']} |")
    out += ["", "## Gaps", ""]
    out += [f"- {g}" for g in s["gaps"]] or ["- None found by the checks in `coverage.py`."]
    out += ["", "## Limits of this report", "",
            "- This is data coverage, not compatibility. A vehicle listed here has engine data from its source; it does not "
            "mean the application was tested with that vehicle or with any VCI.",
            "- Sample data (`data/vehicle-definitions/samples`, `sample_unverified`) is never part of these numbers.",
            "- Counts are taken from the database; nothing is compared with industry totals.", ""]
    return "\n".join(out)
