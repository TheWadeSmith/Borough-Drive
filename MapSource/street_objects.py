"""Bake OSM street objects by feature type, before processing architectural faÃƒÆ’Ã†â€™Ãƒâ€šÃ‚Â§ades."""
import collections
import math
import numpy as np
from PIL import Image,ImageDraw,ImageFont
from shapely.geometry import Point,LineString,Polygon,MultiPoint
from shapely.geometry.polygon import orient
from shapely import constrained_delaunay_triangles, get_coordinates
from shapely.affinity import translate
from furniture_space import STREET_FITTINGS
import picnic_tables
from fuel_station_evidence import fallback_canopy_levels, mapped_fuel_canopy
from mapped_utilities import flag_cloth, flag_identity, ground_flagpole
from town_civic_fixtures import FITTINGS as CIVIC_FITTINGS, fixture_kind, emit as emit_civic_fixture, walk_past
from east_coast_park_assets import special_kind as park_special_kind, street_variant as emit_park_fixture
try:
    from town_object_donors import town_object_mesh
except ModuleNotFoundError as error:
    if error.name != "town_object_donors":
        raise
    town_object_mesh = None
from shapely.ops import nearest_points
from shapely.strtree import STRtree
from recreation_details import (at_grade_shelter, cover_kind, fallback_shelter_supports, shelter_foot,
                                shelter_overhead_clear, shelter_ring)

def category(t):
    if t.get("_residential_accessory"):return None
    amen=t.get("amenity"); art=t.get("artwork_type"); memorial=t.get("memorial")
    # Underground and indoor features must never become surface obstacles.
    if t.get("location")=="underground" or t.get("indoor")=="yes" or t.get("level","0") not in ("0",""):return None
    civic = fixture_kind(t)
    if civic:
        return civic
    park_variant = park_special_kind(t)
    if park_variant:
        return park_variant
    if t.get("leisure")=="bleachers":return "bleachers"
    if t.get("shelter_type")=="dugout" or t.get("baseball")=="dugout":return "dugout"
    if t.get("_ticket_booth"):return "ticket kiosk"
    if amen=="telephone":return "telephone booth" if t.get("booth")=="yes" or t.get("covered")=="booth" else "telephone kiosk"
    if t.get("railway")=="subway_entrance":return "subway entrance"
    if (t.get("shop") in ("newsagent","kiosk") or t.get("was:shop")=="newsagent") and (
            t.get("building")=="kiosk" or t.get("ref","").startswith("NS") or t.get("_street_kiosk")):
        return "newsstand"
    if t.get("leisure")=="picnic_table":return "picnic table"
    if t.get("tourism")=="information" and t.get("information") in ("guidepost","route_marker","map"):return "trail sign"
    if t.get("playground") in ("swing","structure","frame","climbingframe"):return "play frame"
    if mapped_fuel_canopy(t):return "canopy"
    shelter=cover_kind(t)
    if shelter:return shelter
    if t.get("highway")=="bus_stop" or (t.get("public_transport")=="platform" and t.get("bus")=="yes"):return "bus stop"
    if amen=="shelter" or t.get("shelter_type"):return "shelter"
    if amen in ("fountain","drinking_water","bench","bicycle_parking","waste_basket"):return {"drinking_water":"drinking fountain","bicycle_parking":"bicycle rack","waste_basket":"litter bin"}.get(amen,amen)
    if amen=="post_box":return "mailbox"
    if amen=="recycling" and t.get("recycling_type")=="container":return "recycling bin"
    if t.get("man_made")=="flagpole":return "flagpole" if ground_flagpole(t) else None
    if t.get("man_made")=="planter":return "planter"
    if art=="mural":return "mural"
    if art=="relief":return "relief"
    if memorial in ("bell","columns","wall","pavement_plaque","stele","stone"):
        return {"columns":"memorial column","wall":"memorial wall","pavement_plaque":"pavement plaque"}.get(memorial,memorial)
    if memorial=="plaza":return None  # rendered by the mapped pedestrian surface
    if memorial=="plaque" or t.get("historic")=="memorial_plaque":return "plaque"
    if t.get("name")=="Bowling Green Fence":return "fence marker"
    if art=="bust" or memorial=="bust":return "bust"
    if art=="statue" or memorial=="statue":return "statue"
    if t.get("tourism")=="artwork":return "sculpture"
    if t.get("historic") in ("memorial","monument"):
        if t.get("building") not in (None,"no","monument","memorial"):
            return None
        return "bell" if "bell" in t.get("name","").lower().split() else "monument"
    if t.get("man_made")=="street_cabinet":return "street cabinet"
    if t.get("advertising")=="column":return "notice column"
    if t.get("building") in ("roof","carport","shelter") or t.get("building:part")=="roof" and t.get("amenity")=="shelter":return "canopy"
    if t.get("building") in ("statue","monument","memorial"):return "statue" if t["building"]=="statue" else "monument"
    if t.get("power")=="substation" and not t.get("building"):return "substation"
    return None

def owns_footprint(t,category):
    if not category:return False
    if category=="ticket kiosk" or (category=="canopy" and mapped_fuel_canopy(t)):return True
    # A mural or historic designation attached to an occupied building describes
    # a feature of that building. Retain the building and mount the feature on its wall.
    if category in ("mural","plaque","relief","fence marker") and t.get("building") not in (None,"no","roof"):return False
    return t.get("building") in (None,"no","yes","shelter","roof","carport","hut","shed","statue","monument","memorial","gazebo","pavilion")

def emit_fountain_basin(outline, pool, anchor, nx, nz, ground, face):
    """Produce a level coping and water surface within the mapped footprint."""
    # Ground patches split at the existing terrain triangles. Their vertices
    # give exact grade extrema on that mesh, including between mapped corners.
    samples=get_coordinates(ground.patches(outline))
    if not len(samples):
        return False
    grades=[ground.height(x,z) for x,z in samples]
    low,high=min(grades),max(grades)
    if high-low>.55:
        return False
    coping=constrained_delaunay_triangles(outline.difference(pool))
    water=constrained_delaunay_triangles(pool)
    if coping.is_empty or water.is_empty:
        return False

    waterline=high+.18
    rim=waterline+.15
    wall=(145,140,128)
    cap=(172,168,153)

    def local(at,y):
        x,z=at
        dx,dz=x-anchor.x,z-anchor.y
        return nz*dx-nx*dz,y-ground.height(x,z),nx*dx+nz*dz

    for mesh,level,color,solid,mode in ((coping,rim,cap,True,12),
                                       (water,waterline,(76,116,120),False,9)):
        for tri in mesh.geoms:
            pts=list(tri.exterior.coords)[:-1]
            face([local(at,level) for at in pts],color,(0,1,0),solid,mode,source_uv=pts)

    def sides(shape,bottom,inner,color):
        shape=orient(shape,sign=-1. if inner else 1.)
        for ring in (shape.exterior,*shape.interiors):
            length=0.
            for a,b in zip(ring.coords,list(ring.coords)[1:]):
                width=math.dist(a,b)
                if width<1e-6:
                    continue
                az,bz=local(a,rim),local(b,rim)
                normal=(bz[2]-az[2],0,az[0]-bz[0])
                uv=[(length,bottom),(length+width,bottom),(length+width,rim),(length,rim)]
                face([local(a,bottom),local(b,bottom),bz,az],color,normal,True,12,source_uv=uv)
                length+=width

    sides(outline,low-.06,False,wall)
    sides(pool,waterline-.02,True,(124,126,119))
    return True


def bake(root,res,play,node_tags,nodes,ways,polygons,roads,road_area,buildings,ground,group,face,nav,solid,number,landmark_mask=None,park_paths=None,site_parts=None,transit_labels=(),clearance=None,*,canopy_ownership=None,parking=None,water=None):
    stone=(155,149,135);bronze=(86,84,68);metal=(62,74,74);pale=(193,191,174);wood=(128,92,62)
    entries=[];labels=list(transit_labels);counts=collections.Counter();pinned=collections.defaultdict(list)
    road_tree=STRtree([r[2] for r in roads]);solid_tree=STRtree([p for _,_,p in buildings])
    tube_stations={t.get("name") for t in node_tags.values() if "London Underground" in (t.get("operator",""),t.get("network",""))}
    from shapely.ops import nearest_points
    park_areas=STRtree([p for _,t,p in polygons if t.get("leisure") in ("park","garden","nature_reserve","recreation_ground") or t.get("landuse")=="recreation_ground"])
    sights=STRtree([p for _,t,p in polygons if t.get("leisure") in ("pitch","garden","playground") or t.get("natural")=="water"])
    replaced_racks={r["feature"] for r in site_parts.rows if r["part"]=="bike_rack"} if site_parts else set()
    catalogue=site_parts.catalog if site_parts else None
    reviewed_bench=catalogue.reviewed_prop("covered-wood-bench") if catalogue else None
    reviewed_bench_count=0
    reviewed_hydrant=town_object_mesh(catalogue,"pillar-hydrant") if catalogue and town_object_mesh else None
    civic_clearance=CIVIC_FITTINGS | {"bottle filler","dog waste station"}
    candidates=[]
    park_roof_types=("picnic shelter","gazebo")
    roof_types=("shelter","canopy",*park_roof_types)
    roof_role=canopy_ownership.street_roof_filter() if canopy_ownership else lambda *_:None
    for k,t,p in polygons:
        key="way/"+k if k in ways and ways[k][0] is t else "relation/"+k
        kind=category(t)
        role=roof_role(key,t,p)
        if role=="stock" and at_grade_shelter(t):
            kind="canopy"
        if role=="suppress" and kind in roof_types:
            continue
        if kind:candidates.append((key,t,p,kind))
    used={i for i,_,_,_ in candidates}
    for k,(t,refs) in ways.items():
        kind=category(t);key="way/"+k
        if not kind or key in used:continue
        coords=[nodes[n] for n in refs if n in nodes]
        if len(coords)>=2:candidates.append((key,t,LineString(coords),kind))
    for k,t in node_tags.items():
        kind=category(t)
        if kind=="bicycle rack" and k in replaced_racks:continue
        if kind:candidates.append(("node/"+k,t,Point(nodes[k]),kind))
    if park_paths is not None and not park_paths.is_empty and clearance:
        table_sites=STRtree([s for _,_,s,k in candidates if k=="picnic table"])
        grills=STRtree([Point(nodes[k]) for k,t in node_tags.items()
                        if k in nodes and t.get("amenity")=="bbq" and t.get("access") not in ("no","private")])
        for k,t,p in polygons:
            if not picnic_tables.public_site(t) or len(table_sites.query(p.buffer(2),predicate="intersects")):
                continue
            ids=grills.query(p,predicate="covers")
            if len(ids):
                key=("way/" if k in ways and ways[k][0] is t else "relation/")+k
                candidates.append((key,dict(t,_picnic_grills=grills.geometries[ids]),p,"picnic table"))
    covered_parking=STRtree([p for _,t,p in polygons if t.get("amenity")=="parking"
        and t.get("parking","surface")=="surface" and t.get("covered")=="yes"])
    stall_tree=None
    # Resolve park roof ownership before covered furniture decisions. Prefer
    # exact bus stop nodes within the remaining fixture pass.
    candidates.sort(key=lambda row: (0 if row[3] in park_roof_types else
                                     1 if row[3]=="bus stop" and row[0].startswith("node/") else 2))
    other_roofs=[s for _,_,s,k in candidates if k in ("shelter","canopy")]
    accepted_park_roofs=[]
    fountain_areas=STRtree([s for _,_,s,k in candidates if k=="fountain"
                            and s.geom_type=="Polygon" and s.is_valid and not s.is_empty])
    landmark_fountains=[s for _,t,s,k in candidates if k=="fountain" and t.get("wikidata")=="Q17510112"]
    fountain_protected=[road_area,water,landmark_mask,park_paths]
    if clearance:
        fountain_protected.extend((clearance.protected,clearance.sidewalks))
    fountain_solid_index=None
    fountain_solid_count=0
    explicit_roofs=None
    mapped_benches=STRtree([s for _,_,s,k in candidates if k=="bench"])
    # Some mapped statues stand on a U-shaped wall describing three faces of
    # their pedestal. A ground-level figure would be hidden behind that wall.
    plinths=[];heights=[]
    for tags,refs in ways.values():
        if tags.get("barrier") not in ("wall","retaining_wall") or not tags.get("height"):continue
        coords=[nodes[n] for n in refs if n in nodes]
        if len(coords)<3:continue
        outline=Polygon(coords);boundary=LineString(coords)
        if not outline.is_valid or not 1<outline.area<32 or boundary.length<outline.length*.58:continue
        plinths.append(outline);heights.append(number(tags["height"],0))
    plinth_tree=STRtree(plinths);built_plinths=set()
    area=play.buffer(12)

    def fountain_clear(footprint):
        nonlocal fountain_solid_index, fountain_solid_count
        if (not area.covers(footprint) or len(solid_tree.query(footprint,predicate="intersects"))
                or any(s is not None and footprint.intersects(s) for s in fountain_protected)):
            return False
        if fountain_solid_index is None:
            fountain_solid_count=len(nav)
            fountain_solid_index=STRtree(nav)
        return (not len(fountain_solid_index.query(footprint,predicate="intersects"))
                and not any(footprint.intersects(s) for s in nav[fountain_solid_count:])
                and not (clearance and any(footprint.intersects(s) for s in clearance.occupied)))

    picnic_solid_index=None
    picnic_solid_count=0
    def picnic_clear(outline):
        nonlocal picnic_solid_index,picnic_solid_count
        if (not area.covers(outline) or len(solid_tree.query(outline,predicate="intersects"))
                or any(mask is not None and mask.intersects(outline) for mask in (road_area,water,landmark_mask))
                or clearance and (clearance.protected.intersects(outline)
                                  or any(outline.intersects(s) for s in clearance.occupied))):
            return False
        if picnic_solid_index is None:
            picnic_solid_count=len(nav)
            picnic_solid_index=STRtree(nav)
        return (not len(picnic_solid_index.query(outline,predicate="intersects"))
                and not any(outline.intersects(s) for s in nav[picnic_solid_count:]))

    for key,t,shape,kind in candidates:
        if explicit_roofs is None and kind not in park_roof_types:
            explicit_roofs=STRtree([*other_roofs,*accepted_park_roofs])
        role=roof_role(key,t,shape) if kind in roof_types else None
        if role=="suppress":
            continue
        fuel_roof=(kind=="canopy" and shape.geom_type=="Polygon" and (mapped_fuel_canopy(t) or role=="stock"))
        inferred_table="_picnic_grills" in t
        q=shape.representative_point()
        if inferred_table:
            pose=picnic_tables.infer_pose(shape,t["_picnic_grills"],play,park_paths,ground,picnic_clear)
            if pose is None:continue
            q,_=pose
        if not area.covers(q) or (landmark_mask is not None and landmark_mask.covers(q)):continue
        label=t.get("name",""); name=label.lower()
        # An unidentified artwork has no documented silhouette.
        if kind=="sculpture" and not label:continue
        if kind=="fountain" and t.get("wikidata")!="Q17510112":
            # The outline owns duplicate point records even if its model is blocked.
            if shape.geom_type=="Point" and len(fountain_areas.query(q,predicate="covered_by")):
                continue
            if shape.geom_type=="Polygon" and any(shape.covers(s.representative_point()) for s in landmark_fountains):
                continue
        wall=kind in ("mural","plaque","relief","fence marker") and len(solid_tree.geometries)>0
        enclosed=solid_tree.query(q,predicate="intersects")
        if len(enclosed) and not wall:continue
        if not len(road_tree.geometries):
            towards=q
        else:
            street=road_tree.geometries[road_tree.nearest(q)]
            towards=street.interpolate(street.project(q))
        if kind=="bus stop" and road_area.contains(q):
            edge=nearest_points(q,road_area.boundary)[1]
            vx,vz=edge.x-towards.x,edge.y-towards.y;mag=math.hypot(vx,vz)
            if mag>.01:q=Point(edge.x+vx/mag*.57,edge.y+vz/mag*.57)
        if wall and len(solid_tree.geometries):
            building=solid_tree.geometries[solid_tree.nearest(q)];surface=nearest_points(q,building.boundary)[1]
            if surface.distance(q)<6:
                if q.distance(surface)<.1 or building.covers(q):
                    best=min((LineString([a,b]) for a,b in zip(building.exterior.coords,list(building.exterior.coords)[1:])),key=lambda seg:seg.distance(surface)+seg.distance(towards)*.012)
                    a,b=best.coords;dx,dz=b[0]-a[0],b[1]-a[1];m=math.hypot(dx,dz);nx,nz=dz/m,-dx/m
                    if building.contains(Point(surface.x+nx*.12,surface.y+nz*.12)):nx,nz=-nx,-nz
                else:
                    dx,dz=q.x-surface.x,q.y-surface.y;m=math.hypot(dx,dz);nx,nz=dx/m,dz/m
                q=Point(surface.x+nx*.09,surface.y+nz*.09)
            else:wall=False
        if not wall:
            dx,dz=towards.x-q.x,towards.y-q.y;m=math.hypot(dx,dz)
            nx,nz=(dx/m,dz/m) if m>.1 else (0,1)
            if kind=="bench" and m>.1:
                at=street.project(q)
                a=street.interpolate(max(0,at-2));b=street.interpolate(min(street.length,at+2))
                tx,tz=b.x-a.x,b.y-a.y;length=math.hypot(tx,tz)
                if length>.05:
                    side=1 if tz*nx-tx*nz>=0 else -1
                    nx,nz=side*tz/length,-side*tx/length
        toward_road=(nx,nz)
        in_park=bool(len(park_areas.query(q,predicate="within")))
        if in_park and kind=="bench" and len(sights.geometries):
            feature=sights.geometries[sights.nearest(q)]
            target=nearest_points(q,feature)[1]
            dist=q.distance(target)
            if 1.<dist<45:nx,nz=(target.x-q.x)/dist,(target.y-q.y)/dist
        park_fitting=park_paths is not None and in_park and kind in ("bench","picnic table","trail sign","litter bin","drinking fountain")
        if park_fitting and not inferred_table:
            radius={"bench":.84,"picnic table":1.35,"trail sign":.23,"litter bin":.36,"drinking fountain":.55}[kind]
            if park_paths.distance(q)<radius:
                near=nearest_points(q,park_paths.boundary)[1]
                vx,vz=(near.x-q.x,near.y-q.y) if park_paths.covers(q) else (q.x-near.x,q.y-near.y)
                dist=math.hypot(vx,vz)
                if dist>.005:
                    moved=Point(near.x+vx/dist*(radius+.12),near.y+vz/dist*(radius+.12))
                    if not park_paths.intersects(moved.buffer(radius)) and moved.distance(q)<3 and not road_area.intersects(moved.buffer(radius)) and not len(solid_tree.query(moved.buffer(radius),predicate="intersects")):q=moved
        if kind=="bus stop" and any(shape.distance(p)<3.5 or p.distance(q)<1.2 for p in pinned[kind]) and not key.startswith("node/"):continue
        if kind in roof_types and any(p.distance(q)<1 for p in pinned["roof"]):continue
        if kind=="bus stop" and len(solid_tree.query(q,predicate="intersects")):continue
        if kind=="mural" and not wall:continue
        lift=0
        if kind in ("statue","bust","sculpture","monument"):
            ids=plinth_tree.query(q,predicate="within")
            if len(ids):
                index=min(ids,key=lambda i:plinths[i].area)
                lift=max(0,min(4,heights[index]))
                if lift>.16 and index not in built_plinths:
                    solid("Memorial plinths",plinths[index],.12,lift+.025,stone,0,pale)
                    built_plinths.add(index)
        width,depth=3.45,1.48
        if shape.geom_type=="Polygon":
            rect=list(shape.minimum_rotated_rectangle.exterior.coords)
            a,b=max(zip(rect,rect[1:]),key=lambda v:math.dist(*v));width=math.dist(a,b);depth=shape.minimum_rotated_rectangle.area/max(.01,width)
            if kind in roof_types or kind in ("newsstand","ticket kiosk","substation","memorial wall","pavement plaque","planter","picnic table"):
                normal=((b[1]-a[1])/width,(a[0]-b[0])/width)
                if normal[0]*nx+normal[1]*nz<0:normal=(-normal[0],-normal[1])
                nx,nz=normal
        if shape.geom_type=="LineString" and kind in ("memorial wall","cemetery gate"):
            a,b=shape.coords[0],shape.coords[-1];length=math.dist(a,b)
            if length>.01:
                nx,nz=(b[1]-a[1])/length,(a[0]-b[0])/length
                q=shape.interpolate(.5,normalized=True);width,depth=length,.32
        width=max(.24,min(30,width));depth=max(.16,min(20,depth))
        bearing_tag=t.get("traffic_sign:direction",t.get("direction",""))
        if kind in ("parking sign","school flasher") and len(road_tree.geometries):
            # Sign face follows the approach; fitting and sidewalk clearance still follow the kerb.
            distance=street.project(q)
            a,b=(street.interpolate(min(street.length,max(0.,distance+d))) for d in (-1.,1.))
            length=a.distance(b)
            if length>.05:
                tx,tz=(b.x-a.x)/length,(b.y-a.y)/length
                reverse=tz*nx-tx*nz>0
                if bearing_tag.casefold() in ("forward","backward"):
                    reverse=bearing_tag.casefold()=="backward"
                nx,nz=(tx,tz) if reverse else (-tx,-tz)
        if kind!="cemetery gate" and (kind in ("bench","statue","sculpture","bus stop") or kind in civic_clearance) and bearing_tag:
            try:
                compass="N NNE NE ENE E ESE SE SSE S SSW SW WSW W WNW NW NNW".split()
                value=bearing_tag.strip().upper()
                bearing=math.radians(compass.index(value)*22.5 if value in compass else float(value))
                if math.isfinite(bearing):nx,nz=math.sin(bearing),math.cos(bearing)
            except ValueError:pass
        if inferred_table:
            nx,nz=pose[1]
            in_park=True
        # Store index ranges so individual furnishings can leave their shared render/collision tile.
        ranges={}
        park_roof=None
        fountain_footprint=None
        faces=[];parts_to_emit=[]
        nav_start=len(nav);label_start=len(labels)
        def world(v):
            x,y,z=v;return (q.x+nz*x+nx*z,y+lift,q.y-nx*x+nz*z)
        def polygon(points,col,normal,solid=False,mode=0,source_uv=None):
            points=[world(p) for p in points];a,b,c=points[:3]
            u=[b[i]-a[i] for i in range(3)];v=[c[i]-a[i] for i in range(3)]
            cross=(u[1]*v[2]-u[2]*v[1],u[2]*v[0]-u[0]*v[2],u[0]*v[1]-u[1]*v[0])
            ox,oy,oz=normal;out=(nz*ox+nx*oz,oy,-nx*ox+nz*oz)
            inds=[i for k in range(1,len(points)-1) for i in (0,k,k+1)]
            if sum(cross[i]*out[i] for i in range(3))<0:inds=[i for k in range(1,len(points)-1) for i in (0,k+1,k)]
            # Per tile, batch all fixed props into one solid and one detail mesh.
            # Unique asset names keep both parts intact in the Unity importer.
            layer="Street furniture bodies" if solid else "Street furniture details"
            if mode==18 and col not in (bronze,metal):mode=19
            elif mode==0 and col in (bronze,metal):mode=17
            faces.append((layer,solid,points,col,mode,inds,source_uv))
        def mapped_slab(outline, bottom, top, roof, trim):
            def local(at,y):
                x,z=at[0]-q.x,at[1]-q.y
                # A stock fuel roof is level at its mapped height; the common
                # street-object face writer adds terrain at every vertex.
                if fuel_roof:
                    y+=ground.height(q.x,q.y)-ground.height(*at)
                return nz*x-nx*z,y,nx*x+nz*z
            cap=constrained_delaunay_triangles(outline)
            if cap.is_empty:
                return False
            for tri in cap.geoms:
                pts=list(tri.exterior.coords)[:3]
                polygon([local(v,top) for v in pts],roof,(0,1,0),True)
                polygon([local(v,bottom) for v in pts],trim,(0,-1,0),True)
            boundary=orient(outline)
            for edge in (boundary.exterior,*boundary.interiors):
                for a,b in zip(edge.coords,list(edge.coords)[1:]):
                    u,_,v=local(a,0)
                    x,_,z=local(b,0)
                    polygon([local(a,bottom),local(b,bottom),local(b,top),local(a,top)],
                            trim,(z-v,0,u-x))
            return True
        def box(x,y,z,w,h,d,col=metal,solid=False):
            lo=[x-w/2,y-h/2,z-d/2];hi=[x+w/2,y+h/2,z+d/2]
            for axis in range(3):
                j=(axis+1)%3;k=(axis+2)%3
                for side in (0,1):
                    norm=[0,0,0];norm[axis]=side*2-1;pts=[]
                    for sj,sk in ((0,0),(1,0),(1,1),(0,1)):
                        v=list(lo);v[axis]=(lo,hi)[side][axis];v[j]=(lo,hi)[sj][j];v[k]=(lo,hi)[sk][k];pts.append(v)
                    polygon(pts,col,norm,solid)
        def tube(a,b,r,col=metal,end=None,solid=False,sides=8):
            start=np.asarray(a,float);stop=np.asarray(b,float);axis=stop-start;axis/=np.linalg.norm(axis)
            u=np.cross(axis,[1,0,0] if abs(axis[0])<.8 else [0,1,0]);u/=np.linalg.norm(u);v=np.cross(axis,u)
            rings=[u*math.cos(i*math.tau/sides)+v*math.sin(i*math.tau/sides) for i in range(sides)]
            rr=r if end is None else end
            for i,o in enumerate(rings):
                n=rings[(i+1)%sides];polygon([start+r*o,start+r*n,stop+rr*n,stop+rr*o],col,o+n,solid,18 if sides>=8 else 0)
            polygon([stop+rr*o for o in rings],col,axis,solid)
        def ball(x,y,z,rx,ry,rz,col,solid=False):
            for row in range(5):
                lo=-1.48+row*2.96/5;hi=lo+2.96/5
                for i in range(10):
                    a=i*math.tau/10;b=a+math.tau/10
                    pts=[(x+rx*math.cos(u)*math.cos(v),y+ry*math.sin(u),z+rz*math.cos(u)*math.sin(v)) for u,v in ((lo,a),(lo,b),(hi,b),(hi,a))]
                    polygon(pts,col,((pts[0][0]-x)/rx,(pts[0][1]-y)/ry,(pts[0][2]-z)/rz),solid,18)
        def obstacle(w,d,x=0,z=0):
            pt=[world((i,0,j)) for i,j in ((x-w/2,z-d/2),(x+w/2,z-d/2),(x+w/2,z+d/2),(x-w/2,z+d/2))]
            nav.append(Polygon([(v[0],v[2]) for v in pt]))
        def sign(text,sub,x,y,z,w,h,style):
            wx,wy,wz=world((x,y,z));labels.append((dict(x=wx,y=ground.height(wx,wz)+wy,z=wz,nx=nx,nz=nz,w=w,h=h),text,sub,style))
        def bench(x=0,z=0,w=1.65):
            box(x,.555,z,w,.095,.45,wood,True);box(x,.87,z-.20,w,.25,.066,wood)
            for dx in (-w*.34,w*.34):
                box(x+dx,.35,z,.085,.41,.32,metal,True);box(x+dx,.67,z-.21,.059,.64,.06)
            for dz in (-.12,0,.12):box(x,.606,z+dz,w-.015,.011,.014,(75,61,48))
            obstacle(w,.5,x,z)
        if kind in CIVIC_FITTINGS:
            if kind=="fire hydrant" and reviewed_hydrant and t.get("fire_hydrant:type","pillar")=="pillar" and t.get("colour") in (None,"red"):
                donor_id,triangles=reviewed_hydrant
                vertices=[v for _,triangle in triangles for v in triangle]
                accepted_donor=bool(vertices) and all(abs(x)<=.27 and -.015<=y<=.95 and abs(z)<=.30
                    for x,y,z,*_ in vertices)
                if accepted_donor:
                    colors={"shopframe":(106,104,94),"weathertrim":(153,58,49)}
                    for finish,triangle in triangles:
                        a,b,c=(v[:3] for v in triangle)
                        ab=np.subtract(b,a);ac=np.subtract(c,a)
                        polygon([a,b,c],colors[finish],np.cross(ab,ac),True,17,
                                source_uv=[v[3:5] for v in triangle])
                    obstacle(.54,.60)
                    ranges["townFixtureGeometry"]={"id":donor_id,"shapeEvidence":"reviewed mapped pillar hydrant"}
            if not faces:
                emit_civic_fixture(kind,t,shape,width,box,tube,polygon,obstacle,sign,number)
            if not faces:
                del labels[label_start:];del nav[nav_start:]
                continue
        elif kind in ("bottle filler","dog waste station"):
            if not emit_park_fixture(kind,box,tube,obstacle):
                continue
        elif kind=="subway entrance":
            # A station exit is a surface wayfinding feature. Keep the stair
            # approach clear and put the post on its edge.
            u=1.05;nav_width=.16
            tube((u,.14,0),(u,3.15,0),.064,metal,solid=True)
            london=label in tube_stations and label
            if london:
                for j in range(30):
                    a=j*math.tau/30;b=(j+1)*math.tau/30
                    pts=[(u+r*math.cos(v),3.04+r*math.sin(v),.075) for r,v in ((.46,a),(.46,b),(.32,b),(.32,a))]
                    for n in (-1,1):polygon(pts,(193,46,48),(0,0,n))
                box(u,3.04,.086,1.03,.22,.07,(34,58,100))
                sign("UNDERGROUND","",u,3.04,.131,1.01,.20,"underground")
            else:
                box(u,3.05,0,.82,.50,.12,(54,74,78));sign((t.get("ref","")+" "+(t.get("name:ja") or label)).strip() or "METRO","",u,3.05,.075,.78,.47,"metro")
            obstacle(nav_width,nav_width,u,0)
        if kind in ("telephone kiosk","telephone booth"):
            enclosed=kind=="telephone booth"
            tone=(153,48,46) if enclosed and tube_stations else (56,79,84)
            box(0,.21,0,.85,.14,.72,metal,True)
            box(0,1.22,-.31,.78,1.91,.08,tone,True)
            for x in (-.39,.39):
                box(x,1.27,.24,.065,2.03,.065,tone,True)
                if enclosed:
                    for y in (.59,.93,1.27,1.61):box(x,y,0,.055,.035,.59,tone)
            box(0,2.26,0,.89,.19,.76,tone,True)
            box(0,1.38,-.18,.46,.65,.21,pale)
            box(-.13,1.4,-.045,.075,.28,.07,metal)
            sign("TELEPHONE","",0,2.26,.387,.67,.13,"transit");obstacle(.86,.76)
        if kind=="ticket kiosk":
            w,d=width,depth
            frame=(88,82,72);clad=(170,162,141)
            box(0,1.36,0,w,2.46,d,clad,True)
            box(0,2.70,0,w+.14,.19,d+.14,frame,True)
            box(0,1.60,d*.5+.02,w*.83,.96,.04,(59,78,80))
            box(0,1.11,d*.5+.07,w*.87,.09,.19,frame)
            if label:sign(label,"",0,2.29,d*.5+.041,min(w*.9,3.1),.36,"ticket")
            obstacle(w,d)
        if kind=="newsstand":
            w,d=width,depth
            station_gray=(128,144,147)
            box(0,1.39,0,w,2.54,d,station_gray,True)
            box(0,2.78,0,w+.22,.19,d+.25,(170,182,181),True)
            front=d*.5
            box(0,1.65,front+.015,w*.88,1.20,.036,(44,57,58))
            box(0,1.05,front+.09,w*.93,.09,.24,(160,170,168))
            if t.get("was:shop")=="newsagent":
                for j in range(9):box(0,1.13+j*.125,front+.035,w*.86,.11,.05,station_gray)
            else:
                for j in range(7):
                    x=(j-3)*w*.109
                    ink=((183,147,100),(132,77,65),(167,175,161),(108,132,147))[j%4]
                    box(x,1.29,front+.045,w*.09,.35,.06,ink)
                    box(x,1.41,front+.079,w*.073,.042,.012,(219,216,197))
            obstacle(w,d)
        if kind=="bus stop":
            box(0,1.56,0,.075,2.87,.075,metal,True);box(0,2.54,.074,.48,.65,.055,pale)
            sign("BUS",t.get("local_ref") or t.get("ref",""),0,2.54,.108,.47,.635,"transit")
            box(0,1.48,.075,.27,.43,.07,pale);sign("TIMETABLE","",0,1.48,.12,.26,.41,"schedule");obstacle(.14,.14)
        attached_roof=kind=="bus stop" and (t.get("shelter")=="yes" or t.get("amenity")=="shelter") and not len(explicit_roofs.query(q.buffer(4),predicate="intersects"))
        if site_parts and (kind in ("bleachers","dugout") or attached_roof):
            part="boarding_shelter" if attached_roof else kind
            axis=(-nz,nx);center=q
            if attached_roof:center=Point(q.x-nx*1.05,q.y-nz*1.05)
            elif len(sights.geometries):
                field=sights.geometries[sights.nearest(q)].centroid
                dist=field.distance(q)
                if dist>1:axis=(-(field.y-q.y)/dist,(field.x-q.x)/dist)
            scale=(min(2,max(.65,width/(5.2 if part=="dugout" else 3.26))),1,1) if shape.geom_type=="Polygon" else (1,1,1)
            positions=[center] if not attached_roof else [Point(q.x-nx*d,q.y-nz*d) for d in (1.35,2.3,3.25)]
            for center in positions:
                outline=site_parts.footprint(part,center.coords[0],axis,scale)
                if not play.covers(outline) or (clearance.protected if clearance else road_area).intersects(outline) or len(solid_tree.query(outline,predicate="intersects")):continue
                if park_paths is not None and park_paths.intersects(outline):continue
                if attached_roof and (t.get("bench")=="no" or len(mapped_benches.query(outline.buffer(.5),predicate="intersects"))):continue
                parts_to_emit.append((part,center.coords[0],axis,scale,key,"mapped "+kind+"; open side faces boarding or activity area",[center.x+axis[1]*1.8,center.y-axis[0]*1.8]))
                if attached_roof or kind=="dugout":
                    bench_line=LineString([(center.x-axis[0]*1.70*scale[0],center.y-axis[1]*1.70*scale[0]),(center.x+axis[0]*1.70*scale[0],center.y+axis[1]*1.70*scale[0])])
                    nav.append(bench_line.buffer(.24,cap_style="flat"))
                else:nav.append(outline)
                break
        elif fuel_roof:
            if not area.covers(shape):
                continue
            q=shape.centroid
            bottom,top=fallback_canopy_levels(t,default=4.4)
            if not mapped_slab(shape,bottom,top,(83,94,92),(168,177,172)):
                continue
            keepout=(clearance.protected if clearance else road_area).intersection(shape)
            if park_paths is not None:
                keepout=keepout.union(park_paths.intersection(shape))
            for x in (-width*.38,width*.38):
                for z in (-depth*.34,depth*.34):
                    wx,_,wz=world((x,0,z))
                    foot=shelter_foot((wx,wz),.15,(nx,nz))
                    post_top=ground.height(q.x,q.y)+bottom-ground.height(wx,wz)
                    if (post_top>.30 and shape.covers(foot) and not keepout.intersects(foot)
                            and not len(solid_tree.query(foot,predicate="intersects"))):
                        box(x,(post_top+.10)/2,z,.15,post_top-.10,.15,metal,True)
                        nav.append(foot)
            ranges["profile"]="stock mapped fuel canopy"
        elif (kind=="canopy" and shape.geom_type=="Polygon" and t.get("power")=="generator"
              and (t.get("generator:method")=="photovoltaic" or t.get("generator:type")=="solar_photovoltaic_panel")
              and len(covered_parking.query(shape,predicate="covered_by"))):
            from shapely import get_coordinates,union_all
            from solar_carports import emit as emit_solar_carport
            # Covered service aisles pass under this roof. Public streets and buildings
            # still exclude an overhead installation, and every road excludes its posts.
            if not area.covers(shape) or len(solid_tree.query(shape,predicate="intersects")):
                continue
            if any(tags.get("highway")!="service" and line.distance(shape)<width*.5
                   for _,tags,line,width,_ in (roads[i] for i in road_tree.query(shape.buffer(32)))):
                continue
            if stall_tree is None:
                from parking_sites import rect as parking_rectangle
                stalls=[]
                for stall in (parking or {}).get("stalls",()):
                    yaw=math.radians(stall["yaw"])
                    stalls.append(parking_rectangle((stall["x"],stall["z"]),(math.sin(yaw),math.cos(yaw)),
                                                   stall["width"],stall["length"]))
                stall_tree=STRtree(stalls)
            blocked=[road_area.intersection(shape),*(stall_tree.geometries[i] for i in stall_tree.query(shape))]
            if clearance:
                blocked.extend(s for s in clearance.occupied if s.intersects(shape))
                blocked.extend((clearance.protected.intersection(shape),clearance.sidewalks.intersection(shape)))
            if park_paths is not None:blocked.append(park_paths.intersection(shape))
            def local_abs(p):
                x,y,z=p
                return ((x-q.x)*nz-(z-q.y)*nx,y-ground.height(x,z),(x-q.x)*nx+(z-q.y)*nz)
            def solar_face(pts,col,normal,coll):
                x,y,z=normal
                polygon([local_abs(v) for v in pts],col,(x*nz-z*nx,y,x*nx+z*nz),coll)
            def solar_member(a,b,r,coll):
                tube(local_abs(a),local_abs(b),r,(99,108,111),solid=coll,sides=4)
            grade=ground.height(q.x,q.y)
            thickness=.16
            top=number(t.get("height"),None) if t.get("height") else None
            bottom=number(t.get("min_height"),None) if t.get("min_height") else None
            crest=max((ground.height(x,z) for x,z in get_coordinates(ground.patches(shape))),default=grade)
            if bottom is None:bottom=top-thickness if top is not None else crest-grade+3.8
            if top is not None:thickness=top-bottom
            # Allow for the underside rafter and raised parking surface at the highest point.
            if (grade+bottom-crest<3 or not .04<=thickness<=1 or not emit_solar_carport(
                    shape,union_all(blocked),ground.height,grade+bottom,thickness,solar_face,solar_member,nav)):
                continue
            if clearance:clearance.occupied.extend(nav[nav_start:])
            ranges["profile"]="photovoltaic parking canopy"
        elif kind in park_roof_types:
            if not at_grade_shelter(t):
                continue
            if shape.geom_type=="Point":
                width,depth=(4.4,4.4) if kind=="gazebo" else (6.0,4.0)
            elif shape.geom_type=="Polygon":
                # A hole or recess can put the interior point near one end.
                q=shape.minimum_rotated_rectangle.centroid
            ring=shelter_ring(kind,width,depth)
            eaves=Polygon([(x,z) for x,_,z in [world((u,0,v)) for u,v in ring]])
            keepout=clearance.protected if clearance else road_area
            posts=[(x*.84,z*.84) for i,(x,z) in enumerate(ring) if kind!="gazebo" or width>10 or i%2==0]
            post_width=max(.13,min(.28,width*.016))
            hints=[(x,z) for x,_,z in [world((u,0,v)) for u,v in posts]]
            peak=min(9,max(2.9,number(t.get("height"),3.65 if kind=="gazebo" else 3.9)))
            eave=max(2.35,peak-min(1.25,max(.6,depth*.24)))
            roof=(86,103,93)
            exact=shape if shape.geom_type=="Polygon" else eaves
            locality=exact.union(eaves).envelope.buffer(.5)
            overhead_traffic=road_area
            if clearance:
                overhead_traffic=road_area.intersection(locality).union(clearance.traffic.intersection(locality))
            support_keepout=keepout.intersection(locality)
            if park_paths is not None:
                support_keepout=support_keepout.union(park_paths.intersection(locality))
            heading=(nx,nz)
            if (t.get("roof:shape")!="flat" and exact.buffer(.25).covers(eaves)
                    and not keepout.intersects(eaves)
                    and shelter_overhead_clear(eaves,area,overhead_traffic,solid_tree)
                    and all(not support_keepout.intersects(shelter_foot(at,post_width,heading)) for at in hints)):
                roof_edges=[(x,eave,z) for x,z in ring]
                ridge=[(x*.60,peak,0) for x,_ in ring] if kind=="picnic shelter" else [(0,peak,0)]*len(ring)
                for i,a in enumerate(roof_edges):
                    j=(i+1)%len(ring);b=roof_edges[j]
                    top=[ridge[j],ridge[i]] if ridge[j]!=ridge[i] else [ridge[i]]
                    polygon([a,b,*top],roof,(0,1,0),True)
                    polygon([(a[0],eave-.13,a[2]),(b[0],eave-.13,b[2]),b,a],pale,
                            ((a[0]+b[0])*.5,0,(a[2]+b[2])*.5))
                ranges["profile"]="octagonal open shelter" if kind=="gazebo" else "gabled open pavilion"
                park_roof=eaves
            else:
                # The mapped shelter still owns an open footprint when the
                # higher-detail pose fails. Fit the canopy and clear the path.
                if not shelter_overhead_clear(exact,area,overhead_traffic,solid_tree):
                    continue
                fitted=fallback_shelter_supports(exact,hints,post_width,heading,support_keepout)
                if not fitted:
                    continue
                def local(at,y):
                    x,z=at[0]-q.x,at[1]-q.y
                    return nz*x-nx*z,y,nx*x+nz*z
                if not mapped_slab(exact,eave,eave+.16,roof,pale):
                    continue
                posts=[(u,v) for u,_,v in (local(at,0) for at in fitted)]
                ranges["profile"]="mapped open canopy fallback"
                park_roof=exact
            for x,z in posts:
                box(x,(eave+.10)*.5,z,post_width,eave-.10,post_width,wood,True)
                wx,_,wz=world((x,0,z))
                nav.append(shelter_foot((wx,wz),post_width,heading))
        elif kind in roof_types or attached_roof:
            if kind=="bus stop":width,depth=3.35,1.45
            z0=-1.0 if kind=="bus stop" else 0
            box(0,2.64,z0,width+.20,.15,depth+.22,(83,94,92),True);box(0,2.53,z0,width,.07,depth,(161,177,172))
            for x in (-width*.44,width*.44):
                for z in (z0-depth*.38,z0+depth*.38):
                    box(x,1.36,z,.068,2.46,.07,metal,True);obstacle(.12,.12,x,z)
            if kind=="shelter" or attached_roof:
                for y in (.78,1.48,2.22):box(0,y,z0-depth*.41,width*.9,.034,.05,metal,y==1.48)
                if t.get("bench")!="no" and not len(mapped_benches.query(shape.buffer(2),predicate="intersects")):bench(0,z0-depth*.22,min(2.5,width*.71))
        elif kind=="bus stop" and t.get("bench")=="yes" and not len(mapped_benches.query(q.buffer(4),predicate="intersects")) and not len(explicit_roofs.query(q.buffer(4),predicate="intersects")):
            bench(1.25,-.49)
        elif kind=="picnic table":
            material,top,frame=picnic_tables.finish(t)
            accessible=t.get("wheelchair")=="yes"
            heading=(nx,nz)
            table_foot=picnic_tables.footprint(q,heading,accessible)
            table_outline=table_foot.buffer(.10)
            if clearance and not inferred_table and clearance.protected.intersects(table_outline):
                shift=clearance.place(table_outline,q,heading,solid_tree,shape.geom_type=="Point")
                if shift is None:continue
                q=translate(q,*shift)
                table_foot=translate(table_foot,*shift)
                table_outline=translate(table_outline,*shift)
            if (not picnic_clear(table_outline) or park_paths is not None and park_paths.intersects(table_outline)
                    or not picnic_tables.ground_fit(table_foot,ground)):
                continue
            if accessible:
                clear_end=picnic_tables.accessible_end(q,heading)
                if not picnic_clear(clear_end) or not picnic_tables.ground_fit(clear_end,ground):
                    continue
            base=ground.height(q.x,q.y)
            def foot(x,z):
                return ground.height(*picnic_tables.on_plan(q,heading,x,z))-base-.04
            def picnic_face(points,col,normal,collides,mode,source_uv=None):
                relative=[]
                for x,y,z in points:
                    wx,wz=picnic_tables.on_plan(q,heading,x,z)
                    relative.append((x,y+base-ground.height(wx,wz),z))
                polygon(relative,col,normal,collides,mode,source_uv=source_uv)
            picnic_tables.emit(picnic_face,material,top,frame,accessible,foot)
            nav.append(table_foot)
            ranges["profile"]=material+" picnic table"
            ranges["placementEvidence"]="inferred from public picnic site, grill and path" if inferred_table else "mapped table"
            if accessible and clearance:
                table_outline=table_outline.union(clear_end)
        elif kind=="trail sign" and t.get("information")=="map" and site_parts:
            if clearance and clearance.protected.intersects(site_parts.footprint("trail_kiosk",q.coords[0],(-nz,nx),(1,1,1))):continue
            site_parts.put("trail_kiosk",q.coords[0],(-nz,nx),(1,1,1),key,"mapped trail information board; open side faces approach",walkable=True)
        elif kind=="trail sign":
            box(0,1.04,0,.12,1.84,.12,wood,True)
            box(.15,1.82,0,.70,.18,.09,wood)
            box(-.18,1.58,0,.67,.16,.09,wood)
            obstacle(.18,.18)
        elif kind=="play frame":
            for xx in (-.94,.94):
                for zz in (-.72,.72):tube((xx,.15,zz),(xx,2.25,0),.07,wood,solid=True)
            tube((-.99,2.25,0),(.99,2.25,0),.07,metal,solid=True)
            for xx in (-.24,.24):tube((xx,.60,0),(xx,2.22,0),.018,metal)
            box(0,.58,0,.56,.07,.32,wood,True)
            obstacle(2,1.5)
        elif kind=="bench":
            explicit_cover=t.get("covered")=="yes"
            compatible=(reviewed_bench and reviewed_bench_count<8 and in_park and key.startswith("node/")
                and t.get("material") in ("wood","painted_wood") and not label and t.get("backrest")!="no"
                and t.get("seats") in (None,"1","2") and t.get("covered")!="no")
            if compatible and not explicit_cover:
                roof_matches=explicit_roofs.query(q,predicate="within")
                park_matches=park_areas.query(q,predicate="within")
                compatible=bool(len(roof_matches) and len(park_matches))
            if compatible:
                asset_id,(bench_width,bench_depth,_),triangles=reviewed_bench
                for _,triangle in triangles:
                    points=[v[:3] for v in triangle]
                    a,b,c=points
                    u=[b[i]-a[i] for i in range(3)]
                    v=[c[i]-a[i] for i in range(3)]
                    normal=[u[(i+1)%3]*v[(i+2)%3]-u[(i+2)%3]*v[(i+1)%3] for i in range(3)]
                    polygon(points,wood,normal,True)
                obstacle(bench_width,bench_depth)
                ranges["catalogGeometry"]={"id":asset_id,"shapeEvidence":"inferred"}
            else:bench()
        elif kind=="mailbox":
            blue=(45,77,105)
            for dx in (-.21,.21):box(dx,.30,0,.09,.36,.34,blue,True)
            box(0,.83,0,.59,.78,.53,blue,True)
            tube((-.295,1.20,0),(.295,1.20,0),.265,blue,sides=12)
            box(0,1.10,.277,.43,.066,.025,metal);obstacle(.60,.55)
        elif kind=="recycling bin":
            box(0,.71,0,.77,1.12,.69,(65,106,84),True)
            box(0,1.29,0,.82,.09,.73,(67,86,80));box(0,1.345,0,.39,.015,.20,metal);obstacle(.77,.69)
        elif kind=="flagpole":
            height=max(2.5,min(40,number(t.get("height"),7.5)))
            tube((0,-.22,0),(0,.32,0),.18,stone,solid=True)
            tube((0,.31,0),(0,height,0),.067,pale,.034,True)
            ball(0,height+.04,0,.069,.069,.069,bronze);obstacle(.36,.36)
            flag_identity_at_pole=flag_identity(t)
            if flag_identity_at_pole:
                length=min(2.7,height*.26)
                projection=LineString([q,(q.x-nx*length,q.y-nz*length)]).buffer(.21)
                if not road_area.intersects(projection) and not len(solid_tree.query(projection,predicate="intersects")):
                    flag_cloth(polygon,flag_identity_at_pole,height)
        elif kind=="planter":
            w,d=(width,depth) if shape.geom_type=="Polygon" else (1.15,.75)
            box(0,.40,0,w,.54,d,stone,True);box(0,.68,0,w*.89,.035,d*.82,(76,67,51))
            ball(0,.76,0,w*.35,.24,d*.31,(88,111,72));obstacle(w,d)
        elif kind=="bicycle rack":
            for x in (-.52,.08,.68):
                for z in (-.36,.36):tube((x,.15,z),(x,.91,z),.032,solid=True)
                tube((x,.91,-.36),(x,.91,.36),.034,solid=True)
            obstacle(1.32,.8)
        elif kind in ("litter bin","notice column","street cabinet","substation"):
            if kind in ("street cabinet","substation"):
                w,h,d=(min(width,5),1.62,min(depth,3)) if kind=="substation" else (.67,1.03,.45)
                box(0,h/2+.14,0,w,h,d,(101,112,104),True)
                for y in (.48,.54,.6,.66):box(0,y,d/2+.008,w*.62,.014,.015,(55,66,59))
                obstacle(w,d)
            else:
                h,r=(2.25,.36) if kind=="notice column" else (.86,.265)
                tube((0,.15,0),(0,h+.14,0),r,metal,solid=True,sides=12)
                tube((0,h+.14,0),(0,h+.2,0),r*1.07,(102,108,99),sides=12);obstacle(r*2,r*2)
        elif kind=="drinking fountain":
            tone=(76,87,83)
            tube((0,.14,0),(0,.78,0),.14,tone,solid=True);ball(0,.77,0,.18,.14,.18,tone)
            tube((0,.81,0),(0,.9,0),.10,pale,.23);tube((.10,.9,0),(.10,.97,0),.025,metal)
            obstacle(.38,.38)
        elif kind=="fountain" and t.get("wikidata")=="Q17510112":
            # The cast-bronze stepped fountain supports the winged aluminium figure.
            bronze_f=(74,83,69);silver=(154,164,159)
            for j in range(4):
                tube((0,.13+j*.19,0),(0,.32+j*.19,0),3.05-j*.25,stone,solid=True,sides=24)
            for lo,hi,r,r2 in ((.89,1.14,1.8,1.7),(1.12,2.7,1.27,.82),(2.67,3.31,.84,1.74),
                                 (3.31,3.53,1.74,1.7),(3.52,4.48,.63,.37),(4.45,4.79,.38,.71)):
                tube((0,lo,0),(0,hi,0),r,bronze_f,r2,lo<3,sides=20)
            tube((0,4.75,0),(.11,5.6,.05),.12,silver,.18)
            tube((.11,5.6,.05),(-.45,5.25,-.48),.13,silver,.075)
            ball(.1,5.89,.12,.22,.42,.18,silver);ball(.1,6.34,.28,.17,.2,.17,silver)
            tube((.13,6.04,.18),(.41,5.99,.85),.09,silver,.056)
            tube((-.02,6.01,.19),(-.40,5.76,.62),.08,silver,.052)
            for side in (-1,1):
                wing=[(.1,6.03,.02),(side*1.04,6.99,-.57),(side*.83,6.24,-.72),(side*.27,5.84,-.23)]
                for direction in (-1,1):polygon(wing,silver,(0,0,direction))
            obstacle(5.4,5.4)
        elif kind=="fountain":
            if shape.geom_type=="Polygon" and shape.is_valid and shape.area>=2:
                inset=shape.buffer(-.29,join_style="mitre",mitre_limit=2)
                if inset.geom_type=="Polygon" and inset.area>=shape.area*.45:
                    if not fountain_clear(shape):
                        continue
                    if emit_fountain_basin(shape,inset,q,nx,nz,ground,polygon):
                        fountain_footprint=shape
                        ranges["profile"]="mapped basin"
            if not faces:
                radius=max(.80,min(6,width*.44 if shape.geom_type=="Polygon" else 1.18))
                tube((0,.14,0),(0,.48,0),radius,stone,solid=True,sides=20)
                tube((0,.48,0),(0,.49,0),radius*.91,(74,120,122),sides=20)
                tube((0,.48,0),(0,1.02,0),radius*.14,pale,radius*.09)
                tube((0,1.02,0),(0,1.09,0),radius*.13,pale,radius*.38)
                # The circular base is the model's widest surface. Use its actual
                # projected perimeter for both clearance and pedestrian exclusion.
                fountain_footprint=MultiPoint([(x,z) for _,coll,pts,_,_,_,_ in faces if coll
                                              for x,_,z in pts]).convex_hull
                if not fountain_clear(fountain_footprint):
                    continue
            nav.append(fountain_footprint)
        elif kind in ("mural","plaque","fence marker","relief"):
            w,h,y=(2.6,1.58,1.8) if kind=="mural" else (.72,.42,1.49)
            if not wall:
                box(0,.89,0,.09,1.45,.09,metal,True);obstacle(.12,.12)
            box(0,y,.012,w,h,.045,bronze);sign(label or kind.title(),"",0,y,.041,w*.98,h*.96,"mural" if kind=="mural" else "plaque")
        elif kind=="pavement plaque":
            tube((0,.154,0),(0,.17,0),min(2.5,width*.48),bronze,sides=20)
        elif kind=="memorial wall":
            box(0,.68,0,width,1.08,depth,stone,True);obstacle(width,depth)
            if label:sign(label,"",0,.83,depth*.5+.013,min(width*.9,2.8),.29,"plaque")
        elif kind in ("memorial column","stele","stone","bell","bust"):
            box(0,.24,0,1.10,.23,.98,stone,True)
            if kind=="memorial column":
                tube((0,.35,0),(0,2.28,0),.36,pale,.28,True,12);box(0,2.36,0,.79,.16,.79,pale)
            elif kind=="bell":
                box(0,.58,0,.92,.47,.87,stone,True)
                tube((0,.83,0),(0,1.08,0),.42,bronze,.28,True,16)
                tube((0,1.08,0),(0,1.45,0),.28,bronze,.18,True,16)
            elif kind=="bust":
                box(0,.83,0,.60,.96,.55,stone,True);ball(0,1.48,0,.34,.22,.20,bronze)
                ball(0,1.79,0,.16,.22,.15,bronze)
            else:
                top=1.6 if kind=="stele" else .87
                box(0,(.34+top)*.5,0,.80,top-.34,.43,stone,True)
                if label:sign(label,"",0,(.34+top)*.5,.23,.72,.25,"plaque")
            obstacle(1.10,.98)
        elif kind=="monument" and (t.get("memorial")=="obelisk" or t.get("monument")=="obelisk" or "obelisk" in name):
            measured=number(t.get("height"),0)
            height=min(85,max(1.5,measured)) if measured>0 else 8
            width=min(4,max(.78,height*.16))
            podium=width*1.55
            box(0,height*.043,0,podium,height*.086,podium,stone,True)
            box(0,height*.122,0,width*1.19,height*.072,width*1.19,stone,True)
            box(0,height*.171,0,width*1.30,height*.026,width*1.30,pale,True)
            # A four-sided shaft tapers to a distinct pyramidion.
            tube((0,height*.184,0),(0,height*.915,0),width*.65,pale,width*.41,True,4)
            tube((0,height*.915,0),(0,height,0),width*.41,pale,.008,True,4)
            obstacle(podium,podium)
            if label:sign(label,"",0,height*.126,width*.603,min(width,.95),.17,"plaque")
            ranges["profile"]="obelisk"
            ranges["heightMetres"]=round(height,2)
            ranges["heightSource"]="mapped height" if measured>0 else "inferred obelisk proportions"
        elif kind in ("statue","sculpture","monument"):
            animal="bull" in name or "calf" in name or "dog" in name or "grayhound" in name
            person=kind=="statue" or "fearless girl" in name or "washington" in name
            custom_house=key in ("way/1190058224","way/1190058228","way/1190058230","way/1190058239")
            finish={"marble":(203,196,181),"limestone":stone,"granite":stone,"cast_iron":(72,75,72),"metal":metal}.get(t.get("material"),bronze)
            base=.20 if "charging bull" in name else .68 if person else .43
            w=2.2 if custom_house else 1.88 if animal else 1.09
            d=4.6 if "charging bull" in name else 1.8 if custom_house else 1.3 if animal else .95
            box(0,.19,0,w+.19,.15,d+.18,stone,True);box(0,(base+.25)/2,0,w,abs(base-.25)+.04,d,stone,True)
            if animal:
                bovine="bull" in name or "calf" in name
                k=1.92 if "bull" in name else .78
                ball(0,base+.88*k,-.14*k,.39*k,.43*k,.81*k,finish,True)
                ball(0,base+1.02*k,.35*k,.43*k,.51*k,.49*k,finish,True)
                ball(0,base+.68*k,.84*k,.25*k,.28*k,.39*k,finish,True)
                ball(0,base+.57*k,1.12*k,.19*k,.15*k,.18*k,finish)
                for side in (-1,1):
                    for z in (-.58,.42):
                        knee=(side*.29*k,base+.37*k,(z-.10)*k)
                        foot=(side*.32*k,base+.055,(z+.19*side)*k)
                        tube((side*.25*k,base+.74*k,z*k),knee,.13*k,finish,.084*k)
                        tube(knee,foot,.085*k,finish,.055*k)
                        ball(foot[0],foot[1],foot[2]+.036*k,.096*k,.055*k,.11*k,finish)
                    ball(side*.21*k,base+.73*k,1.01*k,.034*k,.035*k,.033*k,metal)
                    ball(side*.24*k,base+.79*k,.75*k,.15*k,.057*k,.072*k,finish)
                    if bovine:
                        root_tip=(side*.40*k,base+.79*k,1.02*k)
                        tube((side*.14*k,base+.81*k,.93*k),root_tip,.077*k,finish,.052*k)
                        tube(root_tip,(side*.56*k,base+1.03*k,1.14*k),.054*k,finish,.008*k)
                tail=(.23*k,base+1.05*k,-1.12*k)
                tube((0,base+1.05*k,-.74*k),tail,.054*k,finish,.04*k)
                tube(tail,(.34*k,base+1.39*k,-1.12*k),.042*k,finish,.024*k)
            elif custom_house:
                box(0,base+.50,-.22,1.18,1.0,.92,finish,True)
                ball(0,base+1.71,-.16,.49,.72,.36,finish,True)
                ball(0,base+2.58,-.16,.25,.31,.23,finish)
                for side in (-1,1):
                    tube((side*.25,base+1.02,-.16),(side*.37,base+.97,.57),.26,finish,.22)
                    tube((side*.37,base+.97,.57),(side*.43,base+.12,.70),.22,finish,.13)
                    ball(side*.43,base+.12,.79,.16,.12,.23,finish)
                    tube((side*.38,base+2.13,-.17),(side*.58,base+1.60,.11),.15,finish,.12)
                    tube((side*.58,base+1.60,.11),(side*.39,base+1.43,.40),.12,finish,.09)
            elif person:
                for side in (-1,1):
                    tube((side*.125,base+.91,0),(side*.19,base+.09,side*.085),.118,finish,.074)
                    ball(side*.19,base+.07,side*.085+.07,.105,.078,.18,finish)
                    tube((side*.22,base+1.39,0),(side*.32,base+1.12,.075),.098,finish,.075)
                    tube((side*.32,base+1.12,.075),(side*.23,base+1.04,.18),.076,finish,.053)
                    ball(side*.22,base+1.015,.18,.063,.084,.048,finish)
                ball(0,base+1.16,0,.27,.39,.17,finish,True);tube((0,base+1.44,0),(0,base+1.55,0),.08,finish)
                if "washington" in name or "hanson" in name:tube((0,base+.69,-.049),(0,base+1.16,-.045),.26,finish,.18)
                ball(0,base+1.69,.015,.125,.17,.12,finish);ball(0,base+1.68,.130,.030,.048,.037,finish)
                ball(0,base+1.78,-.018,.13,.093,.125,finish)
            elif kind=="monument" or "monolith" in name or "spire" in name:
                tube((0,base,0),(0,base+1.94,0),.40,stone,.13,True,4)
            else:
                for i in range(16):
                    def bend(j):
                        a=j*math.tau/16;return (.70*math.cos(a),base+.92+.82*math.sin(a),.32*math.sin(2*a))
                    tube(bend(i),bend(i+1),.095,bronze,solid=True,sides=6)
            obstacle(w,d)
            if label and base>.38:sign(label,"",0,.36,d*.5+.01,min(w-.07,1.22),.18,"plaque")
        def placement():
            if kind=="picnic table":
                return 0.,0.,table_outline if clearance else None
            # Park roof checks distinguish overhead space from the support pads.
            if park_roof is not None:
                return 0.,0.,None
            if park_fitting and any(park_paths.intersects(p) for p in nav[nav_start:]):
                return None
            if not faces or not (kind in civic_clearance or clearance and kind in STREET_FITTINGS):
                return 0.,0.,None
            projected=[(x,z) for _,_,pts,_,_,_,_ in faces for x,y,z in pts]
            for panel,*_ in labels[label_start:]:
                for side in (-.5,.5):
                    projected.append((panel["x"]+nz*panel["w"]*side,panel["z"]-nx*panel["w"]*side))
            outline=MultiPoint(projected).convex_hull.buffer(.06)
            if kind=="cemetery gate":
                # The gate is open. Check both occupied sides without filling its mapped aperture.
                leaves=[MultiPoint([(x,z) for x,z in projected if ((x-q.x)*nz-(z-q.y)*nx)*side>0])
                        .convex_hull.buffer(.06) for side in (-1,1)]
                from shapely.ops import unary_union
                outline=unary_union(leaves)
            if kind in civic_clearance:
                protected=clearance.protected if clearance else road_area
                if (not area.covers(outline) or len(solid_tree.query(outline,predicate="intersects"))
                        or clearance and any(outline.intersects(s) for s in clearance.occupied)):
                    return None
                if kind=="cemetery gate":
                    if protected.intersects(outline) or clearance and clearance.sidewalks.intersects(outline):
                        return None
                    return 0.,0.,outline if clearance else None
                if not clearance:
                    return None if protected.intersects(outline) else (0.,0.,None)
            movable=shape.geom_type=="Point" and not attached_roof and kind!="flagpole"
            normal=toward_road if kind in civic_clearance else (nx,nz)
            shift=clearance.place(outline,q,normal,solid_tree,movable)
            if shift is None:
                return None
            dx,dz=shift
            if kind in civic_clearance:
                moved=translate(outline,dx,dz)
                if not area.covers(moved) or not walk_past(moved,normal,clearance,solid_tree):
                    return None
            if park_fitting and (dx or dz) and any(park_paths.intersects(translate(p,dx,dz)) for p in nav[nav_start:]):
                return None
            return dx,dz,translate(outline,dx,dz)

        accepted=placement()
        if "catalogGeometry" in ranges:
            eligible=accepted is not None
            if eligible and not explicit_cover:
                footprint=translate(nav[nav_start],accepted[0],accepted[1])
                eligible=(any(explicit_roofs.geometries[i].covers(footprint) for i in roof_matches)
                          and any(park_areas.geometries[i].covers(footprint) for i in park_matches))
            if not eligible:
                # Retry the ordinary bench from the original anchor. Only a
                # committed reviewed placement records provenance or uses the cap.
                del ranges["catalogGeometry"]
                faces.clear()
                del nav[nav_start:]
                bench()
                accepted=placement()
        if accepted is None:
            del labels[label_start:];del nav[nav_start:]
            continue
        dx,dz,outline=accepted
        if dx or dz:
            q=translate(q,dx,dz)
            faces=[(layer,coll,[(x+dx,y,z+dz) for x,y,z in pts],col,mode,inds,uv)
                   for layer,coll,pts,col,mode,inds,uv in faces]
            nav[nav_start:]=[translate(poly,dx,dz) for poly in nav[nav_start:]]
            for panel,*_ in labels[label_start:]:
                old=ground.height(panel["x"],panel["z"])
                panel["x"]+=dx;panel["z"]+=dz
                panel["y"]+=ground.height(panel["x"],panel["z"])-old
        if outline is not None:
            clearance.occupied.append(outline)
        elif clearance and fountain_footprint is not None:
            clearance.occupied.append(fountain_footprint)
        if kind=="flagpole" and not clearance and road_area.intersects(q.buffer(.25)):
            del nav[nav_start:];continue
        for part_args in parts_to_emit:site_parts.put(*part_args,walkable=True)
        for layer,coll,pts,col,mode,inds,uv in faces:
            batch=group(layer,q.coords[0],coll)
            span=ranges.setdefault("body" if coll else "detail",[len(batch[1]),0])
            face(batch,pts,uv if uv is not None else [(p[0],p[2]) for p in pts],col,mode,inds)
            span[1]+=len(inds)
        if park_roof is not None:
            accepted_park_roofs.append(park_roof)
            if clearance:
                clearance.occupied.extend(nav[nav_start:])
        if "catalogGeometry" in ranges:
            catalogue.include_object(ranges["catalogGeometry"]["id"])
            reviewed_bench_count+=1
        if "townFixtureGeometry" in ranges:
            catalogue.include_object(ranges["townFixtureGeometry"]["id"])
        pinned[kind].append(q);counts[kind]+=1
        if kind in roof_types:pinned["roof"].append(q)
        address=t.get("addr:full") or " ".join(t[k] for k in ("addr:housenumber","addr:street") if t.get(k))
        runtime_kind={"blue collection box":"mailbox","signal cabinet":"street cabinet",
                      "telecom pedestal":"street cabinet"}.get(kind,kind)
        if runtime_kind!=kind:
            ranges["profile"]=kind
        entries.append(dict(osm=key,kind=runtime_kind,park=in_park,nx=round(nx,4),nz=round(nz,4),name=label,address=address,x=round(q.x,2),z=round(q.y,2),
                            tile=f"[{math.floor(q.x/96)},{math.floor(q.y/96)}]",**ranges))
    print("Street objects:",dict(sorted(counts.items())))
    tw,th,cols=200,90,8;rows=max(1,math.ceil(len(labels)/cols));atlas=Image.new("RGB",(cols*tw,rows*th),"#333c3d")
    fonts={n:ImageFont.truetype(str(root/"Assets/Resources/Interface.ttf"),n) for n in range(8,40,2)}
    cjk_path=root/"Assets/Resources/NotoSansCJKjp-Regular.otf"
    cjk={n:ImageFont.truetype(str(cjk_path),n) for n in fonts} if cjk_path.exists() and any(any(ord(c)>0x2e80 for c in text) for _,text,_,_ in labels) else {}
    for i,(s,text,sub,style) in enumerate(labels):
        x,y=i%cols*tw,i//cols*th
        w=max(48,min(700,round(th*s["w"]/s["h"])))
        board=Image.new("RGB",(w,th),"#22577c" if style=="transit" else "#e4dfd1" if style=="schedule" else "#6e5840");d=ImageDraw.Draw(board)
        if style=="mural":
            # An original painted panel identifies a mapped mural without copying an artist's work.
            for j,col in enumerate(("#387b83","#c48a47","#944b46","#597354","#d0b293")):d.polygon([(j*w/4-w*.3,90),(j*w/4+8,0),(j*w/4+w*.3,0),(j*w/4-4,90)],fill=col)
            d.rectangle((0,62,w,90),fill="#314646")
        elif style=="transit":
            mid=w//2;d.rounded_rectangle((mid-20,8,mid+20,46),radius=6,fill="#f7f5e9");d.rectangle((mid-15,14,mid+15,30),fill="#32566a")
            for j in (mid-15,mid+8):
                d.rounded_rectangle((j,42,j+7,51),radius=2,fill="#f7f5e9");d.ellipse((j,35,j+5,40),fill="#32566a")
        elif style=="schedule":
            for j in range(5):d.line((5,32+j*9,w-5,32+j*9),fill="#718088",width=2)
        else:d.rectangle((3,3,w-4,86),outline="#b7a47c",width=2)
        if style in ("regulatory","school","accessible-parking"):
            d.rectangle((0,0,w,th),fill="#cecb52" if style=="school" else "#e4e2cf")
            d.rectangle((2,2,w-3,th-3),outline="#302f26",width=2)
        if style=="accessible-parking":
            mid=w/2
            d.rectangle((mid-19,14,mid+19,57),fill="#195390")
            d.ellipse((mid-9,19,mid-3,25),fill="#ecefe8")
            d.arc((mid-12,31,mid+9,53),25,280,fill="#ecefe8",width=3)
            d.line((mid-6,27,mid-4,39,mid+7,39,mid+10,47,mid+15,47),fill="#ecefe8",width=3)
        if style=="underground":d.rectangle((0,0,w,th),fill="#263c70")
        word=("BUS "+sub).strip() if style=="transit" else text
        max_font=22 if style in ("mural","schedule") else 38
        available=cjk if cjk and any(ord(c)>0x2e80 for c in word) else fonts
        f=next((font for n,font in reversed(available.items()) if n<=max_font and font.getlength(word)<w-8),available[8])
        pos=45 if style in ("underground","metro","ticket") else 70 if style=="transit" else 77 if style=="mural" else 15 if style=="schedule" else 70 if style=="accessible-parking" else 45
        d.text((w/2,pos),word,font=f,anchor="mm",fill="#263341" if style in ("schedule","regulatory","school","accessible-parking") else "#f1e8cf")
        atlas.paste(board.resize((tw,th),Image.Resampling.LANCZOS),(x,y));s.update(u=(x+1)/atlas.width,v=1-(y+th-1)/atlas.height,uw=(tw-2)/atlas.width,vh=(th-2)/atlas.height)
    atlas.save(res/"CivicSigns.png");return entries,[s[0] for s in labels]

