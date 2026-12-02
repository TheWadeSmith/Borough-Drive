"""Conservative ground-level roadside placement using the final paved footprint."""
import math
from dataclasses import dataclass

from shapely.geometry import LineString, Point, Polygon
from shapely.ops import unary_union
from shapely.strtree import STRtree

from carriageways import surface_level, travel_direction
from mapped_barriers import Barrier, lines, motorway_material
from street_carpentry import Elevation

MOTORWAYS = {"motorway", "motorway_link"}
LINKS = {"motorway_link", "trunk_link", "primary_link", "secondary_link", "tertiary_link"}
STEEL = ((142, 151, 150), 0)
WOOD = ((123, 94, 68), 0)
CONCRETE = ((173, 172, 163), 0)
BARRIER_DIMENSIONS = {"jersey_barrier": (.61, .88), "guard_rail": (.34, .76), "wall": (.46, .85)}
ABSENT = {"no", "false", "0", "none", "absent"}
YES = {"yes", "true", "1", "designated"}


def requested_barrier(tags, side, *, explicit_material_only=False):
    """Resolve a side directive. Return False for mapped absence or None for no policy."""
    general = tags.get("guard_rail", "").lower().strip()
    side_key = "guard_rail:" + side
    side_value = tags.get(side_key)
    if side_value is None and general in ABSENT:
        return False
    if side_value is not None:
        value = side_value.lower().strip()
    elif general in (side, "both") or (explicit_material_only and general in YES):
        value = "yes"
    else:
        return None
    if value in ABSENT:
        return False
    if not value:
        return None
    material = (tags.get(side_key + ":material") or tags.get("guard_rail:material")) if value in YES else value
    if explicit_material_only and not (material or "").strip():
        return None
    return motorway_material("guard_rail", {"material": material or ""})



def ground_level(tags):
    return surface_level(tags) and tags.get("covered") not in ("yes", "arcade")


def tangent(line, distance):
    a = line.interpolate(max(distance - 1.5, 0))
    b = line.interpolate(min(distance + 1.5, line.length))
    span = a.distance(b)
    return ((b.x - a.x) / span, (b.y - a.y) / span) if span > .05 else None


@dataclass(frozen=True)
class Axis:
    key: str
    tags: dict
    line: LineString
    width: float

    @property
    def direction(self):
        oneway = self.tags.get("oneway")
        if self.tags.get("lanes:backward") not in (None, "", "0"):
            return 0
        return travel_direction(self.tags) if oneway else 1


class MotorwayRoadside:
    def __init__(self, road_query, ways, nodes, node_tags, view, paved, walks, water, buildings, decks, ground):
        self.view = view
        self.paved = paved
        self.water = water
        self.ground = ground
        self.axes = []
        links = []
        ground_links = []
        portals = []
        elevated = []
        for key, tags, line, width, _ in road_query:
            highway = tags.get("highway")
            if highway not in MOTORWAYS:
                continue
            if ground_level(tags):
                if highway == "motorway":
                    self.axes.append(Axis(str(key), tags, line, width))
                else:
                    ground_links.append(line.buffer(width / 2 + 12))
            else:
                elevated.append(line)
                portals.extend(Point(point).buffer(18) for point in (line.coords[0], line.coords[-1]))
        self.axes.sort(key=lambda r: (r.key, r.line.bounds))
        self.index = STRtree([r.line for r in self.axes])
        self.near = Polygon()
        self.gaps = Polygon()
        self.structure_mask = Polygon()
        self.mapped_mask = Polygon()
        self.woody_clearance = Polygon()
        self.crown_clearance = Polygon()
        elevated_axes = unary_union(elevated)
        standalone_decks = [deck.footprint for deck in decks if deck.footprint.intersects(elevated_axes)]
        if not self.axes and not ground_links:
            self.structure_mask = unary_union([*portals, *standalone_decks])
            self.woody_clearance = self.crown_clearance = self.structure_mask
            return

        self.near = unary_union([*ground_links, *[r.line.buffer(r.width / 2 + 12) for r in self.axes]])
        ground_corridor = self.near.buffer(1)
        for tags, refs in ways.values():
            if tags.get("highway") not in LINKS:
                continue
            if any(ref not in nodes for ref in refs) or len(refs) < 2:
                continue
            line = LineString([nodes[ref] for ref in refs])
            if line.dwithin(ground_corridor, 15):
                # Junction influence includes the link's taper and attachments, even
                # if the width owner has yet to generate its shoulders.
                links.append(line.buffer(24))
                links.extend(Point(point).buffer(36) for point in (line.coords[0], line.coords[-1]))
        openings = [
            Point(nodes[key]).buffer(14) for key, tags in node_tags.items()
            if key in nodes and (tags.get("highway") in ("motorway_junction", "crossing")
                or tags.get("entrance") not in (None, "", "no")
                or tags.get("barrier") in ("gate", "lift_gate", "swing_gate"))
            and self.near.dwithin(Point(nodes[key]), 5)
        ]
        structures = [deck.footprint for deck in decks if deck.footprint.intersects(ground_corridor)]
        self.structure_mask = unary_union([*portals, *standalone_decks, *structures])
        self.gaps = unary_union([*links, *openings])
        self.mapped_mask = unary_union([paved, walks, self.structure_mask])
        # Vegetation has a deeper setback than fixtures. The median between
        # divided ways is kept clear even when aerial green reaches the road.
        median = self.medians()
        pavement_near_motorway = paved.intersection(ground_corridor)
        self.woody_clearance = unary_union([pavement_near_motorway.buffer(3), median, self.gaps, self.structure_mask])
        self.crown_clearance = unary_union([pavement_near_motorway.buffer(2), median, self.gaps, self.structure_mask])
        self.inferred_mask = unary_union([self.mapped_mask, self.gaps, water, buildings])

    def medians(self):
        regions = []
        for first, road in enumerate(self.axes):
            for second in self.index.query(road.line, predicate="dwithin", distance=46):
                if second <= first:
                    continue
                other = self.axes[second]
                if not road.direction or not other.direction:
                    continue
                pair = []
                for distance in stations(road.line.length, 8):
                    point = road.line.interpolate(distance)
                    aligned = self.alignment(road, distance, other)
                    if aligned is None:
                        pair.append(None)
                    else:
                        pair.append((point, aligned))
                for a, b in zip(pair, pair[1:]):
                    if a and b:
                        quad = Polygon([a[0], b[0], b[1], a[1]])
                        if quad.is_valid and quad.area > .1:
                            regions.append(quad)
        return unary_union(regions)

    def alignment(self, axis, distance, other):
        route, other_route = axis.tags.get("ref"), other.tags.get("ref")
        if route and other_route and not set(route.replace(" ", "").split(";")).intersection(other_route.replace(" ", "").split(";")):
            return None
        point = axis.line.interpolate(distance)
        across = other.line.project(point)
        if across < 3 or across > other.line.length - 3 or not other.direction or not axis.direction:
            return None
        a, b = tangent(axis.line, distance), tangent(other.line, across)
        if a is None or b is None or (a[0] * b[0] + a[1] * b[1]) * axis.direction * other.direction > -.94:
            return None
        target = other.line.interpolate(across)
        dx, dz = target.x - point.x, target.y - point.y
        span = math.hypot(dx, dz)
        if not (axis.width / 2 + other.width / 2 < span < 46):
            return None
        if abs((a[0] * dx + a[1] * dz) / span) > .23:
            return None
        return target

    def protect_mapped(self, source, width):
        """Keep the surveyed alignment and clip its physical footprint at conflicts."""
        near = source.intersection(self.near)
        return source.difference(self.near).union(near.difference(self.mapped_mask.buffer(width / 2 + .10)))

    def pavement_edge(self, point, nx, nz, reach):
        ray = LineString([point, (point.x + nx * reach, point.y + nz * reach)])
        pavement = [part for part in lines(ray.intersection(self.paved)) if part.distance(point) <= .04]
        if not pavement:
            return None
        return max(point.distance(Point(x, z)) for part in pavement for x, z in part.coords)

    def hazard(self, point, nx, nz, edge):
        near = Point(point.x + nx * (edge + 1.1), point.y + nz * (edge + 1.1))
        far = Point(point.x + nx * (edge + 5.6), point.y + nz * (edge + 5.6))
        if self.water.intersects(LineString([near, far])):
            return True
        middle = Point(point.x + nx * (edge + 3.4), point.y + nz * (edge + 3.4))
        level = self.ground.height(near.x, near.y)
        return level - self.ground.height(middle.x, middle.y) > .8 and level - self.ground.height(far.x, far.y) > 1.7

    def infer(self, mapped):
        if not self.axes:
            return []
        reserved = unary_union([
            segment.buffer(row.width / 2 + 1.2) for row in mapped for segment in row.lines
            if segment.intersects(self.near)
        ])
        inner_view = self.view.buffer(-1)
        masks = {kind: unary_union([self.inferred_mask.buffer(width / 2 + .28), reserved])
                 for kind, (width, _) in BARRIER_DIMENSIONS.items()}
        result = []
        for axis in self.axes:
            if axis.tags.get("access") in ("private", "no") or axis.tags.get("motor_vehicle") in ("private", "no"):
                continue
            neighbors = [
                self.axes[i] for i in self.index.query(axis.line, predicate="dwithin", distance=46)
                if self.axes[i] is not axis and self.axes[i].key != axis.key
            ]
            for side, hand in ((1, "left"), (-1, "right")):
                explicit = requested_barrier(axis.tags, hand)
                continuous = []
                for distance in stations(axis.line.length, 4):
                    point = axis.line.interpolate(distance)
                    direct = tangent(axis.line, distance)
                    site = self.candidate(axis, distance, point, direct, neighbors, side, explicit)
                    continuous.append(site)
                for (kind, style), start, finish, segment in runs(continuous):
                    width, height = BARRIER_DIMENSIONS[kind]
                    kept = tuple(part for part in lines(segment.intersection(inner_view).difference(masks[kind])) if part.length >= 11)
                    if kept:
                        identity = f"motorway/{axis.key}/{hand}/{start:.1f}-{finish:.1f}"
                        result.append(Barrier(identity, kind, segment, kept, (), width, height,
                                              style, True))
        return result

    def candidate(self, axis, distance, point, direct, neighbors, side, explicit):
        if direct is None or explicit is False:
            return None
        nx, nz = -direct[1] * side, direct[0] * side
        opposing = []
        for other in neighbors:
            target = self.alignment(axis, distance, other)
            if target is not None and (target.x - point.x) * nx + (target.y - point.y) * nz > 0:
                opposing.append((target.distance(point), other, target))
        if opposing:
            span, other, target = min(opposing, key=lambda item: (item[0], item[1].key))
            other_direct = tangent(other.line, other.line.project(target))
            other_side = "left" if (point.x-target.x)*-other_direct[1]+(point.y-target.y)*other_direct[0] > 0 else "right"
            opposing_request = requested_barrier(other.tags, other_side)
            dx, dz = (target.x - point.x) / span, (target.y - point.y) / span
            inner = self.pavement_edge(point, dx, dz, span)
            outer = self.pavement_edge(target, -dx, -dz, span)
            if inner is None or outer is None:
                return None
            gap = span - inner - outer
            if explicit:
                setback = .65
                # Both explicit rails can fit when each leaves room for its
                # own setback and body. Otherwise keep the first stable owner.
                minimum = 2*setback + (BARRIER_DIMENSIONS[explicit[0]][0] +
                                      BARRIER_DIMENSIONS[opposing_request[0]][0])/2 if opposing_request else 0
                if gap < minimum and axis.key > other.key:
                    return None
                return distance, explicit, (point.x+dx*(inner+setback), point.y+dz*(inner+setback))
            if axis.key > other.key or opposing_request is not None or not (1.45 <= gap <= 6):
                return None
            # A narrow, unquestionably divided median only.
            middle = (inner + span - outer) / 2
            return distance, ("jersey_barrier", "concrete"), (point.x + dx * middle, point.y + dz * middle)
        edge = self.pavement_edge(point, nx, nz, axis.width / 2 + 14)
        if edge is None or edge > axis.width / 2 + 9:
            return None
        if not explicit and not self.hazard(point, nx, nz, edge):
            return None
        return distance, explicit or ("guard_rail", "metal"), (point.x + nx * (edge + .65), point.y + nz * (edge + .65))


def stations(length, step):
    """Leave space at unsurveyed way ends, where joins can change width."""
    return range(8, max(8, math.floor(length - 7)), step)


def runs(samples):
    # Split on missing evidence and changes of type before constructing lines.
    start = 0
    while start < len(samples):
        if samples[start] is None:
            start += 1
            continue
        end = start + 1
        kind = samples[start][1]
        while end < len(samples) and samples[end] is not None and samples[end][1] == kind:
            end += 1
        if end - start >= 4:
            line = LineString([sample[2] for sample in samples[start:end]])
            yield kind, samples[start][0], samples[end - 1][0], line
        start = end


def spans(line, maximum):
    """Short collinear sections follow terrain and give each impact its own owner."""
    points = list(line.simplify(.045, preserve_topology=False).coords)
    for a, b in zip(points, points[1:]):
        length = math.dist(a, b)
        if length < .12:
            continue
        count = math.ceil(length / maximum)
        for index in range(count):
            yield tuple(tuple(x + (y - x) * j / count for x, y in zip(a, b)) for j in (index, index + 1))


def jersey(row, group, face, nav_solids):
    for line in row.lines:
        for p, q in spans(line, 3.2):
            kit = Elevation((p, q), group, face)
            kit.detail_layer = "Jersey barriers"
            kit.collision = True
            h = row.height
            w = row.width / 2
            # Closed trapezoidal New Jersey section with low base kick and narrow crown.
            profile = [(-w, .03), (-w, h * .13), (-w * .56, h * .40), (-w * .32, h),
                       (w * .32, h), (w * .56, h * .40), (w, h * .13), (w, .03)]
            for (a, y), (b, z) in zip(profile, profile[1:] + profile[:1]):
                kit.surface([(kit.span, y, a), (kit.span, z, b), (0, z, b), (0, y, a)], CONCRETE)
            for end in (0, kit.span):
                ring = profile if end == 0 else profile[::-1]
                for i in range(1, len(ring) - 1):
                    kit.surface([(end, y, d) for d, y in (ring[0], ring[i], ring[i + 1])], CONCRETE)
            nav_solids.append(LineString((p, q)).buffer(w, cap_style="flat"))


def guardrail(row, group, face, nav_solids):
    items = []
    for section, line in enumerate(row.lines):
        for index, (p, q) in enumerate(spans(line, 3.7)):
            kit = Elevation((p, q), group, face)
            kit.detail_layer = "Street furniture bodies"
            kit.collision = True
            kit.closed_blocks = True
            batch = group(kit.detail_layer, kit.center, True)
            offset = len(batch[1])
            h = row.height
            width = row.width / 2
            finish = WOOD if row.style == "wood" else STEEL
            post = min(kit.span / 2, .16)
            kit.block(post - min(.055, post), post + min(.055, post), .04, h - .06, -width, width, finish)
            # A solid double-rib section with a recessed web reads as W-beam
            # from either direction. The web supplies uninterrupted collision.
            kit.block(0, kit.span, h - .25, h, -width * .35, width * .35, finish)
            if row.style != "wood":
                for base in (h - .25, h - .095):
                    kit.block(0, kit.span, base, base + .09, -width * .62, width * .62, finish)
            nav_solids.append(LineString((p, q)).buffer(width, cap_style="flat"))
            x, z = kit.center
            identity = f"way/{row.key}" if not row.key.startswith("motorway/") else row.key
            items.append(dict(osm=f"{identity}/guardrail/{section}/{index}", kind="guardrail span",
                              x=round(x, 3), z=round(z, 3), name="", address="",
                              tile=f"[{math.floor(x / 96)},{math.floor(z / 96)}]",
                              body=[offset, len(batch[1]) - offset]))
    return items
