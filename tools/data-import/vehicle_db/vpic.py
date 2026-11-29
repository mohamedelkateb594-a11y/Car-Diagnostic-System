"""NHTSA vPIC (Vehicle Product Information Catalog) -> import payload converter.

Source: GetModelsForMakeYear (make + model year -> model names). Produces a payload for the existing import_payload():
vehicles with engine_code = None (stored as NULL, engine_status 'unavailable_from_source'); this endpoint carries no engine data.
Pipeline: fetch (or saved responses) -> build_payload -> `python -m vehicle_db validate` -> `import`.
Other sources can be added the same way (any module that returns a payload with its own `sources` entry)."""
import json, re, time, urllib.error, urllib.parse, urllib.request

SOURCE_NAME = "NHTSA vPIC (Vehicle Product Information Catalog) API"
API_BASE = "https://vpic.nhtsa.dot.gov/api/vehicles"
DOCS_URL = "https://vpic.nhtsa.dot.gov/api/Home"
TERMS_URL = "https://www.nhtsa.gov/about-nhtsa/terms-use"
MARKET = "US"   # vPIC is populated from manufacturer submittals under the US VIN regulation (49 CFR 565); not a global catalogue

class VpicFormatError(ValueError): pass
class VpicFetchError(RuntimeError): pass

def models_url(make, year, vehicle_type=None):
    u = f"{API_BASE}/GetModelsForMakeYear/make/{urllib.parse.quote(str(make), safe='')}/modelyear/{int(year)}"
    if vehicle_type: u += f"/vehicletype/{urllib.parse.quote(str(vehicle_type), safe='')}"
    return u + "?format=json"

def _urlopen(url, timeout):
    req = urllib.request.Request(url, headers={"User-Agent": "vehicle_db/1.0 (local data import)", "Accept": "application/json"})
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return r.read()

def fetch_models(make, year, vehicle_type=None, opener=None, retries=3, backoff=2.0, timeout=30, sleep=time.sleep):
    """GET one make/year. Retries 429/5xx and network errors with backoff. `opener(url, timeout) -> bytes` is injectable for tests."""
    url, opener, last = models_url(make, year, vehicle_type), opener or _urlopen, None
    for attempt in range(retries):
        try:
            return json.loads(opener(url, timeout))
        except urllib.error.HTTPError as ex:
            last = ex
            if ex.code != 429 and not 500 <= ex.code < 600: break
        except (urllib.error.URLError, TimeoutError, json.JSONDecodeError) as ex:
            last = ex
        if attempt < retries - 1: sleep(backoff * (attempt + 1))
    raise VpicFetchError(f"vPIC request failed for {url}: {last}")

_YEAR_RE = re.compile(r"ModelYear:\s*(\d{4})")

def parse_models_response(doc, year=None):
    """-> {"year": int, "rows": [(make_name, model_name)]}. Year comes from SearchCriteria unless given."""
    if isinstance(doc, (bytes, str)): doc = json.loads(doc)
    if not isinstance(doc, dict) or not isinstance(doc.get("Results"), list):
        raise VpicFormatError("not a vPIC model list response (missing Results)")
    if year is None:
        m = _YEAR_RE.search(str(doc.get("SearchCriteria", "")))
        if not m: raise VpicFormatError("cannot determine model year (no ModelYear in SearchCriteria)")
        year = int(m.group(1))
    rows = []
    for r in doc["Results"]:
        mk, mo = (r or {}).get("Make_Name"), (r or {}).get("Model_Name")
        if not isinstance(mk, str) or not mk.strip() or not isinstance(mo, str) or not mo.strip():
            raise VpicFormatError(f"result without Make_Name/Model_Name: {r!r}")
        rows.append((mk.strip(), mo.strip()))
    return {"year": int(year), "rows": rows}

def _runs(years):
    out, ys = [], sorted(set(years))
    for y in ys:
        if out and y == out[-1][1] + 1: out[-1][1] = y
        else: out.append([y, y])
    return out

def build_payload(responses, retrieved_at, vehicle_type=None):
    """responses: iterable of raw/parsed vPIC responses (one per make+year). Years become contiguous runs per model;
    year_to is the last *queried* year, not a claim about the end of production."""
    makes, qyears = {}, set()
    for r in responses:
        p = r if isinstance(r, dict) and "rows" in r and "year" in r else parse_models_response(r)
        qyears.add(p["year"])
        for mk, mo in p["rows"]:
            mm = makes.setdefault(mk.upper(), {"name": mk, "models": {}})
            mm["models"].setdefault(mo.lower(), {"name": mo, "years": set()})["years"].add(p["year"])
    if not makes: raise VpicFormatError("no vehicles found in the given responses")
    key = "nhtsa-vpic-" + retrieved_at.replace("-", "")
    src = {"key": key, "name": SOURCE_NAME, "url": DOCS_URL,
           "license": f"US federal government public information; NHTSA Terms of Use ({TERMS_URL}) state it 'may be distributed or copied'; NHTSA disclaimer of liability applies; API access is rate controlled",
           "license_url": TERMS_URL, "retrieved_at": retrieved_at, "verification": "official",
           "notes": ("Single official source, not cross-checked. Dataset is populated from manufacturer submittals under 49 CFR 565 (US VIN rules), so coverage is US-oriented, not global; "
                     "market is labelled 'US' on that basis only. Endpoint: GetModelsForMakeYear (model names only): engine data is NOT provided, so engine_code is NULL and engine_status is 'unavailable_from_source'. "
                     f"Years are only the model years queried ({min(qyears)}-{max(qyears)}); gaps and range ends are not claims about production. "
                     + (f"Vehicle type filter: {vehicle_type}. " if vehicle_type else "No vehicle type filter: results can include motorcycles and ATVs. ")
                     + "Model names are vPIC's own; generation is blank, so a model may also exist as a hand-curated entry with a generation.")}
    mans = []
    for mk in sorted(makes):
        models = []
        for mkey in sorted(makes[mk]["models"]):
            m = makes[mk]["models"][mkey]
            models.append({"name": m["name"], "generation": "", "source": key,
                           "variants": [{"year_from": a, "year_to": b, "engine_code": None, "market": MARKET, "source": key} for a, b in _runs(m["years"])]})
        mans.append({"name": makes[mk]["name"], "source": key, "models": models})
    return {"sources": [src], "manufacturers": mans}
