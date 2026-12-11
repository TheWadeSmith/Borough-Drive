"""Bake the included OSM snapshot into metre-scale Unity geometry and a map.
Install numpy, shapely >= 2.1, mapbox-earcut and Pillow, then run this file.
"""
import collections
from concurrent.futures import ThreadPoolExecutor
from functools import partial
from itertools import islice
from array import array
import gzip
import json
import math
import os
from pathlib import Path
import random
import re
import struct
import zlib
import sys
import xml.etree.ElementTree as ET

import mapbox_earcut as earcut
import numpy as np
from PIL import Image, ImageDraw
import shapely
from shapely import constrained_delaunay_triangles,make_valid,union_all,difference
from shapely.geometry import LineString, Point, Polygon, MultiPolygon, box
from shapely.geometry.polygon import orient
from shapely.ops import polygonize, unary_union
from area_progress import activity, detail as progress_detail, stage
from geometry_reuse import cached_surface_union
from street_markings import road_markings
from street_infrastructure import ramp_edge_openings
from turn_lane_arrows import mapped_turn_arrows
from area_country import us_road_markings
from town_surface_details import FINISH_TAG, BROOM_SUFFIX, CAST_SUFFIX, GRAVEL_SUFFIX, connected_parking_aprons, paint_wear, bake_walk_details, concrete_kerbs, concrete_kerb_fit
from elevation import Ground,RELIEF_SCALE
from street_objects import category,owns_footprint,bake as bake_street_objects
import mapped_utilities
import mapillary_objects

ROOT = Path(__file__).resolve().parents[1]
custom = json.loads(Path(sys.argv[sys.argv.index("--location")+1]).read_text(encoding="utf-8-sig")) if "--location" in sys.argv else None
# Only the normal Create Area worker provides a previous-render snapshot.
height_learner = globals().get("height_learner")
appearance_learner = globals().get("appearance_learner")
frederick = "--frederick" in sys.argv
manhattan = not frederick and not custom
city = custom["id"] if custom else "frederick" if frederick else "manhattan"
source = ROOT/"MapSource"/"Locations"/city if custom else ROOT/"MapSource"
RES = ROOT/"Assets"/"LocationSources"/city if custom else ROOT/"Assets/Resources"/("Frederick" if frederick else "")
if custom and os.environ.get("BOROUGH_AREA_JOB"):
    job=Path(os.environ["BOROUGH_AREA_JOB"]);source=job/"Source";RES=job/"Output"
overlay=Path(sys.argv[sys.argv.index("--photo-overlay")+1]) if "--photo-overlay" in sys.argv else None
if overlay is not None:
    if custom:raise ValueError("Custom maps already include photographs in their location pack.")
    RES=overlay
staged = Path(sys.argv[sys.argv.index("--output")+1]) if "--output" in sys.argv else None
if staged: RES=staged
RES.mkdir(parents=True,exist_ok=True)
ORIGIN = (custom["longitude"],custom["latitude"]) if custom else (-77.4109832,39.4141760) if frederick else (-74.01055,40.70535)
HX,HZ=(custom["width"]/2,custom["depth"]/2) if custom else (600,480) if frederick else (310,200)
PLAY = box(-HX, -HZ, HX, HZ)
VIEW = box(-HX-67, -HZ-63, HX+67, HZ+63)
SCALE = (111320 * math.cos(math.radians(ORIGIN[1])), 111070)
english_dtm=source/(city+"-dtm.tif")
terrain_path=english_dtm if english_dtm.exists() else source/(city+"-3dep.tif")
left_hand=bool(custom and (source/"sources.json").exists() and "ea_dtm" in json.loads((source/"sources.json").read_text()))
if custom and custom.get("drivingSide"):left_hand=custom["drivingSide"]=="left"
us_markings=us_road_markings(custom)
ground = Ground(terrain_path, ORIGIN, SCALE, VIEW, step=10 if custom else 20)
xml = ET.parse(gzip.open(source / ("district.osm.gz" if manhattan else city+".osm.gz"))).getroot()
if custom:ground.relief_scale=1.0
if manhattan:
    xml.extend(ET.parse(gzip.open(ROOT/"MapSource/manhattan-shore.osm.gz")).getroot())
def tags(el):
    return {v.get("k"): v.get("v") for v in el.findall("tag")}
nodes = {}
node_tags = {}
for el in xml.findall("node"):
    key = el.get("id")
    nodes[key] = ((float(el.get("lon"))-ORIGIN[0])*SCALE[0],
                  (float(el.get("lat"))-ORIGIN[1])*SCALE[1])
    if el.find("tag") is not None:
        node_tags[key] = tags(el)
ways = {el.get("id"): (tags(el), [n.get("ref") for n in el.findall("nd")])
        for el in xml.findall("way")}
mapillary_counts=None
OBSERVED_LAMP_SPACING=18   # Over 10 m keeps fixture meshes matched to their own lens; night lights stay near today's count.
STREET_FIXTURE_LIMIT=255  # StreetFixtures sends one-based pole IDs in a byte. Zero means no hit.
OBSERVED_LAMP_LIMIT=150
if custom:
    # Street objects seen in Mapillary photos join the map as ordinary nodes.
    added_nodes,added_tags,mapillary_counts=mapillary_objects.nodes(
        mapillary_objects.load(source),nodes,node_tags,ORIGIN,SCALE,VIEW)
    nodes={**nodes,**added_nodes};node_tags={**node_tags,**added_tags}
def pieces(geom, kind):
    if geom.is_empty:
        return []
    if geom.geom_type == kind:
        return [geom]
    return [p for g in getattr(geom,"geoms",[]) for p in pieces(g,kind)]
def number(val, default):
    if isinstance(val,(int,float)):return float(val) if math.isfinite(val) else default
    match = re.match(r"\s*(\d+(?:\.\d+)?)", val or "")
    if not match:
        return default
    inches=re.search(r"'\s*(\d+(?:\.\d+)?)",val)
    return float(match[1])*(.3048 if (re.search(r"(?:ft|feet|foot)\b",val,re.I) or "'" in val) else 1)+(float(inches[1])*.0254 if inches else 0)
def polyways():
    def area_owner(t,relation):
        if any(k in t for k in ("area:highway","landcover","traffic_calming","advertising","building",
                                "building:part","leisure","landuse","natural","waterway","water","amenity",
                                "man_made","historic","public_transport","tourism","power")):
            return True
        if t.get("railway") or t.get("aeroway"):
            # A track or taxiway may form a closed circuit; its ballast or asphalt
            # describes the route, not the land enclosed by it.
            return t.get("area")!="no" and (relation or t.get("area")=="yes"
                or t.get("railway") in ("platform","station","turntable","traverser","roundhouse")
                or t.get("aeroway") in ("apron","aerodrome","heliport","helipad","hangar","terminal","deicing_pad"))
        return "surface" in t or ("footway" in t if relation else
                                   "highway" in t or t.get("area")=="yes" and "footway" in t)

    used = set()
    for el in xml.findall("relation"):
        t = tags(el)
        if t.get("type") != "multipolygon" or not area_owner(t,relation=True):
            continue
        paths = collections.defaultdict(list)
        for m in el.findall("member"):
            ref = m.get("ref")
            if m.get("type") == "way" and ref in ways:
                coords = [nodes[n] for n in ways[ref][1] if n in nodes]
                if len(coords)>1:
                    paths[m.get("role") or "outer"].append(LineString(coords))
        outs = list(polygonize(paths["outer"]))
        if outs:
            ins = unary_union(list(polygonize(paths["inner"])))
            geom = unary_union(outs).difference(ins).intersection(VIEW)
            for m in el.findall("member"):
                if m.get("role") == "outer":
                    used.add(m.get("ref"))
            for p in pieces(geom,"Polygon"):
                yield el.get("id"),{**t,"_osm":"relation/"+el.get("id")},p
    for key,(t,refs) in ways.items():
        if key in used or len(refs)<4 or refs[0]!=refs[-1]:
            continue
        if not area_owner(t,relation=False):
            continue
        coords = [nodes[n] for n in refs if n in nodes]
        if len(coords)<4:
            continue
        for p in pieces(make_valid(Polygon(coords)).intersection(VIEW),"Polygon"):
            if p.area>1:
                yield key,t,p

import awning_space
chunks = {}
vertex_struct=struct.Struct("<5f4B")
class VertexBuffer:
    def __init__(self):self.buffer=bytearray()
    def __len__(self):return len(self.buffer)//vertex_struct.size
    def append(self,vertex):self.buffer.extend(vertex_struct.pack(*vertex))
survey_path=source/"world-surveys.json.gz"
world_survey=json.loads(gzip.decompress(survey_path.read_bytes())) if custom and survey_path.exists() else {}
world_buildings={r["id"]:r for r in world_survey.get("buildings",[])}
transit_plans=[];transit_cut=Polygon()
nav_solids=[]
structure_ground=None
def group(layer, center, collide=True):
    key = (layer, int(center[0]//96), int(center[1]//96), collide)
    if key not in chunks:chunks[key]=(VertexBuffer(),array("i"))
    return chunks[key]
def rgb(h):
    return tuple(bytes.fromhex(h))
def point(xz, y):
    return (xz[0],y,xz[1])
def face(g, coords, uvs, color, mode, indices,vertex_colors=None,level_above=2.82,world_space=False):
    vv,ii=g
    off=len(vv)
    for j,((x,y,z),uv) in enumerate(zip(coords,uvs)):
        if world_space:
            h=0
        elif structure_ground is not None and y>=level_above:
            h=structure_ground
        else:
            h=ground.height(x,z)
        if not world_space and structure_ground is not None and y<level_above:
            # At the doorstep follow the pavement grade. Upper floors stay level.
            blend=min(1,max(0,(y-.22)/(level_above-.22)))
            h=h*(1-blend)+structure_ground*blend
            if y<=.11:h-=.30
        vv.append((x,y+h,z,*uv,*(vertex_colors[j] if vertex_colors is not None else color),mode))
    awning_space.emitted(vv,off,len(vv)-off)
    ii.extend(off+i for i in indices)
# Sills on one floor share a datum even where the pavement slopes past them.
reference_face=partial(face,level_above=.34)
absolute_face=partial(face,world_space=True)
graded={"Fuel forecourt paving","Forecourt curb cuts","Parking curb cuts","Forecourt store walks","Parking stall paint","District edge","Road closed","Road bed","Sidewalks","Mapped paving","Gardens","Woodland ground","Shrub beds","Coastal ground","Unclassified ground","Paved lots","Walkways","Lane paint","Crosswalks","Mapped water","Wading bed"}
from mapped_ground import LAYERS_3D, MATERIALS as GROUND_MATERIALS
graded.update(LAYERS_3D.values())
graded.add("Crosswalk paving")
graded.update(("Ballfield infield","Ballfield chalk","Service aprons"))
graded.update(("Park activity surfaces","Park court lines","District finish mulch playground","District finish mulch planting bed"))
graded.update(("Road edge finish","Shoulder markings"))
graded.update("District finish "+kind for kind in ("earth","boardwalk","gravel"))
def terrain_face_minimum(p):
    # A metre-grid cut can leave a small but real piece of adjoining pavement.
    if ground.local is not None and p.area<.002 and ground.local.footprint.covers(p):
        return .000001
    return .002
def flat(layer,p,y,color,mode=0,collision=True,cut=True,down=False,*,uv_axes=None,on_emitted=None,minimum_area=.002):
    if p.is_empty or p.area==0 or p.area<minimum_area: return
    base_layer=layer.removesuffix(BROOM_SUFFIX).removesuffix(CAST_SUFFIX).removesuffix(GRAVEL_SUFFIX)
    if cut and base_layer in graded:
        if not transit_cut.is_empty and not p.disjoint(transit_cut):
            p=p.difference(transit_cut)
        for cell in ground.patches(p):
            for part in pieces(cell,"Polygon"):
                flat(layer,part,y,color,mode,collision,False,uv_axes=uv_axes,on_emitted=on_emitted,
                     minimum_area=terrain_face_minimum(part))
        return
    p=orient(p,sign=1.)
    rings=[list(r.coords)[:-1] for r in [p.exterior,*p.interiors]]
    xy=np.asarray([v for ring in rings for v in ring],dtype=np.float64)
    tri=earcut.triangulate_float64(xy,np.cumsum([len(r) for r in rings],dtype=np.uint32))
    faces=tri if down else tri.reshape(-1,3)[:,::-1].flatten()
    uvs=xy if uv_axes is None else xy @ np.asarray(uv_axes).T
    absolute=callable(y)
    face(group(layer,p.centroid.coords[0],collision),[point(v,y(*v) if absolute else y) for v in xy],uvs,color,mode,faces.tolist(),world_space=absolute)
    if on_emitted is not None and tri.size:
        on_emitted(p)
def flat_ground_area(layer, surface, y, color, mode, collision=True):
    """Pack a uniform ground layer in bounded batches of clipped polygons."""
    polygons = pieces(surface, "Polygon")
    if not custom or structure_ground is not None:
        for part in polygons:
            flat(layer, part, y, color, mode, collision)
        return

    def terrain_pieces():
        for footprint in polygons:
            if footprint.is_empty or footprint.area < .002:
                continue
            if not transit_cut.is_empty and not footprint.disjoint(transit_cut):
                footprint = footprint.difference(transit_cut)
            for cell in ground.patches(footprint):
                for part in pieces(cell, "Polygon"):
                    if not (part.is_empty or part.area < terrain_face_minimum(part)):
                        yield part

    rgba = (*color, mode)
    vertex_dtype = np.dtype([("xyzuv", "<f4", 5), ("rgba", "u1", 4)])
    patches = terrain_pieces()
    while batch := list(islice(patches, 256)):
        oriented = shapely.orient_polygons(batch, exterior_cw=False)
        centers = shapely.get_coordinates(shapely.centroid(oriented))
        rings, owners = shapely.get_rings(oriented, return_index=True)
        ring_sizes = shapely.get_num_coordinates(rings)
        coordinates = shapely.get_coordinates(rings)
        open_rings = np.ones(len(coordinates), dtype=bool)
        open_rings[np.cumsum(ring_sizes)-1] = False
        xy = coordinates[open_rings]
        ring_ends = np.r_[0, np.cumsum(ring_sizes-1, dtype=np.intp)]
        polygon_rings = np.searchsorted(owners, np.arange(len(oriented)+1))

        vertices = np.empty(len(xy), dtype=vertex_dtype)
        vertices["xyzuv"][:,0] = xy[:,0]
        vertices["xyzuv"][:,1] = y+ground.heights(xy)
        vertices["xyzuv"][:,2] = xy[:,1]
        vertices["xyzuv"][:,3:] = xy
        vertices["rgba"] = rgba
        packed = memoryview(vertices).cast("B")

        stride = vertex_struct.size
        for center, first, last in zip(centers, polygon_rings[:-1], polygon_rings[1:]):
            start, end = ring_ends[first], ring_ends[last]
            ends = (ring_ends[first+1:last+1]-start).astype(np.uint32)
            faces = earcut.triangulate_float64(xy[start:end], ends).reshape(-1,3)[:,::-1].flatten()
            mesh, indices = group(layer, center, collision)
            base = len(mesh)
            mesh.buffer.extend(packed[start*stride:end*stride])
            awning_space.emitted(mesh, base, end-start)
            indices.extend(base+i for i in faces.tolist())


from wall_surfaces import BRICK_LAYERS, plain_brick, wall_uv

def sides(layer,p,lo,hi,color,mode,collision=True,facade=None,*,recess_edges=(),
          shop_recesses=None,upper_shop_wall=False,wall_remainders=None):
    p=orient(p,sign=1.)
    if layer in ("Granite curbs","Creek parapets","District edge","Road closed","Walls","Buildings"):
        p=p.segmentize(4) if layer!="Buildings" else p
    g=group(layer,p.centroid.coords[0],collision)
    material_uv=layer.startswith("District finish ")
    rings=(ring for part in pieces(p,"Polygon") for ring in (part.exterior,*part.interiors))
    for ring in rings:
        for a,b in zip(ring.coords, list(ring.coords)[1:]):
            source_edge=(a,b)
            if wall_remainders and source_edge in wall_remainders:
                a,b=wall_remainders[source_edge]
            length=math.dist(a,b)
            if length<.02: continue
            # Whole window bays fit each edge, keeping architectural corners solid.
            width=max(1,round(length/2.85))*2.85 if mode in (1,2,3,10,13,14,15,16) else length
            wall_mode=mode
            v_lo,v_hi=lo,hi
            bottom=lo
            shop=shop_recesses.get((a,b)) if shop_recesses else None
            stock_recess=False
            if facade is not None:
                edges,retail,floors,bay_width,landmark=facade
                front,party=edges.get(source_edge,(False,False))
                stock_recess=((front and math.dist(*source_edge)>=3 and hi>=3.2 or source_edge in recess_edges)
                    and landmark not in ("citizens","square","jeweler","acnb","exchange","delmonico","tower","treasury","inn","pavilion","criterion"))
            if shop or stock_recess:
                # The lower owning shell closes the shop pocket, even when its
                # head belongs to the coincident upper part's street wall.
                cap=shop.recess_head if shop else min(hi-.18,6.2 if landmark=="indigo" else 5.35 if landmark=="hanover" else 4.3 if landmark=="express" else 3.68)
                nx,nz=(b[1]-a[1])/length,(a[0]-b[0])/length
                recess=RETAIL_RECESS_DEPTH if shop or retail else .36
                rear=lambda v:(v[0]-nx*recess,v[1]-nz*recess)
                if not upper_shop_wall:
                    face(g,[point(rear(a),lo),point(rear(a),cap),point(rear(b),cap),point(rear(b),lo)],[(0,0),(0,cap),(length,cap),(length,0)],(73,70,61),0,[0,1,2,0,2,3])
                if lo<=cap<hi:
                    soffit=[point(a,cap),point(rear(a),cap),point(rear(b),cap),point(b,cap)]
                    face(g,soffit,[(0,0),(0,recess if shop else .36),(length,recess if shop else .36),(length,0)],
                         (153,151,141),0,[0,2,1,0,3,2] if shop else [0,1,2,0,2,3])
                bottom=v_lo=max(lo,cap)
                if bottom>=hi:continue
            if facade is not None:
                if party or landmark in ("citizens","square","pavilion","criterion") and front:
                    wall_mode=64+mode
                elif not retail or not front:
                    wall_mode=32+mode
                width=max(1,round(length/bay_width))*2.85
                if floors:
                    v_lo,v_hi=bottom*3.45*floors/hi,3.45*floors
            ordinary_shell=layer in ("Buildings","Arcade shops","Raised building parts","Tower setbacks")
            if custom and ordinary_shell and mode in (1,2,3,10,13,14,15,16,24) and not (facade and landmark):
                # Printed shader grids have no exposure, door or floor evidence.
                wall_mode=64+mode
                width,v_lo,v_hi=length,bottom,hi
            if material_uv:
                width,v_lo,v_hi=length,bottom,hi
            vertices=[point(a,bottom),point(a,hi),point(b,hi),point(b,bottom)]
            if layer in BRICK_LAYERS:
                face(g,vertices,wall_uv(vertices,(a,b)),(255,255,255),0,[0,1,2,0,2,3])
            else:
                phase=custom and ordinary_shell and wall_mode in (67,79) and not (facade and landmark)
                uv=wall_uv(vertices,(a,b)) if phase else [(0,v_lo),(0,v_hi),(width,v_hi),(width,v_lo)]
                face(g,vertices,uv,color,wall_mode,[0,1,2,0,2,3])
def solid(layer,p,lo,hi,color,mode=0,roof=None,collision=True,facade=None,roof_mode=0,wall_layer=None,*,recess_edges=(),
          shop_recesses=None,upper_shop_wall=False,wall_remainders=None):
    if collision and lo<1.9 and hi>.34:nav_solids.append(p)
    top=p
    if layer=="Tree trunks" and wall_layer=="District finish bark":
        from planting import bark_stem
        top=bark_stem(p,lo,hi,group,face,collision)
    else:
        sides(wall_layer or layer,p,lo,hi,color,mode,collision,facade,recess_edges=recess_edges,
              shop_recesses=shop_recesses,upper_shop_wall=upper_shop_wall,wall_remainders=wall_remainders)
        if shop_recesses and not upper_shop_wall:
            # Keep the part roof. Cut only the intermediate base cap through
            # the recessed display pocket so it cannot bisect windows or doors.
            for shop in shop_recesses.values():
                if shop.recess_head>hi:
                    top=top.difference(shop.roof_cut)
    for surface in pieces(top,"Polygon"):flat(layer,surface,hi,roof or color,roof_mode,collision)
def strip(layer,line,width,lo,hi,color,mode=0):
    for p in pieces(line.buffer(width/2,cap_style=2,join_style=2).intersection(VIEW),"Polygon"):
        solid(layer,p,lo,hi,color,mode)
from carriageways import (ASPHALT_ROAD, CONCRETE_ROAD, Carriageways, MOTORWAYS, ROAD_TYPES,
                          concrete_road, travel_direction)
from road_grades import Road, grade_kind, road_admitted, solve as solve_road_grades, terrain_cut
road_types = ROAD_TYPES
road_query=[]
paint_axes={}
shoulder_surfaces={}
decks={};ground_roads=[];road_grade_inputs=[]
stock_crossing_roads=[]
public_barrier_roads=[]
walks=[]
paving=collections.defaultdict(list)
road_nodes=collections.defaultdict(set)
surfaces=[]
all_polys=list(polyways())
from large_site_buildings import (SiteIndex, ServiceApproaches, dress as dress_large_site, emit as emit_large_site_face,
                                  fallback_height as site_fallback_height, inferred_material as large_site_finish,
                                  load_storage_rows, level_pitch as site_level_pitch, upper_trim as large_site_trim,
                                  fallback_roof as large_site_roof, public_portals as large_site_portals)
large_sites=SiteIndex(all_polys+load_storage_rows(source/(city+"-storage-parcels.json.gz"),ORIGIN,SCALE)) if custom else None
utility_towers=mapped_utilities.tower_areas(all_polys)
from road_surveys import Survey
survey_roads=Survey(source/(city+"-road-survey.json.gz"),ORIGIN,SCALE,VIEW)
utility_towers=mapped_utilities.tower_areas(all_polys)
from road_surveys import Survey
survey_roads=Survey(source/(city+"-road-survey.json.gz"),ORIGIN,SCALE,VIEW)
carriageways=Carriageways(ways,nodes,node_tags,all_polys,survey_roads)
from massachusetts_landscape import Landscape,StreetNames,road_label,official_label
state_names=StreetNames(source,ORIGIN,SCALE,VIEW)
state_cover=Landscape(source,ORIGIN,SCALE,VIEW)
state_name_matches={}
supplemented_names=set()
sidewalk_paths=[]
for _,tag,footprint in all_polys:
    if tag.get("shop")=="ticket" and footprint.area<=45 and tag.get("building") in ("yes","kiosk","retail"):
        tag["_ticket_booth"]=True
    if tag.get("building") and tag.get("shop") in ("newsagent","kiosk") and footprint.area<=26:
        tag["_street_kiosk"]=True
for key,(t,rr) in ways.items():
    h=t.get("highway")
    grade=grade_kind(t)
    bridge=not manhattan and grade=="bridge"
    if h in road_types:
        if not road_admitted(t,separated=bool(custom)) or manhattan and grade!="ground":
            continue
    elif (h not in ("pedestrian","footway") or grade!="ground" or t.get("indoor")=="yes"
          or t.get("covered")=="yes" or t.get("layer","0") not in ("0","")
          or t.get("level","0") not in ("0","") or t.get("area")=="yes"):
        continue
    refs=[n for n in rr if n in nodes]
    coords=[nodes[n] for n in refs]
    if len(coords)<2: continue
    line=LineString(coords)
    if not line.intersects(VIEW): continue
    if h in ("footway","pedestrian"):
        surf=t.get("surface","")
        core=frederick and any(k in t.get("name","") for k in ("Market","Patrick"))
        index=12 if surf in ("sett","cobblestone","unhewn_cobblestone") else 11 if surf=="brick" or (frederick and surf=="paving_stones") or (core and not surf) else 5 if surf=="concrete" else 0
        if custom:continue  # GroundSurfaces handles documented walking footprints.
        if t.get("footway")=="sidewalk" or h=="pedestrian":
            sidewalk_paths.append(line.buffer(2.5 if h=="pedestrian" else 1.05,cap_style=2))
        if index and t.get("footway")!="crossing":
            paving[index].append(line.buffer(3.2 if h=="pedestrian" else 1.35,cap_style=2))
        if (h=="pedestrian" or t.get("footway") not in ("crossing","sidewalk")) and not t.get("access")=="private":
            walks.append(line.buffer(3.2 if h=="pedestrian" else 1.15,cap_style=2))
        continue
    if h in MOTORWAYS and not t.get("oneway"):
        t["oneway"]="yes"
    us_road=us_markings
    surface,width,lanes=carriageways.make(key,t,line,refs,nodes,us=us_road,left_hand=left_hand)
    if us_road and any(k.startswith("shoulder") for k in t):
        shoulder_surfaces[key]=surface
    if custom:
        road_grade_inputs.append(Road(key,t,tuple(refs),line,width,surface.intersection(VIEW)))
    elif us_markings:
        stock_crossing_roads.append(Road(key,t,tuple(refs),line,width,surface.intersection(VIEW)))
    if not custom or grade=="ground":
        ground_roads.append(surface)
        if (t.get("service") not in ("driveway","parking_aisle","drive-through")
                and t.get("motor_vehicle",t.get("vehicle",t.get("access"))) not in ("no","private","destination","customers")):
            public_barrier_roads.append(surface)
        if bridge:ground.support_bridge(line,width)
    surfaces.append(surface)
    # Match by geometry before generating labels and intersection blades.
    within=list(pieces(line.intersection(VIEW),"LineString")) if state_names.lines else []
    official=state_names.match(max(within,key=lambda part:part.length)) if within else None
    if official:
        state_name_matches[key]=official
        current=t.get("name") or t.get("official_name") or t.get("ref")
        label=official_label(official,current)
        if label!=current:
            t["name"]=label
            supplemented_names.add(key)
    sign_name=t.get("name") or t.get("official_name") or t.get("ref")
    if sign_name:
        for n in rr:road_nodes[n].add(sign_name)
    for ls in pieces(line.intersection(VIEW),"LineString"):
        if ls.length>.25:
            road_query.append((key,t,ls,width,lanes))
            if us_markings:
                paint_axes[key]=line
road_profiles,grade_crossings=solve_road_grades(road_grade_inputs,ground.height,ground.patches)
decks={key:profile for key,profile in road_profiles.items() if profile.kind!="ground"}
roads=unary_union([*surfaces,carriageways.mapped]).intersection(VIEW).difference(carriageways.pedestrian)
from cape_planimetrics import Survey as CapeSurvey
cape=CapeSurvey(source,ORIGIN,SCALE,VIEW)
from residential_pavement import Pavement
lot_pavement=Pavement(source,ORIGIN,SCALE,VIEW,bool(custom))
from mapped_ground import GroundSurfaces,draw_surfaces,protected_surfaces,clip_walk_pavement,area_intersection,area_difference,frontage_hardscape,lawn_margins,connected_lawn_margins,fountain_apron,fountain_apron_fringe,galleria_planting_bed,shared_lawn_edge,emit_shared_lawn_edge,galleria_apron_join
from park_trails import pedestrian_openings
gate_widths = pedestrian_openings(ways,nodes,node_tags) if custom else {}
surveys=GroundSurfaces(cape,lot_pavement,all_polys if custom else (),ways if custom else {},nodes,VIEW,roads,gate_widths)
surface_roads=roads.difference(surveys.hard) if not surveys.hard.is_empty else roads
if not cape.streets.is_empty:
    # Limit the legacy road-width estimate to gaps in the survey.
    surface_roads=union_all([cape.streets,surface_roads.difference(cape.lawn).difference(cape.streets.buffer(2))],grid_size=.025)
from hydrography import unpaved_stream_bank, water_areas
on_ground=unary_union(ground_roads).intersection(VIEW) if decks else roads
carved_roads=terrain_cut(road_profiles,on_ground,ground.height)
water_road_mask=on_ground.union(carved_roads)
water,ocean=water_areas(all_polys,ways,nodes,VIEW,water_road_mask,walks,separate_decks=bool(custom))
from world_sites import entrances as plan_entrances, recesses, emit as emit_entrances
if custom:
    transit_plans,transit_cut=plan_entrances(nodes,node_tags,ways,all_polys,roads,water,PLAY,world_survey.get("entrances",[]))
    entrance_photos={row["sourceId"]:row for row in json.loads(Path(__file__).with_name("entrance-observations.json").read_text(encoding="utf8"))}
    for entry in transit_plans:
        photo=entrance_photos.get(entry.get("id"))
        if not photo or entry.get("ref")!=photo["ref"] or not entry.get("axis"):continue
        px=(photo["lon"]-ORIGIN[0])*SCALE[0];pz=(photo["lat"]-ORIGIN[1])*SCALE[1]
        if math.dist((px,pz),entry["point"])<=4:entry["streetObservation"]=photo
    from frederick_road_grade import fit as fit_frederick_road_grade
    fit_frederick_road_grade(ground,terrain_path,ORIGIN,SCALE,PLAY,road_grade_inputs,
                             road_profiles,all_polys,water,transit_cut)
from real_landmarks import water_context
landmark_waters=water_context(ORIGIN,SCALE,VIEW)
water_levels={}
landmark_waterlines=[]
for water_key,survey_water in landmark_waters.items():
    core_water=survey_water.intersection(VIEW).difference(water_road_mask).difference(unary_union(walks))
    water=water.union(core_water)
    if water_key=="harbor":
        ocean=ocean.union(core_water)
        water_levels[water_key]=-ground.datum*ground.relief_scale
    else:
        wet_samples=[ground.height(x,z) for x in range(int(-HX),int(HX)+1,30)
                     for z in range(int(-HZ),int(HZ)+1,30) if core_water.contains(Point(x,z))]
        if wet_samples:water_levels[water_key]=float(np.median(wet_samples))-.14
    if water_key in water_levels and water_key!="harbor":
        landmark_waterlines.append((core_water,water_levels[water_key]))
    if water_key in water_levels and not (custom and custom.get("wholeTown")):
        for poly in pieces(survey_water.difference(VIEW),"Polygon"):
            level=water_levels[water_key]
            flat("Harbor and river backdrop",poly,lambda x,z:level,rgb("497f85"),127 if water_key=="harbor" else 9,False,False)
if state_cover.available:water=water.union(state_cover.wet.difference(water_road_mask))
sea_level=-ground.datum*ground.relief_scale
if manhattan and "harbor" not in landmark_waters:
    vista=box(VIEW.bounds[0],-489,VIEW.bounds[2]+285,VIEW.bounds[3])
    offshore=water_areas([], {k:v for k,v in ways.items() if v[0].get("natural")=="coastline"}, nodes,vista,Polygon(),[])[1].difference(VIEW)
    for p in pieces(offshore,"Polygon"):
        flat("East River",p,lambda x,z:sea_level,rgb("497f85"),127,False)
from grade_separation import BRIDGE_SOFFIT_DEPTH
from road_grades import StationCuts
from water_surfaces import WaterSurfaces
land=VIEW.difference(water)
floor=land.difference(carved_roads) if not carved_roads.is_empty else land
ground_concrete=union_all([road.footprint for road in road_grade_inputs
                           if road.kind=="ground" and concrete_road(road.tags)])
flat_concrete=floor.intersection(ground_concrete).intersection(surface_roads)
# Exposed margins beside modeled streams should inherit an unpaved finish
# where neither mapped pavement nor a road covers the base surface.
bank=Polygon()
if custom and not water.is_empty:
    protected_bank=union_all([roads,surveys.hard,surveys.paths,lot_pavement.surface])
    bank=unpaved_stream_bank(floor,water,ocean,all_polys,ways,nodes,protected_bank)
base_asphalt=floor.difference(flat_concrete.union(bank))
for surface,finish in ((base_asphalt,ASPHALT_ROAD),(flat_concrete,CONCRETE_ROAD),(bank,((151,142,119),0))):
    flat_ground_area("Road bed",surface,-.025,*finish)
from walking_bridges import road_sidewalks
matched_sidewalks,sidewalk_openings=road_sidewalks(ways,nodes,decks) if custom else ({},{})
bridge_sidewalks={key:decks[road] for key,road in matched_sidewalks.items()}
road_station_cuts={key:StationCuts(deck.line,deck.footprint,deck) for key,deck in road_profiles.items()}
def road_profile_patches(surface,key):
    stations=road_station_cuts[key]
    for cell in ground.patches(surface):
        for polygon in pieces(cell,"Polygon"):
            if polygon.area>=.002:
                yield from stations.surface(polygon)

def flat_road_marking(key,polygon,color,layer="Lane paint",offset=-.009,mode=0):
    profile=road_profiles.get(key)
    if profile is None:
        flat(layer,polygon,offset,color,mode,False)
        return
    paint_y=lambda x,z:profile.height(x,z)+offset
    for part in road_profile_patches(polygon.difference(transit_cut),key):
        flat(layer,part,paint_y,color,mode,False,False,minimum_area=0.)

for key,deck in road_profiles.items():
    layer="Road bed (graded approach)" if deck.kind=="ground" else "Road bed (deck)"
    concrete=concrete_road(ways[key][0])
    road_y=lambda x,z:deck.height(x,z)-.025
    for part in road_profile_patches(deck.footprint,key):
        if deck.kind=="ground" and not concrete and part.intersects(ground_concrete):
            for geometry,finish in ((part.difference(ground_concrete),ASPHALT_ROAD),
                                    (part.intersection(ground_concrete),CONCRETE_ROAD)):
                for piece in pieces(geometry,"Polygon"):
                    flat(layer,piece,road_y,*finish,True,False,minimum_area=0.)
        else:
            flat(layer,part,road_y,*(CONCRETE_ROAD if concrete else ASPHALT_ROAD),True,False,minimum_area=0.)
        if deck.kind=="bridge":
            flat("Bridge soffit",part,lambda x,z:deck.height(x,z)-BRIDGE_SOFFIT_DEPTH,rgb("6b7072"),0,True,False,True,minimum_area=0.)
    if deck.kind=="ground":
        continue
    shoulders=carriageways.shoulders.get(key,(0.,0.))
    for side,shoulder in zip((1,-1),shoulders):
        edge=deck.line.offset_curve(side*(deck.width*.5+shoulder)).intersection(VIEW)
        if key in sidewalk_openings:
            edge=edge.difference(sidewalk_openings[key])
        for segment in pieces(edge,"LineString"):
            for section in road_station_cuts[key].edge(segment):
                coords=list(section.segmentize(2).coords)
                for a,b in zip(coords,coords[1:]):
                    base=lambda p:deck.height(*p)-BRIDGE_SOFFIT_DEPTH
                    top=lambda p:deck.height(*p)+.68 if deck.kind=="bridge" else max(deck.height(*p)+.14,ground.height(*p))
                    face(group("Bridge parapet" if deck.kind=="bridge" else "Underpass retaining wall",a),
                         [point(a,base(a)),point(a,top(a)),point(b,top(b)),point(b,base(b))],
                         [(0,0),(0,1),(1,1),(1,0)],rgb("9a9890"),0,[0,1,2,0,2,3,2,1,0,3,2,0],world_space=True)
sidewalk=land.difference(surface_roads)
if custom and custom.get("wholeTown"):
    from shapely.geometry import shape
    from municipal_map import prepare_municipal_water
    municipality=shape(json.loads((source/"playable-boundary.json").read_text(encoding="utf-8")))
    shared_water,water_surfaces=prepare_municipal_water(
        custom,source/"municipal-water.json.gz",municipality,VIEW,ground.export(),
        water,ocean,all_polys,ways,nodes,decks.values(),landmark_waterlines,
        core_osm=xml,core_tracks={key:profile.packed() for key,profile in road_profiles.items()})
    for bed,sea,xyz,faces in shared_water.clipped_meshes(VIEW):
        layer="Wading bed" if bed else "Mapped water"
        color=rgb("88816c" if bed else "386c7e" if sea else "497f85")
        mode=0 if bed else 127 if sea else 9
        x,z=xyz[0,::2]
        face(group(layer,(x,z),bed),xyz,xyz[:,::2],color,mode,faces.tolist(),world_space=True)
else:
    water_surfaces=WaterSurfaces(
        water,ocean,all_polys,ways,nodes,VIEW,decks.values(),ground.height,sea_level,landmark_waterlines)
    if water_surfaces.ocean_conflicts:
        print(f"Sea level above water clearance at {water_surfaces.ocean_conflicts} modeled road decks",flush=True)
    for surface in water_surfaces.surfaces:
        for patch in surface.patches(surface.footprint):
            flat("Mapped water",patch,surface.height,
                 rgb("386c7e" if surface.sea else "497f85"),127 if surface.sea else 9,False)
        bed_y=surface.bed_height(ground.height)
        for band in surface.bed_bands():
            for patch in surface.patches(band):
                flat("Wading bed",patch,bed_y,rgb("88816c"),0,True)
for poly in pieces(sidewalk,"Polygon") if not custom else []:
    sides("Granite curbs",poly,-.03,.12,rgb("a5abb1"),0)
parks=[]
buildings=[]
parts=[]
from residential_accessories import kind as accessory_kind,canopy as accessory_canopy,VehicleEntries
open_accessories=[]
garage_parts=[]
for key,t,p in all_polys:
    if t.get('man_made')==mapped_utilities.WATER_TOWER:continue
    accessory=accessory_kind(t) if custom and t.get("location")!="underground" and t.get("level","0") in ("0","") else None
    if accessory in ("porch","veranda","verandah","carport"):
        t["_residential_accessory"]=True
        open_accessories.append((p,t,accessory,key))
        continue
    if accessory in ("garage","garages") and t.get("building:part") in ("garage","garages"):
        garage_parts.append((p,t))
        continue
    if owns_footprint(t,category(t)):
        continue
    if t.get("building")=="bridge":
        low=number(t.get("min_height"),number(t.get("building:min_level"),1)*3)
        top=number(t.get("height"),low+3)
        if top>low:solid("Covered walkways",p,low,top,rgb("8faaa9"),0,rgb("758582"))
        continue
    if t.get("building") and t["building"] not in ("no","roof") and t.get("location")!="underground":
        if number(t.get("min_height"),0)<2: buildings.append((key,t,orient(p.simplify(.08,preserve_topology=True),1)))
    elif "building:part" in t:
        parts.append((key,t,p))
    elif (t.get("leisure") in ("park","garden") or t.get("landuse") in ("grass","flowerbed","forest","shrubbery") or t.get("natural") in ("grassland","wood","scrub")) and number(t.get("layer"),0)==0 and "Elevated" not in t.get("name",""):
        parks.append(p)
from hanover_arcade import ground_plans,build_piers,SOFFIT
from building_evidence import physical_buildings
from parking_structures import attach_garage_sites, GarageEntrances, ground_models, is_garage
from parking_garage_model import emit_garage
buildings=attach_garage_sites(buildings,all_polys)
buildings=physical_buildings(buildings)
traffic_area=PLAY
if custom and (source/"playable-boundary.json").is_file():
    from shapely.geometry import shape
    playable_boundary=shape(json.loads((source/"playable-boundary.json").read_text(encoding="utf8")))
    if not playable_boundary.covers(PLAY):
        traffic_area=PLAY.intersection(playable_boundary)
from parking_sites import fuel_under_roofs,plan_mapped_forecourts
from site_replacements import CanopyOwnership
canopy_ownership=CanopyOwnership()
fuel_sites=fuel_under_roofs(all_polys,nodes,node_tags,ownership=canopy_ownership) if custom else []
unsplit_buildings=buildings
height_footprints={}
if height_learner is not None or appearance_learner is not None:
    # Use the original OSM geometry for features even when a county outline
    # replaces the rendered shell. Clipped and multi-piece IDs are ambiguous.
    for raw_key,raw_tags,raw_poly in unsplit_buildings:
        raw_id=raw_tags.get("_osm","way/"+raw_key)
        if raw_id in height_footprints or not VIEW.contains_properly(raw_poly):
            height_footprints[raw_id]=None
        else:
            height_footprints[raw_id]=(raw_tags["building"],raw_poly)
if custom and not custom.get("quickBuild"):
    from county_houses import apply as county_outlines
    buildings=county_outlines(buildings,source,city,ORIGIN,SCALE,VIEW,roads,water)
if custom:
    from us_housing import combine as national_housing
    buildings=national_housing(buildings,source,ORIGIN,SCALE,VIEW,roads,water)
    from global_footprints import combine as global_buildings
    buildings=global_buildings(buildings,source,ORIGIN,SCALE,VIEW,roads,water,all_polys,road_query)
    from overture_buildings import combine as overture_buildings
    buildings,parts=overture_buildings(source,ORIGIN,SCALE,VIEW,buildings,parts,roads,water,all_polys,ways,nodes)
    from world_sources import join_buildings
    from heritage_footprints import attach as attach_heritage
    buildings=attach_heritage(buildings,world_survey.get("conserved",[]))
    buildings=join_buildings(buildings,world_survey.get("buildings",[]),roads,water,VIEW)
    from massachusetts_landscape import residential_assessments
    buildings=residential_assessments(buildings,source,ORIGIN,SCALE,VIEW)
    from recreation_details import without_duplicate_shells
    buildings=without_duplicate_shells(buildings,all_polys,PLAY.buffer(12))
    if large_sites:
        buildings=[(k,t,p) for k,t,p in buildings if not (
            (t.get("_ovId") or str(t.get("_osm","")).startswith(("usa-structures/","frederick-county/","microsoft/"))
             or t.get("_mlHeight")) and large_sites.vendor_open_area(p))]
if utility_towers:
    buildings=[b for b in buildings if not mapped_utilities.duplicate_tower_shell(b[2],utility_towers)]
from real_landmarks import LandmarkDistrict, inventory as landmark_inventory
from civic_roof_components import kind as civic_roof_kind, reference as civic_roof_reference, roof_component
landmarks=LandmarkDistrict(ORIGIN,SCALE,PLAY,VIEW,source/"DiscoveredLandmarks" if custom else None)
if landmarks.reserved:
    buildings=[entry for entry in buildings if not landmarks.owns(entry[2])]
    parts=[entry for entry in parts if not landmarks.owns(entry[2])]
    open_accessories=[entry for entry in open_accessories if not landmarks.owns(entry[0])]
    garage_parts=[entry for entry in garage_parts if not landmarks.owns(entry[0])]
    nav_solids.extend(landmarks.walk_obstacles)
from aerial_cover import Cover
from maryland_aerial import References as MarylandAerial
maryland_aerial=MarylandAerial(source,ORIGIN,SCALE) if custom else None
cover=Cover(source/"naip.tif",ORIGIN,SCALE)
if cover.rgb is None and (source/"roof-ortho.tif").exists():
    cover=Cover(source/"roof-ortho.tif",ORIGIN,SCALE,spacing=3.5)
roof_image=Cover(source/"roof-ortho.tif",ORIGIN,SCALE) if custom and not custom.get("quickBuild") else cover if custom and cover.rgb is not None else None
ground_photo=roof_image if roof_image is not None and roof_image.rgb is not None else cover
if custom and ground_photo.rgb is None and (source/"gsi-aerial.tif").is_file():
    ground_photo=Cover(source/"gsi-aerial.tif",ORIGIN,SCALE,visible_only=True)
if custom and ground_photo.rgb is None and (source/"southland-ir.tif").is_file():
    ground_photo=Cover(source/"southland-ir.tif",ORIGIN,SCALE)
parking_evidence=None
station_stores={}
mapped_forecourts={}
if custom:
    from parking_sources import collect as parking_evidence_for
    from fuel_station_evidence import store_matches as match_fuel_stores
    parking_evidence=parking_evidence_for(ORIGIN,SCALE,PLAY)
    station_stores=match_fuel_stores(fuel_sites,buildings,parking_evidence["parcels"])
    parking_grass=ground_photo.vegetation() if ground_photo.rgb is not None else Polygon()
    mapped_forecourts=plan_mapped_forecourts(fuel_sites,canopy_ownership,all_polys,road_query,traffic_area,
                                             water,buildings,ORIGIN,SCALE,ground_photo,parking_evidence,
                                             station_stores,landmarks,parking_grass)
    canopy_shell=canopy_ownership.shell_filter()
    buildings=[row for row in buildings if not canopy_shell(*row)]
    unsplit_buildings=[row for row in unsplit_buildings if not canopy_shell(*row)]
    parts=[row for row in parts if not canopy_shell(*row)]
    open_accessories=[row for row in open_accessories if not canopy_shell(row[3],row[1],row[0])]
arcade_plans,arcade_piers=ground_plans(buildings)
world_arcades,covered_walks=recesses(buildings,transit_plans,ways,nodes) if custom else ({},Polygon())
from conserved_walks import fit as fit_row_walks
row_plans,row_walks,row_posts,row_evidence=fit_row_walks(buildings,ways,nodes,{**arcade_plans,**world_arcades}) if world_survey.get("conserved") else ({},Polygon(),[],{})
world_arcades.update(row_plans)
covered_walks=covered_walks.union(row_walks)
arcade_plans={**world_arcades,**arcade_plans}
street_level=[(key,t,arcade_plans.get(key,p)) for key,t,p in buildings]
building_union=unary_union([p for _,_,p in street_level]+arcade_piers+landmarks.reserved)
from local_context import CitySurvey
local=CitySurvey(source,city,ORIGIN,SCALE,VIEW)
if custom:
    from area_catalog import local_features
    from mapped_ground import merge_city_trails
    merge_city_trails(surveys,local_features(source,"trails",ORIGIN,SCALE),surface_roads,water,building_union,VIEW)
green=unary_union(parks).difference(roads).difference(building_union).difference(water)
if cover.rgb is not None and not custom:
    hard=unary_union([p for _,tag,p in all_polys if tag.get("amenity")=="parking" or tag.get("surface") in ("asphalt","concrete","paving_stones","gravel")])
    verges=cover.vegetation().intersection(VIEW).difference(roads.buffer(.3)).difference(building_union.buffer(.4)).difference(water).difference(hard)
    green=green.union(verges).intersection(VIEW)
    print("NAIP vegetation cover:",round(verges.area),"square metres",flush=True)
paths=unary_union(walks).difference(roads).difference(building_union).difference(water)
from world_cover import polygon_surface_owner
hard_cover=unary_union([poly for _,tag,poly in all_polys if tag.get("surface") in ("paved","asphalt","concrete","paving_stones","cobblestone","gravel")
                       and (not custom or polygon_surface_owner(tag))])
sidewalk_areas=[p for _,t,p in all_polys if t.get("area:highway")=="sidewalk" or
               t.get("footway")=="sidewalk" and (t.get("area:highway")=="footway" or t.get("area")=="yes" or t.get("type")=="multipolygon")]
mapped_sidewalk=unary_union([*sidewalk_paths,*sidewalk_areas]) if not custom else Polygon()
from neighborhood_walks import surface_entrance
if custom:
    from neighborhood_walks import street_walks,entrance_links,corner_crossings
    tagged_walks,inferred_walks=street_walks(road_query,surface_roads,surveys.hard,building_union,water,VIEW)
    mapped_sidewalk=union_all([tagged_walks,inferred_walks],grid_size=.025)
    entry_walks=entrance_links(nodes,node_tags,mapped_sidewalk.union(surveys.paths),building_union,surface_roads,water,ground.height)
    mapped_sidewalk=mapped_sidewalk.union(entry_walks)
if custom:stage(52,"Fitting sidewalks and paved surfaces")
if custom:progress_detail("Combining mapped sidewalks, paths and surveyed surfaces")
mapped_walks=unary_union([mapped_sidewalk,*paving[5],*paving[11],*paving[12],paths,surveys.paths])
surface_mask_union=cached_surface_union if custom else unary_union
block_planting=surface_mask_union([surface_roads,water,building_union,hard_cover,lot_pavement.surface,mapped_walks,state_cover.hard,state_cover.bare,state_cover.wet])
from sports_surfaces import pitch_finish
mapped_grass=unary_union([p for _,t,p in all_polys if number(t.get("layer"),0)==0 and
    (not t.get("highway") or t.get("area")=="yes") and (pitch_finish(t)=="turf" or t.get("surface")=="grass" or
    t.get("landcover")=="grass" or t.get("natural")=="grassland" or t.get("landuse") in ("grass","meadow") and not t.get("surface"))])
from planting import survey as regional_land_cover,regional_profile
regional_planting=regional_profile(ORIGIN,custom.get("countryCode","")) if custom else None
chesapeake=regional_land_cover(source,city,ORIGIN,SCALE,VIEW,include_woody=bool(regional_planting))
green=union_all([mapped_grass,Polygon() if custom else green,chesapeake.grass],grid_size=.025)
from world_cover import vegetation as broad_cover,field_finish
broad_grass,broad_woods,broad_shrub,broad_crop=broad_cover(source,ORIGIN,SCALE,include_cropland=True,aerial=ground_photo) if custom else (Polygon(),)*4
surveyed_woody=chesapeake.woodland.union(chesapeake.scrub)
green=green.union(broad_grass.intersection(VIEW).difference(surveyed_woody))
traced_grass=Polygon();traced_paths=Polygon()
mapped_woods=unary_union([p for _,t,p in all_polys if t.get("natural")=="wood" or t.get("landuse")=="forest"])
mapped_scrub=unary_union([p for _,t,p in all_polys if t.get("natural")=="scrub" or t.get("landuse")=="shrubbery"])
planting_canopy=chesapeake.woodland
if regional_planting in ("new england","atlantic south"):
    planting_canopy=unary_union([planting_canopy,mapped_woods,state_cover.forest,*cape.canopy])
mapped_woods=unary_union([mapped_woods,broad_woods.intersection(VIEW),chesapeake.woodland])
mapped_scrub=unary_union([mapped_scrub,broad_shrub.intersection(VIEW),chesapeake.scrub])
measured_sidewalks=[*lot_pavement.sidewalks,*(geom for (kind,_),geom in cape.surfaces.items() if kind=="Sidewalk")]
if custom and (ground_photo.rgb is not None or maryland_aerial.images):
    stage(52,"Tracing pavement and vegetation from imagery")
    # A fine orthophoto can resolve pedestrian surfaces around mapped centerlines.
    # Explicit surveyed or mapped footprints have priority over the reference image.
    from neighborhood_walks import imagery_walk_corridors
    corridors=imagery_walk_corridors(ways,nodes,[*measured_sidewalks,*lot_pavement.driveways,
        *(geom for (kind,_),geom in cape.surfaces.items() if kind=="Driveway")])
    corridor=unary_union(corridors).intersection(VIEW).difference(unary_union([roads,water,building_union,surveys.hard,cape.lawn]))
    traced_paths,_=maryland_aerial.measure(corridor,"mapped pedestrian pavement",lambda image:image.path_surface(corridor))
    if traced_paths is None:traced_paths=ground_photo.path_surface(corridor)
    if not traced_paths.is_empty:
        # These fixed-grid overlays share read-only input and preserve their individual precision.
        with ThreadPoolExecutor(max_workers=2) as workers:
            planting=workers.submit(union_all,[block_planting,traced_paths],grid_size=.025)
            walking=workers.submit(union_all,[mapped_walks,traced_paths],grid_size=.025)
            mapped_sidewalk=union_all([mapped_sidewalk,traced_paths],grid_size=.025)
            mapped_walks=walking.result()
            block_planting=planting.result()
        del walking,planting
    trace_ref=ground_photo
    # A leafy crown in the aerial reference cannot establish what covers the ground below it.
    # Snap the planting mask alongside the full-resolution exclusion.
    with ThreadPoolExecutor(max_workers=1) as worker:
        planting_mask=worker.submit(union_all,pieces(block_planting,"Polygon"),grid_size=.025)
        exclusions=surface_mask_union([block_planting,surveys.hard,cape.lawn,state_cover.forest,state_cover.scrub,cape.shrub_beds,*cape.canopy,mapped_woods,mapped_scrub])
        traced_grass=parking_grass.intersection(VIEW).difference(exclusions)
        if cover is not trace_ref and cover.rgb is not None and not state_cover.open_space.is_empty:
            # Use the coarser survey only where a full cell fits in mapped open space.
            inset=state_cover.open_space.difference(exclusions).buffer(-max(cover.dx,cover.dz)*.72)
            if not inset.is_empty:
                traced_grass=union_all([traced_grass,cover.vegetation().intersection(inset)],grid_size=.025)
        green=union_all([green,traced_grass],grid_size=.025)
        grass_mask=union_all(pieces(green,"Polygon")+pieces(state_cover.grass,"Polygon"),grid_size=.025)
        block_mask=planting_mask.result()
else:
    grass_mask=union_all(pieces(green,"Polygon")+pieces(state_cover.grass,"Polygon"),grid_size=.025)
    block_mask=union_all(pieces(block_planting,"Polygon"),grid_size=.025)
green=difference(grass_mask,block_mask,grid_size=.025)
green=unary_union(pieces(green,"Polygon"))
if not cape.lawn.is_empty or not surveys.hard.is_empty:
    # The newer planimetric lawn boundary takes precedence over earlier land cover.
    green=union_all([green,cape.lawn],grid_size=.025).difference(union_all([surveys.hard,surface_roads,water,building_union],grid_size=.025))
if custom and not cape.shrub_beds.is_empty:
    green=difference(green,cape.shrub_beds,grid_size=.025)
woodland=Polygon();shrubs=Polygon()
lawn=green
lawn_infill=Polygon()
pavement=sidewalk.difference(lawn)
if custom:
    stage(52,"Separating sidewalks, parking and natural ground")
    # Woody cover describes a habitat independently of the soil or grasses under its canopy.
    # A canopy outline alone does not classify a yard or a paved surface.
    def polygonal(geometry):
        return union_all(pieces(geometry,"Polygon"),grid_size=.025)
    def from_grid_overlay(geometry):
        # The fixed-grid difference already produced disjoint polygon interiors.
        if geometry.geom_type in ("Polygon","MultiPolygon"):return geometry
        return MultiPolygon(pieces(geometry,"Polygon"))
    open_lawns=union_all([p for _,t,p in all_polys
                          if t.get("leisure") in ("park","recreation_ground") and not t.get("surface")
                          and t.get("layer","0") in ("","0")],grid_size=.025)
    bare_ground=union_all([p for _,t,p in all_polys
         if (t.get("surface") in ("dirt","earth","ground","sand","gravel","fine_gravel","rubber","woodchips","mulch","compacted","unpaved","clay") and polygon_surface_owner(t))
         or t.get("landuse")=="flowerbed" or t.get("leisure")=="garden"
         or t.get("natural") in ("bare_rock","scree","sand","beach")
         or t.get("leisure")=="playground"],grid_size=.025)
    basins=union_all([p for _,t,p in all_polys if t.get("amenity")=="fountain"
                      and t.get("layer","0") in ("","0")],grid_size=.025)
    lawn_keepouts=(mapped_woods,mapped_scrub,chesapeake.overhanging,bare_ground,basins,surveys.hard)
    # Prepare independent ground and lawn exclusions while the road and lot
    # branch establishes which unclassified ground remains.
    with ThreadPoolExecutor(max_workers=1) as worker:
        protection=worker.submit(protected_surfaces,
            (hard_cover,mapped_walks,state_cover.wet,state_cover.bare),lawn_keepouts,water,pieces)
        # Unmapped yards and shores are not evidence of a concrete sidewalk.
        known_paving=unary_union([lot_pavement.surface,*[p for _,t,p in all_polys if t.get("surface") in ("asphalt","paved","concrete","paving_stones","cobblestone","sett")
                                                       and polygon_surface_owner(t)]])
        aisle_corridor=unary_union([line.buffer(width*.5+5.4) for _,tags,line,width,_ in road_query if tags.get("service")=="parking_aisle"])
        aisle_window=aisle_corridor.intersection(VIEW).difference(surface_mask_union([surface_roads,water,building_union,surveys.hard,mapped_walks,lawn]))
        traced_lots,_=maryland_aerial.measure(aisle_window,"mapped parking aisle pavement",lambda image:image.path_surface(aisle_window))
        if traced_lots is None:traced_lots=ground_photo.path_surface(aisle_window)
        known_paving=union_all([known_paving,traced_lots],grid_size=.025)
        walk_surface=mapped_sidewalk
        mapped_sand=unary_union([p for _,t,p in all_polys if t.get("natural") in ("beach","sand","dune","bare_rock")])
        # Coastal cover is a surface. Empty and lower-dimensional fragments from
        # clipping regional surveys must not be passed to GEOS as a coastal layer.
        def coastal_surface(geometry):
            if geometry.is_empty:return Polygon()
            if geometry.geom_type in ("Polygon","MultiPolygon") and geometry.is_valid:return geometry
            valid=geometry if geometry.is_valid else make_valid(geometry)
            polygons=pieces(valid,"Polygon")
            return union_all(polygons,grid_size=.025) if polygons else Polygon()
        coastal_source=union_all([coastal_surface(state_cover.bare),coastal_surface(mapped_sand)],grid_size=.025)
        pavement_surface=coastal_surface(pavement)
        coast=Polygon()
        if not coastal_source.is_empty and not pavement_surface.is_empty:
            from shapely import intersection
            coast=coastal_surface(intersection(coastal_source,pavement_surface,grid_size=.025))
            for excluded in (known_paving,mapped_walks,building_union):
                if coast.is_empty:break
                surface=coastal_surface(excluded)
                if not surface.is_empty:coast=coastal_surface(difference(coast,surface,grid_size=.025))
        lots=pavement.intersection(known_paving).difference(walk_surface).difference(building_union)
        if not surveys.hard.is_empty:
            lots=lots.difference(surveys.hard);coast=coast.difference(surveys.hard)
        remaining=pavement.difference(unary_union([coast,lots,walk_surface,building_union,surveys.hard]))
        remaining=polygonal(remaining)
        protected_ground,protected_lawn=protection.result()
    apron_keepouts=(protected_ground,*lawn_keepouts)
    available=from_grid_overlay(difference(remaining,protected_ground,grid_size=.025))
    def habitat(*sources):
        matched=available.intersection(union_all(sources,grid_size=.025))
        return polygonal(matched)
    shrubs=habitat(state_cover.scrub,mapped_scrub,cape.shrub_beds)
    woodland=from_grid_overlay(difference(habitat(state_cover.forest,mapped_woods),shrubs,grid_size=.025))
    remaining=from_grid_overlay(difference(remaining,polygonal(unary_union([woodland,shrubs])),grid_size=.025))
    progress_detail("Checking sidewalks and road crossings")
    # Restore narrow continuity in existing street walks before the ground slabs are drawn.
    if not remaining.is_empty:
        from neighborhood_walks import sidewalk_seams,surveyed_walk_recesses
        from grade_separation import ground_road_surface
        walk_roads=ground_road_surface(surface_roads,on_ground,decks)
        driveway_clear=unary_union([*lot_pavement.driveways,*(geom for (kind,_),geom in surveys.surfaces.items()
                                        if kind=="Driveway")])
        curb_support=union_all([walk_surface,*(geom for (kind,_),geom in surveys.surfaces.items()
                                              if kind=="Sidewalk")],grid_size=.025)
        seams=remaining.intersection(surveys.paths.buffer(.95)).intersection(surface_roads.buffer(1.05)).difference(protected_ground)
        joined_walks=sidewalk_seams(walk_roads,curb_support,remaining.difference(protected_ground.union(driveway_clear)))
        seams=polygonal(union_all([seams,joined_walks],grid_size=.025))
        if not seams.is_empty:
            seams=area_difference(seams,surveyed_walk_recesses(walk_roads,measured_sidewalks))
        crossing_strips=[]
        for node,marker in node_tags.items():
            if marker.get("highway")!="crossing" or node not in road_nodes:continue
            q=Point(nodes[node])
            if not VIEW.covers(q):continue
            _,_,line,width,_=min(road_query,key=lambda road:road[2].distance(q))
            d=line.project(q)
            a=line.interpolate(max(0,d-.6));b=line.interpolate(min(line.length,d+.6))
            length=a.distance(b)
            if length<.1:continue
            reach=width/2+4
            x=(a.y-b.y)*reach/length;z=(b.x-a.x)*reach/length
            crossing_strips.append(LineString([(q.x-x,q.y-z),(q.x+x,q.y+z)]).buffer(1.65,cap_style=2))
        if crossing_strips and not surveys.paths.is_empty:
            # Carry each dropped kerb to the road across short unclassified margins.
            # Stop at surveyed surfaces and retain classified gardens, shore and wet ground.
            links=remaining.intersection(union_all(crossing_strips,grid_size=.025))
            links=links.intersection(surveys.paths.buffer(3.2)).intersection(surface_roads.buffer(3.2))
            links=links.difference(unary_union([state_cover.wet,state_cover.bare,hard_cover]))
            seams=polygonal(union_all([seams,links],grid_size=.025))
        if not seams.is_empty:
            walk_surface=union_all([walk_surface,seams],grid_size=.025)
            remaining=from_grid_overlay(difference(remaining,seams,grid_size=.025))
    asphalt_entries = [road.footprint for road in road_grade_inputs
        if grade_kind(road.tags) == "ground" and road.tags.get("surface") == "asphalt"]
    matched_aprons = connected_parking_aprons(lot_pavement.unspecified_parking.values(), asphalt_entries,
                                              union_all([building_union, water],grid_size=.025))
    # Match narrow unclassified seams at the indicated apron edge while keeping the same collision datum.
    if not matched_aprons.is_empty:
        apron_seams = remaining.intersection(matched_aprons.buffer(.75)).difference(surface_roads)
        remaining = remaining.difference(apron_seams)
        for p in pieces(apron_seams,"Polygon"):
            flat("Paved lots",p,.115,rgb("5e6060"),4,True)
    stage(52,"Tracing lawn and frontage margins")
    with ThreadPoolExecutor(max_workers=1) as worker:
        clipped_walk=worker.submit(clip_walk_pavement,pavement,walk_surface,building_union,surveys.hard)
        traced_margin=lawn_margins(remaining,open_lawns,chesapeake.grass,protected_lawn,ground_photo)
        if ground_photo.nir is not None and not chesapeake.grass.is_empty:
            pitches=[p for _,t,p in all_polys if t.get("leisure") in ("pitch","track","stadium")]
            turf_keepouts=union_all([protected_lawn,chesapeake.other_impervious,chesapeake.woodland,*pitches],grid_size=.025)
            connected=connected_lawn_margins(area_difference(remaining,traced_margin),lawn,
                                             chesapeake.grass,turf_keepouts,ground_photo)
            if not connected.is_empty:
                traced_margin=union_all([traced_margin,connected])
                surveys.sources["connectedLawnMarginM2"]=round(connected.area,1)
        pavement=clipped_walk.result()
    lawn_infill=unary_union(pieces(traced_margin,"Polygon"))
    if not lawn_infill.is_empty:
        # Preserve the admitted contour in both owners after the split.
        remaining=remaining.difference(lawn_infill)
        lawn=lawn_infill.union(lawn)
        surveys.sources["corroboratedLawnMarginM2"]=round(lawn_infill.area)
    rendered_apron=Polygon()
    if not basins.is_empty and not chesapeake.other_impervious.is_empty:
        apron=fountain_apron(remaining,open_lawns,basins,chesapeake.other_impervious,protected_lawn,ground_photo)
        rendered_apron_parts=[]
        for p in pieces(apron,"Polygon"):
            flat("Mapped paving",p,.115,rgb("96958e"),118,True,on_emitted=rendered_apron_parts.append)
        if rendered_apron_parts:
            rendered_apron=unary_union(rendered_apron_parts)
            remaining=remaining.difference(rendered_apron)
            surveys.sources["corroboratedFountainPavingM2"]=round(rendered_apron.area)
    gray, brick = galleria_apron_join(
        ways, ORIGIN, SCALE, remaining,
        (protected_lawn, lawn, walk_surface, surface_roads, building_union))
    if not gray.is_empty or not brick.is_empty:
        remaining = remaining.difference(union_all([gray, brick]))
        for finish, color, mode in ((gray,"96958e",118),(brick,"868279",119)):
            for part in pieces(finish, "Polygon"):
                flat("Mapped paving", part, .115, rgb(color), mode, True)
        surveys.sources["reviewedGalleriaPavingJoinM2"] = round(gray.area + brick.area, 1)
    classified_frontage=frontage_hardscape(remaining,surveys.surfaces.get(("Sidewalk","Concrete"),Polygon()),
                                          chesapeake.other_impervious,ground_photo)
    if not classified_frontage.is_empty:
        remaining=remaining.difference(classified_frontage)
        for p in pieces(classified_frontage,"Polygon"):
            flat("Unclassified ground",p,.115,rgb("89847a"),118,True)
        surveys.sources["corroboratedImperviousFrontageM2"]=round(classified_frontage.area)
    # The reviewed boundary owns exposed bed ground. Individual plants are
    # inferred later within the finished bed and its pedestrian clearances.
    reviewed_bed=galleria_planting_bed(ways,ORIGIN,SCALE,VIEW)
    if not reviewed_bed.is_empty:
        for mask in (protected_ground,surveys.hard,water,basins,building_union,surface_roads,bare_ground,
                     mapped_grass,cape.lawn,state_cover.grass):
            if not reviewed_bed.disjoint(mask):
                reviewed_bed=reviewed_bed.difference(mask)
        reviewed_bed=union_all([area_intersection(reviewed_bed,lawn),area_intersection(reviewed_bed,remaining)])
        if not reviewed_bed.is_empty:
            # Each owner is cut independently against the same reviewed bed.
            with ThreadPoolExecutor(max_workers=1) as worker:
                soil=worker.submit(area_difference,remaining,reviewed_bed)
                lawn=area_difference(lawn,reviewed_bed)
                lawn_infill=area_difference(lawn_infill,reviewed_bed)
                remaining=soil.result()
    # Give mapped and reviewed finishes the first claim on their footprints.
    if not rendered_apron.is_empty:
        fringe=fountain_apron_fringe(remaining,rendered_apron,open_lawns,basins,chesapeake.other_impervious,
                                    water,(*apron_keepouts,lawn,walk_surface,surface_roads,building_union),ground_photo)
        rendered_fringe_parts=[]
        for p in pieces(fringe,"Polygon"):
            flat("Mapped paving",p,.115,rgb("96958e"),118,True,on_emitted=rendered_fringe_parts.append)
        if rendered_fringe_parts:
            rendered_fringe=unary_union(rendered_fringe_parts)
            remaining=remaining.difference(rendered_fringe)
            surveys.sources["corroboratedFountainPavingFringeM2"]=round(rendered_fringe.area,1)
    lawn_join=shared_lawn_edge(lawn,lawn_infill,remaining,transit_cut,pieces)
    soil_with_fields=remaining
    from temperate_ground import mapped_route_corridors
    fields=field_finish(broad_crop,remaining,building_union,all_polys,
                        (protected_lawn,state_cover.hard,chesapeake.other_impervious,transit_cut,parking_grass,*cape.canopy),
                        mapped_route_corridors(ways,nodes))
    if not fields.is_empty:
        remaining=remaining.difference(fields)
        flat_ground_area("District finish earth cropland",fields,.115,rgb("fff5df"),0)
    for geom,layer,tone,mode in [(woodland,"Woodland ground","687249",0),(shrubs,"Shrub beds","65824b",0),(coast,"Coastal ground","c5b995",0),(lots,"Paved lots","797b78",4),(remaining,"Unclassified ground","978e77",0)]:
        flat_ground_area(layer,geom,.115,rgb(tone),mode)
flat_ground_area("Sidewalks",pavement,.12,rgb("c2bdaf"),5)
flat_ground_area("Gardens",lawn,.12,rgb("76994f"),6)
if custom and not lawn_join.is_empty:
    emit_shared_lawn_edge(lawn_join,ground,group,pieces)
flat_ground_area("Walkways",paths,.14,rgb("cdbda6"),5,False)
if frederick:
    corridor=unary_union([ls.buffer(w/2+3.2) for _,t,ls,w,_ in road_query
                         if t.get("name") in ("North Market Street","South Market Street","East Patrick Street","West Patrick Street")])
    paving[11].append(corridor.intersection(box(-300,-245,300,340)).difference(unary_union(paving[5])))
already=Polygon()
from fuel_station_evidence import reviewed_forecourt_asphalt
reviewed_asphalt=reviewed_forecourt_asphalt(fuel_sites,buildings,ORIGIN,SCALE,lot_pavement.unspecified_parking)
concrete_aprons=[]
concrete_walks=[]
driveway_joins=None
if custom:
    stage(52,"Meshing surveyed sidewalks and paving")
    from driveway_grade import DrivewayJoins
    calming={"bump","hump","cushion","table","yes","island","raised_crossing"}
    protected_grade=union_all([
        carved_roads,carriageways.pedestrian,transit_cut,
        *(deck.footprint for deck in decks.values()),
        *(p for _,tag,p in all_polys if tag.get("traffic_calming") in calming),
        *(Point(nodes[n]).buffer(3.) for n,tag in node_tags.items()
          if n in nodes and tag.get("traffic_calming") in calming),
        *(LineString([nodes[n] for n in refs if n in nodes]).buffer(2.)
          for tag,refs in ways.values() if tag.get("traffic_calming") in calming
          and sum(n in nodes for n in refs)>=2),
    ])
    driveway_joins=DrivewayJoins(road_grade_inputs,
        [p for (kind,_),p in surveys.surfaces.items() if kind=="Driveway"],ground.height,protected_grade)
survey_surfaces,survey_areas=draw_surfaces(surveys,land,surface_roads,building_union,flat,pieces,rgb,ground_photo,
                                        reviewed_parking_asphalt=reviewed_asphalt,
                                        concrete_aprons=concrete_aprons if custom else None,
                                        connected_aprons=matched_aprons if custom else None,
                                        concrete_walks=concrete_walks if custom else None,
                                        broom=bool(custom and custom.get("countryCode")=="US"),
                                        progress=progress_detail if custom else None,driveway_joins=driveway_joins)
already=survey_surfaces
for (mode,tint),mapped_surface in lot_pavement.groups.items():
    geom=mapped_surface.intersection(sidewalk).difference(building_union).difference(already)
    for p in pieces(geom,"Polygon"):
        flat("Mapped paving",p,.152,rgb(tint),mode,False)
    already=already.union(geom)
for mode in (12,11,5):
    # Boolean intersections at a kerb can include isolated lines and points.
    # Paving operates on area, so discard lower-dimensional contacts before subtraction.
    footprint=unary_union(list(pieces(unary_union(paving[mode]).intersection(sidewalk).difference(building_union),"Polygon")))
    geom=footprint
    if not footprint.is_empty:
        exclusion=unary_union(list(pieces(lawn,"Polygon"))+list(pieces(already,"Polygon")))
        geom=footprint.difference(exclusion)
    for p in pieces(geom,"Polygon"):
        flat("Mapped paving",p,.152,rgb({12:"82827c",11:"a36f58",5:"bcb9ac"}[mode]),mode,False)
    already=already.union(geom)

if custom:stage(52,"Preparing storefronts and building access")
stone=["dfc6a3","d3bfaa","c6bbad","dbc8b3","cab599","d4c6b4"]
brick=["c08468","b77a60","c6967e","c99d82","b58d76"]
glass=["a2b4b9","abbfc2","a2b6bf","b0bdc4"]
from roof_forms import (build as build_roof,roof_color,roof_finish,FINISH_TONES,CONCRETE,SHAPES,bearing,
                        documented_rise,level_based_top)
from upper_facades import build as upper_bays, punched_masonry_sash
from local_roof_learning import (NATIVE_FORM, ORDINARY_REGIONAL_FAMILIES, fitted_label,
                                 group_for as roof_learning_group, has_dimensions as roof_dimensions,
                                 mapped_form as mapped_roof_form, registered_footprint)
from street_carpentry import byerly_upper
from building_evidence import matched as match_evidence, LOWER_REGENT, QUADRANT, LISTINGS
from roof_heights import Heights, fallback_options, measured_training_height
from street_fronts import (Frontages, delmonico_porch, entry_surface_coverage,
                           inferred_entry_surface_coverage, fit_shop_grade, RETAIL_RECESS_DEPTH, SHOP_THRESHOLD)
from facade_records import FacadeSurvey, address_key, landmark_for, surface as survey_surface
from facade_learning import context as facade_context, shadow_material
from shapely.strtree import STRtree
display_footprints=STRtree([p for _,tag,p in all_polys if tag.get("advertising")=="screen" and tag.get("support")=="wall_mounted"])
from area_surveys import region as survey_region
style_city=survey_region(*ORIGIN) if custom else city
heights=Heights(city,ORIGIN,SCALE,source);frontages=Frontages(street_level,road_query)

from frontage_recovery import ACCESSORY_BUILDINGS, SERVICE as frontage_service, occupied_place_owners, occupied_public_place, surveyed_frontage_use
from frontage_recovery import assess as assess_frontage, assessment as frontage_assessment, public_access as public_entry_access
from frontage_evidence import street_key
from residential_approach import SetbackApproaches, setback_owner

rendered_entry_approach=entry_surface_coverage(pavement,classified_frontage if custom else None,
                                                surveys.paths,survey_surfaces)
inferred_entry_approach=inferred_entry_surface_coverage(pavement,classified_frontage if custom else None,
                                                        surveys.paths,survey_surfaces)

def addressed_entry_grade(edge,axis,*,continuous=False,surveyed_frontage=False):
    """Fit a shallow, locally level threshold to a verified pedestrian approach."""
    a,b=edge
    span=math.dist(a,b)
    dx,dz=(b[0]-a[0])/span,(b[1]-a[1])/span
    walk_sources=(mapped_walks,pavement,surveys.paths)
    if surveyed_frontage:
        walk_sources=(*walk_sources,classified_frontage)
    if continuous:
        depth=.95 if surveyed_frontage else .65
        approach=Polygon([(a[0]+dx*u+dz*d,a[1]+dz*u-dx*d)
                          for u,d in ((axis-.43,.23),(axis+.43,.23),
                                      (axis+.43,depth),(axis-.43,depth))])
        if any(blocker.intersects(approach) for blocker in (building_union,surface_roads,water)):
            return None
        # Use the rendered pavement mask. A survey trace can extend past a
        # clipped sidewalk slab, so require both records for its contribution.
        if not rendered_entry_approach(approach,surveyed_frontage):
            return None
    grades=[]
    for u in (axis-.42,axis,axis+.42):
        for depth in (.23,.42,.65):
            x,z=a[0]+dx*u+dz*depth,a[1]+dz*u-dx*depth
            point_=Point(x,z)
            if (building_union.covers(point_) or not any(walk.covers(point_) for walk in
                    walk_sources)):
                return None
            grades.append(ground.height(x,z)+.14)
    center=grades[4]
    if max(grades)-min(grades)>.12:
        return None
    # Seat the solid threshold slightly above the walk at its exposed lip.
    return center+.025
neighbor_sources={id(poly):(key,tags_,poly) for key,tags_,poly in buildings}
neighbor_sources.update({id(arcade_plans[key]):(key,tags_,poly) for key,tags_,poly in buildings if key in arcade_plans})
neighbor_tops={}
def known_neighbor_top(poly):
    identity=id(poly)
    if identity not in neighbor_tops:
        _,tags_,outline=neighbor_sources.get(identity,(None,{},poly))
        height=number(tags_.get("height"),0) if not tags_.get("_mlHeight") else 0
        if not 1.5<=height<=500:
            municipal=heights.match(outline,count=False)
            height=municipal[0] if municipal else tags_.get("_ovHeight")
        point=outline.centroid
        neighbor_tops[identity]=(ground.measured_height(point.x,point.y)+height
                                 if isinstance(height,(int,float)) and 1.5<=height<=500 else None)
    return neighbor_tops[identity]
survey_parents={t["_parentOsm"] for _,t,_ in buildings if t.get("_parentOsm")}
parent_shapes={k:p for k,_,p in unsplit_buildings if k in survey_parents}
survey_frontages=Frontages(unsplit_buildings,road_query) if survey_parents else None
family_heights={}
child_heights={}
for child_key,tags_,shape_ in buildings:
    parent_key=tags_.get("_parentOsm")
    if parent_key:
        bounds_height=heights.get(shape_)
        child_heights[child_key]=bounds_height
        if bounds_height:family_heights[parent_key]=max(family_heights.get(parent_key,0),bounds_height)
survey=FacadeSurvey(source,city,ORIGIN,SCALE,buildings)
from storefronts import collect,paint_atlas
from shop_sign_parts import mount as mount_sign
blade_faces=[]
places,shop_signs,print_context=collect(ROOT,RES,PLAY,buildings,road_query,node_tags,nodes,ways,all_polys,ground,source,arcade_plans)
from lidar_roofs import RoofSurface,SurveyRoof,part_height
from lidar_steps import split as split_lidar_steps,facade_split as steps_facade_split
roof_samples=RoofSurface(source/"roof-surface.tif",ORIGIN,SCALE) if (left_hand or custom) else None
evidence_path=source/"building-evidence.json"
building_evidence=json.loads(evidence_path.read_text(encoding="utf8")) if evidence_path.exists() else {}
exterior_references = source/"DiscoveredLandmarks"/"references.json"
wall_estimates = {site["osm"]:site["wallToneEstimate"] for site in
                  (json.loads(exterior_references.read_text("utf8"))["sites"] if custom and exterior_references.exists() else [])
                  if site.get("wallToneEstimate")}

tenants=collections.defaultdict(list)
for sign in shop_signs:
    if sign.get("building"):tenants[sign["building"]].append(sign)

def tenant_wall_addresses(signs, outline):
    addresses=set()
    for sign in signs:
        origin=sign.get("sourceOsm","")
        if not origin.startswith("node/"):continue
        uid=origin[5:]
        tags=node_tags.get(uid,{})
        if (uid in nodes and tags.get("addr:housenumber") and tags.get("addr:street")
                and tags.get("level","0") in ("0","") and tags.get("location")!="underground"
                and outline.covers(Point(nodes[uid]))):
            addresses.add(address_key(tags["addr:housenumber"],tags["addr:street"]))
    return addresses
parcel_records={}
part_records={}
foundation_fronts=[]
foundation_entry_footprints=[]
public_frontage_approaches=[]
walkup_plaques={}
stock_portals={}
architecture={}
window_tiles=collections.defaultdict(collections.Counter)
recovered_window_tiles=collections.defaultdict(list)
from dutch_buildings import Survey as DutchSurvey
dutch_survey=DutchSurvey(source,ORIGIN,SCALE)
from building_parts import LandUse, LoadingAccess, assembly, convenience_entrance, program, terrace_entries
from regional_street_kits import select as select_street_kit
from reviewed_art import (frontage as reviewed_frontage, emit_fascia,
                          SHOP_FASCIA_BACKING_DEPTH, SURVEYED_FASCIA_BACKING_DEPTH)
from restaurant_fronts import evidence as restaurant_evidence, match as match_restaurant, front as restaurant_front
from service_cafes import (select as select_service_cafe, layout as cafe_layout, front as cafe_front,
                           restaurant_display, insert_confirmed_display)
from commercial_donors import detached_hip as detached_restaurant_hip
from finish_observations import FIELD_MATERIALS, FinishObservations, dress as dress_finish
finish_observations=FinishObservations(ORIGIN,SCALE) if custom else None
from preservation_records import PreservationIndex
from elevation_plan import (design as design_elevations, period_row, doorstep, dressed_front,
                            mid_atlantic_home, mid_atlantic_row, display_profile)
preservation = PreservationIndex(ORIGIN,SCALE,PLAY.bounds) if custom else None
from street_carpentry import Elevation, schedule as street_schedule, street_edge, row as row_elevation, shop as shop_elevation, dock as dock_elevation, recess_plan, setback_house, street_parapet, turret_fronts, covered_entry, SURVEY
import opening_clearance as clearance
from lot_structures import (Fixture, LotAccess, street_details, fit_gate, garage_shell,
                            shed_entry, shed_finish, shed_joinery, shed_roof)
from regional_catalog import for_bake as select_regional_catalog
regional_catalog=select_regional_catalog(os.environ.get("BOROUGH_AREA_JOB"),custom.get("catalogIdentity")) if custom else None
site_parts=Fixture(group,face,regional_catalog)
if custom:
    from mapped_barriers import plan as plan_barriers, fence as bake_fence
    from motorway_roadside import MotorwayRoadside, guardrail as bake_guardrail, jersey as bake_jersey
    from grade_separation import ground_road_surface
    barrier_roads=ground_road_surface(surface_roads,on_ground,decks)
    barrier_access=unary_union([barrier_roads,*lot_pavement.driveways,
                                *[geom for (kind,_),geom in surveys.surfaces.items() if kind=="Driveway"]])
    motorway=MotorwayRoadside(road_query,ways,nodes,node_tags,VIEW,
        unary_union([roads,*shoulder_surfaces.values()]),
        unary_union([barrier_access,surveys.paths,mapped_walks]),water,building_union,decks.values(),ground)
    mapped_barriers=plan_barriers(ways,nodes,node_tags,gate_widths,VIEW,building_union,
                                 barrier_access,decks.values(),ground,
                                 unary_union(public_barrier_roads).intersection(barrier_roads),motorway=motorway)
    inferred_motorway_barriers=motorway.infer(mapped_barriers)
    mapped_barriers.extend(inferred_motorway_barriers)
    access_barriers=STRtree([line for row in mapped_barriers for line in row.lines])
else:
    access_barriers=STRtree([LineString([nodes[n] for n in rr if n in nodes]) for tag,rr in ways.values()
        if tag.get("barrier") in ("fence","wall","retaining_wall","hedge","guard_rail") and sum(n in nodes for n in rr)>1])
lot_access=LotAccess(road_query,frontages.solids,water,access_barriers,ground)
loading_access=LoadingAccess(road_query)
front_road_index=STRtree([row[2] for row in road_query])
from frontage_evidence import FrontageIndex
from street_face_openings import build as observed_street_openings, grounded_part_eave, grounded_part, same_wall
from survey_joinery import storefront as surveyed_shop, upper as surveyed_upper, dress_covers, shop_intervals
frontage_index=FrontageIndex(ORIGIN,SCALE,buildings,road_query,places,city,source,PLAY.bounds) if custom else None
occupied_places=occupied_place_owners(frontage_index.solids,buildings,nodes,node_tags) if frontage_index else {}
mid_atlantic=bool(custom and custom.get("countryCode")=="US" and -77.8<ORIGIN[0]<-74.3 and 38.6<ORIGIN[1]<40.65)
land_use=LandUse(all_polys if custom else [])
large_site_service=ServiceApproaches(road_query,frontages.solids,ground.height,
                                     lambda sweep:sweep.intersects(water) or len(access_barriers.query(sweep,predicate="intersects"))) if custom else None
from roof_fixtures import RoofFixtures
roof_fixtures=RoofFixtures(nodes,node_tags,ways)
entrance_ids=[n for n,t in node_tags.items() if surface_entrance(t)]
entrance_points=STRtree([Point(nodes[n]) for n in entrance_ids])
walk_approaches=[]
if custom and not custom.get("quickBuild"):
    for tag,refs in ways.values():
        if tag.get("highway") not in ("footway","path","steps") or tag.get("footway") in ("sidewalk","crossing"):continue
        if tag.get("indoor")=="yes" or tag.get("tunnel")=="yes" or tag.get("bridge")=="yes" or tag.get("level","0")!="0":continue
        coords=[nodes[n] for n in refs if n in nodes]
        if len(coords)<2 or coords[0]==coords[-1]:continue
        path=LineString(coords)
        for end in (0.,path.length):
            terminal=path.interpolate(end)
            approach=path.interpolate(min(2.,path.length) if end==0 else max(0.,end-2.))
            walk_approaches.append((terminal,approach))
walk_ends=STRtree([end for end,_ in walk_approaches])
def active_shop(t):
    return t.get("shop") not in (None,"vacant","no") or t.get("amenity") in ("restaurant","cafe","bank","bar","pub","pharmacy","fast_food","ice_cream")
shops=STRtree([Point(nodes[k]) for k,t in node_tags.items() if active_shop(t) and t.get("level","0") in ("","0")])
retail_fronts=set()
def simple_outbuilding(t,p):
    return t.get("building") in ACCESSORY_BUILDINGS or (
        t.get("building")=="yes" and p.area<16 and not any(t.get(k) for k in ("shop","building:use","height","building:levels","addr:housenumber")))
from facade_photos import FacadePhotos
from house_fronts import (build as house_front, confirmed_threshold, entrance_wall_ring, entry_steps,
                          opening_clear as house_opening_clear, portico_landing, door_half_width)
from regional_homes import (assessor_dimensions, choose as choose_regional_house, cottage_approach,
                            mapped_mobile, porch_outline, porch_style, region as residential_region, story_count)

cottage_decks=[]
cottage_pavement=None
covered_entry_walks=None
from residential_roofs import HouseRoof
driveways=STRtree([LineString([nodes[n] for n in refs if n in nodes]) for tag,refs in ways.values()
                   if tag.get("service")=="driveway" and sum(n in nodes for n in refs)>=2])
photo_bounds=None
vehicles=VehicleEntries(nodes,node_tags,driveways)
garage_entrances=GarageEntrances(ways,nodes,node_tags) if any(is_garage(t) for _,t,_ in buildings) else None
porch_index=STRtree([p for p,_,_,_ in open_accessories])
garage_index=STRtree([p for p,_ in garage_parts])
part_centres = STRtree([part.representative_point() for _, _, part in parts])
raised_link_tops={}
def raised_link_opening_bound(poly):
    """Bound only links that reach the renderer's ordinary level fallback."""
    ident=id(poly)
    if ident not in raised_link_tops:
        key,tags_,outline=neighbor_sources.get(ident,(None,{},poly))
        levels=number(tags_.get("building:levels"),0)
        lowest=number(tags_.get("building:min_level"),0)
        raised=(key is not None and outline is poly and number(tags_.get("layer"),0)>0 and 1<=lowest<levels<=4
                and tags_.get("building")=="yes" and tags_.get("roof:shape","flat") in ("","flat")
                and not any(tags_.get(k) for k in ("height","_mlHeight","_structureHeight","_ovHeight","wikidata",
                                                  "roof:height","roof:levels","roof:min_height","_parentOsm","_plateau",
                                                  "historic","heritage","amenity","building:use","parking"))
                and key not in fuel_shops and key not in arcade_plans
                and not landmark_for(tags_.get("_osm","way/"+key),tags_)[0]
                and not len(part_centres.query(outline,predicate="covers"))
                and not any(len(index.query(outline,predicate="intersects")) for index in (porch_index,garage_index)))
        bound=None
        # Registered or modelled heights can supersede the level fallback,
        # including a CityJSON roof on an otherwise unremarkable OSM outline.
        if raised and not heights.match(outline,count=False) and not dutch_survey.match(outline):
            at=outline.centroid
            measured=ground.measured_height(at.x,at.y)+ground.datum
            surveyed=roof_samples is not None and roof_samples.samples(outline,measured,ortho=ground_photo) is not None
            if not surveyed:
                # Use the same level height and playable datum as the shell,
                # but cover a possible residential fit before use is resolved.
                points=roof_samples.samples(outline,measured,house=True,ortho=roof_image) if roof_samples else None
                model=HouseRoof(outline,points,conservative=not tags_.get("roof:shape")) if points is not None else None
                fitted=model.ridge() if model else None
                bound=ground.height(at.x,at.y)+max(level_based_top(tags_,number),fitted or 0)+.36
        raised_link_tops[ident]=bound
    return raised_link_tops[ident]

quick_photos=bool(custom and custom.get("quickBuild"))
if quick_photos:
    photo_bounds=",".join(f"{v:.6f}" for v in
        (ORIGIN[0]-HX/SCALE[0],ORIGIN[1]-HZ/SCALE[1],ORIGIN[0]+HX/SCALE[0],ORIGIN[1]+HZ/SCALE[1]))
elif custom:
    from urllib.parse import parse_qs,urlparse
    photo_bounds=parse_qs(urlparse(json.loads((source/"sources.json").read_text())["osm"]).query)["bbox"][0]
elif not custom and (os.environ.get("BOROUGH_SURVEY_PHOTOS") or os.environ.get("MAPILLARY_ACCESS_TOKEN")):
    photo_bounds=",".join(str(value) for value in (ORIGIN[0]-(HX+80)/SCALE[0],ORIGIN[1]-(HZ+80)/SCALE[1],
                                                  ORIGIN[0]+(HX+80)/SCALE[0],ORIGIN[1]+(HZ+80)/SCALE[1]))
if custom:stage(54,"Registering street photographs")
photos=FacadePhotos(buildings,ORIGIN,SCALE,ground,photo_bounds,quick=quick_photos,
                    survey_detail=bool(custom and not quick_photos))
from reference_fronts import elevations,build as reference_front
from captioned_fronts import discover as discover_captioned_fronts, apply as apply_captioned_front
from building_photo_links import BuildingPhotos
if custom:stage(55,"Checking address-captioned street photographs")
building_photos=BuildingPhotos(source,city,ORIGIN,SCALE,buildings,PLAY,(
    (tags["addr:housenumber"],tags["addr:street"],nodes[node]) for node,tags in node_tags.items()
    if node in nodes and tags.get("addr:housenumber") and tags.get("addr:street"))) if custom else None
photos.commons_references={}
captioned_fronts=discover_captioned_fronts(source,city,custom,ORIGIN,SCALE,buildings,road_query,survey,shop_signs,
    report=photos.commons_references) if custom else {}
if photos.commons_references and photos.commons_references.get("status")!="local only":
    refs=photos.commons_references
    found=len({item['page'] for item in refs['references']+refs.get('streetSearchReferences',[])})
    activity(f"Linked {found} address-matched Commons photograph(s), decoded {refs['previewsDecoded']} reference previews · nearby search {refs['status']}")
reference_models={}
prior_facades=collections.defaultdict(list)
if custom and (source/"previous-facades.json").exists() and (source/"previous-ground.json").exists():
    previous=json.loads((source/"previous-ground.json").read_text(encoding="utf-8-sig"))
    prior_ground=Ground.__new__(Ground)
    prior_ground.x,prior_ground.z,prior_ground.step=previous["x"],previous["z"],previous["step"]
    measured=previous.get("measuredValues")
    prior_ground.values=np.asarray(measured if measured is not None else np.asarray(previous["values"])/previous.get("reliefScale",1)).reshape(previous["rows"],previous["cols"])
    report=json.loads((source/"previous-facades.json").read_text(encoding="utf-8-sig"))
    for row in report.get("photos",[]):
        if not row.get("sourceWall") or not row.get("page") or not row.get("license"):continue
        identity=row.pop("building");row.pop("licenseURL",None);prior_facades[identity].append(row)
ref_cache=source/"BuiltinPhotos"/city/"profiles.json"
previous_models=json.loads(ref_cache.read_text(encoding="utf8")) if not custom and not photo_bounds and ref_cache.is_file() else {}
london_roofs=[]
sparse_nz=bool(custom and custom.get("countryCode")=="NZ" and building_union.area/VIEW.area<.24 and len(buildings)/VIEW.area*1e6<1000)
in_london=-.52<=ORIGIN[0]<=.34 and 51.28<=ORIGIN[1]<=51.70
fuel_shops={};fuel_doors={}
if custom:
    from fuel_station_evidence import fascia_backing as fuel_fascia_backing, fuel_display
    from fuel_station_evidence import profile_for as fuel_profile_for, shop_front as fuel_shop_front
    from fuel_station_evidence import store_sign as fuel_store_sign
    from fuel_station_evidence import storefront_roof_height
    for station_key,station_tags,station_point,station_roof,_ in fuel_sites:
        if station_key in station_stores:
            store_key,_=station_stores[station_key]
            anchor=station_point if station_roof is None else station_roof.centroid
            fuel_shops[store_key]=(anchor,fuel_profile_for(station_key,station_tags),station_key)
def step_blocked(pad):
    return (pad.intersects(surface_roads) or pad.intersects(water) or pad.intersects(transit_cut) or
            any(len(index.query(pad,predicate="intersects"))
                for index in (frontages.solids,access_barriers,porch_index,garage_index)))

# Both authored frontage fitters read the same finished walking surfaces.
street_walk=None
setback_approaches=None
setback_reserved=[]
setback_obstacles=None
for building_index,(key,t,p) in enumerate(buildings):
    if building_index%max(1,len(buildings)//8)==0:
        stage(56+int(16*building_index/max(1,len(buildings))),f"Modelling buildings · {building_index+1} of {len(buildings)}")
    structure_ground=ground.height(p.centroid.x,p.centroid.y)
    measured_base=ground.measured_height(p.centroid.x,p.centroid.y)
    opening_stats=clearance.begin(key,frontages.solids if custom else None,owner=arcade_plans.get(key,p),
        blank=bool(custom and any(t.get(k)=="no" for k in ("building:windows","windows"))),
        roof_top=known_neighbor_top if custom else None,base=measured_base)
    if custom:
        part_shapes=[index.geometries[i] for index in (porch_index,garage_index) for i in index.query(p,predicate="intersects")
                     if p.area>index.geometries[i].area*1.05 and p.boundary.intersects(index.geometries[i])]
        if part_shapes:
            shell=p.difference(unary_union(part_shapes))
            if shell.geom_type=="Polygon" and not shell.is_empty and shell.area>1:p=orient(shell,1)
    facts=match_evidence(building_evidence,t,p,ORIGIN,SCALE)
    large_use=large_sites.classify(t,p) if large_sites else None
    dutch=dutch_survey.match(p)
    recorded_height=t.get("height")
    if dutch and not recorded_height:
        t={**t,"height":str(dutch["height"])}
        if dutch["roof"]=="flat" and not t.get("roof:shape"):t["roof:shape"]="flat"
    if not t.get("building:levels") and facts.get("levels"):t={**t,"building:levels":str(facts["levels"])}
    if not t.get("height") and facts.get("height"):t={**t,"height":str(facts["height"])}
    if number(t.get("building:levels"),0)>220:
        t={k:v for k,v in t.items() if k!="building:levels"}
    rng=random.Random(int(key))
    contained=[]
    civic_roof=civic_roof_kind(t) if custom else None
    civic_part_sources={}
    # Keep source order for overlapping parts and downstream mesh generation.
    for part_index in sorted(part_centres.query(p, predicate="covers")):
        part_id,tag,part = parts[part_index]
        if part.area<=1.2:continue
        clipped=part.intersection(p)
        if clipped.area<.85*part.area:continue
        if civic_roof:
            civic_part_sources[id(tag)]=tag.get("_osm",f"way/{part_id}")
        for piece in pieces(clipped,"Polygon"):
            if piece.area>1.2:contained.append((tag,piece))
        part_records.setdefault(key,[]).append({"osm":part_id,**{k:v for k,v in tag.items() if k in ("building:part","min_height","height","building:min_level","building:levels","roof:shape","building:material")}})
    assessment=local.assessment(p)
    assessed_levels=number(str(assessment.get("storeys") or ""),0)
    if 1<=assessed_levels<=100 and not t.get("building:levels"):t={**t,"building:levels":str(assessed_levels)}
    lot=local.parcel(p)
    if lot:
        parcel_records[key]={k:lot.get(k) for k in ("bbl","bldgclass","yearbuilt","numfloors","retailarea","address")}
        if not t.get("building:levels") and float(lot.get("numfloors") or 0)>0:
            t={**t,"building:levels":lot["numfloors"]}
    roof_datum=measured_base+ground.datum
    mapped_top=number(t.get("height"),0)
    tall=mapped_top or (level_based_top(t,number) if custom else number(t.get("building:levels"),0)*3.45)
    large_height=None
    if large_use and not mapped_top and number(t.get("building:levels"),0)>0 and not contained:
        large_height=level_based_top(t,number,site_level_pitch(large_use))
        tall=large_height
    municipal_roof=heights.match(p,include_overlap=True) if key not in child_heights else None
    surveyed=child_heights[key] if key in child_heights else municipal_roof[0] if municipal_roof else None
    known_roof=(mapped_top or surveyed) if custom else (surveyed or mapped_top)
    samples=roof_samples.samples(p,roof_datum,known_roof or None,ortho=ground_photo) if roof_samples else None
    part_heights=[]
    for q,part in contained:
        if custom:
            lo,peak,basis=part_height(q,part,number,roof_samples,roof_datum,ground_photo,mapped_top)
        else:
            lo=number(q.get("min_height") or q.get("roof:min_height"),number(q.get("building:min_level"),0)*3.45)
            peak=number(q.get("height"),number(q.get("building:levels"),0)*3.45)
            if q.get("roof:min_height") and q.get("roof:height"):peak=max(peak,number(q["roof:height"],0))
            basis=""
        part_heights.append((lo,peak,basis))
    tops=[peak for _,peak,_ in part_heights]
    lidar=None
    if surveyed is None and samples is not None:
        lidar=float(np.percentile(samples[:,2],85))
        surveyed=lidar
    if surveyed is not None and not t.get("height"):tall=surveyed
    ov_height=t.get("_ovHeight")
    if tall<2 and isinstance(ov_height,(float,int)) and 2<=ov_height<=500:tall=ov_height
    random_height=None
    if tall<2:
        tall=max((h for h in tops if h>2),default=0)
        if not tall:
            random_height=rng.choice(fallback_options(t.get("building"),style_city))
            large_height=site_fallback_height(large_use) if large_use else None
            tall=large_height or random_height
    if (garage_entrances and is_garage(t) and not tenants[key] and not landmarks.owns(p)
            and not landmark_for(t.get("_osm","way/"+key),t)[0]):
        identity=t.get("_osm","way/"+key)
        finish_tags=t
        garage_survey=survey.read(key,t,p)
        if not t.get("building:material") and garage_survey:
            finish_type=survey_surface(garage_survey.get("wall",""))
            if finish_type in ("brick","concrete"):
                finish_tags={**t,"building:material":finish_type}
        source_height=("mapped" if recorded_height else "recorded height" if mapped_top else
                       "LiDAR roof estimate" if lidar is not None else "municipal roof" if surveyed is not None else
                       "Overture height" if ov_height and tall==ov_height else
                       "mapped storeys" if t.get("building:levels") else "parking deck estimate")
        garage_height=9.6 if random_height is not None else tall
        refs=ways.get(key,({},[]))[1] if identity.startswith("way/") else []
        entries=garage_entrances.on(p,refs,nodes)
        # Retain the roof survey datum. The model independently checks the grade at each opening.
        def garage_face(material,vertices,uv,indices,collides):
            colors={"parking-sign":(36,73,107),"parking-letter":(233,236,225),"stall-paint":(213,210,190)}
            layer=("Parking stall paint" if material=="stall-paint" else "Parking garage signs"
                   if material in colors else "District finish "+material)
            color=colors.get(material,(255,255,255))
            center=(sum(v[0] for v in vertices)/len(vertices),sum(v[2] for v in vertices)/len(vertices))
            absolute_face(group(layer,center,collides),vertices,uv,color,0,indices)
        def garage_core(shape,finish,top):
            material=finish.get("building:material","")
            wall="commonbrick" if material=="brick" else "castconcrete"
            glass=material=="glass"
            solid("Buildings",shape,.05,top,(112,132,138) if glass else (255,255,255),2 if glass else 0,
                  roof=(136,138,133),wall_layer=None if glass else "District finish "+wall)
        garage=ground_models(p,finish_tags,garage_height,source_height,contained,part_heights,structure_ground,
                             entries,frontages.solids,known_neighbor_top,ground.height,garage_face,garage_core,emit_garage)
        if garage is not None:
            garage.update(feature=identity,roofSource="mapped structure and fitted decks",facadeSource="parking garage model")
            garage["partHeights"]=[dict(baseMetres=round(lo,2),topMetres=round(top,2),source=basis) for lo,top,basis in part_heights]
            if finish_tags is not t:garage["wallSource"]=garage_survey.get("source","building assessment")
            architecture[key]=garage
            nav_solids.append(p)
            structure_ground=None
            continue
    if simple_outbuilding(t,p):
        estimate=level_based_top(t,number,3.) if custom else number(t.get("building:levels"),0)*3
        measured=surveyed if surveyed is not None and 1.5<=surveyed<=6 else 0
        tall=(mapped_top or measured or estimate if custom else mapped_top or estimate or measured
              ) or (2.8 if t.get("building")!="garages" else 3.5)
        col=rgb("87938a") if t.get("building") in ("kiosk","service") else rgb("a59c8b")
        shed=bool(custom and t.get("building") in ("shed","outbuilding"))
        shed_model=None
        if shed:
            wall_finish,col,tagged_finish=shed_finish(t)
            t,rise,shed_model,shed_roof_source=shed_roof(p,t,tall,samples,number)
        else:
            rise=min(tall*.38,number(t.get("roof:height"),.95)) if t.get("roof:shape") in SHAPES else 0
        finish=roof_finish(t,t.get("roof:shape") in SHAPES or bool(shed_model and any(s.form!="flat" for s in shed_model.parts)))
        roof=roof_color(t,FINISH_TONES[finish])
        convenience=custom and t.get("building")=="toilets"
        garage_fit=lot_access.access(p) if custom and t.get("building") in ("garage","garages") and PLAY.covers(p.centroid) else None
        if garage_fit and len(vehicles.index.query(p.boundary,predicate="dwithin",distance=.5)):
            official=[vehicles.index.geometries[i] for i in vehicles.index.query(p.boundary,predicate="dwithin",distance=.5)]
            if all(LineString(garage_fit["edge"]).centroid.distance(v)>.45 for v in official):garage_fit=None
        if garage_fit:
            edge=garage_fit["edge"];a,b=edge;span=math.dist(a,b);dx=(b[0]-a[0])/span;dz=(b[1]-a[1])/span
            middle=LineString(edge).centroid; sx=min(1.15,(span-.04)/3)
            # Remove only the door-width pocket. Keep the mapped roof and the jambs on the surveyed ring.
            half=1.33*sx
            opening=((middle.x-dx*half,middle.y-dz*half),(middle.x+dx*half,middle.y+dz*half))
            shell=recess_plan(p,opening,.28)
            if shell.geom_type=="Polygon":
                eave,surface,wall_source,roof_source=garage_shell(p,shell,edge,t,key,tall,rise,samples,roof,finish,sides,flat,group,face)
                nav_solids.append(p)
                style="carriage_doors" if t.get("door:type") in ("swing","double_leaf") or t.get("building:material")=="wood" else "garage_overhead"
                detail=site_parts.put(style,middle.coords[0],(dx,dz),(sx,min(1.12,eave/2.55),1),key,
                    "mapped garage and unobstructed vehicle approach; door and paving inferred",garage_fit["roadPoint"],walkable=True)
                lot_access.apron(garage_fit,middle.coords[0],flat,roads,surveys.paths)
                detail.update(wallMaterial=surface,wallSource=wall_source,roofSource=roof_source,vehicleApproach=garage_fit,lotType="alley frontage" if garage_fit["roadType"]=="alley" else "driveway frontage")
            else:garage_fit=None
        shed_layer="District finish "+wall_finish if shed else None
        if shed_model:
            shed_model.build(col,roof,0,group,face,roof_mode=finish,wall_layer=shed_layer)
            nav_solids.append(p)
        elif not garage_fit:
            solid("Outbuildings",p,.10,tall-rise,col,64+13 if convenience else 0,roof,roof_mode=finish,wall_layer=shed_layer)
        if shed:
            doors=[entrance_points.geometries[i] for i in entrance_points.query(p.boundary,predicate="dwithin",distance=.24)]
            def fits_shed_grade(edge,u):
                edge_top=shed_model.wall_height(*edge) if shed_model else tall-rise
                return edge_top>=2.23 and all(house_opening_clear(edge,u,.49,.26,2.11,depth,
                                          ground.height,structure_ground,entrance=True) for depth in (.09,.72))
            entry=shed_entry(p,doors,surveys.paths,step_blocked,fits_shed_grade)
            rendered=False
            steps=0
            if entry:
                edge,u,entry_source=entry
                if entry_source=="mapped entrance":
                    edge_top=shed_model.wall_height(*edge) if shed_model else tall-rise
                    threshold=confirmed_threshold(edge,u,edge_top,ground.height,structure_ground)
                    if threshold is not None:
                        shed_joinery(edge,u,group,absolute_face,threshold-.26)
                        steps=entry_steps(edge,u,threshold,ground.height,step_blocked,group,absolute_face,foundation_entry_footprints)
                        rendered=True
                else:
                    shed_joinery(edge,u,group,reference_face)
                    rendered=True
            architecture[key]=dict(feature=t.get("_osm","way/"+key),streetAssembly=t["building"],
                heightMetres=round(tall,2),wallFinish=wall_finish,
                wallSource="mapped wall material" if tagged_finish else "inferred small outbuilding finish",
                roofSource=shed_roof_source,entranceSource=entry_source if entry else None,
                entranceRendered=rendered,entranceSteps=steps)
        if convenience:
            doors=[entrance_points.geometries[i] for i in entrance_points.query(p,predicate="dwithin",distance=.35)]
            edge,u,reason=convenience_entrance(p,surveys.paths,doors)
            if edge:
                assembly(edge,tall-rise,"personnel",[u],col,face,group)
            solid("Pavilion fascia",p.buffer(.14,join_style="mitre"),tall-rise-.14,tall-rise+.04,(97,110,106),collision=False)
            architecture[key]=dict(feature=t.get("_osm","way/"+key),streetAssembly="public toilets",heightMetres=round(tall,2),
                primaryFrontage=edge,entranceSource=reason,heightSource="mapped or surveyed" if mapped_top or measured else "storey estimate" if estimate else "architectural estimate",
                roofSource="mapped roof" if rise else "inferred roof edge",facadeSource="mapped building use; service door and fascia inferred")
        if custom and not garage_fit and t.get("building") in ("garage","garages"):
            vehicles.draw(p,tall-rise,group,face,number,garage=True)
        if rise and not garage_fit:build_roof(p,tall-rise,tall,t,group,face,col,wall_layer=shed_layer)
        structure_ground=None;continue
    kind=2 if tall>66 and rng.random()<.48 else (3 if tall<30 and rng.random()<.65 else 1)
    color=rgb(rng.choice({1:stone,2:glass,3:brick}[kind]))
    facade_record=survey.read(key,t,p,tenant_wall_addresses(tenants.get(key,()),p) if custom else ())
    identity=t.get("_osm","way/"+key)
    landmark,documented,pigment_ref=landmark_for(identity,t)
    service_cafe=select_service_cafe(key,t,p,ORIGIN,SCALE) if custom and not landmark and not contained else None
    cafe_height=None
    if service_cafe:
        if not t.get("building:levels"):
            t={**t,"building:levels":"1"}
        if not (t.get("height") or surveyed is not None or facts.get("height")
                or isinstance(ov_height,(int,float)) and 2<=ov_height<=500):
            cafe_height=service_cafe["approximateRidgeM"]
            tall=cafe_height
    listing=t.get("ref:GB:nhle") or facts.get("listing") or LISTINGS.get(identity)
    profile="regent" if listing in LOWER_REGENT else "quadrant" if listing==QUADRANT else ""
    original_roof=t.get("roof:shape")
    roof_had_dimensions=roof_dimensions(t) if appearance_learner is not None else False
    if profile:
        documented="limestone";pigment_ref="c7c1ae"
        t={"roof:shape":"mansard","roof:height":str(min(5.2,tall*.19)),"roof:material":"slate",**t}
    if landmark=="indigo":
        tall=299*.3048;t={**t,"building:levels":"28"}
    if landmark in ("pavilion","criterion"):
        if not t.get("height") and surveyed is None:
            tall=23.5 if landmark=="pavilion" else 22.5
        if landmark=="pavilion":
            documented="stucco";t={"roof:material":"felt",**t}
        else:t={"roof:shape":"mansard","roof:material":"slate","roof:height":"4.4",**t}
    surface=documented or t.get("building:material","").lower() or survey_surface(facade_record.get("wall",""))
    custom_house=t.get("wikidata")=="Q2068997"
    if custom_house and not surface:surface="granite"
    use=t.get("building:use",t.get("building"))
    inferred_use=""
    if assessment.get("use") and use in ("yes","residential","commercial"):
        use=assessment["use"];inferred_use=assessment["source"]
    if custom and use=="yes" and not facade_record.get("use","").startswith(("Residential","Apartments")):
        use,inferred_use=land_use.occupancy(p,t,contained,frontages.solids,custom.get("countryCode",""))
    historic = preservation.match(t,p) if preservation else {}
    recorded_surface = survey_surface(historic.get("mat_prim",""))
    if recorded_surface and not surface:surface=recorded_surface
    if service_cafe and not surface:surface="concrete"
    if historic and use in ("yes","commercial","industrial","residential"):
        form=historic.get("build_type","").lower()
        historical_use={"row house":"terrace","factory":"factory","warehouse":"warehouse","office building":"office",
                        "apartment building":"apartments","powerhouse":"utility"}.get(form)
        if historical_use:
            use=historical_use;inferred_use=historic["source"]
    at=(ORIGIN[0]+p.centroid.x/SCALE[0],ORIGIN[1]+p.centroid.y/SCALE[1])
    schedule=street_schedule(t,at) if custom else None
    street_kit=select_street_kit(at,t,assessment,schedule,historic) if custom else None
    if schedule and not (active_shop(t) or tenants[key] or landmark):use="terrace";inferred_use=SURVEY
    utility_mason="POWRHSE" in str(assessment.get("construction","")) and "MASON" in str(assessment.get("construction",""))
    if utility_mason:
        use="utility";surface="brick";inferred_use=assessment["source"]
    if mid_atlantic and use=="yes" and not contained and not landmark and not t.get("amenity") and not active_shop(t) and not tenants[key] and 38<p.area<245 and 4<tall<17 and not assessment.get("use"):
        # Narrow adjoining strips with a parallel street a short distance from a short end.
        # This also works in urban blocks with no mapped residential landuse polygon.
        rect=p.minimum_rotated_rectangle
        lengths=[math.dist(a,b) for a,b in zip(rect.exterior.coords,list(rect.exterior.coords)[1:])]
        if min(lengths)>=3.1 and min(lengths)<=8.2 and max(lengths)>1.65*min(lengths):
            shared=sum(1 for i in frontages.solids.query(p,predicate="dwithin",distance=.20)
                       if not frontages.solids.geometries[i].equals(p) and p.boundary.intersection(frontages.solids.geometries[i].boundary.buffer(.18)).length>4.8)
            if shared>=1 and any(road_query[i][1].get("highway") in ("residential","living_street","tertiary") and road_query[i][1].get("name") for i in front_road_index.query(p,predicate="dwithin",distance=16)):
                use="terrace";inferred_use="narrow attached Mid-Atlantic street lot (inferred)"
    style=facade_record.get("style","")
    levels=re.search(r"\b([123])(?: (1/2))? Stor(?:y|ies)\b",style,re.I) if custom else None
    if levels and not t.get("building:levels") and not contained:
        t={**t,"building:levels":str(int(levels.group(1)))}
        if surveyed is None and not t.get("height"):
            tall=3.05*(int(levels.group(1))+(.5 if levels.group(2) else 0))+.85
    residential=facade_record.get("use","").startswith(("Residential","Apartments"))
    if use=="yes" and residential:use="residential"
    if sparse_nz and use=="yes" and not t.get("amenity") and not active_shop(t) and not tenants[key] and not len(shops.query(p.buffer(.65),predicate="intersects")) and 45<=p.area<=270:
        area_road=frontages.roads.geometries[frontages.roads.nearest(p)]
        if p.distance(area_road)>5:
            use="house";inferred_use="detached floorplate and street setback in low-density NZ settlement (inferred)"
    if sparse_nz and not t.get("height") and not t.get("building:levels") and surveyed is None and not ov_height and not contained:
        if use=="house":tall=rng.choice((4.2,4.7,5.1,5.7))
        elif p.area<850:tall=rng.choice((4.4,5.5,6.4)) if t.get("amenity")!="place_of_worship" else 8.2
    fuel_shop=key in fuel_shops
    fuel_profile=fuel_shops[key][1] if fuel_shop else None
    photo_fuel_roof=(fuel_profile and not dutch and not t.get("_plateau") and not contained and
                     original_roof in (None,"","flat") and number(t.get("building:levels"),1)<=1)
    fuel_height_source=None
    rejected_fuel_height=None
    if photo_fuel_roof:
        fuel_height,fuel_height_source,rejected_fuel_height=storefront_roof_height(
            fuel_profile,number(t.get("height"),0)>0,surveyed,lidar,municipal_roof,ov_height)
        if fuel_height is not None:
            tall=fuel_height
        t={**t,"building:levels":"1","roof:shape":"flat"}
    if fuel_profile:
        use="retail"
        if not surface:
            surface="brick"
        if not t.get("building:colour"):
            t={**t,"building:colour":fuel_profile.facade_coat}
    if fuel_shop and not photo_fuel_roof and surveyed is None and not (recorded_height or ov_height or contained or t.get("building:levels")):
        tall=4.6
        t={**t,"building:levels":"1"}
    retail=fuel_shop or active_shop(t) or use in ("hotel","retail","supermarket") or bool(tenants[key]) or bool(len(shops.query(p.buffer(.65),predicate="intersects")))
    if landmark in ("citizens","square","inn","treasury","delmonico","tower","exchange","statehouse"):retail=False
    if retail:retail_fronts.add(key)
    if surface=="brick" or not surface and style_city=="frederick" and use in ("house","terrace","apartments"):
        kind=3;color=rgb(rng.choice(brick))
    if surface in ("glass","glass_panels"):kind=2;color=rgb(rng.choice(glass))
    if surface in ("stone","limestone","sandstone","granite","brownstone","marble"):kind=1;color=rgb("c0bab0") if surface=="granite" else rgb(rng.choice(stone))
    if surface in ("concrete","plaster","stucco","cement_block"):kind=13;color=rgb(rng.choice(stone))
    if surface in ("wood","weatherboard","clapboard","vinyl","siding"):kind=10;color=rgb(rng.choice(["bcbbad","c7c4b5","acb7af","cbbda9"]))
    tones={"white":"d6d2c6","brown":"97775e","grey":"989995","gray":"989995","lightgrey":"bbbcb5","black":"4e5150",
           "light_brown":"b3977c","red":"b57260","yellow":"cfbc85","pink":"cfa59b","salmon":"c29681","beige":"c9b89d"}
    pigment=t.get("building:colour","").lower().lstrip("#")
    pigment=tones.get(pigment,pigment)
    if re.fullmatch(r"[a-fA-F0-9]{6}",pigment):color=rgb(pigment)
    elif service_cafe and surface=="concrete" and not pigment:
        color=tuple(service_cafe["finishRGB"])
    recorded_brick=facade_record.get("wall","").lower()
    colored_masonry=recorded_brick.startswith(("yellow brick","buff dutch","tan brick","white brick"))
    if colored_masonry:
        color=rgb("d6d3c7" if "white" in recorded_brick else "cfbb92")
    if surface=="brownstone":color=rgb("967463")
    wall_estimate = wall_estimates.get(identity) if not (pigment or pigment_ref or documented or surface) else None
    if wall_estimate:
        color = rgb(wall_estimate["rgb"])
    if pigment_ref:color=rgb(pigment_ref)
    if landmark=="treasury" and not t.get("height"):
        tall=5.4
        t={**t,"roof:shape":"gabled","roof:height":"2.15","roof:material":"wood"}
    base=tall
    # Some detailed civic landmarks have a separate OSM vertical stack on a low main hall.
    stack=[]
    for (q,part),(bottom,top,_) in zip(contained,part_heights):
        if bottom>1 and top>bottom+.08:stack.append((q,part,bottom,top))
    structural=[(q,pp,top) for (q,pp),(bottom,top,_) in zip(contained,part_heights) if top>2 and bottom<1]
    civic_stack=landmark=="statehouse" and len(stack)>=3
    if civic_stack:
        base=min(base,min(lo for _,_,lo,_ in stack))
    elif structural and unary_union([pp for _,pp,_ in structural]).intersection(p).area>p.area*.78:
        base=max(3,min(base,min(h for _,_,h in structural)))
    home=use in ("house","terrace","residential","apartments","detached","semidetached_house") or (
        mid_atlantic and use in ("townhouse","row_house"))
    partial_house_roof=bool(custom and (home and use!="apartments" or use in ("bungalow","cottage")) and not (
            t.get("roof:shape") or contained or landmark) and (
            number(t.get("roof:height"),0)>0 or number(t.get("roof:levels"),0)>0 or
            t.get("roof:orientation") in ("along","across") or bearing(t.get("roof:direction")) is not None))
    if partial_house_roof:
        t={**t,"roof:shape":"gabled"}
    local_home=None
    assessor_storeys=story_count(t.get("_assessorStoreys"))
    assessor_eave=None
    home_region=residential_region(*at,custom.get("countryCode","")) if custom else None
    if home_region and not (landmark or contained or schedule or custom_house) and (home or mapped_mobile(t) or use in ("bungalow","cottage")):
        shared=any(not frontages.solids.geometries[i].equals(p) and
                   p.boundary.intersection(frontages.solids.geometries[i].boundary.buffer(.15)).length>2.5
                   for i in frontages.solids.query(p,predicate="dwithin",distance=.15))
        local_home=choose_regional_house(home_region,use,t,assessment,historic,p,surface,retail,shared)
        if local_home:
            home=True
            if surveyed is None and not (t.get("height") or ov_height or number(t.get("building:levels"),0)):
                if assessor_storeys and 1<=assessor_storeys<=15:
                    shape=t.get("roof:shape") or "gabled"
                    assessor_eave,rise=assessor_dimensions(assessor_storeys,shape,
                        number(t.get("roof:height"),number(t.get("roof:levels"),0)*2.65),local_home.roof_ratio)
                    tall=base=assessor_eave+(rise if shape in SHAPES else 0)
                    t={**t,"roof:shape":shape,"roof:height":str(rise)}
                else:
                    tall=base=local_home.tall_default
    surface_kind={1:14,3:15,10:16}.get(kind,kind) if home else kind
    def eaves(tags,top):
        if tags.get("roof:shape") not in SHAPES:return top
        rise=documented_rise(tags,number)
        if custom:
            tagged_eave=number(tags.get("roof:min_height"),0)
            if .85<=tagged_eave<top-.1:return tagged_eave
            if rise:return max(.85,top-rise)
        return top-min(top*.48,rise or min(3.2,top*.23))
    learned_height=None
    study=height_footprints.get(identity)
    if height_learner is not None and study and not (contained or landmark or fuel_shop or service_cafe or local_home or custom_house or schedule
                      or partial_house_roof or mapped_mobile(t)):
        raw_type,raw_shape=study
        study_center=raw_shape.centroid
        study_lat=ORIGIN[1]+study_center.y/SCALE[1]
        study_lon=ORIGIN[0]+study_center.x/SCALE[0]
        if raw_type==t.get("building") and regional_profile((study_lon,study_lat),"US")==height_learner.region:
            study_fields=(identity,study_lat,study_lon,raw_type,raw_shape.area)
            # Replacing an OSM shell with county geometry can make its overlap
            # perfect by construction. Qualify the label against the original.
            study_municipal=municipal_roof
            if municipal_roof and raw_shape is not p:
                study_municipal=heights.match(raw_shape,count=False,include_overlap=True)
            same_roof=(raw_shape is p or (study_municipal and municipal_roof and
                       study_municipal[3] and study_municipal[3]==municipal_roof[3] and study_municipal[2]>=.80))
            study_samples=samples if same_roof and roof_samples and roof_samples.classified_buildings else None
            height_label=measured_training_height(study_municipal,study_samples)
            if height_label:
                study_baseline=random.Random(int(key)).choice(fallback_options(raw_type,style_city))
                height_learner.observe(*study_fields,study_baseline,*height_label)
            elif (random_height is not None and base==random_height and surveyed is None and samples is None
                  and not (t.get("height") or t.get("building:levels") or t.get("roof:min_height") or ov_height or assessor_storeys)):
                learned_height=height_learner.predict(*study_fields)
                if learned_height is not None:base=tall=learned_height
    small_house=bool(custom and home and use!="apartments" and not retail and not landmark and base<=16 and (p.area<430 or use=="terrace" and p.area<1400))
    if small_house and use=="terrace" and not surface:
        kind=3;surface_kind=15
        if not (pigment or pigment_ref or wall_estimate):
            color=rgb(rng.choice(brick))
    if small_house and not (surface or pigment or pigment_ref or wall_estimate) and use!="terrace":
        # A residential palette is illustrative when the assessor records structural frame alone.
        kind=10;surface_kind=16;color=rgb(rng.choice(["c7c7b8","d8d6cb","afb9b5","c4b9a8","bcc6ca"]))
    if local_home and not t.get("roof:shape"):
        # Fits inside the existing height envelope. The later LiDAR path can replace it.
        rise=min(base-2.45,base*local_home.roof_ratio)
        if rise>=.18:
            t={**t,"roof:shape":"gabled","roof:height":str(round(rise,2))}
    compact_home=home and p.area<330 and not contained and not landmark and not t.get("roof:shape")
    if compact_home and (use in ("house","detached","semidetached_house") or
        (use=="residential" and t.get("_housingRecord") and base<10 and p.area<260) or
        levels and "TH " not in style and "Condominium" not in style):
        # Small houses with no recorded roof use a conventional pitched silhouette.
        t={**t,"roof:shape":"gabled","roof:height":str(min(2.45,base*.26))}
    if custom and not original_roof and not contained and not landmark and t.get("building") in ("church","chapel") and p.area<1200:
        t={**t,"roof:shape":"gabled","roof:height":str(round(min(base*.32,4.5),2))}
    aerial_roof_tone=roof_color_image=None
    if small_house and not landmark and not t.get("roof:colour"):
        if maryland_aerial is not None:
            aerial_roof_tone,roof_color_image=maryland_aerial.measure(p,"residential roof colour",lambda image:image.roof(p))
        if aerial_roof_tone is None and roof_image is not None:
            aerial_roof_tone=roof_image.roof(p)
            roof_color_image=roof_image
    roof_tone=(aerial_roof_tone or cover.roof(p)) if not t.get("roof:colour") and not landmark else None
    if roof_tone:t={**t,"roof:colour":"#"+"".join(f"{v:02x}" for v in roof_tone)}
    if schedule and schedule[3] and not (original_roof or partial_house_roof or contained):
        t={**t,"roof:shape":"gabled","roof:height":str(round(min(2.7,base*.19),2))}
    wall_top=assessor_eave if assessor_eave is not None else eaves(t,base)
    if partial_house_roof and assessor_eave is None:
        recorded_rise=number(t.get("roof:height"),number(t.get("roof:levels"),0)*2.65)
        if recorded_rise>0:wall_top=max(.85,base-recorded_rise)
    # A block whose LiDAR roof steps between levels: build each part at its measured
    # height, with the street facade on the part that holds every street wall.
    lidar_wings=[];flat_block=False
    if (custom and lidar is not None and samples is not None and not contained and not landmark and not small_house
            and not t.get("roof:shape") and not t.get("height") and not reference_models.get(key) and key not in arcade_plans):
        steps=split_lidar_steps(p,samples)   # A continuous survey drape cannot represent a vertical step.
        cut=None
        if steps:
            registered_doors=entrance_points.query(p.boundary,predicate="dwithin",distance=.5)
            cut=steps_facade_split(p,steps,frontages.frontage,tenant_edges=(row["edge"] for row in tenants[key]),
                                   mapped_doors=entrance_points.geometries.take(registered_doors))
        if cut:
            # The block holding every street wall keeps the facade; the others are wings, lower or taller.
            p,tall,sloped,lidar_wings=cut
            flat_block=not sloped   # Rough returns would crumple a survey drape.
            samples=roof_samples.samples(p,roof_datum,None,ortho=ground_photo)
            base=wall_top=lidar=tall
    sampled=None
    house_roof=None
    # A mapped roof:shape often describes only the dominant roof. Where a
    # survey agrees, use it to locate ridges, lower wings and cross gables.
    comparable={"flat":"flat","gabled":"gable","hipped":"hip","skillion":"shed"}
    conservative_house_roof=bool(custom and small_house and not original_roof)
    if small_house and roof_samples and not (contained or partial_house_roof) and (not original_roof or original_roof in comparable):
        mapped_roof_top=number(recorded_height,0)
        known=mapped_roof_top or (surveyed if lidar is None else None)
        home_points=roof_samples.samples(p,roof_datum,known,house=True,ortho=roof_image)
        if home_points is not None:
            model=HouseRoof(p,home_points,conservative=conservative_house_roof)
            supported=not original_roof or any(part.form==comparable[original_roof] and part.polygon.area>=p.area*.25 for part in model.parts)
            if model.parts and supported:
                # A fitted plane can miss a ridge even if most pixels agree.
                # Let independent clear returns corroborate a disagreement with
                # a municipal envelope, while retaining explicit mapped heights.
                clear_peak=None
                if known and not mapped_roof_top and abs(known-(model.ridge() or known))>1.25:
                    clear_points=roof_samples.samples(p,roof_datum,ortho=ground_photo)
                    if clear_points is not None and len(clear_points)>=24:
                        clear_peak=float(np.percentile(clear_points[:,2],98))
                ridge=model.resolve_ridge(mapped_roof_top,known,clear_peak)
                if ridge is not None:
                    house_roof=model
                    tall=base=ridge
                    if not mapped_roof_top:lidar=tall
                    wall_top=min(part.height(x,z) for part in model.parts for x,z in part.polygon.exterior.coords)
    # An uncorroborated compact roof can retain a stable shell or regional
    # roof form; interpolating every return often turns vegetation into facets.
    if not conservative_house_roof and not house_roof and not flat_block and samples is not None and not contained and (not t.get("roof:shape") or small_house and not original_roof) and landmark in ("","pavilion"):
        estimate_peak=(lidar is not None and base==lidar and not mapped_top and not lidar_wings)
        candidate=SurveyRoof(p,samples,base,estimate_peak=estimate_peak)
        if candidate.valid:
            sampled=candidate;wall_top=sampled.eave
            if candidate.fitted and estimate_peak:tall=base=lidar=candidate.peak
    if not (photo_fuel_roof or conservative_house_roof or partial_house_roof or sampled or house_roof or flat_block) and roof_samples and roof_image and surveyed and surveyed<=24 and not contained and not original_roof and not landmark:
        # Municipal heights generally describe the peak. Recover sloping fronts and
        # lower rear wings with the aerially clear returns below the peak-height band.
        broad=roof_samples.samples(p,measured_base+ground.datum,surveyed,house=True)
        if broad is not None:
            clear=roof_image.clear_roof_pixels(broad[:,0],broad[:,1])
            if clear.sum()>=24 and clear.mean()>.62:
                clear_samples = broad[clear]
                candidate = SurveyRoof(p, clear_samples, base)
                if candidate.valid:
                    # Roof projections must use the returns that produced this fit.
                    samples = clear_samples
                    sampled = candidate
                    wall_top = sampled.eave
    city_roof=None
    if dutch and not contained and not landmark and not house_roof and not sampled and (not recorded_height or abs(number(recorded_height,0)-dutch["height"])<1.5):
        from cityjson_roof import CityRoof
        candidate=CityRoof(dutch,dutch_survey.local,p)
        if candidate.valid:
            sampled=city_roof=candidate;wall_top=candidate.eave
    plateau_roof=None
    plateau_record=world_buildings.get(t.get("_plateau"))
    if plateau_record and not (contained or landmark or house_roof or sampled) and plateau_record["roof"]:
        from cityjson_roof import CityRoof
        candidate=CityRoof({"facets":[[r] for r in plateau_record["roof"]]},lambda v:v[:2],p)
        if candidate.valid and (not recorded_height or abs(tall-plateau_record["height"])<2):
            plateau_roof=sampled=candidate;wall_top=candidate.eave
    changes=historic.get("alterations",{})
    inventory_roof=False
    if changes.get("roof")=="mansard" and not (original_roof or partial_house_roof or contained or sampled or house_roof or landmark) and base>=6:
        rise=min(3.1,base*.19)
        t={**t,"roof:shape":"mansard","roof:height":str(rise)}
        wall_top=base-rise
        inventory_roof=True
    cafe_roof=False
    if service_cafe and not (sampled or house_roof or original_roof or t.get("roof:height")
                             or t.get("roof:direction") or t.get("roof:orientation")) and base>=3.55:
        # The survey records a metal hip. Keep the mapped height envelope and
        # all measured roof geometry; only supply form where the worker lacks it.
        rise=min(1.24,base-2.83)
        wall_top=base-rise
        t={**t,"roof:shape":"hipped","roof:material":t.get("roof:material") or "metal"}
        cafe_roof=True
    roof_suggestion=None
    if (appearance_learner is not None and small_house and not (
            contained or landmark or custom_house or schedule or profile or listing or service_cafe
            or fuel_shop or historic.get("alterations",{}).get("roof")
            or dutch or plateau_record or t.get("building:architecture") or t.get("_assessorStyle")
            or (local_home and local_home.family not in ORDINARY_REGIONAL_FAMILIES))):
        original=registered_footprint(study,t,use,p)
        context=roof_learning_group(use,original) if original is not None else None
        if context:
            center=original.centroid
            roof_lat=ORIGIN[1]+center.y/SCALE[1]
            roof_lon=ORIGIN[0]+center.x/SCALE[0]
            label=mapped_roof_form(t,identity,original_roof)
            evidence="mapped"
            if not original_roof and not roof_had_dimensions and house_roof is not None:
                label=fitted_label(house_roof,home_points,p.area,ortho=roof_image,original=original)
                evidence="lidar"
            if label:
                appearance_learner.observe("roof",identity,roof_lat,roof_lon,context,NATIVE_FORM,label,evidence)
            elif (not original_roof and not roof_had_dimensions and not sampled and not house_roof
                  and t.get("roof:shape")==NATIVE_FORM):
                choice=appearance_learner.predict("roof",identity,roof_lat,roof_lon,context)
                if choice and choice!=NATIVE_FORM:
                    roof_suggestion=dict(form=choice,nativeForm=NATIVE_FORM,group=context,applied=False)
    inferred_storage_roof=None
    if large_use and not (landmark or contained or sampled or house_roof or surveyed is not None
                          or t.get("height") or t.get("_ovHeight")):
        fitted=large_site_roof(large_use,t,p,base)
        if fitted:
            roof_tags,wall_top=fitted
            t={**t,**roof_tags}
            inferred_storage_roof="inferred shallow metal roof inside the storage row's height envelope"
    roof_context={**t,"building":use,"building:material":surface}
    pitched=(t.get("roof:shape") in SHAPES or (house_roof and any(part.form!="flat" for part in house_roof.parts))
             or (small_house and sampled and base-wall_top>1.2))
    finish=roof_finish(roof_context,pitched)
    roof_tone=roof_color(t,roof_tone or FINISH_TONES[finish])
    nearby_doors=entrance_points.query(p.boundary,predicate="dwithin",distance=.5)
    ring=entrance_wall_ring(p,[entrance_points.geometries[i] for i in nearby_doors] if small_house else ())
    edges={(a,b):frontages.frontage(a,b,check_exposure=bool(custom)) for a,b in zip(ring,ring[1:])} if PLAY.buffer(30).intersects(p) else {}
    for s in tenants[key]:
        edge=tuple(s["edge"])
        if not custom or any(r-l>=.75 for l,r in clearance.exposed_spans(edge)):
            edges[edge]=(True,False)
    entrances={}
    public_main_entry=False
    mapped_fabric=[]
    visible=[edge for edge,(_,party) in edges.items() if not party and math.dist(*edge)>=2]
    for i in nearby_doors:
        pt=entrance_points.geometries[i]
        if visible:
            edge=min(visible,key=lambda pair:LineString(pair).distance(pt))
            line=LineString(edge)
            if line.distance(pt)<=.55:
                entrances.setdefault(edge,[]).append(line.project(pt))
                tag=node_tags[entrance_ids[i]]
                if public_entry_access(tag) and (tag.get("entrance") in ("main","shop","public") or tag.get("access")=="yes"):
                    public_main_entry=True
                if tag.get("awning")!="no" and tag.get("awning:material","").lower() in ("canvas","fabric","textile"):
                    mapped_fabric.append((edge,line.project(pt),entrance_ids[i],tag.get("awning:colour","")))
                edges[edge]=(True,False)
    confirmed_doors=tuple(LineString(edge).interpolate(u) for edge,ds in entrances.items() for u in ds)
    fuel_entry=None
    if fuel_shop and visible:
        fuel_entry=fuel_shop_front(visible,fuel_shops[key][0],entrances)
        if fuel_entry:
            edge,u=fuel_entry
            if not entrances.get(edge):
                entrances[edge]=[u]
            edges[edge]=(True,False)
            fuel_doors[p.wkb]=(edge,LineString(edge).interpolate(u).coords[0])
            if fuel_profile and PLAY.intersects(p) and not any(s.get("tenant","").casefold()==fuel_profile.name.casefold() for s in tenants[key]):
                sign=fuel_store_sign(fuel_profile,edge,key,fuel_shops[key][2],structure_ground,wall_top)
                shop_signs.append(sign)
                print_context[0].append(dict(name=fuel_profile.name,reference=fuel_profile.photo,osm=sign["sourceOsm"],address=fuel_profile.address))
                tenants[key].append(sign)
    architecture[key]=dict(feature=identity,landmark=landmark,material=surface,roof=t.get("roof:shape",""),
        heightMetres=round(tall,2),heightSource=fuel_height_source or ("Microsoft imagery height estimate" if t.get("_mlHeight") else "USA Structures" if t.get("_structureHeight") else "mapped" if recorded_height else "Wikidata" if facts.get("height") else "LiDAR roof estimate" if lidar is not None else "municipal roof" if surveyed is not None else "storey estimate" if t.get("building:levels") else "estimated"),
        mappedEntrances=sum(map(len,entrances.values())) if not fuel_shop else len(confirmed_doors))
    record=architecture[key]
    if large_use:
        record["largeSiteBuilding"]={"family":large_use.family,"source":large_use.basis,"site":large_use.site}
        if large_use.family in ("retail shop","retail strip","big-box retail"):
            record["largeSiteBuilding"]["retailFormat"]=("multi-tenant shell" if len(tenants[key])>1
                else "inline storefront" if any(party for _,party in edges.values()) else "freestanding")
        if large_height and tall==large_height and surveyed is None and not (sampled or house_roof):
            record["heightSource"]="use-based building height estimate"
    if learned_height is not None and not (house_roof or sampled) and tall==learned_height:
        record["heightSource"]="local measured-building height estimate"
    if custom and part_heights:
        record["partHeights"]=[dict(baseMetres=round(lo,2),topMetres=round(top,2),source=basis)
                               for lo,top,basis in part_heights if top>lo]
    if cafe_height is not None:
        record["heightSource"]="inferred single-storey height from published historic inventory"
        record["heightReference"]=service_cafe["source"]
    if fuel_profile:
        record["fuelShop"]=dict(operator=fuel_profile.name,site=fuel_shops[key][2],reference=fuel_profile.photo,
                                frontage="photograph and mapped canopy orientation",
                                doorBasis="mapped" if fuel_entry and any(LineString(fuel_entry[0]).interpolate(fuel_entry[1]).equals(q) for q in confirmed_doors)
                                else "inferred on fuel frontage" if fuel_entry else "unresolved")
        if rejected_fuel_height:
            record["fuelShop"]["rejectedHeight"]=rejected_fuel_height
    record["openingClearance"]=opening_stats
    if street_kit:record["regionalKit"]=street_kit.record
    if t.get("_ovId"):
        record.update(overtureId=t["_ovId"],overtureFields=t.get("_ovFields",[]))
        if identity.startswith("overture/"):record["footprintSource"]="Overture Maps"
        if ov_height==tall and not recorded_height and surveyed is None:record["heightSource"]="Overture building height"
    if assessor_eave is not None and not (house_roof or sampled):record["heightSource"]="storey estimate using MassGIS Property Tax Parcels"
    if assessment:record["assessment"]=assessment
    if assessed_levels and not recorded_height and surveyed is None and not facts.get("height"):record["heightSource"]="storey estimate using Philadelphia assessment"
    if inferred_use:record.update(resolvedUse=use,occupancySource=inferred_use)
    if dutch:
        record.update(cityJsonBuilding=dutch["id"],roofSurveyYear=dutch["survey"],cadastreDate=dutch["record"],surveyRoofProfile=dutch["roof"])
        if not recorded_height:record["heightSource"]="3DBAG AHN roof maximum minus surveyed ground"

    if t.get("_assessorParcel"):
        record.update(assessorParcel=t["_assessorParcel"],assessorStyle=t["_assessorStyle"],assessorStoreys=t["_assessorStoreys"],occupancySource="MassGIS Property Tax Parcels")
    if (small_house or t.get("amenity") in ("courthouse","townhall","library","place_of_worship")) and not entrances:
        approaches=[]
        for idx in walk_ends.query(p.boundary,predicate="dwithin",distance=1.25):
            end,start=walk_approaches[idx]
            if p.covers(start) or start.distance(end)<.8:continue
            for edge in visible:
                line=LineString(edge);dist=line.distance(end);u=line.project(end)
                if dist>1.25 or min(u,line.length-u)<.58:continue
                (x1,z1),(x2,z2)=edge
                approach=((start.x-end.x)*(z2-z1)-(start.y-end.y)*(x2-x1))/(line.length*start.distance(end))
                if approach>.65:approaches.append((dist,edge,u))
        if approaches:
            _,edge,u=min(approaches)
            u=clearance.fit_entry(edge,u,1.15)
            if u is not None:
                entrances[edge]=[u]
                record["inferredEntranceSource"]="mapped pedestrian approach"
    if t.get("_county"):record["footprintSource"]="Frederick County building "+t["_county"]
    if t.get("_parentOsm"):record["parentFootprint"]="way/"+t["_parentOsm"]
    if t.get("_mlFootprint"):
        record.update(footprintSource="Microsoft Global ML Building Footprints",occupancySource="Inferred from footprint area, nearby residential streets and land use" if t["building"]=="house" else "Unknown")
    if t.get("_housingRecord"):
        record["occupancySource"]=t["_housingRecord"]
        if identity.startswith("usa-structures/"):record["footprintSource"]=t["_housingRecord"]
    if levels:record["surveyedStoreys"]=int(levels.group(1))
    record["facadeSource"]="procedural"
    if facts:record["wikidata"]="https://www.wikidata.org/wiki/"+t["wikidata"]
    if listing and str(listing).isdigit():record["reference"]="https://historicengland.org.uk/listing/the-list/list-entry/"+listing
    if facts.get("style"):record["architecturalStyle"]=facts["style"]
    record["roofSource"]="OSM" if original_roof else "LiDAR surface" if sampled else "listed description" if profile or landmark=="criterion" else "architectural estimate"
    if inferred_storage_roof:
        record["roofSource"]=inferred_storage_roof
    if roof_suggestion:record["localRoofLearning"]=roof_suggestion
    if photo_fuel_roof:
        record.update(roofSource="OSM" if original_roof else "storefront photograph",
                      roofBasis="one-storey flat roof corroborated by the storefront photograph")
    if partial_house_roof:
        record.update(roofSource="OSM roof dimensions or orientation",roofBasis="gable inferred inside height envelope")
    if inventory_roof:
        record.update(roof="mansard",roofSource=historic["source"],roofBasis="documented alteration, pitch inferred inside recorded height")
    if sampled:record["roof"]="survey mesh"
    if t.get("_conservationId"):
        record["conservationFootprint"]={"source":"URA Master Plan 2025","id":t["_conservationId"],"date":t["_conservationDate"],"overlap":t["_conservationMatch"]}
    if plateau_record:
        record.update(municipalSurvey=plateau_record["id"],roofSurveyYear=plateau_record["year"])
        if t.get("_plateauHeight"):record["heightSource"]="MLIT PLATEAU CityGML"
        if plateau_roof:record.update(roofSource="MLIT PLATEAU CityGML",roofFacets=len(plateau_roof.parts))
    if city_roof:record.update(roofSource="3DBAG CityJSON LoD2.2",roofFacets=len(city_roof.parts))
    unsplit_faces=tuple(edge for edge,(_,party) in edges.items() if not party) if house_roof else None
    original_edges=dict(edges)
    fitted_sections=house_roof or (sampled.fitted if isinstance(sampled,SurveyRoof) else None)
    if fitted_sections:
        record.update(roof="fitted survey sections",roofSource="LiDAR surface",
                      roofSections=[{"form":part.form,"areaM2":round(part.polygon.area,1)} for part in fitted_sections.parts],
                      roofFitErrorMetres=round(fitted_sections.error,2))
    if house_roof:
        if original_roof:record["mappedRoofShape"]=original_roof
        edges,entrances=house_roof.edges(edges,entrances)
    if t.get("roof:material"):record["roofMaterial"]=t["roof:material"]
    if landmark in ("pavilion","criterion"):
        listing="1226674" if landmark=="pavilion" else "1265753"
        architecture[key]["reference"]="https://historicengland.org.uk/listing/the-list/list-entry/"+listing
    floors=round(number(t.get("building:levels"),0))
    if floors==0 and assessor_storeys:
        # An attic occupies the roof volume rather than a full upper wall.
        floors=math.floor(assessor_storeys)
    single_storey=floors==1
    frontage_datum=wall_top
    if isinstance(sampled,SurveyRoof) and sampled.fitted:
        # The low corner of a rear roof determines the internal shell cap.
        # Fit the storey grid to the exposed street elevations that carry it.
        street_tops=(sampled.frontage_height(edge) for edge,(front,party) in edges.items() if front and not party)
        frontage_datum=max(street_tops,default=wall_top)
    if floors<1 or frontage_datum/floors<1.9 or frontage_datum/floors>6.5:floors=0
    bay_width=2.45 if home else 3.15 if retail else 3.55 if tall>32 else 2.95
    plan,wall_plans=design_elevations(use,retail,t,historic,lot or {},assessment,edges,entrances,
        floors,frontage_datum,record.get("roof") or record["roofSource"],len(contained)) if custom else ({},{})
    if plan:
        record["elevationPlan"]=plan
        plan["evidence"]["height"]={"valueM":record["heightMetres"],"source":record["heightSource"],"date":None,"confidence":"estimated" if "estimate" in record["heightSource"].lower() else "recorded"}
        plan["evidence"]["roof"]={"source":record["roofSource"],"date":record.get("roofSurveyYear"),"confidence":"inferred" if "estimate" in record["roofSource"] else "recorded or fitted"}
    regional_home=mid_atlantic_home(use,retail,surface,original_edges,wall_top) if (
        mid_atlantic and not (landmark or contained or schedule or custom_house) and
        (small_house or retail) and p.area<=240) else None
    if regional_home:record["regionalHome"]=regional_home
    if local_home:
        record["regionalDwelling"]=dict(region=home_region,family=local_home.family,basis=local_home.basis)
        if local_home.family=="manufactured home" and assessor_eave is None and surveyed is None and not (
                recorded_height or facts.get("height") or ov_height or t.get("building:levels")):
            record["heightSource"]="mapped manufactured dwelling with low-rise height estimate"
    if plan.get("construction")=="shop house" and plan["primary"] and not any(entrances.values()):
        edge=plan["primary"];door=wall_plans[edge]["door"]
        door=clearance.fit_entry(edge,door,1.20)
        if door is not None and math.dist(*edge)>=4.5:
            entrances[edge]=[door]
            record["inferredEntranceSource"]="narrow entry axis of the original row house"
    planned_rows=set()
    masonry_fields={}
    panel=None
    observation_start=len(photos.rows)
    upper_photo_starts={}
    if custom and (photos.photos or prior_facades.get(identity)) and not (landmark or contained or key in arcade_plans):
        for edge,(_,party) in edges.items():
            if not party or not 3.8<=math.dist(*edge)<=32:continue
            top=house_roof.wall_height(*edge) if house_roof else wall_top
            start=clearance.upper_photo_start(edge)
            if start is not None and top-start>=2.15:
                upper_photo_starts[edge]=start
    if photos.photos and not landmark and not contained and key not in arcade_plans and PLAY.covers(p.representative_point()) and not simple_outbuilding(t,p):
        pages=[]
        if quick_photos:
            # Protect elevations already supported by a footprint-specific record.
            # The limited pass spends its registrations on whole nearby street faces.
            if not finish_observations.match(p,edges,historic,t,None) and key not in frontage_index.records:
                height=house_roof.wall_height if house_roof else wall_top
                for edge,(front,party) in edges.items():
                    if not party and (front or edge==plan.get("primary")) and 3.8<=math.dist(*edge)<=32:
                        photos.wall(identity,{edge:(True,False)},height,measured_base)
        elif home and not retail:
            height=house_roof.wall_height if house_roof else wall_top
            pages=photos.house_walls(identity,edges,height,measured_base)
        else:
            protected=tenants[key]
            pages=photos.sections(identity,edges,wall_top,measured_base,protected)
        for edge,start in upper_photo_starts.items():
            top=house_roof.wall_height(*edge) if house_roof else wall_top
            photos.wall(identity,{edge:(True,False)},top,measured_base,partial=True,low=start,
                        roof_top=known_neighbor_top)
    if photos.photos and not quick_photos and t.get("_parentOsm") and not contained:
        parent=parent_shapes[t["_parentOsm"]]
        photos.block_sections(identity,edges,parent,survey_frontages,family_heights.get(t["_parentOsm"],wall_top),
                              ground.measured_height(parent.centroid.x,parent.centroid.y))
    if prior_facades.get(identity):
        def observation_key(row):
            ends=tuple(tuple(round(float(v),3) for v in pt) for pt in row["sourceWall"][:2])
            return row["page"],ends
        fresh={observation_key(r) for _,_,r in photos.rows[observation_start:]}
        delta=measured_base-prior_ground.measured_height(p.centroid.x,p.centroid.y)
        for prior in prior_facades[identity]:
            match=observation_key(prior)
            if match in fresh:continue
            fresh.add(match)
            prior["sourceWall"][2]+=delta
            if "base" in prior.get("parts",{}):prior["parts"]["base"]+=delta
            photos.rows.append(({},identity,prior))
    photos.finish_ai_fronts()
    observations=[row[2] for row in photos.rows[observation_start:]]
    cached=previous_models.get(key,[])
    layouts=({(tuple(d["edge"][0]),tuple(d["edge"][1])):d["profile"] for d in cached}
             if cached else elevations(observations,edges,measured_base,upper_starts=upper_photo_starts))
    primary=max((e for e,fit in layouts.items() if fit.get("upperOnly") is None),
                key=lambda edge:layouts[edge]["views"],default=None)
    upper_reference_models=[]
    # Match the historical address to its original street wall before a
    # photographed elevation reserves that wall and hides it from later passes.
    observed_faces=frontage_index.select(key,edges) if frontage_index and key in frontage_index.records and not landmark else {}
    for edge,layout in layouts.items():
        upper_only=layout.get("upperOnly") is not None
        if edge not in edges or edges[edge][1] and not upper_only:continue
        if not upper_only and any(tuple(s["edge"])==edge and s.get("mark") for s in tenants[key]):continue
        if small_house and lot_pavement.garage([edge]):continue
        top=house_roof.wall_height(*edge) if house_roof else wall_top
        if sampled:
            a,b=map(np.asarray,edge)
            # A rear extension can sit well below the crown of the street facade.
            top=max(top,min(sampled.height_at(tuple(a+(b-a)*u)) for u in np.linspace(0,1,7)))
        if top<2.8:continue
        placed=reference_front(edge,layout,top,kind,color,home,retail,floors,
                               [] if upper_only else entrances.get(edge,[]),
                               not upper_only and edge==primary and not any(entrances.values()),group,reference_face)
        if upper_only:
            if placed:upper_reference_models.append({"edge":edge,"profile":layout})
            continue
        photo=observed_faces.get(edge,{})
        facts=photo.get("facts",{})
        study_signs=[s for s in tenants[key] if s.get("observedArt") and tuple(map(tuple,s["edge"]))==edge]
        if top>=3.65 and (facts.get("cloth") or study_signs):
            local_doors=entrances.get(edge,[]) or layout.get("entranceCandidates",[])
            divisions=shop_intervals(math.dist(*edge),facts,local_doors,[])
            units=[dict(fromM=l,toM=r,doorM=u,use="upstairs entry" if facts.get("pairedShopEntries") and i==1 and len(divisions)==3 else "shop")
                   for i,(l,r,u) in enumerate(divisions or [])]
            dress_covers(edge,facts,units,group,reference_face)
            if facts.get("cloth"):
                record.setdefault("photoAwningRuns",[]).append(dict(edge=edge,source=facts.get("finishReference"),units=units))
            public_units=[v for v in units if v["use"]=="shop"]
            for sg in study_signs:
                if not public_units:continue
                pos=LineString(edge).project(Point(sg["x"],sg["z"]))
                unit=min(public_units,key=lambda v:abs(v["doorM"]-pos))
                sg["frontageDoorM"]=unit["doorM"]
                blade_faces.extend(mount_sign(sg,edge,unit,structure_ground,top,group,reference_face))
        edges[edge]=(False,True)
        reference_models.setdefault(key,[]).append({"edge":edge,"profile":layout})
    if key in reference_models or upper_reference_models:
        models=reference_models.get(key,[])+upper_reference_models
        emitted=[dict(edge=m["edge"],sources=m["profile"]["sources"],openings=m["profile"]["renderedOpenings"],
                      **({"upperOnlyFromM":round(m["profile"]["upperOnly"],2)} if "upperOnly" in m["profile"] else {}),
                      unmeasured="unknown beyond recorded openings") for m in models if "renderedOpenings" in m["profile"]]
        if emitted:record["photographedOpenings"]=emitted
        record.update(facadeSource=models[0]["profile"]["sources"][0] if key in reference_models else record["facadeSource"],
                      reconstructedFacades=len(models),
                      imageWindowCandidates=sum(len(m["profile"]["windows"]) for m in models),
                      measuredOpenings=sum(1 for m in models for p in m["profile"].get("survey",{}).get("parts",[]) if not p.get("inferredBay")),
                      inferredWindowBays=sum(m["profile"].get("inferredOpenings",0) for m in models),
                      measuredArches=sum(1 for m in models for p in m["profile"].get("survey",{}).get("parts",[]) if p["rise"]>.1),
                      facadeFinish="modeled glazing, trim and continuous game-material walls")
    shop_outline=arcade_plans.get(key,p)
    soffit=min(max(2.65,wall_top*.42),3.8,wall_top-.15) if key in world_arcades else SOFFIT
    if key in world_arcades:
        if key in row_evidence:
            record["coveredFrontage"]=row_evidence[key]
            for owner,centre,direction in row_posts:
                if owner==key:
                    from world_sites import mesh_part
                    mesh_part("tile_column",centre,direction,ground.height(*centre)+.1,group,face,scale_z=soffit-.1)
                    nav_solids.append(Point(centre).buffer(.22))
        small_house=False
        record["groundFloorPassage"]={"source":"conserved row inference" if key in row_evidence else "mapped pedestrian connection","soffitInferredM":round(soffit,2)}
    house_wall=31 if small_house and kind==10 else 64+surface_kind
    typology=program(t,use,retail) if custom and not landmark and not custom_house and key not in arcade_plans else ""
    if reference_models.get(key) and typology!="shop":typology=""
    finish_tile=None
    if small_house or typology=="warehouse":
        finish_tile=("paintedbrick" if surface=="brick" and pigment in ("d6d2c6","white") else ("commonbrick" if int(key)%3==0 else "brick") if kind==3 or typology=="terrace" and not surface else "clapboard" if kind==10 else "stone" if kind==1 else "stucco")
        if typology=="warehouse":finish_tile=finish_tile if surface and surface not in ("metal","steel","corrugated_metal") else "metal"
        if any((pigment_ref,wall_estimate,reference_models.get(key))) or pigment and finish_tile!="paintedbrick":finish_tile=None
    wall_layer="District finish "+finish_tile if finish_tile else None
    if finish_tile=="clapboard" and surface in ("wood","weatherboard","clapboard","siding"):
        finish_tile="bevelsiding";wall_layer="District finish "+finish_tile
    regional_field=None
    masonry=surface=="brick" or bool(home_region and not surface and kind==3 and use=="terrace")
    ordinary_brick=(mid_atlantic or home_region) and masonry and (small_house or plan.get("construction")=="shop house")
    if (regional_home or ordinary_brick) and not (pigment or pigment_ref or wall_estimate or colored_masonry or landmark or
                                                 reference_models.get(key) or observed_faces):
        family=regional_home["family"] if regional_home else None
        slot="mid-atlantic.wood-wall" if family=="clapboard porch house" else "mid-atlantic.brick-wall"
        regional_field=regional_catalog.material(slot)
        finish_tile=regional_field
        wall_layer="District finish "+finish_tile
        if regional_home:regional_home["wallField"]=regional_field
    if small_house and local_home and local_home.finish and not (
            pigment or pigment_ref or wall_estimate or colored_masonry or reference_models.get(key) or observed_faces):
        regional_field=finish_tile=local_home.finish
        wall_layer="District finish "+regional_field
        record["regionalDwelling"]["wallField"]=regional_field
    finish_edges=dict(edges)
    if key in row_evidence:
        finish_edges[tuple(map(tuple,row_evidence[key]["front"]))]=(True,False)
    face_finishes=finish_observations.match(p,finish_edges,historic,t,plan.get("primary") if plan else None) if finish_observations and not landmark and not reference_models.get(key) and not contained else {}
    if (appearance_learner and mid_atlantic and small_house and not (
            landmark or profile or historic or contained or schedule or custom_house or utility_mason
            or retail or pigment or pigment_ref or wall_estimate or observations or layouts
            or observed_faces or face_finishes or key in arcade_plans or key in captioned_fronts)
            and (wall_study:=height_footprints.get(identity)) and wall_study[0]==t.get("building")):
        raw_wall=wall_study[1]
        if raw_wall is p or raw_wall.equals(p):
            wall_context=facade_context(t,use,raw_wall.area,any(party for _,party in original_edges.values()))
            if wall_context:
                wall_group,native_wall=wall_context
                center=raw_wall.centroid
                candidate=shadow_material(appearance_learner,identity,ORIGIN[1]+center.y/SCALE[1],
                                          ORIGIN[0]+center.x/SCALE[0],wall_group,native_wall,t,facade_record,surface)
                if candidate:record["facadeMaterialLearning"]=candidate
    continuous_brick=None
    inferred_brick=(small_house and use=="terrace" or
                    (regional_home or {}).get("family") in ("brick rowhouse","brick corner shop-house"))
    if (custom and (mid_atlantic or home_region) and not (pigment or pigment_ref or wall_estimate
            or colored_masonry or landmark or custom_house or observed_faces or face_finishes
            or reference_models.get(key) or schedule or contained or key in arcade_plans or utility_mason)
            and plain_brick(surface,t,facade_record,historic,inferred=inferred_brick)):
        continuous_brick=regional_catalog.material("mid-atlantic.brick-wall")
        regional_field=finish_tile=continuous_brick
        wall_layer="District finish "+finish_tile
        record["continuousWallFinish"]={"id":finish_tile,"basis":
            "compatible plain brick material evidence" if surface else "regional attached masonry form"}
        if regional_home:regional_home["wallField"]=finish_tile
        if local_home:record["regionalDwelling"]["wallField"]=finish_tile
    # Keep a documented veneer or other local brick rendering family;
    # only its material coordinates should be shared within this building.
    wall_field=continuous_brick
    if (wall_field is None and custom and surface=="brick" and not (
            landmark or custom_house or observed_faces or face_finishes or reference_models.get(key)
            or schedule or contained or key in arcade_plans or utility_mason)):
        wall_field=(color,house_wall)
    if finish_tile:
        record["finishTile"]=finish_tile
        if regional_field and (asset_id:=regional_catalog.record_material(regional_field)):
            record["catalogFinish"]={"id":asset_id,"appearanceEvidence":"inferred"}
    elif wall_estimate:
        record["wallColorEstimate"]={**wall_estimate,"scope":"base wall pigment where a documented facade does not replace it"}
    if custom and not typology and not utility_mason and not landmark and not retail and not small_house and not reference_models.get(key) and key not in arcade_plans and wall_top>=14 and p.area>=110:
        typology="lobby";record["entranceProgramSource"]="inferred common entrance from occupied multistorey floorplate"
    if typology:
        record["streetAssembly"]=typology
        active=[edge for edge,(front,party) in edges.items() if front and not party and math.dist(*edge)>2]
        if active:record["primaryFrontage"]=max(active,key=lambda e:(bool(entrances.get(e)),math.dist(*e)))
    if small_house and not any(entrances.values()):
        if local_home and local_home.family=="federal-period house" and plan["primary"]:
            front=plan["primary"]
            entrances[front]=[math.dist(*front)*.5]
            record["inferredEntranceSource"]="central entrance on an otherwise unmapped Federal-period frontage"
        added=terrace_entries(edges,entrances,typology)
        if added:record.update(inferredFrontDoors=len(added),inferredEntranceSource="street-facing frontage rhythm")
    if typology=="shop" and not any(entrances.values()) and not tenants[key]:
        active=[edge for edge,(front,party) in edges.items() if front and not party and math.dist(*edge)>3.5]
        for first in active:
            corner=next((second for second in active if first[1]==second[0] and abs(np.dot(np.subtract(first[1],first[0]),np.subtract(second[1],second[0])))/(math.dist(*first)*math.dist(*second))<.67),None)
            if corner:
                edge=max((first,corner),key=lambda e:math.dist(*e))
                u=math.dist(*edge)-1.6 if edge==first else 1.6
                u=clearance.fit_entry(edge,u,1.20)
                if u is None:continue
                entrances[edge]=[u];record["inferredEntranceSource"]="corner of two exposed street elevations"
                record["primaryFrontage"]=edge
                break
    from street_detail import bay_dimensions, observed_parts
    for finish_edge,wall_obs in face_finishes.items():
        width=math.dist(*finish_edge)
        estimated_door = (wall_obs.get("openingSchedule") and
                          record.get("inferredEntranceSource") == "street-facing frontage rhythm")
        if wall_obs.get("sideDoor") and (not entrances.get(finish_edge) or estimated_door):
            entrances[finish_edge]=[width*wall_obs["sideDoor"]]
            record["inferredEntranceSource"]="portal axis estimated from the matched street photograph"
            if finish_edge in wall_plans:wall_plans[finish_edge]["door"]=entrances[finish_edge][0]
        if wall_obs.get("oriel") and wall_top>8:
            door=(entrances.get(finish_edge) or [wall_plans.get(finish_edge,{}).get("door")])[0]
            if door is not None:
                axis_m,half=bay_dimensions(width,door)
                clearance.reserve(finish_edge,"projecting bay",axis_m-half,axis_m+half,wall_top*.31,wall_top*.85)
        if finish_edge in wall_plans:wall_plans[finish_edge]["fieldFinish"]=wall_obs.get("field")
    if typology and edges:
        longest=max((edge for edge,(front,party) in edges.items() if front and not party),key=lambda e:math.dist(*e),default=None)
        counts=collections.Counter()
        for edge,(front,party) in edges.items():
            role="party" if party else "street" if front else "side"
            if role=="side" and longest:
                v=np.subtract(edge[1],edge[0]);w=np.subtract(longest[1],longest[0])
                if np.dot(v,w)<-.65*math.dist(*edge)*math.dist(*longest):role="rear"
            counts[role]+=1
        counts["courtyard"]=sum(len(r.coords)-1 for r in p.interiors);record["wallRoles"]=dict(counts)
    # A converted row house retains its narrow domestic door and principal-floor
    # composition even where today's apartments would normally get a glass lobby.
    if (historic.get("build_type","").lower()=="row house" and not retail and not landmark
            and not schedule and not reference_models.get(key) and not contained):
        front=plan.get("primary")
        if front and front not in observed_faces and 3.75<=math.dist(*front)<=14 and 5.1<=wall_top<=23:
            width=math.dist(*front)
            top=house_roof.wall_height(*front) if house_roof else sampled.frontage_height(front) if isinstance(sampled,SurveyRoof) else wall_top
            doors=entrances.get(front) or [wall_plans[front]["door"]]
            if len(doors)==1 and top>5.1:
                detailing=changes.get("laterStyle") or historic.get("style_prim","")
                spec=period_row(width,detailing,surface)
                # Assign evidence to the masonry mesh that forms the window reveals.
                material=FIELD_MATERIALS.get(face_finishes.get(front,{}).get("field"))
                if material:
                    spec=(*spec[:4],material,*spec[5:])
                    masonry_fields[front]=material
                if inventory_roof:spec=(*spec[:3],"gable",*spec[4:])
                approach=doorstep(front,doors[0],mapped_sidewalk,surface_roads,water,frontages.solids,access_barriers,level_entry=changes.get("stoop")=="removed")
                landing,connector=approach if approach else (0,None)
                if connector is not None:
                    flat("Sidewalks",connector,.145,(166,161,150),0,True)
                    entry_walks=entry_walks.union(connector)
                # A documented removal overrides the local high-stoop rule.
                stair_run=0.0 if changes.get("stoop")=="removed" else landing
                visible_floors=max(2,floors-1) if inventory_roof and floors>=3 else floors
                projected=changes.get("bay")=="projecting" and street_kit and width>=4.6 and top>=6.2
                if projected:
                    bay_axis=width*.70 if doors[0]<width*.50 else width*.30
                    half=1.55*min(1.0,width/8)
                    clearance.reserve(front,"projecting bay",bay_axis-half,bay_axis+half,top*.44-.12,top*.44+2.75)
                row_observation = face_finishes.get(front, {})
                row_openings = row_observation.get("openingSchedule")
                if row_openings and not projected and abs(doors[0] / width - row_observation["sideDoor"]) < .06:
                    from observed_row import build as build_observed_row
                    record["streetCarpentry"] = build_observed_row(front, top, doors[0], stair_run, row_observation, group, reference_face,
                                                                  entry_footprints=foundation_entry_footprints)
                    masonry_fields[front] = row_openings["finishDescription"]
                    plan["evidence"]["axes"] = dict(value=record["streetCarpentry"]["openingRows"],
                                                     source=row_observation["source"],date=row_observation["date"],confidence=row_observation["confidence"])
                    plan.update(layoutSource=row_observation["source"],layoutDate=row_observation["date"],layoutConfidence=row_observation["confidence"])
                    wall_plans[front]["observedOpeningRows"] = record["streetCarpentry"]["openingRows"]
                else:
                    record["streetCarpentry"]=row_elevation(front,doors,top,spec,int(key),visible_floors,group,reference_face,False,street_kit,stair_run,
                                                          entry_footprints=foundation_entry_footprints)
                if projected:
                    street_kit.place(Elevation(front,group,reference_face),"canted_bay",bay_axis,top*.44,.13,(min(1.0,width/8),1,.83))
                    record["streetCarpentry"]["projectionSource"]="inventory records added bay; level and position inferred"
                if changes.get("stoop")=="removed":record["streetCarpentry"]["stoopSource"]="removal recorded for this address by the preservation inventory"
                record["streetCarpentry"].update(approachM=round(landing,2),linkedWalk=bool(approach))
                if "openingRows" not in record["streetCarpentry"]:
                    record["streetCarpentry"]["source"]="preservation building type; entry height and joinery inferred from street clearance"
                planned_rows.add(front)
    if plan.get("construction")=="banking hall" and not typology:typology="civic"
    if typology=="warehouse":
        service=loading_access.wall(edges,frontages.solids)
        van=lot_access.access(p,3.1,service) if service else None
        if not van:service=None
        if service:
            record["serviceFrontage"]=service
            if large_use and large_use.family=="warehouse" and not (
                    landmark or reference_models.get(key) or service in observed_faces or service in face_finishes
                    or tenants[key] or confirmed_doors):
                detail=emit_large_site_face(large_use,service,wall_top,floors,group,face,service=large_site_service)
                record["loadingBays"]=len(detail["serviceDoors"]) if detail else 0
                if detail:
                    record["largeSiteBuilding"]["elevations"]=[detail]
            else:
                record["loadingBays"]=assembly(service,wall_top,typology,[],color,face,group)
            record["loadingWallSource"]="faces mapped service road; door count inferred"
            if record["loadingBays"] and van["distance"]-van["roadWidth"]*.5>=4 and math.dist(*service)>=7 and wall_top>=5:
                (a,b)=service;span=math.dist(a,b);mid=LineString(service).centroid
                fixture=site_parts.put("dock",mid.coords[0],((b[0]-a[0])/span,(b[1]-a[1])/span),(min(1.8,span/7.3),1,1),key,
                    "warehouse, mapped service road and verified van-width approach; dock inferred",van["roadPoint"],walkable=True)
                fixture["vehicleApproach"]=van;lot_access.apron(van,mid.coords[0],flat,roads,surveys.paths)
                record["servicePlatform"]="raised dock with open cantilever canopy and end steps"
        public=next((e for e in sorted(edges,key=lambda e:-math.dist(*e)) if e!=service and edges[e]==(True,False) and math.dist(*e)>4),None)
        if public:assembly(public,wall_top,"personnel",entrances.get(public,[]),color,face,group)
    cafe_fronts=set()
    if service_cafe and typology=="shop" and not (reference_models.get(key) or key in captioned_fronts):
        for edge,(_,party) in edges.items():
            if party or edge in observed_faces or edge in face_finishes or edge in planned_rows:
                continue
            fitted=cafe_layout(service_cafe,edge,entrances.get(edge,[]),wall_top,surface_roads,ORIGIN,SCALE)
            if fitted:
                detail=cafe_front(service_cafe,edge,fitted,wall_top,color,group,reference_face,regional_catalog)
                record.setdefault("restaurantFrontages",[]).append(dict(edge=edge,**detail))
                cafe_fronts.add(edge)
    shape_edge=None
    specialty=""
    if small_house and not reference_models.get(key) and not contained and not landmark:
        if schedule and t.get("addr:housenumber") in ("415","435"):
            specialty="mansard" if t["addr:housenumber"]=="435" else "stair sash"
        elif typology=="terrace" and original_roof=="mansard":
            specialty="mansard"
        if specialty:
            nearby=[(i,road_query[i][1].get("name",""),road_query[i][2]) for i in front_road_index.query(p,predicate="dwithin",distance=18)]
            shape_edge=street_edge(original_edges,entrances,nearby,t.get("addr:street",""))
            if shape_edge and not 3.8<=math.dist(*shape_edge)<=10:shape_edge=None
            if shape_edge:
                inset=recess_plan(p,shape_edge,1.24)
                if inset.geom_type!="Polygon" or inset.area<p.area*.68:shape_edge=None
    shop_grades={}
    if (custom and retail and typology=="shop" and not (landmark or small_house or fuel_shop or sampled
            or house_roof or stack or key in arcade_plans or key in captioned_fronts)
            and wall_top<3.75 and abs(base-wall_top)<.02):
        # Only the legacy multi-tenant storefront path needs this correction.
        # Photos, mapped awnings and special frontage owners keep their fitters.
        grade_parts=None
        def sidewalk_at(x,z):
            approach=Point(x,z)
            return pavement.covers(approach) or surveys.paths.covers(approach)
        for edge,doors in entrances.items():
            if (edges.get(edge)!=(True,False) or edge in observed_faces or edge in face_finishes
                    or edge in planned_rows or edge in cafe_fronts
                    or any(mount_edge==edge for mount_edge,*_ in mapped_fabric)):
                continue
            signs=[s for s in tenants[key] if tuple(map(tuple,s["edge"]))==edge]
            if len(signs)<2 or any(not s.get("sourceOsm") or any(s.get(k) for k in
                    ("mark","signStudy","signReference","observedArt","printPath","headerMounted")) for s in signs):
                continue
            if grade_parts is None:
                grade_parts=[(i,part,eaves(tags,h)) for i,(tags,pp,h) in enumerate(structural)
                             if h>=base+.1 for part in pieces(pp.intersection(p),"Polygon")]
            fit=fit_shop_grade(edge,doors,signs,ground.height,sidewalk_at,structure_ground,wall_top,grade_parts)
            if fit is None:
                continue
            shop_grades[edge]=fit
            record.setdefault("groundedShopFrontages",[]).append(dict(edge=edge,thresholdY=round(fit.datum+SHOP_THRESHOLD,3),
                eaveY=round(fit.datum+fit.height,3),source="mapped entrance and approach grade inside existing shell"))
    authored_frontages=authored_stock_face=None
    if (custom and identity=="way/929039489" and not (
            typology or small_house or landmark or custom_house or sampled or house_roof or contained
            or planned_rows or observed_faces or face_finishes or reference_models.get(key)
            or key in captioned_fronts or key in arcade_plans or shop_grades or cafe_fronts
            or any(entrances.values()))):
        from east_church_frontage import build as schley_frontage, keep_adjacent_frontage
        if street_walk is None:
            street_walk=pavement.union(surveys.paths.intersection(survey_surfaces))
        authored_frontages,authored=schley_frontage(identity,t,p,edges,ORIGIN,SCALE,wall_top,structure_ground,
            ground.height,street_walk,step_blocked,group,absolute_face,foundation_entry_footprints)
        if authored:
            record["authoredFrontage"]=authored
            authored_stock_face=keep_adjacent_frontage(authored_frontages)
    elif (frontage_index and use=="yes" and plan.get("construction")=="unclassified"
            and not (typology or small_house or landmark or custom_house or sampled or house_roof
                or contained or schedule or planned_rows or observed_faces or face_finishes
                or reference_models.get(key) or key in captioned_fronts or key in arcade_plans
                or shop_grades or cafe_fronts or any(entrances.values()))
            and all(t.get(tag)!="no" for tag in ("building:windows","windows"))):
        match=frontage_index.documented_opening_face(key,t,edges,feature=identity)
        if match and "walkup" in match[1]:
            from paired_walkup import build as build_paired_walkup
            edge,evidence=match
            if street_walk is None:
                street_walk=pavement.union(surveys.paths.intersection(survey_surfaces))
            allow_door=all(t.get(tag)!="no" for tag in ("entrance","doors","building:doors"))
            detail=build_paired_walkup(edge,wall_top,structure_ground,evidence,ground.height,
                street_walk,step_blocked,group,absolute_face,foundation_entry_footprints,nav_solids,
                allow_door=allow_door)
            if detail:
                # A collapsed remainder keeps the original mass, roof and all
                # other walls, with this elevation supplied by the observed kit.
                authored_frontages={edge:(edge[0],edge[0])}
                planned_rows.add(edge)
                record["observedWalkup"]=detail
                walkup_plaques[key]=detail["plaque"]
    retail_shell=None
    retail_roof_height=None
    if (custom and custom.get("countryCode")=="US" and tenants[key] and wall_top>=4.2
            and not (large_use and large_use.family=="mall")
            and not (landmark or small_house or contained or utility_mason or fuel_shop or service_cafe or house_roof or shop_grades
                     or key in restaurant_evidence() or (assessor_storeys and assessor_storeys>=2)
                     or observed_faces or face_finishes or reference_models.get(key) or key in arcade_plans
                     or key in captioned_fronts or planned_rows or cafe_fronts or cafe_roof or key in row_evidence)
            and PLAY.covers(p) and typology not in ("warehouse","lobby","civic")):
        from retail_shells import shell_profile, build_shell
        retail_shell=shell_profile(key,t,p,tenants[key],ways,node_tags,nodes)
    large_detail=[]
    if (large_use and not retail_shell and large_use.family!="warehouse" and PLAY.intersects(p) and not (
            small_house or landmark or custom_house or utility_mason or garage_entrances and is_garage(t)
            or large_use.family=="big-box retail" and (t.get("name") or t.get("operator"))
            or fuel_shop or contained or t.get("brand") or t.get("brand:wikidata") or tenants[key] or confirmed_doors
            or t.get("awning") or reference_models.get(key) or upper_reference_models
            or key in captioned_fronts or key in arcade_plans or schedule or planned_rows
            or authored_frontages or shop_grades or face_finishes or observed_faces
            or frontage_index and (identity in frontage_index.opening_surveys or key in frontage_index.opening_surveys))):
        large_detail=dress_large_site(large_use,t,edges,entrances,confirmed_doors,wall_top,floors,group,reference_face,
                                      approach=partial(addressed_entry_grade,continuous=True,surveyed_frontage=True),
                                      datum=structure_ground,service=large_site_service)
        if large_detail:
            site_record=record["largeSiteBuilding"]
            site_record["elevations"]=large_detail
            if not wall_layer and not (surface or t.get("building:material") or t.get("building:colour")):
                wall_layer="District finish "+large_site_finish(large_use)
                record["finishTile"]=large_site_finish(large_use)
                site_record["finishBasis"]="regional generic material"
    if retail_shell:
        from retail_shells import DECK_METRES,SITES,source_grade,retail_roof_surface
        if key in DECK_METRES and not (sampled or recorded_height or original_roof) and wall_top==base:
            base=wall_top=DECK_METRES[key]+source_grade(key,tenants[key],ground)-structure_ground
            record.update(heightMetres=round(base,2),heightSource="USGS Western Maryland 2021 retail roof median")
            retail_roof_height=retail_roof_surface(key,wall_top,ORIGIN,SCALE,p)
        if key in SITES:
            crest={"157797266":11.1,"165189420":8.96,"239526916":12.49,"160423032":10.43}
            if key in crest:
                sign=next(s for s in tenants[key] if s.get("sourceOsm")==SITES[key][0])
                sign["retailCrestY"]=source_grade(key,tenants[key],ground)+crest[key]
        nav_solids.append(p)
        def retail_entry_grade(edge,axis,pad):
            if not inferred_entry_approach(pad,True):return None
            heights=[ground.height(x,z) for x,z in pad.exterior.coords]
            if max(heights)-min(heights)>.12:return None
            return addressed_entry_grade(edge,axis,continuous=True,surveyed_frontage=True)
        retail_donor=(restaurant_display(regional_catalog,key,t,p,tenants[key],nodes,node_tags)
                      if retail_shell[0]=="mapped single-tenant restaurant" else None)
        retail_glazing=[]
        def fit_retail_display(kit,l,r,b,h,frame):
            fitted=insert_confirmed_display(kit,retail_donor,l,r,b,h,frame)
            if fitted:retail_glazing.append(fitted)
            return bool(fitted)
        record["retailBuilding"]=build_shell(key,p,wall_top,tenants[key],entrances,edges,group,face,flat,finish,
            ORIGIN,SCALE,profile=retail_shell,wall_color=color,roof_color=roof_tone,
            wall_field=wall_layer.removeprefix("District finish ") if wall_layer and t.get("building:material") else None,
            flat_roof=not sampled and wall_top==base,nodes=nodes,entry_grade=retail_entry_grade,
            obstructed=step_blocked,absolute_face=absolute_face,approaches=public_frontage_approaches,datum=structure_ground,
            roof_at=retail_roof_height,dining_display=fit_retail_display if retail_donor else None)
        if retail_glazing:
            regional_catalog.include_object(retail_donor[0])
            record["retailBuilding"]["catalogDisplays"]=retail_glazing
    elif small_house:
        if shape_edge:
            nav_solids.append(p)
            solid("Buildings",inset,.10,base,color,house_wall,roof_tone,roof_mode=finish,wall_layer=wall_layer)
            house_roof=None;sampled=None;wall_top=base
            record.update(roofSource=SURVEY if schedule else "mapped mansard",roof=specialty)
            record.pop("roofSections",None);record.pop("roofFitErrorMetres",None)
            record["streetCarpentry"]=setback_house(shape_edge,base,specialty,group,reference_face,street_kit)
        elif house_roof:
            nav_solids.append(p)
            roof_pixels=roof_color_image if aerial_roof_tone is not None else None
            house_roof.build(color,roof_tone,house_wall,group,face,roof_pixels,finish,wall_layer=wall_layer)
            if roof_pixels:record["roofColorSource"]="Maryland iMAP RGB orthophotography" if roof_pixels is not roof_image else "USDA NAIP orthophotography"
        else:solid("Buildings",p,.1,wall_top,color,0 if regional_field else house_wall,roof_tone,roof_mode=finish,wall_layer=wall_layer)
        garage_entries=vehicles.draw(p,wall_top,group,face,number)
        joinery_edges={e:v for e,v in edges.items() if e not in planned_rows}
        if shape_edge:
            trimmed=LineString(shape_edge)
            joinery_edges={e:v for e,v in edges.items() if any(trimmed.distance(Point(pt))>.03 for pt in e)}
        elif schedule and schedule[1]=="turret" and not reference_models.get(key):
            near=[(i,road_query[i][1].get("name",""),road_query[i][2]) for i in front_road_index.query(p,predicate="dwithin",distance=18)]
            modeled=turret_fronts(original_edges,near,t.get("addr:street",""),base,group,reference_face)
            if modeled:
                walls=[LineString(e) for e in modeled]
                joinery_edges={e:v for e,v in edges.items() if not any(all(wall.distance(Point(pt))<.03 for pt in e) for wall in walls)}
                record["streetCarpentry"]=dict(type="rowhouse",upperForm="three-storey polygonal turret following mapped corners",front=modeled[0],source=SURVEY)
        elif not planned_rows and mid_atlantic and (typology=="terrace" or use in ("house","residential","townhouse","row_house") and any(party for _,party in original_edges.values())) and not reference_models.get(key):
            near_roads=[(i,road_query[i][1].get("name",""),road_query[i][2]) for i in front_road_index.query(p,predicate="dwithin",distance=23)]
            chosen=street_edge(original_edges,entrances,near_roads,t.get("addr:street",""))
            if chosen and not garage_entries and not lot_pavement.garage([chosen]):
                width=math.dist(*chosen);line=LineString(chosen)
                subs=[e for e in edges if all(line.distance(Point(pt))<.03 for pt in e)]
                top=house_roof.wall_height(*chosen) if house_roof else wall_top
                if 5.1<=top<=17 and width<=13:
                    doors=sorted(line.project(LineString(e).interpolate(u)) for e in subs for u in entrances.get(e,[]))
                    # Keep each individual frontage. Wide undivided terrace records keep the existing multi-door assembly.
                    if len(doors)<=1 and (not regional_home or not doors or .70<=doors[0]<=width-.70):
                        seed=int(key)
                        spec=schedule or (max(2,min(4,round(width/2.0))),"pilaster" if seed%3 else "transom","bracket" if seed%3 else "box","","flemish" if seed%4==0 else "commonbrick",False)
                        if regional_home and regional_home["family"]=="brick rowhouse":
                            field=regional_field or (color,64+surface_kind)
                            spec=mid_atlantic_row(width,field)
                        # Assign evidence to the masonry mesh that forms the window reveals.
                        material=FIELD_MATERIALS.get(face_finishes.get(chosen,{}).get("field"))
                        if material:
                            spec=(*spec[:4],material,*spec[5:])
                            masonry_fields[chosen]=material
                        elif continuous_brick:
                            spec=(*spec[:4],continuous_brick,*spec[5:])
                        elif wall_estimate:
                            spec=(*spec[:4],(color,64+surface_kind),*spec[5:])
                        fitted=regional_home and regional_home["family"]=="brick rowhouse"
                        if fitted and not doors:
                            doors=[width*.20 if seed%2 else width*.80]
                        access=doorstep(chosen,doors[0],mapped_sidewalk,surface_roads,water,frontages.solids,access_barriers) if fitted else None
                        if fitted and not entrances.get(chosen) and not any(entrances.get(e) for e in subs):
                            pt=line.interpolate(doors[0])
                            part=min(subs,key=lambda e:LineString(e).distance(pt),default=None)
                            if part:
                                entrances[part]=[LineString(part).project(pt)]
                                record["inferredEntranceSource"]="side entry of an attached regional home"
                        if access and access[1] is not None:
                            flat("Sidewalks",access[1],.145,(166,161,150),0,True)
                            entry_walks=entry_walks.union(access[1])
                        record["streetCarpentry"]=row_elevation(chosen,doors,top,spec,seed,3 if schedule else floors,group,reference_face,bool(schedule),street_kit,
                                                                 approach=min(access[0],1.38) if access else None,regional=fitted,
                                                                 entry_footprints=foundation_entry_footprints)
                        if not schedule and house_roof and any(s.form=="shed" and s.polygon.area>=p.area*.50 for s in house_roof.parts) and abs(chosen[1][0]-chosen[0][0])>.75*width:
                            street_parapet(chosen,top,group,reference_face)
                            record["streetCarpentry"]["roofEdge"]="raised parapet and stepped party-wall returns (regional inference on surveyed shed roof)"
                        joinery_edges={e:v for e,v in edges.items() if e not in subs}
        local_porch=None
        grade_portico=None
        eligible_fittings=bool(custom and (mid_atlantic or home_region) and not (landmark or contained or custom_house))
        entry_style=porch_style(t,surface,local_home,regional_home) if eligible_fittings else None
        ramp_points=tuple(entrance_points.geometries[i] for i in nearby_doors if
                          any(node_tags[entrance_ids[i]].get(tag)=="yes" for tag in ("ramp","ramp:wheelchair"))) if eligible_fittings else ()
        if (mid_atlantic or local_home and local_home.porch) and not ramp_points and not record.get("streetCarpentry") and not schedule and not reference_models.get(key) and not contained and not garage_entries:
            near=[(i,tags.get("name",""),line) for i in front_road_index.query(p,predicate="dwithin",distance=24) for _,tags,line,_,_ in [road_query[i]] if tags.get("highway") not in ("service","trunk","motorway")]
            entry_edge=street_edge(original_edges,entrances,near,t.get("addr:street",""),allow_setback=True)
            if entry_edge and not lot_pavement.garage([entry_edge]):
                wall=LineString(entry_edge);pieces_on_wall=[e for e in edges if all(wall.distance(Point(pt))<.03 for pt in e)]
                located=[wall.project(LineString(e).interpolate(u)) for e in pieces_on_wall for u in entrances.get(e,[])]
                curb=min((line.distance(wall.centroid)-road_query[i][3]*.5 for i,_,line in near),default=0)
                if len(located)<=1 and 3.45<=wall.length<=15 and 2.82<curb<17 and (located or not any(entrances.values())):
                    top=house_roof.wall_height(*entry_edge) if house_roof else wall_top
                    u=located[0] if located else wall.length*(.26 if int(key)%2 else .74)
                    # Site evidence fixes the shell. The entry and optional bay project into the front setback.
                    shed=regional_home is not None and regional_home["family"]=="clapboard porch house"
                    if covered_entry_walks is None:
                        # A surveyed walk is rendered separately from the imagery and synthetic walk mask.
                        receiving_walks=surveys.paths.intersection(survey_surfaces)
                        covered_entry_walks=mapped_sidewalk.union(receiving_walks).difference(transit_cut)
                    access=doorstep(entry_edge,u,covered_entry_walks,surface_roads,water,frontages.solids,access_barriers)
                    if shed and not .79<=u<=wall.length-.79:access=None
                    if shed and access:
                        porch_depth=min(1.88,curb-1.84,access[0]+.16)
                        a,b=entry_edge
                        nx,nz=(b[1]-a[1])/wall.length,(a[0]-b[0])/wall.length
                        door=wall.interpolate(u)
                        porch_area=LineString([(door.x+nx*.025,door.y+nz*.025),
                                               (door.x+nx*porch_depth,door.y+nz*porch_depth)]).buffer(1.60,cap_style="flat")
                        if (porch_area.intersects(water) or porch_area.intersects(surface_roads) or
                                len(porch_index.query(porch_area,predicate="intersects")) or
                                len(frontages.solids.query(porch_area,predicate="intersects")) or
                                len(access_barriers.query(porch_area,predicate="intersects"))):
                            access=None
                    if local_home and local_home.porch:
                        facade_has_awning=any(edge in pieces_on_wall for edge,*_ in mapped_fabric)
                        fitted_porch=porch_outline(entry_edge,u,curb,access[0]) if access and not facade_has_awning else None
                        model=None
                        if fitted_porch:
                            left,right,depth,outline=fitted_porch
                            heights_on_porch=[ground.height(*q) for q in outline.exterior.coords]
                            if (max(heights_on_porch)-min(heights_on_porch)<=.18 and
                                    all(abs(y-structure_ground)<=.22 for y in heights_on_porch) and
                                    not outline.intersects(water) and not outline.intersects(surface_roads) and
                                    not len(porch_index.query(outline,predicate="intersects")) and
                                    not len(frontages.solids.query(outline,predicate="intersects")) and
                                    not len(access_barriers.query(outline,predicate="intersects"))):
                                if cottage_pavement is None:
                                    # Do not use entrance links as proof of the receiving walk.
                                    cottage_pavement=union_all([
                                        pavement.intersection(tagged_walks.union(inferred_walks)),
                                        surveys.paths.intersection(survey_surfaces)
                                    ]).difference(transit_cut)
                                door_at=wall.interpolate(u)
                                doorstep_ground=ground.height(door_at.x,door_at.y)
                                datum=(2*doorstep_ground+structure_ground)/3
                                walk_bounds=PLAY.buffer(-1.35,join_style=2)
                                def cottage_blocked(link):
                                    return (link.intersects(water) or link.intersects(surface_roads) or
                                            link.intersects(transit_cut) or not walk_bounds.covers(link) or
                                            any(len(index.query(link,predicate="intersects"))
                                                for index in (frontages.solids,access_barriers,porch_index)))
                                link=cottage_approach(entry_edge,u,depth,cottage_pavement,ground.height,
                                                      datum+.26,cottage_blocked)
                                if link is not None and not outline.intersects(transit_cut) and walk_bounds.covers(outline):
                                    def cottage_face(mesh,coords,uvs,color,mode,indices):
                                        face(mesh,[(x,datum+y,z) for x,y,z in coords],uvs,color,mode,indices,world_space=True)
                                    post_start=len(nav_solids)
                                    model=covered_entry(entry_edge,u,top,depth+2,False,group,cottage_face,shed=True,
                                          entry_footprints=foundation_entry_footprints,nav_solids=nav_solids,wide=(left,right),
                                          walk_deck=lambda deck,y:cottage_decks.append((deck,datum+y,nav_solids[post_start:])),
                                          residential_style=entry_style)
                                    if model:
                                        local_porch=entry_edge
                                        flat("Sidewalks",link,.145,(166,161,150),0,True)
                                        entry_walks=entry_walks.union(link)
                    else:
                        model=None
                        grade_fit=eligible_fittings and not shed and not street_kit
                        if grade_fit and access:
                            host=min((e for e in pieces_on_wall if e in joinery_edges and joinery_edges[e]==(True,False)),
                                     key=lambda e:LineString(e).distance(wall.interpolate(u)),default=None)
                            hosts_entry=(host is not None and LineString(host).distance(wall.interpolate(u))<.025 and
                                         door_half_width(host,LineString(host).project(wall.interpolate(u))) is not None)
                            preserves_face=not any(e in observed_faces or face_finishes.get(e,{}).get("openingSchedule") for e in pieces_on_wall)
                            if hosts_entry and preserves_face and all(t.get(tag)!="no" for tag in ("doors","building:doors","entrance")):
                                grade_portico=portico_landing(entry_edge,u,top,min(curb-2,access[0]),ground.height,
                                                             structure_ground,step_blocked)
                        if access and (not grade_fit or grade_portico):
                            added_walks=[];post_start=len(nav_solids)
                            model=covered_entry(entry_edge,u,top,min(curb,access[0]+2),not shed and use in ("semidetached_house","detached","house") and curb>4.75,
                                                group,reference_face,street_kit,shed=shed,
                                                entry_footprints=foundation_entry_footprints,nav_solids=nav_solids,
                                                residential_style=entry_style,landing=grade_portico,absolute_face=absolute_face,
                                                walk_deck=lambda deck,y:added_walks.append((deck,y)) if grade_portico else None)
                            if grade_portico and model:
                                cottage_decks.extend((deck,y,nav_solids[post_start:]) for deck,y in added_walks)
                            else:grade_portico=None
                    if model:
                        model["approachM"]=round(access[0],2)
                        if local_porch is None and access[1] is not None:
                            flat("Sidewalks",access[1],.145,(166,161,150),0,True)
                            entry_walks=entry_walks.union(access[1])
                        record["coveredEntry"]=model
                        if shed and entry_style or grade_portico:
                            local_porch=entry_edge
                        if not located:
                            pt=wall.interpolate(u)
                            part=min(pieces_on_wall,key=lambda e:LineString(e).distance(pt),default=None)
                            if part:
                                entrances[part]=[LineString(part).project(pt)]
                                record["inferredEntranceSource"]="street-facing front setback (regional inference)"
        if schedule and t.get("addr:housenumber") in ("425","427","429") and record.get("streetCarpentry"):
            endwall=record["streetCarpentry"]["front"];a,b=endwall;span=math.dist(a,b);dx=(b[0]-a[0])/span;dz=(b[1]-a[1])/span
            door_pts=[LineString(e).interpolate(u) for e,ds in entrances.items() for u in ds]
            for u in sorted((1.03,span-1.03),key=lambda v:-min((LineString(endwall).interpolate(v).distance(pt) for pt in door_pts),default=v)):
                x=a[0]+u*dx+dz*.28;z=a[1]+u*dz-dx*.28
                hatch=LineString([(x,z),(x+1.28*dz,z-1.28*dx)]).buffer(.70,cap_style="flat")
                if hatch.intersects(roads) or any(hatch.distance(pt)<1.03 for pt in door_pts) or any(hatch.intersects(l) for l in walk_ends.geometries[walk_ends.query(hatch,predicate="dwithin",distance=.20)]):continue
                for i in front_road_index.query(hatch,predicate="dwithin",distance=12):
                    _,_,rd,wt,_=road_query[i]
                    if hatch.distance(rd)<wt*.5+1.6:break
                else:
                    site_parts.put("cellar_hatch",(x,z),(dx,dz),(1,1,1),key,"Society Hill inventory records cellar bulkhead; side and dimensions inferred",walkable=True)
                    nav_solids.append(hatch);break
        housing_hardware=None
        if eligible_fittings and PLAY.covers(p.representative_point()):
            housing_hardware=dict(tags=t,key=identity,footprint=p,roof=roof_context,
                                  material=surface,family=local_home.family if local_home else plan.get("construction",""),
                                  issued=set(),unresolved=set(),ramp_points=ramp_points,paths=mapped_sidewalk,nav=nav_solids,
                                  blocked=lambda pad: step_blocked(pad) or pad.intersects(pavement),
                                  walk_surface=lambda deck,y:cottage_decks.append((deck,y,[])))
        house_fit=house_assessment=None
        if custom and PLAY.covers(p.representative_point()):
            addresses=set(frontage_index.address_identities.get(key,()))
            if t.get("addr:housenumber") and t.get("addr:street"):
                addresses.add((t["addr:housenumber"].strip().casefold(),street_key(t["addr:street"])))
            rhythm_axes=[(edge,u) for edge,axes in entrances.items() for u in axes]
            reuse_setback=(rhythm_axes[0] if len(rhythm_axes)==1 and not len(nearby_doors)
                and record.get("inferredEntranceSource")=="street-facing frontage rhythm" else None)
            setback_exclusion=setback_owner(t,use,addresses,{} if reuse_setback else entrances,len(nearby_doors),
                                            bool(contained or t.get("_parentOsm") or t.get("building:part")))
            def fit_yard(edge,axis,datum,top):
                global setback_approaches,setback_obstacles
                if setback_exclusion:
                    return None,setback_exclusion
                if setback_approaches is None:
                    # Pavement and actual sidewalk survey surfaces share the .12 m datum.
                    surveyed=union_all([g for (kind,_),g in surveys.surfaces.items() if kind=="Sidewalk"])
                    sidewalk=[*pieces(pavement,"Polygon"),*pieces(surveyed.intersection(survey_surfaces),"Polygon")]
                    paths_observed=union_all([g for (kind,_),g in surveys.surfaces.items() if kind=="Walking Path"])
                    setback_obstacles=STRtree([Point(nodes[n]).buffer(.35) for n,tags in node_tags.items()
                                                if tags.get("natural")=="tree"]+
                                               [Point(nodes[n]).buffer(.14,quad_segs=2) for n,tags in node_tags.items()
                                                if tags.get("barrier")=="bollard"])
                    setback_approaches=SetbackApproaches(sidewalk,pieces(lawn,"Polygon"),pieces(remaining,"Polygon"),
                        paths_observed,frontages.solids,ground,PLAY,
                        (already,hard_cover,bare_ground,reviewed_bed,woodland,shrubs,lots,matched_aprons,landmarks.mask))
                def occupied(pad):
                    return (step_blocked(pad) or pad.intersects(carved_roads) or pad.buffer(.22).intersects(surface_roads)
                            or len(driveways.query(pad,predicate="dwithin",distance=1.05))
                            or len(setback_obstacles.query(pad,predicate="intersects"))
                            or any(pad.intersects(old) for old in setback_reserved))
                return setback_approaches.fit(p,edge,axis,datum,top,occupied)
            house_assessment,house_fit=assess_frontage(frontage_index,key,t,use,plan.get("construction"),joinery_edges,
                known_entries=entrances,protected={*planned_rows,*observed_faces,*face_finishes},
                authored_entry=bool(public_main_entry or landmark or reference_models.get(key) or record.get("streetCarpentry")
                                    or record.get("coveredEntry") or local_porch or grade_portico),
                blank=any(t.get(k)=="no" for k in ("building:windows","windows")),
                ground=ground.height,datum=structure_ground,
                face_top=lambda e:house_roof.wall_height(*e) if house_roof else wall_top,
                supports=inferred_entry_approach,blocked=step_blocked,owner="house joinery",setback=fit_yard,
                reuse_setback=reuse_setback if not setback_exclusion else None)
            record.setdefault("frontageRecovery",[]).append(house_assessment)
        garage_id=house_front(joinery_edges,entrances,wall_top,floors,color,ground,group,reference_face,driveways,frontages.roads,lot_pavement,panel[0] if panel else None,house_roof,unsplit_faces,garage_entries,
                              entry_footprints=foundation_entry_footprints,home_plan=local_home,porch=local_porch,
                              wall_datum=structure_ground if custom else None,confirmed_doors=confirmed_doors,
                              step_blocked=step_blocked,absolute_face=absolute_face,residential_assets=housing_hardware,
                              portico=grade_portico,frontage_recovery=house_assessment,recovered_entry=house_fit)
        if house_fit and house_assessment["entry"]["status"]=="inferred":
            public_frontage_approaches.append(house_fit.approach)
            if house_fit.setback:
                yard=house_fit.setback
                yard.emit_paving(group,absolute_face)
                entry_walks=entry_walks.union(yard.approach)
                if yard.landing is not None:
                    cottage_decks.append((yard.landing,yard.sill,[]))
                setback_reserved.append(yard.approach)
        if housing_hardware and (housing_hardware["issued"] or housing_hardware["unresolved"]):
            record["residentialAssets"]={"parts":sorted(housing_hardware["issued"]),
                                         "unresolved":sorted(housing_hardware["unresolved"]),
                                         "source":"wall, opening and grade constrained regional fittings"}
        if garage_id is not None:record["inferredGarageAtDriveway"]=int(garage_id)
        if not reference_models.get(key):
            # Keep the completed row entry even when its original wall was split by roof fitting.
            row=record.get("streetCarpentry",{})
            row_wall=LineString(row["front"]) if "front" in row and "doorM" in row else None
            row_door=row_wall.interpolate(row["doorM"]) if row_wall is not None else None
            for edge,(front,party) in edges.items():
                if not front or party:continue
                doors=tuple(entrances.get(edge,()))
                line=LineString(edge)
                if row_door is not None and all(row_wall.distance(Point(pt))<.03 for pt in edge):
                    if line.distance(row_door)<.03:
                        doors=(*doors,line.project(row_door))
                foundation_fronts.append((key,edge,tuple(sorted(set(doors)))))
    elif utility_mason:
        solid("Buildings",p,.1,wall_top,color,67,roof_tone,roof_mode=finish,wall_layer="District finish brick")
    elif large_detail:
        solid("Buildings",p,.1,wall_top,color,64+surface_kind,roof_tone,roof_mode=finish,wall_layer=wall_layer)
    elif typology=="warehouse":
        solid("Buildings",p,.1,wall_top,color,64+(3 if surface=="brick" else 13),roof_tone,roof_mode=finish,wall_layer=wall_layer)
    elif key in arcade_plans:
        solid("Buildings",p,soffit,wall_top,color,24,roof_tone,roof_mode=finish)
        if key in row_evidence and not t.get("building:material") in ("glass","steel","timber","wood"):
            from row_fronts import build as build_conserved_front
            detail=build_conserved_front(p,row_evidence[key]["front"],soffit,wall_top,floors,t,group,reference_face,face_finishes.get(tuple(map(tuple,row_evidence[key]["front"])),{}))
            if detail:record["conservedElevation"]=detail
        flat("Arcade soffits",p,soffit,(158,149,133),0,True,down=True)
        ring=list(shop_outline.exterior.coords)
        edges={(a,b):frontages.frontage(a,b) for a,b in zip(ring,ring[1:])}
        for s in tenants[key]:edges[tuple(s["edge"])]=(True,False)
        solid("Arcade shops",shop_outline,.1,soffit,color,surface_kind,facade=(edges,retail,2,bay_width,landmark))
    else:
        solid("Buildings",p,.1,wall_top,color,0 if regional_field else surface_kind,roof_tone,
              facade=(edges,retail,floors,bay_width,landmark),roof_mode=finish,wall_layer=wall_layer if regional_field else None,
              recess_edges=cafe_fronts,shop_recesses=shop_grades,wall_remainders=authored_frontages)
    wing_records=[]
    for wing,wing_top,sloped in lidar_wings:
        # A wing whose returns slope is draped with them, as a whole surveyed roof is.
        wing_points=roof_samples.samples(wing,roof_datum,None,ortho=ground_photo) if sloped else None
        wing_roof=SurveyRoof(wing,wing_points,wing_top) if wing_points is not None else None
        pitched=bool(wing_roof and wing_roof.valid)
        solid("Buildings",wing,.1,wing_roof.eave if pitched else wing_top,color,0 if regional_field else surface_kind,
              roof_tone,roof_mode=finish,wall_layer=wall_layer if regional_field else None)
        if pitched:
            wing_roof.build(color,roof_tone,group,face,house_wall,finish,
                            wall_layer=wall_layer if continuous_brick else None,metric_wall=wall_field is not None)
        windows=0
        if PLAY.covers(wing.representative_point()):
            # A wing wall can still face a street along a side the footprint does not front; give it window bays.
            wing_ring=list(orient(wing,1).exterior.coords)
            for wa,wb in zip(wing_ring,wing_ring[1:]):
                if frontages.frontage(wa,wb,check_exposure=bool(custom))[0]:
                    wall_height=(wing_roof.frontage_height((wa,wb)) if pitched and wing_roof.fitted
                                 else wing_roof.eave if pitched else wing_top)-.3
                    windows+=upper_bays(wa,wb,.9,wall_height,max(1,round(wall_height/3.4)),bay_width,surface_kind,color,False,group,face,
                                        persistent_glass=bool(custom),wall_finish=wall_field) or 0
        wing_records.append(dict(areaM2=round(wing.area,1),heightMetres=round(wing_top,2),roof="survey mesh" if pitched else "flat",
                                 streetWindows=windows))
    if wing_records:
        record["lidarWings"]=wing_records
    if landmark=="delmonico":delmonico_porch(p,solid,group,face)
    if custom_house:
        # GSA records a rusticated base and three stories of engaged granite
        # columns. Follow the large exterior faces of the surveyed footprint.
        ring=list(orient(p,1).exterior.coords)
        for a,b in zip(ring,ring[1:]):
            span=math.dist(a,b)
            if span<12:continue
            dx,dz=(b[0]-a[0])/span,(b[1]-a[1])/span
            bays=max(2,round(span/4.8))
            for j in range(bays):
                along=(j+.5)*span/bays
                center=Point(a[0]+dx*along+dz*.15,a[1]+dz*along-dx*.15)
                for radius,bottom,top in ((.82,.19,.215),(.63,.215,.65),(.83,.65,.68)):
                    solid("Custom House colonnade",center.buffer(radius,quad_segs=4),wall_top*bottom,wall_top*top,rgb("c5bfb3"),0,collision=False)
    if sampled:
        sampled.build(color,roof_tone,group,face,house_wall,finish,
                      wall_layer=wall_layer if continuous_brick else None,metric_wall=wall_field is not None)
        if custom and samples is not None and not city_roof and not contained and (t.get("amenity") in ("courthouse","townhall","place_of_worship") or t.get("historic")):
            from roof_projections import projections
            for shaft,cap,lo,hi in projections(samples,sampled,p):
                midpoint=lo+(hi-lo)*.7
                solid("Surveyed roof projections",shaft,lo-.3,midpoint,color,0,roof_tone,False)
                solid("Surveyed roof projections",cap,midpoint,hi,roof_tone,0,roof_tone,False)
                record.setdefault("roofProjections",[]).append(dict(topM=round(hi,2),areaM2=round(shaft.area,1),source="LiDAR cluster; exterior finish inferred"))
    elif not house_roof and wall_top<base:
        donor_roof=None
        if (custom and typology=="shop" and not (landmark or contained or roof_context.get("roof:colour")
                or reference_models.get(key) or any(party for _,party in edges.values()))):
            donor_roof=detached_restaurant_hip(regional_catalog,p,roof_context,tenants[key],nodes,
                                              node_tags,wall_top,base,group,face)
        if donor_roof:
            record["restaurantRoofDonor"]=donor_roof
        else:
            build_roof(p,wall_top,base,roof_context,group,face,color,house_wall,
                       wall_layer=wall_layer if small_house or continuous_brick else None,metric_wall=wall_field is not None)
    reserved_fronts=set(planned_rows)|cafe_fronts
    display_fronts=set()
    frontage_heights={}
    storey_pitch=None
    documented_upper=set(planned_rows)
    if authored_frontages:
        documented_upper.update(authored_frontages)
    if key in captioned_fronts and plan and plan.get("primary") and not (landmark or reference_models.get(key) or contained or small_house or observed_faces):
        street_face=plan["primary"]
        if original_edges.get(street_face)==(True,False) and street_face not in documented_upper:
            nearby_streets=[(road_query[i][1].get("name",""),road_query[i][2]) for i in front_road_index.query(p,predicate="dwithin",distance=24)]
            eave=sampled.frontage_height(street_face) if isinstance(sampled,SurveyRoof) else wall_top
            survey_finish=apply_captioned_front(captioned_fronts[key],street_face,nearby_streets,survey.matched.get(key,{}),eave,group,reference_face)
            if survey_finish:
                record["captionedUpperWall"]=survey_finish
                photos.commons_references.setdefault("appliedWalls",[]).append(dict(
                    building=str(key),page=survey_finish["page"],windows=survey_finish["renderedWindows"]))
                documented_upper.add(street_face)
    fascia_openings=None
    entry_cutouts=None
    sourced_part_front=None
    if record.get("conservedElevation"):documented_upper.add(tuple(map(tuple,row_evidence[key]["front"])))
    if (frontage_index and plan.get("construction")=="unclassified" and use=="yes" and not floors and not typology
            and not (landmark or schedule or reference_models.get(key) or key in arcade_plans)
            and all(t.get(tag)!="no" for tag in ("building:windows","windows"))):
        match=frontage_index.documented_opening_face(key,t,edges,feature=identity)
        if match and "walkup" not in match[1]:
            edge,evidence=match
            if (edge not in reserved_fronts and edge not in documented_upper and edge not in observed_faces
                    and edge not in face_finishes and not entrances.get(edge)):
                eave=sampled.frontage_height(edge) if isinstance(sampled,SurveyRoof) else wall_top
                if contained:
                    eave=(grounded_part_eave(edge,eave,contained,part_heights)
                          if evidence.get("groundedPartWall") and not evidence.get("door") else None)
                finished=None
                if eave is not None:
                    finished=observed_street_openings(edge,eave,evidence,structure_ground,group,reference_face,
                                                     absolute_face,partial(addressed_entry_grade,surveyed_frontage=True),
                                                     t.get("entrance")!="no" and t.get("building:doors")!="no"
                                                     and t.get("doors")!="no")
                if finished:
                    upper_schedule=evidence.get("upperPartWindows")
                    if upper_schedule and contained:
                        owner=grounded_part(edge,contained,part_heights)
                        if owner:
                            part_tags,part,part_top=owner
                            part_eave=eaves(part_tags,part_top)
                            ring=list(orient(part,1).exterior.coords)
                            if (part_eave>=base+.1
                                    and all(head+.22<=part_eave for _,_,_,head,_ in upper_schedule)
                                    and any(same_wall(edge,other) for other in zip(ring,ring[1:]))):
                                upper=observed_street_openings(
                                    edge,part_eave,{**evidence,"windows":upper_schedule},
                                    structure_ground,group,reference_face,absolute_face,None,False)
                                if upper:
                                    finished["windows"].extend(upper["windows"])
                                    sourced_part_front=edge
                    record["documentedStreetOpenings"]=finished
                    documented_upper.add(edge)
                    raised=evidence.get("raisedEntry")
                    if (raised and not contained and not (retail or shop_grades or key in captioned_fronts)
                            and all(t.get(k)!="no" for k in ("entrance","doors","building:doors"))):
                        from raised_street_entry import build as raise_street_entry
                        if street_walk is None:
                            street_walk=pavement.union(surveys.paths.intersection(survey_surfaces))
                        entry=raise_street_entry(edge,eave,structure_ground,raised,ground.height,street_walk,
                                                 step_blocked,group,absolute_face,foundation_entry_footprints,nav_solids)
                        if entry:
                            finished["entrance"],cut,walkup_plaques[key]=entry
                            entry_cutouts={edge:cut}
                    if evidence.get("clearFascia") and finished["windows"]:
                        # Cut inside each existing 55 mm sash surround.
                        fascia_openings={edge:[(w["axisM"]-w["widthM"]*.5+.025,
                                                w["axisM"]+w["widthM"]*.5-.025,
                                                w["sillM"]+.025,w["headM"]-.025)
                                               for w in finished["windows"]]}
                if (eave is not None and evidence.get("stoopEntry")
                        and all(t.get(tag)!="no" for tag in ("entrance","doors","building:doors"))):
                    from documented_stoops import build as build_documented_stoop
                    if street_walk is None:
                        street_walk=pavement.union(surveys.paths.intersection(survey_surfaces))
                    entrance=build_documented_stoop(edge,eave,structure_ground,evidence,ground.height,street_walk,
                                                   step_blocked,group,absolute_face,foundation_entry_footprints,nav_solids)
                    if entrance:
                        record["documentedStreetEntrance"]=entrance
                        if entrance["plaque"]:
                            walkup_plaques[key]=entrance["plaque"]
    if building_photos and key in building_photos.by_owner:
        local_streets=[(road_query[i][1].get("name",""),road_query[i][2])
                       for i in front_road_index.query(p,predicate="dwithin",distance=24)]
        local_fronts=building_photos.frontages(key,original_edges,local_streets,frontages.solids,clearance.attached)
        if (plan and plan["construction"] in ("unclassified","shop house","shop") and not
                (landmark or reference_models.get(key) or contained or small_house or schedule or
                 record.get("conservedElevation") or key in arcade_plans or upper_reference_models or
                 retail_shell or large_detail or utility_mason or service_cafe or key in restaurant_evidence())
                and all(t.get(tag)!="no" for tag in ("building:windows","windows"))):
            local_walls={}
            for edge,candidates in local_fronts.items():
                if edge in documented_upper or edge in reserved_fronts or edge in observed_faces or edge in face_finishes:
                    continue
                eave=sampled.frontage_height(edge) if isinstance(sampled,SurveyRoof) else wall_top
                local_walls[edge]=(candidates,eave)
            for edge,local_finish in building_photos.apply(local_walls,survey.matched.get(key,{}),group,reference_face):
                record.setdefault("localPhotoWalls",[]).append(local_finish)
                documented_upper.add(edge)
    if cafe_roof:
        record["roofSource"]="Published historic inventory; split height inferred inside mapped envelope"
        record["roofReference"]=service_cafe["source"]
    if plan and not landmark and not reference_models.get(key) and not observed_faces and not contained and plan["primary"] and PLAY.covers(p.representative_point()):
        front=plan["primary"]; width=math.dist(*front); family=plan["construction"]
        if family=="banking hall" and 6<=width<=33 and 5.4<=wall_top<=19:
            for u in [max(.24,bay["left"]) for bay in wall_plans[front]["bays"]]+[width-.24]:
                clearance.reserve(front,"structural pier",u-.29,u+.29,.18,wall_top-.62)
            clearance.reserve(front,"cornice",0,width,wall_top-.62,wall_top)
        if family=="shop house" and 3.8<=width<17 and wall_top>=6:
            for u in (.16,width-.16):clearance.reserve(front,"shop jamb",u-.175,u+.175,.14,3.55)
    if not retail_shell and typology in ("shop","lobby","civic"):
        fronts=[edge for edge,(front,party) in edges.items() if front and not party and math.dist(*edge)>3]
        if typology=="shop" and isinstance(sampled,SurveyRoof) and fronts:
            frontage_heights={edge:sampled.frontage_height(edge) for edge in fronts}
            upper_height=max(frontage_heights.values())-3.68
            if upper_height>=2.1:
                rows=floors-1 if floors>=2 and 2.1<=upper_height/(floors-1)<=5.5 else max(1,round(upper_height/3.65))
                storey_pitch=upper_height/rows
                if floors>=2 and rows==floors-1:
                    # Retain recorded storeys on returns tall enough to carry
                    # them; single-storey wings still clip to the shared grid.
                    full_fronts=[h-3.68 for h in frontage_heights.values() if h-3.68>=rows*2.65]
                    if full_fronts:
                        storey_pitch=min(storey_pitch,(min(full_fronts)-.12)/(rows-.09))
                record["upperStoreys"]={"baseM":3.68,"pitchM":round(storey_pitch,3),
                    "shellEaveM":round(wall_top,3),"frontages":[{"edge":edge,"topM":round(h,3)} for edge,h in frontage_heights.items()],
                    "source":"inferred window rows fitted to street-facing LiDAR roof edges"}
        primary=max(fronts,key=lambda e:(bool(entrances.get(e)),math.dist(*e)),default=None)
        for edge in fronts:
            if edge in planned_rows or edge in cafe_fronts:continue
            if edge==primary or typology=="shop":
                doors=entrances.get(edge,[])
                edge_signs=[sign for sign in tenants[key] if tuple(map(tuple,sign["edge"]))==edge]
                awnings=[LineString(edge).project(Point(sign["x"],sign["z"])) for sign in edge_signs]
                portal=doors[0] if doors else awnings[0] if awnings else math.dist(*edge)*.5 if edge==primary else None
                if not doors:
                    portal=clearance.fit_entry(edge,portal,1.15)
                edge_top=frontage_heights.get(edge,wall_top)
                observation=observed_faces.get(edge)
                traits=observation["facts"] if observation else {}
                display=display_profile(traits,edge_signs,key,edge)
                shop_grade=shop_grades.get(edge)
                if shop_grade:
                    assembly(edge,shop_grade.height,typology,doors,color,
                             shop_grade.absolute_face(face,ground.height),group,awnings=awnings)
                    for sign in edge_signs:
                        sign["y"]+=shop_grade.datum-structure_ground
                    continue

                def fit_reviewed_trim(backing_depth, emitted_shop_door=None):
                    shop_house=(plan.get("construction")=="shop house" or
                                (regional_home or {}).get("family")=="brick corner shop-house")
                    regional_masonry_shop=(mid_atlantic and surface=="brick" and floors>=2 and wall_top>=5.8
                                           and shop_house and plan.get("primary")==edge)
                    observed=(observation or face_finishes.get(edge) or reference_models.get(key)
                              or contained or edge in documented_upper or schedule or key in arcade_plans
                              or any(mount_edge==edge for mount_edge,*_ in mapped_fabric))
                    return reviewed_frontage(regional_catalog,key,edge,p,doors,node_tags,nodes,ORIGIN,SCALE,
                                             surface_roads,observed,edge_top=edge_top,ground=structure_ground,
                                             signs=edge_signs,regional_masonry_shop=regional_masonry_shop,
                                             emitted_shop_door=emitted_shop_door,backing_depth=backing_depth)

                def record_reviewed_trim(detail,trim):
                    regional_catalog.include_object(trim[0])
                    detail["catalogGeometry"]={"id":trim[0],"shapeEvidence":"inferred","selection":trim[3]}

                if traits.get("design")=="byerly" and typology=="shop" and 8<=math.dist(*edge)<=14 and edge_top>=9:
                    record["observedUpperWindows"]=byerly_upper(edge,edge_top,group,reference_face)
                    documented_upper.add(edge)
                    record["upperFacadeSource"]={"building":"Byerly Building (1915)",
                        "references":["https://www.mountolivethistory.com/stories-in-stone-blog/daguerreian-days",
                        "https://cityoffrederickmd.gov/DocumentCenter/View/511/Reflections-of-the-Past-Historic-Signs-of-the-Frederick-Town-Historic-District?bidId="],
                        "basis":"photographic grouping and curved parapet; dimensions, obscured bays and finish inferred"}
                    record.pop("upperStoreys",None)
                if (custom and typology=="shop" and not (landmark or observation or reference_models.get(key)
                        or contained or edge in documented_upper or edge in face_finishes or key in arcade_plans
                        or any(mount_edge==edge for mount_edge,*_ in mapped_fabric))):
                    restaurant=match_restaurant(key,edge,p,node_tags,nodes,ORIGIN,SCALE,edge_signs,
                                                doors,surface_roads,edge_top,floors)
                    if restaurant:
                        detail=restaurant_front(group,reference_face,edge,edge_top,structure_ground,
                                                edge_signs[0],restaurant,catalog=regional_catalog)
                        reserved_fronts.add(edge)
                        if detail.get("upperGroups"):documented_upper.add(edge)
                        record.setdefault("restaurantFrontages",[]).append(detail)
                        continue
                if (fuel_profile and fuel_entry and edge==fuel_entry[0] and typology=="shop"
                        and len(doors)==1 and not (observation or edge in face_finishes
                        or reference_models.get(key) or contained or key in arcade_plans)):
                    from commercial_donors import part as donor_part, emit as emit_donor
                    donor=donor_part(regional_catalog,fuel_profile.display_asset)
                    fitted={}
                    def fit_fuel_display(kit,left,right,bottom,top,frame):
                        geometry=fuel_display(emit_donor,donor,kit,left,right,bottom,top,frame)
                        if geometry:
                            fitted.update(geometry)
                        return geometry
                    if shop_elevation(edge,edge_top,fuel_entry[1],group,face,
                                      roof_trim=edge not in documented_upper,
                                      display_insert=fit_fuel_display if donor else None,display=display):
                        display_fronts.add(edge)
                        for sign in edge_signs:
                            if sign.get("referencePalette"):
                                fuel_fascia_backing(Elevation(edge,group,face),sign,structure_ground)
                        detail=dict(edge=edge,displayDepthM=.72,entry=True,
                                    source="photograph-aligned fuel storefront and inferred joinery")
                        if fitted:
                            regional_catalog.include_object(donor[0])
                            detail["catalogGeometry"]=dict(id=donor[0],shapeEvidence="adapted source display assembly",
                                selection="one fitted bay beside the A-1 Choice entrance",**fitted)
                        record.setdefault("displayBays",[]).append(detail)
                        continue
                if typology=="shop" and frontage_index and frontage_index.local and math.dist(*edge)>=4.5 and edge_top>=3.75 and (observation or frontage_index.facing(edge)):
                    traits=dict(traits)
                    if "paint" not in traits:
                        related={r["facts"]["paint"] for r in observed_faces.values() if "paint" in r["facts"]}
                        traits["inferredPaint"]=next(iter(related)) if len(related)==1 else ("umber","original","iron","ivory")[zlib.crc32(key.encode())%4]
                    if observation and "material" not in traits and surface in ("stucco","plaster","stone","brick"):
                        traits["material"]={"stucco":"stucco","plaster":"stucco","stone":"stone","brick":"pressedbrick"}[surface]
                    field=(wall_field or (color,64+surface_kind)) if not observation else None
                    units=surveyed_shop(edge,traits,doors,awnings,group,reference_face,
                                        wall_finish=field,metric_wall=wall_field is not None,
                                        display=display)
                    if units:
                        dress_covers(edge,traits,units,group,reference_face)
                        reserved_fronts.add(edge)
                        face_signs=[sg for sg in tenants[key] if tuple(map(tuple,sg["edge"]))==edge]
                        for sg,pos in zip(face_signs,awnings):
                            unit=min((v for v in units if v["use"]=="shop"),key=lambda v:abs(v["doorM"]-pos))
                            l,r=unit["fromM"]+.14,unit["toM"]-.14
                            if traits.get("entryHead")=="round":
                                if unit["doorM"]-l>r-unit["doorM"]:r=unit["doorM"]-1.18
                                else:l=unit["doorM"]+1.18
                            if r-l>.45:
                                width=min(sg["w"],r-l)
                                u=max(l+width/2,min(r-width/2,pos))
                                sign_at=LineString(edge).interpolate(u)
                                sg.update(w=width,x=sign_at.x+sg["nx"]*.31,z=sign_at.y+sg["nz"]*.31,y=structure_ground+3.18)
                                sg["frontageDoorM"]=unit["doorM"]
                                sg["shopPaint"]=traits.get("paint",traits.get("inferredPaint"))
                                blade_faces.extend(mount_sign(sg,edge,unit,structure_ground,edge_top,group,reference_face))
                        if observation and observation["facts"] and edge not in documented_upper:
                            # Existing records cover this street specifically. Keep the
                            # common corner storey datum where the survey agrees on storeys.
                            pitch=storey_pitch if not traits.get("levels") or traits["levels"]==floors else None
                            panes=surveyed_upper(edge,edge_top,traits,group,reference_face,pitch,tall)
                            if panes or traits.get("coveredUpper") or any(zone.get("blank") for zone in traits.get("zones",())):
                                documented_upper.add(edge)
                        detail=dict(edge=edge,
                            street=observation["street"] if observation else frontage_index.facing(edge),
                            source=observation["source"] if observation else "regional shop kit",
                            date=observation.get("date","") if observation else "",
                            page=observation.get("page") if observation else None,
                            propertySurvey=observation.get("propertySurvey") if observation else None,
                            address=observation["numbers"] if observation else [],facts=traits,units=units,
                            basis="visual estimate" if traits.get("design") or traits.get("zones") or (observation or {}).get("feature") else "dated inventory" if observation else "regional inference",
                            boundaries="visually estimated outer piers" if traits.get("frontage") else "inferred from exposed wall and entrance intervals",
                            depth="visually estimated range; exact depth unmeasured" if "recess" in traits else "regional default")
                        trim=None
                        if len(units)==1 and units[0]["use"]=="shop" and not units[0].get("awning"):
                            trim=fit_reviewed_trim(SURVEYED_FASCIA_BACKING_DEPTH,units[0]["doorM"])
                        if trim:
                            emit_fascia(Elevation(edge,group,reference_face),trim[2],trim[1],SURVEYED_FASCIA_BACKING_DEPTH)
                            record_reviewed_trim(detail,trim)
                        record.setdefault("streetElevations",[]).append(detail)
                        continue
                if typology=="shop" and len(doors)<=1 and len(awnings)<=1 and not any(s.get("mark") for s in tenants[key]):
                    trim=fit_reviewed_trim(SHOP_FASCIA_BACKING_DEPTH)
                    donor=None
                    fitted_display={}
                    if (portal is not None and not (fuel_shop or observation or edge in face_finishes
                            or reference_models.get(key) or edge in documented_upper or len(tenants[key])!=1)):
                        donor=restaurant_display(regional_catalog,key,t,p,edge_signs,nodes,node_tags)
                    def fit_dining_display(kit,l,r,b,h,frame):
                        selected=insert_confirmed_display(kit,donor,l,r,b,h,frame)
                        if selected:
                            fitted_display.update(selected)
                        return selected is not None
                    if shop_elevation(edge,edge_top,portal,group,face,street_kit,
                                      roof_trim=edge not in documented_upper,joinery=face_finishes.get(edge,{}).get("joinery"),
                                      reviewed_trim=(trim[1],trim[2]) if trim else None,
                                      display_insert=fit_dining_display if donor else None,
                                      inferred_sign=edge_signs[0] if len(edge_signs)==1 and not (
                                          observation or edge in face_finishes or reference_models.get(key)
                                          or contained or landmark or edge in documented_upper or key in arcade_plans
                                          or any(mount_edge==edge for mount_edge,*_ in mapped_fabric)) else None,
                                      ground=structure_ground,display=display):
                        display_fronts.add(edge)
                        detail={"edge":edge,"displayDepthM":.72,"entry":portal is not None,"source":"street-facing shop and inferred joinery"}
                        detail["entryM"]=(min(math.dist(*edge)-1.15,max(1.15,portal)) if portal is not None else None)
                        detail["headerM"]=min(3.58,edge_top-.32)-.48
                        if trim:record_reviewed_trim(detail,trim)
                        if fitted_display:
                            regional_catalog.include_object(donor[0])
                            detail["catalogDisplay"]=fitted_display
                        record.setdefault("displayBays",[]).append(detail)
                        continue
                built=assembly(edge,wall_top,typology,doors,color,face,group,balconies=t.get("balcony")=="yes" or t.get("building:balconies")=="yes",wall_mode=64+kind if kind in (1,3,10,13) else 0,awnings=awnings)
                if built and typology in ("civic","lobby") and wall_top>=3.2:reserved_fronts.add(edge)
        if reserved_fronts:record["assembledEntranceWalls"]=len(reserved_fronts)
    for edge,u,node,hue in mapped_fabric:
        if wall_top<3.25:continue
        runs=record.get("streetElevations",[])+record.get("photoAwningRuns",[])
        if any(unit["awning"]["fromM"]-.15<=u<=unit["awning"]["toM"]+.15 for run in runs if run["edge"]==edge
               for unit in run["units"] if "awning" in unit):continue
        units=[dict(fromM=0,toM=math.dist(*edge),doorM=u,use="shop")]
        spec=dict(style="straight",scope="door",fabric={"red":"canvaswine","green":"canvasspruce"}.get(hue,"canvasflax"),
                  basis="mapped entrance awning material; dimensions inferred",mappedColour=hue)
        dress_covers(edge,{"cloth":[spec]},units,group,reference_face)
        if "awning" in units[0]:record.setdefault("mappedDoorAwnings",[]).append(dict(edge=edge,node=node,awning=units[0]["awning"]))
    if not large_detail and not retail_shell and not utility_mason and typology!="warehouse" and not small_house and PLAY.buffer(15).intersects(p) and wall_top>=3.2 and use not in ("shed","garage","garages","service"):
        inferred_front=None
        if (frontage_index and plan.get("construction")=="unclassified" and use=="yes" and not floors
                and PLAY.covers(p.representative_point()) and not (landmark or profile or contained
                    or reference_models.get(key) or observed_faces or face_finishes or schedule
                    or key in arcade_plans or single_storey or any(t.get(k)=="no" for k in
                        ("building:windows","windows")))):
            inferred_front=frontage_index.addressed_row_front(key,t,p,edges)
            if inferred_front in reserved_fronts or inferred_front in display_fronts:
                inferred_front=None
        frontage_recovery=recovered_entry=recovered_window_edge=None
        if custom and PLAY.covers(p.representative_point()):
            documented=record.get("documentedStreetOpenings",{})
            protected={*reserved_fronts,*display_fronts,*observed_faces,*face_finishes,*shop_grades}
            protected.update(tuple(map(tuple,sign["edge"])) for sign in tenants[key])
            window_face=tuple(map(tuple,documented["edge"])) if documented.get("edge") and documented.get("windows") else None
            sourced=frontage_index.opening_surveys.get(identity,frontage_index.opening_surveys.get(key,{})) if frontage_index else {}
            explicit_owner=bool(landmark or public_main_entry or reference_models.get(key) or authored_frontages
                or key in arcade_plans or key in captioned_fronts or schedule or record.get("documentedStreetEntrance")
                or documented.get("entrance") or any(name in sourced for name in ("door","raisedEntry","walkup","stoopEntry")))
            def recovery_top(e):
                top=sampled.frontage_height(e) if isinstance(sampled,SurveyRoof) else wall_top
                return grounded_part_eave(e,top,contained,part_heights) if contained else top
            shell_ring=list(orient(shop_outline,1).exterior.coords)
            shell_edges={(a,b):edges[(a,b)] for a,b in zip(shell_ring,shell_ring[1:]) if (a,b) in edges}
            surveyed_use=surveyed_frontage_use(facade_record)
            place_owner=identity if occupied_public_place(t) else occupied_places.get(key)
            occupancy_evidence=("mapped occupied place "+place_owner if place_owner else
                                "surveyed building use "+facade_record["style"] if surveyed_use=="occupied" else None)
            frontage_recovery,recovered_entry=assess_frontage(frontage_index,key,t,use,plan.get("construction"),shell_edges,
                known_entries=entrances,protected=protected,authored_entry=explicit_owner,
                blank=any(t.get(k)=="no" for k in ("building:windows","windows")),
                ground=ground.height,datum=structure_ground,face_top=recovery_top,
                supports=partial(inferred_entry_approach,surveyed_frontage=True),blocked=step_blocked,
                owner="ordinary ground frontage",preferred=window_face or inferred_front,stock_height=wall_top,
                ordinary_infill=not (contained or inferred_front or documented or floors or tenants[key]
                                     or any(entrances.values()) or observed_faces or face_finishes or profile
                                     or t.get("man_made") or t.get("window")=="no" or t.get("building:part")
                                     or surveyed_use=="service")
                                and plan.get("construction")=="unclassified",
                occupancy_evidence=occupancy_evidence)
            assessed_edge=frontage_recovery["edge"]
            if assessed_edge==window_face and window_face:
                frontage_recovery["windows"]={"status":"documented","count":len(documented["windows"]),
                                                "source":documented["source"]}
            elif (assessed_edge and assessed_edge not in documented_upper
                    and (not inferred_front or inferred_front==assessed_edge)
                    and (frontage_recovery.get("supportedPublicWalk") or frontage_recovery.get("exposedWindowFront"))
                    and not any(kind=="window" for *_,kind in clearance.features(assessed_edge))):
                recovered_window_edge=assessed_edge
            record.setdefault("frontageRecovery",[]).append(frontage_recovery)
        if inferred_front:
            record["inferredAddressedFrontage"]={"edge":inferred_front,
                "basis":"matched street address on an exposed attached building"}
        frontage_windows=inferred_front or (recovered_window_edge if frontage_recovery and frontage_recovery.get("supportedPublicWalk") else None)
        allow_entry_fallback=not reference_models.get(key) and (not custom or
            public_entry_access(t) and all(t.get(k)!="no" for k in ("door","doors","building:doors","entrance")))
        stock_portal={}
        frontages.build(shop_outline,soffit if key in arcade_plans else wall_top,kind,color,retail,landmark,edges,bay_width,face,group,tenants[key],entrances,allow_entry_fallback,reserved_fronts,display_fronts,
                         infer_ground_windows=not custom or bool(landmark or floors or confirmed_doors or
                             plan.get('construction') not in (None,'unclassified')),
                         wall_finish=wall_field,shop_grades=shop_grades,ground=ground.height,
                         inferred_front=inferred_front,inferred_entry=addressed_entry_grade,absolute_face=absolute_face,
                         edge_face=authored_stock_face,wall_datum=structure_ground,fascia_openings=fascia_openings,
                         entry_cutouts=entry_cutouts,recovered_entry=recovered_entry,recovery=frontage_recovery,
                         recovered_window_edge=recovered_window_edge,stock_portal=stock_portal)
        if stock_portal:
            if "backing" in stock_portal:
                stock_portals[key]=stock_portal
            if "legacyEntry" in stock_portal:
                record["inferredAddressedFrontage"]["entry"]=stock_portal["legacyEntry"]
        if recovered_entry:
            if frontage_recovery["entry"]["status"]=="inferred":
                foundation_entry_footprints.append(recovered_entry.approach)
                public_frontage_approaches.append(recovered_entry.approach)
            else:
                frontage_recovery["entry"]["reason"]="selected face or opening did not reach the ordinary renderer"
        # Full-height architectural elevations already drawn for these landmarks.
        if landmark not in ("pavilion","criterion","citizens","square","statehouse","hanover") and not custom_house:
            start=min(wall_top,7.6,wall_top*.34) if landmark in ("delmonico","tower","exchange") else 6.2 if landmark=="indigo" else 4.3 if landmark=="express" else 3.68
            period=bool(profile or landmark or t.get("historic") or t.get("heritage") or
                        re.search("Victorian|Georgian|Baroque|Classical|Renaissance|Beaux|Revival",style+" "+facts.get("style",""),re.I))
            for (a,b),(front,party) in edges.items():
                if not front or party or (a,b) in documented_upper or len(display_footprints.query(LineString([a,b]),predicate="dwithin",distance=.75)):continue
                edge_top=frontage_heights.get((a,b),wall_top)
                if plan.get("construction") in ("factory","powerhouse") and (a,b)==plan["primary"] and not landmark and not reference_models.get(key) and not observed_faces and not contained and PLAY.covers(p.representative_point()) and wall_top>=6:continue
                edge=(a,b)
                if custom and not (landmark or profile):
                    if single_storey or not floors and plan.get("construction")=="unclassified" and edge!=frontage_windows:
                        continue
                # Coarse parcel agreement and tenant records inform sash proportions only.
                tenant_wall=facade_record.get("tenantWall","")
                masonry_agreement=facade_record.get("masonryOpeningAgreement")
                evidence=facade_record.get("wall") or t.get("building:material","") or tenant_wall
                sash_material=surface or survey_surface(tenant_wall)
                punched=(custom and not (landmark or profile or schedule or reference_models.get(key)
                                         or edge in observed_faces or edge in face_finishes)
                         and punched_masonry_sash(sash_material,plan.get("construction"),floors,math.dist(a,b),
                                                 any(party for _,party in original_edges.values()),evidence,
                                                 bool(historic.get("build_type")),masonry_agreement=bool(masonry_agreement)))
                edge_floors,edge_pitch=floors,storey_pitch
                inferred_upper=(edge==inferred_front or (edge==recovered_window_edge and not floors and not storey_pitch
                    and plan.get("construction")=="unclassified"))
                if inferred_upper:
                    if edge_top-start<1.60:continue
                    edge_floors=max(2,min(4,round(edge_top/3.15)))
                    edge_pitch=(edge_top-start)/(edge_floors-1)
                count=upper_bays(a,b,start,edge_top,edge_floors,bay_width,surface_kind,color,period,group,face,profile,base-wall_top,edge_pitch,wall_plans.get(edge) if not landmark else None,
                                 punched=punched or inferred_upper,persistent_glass=bool(custom and not landmark),wall_finish=wall_field,
                                 upper_clearance=(structure_ground,raised_link_opening_bound)
                                 if custom and not (landmark or profile or schedule or reference_models.get(key)
                                                    or upper_reference_models or edge in observed_faces or edge in face_finishes)
                                 else None)
                if count and edge==inferred_front:
                    record["inferredAddressedFrontage"]["upperWindows"]=count
                if count:
                    if punched:
                        record.setdefault("inferredUpperSash",[]).append(dict(edge=edge,count=count,
                            source=historic.get("source") or (facade_record.get("source")
                                if facade_record.get("wall") or tenant_wall or masonry_agreement else "mapped building material"),
                            basis="compact recessed sash proportions inferred for ordinary masonry"))
                    tile=(math.floor((a[0]+b[0])/192),math.floor((a[1]+b[1])/192))
                    window_tiles[tile][key]+=count
                    if frontage_recovery and edge==recovered_window_edge:
                        recovered_window_tiles[tile].append((frontage_recovery["windows"],count))
    if (large_use and not retail_shell and not large_detail and not (
            landmark or t.get("brand") or t.get("brand:wikidata") or fuel_shop or contained or schedule
            or large_use.family=="big-box retail" and (t.get("name") or t.get("operator"))
            or reference_models.get(key) or upper_reference_models or key in arcade_plans)):
        front=plan.get("primary")
        if (front and front not in documented_upper and front not in observed_faces and front not in face_finishes
                and not any(tuple(map(tuple,sign["edge"]))==front for sign in tenants[key])):
            trim=large_site_trim(large_use,front,frontage_heights.get(front,wall_top),group,reference_face)
            if trim:
                record["largeSiteBuilding"]["upperTrim"]={"edge":front,"type":trim,"source":"inferred above the existing frontage"}
    if (plan and not large_detail and not retail_shell and not landmark and not small_house and not reference_models.get(key) and not contained
            and PLAY.covers(p.representative_point()) and (wall_top>=5 or isinstance(sampled,SurveyRoof) and sampled.fitted)
            and not single_storey and plan["construction"]!="unclassified"):
        side_faces=[]
        for edge,spec in wall_plans.items():
            if edge in documented_upper or spec["role"] not in ("side","rear") or not 3.8<=math.dist(*edge)<=38:continue
            if record.get("serviceFrontage")==edge:continue
            if not any(r-l>=1.2 for l,r in clearance.exposed_spans(edge)):continue
            top=sampled.frontage_height(edge) if isinstance(sampled,SurveyRoof) and sampled.fitted else wall_top
            if top>=5:side_faces.append((edge,spec,top))
        for edge,spec,top in sorted(side_faces,key=lambda row:-math.dist(*row[0]))[:2]:
            upper_bays(*edge,3.68,top,floors,bay_width,surface_kind,color,False,group,face,layout=spec,persistent_glass=True,wall_finish=wall_field)
    if plan and not retail_shell and not landmark and not reference_models.get(key) and not observed_faces and plan["primary"] and not contained:
        edge=plan["primary"]
        if edge not in (authored_frontages or ()) and edge in wall_plans and PLAY.covers(p.representative_point()):
            dressed_front(edge,wall_top,plan["construction"],wall_plans[edge],group,reference_face)
            if plan["construction"] in ("factory","powerhouse") and wall_top>=6 and edge!=record.get("serviceFrontage"):
                upper_bays(*edge,3.68,wall_top,floors,4.5,surface_kind,color,True,group,face,layout=wall_plans[edge],persistent_glass=bool(custom),wall_finish=wall_field)
    for finish_edge,observation in face_finishes.items():
        top=frontage_heights.get(finish_edge,wall_top)
        observed_doors=entrances.get(finish_edge) or ([wall_plans[finish_edge]["door"]] if finish_edge in wall_plans and wall_plans[finish_edge].get("door") is not None else [])
        observed_parts(finish_edge,top,observation,observed_doors,group,reference_face)
        finish_count=dress_finish(finish_edge,top,observation,face_finishes,group,reference_face,field_in_wall=finish_edge in masonry_fields)
        if finish_edge in masonry_fields or finish_count or observation.get("oriel") or observation.get("joinery") and finish_edge in display_fronts or observation.get("rowPaint") and record.get("conservedElevation"):
            record.setdefault("faceFinishes",[]).append(dict(edge=finish_edge,regions=finish_count,wallMeshMaterial=masonry_fields.get(finish_edge),**observation))
    inherited_finish={k:roof_context[k] for k in ("building","building:material","roof:material","roof:colour") if k in roof_context}
    if civic_roof and PLAY.covers(p.representative_point()):
        civic_roof_record=dict(kind=civic_roof,source=civic_roof_reference(identity),datumY=round(structure_ground,3),
                      mainRoof=dict(shape=record["roof"] or "flat",source=record["roofSource"],
                                    eaveM=round(wall_top,3),topM=round(base,3)),parts=[])
        if civic_roof=="clock tower":civic_roof_record["clockFaces"]={"status":"unresolved","reason":"no oriented face evidence for this owner"}
        record["civicRoofAssembly"]=civic_roof_record
        part_bases={id(outline):basis for (_,outline),(_,_,basis) in zip(contained,part_heights)}
    else:
        civic_roof_record=None
    def save_civic_roof_part(q,source_polygon,part,lo,eave,top,modeled):
        if civic_roof_record is not None:
            ref=civic_part_sources[id(q)]
            civic_roof_record["parts"].append(roof_component(ref,q,part,lo,eave,top,part_bases[id(source_polygon)],modeled))
    for q,part,lo,top in stack:
        lo=max(base,lo)
        if top<=lo+.08:continue
        part_tags={**inherited_finish,**q}
        mode={"glass":2,"brick":3,"concrete":13,"stone":1}.get(q.get("building:material"),kind)
        roof_only=q.get("building:part")=="roof"
        # Mapped raised worship parts can have both a wall band and a pitched cap.
        # Use the same tagged eaves as grounded parts, inside this part's own envelope.
        shaped_part=(civic_roof_record is not None and not (landmark or reference_models.get(key)))
        eave=lo if roof_only else max(lo,eaves(q,top)) if shaped_part else top
        roof_group=group if roof_only else lambda layer,center,_collision: group(layer,center,False)
        if (roof_only or eave<top-.10) and build_roof(part,eave,top,part_tags,roof_group,face,color,house_wall):
            if eave>lo+.02:
                sides("Raised building parts",part,lo,eave,color,mode,False)
            save_civic_roof_part(q,part,part,lo,eave,top,"shaped raised cap")
            continue
        solid("Raised building parts",part,lo,top,rgb("d5cdc2") if civic_stack else color,0 if civic_stack else mode,roof_color(part_tags,roof_tone),False,roof_mode=roof_finish(part_tags))
        save_civic_roof_part(q,part,part,lo,top,top,"flat raised cap")
    if not civic_stack:
        for part_index,(q,pp,h) in enumerate(structural):
            if h<base+.1:continue
            for pp2 in pieces(pp.intersection(p),"Polygon"):
                eave=max(base,eaves(q,h))
                mode={"glass":2,"brick":3,"concrete":13,"stone":1}.get(q.get("building:material"),kind)
                if eave>base+.02:
                    part_tags={**inherited_finish,**q}
                    carried={fit.upper_edge:fit for fit in shop_grades.values() if fit.upper_part==part_index}
                    solid("Tower setbacks",pp2,base,eave,color,mode,roof_color(part_tags,roof_tone),
                          roof_mode=roof_finish(part_tags),shop_recesses=carried,upper_shop_wall=True)
                    if PLAY.intersects(pp2) and not civic_stack:
                        ring=list(orient(pp2,1).exterior.coords)
                        for a,b in zip(ring,ring[1:]):
                            if (a,b) in carried or (sourced_part_front and same_wall(sourced_part_front,(a,b))):
                                continue
                            if any(LineString(edge).distance(LineString([a,b]).interpolate(.5,normalized=True))<1.2 for edge in visible):
                                if custom:
                                    stories=number(q.get("building:levels"),0)-number(q.get("building:min_level"),0)
                                    pitch=(eave-base)/stories if stories>=1 else 0
                                    if 2.1<=pitch<=5.5:
                                        upper_bays(a,b,base,eave,0,bay_width,mode,color,False,group,face,
                                                   storey_pitch=pitch,persistent_glass=True)
                                else:upper_bays(a,b,base,eave,0,bay_width,mode,color,False,group,face)
                shaped=h>eave and build_roof(pp2,eave,h,{**inherited_finish,**q},group,face,color,64+mode)
                if eave>base+.02 or shaped:
                    save_civic_roof_part(q,pp,pp2,base,eave,h if shaped else eave,
                                         "shaped grounded cap" if shaped else "flat grounded cap")
    if civic_roof_record is not None:
        represented={part["feature"] for part in civic_roof_record["parts"]}
        civic_roof_record["unresolvedParts"]=sorted(set(civic_part_sources.values())-represented)
    if not retail_shell and not house_roof and p.area>55 and base>4 and wall_top==base:
        cap=p.boundary.buffer(.13,join_style=2)
        for pp in pieces(cap,"Polygon"):
            solid("Roof parapets",pp,base-.12,base+.28,tuple(round(c*.83) for c in color),house_wall,collision=False,roof_mode=CONCRETE)
        for pp in pieces(p.boundary.buffer(.18,join_style=2),"Polygon"):
            solid("Roof copings",pp,base+.28,base+.36,tuple(round(c*.91) for c in color),64+13,collision=False,roof_mode=CONCRETE)
    if not house_roof and not contained and (sampled or wall_top==base):
        fixture_height=sampled.height_at if sampled else retail_roof_height or (lambda xy:base)
        record["mappedRoofFixtures"]=roof_fixtures.build(p,fixture_height,solid,face,group)
        if retail_shell and key in SITES:
            record["retailBuilding"]["orthoRoofFixtures"]=roof_fixtures.build_retail(key,p,ORIGIN,SCALE,
                fixture_height,solid)
        if (in_london and not sampled and not listing and not landmark and not record["mappedRoofFixtures"]
                and not t.get("historic") and not original_roof and wall_top==base and base>=8 and p.area>=90
                and len(london_roofs)<120 and int(key)%4==0):
            center=p.representative_point()
            if p.covers(center.buffer(2.5)) and PLAY.covers(center):
                london_roofs.append(dict(model="RoofProp2" if int(key)%8 else "RoofProp3",x=center.x,
                    y=structure_ground+base+.025,z=center.y,yaw=(int(key)//4)%4*90 if int(key)%3 else 90))
    if (retail_shell and key in SITES and not (landmark or contained or observed_faces
            or reference_models.get(key)) and any(s.get("retailBrand") for s in tenants.get(key,()))):
        from retail_exteriors import build as build_retail_exteriors
        retail_eaves={tuple(map(tuple,s["edge"])):wall_top for s in tenants[key]}
        retail_eaves.update(frontage_heights)
        build_retail_exteriors([(key,t,p)],architecture,tenants[key],ways,node_tags,nodes,ground,
                               group,absolute_face,awning_space.covers,surface_roads,wall_index=frontages.solids,
                               wall_datum=structure_ground,eaves=retail_eaves,aperture_head=clearance.aperture_head)
    if (large_use and not retail_shell and large_use.family in ("mall","big-box retail","retail strip")
            and nearby_doors.size and PLAY.intersects(p) and public_entry_access(t)
            and not (landmark or fuel_shop or contained or observed_faces or face_finishes or reference_models.get(key)
                     or authored_frontages or upper_reference_models or schedule
                     or key in arcade_plans or key in captioned_fronts)):
        claimed={tuple(map(tuple,s["edge"])) for s in tenants[key] if s.get("edge")}
        public_portal_axes={}
        for i in nearby_doors:
            node=entrance_ids[i]
            if not public_entry_access(node_tags[node]) or not visible:
                continue
            pt=entrance_points.geometries[i]
            edge=min(visible,key=lambda e:LineString(e).distance(pt))
            line=LineString(edge)
            if edge not in claimed and line.distance(pt)<=.24:
                public_portal_axes.setdefault(edge,[]).append(line.project(pt))
        if public_portal_axes:
            def portal_blocked(pad,bottom,top):
                return step_blocked(pad) or any(lo<top+.08 and hi>bottom-.08 and pad.intersects(shape)
                                                for shape,lo,hi in awning_space.covers)
            def portal_face(g,xyz,*args):
                absolute_face(g,[(x,y+structure_ground,z) for x,y,z in xyz],*args)
            portals=large_site_portals(large_use,t,edges,public_portal_axes,
                {e:frontage_heights.get(e,wall_top) for e in public_portal_axes},structure_ground,
                partial(addressed_entry_grade,continuous=True,surveyed_frontage=True),
                ground.height,portal_blocked,group,portal_face)
            if portals:
                record["largeSiteBuilding"]["publicEntrancePortals"]=portals

    structure_ground=None

if overlay is not None:
    n=sum(map(len,reference_models.values()))
    photos.save(RES,n)
    (RES/"profiles.json").write_text(json.dumps(reference_models),encoding="utf8")
    print(city,n,"reference-modeled elevations",flush=True)
    sys.exit(0)

for p,t,feature,_ in open_accessories:
    structure_ground=ground.height(p.centroid.x,p.centroid.y)
    accessory_canopy(p,t,feature,solid,number)
    if feature != "carport":
        foundation_entry_footprints.append(p)
for p,t in garage_parts:
    structure_ground=ground.height(p.centroid.x,p.centroid.y)
    height=max(2,number(t.get("height"),2.8))
    solid("Mapped garage wings",p,.10,height,rgb("a59c8b"),0,rgb("697579"))
    vehicles.draw(p,height,group,face,number,garage=True)
structure_ground=None
build_piers(arcade_piers,solid)
print("Street-facing architectural edges:",frontages.edges,"municipal roof matches:",heights.matches)
junctions=[Point(nodes[n]) for n,ns in road_nodes.items() if len(ns)>1 and VIEW.covers(Point(nodes[n]))]
junction_cut=unary_union([q.buffer(8.8,quad_segs=4) for q in junctions])
ramp_marking_cuts=ramp_edge_openings(road_query,ways,nodes) if us_markings else {}
if custom:stage(73,"Setting up streets and destinations")
data={"roads":[],"signs":[],"lamps":[],"ramps":[],"halfX":HX,"halfZ":HZ}
if custom and road_profiles:
    data["roadGradeCrossings"]=grade_crossings
    if custom.get("wholeTown"):
        data["coreRoadGrades"]={key:profile.packed() for key,profile in road_profiles.items()}
if london_roofs:data["londonRoofs"]=london_roofs
if lot_pavement.counts:data["countyPavement"]=lot_pavement.counts
from mapped_displays import bake as bake_displays
data["displays"]=bake_displays(all_polys,PLAY,ROOT,group,ground,number)
data["ground"]=ground.export()
if custom:
    control=ground.check_control(source/"ground-control.npz",ORIGIN,SCALE,PLAY)
    if control:
        data["elevationCheck"]=control
        activity(f"Terrain checked against {control['points']} ground returns · median absolute difference {control['medianAbsoluteErrorMetres']:.2f} m")
if custom:
    styles=list(architecture.values())
    known=[style["material"] for style in styles if style.get("material")]
    heights=sorted(style["heightMetres"] for style in styles if style.get("heightMetres",0)>0)
    data["streetscape"]=dict(waterFraction=round(water.intersection(PLAY).area/PLAY.area,5),
        brickFraction=round(sum("brick" in material.lower() for material in known)/max(1,len(known)),4),
        typicalHeight=round(heights[len(heights)//2],2) if heights else 0)
data["drivingSide"]="left" if left_hand else "right"
fuel_obstacles=[]
traffic_arrivals=[]
parking_aisle_surfaces={}
from traffic_routes import MAX_TRAFFIC_ROUTES,bake as bake_traffic,controls_for,mapped_route_places,open_motorways,distributed_circuits
controls=controls_for(road_query,ways,nodes,node_tags,traffic_area.buffer(-4),roads,building_union,left_hand,us_markings=us_markings)
from route_rules import Restrictions
# Test the complete lane line against the playable surface, including curved
# links whose endpoints might be inside a concave outline on either side.
traffic_roads=roads if traffic_area is PLAY else roads.intersection(traffic_area.buffer(-5))
restrictions=Restrictions(xml)
circuits=bake_traffic(road_query,ways,nodes,traffic_area.buffer(-7),traffic_roads,controls,left_hand,restrictions,road_profiles,ground,
                     place_nodes=mapped_route_places(places,nodes,node_tags) if custom else None)
def route_height(way,x,z):
    return (road_profiles[way].height if way in road_profiles else ground.height)(x,z)
if custom and not custom.get("wholeTown"):
    circuits.extend(open_motorways(road_query,ways,nodes,traffic_area,roads,route_height,left_hand,restrictions,controls=controls))
    if max(HX,HZ)>=800:
        circuits.extend(distributed_circuits(road_query,ways,nodes,traffic_area,roads,controls,route_height,
                        left_hand,restrictions,budget=190-len(circuits)))
if custom:
    from parking_sites import build as build_parking
    arrival_roads=surface_roads.difference(unary_union([water,building_union,surveys.hard,mapped_walks]))
    parking_walks=mapped_walks.union(transit_cut.buffer(.5))
    if setback_reserved:parking_walks=parking_walks.union(union_all(setback_reserved))
    parking=build_parking(all_polys,ways,nodes,node_tags,road_query,traffic_area,parking_walks,water,buildings,ORIGIN,SCALE,ground,ground_photo,fuel_sites,left_hand,flat,group,face,parking_evidence,fuel_doors,barrier_rows=mapped_barriers,station_stores=station_stores,catalog=regional_catalog,
                          existing_forecourt_paving=(already,pavement,surface_roads),mapped_forecourts=mapped_forecourts,
                          ownership=canopy_ownership,nav=fuel_obstacles,grass=parking_grass,traffic_arrivals=traffic_arrivals,
                          traffic_arrival_pavement=arrival_roads,commercial_country=custom.get("countryCode"),
                          aisle_surfaces=parking_aisle_surfaces,visible_reference=maryland_aerial,
                          road_profiles=road_profiles,curb_junctions=junction_cut,driving_routes=circuits,
                          road_surfaces={road.key:road for road in road_grade_inputs},
                          curb_exclusions=survey_surfaces,mapped_road_pavement=carriageways.mapped,
                          reserve_ambient_lanes=bool(custom.get("wholeTown")),us_markings=us_markings)
    nav_solids.extend(fuel_obstacles)
    data["parkingLayout"]=json.dumps(parking,separators=(",",":"))
    print("Parking sites:",len(parking["lots"]),"parked vehicles:",len(parking["cars"]),"fuel sites:",len(parking["stations"]),flush=True)

if custom and traffic_arrivals:
    from traffic_trips import bake_trips,trip_barriers
    trip_relation_tags={rel.get("id"):tags(rel) for rel in xml.findall("relation")}
    trips=bake_trips(road_query,ways,nodes,traffic_area.buffer(-7),traffic_roads,controls,places,
                     traffic_arrivals,parking["cars"],Restrictions(xml,conservative=True),left_hand,limit=MAX_TRAFFIC_ROUTES-len(circuits),
                     node_tags=node_tags,arrival_roads=arrival_roads,height_at=route_height,
                     relation_tags=trip_relation_tags,walking=mapped_walks.union(entry_walks),
                     buildings=building_union,hazards=water,barriers=trip_barriers(mapped_barriers,nodes,node_tags))
    circuits.extend(trips)
    print("Civilian destination trips:",len(trips),flush=True)
traffic_data={"controls":controls,"routes":circuits}
if us_markings:
    dimensions={key:(width,lanes) for key,_,_,width,lanes in road_query}
    from us_crosswalks import mapped_crossings
    crossing_sites=list(mapped_crossings(road_grade_inputs if custom else stock_crossing_roads,ways,nodes,node_tags))
    if custom:
        # Crossings the map leaves unclear are read from 3-inch aerial photos when AI is on.
        import aerial_crossings
        readings,data["aerialCrossings"]=aerial_crossings.read(crossing_sites,ORIGIN,SCALE,activity)
        if readings:
            node_tags=aerial_crossings.apply(node_tags,readings)
            crossing_sites=list(mapped_crossings(road_grade_inputs,ways,nodes,node_tags))
            crossing_report=data["aerialCrossings"]
            activity(f"Aerial crosswalks: {crossing_report['sure']} of {crossing_report['asked']} unclear crossings read from 3-inch imagery")
    turn_arrows=mapped_turn_arrows(ways,nodes,dimensions,left_hand,crossing_sites)
    for road in road_grade_inputs if custom else stock_crossing_roads:
        if road.key not in turn_arrows:
            continue
        for arrow in pieces(turn_arrows[road.key],"Polygon"):
            if not road.footprint.covers(arrow) or arrow.intersects(junction_cut):
                continue
            flat_road_marking(road.key,arrow,rgb("e6e1d3"))
spawn_goal=Point(0,0) if custom else Point(((-74.00955-ORIGIN[0])*SCALE[0],(40.70376-ORIGIN[1])*SCALE[1]))
spawn_options=[]
for key,t,ls,width,lanes in road_query:
    name=road_label(t)
    data["roads"].append({"osmWay":key,"name":name,"widthMetres":round(width,2),"widthSource":carriageways.widths[key],"kerbSamples":carriageways.samples[key],"points":[{"x":round(x,2),"y":round(z,2)} for x,z in ls.coords]})
    # The game treats a road without this field as two-way, as older saved areas are.
    direction=travel_direction(t)
    if direction:data["roads"][-1]["oneway"]=direction
    if key in decks:data["roads"][-1]["verticalProfile"]=dict(kind=decks[key].kind,source="Terrain at portals or abutments; clearance estimated at mapped crossings",stations=sorted(decks[key].anchors.items()))
    if key in state_name_matches:data["roads"][-1]["stateStreetName"]=state_name_matches[key]
    data["roads"][-1]["nameSource"]="MassGIS" if key in supplemented_names else "OpenStreetMap" if any(t.get(k) for k in ("name","official_name","ref")) else "Road classification"
    if frederick and name=="North Market Street" and ls.distance(Point(0,0))<.5 and ls.length>14:
        # Both vehicles start just north of OSM node 103019857. East/right lane.
        corner=ls.project(Point(0,0))
        sign=1 if corner<ls.length/2 else -1
        a=ls.interpolate(corner+sign*13); b=ls.interpolate(corner+sign*13+1)
        dx,dz=b.x-a.x,b.y-a.y; mag=math.hypot(dx,dz);dx,dz=dx/mag,dz/mag
        if t.get("oneway")=="-1":dx,dz=-dx,-dz
        spawn_options.append((0,[a.x+dz*1.8,a.y-dx*1.8,math.degrees(math.atan2(dx,dz))]))
    if (custom or manhattan and name=="Water Street") and ls.length>22:
        d=max(6,min(ls.length-6,ls.project(spawn_goal)))
        a=ls.interpolate(d); b=ls.interpolate(d+1)
        dx,dz=b.x-a.x,b.y-a.y; mag=math.hypot(dx,dz)
        if mag>.1 and (not custom or PLAY.buffer(-12).covers(a) and t.get("access") not in ("private","no") and t.get("highway")!="service"):
            dx,dz=dx/mag,dz/mag
            if (manhattan and dz<0) or custom and t.get("oneway")=="-1": dx,dz=-dx,-dz
            spawn_options.append((a.distance(spawn_goal),[a.x+dz*1.85,a.y-dx*1.85,math.degrees(math.atan2(dx,dz))]))
    # A way that leaves and re-enters VIEW still owns a single continuous stripe.
    paint_axis=paint_axes.pop(key,None) if us_markings else ls
    if paint_axis is None:
        continue
    paint_surface=surface_roads
    paint_cut=junction_cut
    if us_markings and key in decks:
        paint_surface=decks[key].footprint
        paint_cut=unary_union([Point(nodes[n]).buffer(8.8,quad_segs=4) for n in ways[key][1]
                               if n in nodes and len(road_nodes.get(n,()))>1])
    for paint,color in road_markings(paint_axis,width,lanes,t,left_hand,paint_cut,paint_surface,us=us_markings,
                                      defer_surveyed_shoulders=bool(custom and us_markings and not left_hand),edge_opening=ramp_marking_cuts.get(key)):
        if custom and grade_kind(t) == "ground":
            paint=paint_wear(paint)
        for p in pieces(paint,"Polygon"):
            flat_road_marking(key,p,rgb("e6e1d3" if color=="white" else "e4b95e"))
if not spawn_options and not custom:raise ValueError("No drivable spawn road inside this area. Move the center to a public street.")
data["spawn"]=min(spawn_options)[1] if spawn_options else None
if custom:
    # Choose both starts on the same actual lane circuit. Check the full vehicle
    # footprints and their spacing even on narrow blocks and sharp corners.
    best=None
    def lane_pose(points,i):
        p=points[i];q=points[(i+1)%len(points)]
        yaw=math.atan2(q["x"]-p["x"],q["y"]-p["y"])
        return [p["x"],p["y"],math.degrees(yaw)]
    spawn_area=PLAY if traffic_area is PLAY else traffic_area.buffer(-4)
    def fits(p):
        a=math.radians(p[2]);s,c=math.sin(a),math.cos(a)
        hull=Polygon([(p[0]+x*c+z*s,p[1]-x*s+z*c) for x,z in ((-1.05,-2.7),(1.05,-2.7),(1.05,2.7),(-1.05,2.7))])
        return roads.covers(hull) and spawn_area.covers(hull)
    # Open routes terminate at the district edge. Their ends must never wrap
    # into opposite ends of a paired player start.
    start_circuits=[route for route in circuits if not route.get("open")]
    for route in start_circuits:
        points=route["points"];gap=max(1,round(11/route["step"]))
        for i in range(0,len(points),3):
            host=lane_pose(points,i);distance=math.hypot(*host[:2])
            if best and distance>=best[0]:continue
            guest=lane_pose(points,(i-gap)%len(points))
            if decks and any(deck.footprint.distance(Point(pos[:2]))<3 for deck in decks.values() for pos in (host,guest)):continue
            if math.dist(host[:2],guest[:2])>=9 and fits(host) and fits(guest):best=(distance,host,guest)
    if best is None:
        for route in start_circuits:
            points=route["points"]
            candidates=[]
            for i in range(len(points)):
                pose=lane_pose(points,i)
                if any(deck.footprint.distance(Point(pose[:2]))<3 for deck in decks.values()):continue
                if fits(pose):candidates.append(pose)
            candidates.sort(key=lambda p:math.hypot(*p[:2]))
            if candidates:
                host=candidates[0]
                guest=next((p for p in candidates[1:] if math.dist(host[:2],p[:2])>=10),None)
                if guest and (best is None or math.hypot(*host[:2])<best[0]):best=(math.hypot(*host[:2]),host,guest)
    if best is None:
        from open_district import find_starts
        best=find_starts(road_query,roads,spawn_area,building_union,mapped_walks,water,parking,road_profiles,left_hand,ground)
        if best is None:raise ValueError("No clear public lane has room for both player starts. Enlarge or move this district.")
        if not circuits:data["trafficMode"]="open district"
    data["spawn"],data["guestSpawn"]=best[1:]
    at=Point(data["spawn"][:2])
    local_streets=[(line.distance(at),road_label(tags)) for _,tags,line,_,_ in road_query]
    distance,name=min(local_streets)
    data["spawnStreet"]=name if distance<20 and name else "Unnamed street"

rng=random.Random(26)
crossed=[]
nav_crossings=[]
data["curbCrossings"]=[]
if us_markings:
    for crossing in crossing_sites:
        x,z=crossing.location
        if not VIEW.covers(Point(x,z)):
            continue
        dx,dz=crossing.axis
        if crossing.at_grade:
            nav_crossings.append(crossing.walk)
            data["curbCrossings"].append(dict(x=round(x,3),z=round(z,3),dx=round(dx,5),dz=round(dz,5),reach=round(crossing.reach+2,2)))
        for key,polygon,material in crossing.paving:
            tone,mode=GROUND_MATERIALS[material]
            # Bricks and pavers take their colour from the aerial photo, as surveyed sidewalks do.
            observed=None if material=="Concrete" else (maryland_aerial.measure(polygon,"crosswalk paving colour",lambda image:image.surface_color(polygon))[0] if maryland_aerial else None) or ground_photo.surface_color(polygon)
            flat_road_marking(key,polygon,observed or rgb(tone),"Crosswalk paving",.001,mode)
        for key,marks in crossing.paint:
            for polygon in pieces(marks,"Polygon"):
                flat_road_marking(key,polygon,rgb("e4e1d3"),"Crosswalks",.002)
for n,t in node_tags.items():
    pos=nodes[n]; q=Point(pos)
    if not VIEW.covers(q):continue
    if not us_markings and t.get("highway")=="crossing" and n in road_nodes and all(q.distance(prev)>5 for prev in crossed):
        crossed.append(q)
        _,_,ls,w,_=min(road_query,key=lambda rec:rec[2].distance(q))
        d=ls.project(q); a=ls.interpolate(max(0,d-.6));b=ls.interpolate(min(ls.length,d+.6))
        angle=math.atan2(b.y-a.y,b.x-a.x); dx,dz=math.cos(angle),math.sin(angle)
        reach=w/2+1.8
        data["curbCrossings"].append(dict(x=round(q.x,3),z=round(q.y,3),dx=round(-dz,5),dz=round(dx,5),reach=round(reach+2,2)))
        nav_crossings.append(LineString([(q.x-dz*reach,q.y+dx*reach),(q.x+dz*reach,q.y-dx*reach)]).buffer(1.32,cap_style=2))
        if left_hand and t.get("crossing:markings") not in ("zebra","ladder") and t.get("crossing_ref")!="zebra":
            continue
        for offset in np.arange(-w/2+.6,w/2-.1,1.05):
            x,z=q.x-dz*offset,q.y+dx*offset
            stripe=LineString([(x-dx*1.32,z-dz*1.32),(x+dx*1.32,z+dz*1.32)]).buffer(.25,cap_style=2)
            for p in pieces(stripe.intersection(surface_roads),"Polygon"):flat("Crosswalks",p,.002,rgb("e4e1d3"),0,False)
    if t.get("barrier")=="bollard" and not building_union.covers(q):
        solid("Bollards",q.buffer(.14,quad_segs=2),.12,.98,rgb("536367"))
fence_panels=[]
guardrail_spans=[]
hedge_lines=None
if custom:
    stage(74,"Fitting mapped barriers and gates")
    progress_detail(f"Checking {len(mapped_barriers)} mapped and inferred barrier segments")
    opened_gates=set()
    hedge_lines={}
    for barrier in mapped_barriers:
        width,height=barrier.width,barrier.height
        for n,half in barrier.gates:
            if (n not in opened_gates and barrier.kind=="fence" and
                    node_tags.get(n,{}).get("barrier") in ("gate","swing_gate") and PLAY.covers(Point(nodes[n]))):
                fit_gate(site_parts,n,nodes[n],barrier.source,half,building_union.union(water),barrier_access,surveys.paths,nav_solids,
                         style=barrier.style,height=height)
            opened_gates.add(n)
        if barrier.kind=="hedge":
            hedge_lines[barrier.key]=(barrier.lines,width,height)
            continue
        if barrier.kind=="fence":
            fence_panels.extend(bake_fence(barrier,group,face,nav_solids))
            continue
        if barrier.motorway and barrier.kind=="guard_rail":
            guardrail_spans.extend(bake_guardrail(barrier,group,face,nav_solids))
            continue
        if barrier.motorway and barrier.kind=="jersey_barrier":
            bake_jersey(barrier,group,face,nav_solids)
            continue
        material={"brick":"commonbrick","stone":"stone","concrete":"stucco","masonry":"stone"}.get(barrier.style)
        for line in barrier.lines:
            strip("District finish "+material if material else "Walls",line,width,.12,height,rgb("a09d91"))
    surveys.sources["mappedBarrierPassages"]=len(opened_gates)
    surveys.sources["breakableFencePanels"]=len(fence_panels)
    surveys.sources["breakableGuardrailSpans"]=len(guardrail_spans)
    surveys.sources["inferredMotorwayBarrierMetres"]={
        kind:round(sum(line.length for barrier in inferred_motorway_barriers if barrier.kind==kind for line in barrier.lines),1)
        for kind in ("jersey_barrier","guard_rail")}
else:
    from mapped_barriers import tagged_chain_link, plan as plan_stock_barriers, fence as bake_stock_fence
    stock_chain={key for key,(tags,_) in ways.items() if tagged_chain_link(tags)}
    if stock_chain:
        from grade_separation import ground_road_surface
        stock_roads=ground_road_surface(surface_roads,on_ground,decks)
        stock_paths=pavement.union(paths)
        stock_inputs={key:row for key,row in ways.items() if key in stock_chain or row[0].get("highway")}
        stock_gates=pedestrian_openings(stock_inputs,nodes,node_tags)
        stock_opened=set()
        for barrier in plan_stock_barriers(stock_inputs,nodes,node_tags,stock_gates,VIEW,building_union,
                stock_roads,decks.values(),ground,unary_union(public_barrier_roads).intersection(stock_roads)):
            if barrier.key not in stock_chain:continue
            for n,half in barrier.gates:
                if (n not in stock_opened and node_tags.get(n,{}).get("barrier") in ("gate","swing_gate")
                        and PLAY.covers(Point(nodes[n]))):
                    fit_gate(site_parts,n,nodes[n],barrier.source,half,building_union.union(water),stock_roads,
                             stock_paths,nav_solids,style=barrier.style,height=barrier.height)
                stock_opened.add(n)
            fence_panels.extend(bake_stock_fence(barrier,group,face,nav_solids))
    barrier_building_clearance = building_union.buffer(.2)
    for key,(t,rr) in ways.items():
        if key in stock_chain:continue
        barrier=t.get("barrier"); sizes={"retaining_wall":(.32,.8),"wall":(.28,1.25),"guard_rail":(.14,.72),"jersey_barrier":(.48,.85),"fence":(.095,1.05)}
        if barrier not in sizes or t.get("indoor")=="yes" or t.get("layer","0")!="0":continue
        coords=[nodes[n] for n in rr if n in nodes]
        if len(coords)<2:continue
        line=LineString(coords).intersection(VIEW).difference(barrier_building_clearance)
        if line.is_empty:continue
        w,h=sizes[barrier]
        if decks:
            from grade_separation import clear_bridge_lane
            line = clear_bridge_lane(line, decks.values(), ground, w, min(4,number(t.get("height"),h)))
        for s in pieces(line,"LineString"):
            if barrier=="fence":
                # Model railings as two slender rails above a foot curb with vertical posts.
                strip("Railings",s,w,.12,.26,rgb("536461"))
                strip("Railings",s,w,.54,.60,rgb("536461"))
                strip("Railings",s,w,h,h+.09,rgb("536461"))
                for d in np.arange(0,s.length,2.2):
                    solid("Fence posts",s.interpolate(d).buffer(.065,quad_segs=1),.15,h+.11,rgb("4d5c59"))
            else: strip("Walls",s,w,.12,min(4,number(t.get("height"),h)),rgb("a09d91"))
# A physical perimeter encloses the extract. Road ends get striped concrete closures.
for edge in ([] if custom and custom.get("wholeTown") else [LineString([a,b]) for a,b in zip(PLAY.exterior.coords,list(PLAY.exterior.coords)[1:])]):
    for ls in pieces(edge.intersection(roads.buffer(.7)),"LineString"):
        strip("Road closed",ls,.65,-.03,1.05,rgb("d09955"),7)
    for ls in pieces(edge.difference(roads.buffer(.7).union(water.buffer(.25))),"LineString"):
        strip("District edge",ls,.40,.10,1.04,rgb("b4ad9f"))

if custom:
    marked=list(nav_crossings)
    generated_crossings=list(corner_crossings(road_query,ways,nodes,pavement.union(surveys.paths),marked))
    for crossing_strip,approach in generated_crossings:
        if PLAY.covers(crossing_strip):
            nav_crossings.append(crossing_strip);data["curbCrossings"].append(approach)
from furniture_space import FurnitureSpace, movements, encode as furniture_mask
traffic_surface=movements(surface_roads,lot_pavement,surveys,parking if custom else None,
                          aisle_surfaces=parking_aisle_surfaces)
if custom:
    from grade_separation import ground_road_surface
    from neighborhood_walks import curb_edges
    at_grade_roads = ground_road_surface(surface_roads, on_ground, decks)
    surveyed_sidewalks = union_all([geom for (kind,_),geom in surveys.surfaces.items() if kind == "Sidewalk"])
    curb_walks = pavement.union(surveyed_sidewalks.difference(at_grade_roads).intersection(land).difference(building_union))
    curb_openings = [*nav_crossings, transit_cut]
    for tags_, refs_ in ways.values():
        if tags_.get("footway") == "crossing" and tags_.get("layer","0") in ("0","") and tags_.get("bridge","no") == tags_.get("tunnel","no") == "no":
            coords_ = [nodes[n] for n in refs_ if n in nodes]
            if len(coords_) >= 2:
                curb_openings.append(LineString(coords_).buffer(1.25))
    vehicle_access = traffic_surface.difference(surface_roads)
    kerbs = curb_edges(at_grade_roads, curb_walks, curb_openings, vehicle_access, PLAY)
    kerb_finishes=[]
    concrete_kerb_index = concrete_kerbs(ways,nodes)
    for edge in kerbs:
        # Follow the same terrain triangles as the adjoining pavement tops.
        for patch in pieces(union_all(ground.patches(edge)),"LineString"):
            coords = list(patch.segmentize(2).coords)
            for a,b in zip(coords,coords[1:]):
                length = math.dist(a,b)
                if length<=1e-7:continue
                verts=[point(a,-.025),point(b,-.025),point(b,.12),point(a,.12)]
                uv=[(0,0),(length,0),(length,.145),(0,.145)]
                # Each side needs its own normals. Opposite triangles sharing
                # indices cancel when the player recalculates mesh normals.
                cast = concrete_kerb_fit(concrete_kerb_index,a,b)
                layer="Granite curbs"+(CAST_SUFFIX if cast else "")
                face(group(layer,a,False),verts+verts,uv+uv,
                     rgb("a39d90" if cast else "a5abb1"),0,[0,1,2,0,2,3,6,5,4,7,6,4])
    data["inferredKerbMetres"] = round(sum(edge.length for edge in kerbs))
    if us_markings and not left_hand:
        from street_infrastructure import edges as road_edges
        from parking_sites import rect as parking_rectangle
        stalls=[]
        for stall in parking["stalls"]:
            heading=math.radians(stall["yaw"])
            stalls.append(parking_rectangle((stall["x"],stall["z"]),(math.sin(heading),math.cos(heading)),stall["width"],stall["length"]))
        openings=unary_union([*curb_openings,vehicle_access,*stalls]).buffer(.22)
        colors={"kerb":"515352","white":"e6e1d3","yellow":"e4b95e"}
        for style,geometry in road_edges(at_grade_roads,kerbs,openings,junction_cut,road_query,shoulder_surfaces,
                                        ramp_openings=ramp_marking_cuts):
            if style=="kerb":
                kerb_finishes.append(geometry)
                continue
            for shape in pieces(geometry,"Polygon"):
                flat("Shoulder markings",shape,-.015,rgb(colors[style]),0,False)
public_entry_clearance=unary_union([entry_walks,*public_frontage_approaches]) if custom else Polygon()
furniture_entrances=public_entry_clearance.union(unary_union(fuel_obstacles)) if custom else Polygon()
furniture_space=FurnitureSpace(traffic_surface,nav_crossings,furniture_entrances,mapped_sidewalk)
pedestrian_space=unary_union([public_entry_clearance,*nav_crossings])
data["furnitureTraffic"]="v2:"+furniture_mask(traffic_surface)+":"+furniture_mask(pedestrian_space)

# Street-name blades at junctions, located just behind the curb.
from shapely.prepared import prep
sign_road_clearance = prep(roads.buffer(.4))
sign_bounds = PLAY.buffer(-8)
from bake_signs import board_text
from PIL import ImageFont
blade_font=ImageFont.truetype(str(ROOT/"Assets/Resources/Interface.ttf"),53)
blade_half={}
if custom:
    # Parking lights already own meshes. Reserve their IDs before emitting street posts.
    sign_limit=min(140,STREET_FIXTURE_LIMIT-len(parking.get("townLights",())))
for n,names in road_nodes.items():
    if custom and len(data["signs"])>=sign_limit:break
    names=sorted(name for name in names if not name.isnumeric() and name!="Service lane")
    q=Point(nodes[n])
    if len(names)<2 or not sign_bounds.covers(q): continue
    _,_,ls,_,_=min(road_query,key=lambda rec:rec[2].distance(q))
    d=ls.project(q); a=ls.interpolate(max(0,d-1));b=ls.interpolate(min(ls.length,d+1))
    angle=math.atan2(b.y-a.y,b.x-a.x)
    for street_name in names[:2]:
        if street_name not in blade_half:
            _,pixels=board_text(street_name,data.get("drivingSide")=="left",blade_font)
            blade_half[street_name]=math.hypot(.405*pixels/160,.026)+.02
    blade_radius=max(blade_half[names[0]],blade_half[names[1]])
    for offset in np.arange(0,math.tau,.7854):
        direction=angle+offset+.7854
        found=False
        for dist in (6,8,10,12,14):
            pos=Point(q.x+math.cos(direction)*dist,q.y+math.sin(direction)*dist)
            if not sign_road_clearance.covers(pos) and pos.distance(roads)<2.3 and pos.distance(building_union)>1.6 and not furniture_space.traffic.intersects(pos.buffer(blade_radius)) and not pedestrian_space.intersects(pos.buffer(.12)):
                solid("Street posts",pos.buffer(.085,quad_segs=2),.12,3.03,rgb("475a5b"))
                solid("Sign brackets",pos.buffer(.055,quad_segs=2),3.43,3.64,rgb("536363"))
                data["signs"].append({"x":pos.x,"z":pos.y,"yaw":90-math.degrees(angle),"a":names[0],"b":names[1]})
                found=True;break
        if found:break

# Street-facing awnings, set back from vehicle lanes, and lamps along larger roads.
for key,t,poly in buildings:
    rng=random.Random(int(key)+201)
    if key not in retail_fronts or architecture.get(key,{}).get("landmark") or t.get("awning")!="yes":continue
    ring=list(orient(poly,sign=1).exterior.coords)
    for a,b in zip(ring,ring[1:]):
        length=math.dist(a,b)
        if length<6 or length>85: continue
        dx,dz=(b[0]-a[0])/length,(b[1]-a[1])/length
        normal=(dz,-dx)
        mid=Point((a[0]+b[0])/2,(a[1]+b[1])/2)
        if mid.distance(roads)>8 or mid.distance(roads)<1.3: continue
        if not roads.intersects(LineString([mid.coords[0],(mid.x+normal[0]*9,mid.y+normal[1]*9)])): continue
        color=rgb(rng.choice(["527c74","a8644c","a98855","556d7c","9e684e"]))
        for d in np.arange(1.,length-4.,7.8):
            span=min(6.,length-d-1)
            a1=(a[0]+dx*d,a[1]+dz*d);b1=(a1[0]+dx*span,a1[1]+dz*span)
            a2=(a1[0]+normal[0]*1.12,a1[1]+normal[1]*1.12);b2=(b1[0]+normal[0]*1.12,b1[1]+normal[1]*1.12)
            g=group("Awnings",a1,False)
            face(g,[point(a1,3.46),point(b1,3.46),point(b2,3.04),point(a2,3.04)],[(0,0),(span,0),(span,1),(0,1)],color,0,[0,1,2,0,2,3])
            face(g,[point(a2,2.85),point(a2,3.04),point(b2,3.04),point(b2,2.85)],[(0,0)]*4,color,0,[0,1,2,0,2,3])
def lamp_post(pos,nx,nz):
    """A cobra-head street light at pos with its arm reaching (nx,nz) over the road."""
    lamps.append(pos)
    solid("Lamp posts",pos.buffer(.14,quad_segs=2),.12,.82,rgb("485a5b"))
    solid("Lamp posts",pos.buffer(.078,quad_segs=2),.82,6.25,rgb("59696a"))
    tip=Point(pos.x+nx*1.88,pos.y+nz*1.88)
    strip("Lamp arms",LineString([pos,tip]),.10,6.14,6.25,rgb("657378"))
    fixture=LineString([(tip.x-nx*.32,tip.y-nz*.32),(tip.x+nx*.50,tip.y+nz*.50)]).buffer(.205,quad_segs=2)
    solid("Lamp heads",fixture,6.02,6.22,rgb("546268"))
    sides("Lamp glass",fixture.buffer(-.026),5.94,6.025,rgb("e6dab4"),8,False)
    panel=orient(fixture.buffer(-.026),sign=1.); pts=list(panel.exterior.coords)[:-1]
    face(group("Lamp glass",tip.coords[0],False),[point(v,5.94) for v in pts],pts,rgb("efdda9"),8,[i for j in range(1,len(pts)-1) for i in (0,j,j+1)])
    data["lamps"].append({"x":round(tip.x,2),"y":round(tip.y,2)})

def lamp_clear(pos,spacing):
    return (VIEW.covers(pos) and pos.distance(building_union)>=.7 and not furniture_space.protected.intersects(pos.buffer(.22))
            and not any(pos.distance(v)<spacing for v in lamps))

lamps=[]
if custom:
    for streetlight in parking.get("townLights",()):
        x,z=streetlight["lens"]
        data["lamps"].append({"x":round(x,2),"y":round(z,2)})
        lamps.append(Point(streetlight["base"]))
# Street lights at their observed places along the road (mapped or seen in
# street photos), set at the usual kerb offset so they never stand in a lane.
# The lamp count includes parking lights. Stop before creating any unaddressable geometry.
lamp_limit=min(OBSERVED_LAMP_LIMIT,STREET_FIXTURE_LIMIT-len(data["signs"]))
observed_lamps=collections.Counter()
for n,t in node_tags.items():
    if not custom or len(lamps)>=lamp_limit:break
    if t.get("highway")!="street_lamp" or n not in nodes or not road_query:continue
    q=Point(nodes[n])
    _,_,ls,width,_=min(road_query,key=lambda rec:rec[2].distance(q))
    if ls.distance(q)>width/2+8:
        observed_lamps["away from roads"]+=1;continue
    at=ls.project(q);a=ls.interpolate(max(0,at-.5));b=ls.interpolate(min(ls.length,at+.5));on=ls.interpolate(at)
    tx,tz=b.x-a.x,b.y-a.y;m=math.hypot(tx,tz)
    if m<.01:continue
    nx,nz=-tz/m,tx/m
    if (q.x-on.x)*nx+(q.y-on.y)*nz<0:nx,nz=-nx,-nz
    pos=Point(on.x+nx*(width/2+1.1),on.y+nz*(width/2+1.1))
    if not lamp_clear(pos,OBSERVED_LAMP_SPACING):
        observed_lamps["blocked"]+=1;continue
    lamp_post(pos,-nx,-nz)
    observed_lamps["mapillary" if t.get("_mapillary") else "mapped"]+=1
for key,t,ls,width,lanes in road_query:
    if custom and len(lamps)>=min(105,lamp_limit):break
    if t.get("highway") not in ("primary","secondary","residential") or ls.length<18: continue
    for d in np.arange(12,ls.length,78 if frederick else 32):
        if custom and len(lamps)>=min(105,lamp_limit):break
        a=ls.interpolate(d);b=ls.interpolate(min(d+.5,ls.length));ang=math.atan2(b.y-a.y,b.x-a.x)
        side=1 if int(key)%2 else -1
        nx,nz=-math.sin(ang)*side,math.cos(ang)*side
        pos=Point(a.x+nx*(width/2+1.1),a.y+nz*(width/2+1.1))
        if not lamp_clear(pos,52 if frederick else 19):continue
        lamp_post(pos,-nx,-nz)


# Fixed road segments with a clear run-up, including a short approach from Frederick's start.
ramp_sites=[("North Market Street",(0,185)),("East Patrick Street",(210,0)),("South Market Street",(0,-195)),("North Market Street",(7,68))] if frederick else [("Water Street",(180,-98)),("Broad Street",(-85,-82)),("Beaver Street",(-20,-30))]
if custom:
    suitable=[r for r in road_query if r[1].get("name") and r[2].length>45 and PLAY.buffer(-14).covers(r[2].interpolate(.55,normalized=True))]
    ramp_sites=[(r[1]["name"],r[2].interpolate(.55,normalized=True).coords[0]) for r in sorted(suitable,key=lambda r:r[2].distance(Point(0,0)))[:5]]
for name,target in ramp_sites:
    if custom and data["ramps"]:break
    nearest=min((rec for rec in road_query if rec[1].get("name")==name and rec[2].length>38),
                key=lambda rec:rec[2].distance(Point(target)))
    key,tag,ls,width,_=nearest
    mid=ls.project(Point(target)) if frederick and target==(7,68) else ls.length*.55
    a,b=ls.interpolate(mid-.6),ls.interpolate(mid+.6)
    v=np.array((b.x-a.x,b.y-a.y));v=v/np.linalg.norm(v)
    if tag.get("oneway")=="-1" or (name=="Water Street" and v[1]<0):v=-v
    lane=1.8 if width>8 else .55
    q=ls.interpolate(mid)
    pos=np.array([q.x+v[1]*lane,q.y-v[0]*lane])
    deck=LineString([pos-v*5.3,pos+v*5.3]).buffer(1.50,cap_style=2)
    if not (roads.buffer(.12).covers(deck) and PLAY.covers(deck) and deck.disjoint(building_union)):continue
    data["ramps"].append({"x":round(pos[0],2),"z":round(pos[1],2),"yaw":math.degrees(math.atan2(v[0],v[1])),"street":name})

stage(76,"Connecting transit entrances")
if custom:
    street_details(site_parts,ways,node_tags,nodes,PLAY,surveys.paths,water,frontages.solids,road_query,ground,nav_solids,furniture_space)
from station_passages import routes as plan_passages
plan_passages(transit_plans,ways,nodes,ground,PLAY)
transit_nav,transit_labels=emit_entrances(transit_plans,ground,group,face,ground_photo,json.loads((source/"gsi-aerial.json").read_text()) if (source/"gsi-aerial.json").exists() else None)
data["transitEntrances"]=transit_plans
data["worldSourceCoverage"]=world_survey.get("sources",[])
represented={r["id"] for r in transit_plans if "axis" in r}
exit_tags={r["id"]:r for r in transit_plans}
transit_tags={k:({**v,"ref":exit_tags[k]["ref"],"name":exit_tags[k]["name"]} if k in exit_tags else v) for k,v in node_tags.items() if k not in represented}
for r in transit_plans:
    if "axis" not in r and r["id"].startswith("lta/"):
        nodes[r["id"]]=r["point"]
        transit_tags[r["id"]]={"name":r["name"],"ref":r["ref"],"railway":"subway_entrance"}
if custom and custom.get("countryCode")=="US":
    stage(76,"Placing park furniture")
    from east_coast_park_assets import bake as park_assets
    park_amenities,claimed_nodes=park_assets(
        node_tags,nodes,ways,all_polys,PLAY,surveys.paths.union(mapped_walks).union(pavement),
        union_all([traffic_surface,water,building_union,transit_cut]),access_barriers,
        ground,solid,group,face,nav_solids,catalog=regional_catalog)
    data["parkAmenities"]=park_amenities
    transit_tags={key:tags for key,tags in transit_tags.items() if key not in claimed_nodes}
stage(76,"Placing street furniture and civic signs")
data["streetObjects"],data["civicSigns"]=bake_street_objects(ROOT,RES,PLAY,transit_tags,nodes,ways,all_polys,road_query,roads,buildings,ground,group,face,nav_solids,solid,number,landmarks.mask,surveys.paths if custom else None,site_parts if custom else None,transit_labels,furniture_space,canopy_ownership=canopy_ownership,parking=parking if custom else None,water=water)
data["streetObjects"].extend(fence_panels)
data["streetObjects"].extend(guardrail_spans)
if custom:
    from town_commercial_sites import east_coast as commercial_region
    if custom.get("countryCode")=="US" and commercial_region(ORIGIN):
        from town_commercial_fronts import bake as commercial_fronts
        hard_commercial=union_all([survey_surfaces,already,pavement,lots],grid_size=.025)
        commercial_protected=union_all([furniture_space.protected,state_cover.wet,water],grid_size=.025)
        data["townCommercialFronts"]=commercial_fronts(
            buildings,architecture,shop_signs,nodes,node_tags,all_polys,hard_commercial,mapped_walks,
            commercial_protected,PLAY,ground,group,face,nav_solids,furniture_space.occupied,
            vehicle_space=traffic_surface)
if frederick or manhattan or (custom and custom.get("countryCode")=="US" and -83.7<ORIGIN[0]<-66.8 and 24.2<ORIGIN[1]<48):
    from service_alley_assets import bake as bake_service_alleys
    service_walks=unary_union([mapped_walks,*nav_crossings,*(line.buffer(width*.5+1.45) for _,tags,line,width,_ in road_query if tags.get("highway")!="service")])
    service_occupied=[*nav_solids,*(Polygon(row["footprint"]) for row in site_parts.rows if row.get("footprint"))]
    if not custom:service_occupied.extend(poly for _,tags,poly in all_polys if tags.get("amenity")=="parking")
    service_surface=(at_grade_roads if custom else surface_roads).difference(carved_roads).difference(transit_cut)
    data["serviceAlleyAssets"]=bake_service_alleys(
        road_query,buildings,node_tags,nodes,architecture,PLAY,service_surface,furniture_space,
        service_walks,already,union_all([water,landmarks.mask,carved_roads,transit_cut]),access_barriers,service_occupied,
        foundation_entry_footprints,parking if custom else None,ground,group,absolute_face,flat,nav_solids)
planting_activity_surfaces=[]
if custom:
    stage(77,"Fitting park facilities and walking approaches")
    from park_trails import seating_bays
    bays=seating_bays(data["streetObjects"],surveys.paths,union_all([building_union,water,surface_roads]),PLAY)
    if bays:
        pads=union_all(bays,grid_size=.025)
        if not reviewed_bed.disjoint(pads):
            reviewed_bed=reviewed_bed.difference(pads)
        for pad in pieces(pads,"Polygon"):flat("District finish gravel",pad,.139,(148,145,134),0,True)
        surveys.paths=surveys.paths.union(pads);surveys.hard=surveys.hard.union(pads)
        surveys.sources["inferredBenchBays"]=len(bays)
    if not reviewed_bed.is_empty:
        for p in pieces(reviewed_bed,"Polygon"):
            flat("District finish mulch planting bed",p,.115,rgb("69513a"),0,True)
        surveys.sources["reviewedPlantingBedM2"]=round(reviewed_bed.area)
    from park_facilities import build as build_facilities
    from park_trails import facility_arrivals, requires_verified_arrival
    data["parkFacilities"]=build_facilities(
        all_polys,node_tags,nodes,PLAY,surveys.paths,building_union,water,traffic_surface,
        flat,solid,pieces,group,face,cover=ground_photo,lawn=lawn,hard=surveys.hard,
        barriers=access_barriers,nav=nav_solids,activity_surfaces=planting_activity_surfaces,catalog=regional_catalog,
        known_lawn=union_all([mapped_grass,cape.lawn,state_cover.grass],grid_size=.025))
    park_access = facility_arrivals(
        data["parkFacilities"],all_polys,surveys.paths,PLAY,traffic_surface,water,
        building_union,access_barriers,nav_solids)
    if park_access:
        # Existing paving needs no new mesh, but it remains part of the walk.
        access_walk = union_all(park_access)
        access_surface = access_walk.difference(surveys.hard)
        for part in pieces(access_surface,"Polygon"):
            flat("Walkways",part,.14,(153,145,129),5,True)
        surveys.paths=surveys.paths.union(access_walk)
        surveys.hard=surveys.hard.union(access_surface)
# Include the finished park approaches as well as mapped and rendered sidewalks.
if custom:stage(77,"Placing mapped utilities")
data["mappedUtilities"]=mapped_utilities.bake(
    nodes,node_tags,ways,utility_towers,PLAY,traffic_surface,
    (pedestrian_space,mapped_walks,pavement,surveys.paths),
    building_union,water,decks.values(),ground,group,face,nav_solids,number,
    occupied=furniture_space.occupied)
if mapillary_counts is not None:
    seen=lambda r:str(r.get("osm","")).startswith("node/-")
    built=collections.Counter(r["kind"] for r in data["streetObjects"] if seen(r))
    built.update({"street light":observed_lamps["mapillary"],"utility pole":sum(map(seen,data["mappedUtilities"]))})
    data["mapillaryObjects"]=dict(new=dict(mapillary_counts),built=dict(+built),lampsRefused=observed_lamps["blocked"])
    if mapillary_counts:
        activity(f"Street objects seen in Mapillary photos: {sum(built.values())} built of "
                 f"{mapillary_objects.summary(mapillary_counts)} not already mapped")
if custom:
    from ballfields import build as baseball_layouts
    baseball_layouts(site_parts,all_polys,PLAY,water,surface_roads,building_union,surveys.paths,ground_photo,flat,nav_solids,data.get("parkFacilities",[]))
    data["siteAssemblies"]=site_parts.rows
spectator_lawns=[]
data["parkStops"]=[]
if custom and not surveys.paths.is_empty:
    from park_trails import park_circuits
    data["parkCircuits"] = park_circuits(ways,nodes,all_polys,PLAY)
    from shapely.ops import nearest_points
    from ballfields import spectator_walks
    spectator_lawns=spectator_walks(data.get("parkFacilities",[]),all_polys,surveys.paths,PLAY,water,roads,building_union,access_barriers)
    for facility in data.get("parkFacilities",[]):
        if "spectator" in facility:
            x,z=facility["spectator"]
            data["parkStops"].append(dict(kind="ballfield spectator",park=True,x=round(x,2),z=round(z,2)))
            continue
        if "arrival" in facility:
            x,z=facility["arrival"]
            kind=facility["sport"] or facility["kind"]
            data["parkStops"].append(dict(kind=kind,park=True,x=x,z=z))
            continue
        if requires_verified_arrival(facility):
            continue
        goal=Point(facility["x"],facility["z"])
        at=nearest_points(goal,surveys.paths)[1]
        if goal.distance(at)>40 or not PLAY.covers(at):continue
        data["parkStops"].append(dict(kind=facility["sport"] or facility["kind"],park=True,x=round(at.x,2),z=round(at.y,2)))
if custom:stage(78,"Finishing storefronts and destination records")
data["awningClearance"]=awning_space.arrange(shop_signs+blade_faces)
awning_space.backings(shop_signs+blade_faces,group,face)
paint_atlas(ROOT,RES,shop_signs,print_context,blade_faces)
data["shopBlades"]=blade_faces
data["places"],data["shopSigns"]=places,shop_signs
data["referenceFacades"]=sum(map(len,reference_models.values()))+sum(
    ("captionedUpperWall" in entry)+len(entry.get("localPhotoWalls", ())) for entry in architecture.values())
if frontage_index:data["historicFacadeCoverage"]=frontage_index.coverage+(preservation.coverage if preservation else [])
if custom or photo_bounds:photos.save(source if custom else RES,data["referenceFacades"])
if building_photos:
    photo_report=building_photos.save(source)
    if photo_report["problem"]:activity(photo_report["problem"])
    if photo_report["photos"]:
        activity(f"Building Photos: {photo_report['used']} used ({photo_report['inferred']} inferred), "
                 f"{photo_report['unresolved']} unresolved, {photo_report['duplicates']} duplicate copies skipped")
from building_fronts import bake as bake_fronts
data["buildings"],data["plaques"]=bake_fronts(ROOT,RES,city,ORIGIN,SCALE,buildings,road_query,data["places"],PLAY,ground,
    data["shopSigns"],source,frontage_plaques=walkup_plaques,stock_portals=stock_portals,
    unmounted_plaques={k for k,record in architecture.items() if "parkingStructure" in record})
for building in data["buildings"]:
    if building["osm"] in architecture:building["architecture"]=architecture[building["osm"]]
    facts=survey.matched.get(building["osm"])
    if facts:building["facadeSurvey"]=facts
    if building["osm"] in parcel_records:building["taxLot"]=parcel_records[building["osm"]]
    if building["osm"] in part_records:building["parts"]=part_records[building["osm"]]
    if custom:
        arch=building.get("architecture")
        service=building["use"] in frontage_service
        if arch is None:
            building["frontageRecovery"]=[frontage_assessment("saved building",
                "mapped service or outbuilding" if service else "architecture ledger absent",
                "no ordinary frontage work" if service else "mesh ownership needs independent evidence",
                status="not_applicable" if service else "unknown",role="outbuilding or service" if service else "unclassified")]
        elif "frontageRecovery" not in arch:
            arch["frontageRecovery"]=[frontage_assessment("existing building owner",
                "service or outbuilding" if service else "frontage follows an existing or unsupported owner",
                "outside ordinary public frontage repair",status="not_applicable" if service else "unknown",
                role="outbuilding or service" if service else "primary")]
    if building.get("architecture",{}).get("feature","").startswith(("frederick-county/","usa-structures/","overture/")):
        building["osm"]=""
data["parks"]=[]
if custom:
    for pk,pt,poly in all_polys:
        if pt.get("leisure") not in ("park","garden","nature_reserve","recreation_ground") or not poly.intersects(PLAY):continue
        center=poly.intersection(PLAY).representative_point()
        data["parks"].append(dict(osm=pt.get("_osm","way/"+pk),name=pt.get("name",""),kind=pt["leisure"],source="OpenStreetMap",x=round(center.x,2),z=round(center.y,2),pathAreaM2=round(surveys.paths.intersection(poly).area)))
for record,geometry in local.parks:
    park=geometry.intersection(PLAY)
    if park.area<4:continue
    park_center=park.representative_point()
    entry=dict(osm="nycparks/"+record["gispropnum"],name=record["signname"],address="",x=round(park_center.x,2),z=round(park_center.y,2))
    data["places"].append(entry);data["parks"].append(dict(entry,kind=record.get("typecategory",""),source="NYC Parks Properties"))
print(city,"footprints matched to exterior surveys:",len(survey.matched))
# Keep everyday furniture out of address hit-testing unless it has a mapped name or address.
places_by_id={entry["osm"]:entry for entry in data["places"]}
for obj in data["streetObjects"]:
    if not obj["name"] and not obj["address"] and obj["kind"]!="bus stop":continue
    entry=places_by_id.get(obj["osm"])
    if entry:
        if not entry["name"]:entry["name"]=obj["name"] or obj["kind"].title()
    else:
        data["places"].append(dict(osm=obj["osm"],name=obj["name"] or obj["kind"].title(),address=obj["address"],x=obj["x"],z=obj["z"]))
from modern_city import place as place_modern_city
# Reserve imported scenery before vegetation and pedestrian navigation are baked.
if custom:stage(78,"Preparing blocks for infill")
modern_paving=unary_union([hard_cover, lot_pavement.surface, surveys.hard, mapped_walks])
modern_fronts=unary_union([pavement, mapped_walks, surveys.paths])
modern_green=unary_union([green, lawn, woodland, shrubs, *parks, *cape.canopy, *[p for _,p in local.parks]])
data["modernCity"],modern_solids,modern_buildings=place_modern_city(
    PLAY,ground,ways,nodes,node_tags,all_polys,roads,road_query,buildings,architecture,
    [building_union,water,*nav_solids],modern_green,modern_paving,modern_fronts,data,cape.trees)
nav_solids.extend(modern_solids)
print(f"Modern City: {len(modern_buildings)} infill buildings, {len(modern_solids)-len(modern_buildings)} street furnishings",flush=True)
from planting import bake as plant
if custom:stage(79,"Fitting footbridges, rail crossings and creek edges")
obstacles=unary_union([building_union,*nav_solids])
tree_locations=[]
bridge_walks=[]
if custom:
    from walking_bridges import build as walking_bridges
    edge_details=[] if custom.get("countryCode")=="US" else None
    bridge_walks=walking_bridges(
        ways,nodes,PLAY,ground,road_query,group,face,water=water,water_height=water_surfaces.height,
        edge_rows=edge_details,barriers=access_barriers,sidewalk_decks=bridge_sidewalks,
        walking_surfaces=(surveys.paths,pavement,mapped_walks),solid_ground=obstacles)
    data["walkingBridgeQuads"]=len(bridge_walks)
    if edge_details is not None:
        from east_coast_town_edges import bake as town_edges
        before_edge_solids=len(nav_solids)
        edge_details.extend(town_edges(
            ways,nodes,node_tags,all_polys,PLAY,union_all([surveys.paths,pavement,mapped_walks]),
            traffic_surface,building_union,water,water_surfaces.height,ground,road_query,decks,
            flat,solid,group,face,nav_solids,hard=surveys.hard,left_hand=left_hand,barriers=access_barriers))
        data["townEdges"]=edge_details
        if len(nav_solids)>before_edge_solids:
            obstacles=obstacles.union(union_all(nav_solids[before_edge_solids:]))
if custom:stage(80,"Preparing tree clearances")
planting_walks=unary_union([surveys.paths,pavement,mapped_walks,entry_walks,transit_cut,*nav_crossings]) if regional_planting else None
planting_solids=obstacles
if regional_planting:
    # At a tight bend a ribbon's four corners can cross in plan. Use the same
    # triangles as the bridge mesh and navigation for the planting exclusion.
    pedestrian_decks=[]
    for vertices,indices in bridge_walks:
        projected=[(x,z) for x,_,z in vertices]
        for offset in range(0,len(indices),3):
            triangle=Polygon([projected[i] for i in indices[offset:offset+3]])
            if triangle.area>0:
                pedestrian_decks.append(triangle)
    planting_solids=unary_union([obstacles,*[deck.footprint for deck in decks.values()],*pedestrian_decks])
tree_road_surface=None
if custom:
    # Parking and driveway survey overlays can overlap an inventory carriageway.
    # Reclaim their intersection with measured pavement for the stem check only.
    motor_paving=unary_union([geom for (kind,_),geom in surveys.surfaces.items()
                             if kind in ("Parking Lot","Driveway")])
    measured_pavement=unary_union([line.buffer(width*.5,cap_style="flat")
                                  for line,(_,width) in zip(survey_roads.lines.geometries,survey_roads.widths)])
    refuges=unary_union([surveys.paths,*(poly for _,tags,poly in all_polys
                          if tags.get("area:highway")=="traffic_island" or tags.get("traffic_calming")=="island")])
    tree_road_surface=ground_road_surface(unary_union([roads,traffic_surface,measured_pavement.intersection(motor_paving)]),
                                          on_ground,decks).difference(refuges)
data["vegetation"]=plant(
    source,city,ORIGIN,SCALE,VIEW,nodes,node_tags,ways,all_polys,surface_roads,
    planting_solids.union(lot_pavement.surface).union(mapped_walks).union(surveys.hard),
    water,green,group,face,solid,number,state_cover if custom else None,
    cape.trees,ground,tree_locations,planting_solids,ground_photo if custom else None,roof_samples,local.trees,
    unary_union([surveys.paths,entry_walks,transit_cut,*nav_crossings]) if custom else None,
    woodland if custom else None,custom.get("countryCode","") if custom else "",
    local.canopy,foundation_fronts,regional=regional_planting,walks=planting_walks,scrub=shrubs,
    entrance_footprints=foundation_entry_footprints,overhanging=chesapeake.overhanging,hedge_lines=hedge_lines,
    surveyed_canopy=planting_canopy,activity_surfaces=planting_activity_surfaces,reviewed_catalog=regional_catalog,
    reviewed_bed=reviewed_bed if custom else None,cape_canopy=cape.canopy,motorway=motorway if custom else None,tree_road_surface=tree_road_surface,
    progress=stage if custom else None,report_detail=progress_detail if custom else None)
if data["vegetation"].get("inferredLowBedClumps"):
    leaf_atlas = RES/"Finishes"/"groundcover-color.png"
    leaf_atlas.parent.mkdir(exist_ok=True)
    leaf_atlas.write_bytes((ROOT/"MapSource/StreetFinishes"/leaf_atlas.name).read_bytes())
data["treeLocations"]=tree_locations
if custom:data["regionalAssetCatalog"]=regional_catalog.receipt()
data["fineFoliage"]=any(k[0].startswith("Tree canopies") and k[0].endswith(" fine") for k in chunks)
data['recordedGrassAreaM2']=round(green.area)
if custom:
    data["groundCover"]={"grassAreaM2":round(lawn.area),"sidewalkAreaM2":round(pavement.area),"sandAreaM2":round(coast.area),"pavedLotAreaM2":round(lots.area),"unknownAreaM2":round(remaining.area),"woodlandAreaM2":round(woodland.area),"shrubAreaM2":round(shrubs.area+reviewed_bed.area),"tracedGrassAreaM2":round(traced_grass.area),"tracedPathAreaM2":round(traced_paths.area),"massgis":state_cover.available,"fourBandImagery":ground_photo.rgb is not None,"stateStreetMatches":len(state_name_matches)}
from street_weathering import bake as weather_streets
if custom:
    data["groundCover"]["inferredFrontageWalkM2"]=round(inferred_walks.area)
    data["groundCover"]["approachToMappedEntranceM2"]=round(entry_walks.area)
    data["groundCover"]["inferredUnmarkedCrossings"]=len(nav_crossings)-len(marked)
    data["groundCover"]["aerialParkingMarginM2"]=round(traced_lots.area)
    data["groundCover"]["surveyAreaM2"]=survey_areas
    data["groundCover"]["worldCoverCroplandM2"]=round(fields.area)
    data["groundCover"]["sidewalkAreaFromStreetTagsM2"]=round(tagged_walks.area)
    data["groundCover"]["sidewalkAreaM2"]+=survey_areas.get("Sidewalk",0)
    data["groundCover"]["surfaceSources"]=surveys.sources
    if maryland_aerial.manifest:data["marylandAerial"]=maryland_aerial.manifest
    if (source/"southland-imagery.json").is_file():data["groundCover"]["aerialSource"]="Environment Southland RGB/NIR aerial survey 2023"
    if cape.counts:data["groundCover"]["capeSourceFeatures"]=cape.counts
if custom:
    stage(82,"Finishing curbs, drainage and street surfaces")
    from road_dressing import bake as dress_roads, cut_kerb_finishes
    from area_surveys import drainage_points
    at_surface=at_grade_roads.difference(carved_roads)
    detail_openings=unary_union([*curb_openings,vehicle_access,entry_walks]).buffer(.16)
    detail_obstacles=union_all([obstacles,water,carved_roads],grid_size=.025)
    distinct_paths=union_all([geom for (kind,_),geom in surveys.surfaces.items()
                              if kind in ("Walking Path","Bike Path","Golf Cart Path")])
    confirmed_walks=surveyed_sidewalks.intersection(survey_surfaces)
    litter_space=pavement.union(confirmed_walks).intersection(at_surface.buffer(1.70))
    litter_space=litter_space.difference(union_all([detail_openings,distinct_paths,
                                                  already.difference(survey_surfaces)],grid_size=.025))
    data["streetWeathering"]=weather_streets(PLAY,at_surface,obstacles,water,green,paths,already,
        data["streetObjects"],nodes,node_tags,group,face,litter_space=litter_space,draw_gutter=False)
    local_drains, drainage_sources = drainage_points(source,city,ORIGIN,SCALE)
    street_drainage=[]
    exposed_details=[]
    data["streetWeathering"].update(dress_roads(PLAY,at_surface,flat_concrete,kerbs,road_query,all_polys,
        concrete_aprons,detail_obstacles,detail_openings,nodes,node_tags,local_drains,ground,group,face,street_drainage,
        exposed=exposed_details))
    for finish in cut_kerb_finishes(kerb_finishes,exposed_details):
        for part in pieces(finish,"Polygon"):
            flat("Road edge finish",part,-.015,rgb("515352"),0,False)
    ramp_lines = [LineString([(c["x"]-c["reach"]*c["dx"],c["z"]-c["reach"]*c["dz"]),
                              (c["x"]+c["reach"]*c["dx"],c["z"]+c["reach"]*c["dz"])])
                  for c in data["curbCrossings"] if all(k in c for k in ("x","z","reach","dx","dz"))]
    detail_walks=union_all([pavement,*concrete_walks],grid_size=.025).intersection(curb_walks)
    data["streetWeathering"].update(bake_walk_details(PLAY,detail_walks,detail_obstacles.union(vehicle_access),
        at_surface,ramp_lines,nodes,node_tags,ground,group,face))
    data["streetWeathering"]["connectedParkingApronM2"]=round(matched_aprons.area)
    data["streetDrainage"]=street_drainage
    if drainage_sources:
        data["streetWeathering"]["municipalDrainageSources"]=drainage_sources
else:
    data["streetWeathering"]=weather_streets(PLAY,roads,obstacles,water,green,paths,already,
        data["streetObjects"],nodes,node_tags,group,face)
print("Vegetation:",data["vegetation"],flush=True)
data["landmarks"]=[] if custom and custom.get("wholeTown") else landmarks.build(ground,group,face)
finish_tiles={k[0].split()[2] for k in chunks if k[0].startswith("District finish ")}
finish_tiles.update(k[0].rpartition(FINISH_TAG)[2] for k in chunks if k[0].endswith((BROOM_SUFFIX,CAST_SUFFIX,GRAVEL_SUFFIX)))
data["finishTiles"]=sorted(finish_tiles)
# Conservative cells allow native terrain to meet the original surveyed mesh at roads and shorelines.
if custom:
    from ground_materials import bake as bake_ground_materials
    stage(83,"Preparing drivable surfaces and ground materials")
    data.update(bake_ground_materials(HX,HZ,PLAY,surface_roads,water,building_union,surveys.hard,
                                     mapped_walks,soil_with_fields,lawn,coast,transit_cut))
    from temperate_ground import finish_unclassified, humid_east, keep_finish, mapped_route_corridors
    if humid_east(ORIGIN,custom.get("countryCode","")):
        data["temperateGrassFinish"]=True
        keep=[bare_ground,basins,reviewed_bed,state_cover.hard,state_cover.bare,state_cover.wet,
              cape.shrub_beds,chesapeake.other_impervious,chesapeake.overhanging,surveys.hard,
              mapped_walks,pavement,paths,pedestrian_space,classified_frontage]
        keep.extend(p for _,tags,p in all_polys if keep_finish(tags))
        keep.extend(mapped_route_corridors(ways,nodes))
        data["groundCover"]["inferredGrassFinishM2"]=finish_unclassified(
            data,HX,HZ,remaining,ground_photo,chesapeake.ground_classes,VIEW.bounds,keep)
if water_levels:
    data["landmarkWater"]=True
    data["landmarkWaterY"]=next(iter(water_levels.values()))
data["landmarkInventory"]=landmark_inventory(xml,nodes,ways,PLAY,data["landmarks"])
if custom:
    data["clockFixtureInventory"]=[dict(feature="node/"+key,kind=civic_roof_kind(tags),positionXZ=nodes[key],
        source=civic_roof_reference("node/"+key),status="mapped fixture; building attachment unverified")
        for key,tags in sorted((k,t) for k,t in node_tags.items() if t.get("amenity")=="clock")
        if key in nodes and PLAY.covers(Point(nodes[key]))]
if custom and custom.get("countryCode")=="US" and not left_hand:
    stage(83,"Placing road signs and pedestrian controls")
    from street_infrastructure import overhead, pedestrian_controls, speed_signs
    blocked=unary_union([furniture_space.protected,building_union,water,openings])
    sign_bounds=traffic_area.buffer(-3).intersection(land)
    mapped_walk_space=unary_union([curb_walks,surveys.paths,entry_walks])
    arm_clearance=unary_union([building_union,*[deck.footprint for deck in decks.values()]])
    occupied=[*lamps,*(Point(s["x"],s["z"]) for s in data["signs"]),
              *(Point(o["x"],o["z"]) for o in data["streetObjects"] if "x" in o and "z" in o)]
    positions=overhead(controls,road_query,ways,nodes,node_tags,at_grade_roads,
                       blocked,mapped_walk_space,sign_bounds,arm_clearance,ground,occupied)
    locations=speed_signs(road_query,ways,at_grade_roads,blocked,mapped_walk_space,sign_bounds,junction_cut,positions)
    if locations:traffic_data["speedSigns"]=locations
    civic_occupied=[*positions,*(Point(row["x"],row["z"]) for row in locations)]
    civic_blocked=unary_union([blocked,*furniture_space.occupied,arm_clearance])
    data["civicTrafficFixtures"]=pedestrian_controls(
        node_tags,nodes,data["curbCrossings"],road_query,at_grade_roads,civic_blocked,
        mapped_walk_space,sign_bounds,ground,civic_occupied,group,face,nav_solids)
# Give the larger Whole City core room for facade geometry while keeping a
# bounded mesh. Prioritize continuous detail near spawn if a core is very dense.
from real_landmarks import district_mesh_budget
mesh_budget=district_mesh_budget(HX*2,HZ*2)
def chunk_bytes(entry):
    (name,x,z,coll),(vv,ii)=entry
    return len(f"{name} [{x},{z}]".encode())+11+len(vv.buffer)+ii.itemsize*len(ii)
def optional_detail(tile):
    return tile[0] in ("Upper facade bays","Natural lawn edge")
detail=[(k,v) for k,v in chunks.items() if optional_detail(k)]
size=8+sum(chunk_bytes(e) for e in chunks.items() if not optional_detail(e[0]))
# Admit the established upper windows before the optional natural finish strips.
for tile,buffers in sorted(detail,key=lambda e:(e[0][0]!="Upper facade bays",
        (e[0][1]*96+48-data["spawn"][0])**2+(e[0][2]*96+48-data["spawn"][1])**2)):
    cost=chunk_bytes((tile,buffers))
    if custom and size+cost>mesh_budget-1024*1024:
        del chunks[tile]
        continue
    size+=cost
    if tile[0]=="Upper facade bays":
        for windows,count in recovered_window_tiles[tile[1:3]]:
            windows.update(status="inferred",count=windows.get("count",0)+count,source="retained ordinary frontage joinery")
            windows.pop("reason",None)
        for key,count in window_tiles[tile[1:3]].items():
            record=architecture[key]
            record["modeledUpperWindows"]=record.get("modeledUpperWindows",0)+count
if custom and size>mesh_budget:
    raise ValueError("This district exceeds the player mesh budget. Reduce its width or depth.")
stage(84,"Writing district geometry and street data")
(RES/"TrafficRoutes.json").write_text(json.dumps(traffic_data,separators=(",",":")))
with open(RES/"District.borough","wb") as fp:
    fp.write(b"BD01"+struct.pack("<i",len(chunks)))
    for (name,x,z,coll),(verts,inds) in chunks.items():
        title=f"{name} [{x},{z}]".encode()
        fp.write(struct.pack("<H",len(title))+title+struct.pack("<?ii",coll,len(verts),len(inds)))
        fp.write(verts.buffer);fp.write(inds.tobytes())
(RES/"Streets.json").write_text(json.dumps(data,separators=(",",":")),encoding="utf-8")
# North-up locator artwork uses the exact same metres and extent as the player's position.
map_scale=min(2,4096/(2*max(HX,HZ)))
size=(round(2*HX*map_scale),round(2*HZ*map_scale))
img=Image.new("RGB",size,"#213236");draw=ImageDraw.Draw(img)
def px(coord):return (round((coord[0]+HX)*size[0]/(2*HX)),round((HZ-coord[1])*size[1]/(2*HZ)))
def map_poly(p,color):
    for poly in pieces(p.intersection(PLAY),"Polygon"):
        draw.polygon([px(v) for v in poly.exterior.coords],fill=color)
        for ring in poly.interiors:draw.polygon([px(v) for v in ring.coords],fill="#213236")
map_poly(surface_roads,"#85999a")
for _,t,ls,w,_ in road_query:
    if t.get("highway") in ("primary","secondary"):map_poly(ls.buffer(w/2).intersection(roads),"#b7bdac")
map_poly(woodland,"#3c5748");map_poly(shrubs,"#49694b")
map_poly(green,"#416454")
for (kind,_),geom in surveys.surfaces.items():
    if kind not in ("Lawn","Shrub bed","Street","Bridge or Overpass"):map_poly(geom,"#788788" if kind in ("Driveway","Parking Lot") else "#a6aaa1")
for geom in lot_pavement.groups.values():map_poly(geom.difference(roads),"#677d7d")
for canopy in cape.canopy:
    for p in pieces(canopy.intersection(PLAY),"Polygon"):
        for ring in (p.exterior,*p.interiors):draw.line([px(v) for v in ring.coords],fill="#426645",width=1)
for record in tree_locations or ():
    tx,tz=px((record["x"],record["z"]));draw.ellipse((tx-3,tz-3,tx+3,tz+3),fill="#365e39",outline="#9cae7c")
for _,park in local.parks:
    for p in pieces(park.intersection(PLAY),"Polygon"):
        draw.line([px(v) for v in p.exterior.coords],fill="#73957b",width=2)
map_poly(water,"#4b797d")
for _,_,p in buildings:map_poly(p,"#34484a")
for p in modern_buildings:map_poly(p,"#34484a")
img.save(RES/"DistrictMap.png")
print(f"{HX*2} x {HZ*2} m, {len(chunks)} mesh groups, {len(buildings)} footprints including backdrop, {len(data['roads'])} road fragments, {len(data['signs'])} posts, start {data['spawn']}")



from bake_walks import bake as bake_walks
stage(89,"Building pedestrian navigation")
if custom:
    public_green=green.intersection(unary_union([p for _,t,p in all_polys if t.get("place")=="square" or t.get("leisure")=="common" or t.get("foot")=="designated" and t.get("area")=="yes"]))
    aprons=union_all([p for (kind,_),p in surveys.surfaces.items() if kind=="Driveway"],grid_size=.025)
    along_curb=surface_roads.buffer(3).difference(surface_roads)
    apron_links=aprons.intersection(along_curb).intersection(pavement.union(surveys.paths).buffer(4))
    store_walks = [LineString(site["storeWalk"]).buffer(.84) for site in parking.get("stations", [])
                   if site.get("storeWalk")]
    walkable=union_all([pavement,surveys.paths,paths,public_green,apron_links,*spectator_lawns,*store_walks],grid_size=.025)
    if walkable.intersection(traffic_area).area<40:
        walkable=walkable.union(sidewalk.intersection(roads.buffer(1.9)).difference(building_union))
    walkable=walkable.union(entry_walks.difference(surface_roads).difference(building_union))
else:walkable=sidewalk
if not covered_walks.is_empty:walkable=walkable.union(covered_walks.difference(building_union))
if not transit_cut.is_empty:
    walkable=walkable.difference(transit_cut)
    bridge_walks.extend(transit_nav)
walk_roads = ground_road_surface(roads, on_ground, decks) if custom else roads
if custom:
    walkable = walkable.difference(water)
    if cottage_decks:
        walkable=walkable.difference(union_all([deck for deck,_,_ in cottage_decks]))
        for deck,y,posts in cottage_decks:
            clear_deck=deck.difference(union_all(posts).buffer(.10,quad_segs=2))
            for tri in constrained_delaunay_triangles(clear_deck).geoms:
                verts=[(x,y(x,z) if callable(y) else y,z) for x,z in list(orient(tri,-1).exterior.coords)[:3]]
                bridge_walks.append((verts,(0,1,2)))
bake_walks(ROOT,traffic_area,walkable,walk_roads,green,nav_solids,nav_crossings,ways,nodes,ground,frederick,source/"Walks.bytes" if custom else staged/"Walks.bytes" if staged else None,documented=bool(custom),bridge_walks=bridge_walks)
from bake_signs import bake as bake_signs
stage(92,"Preparing street sign artwork")
bake_signs(RES)


