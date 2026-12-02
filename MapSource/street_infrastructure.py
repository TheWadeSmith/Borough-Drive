"""Street-edge details and traffic fixtures grounded in mapped US roads."""
import math
import re
from collections import defaultdict

from shapely import prepare, union_all
from shapely.geometry import LineString, Point
from shapely.strtree import STRtree

from carriageways import measured_width, surface_level, travel_direction

ARTERIAL = {"trunk", "primary", "secondary", "tertiary"}
PUBLIC = ARTERIAL | {"residential", "unclassified", "living_street"}
SIGN_HALF_WIDTH = .305
ACCESS_KEYS = ("access", "vehicle", "motor_vehicle", "motorcar")
RESTRICTED = {"private", "no", "customers", "delivery", "destination", "permit", "agricultural"}


def public_road(tags):
    return (tags.get("highway") in PUBLIC and surface_level(tags)
            and all(tags.get(key) not in RESTRICTED and not tags.get(key+":conditional")
                    for key in ACCESS_KEYS))


def lines(geometry):
    if geometry.geom_type == "LineString":
        yield geometry
    for part in getattr(geometry, "geoms", ()):
        yield from lines(part)


def edges(roads, kerbs, openings, junctions, query, by_way):
    # Edge finish follows the proven curb and remains on the road mesh.
    kerb_edge = union_all([kerb.buffer(.28, cap_style="flat") for kerb in kerbs])
    yield "kerb", kerb_edge.intersection(roads).difference(openings)
    for way, tags, line, width, lanes in query:
        own=by_way.get(way)
        if own is None or own.is_empty or not public_road(tags) or tags["highway"] not in ARTERIAL:
            continue
        direction = travel_direction(tags)
        shoulders = []
        for side, sign in (("left", 1), ("right", -1)):
            parking = tags.get("parking:"+side, tags.get("parking:both"))
            if parking in ("lane", "street_side", "on_street", "parallel", "marked"):
                continue
            marked = tags.get("shoulder:"+side, tags.get("shoulder"))
            measured = measured_width(tags.get("shoulder:"+side+":width") or tags.get("shoulder:width"))
            if marked in ("yes", "both", side, "paved") and measured and .55 <= measured <= 4:
                shoulders.append((sign, measured))
        if width - sum(value for _, value in shoulders) < lanes * 2.85:
            continue
        for sign, measured in shoulders:
            stroke = line.offset_curve(sign * (width * .5 - measured))
            paint = stroke.buffer(.065, cap_style="flat")
            yield ("yellow" if sign == direction else "white",
                   paint.intersection(own).intersection(roads).difference(openings.buffer(measured)).difference(junctions))


def offset(point, along, across, advance=0., lateral=0.):
    return Point(point.x + along[0]*advance + across[0]*lateral,
                 point.y + along[1]*advance + across[1]*lateral)


def curb(centre, along, right, road):
    ray = LineString([centre, offset(centre, along, right, lateral=24.)])
    for part in lines(ray.intersection(road)):
        if part.distance(centre) < .04 and .9 < part.length < 22:
            return max((Point(part.coords[i]) for i in (0, -1)), key=centre.distance)
    return None


def roadside(edge, along, right, span, radius, bounds, occupied_surface, walks, positions):
    for shift in (.55, .85, 1.25, 1.7, 2.15):
        at = offset(edge, along, right, lateral=shift)
        footprint = LineString([offset(at, along, right, lateral=-span),
                                offset(at, along, right, lateral=span)]).buffer(radius) if span else at.buffer(radius)
        if (not bounds.covers(footprint) or occupied_surface.intersects(footprint)
                or any(at.distance(old) < 1.65 for old in positions)):
            continue
        if walks.intersects(footprint):
            for side in (1, -1):
                passage = offset(at, along, right, lateral=side * (span + radius + .68))
                corridor = LineString([offset(passage, along, right, advance=d) for d in (-.8, .8)]).buffer(.61, cap_style="flat")
                if walks.covers(corridor) and not occupied_surface.intersects(corridor):
                    break
            else:
                continue
        return at
    return None


def overhead(controls, query, ways, nodes, node_tags, road, blocked, walks, bounds, arm_clearance, ground, occupied):
    approaches = {}
    for way, tags, line, width, _ in query:
        if not public_road(tags):
            continue
        name = tags.get("name") or tags.get("ref")
        if not name:
            continue
        refs = ways[way][1]
        flow = travel_direction(tags)
        for i, key in enumerate(refs):
            if (key not in nodes or node_tags.get(key, {}).get("highway") != "traffic_signals"
                    or node_tags[key].get("button_operated") == "yes"):
                continue
            for sign in (1, -1):
                j = i + sign
                if not 0 <= j < len(refs) or refs[j] not in nodes:
                    continue
                x, z = (b-a for a,b in zip(nodes[key],nodes[refs[j]]))
                length = math.hypot(x,z)
                if length > .25:
                    approaches.setdefault(key, []).append((name, x/length, z/length, flow in (0, sign), line, width))
    keys = [key for key, arms in approaches.items() if len({name for name, *_ in arms}) > 1]
    junctions = STRtree([Point(nodes[key]) for key in keys])
    positions = [*occupied, *(Point(c["poleX"], c["poleZ"]) for c in controls)]
    for area in (road, blocked, walks, bounds, arm_clearance):
        prepare(area)
    for control in controls:
        if control["kind"] != 0:
            continue
        yaw = math.radians(control["yaw"])
        along, right = (math.sin(yaw), math.cos(yaw)), (math.cos(yaw), -math.sin(yaw))
        origin = offset(Point(control["x"], control["z"]), along, right, advance=3.7)
        hits = junctions.query(origin, predicate="dwithin", distance=.04)
        if not len(hits):
            continue
        key = min((keys[i] for i in hits), key=lambda k: (math.dist(nodes[k], (origin.x, origin.y)), k))
        # A far-side head follows the continuing approach, not a nearby road
        # crossing its projected axis past a T junction.
        continuations = [(line, width) for _, x, z, outgoing, line, width in approaches[key]
                         if outgoing and x*along[0]+z*along[1] > .8]
        if not continuations:
            continue
        node = Point(nodes[key])
        for advance in (10., 12., 15., 18., 21.):
            centre = offset(node, along, right, advance=advance)
            if not any(line.distance(centre) < min(2.25, width*.25) for line, width in continuations):
                continue
            edge = curb(centre, along, right, road)
            if edge is None:
                continue
            head = offset(edge, along, right, lateral=-min(1.75, centre.distance(edge)*.57))
            if not road.covers(head.buffer(.32)):
                continue
            pole = roadside(edge, along, right, 0., .21, bounds, blocked, walks, positions)
            if pole is None:
                continue
            arm = LineString([pole, head])
            if not 1.5 <= arm.length <= 11 or arm_clearance.intersects(arm.buffer(.28)):
                continue
            samples = [arm.interpolate(i/math.ceil(arm.length*4), normalized=True)
                       for i in range(math.ceil(arm.length*4)+1)]
            grades = [ground.height(p.x, p.y) for p in samples if road.covers(p)]
            if not grades:
                continue
            head_y = max(grades) + 5.25 + .64
            height = head_y - (ground.height(pole.x, pole.y) + .12)
            if not 5.0 <= height <= 8. or head_y + .64 - min(grades) > 7.75:
                continue
            control.update(mastX=pole.x, mastZ=pole.y, mastSpan=arm.length, mastHeight=height)
            positions.append(pole)
            break
    return positions


def posted_speed_tag(tags, direction):
    side = "forward" if direction == 1 else "backward"
    if any(tags.get(field) for field in ("maxspeed:conditional", "maxspeed:"+side+":conditional", "maxspeed:variable")):
        return None
    return tags.get("maxspeed:"+side, tags.get("maxspeed"))


def posted_mph(tags, direction):
    posted = re.fullmatch(r"\s*(\d{1,2})\s*mph\s*", posted_speed_tag(tags,direction) or "", re.I)
    if posted and 5 <= int(posted[1]) <= 85:
        return int(posted[1])
    return None


def speed_zones(query, ways):
    plans = []
    starts = defaultdict(list)
    for way, tags, line, _, _ in sorted(query, key=lambda row: row[0]):
        if not public_road(tags):
            continue
        name = tags.get("name") or tags.get("ref")
        if not name:
            continue
        flow = travel_direction(tags)
        for direction in (flow,) if flow else (1, -1):
            mph = posted_mph(tags, direction)
            if mph is None:
                continue
            refs = ways[way][1]
            start, end = (refs[0], refs[-1]) if direction == 1 else (refs[-1], refs[0])
            group = (name.casefold(), mph)
            starts[group, start].append(len(plans))
            plans.append((way, line, direction, mph, group, end))
    parent = list(range(len(plans)))
    def root(index):
        while parent[index] != index:
            parent[index] = parent[parent[index]]
            index = parent[index]
        return index
    internal = set()
    for i, (way, _, _, _, group, end) in enumerate(plans):
        for j in starts[group, end]:
            if plans[j][0] != way:
                parent[root(j)] = root(i)
                internal.add(j)
    # Give speed changes and corridor entries first opportunity to place a sign.
    for i in sorted(range(len(plans)), key=lambda n: n in internal):
        yield root(i), plans[i][:4]


def speed_signs(query, ways, road, blocked, walks, bounds, junctions, positions):
    signs, prior = [], {}
    prepare(junctions)
    for zone, (way, line, direction, mph) in speed_zones(query, ways):
        if line.length < 22:
            continue
        seen = prior.setdefault(zone, [])
        for dist in (15., 23., 34., 49., 72., 100., 139., 191., 259.):
            if dist > line.length - 5:
                break
            station = dist if direction == 1 else line.length - dist
            a, b = (line.interpolate(station + direction*d) for d in (-1., 1.))
            length = a.distance(b)
            if length < .25:
                continue
            along = ((b.x-a.x)/length, (b.y-a.y)/length)
            right = (along[1], -along[0])
            centre = line.interpolate(station)
            if (not bounds.covers(centre) or junctions.covers(centre) or
                    any(old.distance(centre) < 180. and sum(x*y for x, y in zip(heading, along)) > .5
                        for old, heading in seen)):
                continue
            edge = curb(centre, along, right, road)
            if edge is None:
                continue
            pole = roadside(edge, along, right, SIGN_HALF_WIDTH, .065, bounds, blocked, walks, positions)
            if pole is None:
                continue
            signs.append(dict(x=pole.x, z=pole.y, yaw=math.degrees(math.atan2(*along)), mph=mph, way=way))
            positions.append(pole)
            seen.append((centre, along))
            break
    return signs
