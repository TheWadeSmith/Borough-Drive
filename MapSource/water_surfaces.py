"""Waterline estimates independent of the rendering terrain grid."""
from dataclasses import dataclass
from math import hypot
from statistics import median

import numpy as np
from shapely.geometry import LineString, Point, Polygon
from shapely.geometry.base import BaseGeometry
from shapely.ops import linemerge, split, unary_union
from shapely.strtree import STRtree

from grade_separation import InlandWaterProfile
from hydrography import FLOW_WIDTHS, open_waterway


def polygons(geometry):
    if not geometry.is_empty:
        if geometry.geom_type == "Polygon":
            yield geometry
        else:
            for item in getattr(geometry, "geoms", ()):
                yield from polygons(item)


def lines(geometry):
    if not geometry.is_empty:
        if geometry.geom_type == "LineString":
            yield geometry
        else:
            for item in getattr(geometry, "geoms", ()):
                yield from lines(item)


def descending(values):
    """Pool adjacent uphill samples to retain the underlying downstream grade."""
    blocks = []
    for value in values:
        blocks.append((value, 1))
        while len(blocks) >= 2 and blocks[-2][0] < blocks[-1][0]:
            right, count_right = blocks.pop()
            left, count_left = blocks.pop()
            count = count_left + count_right
            blocks.append(((left * count_left + right * count_right) / count, count))
    return [height for height, count in blocks for _ in range(count)]


@dataclass
class Reach:
    axis: tuple[float, float]
    stations: list[float]
    heights: list[float]

    def project(self, x, z):
        return x * self.axis[0] + z * self.axis[1]

    def height(self, x, z):
        return float(np.interp(self.project(x, z), self.stations, self.heights))

    def patches(self, region):
        """Cut at slope changes so both sides interpolate the same waterline."""
        normal = (-self.axis[1], self.axis[0])
        left, bottom, right, top = region.bounds
        corners = [(x, z) for x in (left, right) for z in (bottom, top)]
        across = [x * normal[0] + z * normal[1] for x, z in corners]
        along = [self.project(x, z) for x, z in corners]
        parts = [region]
        for at in self.stations:
            if not min(along) < at < max(along):
                continue
            def vertex(offset):
                return tuple(d * at + n * offset for d, n in zip(self.axis, normal))
            cutter = LineString([vertex(min(across) - 1), vertex(max(across) + 1)])
            parts = [piece for part in parts
                     for piece in (polygons(split(part, cutter)) if part.crosses(cutter) else (part,))]
        return parts


@dataclass
class Surface:
    footprint: Polygon
    level: float | Reach
    sea: bool = False
    wet_component: Polygon | None = None
    shore: BaseGeometry | None = None

    def height(self, x, z):
        return self.level.height(x, z) if isinstance(self.level, Reach) else self.level

    def patches(self, region):
        return self.level.patches(region) if isinstance(self.level, Reach) else (region,)

    def bed_height(self, terrain):
        distance_to_shore = self.shore.distance

        def height(x, z):
            ground = terrain(x, z) - .025
            distance = 3. if self.shore.is_empty else distance_to_shore(Point(x, z))
            depth = min(1.05, .18 + distance * .52)
            inset = min(1., distance / .35)
            bed = min(ground, self.height(x, z) - depth)
            return ground + (bed - ground) * inset
        return height

    def bed_bands(self):
        remainder = self.footprint
        # An interior ring gives even thin streams a submerged solid bed.
        outline = list(self.footprint.minimum_rotated_rectangle.exterior.coords)
        narrow_side = min(hypot(b[0] - a[0], b[1] - a[1]) for a, b in zip(outline, outline[1:]))
        for edge in sorted({min(.16, narrow_side / 5), .35, 1.7}):
            interior = self.wet_component.buffer(-edge).intersection(self.footprint)
            if interior.is_empty:
                break
            yield from polygons(remainder.difference(interior))
            remainder = interior
        yield from polygons(remainder)


def _sample_level(area, terrain):
    boundary = area.exterior
    count = min(512, max(12, int(boundary.length / 8)))
    values = [terrain(*boundary.interpolate(i / count, normalized=True).coords[0]) for i in range(count)]
    # Low shoreline samples avoid averaging higher banks into the water.
    return float(np.quantile(values, .25)) - .10


def _profile(area, centerlines, terrain, fixed, caps):
    touched = [piece for line in centerlines for piece in lines(line.intersection(area)) if piece.length > .5]
    if not touched:
        return None
    # Map fragments often split at each bridge. Merge them before choosing the
    # downstream direction, then orient it to the mapped flow of the longest way.
    merged = unary_union(touched) if len(touched) > 1 else touched[0]
    if merged.geom_type == "MultiLineString":
        merged = linemerge(merged)
    main = max(lines(merged), key=lambda line: line.length)
    source = max(touched, key=lambda line: line.length)
    start, end = main.coords[0], main.coords[-1]
    dx, dz = end[0] - start[0], end[1] - start[1]
    length = hypot(dx, dz)
    if length < 8 or length < main.length * .25:
        return None
    a, b = source.coords[0], source.coords[-1]
    if dx * (b[0] - a[0]) + dz * (b[1] - a[1]) < 0:
        dx, dz = -dx, -dz
    profile = Reach((dx / length, dz / length), [], [])
    stations, values = [], []
    for line in touched:
        count = max(2, int(line.length / 5) + 1)
        for i in range(count):
            point = line.interpolate(i / (count - 1), normalized=True)
            stations.append(profile.project(point.x, point.y))
            values.append(terrain(point.x, point.y) - .14)
    # Median observations in nonoverlapping ~20 m bins reduce DEM noise from
    # short banks or bridge decks. Interpolation acts along flow only.
    low, high = min(stations), max(stations)
    sample_stations = np.linspace(low, high, max(3, round((high - low) / 20) + 1))
    station_array, value_array = np.asarray(stations), np.asarray(values)
    for index, at in enumerate(sample_stations):
        left = -np.inf if index == 0 else (sample_stations[index - 1] + at) * .5
        right = np.inf if index == len(sample_stations) - 1 else (at + sample_stations[index + 1]) * .5
        selected = value_array[(station_array >= left) & (station_array < right)]
        if len(selected):
            profile.stations.append(float(at))
            profile.heights.append(float(median(selected)))
    profile.heights = descending(profile.heights)

    def interval(geom):
        points = np.asarray(list(_coordinates(geom)))
        positions = points @ profile.axis
        return float(positions.min()), float(positions.max())

    bounds = [(interval(geom), level) for geom, level in fixed]
    limits = [(interval(geom)[0], level) for geom, level in caps]
    if not bounds and not limits:
        return profile
    knots = set(profile.stations)
    for (start, end), _ in bounds:
        knots.update((start, end))
    for start, _ in limits:
        knots.update((start - 20, start))
    ordered = sorted(knots)
    heights = []
    for at in ordered:
        height = profile.height(*(at * direction for direction in profile.axis))
        for (start, end), level in bounds:
            if at < start:
                height = max(height, level)
            elif at > end:
                height = min(height, level)
            else:
                height = level
                break
        for start, ceiling in limits:
            if at >= start:
                height = min(height, ceiling)
        heights.append(height)
    profile.stations = ordered
    profile.heights = heights
    return profile


def _coordinates(geometry):
    if geometry.geom_type == "Polygon":
        yield from geometry.exterior.coords
    elif geometry.geom_type in ("Point", "LineString", "LinearRing"):
        yield from geometry.coords
    else:
        for item in geometry.geoms:
            yield from _coordinates(item)


class WaterSurfaces:
    def __init__(self, water, ocean, polygons_with_tags, ways, nodes, view, decks, terrain, sea_level, landmarks=(), *, flow_lines=(), bridge_limits=()):
        decks = tuple(decks)
        fixed = [Surface(p, sea_level, True) for p in polygons(ocean)]
        inland = water.difference(ocean)
        # Keep the bridge-owner contract: cap against the lowest deck profile
        # over the actual overlap, inclusive of internal road height anchors.
        bridge = InlandWaterProfile(water, decks, terrain)
        spans = [(masks[0], cap) for masks, cap in bridge.spans] + list(bridge_limits)

        def caps_for(area):
            return [(hit, cap) for footprint, cap in spans
                    if (hit := area.intersection(footprint)).area > .001]

        def add_standing(area, level=None):
            for part in polygons(area):
                estimated = _sample_level(part, terrain) if level is None else level
                cap = min((cap for _, cap in caps_for(part)), default=estimated)
                fixed.append(Surface(part, min(estimated, cap)))

        for area, level in landmarks:
            selected = inland.intersection(area)
            add_standing(selected, level)
            inland = inland.difference(selected)

        still_water = [p for _, tags, p in polygons_with_tags
                       if tags.get("water") in ("lake", "pond", "reservoir", "basin", "pool", "lagoon")
                       or tags.get("landuse") in ("reservoir", "basin")
                       or tags.get("leisure") == "swimming_pool"]
        if still_water:
            selected = inland.intersection(unary_union(still_water))
            add_standing(selected)
            inland = inland.difference(selected)

        flow = list(flow_lines)
        for tags, refs in ways.values():
            if tags.get("waterway") not in FLOW_WIDTHS or not open_waterway(tags):
                continue
            points = [nodes[ref] for ref in refs if ref in nodes]
            if len(points) > 1:
                flow.extend(lines(LineString(points).intersection(view)))
        flow_index = STRtree(flow)
        fixed_index = STRtree([surface.footprint for surface in fixed])
        surfaces = list(fixed)
        for area in polygons(inland):
            contacts = [(hit, fixed[index].level) for index in fixed_index.query(area, predicate="intersects")
                        if not (hit := area.intersection(fixed[index].footprint)).is_empty]
            reached = [flow[index] for index in flow_index.query(area, predicate="intersects")]
            caps = caps_for(area)
            level = _profile(area, reached, terrain, contacts, caps)
            if level is None:
                at = _sample_level(area, terrain) if not contacts else contacts[0][1]
                level = min([at] + [cap for _, cap in caps])
            surfaces.append(Surface(area, level))

        components = list(polygons(water))
        component_index = STRtree(components)
        # A render clip is not a bank. Do not ramp the bed back up at an
        # arbitrary district edge or between a river and the lake it enters.
        shores = [component.boundary.difference(view.boundary) for component in components]
        for surface in surfaces:
            at = surface.footprint.representative_point()
            component = component_index.query(at, predicate="within")
            if len(component):
                surface.wet_component = components[component[0]]
                surface.shore = shores[component[0]]
            else:
                surface.wet_component = surface.footprint
                surface.shore = surface.footprint.boundary.difference(view.boundary)

        self.surfaces = surfaces
        self.index = STRtree([surface.footprint for surface in surfaces])
        self.terrain = terrain
        self.ocean_conflicts = sum(cap < sea_level for _, cap in caps_for(ocean))

    def height(self, x, z):
        point = Point(x, z)
        hits = self.index.query(point, predicate="dwithin", distance=.00001)
        if len(hits):
            return self.surfaces[min(hits)].height(x, z)
        return self.terrain(x, z) - .14
