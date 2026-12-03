"""Street furniture clearance in district metres. Holes preserve islands."""
import base64
import math

import mapbox_earcut as earcut
import numpy as np
from shapely import prepare
from shapely.affinity import translate
from shapely.geometry import LineString, MultiPoint, Point, Polygon
from shapely.ops import unary_union

STREET_FITTINGS = frozenset(("telephone booth","telephone kiosk","mailbox","bench","litter bin","recycling bin",
    "news box","notice column","planter","street cabinet","fire hydrant","drinking fountain","bicycle rack",
    "bus stop","newsstand","ticket kiosk","flagpole","picnic table","trail sign","shelter","picnic shelter"))


def movements(roads, pavement, surveys, parking=None, *, aisle_surfaces=None):
    areas=[roads,*pavement.driveways]
    areas.extend(poly for (kind,_),poly in surveys.surfaces.items() if kind=="Driveway")
    parking=parking or {}
    aisle_surfaces=aisle_surfaces or {}
    for lot in parking.get("lots",[]):
        if lot.get("id") in aisle_surfaces:
            areas.append(aisle_surfaces[lot["id"]])
        else:
            for points in lot.get("aisles",[]):
                if len(points)>=2:areas.append(LineString(points).buffer(2.8))
        entry=lot.get("entry")
        if entry:areas.append(LineString(entry.get("route") or [entry["road"],entry["inside"]]).buffer(2.55))
    for site in parking.get("stations",[]):
        for entry in site.get("entries",[]):
            areas.append(LineString(entry.get("route") or [entry["road"],entry["inside"]]).buffer(2.9))
    return unary_union(areas)


def encode(surface):
    # Exact triangles including holes, shared with the runtime oriented footprint check.
    from shapely import get_parts
    parts=get_parts(get_parts(surface))
    triangles=[]
    for poly in parts:
        if poly.geom_type!="Polygon" or poly.is_empty:continue
        rings=[list(r.coords)[:-1] for r in (poly.exterior,*poly.interiors)]
        xy=np.asarray([pt for ring in rings for pt in ring],dtype=np.float64)
        indices=earcut.triangulate_float64(xy,np.cumsum([len(r) for r in rings],dtype=np.uint32))
        triangles.append(xy[indices].astype("<f4").tobytes())
    return base64.b64encode(b"".join(triangles)).decode("ascii")


class FurnitureSpace:
    def __init__(self, traffic, crossings, entrances, sidewalks):
        self.traffic=traffic
        self.protected=unary_union([traffic,entrances,*crossings])
        self.sidewalks=sidewalks
        prepare(self.protected)
        self.occupied=[]

    def place(self, outline, center, toward, walls, movable):
        if not self.protected.intersects(outline):return (0.,0.)
        if not movable or self.sidewalks.is_empty:return None
        nx,nz=toward
        # Search the original kerb face only. Require a continuous pedestrian
        # strip behind the complete object and a clear route past its two ends.
        for distance in (.4,.8,1.2,1.6,2.,2.4):
            for shift in (0.,-.45,.45):
                dx,dz=-nx*distance+nz*shift,-nz*distance-nx*shift
                moved=translate(outline,dx,dz)
                inner=translate(moved,-nx*1.25,-nz*1.25)
                corridor=unary_union([moved,inner]).convex_hull.buffer(.08)
                if (self.sidewalks.covers(corridor) and not self.protected.intersects(corridor)
                        and not len(walls.query(corridor,predicate="intersects"))
                        and not any(corridor.intersects(s) for s in self.occupied)):
                    return dx,dz
        return None
