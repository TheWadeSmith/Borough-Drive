"""Street, yard and park-side parts. Coordinates in local east/north metres."""
import math
import re
from functools import lru_cache
from pathlib import Path
import json
from shapely.geometry import LineString,Point,Polygon,MultiPoint
from shapely.geometry.polygon import orient
from shapely.strtree import STRtree
from shapely.ops import nearest_points
from street_carpentry import Elevation
from town_landscape import TIMBER, fence_panel, fence_tube

@lru_cache(maxsize=1)
def sites():return json.loads((Path(__file__).parent/"RegionalKits/SiteStructures/meshes.json").read_text(encoding="utf8"))

class Fixture:
    def __init__(self,group,face,catalog=None):
        self.group,self.face=group,face
        self.catalog=catalog
        self.rows=[]
    def footprint(self,kind,center,axis,scale):
        part,_=self.catalog.object(kind) if self.catalog else (kind,None)
        dx,dz=axis
        return MultiPoint([(center[0]+dx*x*scale[0]+dz*z*scale[2],center[1]+dz*x*scale[0]-dx*z*scale[2])
                           for _,tri in sites()["parts"][part] for x,y,z,u,v in tri]).convex_hull.buffer(.06)

    def put(self,kind,center,along,scale,feature,why,approach=None,height=0,slope=0,walkable=False):
        cx,cz=center;dx,dz=along; mag=math.hypot(dx,dz);dx/=mag;dz/=mag
        sx,sy,sd=scale
        # Physical surfaces are the actual faces, so a player can enter a shelter and see through wire.
        def bucket(name,where,_):
            return self.group(name,where,walkable)
        wall=Elevation(((cx,cz),(cx+dx,cz+dz)),bucket,self.face)
        extent=[float("inf"),float("inf"),-float("inf"),-float("inf")]
        part,asset_id=self.catalog.object(kind) if self.catalog else (kind,None)
        triangles=sites()["parts"][part]
        for material,tri in triangles:
            pts=[];uv=[]
            for x,y,z,u,v in tri:
                x*=sx;z*=sd
                pts.append((x,y*sy+height+x*slope,z));uv.append((u*1.92,v*1.92))
                extent[0]=min(extent[0],x);extent[1]=min(extent[1],z);extent[2]=max(extent[2],x);extent[3]=max(extent[3],z)
            wall.surface(pts,((54,75,80),23) if material=="windowglass" else material,uv)
        def xy(u,v):return [round(cx+dx*u+dz*v,3),round(cz+dz*u-dx*v,3)]
        l,b,r,t=extent
        footprint=[xy(l,b),xy(l,t),xy(r,t),xy(r,b)]
        row=dict(part=kind,feature=str(feature),x=round(cx,3),z=round(cz,3),footprint=footprint,
                 front=[round(dz,4),round(-dx,4)],groundContactM=height,source=why)
        if asset_id:
            self.catalog.include_object(asset_id)
            row["catalogGeometry"]={"id":asset_id,"shapeEvidence":"inferred"}
        if approach:row["approach"]=approach
        self.rows.append(row);return row

class LotAccess:
    def __init__(self,roads,solids,water,barriers,ground):
        self.candidates=[r for r in roads if r[1].get("highway")=="service" and
                         r[1].get("layer","0")=="0" and r[1].get("bridge","no")=="no" and r[1].get("tunnel","no")=="no" and
                         r[1].get("motor_vehicle",r[1].get("vehicle")) not in ("no","agricultural") and r[1].get("access")!="no"]
        self.index=STRtree([r[2] for r in self.candidates])
        self.solids,self.water,self.barriers,self.ground=solids,water,barriers,ground
    def access(self,poly,minimum=2.42,edge_hint=None):
        opts=[]
        ring=orient(poly,1).exterior.coords
        for a,b in zip(ring,list(ring)[1:]):
            edge=(a,b);span=math.dist(a,b)
            if edge_hint and edge!=edge_hint:continue
            if span<minimum+.20 or (edge_hint is None and (span-.04)*2.60/3 < minimum):continue
            dx=(b[0]-a[0])/span;dz=(b[1]-a[1])/span;wall=LineString(edge);mid=wall.centroid
            for i in self.index.query(mid,predicate="dwithin",distance=18):
                key,tag,road,road_width,_=self.candidates[i]
                if road_width<minimum:continue
                roadpoint=road.interpolate(road.project(mid));gap=roadpoint.distance(mid)
                if gap<.45:continue
                dot=((roadpoint.x-mid.x)*dz-(roadpoint.y-mid.y)*dx)/gap
                if dot<.72:continue
                out=Point(mid.x+dz*.15,mid.y-dx*.15)
                # End the swept strip parallel to the doorway. A perpendicular cap
                # on an oblique approach projects through the garage's own jamb.
                half=minimum/(2*dot)
                if half*2>span-.12:continue
                sweep=Polygon([(q.x+side*dx*half,q.y+side*dz*half)
                    for q,side in ((out,-1),(out,1),(roadpoint,1),(roadpoint,-1))])
                if len(self.solids.query(sweep,predicate="intersects")) or sweep.intersects(self.water) or len(self.barriers.query(sweep,predicate="intersects")):continue
                grade=abs(self.ground.height(*mid.coords[0])-self.ground.height(*roadpoint.coords[0]))/gap
                if grade>.16:continue
                opts.append((gap,-dot,edge,key,road_width,roadpoint,grade,tag.get("service","service")))
        if not opts:return None
        gap,_,edge,key,rw,pt,grade,service=min(opts,key=lambda i:i[:4])
        return dict(edge=edge,road=str(key),roadType=service,roadPoint=list(pt.coords[0]),roadWidth=round(rw,2),distance=gap,grade=round(grade,3),clearWidth=minimum)
    def apron(self,site,door,flat,road_surface,paths):
        end=Point(site["roadPoint"]);start=Point(door)
        line=LineString([start,end])
        pad=line.buffer(site["clearWidth"]*.50,cap_style="flat").difference(road_surface).difference(paths)
        for p in ([pad] if pad.geom_type=="Polygon" else getattr(pad,"geoms",())):
            if p.geom_type=="Polygon" and p.area>.12:flat("District finish gravel",p,.151,(208,203,194),0,True)

def street_details(fixtures,ways,tags,nodes,play,paths,water,solids,roads,ground,nav,clearance=None):
    road_index=STRtree([r[2] for r in roads]); lines=[]
    for key,(tag,refs) in ways.items():
        if len(refs)<2:continue
        if tag.get("highway") in ("footway","path","steps","pedestrian","cycleway") and tag.get("area")!="yes" and tag.get("access") not in ("no","private"):
            pts=[nodes[n] for n in refs if n in nodes]
            if len(pts)>=2:lines.append((key,tag,LineString(pts)))
    walked=STRtree([l[2] for l in lines]);taken=[]
    def free(p):
        return play.covers(p) and not len(solids.query(p,predicate="intersects")) and not water.intersects(p) and not any(p.intersects(q) for q in taken)
    for key,tag in tags.items():
        if key not in nodes or tag.get("access") in ("private","no"):continue
        kind="bike_rack" if tag.get("amenity")=="bicycle_parking" and tag.get("bicycle_parking","stands") in ("stands","anchors") else "refuse_screen" if tag.get("amenity")=="waste_disposal" and tag.get("waste_disposal") in ("dumpster","container") else None
        if not kind:continue
        q=Point(nodes[key]);idx=walked.nearest(q)
        if idx is None or not play.covers(q):continue
        path=walked.geometries[idx];loc=path.project(q);target=path.interpolate(loc);v=path.interpolate(min(path.length,loc+.45));u=path.interpolate(max(0,loc-.45))
        size=u.distance(v)
        if size<.05 or q.distance(target)>9:continue
        dx,dz=(v.x-u.x)/size,(v.y-u.y)/size
        gap=q.distance(target);normal=(dz,-dx)
        if (q.x-target.x)*normal[0]+(q.y-target.y)*normal[1]<0:normal=(-normal[0],-normal[1])
        # Maintain a 1.5 m clear central walking strip on each side of the source path.
        if gap<1.35:q=Point(target.x+normal[0]*1.55,target.y+normal[1]*1.55)
        count=1
        if kind=="bike_rack":
            try:count=min(5,max(1,round(int(tag.get("capacity",2))/2)))
            except ValueError:pass
        for j in range(count):
            # Stands present their short ends toward the route. Bikes occupy the setback.
            center=(q.x+dx*(j-(count-1)/2)*.9,q.y+dz*(j-(count-1)/2)*.9)
            axis=normal if kind=="bike_rack" else (dx,dz)
            p=fixtures.footprint(kind,center,axis,(1,1,1))
            if clearance and clearance.protected.intersects(p):continue
            if not free(p) or path.distance(p)<.77:continue
            if any(roads[i][2].distance(p)<roads[i][3]*.5 for i in road_index.query(p,predicate="dwithin",distance=9)):continue
            fixtures.put(kind,center,normal if kind=="bike_rack" else (dx,dz),(1,1,1),key,"mapped OSM "+tag["amenity"]+"; fittings inferred",list(target.coords[0]),walkable=True)
            taken.append(p);nav.append(p.buffer(-.12))
    for key,tag,line in lines:
        if tag.get("highway")!="steps" or tag.get("handrail")=="no" or line.length<2.0 or not play.covers(line):continue
        total=abs(ground.height(*line.coords[0])-ground.height(*line.coords[-1]))
        if total<.44:continue
        for a,b in zip(line.coords,list(line.coords)[1:]):
            size=math.dist(a,b)
            if size<.8:continue
            dx,dz=(b[0]-a[0])/size,(b[1]-a[1])/size
            pieces=max(1,math.ceil(size/2.2));length=size/pieces
            for j in range(pieces):
                x=a[0]+dx*(j*length)+dz*.92;z=a[1]+dz*j*length-dx*.92
                if not free(LineString([(x,z),(x+dx*length,z+dz*length)]).buffer(.10)):continue
                # Face() already follows terrain at the two ends of this short section.
                fixtures.put("handrail",(x,z),(dx,dz),(length/1.5,1,1),key,"mapped steps and measured rise; railing side inferred",list(a),walkable=True)


def fit_gate(fixtures, key, center, fence, half_width, obstructions, roads, paths, nav, *, style="rails", height=1.12):
    """Hang an open leaf only when its swept footprint clears a through path."""
    if not 0.7 <= half_width <= 1.8:
        return
    point = Point(center)
    offset = fence.project(point)
    left = fence.interpolate(max(0, offset - half_width))
    right = fence.interpolate(min(fence.length, offset + half_width))
    span = left.distance(right)
    if span < half_width * 1.7:
        return
    ux, uz = (right.x - left.x) / span, (right.y - left.y) / span
    near_path = paths.intersection(point.buffer(half_width+1.5))
    approach = LineString([(point.x+uz*s,point.y-ux*s) for s in (-.46,.46)])
    if not near_path.buffer(.15).covers(approach):
        return
    walk_core = near_path.buffer(-.24)
    scale = (half_width + .08) / .76
    length = min(1.32,max(.88,half_width*1.11)) if style!="rails" else .94
    for dx, dz in ((ux, uz), (-ux, -uz)):
        hinge = Point(point.x + dx * .76 * scale, point.y + dz * .76 * scale)
        end = (hinge.x + dz * length, hinge.y - dx * length)
        leaf = LineString([hinge,end]).buffer(.095)
        latch = Point(point.x-dx*.76*scale,point.y-dz*.76*scale)
        latch_pad = latch.buffer(.086)
        body = leaf.union(latch_pad)
        if obstructions.intersects(body) or roads.intersects(body) or walk_core.intersects(body):
            continue
        evidence = "mapped unlocked pedestrian gate on a connected path; open leaf and posts inferred"
        if style == "rails":
            placed = fixtures.put("side_gate",center,(dx,dz),(scale,1,1),key,evidence,
                                  [point.x+dz,point.y-dx],walkable=True)
        else:
            kit = Elevation((hinge.coords[0],end),fixtures.group,fixtures.face)
            kit.detail_layer = "Yard gate"
            kit.collision = True
            gate_height = min(2.05,max(.61,height))
            material = "worniron" if style=="iron" else "metal" if style in ("chain_link","mesh","wire") else None
            fence_panel(kit,style,gate_height,posts=False,material=material)
            for post in (hinge,latch):
                frame = Elevation((post.coords[0],(post.x+dx,post.y+dz)),fixtures.group,fixtures.face)
                frame.detail_layer = kit.detail_layer
                frame.collision = True
                frame.closed_blocks = True
                if style=="chain_link":
                    fence_tube(frame,(0,-.015),(0,gate_height+.07),.057,material)
                else:
                    frame.block(-.060,.060,.08,gate_height+.07,-.060,.060,material or TIMBER)
            # Add hinge knuckles entirely inside the checked leaf envelope.
            kit.collision=False
            kit.detail_layer="Yard gate joinery"
            for fraction in (.25,.76):
                y=gate_height*fraction
                kit.block(.025,.118,y-.024,y+.024,.026,.046,"worniron")
                kit.block(-.010,.036,y-.036,y+.036,.026,.056,"worniron")
            # Separate the upright hinge from the latch across the clear passage.
            outline=[list(pair) for pair in body.convex_hull.exterior.coords[:-1]]
            placed=dict(part="side_gate",feature=str(key),x=round(point.x,3),z=round(point.y,3),
                        footprint=outline,front=[round(dz,4),round(-dx,4)],source=evidence,
                        groundContactM=0,approach=[point.x+dz,point.y-dx])
            fixtures.rows.append(placed)
        placed["clearWidth"] = round(2 * (.76-.06) * scale, 2)
        placed["gateStyle"] = style
        nav.extend((leaf,latch_pad))
        return placed

def shed_finish(tags):
    material=tags.get("building:material","").split(";")[0].lower()
    finishes={
        "wood":("bevelsiding",(164,154,134)), "weatherboard":("bevelsiding",(164,154,134)),
        "metal":("metal",(155,158,148)), "steel":("metal",(155,158,148)),
        "brick":("commonbrick",(230,221,205)), "stone":("stone",(195,190,175)),
        "concrete":("stucco",(173,172,162)), "plaster":("stucco",(186,180,165)),
    }
    finish,color=finishes.get(material,finishes["wood"])
    pigment=tags.get("building:colour","").strip().lstrip("#")
    if re.fullmatch(r"[0-9a-fA-F]{6}",pigment):
        color=tuple(bytes.fromhex(pigment))
    return finish,color,material in finishes


def shed_roof(poly,tags,tall,samples,number):
    """Prefer recorded roof dimensions or a coherent survey over a default silhouette."""
    from roof_forms import SHAPES, bearing
    form=tags.get("roof:shape")
    height=number(tags.get("roof:height"),number(tags.get("roof:levels"),0)*2.65)
    max_rise=max(0,tall-.70)
    if form:
        rise=min(max_rise,height or min(tall*.38,.95)) if form in SHAPES else 0
        return tags,rise,None,"mapped roof"
    oriented=tags.get("roof:orientation") in ("along","across") or bearing(tags.get("roof:direction")) is not None
    if not (height or oriented) and samples is not None and len(samples)>=12:
        import numpy as np
        from residential_roofs import HouseRoof
        model=HouseRoof(poly,samples,conservative=True)
        recorded=number(tags.get("height"),0)
        matches_height=not recorded or abs(float(np.percentile(samples[:,2],95))-recorded)<=max(.45,recorded*.15)
        if matches_height and model.parts and model.error<=.32:
            return tags,0,model,"roof fitted to LiDAR returns"
    rect=poly.minimum_rotated_rectangle
    short=min(math.dist(a,b) for a,b in zip(rect.exterior.coords,list(rect.exterior.coords)[1:]))
    if height or oriented or (poly.area>=4 and tall>=2.55 and short>=1.8 and poly.area>=rect.area*.78):
        rise=min(max_rise,height or min(.80,short*.20,max(.20,tall-2.23)))
        reason="mapped roof dimensions; gable inferred" if height or oriented else "inferred compact gable"
        return {**tags,"roof:shape":"gabled"},rise,None,reason
    return tags,0,None,"roof edge inferred"


def shed_entry(poly, doors, walks, blocked, fits_grade):
    """Use an entrance node or a locally approaching walk, with room for its landing."""
    from house_fronts import door_half_width, entrance_wall_ring
    candidates=[]
    ring=entrance_wall_ring(poly,doors)
    for a,b in zip(ring,ring[1:]):
        edge=(a,b)
        wall=LineString(edge);span=wall.length
        if span<(.74 if doors else 1.45):continue
        nx,nz=(b[1]-a[1])/span,(a[0]-b[0])/span
        def offer(u, mapped):
            if mapped:
                if door_half_width(edge,u) is None:return
            elif not .59<=u<=span-.59 or not fits_grade(edge,u):
                return
            p=wall.interpolate(u)
            landing=LineString([(p.x+nx*.04,p.y+nz*.04),(p.x+nx*.72,p.y+nz*.72)]).buffer(.56,cap_style="flat")
            if not mapped and blocked(landing):return
            if not mapped and not walks.covers(Point(p.x+nx*.92,p.y+nz*.92).buffer(.36)):
                return
            candidates.append((not mapped, -span, edge, u))
        if doors:
            for door in doors:
                if wall.distance(door)<.24:offer(wall.project(door),True)
        elif not walks.is_empty and wall.distance(walks)<1.4:
            front=LineString([(v[0]+nx*.92,v[1]+nz*.92) for v in (a,b)])
            clear=walks.intersection(wall.buffer(1.5)).buffer(-.37)
            contact=front.intersection(clear)
            runs=[line for line in getattr(contact,"geoms",(contact,))
                  if line.geom_type=="LineString" and line.length>.05]
            for line in runs:offer(wall.project(line.interpolate(.5,normalized=True)),False)
    if candidates:
        inferred,_,edge,u=min(candidates)
        return edge,u,"mapped entrance" if not inferred else "nearby mapped walk; doorway inferred"
    return None


def shed_joinery(edge,u,group,face,shift=0):
    from house_fronts import door_half_width
    half=door_half_width(edge,u)
    if half is None:return
    half=min(.51,half)
    leaf=half-.045
    kit=Elevation(edge,group,face)
    kit.block(u-half,u+half,shift+.26,shift+2.15,.015,.063,"weathertrim")
    kit.block(u-leaf,u+leaf,shift+.27,shift+2.11,.063,.088,((95,100,89),0))
    # Shallow painted stops and two dark hinges keep the simple wood leaf legible
    # within the approved door envelope. The door and its landing stay where fitted.
    for side in (-1,1):
        left,right=sorted((u+side*(half-.026),u+side*(half-.060)))
        kit.block(left,right,shift+.28,shift+2.114,.063,.080,"weathertrim")
    kit.block(u-half+.022,u+half-.022,shift+2.112,shift+2.136,.063,.080,"weathertrim")
    for y in (.51,1.87):
        kit.block(u-leaf+.014,u-leaf+.092,shift+y-.025,shift+y+.025,.088,.104,"worniron")
    kit.block(u+leaf*.65,u+leaf*.78,shift+1.13,shift+1.18,.088,.119,((144,137,114),17))


def garage_shell(poly, pocket, edge, tags, key, top, rise, samples, roof, finish, sides, flat, group, face):
    """Resolve wall courses, then close the eaves on the original footprint."""
    import numpy as np
    from roof_forms import build
    observed=tags.get("building:material","").split(";")[0]
    surface={"brick":"commonbrick","wood":"bevelsiding","metal":"metal","concrete":"stucco","plaster":"stucco","stone":"cutstone"}.get(observed)
    if not surface:
        surface=("commonbrick","paintedbrick","stucco","bevelsiding")[int(key)%4]
    reason="tagged wall material" if observed in ("brick","wood","metal","concrete","plaster","stone") else "inferred wall material"
    form=tags.get("roof:shape","")
    roof_tags=tags
    roof_reason="mapped roof form" if form else "inferred low parapet"
    if not form and samples is not None and len(samples)>=10:
        xy=samples[:,:2]-np.mean(samples[:,:2],axis=0)
        plane=np.column_stack((xy,np.ones(len(xy))))
        heights=samples[:,2]
        coeff=np.linalg.lstsq(plane,heights,rcond=None)[0]
        gradient=coeff[:2];pitch=np.linalg.norm(gradient)
        residual=np.median(np.abs(plane@coeff-heights))
        if .08<pitch<.65 and residual<.19:
            profile=np.asarray(poly.exterior.coords)@gradient
            measured=float(np.ptp(profile))
            if .24<measured<min(1.6,top-.85):
                rise=measured;form="skillion"
                # OSM roof:direction points downhill on a single-slope roof.
                roof_tags={**tags,"roof:shape":form,"roof:direction":str(math.degrees(math.atan2(-gradient[0],-gradient[1])))}
                roof_reason="single slope fitted to roof samples"
    eave=top-rise
    layer="District finish "+surface
    lintel=min(eave,2.33*min(1.12,eave/2.55))
    sides(layer,pocket,.10,lintel,(244,239,230),0)
    if eave>lintel:
        sides(layer,poly,lintel,eave,(244,239,230),0)
        soffit=poly.difference(pocket)
        if soffit.geom_type=="Polygon":
            flat(layer,soffit,lintel,(217,209,190),0,True,down=True)
    if rise:
        flat("Outbuildings",poly,eave,roof,finish,True)
        build(poly,eave,top,roof_tags,group,face,(154,147,130))
    else:
        # Set the membrane below the outer coping. The inside return is visible from above.
        rim=poly.difference(poly.buffer(-.155,join_style="mitre"))
        flat("Outbuildings",poly,top,roof,finish,True)
        sides("District finish cutstone",rim,top,top+.22,(195,190,177),0)
        flat("District finish cutstone",rim,top+.22,(215,213,201),0,True)
    elevation=Elevation(edge,group,face)
    elevation.block(0,elevation.span,eave-.095,eave+.025,-.04,.16,"seamroof")
    return eave,surface,reason,roof_reason
