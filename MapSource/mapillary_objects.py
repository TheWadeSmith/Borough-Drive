"""Street objects Mapillary's detectors located in street-level photographs.

Mapillary's public map-feature tiles give the positions it triangulated from many
photos for street lights, fire hydrants, benches, trash cans, bike racks, mailboxes
and utility poles. Where OpenStreetMap has no object of the same kind nearby, each
becomes an ordinary mapped node, so the same placement and clearance rules decide
whether and where it is built. Without a Mapillary token, tiles already in the area
download cache are still used; otherwise nothing changes.
"""
import json
import math
import os
from collections import Counter

TILE = "https://tiles.mapillary.com/maps/vtp/mly_map_feature_point/2/14/{x}/{y}"
ZOOM = 14
MAX_TILES = 16
FILE = "mapillary-objects.json"
SOURCE = "Mapillary map features (CC BY-SA 4.0)"
# Mapillary object class -> the OpenStreetMap tags the builder already understands.
KINDS = {
    "object--street-light": {"highway": "street_lamp"},
    "object--fire-hydrant": {"emergency": "fire_hydrant"},
    "object--bench": {"amenity": "bench"},
    "object--trash-can": {"amenity": "waste_basket"},
    "object--bike-rack": {"amenity": "bicycle_parking"},
    "object--mailbox": {"amenity": "post_box"},
    "object--support--utility-pole": {"power": "pole"},
}
SAME_SPOT = 3.0       # Detections of one kind closer than this are one object.
MAPPED_NEARBY = 6.0   # A mapped object of the same kind this close already covers it.


def _tile(lon, lat):
    n = 2 ** ZOOM
    return int((lon + 180) / 360 * n), int((1 - math.asinh(math.tan(math.radians(lat))) / math.pi) * .5 * n)


def tiles(bounds):
    """The zoom-14 tiles covering "west,south,east,north", or [] when there are too many."""
    west, south, east, north = map(float, bounds.split(","))
    x0, y0 = _tile(west, north)
    x1, y1 = _tile(east, south)
    if (x1 - x0 + 1) * (y1 - y0 + 1) > MAX_TILES:
        return []
    return [(x, y) for x in range(x0, x1 + 1) for y in range(y0, y1 + 1)]


def decode(raw, x, y, bounds):
    """Objects of a supported kind inside bounds from one vector tile."""
    import mapbox_vector_tile
    west, south, east, north = map(float, bounds.split(","))
    n = 2 ** ZOOM
    layer = mapbox_vector_tile.decode(raw).get("point", {})
    extent = layer.get("extent", 4096)
    rows = []
    for feature in layer.get("features", []):
        props, geometry = feature.get("properties", {}), feature.get("geometry", {})
        if props.get("value") not in KINDS or geometry.get("type") != "Point":
            continue
        a, b = geometry["coordinates"]
        lon = (x + a / extent) * 360 / n - 180
        lat = math.degrees(math.atan(math.sinh(math.pi * (1 - 2 * (y + 1 - b / extent) / n))))
        if west <= lon <= east and south <= lat <= north and str(props.get("id", "")).isdigit():
            rows.append(dict(id=str(props["id"]), kind=props["value"], lon=round(lon, 7), lat=round(lat, 7),
                             lastSeen=int(props.get("last_seen_at") or 0)))
    return rows


def acquire(directory, bounds, activity=print, *, token=None, read=None):
    """Save this area's detected street objects to directory/FILE. Never raises for network trouble."""
    from area_downloads import ServiceError, cache_entry, cached, fetch, save_cache
    from urllib.parse import urlencode
    token = os.environ.get("MAPILLARY_ACCESS_TOKEN") if token is None else token
    read = read or (lambda url: fetch(url, 8_000_000, 30, activity))
    report = dict(source=SOURCE, tiles=0, cached=0, missing=0, errors=[], features=[])
    for x, y in tiles(bounds):
        url = TILE.format(x=x, y=y)
        entry = cache_entry(url)  # Keyed without the token, which is never stored.
        hit = cached(entry, 30)
        if hit:
            raw = hit[0]
            report["cached"] += 1
        elif not token:
            report["missing"] += 1
            continue
        else:
            try:
                raw = read(url + "?" + urlencode({"access_token": token}))
            except (ServiceError, OSError, ValueError) as exc:
                report["errors"].append(f"{type(exc).__name__}: {str(exc)[:120]}".replace(token, "…"))
                continue
            save_cache(entry, raw, {"name": SOURCE, "url": url})
        try:
            report["features"].extend(decode(raw, x, y, bounds))
            report["tiles"] += 1
        except Exception as exc:  # A corrupt tile is skipped, not fatal.
            report["errors"].append(f"Unreadable tile: {type(exc).__name__}")
    (directory / FILE).write_text(json.dumps(report, separators=(",", ":")), encoding="utf8")
    if report["features"] or report["errors"]:
        activity(f"Mapillary street objects: {len(report['features'])} detections"
                 + (f" · {len(report['errors'])} tile(s) unavailable" if report["errors"] else ""))
    return report


def _key(tags):
    return next(iter(tags.items()))


def _same_kind(tags, wanted):
    k, v = wanted
    if k == "emergency":
        return tags.get("emergency") == v or tags.get("amenity") == v
    return tags.get(k) == v


def nodes(features, mapped_nodes, mapped_tags, origin, scale, view):
    """New (nodes, tags, counts) for detections no mapped object already covers.

    Node ids are negative Mapillary ids so they can never collide with OSM ids."""
    from shapely.geometry import Point
    from shapely.strtree import STRtree
    added_nodes, added_tags = {}, {}
    counts = Counter()
    by_kind = {}
    for row in sorted(features, key=lambda r: -r.get("lastSeen", 0)):
        if row.get("kind") not in KINDS:
            continue
        by_kind.setdefault(row["kind"], []).append(row)
    for kind, rows in by_kind.items():
        wanted = _key(KINDS[kind])
        mapped = STRtree([Point(mapped_nodes[k]) for k, t in mapped_tags.items()
                          if k in mapped_nodes and _same_kind(t, wanted)])
        kept = []
        for row in rows:
            at = ((row["lon"] - origin[0]) * scale[0], (row["lat"] - origin[1]) * scale[1])
            point = Point(at)
            if not view.covers(point):
                continue
            if any(math.dist(at, other) < SAME_SPOT for other in kept):
                counts[kind + " duplicate"] += 1
                continue
            kept.append(at)
            if len(mapped.query(point.buffer(MAPPED_NEARBY), predicate="intersects")):
                counts[kind + " already mapped"] += 1
                continue
            key = "-" + row["id"]
            added_nodes[key] = at
            added_tags[key] = {**KINDS[kind], "_mapillary": row["id"]}
            counts[kind] += 1
    return added_nodes, added_tags, counts


def load(directory):
    path = directory / FILE
    if not path.is_file():
        return []
    try:
        return json.loads(path.read_text(encoding="utf8")).get("features", [])
    except (OSError, ValueError):
        return []


def summary(counts):
    names = {"object--street-light": "street lights", "object--fire-hydrant": "hydrants", "object--bench": "benches",
             "object--trash-can": "trash cans", "object--bike-rack": "bike racks", "object--mailbox": "mailboxes",
             "object--support--utility-pole": "utility poles"}
    found = [f"{counts[k]} {v}" for k, v in names.items() if counts[k]]
    return ", ".join(found) if found else "none new"
