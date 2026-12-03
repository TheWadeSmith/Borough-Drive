"""Metric, non-colliding details on observed town paving."""
from collections import Counter
import math
import random

import mapbox_earcut as earcut
import numpy as np
from shapely import prepare, union_all
from shapely.geometry import LineString, Point, Polygon
from shapely.geometry.polygon import orient
from shapely.strtree import STRtree

CAST = "District finish castconcrete"
FINISH_TAG = " / "
BROOM_SUFFIX = FINISH_TAG+"broomconcrete"
CAST_SUFFIX = FINISH_TAG+"castconcrete"
GRAVEL_SUFFIX = FINISH_TAG+"gravel"
IRON = "District finish worniron"
MARKS = "Kerb weathering pavement marks"
TACTILE = "Kerb weathering tactile panels"


def polygons(geometry):
    if geometry.geom_type == "Polygon":
        if geometry.area > .00004:
            yield orient(geometry, 1)
    else:
        for part in getattr(geometry, "geoms", ()):
            yield from polygons(part)


def local(x, z, bearing, along, across):
    dx, dz = bearing
    return x + dx * along - dz * across, z + dz * along + dx * across


def slab(x, z, bearing, length, width):
    return Polygon([local(x, z, bearing, a * length, b * width)
                    for a, b in ((-.5, -.5), (.5, -.5), (.5, .5), (-.5, .5))])


class SurfaceDetails:
    def __init__(self, ground, group, face, cap=10_000):
        self.ground, self.group, self.face = ground, group, face
        self.remaining = cap

    def draw(self, layer, shape, level, tint, mode=0, uv=None):
        return self.draw_batch(layer, ((shape, level, tint, mode, uv),))

    def draw_batch(self, layer, surfaces):
        """Stage all terrain-clipped surfaces before allocating mesh or spending budget."""
        remaining = self.remaining
        if remaining <= 0:
            return False
        staged = []
        for shape, level, tint, mode, uv in surfaces:
            if shape.is_empty:
                return False
            batch = []
            for cell in self.ground.patches(shape):
                for part in polygons(cell):
                    rings = [list(ring.coords)[:-1] for ring in (part.exterior, *part.interiors)]
                    xy = [p for ring in rings for p in ring]
                    ids = earcut.triangulate_float64(np.asarray(xy, dtype=np.float64),
                        np.cumsum([len(ring) for ring in rings], dtype=np.uint32))
                    if len(ids):
                        batch.append((xy, ids.reshape(-1, 3)[:, ::-1].ravel().tolist()))
            cost = sum(len(ids) // 3 for _, ids in batch)
            if not cost or cost > remaining:
                return False
            remaining -= cost
            staged.append((shape.centroid, level, tint, mode, uv, batch))
        if not staged:
            return False
        for at, level, tint, mode, uv, batch in staged:
            group = self.group(layer, (at.x, at.y), False)
            for xy, ids in batch:
                self.face(group, [(x, level, z) for x, z in xy], [uv(*p) for p in xy] if uv else xy,
                          tint, mode, ids)
        self.remaining = remaining
        return True

def broom_projection(slab):
    """Return metric UVs for single-run slabs. V follows the transverse broom pull."""
    if slab.area < 1.5:
        return None
    frame = slab.minimum_rotated_rectangle
    if frame.geom_type != "Polygon" or slab.area < .62*frame.area:
        return None
    ring = list(frame.exterior.coords)
    a, b = max(zip(ring, ring[1:]), key=lambda edge: math.dist(*edge))
    length = math.dist(a,b)
    width = frame.area/length
    if width < .75 or length < 1.16*width:
        return None
    u = ((b[0]-a[0])/length,(b[1]-a[1])/length)
    if u[0] < -1e-8 or (abs(u[0]) <= 1e-8 and u[1] < 0):
        u = (-u[0],-u[1])
    return u,(-u[1],u[0])


def connected_parking_aprons(unspecified, asphalt_footprints, obstacles):
    """Match only the road-side portion of explicitly paved, unspecified parking."""
    asphalt = STRtree(asphalt_footprints)
    matches = []
    for lot in unspecified:
        hits = asphalt.query(lot, predicate="dwithin", distance=.35)
        if not len(hits):
            continue
        street = union_all(asphalt.geometries[hits])
        frontage = lot.intersection(street.buffer(5.25)).difference(obstacles)
        matches.extend(polygons(frontage))
    return union_all(matches, grid_size=.025).difference(obstacles)


def concrete_kerbs(ways, nodes):
    """Index mapped at-grade concrete curb evidence independently from sidewalk material."""
    lines = []
    for tags, refs in ways.values():
        if tags.get("barrier") != "kerb" or tags.get("material") != "concrete":
            continue
        if tags.get("layer","0") not in ("","0") or tags.get("bridge","no") != "no" or tags.get("tunnel","no") != "no":
            continue
        if len(refs) > 1 and all(n in nodes for n in refs):
            lines.append(LineString([nodes[n] for n in refs]))
    return STRtree(lines)


def concrete_kerb_fit(index, a, b):
    if not len(index):
        return False
    segment = LineString([a,b])
    for i in index.query(segment, predicate="dwithin", distance=.24):
        touch = index.geometries[int(i)].buffer(.24).intersection(segment)
        if touch.length >= .75*segment.length:
            return True
    return False


def paint_wear(paint):
    """Subtract sparse centimetre-scale chips within one existing paint stroke."""
    if paint.area < .20:
        return paint
    left, bottom, right, top = paint.bounds
    # Sample evenly along the long axis; the cap is independent of district size.
    count = min(5, 1 + int(max(right - left, top - bottom) / 3))
    rng = random.Random(f"{left:.2f}/{bottom:.2f}/{right:.2f}/{top:.2f}")
    chips = []
    for i in range(count):
        f = (i + rng.uniform(.21, .79)) / count
        x = left + (right - left) * (f if right - left >= top - bottom else rng.random())
        z = bottom + (top - bottom) * (f if top - bottom > right - left else rng.random())
        if paint.distance(Point(x, z)) <= .03:
            chips.append(slab(x, z, (1., 0.), rng.uniform(.032, .077), rng.uniform(.016, .042)))
    return paint.difference(union_all(chips)) if chips else paint


def draw_tactile(detail, center, bearing, landing, tone=(216, 167, 78)):
    """A low-profile detectable-warning panel on an existing lowered walk."""
    x, z = center
    panel = slab(x, z, bearing, .58, .96)
    # The panel lies entirely on the sidewalk; the road and ramp collision are separate.
    if not landing.covers(panel):
        return False
    domes = [Point(local(x, z, bearing, a * .067, b * .067)).buffer(.014, quad_segs=1)
             for a in range(-3, 4) for b in range(-6, 7)]
    dome_tone = tuple(min(c + 12, 255) for c in tone)
    return detail.draw_batch(TACTILE, (
        (panel, .124, tone, 0, None),
        (union_all(domes), .129, dome_tone, 0, None),
    ))


def draw_outlet(detail, at, bearing, landing, channel=False):
    """Represent a covered drain path on an explicitly mapped sidewalk outlet."""
    x, z = at
    length = 1.05 if channel else .38
    outer = slab(x, z, bearing, length, .18 if channel else .21)
    if not landing.covers(outer) or detail.remaining < 60:
        return False
    if not detail.draw(CAST, outer, .124, (154, 149, 135)):
        return False
    detail.draw(MARKS, slab(x, z, bearing, length*.88, .088), .127, (52, 53, 48))
    for offset in (-.31, -.12, .12, .31) if channel else (-.17, .17):
        a, b = local(x, z, bearing, offset*length, 0)
        detail.draw(IRON, slab(a, b, bearing, .022, .115), .130, (107, 102, 92))
    return True


def bake_walk_details(play, walks, blocks, roads, curb_ramps, nodes, node_tags, ground, group, face):
    """Mapped endpoints get warning panels, tree-edge walks get occasional seams."""
    detail = SurfaceDetails(ground, group, face)
    counts = Counter()
    bounds = play.intersection(walks).difference(blocks).difference(roads)
    prepare(bounds)
    walks_index = STRtree(list(polygons(bounds)))
    ramps = STRtree(curb_ramps)
    used = set()
    for key, tags in sorted(node_tags.items()):
        if detail.remaining <= 0:
            break
        if key not in nodes or tags.get("tactile_paving") != "yes" or tags.get("kerb") not in ("lowered", "flush"):
            continue
        if (tags.get("level", "0") not in ("", "0") or tags.get("layer", "0") not in ("", "0")
                or tags.get("location") == "underground"):
            continue
        pt = Point(nodes[key])
        hits = ramps.query_nearest(pt, max_distance=1.6)
        if not len(hits) or roads.distance(pt) > 1.45:
            continue
        line = ramps.geometries[int(hits[0])]
        a, b = line.coords[0], line.coords[-1]
        dist = math.dist(a, b)
        if dist <= .1:
            continue
        bearings = ((b[0]-a[0])/dist, (b[1]-a[1])/dist)
        for sign in (1, -1):
            direction = tuple(n * sign for n in bearings)
            for distance in (.28, .50, .70):
                center = local(pt.x, pt.y, direction, distance, 0)
                cell = tuple(round(c) for c in center)
                if cell in used:
                    break
                if draw_tactile(detail, center, direction, bounds):
                    used.add(cell)
                    counts["mappedTactilePanels"] += 1
                    break
            else:
                continue
            break

    outlet_sites = set()
    road_edge = roads.boundary
    for key, tags in sorted(node_tags.items()):
        if detail.remaining < 80:
            break
        if (key not in nodes or tags.get("location") in ("underground","indoor","roof")
                or tags.get("level","0") not in ("","0") or tags.get("layer","0") not in ("","0")
                or tags.get("indoor") == "yes"):
            continue
        channel = tags.get("man_made") == "drainage_channel" and tags.get("covered") == "yes"
        outlet = tags.get("man_made") == "downspout" or (tags.get("man_made") == "drainage_outlet"
                                                        and tags.get("drainage") == "downspout")
        if not (channel or outlet):
            continue
        pt = Point(nodes[key])
        cell = (round(pt.x),round(pt.y))
        if cell in outlet_sites or not bounds.covers(pt) or not roads.dwithin(pt,7):
            continue
        target = road_edge.interpolate(road_edge.project(pt))
        length = pt.distance(target)
        if length < .18:
            continue
        direction = ((target.x-pt.x)/length,(target.y-pt.y)/length)
        if draw_outlet(detail, nodes[key], direction, bounds, channel):
            outlet_sites.add(cell)
            counts["mappedCoveredChannels" if channel else "mappedDownspoutOutlets"] += 1

    root_cells = Counter()
    for key, tags in sorted(node_tags.items()):
        if detail.remaining < 50:
            break
        if tags.get("natural") != "tree" or key not in nodes:
            continue
        x, z = nodes[key]
        tile = (math.floor(x / 96), math.floor(z / 96))
        if root_cells[tile] >= 2 or not play.covers(Point(x, z)):
            continue
        tree = Point(x, z)
        rng = random.Random(key)
        if rng.random() > .58:
            continue
        hits = walks_index.query_nearest(tree, max_distance=1.60)
        if not len(hits):
            continue
        walk = walks_index.geometries[int(hits[0])]
        gap = walk.distance(tree)
        if gap < .25:
            continue
        edge = walk.boundary
        start = edge.interpolate(edge.project(tree))
        dx, dz = (start.x-x)/gap, (start.y-z)/gap
        direction = (dx, dz)
        points = [local(x, z, direction, gap + along, across)
                  for along, across in ((.23, 0), (.48, -.06), (.72, .06), (1.12, .15))]
        fissure = LineString(points).buffer(.012, cap_style="flat", join_style="bevel")
        if bounds.covers(fissure) and detail.draw(MARKS, fissure, .126, (101, 93, 82)):
            root_cells[tile] += 1
            counts["rootHeaveSeams"] += 1

    joint_cells = Counter()
    for walk in walks_index.geometries:
        if detail.remaining < 35:
            break
        if not 5 <= walk.area <= 65:
            continue
        q = walk.representative_point()
        tile = (math.floor(q.x / 96), math.floor(q.y / 96))
        if joint_cells[tile] >= 3:
            continue
        frame = walk.minimum_rotated_rectangle
        perimeter = list(frame.exterior.coords)
        a, b = max(zip(perimeter, perimeter[1:]), key=lambda edge: math.dist(*edge))
        length = math.dist(a,b)
        direction = ((b[0]-a[0])/length,(b[1]-a[1])/length)
        short = frame.area / length
        if length < 3.8 or not .85 <= short <= 3.5:
            continue
        for offset in (-.20,.20)[:3-joint_cells[tile]]:
            x, z = local(q.x,q.y,direction,offset*length,0)
            seam = slab(x,z,direction,.022,short*.96)
            if walk.covers(seam) and detail.draw(MARKS,seam,.123,(123,116,106)):
                joint_cells[tile] += 1
                counts["sidewalkExpansionJoints"] += 1
    counts["walkDetailTriangles"] = 10_000 - detail.remaining
    return dict(counts)
