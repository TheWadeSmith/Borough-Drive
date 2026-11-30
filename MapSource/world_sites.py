"""Plan entrances from individual access points and connected pedestrian ways in local metres."""
import json
import math
import re
import unicodedata
from collections import defaultdict
from functools import lru_cache
from pathlib import Path
from shapely.geometry import Point, LineString, Polygon
from shapely.ops import unary_union,nearest_points

def axis(a,b):
    d=math.dist(a,b)
    return ((b[0]-a[0])/d,(b[1]-a[1])/d) if d>.05 else None

def position(c,v,d,s=0):
    return (c[0]+v[0]*d+v[1]*s,c[1]+v[1]*d-v[0]*s)

def strip(c,v,start,end,width):
    return Polygon([position(c,v,d,s) for d,s in ((start,-width/2),(end,-width/2),(end,width/2),(start,width/2))])

def positive(value,default):
    try:
        number=float(value)
        return number if math.isfinite(number) and number>0 else default
    except (ValueError,TypeError):return default

def entrances(nodes,tags,ways,polys,roads,water,view,official):
    candidates={i:dict(point=nodes[i],name=t.get("name:ja") or t.get("name",""),ref=t.get("ref",""),wheelchair=t.get("wheelchair","unknown"),source="OpenStreetMap node/"+i,date=t.get("survey:date") or t.get("check_date"),id=i) for i,t in tags.items() if t.get("railway")=="subway_entrance" and view.covers(Point(nodes[i]))}
    def normalized(text):
        return unicodedata.normalize("NFKC",text).casefold().strip()
    def exit_code(text):
        return re.sub(r"^(?:exit|出口)\s*","",normalized(text))
    matched=set()
    for record in official:
        p=Point(record["point"])
        if not view.covers(p):continue
        ref=exit_code(record["ref"])
        station=re.sub(r"\s+(mrt )?station$","",normalized(record["name"]))
        options=[]
        for i,r in candidates.items():
            if i in matched or i.startswith("lta/"):continue
            distance=p.distance(Point(r["point"]))
            if distance>52 or (r["ref"] and exit_code(r["ref"])!=ref):continue
            same=station and station in normalized(r["name"])
            if distance>8 and not same:continue
            options.append((distance,i))
        options.sort()
        if options and (len(options)==1 or options[0][0]+5<options[1][0]):
            distance,i=options[0];matched.add(i);r=candidates[i]
            r["operatorOffsetM"]=round(distance,2)
        else:
            i="lta/"+record["id"];r=candidates[i]=dict(id=i,point=record["point"],name="",wheelchair="unknown",source="Singapore LTA")
        r.update(ref=record["ref"],operatorPoint=record["point"],operatorRecord=record["id"],operatorName=record["name"],operatorDate=record["date"])
        if not r["name"]:r["name"]=record["name"]
    linked=defaultdict(list)
    for key,(t,refs) in ways.items():
        if len(refs)<2 or t.get("highway") not in ("footway","steps","path","pedestrian") or t.get("access") in ("no","private") or t.get("foot") in ("no","private"):continue
        for end,seq in ((refs[0],refs),(refs[-1],refs[::-1])):
            if end in candidates and all(i in nodes for i in seq):
                lower=t.get("layer","").startswith("-") or t.get("level","").startswith("-") or t.get("tunnel")=="yes"
                if lower or t.get("highway")=="steps" and t.get("incline") in ("down" if end==refs[0] else "up",):
                    linked[end].append((t.get("highway")!="steps",key,t,LineString([nodes[k] for k in seq])))
    footprints=[p for _,t,p in polys if t.get("building") not in (None,"no","roof","canopy") and not t.get("min_height")]
    shells=unary_union(footprints)
    headhouses=[(k,p) for k,t,p in polys if t.get("building") in ("train_station","transportation") and 20<p.area<360 and positive(t.get("building:levels"),1)<=1]
    approaches=[]
    for k,(t,refs) in ways.items():
        if t.get("highway") not in ("footway","pedestrian","path") or t.get("area")=="yes" or t.get("tunnel")=="yes" or t.get("layer","0")!="0" or t.get("level","0")!="0" or t.get("access") in ("no","private"):continue
        pts=[nodes[j] for j in refs if j in nodes]
        if len(pts)>1:approaches.append((k,LineString(pts)))
    cuts=[];plans=[]
    for i,r in sorted(candidates.items()):
        r["construction"]="wayfinding";r["reason"]="no linked flight or below-ground approach"
        for _,key,t,line in sorted(linked[i],key=lambda x:x[:2]):
            ramp=t.get("ramp")=="yes" or t.get("ramp:wheelchair")=="yes" and t.get("highway")!="steps"
            if ramp and t.get("highway")!="steps":
                start=r["point"];v=axis(start,line.interpolate(min(2,line.length)).coords[0])
                run=min(24,line.length-1.1);width=min(3.8,max(1.5,positive(t.get("width"),1.8)))
                gradient=positive(str(t.get("incline","")).strip("%+-"),0)/100
                if gradient<=0:gradient=1/15
                if v and 5<=run and gradient<=1/12+.002:
                    length=run+1.05;opening=strip(start,v,0,length,width)
                    if line.buffer(.6).covers(LineString([start,position(start,v,length)])) and view.covers(opening) and not opening.intersects(roads.union(water).union(shells)) and not any(opening.intersects(q) for q in cuts):
                        r.update(construction="pedestrian ramp",axis=v,width=width,steps=0,run=run,rise=run*gradient,totalRun=length,linkedWay=key,geometryBasis="mapped ramp and direction; bounded extent",gradeSource=t.get("incline") or "inferred 1:15",reason="bounded landing")
                        cuts.append(opening);break
            if r["wheelchair"]=="yes" and t.get("highway")!="steps":
                r["reason"]="step-free access reported; lift or ramp geometry unknown";continue
            start=r["point"];v=axis(start,line.interpolate(min(2,line.length)).coords[0])
            if not v or line.length<4.7:continue
            width=min(3.8,max(1.5,positive(t.get("width"),2.0)))
            count=min(15,int((line.length-1.2)/.33),int(positive(t.get("step_count"),14)))
            if count<9:continue
            run=count*.33;length=run+1.18
            opening=strip(start,v,0,length,width)
            if not line.buffer(.8).covers(LineString([start,position(start,v,length)])):continue
            if not view.covers(opening) or opening.intersection(roads).area>.08 or opening.intersects(water) or any(opening.intersects(q) for q in cuts):
                r["reason"]="opening conflicts with surface or boundary";continue
            mouth=strip(start,v,-.8,0,width*.72)
            if mouth.intersection(shells).area>.27:continue
            shells_here=[p for p in footprints if opening.intersection(p).area>.15]
            if len(shells_here)>1:continue
            if shells_here and (opening.intersection(shells_here[0]).area>shells_here[0].area*.65 or shells_here[0].area<20):continue
            r.update(construction="building stairwell" if shells_here else "open stairwell",axis=v,width=width,steps=count,run=run,rise=count*.16,totalRun=length,linkedWay=key,geometryBasis="linked "+t["highway"]+" direction; bounded flight, landing and dimensions inferred",reason="bounded landing")
            cuts.append(opening);break
        if "axis" not in r and r["wheelchair"]!="yes":
            pin=Point(r["point"])
            for building,p in headhouses:
                if not p.buffer(.3).covers(pin):continue
                # The entrance point can be inside the roof. Start at the wall that
                # a mapped surface path reaches, then descend inside its footprint.
                choices=[]
                for path_id,path in approaches:
                    if path.distance(p)>2.2:continue
                    for end in (Point(path.coords[0]),Point(path.coords[-1])):
                        lip=nearest_points(p.boundary,end)[0]
                        if lip.distance(end)>2.2 or p.contains(path.interpolate(path.length*.5)):continue
                        # A survey point at a pavilion corner does not leave room
                        # for both jambs. Slide along the observed entry wall.
                        ring=list(p.exterior.coords)
                        for a,b in zip(ring,ring[1:]):
                            edge=LineString([a,b])
                            if edge.length<2.4 or edge.distance(lip)>1.4:continue
                            at=min(max(edge.project(lip),1.15),edge.length-1.15)
                            anchor=edge.interpolate(at);along=axis(a,b)
                            direction=(along[1],-along[0])
                            if not p.covers(Point(position(anchor.coords[0],direction,.35))):direction=(-direction[0],-direction[1])
                            start=position(anchor.coords[0],direction,-.2)
                            hole=strip(start,direction,0,5.80,1.95)
                            mouth=strip(start,direction,-1.3,0,1.6)
                            if hole.intersection(p).area<hole.area*.86 or hole.intersects(roads) or hole.intersects(water) or mouth.intersection(shells).area>.24 or not view.covers(hole) or any(hole.intersects(q) for q in cuts):continue
                            choices.append((anchor.distance(pin)+anchor.distance(end),path_id,start,direction,hole))
                if choices:
                    _,key,start,v,hole=min(choices,key=lambda row:row[:2])
                    r.update(mappedPoint=r["point"],point=start,axis=v,width=1.95,steps=14,run=4.62,rise=2.24,totalRun=5.80,construction="station pavilion",linkedWay=key,pavilion=building,geometryBasis="mapped station shell and surface approach; first flight and landing inferred",reason="bounded landing")
                    cuts.append(hole);break
        if "axis" in r and tags.get(i,{}).get("covered")=="yes":r["canopyTag"]=True
        plans.append(r)
    return plans,unary_union(cuts)

def recesses(buildings,plans,ways,nodes):
    """Reserve open ground-floor passages and leave unaffected properties intact."""
    corridors=[]
    for t,refs in ways.values():
        if t.get("highway") not in ("footway","pedestrian","path") or t.get("access") in ("private","no") or t.get("level","0")!="0" or t.get("layer","0")!="0":continue
        if t.get("covered")!="yes" and t.get("tunnel")!="building_passage" and t.get("arcade")!="yes":continue
        pts=[nodes[i] for i in refs if i in nodes]
        if len(pts)>1:corridors.append(LineString(pts).buffer(min(2.4,max(.85,positive(t.get("width"),2.25)*.5)),cap_style=2))
    walks=unary_union(corridors)
    stairs=unary_union([strip(r["point"],r["axis"],-.15,r["totalRun"]+.25,r["width"]+.4) for r in plans if "axis" in r])
    mask=walks.union(stairs);out={}
    for key,t,p in buildings:
        if not mask.intersects(p) or p.boundary.intersection(mask).length<1.1:continue
        inner=p.difference(mask)
        if inner.geom_type=="Polygon" and .25*p.area<inner.area<p.area-.65:
            out[key]=inner
    return out,walks

@lru_cache(maxsize=1)
def hardware():
    return json.loads(Path(__file__).with_name("world-hardware.json").read_text())["parts"]

COLORS=dict(metal=(136,146,147),dark=(53,61,62),stone=(161,158,147),tile=(203,204,193),rubber=(42,43,42),body=(132,78,59))
def mesh_part(name,c,v,height,group,face,collision=True,scale_z=1):
    g=group("World hardware "+name,c,collision)
    for mat,tri in hardware()[name]["faces"]:
        vertices=[]
        for s,d,h in tri:
            x,z=position(c,v,d,s);vertices.append((x,height+h*scale_z,z))
        face(g,vertices,[(x,y+z) for x,y,z in vertices],COLORS[mat],0,[0,2,1],world_space=True)

def emit(plans,ground,group,face,cover=None,imagery=None):
    nav=[];labels=[]
    for rec in plans:
        c=rec["point"];v=rec.get("axis")
        if not v:continue
        w=rec["width"]/2;run=rec["run"];length=rec["totalRun"];steps=rec["steps"]
        datum=ground.height(*c)+.12
        def vertex(d,s,h):
            x,z=position(c,v,d,s);return (x,datum+h,z)
        def quad(points,colour,layer="Transit stairwell",both=False):
            verts=[vertex(*p) for p in points]
            indices=[0,1,2,0,2,3]
            # Give the back face its own vertices so its normals do not cancel the front.
            if all(p[1]==points[0][1] for p in points):uv=[(d,h) for d,s,h in points]
            elif all(p[0]==points[0][0] for p in points):uv=[(s,h) for d,s,h in points]
            else:uv=[(s,d) for d,s,h in points]
            face(group(layer,c),verts,uv,colour,0,indices,world_space=True)
            if both:
                face(group(layer,c),verts,uv,colour,0,[2,1,0,3,2,0],world_space=True)
            return verts
        def floor(a,b,ha,hb,colour):
            return quad([(a,-w,ha),(b,-w,hb),(b,w,hb),(a,w,ha)],colour,"District finish stairaggregate")
        for i in range(steps):
            a=i*run/steps;b=(i+1)*run/steps;h=-.16*i
            floor(a,b,h,h,(171,169,159))
            quad([(b,-w,h),(b,w,h),(b,w,h-.16),(b,-w,h-.16)],(118,122,120),both=True)
        if not steps:floor(0,run,0,-rec["rise"],(169,168,159))
        depth=rec["rise"];landing=floor(run,length,-depth,-depth,(154,151,142))
        nav.append(([vertex(d,s,h) for d,s,h in [(0,-w,0),(run,-w,-depth),(run,w,-depth),(0,w,0)]],[0,1,2,0,2,3]));nav.append((landing,[0,1,2,0,2,3]))
        for s in (-w,w):
            # Solid retaining face follows the flight below every tread.
            quad([(0,s,.13),(0,s,-depth-.12),(length,s,-depth-.12),(length,s,.13)],(155,153,144),"District finish stationtile",both=True)
            for i in range(math.ceil(length/1.5)+1):
                d=length*i/math.ceil(length/1.5);mesh_part("guard_post",position(c,v,d,s),v,datum+.12,group,face)
            quad([(0,s,1.10),(length,s,1.10),(length,s,1.17),(0,s,1.17)],(105,117,119),both=True)
        if rec.get("passage"):
            from station_passages import build
            nav.extend(build(rec,datum-depth,group,face))
            quad([(length,-w,-depth+rec["passage"]["headroomM"]),(length,w,-depth+rec["passage"]["headroomM"]),(length,w,1.12),(length,-w,1.12)],(161,158,148),"District finish stationtile",both=True)
        else:
            quad([(length,-w,-depth),(length,w,-depth),(length,w,1.12),(length,-w,1.12)],(161,158,148),"District finish stationtile",both=True)
        from canopy_profile import roof_strip
        roof=None
        if rec.get("construction")=="open stairwell" and imagery:
            roof=roof_strip(cover,rec)
            if roof:roof.update(year=imagery.get("year"),source=imagery["provider"])
        details=rec.get("streetObservation",{})
        if details.get("warningPaving"):
            quad([(-.63,-w,.016),(-.08,-w,.016),(-.08,w,.016),(-.63,w,.016)],(217,172,55),"Warning paving",True)
            # Cast warning studs are represented by a stippled top surface, clear of the first tread.
            for i in range(4):
                for j in range(max(1,int(w*2/.14))):
                    d=-.57+i*.13;s=-w+.07+j*.14
                    quad([(d-.026,s-.026,.02),(d+.026,s-.026,.02),(d+.026,s+.026,.02),(d-.026,s+.026,.02)],(245,196,69),"Warning paving detail",True)
        if roof or rec.get("canopyTag") or details.get("canopy"):

            rec["canopy"]=roof or details or {"source":"OpenStreetMap","basis":"covered entrance tag"}
            for side in (-1,1):
                for d in (.20,length-.2):
                    mesh_part("tile_column",position(c,v,d,side*(w+.10)),v,datum,group,face,scale_z=2.68)
            tone=(198,198,182)
            quad([(-.32,-w-.26,2.81),(length+.32,-w-.26,2.81),(length+.32,w+.26,2.81),(-.32,w+.26,2.81)],tone,"Transit canopy",True)
            for side in (-1,1):
                s=side*(w+.26)
                quad([(-.32,s,2.64),(length+.32,s,2.64),(length+.32,s,2.81),(-.32,s,2.81)],(119,125,119),"Transit fascia",True)
        raised=details.get("overheadSign",False)
        x,z=position(c,v,-.32,0) if raised else position(c,v,.4,w+.07)
        if raised:
            quad([(-.29,-w,2.82),(-.29,-w,3.50),(-.29,w,3.50),(-.29,w,2.82)],(209,209,196),"Entrance sign case",True)

        label=(rec["ref"]+" "+rec["name"]).strip() or "Metro"
        labels.append((dict(x=x,y=datum+(3.14 if raised else 1.47),z=z,nx=-v[0],nz=-v[1],w=1.65,h=.41),label,"","metro"))
    return nav,labels

