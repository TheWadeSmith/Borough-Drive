"""At-grade driveway joins without raised slab edges across a through carriageway."""
from shapely import get_parts, union_all
from shapely.geometry import Point
from shapely.strtree import STRtree

# The roadway sheet continues underneath surveyed paving. Keep a small
# separation for the surface render and place its contact at near-road grade.
ROAD_TOP = -.022
SLAB_TOP = .12
TAPER = 2.4


def through_road(road):
    tags = road.tags
    return (road.kind == "ground"
            and tags.get("motor_vehicle", tags.get("vehicle", tags.get("access"))) not in
                ("no", "private", "destination", "customers")
            and (tags.get("highway") != "service" or tags.get("service") == "alley"))


class DrivewayJoins:
    def __init__(self, roads, driveways, ground, protected):
        self.ground = ground
        axes = STRtree([road.footprint for road in roads
                        if through_road(road) and not road.footprint.is_empty])
        keepout = protected.buffer(TAPER+.05) if not protected.is_empty else protected
        components = []
        contacts = []
        for slab in get_parts(union_all(driveways)):
            if slab.geom_type != "Polygon":
                continue
            hits = axes.query(slab, predicate="intersects")
            if not len(hits):
                continue
            contact = union_all([part for i in hits for part in get_parts(axes.geometries[i].intersection(slab))
                                 if part.geom_type in ("Polygon", "MultiPolygon")])
            if keepout.intersects(contact):
                contact = contact.difference(keepout)
            if contact.area >= .015:
                components.append(slab)
                contacts.append(contact)
        self.components = STRtree(components)
        self.contacts = contacts

    def local_road(self, slab):
        # Resolve the contact from the same connected driveway before material
        # clipping. Adjacent concrete and asphalt meet at the same height.
        hits = self.components.query(slab, predicate="intersects")
        return union_all([self.contacts[i] for i in hits
                          if self.components.geometries[i].intersection(slab).area > .00001])

    def ordinary_area(self, surface, pieces):
        """Level-shop/parking decorations cannot sit on the lowered join."""
        ordinary = []
        for slab in pieces(surface, "Polygon"):
            road = self.local_road(slab)
            ordinary.append(slab if road.is_empty else slab.difference(road.buffer(TAPER, quad_segs=6)))
        return union_all(ordinary)

    def draw(self, flat, pieces, layer, slab, color, mode, **kwargs):
        road = self.local_road(slab)
        if road.is_empty:
            flat(layer, slab, SLAB_TOP, color, mode, True, **kwargs)
            return

        near = slab.intersection(road)
        for piece in pieces(near, "Polygon"):
            flat(layer, piece, ROAD_TOP, color, mode, True, **kwargs)
        far = slab.difference(road)
        # Give the taper its own stations. Sampling one large triangle across
        # both levels would make the height depend on a polygon's triangulation.
        grade = self.height(road)
        for distance in (.6, 1.2, 1.8, TAPER):
            boundary = road.buffer(distance, quad_segs=6)
            rim = far.intersection(boundary)
            for piece in pieces(rim, "Polygon"):
                flat(layer, piece, grade, color, mode, True, **kwargs)
            far = far.difference(boundary)
        for piece in pieces(far, "Polygon"):
            flat(layer, piece, SLAB_TOP, color, mode, True, **kwargs)

    def height(self, road):
        def absolute(x, z):
            ratio = min(1., road.distance(Point(x, z))/TAPER)
            return self.ground(x, z) + ROAD_TOP + (SLAB_TOP-ROAD_TOP)*ratio**2*(3.-2.*ratio)
        return absolute
