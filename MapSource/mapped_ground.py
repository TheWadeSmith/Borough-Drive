"""Terrain-following meshes for documented pedestrian and vehicle surfaces."""
import math
import re
from struct import Struct
from survey_clip_cache import SurveyClipCache, survey_clips
from collections import defaultdict
from time import monotonic
import numpy as np
from shapely import contains_xy, get_coordinates, get_parts, union_all
from shapely.geometry import LineString,MultiLineString,Polygon
from shapely.strtree import STRtree

from town_surface_details import BROOM_SUFFIX,GRAVEL_SUFFIX,broom_projection

BROOM_KINDS={"Sidewalk","Walking Path","Driveway","Parking Lot"}
MATERIALS={"Asphalt":("5e6060",4),"Concrete":("c0bdb3",5),"Paved":("b4b0a6",118),"Brickpaver":("aea294",119),
           "Cobblestone":("89857c",12),"Gravel":("a49b87",0),"Shell":("cecab7",0),
           "Dirt":("99836b",0),"Chip and Seal":("74726b",4),"Decking":("9c8770",0),
           "Grass":("76994f",6),"Paving stones":("a7a29a",119)}
LAYERS_3D={"Sidewalk":"Sidewalks (survey)","Driveway":"Driveways","Walking Path":"Surveyed paths",
           "Bike Path":"Surveyed paths","Golf Cart Path":"Surveyed paths","Parking Lot":"Surveyed parking"}
OSM_MATERIAL={"asphalt":"Asphalt","paved":"Paved","concrete":"Concrete","concrete:plates":"Concrete",
              "concrete:broom":"Concrete","concrete:broom_finished":"Concrete",
              "brick":"Brickpaver","sett":"Cobblestone","cobblestone":"Cobblestone","wood":"Decking",
              "compacted":"Dirt","ground":"Dirt","unpaved":"Dirt","woodchips":"Dirt","boardwalk":"Decking","gravel":"Gravel","fine_gravel":"Gravel","dirt":"Dirt","earth":"Dirt","shells":"Shell",
              "grass":"Grass","grass_paver":"Paving stones","paving_stones":"Paving stones"}
SPECIFIC_PAVING={"Asphalt","Brickpaver","Cobblestone","Concrete","Paving stones"}

def broom_basis(tags):
    surface=tags.get("surface")
    if surface in ("concrete:broom","concrete:broom_finished"):
        return "mapped"
    if surface=="concrete:plates":
        return "excluded"
    if surface!="concrete":
        return None
    finish=tags.get("surface:finish") or tags.get("concrete:finish")
    if finish in ("broom","broom_finished","brushed"):
        return "mapped"
    return "excluded" if finish else "inferred"


def measured_width(value):
    m=re.fullmatch(r"\s*(\d+(?:\.\d+)?)\s*(m|ft|feet|')?\s*",value or "",re.I)
    if not m:return None
    width=float(m[1])*(.3048 if (m[2] or "m").lower()!="m" else 1)
    return width if .25<=width<=30 else None

def feature(tags):
    if tags.get("tunnel","no")!="no" or tags.get("bridge","no")!="no" or tags.get("indoor")=="yes" or tags.get("location")=="underground" or tags.get("layer","0") not in ("0","") or tags.get("level","0") not in ("0",""):return None
    h=tags.get("area:highway") or tags.get("highway")
    if h in ("construction","proposed") or tags.get("footway")=="crossing":return None
    if h=="sidewalk" or tags.get("footway")=="sidewalk":return "Sidewalk"
    if h=="service" and tags.get("service")=="driveway":return "Driveway"
    if h=="cycleway":return "Bike Path"
    if h in ("path","footway","pedestrian","steps"):return "Walking Path"
    if tags.get("amenity")=="parking" and tags.get("parking","surface")=="surface" and not tags.get("building"):return "Parking Lot"
    return None

class GroundSurfaces:
    def __init__(self,regional,county,polygons,ways,nodes,view,carriageway=None,gate_widths=None):
        self.surfaces={k:g for k,g in regional.surfaces.items() if k[0] in LAYERS_3D}
        self.sources={}
        official=union_all([regional.hard,regional.lawn,regional.streets,county.surface],grid_size=.025)
        groups=defaultdict(list)
        broom=defaultdict(list)
        for kind,mat,g in county.records:
            groups[kind,mat].append(g)
            if mat=="Concrete" and kind in BROOM_KINDS:
                broom[kind,"inferred"].append(g)
        self.sources["countyPavement"]=len(county.records)
        osm=defaultdict(list);count=0
        for _,tags,g in polygons:
            kind=feature(tags)
            if not kind or not (tags.get("area")=="yes" or tags.get("area:highway") or tags.get("type")=="multipolygon" or kind=="Parking Lot"):continue
            osm[kind,OSM_MATERIAL.get(tags.get("surface"),"Unknown")].append(g);count+=1
            basis=broom_basis(tags)
            if basis and kind in BROOM_KINDS:
                broom[kind,basis].append(g)
        from park_trails import inferred_strips
        inferred, joins = inferred_strips(ways,nodes,view,feature,measured_width,OSM_MATERIAL,gate_widths)
        self.sources["alignedPathEnds"]=joins
        for tags,refs in ways.values():
            kind=feature(tags);width=measured_width(tags.get("width"))
            if tags.get("access") in ("private","no") or tags.get("foot") in ("private","no"):continue
            if (not width and tags.get("highway")=="pedestrian" and tags.get("area")!="yes"
                    and tags.get("surface")=="paving_stones" and len(refs)>1 and all(n in nodes for n in refs)):
                strip=LineString([nodes[n] for n in refs]).buffer(2.1,cap_style=2).intersection(view)
                if not strip.is_empty:inferred["Walking Path","Paving stones"].append(strip)
                continue
            if not kind or not width or kind=="Parking Lot" or tags.get("area")=="yes" or tags.get("area:highway"):continue
            if len(refs)<2 or any(n not in nodes for n in refs):continue
            g=LineString([nodes[n] for n in refs]).buffer(width/2,cap_style=2).intersection(view)
            if g.area>.01:
                osm[kind,OSM_MATERIAL.get(tags.get("surface"),"Unknown")].append(g);count+=1
                basis=broom_basis(tags)
                if basis and kind in BROOM_KINDS:
                    broom[kind,basis].append(g)
        self.broom_evidence={key:STRtree(geoms) for key,geoms in broom.items()}
        self.sources["osmFootprintsOrMeasuredWidths"]=count
        generic=union_all(groups.get(("Sidewalk","Paved"),()),grid_size=.025)
        self.sidewalk_finishes=list(county.sidewalk_finishes)
        for k,parts in sorted(osm.items()):
            measured=union_all(parts,grid_size=.025)
            g=measured.difference(official)
            if not generic.is_empty and k[0]=="Sidewalk" and k[1] in SPECIFIC_PAVING:
                # A measured OSM footprint can supply the finish inside a
                # county outline whose material is recorded only as paved.
                finish=measured.intersection(generic)
                if finish.area:
                    self.sidewalk_finishes.append((k[1],finish,None))
            if g.area>0:groups[k].append(g)
        if inferred:
            measured=union_all([official,*[g for parts in osm.values() for g in parts]],grid_size=.025)
            occupied=measured if carriageway is None else union_all([measured,carriageway],grid_size=.025)
            metres=0
            for (kind,material),parts in sorted(inferred.items()):
                strip=union_all(parts,grid_size=.025).difference(occupied)
                if strip.area>.01:
                    groups[kind,material].append(strip)
                    metres+=strip.area
            self.sources["mappedPathsWithEstimatedWidthM2"]=round(metres)
        for k,parts in groups.items():
            self.surfaces[k]=union_all([self.surfaces.get(k,Polygon()),*parts],grid_size=.025)
        self.hard=union_all(list(self.surfaces.values()),grid_size=.025)
        self.paths=union_all([g for (k,_),g in self.surfaces.items() if k in ("Walking Path","Sidewalk","Bike Path","Golf Cart Path")],grid_size=.025)

def merge_city_trails(survey,records,roads,water,buildings,view):
    blocked=covered=None
    added=[]
    for line,record in records:
        if record.get("pedestrian_access")!="Y" or record.get("trail_status")!="EXISTING":continue
        mat="Dirt" if record.get("trail_surface")=="SOFT" else "Asphalt"
        if line.length<=0:continue
        # Suppress parallel municipal and OSM traces of the same walking corridor.
        if covered is None:covered=survey.paths.buffer(2.25)
        if line.intersection(covered).length>.8*line.length:continue
        if blocked is None:blocked=union_all([roads,water,buildings,survey.hard],grid_size=.025)
        strip=line.buffer(.83 if mat=="Dirt" else 1.18).intersection(view).difference(blocked)
        if strip.area<1:continue
        key=("Walking Path",mat)
        survey.surfaces[key]=union_all([survey.surfaces.get(key,Polygon()),strip],grid_size=.025)
        added.append(strip)
    if added:
        survey.paths=union_all([survey.paths,*added],grid_size=.025)
        survey.hard=union_all([survey.hard,*added],grid_size=.025)
        survey.sources["PhiladelphiaParkTrailM2"]=round(union_all(added).area)

# East planting area at Galleria Fountain. The city Galleria promenade plan,
# sheet 11, identifies the existing planting area and retained brick wall.
# The boundary follows the inside edges in Maryland iMAP three-inch 2025 imagery.
# https://cityoffrederick.granicus.com/MetaViewer.php?event_id=5625&meta_id=183994&view_id=12#page=11
# https://mdgeodata.md.gov/imagery/rest/services/ThreeInch/MD_ThreeInchImagery/ImageServer
GALLERIA_EAST_BED = (
    (-77.40631062, 39.41245508), (-77.40628653, 39.41246472), (-77.40625995, 39.41247501),
    (-77.40623006, 39.41248852), (-77.40620182, 39.41250267), (-77.40617192, 39.41251553),
    (-77.40613953, 39.41252775), (-77.40610548, 39.41253739), (-77.40607558, 39.41254061),
    (-77.40603986, 39.41254125), (-77.40599751, 39.41254125), (-77.40595266, 39.41254061),
    (-77.40590199, 39.41253804), (-77.40590781, 39.41251489), (-77.40591113, 39.41249752),
    (-77.40591362, 39.41248273), (-77.40591694, 39.41247244), (-77.40593605, 39.41247759),
    (-77.40595764, 39.41248402), (-77.4059809, 39.41249238), (-77.40600747, 39.41250009),
    (-77.40603405, 39.41250588), (-77.40606063, 39.41250974), (-77.40608471, 39.41250974),
    (-77.40611378, 39.41250653), (-77.40614036, 39.41250074), (-77.40616527, 39.41249302),
    (-77.40619019, 39.41248337), (-77.40621926, 39.41246923), (-77.40624667, 39.41245765),
    (-77.40627158, 39.41244736), (-77.40628819, 39.41244286), (-77.40629816, 39.41244414),
    (-77.40630563, 39.412448),
)


def galleria_planting_bed(ways, origin, scale, view):
    fountain=ways.get("437671824")
    if not fountain or fountain[0].get("amenity")!="fountain":
        return Polygon()
    return Polygon([((lon-origin[0])*scale[0], (lat-origin[1])*scale[1])
                    for lon,lat in GALLERIA_EAST_BED]).intersection(view)


def shared_lawn_edge(lawn, infill, soil, excluded, pieces):
    """Return a directed join with lawn on the left and finished soil on the right."""
    if lawn.is_empty or infill.is_empty or soil.is_empty:
        return LineString()
    # A difference can retain line fragments alongside valid polygon support.
    def polygons(surface):
        return surface if surface.geom_type in ("Polygon","MultiPolygon") else union_all(pieces(surface,"Polygon"))
    lawn,infill,soil=polygons(lawn),polygons(infill),polygons(soil)
    if lawn.is_empty or infill.is_empty or soil.is_empty:
        return LineString()
    possible=infill.boundary.intersection(soil.boundary)
    if not excluded.is_empty:
        possible=area_difference(possible,excluded)
    lines=pieces(possible,"LineString")
    if not lines:
        return LineString()
    coordinates,owners=get_coordinates(lines,return_index=True)
    continuous=owners[:-1]==owners[1:]
    a,b=coordinates[:-1][continuous],coordinates[1:][continuous]
    delta=b-a
    length=np.linalg.norm(delta,axis=1)
    valid=length>0
    a,b,delta,length=a[valid],b[valid],delta[valid],length[valid]
    middle=(a+b)*.5
    # Test the two sides within the width of a packed coordinate. Ignore ambiguous
    # edges rather than making a face visible from the high side.
    offset=delta[:,[1,0]]*[-1.,1.]*(.000002/length[:,None])
    left,right=(middle+offset).T,(middle-offset).T
    lawn_left,lawn_right=contains_xy(lawn,*left),contains_xy(lawn,*right)
    forward=lawn_left&~lawn_right&contains_xy(soil,*right)
    reverse=lawn_right&~lawn_left&contains_xy(soil,*left)
    directed=np.concatenate((np.stack((a[forward],b[forward]),axis=1),
                             np.stack((b[reverse],a[reverse]),axis=1)))
    return MultiLineString(directed.tolist())


def emit_shared_lawn_edge(join, ground, group, pieces):
    """Emit a one-sided render strip without changing terrain tops or their collision."""
    packed_xy=Struct("<2f")
    tiles={}
    for line in pieces(join,"LineString"):
        for a,b in zip(line.coords,list(line.coords)[1:]):
            if a==b:
                continue
            dx,dz=b[0]-a[0],b[1]-a[1]
            for patch in ground.patches(LineString((a,b))):
                for cut in pieces(patch,"LineString"):
                    u,v=cut.coords[0],cut.coords[-1]
                    if (v[0]-u[0])*dx+(v[1]-u[1])*dz<0:
                        u,v=v,u
                    packed_u=packed_xy.pack(*u)
                    packed_v=packed_xy.pack(*v)
                    if packed_u==packed_v:
                        continue
                    centre=((u[0]+v[0])*.5,(u[1]+v[1])*.5)
                    tile=(math.floor(centre[0]/96),math.floor(centre[1]/96))
                    if tile not in tiles:
                        tiles[tile]=(*group("Natural lawn edge",centre,False),{},set())
                    vertices,indices,columns,seen=tiles[tile]
                    edge=(packed_u,packed_v)
                    if edge in seen:
                        continue
                    seen.add(edge)
                    for key,p in ((packed_u,u),(packed_v,v)):
                        if key not in columns:
                            x,z=p
                            h=ground.height(x,z)
                            columns[key]=len(vertices)
                            vertices.append((x,h+.120,z,x,z,118,153,79,6))
                            vertices.append((x,h+.114,z,x,z,118,153,79,6))
                    top_a,top_b=columns[packed_u],columns[packed_v]
                    indices.extend((top_a,top_b,top_b+1,top_a,top_b+1,top_a+1))


# The existing gray apron and brick walk meet on this curve in Maryland
# iMAP 2025 three-inch imagery. The city plan (sheet 11) confirms the two
# finishes. Only repair the surveyed interval, close to the observed join.
GALLERIA_APRON_JOIN = (
    (-77.406401145, 39.412464081), (-77.406379552, 39.412467296),
    (-77.406334703, 39.412476943), (-77.406313109, 39.412487232),
    (-77.406290684, 39.412499451), (-77.406272413, 39.412511027),
    (-77.406259955, 39.412521959), (-77.406248327, 39.412533535),
    (-77.406233378, 39.412546397), (-77.406224242, 39.412560545),
    (-77.406220920, 39.412575979),
)


def galleria_apron_join(ways, origin, scale, remaining, protected):
    """Finish exposed ground immediately beside the documented paving join."""
    fountain = ways.get("437671824")
    if not fountain or fountain[0].get("amenity") != "fountain":
        return Polygon(), Polygon()
    edge = LineString([((lon-origin[0])*scale[0], (lat-origin[1])*scale[1])
                       for lon,lat in GALLERIA_APRON_JOIN])
    exposed = area_intersection(remaining,edge.buffer(1.20, cap_style="flat")).buffer(0)
    for mask in protected:
        if not exposed.disjoint(mask):
            exposed = exposed.difference(mask)
    # Looking along the trace from west to east, gray pavers are on the
    # left and the red brick walk is on the right.
    gray = exposed.intersection(edge.buffer(1.20, single_sided=True))
    brick = area_difference(exposed.intersection(edge.buffer(-1.20, single_sided=True)),gray)
    return gray, brick


def area_intersection(left, right):
    # GEOS can reject an empty operand paired with a mixed collection.
    return Polygon() if left.is_empty or right.is_empty else left.intersection(right)


def area_difference(surface, mask):
    if surface.is_empty:
        return surface
    return surface.difference(mask)


def clip_walk_pavement(pavement, walks, buildings, surveyed):
    if pavement.is_empty or walks.area<=0:
        return Polygon()
    clipped=area_intersection(pavement,walks)
    return area_difference(area_difference(clipped,buildings),surveyed)


def protected_surfaces(ground_masks, lawn_masks, water, pieces):
    """Build the shared ground exclusion and the additional lawn exclusion."""
    ground=union_all(pieces(union_all(ground_masks),"Polygon"),grid_size=.025)
    lawn=union_all([ground,*lawn_masks,water.buffer(.22)],grid_size=.025)
    return ground,lawn


def lawn_margins(remaining, public_open, surveyed_grass, protected, cover):
    """Classify credible low vegetation without enlarging a remotely sensed footprint."""
    if remaining.is_empty or cover.rgb is None or (public_open.is_empty and surveyed_grass.is_empty):
        return Polygon()
    scope=union_all([public_open,surveyed_grass.buffer(.85)],grid_size=.025)
    # Park boundaries can follow a path through a continuous lawn. Require both
    # a nearby surveyed grass edge and current four-band plant returns beyond it.
    if not public_open.is_empty and not surveyed_grass.is_empty:
        fringe=area_intersection(remaining,public_open.buffer(10))
        if not fringe.is_empty:
            seed=surveyed_grass.intersection(fringe.envelope.buffer(8))
            scope=union_all([scope,area_intersection(fringe,seed.buffer(8))],grid_size=.025)
    eligible=area_difference(area_intersection(remaining,scope),protected)
    return cover.lawn_growth(eligible)


def connected_lawn_margins(remaining, lawn, surveyed_grass, protected, cover):
    """Extend an existing lawn only where current vegetation continues its edge."""
    if cover.nir is None or any(g.is_empty for g in (remaining,lawn,surveyed_grass)):
        return Polygon()
    fringe=area_intersection(remaining,surveyed_grass.buffer(1.8))
    fringe=area_difference(area_intersection(fringe,lawn.buffer(.8)),union_all([protected,lawn]))
    traced=cover.lawn_growth(fringe)
    if traced.is_empty:
        return Polygon()
    edge=lawn.buffer(.10)
    return union_all([part for part in get_parts(traced)
        if part.geom_type=="Polygon" and part.area>.15 and part.boundary.intersection(edge).length>=.30])


def fountain_apron(remaining, public_open, basins, impervious, protected, cover):
    """Recover exposed hardscape beside mapped park basins using survey and imagery."""
    if cover.rgb is None or cover.nir is None or public_open.is_empty or remaining.is_empty:
        return Polygon()
    corridor=area_intersection(basins.buffer(10),public_open)
    corridor=area_intersection(corridor,remaining)
    evidence=area_difference(area_intersection(corridor,impervious),protected)
    sampled=cover.path_surface(evidence,verify_mineral=True)
    return area_intersection(sampled,evidence)


def fountain_apron_fringe(remaining, apron, public_open, basins, impervious, water, protected, cover):
    """Reassign thin, corroborated hardscape along existing basin aprons."""
    if cover.nir is None or any(g.is_empty for g in (apron, remaining, public_open, impervious)):
        return Polygon()

    def polygon_support(shape):
        # Overlay contacts can leave lines and points beside true surface area.
        return shape if shape.geom_type in ("Polygon", "MultiPolygon") else shape.buffer(0)

    apron, impervious, water = map(polygon_support, (apron, impervious, water))
    if apron.is_empty or impervious.is_empty:
        return Polygon()
    # Tie candidates to already emitted apron paving beside a basin or bank.
    reach = .60
    margin = apron.buffer(reach)
    bank_reach = .50
    sites = polygon_support(basins).buffer(reach)
    if not water.is_empty:
        shore = polygon_support(water.intersection(margin.envelope.buffer(bank_reach)))
        if not shore.is_empty:
            sites = sites.union(shore.buffer(bank_reach))
    if sites.is_empty:
        return Polygon()
    edge = polygon_support(margin.intersection(sites))
    if edge.is_empty:
        return Polygon()
    # The older two-metre classification is vectorized from cell centers.
    # Allow a quarter metre at its edge, within the narrow recent survey window.
    survey = polygon_support(impervious.intersection(edge.envelope.buffer(.26)))
    if survey.is_empty:
        return Polygon()
    exposed = polygon_support(remaining)
    for support in (edge, polygon_support(public_open), survey.buffer(.25)):
        if exposed.is_empty or support.is_empty:
            return Polygon()
        exposed = polygon_support(exposed.intersection(support))
    for mask in (water,*protected):
        mask = polygon_support(mask)
        if not mask.is_empty and not exposed.disjoint(mask):
            exposed = polygon_support(exposed.difference(mask))
    if exposed.is_empty:
        return Polygon()
    # Query neighbouring NAIP cells for subpixel strips and clip back to the eligible area.
    sample = polygon_support(cover.path_surface(exposed.buffer(.72 * max(cover.dx,cover.dz)), verify_mineral=True))
    if sample.is_empty:
        return Polygon()
    return polygon_support(exposed.intersection(sample))


def frontage_hardscape(remaining, measured_walk, impervious, cover):
    """Finish corroborated hard margins without tagging them as sidewalk or a specific paving material."""
    if remaining.is_empty or measured_walk.is_empty or impervious.is_empty or cover.rgb is None:
        return Polygon()
    margin=area_intersection(area_intersection(remaining,measured_walk.buffer(1.30)),impervious)
    if margin.is_empty:
        return Polygon()
    # Require a mineral return in four-band coverage. RGB alone can turn a shaded
    # verge beside a paved walk into concrete. Retain RGB tracing for RGB-only maps.
    sampled=cover.path_surface(margin.buffer(.72),max_spacing=2.5,verify_mineral=cover.nir is not None)
    return area_intersection(margin,sampled)


def select_broom_basis(evidence,kind,slab):
    """Retain known alternative finishes. Unknown surface material never reaches this selection."""
    explicit=evidence.get((kind,"mapped"))
    if explicit is not None:
        matches=explicit.query(slab,predicate="intersects")
        if len(matches) and slab.intersection(union_all(explicit.geometries[matches])).area >= .90*slab.area:
            return "mapped"
    excluded=evidence.get((kind,"excluded"))
    if excluded is not None:
        matches=excluded.query(slab,predicate="intersects")
        if len(matches) and slab.intersection(union_all(excluded.geometries[matches])).area > .01:
            return None
    measured=evidence.get((kind,"inferred"))
    if measured is not None:
        matches=measured.query(slab,predicate="intersects")
        if len(matches) and slab.intersection(union_all(measured.geometries[matches])).area >= .90*slab.area:
            return "inferred"
    return None


def _pavement_finishes(kind, material, slabs, finishes, pieces):
    if kind!="Sidewalk" or material!="Paved" or not finishes:
        yield from ((material,slab,None) for slab in slabs)
        return
    for slab in slabs:
        for finish, footprint, tint in finishes:
            if slab.disjoint(footprint):continue
            patch=slab.intersection(footprint)
            for part in pieces(patch,"Polygon"):
                yield finish,part,tint
            slab=slab.difference(patch)
        for part in pieces(slab,"Polygon"):
            yield material,part,None


def draw_surfaces(survey,land,roads,buildings,flat,pieces,rgb,photo=None,reviewed_parking_asphalt=None,*,concrete_aprons=None,connected_aprons=None,concrete_walks=None,broom=False,progress=None,driveway_joins=None):
    drawn=Polygon();areas=defaultdict(float)
    broom_areas=defaultdict(float)
    if survey.hard.is_empty:return drawn,{}
    last_progress=monotonic() if progress else 0.
    kinds=("Sidewalk","Walking Path","Bike Path","Golf Cart Path","Driveway","Parking Lot")
    ordered=[key for kind in kinds for key in sorted(survey.surfaces,key=lambda key:(key[1] not in MATERIALS,key[1]=="Paved",key)) if key[0]==kind]
    plan=SurveyClipCache(land,roads,buildings,survey.surfaces,ordered,enabled=concrete_aprons is not None)
    if progress and plan.hit is not None:
        progress("Reusing exact surveyed paving clips")
    parking_asphalt=union_all([g for g in (reviewed_parking_asphalt,connected_aprons)
                               if g is not None and not g.is_empty])
    for (kind,material),surface,parts,drawn in survey_clips(
            survey.surfaces,ordered,land,roads,buildings,plan,threaded=concrete_aprons is not None):
        if not parts:continue
        if concrete_aprons is not None and material=="Concrete" and kind in ("Driveway","Parking Lot"):
            ordinary=driveway_joins.ordinary_area(surface,pieces) if driveway_joins and kind=="Driveway" else surface
            if not ordinary.is_empty:
                concrete_aprons.append((ordinary,.12))
        if concrete_walks is not None and material=="Concrete" and kind=="Sidewalk":
            concrete_walks.append(surface)
        shown=parts
        if kind=="Parking Lot" and material=="Unknown" and not parking_asphalt.is_empty:
            seen=surface.intersection(parking_asphalt)
            if not seen.is_empty:
                asphalt_tone,asphalt_mode=MATERIALS["Asphalt"]
                for p in pieces(seen,"Polygon"):
                    flat(LAYERS_3D[kind],p,.12,rgb(asphalt_tone),asphalt_mode,True)
                shown=pieces(surface.difference(seen),"Polygon")
        grade_driveway=driveway_joins.draw if driveway_joins and kind=="Driveway" else None
        for finish,p,tint in _pavement_finishes(kind,material,shown,survey.sidewalk_finishes,pieces):
            tone,mode=MATERIALS.get(finish,("9d9b92",0))
            if tint is not None:tone=tint
            if kind=="Parking Lot" and finish=="Gravel":
                # Bind the documented finish without changing the parking layer or slab.
                flat(LAYERS_3D[kind]+GRAVEL_SUFFIX,p,.12,rgb(tone),mode,True)
                continue
            if broom and finish=="Concrete" and kind in BROOM_KINDS:
                uv=broom_projection(p)
                basis=select_broom_basis(survey.broom_evidence,kind,p) if uv else None
                if basis:
                    if grade_driveway:
                        grade_driveway(flat,pieces,LAYERS_3D[kind]+BROOM_SUFFIX,p,rgb(tone),mode,uv_axes=uv)
                    else:
                        flat(LAYERS_3D[kind]+BROOM_SUFFIX,p,.12,rgb(tone),mode,True,uv_axes=uv)
                    broom_areas[basis]+=p.area
                    continue
            observed=photo.surface_color(p) if tint is None and photo is not None and finish in ("Brickpaver","Gravel","Shell","Dirt") else None
            layer=("District finish "+{"Gravel":"gravel","Dirt":"earth","Decking":"boardwalk"}[finish]) if finish in ("Gravel","Dirt","Decking") and kind=="Walking Path" else LAYERS_3D[kind]
            if grade_driveway:
                grade_driveway(flat,pieces,layer,p,observed or rgb(tone),mode)
            else:
                flat(layer,p,.12,observed or rgb(tone),mode,True)
        areas[kind]+=sum(p.area for p in parts)
        if progress:
            now=monotonic()
            if now-last_progress>=10.:
                progress(f"Finished surveyed {kind.lower()} pass · {material.lower()}")
                last_progress=now
    if broom_areas:
        survey.sources["broomFinishM2"]={key:round(value,1) for key,value in sorted(broom_areas.items())}
    return plan.finish(drawn),{key:round(value) for key,value in areas.items()}
