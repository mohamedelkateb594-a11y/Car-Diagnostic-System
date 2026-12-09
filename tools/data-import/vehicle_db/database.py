import json, os, sqlite3
from pathlib import Path

SCHEMA_VERSION = "2"

def defs_dir():
    """Repository data folder (data/vehicle-definitions). Override with the VEHICLE_DEFS_DIR environment variable."""
    env = os.environ.get("VEHICLE_DEFS_DIR")
    return Path(env) if env else Path(__file__).resolve().parents[3] / "data" / "vehicle-definitions"

def schema_path(): return defs_dir() / "schemas" / "vehicle-definitions.sql"
def seed_dir(): return defs_dir() / "sources"

def connect(path=":memory:"):
    conn = sqlite3.connect(path)
    conn.row_factory = sqlite3.Row
    conn.execute("PRAGMA foreign_keys = ON")
    return conn

def _has_table(conn, name):
    return conn.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name=?", (name,)).fetchone() is not None

def _migrate_v1_to_v2(conn):
    """v1 -> v2: nullable engine_code + engine_status, 'official' verification level. Rebuilds two tables in one
    transaction (rows and ids are preserved); foreign keys in other tables keep pointing at the same table names."""
    if not _has_table(conn, "schema_meta"): return
    row = conn.execute("SELECT value FROM schema_meta WHERE key='schema_version'").fetchone()
    if row is None or int(row[0]) >= 2: return
    if not (_has_table(conn, "data_sources") and _has_table(conn, "vehicle_variants")):
        conn.execute("UPDATE schema_meta SET value='2' WHERE key='schema_version'"); conn.commit(); return
    conn.commit()
    conn.execute("PRAGMA foreign_keys = OFF")
    conn.execute("PRAGMA legacy_alter_table = ON")
    script = ("BEGIN;"
        "DROP INDEX IF EXISTS ix_variant_year; DROP INDEX IF EXISTS ix_variant_engine;"
        "ALTER TABLE data_sources RENAME TO data_sources__v1;"
        "ALTER TABLE vehicle_variants RENAME TO vehicle_variants__v1;"
        + schema_path().read_text(encoding="utf-8") +
        "INSERT INTO data_sources (id,key,name,url,license,license_url,retrieved_at,verification,notes) "
        "SELECT id,key,name,url,license,license_url,retrieved_at,verification,notes FROM data_sources__v1;"
        "INSERT INTO vehicle_variants (id,model_id,year_from,year_to,engine_code,engine_desc,displacement_cc,fuel,market,source_id) "
        "SELECT id,model_id,year_from,year_to,engine_code,engine_desc,displacement_cc,fuel,market,source_id FROM vehicle_variants__v1;"
        "DROP TABLE data_sources__v1; DROP TABLE vehicle_variants__v1;"
        "UPDATE schema_meta SET value='2' WHERE key='schema_version';"
        "COMMIT;")
    try:
        conn.executescript(script)
    except Exception:
        conn.rollback(); raise
    finally:
        conn.execute("PRAGMA legacy_alter_table = OFF")
        conn.execute("PRAGMA foreign_keys = ON")

def init_db(conn):
    _migrate_v1_to_v2(conn)
    conn.executescript(schema_path().read_text(encoding="utf-8"))
    conn.execute("INSERT OR IGNORE INTO schema_meta VALUES ('schema_version', ?)", (SCHEMA_VERSION,))
    conn.execute("INSERT OR IGNORE INTO schema_meta VALUES ('data_version', '0')")
    conn.commit()
    return conn

def load_seed(conn, on_conflict="update"):
    """Load every reviewed dataset in data/vehicle-definitions/sources/*.json (sorted, idempotent). Returns summed import stats."""
    from .importer import import_payload
    total = {}
    for f in sorted(seed_dir().glob("*.json")):
        for k, v in import_payload(conn, json.loads(f.read_text(encoding="utf-8")), on_conflict=on_conflict).items():
            total[k] = total.get(k, 0) + v
    return total
