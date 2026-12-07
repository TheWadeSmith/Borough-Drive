"""US crosswalks tied to a shared OSM road node and its crossing evidence."""
from collections import defaultdict
from dataclasses import dataclass
import math

from shapely.geometry import LineString
from shapely.ops import unary_union
from street_markings import unpainted_surface


def _axis(points):
    dx = points[-1][0]-points[0][0]
    dz = points[-1][1]-points[0][1]
    length = math.hypot(dx, dz)
    return (dx/length, dz/length) if length > .05 else None


def _paint_style(tags):
    explicit = [t.get("crossing:markings", "") for t in tags]
    if any(v in ("no", "none", "unmarked") for v in explicit) or any(t.get("crossing") in ("no", "unmarked") for t in tags):
        return None
    supported = {"ladder":"ladder", "zebra":"zebra", "lines":"lines", "two_lines":"lines", "bar_pair":"bar_pair"}
    for v in explicit:
        if v in supported:
            return supported[v]
        if v not in ("", "yes"):
            # Surface treatments, studs and other patterns have their own appearance.
            return None
    if any(t.get("crossing_ref")=="zebra" or t.get("crossing")=="zebra" for t in tags):
        return "zebra"
    if any(v=="yes" for v in explicit) or any(t.get("crossing")=="marked" for t in tags):
        return "zebra"
    return None


# A crossing built in its own paving instead of paint -> mapped_ground material.
PAVINGS = {"brick":"Brickpaver", "paving_stones":"Paving stones", "sett":"Cobblestone", "concrete":"Concrete"}


def _paving(tags):
    for t in tags:
        if t.get("crossing:markings")=="surface" and t.get("surface") in PAVINGS:
            # A mapped crossing's surface=concrete usually describes the footway itself; only a
            # band seen brighter than the road in an aerial photo is built as concrete.
            if t["surface"]=="concrete" and not t.get("_aerial"):
                continue
            return PAVINGS[t["surface"]]
    return None


def settled(tags):
    """True when the mapped tags already say what the crossing looks like."""
    explicit = [t.get("crossing:markings", "") for t in tags]
    if any(v in ("no", "none", "unmarked") for v in explicit) or any(t.get("crossing") in ("no", "unmarked") for t in tags):
        return True
    if _paving(tags):
        return True
    # "yes" and a bare "surface" say only that something is there; other values name a look.
    return any(v not in ("", "yes", "surface") for v in explicit)


@dataclass
class Crossing:
    node: str
    location: tuple
    axis: tuple
    reach: float
    walk: object
    paint: list
    at_grade: bool
    paving: list = ()      # (road key, polygon, material) for crossings built in another paving
    settled: bool = True   # The map already says how it is marked.


def mapped_crossings(roads, ways, nodes, node_tags):
    """Yield one crossing per node; split-way paint remains on its owning road grade."""
    candidates = {n for n,t in node_tags.items() if t.get("highway")=="crossing" or "crossing:markings" in t}
    paths = defaultdict(list)
    for tags, refs in ways.values():
        if tags.get("footway")!="crossing" and tags.get("path")!="crossing":
            continue
        for i,n in enumerate(refs):
            near = refs[max(0,i-1):i+2]
            if n in nodes and len(near)>1 and all(k in nodes for k in near):
                paths[n].append((tags, _axis([nodes[k] for k in near])))
    candidates.update(paths)
    owners = defaultdict(list)
    for road in roads:
        for i,n in enumerate(road.refs):
            if n not in candidates:
                continue
            near = road.refs[max(i-1,0):i+2]
            axis = _axis([nodes[k] for k in near])
            if axis:
                owners[n].append((road,axis))
    for n, matches in owners.items():
        tag = node_tags.get(n,{})
        if tag.get("crossing")=="no":
            continue
        evidence = [tag, *(t for t,_ in paths.get(n,()))]
        path_axis = next((d for _,d in paths.get(n,()) if d), None)
        if path_axis:
            matches = [(r,d) for r,d in matches if abs(d[0]*path_axis[0]+d[1]*path_axis[1])<.7]
        if not matches:
            continue
        road, (dx,dz) = max(matches,key=lambda item:item[0].width)
        if any(r.kind!=road.kind or r.tags.get("layer","0")!=road.tags.get("layer","0")
               or abs(dx*d[0]+dz*d[1])<.85 for r,d in matches):
            continue
        ax,az = path_axis or (-dz,dx)
        alignment = abs(dx*az-dz*ax)
        reach = road.width/(2*alignment)+1.8
        px,pz = nodes[n]
        line = LineString([(px-ax*reach,pz-az*reach),(px+ax*reach,pz+az*reach)])
        walk = line.buffer(1.32,cap_style=2)
        style = _paint_style(evidence)
        shapes = []
        if style in ("lines","ladder"):
            for side in (-1,1):
                shapes.append(line.offset_curve(side*1.32).buffer(.10,cap_style=2))
        if style in ("zebra","ladder","bar_pair"):
            # FHWA 3C.03: longitudinal elements run parallel to traffic even on a skew crossing.
            paired = style=="bar_pair"
            spacing = 1.52 if paired else 1.05
            count = int(road.width/spacing)
            if count>=3:
                half = .126 if paired else .22
                long = (1.32+.47)/alignment
                for j in range(count):
                    for shift in ((-.25,.25) if paired else (0.,)):
                        u = ((j-(count-1)/2)*spacing+shift)/alignment
                        x,z = px+ax*u,pz+az*u
                        stroke = LineString([(x-dx*long,z-dz*long),(x+dx*long,z+dz*long)])
                        shapes.append(stroke.buffer(half,cap_style=2).intersection(walk))
        paint = []
        if shapes:
            remaining = unary_union(shapes)
            for owner,_ in matches:
                if unpainted_surface(owner.tags):
                    continue
                covered = remaining.intersection(owner.footprint)
                if covered.area>.002:
                    paint.append((owner.key,covered))
                    remaining = remaining.difference(covered)
        material = _paving(evidence)
        paving = []
        if material:
            for owner,_ in matches:
                covered = walk.intersection(owner.footprint)
                if covered.area>.05 and not unpainted_surface(owner.tags):
                    paving.append((owner.key,covered,material))
        yield Crossing(n,nodes[n],(ax,az),reach,walk,paint,road.kind=="ground",paving,settled(evidence))
