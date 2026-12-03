"""Road, trail, rail and stream edge details derived from mapped evidence."""
import math

from shapely import union_all
from shapely.geometry import LineString, Point, Polygon
from shapely.strtree import STRtree

from carriageways import measured_width
from east_coast_park_assets import (DARK, IRON, IVORY, STEEL, STONE, WOOD, Fixture,
                                   heading, local, rectangle)
from hydrography import open_waterway

RAIL = {"rail","light_rail","tram","narrow_gauge"}
WATERWAYS = {"river","stream","canal","drain","ditch"}
RED = (None,(169,53,42))
SEDGE = (None,(110,122,67))


def tangent(line,d):
    a=line.interpolate(max(0,d-.5));b=line.interpolate(min(line.length,d+.5))
    length=a.distance(b)
    return ((b.x-a.x)/length,(b.y-a.y)/length) if length>.001 else None


def polygons(geom):
    if geom.geom_type=="Polygon":
        if not geom.is_empty:
            yield geom
    else:
        for child in getattr(geom,"geoms",()):
            yield from polygons(child)


def add_row(rows,key,kind,point,axis,source):
    rows.append(dict(osm=key,kind=kind,x=round(point[0],2),z=round(point[1],2),
                     heading=heading(axis),source=source))


def rail_signal(kit,light,gate):
    kit.post(0,0,.18,.07,.31,STONE)
    kit.post(0,0,.061,.26,3.28,STEEL)
    for sign in (-1,1):
        kit.bar((-.42,3.15-sign*.25,.068),(.42,3.15+sign*.25,.068),.059,IVORY)
    if light:
        kit.bar((-.41,2.34,.04),(.41,2.34,.04),.045,IRON)
        for u in (-.25,.25):
            kit.block(u,.12,.27,.18,2.20,2.47,IRON,False)
            kit.block(u,.228,.14,.042,2.27,2.41,RED,False)
            kit.block(u,.273,.24,.15,2.43,2.47,DARK,False)
    if gate:
        kit.block(0,.04,.34,.28,.52,1.01,STEEL)
        # Resting pose is raised and cantilevered behind the protected road edge.
        kit.bar((0,.99,0),(.12,4.26,0),.044,IVORY)
        for y in (1.24,1.92,2.60,3.28,3.96):
            kit.bar((.12*(y-.99)/3.27,y,0),(.12*(y+.25-.99)/3.27,y+.25,0),.047,RED)


def crossing_details(tags,nodes,ways,road_query,play,prevent,solid,group,face,nav,rows,left_hand,barriers=None):
    targets={key for key,t in tags.items() if key in nodes and
             t.get("railway")=="level_crossing" and play.covers(Point(nodes[key]))}
    if not targets:
        return
    route_by_key={key:(line,width) for key,_,line,width,_ in road_query}
    railways={};roads={}
    for key,(t,refs) in ways.items():
        if t.get("bridge","no")!="no" or t.get("tunnel","no")!="no":
            continue
        common=targets.intersection(refs)
        if not common:
            continue
        if t.get("railway") in RAIL and all(r in nodes for r in refs) and len(refs)>1:
            line=LineString([nodes[r] for r in refs])
            for ref in common:railways.setdefault(ref,[]).append((key,line))
        elif key in route_by_key:
            line,width=route_by_key[key]
            for ref in common:
                if line.distance(Point(nodes[ref]))<.2:
                    roads.setdefault(ref,[]).append((width,key,line,t))
    placed=[]
    for ref in sorted(targets & railways.keys() & roads.keys()):
        width,_,line,_=max(roads[ref],key=lambda row:(row[0],row[1]))
        point=Point(nodes[ref]);axis=tangent(line,line.project(point))
        rail=min(railways[ref],key=lambda pair:pair[0])[1]
        rail_axis=tangent(rail,rail.project(point))
        if not axis or not rail_axis or abs(axis[0]*rail_axis[1]-axis[1]*rail_axis[0])<.30:
            continue
        at=tags[ref]
        light=at.get("crossing:light") in ("yes","signals") or at.get("crossing:signals")=="yes"
        gate=at.get("crossing:barrier") in ("full","half","double_half","yes")
        for sign in (-1,1):
            side=sign if left_hand else -sign
            for u,v in ((5.5,.7),(7.0,.7),(5.5,1.65),(7.0,1.65),(5.5,2.75)):
                center=local(nodes[ref],axis,sign*u,side*(width/2+v))
                pad=Point(center).buffer(.39)
                if (not play.covers(pad) or prevent.intersects(pad) or rail.distance(Point(center))<2.25
                        or any(pad.distance(other)<2. for other in placed)
                        or barriers is not None and len(barriers.query(pad,predicate="dwithin",distance=.22))):
                    continue
                facing=(sign*axis[1],-sign*axis[0])
                rail_signal(Fixture(center,facing,"Rail crossing hardware",solid,group,face),light,gate)
                nav.append(pad);placed.append(pad)
                add_row(rows,"node/"+ref,"rail crossing signal" if light else "rail crossbuck",
                        center,facing,"mapped at-grade road and railway node; safe approach-side hardware location inferred")
                rows[-1]["raisedGate"]=gate
                break


def culvert_details(ways,nodes,play,water,water_height,prevent,ground,solid,group,face,rows,barriers=None):
    if water.is_empty:
        return
    wet=water.buffer(.08)
    opens={}
    culverts=[]
    for key,(t,refs) in ways.items():
        if t.get("waterway") not in WATERWAYS or len(refs)<2 or any(ref not in nodes for ref in refs):
            continue
        if t.get("tunnel")=="culvert" or t.get("covered")=="culvert":
            culverts.append((key,t,refs))
        elif open_waterway(t):
            opens.setdefault(refs[0],[]).append(nodes[refs[1]])
            opens.setdefault(refs[-1],[]).append(nodes[refs[-2]])
    for key,t,refs in culverts:
        width=measured_width(t.get("width")) or (2.10 if t.get("waterway")=="river" else 1.34)
        if not .65<=width<=5.:
            continue
        for edge,ref in enumerate((refs[0],refs[-1])):
            if ref not in opens:
                continue
            origin=Point(nodes[ref])
            if not play.covers(origin):
                continue
            into=Point(nodes[refs[1] if edge==0 else refs[-2]])
            best=None
            for other in opens[ref]:
                dx,dz=other[0]-origin.x,other[1]-origin.y
                length=math.hypot(dx,dz)
                if length<=.3:
                    continue
                dx,dz=dx/length,dz/length
                facing=into.x*dx+into.y*dz-origin.x*dx-origin.y*dz
                if best is None or facing<best[0]:
                    best=(facing,dx,dz)
            if best is None or best[0]>=-.12:
                continue
            _,dx,dz=best
            for setback in (0.,.6,1.20,1.80,2.40):
                center=(origin.x+dx*setback,origin.y+dz*setback)
                axis=(dz,-dx)
                wet_probe=Point(center[0]+dx*.75,center[1]+dz*.75)
                pad=rectangle(center,axis,width+1.62,1.35)
                if (not play.covers(pad) or prevent.intersects(pad)
                        or not wet.covers(wet_probe)
                        or barriers is not None and len(barriers.query(pad,predicate="dwithin",distance=.15))):
                    continue
                h=water_height(wet_probe.x,wet_probe.y)
                half=width/2
                shoulder=min(ground.height(*local(center,axis,u,0)) for u in (-half-.3,half+.3))
                if not math.isfinite(h) or h+.45>shoulder+.35:
                    continue
                crown=min(h+1.28,max(h+.57,shoulder+.04))
                kit=Fixture(center,axis,"Culvert headwall",solid,group,face)
                # The gap between the two piers is left clear through full depth.
                for sign in (-1,1):
                    u=sign*half
                    kit.panel(((u,h-.24,0),(u+sign*.38,h-.24,0),(u+sign*.38,crown,0),(u,crown,0)),
                              STONE,world_space=True,two_sided=True)
                    kit.panel(((u,h-.24,0),(u+sign*.56,h-.19,1.03),(u+sign*.56,h+.17,1.03),(u,crown,0)),
                              STONE,world_space=True,two_sided=True)
                    # The riprap shoulders flank the aperture, leaving its invert clear.
                    for k in range(4):
                        x=u+sign*(.44+(k%2)*.16);v=.24+.20*k
                        radius=.16+(k%3)*.035
                        rock=Point(local(center,axis,x,v)).buffer(radius,quad_segs=2)
                        if play.covers(rock) and not prevent.intersects(rock):
                            solid("District finish stone",rock,.09,.18+(k%2)*.07,STONE[1],collision=False)
                kit.panel(((-half-.39,crown-.19,0),(half+.39,crown-.19,0),(half+.39,crown,0),(-half-.39,crown,0)),
                          STONE,world_space=True,two_sided=True)
                add_row(rows,"way/"+key,"culvert headwall and riprap",center,axis,
                        "connected mapped culvert and open-water endpoint; headwall and riprap inferred")
                rows[-1].update(apertureM=round(width,2),mouth=edge)
                break


def raised_rail(a,b,group,face,wood=False):
    length=math.hypot(b[0]-a[0],b[2]-a[2])
    if length<.12:
        return
    axis=((b[0]-a[0])/length,(b[2]-a[2])/length)
    kit=Fixture((a[0],a[2]),axis,"Trail bridge rails",None,group,face)
    finish=WOOD if wood else IRON
    for rise in (.54,.99):
        kit.bar((0,a[1]+rise,0),(length,b[1]+rise,0),.04,finish,collision=True,world_space=True)


def rail_post(p,axis,group,face,wood=False):
    kit=Fixture((p[0],p[2]),axis,"Trail bridge rails",None,group,face)
    kit.bar((0,p[1]-.045,0),(0,p[1]+1.06,0),.051,WOOD if wood else IRON,
            collision=True,world_space=True)


def bridge_joints(decks,play,flat,rows):
    for key,deck in decks.items():
        if deck.kind!="bridge" or deck.length<5:
            continue
        for d in (.24,deck.length-.24):
            center=deck.line.interpolate(d)
            axis=tangent(deck.line,d)
            if not axis or not play.covers(center):
                continue
            at=(center.x,center.y)
            gap=rectangle(at,axis,.076,deck.width+8).intersection(deck.footprint).intersection(play)
            if gap.area<.11:
                continue
            for part in polygons(gap):
                flat("Bridge expansion joints",part,lambda x,z:deck.height(x,z)-.018,
                     (66,72,70),0,False,False)
            add_row(rows,"way/"+key,"bridge expansion joint",at,axis,
                    "mapped bridge end and solved driving deck; flush joint inferred")


def shore_details(ways,nodes,polys,play,water,protected,flat,solid,group,face,rows):
    wet=water.boundary.buffer(1.30) if not water.is_empty else Polygon()
    dry=play.difference(water).difference(protected)
    reed_banks=None
    paints={"gravel":("District finish gravel",(161,150,131)),
            "woodland":("District finish mulch",(113,96,66))}
    for key,(t,refs) in ways.items():
        ditch=t.get("waterway") in ("ditch","drain") and open_waterway(t)
        retaining=(t.get("man_made") in ("embankment","seawall")
                   and t.get("surface",t.get("material")) in ("stone","concrete","brick") and not t.get("barrier"))
        if not (ditch or retaining) or len(refs)<2 or any(ref not in nodes for ref in refs):
            continue
        line=LineString([nodes[ref] for ref in refs])
        if not line.intersects(play):
            continue
        if ditch:
            width=min(2.4,measured_width(t.get("width")) or .85)
            strips=line.buffer(width*.5,cap_style="flat").intersection(dry)
            for part in polygons(strips):
                if part.area<1.6:
                    continue
                flat("District finish earth",part,.123,(114,102,80),0,False)
                center=part.representative_point()
                add_row(rows,"way/"+key,"drainage ditch",(center.x,center.y),(1.,0.),
                        "mapped ditch alignment; bed finish inferred")
        else:
            bank=line.buffer(.24,cap_style="flat",join_style="mitre").intersection(dry).intersection(wet)
            for part in polygons(bank):
                if part.area<1.0:
                    continue
                style={"brick":"commonbrick","concrete":"castconcrete"}.get(t.get("material"),"stone")
                solid("District finish "+style,part,.09,.69,STONE[1])
                center=part.representative_point()
                add_row(rows,"way/"+key,"stream wall",(center.x,center.y),(1.,0.),
                        "mapped bank and material; parapet height inferred")
    if wet.is_empty:
        return
    for key,t,shape in polys:
        gravel=t.get("natural")=="shingle" or t.get("surface") in ("gravel","fine_gravel")
        woodland=t.get("natural")=="wood" or t.get("landuse")=="forest"
        reed=t.get("wetland")=="reedbed" or t.get("natural")=="reedbed"
        if not (gravel or woodland or reed) or not wet.intersects(shape):
            continue
        strip=shape.intersection(wet).intersection(dry)
        if strip.area<1.5:
            continue
        if reed:
            if reed_banks is None:
                reed_banks=dry.buffer(-.20)
            for part in polygons(strip):
                path=part.exterior
                for at in stations(.21,path.length,1.65,cap=32):
                    point=path.interpolate(at)
                    anchor=(point.x,point.y)
                    if not reed_banks.covers(point):
                        continue
                    kit=Fixture(anchor,(1.,0.),"Mapped reed edge",solid,group,face)
                    for u,v,h in ((-.08,0,.63),(.08,.05,.83),(0,-.10,.70)):
                        kit.bar((u,.12,v),(u+.09,h,v),.012,SEDGE)
        else:
            name,tint=paints["gravel" if gravel else "woodland"]
            for part in polygons(strip):
                flat(name,part,.151,tint,0,False)
        p=strip.representative_point()
        add_row(rows,"way/"+key,"reed bed" if reed else "shore gravel" if gravel else "woodland edge",
                (p.x,p.y),(1.,0.),"mapped cover meets mapped shore; edge detailing inferred")


def numeral(kit,ref):
    # Small painted segments keep the recorded milepost legible at walking range.
    digits=("abcdef","bc","abdeg","abcdg","bcfg","acdfg","acdefg","abc","abcdefg","abcdfg")
    segments={"a":(-.23,.72,.23,.72),"b":(.24,.73,.24,.37),"c":(.24,.36,.24,0),
              "d":(-.23,0,.23,0),"e":(-.24,.36,-.24,0),"f":(-.24,.73,-.24,.37),
              "g":(-.22,.36,.22,.36)}
    scale=min(.10,.27/(.66*len(ref)))
    for i,char in enumerate(ref):
        offset=(i-(len(ref)-1)/2)*.66*scale
        if char==".":
            kit.block(offset,.047,.11*scale,.012,1.052,1.061,DARK,False)
            continue
        for id in digits[int(char)]:
            u,v,x,y=segments[id]
            kit.bar((offset+u*scale,1.054+v*scale,.049),(offset+x*scale,1.054+y*scale,.049),
                    .066*scale,DARK)


def stations(start,end,step,cap):
    return (start+i*step for i in range(min(cap,max(0,math.ceil((end-start)/step)))))


def bake(ways,nodes,tags,land,play,paths,roads,buildings,water,water_height,ground,road_query,decks,
         flat,solid,group,face,nav,*,hard=None,left_hand=False,barriers=None):
    rows=[]
    protected=union_all([roads,paths,buildings])
    crossing_details(tags,nodes,ways,road_query,play,protected.union(water),solid,group,face,nav,rows,left_hand,barriers)
    culvert_details(ways,nodes,play,water,water_height,protected,ground,solid,group,face,rows,barriers)
    bridge_joints(decks,play,flat,rows)
    shore_details(ways,nodes,land,play,water,protected if hard is None else protected.union(hard),
                  flat,solid,group,face,rows)
    # A kilometer or milepost must have a mapped railway and a recorded position.
    rail=STRtree([LineString([nodes[ref] for ref in refs]) for t,refs in ways.values()
                 if t.get("railway") in RAIL and len(refs)>1 and all(ref in nodes for ref in refs)])
    for key,t in tags.items():
        ref=t.get("railway:position") or t.get("railway:position:exact") or t.get("ref")
        if key not in nodes or t.get("railway") not in ("milestone","milepost") or not ref:
            continue
        center=nodes[key]
        p=Point(center)
        if not play.covers(p) or protected.intersects(p.buffer(.28)) or water.intersects(p.buffer(.28)):
            continue
        d=rail.query(p,predicate="dwithin",distance=7)
        if not len(d) or min(rail.geometries[i].distance(p) for i in d)<2.15:
            continue
        rail_line=rail.geometries[d[0]]
        axis=tangent(rail_line,rail_line.project(p))
        if axis is None:
            continue
        kit=Fixture(center,axis,"Rail mileposts",solid,group,face)
        kit.post(0,0,.07,.095,1.04,IRON)
        kit.block(0,0,.33,.083,.91,1.23,IVORY)
        if len(ref)<=6 and all(c in "0123456789." for c in ref):
            numeral(kit,ref)
        add_row(rows,"node/"+key,"rail milepost",center,axis,"mapped marker and track position")
        rows[-1]["ref"]=ref
    return rows
