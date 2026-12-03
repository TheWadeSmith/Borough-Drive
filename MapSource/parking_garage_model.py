"""Open-deck parking structures fitted to the original surveyed plan in metre coordinates."""
import math

import mapbox_earcut
import numpy as np
from shapely.geometry import LineString, Point, Polygon, box
from shapely.geometry.polygon import orient
from shapely.ops import unary_union


def _parts(shape, kind):
    if shape.is_empty:
        return
    if shape.geom_type == kind:
        yield shape
    elif hasattr(shape, "geoms"):
        for child in shape.geoms:
            yield from _parts(child, kind)


def _deck_levels(tags, height):
    for key in ("building:levels", "parking:levels"):
        try:
            levels = int(tags[key])
        except (ValueError, TypeError, KeyError):
            continue
        if 1 <= levels <= 32 and 2.25 <= (height - .85) / levels <= 5.2:
            return levels
    return max(1, min(32, round((height - .85) / 3.1)))


class _Writer:
    def __init__(self, emit, clip):
        self.emit = emit
        self.clip = clip

    def surface(self, shape, elevation, material, *, down=False, solid=True):
        if self.clip is not None:
            shape = shape.intersection(self.clip)
        for p in _parts(shape, "Polygon"):
            if p.area < .0001:
                continue
            rings = [np.asarray(r.coords[:-1], dtype="float64") for r in (p.exterior, *p.interiors)]
            xy = np.concatenate(rings)
            indices = mapbox_earcut.triangulate_float64(xy, np.cumsum([len(r) for r in rings], dtype="uint32"))
            if len(indices):
                triangles = indices if down else indices.reshape(-1,3)[:,::-1].ravel()
                self.emit(material, [(x,elevation(x,z),z) for x,z in xy], xy.tolist(), triangles.tolist(), solid)

    def wall(self, start, end, bottom, top, material, solid=True):
        line = LineString([start, end])
        if self.clip is not None:
            line = line.intersection(self.clip)
        for segment in _parts(line, "LineString"):
            a,b = segment.coords[0], segment.coords[-1]
            length = math.dist(a,b)
            if length < .002:
                continue
            # Keep the original edge direction so clipped pages share outward normals and metric UVs.
            if math.dist(a,start) > math.dist(b,start):
                a,b = b,a
            lo,hi = bottom(*a),top(*a)
            end_lo,end_hi = bottom(*b),top(*b)
            if max(hi-lo, end_hi-end_lo) < .001:
                continue
            u = math.dist(start,a)
            self.emit(material, [(a[0],lo,a[1]),(a[0],hi,a[1]),(b[0],end_hi,b[1]),(b[0],end_lo,b[1])],
                      [(u,lo),(u,hi),(u+length,end_hi),(u+length,end_lo)], [0,1,2,0,2,3], solid)

    def sides(self, shape, bottom, top, material, solid=True):
        for p in _parts(shape, "Polygon"):
            p = orient(p, sign=1)
            for ring in (p.exterior, *p.interiors):
                points = list(ring.coords)
                for a,b in zip(points,points[1:]):
                    self.wall(a,b,bottom,top,material,solid)


def _frame(p):
    corners = list(p.minimum_rotated_rectangle.exterior.coords)[:4]
    i = max(range(4), key=lambda i: math.dist(corners[i], corners[(i+1)%4]))
    a,b = corners[i], corners[(i+1)%4]
    length = math.dist(a,b)
    width = math.dist(b,corners[(i+2)%4])
    ex,ez = (b[0]-a[0])/length, (b[1]-a[1])/length
    cx,cz = p.minimum_rotated_rectangle.centroid.coords[0]

    def point(x,z):
        return cx+x*ex-z*ez, cz+x*ez+z*ex

    def rect(x,z,w,d):
        return Polygon([point(x,z),point(x+w,z),point(x+w,z+d),point(x,z+d)])

    def station(x,z):
        return (x-cx)*ex+(z-cz)*ez

    return length,width,point,rect,station


def _entrance_points(entrance):
    if entrance is None:
        return []
    if isinstance(entrance,Point):
        return [entrance]
    if len(entrance)==2 and all(isinstance(v,(int,float,np.number)) for v in entrance):
        return [Point(entrance)]
    return [v if isinstance(v,Point) else Point(v) for v in entrance]


def _portal_pads(p, targets, floor, ceiling, exposed):
    perimeter=LineString(p.exterior)
    pads=[]
    for target in targets:
        if perimeter.distance(target)>.85 or (exposed is not None and exposed.distance(target)>.85):
            continue
        center=perimeter.project(target)
        left=perimeter.interpolate((center-1.8)%perimeter.length)
        middle=perimeter.interpolate(center)
        right=perimeter.interpolate((center+1.8)%perimeter.length)
        distance=left.distance(right)
        # The chord remains close to the actual frontage, including mapped nodes on
        # an almost straight wall. A sharp building corner is not a vehicle portal.
        if distance<3.57 or middle.distance(LineString([left,right]))>.12:
            continue
        ex=(right.x-left.x)/distance
        ez=(right.y-left.y)/distance
        def at(s,d):
            return middle.x+s*ex-d*ez, middle.y+s*ez+d*ex
        sweep=Polygon([at(-1.76,.18),at(1.76,.18),at(1.76,3),at(-1.76,3)])
        if not p.covers(sweep):
            continue
        heights=[floor(*at(s,d)) for d in (0,1.5,3) for s in (-1.7,0,1.7)]
        if max(heights)>ceiling-2.15 or max(heights)-min(heights)>.48:
            continue
        pad=Polygon([at(-1.8,-.16),at(1.8,-.16),at(1.8,1.35),at(-1.8,1.35)])
        if any(pad.equals_exact(existing,.01) for existing in pads):
            continue
        pads.append(pad)
    return pads


def _ground_slab(writer, shape, height, material, detail):
    # Small world-aligned patches limit interpolation error against the terrain.
    # A shared boundary gets the same samples even when one deck spans multiple pages.
    size=9 if detail else 12
    x0,z0,x1,z1=shape.bounds
    for i in range(math.floor(x0/size),math.ceil(x1/size)):
        for j in range(math.floor(z0/size),math.ceil(z1/size)):
            cell=box(i*size,j*size,(i+1)*size,(j+1)*size)
            if shape.intersects(cell):
                writer.surface(shape.intersection(cell),height,material)

def _parking_marker(writer, footprint, pad, grade, ceiling):
    """A small enamel parking marker on the parapet beside a supported public entry."""
    a,b,c,_=list(pad.exterior.coords)[:4]
    size=math.dist(a,b)
    ex,ez=(b[0]-a[0])/size,(b[1]-a[1])/size
    # Put the pole on the existing parapet behind its outer face. Neither the pole
    # nor the panel narrows the reserved vehicle portal.
    for direction in (1,-1):
        end=b if direction==1 else a
        cx=end[0]+direction*.46*ex-.28*ez
        cz=end[1]+direction*.46*ez+.28*ex
        def point(u,d):
            return cx+u*ex-d*ez,cz+u*ez+d*ex
        panel=Polygon([point(-.31,-.015),point(.31,-.015),point(.31,.06),point(-.31,.06)])
        if not footprint.covers(panel):
            continue
        bottom=grade(cx,cz)+1.12
        if bottom+.68>ceiling-.08:
            continue
        pole=Polygon([point(-.035,.023),point(.035,.023),point(.035,.09),point(-.035,.09)])
        writer.sides(pole,lambda x,z:grade(x,z)+.72,lambda x,z:bottom+.05,"castconcrete",False)
        writer.sides(panel,lambda x,z:bottom,lambda x,z:bottom+.68,"parking-sign",False)
        # A clipped vertical letter with a true counter, in the local upright sign plane.
        glyph=Polygon([(-.125,.10),(-.055,.10),(-.055,.274),(.028,.274),(.092,.29),
                       (.14,.33),(.16,.39),(.16,.456),(.14,.512),(.09,.554),
                       (.032,.574),(-.125,.574)],
                      holes=[[(-.055,.349),(.025,.349),(.066,.362),(.085,.39),
                              (.085,.444),(.066,.477),(.028,.499),(-.055,.499)]])
        if writer.clip is not None:
            baseline=LineString([point(-.31,-.019),point(.31,-.019)])
            visible=baseline.intersection(writer.clip)
            cuts=[box(baseline.project(Point(line.coords[0]))-.31,0,
                      baseline.project(Point(line.coords[-1]))-.31,.68) for line in _parts(visible,"LineString")]
            glyph=glyph.intersection(unary_union(cuts))
        for part in _parts(glyph,"Polygon"):
            rings=[list(r.coords)[:-1] for r in (part.exterior,*part.interiors)]
            xy=np.array([v for ring in rings for v in ring],dtype="float64")
            tri=mapbox_earcut.triangulate_float64(xy,np.cumsum([len(r) for r in rings],dtype="uint32"))
            coords=[]
            for u,v in xy:
                x,z=point(u,-.019)
                coords.append((x,bottom+v,z))
            if len(tri):
                writer.emit("parking-letter",coords,xy.tolist(),tri.reshape(-1,3)[:,::-1].ravel().tolist(),False)
        return True
    return False

def emit_garage(footprint,tags,base_y,height,emit,*,entrance=None,ground=None,clip=None,detail=True,exposed_boundary=None):
    """Emit absolute BD01 geometry via emit(material, xyz, metre_uv, indices, collides).

    base_y is the finished grade of the entry floor; height ends at the roof coping.
    Give the full, unclipped footprint with every page so floor and bay phase remain stable.
    """
    if (footprint is None or footprint.geom_type!="Polygon" or footprint.is_empty or
            not footprint.is_valid or footprint.area<70 or height is None or not math.isfinite(height)
            or not math.isfinite(base_y) or not 2.7<=height<=130):
        return None
    p=orient(footprint,sign=1.)
    length,width,point,rect,station=_frame(p)
    if width<7 or (clip is not None and not p.intersects(clip)):
        return None
    writer=_Writer(emit,clip)
    levels=_deck_levels(tags,height)
    floor_rise=(height-.85)/levels
    cap=base_y+height
    concrete="castconcrete"
    deck_finish="broomconcrete"
    finish=str(tags.get("building:material","")).lower()
    masonry=finish in ("brick","bricks","masonry:brick")
    facade="commonbrick" if masonry else concrete

    def fixed(y):
        return lambda x,z:y

    # A mapped doorway node often lies between two collinear segments. Fit both
    # adjoining segments as one street face before reserving openings or repeating bays.
    # Slabs retain the original polygon, and side details clip to that polygon.
    guide=p.simplify(.045, preserve_topology=True)
    outside=list(guide.exterior.coords)
    edges=[LineString([a,b]) for a,b in zip(outside,outside[1:]) if math.dist(a,b)>.002]
    grade=(lambda x,z: ground(x,z)+.035) if ground is not None else fixed(base_y)
    slab=.25
    targets=_entrance_points(entrance) if ground is not None else []
    access_pads=_portal_pads(p,targets,grade,base_y+floor_rise-slab,exposed_boundary)
    access_area=unary_union(access_pads)
    # One broad one-way internal ramp lane with a parallel return aisle and level turning
    # space at both ends. Its entire clearance rectangle must fit, including around holes.
    run=floor_rise/.12
    lane=4.4
    ramp=None
    if access_pads and width>=18 and length>=run+14:
        for lane_center in (-width*.21,width*.21,0):
            z=lane_center-lane/2
            start=-run/2
            return_side=1 if lane_center<=0 else -1
            region=rect(start-6.6,z-(5.4 if return_side<0 else .4),run+13.2,lane+5.8)
            toe=[grade(*point(start,z+v)) for v in (0,lane/2,lane)]
            first_rises=[base_y+floor_rise-y0 for y0 in toe]
            if (p.covers(region) and region.distance(access_area)>1 and min(first_rises)>=2.4
                    and max(first_rises)/run<=.15):
                ramp=(start,z,rect(start,z,run,lane),region)
                break

    floors=[base_y+j*floor_rise for j in range(levels+1)]
    _ground_slab(writer,p,grade,deck_finish,detail)
    for y in floors[1:]:
        surface=p if ramp is None else p.difference(ramp[2])
        writer.surface(surface,fixed(y),deck_finish)
        writer.surface(surface,fixed(y-slab),concrete,down=True)
        writer.sides(surface,fixed(y-slab),fixed(y),concrete)
    # Outer piers and long horizontal spandrels leave genuine openings. All run inside
    # the footprint, including corners and courtyard walls. Reserve the opening at grade.
    rings=[(edges,True)]
    for hole in guide.interiors:
        coords=list(hole.coords)
        rings.append(([LineString([a,b]) for a,b in zip(coords,coords[1:]) if math.dist(a,b)>.002],False))
    # Miter all outside/courtyard turns as one ring. The ring also has a single roof
    # coping surface at each corner, avoiding overlapping horizontal faces.
    guards=p.difference(p.buffer(-.19,join_style="mitre"))
    if exposed_boundary is not None:
        guards=guards.intersection(exposed_boundary.buffer(.27,cap_style="flat",join_style="mitre"))
    grade_guards=guards
    if access_pads:
        grade_guards=guards.difference(access_area)
    for j,floor in enumerate(floors):
        footprint_band=guards if j else grade_guards
        foot=fixed(floor) if j else (lambda x,z:grade(x,z)-.08)
        head=fixed(floor+(.85 if j==levels else .79)) if j else (lambda x,z:grade(x,z)+.79)
        writer.sides(footprint_band,foot,head,facade)
        writer.surface(footprint_band,head,concrete)
    posts=[]
    headers=[]
    spanning=[]
    for ring,outer in rings:
        for edge_idx,edge in enumerate(ring):
            if exposed_boundary is not None and edge.distance(exposed_boundary)>.09:
                continue
            (ax,az),(bx,bz)=edge.coords
            n=edge.length
            ex,ez=(bx-ax)/n,(bz-az)/n
            bays=max(1,round(n/(6.3 if masonry else 7.2)))


            def strip(lo,hi,front,back):
                def q(u,v):return ax+u*ex-v*ez,az+u*ez+v*ex
                area=Polygon([q(lo,front),q(hi,front),q(hi,back),q(lo,back)])
                return area if p.covers(area) else area.intersection(p)

            for i in range(bays+1):
                axis=n*i/bays
                half=.36 if masonry else .25
                lo=max(0,axis-half)
                hi=min(n,axis+half)
                if hi-lo<.02:
                    continue
                center=edge.interpolate(axis)
                if exposed_boundary is not None and exposed_boundary.distance(center)>.09:
                    continue
                # Recess the tall support just inside the spandrel. One continuous pier
                # serves every floor, retaining bay depth without repeated hidden faces.
                pier=strip(lo,hi,.205,.78)
                if pier.intersects(access_area):
                    spanning.append(pier)
                else:
                    posts.append(pier)
                if detail and masonry:
                    headers.append(strip(max(0,lo-.09),min(n,hi+.09),.195,.81))
    # Carry each real outside corner with a continuous pier, tucked off the outer
    # spandrel plane so the shared metre-scale finishes never fight each other.
    inset=p.buffer(-.025,join_style="mitre")
    for ring,outer in rings:
        for i,edge in enumerate(ring):
            vertex=Point(edge.coords[0])
            if exposed_boundary is not None and exposed_boundary.distance(vertex)>.09:
                continue
            if access_pads and vertex.distance(access_area)<.9:
                continue
            previous=ring[i-1]
            incoming=previous.interpolate(max(0,previous.length-.55))
            outgoing=edge.interpolate(min(edge.length,.55))
            if vertex.distance(LineString([incoming,outgoing]))>.085:
                posts.append(inset.intersection(vertex.buffer(.81 if masonry else .65,quad_segs=2)))
    for members,y0 in ((posts,base_y),(spanning,floors[1])):
        if members and y0<floors[-1]-slab:
            writer.sides(unary_union(members),grade if members is posts else fixed(y0),fixed(floors[-1]-slab),facade)
    if headers:
        # Cast capitals give the brick-framed bays a varied silhouette under the top deck.
        capitals=unary_union(headers)
        writer.sides(capitals,fixed(floors[-1]-slab-.18),fixed(floors[-1]-slab),concrete)
        writer.surface(capitals.difference(unary_union(posts+spanning)),
                       fixed(floors[-1]-slab-.18),concrete,down=True)
    if ramp is not None:
        start,z,aperture,_=ramp
        for floor in floors[:-1]:
            def rise(x,gz):
                s=station(x,gz)
                t=max(0,min(1,(s-start)/run))
                if floor==base_y:
                    ux,uz=point(1,0);ox,oz=point(0,0)
                    toe=grade(x-(s-start)*(ux-ox),gz-(s-start)*(uz-oz))
                    return toe*(1-t)+floors[1]*t
                return floor+floor_rise*t
            writer.surface(aperture,rise,deck_finish)
            writer.surface(aperture,lambda x,gz:rise(x,gz)-slab,concrete,down=True)
            for side in (z,z+lane-.18):
                rail=rect(start,side,run,.18)
                writer.sides(rail,rise,lambda x,gz:rise(x,gz)+.80,concrete)
                writer.surface(rail,lambda x,gz:rise(x,gz)+.80,concrete)
        # Upper-floor guards beside the shaft. Both ends stay open to the flat turn pads.
        for floor in floors[1:]:
            for side in (z-.18,z+lane):
                rail=rect(start,side,run,.18)
                writer.sides(rail,fixed(floor),fixed(floor+.80),concrete)
                writer.surface(rail,fixed(floor+.80),concrete)

    # Interior support lines and rooftop striping use the same full-plan frame on every page.
    for x in np.arange(-length/2+8,length/2-3,12):
        for z in np.arange(-width/2+7,width/2-3,13):
            column=rect(x,z,.50,.50)
            if not p.contains(column) or (ramp and column.intersects(ramp[3])):continue
            if access_pads and column.distance(access_area)<3.5:continue
            writer.sides(column,grade,fixed(floors[-1]-slab),concrete)
    if detail and width>=17:
        for z in (-width/2+1,width/2-5.7):
            for x in np.arange(-length/2+3,length/2-2,2.65):
                stall=rect(x,z,.11,4.7)
                if p.contains(stall) and not (ramp and stall.intersects(ramp[3])):
                    writer.surface(stall,fixed(floors[-1]+.012),"stall-paint",solid=False)
    markers=0
    if detail and (tags.get("access") in ("yes","public","permissive") or tags.get("operator:type")=="government"):
        markers=sum(_parking_marker(writer,p,pad,grade,floors[1]-slab) for pad in access_pads)
    return {"inferredParkingMarkers":markers,"levels":levels,"deckRiseM":round(floor_rise,3),"roofDeckY":round(floors[-1],3),
            "copingY":round(cap,3),"facadeFinish":facade,"vehiclePortals":len(access_pads),
            "interlevelRamp":ramp is not None}
