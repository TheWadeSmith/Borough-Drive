"""Bake mapped plants and locate crowns from measured vegetation, in district metres."""
import io
import json
import math
import random
from collections import defaultdict, Counter
from urllib.parse import urlencode
from urllib.request import Request, urlopen

import numpy as np
from PIL import Image
from shapely.geometry import Point, LineString
from shapely.ops import unary_union
from shapely.prepared import prep

SERVICE = "https://cicgis.org/arcgis/rest/services/LULC/chesapeakebay_landcover_20172018_v2_tif/ImageServer"
CREDIT = "2017/18 Chesapeake Bay land cover: University of Vermont Spatial Analysis Laboratory, Chesapeake Conservancy and USGS."


def survey(source, city, origin, scale, view):
    if not (-81 < origin[0] < -74.5 and 36.6 < origin[1] < 43.1):
        return None
    x0,z0,x1,z1=view.bounds
    bounds=(origin[0]+x0/scale[0],origin[1]+z0/scale[1],origin[0]+x1/scale[0],origin[1]+z1/scale[1])
    params=dict(bbox=",".join(f"{v:.9f}" for v in bounds),bboxSR=4326,imageSR=4326,
                size=f"{math.ceil((x1-x0)/2)},{math.ceil((z1-z0)/2)}",adjustAspectRatio="false",
                format="tiff",pixelType="U8",interpolation="RSP_NearestNeighbor",
                renderingRule='{"rasterFunction":"None"}',f="image")
    url=SERVICE+"/exportImage?"+urlencode(params)
    tif=source/(city+"-canopy.tif");meta=source/(city+"-canopy.json")
    try:
        cached=tif.exists() and meta.exists() and json.loads(meta.read_text()).get("url")==url
        if not cached:
            with urlopen(Request(url,headers={"User-Agent":"Borough Drive area builder"}),timeout=18) as res:
                raw=res.read()
        with Image.open(tif if cached else io.BytesIO(raw)) as image:
            labels=np.asarray(image).copy()
            if labels.ndim!=2 or labels.shape!=(math.ceil((z1-z0)/2), math.ceil((x1-x0)/2)):
                raise ValueError("Unexpected canopy grid")
        if not cached:
            tif.write_bytes(raw);meta.write_text(json.dumps(dict(url=url,credit=CREDIT)))
        rows,cols=labels.shape
        from aerial_cover import Cover
        return Cover.contour(labels==5,x0,z1,(x1-x0)/cols,(z1-z0)/rows)
    except (OSError,ValueError) as exc:
        print("Regional canopy data unavailable, using OSM planting:",exc,flush=True)
        return None


def bake(source,city,origin,scale,view,nodes,node_tags,ways,polygons,roads,buildings,water,green,group,face,solid,number,state=None,survey_trees=(),ground=None,locations=None,trunk_solids=None,photo=None,surface=None,street_trees=(),pedestrian_clearance=None,woodland=None,climate="",municipal_crowns=(),foundations=()):
    rng=random.Random(12963)
    records=Counter()
    from surveyed_foliage import Heights
    heights=Heights(source/'vegetation-returns.npz',origin,scale)
    mapped_safe=prep(view.difference(unary_union([roads,water,trunk_solids.buffer(.20)])))
    paths=[]
    for t,refs in ways.values():
        if t.get("highway") not in ("footway","pedestrian","cycleway","path","steps"):continue
        coords=[nodes[n] for n in refs if n in nodes]
        if len(coords)>1:paths.append(LineString(coords).buffer(1.25))
    if pedestrian_clearance is not None:
        mapped_safe=prep(view.difference(unary_union([roads,water,trunk_solids.buffer(.2),pedestrian_clearance])))
    hard=[p for _,t,p in polygons if t.get("amenity")=="parking" or t.get("surface") in ("asphalt","paved","concrete","paving_stones","gravel")]
    blocked=unary_union([roads.buffer(.5),buildings.buffer(.45),water,*paths,*hard])
    safe=prep(view.difference(blocked))
    interior=prep(view.difference(blocked.buffer(1.55)))
    beds=prep(unary_union([p for _,t,p in polygons if t.get("landuse")=="flowerbed" or t.get("garden:type")=="flower_garden"]))
    lawn=prep(green);bins=defaultdict(list)

    def crown(x,z,base,top,radius,layer):
        batch=group(layer,(x,z),False);phase=rng.random()*math.tau
        rings=[]
        for t,r,twist in [(0,.39,0),(.30,1,0),(.70,.83,.2),(1,.28,.35)]:
            rings.append([(x+math.cos(phase+j*math.tau/7+twist)*r*radius,base+(top-base)*t,
                           z+math.sin(phase+j*math.tau/7+twist)*r*radius) for j in range(7)])
        for a,b in zip(rings,rings[1:]):
            for j in range(7):
                k=(j+1)%7;face(batch,[a[j],b[j],b[k],a[k]],[(0,0)]*4,(98,130,70),0,[0,1,2,0,2,3])
        face(batch,rings[-1],[(0,0)]*7,(115,145,85),0,[v for j in range(1,6) for v in (0,j+1,j)])

    def branch(start,end,radius,layer="Tree branches"):
        x,y,z=start;ex,ey,ez=end;batch=group(layer,(x,z),False)
        for i in range(5):
            a=i*math.tau/5;b=(i+1)*math.tau/5
            coords=[(cx+r*math.cos(angle),cy,cz+r*math.sin(angle)) for cx,cy,cz,r,angle in (
                (x,y,z,radius,a),(ex,ey,ez,radius*.27,a),(ex,ey,ez,radius*.27,b),(x,y,z,radius,b))]
            face(batch,coords,[(0,0),(0,1),(1,1),(1,0)],(87,77,60),22,[0,1,2,0,2,3])

    def tree(x,z,t,reason):
        q=Point(x,z);key=(math.floor(x/8),math.floor(z/8))
        identified=reason in ("mappedTrees","surveyTrees","censusTrees")
        if not (mapped_safe if identified else safe).covers(q):return
        separation=2.6 if reason=="censusTrees" else 1.1 if identified else 5.2 if reason=="canopySurveyTrees" else 6.3
        for i in range(-1,2):
            for j in range(-1,2):
                if any(math.hypot(x-a,z-b)<separation for a,b in bins.get((key[0]+i,key[1]+j),())):return
        bins[key].append((x,z));records[reason]+=1
        needle=t.get("leaf_type")=="needleleaved" or t.get("genus","").lower() in ("pinus","picea","abies","pseudotsuga","cedrus","cupressus","juniperus")
        h=max(3.5,min(23,number(t.get("height"),rng.uniform(6.5,11.4))))
        width=max(1.8,min(14,number(t.get("diameter_crown"),h*rng.uniform(.45,.80))))
        stem=max(.11,min(.66,number(t.get("circumference"),h*.14)/math.tau))
        base=h*(.26 if needle else rng.uniform(.34,.46))
        solid("Tree trunks",q.buffer(stem,quad_segs=2),-.10,base+h*.28,(94,79,63),22,wall_layer="District finish bark" if pedestrian_clearance is not None else None)
        # The detailed branch mesh fades earlier than the canopy. Keep the tapered
        # central stem through the upper leaf clusters at both crown detail levels.
        branch((x,base+h*.20,z),(x,h*.91,z),stem*.72,"Tree crown supports")
        angle=rng.random()*math.tau
        for j in range(5):
            a=angle+j*2.40
            branch((x,base*.75+j*h*.047,z),(x+width*.29*math.cos(a),base+h*(.18+j*.048),z+width*.29*math.sin(a)),stem*.58)
        layer="Tree canopies conifer" if needle else "Tree canopies broadleaf"
        genus=(t.get("genus") or t.get("species","")).split(" ")[0].lower()
        fine=genus in ("fraxinus","gleditsia","sorbus","betula","larix","pinus") or (not genus and int(abs(x*3+z*7))%4==0)
        if pedestrian_clearance is not None and fine:layer+=" fine"
        crown(x,z,base,h,width*.5,layer)
        return True

    for n,t in node_tags.items():
        if t.get("natural")=="tree" and tree(*nodes[n],t,"mappedTrees") and locations is not None:
            x,z=nodes[n];locations.append(dict(x=round(x,3),z=round(z,3),source="OpenStreetMap",id="node/"+n))
    for q,row in street_trees:
        species=row.get("spc_latin") or ""
        tags={"genus":species.split()[0].lower() if species.strip() else ""}
        dbh=number(str(row.get("tree_dbh","")),0)*.0254
        if .04<dbh<1.8:tags["circumference"]=str(math.pi*dbh)
        if tree(q.x,q.y,tags,"censusTrees") and locations is not None:
            locations.append(dict(x=round(q.x,3),z=round(q.y,3),source="NYC Parks 2015 Street Tree Census",id=row["tree_id"],surveyed=row.get("created_at"),species=species,dimensions="surveyed trunk diameter; crown and height inferred"))
    if survey_trees:
        for q,record in survey_trees:
            tags={"genus":(record.get("GENUS") or "").strip()}
            h=heights.at(q.x,q.y,ground)
            if h is not None:tags["height"]=str(h)
            if tree(q.x,q.y,tags,"surveyTrees") and locations is not None:
                locations.append(dict(x=round(q.x,3),z=round(q.y,3),source="Cape Cod Commission 2025",id=str(record["OBJECTID"])))
    for x,z,width,identifier in municipal_crowns:
        if tree(x,z,{"diameter_crown":str(width),"height":str(max(4,min(23,width*1.45)))},"canopySurveyTrees") and locations is not None:
            locations.append(dict(x=round(x,3),z=round(z,3),source="Philadelphia Parks & Recreation, 2015 canopy",id=identifier,crownM=round(width,2),inferred="trunk position, species and height"))
    for x,z,h in heights.crowns(ground):
        if tree(x,z,{"height":str(h)},"lidarCrowns") and locations is not None:
            locations.append(dict(x=round(x,3),z=round(z,3),source="USGS 3DEP classified crown peak"))
    if photo is not None:
        for x,z,h in photo.crown_peaks(surface,ground):
            if tree(x,z,{"height":str(h)},"estimatedCrownCenters") and locations is not None:
                locations.append(dict(x=round(x,3),z=round(z,3),source="Inferred crown center from NAIP vegetation and elevated LiDAR returns"))
    for t,refs in ways.values():
        hedge=t.get("barrier")=="hedge"
        if not hedge and t.get("natural")!="tree_row":continue
        coords=[nodes[n] for n in refs if n in nodes]
        if len(coords)<2:continue
        line=LineString(coords).intersection(view).difference(blocked)
        for segment in getattr(line,"geoms",[line]):
            if segment.geom_type!="LineString" or segment.length<1:continue
            if hedge:
                h=max(.45,min(2.4,number(t.get("height"),1.05)));r=max(.25,min(1.2,number(t.get("width"),.85)*.5))
                core=segment.buffer(r*.82,cap_style=2).difference(blocked)
                for band in getattr(core,"geoms",[core]):
                    if band.geom_type=="Polygon" and band.area>.1:solid("District finish hedge",band,.14,h,(70,94,54),0,(89,116,65))
                for d in np.arange(.3,segment.length,max(.95,r*2.2)):
                    q=segment.interpolate(d)
                    if safe.covers(q.buffer(r)):crown(q.x,q.y,.18,h*.94,r*.86,"Shrub crowns")
                records["hedges"]+=1
    x0,z0,x1,z1=view.bounds
    for poly in (p for _,t,p in polygons if t.get("natural")=="scrub" or t.get("landuse")=="shrubbery"):
        patch=poly.intersection(view).difference(blocked)
        if patch.is_empty:continue
        xlo,zlo,xhi,zhi=patch.bounds
        for x in np.arange(xlo+1,xhi,4):
            for z in np.arange(zlo+1,zhi,4):
                a,b=x+rng.uniform(-.85,.85),z+rng.uniform(-.85,.85)
                radius=rng.uniform(.58,.95)
                if patch.covers(Point(a,b).buffer(radius,quad_segs=3)):
                    crown(a,b,.15,rng.uniform(.72,1.30),radius,"Shrub crowns")
                    records["shrubPatches"]+=1
    for key,edge,doors in foundations:
        a,b=edge;length=math.dist(a,b)
        if length<3:continue
        dx,dz=(b[0]-a[0])/length,(b[1]-a[1])/length
        for u in np.arange(1.15,length-.8,1.9):
            if any(abs(u-door)<1.65 for door in doors):continue
            x=a[0]+dx*u+dz*1.45;z=a[1]+dz*u-dx*1.45
            radius=.48+.15*rng.random();foot=Point(x,z).buffer(radius)
            if safe.covers(foot) and lawn.covers(foot):
                crown(x,z,.16,.70+.23*rng.random(),radius,"Shrub crowns foundation")
                records["inferredFoundationShrubs"]+=1
    if pedestrian_clearance is not None:
        for _,t,p in polygons:
            if t.get("landuse")!="flowerbed" and t.get("garden:type")!="flower_garden":continue
            flowerbed=p.intersection(view).difference(blocked)
            if flowerbed.is_empty:continue
            for piece in getattr(flowerbed,"geoms",[flowerbed]):
                if piece.geom_type!="Polygon" or piece.area<.5:continue
                solid("District finish mulch",piece,.117,.153,(105,81,58),collision=False)
                x0,z0,x1,z1=piece.bounds
                step=max(.85,math.sqrt(piece.area/160))
                for x in np.arange(x0+.35,x1,step):
                    for z in np.arange(z0+.35,z1,step):
                        q=Point(x+rng.uniform(-.2,.2),z+rng.uniform(-.2,.2))
                        if not piece.covers(q.buffer(.24)):continue
                        crown(q.x,q.y,.15,.42,.27,"Shrub crowns bed")
                        batch=group("Planted ground cover",q.coords[0],False)
                        tone=rng.choice(((185,139,177),(208,185,112),(212,203,184)))
                        for j in range(5):
                            ang=j*math.tau/5+.45
                            dx,dz=.12*math.cos(ang),.12*math.sin(ang)
                            face(batch,[(q.x+dx,.38,q.y+dz),(q.x+dx*1.5-dz*.4,.46,q.y+dz*1.5+dx*.4),(q.x+dx*1.7,.46,q.y+dz*1.7),(q.x+dx*1.5+dz*.4,.46,q.y+dz*1.5-dx*.4)],[(0,0),(0,1),(1,1),(1,0)],tone,0,[0,2,1,0,3,2,0,1,2,0,2,3])
                        records["floweringClumps"]+=1
    if woodland is not None and not woodland.is_empty:
        forest=prep(woodland.difference(blocked.buffer(2)))
        left,bottom,right,top=woodland.bounds
        for gx in np.arange(left+3,right,9.5):
            for gz in np.arange(bottom+3,top,9.5):
                x,z=gx+rng.uniform(-2.1,2.1),gz+rng.uniform(-2.1,2.1)
                if not forest.covers(Point(x,z)):continue
                tag={"leaf_type":"needleleaved"} if climate in ("NZ","CA","NO","SE","FI") and rng.random()<.26 else {}
                if tree(x,z,tag,"woodlandEstimates") and locations is not None:
                    locations.append(dict(x=round(x,3),z=round(z,3),source="Mapped woodland or ESA WorldCover; individual tree inferred"))
    # Short, clustered blades only on vegetated ground. No per-blade scripts or colliders.
    tuft_spacing=max(3.4,math.sqrt(green.area/10000))
    for x in np.arange(x0+1,x1,tuft_spacing):
        for z in np.arange(z0+1,z1,tuft_spacing):
            a,b=x+rng.uniform(-1.2,1.2),z+rng.uniform(-1.2,1.2);q=Point(a,b)
            if not lawn.covers(q) or not interior.covers(q):continue
            flowers=beds.covers(q);batch=group("Planted ground cover",(a,b),False)
            for j in range(10):
                dx,dz=a+rng.uniform(-.45,.45),b+rng.uniform(-.45,.45)
                if not lawn.covers(Point(dx,dz)):continue
                angle=rng.random()*math.tau;w=rng.uniform(.015,.035);h=rng.uniform(.10,.23)
                sx,sz=w*math.cos(angle),w*math.sin(angle)
                face(batch,[(dx-sx,.135,dz-sz),(dx+sx,.135,dz+sz),(dx+sz*2,.14+h,dz-sx*2)],
                     [(0,0),(1,0),(.5,1)],(103,126,63) if not flowers or j%3 else (203,178,120),0,[0,1,2,2,1,0])
            records["grassTufts"]+=1
    return dict(records)
