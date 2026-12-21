import contextlib, io, json, os, sys, tempfile, unittest
from pathlib import Path
sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
from vehicle_db import *
from vehicle_db.coverage import collect, render_markdown
from vehicle_db.cli import main

def seeded():
    c = connect(); init_db(c); load_seed(c); return c

def run(*argv):
    out, err = io.StringIO(), io.StringIO()
    with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
        code = main(list(argv))
    return code, out.getvalue(), err.getvalue()

EXTRA = {"sources": [{"key": "t", "name": "t", "license": "CC0", "verification": "sample_unverified"}],
         "manufacturers": [{"name": "Mazda", "source": "t", "models": [{"name": "3", "source": "t", "variants": [
             {"year_from": 2019, "engine_code": "PE-VPS", "market": "EU", "source": "t",
              "ecus": [{"name": "Engine ECU", "protocol": "ISO15765-4 CAN 11bit 500k", "tx_id": "7E0", "rx_id": "7E8", "source": "t"}]},
             {"year_from": 2020, "source": "t"}]}]}]}

class Collect(unittest.TestCase):
    def test_counts_agree_with_the_database(self):
        c = seeded(); s = collect(c)
        for table, n in s["counts"].items():
            self.assertEqual(n, c.execute(f"SELECT COUNT(*) FROM {table}").fetchone()[0], table)
        self.assertEqual(sum(v["variants"] for v in s["vehicles"]), s["counts"]["vehicle_variants"])
        self.assertEqual(sum(v["models"] for v in s["vehicles"]), s["counts"]["vehicle_models"])
        self.assertEqual(sum(s["sources_by_verification"].values()), s["counts"]["data_sources"])

    def test_confirmed_numbers_follow_the_confirmed_only_filters(self):
        c = seeded(); s = collect(c)
        self.assertEqual(s["dtcs"]["confirmed"], len(list_dtcs(c, confirmed_only=True)))
        self.assertEqual(s["dtcs"]["total"], len(list_dtcs(c)))
        self.assertEqual(sum(v["confirmed"] for v in s["vehicles"]), len(search_vehicles(c, confirmed_only=True)))

    def test_bundled_data_has_the_documented_shape(self):
        s = collect(seeded())
        self.assertEqual([v["make"] for v in s["vehicles"]], ["Ford", "Honda", "Hyundai", "Nissan", "Toyota", "Volkswagen"])
        self.assertEqual(s["dtcs"]["generic"], 24)
        self.assertEqual(s["dtcs"]["by_system"]["B"]["generic_confirmed"], 0)
        self.assertEqual(s["dtcs"]["by_system"]["P"]["generic_confirmed"], 22)
        self.assertEqual(s["ecus"]["variant_specific"], 0)
        self.assertEqual(s["services"]["OBD"], {"read": 7, "write": 1, "actuate": 1})
        self.assertEqual(s["services"]["UDS"], {"read": 3, "write": 6, "actuate": 2})

    def test_gaps_name_what_is_missing(self):
        gaps = "\n".join(collect(seeded())["gaps"])
        for text in ("No ECU definitions specific to a vehicle variant", "No confirmed generic DTC for system B",
                     "No confirmed generic DTC for system C", "UNCHECKED in their notes: dtc-b0001, dtc-c0035",
                     "conflict between references: hyundai-elantra-ad", "no market recorded",
                     "Mode 01 only"):
            self.assertIn(text, gaps)
        self.assertNotIn("system P", gaps)

    def test_gaps_react_to_new_data_and_samples_never_count_as_confirmed(self):
        c = seeded(); import_payload(c, EXTRA); s = collect(c)
        mazda = next(v for v in s["vehicles"] if v["make"] == "Mazda")
        self.assertEqual((mazda["variants"], mazda["engines_known"], mazda["engines_unavailable"], mazda["confirmed"]), (2, 1, 1, 0))
        gaps = "\n".join(s["gaps"])
        self.assertNotIn("No ECU definitions specific to a vehicle variant", gaps)
        self.assertIn("1 vehicle variant(s) have no engine data", gaps)
        self.assertEqual(s["ecus"]["variant_specific"], 1)

    def test_empty_database_reports_without_failing(self):
        c = connect(); init_db(c); s = collect(c)
        self.assertEqual(s["counts"]["dtc_definitions"], 0)
        self.assertIn("No confirmed generic DTC for system P", "\n".join(s["gaps"]))
        self.assertIn("# Vehicle data coverage", render_markdown(s))

class Render(unittest.TestCase):
    def test_markdown_is_deterministic_and_complete(self):
        a, b = render_markdown(collect(seeded())), render_markdown(collect(seeded()))
        self.assertEqual(a, b)
        for heading in ("## Counts", "## Vehicles", "## Trouble codes", "## Sources", "## Gaps", "## Limits of this report"):
            self.assertIn(heading, a)
        self.assertIn("| Manufacturers | 6 |", a)
        self.assertIn("not compatibility", a)

    def test_committed_report_is_current(self):
        path = Path(__file__).resolve().parents[3] / "docs" / "vehicle-data" / "COVERAGE.md"
        self.assertTrue(path.exists(), "docs/vehicle-data/COVERAGE.md is missing")
        expected = render_markdown(collect(seeded()))
        self.assertEqual(path.read_text(encoding="utf-8").replace("\r\n", "\n").rstrip("\n"), expected.rstrip("\n"),
                         "COVERAGE.md is out of date. Regenerate: python -m vehicle_db coverage -o docs/vehicle-data/COVERAGE.md")

class Cli(unittest.TestCase):
    def test_markdown_to_stdout_by_default(self):
        code, out, _ = run("coverage"); self.assertEqual(code, 0); self.assertTrue(out.startswith("# Vehicle data coverage"))

    def test_json_format(self):
        code, out, _ = run("coverage", "--format", "json"); self.assertEqual(code, 0)
        self.assertEqual(json.loads(out)["counts"]["manufacturers"], 6)

    def test_out_file_and_existing_database(self):
        with tempfile.TemporaryDirectory() as d:
            db, report = os.path.join(d, "v.db"), os.path.join(d, "r.md")
            run("init", "--db", db, "--no-seed")
            code, out, _ = run("coverage", "--db", db, "-o", report)
            self.assertEqual(code, 0); self.assertEqual(json.loads(out)["written"], report)
            text = Path(report).read_text(encoding="utf-8")
            self.assertIn("| Manufacturers | 0 |", text)     # an empty database is reported as empty, not replaced by the seed

if __name__ == "__main__": unittest.main()
