"""Construct measured-width or terrain-appropriate strips along mapped public paths."""
from collections import Counter, defaultdict
import math
from shapely import union_all
from shapely.geometry import LineString, Point, Polygon
from shapely.strtree import STRtree
from shapely.ops import polygonize


def seating_bays(objects, paths, forbidden, view):
    from shapely.ops import nearest_points
    if paths.is_empty:
        return []
    bays=[]
    for obj in objects:
        if not obj.get("park") or obj["kind"]!="bench":continue
        # Reach the front of the seat from the trail without using its through lane.
        x,z=obj["x"],obj["z"]
        front=Point(x+.82*obj["nx"],z+.82*obj["nz"])
        near=nearest_points(front,paths)[1]
        if front.distance(near)>2.5:continue
        land=LineString([front,near]).buffer(.86) if front.distance(near)>.01 else front.buffer(.86)
        if not view.covers(land) or forbidden.intersects(land):continue
        bay=land.difference(paths)
        if bay.area>.1:bays.append(bay)
    return bays


def park_circuits(ways, nodes, polygons, view):
    """Recover closed walks from source-node edges inside individual public parks."""
    parks = [(key, tags, poly.intersection(view)) for key, tags, poly in polygons
             if tags.get("leisure") in ("park", "garden", "recreation_ground", "nature_reserve")
             and tags.get("access") not in ("no", "private") and view.intersects(poly)]
    if not parks:
        return []
    index = STRtree([poly for _, _, poly in parks])
    edges = defaultdict(dict)
    for tags, refs in ways.values():
        if tags.get("highway") not in ("footway", "path", "pedestrian", "track") or tags.get("area") == "yes":
            continue
        if tags.get("access") in ("no","private") or tags.get("foot") in ("no","private") or tags.get("indoor") == "yes":
            continue
        if tags.get("bridge","no") != "no" or tags.get("tunnel","no") != "no" or tags.get("layer","0") != "0" or tags.get("level","0") != "0":
            continue
        for a,b in zip(refs,refs[1:]):
            if a==b or a not in nodes or b not in nodes:continue
            segment=LineString([nodes[a],nodes[b]])
            for i in index.query(segment,predicate="covered_by"):
                edges[int(i)][tuple(sorted((a,b)))]=segment
    result=[]
    for i,segments in sorted(edges.items()):
        key,tags,_=parks[i]
        rings=sorted((p.exterior for p in polygonize(segments.values()) if p.area>=70 and 40<=p.exterior.length<=1600),key=lambda r:-r.length)
        for ring in rings[:3]:
            line=ring.simplify(.3).segmentize(12)
            stops=[dict(kind="trail turn",park=True,x=round(x,2),z=round(z,2)) for x,z in list(line.coords)[:-1]]
            if len(stops)>=4:
                result.append(dict(park=key,quiet=tags.get("leisure")=="nature_reserve",metres=round(ring.length,1),stops=stops))
    return result


def pedestrian_openings(ways, nodes, node_tags):
    """Only cut a barrier at a mapped passage on a public, at-grade path."""
    from mapped_ground import feature, measured_width
    openings = {}
    for tags, refs in ways.values():
        if feature(tags) not in ("Walking Path", "Sidewalk", "Bike Path"):
            continue
        if tags.get("access") in ("no", "private") or tags.get("foot") in ("no", "private"):
            continue
        for ref in refs:
            t = node_tags.get(ref, {})
            marker = t.get("barrier")
            passage = marker in ("gate", "lift_gate", "swing_gate", "entrance", "bollard", "cycle_barrier", "kissing_gate")
            if ref not in nodes or not (passage or t.get("entrance") in ("yes", "main", "public")):
                continue
            if t.get("access") in ("no", "private") or t.get("foot") in ("no", "private") or t.get("locked") == "yes":
                continue
            width = measured_width(t.get("width")) or measured_width(tags.get("width")) or (3.0 if marker == "bollard" else 1.8)
            openings[ref] = max(openings.get(ref, 0), width / 2)
    return openings


def inferred_strips(ways, nodes, view, feature, measured_width, materials, gate_widths=None):
    lines = []
    records = []
    ends = Counter()
    for key, (tags, refs) in ways.items():
        kind = feature(tags)
        if kind not in ("Walking Path", "Sidewalk", "Bike Path") or tags.get("area") == "yes" or tags.get("area:highway"):
            continue
        if tags.get("access") in ("private", "no") or tags.get("foot") in ("private", "no"):
            continue
        if len(refs) < 2 or any(n not in nodes for n in refs):
            continue
        line = LineString([nodes[n] for n in refs])
        if line.length < .25 or not view.intersects(line):
            continue
        trail = tags.get("highway") == "path"
        default = {"Sidewalk":1.65, "Bike Path":2.6}.get(kind, 1.15 if trail else 4.2 if tags.get("highway") == "pedestrian" else 1.9)
        width = measured_width(tags.get("width"))
        material = materials.get(tags.get("surface"), "Dirt" if trail else "Concrete")
        lines.append(line)
        records.append((refs, kind, material, width or default, bool(width), tags))
        ends.update(set(refs))
    tree = STRtree(lines)
    surfaces = defaultdict(list)
    joined = 0
    for i, (line, record) in enumerate(zip(lines, records)):
        refs, kind, material, width, measured, tags = record
        if not measured:
            surfaces[kind,material].append(line.buffer(width / 2, cap_style="round").intersection(view))
            # Flare the same paved surface at a pedestrian gate. A centered bollard
            # otherwise consumes both clear walking lanes after agent-radius erosion.
            for ref in refs:
                radius=(gate_widths or {}).get(ref,0)
                if radius>width/2:
                    surfaces[kind,material].append(Point(nodes[ref]).buffer(radius+.18).intersection(view))
        for n, length, direction in ((refs[0],0,1),(refs[-1],line.length,-1)):
            if ends[n] != 1 or refs[0] == refs[-1]:
                continue
            at = line.interpolate(length)
            back = line.interpolate(length + direction * min(1.,line.length))
            candidates = []
            for j in tree.query(at, predicate="dwithin", distance=1.35):
                if i == j or records[j][5].get("highway") == "steps" or tags.get("highway") == "steps":
                    continue
                other = lines[j]
                dest = other.interpolate(other.project(at))
                gap = at.distance(dest)
                if gap < .04: continue
                dot = ((at.x-back.x)*(dest.x-at.x)+(at.y-back.y)*(dest.y-at.y)) / max(.01,at.distance(back)*gap)
                if dot > .88: candidates.append((gap,int(j),dest))
            if candidates:
                gap,j,dest = min(candidates,key=lambda v:v[:2])
                strip = LineString([at,dest]).buffer(min(width,records[j][3])*.5)
                surfaces[kind,material].append(strip.intersection(view))
                joined += 1
    return surfaces, joined
