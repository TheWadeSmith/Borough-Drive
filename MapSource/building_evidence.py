"""Optional CC0 Wikidata facts attached to an OSM building by identity and position."""
import json
import re
from urllib.parse import urlencode
from urllib.request import Request, urlopen

from shapely.geometry import Point
from shapely.strtree import STRtree


def entities(ids, props):
    params = dict(action="wbgetentities", ids="|".join(ids), props=props, languages="en", format="json")
    request = Request("https://www.wikidata.org/w/api.php?" + urlencode(params),
                      headers={"User-Agent": "BoroughDrive/1.15 (architectural area generator)"})
    with urlopen(request, timeout=9) as response:
        return json.load(response)["entities"]


def values(claims, key):
    items = [s for s in claims.get(key, []) if s["rank"] != "deprecated"
             and s.get("mainsnak", {}).get("snaktype") == "value" and "P582" not in s.get("qualifiers", {})]
    preferred = [s for s in items if s["rank"] == "preferred"]
    return [s["mainsnak"]["datavalue"]["value"] for s in preferred or items]


def common(values):
    return values[0] if values and all(v == values[0] for v in values) else None


def quantity(claims, prop, units, maximum):
    quantities = []
    for claim in values(claims, prop):
        unit = claim["unit"].split("/")[-1]
        if unit in units:
            value = float(claim["amount"]) * units[unit]
            if 0 < value <= maximum:
                quantities.append(round(value, 2))
    return common(quantities)


def acquire(source, root):
    ids = set()
    for el in root:
        if el.tag not in ("way", "relation"):
            continue
        tags = {t.get("k"): t.get("v") for t in el.findall("tag")}
        if tags.get("building") and re.fullmatch(r"Q[1-9][0-9]*", tags.get("wikidata", "")):
            ids.add(tags["wikidata"])
    path = source / "building-evidence.json"
    cache = json.loads(path.read_text(encoding="utf8")) if path.exists() else {}
    pending = sorted(ids.difference(cache))
    for i in range(0, len(pending), 30):
        batch = pending[i:i + 30]
        try:
            records = entities(batch, "claims")
            for key in batch:
                claims = records.get(key, {}).get("claims", {})
                loc = common(values(claims, "P625"))
                cache[key] = {}
                if not loc or not loc["globe"].endswith("/Q2") or not any(p in claims for p in ("P149","P84","P1216","P1101")):
                    continue
                row = {"lon": loc["longitude"], "lat": loc["latitude"]}
                style = common(values(claims, "P149"))
                if style:
                    row["styleID"] = style["id"]
                for name, value in (("levels", quantity(claims,"P1101",{"1":1},180)),
                                    ("height", quantity(claims,"P2048",{"Q11573":1,"Q3710":.3048},850)),
                                    ("listing", common(values(claims,"P1216")))):
                    if value:
                        row[name] = value
                cache[key] = row
        except (OSError, ValueError, KeyError) as exc:
            print("Wikidata enrichment unavailable:", exc, flush=True)
            break
    style_ids = sorted({r["styleID"] for r in cache.values() if r.get("styleID") and not r.get("style")})
    for i in range(0, len(style_ids), 40):
        try:
            labels = entities(style_ids[i:i+40], "labels")
            for row in cache.values():
                label = labels.get(row.get("styleID"), {}).get("labels", {}).get("en")
                if label:
                    row["style"] = label["value"]
        except (OSError, ValueError, KeyError):
            break
    if cache:
        path.write_text(json.dumps(cache,sort_keys=True), encoding="utf8")


def matched(cache, tags, poly, origin, scale):
    row = cache.get(tags.get("wikidata"))
    if not row:
        return {}
    point = Point((row["lon"]-origin[0])*scale[0], (row["lat"]-origin[1])*scale[1])
    return row if poly.distance(point) <= 4 else {}


# Architectural profiles are reusable across area names and extents.
LOWER_REGENT = {"1274510", "1274532"}
QUADRANT = "1235117"
LISTINGS = {"way/153661783":"1274510", "way/290321023":"1274532", "way/183994034":"1235117"}


def physical_buildings(buildings):
    """A mapped indoor tenant can carry building=yes inside a full-height shell.

    Keep the tenant in the original OSM POI/address index, but do not extrude a
    second building on top of its host.
    """
    tree=STRtree([p for _,_,p in buildings])
    kept=[]
    for i,item in enumerate(buildings):
        key,t,p=item
        tenant=("level" in t or "indoor" in t) and any(t.get(k) for k in ("shop","amenity","tourism","office","indoor"))
        if tenant and any(j!=i and buildings[j][2].area>p.area*1.02 and
                          buildings[j][2].intersection(p).area>=p.area*.985 for j in tree.query(p)):
            continue
        kept.append(item)
    return kept
