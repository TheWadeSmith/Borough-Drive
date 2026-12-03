"""Meter-space footprints, maneuvering aisles and stationary fleet placements."""
import hashlib,math,json
from collections import defaultdict
from pathlib import Path
from functools import lru_cache

import numpy as np
from shapely.geometry import Point,LineString,Polygon,MultiPolygon,MultiPoint
from shapely.ops import unary_union,nearest_points,substring
from shapely import affinity, covers, get_coordinate_dimension, get_coordinates, get_parts, get_precision, intersects, prepare
from shapely.errors import GEOSException
from shapely.strtree import STRtree
from parking_sources import collect
from fuel_station_evidence import (
    GERMANTOWN_CLEARANCE, GERMANTOWN_DRIVE, GERMANTOWN_ENTRANCE, GERMANTOWN_FASCIA,
    GERMANTOWN_MODEL, GERMANTOWN_OPERATOR, GERMANTOWN_PLAN, GERMANTOWN_STORE, PARCEL_SOURCE,
    curated_parcels, germantown_canopy, mapped_fuel_canopy, profile_for, reviewed_canopy_islands, store_matches,
)

class OccupiedShapes:
    """Bucket occupied shapes in metres; GEOS still decides every contact."""
    def __init__(self):
        self.cells = {}

    @staticmethod
    def cells_for(shape):
        left, bottom, right, top = (math.floor(v / 10) for v in shape.bounds)
        return ((x, y) for x in range(left, right + 1) for y in range(bottom, top + 1))

    def append(self, shape):
        for cell in self.cells_for(shape):
            self.cells.setdefault(cell, []).append(shape)

    def intersects(self, shape):
        return any(q.intersects(shape) for cell in self.cells_for(shape)
                   for q in self.cells.get(cell, ()))


def unit(a,b):
    d=math.dist(a,b)
    return ((b[0]-a[0])/d,(b[1]-a[1])/d) if d>.01 else (0,1)
def add(a,v,d):return a[0]+v[0]*d,a[1]+v[1]*d
def rect(c,v,w,l):
    right=(v[1],-v[0])
    return Polygon([add(add(c,v,a*l/2),right,b*w/2) for a,b in ((1,1),(-1,1),(-1,-1),(1,-1))])
def axes(poly):
    a=list(poly.minimum_rotated_rectangle.exterior.coords)
    x,y=max(zip(a,a[1:]),key=lambda ab:math.dist(*ab))
    return unit(x,y),math.dist(x,y),poly.minimum_rotated_rectangle.area/math.dist(x,y)
def coord(p):return tuple(p.coords[0]) if isinstance(p,Point) else tuple(p)
def ascii_id(*key):return int.from_bytes(hashlib.blake2b(repr(key).encode(),digest_size=8).digest(),'big')
def pts(line):return [[round(x,3),round(z,3)] for x,z in line.coords]
def polygons(g):
    if g.geom_type=="Polygon":return [g] if g.area>.02 else []
    return [p for a in getattr(g,"geoms",()) for p in polygons(a)]
def paths(g):return [g] if g.geom_type=="LineString" and g.length>.1 else [p for a in getattr(g,"geoms",()) for p in paths(a)]
def join(gs):return unary_union(list(gs))
def angle(v):return math.degrees(math.atan2(v[0],v[1]))
def orient(deg):
    rad=math.radians(deg);return math.sin(rad),math.cos(rad)
def labels(tags):return str(tags.get("amenity",""))+" "+str(tags.get("landuse",""))+" "+str(tags.get("shop",""))
def fuel_under_roofs(all_polys,nodes,tags,*,ownership=None):
    from site_replacements import public_fuel

    sites=[(str(k),q,Point(nodes[k])) for k,q in tags.items() if k in nodes and public_fuel(q)]
    for key,t,p in all_polys:
        if not public_fuel(t):
            continue
        if profile_for(key,t):
            sites=[row for row in sites if not p.covers(row[2])]
        if not any(p.covers(row[2]) for row in sites):
            sites.append((str(key),t,p.representative_point()))
    if not sites:
        return []
    shops=[Point(nodes[k]) for k,q in tags.items() if k in nodes and (q.get("shop")=="convenience" or q.get("amenity")=="fast_food")]
    candidates=[(k,t,p) for k,t,p in all_polys if 24<=p.area<=2300 and
                (t.get("building") or t.get("building:part")=="roof")]
    roofs=STRtree([p for _,_,p in candidates])
    result=[]
    for key,t,p in sites:
        matches=[]
        for i in roofs.query(p,predicate="dwithin",distance=32):
            k,tag,poly=candidates[i]
            own_shape = str(k) == key
            isroof=(tag.get("building") in ("roof","canopy") or tag.get("building:part")=="roof"
                    or (own_shape and (tag.get("building") == "pavilion" or profile_for(key, t))))
            if not isroof and not (tag.get("building")=="yes" and poly.covers(p) and any(4<q.distance(poly)<60 for q in shops) and not tag.get("building:levels") and axes(poly)[1]/axes(poly)[2]>2):continue
            rank = (-1 if own_shape and isroof else 0 if poly.covers(p) else poly.distance(p)+1,
                    not isroof, str(k))
            matches.append((rank,k,poly,isroof,tag))
        roof=min(matches,key=lambda a:a[0]) if matches else None
        if roof is not None and ownership is not None:
            ownership.match(key,roof[1],roof[4],roof[2])
        result.append((key,t,p,None if not roof else roof[2],"mapped roof" if roof and roof[3] else "mapped footprint over fuel point, with separate shop" if roof else None))
    return result

FORECOURT_PAVING_OFFSET = .155
FORECOURT_CUT_OFFSET = .161


def forecourt_high_point(ground, roof, yard, islands, barriers, cuts):
    """Use the vertices of the rendered terrain triangles under the clear lanes."""
    drivable = roof.intersection(yard).difference(join([*islands,barriers]))
    if drivable.is_empty:
        return None
    regions = [(drivable, FORECOURT_PAVING_OFFSET)]
    if cuts:
        cut_surface = drivable.intersection(join(cuts))
        if not cut_surface.is_empty:
            regions.append((cut_surface,FORECOURT_CUT_OFFSET))
    return max((ground.height(x,z)+offset for region,offset in regions
                for x,z in get_coordinates(ground.patches(region))), default=None)


def mapped_roof_tags(all_polys, roof):
    return next((tags for _,tags,p in all_polys if p is roof),None) or next(
        (tags for _,tags,p in all_polys if p.equals(roof)),{})


def tagged_canopy_limits(tags):
    """Return mapped soffit, top and signed clearance. Empty means inconsistent."""
    from carriageways import measured_width
    keys=("min_height","height","maxheight")
    raw=[tags.get(k) for k in keys]
    if raw[-1] in ("none","default","unsigned"):
        raw[-1]=None
    if not any(raw):
        return None
    levels=tuple(measured_width(v) for v in raw)
    if any(v and m is None for v,m in zip(raw,levels)):
        return ()
    low,top,limit=levels
    if (low is not None and top is not None and not .12<=top-low<=1.60):
        return ()
    return levels


def native_canopy_fit(roof, yard, islands, cuts, blockers, entries, supports, ground, clearance, *, barriers,
                      levels=None):
    """Fit a level, open fuel roof to mapped coverage and clear support pads."""
    if (roof.interiors or not 28 <= roof.area <= 420 or not supports
            or not any(row["source"]=="connected mapped service road" for row in entries)
            or not yard.buffer(.03).covers(roof)
            or any(not roof.covers(p) or blockers.intersects(p) for p in supports)):
        return None
    high=forecourt_high_point(ground,roof,yard,islands,barriers,cuts)
    if high is None or high-ground.height(*roof.centroid.coords[0])>1.05:
        return None
    soffit,thickness=high+clearance,.36
    if levels is not None:
        if not levels:
            return None
        low,top,limit=levels
        center_ground=ground.height(*roof.centroid.coords[0])
        if low is not None:
            soffit=center_ground+low
            if top is not None:
                thickness=top-low
        elif top is not None:
            soffit=center_ground+top-thickness
        elif limit is not None:
            soffit=high+max(limit,clearance)
    # Reuse the mapped polygon for both caps. Recess a narrow shadow joint
    # into the fascia so the slab reads at street distance without overhang.
    recess=roof.buffer(-.075,join_style=2)
    if recess.geom_type!="Polygon" or recess.is_empty or len(recess.exterior.coords)!=len(roof.exterior.coords):
        return None
    available=soffit-high
    if levels:
        minimum=4.10 if clearance>=5 else 2.35
        limit=levels[2]
        if available<minimum or (limit is not None and (limit<minimum or available+.001<limit)):
            return None
    return soffit,thickness,available


def finish_native_canopy(roof,soffit,thickness,flat,group,face):
    """Build an opaque cap, soffit and painted fascia in the mapped outline."""
    from shapely.geometry.polygon import orient
    poly=orient(roof,1)
    reveal=min(.10,thickness*.28)
    flat("Surveyed fuel canopy",poly,lambda x,z:soffit+thickness,(186,185,176),0,True,False)
    flat("Surveyed fuel soffit",poly,lambda x,z:soffit,(187,187,177),0,True,False,True)
    inset=orient(poly.buffer(-.075,join_style=2),1)
    for ring,low,high,tint in (
            (inset.exterior,.0,reveal,(107,112,110)),
            (poly.exterior,reveal,thickness,(225,222,208))):
        run=0
        for a,b in zip(ring.coords,list(ring.coords)[1:]):
            span=math.dist(a,b)
            if span<.001:continue
            points=[(x,soffit+y,z) for (x,z),y in ((a,low),(a,high),(b,high),(b,low))]
            uv=[(run,low),(run,high),(run+span,high),(run+span,low)]
            layer="District finish weathertrim" if low else "Surveyed fuel fascia reveal"
            face(group(layer,a,False),points,uv,(255,255,255) if low else tint,0,
                 [0,1,2,0,2,3],world_space=True)
            run+=span
    # Close the underside of the projecting upper fascia around the seam.
    for lip in polygons(poly.difference(inset)):
        flat("Surveyed fuel fascia lip",lip,lambda x,z:soffit+reveal,(163,164,156),0,False,False,True)


def ground_fit(height_at,c,v):
    rt=(v[1],-v[0])
    h=lambda p:height_at(*p)
    longitudinal=(h(add(c,v,1.35))-h(add(c,v,-1.35)))/2.70
    lateral=(h(add(c,rt,.78))-h(add(c,rt,-.78)))/1.56
    return longitudinal,lateral
@lru_cache(maxsize=1)
def art():return json.loads(Path(__file__).with_name("forecourt-parts.json").read_text())
COLORS=dict(concrete=(154,151,142),steel=(139,145,145),porcelain=(222,221,211),charcoal=(52,54,55),screen=(40,59,59),safety=(210,168,56),glass=(86,111,116),light=(238,229,189),trim=(127,76,61),hose=(38,38,37))
def part(name,c,v,y,scale,ground,group,face,collision=True,*,nav=None):
    side=(v[1],-v[0]);g=group("Fuel "+name,c,collision);datum=ground.height(*c)+.17
    footprint=set() if nav is not None else None
    for material,verts in art()[name]:
        xyz=[]
        for x,z,h in verts:
            xx,zz=add(add(c,side,x*scale[0]),v,z*scale[1]);xyz.append((xx,datum+y+h*scale[2],zz))
        face(g,xyz,[(a[0],a[2]+a[1]) for a in xyz],COLORS[material],0,[0,2,1],world_space=True)
        if footprint is not None:
            footprint.update((x,z) for x,_,z in xyz)
    if footprint:
        hull=MultiPoint(sorted(footprint)).convex_hull
        if hull.geom_type=="Polygon":
            nav.append(hull)
def reading(poly, tags, landmarks):
    if any(poly.distance(p)<5 for p,_ in landmarks["public"]):return "municipal"
    name=tags.get("name","").lower()
    if tags.get("access") in ("customers","permissive") or "market" in name:return "customer"
    if tags.get("access")=="residents" or "apartment" in name:return "residential"
    if tags.get("access")=="private":return "private"
    return "public" if tags.get("access")=="yes" or tags.get("fee")=="yes" else "surface"
def line_dir(line,d):
    return unit(coord(line.interpolate(max(0,d-.3))),coord(line.interpolate(min(line.length,d+.3))))
def lane_for(poly,v,center):
    return paths(LineString([add(center,v,-1200),add(center,v,1200)]).intersection(poly))
def inferred_lanes(poly,stripe=None):
    v,L,W=axes(poly);c=coord(poly.minimum_rotated_rectangle.centroid);right=(v[1],-v[0])
    if stripe:
        v=(stripe[1],-stripe[0]);right=(v[1],-v[0])
        offsets=[(x-c[0])*right[0]+(z-c[1])*right[1] for x,z in poly.exterior.coords];W=max(offsets)-min(offsets)
    if W<8.2:return []
    count=max(1,int((W+1)/16.2))
    return [line for i in range(count) for line in lane_for(poly,v,add(c,right,(i+.5-count/2)*16.2)) if line.length>=9]
def inferred_aisle_movement(lines, paving, tree_pads):
    """Clip aisle shoulders to paving and keep mapped edge trees clear of the central route."""
    occupied = join(line.buffer(2.8) for line in lines).intersection(paving)
    core = join(line.buffer(PASSENGER_HALF_WIDTH, cap_style="flat") for line in lines)
    retained = join(pad for pad in tree_pads if not core.intersects(pad) and paving.intersects(pad))
    return occupied.difference(retained), retained


def entry_line(entry):
    return LineString(entry.get("route") or [entry["road"], entry["inside"]])


def local_shapes(index, region):
    return join(index.geometries[index.query(region, predicate="intersects")])


class MarkedLotArea:
    # The local overlay cuts edges before differencing them. Use a conservative
    # band around those edges for double-precision district coordinates.
    boundary_tolerance=1e-6

    @staticmethod
    def supports(shape):
        return get_precision(shape)==0 and (shape.is_empty or (
            shape.geom_type in ("Polygon","MultiPolygon")
            and get_coordinate_dimension(shape)==2
            and all(abs(value)<=1_000_000 for value in shape.bounds)))

    def __init__(self,lot,blockers,index,barriers,emergency):
        self.lot=lot
        self.blockers=(*blockers,barriers,emergency)
        self.exact=None
        self.local=None
        self.inner=None
        self.outer=None
        if index is None or not all(self.supports(shape) for shape in (lot,barriers,emergency)):
            return
        try:
            # Trim connected district-wide shapes such as the road network.
            candidates=index.geometries[index.query(lot,predicate="intersects")]
            if not all(self.supports(shape) for shape in candidates):
                return
            window=lot.envelope
            masks=[shape.intersection(window) for shape in candidates]
            masks.extend(shape.intersection(window) for shape in (barriers,emergency) if not shape.is_empty)
            local=lot.difference(join(masks))
            if not local.is_empty and local.is_valid and self.supports(local):
                self.local=local
                self.boundary=local.boundary
        except GEOSException:
            # If clipping fails, use the original GEOS operation on demand.
            self.local=None

    def _query(self,shape,covering):
        predicate=covers if covering else intersects
        if self.exact is None and self.local is not None and self.supports(shape) and shape.is_valid:
            try:
                margin=self.boundary_tolerance
                result=predicate(self.local,shape)
                if not self.boundary.dwithin(shape,margin):
                    return result
                # A clear crossing is decisive even if an edge touches. Use
                # the stock overlay for the remaining boundary decisions.
                if covering and not result:
                    if self.outer is None:self.outer=self.local.buffer(margin)
                    if not self.outer.covers(shape):return False
                elif result and not covering:
                    if self.inner is None:self.inner=self.local.buffer(-margin)
                    if self.inner.intersects(shape):return True
            except GEOSException:
                pass
        if self.exact is None:
            self.exact=self.lot.difference(join(self.blockers))
        return covers(self.exact,shape) if covering else intersects(shape,self.exact)

    def covers(self,shape):
        return self._query(shape,True)

    def intersects(self,shape):
        return self._query(shape,False)


PASSENGER_HALF_WIDTH = 1.25


def barrier_clear(route, barriers):
    # Check a passenger-car envelope. Curb paint may extend into the shoulder,
    # but a clear surveyed gate must stay usable even if it is narrower than the paint.
    return barriers is None or not barriers.intersects(route.buffer(PASSENGER_HALF_WIDTH, cap_style="flat"))


def clear_aisles(lines, barriers, entry):
    if not any(not barrier_clear(line, barriers) for line in lines):
        return lines
    if entry is None:
        return [line for line in lines if barrier_clear(line, barriers)]
    separation = barriers.buffer(1.28)
    pieces = [part for line in lines for part in paths(line.difference(separation)) if part.length >= 6]
    reachable = [entry_line(entry)]
    pending = pieces
    while pending:
        found = [line for line in pending if any(
            line.distance(access) <= 3 and barrier_clear(
                LineString(nearest_points(line, access)), barriers) for access in reachable)]
        if not found:
            break
        reachable.extend(found)
        pending = [line for line in pending if line not in found]
    return reachable[1:]


def aerial_cut(cover, line, road_width):
    """Require a visible paved break on both sides of the entrance centreline."""
    if cover is None or cover.rgb is None or max(cover.dx, cover.dz) > 1.25:
        return False
    start = road_width / 2 + .4
    if line.length <= start + 1:
        return False
    tangent = unit(*line.coords)
    side = tangent[1], -tangent[0]
    distances = range(math.ceil(start), math.floor(line.length))
    for distance in distances:
        point = coord(line.interpolate(distance))
        for step in (-1.2, 0, 1.2):
            x, z = add(point, side, step)
            row, col = math.floor((cover.z - z) / cover.dz), math.floor((x - cover.x) / cover.dx)
            if not (0 <= row < cover.rgb.shape[0] and 0 <= col < cover.rgb.shape[1]):
                return False
            pixel = cover.rgb[row,col]
            if cover.green[row,col] or max(pixel) - min(pixel) > 38 or max(pixel) < 45:
                return False
    return len(distances) >= 2


def choose_entry(poly, roadlist, links, blocked, can_infer=True, *, cover=None, inferred_blocked=None, barriers=None):
    candidates = []
    nearby = [link for link in links if link.intersects(poly)]
    for key, tags, line, width, _ in roadlist:
        if (tags.get("highway") in ("motorway","trunk") or tags.get("access") in ("no","private")
                or tags.get("motor_vehicle") in ("no", "private") or line.distance(poly) > 32):
            continue
        for access in nearby:
            at, on_access = nearest_points(line, access)
            if at.distance(on_access) > .85:
                continue
            # Clip the mapped way first, then follow it from the street to the first
            # point inside the lot. Joining the ends directly can cut through a wall.
            for throat in paths(access.intersection(poly)):
                for candidate in (Point(throat.coords[0]), Point(throat.coords[-1])):
                    d = access.project(candidate)
                    start = access.project(on_access)
                    if not .8 < abs(d - start) <= 55:
                        continue
                    inner = substring(access, start, d)
                    points = [coord(at), *inner.coords]
                    route = LineString(points)
                    ribbon = route.buffer(2.8, cap_style="flat")
                    if blocked.intersects(ribbon) or not barrier_clear(route, barriers):
                        continue
                    entry = dict(road=coord(at), inside=coord(candidate), route=points,
                                 source="mapped service connection", roadId=str(key))
                    candidates.append((0, route.length, str(key), entry))
        if can_infer and not any(row[0] == 0 for row in candidates):
            a, b = nearest_points(line, poly)
            bridge = LineString([a,b])
            if bridge.length <= 32 and aerial_cut(cover, bridge, width):
                exclusion = inferred_blocked if inferred_blocked is not None else blocked
                if barrier_clear(bridge, barriers) and not exclusion.intersects(bridge.buffer(2.8, cap_style="flat")):
                    candidates.append((1, bridge.length, str(key),
                                       dict(road=coord(a), inside=coord(b), route=list(bridge.coords),
                                            roadId=str(key), source="continuous aerial pavement across verge")))
    return min(candidates, key=lambda candidate: candidate[:3])[3] if candidates else None

def service_entries(yard, roads, services, route_clear=lambda route: True):
    """Trace shared access streets from their public junction to the property's pavement."""
    import heapq
    graph={}
    for link in services:
        if link.distance(yard)>65:continue
        coords=list(link.coords)
        for a,b in zip(coords,coords[1:]):
            graph.setdefault(a,[]).append(b)
            graph.setdefault(b,[]).append(a)
    core=yard.buffer(-1.3)
    if core.is_empty:return []
    results=[]
    for key,t,line,w,_ in roads:
        if line.distance(yard)>55 or t.get("highway") in ("trunk","motorway"):continue
        for start in graph:
            if line.distance(Point(start))>1.0 or yard.distance(Point(start))>55:continue
            todo=[(0.,start,[start])]
            seen=set()
            best=None
            def consider(route, inside, connection):
                nonlocal best
                line=LineString(route)
                if (line.length <= 83 and (best is None or line.length < best[0])
                        and route_clear(line)):
                    best=(line.length, dict(road=start,inside=inside,siteConnection=connection,
                                             route=route,roadId=str(key),source="connected mapped service road"))
            while todo:
                length,a,path=heapq.heappop(todo)
                if length>78 or (best is not None and length>=best[0]):break
                if a in seen:continue
                # Only clear prefixes enter the queue, so a blocked shortcut
                # cannot mark a rejoining junction as seen.
                seen.add(a)
                if len(path)>1 and yard.distance(Point(a))<5 and length>=12:
                    edge=coord(nearest_points(Point(a),core)[1])
                    consider(path+[edge],a,edge)
                for b in graph[a]:
                    if b in seen:continue
                    segment=LineString([a,b])
                    if segment.length<.01:continue
                    # A driveway can meet the lot before the same mapped edge
                    # reaches an obstruction. Test that truncated route first.
                    inside=paths(segment.intersection(core))
                    if inside:
                        part=min(inside,key=lambda g:g.distance(Point(a)))
                        if Point(part.coords[-1]).distance(Point(a)) < Point(part.coords[0]).distance(Point(a)):
                            part=part.reverse()
                        end=coord(part.interpolate(min(3,part.length)))
                        if math.dist(start,end)>5:
                            consider(path+[end],end,end)
                    step=length+segment.length
                    candidate=path+[b]
                    if step<=78 and (best is None or step<best[0]) and route_clear(LineString(candidate)):
                        heapq.heappush(todo,(step,b,candidate))
            if best is not None:
                results.append(best[1])
    entries=[]
    for e in sorted(results,key=lambda e:LineString(e["route"]).length):
        if all(math.dist(e["road"],a["road"])>12 for a in entries):entries.append(e)
    return entries

def aerial_entrances(yard, roof, roads, services, cover, route_clear):
    """Find breaks in the verge, including shared driveways just outside the parcel."""
    records=[]
    for key,t,line,width,_ in roads:
        if line.distance(yard)>28 or t.get("highway") in ("trunk","motorway"):continue
        runs=[];run=[]
        for d in range(1,int(line.length),2):
            at=coord(line.interpolate(d));v=line_dir(line,d);n=(v[1],-v[0])
            if sum((b-a)*k for a,b,k in zip(at,coord(roof.centroid),n))<0:n=(-n[0],-n[1])
            inner=add(at,n,width/2+15)
            edge=coord(nearest_points(Point(inner),yard)[1])
            usable=math.dist(inner,edge)<16
            mapped=any(q.distance(Point(at))<2.3 and q.distance(Point(inner))<3.2 for q in services)
            path=LineString([at,inner,edge]);usable=usable and route_clear(path)
            if usable and not mapped:
                if cover.rgb is None:usable=False
                else:
                    # Check every metre across three tracks. A single continuous
                    # verge across the driveway is stronger evidence than the
                    # proportion of road and parking pavement on either side.
                    for ds in range(max(2,int(width/2)-1),int(width/2+15)):
                        bad=0
                        for sweep in (-2.3,0,2.3):
                            x,z=add(add(at,n,ds),v,sweep)
                            col=math.floor((x-cover.x)/cover.dx);row=math.floor((cover.z-z)/cover.dz)
                            if not (0<=row<cover.rgb.shape[0] and 0<=col<cover.rgb.shape[1]):bad+=1;continue
                            red,green,blue=map(float,cover.rgb[row,col])
                            vegetation=cover.green[row,col] or (green-blue>12 and red-blue>12 and min(red,green)>blue*1.14)
                            bad+=int(vegetation or max(red,green,blue)-min(red,green,blue)>42 or max(red,green,blue)<22)
                        if bad>=2:usable=False;break
            if usable:run.append((mapped,d,at,inner,edge))
            elif run:runs.append(run);run=[]
        if run:runs.append(run)
        for run in runs:
            matches=[item for item in run if item[0]]
            if not matches and not 3<=len(run)<=13:continue
            pool=matches or run
            mapped,d,a,b,edge=pool[len(pool)//2]
            records.append((not mapped,-min(len(run),7),str(key),a,b,edge,"mapped driveway" if mapped else "continuous aerial pavement across verge"))
    entries=[]
    for _,_,key,a,b,edge,src in sorted(records):
        if any(math.dist(a,e["road"])<14 for e in entries):continue
        entries.append(dict(road=a,inside=b,siteConnection=edge,source=src,roadId=key))
    return entries

PUMP_MIN_TURN_RADIUS=5.
PUMP_ENTRY_TURN_RADIUS=6.
PUMP_SAMPLE_SPACING=.40


def pump_entry_path(mapped):
    """Round the mapped drive in place while retaining its entry and exit tangents."""
    if mapped.is_closed or not mapped.is_simple:
        return None
    points=np.array(mapped.coords)
    steps=np.diff(points,axis=0)
    lengths=np.linalg.norm(steps,axis=1)
    if min(lengths)<.01:
        return None
    tangents=steps/lengths[:,None]
    cross=tangents[:-1,0]*tangents[1:,1]-tangents[:-1,1]*tangents[1:,0]
    turns=np.arctan2(cross,np.sum(tangents[:-1]*tangents[1:],axis=1))
    weights=np.tan(abs(turns)/2)
    occupied=np.r_[0.,weights]+np.r_[weights,0.]
    turns_here=occupied>1e-8
    radius=PUMP_ENTRY_TURN_RADIUS
    if np.any(turns_here):
        available=(lengths[turns_here]-.02)/occupied[turns_here]
        radius=min(radius,float(min(available)))
        if radius<PUMP_MIN_TURN_RADIUS+.02:
            return None
    runs=radius*weights
    result=[points[0]]
    for i,(turn,run) in enumerate(zip(turns,runs)):
        if run<1e-6:
            result.append(points[i+1])
            continue
        lead=tangents[i]
        entry=points[i+1]-run*lead
        sign=math.copysign(1.,turn)
        normal=sign*np.array([-lead[1],lead[0]])
        center=entry+radius*normal
        angle0=math.atan2(-normal[1],-normal[0])
        count=math.ceil(radius*abs(turn)/PUMP_SAMPLE_SPACING)
        angles=angle0+np.linspace(0,turn,count+1)
        arc=center+radius*np.column_stack((np.cos(angles),np.sin(angles)))
        result.extend(arc)
    result.append(points[-1])
    # Keep the inferred centerline close to the mapped driveway even on open lots.
    if not mapped.buffer(1.85).covers(LineString(result)):
        return None
    return result,tangents[-1],radius if np.any(runs>=1e-6) else math.inf


def cubic_peak_curvature(a,b,c,d):
    """Check the cubic between exported samples, including its endpoints."""
    from numpy.polynomial import Polynomial
    terms=np.array([3*(b-a),6*(c-2*b+a),3*(d-3*c+3*b-a)])
    vx,vz=map(Polynomial,terms.T)
    ax,az=vx.deriv(),vz.deriv()
    speed_sq=vx*vx+vz*vz
    cross=vx*az-vz*ax
    # Derivative of cross / speed^3 vanishes at numerator roots.
    slope=2*cross.deriv()*speed_sq-3*cross*speed_sq.deriv()
    def interior(poly):
        return [z.real for z in poly.roots() if abs(z.imag)<1e-8 and 0<z.real<1]
    if min(speed_sq(np.array([0.,1.,*interior(speed_sq.deriv())])))<.01:
        return math.inf
    t=np.array([0.,1.,*interior(slope)])
    return float(max(abs(cross(t))/speed_sq(t)**1.5))


def exported_pump_path(coords):
    """Measure the serialized path, including both joins and the final alignment."""
    line=LineString(coords).segmentize(PUMP_SAMPLE_SPACING)
    # Remove repeated positions only when consecutive rounding duplicates a sample.
    samples=np.round(np.asarray(line.coords),6)
    keep=np.r_[True,np.any(samples[1:]!=samples[:-1],axis=1)]
    samples=samples[keep]
    line=LineString(samples)
    if line.is_closed or not line.is_simple:
        return None
    delta=np.diff(samples,axis=0)
    lengths=np.linalg.norm(delta,axis=1)
    tangents=delta/lengths[:,None]
    before,after=tangents[:-1],tangents[1:]
    if np.any((before*after).sum(axis=1)<=0):
        return None
    chord=np.linalg.norm(samples[2:]-samples[:-2],axis=1)
    cross=before[:,0]*after[:,1]-before[:,1]*after[:,0]
    curvature=float(max(abs(2*cross/chord),default=0.))
    heading=before+after
    heading/=np.linalg.norm(heading,axis=1)[:,None]
    return line,samples,np.vstack((tangents[0],heading,tangents[-1])),curvature


def pump_route_sweep(samples,headings):
    from traffic_trips import CURB_HALF_LENGTH, CURB_HALF_WIDTH
    bounds=[rect(point,heading,2*CURB_HALF_WIDTH,2*CURB_HALF_LENGTH)
            for point,heading in zip(samples,headings)]
    return join(a.union(b).convex_hull for a,b in zip(bounds,bounds[1:])).buffer(.20)


def pump_approach(entries, stop, axis, paved, blocked):
    """Find a curvature- and clearance-checked forward passenger-car approach."""
    best=None
    t=np.linspace(0,1,49)[:,None]
    q=1-t
    for index,entry in enumerate(entries):
        mapped=entry_line(entry)
        if mapped.length<3 or mapped.distance(Point(stop))>38:
            continue
        prefix=pump_entry_path(mapped)
        if prefix is None:
            continue
        prefix_points,start_heading,prefix_radius=prefix
        start=prefix_points[-1]
        for direction in (np.asarray(axis),-np.asarray(axis)):
            for straight in (5.,6.5,8.):
                end=np.array(stop)-straight*direction
                span=np.linalg.norm(end-start)
                if not 2.5<=span<=35:
                    continue
                for first in (.25,.35,.45,.55,.65,.80,1.):
                    for last in (.25,.35,.45,.55,.65,.80,1.):
                        a,b,c,d=start,start+span*first*start_heading,end-span*last*direction,end
                        curve=q**3*a+3*q*q*t*b+3*q*t*t*c+t**3*d
                        path=exported_pump_path([*prefix_points,*curve[1:],stop])
                        if path is None:
                            continue
                        line,samples,headings,sampled_curvature=path
                        limit=1/PUMP_MIN_TURN_RADIUS
                        if (sampled_curvature>limit or not paved.covers(line)
                                or blocked.intersects(line)):
                            continue
                        peak=max(sampled_curvature,1/prefix_radius,cubic_peak_curvature(a,b,c,d))
                        if peak>limit:
                            continue
                        sweep=pump_route_sweep(samples,headings)
                        if not paved.covers(sweep) or sweep.intersects(blocked):
                            continue
                        gap=sweep.distance(paved.boundary)
                        if not blocked.is_empty:gap=min(gap,sweep.distance(blocked))
                        score=(-min(gap,1.),line.length)
                        if best is None or score<best[0]:
                            # Floor the bound. A straight approach has no finite turn radius.
                            radius=math.floor(100/peak)/100 if peak>1e-8 else None
                            best=(score,dict(entry=index,route=samples.tolist(),heading=angle(direction),
                                             straightM=straight,minimumTurnRadiusM=radius,
                                             marginM=round(gap,3)),sweep)
    return best


def store_walk(door, outward, yard, paths, keepout, max_distance=11):
    """Connect the door to a nearby mapped walk with room for the full apron."""
    window=Point(door).buffer(max_distance+2)
    near_paths=paths.intersection(window).buffer(-.43)
    landing=Point(add(door,outward,1.05))
    if near_paths.is_empty or not yard.buffer(.35).covers(landing):
        return None
    nearest=nearest_points(landing,near_paths)[1]
    if landing.distance(nearest)<.15:
        return None
    ends=[nearest]
    if max_distance>11:
        # A reviewed site may have a paved setback. Try neighboring sidewalk
        # points when its nearest one just misses the clear forecourt.
        for part in polygons(near_paths):
            ends.extend(Point(p) for p in part.exterior.segmentize(.55).coords)
    supported=yard.union(paths.intersection(window)).buffer(.18)
    for end in sorted(ends,key=landing.distance):
        if landing.distance(end)>max_distance:
            break
        route=LineString([landing,end])
        area=route.buffer(.84)
        if not keepout.intersects(area) and supported.covers(area):
            return route,area
    return None


def stripe_direction(poly,cover):
    """Require several short, parallel light marks separated by a stall width."""
    if cover.rgb is None or max(cover.dx,cover.dz)>.8:return None
    import cv2,numpy as np
    l,b,r,t=poly.bounds
    i=max(0,math.floor((l-cover.x)/cover.dx));j=max(0,math.floor((cover.z-t)/cover.dz))
    block=cover.rgb[j:math.ceil((cover.z-b)/cover.dz),i:math.ceil((r-cover.x)/cover.dx)]
    if min(block.shape[:2])<10 or block.size>4000000:return None
    gray=cv2.cvtColor(block.astype(np.uint8),cv2.COLOR_RGB2GRAY)
    high=cv2.subtract(gray,cv2.medianBlur(gray,7))
    lines=cv2.HoughLinesP(np.uint8(high>22)*255,1,np.pi/180,7,minLineLength=max(4,round(2.7/max(cover.dx,cover.dz))),maxLineGap=1)
    if lines is None:return None
    matches=[]
    for x,y,u,w in lines[:,0][:512]:
        a=(cover.x+(i+x+.5)*cover.dx,cover.z-(j+y+.5)*cover.dz)
        end=(cover.x+(i+u+.5)*cover.dx,cover.z-(j+w+.5)*cover.dz)
        if not 2.7<math.dist(a,end)<7 or not poly.contains(LineString([a,end])):continue
        v=unit(a,end);matches.append((v,coord(LineString([a,end]).centroid)))
    for v,c in matches:
        across=(v[1],-v[0]);intervals=set()
        for w,p in matches:
            if abs(v[0]*w[0]+v[1]*w[1])<.992:continue
            dx,dz=p[0]-c[0],p[1]-c[1]
            if abs(dx*v[0]+dz*v[1])>1.3:continue
            offset=dx*across[0]+dz*across[1];n=round(offset/2.8)
            if abs(offset-n*2.8)<.46:intervals.add(n)
        if any(all(n+k in intervals for k in range(4)) for n in intervals):return v
    return None

def forecourt_obstacles(all_polys,water,shells):
    return join([water,shells,*[p for _,t,p in all_polys if t.get("amenity") in ("loading_dock","marketplace")
                              or t.get("highway")=="pedestrian" or t.get("place")=="square"
                              or t.get("landuse") in ("grass","meadow") or t.get("leisure")=="garden"]])


def forecourt_placement(site,match,all_polys,view,origin,scale,cover,
                        evidence,public_roads,pavement,shells,forbidden,grass):
    key,t,p,roof,basis=site
    profile=profile_for(key,t)
    store=match[1] if match else None
    observed_parcel=curated_parcels(profile,origin,scale,roof,store)
    lot=observed_parcel if observed_parcel is not None else next(
        (poly for poly,_ in evidence["parcels"] if poly.covers(p)),None)
    bounded=lot is not None
    if lot is None:
        lot=next((g for _,tg,g in all_polys
                  if tg.get("amenity")=="fuel" and not (tg.get("building") or tg.get("building:part"))
                  and g.covers(p)),None)
    if lot is None:
        if roof is not None and cover.rgb is not None:
            # Some stations tag the canopy itself as amenity=fuel. Its roof
            # cannot also be the extent of the ground forecourt.
            lot=roof.buffer(13).intersection(p.buffer(39))
        else:
            lot=p.buffer(28) if roof is None else roof.buffer(4)
    lot=lot.intersection(view).intersection(p.buffer(96))
    if roof is None and (store is None or not bounded):
        return None
    if roof is None:
        near=min(public_roads,key=lambda a:a[2].distance(p))[2]
        v=line_dir(near,near.project(p))
        c=coord(p)
        length,depth=12,7.5
        roof=rect(c,v,depth,length)
        basis="inferred inside parcel"
    else:
        c=coord(roof.centroid)
        v,length,depth=axes(roof)
        if basis=="mapped roof" and not profile and not germantown_canopy(key,t):
            roof_tags=mapped_roof_tags(all_polys,roof)
            levels=tagged_canopy_limits(roof_tags)
            if levels is not None and (not levels or roof_tags.get("roof:shape") not in (None,"","flat")):
                return None
    if (not view.covers(roof) or roof.intersection(shells).area>roof.area*.05
            or (basis=="inferred inside parcel" and not lot.covers(roof))):
        return None
    yard=lot.difference(forbidden.union(pavement))
    if not grass.is_empty:yard=yard.difference(grass.difference(roof).buffer(.15))
    yard_parts=polygons(yard);yard=max(yard_parts,key=lambda q:q.intersection(roof).area,default=Polygon())
    if yard.is_empty:return None
    return roof,basis,lot,observed_parcel,bounded,yard,c,v,length,depth


def plan_mapped_forecourts(stations,ownership,all_polys,roads,view,water,buildings,origin,scale,cover,
                           evidence,station_stores,landmarks,grass):
    """Admit mapped roofs before generic buildings publish solids or render."""
    if not ownership.matches:
        return {}
    public=[a for a in roads if a[1].get("highway") not in
            ("service","pedestrian","footway","cycleway","steps","path","track")]
    if not public:
        return {}
    candidates=[site for site in stations if site[0] in ownership.matches and view.covers(site[2])
                and view.covers(site[3]) and not landmarks.owns(site[3])]
    if not candidates:
        return {}
    context=join(site[2].buffer(96).union(site[3]) for site in candidates)
    is_roof=ownership.shell_filter(candidates={site[0] for site in candidates})
    shells=join(p for key,t,p in buildings if t.get("building") not in ("roof","canopy")
                and p.intersects(context) and not is_roof(key,t,p))
    local_polys=[row for row in all_polys if row[2].intersects(context)]
    forbidden=forecourt_obstacles(local_polys,water,shells)
    pavement=join(line.buffer(w/2) for _,_,line,w,_ in public if line.distance(context)<=w/2)
    result={}
    # A fuel-tagged roof wins over a second node referring to the same physical roof.
    for site in sorted(candidates,key=lambda s: ownership.matches.get(s[0],("",))[0].partition("/")[2] != s[0]):
        key=site[0]
        placement=forecourt_placement(site,station_stores.get(key),all_polys,view,origin,scale,cover,
                                      evidence,public,pavement,shells,forbidden,grass)
        if placement is not None and ownership.plan(key):
            result[key]=placement
    return result


PARKED_CAR_LIMIT = 600
CURB_CAR_WIDTH = 2.34
CURB_CAR_LENGTH = 5.70
CURB_EDGE_INSET = 1.20
TRAFFIC_SIDE_CLEARANCE = 1.20


def cap_parked_cars(cars, priority):
    """Keep special placements, then allocate the remaining slots by ambient demand."""
    if len(cars) <= PARKED_CAR_LIMIT:
        return cars
    special = [car for car in cars if car["id"] in priority][:PARKED_CAR_LIMIT]
    ordinary, curb = [], []
    for car in cars:
        if car["id"] not in priority:
            (curb if car["role"] == "curb" else ordinary).append(car)
    room = PARKED_CAR_LIMIT - len(special)
    curb_count = round(room * len(curb) / (len(curb) + len(ordinary))) if room else 0
    if room >= 2 and curb and ordinary:
        curb_count = max(1, min(room - 1, curb_count))

    def sample(rows, count):
        if len(rows) <= count:
            return rows
        # Spread shortages across sites and across each site's stalls.
        groups = defaultdict(list)
        for car in sorted(rows, key=lambda car: ascii_id(car["id"], "fleet-cap")):
            groups[car["site"]].append(car)
        ordered = sorted(groups, key=lambda site: (ascii_id(site, "fleet-cap"), site))
        rank = {car["id"]: (i, j) for j, site in enumerate(ordered) for i, car in enumerate(groups[site])}
        ranked = sorted(rows, key=lambda car: rank[car["id"]])
        return ranked[:count]

    return special + sample(ordinary, room - curb_count) + sample(curb, curb_count)


def parked_car(center, forward, seed, role, site, height_at):
    pitch, roll = ground_fit(height_at, center, forward)
    if max(abs(pitch), abs(roll)) > .16:
        return None
    return dict(id=str(seed), x=round(center[0], 3), z=round(center[1], 3),
                y=round(height_at(*center) + (-.025 if role == "curb" else .16), 3), yaw=round(angle(forward), 2),
                pitch=round(-math.degrees(math.atan(pitch)), 2),
                roll=round(math.degrees(math.atan(roll)), 2),
                model=int(seed//101%(3 if role == "curb" else 6)), paint=int(seed//727%9), role=role, site=site)


def curb_obstacles(ways, nodes, node_tags):
    from carriageways import measured_width, surface_level
    for key, tags in node_tags.items():
        if key not in nodes or not surface_level(tags):
            continue
        if tags.get("emergency") == "fire_hydrant" or tags.get("amenity") == "fire_hydrant":
            yield Point(nodes[key]).buffer(5)
        elif (tags.get("highway") in ("crossing", "bus_stop", "stop", "give_way")
              or tags.get("public_transport") == "stop_position"
              or tags.get("parking_space") in ("disabled", "loading", "access_aisle")):
            yield Point(nodes[key]).buffer(4)
    for tags, refs in ways.values():
        if not surface_level(tags):
            continue
        highway = tags.get("highway")
        if highway not in ("service", "pedestrian", "footway", "path", "steps", "cycleway"):
            continue
        points = [nodes[key] for key in refs if key in nodes]
        if len(points) < 2:
            continue
        minimum = 2.9 if highway == "service" else 2.0 if tags.get("footway") == "crossing" else 0.95
        yield LineString(points).buffer(max(minimum, (measured_width(tags.get("width")) or 0) / 2),
                                        cap_style="round" if highway == "service" else "flat")


def traffic_path_index(routes):
    parts = []
    for route in routes:
        points = [(p["x"], p["y"]) for p in route["points"]]
        if points and not route.get("open"):
            points.append(points[0])
        parts.extend(LineString(points[i:i+25]) for i in range(0, len(points)-1, 24))
    return STRtree(parts)


def curb_bays(roads, view, pavement, blocked, barriers, meters, left, *, profiles=None,
              traffic_paths=None, arrivals=None, junctions=None, road_surfaces=None,
              mapped_pavement=None, reserve_ambient_lanes=False, us_markings=False):
    """Yield public parallel spaces on each road's own surface in OSM way order."""
    from carriageways import ambient_lane_offset, surface_level, travel_direction
    from street_markings import painted_lane_divisions
    from traffic_trips import (LOCAL_ROADS, MIN_TRAVEL_LANE, curb_candidate,
                               curb_parking_permitted, permits_vehicle, physical_parking_width,
                               known_oneway)
    at_grade = [row for row in roads if surface_level(row[1])]
    road_clearances = STRtree([line.buffer(width / 2 + 1.55) for _, _, line, width, _ in at_grade])
    road_keys = [row[0] for row in at_grade]
    prepare(view)
    prepare(pavement)
    prepare(blocked)
    if junctions is not None:
        prepare(junctions)
    meter_index = STRtree(meters)
    for key, tags, line, width, lanes in roads:
        if (tags.get("highway") not in LOCAL_ROADS or tags["highway"].endswith("_link")
                or tags.get("junction") in ("roundabout", "circular")
                or not surface_level(tags) or not known_oneway(tags) or not permits_vehicle(tags)
                or line.length < 19):
            continue
        parkable_sides = []
        for side in (-1, 1):
            if curb_parking_permitted(tags, side):
                parkable_sides.append((side, False))
            elif meters and curb_parking_permitted(tags, side, metered=True):
                parkable_sides.append((side, True))
        if not parkable_sides:
            continue
        profile = profiles.get(key) if profiles is not None else None
        if profile is not None and profile.kind != "ground":
            continue
        road = road_surfaces.get(key) if road_surfaces is not None else None
        corridor = line.buffer(width / 2)
        own_pavement = road.footprint if road is not None else corridor
        # Mapped carriageway polygons replace the reconstructed strip in surveyed sections.
        if mapped_pavement is not None and not mapped_pavement.is_empty:
            own_pavement = own_pavement.union(corridor.intersection(mapped_pavement))
        prepare(own_pavement)
        snapped_start = road.line.project(Point(line.coords[0])) if road is not None else 0
        direction = travel_direction(tags)
        lane_count = max(lanes, 1 if direction else 2)
        dividers = painted_lane_divisions(width, lanes, tags, left, us=us_markings)
        for side, can_use_meter in parkable_sides:
            forward_sign = direction or side * (-1 if left else 1)
            if not permits_vehicle(tags, forward_sign):
                continue
            opposite = physical_parking_width(tags, -side)
            own_width = physical_parking_width(tags, side, metered=can_use_meter)
            parked_band = CURB_EDGE_INSET + CURB_CAR_WIDTH / 2
            if opposite is None or own_width is None or 0 < own_width < parked_band:
                continue
            remaining = width - max(parked_band, own_width) - (max(parked_band, opposite) if opposite else 0)
            if remaining < MIN_TRAVEL_LANE * lane_count:
                continue
            if dividers and width/2 - parked_band - max(-side * offset for offset in dividers) < MIN_TRAVEL_LANE:
                continue
            if reserve_ambient_lanes:
                # Whole Town can add distributed circuits after the core is packed.
                lane_offset = ambient_lane_offset(width, lanes, bool(direction), left)
                if width / 2 - parked_band < lane_offset * forward_sign * side + TRAFFIC_SIDE_CLEARANCE:
                    continue
            if can_use_meter:
                nearby = meter_index.geometries[meter_index.query(line, predicate="dwithin", distance=width/2+1.9)]
                stations = [(round((snapped_start+line.project(meter))*1000), line.project(meter), meter)
                            for meter in nearby]
                stations.sort(key=lambda row: (row[0], row[2].x, row[2].y))
            else:
                first = max(0, math.ceil(snapped_start / 7))
                last = math.floor((snapped_start + line.length) / 7)
                stations = ((index, 7*index-snapped_start, None) for index in range(first, last+1))
            for index, distance, meter in stations:
                if min(distance, line.length - distance) < 9:
                    continue
                middle = coord(line.interpolate(distance))
                tangent = line_dir(line, distance)
                outward = (tangent[1] * side, -tangent[0] * side)
                center = add(middle, outward, width / 2 - CURB_EDGE_INSET)
                forward = (tangent[0] * forward_sign, tangent[1] * forward_sign)
                if meter is not None:
                    lateral = (meter.x-middle[0])*outward[0]+(meter.y-middle[1])*outward[1]
                    if lateral <= width/2-2 or meter.distance(Point(center)) > 3.1:
                        continue
                footprint = rect(center, forward, CURB_CAR_WIDTH, CURB_CAR_LENGTH)
                if not view.covers(footprint) or (junctions is not None and junctions.intersects(footprint)):
                    continue
                if any(road_keys[i] != key for i in road_clearances.query(footprint, predicate="intersects")):
                    continue
                if arrivals is not None and not can_use_meter:
                    arrival = curb_candidate(key, index, side, center, middle, tangent, tags, width, lanes,
                                             left, view, pavement, blocked, barriers)
                    if arrival is not None:
                        arrivals.append(arrival)
                if (not own_pavement.covers(footprint) or not pavement.covers(footprint)
                        or blocked.intersects(footprint) or barriers.query(footprint, predicate="intersects").size
                        or traffic_paths is not None and traffic_paths.query(footprint, predicate="dwithin", distance=TRAFFIC_SIDE_CLEARANCE).size):
                    continue
                local_profile = profile
                if profile is not None and not profile.footprint.covers(footprint):
                    if profile.footprint.intersects(footprint):
                        continue
                    local_profile = None
                yield key, side, index, center, forward, local_profile


def generate_curb_cars(roads, view, pavement, blocked, barriers, meters, left, car, *,
                       profiles=None, traffic_paths=None, arrivals=None, junctions=None, road_surfaces=None,
                       mapped_pavement=None, reserve_ambient_lanes=False, us_markings=False):
    for key, side, index, center, forward, profile in curb_bays(
            roads, view, pavement, blocked, barriers, meters, left, profiles=profiles,
            traffic_paths=traffic_paths, arrivals=arrivals, junctions=junctions, road_surfaces=road_surfaces,
            mapped_pavement=mapped_pavement, reserve_ambient_lanes=reserve_ambient_lanes, us_markings=us_markings):
        # The queued road profile is the same field used to render the road bed.
        height_at = profile.height if profile is not None else None
        car(center, forward, (key, side, index), "curb", str(key),
            47 if ascii_id(key) % 3 else 18, height_at=height_at)


def build(all_polys,ways,nodes,node_tags,roads,view,walks,water,buildings,origin,scale,ground,cover,stations,left,flat,group,face,evidence=None,store_doors=None,barrier_rows=(),station_stores=None,catalog=None,existing_forecourt_paving=(),*,mapped_forecourts=None,ownership=None,nav=None,grass=None,traffic_arrivals=None,traffic_arrival_pavement=None,commercial_country=None,aisle_surfaces=None,visible_reference=None,
          road_profiles=None,curb_junctions=None,driving_routes=(),road_surfaces=None,
          curb_exclusions=None,mapped_road_pavement=None,reserve_ambient_lanes=False,us_markings=False):
    from town_commercial_sites import east_coast, emit_price, fuel_details, parking_details, scale_for_pump
    town_art=commercial_country=="US" and east_coast(origin)
    fixture_tags={key:t for key,t in node_tags.items() if key in nodes
                  and t.get("layer","0") in ("","0") and t.get("level","0") in ("","0")
                  and t.get("location") not in ("indoor","roof","underground") and t.get("indoor")!="yes"
                  and (t.get("amenity") in ("compressed_air","vacuum_cleaner","parking_meter","payment_terminal")
                       or t.get("highway")=="street_lamp")} if town_art else {}
    evidence=evidence if evidence is not None else collect(origin,scale,view)
    lots=[];cars=[];stations_out=[];garages=[];used=OccupiedShapes();stalls=[];keep=OccupiedShapes()
    lot_lamps=[]
    priority=set()
    roof_shapes={roof.wkb for _,_,_,roof,_ in stations if roof is not None}
    shells=join(p for _,t,p in buildings if t.get("building") not in ("roof","canopy")
                and (mapped_forecourts is not None or p.wkb not in roof_shapes))
    if station_stores is None:
        station_stores=store_matches(stations,buildings,evidence["parcels"])
    forbidden=forecourt_obstacles(all_polys,water,shells)
    sidewalks=[]
    for tag,refs in ways.values():
        if tag.get("footway")!="sidewalk" or tag.get("bridge")=="yes" or tag.get("tunnel")=="yes":continue
        pts_here=[nodes[k] for k in refs if k in nodes]
        if len(pts_here)>1:sidewalks.append(LineString(pts_here).buffer(.95,cap_style="flat"))
    walks=join([walks,*sidewalks])
    services=[];aisles=[];drive=[]
    directed_aisles=[]
    circulation=[]
    nearby_service_area=view.buffer(65)
    from carriageways import measured_width, surface_level
    from traffic_trips import barrier_shapes, trip_barriers
    for k,(tag,refs) in ways.items():
        if (tag.get("highway")!="service" or tag.get("layer","0") not in ("","0")
                or tag.get("bridge","no")!="no" or tag.get("tunnel","no")!="no"
                or tag.get("indoor")=="yes"):continue
        points=[nodes[i] for i in refs if i in nodes]
        if len(points)<2:continue
        line=LineString(points)
        if not nearby_service_area.intersects(line):
            continue
        kind=tag.get("service")
        if tag.get("access") not in ("no","private") and tag.get("motor_vehicle") not in ("no","private"):
            services.append(line)
        if kind=="parking_aisle":
            aisles.append(line)
            if town_art and tag.get("oneway") in ("yes","1","true","-1") and line.length>=14:
                directed_aisles.append((line,-1 if tag["oneway"]=="-1" else 1))
        if kind=="driveway":drive.append((str(k),line,tag))
        width=measured_width(tag.get("width"))
        half=max(2.65 if kind=="parking_aisle" else 1.7, (width or 0)/2)
        circulation.append(line.buffer(half,cap_style="flat"))
    service_clearance=STRtree(circulation)
    barrier_index=barrier_shapes(barrier_rows)
    curb_barriers=trip_barriers(barrier_rows,nodes,node_tags)
    access_solids=join([shells,water])
    public_roads=[a for a in roads if a[1].get("highway") not in ("service","pedestrian","footway","cycleway","steps","path","track")]
    road_pavement=[line.buffer(w/2) for _,_,line,w,_ in public_roads]
    pavement=join(road_pavement)
    vehicle_clearance=STRtree([*circulation,*road_pavement])
    accessmask=join([*[Point(nodes[k]).buffer(4) for k,t in node_tags.items() if k in nodes and (t.get("highway") in ("crossing","bus_stop") or t.get("amenity") in ("loading_dock","fire_hydrant") or t.get("parking_space") in ("disabled","access_aisle"))],*[p.buffer(2.2) for p,_ in evidence["access"]],*[p.buffer(.8) for _,t,p in all_polys if t.get("parking_space") in ("disabled","access_aisle","loading") or t.get("access:aisle")=="yes"]])
    if grass is None:grass=cover.vegetation() if cover.rgb is not None else Polygon()
    def surface(layer,geom,h,tint):
        for p in polygons(geom):flat(layer,p,h,tint,0 if layer=="Parking stall paint" else 4,False)
    def car(c,v,key,role,lot,occupancy,*,height_at=None):
        seed=ascii_id(*key)
        if seed%100>=occupancy:return
        shape=rect(c,v,2.18,5.0)
        if used.intersects(shape.buffer(.16)):return
        record=parked_car(c,v,seed,role,lot,height_at or ground.height)
        if record is None:return
        used.append(shape)
        cars.append(record)
        if role in ("fuel","store"):priority.add(record["id"])
    rawlots=[(str(k),t,p) for k,t,p in all_polys if t.get("amenity")=="parking" and view.covers(p.representative_point())]
    for i,(p,t) in enumerate(evidence["lots"]):
        if p.geom_type=="Polygon" and not any(p.intersection(q).area>min(q.area,p.area)*.3 for _,_,q in rawlots) and not p.intersects(shells):rawlots.append(("city-"+str(t.get("OBJECTID",i)),{},p))
    named_points=[(str(k),t,Point(nodes[k])) for k,t in node_tags.items() if k in nodes and t.get("amenity")=="parking_entrance"]
    for k,t,q in named_points:garages.append(dict(id=k,point=coord(q),source="mapped parking entrance",kind=t.get("parking","garage")))
    for garage in garages:
        q=Point(garage["point"])
        if not view.covers(q):continue
        access=min(services,key=lambda l:l.distance(q),default=None)
        if access is None or access.distance(q)>4:continue
        v=line_dir(access,access.project(q));across=(v[1],-v[0])
        for sign in (-1,1):
            post=add(coord(q),across,2.55*sign)
            if not shells.covers(Point(post)):part("bollard",post,v,0,(1,1,1),ground,group,face)
        surface("Parking curb cuts",rect(coord(q),v,4.8,4.5).difference(shells),.159,(99,103,105))
        garage["heading"]=angle(v);garage["treatment"]="mapped entrance throat and side markers"
    sitepads=[]
    for key,t,p,roof,basis in stations:
        if not view.covers(p) or not public_roads:continue
        match=station_stores.get(key)
        store=match[1] if match else None
        if roof is not None and mapped_forecourts is not None:
            placement=mapped_forecourts.get(key)
        else:
            placement=forecourt_placement((key,t,p,roof,basis),match,all_polys,view,origin,scale,cover,
                                          evidence,public_roads,pavement,shells,forbidden,grass)
        if placement is None:
            stations_out.append(dict(id=key,point=coord(p),layout="fuel location only",source="OSM",name=""));continue
        roof,basis,lot,observed_parcel,bounded,yard,c,v,length,depth=placement
        profile=profile_for(key,t)
        reviewed_site=germantown_canopy(key,t)
        truck=t.get("hgv")=="designated" or t.get("fuel:hgv_diesel")=="yes"
        variant="truck diesel" if truck else "compact" if length<19 else "convenience" if match is not None else "independent"
        # Filter before ranking or de-duplicating the candidate curb cuts.
        context=yard.buffer(84)
        yard_barriers=local_shapes(barrier_index, context)
        approach_solids=access_solids.intersection(context)
        def clear_approach(route):
            return barrier_clear(route, yard_barriers) and not approach_solids.intersects(
                route.buffer(3.15, cap_style="flat"))
        entrances=service_entries(yard,public_roads,services,clear_approach)
        if not entrances:
            entrances=aerial_entrances(yard,roof,public_roads,services,cover,clear_approach)
        if not entrances:
            entry=choose_entry(yard,public_roads,services,approach_solids,False,barriers=yard_barriers)
            if entry and clear_approach(entry_line(entry)):entrances=[entry]
        if reviewed_site:
            entrance_node=nodes.get(GERMANTOWN_ENTRANCE)
            connection=ways.get(GERMANTOWN_DRIVE,({},()))[1]
            entrances=[entry for entry in entrances if entrance_node and GERMANTOWN_ENTRANCE in connection
                       and entry["source"]=="connected mapped service road"
                       and math.dist(entrance_node,entry["road"])<7]
        for entry in entrances:
            if "route" not in entry:
                entry["route"]=[entry["road"],entry["inside"],entry.get("siteConnection",entry["inside"])]
        side=(v[1],-v[0])
        cuts=[entry_line(ent).buffer(3.15,cap_style="flat").difference(yard_barriers) for ent in entrances]
        if profile:
            # The drawn surfaces own their pavement. Join the driveway
            # ribbons and fill only uncovered ground without changing routes.
            cut_union=join(cuts)
            extent=yard.union(cut_union)
            existing=join(p.intersection(extent) for p in existing_forecourt_paving)
            yard_surface=yard.difference(existing.union(cut_union))
            cut_surfaces=[cut_union.difference(existing)]
        else:
            yard_surface=yard
            cut_surfaces=cuts
        height=5.3 if truck else 4.4
        roof_tags=mapped_roof_tags(all_polys,roof)
        roofshape=roof_tags.get("roof:shape","")
        tagged_levels=tagged_canopy_limits(roof_tags) if (
            basis=="mapped roof" and not (profile or reviewed_site)) else None
        canopy_profile="pitched_canopy" if roofshape in ("gabled","pitched") else "canopy"
        surveyed_islands=[]
        if (reviewed_site and entrances and match and str(match[0])==GERMANTOWN_STORE
                and roofshape in ("","flat") and not roof.interiors):
            from commercial_donors import canopy_supports, emit_canopy, part as canopy_donor
            donor=canopy_donor(catalog,GERMANTOWN_MODEL)
            mapped_clearance=local_shapes(vehicle_clearance,roof.buffer(7))
            keepout=join([mapped_clearance,yard_barriers,*[entry_line(e).buffer(2.85) for e in entrances]])
            canopy_envelope=roof.minimum_rotated_rectangle
            mapped_center=coord(canopy_envelope.centroid)
            layout=reviewed_canopy_islands(canopy_supports(donor),mapped_center,v,length,depth,roof,yard,keepout)
            high_surface=forecourt_high_point(ground,canopy_envelope,yard,[row[0] for row in layout],yard_barriers,cuts) if layout else None
            if high_surface is not None:
                soffit_y=high_surface+GERMANTOWN_CLEARANCE
                def canopy_group(layer,center,_collision):
                    return group(layer,center,layer=="District finish pressedbrick")
                count=emit_canopy(donor,mapped_center,v,(length,depth,GERMANTOWN_CLEARANCE,GERMANTOWN_FASCIA),
                                  lambda x,z: ground.height(x,z)+.17,canopy_group,
                                  lambda g,verts,uv,color,mode,ids: face(g,verts,uv,color,mode,ids,world_space=True),
                                  post_material="pressedbrick",soffit_y=soffit_y)
                if count:
                    catalog.include_object(donor[0])
                    canopy_profile="reviewed three-island canopy"
                    surveyed_islands=layout
                    if nav is not None:
                        x,z=mapped_center
                        a,b=v
                        for left,near,right,far in canopy_supports(donor):
                            nav.append(Polygon([
                                (x+a*u*length-b*w*depth,z+b*u*length+a*w*depth)
                                for u,w in ((left,near),(right,near),(right,far),(left,far))
                            ]))
        tagged=[(nid,Point(nodes[nid])) for nid,tg in node_tags.items() if nid in nodes and (tg.get("man_made")=="fuel_pump" or tg.get("amenity")=="fuel_pump") and roof.buffer(1.5).covers(Point(nodes[nid]))]
        count=max(1,min(10,round(length/(13 if truck else 9))))
        pumps=[coord(pt) for _,pt in tagged] if tagged else [add(c,v,length*((i+.5)/count-.5)) for i in range(count)]
        pumpdir=side; positions=[]; installations=[]
        store_route=None
        installable=[]
        if surveyed_islands:
            for island,mid,width,length_here,dispensers in surveyed_islands:
                part("island",mid,pumpdir,0,(width/1.4,length_here/4.8,1),ground,group,face)
                installable.extend((len(installable),pp,island) for pp in dispensers)
            pumps=[]
        for i,pp in enumerate(pumps):
            island=rect(pp,pumpdir,1.4,4.8)
            if (yard_barriers.intersects(island) or not yard.covers(island)
                    or not roof.buffer(.10 if tagged else 0).covers(island)):
                continue
            installable.append((i,pp,island))
        native_fit=None
        native_soffit=None
        if (not surveyed_islands and not profile and not reviewed_site and basis=="mapped roof"
                and roofshape in ("","flat")):
            supports=[rect(add(pp,pumpdir,1.43),pumpdir,.66,.68) for _,pp,_ in installable]
            clear=join([yard_barriers,local_shapes(vehicle_clearance,roof.buffer(1)),*cuts])
            native_fit=native_canopy_fit(roof,yard,[p for _,_,p in installable],cuts,clear,
                                         entrances,supports,ground,height,barriers=yard_barriers,
                                         levels=tagged_levels)
        stock_roof=(roofshape in ("","flat") and not (profile or reviewed_site)
                    and basis=="mapped roof" and (mapped_fuel_canopy(roof_tags)
                         or ownership is not None and key in ownership.stock))
        if native_fit is None and (tagged_levels is not None or stock_roof):
            stations_out.append(dict(id=key,point=coord(p),layout="fuel location only",source="OSM",name="",
                                     roofConstraint="mapped canopy does not fit the generated forecourt"))
            continue
        surface("Fuel forecourt paving",yard_surface,FORECOURT_PAVING_OFFSET,(100,102,101))
        for cut in cut_surfaces:
            surface("Forecourt curb cuts",cut,FORECOURT_CUT_OFFSET,(105,106,103))
        if native_fit is not None:
            native_soffit,thickness,available=native_fit
            finish_native_canopy(roof,native_soffit,thickness,flat,group,face)
            canopy_profile="fitted mapped canopy"
        elif not surveyed_islands:
            if profile or (basis and roof.area < .94*roof.minimum_rotated_rectangle.area):
                from shapely.geometry.polygon import orient as ccw
                poly=ccw(roof,1)
                datum=ground.height(*c)+.17+height
                flat("Surveyed fuel canopy",poly,lambda x,z:datum+.32,(186,185,175),0,True,False)
                flat("Surveyed fuel soffit",poly,lambda x,z:datum,(200,199,185),0,True,False,True)
                for ring in (poly.exterior,*poly.interiors):
                    for a,b in zip(ring.coords,list(ring.coords)[1:]):
                        verts=[(x,h,z) for (x,z),h in ((a,datum),(a,datum+.32),(b,datum+.32),(b,datum))]
                        face(group("Surveyed canopy fascia",a),verts,[(0,0),(0,.32),(math.dist(a,b),.32),(math.dist(a,b),0)],(141,145,144),0,[0,1,2,0,2,3],world_space=True)
                canopy_profile="mapped polygon"
            else:part(canopy_profile,c,v,height,(depth,length,1),ground,group,face,False)
        pump_lane=[island for _,_,island in installable]
        islands=join(pump_lane)
        access_regions=polygons(yard.difference(islands.union(yard_barriers)).buffer(-1.18))
        entry_positions=[Point(e.get("siteConnection") or e["inside"]) for e in entrances]
        reachable=[region for region in access_regions
                   if any(region.distance(pos)<3.6 and clear_approach(
                       LineString([pos,nearest_points(pos,region)[1]]))
                          for pos in entry_positions)]
        reserved_stops=[]
        pending_pump_cars=[]
        pump_approaches=[]
        route_paving=join([yard,*cuts,pavement.intersection(yard.buffer(20))]) if entrances and installable else None
        route_blocked=join([islands,yard_barriers,approach_solids]) if route_paving is not None else None
        for i,pp,_ in installable:
            pump_scale=scale_for_pump(variant) if town_art and not (profile or surveyed_islands) else (1,1,1)
            part("dispenser",pp,pumpdir,.20,pump_scale,ground,group,face,nav=nav)
            installations.append(pp)
            if not surveyed_islands:
                part("island",pp,pumpdir,0,(1,1,1),ground,group,face)
                # Match the column to the canopy datum at the local terrain height.
                support=add(pp,pumpdir,1.43)
                datum=ground.height(*c)+.17+height if native_soffit is None else native_soffit
                rise=datum-ground.height(*support)-.37
                if rise>1:part("column",support,pumpdir,.2,(1,1,rise),ground,group,face,nav=nav)
                for sign in (-1,1):part("bollard",add(pp,pumpdir,sign*2.08),pumpdir,.20,(1,1,1),ground,group,face,nav=nav)
                lamp=add(pp,v,1.75)
                if roof.covers(rect(lamp,v,.47,.70)):
                    lamp_height=datum-ground.height(*lamp)-.19
                    part("light",lamp,v,lamp_height,(1,1,1),ground,group,face,False)
            fallback=None
            selected=None
            for side_of_pump in (1,-1):
                stop=add(pp,v,side_of_pump*(3.25 if truck else 2.6))
                pad=rect(stop,pumpdir,2.45,5.6)
                if (not yard.covers(pad) or islands.intersects(pad) or yard_barriers.intersects(pad)
                        or not any(region.covers(Point(stop)) for region in reachable)
                        or (surveyed_islands and any(other.intersects(pad) for other in reserved_stops))):
                    continue
                if fallback is None:
                    fallback=stop,pad
                if truck or route_paving is None:
                    break
                approach=pump_approach(entrances,stop,pumpdir,route_paving,route_blocked)
                if approach is not None and (selected is None or approach[0]<selected[0]):
                    selected=(approach[0],stop,pad,approach[1],approach[2])
            if fallback is None:
                continue
            if selected is not None:
                _,stop,pad,approach,sweep=selected
                positions.append(dict(pump=pp,stop=stop,heading=approach["heading"],approach=approach))
                pump_approaches.append(sweep)
                pump_lane.append(sweep)
            else:
                stop,pad=fallback
                positions.append(dict(pump=pp,stop=stop,heading=angle(pumpdir)))
                if i and i%3==1:pending_pump_cars.append((i,stop,pad))
            pump_lane.append(pad)
            reserved_stops.append(pad)
        approach_envelope=join(pump_approaches)
        for i,stop,pad in pending_pump_cars:
            if not approach_envelope.intersects(pad):
                car(stop,pumpdir,(key,"pump",i),"fuel",key,45)
        name=profile.name if profile else "7-Eleven" if reviewed_site else ""
        evidence_name="published operator and site address" if name else "unverified mapped name"
        from datetime import date
        stamp=next((rec.get("date") for rec in evidence["sources"] if rec["layer"]=="stations"),None)
        current=stamp and 0<=(date.today()-date.fromisoformat(stamp)).days<=548
        for geo,rec in evidence['stations'] if current and not name else []:
            brand=t.get('brand','');number=t.get('addr:housenumber','');street=t.get('addr:street','')
            def norm(s):return s.lower().replace('west ','w ').replace('east ','e ').replace('street','st').replace('road','rd').strip()
            if brand and brand.lower() in rec.get('FACILITY_N','').lower() and number and norm(number+' '+street)==norm(rec.get('FACILITY_A','')) and geo.distance(p)<110:
                name=brand;evidence_name="state active tank facility and mapped station street address";break
        signpos=None
        if entrances:
            a,b=entrances[0]["road"],entrances[0]["inside"];vec=unit(a,b)
            side_vec=(vec[1],-vec[0])
            options=[add(b,side_vec,offset) for offset in (5,-5,7,-7,9,-9,11,-11)]
            # Shared access can lie beyond the property boundary. Search the
            # actual street frontage for a sign pad outside all vehicle paths.
            xmin,zmin,xmax,zmax=lot.bounds
            options.extend((x,z) for x in range(math.ceil(xmin),math.floor(xmax),3) for z in range(math.ceil(zmin),math.floor(zmax),3))
            approach_mask=join(LineString(e.get("route",[e["road"],e["inside"]])).buffer(3.65) for e in entrances)
            frontage=join([l for _,_,l,_,_ in public_roads if l.distance(lot)<40])
            candidates=[]
            for opt in options:
                dot=Point(opt);basepad=dot.buffer(1.25)
                if not lot.covers(basepad) or pavement.distance(basepad)<1.2 or shells.distance(basepad)<2 or roof.distance(basepad)<2.2:continue
                if (approach_mask.intersects(basepad) or approach_envelope.intersects(basepad)
                        or any(link.distance(basepad)<2.6 for link in services)):continue
                if frontage.distance(dot)>32:continue
                score=frontage.distance(dot)+.18*math.dist(opt,a)+(0 if grass.covers(dot) else 7)
                candidates.append((score,opt))
            if candidates:
                _,base=min(candidates)
                vec=unit(coord(nearest_points(Point(base),frontage)[1]),base)
                # The panel's long axis is parallel to the road, facing traffic.
                vec=(vec[1],-vec[0])
                if town_art and not (profile or reviewed_site):
                    emit_price(base,vec,variant,ground,group,face,nav)
                else:
                    part("pylon",base,vec,0,(1,1,1),ground,group,face,nav=nav)
                signpos=base
        if store is not None:
            ring=list(store.exterior.coords)
            existing=(store_doors or {}).get(store.wkb)
            edge,middle=existing if existing else (min(zip(ring,ring[1:]),key=lambda seg:LineString(seg).distance(Point(c))),None)
            middle=middle or coord(LineString(edge).centroid)
            frontage=LineString(edge);tangent=unit(*edge);toward=(tangent[1],-tangent[0])
            if not store.covers(Point(add(middle,toward,-.5))):toward=tuple(-n for n in toward)
            apron=yard.buffer(15)
            vehicle_paths=join([local_shapes(vehicle_clearance, apron),*pump_lane,
                                *[entry_line(e).buffer(3.4) for e in entrances]])
            walkway_keepout=join([approach_solids.intersection(apron),yard_barriers.intersection(apron),vehicle_paths])
            sidewalk=store_walk(middle,toward,yard,walks,walkway_keepout,
                                max_distance=20 if observed_parcel is not None else 11)
            if sidewalk is not None:
                route, walkway=sidewalk
                store_route=pts(route)
                surface("Forecourt store walks",walkway.difference(walks),.159,(165,160,146))
            else:
                walkway=Polygon()
            restricted=join([roof.buffer(6),accessmask.intersection(apron),walks.intersection(apron),
                             vehicle_paths,walkway,yard_barriers.intersection(apron)])
            for i in range(2,int(frontage.length)-2,3):
                wall=coord(frontage.interpolate(i));spot=add(wall,toward,4.3)
                if math.dist(wall,middle)<4:continue
                stall=rect(spot,toward,2.65,5.1)
                if not yard.covers(stall) or restricted.intersects(stall):continue
                keep.append(stall);stalls.append(dict(id=f"{key}/store/{i}",site=key,x=spot[0],z=spot[1],yaw=angle(toward),width=2.65,length=5.1,source="inferred store frontage"))
                for j in (-1,1):
                    end=add(spot,tangent,j*1.325)
                    surface("Parking stall paint",LineString([add(end,toward,-2.5),add(end,toward,2.5)]).buffer(.048,cap_style="flat"),.171,(205,201,178))
                if i%4:car(spot,toward,(key,"store",i),"store",key,51)
        else:middle=None
        station=dict(id=key,point=c,name=name,identitySource=evidence_name,roof=pts(roof.exterior),
                     roofBasis=basis,pumpBasis="mapped dispensers" if tagged else "inferred from covered length; count unverified",
                     pumps=positions,pumpInstallations=installations,entries=entrances,storeEntry=middle,
                     storeWalk=store_route,pylon=signpos,pylonYaw=angle(vec) if signpos is not None else 0,
                     boundary=pts(yard.exterior),parcelSource="county parcel" if bounded else "mapped site or local estimate",
                     layout="forecourt",variant=variant,canopyProfile=canopy_profile,
                     profileSource="mapped footprint with inferred clearance" if canopy_profile=="mapped polygon" else
                     "mapped roof shape" if roofshape else "inferred modular profile",
                     paving="aerial non-vegetated pavement within site" if cover.rgb is not None else "inferred within site")
        if town_art:
            access_keepout=join([yard_barriers,approach_envelope,*cuts,*reserved_stops,walks.intersection(yard)])
            service_keepout=join([access_keepout,islands,approach_solids,
                                 Point(signpos).buffer(1.15) if signpos is not None else Polygon(),
                                 LineString(store_route).buffer(.85) if store_route and len(store_route)>1 else Polygon()])
            fittings=fuel_details(yard,[island for _,_,island in installable],installations,pumpdir,
                                  t,nodes,fixture_tags,access_keepout,ground,group,face,nav,
                                  reviewed=bool(surveyed_islands),service_blocked=service_keepout)
            if fittings:station["townFixtures"]=fittings
        if match:
            station["storeOsm"]=str(match[0])
        if profile:
            station.update(identityReference=profile.source,storeReference=profile.photo,address=profile.address)
        if reviewed_site:
            station.update(identityReference=GERMANTOWN_OPERATOR,address="21040 Henderson Corner Road")
        if surveyed_islands:
            station.update(coverSoffitM=round(soffit_y,4),
                           coverFootprint=pts(canopy_envelope.exterior)[:-1])
            station.update(catalogGeometry=dict(id=GERMANTOWN_MODEL,shapeEvidence="mapped canopy outline and permitted clearance; adapted model supports",
                                                permit=GERMANTOWN_PLAN,specifiedClearanceM=round(GERMANTOWN_CLEARANCE,4),
                                                predictedMinimumClearanceM=round(float(soffit_y-high_surface),4),
                                                soffitLiftFromCenterPavingM=round(
                                                    float(high_surface-ground.height(*mapped_center)-FORECOURT_PAVING_OFFSET),3),
                                                clearanceBasis="generated drivable paving and terrain triangle vertices"),
                           pumpBasis="approved count and islands; individual positions inferred",
                           islandCount=len(surveyed_islands),supportCount=9)
        if native_soffit is not None:
            station.update(profileSource=("mapped roof height or clearance" if tagged_levels else
                                          "mapped outline; generated clearing height"),
                           canopyClearance=dict(minimumM=round(float(available),4),supports=len(installable),
                                                basis="highest clear rendered paving triangle vertices"))
            if tagged_levels:
                low,top,limit=tagged_levels
                station["canopyClearance"].update(mappedSoffitM=low,mappedTopM=top,mappedClearanceLimitM=limit)
        if observed_parcel is not None:
            station.update(parcelReference=PARCEL_SOURCE,parcelIds=profile.parcel_ids)
        if ownership is not None:
            ownership.commit(key)
            if key in ownership.emitted:
                station["roofFeature"]=ownership.emitted[key][0]
        stations_out.append(station)
        sitepads.append(yard)
    lot_taken=Polygon()
    marked= [(str(k),tg,poly) for k,tg,poly in all_polys if tg.get("amenity")=="parking_space"]
    access_marked=[(key,tg,p) for key,tg,p in marked if tg.get("parking_space") in ("disabled","access_aisle")]
    if town_art:
        access_marked.extend((str(k),{**tg,"parking_space":"access_aisle"},p) for k,tg,p in all_polys
                             if tg.get("access:aisle")=="yes" and tg.get("parking_space")!="access_aisle")
    marking_blockers=(forbidden,walks,pavement)
    marking_exclusions=(STRtree(get_parts(marking_blockers)) if town_art and access_marked
                        and all(MarkedLotArea.supports(shape) for shape in marking_blockers) else None)
    def slot(key,c,v,w,l,kind,row,index,region,scope,prob):
        shape=rect(c,v,w,l)
        if not region.covers(shape) or intersects_block(shape) or keep.intersects(shape.buffer(-.09)):return
        keep.append(shape);slot_id=f"{key}/{row}/{index}"
        stalls.append(dict(id=slot_id,site=key,x=round(c[0],2),z=round(c[1],2),yaw=round(angle(v),2),width=round(w,2),length=round(l,2),source=scope))
        right=(v[1],-v[0]);ends=[add(c,right,s*w/2) for s in (-1,1)]
        for end in ends:surface("Parking stall paint",LineString([add(end,v,-l*.49),add(end,v,l*.49)]).buffer(.048,cap_style="flat"),.171,(205,201,178))
        if ascii_id(slot_id,"empty")%6!=0:car(c,v if ascii_id(key,row,index,"back")%7 else (-v[0],-v[1]),(slot_id,),kind,key,prob)
    obstructions=join([forbidden,walks,accessmask])
    def intersects_block(poly):return obstructions.intersects(poly)
    trimmed_grass=None
    # Match the largest generated trunk radius plus its existing placement
    # margin. A mapped, at-grade stem is stronger evidence than an inferred aisle.
    tree_index=STRtree([Point(nodes[key]).buffer(.74) for key,tags in node_tags.items()
                       if key in nodes and tags.get("natural")=="tree"
                       and tags.get("layer","0") in ("","0") and tags.get("level","0") in ("","0")
                       and tags.get("location") not in ("roof","underground","indoor") and tags.get("indoor")!="yes"])
    for key,t,poly in rawlots:
        kind=reading(poly,t,evidence);parking=t.get("parking","surface")
        if parking in ("underground","multi-storey","garage","garage_boxes","rooftop","sheds") or t.get("location")=="underground" or t.get("building") in ("parking","garage","garages") or t.get("layer","0").startswith("-"):
            entrances=[coord(q) for _,_,q in named_points if q.distance(poly)<8]
            garages.append(dict(id=key,kind=parking,point=coord(poly.representative_point()),entrances=entrances,source="mapped facility; surface stalls excluded"));continue
        if poly.area<37 or not poly.is_valid or t.get("access")=="no":continue
        if any(poly.intersection(s).area>poly.area*.5 for s in sitepads):continue
        if lot_taken.intersection(poly).area>poly.area*.4:continue
        lot_taken=lot_taken.union(poly)
        clean=poly.difference(obstructions).difference(pavement)
        if not grass.is_empty:
            # Trees can cover paved stalls in a leaf-on image; retain mapped aisles.
            if trimmed_grass is None:trimmed_grass=grass.buffer(-.4)
            clean=clean.difference(trimmed_grass)
        parts_here=polygons(clean)
        if not parts_here:continue
        clean=max(parts_here,key=lambda g:g.area)
        if clean.area<37:continue
        lot_barriers=local_shapes(barrier_index, clean.buffer(57))
        access=choose_entry(clean,public_roads,services,access_solids,cover=cover,
                            inferred_blocked=forbidden,barriers=lot_barriers)
        local=[q for q in aisles if q.intersection(clean).length>6]
        local=[part for q in local for part in paths(q.intersection(clean))]
        inferred=not local
        stripe=stripe_image=None
        if visible_reference is not None:
            stripe,stripe_image=visible_reference.measure(clean,"parking stripe direction",lambda image:stripe_direction(clean,image))
        if stripe is None:stripe=stripe_direction(clean,cover)
        if inferred:local=inferred_lanes(clean,stripe)
        local=clear_aisles(local,lot_barriers,access)
        tree_pads=Polygon()
        if inferred and aisle_surfaces is not None:
            candidates=tree_index.geometries[tree_index.query(clean,predicate="intersects")]
            aisle_surfaces[key],tree_pads=inferred_aisle_movement(local,clean,candidates)
        nearest=min(((q.distance(poly),tg) for _,tg,q in buildings if q.distance(poly)<25),default=(0,{}),key=lambda a:a[0])[1]
        if kind in ("surface","private","customer"):
            nearby=[tg for _,tg,pp in all_polys if tg.get("shop")=="supermarket" and pp.distance(poly)<25]
            market_node=any(tg.get("shop")=="supermarket" and nid in nodes and poly.distance(Point(nodes[nid]))<25 for nid,tg in node_tags.items())
            within=[tg.get("landuse") for _,tg,q in all_polys if tg.get("landuse") and q.covers(poly.representative_point())]
            if nearby or market_node or nearest.get("building")=="supermarket":kind="supermarket"
            elif nearest.get("building") in ("warehouse","industrial","factory") or "industrial" in within:kind="employee"
            elif nearest.get("building") in ("apartments","residential","terrace") or "residential" in within and kind=="private":kind="residential"
            elif clean.area<480 and (kind=="customer" or nearest.get("shop") or "retail" in within):kind="shop strip"
        name=next((props.get("SiteName","") for pt,props in evidence["public"] if pt.distance(poly)<5),t.get("name",""))
        surface("Paved lots",clean,.155,(111,111,106))
        if access:
            cut=entry_line(access).buffer(2.8,cap_style="flat").difference(lot_barriers)
            surface("Parking curb cuts",cut,.162,(109,110,105))
        line_mask=join(q.buffer(2.65,cap_style="flat") for q in local)
        emergency=entry_line(access).buffer(2.8) if access else Polygon()
        region=clean.difference(join([line_mask,emergency,tree_pads,local_shapes(service_clearance,clean),lot_barriers.intersection(clean)]))
        start=len(stalls)
        for mid,mt,mp in marked:
            if not poly.covers(mp.representative_point()) or mt.get("parking_space") in ("disabled","loading","access_aisle","parent"):continue
            v,l,w=axes(mp)
            if 3.8<l<8 and 1.9<w<4.2:slot(key,coord(mp.centroid),v,min(w,3),min(l,5.4),kind,"mapped",mid,region,"mapped stall",59)
        lot_doors=[Point(nodes[n]) for n,nt in node_tags.items() if n in nodes and nt.get("entrance") in ("main","yes") and poly.distance(Point(nodes[n]))<22] if kind in ("supermarket","customer") else []
        for row,line in enumerate(local):
            pitch=2.88;count=max(1,int(line.length/pitch))
            for i in range(count):
                along=(i+.5)*line.length/count;anchor=coord(line.interpolate(along));tangent=line_dir(line,along)
                for sign in (-1,1):
                    outward=(sign*tangent[1],-sign*tangent[0]);orient_tag=t.get("orientation",t.get("parking:orientation",""))
                    parallel=orient_tag=="parallel"
                    if parallel and i%2:continue
                    v=tangent if parallel else unit((0,0),add(outward,tangent,.65)) if orient_tag in ("diagonal","angled") else outward
                    if stripe and not orient_tag:
                        dot=stripe[0]*outward[0]+stripe[1]*outward[1]
                        if abs(dot)>.68:v=stripe if dot>0 else (-stripe[0],-stripe[1])
                    depth=1.4 if parallel else 2.68 if v==outward else 2.95
                    c=add(anchor,outward,2.8+depth)
                    prob={"residential":52,"employee":68,"public":54,"municipal":64,"supermarket":77,"customer":68}.get(kind,48)
                    if lot_doors:prob-=min(34,int(min(g.distance(Point(c)) for g in lot_doors)/1.8))
                    slot(key,c,v,2.56,5.05,kind,f"{row}.{sign}",i,region,"aerial stripe direction; inferred stall center" if stripe else "inferred stall; mapped aisle" if not inferred else "inferred row in usable pavement",prob)
        # Reserve adjoining maneuvering room at the end of the longest marked
        # row. The player can open a door and walk out even at high occupancy.
        row_groups=defaultdict(list)
        for stall in stalls[start:]:
            row_groups[stall["id"].rsplit("/",1)[0]].append(stall)
        row=max(row_groups.values(),key=len,default=[])
        if row:
            pair=row[:2]
            if access and math.dist((row[-1]["x"],row[-1]["z"]),access["inside"])>math.dist((row[0]["x"],row[0]["z"]),access["inside"]):
                pair=row[-2:]
            reserved={(round(g["x"],1),round(g["z"],1)) for g in pair}
            cars[:]=[c for c in cars if c["site"]!=key or (round(c["x"],1),round(c["z"],1)) not in reserved]
        lot=dict(id=key,name=name,kind=kind,source="municipal pavement inventory" if key.startswith("city-") else "OSM parking polygon",layout="mapped aisles" if not inferred else "inferred aisles",boundary=pts(clean.exterior),aisles=[pts(q) for q in local],entry=access,stalls=len(stalls)-start)
        if stripe_image is not None:lot["stripeDirectionSource"]="Maryland iMAP RGB orthophotography"
        if town_art:
            marks_here=[mark for mark in access_marked if mark[2].intersects(poly)]
            permitted=(MarkedLotArea(poly,marking_blockers,marking_exclusions,lot_barriers,emergency)
                       if marks_here else Polygon())
            local_arrows=[(q,sign) for q,sign in directed_aisles if q.intersects(clean)]
            extras=parking_details(poly,clean,region,local,access,stalls[start:],marks_here,grass,local_arrows,
                                   t,nodes,fixture_tags,obstructions,ground,group,face,surface,nav,
                                   marked_area=permitted,
                                   island_blocked=(walks,shells,water,lot_barriers,pavement,emergency),
                                   lights=lot_lamps,emergency=emergency)
            if extras:
                lot["townFixtures"]=extras
        lots.append(lot)
    for key,line,t in drive:
        if line.length<9 or line.length>65 or t.get("access")=="no" or t.get("service")!="driveway":continue
        near=[q for _,tg,q in buildings if tg.get("building") in ("residential","detached","house","semidetached_house","apartments","garage") and q.distance(line)<5]
        if not near:continue
        for d in (line.length-3.2,3.2):
            c=coord(line.interpolate(d));v=line_dir(line,d);shape=rect(c,v,2.32,5.25)
            if not view.covers(shape) or intersects_block(shape) or pavement.distance(shape)<1.7 or grass.intersection(shape).area>2.5:continue
            car(c,v,(key,"drive"),"driveway",key,45);break
    blocked=join([obstructions,*curb_obstacles(ways,nodes,node_tags),
                  *[entry_line(lot["entry"]).buffer(3) for lot in lots if lot["entry"]],
                  *[Point(nodes[k]).buffer(4) for k,t in node_tags.items() if k in nodes and t.get("entrance")],
                  *[entry_line(e).buffer(3.7) for st in stations_out for e in st.get("entries",[])]])
    if curb_exclusions is not None:
        blocked=blocked.union(curb_exclusions)
    meters=[p for p,_ in evidence["meters"] if p.geom_type=="Point"]
    meters.extend(Point(nodes[key]) for key,t in node_tags.items()
                  if key in nodes and t.get("amenity")=="parking_meter" and surface_level(t)
                  and t.get("access") not in ("no","private","permit"))
    generate_curb_cars(public_roads,view,
                       pavement if traffic_arrival_pavement is None else traffic_arrival_pavement,
                       blocked,curb_barriers,meters,left,car,profiles=road_profiles,
                       traffic_paths=traffic_path_index(driving_routes),
                       arrivals=traffic_arrivals if traffic_arrival_pavement is not None else None,
                       junctions=curb_junctions,road_surfaces=road_surfaces,
                       mapped_pavement=mapped_road_pavement,reserve_ambient_lanes=reserve_ambient_lanes,us_markings=us_markings)
    selected=cap_parked_cars(cars,priority)
    if selected is not cars:
        cars=selected
        used=OccupiedShapes()
        for record in cars:
            used.append(rect((record["x"],record["z"]),orient(record["yaw"]),2.18,5.0))
    from world_sites import mesh_part
    scooters=[]
    for key,t,poly in all_polys:
        if t.get("amenity")!="motorcycle_parking" or t.get("location") in ("underground","indoor") or t.get("layer","0")!="0" or t.get("parking") in ("underground","multi-storey") or not view.covers(poly):continue
        axis,length,width=axes(poly);side=(axis[1],-axis[0]);centre=coord(poly.centroid)
        for i in range(min(30,int(length/1.12))):
            at=add(centre,axis,(i+.5)*1.12-length/2);pad=rect(at,side,.94,1.9)
            if not poly.covers(pad) or obstructions.intersects(pad) or pavement.intersects(pad) or used.intersects(pad) or ascii_id(key,i)%100>56:continue
            if max(map(abs,ground_fit(ground.height,at,side)))>.055:continue
            mesh_part("scooter",at,side,ground.height(*at)+.13,group,face)
            used.append(pad);scooters.append(dict(site=key,point=at,heading=angle(side),source="mapped motorcycle parking; inferred occupancy"))
    return dict(version=2,scooters=scooters,lots=lots,stalls=stalls,cars=cars,stations=stations_out,
                garages=garages,sources=evidence["sources"],townLights=lot_lamps)
