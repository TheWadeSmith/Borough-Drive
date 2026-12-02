"""Separate drivable decks from the surface directly below them."""
import math
import numpy as np
from shapely.geometry import Point
from shapely.ops import unary_union
from shapely.strtree import STRtree

BRIDGE_SOFFIT_DEPTH = .45

class Deck:
    def __init__(self,line,width,footprint,kind,ground):
        self.line=line;self.width=width;self.footprint=footprint;self.kind=kind
        self.length=line.length
        self.anchors={0:ground.height(*line.coords[0]),self.length:ground.height(*line.coords[-1])}
        self.controlled=False
    def clearance(self,lower,ground):
        cross=self.line.intersection(lower)
        points=[cross] if cross.geom_type=="Point" else [p for p in getattr(cross,"geoms",()) if p.geom_type=="Point"]
        for p in points:
            d=self.line.project(p)
            if min(d,self.length-d)<3:continue
            h=ground.height(p.x,p.y)
            grade=self.height(p.x,p.y)
            self.anchors[d]=max(grade,h+5.0) if self.kind=="bridge" else min(grade,h-4.8)
            self.controlled=True
    def height(self,x,z):
        at=self.line.project(Point(x,z))
        ds=sorted(self.anchors)
        return float(np.interp(at,ds,[self.anchors[d] for d in ds]))

class InlandWaterProfile:
    """Keep mapped inland water below a real overlapping road bridge."""
    transition = 8.

    def __init__(self, water, decks, base_height):
        self.base_height = base_height
        self.spans = []
        for deck in decks:
            if deck.kind != "bridge":
                continue
            wet = water.intersection(deck.footprint)
            if wet.area < 1:
                continue
            # Bound the lowest part of the deck over the wet footprint. Include
            # profile knots because an interior kink can sit below either bank.
            stations = [deck.line.project(Point(x,z))
                        for part in _polygons(wet) for x,z in part.exterior.coords]
            low, high = min(stations), max(stations)
            heights = [deck.height(*deck.line.interpolate(at).coords[0]) for at in (low, high)]
            heights.extend(height for at,height in deck.anchors.items() if low <= at <= high)
            ceiling = min(heights) - BRIDGE_SOFFIT_DEPTH - .15
            masks = [deck.footprint] + [deck.footprint.buffer(distance)
                                      for distance in (2., 4., self.transition)]
            self.spans.append((masks, ceiling))
        self.index = STRtree([masks[-1] for masks,_ in self.spans])

    def height(self, x, z):
        base = self.base_height(x,z)
        if not self.spans:
            return base
        point = Point(x,z)
        result = base
        for index in self.index.query(point, predicate="intersects"):
            masks, ceiling = self.spans[index]
            remaining = max(0., 1. - masks[0].distance(point)/self.transition)
            blend = remaining*remaining*(3. - 2.*remaining)
            result = min(result, base - max(0., base-ceiling)*blend)
        return result

    def bed_height(self, x, z, height):
        if not self.spans:
            return height
        point = Point(x,z)
        for index in self.index.query(point, predicate="intersects"):
            masks, ceiling = self.spans[index]
            if masks[0].covers(point):
                height = min(height, ceiling - .05)
        return height

    def patches(self, region):
        # Partition only existing water, using the same boundary vertices on
        # both sides. This keeps coarse terrain triangles from bridging the cap.
        parts = [region]
        for index in sorted(self.index.query(region, predicate="intersects")):
            masks, _ = self.spans[index]
            for boundary in masks:
                split = []
                for area in parts:
                    if boundary.covers(area) or boundary.disjoint(area):
                        split.append(area)
                    else:
                        split.extend(_polygons(area.intersection(boundary)))
                        split.extend(_polygons(area.difference(boundary)))
                parts = split
        return parts


def _polygons(geometry):
    if geometry.is_empty:
        return
    if geometry.geom_type == "Polygon":
        yield geometry
    else:
        for part in getattr(geometry, "geoms", ()):
            yield from _polygons(part)


def ground_road_surface(roads, on_ground, decks):
    """Ground navigation keeps real roads beneath decks, but no deck shadows."""
    if not decks:
        return roads
    separated = unary_union([deck.footprint for deck in decks.values()])
    return roads.difference(separated.difference(on_ground))


def clear_bridge_lane(line, decks, ground, wall_width, wall_height):
    """Keep ground-level walls out of a bridge deck when the terrain model merges their elevations."""
    for deck in decks:
        if deck.kind != "bridge" or not line.crosses(deck.line):
            continue
        hit = line.intersection(deck.line)
        points = [hit] if hit.geom_type == "Point" else [part for part in hit.geoms if part.geom_type == "Point"]
        if any(deck.height(p.x,p.y) <= ground.height(p.x,p.y) + wall_height + .4 for p in points):
            line = line.difference(deck.footprint.buffer(wall_width / 2 + .12))
    return line
