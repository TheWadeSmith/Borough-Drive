"""NYC preservation records joined to an individual shell, including buildings without a mapped BIN."""
from datetime import datetime, timezone
import json
import re
from urllib.parse import urlencode

from shapely import affinity
from shapely.geometry import shape
from shapely.strtree import STRtree

from area_downloads import ServiceError, cache_entry, cached, fetch, save_cache

INVENTORY = "https://data.cityofnewyork.us/resource/gpmc-yuvp.json"
PERMITS = "https://data.cityofnewyork.us/resource/dpm2-m9mq.json"
DISTRICTS = "https://data.cityofnewyork.us/resource/skyk-mpzq.json"


def alterations(row):
    address = row.get("des_addres","")
    # One designation can cover a row. A numbered range does not identify
    # which shell underwent an unqualified alteration.
    addresses = re.split(r"\baka\b", address.lower())
    numbers = set()
    for item in addresses:
        match = re.match(r"\s*(\d+)\s+[a-z]", item)
        if not match:
            return {}
        numbers.add(int(match[1]))
    result = {}
    applies = bool(numbers)
    secondary = (row.get("style_sec") or "").strip()
    if secondary.casefold() in {"0", "not determined", "unknown", "none"}:
        secondary = ""
    for sentence in re.split(r"(?<=[.!?])\s+(?=[A-Z])",row.get("notes","")):
        note = sentence.lower()
        scopes = re.findall(r"\bnos?\.?\s*(\d+(?:\s*(?:[-–,&]|and)\s*\d+)*)",note)
        if scopes:
            # A group or range can describe different alterations at its ends.
            # Only attach an independently scoped statement about this shell.
            scopes = [int(v) for group in scopes for v in re.findall(r"\d+",group)]
            applies = len(set(scopes))==1 and scopes[0] in numbers
        if not applies or re.search(r"\b(?:not|possibly|may have|originally proposed)\b",note):
            continue
        if re.search(r"\b(?:stoop|stoops)\s+(?:was |were |has been |had been )?removed\b",note):
            result["stoop"]="removed"
        if re.search(r"\bmansard roof\s+(?:was |has been )?added\b",note):
            result["roof"]="mansard"
        if re.search(r"\b(?:oriel|bay window)\s+(?:was |has been )?added\b",note):
            result["bay"]="projecting"
        if secondary and secondary.casefold() in note and "added" in note:
            result["laterStyle"] = secondary
    return result


def rows(endpoint, params):
    url = endpoint + "?" + urlencode(params)
    entry = cache_entry(url)
    hit = cached(entry, 30)
    if hit:
        return json.loads(hit[0]), hit[1].get("retrieved", "")
    raw = fetch(url, 12_000_000, 8, lambda _: None)
    result = json.loads(raw)
    if not isinstance(result, list):
        raise ValueError("Unexpected city inventory response")
    date = datetime.now(timezone.utc).date().isoformat()
    save_cache(entry, raw, {"url": url, "retrieved": date})
    return result, date


class PreservationIndex:
    def __init__(self, origin, scale, bounds):
        self.records, geometries = [], []
        self.permits = {}
        self.by_bin = {}
        self.designations = {}
        self.coverage = []
        x, y = origin
        if -74.26 < x < -73.70 and 40.49 < y < 40.92:
            w, s, e, n = [round(o + v / k, 5) for o, v, k in zip((x,y,x,y), bounds, scale*2)]
            try:
                items, self.retrieved = rows(INVENTORY, {
                    "$where": f"intersects(the_geom,'POLYGON (({w} {s},{e} {s},{e} {n},{w} {n},{w} {s}))')",
                    "$select": "bin,bbl,des_addres,the_geom,date_combo,date_low,date_high,style_prim,style_sec,mat_prim,mat_sec,build_type,use_orig,alt_date_1,alt_date_2,hist_dist,notes",
                    "$order": "bin", "$limit": 6000})
                for r in items:
                    geom = shape(r["the_geom"])
                    if not geom.is_valid or geom.is_empty:
                        continue
                    poly = affinity.scale(affinity.translate(geom, -x, -y), *scale, origin=(0,0))
                    self.by_bin.setdefault(r.get("bin"), []).append(len(geometries))
                    geometries.append(poly)
                    self.records.append(r)
                self.coverage.append(dict(source=INVENTORY, records=len(items), retrieved=self.retrieved))
            except (OSError, ValueError, KeyError, ServiceError) as exc:
                self.coverage.append(dict(source=INVENTORY, unavailable=str(exc)[:140]))
            if self.records:
                try:
                    entries,date=rows(DISTRICTS,{"$where":f"intersects(the_geom,'POLYGON (({w} {s},{e} {s},{e} {n},{w} {n},{w} {s}))')",
                        "$select":"area_name,desdate,lp_number","$order":"desdate","$limit":200})
                    for item in entries:
                        self.designations.setdefault(item.get("area_name"),set()).add(item.get("desdate","")[:10])
                    self.coverage.append(dict(source=DISTRICTS,records=len(entries),retrieved=date))
                except (OSError, ValueError, KeyError, ServiceError) as exc:
                    self.coverage.append(dict(source=DISTRICTS,unavailable=str(exc)[:140]))
                try:
                    items, date = rows(PERMITS, {
                        "$where": f"latitude between {s} and {n} and longitude between {w} and {e} and issue_date is not null",
                        "$select": "borough,block,lot,address,docket,issue_date,worktypes",
                        "$order": "issue_date DESC,docket", "$limit": 4000})
                    for r in items:
                        key = (r.get("borough"),r.get("block","").lstrip("0"),r.get("lot","").lstrip("0"))
                        self.permits.setdefault(key, []).append(r)
                    self.coverage.append(dict(source=PERMITS, records=len(items), retrieved=date))
                except (OSError, ValueError, KeyError, ServiceError) as exc:
                    self.coverage.append(dict(source=PERMITS, unavailable=str(exc)[:140]))
        self.tree = STRtree(geometries)

    def match(self, tags, poly):
        hits = self.by_bin.get(tags.get("nycdoitt:bin"), [])
        if len(hits) == 1 and self.tree.geometries[hits[0]].intersects(poly):
            index, method = hits[0], "BIN and intersecting footprint"
        else:
            scores = []
            for i in self.tree.query(poly, predicate="intersects"):
                other = self.tree.geometries[i]
                overlap = other.intersection(poly).area
                scores.append((min(overlap/poly.area, overlap/other.area), i))
            scores.sort(reverse=True)
            if not scores or scores[0][0] < .72 or len(scores)>1 and scores[1][0]>.22:
                return {}
            index, method = scores[0][1], "unique reciprocal footprint overlap"
        row = self.records[index]
        record = {k:v for k,v in row.items() if k not in ("the_geom","notes") and v not in ("0","Not determined","")}
        record.update(source=INVENTORY, retrieved=self.retrieved, match=method)
        recorded=alterations(row)
        if recorded:record["alterations"]=recorded
        dates=self.designations.get(row.get("hist_dist"),set())
        if len(dates)==1:
            record["districtDesignated"]=next(iter(dates))
            record["designationSource"]=DISTRICTS
        bbl = row.get("bbl","")
        borough = {"1":"Manhattan","2":"Bronx","3":"Brooklyn","4":"Queens","5":"Staten Island"}.get(bbl[:1])
        normalize = lambda a: re.sub(r"[^A-Z0-9]", "", a.upper().replace("STREET","ST").replace("AVENUE","AVE"))
        if len(bbl)==10 and borough:
            for name in (borough,borough.upper(),{"Brooklyn":"BK","Manhattan":"MN","Bronx":"BX","Queens":"QN","Staten Island":"SI"}[borough]):
                permits=self.permits.get((name,bbl[1:6].lstrip("0"),bbl[6:].lstrip("0")),[])
                matches=[r for r in permits if normalize(r.get("address",""))==normalize(row.get("des_addres",""))]
                if matches:
                    record["issuedPermit"]={k:matches[0].get(k) for k in ("docket","issue_date","worktypes")}
                    record["issuedPermit"]["source"]=PERMITS
                    break
        return record
