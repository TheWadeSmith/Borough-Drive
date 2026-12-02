"""Separate drivable decks from the surface directly below them."""
import math
import numpy as np
from shapely.geometry import Point
from shapely.ops import unary_union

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
