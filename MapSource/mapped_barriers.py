"""Resolve mapped barriers and emit independently breakable fence spans."""
from dataclasses import dataclass
import math
import re
from functools import lru_cache

from shapely.geometry import LineString, Point
from shapely.ops import unary_union
from shapely.strtree import STRtree

from mapped_ground import feature, measured_width
from street_carpentry import Elevation
from town_landscape import fence_panel

DIMENSIONS = {
    "retaining_wall": (.32, .80), "wall": (.28, 1.25), "guard_rail": (.14, .72),
    "jersey_barrier": (.48, .85), "fence": (.14, 1.05), "hedge": (.85, 1.05),
}
OPEN_GATES = {"gate", "lift_gate", "swing_gate", "entrance", "chain", "kissing_gate", "cycle_barrier"}
FENCE_MASONRY = {"brick", "stone", "concrete", "masonry"}


def tagged_chain_link(tags):
    style=re.sub(r"[\s_-]+","_",(tags.get("fence_type") or "").strip().lower())
    return (tags.get("barrier")=="fence" and style in ("chain_link","chainlink","chain_link_fence")
            and (tags.get("material") or "").lower() not in FENCE_MASONRY)


@dataclass(frozen=True)
class Barrier:
    key: str
    kind: str
    source: LineString
    lines: tuple
    gates: tuple
    width: float
    height: float
    style: str
    motorway: bool = False


def lines(geometry):
    if geometry.geom_type == "LineString":
        if geometry.length >= .12:
            yield geometry
    else:
        for part in getattr(geometry, "geoms", ()):
            yield from lines(part)


def restricted(tags):
    return (tags.get("locked") == "yes" or tags.get("access") in ("no","private")
            or tags.get("foot") in ("no","private"))


def path_crossings(source, paths, widths, locked, width):
    for idx in paths.query(source,predicate="crosses"):
        path = paths.geometries[idx]
        hit = source.intersection(path)
        points = [hit] if hit.geom_type == "Point" else getattr(hit,"geoms",())
        for point in points:
            if point.geom_type != "Point":
                continue
            directions = []
            for line in (source,path):
                u = line.project(point)
                p, q = line.interpolate(max(0,u-.6)), line.interpolate(min(line.length,u+.6))
                d = p.distance(q)
                if d < .1:
                    break
                directions.append(((q.x-p.x)/d,(q.y-p.y)/d))
            if len(directions) != 2:
                continue
            (ax,az),(bx,bz) = directions
            crossing_angle = abs(ax*bz-az*bx)
            if crossing_angle < .55:
                continue
            half = widths[idx]/(2*crossing_angle)
            if all(point.distance(gate)>half+gate_half+width+.10 for gate,gate_half in locked):
                yield point, half


def motorway_material(kind, tags):
    """Honor explicit composition before falling back to the mapped barrier type."""
    materials = set(re.split(r"[;,+/ ]+", tags.get("material", "").strip().lower()))
    if materials & {"concrete", "cement"}:
        return "jersey_barrier", "concrete"
    if materials & {"brick", "stone", "masonry"}:
        finish = next(name for name in ("brick", "stone", "masonry") if name in materials)
        return "wall", finish
    if materials & {"wood", "timber", "wooden"}:
        return "guard_rail", "wood"
    if materials & {"metal", "steel", "galvanised", "galvanized", "iron", "aluminium", "aluminum"}:
        return "guard_rail", "metal"
    return (kind, "concrete" if kind == "jersey_barrier" else "metal")


def plan(ways, nodes, node_tags, gate_widths, view, buildings, clearance, decks, ground, public_roads, *, motorway=None):
    """Return canonical surviving centre lines for both lot access and rendering."""
    from grade_separation import clear_bridge_lane

    @lru_cache(maxsize=32)
    def masks(width):
        padding=width/2+.08
        return buildings.buffer(.12+width/2), clearance.buffer(padding), public_roads.buffer(padding)

    routes, route_widths = [], []
    for tags, refs in ways.values():
        if feature(tags) not in ("Walking Path","Bike Path","Sidewalk") or restricted(tags):
            continue
        coords = [nodes[n] for n in refs if n in nodes]
        if len(coords) < 2:
            continue
        route = LineString(coords)
        if view.intersects(route):
            routes.append(route)
            route_widths.append(measured_width(tags.get("width")) or (1.3 if tags.get("highway")=="path" else 1.8))
    paths = STRtree(routes)
    barriers = []
    # Node-tagged entrances include standalone accessible gates and vehicle gates.
    for key, (tags, refs) in sorted(ways.items()):
        kind = tags.get("barrier")
        if (kind not in DIMENSIONS or tags.get("layer","0") not in ("","0")
                or tags.get("indoor") == "yes" or tags.get("location") == "underground"
                or tags.get("level","0") not in ("","0")):
            continue
        coords = [nodes[n] for n in refs if n in nodes]
        if len(coords) < 2:
            continue
        source = LineString(coords)
        if not view.intersects(source):
            continue
        wall_type = (tags.get("wall") or "").lower()
        if kind == "wall" and wall_type in ("retaining","retaining_wall"):
            kind = "retaining_wall"
        width, height = DIMENSIONS[kind]
        material = (tags.get("material") or "").lower()
        style = (tags.get("fence_type") or material or wall_type).lower().strip().replace("-", "_").replace(" ", "_")
        if kind == "fence":
            if style in FENCE_MASONRY or material in FENCE_MASONRY:
                kind = "wall"
                style = material if material in FENCE_MASONRY else style
                width, height = DIMENSIONS[kind]
            elif style in ("picket","wooden_picket","picket_fence"):
                style, height = "picket", 1.04
            elif style in ("split_rail","post_and_rail","wood_rail","wooden_rail") or (
                    style in ("rail","rails","rail_fence") and material in ("wood","wooden","timber")):
                style, height = "split rail", 1.10
            elif tagged_chain_link(tags):
                style, height = "chain_link", 1.24
            elif style == "wire":
                style, height = "wire", 1.24
            elif style in ("chain_link","chainlink","mesh","wire_mesh"):
                style, height = "mesh", 1.24
            elif style in ("iron","wrought_iron","cast_iron","metal","steel","iron_railings","railing","railings","bars"):
                style, height = "iron", 1.13
            elif style in ("wood","wooden","timber","palisade","privacy","privacy_fence","board","boards") or (
                    not style and tags.get("height") in ("1.8","2","2.0")):
                style, height = "boards", 1.65
            else:
                style = "rails"
        if kind == "retaining_wall":
            style = material or "stone"
        if kind == "wall" and wall_type in ("garden","garden_wall","low_wall") and material == "brick":
            height = .83
        motorway_barrier = (motorway is not None and kind in ("guard_rail", "jersey_barrier") and
                            motorway.near.intersects(source))
        if motorway_barrier:
            kind, style = motorway_material(kind, tags)
            width, height = {"guard_rail": (.32, .76), "jersey_barrier": (.60, .88),
                             "wall": DIMENSIONS["wall"]}[kind]
            width = max(.15, min(1.5, measured_width(tags.get("width")) or width))
        height = min(4.2, max(.35, measured_width(tags.get("height")) or height))
        if kind in ("hedge","wall","retaining_wall"):
            width = min(2.4 if kind=="hedge" else 1.5, measured_width(tags.get("width")) or width)
        if kind == "hedge":
            width = max(.50,width)
        gates, locked = [], []
        for ref in sorted(set(refs).intersection(nodes)):
            marker = node_tags.get(ref, {})
            entrance = marker.get("entrance") not in (None,"","no")
            if ref not in gate_widths and marker.get("barrier") not in OPEN_GATES and not entrance:
                continue
            point = Point(nodes[ref])
            vehicle = clearance.covers(point) or marker.get("motor_vehicle") in ("yes","designated")
            measured = measured_width(marker.get("width"))
            half = measured/2 if measured else max(gate_widths.get(ref, .9), 1.55 if vehicle else .9)
            if restricted(marker):
                locked.append((point,half))
            elif ref in gate_widths or marker.get("barrier") in OPEN_GATES:
                gates.append((ref,half))
        building_mask, access_mask, road_mask = masks(width)
        surviving=source.intersection(view).difference(building_mask)
        if kind not in ("guard_rail","jersey_barrier"):
            # Preserve closed gates across driveways, including those also
            # classified as service roads. Public through roads always win.
            protected=unary_union([point.buffer(half+width/2+.08) for point,half in locked])
            surviving=surviving.difference(access_mask.difference(protected)).difference(road_mask)
        if motorway_barrier:
            surviving = motorway.protect_mapped(surviving, width)
        if surviving.is_empty:
            continue
        openings = [(Point(nodes[ref]),half) for ref,half in gates]
        if kind in ("fence","hedge","wall","retaining_wall"):
            openings.extend(path_crossings(source,paths,route_widths,locked,width))
        if openings:
            surviving = surviving.difference(unary_union([
                point.buffer(half+width/2+.05) for point,half in openings]))
        if decks:
            surviving = clear_bridge_lane(surviving, decks, ground, width, height)
        segments = tuple(sorted(lines(surviving), key=lambda line:(source.project(line.interpolate(.5, normalized=True)), line.bounds)))
        if segments or gates:
            barriers.append(Barrier(key,kind,source,segments,tuple(gates),width,height,style,motorway_barrier))
    return barriers


def fence(row, group, face, nav_solids):
    """Emit a tile-owned panel at each stable subdivision of a mapped segment."""
    items = []
    for section, line in enumerate(row.lines):
        panel = 0
        points = list(line.simplify(.025, preserve_topology=False).coords)
        edges=[(a,b) for a,b in zip(points,points[1:]) if math.dist(a,b)>=.12]
        for segment,(a,b) in enumerate(edges):
            length = math.dist(a,b)
            count = math.ceil(length/2.5)
            for i in range(count):
                p,q = [tuple(x+(y-x)*f/count for x,y in zip(a,b)) for f in (i,i+1)]
                kit = Elevation((p,q),group,face)
                kit.detail_layer = "Street furniture bodies"
                kit.collision = True
                kit.closed_blocks = True
                batch = group(kit.detail_layer,kit.center,True)
                offset = len(batch[1])
                end_post=segment+1==len(edges) and i+1==count and not line.is_ring
                fence_panel(kit,row.style,row.height,end_post=end_post)
                nav_solids.append(LineString((p,q)).buffer(row.width/2,cap_style="flat"))
                x,z=kit.center
                items.append(dict(osm=f"way/{row.key}/fence/{section}/{panel}",kind="fence section",
                                  x=round(x,3),z=round(z,3),name="",address="",
                                  tile=f"[{math.floor(x/96)},{math.floor(z/96)}]",
                                  body=[offset,len(batch[1])-offset],fenceStyle=row.style))
                panel+=1
    return items
