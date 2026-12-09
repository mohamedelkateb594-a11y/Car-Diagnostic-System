import json, os, sqlite3, sys, tempfile, unittest, urllib.error
from unittest import mock
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from vehicle_db import *
from vehicle_db import vpic
from vehicle_db.cli import main
from test_tools import run

HERE = os.path.dirname(os.path.abspath(__file__))

# REAL data: GetModelsForMakeYear/make/honda/modelyear/2015 fetched from vpic.nhtsa.dot.gov on 2026-11-28
# (62 results; 12 kept here, Count left as returned). Other years below are SYNTHETIC test data, not seed data.
REAL_HONDA_2015 = {"Count": 62, "Message": "Results returned successfully", "SearchCriteria": "Make:honda | ModelYear:2015", "Results": [
    {"Make_ID": 474, "Make_Name": "HONDA", "Model_ID": i, "Model_Name": n} for i, n in (
        (1861, "Accord"), (1863, "Civic"), (1864, "Pilot"), (1865, "CR-V"), (1866, "Ridgeline"), (1869, "Odyssey"), (2127, "Fit"),
        (2128, "CR-Z"), (3235, "CB1100"), (3249, "Gold Wing"), (9173, "Crosstour"), (38060, "Rebel 250"))]}

def synth(year, names, make="HONDA"):
    return {"Count": len(names), "Message": "Results returned successfully", "SearchCriteria": f"Make:{make.lower()} | ModelYear:{year}",
            "Results": [{"Make_ID": 474, "Make_Name": make, "Model_ID": 1, "Model_Name": n} for n in names]}

def fresh():
    c = connect(); init_db(c); load_seed(c); return c

class Convert(unittest.TestCase):
    def test_parse_real_response(self):
        p = vpic.parse_models_response(REAL_HONDA_2015)
        self.assertEqual(p["year"], 2015); self.assertEqual(len(p["rows"]), 12); self.assertIn(("HONDA", "Civic"), p["rows"])
    def test_payload_valid_and_marks_engine_unavailable(self):
        pl = vpic.build_payload([REAL_HONDA_2015], "2026-11-28")
        self.assertEqual(validate_payload(pl), [])
        src = pl["sources"][0]
        self.assertEqual((src["verification"], src["retrieved_at"], src["key"]), ("official", "2026-11-28", "nhtsa-vpic-20261128"))
        self.assertIn("rate controlled", src["license"]); self.assertIn("not global", src["notes"]); self.assertTrue(src["url"])
        for m in pl["manufacturers"]:
            for mo in m["models"]:
                for v in mo["variants"]: self.assertIsNone(v["engine_code"]); self.assertEqual(v["market"], "US")
    def test_year_runs_are_contiguous_only(self):
        pl = vpic.build_payload([synth(y, ["Civic"]) for y in (2015, 2016, 2018)], "2026-11-28")
        v = pl["manufacturers"][0]["models"][0]["variants"]
        self.assertEqual([(x["year_from"], x["year_to"]) for x in v], [(2015, 2016), (2018, 2018)])
    def test_merges_make_and_model_case_and_order_independent(self):
        a = vpic.build_payload([synth(2016, ["Civic"]), synth(2015, ["CIVIC", "Fit"])], "2026-11-28")
        self.assertEqual(len(a["manufacturers"]), 1); self.assertEqual(len(a["manufacturers"][0]["models"]), 2)
        civic = [m for m in a["manufacturers"][0]["models"] if m["name"].lower() == "civic"][0]
        self.assertEqual([(x["year_from"], x["year_to"]) for x in civic["variants"]], [(2015, 2016)])
    def test_format_errors(self):
        for bad in ({}, {"Results": "x"}, {"Results": [{"Make_Name": "A"}], "SearchCriteria": "ModelYear:2015"}, {"Results": [], "SearchCriteria": "no year"}):
            with self.assertRaises(vpic.VpicFormatError): vpic.parse_models_response(bad)
        with self.assertRaises(vpic.VpicFormatError): vpic.build_payload([synth(2015, [])], "2026-11-28")   # nothing to import

class ImportIntoDb(unittest.TestCase):
    def setUp(self):
        self.c = fresh(); self.before = search_vehicles(self.c, limit=1000)
        self.pl = vpic.build_payload([REAL_HONDA_2015, synth(2016, ["Civic", "Accord"])], "2026-11-28")
    def test_import_null_engine_and_provenance(self):
        stats = import_payload(self.c, self.pl); self.assertGreater(stats["variants"], 0)
        rows = [r for r in search_vehicles(self.c, make="honda", model="civic", limit=100) if r["source_key"] == "nhtsa-vpic-20261128"]
        self.assertEqual(len(rows), 1); r = rows[0]
        self.assertIsNone(r["engine_code"]); self.assertEqual(r["engine_status"], "unavailable_from_source")
        self.assertEqual((r["year_from"], r["year_to"], r["market"], r["verification"]), (2015, 2016, "US", "official"))
        self.assertEqual((r["source_name"], r["retrieved_at"]), (vpic.SOURCE_NAME, "2026-11-28"))
        self.assertIn("public information", r["license"]); self.assertTrue(r["source_url"].startswith("https://vpic.nhtsa.dot.gov"))
        self.assertEqual(self.c.execute("SELECT COUNT(*) FROM vehicle_variants WHERE engine_code = 'UNKNOWN'").fetchone()[0], 0)
    def test_not_counted_as_confirmed(self):
        import_payload(self.c, self.pl)
        conf = search_vehicles(self.c, limit=1000, confirmed_only=True)
        self.assertEqual(len(conf), len(self.before)); self.assertTrue(all(r["engine_status"] == "known" for r in conf))
        self.assertEqual(sorted(r["variant_id"] for r in search_vehicles(self.c, limit=1000)) >= sorted(r["variant_id"] for r in self.before), True)
    def test_existing_curated_data_and_provenance_untouched(self):
        import_payload(self.c, self.pl)
        self.assertEqual(self.c.execute("SELECT COUNT(*) FROM manufacturers WHERE name='Honda'").fetchone()[0], 1)   # HONDA merged (NOCASE)
        m = self.c.execute("SELECT m.name, m.country, s.key FROM manufacturers m JOIN data_sources s ON s.id=m.source_id WHERE m.name='Honda'").fetchone()
        self.assertEqual((m["name"], m["country"], m["key"]), ("Honda", "JP", "honda-civic-fc"))
        fc = search_vehicles(self.c, make="honda", engine="L15B7")
        self.assertEqual(len(fc), 1); self.assertEqual((fc[0]["source_key"], fc[0]["engine_status"], fc[0]["verification"]), ("honda-civic-fc", "known", "cross_checked"))
    def test_reimport_is_idempotent(self):
        import_payload(self.c, self.pl); again = import_payload(self.c, self.pl)
        self.assertTrue(all(v == 0 for v in again.values()), again)
    def test_update_package_path_works(self):
        apply_update_package(self.c, build_update_package(self.pl, 1))
        self.assertTrue(any(r["engine_status"] == "unavailable_from_source" for r in search_vehicles(self.c, make="honda", limit=100)))
    def test_db_rejects_placeholder_state_mismatch(self):
        mid = self.c.execute("SELECT id FROM vehicle_models LIMIT 1").fetchone()[0]; sid = self.c.execute("SELECT id FROM data_sources LIMIT 1").fetchone()[0]
        with self.assertRaises(sqlite3.IntegrityError):
            self.c.execute("INSERT INTO vehicle_variants (model_id,year_from,engine_code,engine_status,source_id) VALUES (?,?,NULL,'known',?)", (mid, 2020, sid))
        with self.assertRaises(sqlite3.IntegrityError):
            self.c.execute("INSERT INTO vehicle_variants (model_id,year_from,engine_code,engine_status,source_id) VALUES (?,?,'X','unavailable_from_source',?)", (mid, 2020, sid))
    def test_old_payload_contract_still_valid(self):
        bad = {"sources": [{"key": "t", "name": "t", "license": "x", "verification": "sample_unverified"}],
               "manufacturers": [{"name": "A", "source": "t", "models": [{"name": "B", "source": "t", "variants": [
                   {"year_from": 2020, "engine_code": "", "source": "t"}]}]}]}
        self.assertTrue(any("invalid engine_code" in e for e in validate_payload(bad)))   # empty string is not 'unknown'; use null

class Fetch(unittest.TestCase):
    def test_url(self):
        self.assertEqual(vpic.models_url("Land Rover", 2015, "car"),
            "https://vpic.nhtsa.dot.gov/api/vehicles/GetModelsForMakeYear/make/Land%20Rover/modelyear/2015/vehicletype/car?format=json")
    def test_retry_then_success(self):
        calls = []
        def opener(url, timeout):
            calls.append(url)
            if len(calls) < 3: raise urllib.error.HTTPError(url, 429, "slow down", {}, None)
            return json.dumps(REAL_HONDA_2015).encode()
        d = vpic.fetch_models("honda", 2015, opener=opener, sleep=lambda s: None)
        self.assertEqual(len(calls), 3); self.assertEqual(d["Count"], 62)
    def test_gives_up_and_does_not_retry_client_errors(self):
        n = []
        def opener(url, timeout): n.append(1); raise urllib.error.HTTPError(url, 404, "nf", {}, None)
        with self.assertRaises(vpic.VpicFetchError): vpic.fetch_models("x", 2015, opener=opener, sleep=lambda s: None)
        self.assertEqual(len(n), 1)
        n.clear()
        def opener2(url, timeout): n.append(1); raise urllib.error.URLError("down")
        with self.assertRaises(vpic.VpicFetchError): vpic.fetch_models("x", 2015, opener=opener2, retries=3, sleep=lambda s: None)
        self.assertEqual(len(n), 3)

class VpicCli(unittest.TestCase):
    def setUp(self): self.d = tempfile.TemporaryDirectory()
    def tearDown(self): self.d.cleanup()
    def w(self, name, obj):
        p = os.path.join(self.d.name, name)
        with open(p, "w", encoding="utf-8") as f: json.dump(obj, f)
        return p
    def test_convert_validate_import_flow(self):
        out, db = os.path.join(self.d.name, "p.json"), os.path.join(self.d.name, "v.db")
        code, res, _ = run("vpic-convert", self.w("a.json", REAL_HONDA_2015), self.w("b.json", synth(2016, ["Civic"])), "--retrieved-at", "2026-11-28", "--out", out)
        self.assertEqual((code, res["errors"], res["makes"]), (0, [], 1))
        self.assertEqual(run("validate", out)[0], 0)
        run("init", "--db", db); self.assertEqual(run("import", "--db", db, out)[0], 0)
        rows = run("search", "--db", db, "--make", "honda", "--model", "civic")[1]
        self.assertTrue(any(r["engine_status"] == "unavailable_from_source" for r in rows))
        self.assertEqual([r for r in run("search", "--db", db, "--make", "honda", "--confirmed-only")[1] if r["engine_status"] != "known"], [])
    def test_convert_bad_file_is_clean_error(self):
        code, _, err = run("vpic-convert", self.w("x.json", {"nope": 1}), "--out", os.path.join(self.d.name, "o.json"))
        self.assertEqual(code, 2); self.assertIn("error:", err)
    def test_fetch_command_with_mocked_network(self):
        out, raw = os.path.join(self.d.name, "p.json"), os.path.join(self.d.name, "raw")
        with mock.patch("vehicle_db.vpic.fetch_models", side_effect=lambda mk, y, vt=None: synth(y, ["Civic"], mk.upper())) as f, mock.patch("time.sleep"):
            code, res, _ = run("vpic-fetch", "--make", "honda", "toyota", "--years", "2015-2016", "--retrieved-at", "2026-11-28", "--out", out, "--save-raw", raw, "--delay", "0")
        self.assertEqual((code, f.call_count, res["makes"], res["errors"]), (0, 4, 2, []))
        self.assertEqual(len(os.listdir(raw)), 4)

class MigrationV1(unittest.TestCase):
    def test_v1_database_is_upgraded_in_place(self):
        with tempfile.TemporaryDirectory() as d:
            path = os.path.join(d, "old.db"); c = sqlite3.connect(path)
            with open(os.path.join(HERE, "fixtures", "schema_v1.sql"), encoding="utf-8") as f: c.executescript(f.read())
            c.execute("INSERT INTO schema_meta VALUES ('schema_version','1')"); c.execute("INSERT INTO schema_meta VALUES ('data_version','4')")
            c.execute("INSERT INTO data_sources (id,key,name,license,verification) VALUES (7,'s','S','CC0','sample_unverified')")
            c.execute("INSERT INTO manufacturers (id,name,source_id) VALUES (1,'Kia',7)")
            c.execute("INSERT INTO vehicle_models (id,manufacturer_id,name,source_id) VALUES (1,1,'Rio',7)")
            c.execute("INSERT INTO vehicle_variants (id,model_id,year_from,engine_code,source_id) VALUES (5,1,2018,'G4LC',7)")
            c.execute("INSERT INTO ecu_definitions (variant_id,name,protocol,source_id) VALUES (5,'ECU','CAN',7)")
            c.commit(); c.close()
            c = connect(path); init_db(c)
            self.assertEqual(c.execute("SELECT value FROM schema_meta WHERE key='schema_version'").fetchone()[0], "2")
            self.assertEqual(c.execute("SELECT value FROM schema_meta WHERE key='data_version'").fetchone()[0], "4")
            r = search_vehicles(c, make="kia")[0]
            self.assertEqual((r["variant_id"], r["engine_code"], r["engine_status"], r["source_key"]), (5, "G4LC", "known", "s"))
            self.assertEqual(c.execute("PRAGMA foreign_key_check").fetchall(), [])
            self.assertEqual(c.execute("SELECT COUNT(*) FROM ecu_definitions WHERE variant_id=5").fetchone()[0], 1)
            load_seed(c); import_payload(c, vpic.build_payload([REAL_HONDA_2015], "2026-11-28"))      # new features work after upgrade
            self.assertEqual(c.execute("SELECT COUNT(*) FROM data_sources WHERE verification='official'").fetchone()[0], 1)
            init_db(c); init_db(c)   # idempotent
            self.assertEqual(c.execute("PRAGMA foreign_key_check").fetchall(), [])

if __name__ == "__main__": unittest.main()
