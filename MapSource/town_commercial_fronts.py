"""Fit storefront dressing and mapped outdoor dining after public routes are known."""

import math
import zlib

from shapely import union_all
from shapely.geometry import LineString, Point, Polygon
from shapely.ops import nearest_points
from shapely.strtree import STRtree

import town_commercial_art as art

FOOD = {"restaurant", "cafe", "fast_food", "ice_cream", "bar", "pub"}


def frame(edge):
    a,b = edge
    span = math.dist(a,b)
    dx,dz = (b[0]-a[0])/span,(b[1]-a[1])/span
    return span,(dx,dz),(dz,-dx)


def move(at,axis,dist):
    return at[0]+axis[0]*dist,at[1]+axis[1]*dist


def pad(at,front,width,depth):
    across = (front[1],-front[0])
    return Polygon([move(move(at,across,sign*width/2),front,end*depth/2)
                    for sign,end in ((-1,-1),(1,-1),(1,1),(-1,1))])


def edge_of(raw):
    return tuple(tuple(p) for p in raw)


def bake(buildings, architecture, signs, nodes, tags, polygons, hard, walks, blocked,
         view, ground, group, face, nav, occupied, *, vehicle_space=None):
    """Use mapped tenancy/terraces and emitted shop geometry as separate sources."""
    walls = STRtree([p for _,_,p in buildings])
    patios = [(key,p) for key,t,p in polygons if t.get("leisure")=="outdoor_seating"
              and t.get("access") not in ("no","private") and t.get("layer","0") in ("","0")
              and t.get("level","0") in ("","0") and t.get("location") not in ("indoor","roof","underground")
              and t.get("indoor")!="yes"]
    patios.sort(key=lambda item:str(item[0]))
    dining = [(key,t,Point(nodes[key])) for key,t in tags.items()
              if key in nodes and t.get("amenity") in FOOD and t.get("level","0")=="0"
              and t.get("location") not in ("underground","indoor")]
    dining.extend((key,t,p.representative_point()) for key,t,p in buildings
                  if t.get("amenity") in FOOD)
    tenants = STRtree([p for _,_,p in dining])
    service = [(k,t,Point(nodes[k])) for k,t in tags.items() if k in nodes
               and t.get("layer","0") in ("","0") and t.get("level","0") in ("","0")
               and t.get("location") not in ("indoor","underground","roof") and t.get("indoor")!="yes"
               and (t.get("man_made") in ("ventilation_shaft","grease_trap") or t.get("amenity")=="grease_trap")]
    shops={}
    for sign in signs:
        if sign.get("edge") and sign.get("building"):
            shops.setdefault((sign["building"],edge_of(sign["edge"])),[]).append(sign)
    doors={}
    egress=[]
    for key,t,p in buildings:
        info=architecture.get(key,{})
        for record in info.get("displayBays",()):
            if record.get("entryM") is None:
                continue
            edge=edge_of(record["edge"])
            span,tangent,out=frame(edge)
            pos=move(edge[0],tangent,record["entryM"])
            egress.append(LineString([pos,move(pos,out,5.)]).buffer(1.16,cap_style="flat"))
            doors[key,edge]=pos
    protected=union_all([blocked,*egress])
    output=[]

    def place(name, model, at, heading, width, depth, available, *, args=(), clear=None, bounded=True):
        outline=pad(at,heading,width,depth)
        envelope=outline.buffer(.08)
        if (not view.covers(envelope) or not available.covers(envelope)
                or protected.intersects(envelope)
                or any(p.intersects(envelope) for p in occupied)
                or len(walls.query(envelope,predicate="intersects"))
                or clear is not None and clear.intersects(envelope)):
            return False
        level=ground.height(*at)+.14
        if max(abs(ground.height(*p)+.14-level) for p in list(outline.exterior.coords))>.12:
            return False
        art.emit(name,model,at,heading,level,group,face,*args,collision=bounded)
        occupied.append(envelope)
        if bounded and nav is not None:
            nav.append(outline)
        return True

    for key,t,p in buildings:
        if len(output)>=160:
            break
        info=architecture.get(key,{})
        if info.get("landmark") or not view.intersects(p):
            continue
        for record in info.get("displayBays",()):
            if record.get("headerM") is None or "catalogGeometry" in record:
                continue
            edge=edge_of(record["edge"])
            row=shops.get((key,edge),())
            if len(row)!=1 or info.get("mappedDoorAwnings") or info.get("photoAwningRuns"):
                continue
            sign=row[0]
            if any(sign.get(k) for k in ("mark","signStudy","observedArt","mount","signReference")):
                continue
            span,tangent,out=frame(edge)
            if span<5.2:
                continue
            sign_at=LineString(edge).project(Point(sign["x"],sign["z"]))
            door=doors.get((key,edge))
            near=sign_at if door is None else LineString(edge).project(Point(door))
            left_first=zlib.crc32(str(key).encode())%2==0
            ends=(.58,span-.58) if left_first else (span-.58,.58)
            fit=[]
            foundation=ground.height(p.centroid.x,p.centroid.y)
            header=record["headerM"]
            for u in ends:
                point=move(edge[0],tangent,u)
                projection=LineString([move(point,out,.04),move(point,out,.84)]).buffer(.09,cap_style="flat")
                if (abs(u-near)<1.65 or len(walls.query(projection,predicate="intersects"))
                        or vehicle_space is not None and vehicle_space.intersects(projection)):
                    continue
                design=sign.get("kind") in FOOD
                base=foundation+header-.50
                local_ground=ground.height(*point)
                decorative=abs(u-sign_at)>sign["w"]/2+.33
                if decorative and zlib.crc32((str(key)+"/basket").encode())%4==0 and base+.34-local_ground>=2.50:
                    art.emit("hanging basket",art.planter,move(point,out,.40),out,base+.34,group,face,True)
                    fit.append("hanging basket")
                elif decorative and base+.20-local_ground>=2.55:
                    art.emit("hanging shop blade",art.blade,move(point,out,.52),out,base,
                             group,face,art.RED if design else art.BLUE)
                    fit.append("blade bracket")
                stand=move(point,out,.49)
                corridor=pad(move(stand,out,1.25),out,1.15,1.45)
                if hard.covers(corridor) and not protected.intersects(corridor):
                    if place("shop planter",art.planter,stand,out,.76,.76,hard):
                        fit.append("planter")
                    if design:
                        menu=move(stand,tangent,.66 if u<span*.5 else -.66)
                        if place("menu stand",art.a_board,menu,out,.50,.48,hard):
                            fit.append("menu stand")
                if fit:
                    output.append(dict(site=str(key),tenant=sign.get("tenant"),point=point,items=fit,
                                       basis="standard generated shop header and clear paved frontage"))
                    break

    # Explicit patio outlines own furniture, including terraces next to a wide public path.
    for key,shape in patios[:40]:
        if shape.area<8 or not view.covers(shape):
            continue
        loc=shape.representative_point()
        nearby=tenants.query(shape,predicate="dwithin",distance=14) if dining else []
        if len(nearby)==0:
            continue
        ident,tags_here,tenant=min((dining[i] for i in nearby),key=lambda item:shape.distance(item[2]))
        nearest=nearest_points(tenant,shape)[1]
        if blocked.intersection(LineString([tenant,nearest])).length>1.2:
            continue
        boundary=shape.minimum_rotated_rectangle
        edge=max(zip(boundary.exterior.coords,list(boundary.exterior.coords)[1:]),key=lambda e:math.dist(*e))
        span,tangent,out=frame(edge)
        if math.dist(move((loc.x,loc.y),out,1),(tenant.x,tenant.y))>loc.distance(tenant):
            out=(-out[0],-out[1])
        loc=(loc.x,loc.y)
        available=shape.intersection(hard)
        if available.area<7:
            continue
        door=nearest_points(Point(loc),walks)[1] if not walks.is_empty else nearest
        access=LineString([door,Point(loc)]).buffer(.69,cap_style="square") if door.distance(Point(loc))>.2 else Polygon()
        if access.is_empty:
            # Keep a circulation lane through the middle of the mapped terrace.
            access=pad(loc,out,1.30,shape.length)
        fit=[]
        for i,side in enumerate((-1,1)):
            for distance in (1.65,2.20,2.75):
                at=move(loc,tangent,side*distance)
                args=(i==1,i==0)
                width,depth=(2.12,2.12) if args[0] else (1.88,1.04)
                if place("patio table and chairs",art.table,at,out,width,depth,available,args=args,clear=access):
                    fit.extend(["square table" if i==0 else "round table","chairs"])
                    if args[0]:
                        fit.append("umbrella")
                    break
        if not fit:
            continue
        # Small pieces only at terrace margins. Size/clearance can omit any of them.
        for name,model,width,depth,at in (
            ("host stand",art.lectern,.5,.45,move(move(loc,tangent,-1.10),out,1.55)),
            ("patio menu",art.a_board,.55,.49,move(move(loc,tangent,1.16),out,1.55)),
            ("patio rail",art.rail,1.37,.16,move(move(loc,tangent,2.00),out,-1.55)),
            ("string light supports",art.festoon,2.54,.23,move(move(loc,tangent,-1.65),out,-1.63)),
        ):
            if place(name,model,at,out,width,depth,available,clear=access):
                fit.append(name)
        if tags_here.get("takeaway") in ("yes","only") and place(
                "pickup shelf",art.pickup,move(move(loc,tangent,1.30),out,-2.23),out,.76,.47,available,clear=access):
            fit.append("pickup shelf")
        output.append(dict(site=str(key),osmTenant=str(ident),tenant=tags_here.get("name"),point=loc,items=fit,
                           basis="mapped outdoor-seating polygon, nearby food use and clear hardscape"))

    garage_nodes=[(key,t,Point(nodes[key])) for key,t in tags.items() if
                  key in nodes and (t.get("entrance")=="garage" or t.get("door")=="garage")]
    garage_points=STRtree([p for _,_,p in garage_nodes])
    for key,t,p in buildings:
        if (t.get("shop") not in ("car_repair","tyres")
                and t.get("amenity")!="vehicle_inspection") or not view.covers(p) or not garage_nodes:
            continue
        if architecture.get(key,{}).get("landmark"):
            continue
        bays=garage_points.query(p.boundary,predicate="dwithin",distance=.36)
        if not len(bays):
            continue
        token,door_tag,door=min((garage_nodes[i] for i in bays),key=lambda g:p.boundary.distance(g[2]))
        from shapely.geometry.polygon import orient
        ring=list(orient(p,1).exterior.coords)
        edge=min(zip(ring,ring[1:]),key=lambda e:LineString(e).distance(door))
        span,tangent,out=frame(edge)
        u=LineString(edge).project(door)
        anchor=move(edge[0],tangent,u)
        from carriageways import measured_width
        width=measured_width(door_tag.get("width")) or 2.85
        height=2.85
        b_height=architecture.get(key,{}).get("heightMetres",0)
        if not 2.4<=width<=4.5 or not width/2+.15<=u<=span-width/2-.15 or b_height<height+.26:
            continue
        datum=ground.height(*anchor)
        art.emit("auto service bay surround",art.bay_surround,anchor,out,datum,group,face,width,height)
        items=["service bay surround"]
        work_zone=pad(move(anchor,out,2.40),out,width+.65,5.1)
        for name,model,have,side in (
            ("vehicle inspection marker",art.inspection,t.get("amenity")=="vehicle_inspection"
             or t.get("service:vehicle:inspection")=="yes",-1),
            ("tire rack",art.tire_rack,t.get("shop")=="tyres" or t.get("service:tyres")=="yes",1),
        ):
            at=move(move(anchor,tangent,side*(width*.5+1.20)),out,.60)
            if have and place(name,model,at,out,1.18,.57,hard,clear=work_zone.union(walks)):
                items.append(name)
        output.append(dict(site=str(key),door=str(token),tenant=t.get("name"),point=anchor,items=items,
                           basis="mapped auto service use and garage opening; bay trim dimensions inferred"))

    for key,t,marker in service[:40]:
        if not view.covers(marker) or not dining:
            continue
        candidates=tenants.query(marker,predicate="dwithin",distance=16)
        if not len(candidates):
            continue
        ident,tenant_tags,tenant=min((dining[i] for i in candidates),key=lambda r:marker.distance(r[2]))
        dx,dz=marker.x-tenant.x,marker.y-tenant.y
        run=math.hypot(dx,dz)
        if run<.5:
            continue
        kind="exhaust" if t.get("man_made")=="ventilation_shaft" else "grease service"
        model=art.exhaust if kind=="exhaust" else art.grease
        at=(marker.x,marker.y)
        if place(kind,model,at,(dx/run,dz/run),.86,.68,hard,clear=walks.buffer(.32)):
            output.append(dict(site=str(key),osmTenant=str(ident),tenant=tenant_tags.get("name"),point=at,
                               items=[kind],basis="mapped kitchen service fixture near a food tenant"))
    return output
