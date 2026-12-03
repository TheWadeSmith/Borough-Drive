"""Surface-only wear and closed ironwork on generated at-grade roads."""
from collections import Counter, defaultdict
import math
import random

import mapbox_earcut as earcut
import numpy as np
from shapely import prepare, union_all
from shapely.geometry import LineString, Point, Polygon
from shapely.geometry.polygon import orient
from shapely.strtree import STRtree

from carriageways import measured_width

ROAD_KINDS = {"primary", "secondary", "tertiary", "unclassified", "residential", "living_street", "service"}
HARD = {"asphalt", "paved", "concrete", "concrete:plates", "concrete:lanes"}
LAYER = "Kerb weathering"
ROAD_LEVEL = -.025
MAX_TRIANGLES = 24_000


def mapped_hardware(tags):
    if (tags.get("location") in ("underground", "underwater", "indoor", "roof", "rooftop")
            or tags.get("layer", "0") not in ("", "0") or tags.get("level", "0") not in ("", "0")
            or tags.get("indoor") == "yes"):
        return None
    if tags.get("man_made") == "storm_drain" or tags.get("manhole") in ("drain", "storm_drain"):
        return "inlet"
    if tags.get("man_made") == "manhole":
        return {"sewer": "sewer cover", "stormwater": "storm cover"}.get(tags.get("manhole"), "utility cover")
    return None


def faces(geom):
    for part in getattr(geom, "geoms", (geom,)):
        if part.geom_type == "Polygon" and part.area > .00004:
            yield orient(part, 1)


def axis(line, station, d=.55):
    a, b = line.interpolate(max(0, station-d)), line.interpolate(station+d)
    span = a.distance(b)
    if span > .10:
        return (b.x-a.x)/span, (b.y-a.y)/span
    return None


def point(x, z, heading, u, v):
    dx, dz = heading
    return x+dx*u-dz*v, z+dz*u+dx*v


def rectangle(x, z, heading, length, width):
    return Polygon([point(x,z,heading,u,v) for u,v in
                    ((-length/2,-width/2),(length/2,-width/2),(length/2,width/2),(-length/2,width/2))])


def mix(a, b, t):
    return tuple(round(x+(y-x)*t) for x,y in zip(a,b))


def finish(seed, concrete):
    rng = random.Random(seed)
    if concrete:
        return mix((156,152,144),(190,187,177),rng.random()), 5
    return mix((64,70,73),(111,113,113),rng.random()), 4


def cut_kerb_finishes(finishes, exposed):
    """Reveal approved decals under the decorative kerb strip, without changing pavement."""
    cuts = STRtree(exposed)
    for finish in finishes:
        hits = cuts.query(finish,predicate="intersects")
        yield finish.difference(union_all(cuts.geometries[hits])) if len(hits) else finish


def bake(play, roads, concrete, kerbs, road_query, polygons, aprons, blocked, openings, nodes,
         node_tags, city_records, ground, group, face, receipt=None, *, exposed=None):
    """Layer on exact ground faces. Collision and the base pavement are untouched."""
    counts = Counter()
    if roads.is_empty and not aprons:
        return {}
    for geom in (play,roads,concrete,blocked,openings):
        prepare(geom)
    road_rows = [(tags,line) for _,tags,line,_,_ in road_query if tags.get("highway") in ROAD_KINDS
                 and tags.get("bridge","no") == tags.get("tunnel","no") == "no"
                 and tags.get("layer","0") in ("","0")]
    street_index = STRtree([line for _,line in road_rows])
    kerb_index = STRtree(kerbs)
    developed = STRtree([p for _,tags,p in polygons if tags.get("landuse") in
                         ("commercial","retail","industrial","construction")])
    iron_cells = defaultdict(list)
    stains_by_tile = defaultdict(list)
    tiles = Counter()
    remaining = MAX_TRIANGLES
    rng = random.Random(106519)

    def street(q):
        hits = street_index.query_nearest(q,max_distance=12)
        return road_rows[int(hits[0])] if len(hits) else ({},None)

    def fits(geom, surface, margin=.03):
        return (play.covers(geom) and surface.covers(geom) and not blocked.intersects(geom)
                and not openings.intersects(geom.buffer(margin,quad_segs=1)))

    def draw(kind, geom, level, tint, mode=0, uv=None):
        nonlocal remaining
        if remaining <= 0:
            return False
        batch = []
        for cell in ground.patches(geom):
            for poly in faces(cell):
                rings = [list(r.coords)[:-1] for r in (poly.exterior,*poly.interiors)]
                xyz = [v for ring in rings for v in ring]
                tris = earcut.triangulate_float64(np.asarray(xyz,dtype=np.float64),
                    np.cumsum([len(r) for r in rings],dtype=np.uint32))
                if len(tris):
                    batch.append((xyz,tris.reshape(-1,3)[:,::-1].ravel().tolist()))
        cost = sum(len(ids)//3 for _,ids in batch)
        if not cost or cost > remaining:
            return False
        remaining -= cost
        center = geom.centroid
        layer = group(LAYER+" "+kind,(center.x,center.y),False)
        for xyz,ids in batch:
            face(layer,[(x,level,z) for x,z in xyz],[uv(x,z) if uv else (x,z) for x,z in xyz],tint,mode,ids)
        return True

    def curb_at(q):
        hits = kerb_index.query_nearest(q,max_distance=1.65)
        if not len(hits):
            return None
        line = kerbs[int(hits[0])]
        s = line.project(q)
        return line, s

    def gutter(line, s, inset):
        heading = axis(line,s)
        if heading is None:
            return None
        at = line.interpolate(s)
        for sign in (1,-1):
            here = point(at.x,at.y,heading,0,inset*sign)
            if roads.covers(Point(here)) and not roads.covers(Point(point(at.x,at.y,heading,0,-.24*sign))):
                return at,heading,sign,here
        return None

    def nearby_iron(geom, distance):
        left,bottom,right,top = geom.bounds
        for i in range(math.floor((left-distance)/4),math.floor((right+distance)/4)+1):
            for j in range(math.floor((bottom-distance)/4),math.floor((top+distance)/4)+1):
                if any(geom.dwithin(q,distance) for q in iron_cells.get((i,j),())):
                    return True
        return False

    def iron(key, kind, x, z, heading, size, source, inferred=False, mapped_at=None):
        q = Point(x,z)
        if nearby_iron(q,1.05):
            return False
        if kind == "inlet":
            length,width = size,.36
            shape = rectangle(x,z,heading,length,width)
        else:
            shape = q.buffer(size/2,quad_segs=4)
        if not fits(shape,roads,.10):
            return False
        height = [ground.height(a,b) for a,b in shape.exterior.coords]
        if max(height)-min(height) > (.12 if kind=="inlet" else .18):
            return False
        if not draw("ironwork",shape,ROAD_LEVEL+.005,(61,58,54)):
            return False
        if exposed is not None:
            exposed.append(shape)
        if kind == "inlet":
            # Closed grating: dark slots are flush shading, not holes.
            for i in range(-3,4):
                a,b = point(x,z,heading,i*length/9,0)
                draw("ironwork",rectangle(a,b,heading,.024,.258),ROAD_LEVEL+.008,(29,29,28))
            draw("ironwork",rectangle(x,z,heading,length*.88,.026),ROAD_LEVEL+.009,(85,81,74))
        else:
            draw("ironwork",q.buffer(size*.408,quad_segs=4),ROAD_LEVEL+.008,
                 (89,82,71) if kind=="sewer cover" else (79,77,71))
            for d in (-.13,0,.13):
                a,b = point(x,z,heading,0,d*size/.65)
                draw("ironwork",rectangle(a,b,heading,size*.52,.018),ROAD_LEVEL+.010,(54,52,48))
        iron_cells[math.floor(x/4),math.floor(z/4)].append(q)
        counts[("inferred " if inferred else "mapped ")+kind] += 1
        if receipt is not None:
            record = dict(id=key,kind=kind,x=round(x,3),z=round(z,3),source=source,
                          basis="fitted gutter and terrain" if inferred else "mapped point with surface fit")
            if mapped_at is not None:
                record["surfaceFitOffsetM"] = round(q.distance(mapped_at),3)
            receipt.append(record)
        return True

    explicit = [(key,kind,xy,diameter,source) for key,kind,xy,diameter,source in city_records]
    for key,tags in sorted(node_tags.items()):
        kind = mapped_hardware(tags)
        if kind and key in nodes:
            explicit.append(("node/"+key,kind,nodes[key],measured_width(tags.get("diameter","")),"OpenStreetMap"))
    mapped_sites = STRtree([Point(xy) for _,_,xy,_,_ in explicit])
    for key,kind,xy,diameter,source in explicit:
        q = Point(xy)
        if not play.covers(q) or not roads.dwithin(q,1.65):
            continue
        road_tags,line = street(q)
        if line is None:
            continue
        if kind == "inlet":
            found = curb_at(q)
            fitted = gutter(*found,.29) if found else None
            if fitted:
                _,heading,_,xy = fitted
                if q.distance(Point(xy)) <= 1.65:
                    iron(key,kind,*xy,heading,.67,source,mapped_at=q)
        else:
            heading = axis(line,line.project(q)) or (1.,0.)
            size = diameter if diameter and .43 <= diameter <= 1.00 else .67
            iron(key,kind,*xy,heading,size,source,mapped_at=q)

    # Wear follows actual kerb lines and on-grade road surfaces. Leave kerb openings alone.
    for line in kerbs:
        s = rng.uniform(2,11)
        while s < line.length-2 and remaining > 0:
            at = s
            s += rng.uniform(9,23)
            fitted = gutter(line,at,.30)
            if not fitted:
                continue
            q,heading,sign,xy = fitted
            tags,_ = street(q)
            if not tags or tags.get("surface","") not in HARD|{""}:
                continue
            tile = math.floor(q.x/96),math.floor(q.y/96)
            if tiles[tile,"wear"] >= 15:
                continue
            busy = tags.get("highway") in ("primary","secondary","tertiary") or len(developed.query(q,predicate="dwithin",distance=20))>0
            residential = tags.get("highway") in ("residential","living_street")
            is_concrete = concrete.covers(Point(xy))
            if not is_concrete and rng.random() < (.83 if busy else .50):
                length,width = rng.uniform(.65,2.6),rng.uniform(.23,.61)
                x,z = point(q.x,q.y,heading,0,.06*sign)
                shape = Polygon([point(x,z,heading,u,v*sign) for u,v in
                    ((-length,0),(-.60*length,.57*width),(.07*length,width),
                     (.84*length,.62*width),(length,0))])
                if fits(shape,roads) and not concrete.intersects(shape):
                    tx,tz = tile
                    prior = [p for x in range(tx-1,tx+2) for z in range(tz-1,tz+2)
                             for p in stains_by_tile.get((x,z),()) if shape.intersects(p)]
                    if prior:
                        shape = shape.difference(union_all(prior))
                    def uv(a,b):
                        return (min(1.,abs((b-z)*heading[0]-(a-x)*heading[1])/width),0.)
                    if draw("stains",shape,ROAD_LEVEL+.003,(86,93,97),30,uv):
                        stains_by_tile[tile].append(shape)
                        if exposed is not None:
                            exposed.append(shape)
                        tiles[tile,"wear"] += 1
                        counts["gutterPatches"] += 1
            if not (busy or residential) or tiles[tile,"inlet"] >= 2 or rng.random() > (.38 if busy else .25):
                continue
            if len(mapped_sites.query(q,predicate="dwithin",distance=25)):
                continue
            current = ground.height(*xy)
            before,after = (ground.height(*line.interpolate(at+d).coords[0]) for d in (-3.8,3.8))
            if min(before,after)>=current-.016 and max(before,after)>current+.027:
                key = f"inferred/inlet/{round(xy[0])}/{round(xy[1])}"
                if iron(key,"inlet",*xy,heading,.55,"procedural",True):
                    tiles[tile,"inlet"] += 1

    def repair(surface, x, z, heading, level, is_concrete):
        length,width = rng.uniform(.7,2.75),rng.uniform(.38,1.65)
        shape = Polygon([point(x,z,heading,u,v) for u,v in
            ((-.52*length,-.37*width),(.36*length,-.50*width),(.54*length,-.18*width),
             (.46*length,.35*width),(-.28*length,.51*width),(-.55*length,.18*width))])
        if not fits(shape,surface,.10):
            return
        if nearby_iron(shape,.44):
            return
        tint,mode = finish(rng.getrandbits(32),is_concrete)
        if draw("repairs",shape,level,tint,mode):
            if exposed is not None and level<0:
                exposed.append(shape)
            counts["concreteRepairs" if is_concrete else "asphaltRepairs"] += 1

    asphalt = roads.difference(concrete)
    prepare(asphalt)
    for tags,line in road_rows:
        if remaining <= 0:
            break
        if tags.get("surface","") not in HARD|{""} or line.length < 12:
            continue
        s = rng.uniform(9,34)
        while s < line.length-6:
            q = line.interpolate(s)
            heading = axis(line,s)
            s += rng.uniform(24,63)
            tile = math.floor(q.x/96),math.floor(q.y/96)
            if heading is None or tiles[tile,"repair"] >= 4 or not play.covers(q):
                continue
            tiles[tile,"repair"] += 1
            x,z = point(q.x,q.y,heading,0,rng.choice((-1,1))*rng.uniform(1.1,2.4))
            is_concrete = concrete.covers(Point(x,z))
            repair(concrete if is_concrete else asphalt,x,z,heading,ROAD_LEVEL+.005,is_concrete)

    # Only documented concrete driveways and parking aprons get metre-scale
    # patch/joint detail. Surveyed brick and paths keep their existing finish.
    for geom, level in aprons:
        for p in faces(geom.intersection(play)):
            if remaining <= 0:
                break
            if not 12 <= p.area <= 1600:
                continue
            q = p.representative_point()
            tile = math.floor(q.x/96),math.floor(q.y/96)
            if tiles[tile,"apron"] >= 4:
                continue
            rect = list(p.minimum_rotated_rectangle.exterior.coords)
            a,b = max(zip(rect,rect[1:]),key=lambda e:math.dist(*e))
            length = math.dist(a,b)
            heading = (b[0]-a[0])/length,(b[1]-a[1])/length
            n = min(3,1+int(p.area/105))
            for i in range(n):
                offset = (i-(n-1)/2)*min(4.0,length*.26)+rng.uniform(-.4,.4)
                x,z = point(q.x,q.y,heading,offset,rng.uniform(-.8,.8))
                repair(p,x,z,heading,level+.004,True)
                run = min(4.7,length*.34)*rng.uniform(.66,1.)
                points = [point(x,z,heading,u*run,v) for u,v in
                          ((-.5,0),(-.19,.045),(.18,-.026),(.51,.031))]
                seam = LineString(points).buffer(rng.uniform(.009,.020),cap_style="flat",join_style="bevel")
                if fits(seam,p,.075) and draw("repairs",seam,level+.008,(104,101,94)):
                    counts["concreteJoints"] += 1
            tiles[tile,"apron"] += 1
    counts["detailTriangles"] = MAX_TRIANGLES-remaining
    return dict(counts)
