"""Recover a measured subset of a municipal OSM road network without a page-by-page crawl."""
from collections.abc import Iterable
import math
import xml.etree.ElementTree as ET

from shapely.geometry import Polygon, box
from shapely.ops import unary_union

from area_downloads import ServiceError, cache_entry, cached, fetch, osm_document, save_cache

# About 1.7 x 1.7 km at Frederick. Adjacent windows share source nodes at seams.
CELL_LON = .020
CELL_LAT = .015
SOURCE_MARGIN = .001
MAX_REQUESTS = 4
PER_AXIS = 15
URL = "https://api.openstreetmap.org/api/0.6/map?bbox="


def _sample_indices(start, stop):
    size = max(0, stop - start)
    count = min(size, PER_AXIS)
    return [start + (2*i+1)*size//(2*count) for i in range(count)]


def candidate_windows(geo, exclude, limit):
    """Choose geographically spread windows with enough municipal land to be useful."""
    if geo.is_empty or limit <= 0:
        return []
    uncovered = geo if exclude is None else geo.difference(exclude)
    if uncovered.is_empty:
        return []
    west, south, east, north = uncovered.bounds
    xi = _sample_indices(math.floor(west/CELL_LON), math.ceil(east/CELL_LON))
    yi = _sample_indices(math.floor(south/CELL_LAT), math.ceil(north/CELL_LAT))
    candidates = []
    for x in xi:
        for y in yi:
            cell = box(x*CELL_LON, y*CELL_LAT, (x+1)*CELL_LON, (y+1)*CELL_LAT)
            piece = uncovered.intersection(cell)
            if piece.area < CELL_LON*CELL_LAT*.07:
                continue
            px, py = cell.centroid.coords[0]
            candidates.append((cell, piece.area/(CELL_LON*CELL_LAT), (px/CELL_LON, py/CELL_LAT)))
    if not candidates:
        # A tiny municipality can still have a useful bounded official extract.
        return [box(west,south,east,north)] if east-west <= CELL_LON and north-south <= CELL_LAT else []
    picked = []
    while candidates and len(picked) < limit:
        def rank(row):
            _, area, at = row
            distance = min((math.dist(at, old[2]) for old in picked), default=0)
            return area*(1+min(distance, 5))
        best = max(range(len(candidates)), key=lambda i:rank(candidates[i]))
        picked.append(candidates.pop(best))
    return [cell for cell,_,_ in picked]


def _read_window(url, window, activity):
    key = cache_entry(url)
    old = cached(key, 45)
    if old:
        try:
            doc = osm_document(old[0])
            declared = _response_bounds(doc)
            if declared is not None and declared.intersection(window).area > 0:
                return doc
        except ServiceError:
            pass
    # One bounded request per selected window; the caller already attempted
    # the aggregate source and must not incur the full tile retry policy.
    payload = fetch(url, 12 << 20, 6, activity)
    doc = osm_document(payload)
    declared = _response_bounds(doc)
    if declared is not None and declared.intersection(window).area > 0:
        save_cache(key, payload, {"url":url})
    return doc


def _response_bounds(doc):
    declared = doc.find("bounds")
    if declared is None:
        return None
    try:
        west, south, east, north = (float(declared.get(k)) for k in ("minlon","minlat","maxlon","maxlat"))
    except (TypeError, ValueError):
        return None
    if not all(map(math.isfinite, (west,south,east,north))) or west>=east or south>=north:
        return None
    return box(west,south,east,north)


def _revision(element):
    return int(element.get("version") or 0), element.get("timestamp") or ""


def merge_documents(documents: Iterable[ET.Element]):
    entities = {}
    for doc in documents:
        if doc is None:
            continue
        for element in doc:
            kind, ref = element.tag, element.get("id")
            if kind not in ("node","way","relation") or not ref:
                continue
            key = (kind,ref)
            old = entities.get(key)
            if old is None or _revision(element)>_revision(old):
                entities[key] = element
    if not entities:
        return None
    result = ET.Element("osm",version="0.6",generator="Borough Drive")
    for kind in ("node","way","relation"):
        result.extend(element for key,element in entities.items() if key[0]==kind)
    return result


def recover(geo, load=None, activity=print, *, exclude=None, max_requests=MAX_REQUESTS):
    """Return merged raw OSM, proven lon/lat coverage, and successful source URLs."""
    limit = max(0,min(MAX_REQUESTS,max_requests))
    documents, coverage, urls = [], [], []
    for window in candidate_windows(geo,exclude,limit):
        west,south,east,north = window.bounds
        coords = west-SOURCE_MARGIN,south-SOURCE_MARGIN,east+SOURCE_MARGIN,north+SOURCE_MARGIN
        url = URL + ",".join(f"{v:.7f}" for v in coords)
        try:
            doc = load(url,12 << 20,osm_document) if load else _read_window(url,window,activity)
        except ServiceError:
            continue
        declared = _response_bounds(doc)
        if declared is None:
            continue
        verified = window.intersection(declared).intersection(geo)
        if verified.is_empty or verified.area <= 0:
            continue
        documents.append(doc)
        coverage.append(verified)
        urls.append(url)
    known = unary_union(coverage) if coverage else Polygon()
    if urls:
        activity(f"Municipal road identity recovered from {len(urls)} bounded OSM extracts.")
    return merge_documents(documents), known, urls


def verified_route_rows(rows, doc, restrictions):
    """Keep fallback traffic out of movements whose rules cannot be verified."""
    ambiguous = {key for key, rules in restrictions.starts.items()
                 if any(rule.startswith("only_") and via for rule, _, via, _ in rules)}
    for relation in doc.iter("relation"):
        tags = {tag.get("k", ""): tag.get("v") for tag in relation.findall("tag")}
        if tags.get("type") == "restriction" and any(
                k.startswith("restriction:") and k.endswith(":conditional") for k in tags):
            ambiguous.update(m.get("ref") for m in relation.findall("member")
                             if m.get("type") == "way" and m.get("role") == "from")
    access_groups = {"access","vehicle","motor_vehicle","motorcar"}
    motor_direction = {"oneway:conditional","oneway:vehicle","oneway:motor_vehicle","oneway:motorcar",
                       "oneway:vehicle:conditional","oneway:motor_vehicle:conditional","oneway:motorcar:conditional"}
    standard_direction = {"","yes","no","true","false","1","0","-1"}
    return [row for row in rows if row[0] not in ambiguous and
            row[1].get("oneway","").lower() in standard_direction and
            not any(k in motor_direction or
                    (k.split(":")[0] in access_groups and k.endswith(":conditional"))
                    for k in row[1])]
