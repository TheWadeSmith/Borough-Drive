"""Authored, parcel-bound elevations for 200 East Church Street in Frederick."""

import math

from shapely.geometry import LineString, Point, Polygon

import opening_clearance as clearance
from street_carpentry import Elevation

FEATURE = "way/929039489"
_SOURCE = "https://www.compass.com/homedetails/200-E-Church-St-Frederick-MD-21701/1UO67B_pid/"
_PARCEL = 37709273
_CORNER = (-77.407533, 39.415067)
_PARCEL_END = (-77.407409968, 39.415057185)
_SIDE_SPAN = 17.8
_PAINTED_BRICK = "paintedbrickc2beb2"
_TRIM = ((210, 207, 193), 0)
_DARK = ((52, 52, 47), 0)
_GLASS = ((63, 76, 78), 23)
_STEP = ((153, 158, 159), 5)
# Near-edge 0.75 m USGS 3DEP roof returns on the County/parcel overlap put
# the Church roof edge at about Y18.0, roughly 10.09 m above the lower tread approach.
_CHURCH_EAVE = 10.09
_CHURCH_UPPER_AXES = (.180, .398, .643, .854)
_CHURCH_UPPER_CENTER = .791
# From the rectified Church face and the visible Carroll wall plane. The last
# side-window axis lies outside the portion that registers on this shell.
_CHURCH_SASH = (
    ((.170, .399, .864), 1.84, 1.58),
    ((.175, .405, .649, .869), 4.86, 1.58),
)
_CARROLL_SASH = (
    (.089, 1.85, 1.57), (.364, 1.72, 1.49), (.565, 1.68, 1.47), (.808, 1.81, 1.41),
    (.367, 4.53, 1.56), (.574, 5.07, 1.46), (.851, 4.96, 1.33),
    (.084, 7.43, 1.56), (.269, 6.65, 1.48), (.367, 7.58, 1.47), (.582, 8.01, 1.39),
)


def _point(edge, u, outward=0):
    a, b = edge
    span = math.dist(a,b)
    dx, dz = (b[0]-a[0])/span, (b[1]-a[1])/span
    return (a[0]+dx*u+dz*outward, a[1]+dz*u-dx*outward)


def _footprint(edge, left, right, near, far):
    return Polygon([_point(edge,u,d) for u,d in ((left,near),(right,near),(right,far),(left,far))])


def _registration(outline, origin, scale):
    """Own only the evidenced two sections of the original Microsoft shell."""
    ring = list(outline.exterior.coords)
    if len(ring)!=5 or outline.interiors or not 745<=outline.area<=795:
        return ()
    local = lambda p: ((p[0]-origin[0])*scale[0], (p[1]-origin[1])*scale[1])
    corner = local(_CORNER)
    result = []
    for a,b in zip(ring,ring[1:]):
        edge = (a,b)
        span = math.dist(a,b)
        if math.dist(b,corner)<=.30 and 39<=span<=43 and a[0]-b[0]>38 and abs(a[1]-b[1])<3:
            cutline = Point(local(_PARCEL_END))
            wall = LineString(edge)
            cut = wall.project(cutline)
            if wall.distance(cutline)<=.65 and 9.8<=span-cut<=11.2:
                split = _point(edge,cut)
                result.append(("East Church Street",edge,(split,b),(a,split)))
        elif math.dist(a,corner)<=.30 and 18<=span<=20 and a[1]-b[1]>18 and abs(a[0]-b[0])<1.6:
            split = _point(edge,_SIDE_SPAN)
            result.append(("North Carroll Street",edge,(a,split),(split,b)))
    return result


def _stairs(edge, center, datum, ground, walk, blocked):
    # Two measured rises to the door. All of the exterior projection must have
    # support from the registered public walk and clear the live road/barriers.
    left,right = center-.78,center+.78
    pad = _footprint(edge,left,right,.035,1.37)
    approach = _footprint(edge,left,right,.24,1.56)
    # A narrow seam between surveyed sidewalk pieces is not a missing approach.
    local=walk.intersection(approach.envelope.buffer(.10))
    support=local.buffer(.02).buffer(-.02)
    if blocked(pad.union(approach)) or not support.covers(approach):
        return None
    heights = [ground(*_point(edge,u,d))+.12 for u in (left,center,right) for d in (.26,.75,1.49)]
    if max(heights)-min(heights)>.14:
        return None
    pavement = ground(*_point(edge,center,1.37))+.12
    sill = pavement+.34
    if not .24<=sill-datum<=.78:
        return None
    return (left,right,pavement,sill)


def _reveal(kit, l, b, r, t, frame_depth):
    # Seat the reveal just behind the opaque frame or leaf.
    back = frame_depth-.01
    for pts in (
        ((l,b,back),(l,t,back),(l,t,0),(l,b,0)),
        ((r,b,0),(r,t,0),(r,t,back),(r,b,back)),
        ((l,t,0),(l,t,back),(r,t,back),(r,t,0)),
        ((l,b,back),(l,b,0),(r,b,0),(r,b,back)),
    ):
        # These are the inward faces of a hole in the masonry.
        kit.surface(pts[::-1],_PAINTED_BRICK)


def _window(kit, bounds, shutter):
    l,b,r,t = bounds
    frame_depth=-.16
    _reveal(kit,l,b,r,t,frame_depth)
    kit.block(l,r,b,t,-.185,frame_depth,_TRIM)
    kit.block(l+.075,r-.075,b+.075,t-.075,-.155,-.14,_GLASS)
    rail=(b+t)*.5
    kit.block(l+.075,r-.075,rail-.025,rail+.025,-.135,-.115,_TRIM)
    for u in (l+.075+(r-l-.15)/3,r-.075-(r-l-.15)/3):
        kit.block(u-.013,u+.013,b+.07,t-.07,-.135,-.112,_TRIM)
    kit.collision=False
    kit.block(l-.09,r+.09,b-.055,b+.015,-.018,.075,_TRIM)
    kit.block(l-.075,r+.075,t-.015,t+.075,-.01,.035,_TRIM)
    for a,z in ((l-shutter-.045,l-.045),(r+.045,r+shutter+.045)):
        kit.block(a,z,b,t,-.012,.043,_DARK)
        for y in (b+.16,(b+t)*.5,t-.16):
            kit.block(a+.025,z-.025,y-.009,y+.009,.043,.049,((65,65,58),0))
    kit.collision=True


def _entry(kit, bound, stairs, absolute_face, group):
    l,b,r,t = bound
    leaf_depth=-.178
    _reveal(kit,l,b,r,t,leaf_depth)
    transom_base=t-.41
    kit.block(l,r,b,transom_base,-.205,leaf_depth,_DARK)
    kit.block(l,r,transom_base,t,-.205,leaf_depth,_TRIM)
    kit.block(l+.08,r-.08,transom_base+.06,t-.09,-.171,-.156,_GLASS)
    kit.collision=False
    for x,y in ((l-.15,l+.03),(r-.03,r+.15)):
        kit.block(x,y,b,t+.04,-.06,.12,_TRIM)
        kit.block(x-.015,y+.015,b+.035,b+.20,.11,.17,_TRIM)
        kit.block(x-.025,y+.025,t-.29,t-.13,.11,.22,_TRIM)
        kit.block(x+.025,y-.025,t-.25,t-.18,.21,.265,_TRIM)
    kit.block(l-.09,r+.09,transom_base-.025,transom_base+.035,-.11,.11,_TRIM)
    kit.block(l-.16,r+.16,t-.04,t+.075,-.07,.23,_TRIM)
    kit.block(l-.20,r+.20,t+.07,t+.17,-.07,.31,_TRIM)
    kit.block(l-.23,r+.23,t+.17,t+.215,-.07,.37,_TRIM)
    for lo, hi in ((b+.23,b+.80),(b+.97,t-.53)):
        for x,y in ((l+.14,(l+r)*.5-.035),((l+r)*.5+.035,r-.14)):
            for row in ((x,y,lo,lo+.022),(x,y,hi-.022,hi),(x,x+.022,lo,hi),(y-.022,y,lo,hi)):
                kit.block(*row,-.177,-.16,((66,66,60),0))
    kit.block(r-.17,r-.125,b+.92,b+.965,-.17,-.132,((165,147,108),0))
    left,right,base,sill = stairs
    steps = Elevation((kit.a,kit.b),group,absolute_face)
    steps.closed_blocks=True
    steps.collision=True
    steps.block(left,right,base-.19,base+.17,-.17,1.30,_STEP)
    steps.block(left,right,base+.17,sill,-.17,1.00,_STEP)
    steps.collision=False
    for u in (left+.05,right-.05):
        for d in (.19,.54,.91):
            steps.block(u-.015,u+.015,sill,sill+.69,d-.015,d+.015,"worniron")
        steps.block(u-.020,u+.020,sill+.68,sill+.72,.16,.95,"worniron")


def build(identity, tags, outline, edges, origin, scale, height, datum, ground, walk, blocked, group, absolute_face, entry_footprints):
    """Reserve and replace only measured wall spans, with solid inset joinery."""
    if (identity!=FEATURE or tags.get("building")!="yes"
            or tags.get("source")!="microsoft/BuildingFootprints" or not 10.6<=height<=12.1
            or any(tags.get(k)=="no" for k in ("building:windows","windows"))):
        return {},None
    registrations=_registration(outline,origin,scale)
    if not registrations:
        return {},None
    front_edge=next((edge for street,_,edge,_ in registrations if street=="East Church Street"),None)
    site_grade=(ground(*_point(front_edge,.668*math.dist(*front_edge),1.37))+.12
                if front_edge else ground(*_point(registrations[0][2],.45,.22))+.12)
    field_height=datum+height-site_grade
    def surface(group_id,coords,uv,color,mode,indices):
        # Match the retained shell's terrain-buried base and top plane.
        absolute_face(group_id,[(x,ground(x,z)-.20 if y==.10 else site_grade+y,z) for x,y,z in coords],
                      uv,color,mode,indices)
    remainders={}
    report=[]
    for street,source,edge,remainder in registrations:
        if edges.get(source)!=(True,False):
            continue
        span=math.dist(*edge)
        if not any(l<=.03 and r>=span-.03 for l,r in clearance.exposed_spans(edge)):
            continue
        kit=Elevation(edge,group,surface)
        kit.detail_layer="Authored street frontage"
        kit.metric_field=_PAINTED_BRICK
        kit.closed_blocks=True
        kit.collision=True
        front=street=="East Church Street"
        if front and field_height<_CHURCH_EAVE:
            continue
        shutter=.40 if front else .30
        samples=_CARROLL_SASH
        if front:
            courses=(*_CHURCH_SASH,(_CHURCH_UPPER_AXES,_CHURCH_EAVE*_CHURCH_UPPER_CENTER,1.47))
            samples=[(u,y,h) for row,y,h in courses for u in row]
        windows=[]
        for u,y,h in samples:
            center=u*span
            w=1.04 if front else .94
            l,r,b,t=center-w*.5,center+w*.5,y-h*.5,y+h*.5
            if clearance.window(edge,l-shutter-.057,r+shutter+.057,b-.08,t+.08,observed=True):
                windows.append((l,b,r,t))
        if not windows:
            continue
        stairs=None
        door=None
        if front and not any(tags.get(k)=="no" for k in ("doors","building:doors","entrance")):
            center=span*.668
            stairs=_stairs(edge,center,site_grade,ground,walk,blocked)
            if stairs:
                l,r=center-.54,center+.54
                b=stairs[-1]-site_grade
                t=b+2.42
                if not clearance.opening_conflict(edge,l-.16,r+.16,b,t+.12,observed=True):
                    clearance.reserve(edge,"authored Church entrance",l-.16,r+.16,b,t+.12)
                    door=(l,b,r,t)
        # The same wall-space cutter used for other authored fronts leaves true
        # apertures in the original wall plane. Glass and the closed door leaf
        # have colliders at their recessed positions.
        holes=[(l,r,b,t) for l,b,r,t in windows+([door] if door else [])]
        for l,r,b,t in clearance.cut_portals((0,span,.10,field_height),holes):
            kit.surface(((l,b,0),(l,t,0),(r,t,0),(r,b,0)),_PAINTED_BRICK)
        # Join the flush authored field to the original 0.36 m stock pocket
        # only at the interval boundary; leave the adjacent wall as emitted.
        u=0. if front else span
        top=datum+3.68-site_grade
        jamb=((u,.10,-.36),(u,top,-.36),(u,top,0),(u,.10,0))
        kit.surface(jamb if front else jamb[::-1],_PAINTED_BRICK)
        for window in windows:
            _window(kit,window,shutter)
        if door:
            _entry(kit,door,stairs,absolute_face,group)
            entry_footprints.append(_footprint(edge,stairs[0],stairs[1],0.,1.30))
        if front:
            kit.collision=False
            # Church's eave has a dark fascia between projecting pale mouldings.
            fascia=((79,77,68),0)
            for lo,hi,depth,finish in ((-.58,-.49,.14,_TRIM),(-.49,-.40,.22,_TRIM),
                                       (-.40,-.18,.20,fascia),(-.18,-.10,.27,_TRIM),
                                       (-.10,0.,.34,_TRIM)):
                kit.block(.018,span-.018,_CHURCH_EAVE+lo,_CHURCH_EAVE+hi,-.018,depth,finish)
        remainders[source]=remainder
        face_report=dict(street=street,edge=edge,spanM=round(span,3),windowBoxesM=windows,
                         doorwayM=door,thresholdY=round(stairs[-1],3) if door else None,
                         datumY=round(site_grade,3),tiers=2 if door else 0)
        if front:
            face_report["roofline"]=dict(corniceY=round(site_grade+_CHURCH_EAVE,3),
                shellTopY=round(datum+height,3),residualAboveCorniceM=round(field_height-_CHURCH_EAVE,3),
                source="0.75 m USGS 3DEP street-edge roof returns and photographed upper bay spacing")
        report.append(face_report)
    return remainders,dict(address="200 East Church Street",parcel=_PARCEL,source=_SOURCE,
                           registration="photo-normalized joinery on the existing parcel-facing wall planes",
                           faces=report) if report else None


def keep_adjacent_frontage(remainders):
    """Clip the original ground-floor fascia at the authored wall boundary."""
    def adapt(edge, emit):
        remainder=remainders.get(edge)
        if not remainder:
            return emit
        a,b=remainder
        cut,end=(b,a) if a==edge[0] else (a,b)
        run=math.dist(cut,end)
        vx,vz=(end[0]-cut[0])/run,(end[1]-cut[1])/run

        def stock(group, coords, uvs, color, mode, indices):
            distances=[(x-cut[0])*vx+(z-cut[1])*vz for x,_,z in coords]
            distances=[d if abs(d)>1e-7 else 0. for d in distances]
            if min(distances)>=0:
                emit(group,coords,uvs,color,mode,indices)
                return
            if max(distances)<=0:
                return
            data=[(*xyz,*uv) for xyz,uv in zip(coords,uvs)]
            result=[]
            triangles=[]
            for pos in range(0,len(indices),3):
                ids=indices[pos:pos+3]
                polygon=[]
                for i,j in zip(ids[-1:]+ids[:-1],ids):
                    a,b=distances[i],distances[j]
                    if (a<0<b) or (b<0<a):
                        t=a/(a-b)
                        polygon.append(tuple(x+(y-x)*t for x,y in zip(data[i],data[j])))
                    if b>=0:
                        polygon.append(data[j])
                if len(polygon)<3:
                    continue
                start=len(result)
                result.extend(polygon)
                for k in range(1,len(polygon)-1):
                    triangles.extend((start,start+k,start+k+1))
            if triangles:
                emit(group,[v[:3] for v in result],[v[3:] for v in result],color,mode,triangles)
        return stock
    return adapt
