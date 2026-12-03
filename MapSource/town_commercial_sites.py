"""Site-fitted parking and forecourt elements; existing routes retain ownership."""

import math

from shapely import union_all
from shapely.geometry import LineString, Point, Polygon

import town_commercial_art as art
from town_commercial_fronts import move, pad


def east_coast(origin):
    lon,lat=origin
    return -82.5<lon<-66.8 and 30.4<lat<47.6


def yaw(value):
    q=math.radians(value)
    return math.sin(q),math.cos(q)


def surfaces(geometry):
    if geometry.geom_type=="Polygon":
        return [geometry] if not geometry.is_empty else []
    return [p for item in getattr(geometry,"geoms",()) for p in surfaces(item)]


def emit_price(at,axis,variant,ground,group,face,nav):
    compact=variant=="compact"
    art.emit("fuel price board",art.price_board,at,axis,ground.height(*at)+.16,
             group,face,compact,collision=True)
    if nav is not None:
        nav.append(pad(at,axis,1.14 if compact else 1.75,.43))


def scale_for_pump(variant):
    return {"compact":(.87,.95,.89),"truck diesel":(1.13,1.06,1.08),
            "independent":(.94,.96,1.03)}.get(variant,(1,1,1))


def fuel_details(yard, islands, installations, pumpdir, tags, nodes, node_tags, blocked,
                 ground, group, face, nav, *, reviewed=False, service_blocked=None):
    rows=[]
    occupied=[]
    if not reviewed:
        for point,island in zip(installations,islands):
            center=move(point,pumpdir,-1.45)
            body=pad(center,pumpdir,.36,.34)
            if island.covers(body) and not blocked.intersects(body):
                art.emit("fuel squeegee",art.service_post,center,pumpdir,ground.height(*center)+.19,
                         group,face,"squeegee",collision=True)
                rows.append(dict(kind="squeegee",point=center,basis="fitted pump island equipment"))
                if nav is not None:
                    nav.append(body)
    service_blocked=blocked if service_blocked is None else service_blocked
    for kind,amenity in (("air","compressed_air"),("vacuum","vacuum_cleaner")):
        allowed=any(tags.get(key)=="yes" for key in (amenity,"service:"+kind))
        candidates=[(nodes[key],"mapped service",t.get("access")) for key,t in node_tags.items()
                    if key in nodes and t.get("amenity")==amenity and yard.covers(Point(nodes[key]))]
        if allowed:
            # Find a back-of-forecourt margin well off the admitted vehicle approaches.
            candidates.extend(((x,z),"tagged service; inferred edge pad",None)
                              for poly in surfaces(yard) for x,z in poly.exterior.segmentize(2.5).coords[:-1])
        for at,basis,access in candidates:
            if access in ("no","private"):
                continue
            if basis!="mapped service":
                q=yard.representative_point()
                angle=(q.x-at[0],q.y-at[1])
                length=math.hypot(*angle)
                if length<1:
                    continue
                at=move(at,(angle[0]/length,angle[1]/length),.66)
            body=pad(at,pumpdir,.73,.72)
            if (yard.covers(body.buffer(.2)) and not service_blocked.intersects(body.buffer(.7))
                    and not any(body.distance(q)<1.4 for q in occupied)):
                art.emit("fuel "+kind,art.service_post,at,pumpdir,ground.height(*at)+.15,
                         group,face,kind,collision=True)
                rows.append(dict(kind=kind,point=at,basis=basis))
                occupied.append(body)
                if nav is not None:
                    nav.append(body)
                break
    return rows


def parking_details(poly, clean, region, aisles, entry, stalls, marked, grass, directed, tags,
                    nodes, node_tags, obstacles, ground, group, face, surface, nav, *,
                    marked_area, island_blocked, lights, emergency=None):
    rows=[]
    laid=[]
    paint=(215,210,182)
    aisle_mask=union_all([line.buffer(2.65,cap_style="flat") for line in aisles])
    island_masks=island_blocked if isinstance(island_blocked,tuple) else (island_blocked,)
    island_masks=tuple(mask for mask in island_masks if not mask.is_empty)

    # These consumers only test contact with the masks. Building a district-wide
    # polygon union for each lot would repeat work without emitting any geometry.
    def obstructed(shape):
        return obstacles.intersects(shape) or (emergency is not None and emergency.intersects(shape))

    def blocked(shape):
        return obstructed(shape) or aisle_mask.intersects(shape)

    def island_excluded(shape):
        return aisle_mask.intersects(shape) or any(mask.intersects(shape) for mask in island_masks)

    def model(name,render,location,axis,width,depth,available,*,exclude=None,floor_offset=.154,collision=True):
        footprint=pad(location,axis,width,depth)
        envelope=footprint.buffer(.10)
        if (not available.covers(envelope) or (blocked if exclude is None else exclude)(envelope)
                or any(p.intersects(envelope) for p in laid)):
            return False
        y=ground.height(*location)+floor_offset
        if max(abs(ground.height(*p)+floor_offset-y) for p in footprint.exterior.coords)>.09:
            return False
        art.emit(name,render,location,axis,y,group,face,collision=collision)
        laid.append(envelope)
        if collision and nav is not None:
            nav.append(footprint)
        rows.append(dict(kind=name,point=location))
        return True

    if aisles:
        n=0
        for stall in stalls:
            c=(stall["x"],stall["z"])
            f=yaw(stall["yaw"])
            depth=stall["length"]/2
            front=move(c,f,depth-.22)
            back=move(c,f,-depth+.22)
            if aisle_mask.distance(Point(front))<aisle_mask.distance(Point(back)):
                f=(-f[0],-f[1])
                front=back
            if aisle_mask.distance(Point(front))<2.8:
                continue
            # On the stall's closed end, outside the steerable approach and below the bumper.
            if model("wheel stop",art.wheel_stop,front,f,1.56,.19,region):
                n+=1
            if n>=5:
                break

    accessible=union_all([p for _,t,p in marked if t.get("parking_space") in ("disabled","access_aisle")
                          and p.intersects(marked_area)])
    for key,t,shape in marked:
        if t.get("parking_space") not in ("disabled","access_aisle") or not marked_area.covers(shape):
            continue
        local=shape.buffer(-.08)
        if local.is_empty or aisle_mask.intersection(local).area>.20*local.area:
            continue
        edge=max(zip(shape.minimum_rotated_rectangle.exterior.coords,
                     list(shape.minimum_rotated_rectangle.exterior.coords)[1:]),key=lambda e:math.dist(*e))
        length=math.dist(*edge)
        axis=((edge[1][0]-edge[0][0])/length,(edge[1][1]-edge[0][1])/length)
        x,z=shape.centroid.coords[0]
        if t["parking_space"]=="access_aisle":
            for offset in (-1.5,-.9,-.3,.3,.9,1.5):
                a=move(move((x,z),axis,offset),(axis[1],-axis[0]),-3)
                b=move(move((x,z),axis,offset+.85),(axis[1],-axis[0]),3)
                stripe=LineString([a,b]).buffer(.043,cap_style="flat").intersection(local)
                surface("Parking stall paint",stripe,.173,paint)
            rows.append(dict(kind="accessible hatch aisle",point=(x,z),source=str(key)))
            continue
        surface("Parking stall paint",local.difference(local.buffer(-.08)),.173,(71,109,165))
        candidates=[move((x,z),axis,sign*(length*.5+.39)) for sign in (-1,1)]
        for pos in sorted(candidates,key=lambda p:-aisle_mask.distance(Point(p)) if not aisle_mask.is_empty else 0):
            delta=x-pos[0],z-pos[1]
            run=math.hypot(*delta)
            if model("accessible parking sign",art.access_sign,pos,(delta[0]/run,delta[1]/run),.34,.30,
                     marked_area,exclude=lambda envelope:aisle_mask.intersects(envelope) or accessible.intersects(envelope)):
                rows[-1]["source"]=str(key)
                break

    for line,oneway in directed:
        if line.length<14 or not clean.buffer(.12).covers(line.interpolate(.50,normalized=True)):
            continue
        middle=line.interpolate(.50,normalized=True)
        if entry is not None and Point(entry["inside"]).distance(middle)<5.:
            continue
        a,b=line.interpolate(line.length/2-.75),line.interpolate(line.length/2+.75)
        dx,dz=(b.x-a.x)*oneway,(b.y-a.y)*oneway
        length=math.hypot(dx,dz)
        if length<.7:
            continue
        forward=dx/length,dz/length
        right=forward[1],-forward[0]
        at=middle.x,middle.y
        verts=[move(move(at,forward,p),right,u) for u,p in ((-.12,-1.15),(.12,-1.15),(.12,.29),
               (.47,.29),(0,1.1),(-.47,.29),(-.12,.29))]
        arrow=Polygon(verts)
        if clean.covers(arrow) and not obstructed(arrow):
            surface("Parking stall paint",arrow,.175,paint)
            rows.append(dict(kind="one-way aisle arrow",point=at))

    lot_access=Point(entry["inside"]) if entry is not None else None
    islands=grass.intersection(poly)
    for island in sorted(surfaces(islands),key=lambda p:-p.area)[:3]:
        if not 3<island.area<95 or not poly.buffer(-.75).covers(island):
            continue
        inset=island.buffer(-.32)
        if inset.is_empty:
            continue
        center=inset.representative_point()
        at=center.x,center.y
        if lot_access is not None and center.distance(lot_access)<5:
            continue
        model("parking island shrubs",art.island_shrubs,at,(0,1),1.25,.92,inset,
              exclude=island_excluded,floor_offset=.12)
        if len(lights)<8 and tags.get("lit")=="yes" and not any(
                t.get("highway")=="street_lamp" and key in nodes and
                Point(nodes[key]).distance(center)<17 for key,t in node_tags.items()):
            for offset in (1.17,-1.17,1.60,-1.60):
                axis=art.PARKING_LAMP_FORWARD
                pos=move(at,axis,offset)
                lens=move(pos,axis,art.PARKING_LAMP_REACH)
                if (any(math.dist(pos,light["base"])<12 for light in lights)
                        or not island.covers(pad(move(pos,axis,.44),axis,.42,1.50))):
                    continue
                if model("parking lot pole light",art.pole_light,pos,axis,.40,.40,inset,
                         exclude=island_excluded,floor_offset=.12,collision=False):
                    light=dict(base=pos,lens=lens)
                    lights.append(light)
                    rows[-1]["lamp"]=light
                    if nav is not None:
                        nav.append(Point(pos).buffer(.115,quad_segs=2))
                    break

    for key,t in node_tags.items():
        if key not in nodes or t.get("amenity") not in ("parking_meter","payment_terminal"):
            continue
        at=nodes[key]
        if not poly.covers(Point(at)):
            continue
        parked=union_all([pad((s["x"],s["z"]),yaw(s["yaw"]),s["width"],s["length"]) for s in stalls])
        if model("parking pay station",art.pay_station,at,(0,1),.55,.49,clean,
                 exclude=lambda envelope:blocked(envelope) or parked.intersects(envelope)):
            rows[-1]["source"]=str(key)
            break

    if tags.get("surface") in ("asphalt","paved") and clean.area>=80 and aisles:
        center=clean.representative_point()
        at=center.x,center.y
        seam=LineString([move(at,(1,0),-.76),move(at,(1,0),-.26),move(at,(.84,.47),.37),
                         move(at,(.92,.18),.79)]).buffer(.022,cap_style="flat")
        if clean.covers(seam) and not obstructed(seam):
            surface("Parking stall paint",seam,.168,(70,72,69))
            rows.append(dict(kind="asphalt repair seam",point=at))
    return rows
