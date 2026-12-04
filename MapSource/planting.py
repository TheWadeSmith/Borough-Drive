"""Bake mapped plants and locate crowns from measured vegetation, in district metres."""
import io
import json
import math
import random
from collections import defaultdict, Counter
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass, field
from zlib import crc32
import time
from urllib.error import HTTPError
from urllib.parse import urlencode
from urllib.request import Request, urlopen

import numpy as np
from PIL import Image
from shapely import get_coordinate_dimension, get_parts, get_precision
from shapely.geometry import MultiPolygon, Point, LineString, Polygon, box
from shapely.geometry.base import BaseGeometry
from shapely.geometry.polygon import orient
from shapely.ops import nearest_points, unary_union
from shapely.prepared import prep
from shapely.strtree import STRtree

from area_progress import activity
from mapped_ground import measured_width
from town_landscape import FLOWERING, SAPLING, STREET_CROWNS, YOUNG, tree_base, tree_blossoms, tree_form

SERVICE = "https://cicgis.org/arcgis/rest/services/LULC/chesapeakebay_landcover_20172018_v2_tif/ImageServer"
CREDIT = "2017/18 Chesapeake Bay land cover: University of Vermont Spatial Analysis Laboratory, Chesapeake Conservancy and USGS."


@dataclass(frozen=True)
class LandCover:
    grass: BaseGeometry = field(default_factory=Polygon)
    woodland: BaseGeometry = field(default_factory=Polygon)
    scrub: BaseGeometry = field(default_factory=Polygon)
    overhanging: BaseGeometry = field(default_factory=Polygon)
    other_impervious: BaseGeometry = field(default_factory=Polygon)
    ground_classes: np.ndarray | None = field(default=None, compare=False, repr=False)


def local_random(key, x, z):
    return random.Random(crc32(f"{key}/{x:.3f}/{z:.3f}".encode()))


def chesapeake_coverage(origin):
    lon,lat=origin
    return -81<lon<-74.5 and 36.6<lat<43.1


def regional_profile(origin, country=""):
    from regional_homes import region
    local=region(*origin,country)
    if local:
        return local
    return "mid atlantic" if country in ("","US") and chesapeake_coverage(origin) else None


def _local_planting_intersections(surface):
    """Limit repeated small clips to the original polygons in each query extent."""
    if (surface.geom_type!="MultiPolygon" or len(surface.geoms)<64 or
            get_precision(surface) or get_coordinate_dimension(surface)!=2 or not surface.is_valid):
        return surface.intersection
    parts=STRtree(surface.geoms)

    def intersect(window):
        if get_precision(window):
            return surface.intersection(window)
        indices=parts.query(window)
        if not len(indices):
            return Polygon()
        if len(indices)==len(parts.geometries):
            return surface.intersection(window)
        # Keep the source component order for tied nearest points.
        return MultiPolygon(parts.geometries[np.sort(indices)]).intersection(window)

    return intersect


def _woodland_clearance(blocked):
    """Avoid overlaying a district polygon when a tree inset does not touch it."""
    if (blocked.geom_type not in ("Polygon","MultiPolygon") or get_precision(blocked) or
            get_coordinate_dimension(blocked)!=2 or not blocked.is_valid):
        return lambda inset: inset.difference(blocked)
    prepared=prep(blocked)
    empty=Polygon()

    def clear(inset):
        return inset.difference(blocked if get_precision(inset) or prepared.intersects(inset) else empty)

    return clear


def _planting_edge_masks(view, blocked, woodland, mown_walks):
    """Overlap exact, independent GEOS buffers for regional vegetation."""
    def clearance():
        interior = view.difference(blocked.buffer(1.55))
        core = woodland.difference(blocked.buffer(2)) if woodland is not None else None
        return interior, core

    if mown_walks is None:
        return (*clearance(), None)

    # One helper for the broad walk offset, scoped to these masks. No placement
    # queries or mesh writes run concurrently.
    with ThreadPoolExecutor(max_workers=1) as worker:
        lawn = worker.submit(mown_walks.buffer, 6)
        interior, core = clearance()
        return interior, core, lawn.result()


def low_bed_planting(patch, seed, group, face):
    # Grow irregular patches of low leaves within the supported bed.
    if patch.is_empty:
        return 0
    rng = local_random("reviewed low planting", *seed)
    centers = patch.buffer(-.32)
    if centers.is_empty:
        return 0
    west, south, east, north = centers.bounds
    colonies = []
    count = 0
    # Leave open stretches of mulch and cluster rooted plants around uneven anchors.
    for _ in range(math.ceil(patch.area * 3)):
        x, z = rng.uniform(west, east), rng.uniform(south, north)
        if not centers.covers(Point(x, z)) or any(math.hypot(x-a, z-b) < .85 for a,b in colonies):
            continue
        colonies.append((x,z))
    for x,z in colonies:
        rng = local_random("bed leaf group", x+seed[0]*1e5, z+seed[1]*1e5)
        heading = rng.uniform(0, math.tau)
        trailing = rng.random() < .54
        for _ in range(rng.randint(6, 10)):
            offset = rng.uniform(-math.pi, math.pi)
            distance = rng.uniform(.06, .68)
            a = x + math.cos(heading + offset) * distance
            b = z + math.sin(heading + offset) * distance * .64
            if not centers.covers(Point(a,b)):
                continue
            batch = group("Planted ground cover cutout", (a,b), False)
            emit_bed_leaves(batch, a, b, heading, trailing, rng, face)
            count += 1
    return count


def groundcover_card(batch, root, ridge, tip, width, broad, tone, face):
    """Build a two-panel leaf card. The shared foliage shader draws both sides."""
    dx, dz = tip[0]-root[0], tip[2]-root[2]
    half_width = width*(1.16 if broad else 1.24)
    radius = half_width/math.hypot(dx,dz)
    sx, sz = -dz*radius, dx*radius
    points = []
    for x,y,z in (root,ridge,tip):
        points.extend(((x-sx,y,z-sz),(x+sx,y,z+sz)))
    # The 512 px atlas has separated 160 px leaves and half-texel UV insets.
    left = (296.5 if broad else 40.5)/512
    right = left+159/512
    # The material doubles V, keeping raw V at 0.5 to reduce the tree shader's sway.
    uv = [(u,v) for v in (0,.275,.5) for u in (left,right)]
    face(batch,points,uv,tone,0,[0,1,2,1,3,2,2,3,4,3,5,4])


def emit_bed_leaves(batch, x, z, heading, trailing, rng, face):
    spread = rng.uniform(.80, 1.15)
    for _ in range(rng.randint(5, 8)):
        direction = heading + rng.uniform(-2.1, 1.85)
        dx, dz = math.cos(direction), math.sin(direction)
        span = rng.uniform(.14, .23) * spread
        height = rng.uniform(.05, .14) if trailing else rng.uniform(.09, .23)
        width = rng.uniform(.052, .071) if trailing else rng.uniform(.014, .027)
        x0 = x + rng.uniform(-.032, .032)
        z0 = z + rng.uniform(-.032, .032)
        # Keep the same four-way draw as the solid leaves to preserve site and leaf positions.
        tone = rng.choice(((252,253,249),(255,255,252),(254,255,254),(249,252,247)))
        tip_height = height*rng.uniform(.35, .85)
        groundcover_card(batch,(x0,.112,z0),
                         (x0+dx*span*.55,.115+height,z0+dz*span*.55),
                         (x0+dx*span,.115+tip_height,z0+dz*span),
                         width,trailing,tone,face)


def woodland_gap_sites(fringe, established):
    """Find widely spaced clear locations in narrow, surveyed canopy strips."""
    if fringe.is_empty:
        return
    parts=[p for p in getattr(fringe,"geoms",(fringe,)) if p.geom_type=="Polygon" and p.area>=3]
    patches=STRtree(parts)
    trunks=STRtree([Point(x,z) for x,z in established])
    cells=set()
    spacing=10.0
    for patch in parts:
        x0,z0,x1,z1=patch.bounds
        cells.update((i,j) for i in range(math.floor(x0/spacing),math.ceil(x1/spacing))
                           for j in range(math.floor(z0/spacing),math.ceil(z1/spacing)))
    for i,j in sorted(cells):
        cell=box(i*spacing,j*spacing,(i+1)*spacing,(j+1)*spacing)
        sites=unary_union([cell.intersection(parts[k]) for k in patches.query(cell,predicate="intersects")])
        if sites.area<3:continue
        nearby=trunks.query(cell,predicate="dwithin",distance=9.5)
        if len(nearby):
            sites=sites.difference(unary_union([trunks.geometries[k].buffer(9.5) for k in nearby]))
        if sites.area>=3:
            yield sites.representative_point(),f"woodland-fringe/{i}/{j}"


CANOPY_ATTEMPTS = 3
CANOPY_BACKOFF = 2.0


def _canopy_labels(data, shape):
    """Decode a land-cover raster, refusing a wrong-sized or blank one."""
    try:
        with Image.open(data) as image:
            labels = np.asarray(image).copy()
    except OSError as exc:
        raise ValueError("Land-cover service returned an unreadable image") from exc
    if labels.ndim != 2 or labels.shape != shape:
        raise ValueError("Unexpected canopy grid")
    if not labels.any():
        raise ValueError("Land-cover service returned no data")
    return labels


def _download_canopy(url, shape):
    """Fetch the land-cover raster, retrying transient failures with backoff."""
    for attempt in range(CANOPY_ATTEMPTS):
        try:
            with urlopen(Request(url, headers={"User-Agent": "Borough Drive area builder"}), timeout=18) as res:
                raw = res.read()
            return raw, _canopy_labels(io.BytesIO(raw), shape)
        except (OSError, ValueError) as exc:
            client_error = isinstance(exc, HTTPError) and exc.code < 500 and exc.code != 429
            if client_error or attempt == CANOPY_ATTEMPTS - 1:
                raise
            time.sleep(CANOPY_BACKOFF * 3 ** attempt)


def survey(source, city, origin, scale, view, *, include_woody=True):
    if not chesapeake_coverage(origin):
        return LandCover()
    x0,z0,x1,z1=view.bounds
    bounds=(origin[0]+x0/scale[0],origin[1]+z0/scale[1],origin[0]+x1/scale[0],origin[1]+z1/scale[1])
    params=dict(bbox=",".join(f"{v:.9f}" for v in bounds),bboxSR=4326,imageSR=4326,
                size=f"{math.ceil((x1-x0)/2)},{math.ceil((z1-z0)/2)}",adjustAspectRatio="false",
                format="tiff",pixelType="U8",interpolation="RSP_NearestNeighbor",
                renderingRule='{"rasterFunction":"None"}',f="image")
    url=SERVICE+"/exportImage?"+urlencode(params)
    tif=source/(city+"-canopy.tif");meta=source/(city+"-canopy.json")
    shape=(math.ceil((z1-z0)/2), math.ceil((x1-x0)/2))
    try:
        labels=None
        if tif.exists() and meta.exists() and json.loads(meta.read_text()).get("url")==url:
            try:
                labels=_canopy_labels(tif,shape)
            except (OSError,ValueError):
                pass  # An unreadable or blank saved copy is fetched again, never trusted.
        if labels is None:
            raw,labels=_download_canopy(url,shape)
            tif.write_bytes(raw);meta.write_text(json.dumps(dict(url=url,credit=CREDIT)))
        rows,cols=labels.shape
        from aerial_cover import Cover
        def trace(mask):
            return Cover.contour(mask,x0,z1,(x1-x0)/cols,(z1-z0)/rows)
        grass=trace(labels==5)
        if not include_woody:
            return LandCover(grass=grass,ground_classes=labels)
        # Canopy over roads and other pavement is evidence of foliage, not ground cover.
        return LandCover(grass=grass,ground_classes=labels,woodland=trace(labels==3),scrub=trace(labels==4),
                         overhanging=trace((labels==11)|(labels==12)),other_impervious=trace(labels==8))
    except (OSError,ValueError) as exc:
        # Show details lists this; without woodland most trees are not planted.
        activity(f"Woodland data unavailable, trees reduced: {exc}")
        return LandCover()


def bark_stem(footprint,lo,hi,group,face,collision):
    """Carry metre UVs around the stem and taper the trunk above its ground flare."""
    center=footprint.centroid.coords[0]
    outline=list(orient(footprint,sign=1.).exterior.coords)[:-1]
    x,z=center
    bands=[(lo,.98),(.125,1.),(min(.60,hi*.37),.87),(hi,.76)]
    rings=[[(x+(a-x)*scale,y,z+(b-z)*scale) for a,b in outline] for y,scale in bands]
    batch=group("District finish bark",center,collision)
    u=0.
    for i,edge in enumerate(outline):
        j=(i+1)%len(outline)
        end=u+math.dist(edge,outline[j])
        for lower,upper in zip(rings,rings[1:]):
            v0,v1=lower[i][1],upper[i][1]
            face(batch,[lower[i],upper[i],upper[j],lower[j]],
                 [(u,v0),(u,v1),(end,v1),(end,v0)],(94,79,63),22,[0,1,2,0,2,3])
        u=end
    return Polygon([(a,b) for a,_,b in rings[-1]])


def bake(source,city,origin,scale,view,nodes,node_tags,ways,polygons,roads,buildings,water,green,group,face,solid,number,state=None,survey_trees=(),ground=None,locations=None,trunk_solids=None,photo=None,surface=None,street_trees=(),pedestrian_clearance=None,woodland=None,climate="",municipal_crowns=(),foundations=(),regional=False,walks=None,scrub=None,entrance_footprints=(),overhanging=None,hedge_lines=None,surveyed_canopy=None,activity_surfaces=(),reviewed_catalog=None,cape_canopy=(),motorway=None,tree_road_surface=None,*,reviewed_bed=None,progress=None,report_detail=None):
    rng=random.Random(12963)
    records=Counter()
    from reviewed_art import tree_detail, emit_branches
    reviewed_trees={}
    planting_details={}
    from surveyed_foliage import Heights
    heights=Heights(source/'vegetation-returns.npz',origin,scale)
    if report_detail:report_detail("Combining sidewalks, crossings and building entrances")
    reserved=list(entrance_footprints)
    if walks is not None:
        reserved.append(walks.buffer(.35))
    if regional and pedestrian_clearance is not None:
        reserved.append(pedestrian_clearance)
    access=unary_union(reserved)
    mapped_blockers=[roads,water,trunk_solids.buffer(.20),access]
    if not regional and pedestrian_clearance is not None:
        mapped_blockers.append(pedestrian_clearance)
    mapped_safe=prep(view.difference(unary_union(mapped_blockers)))
    clear_activity=unary_union(activity_surfaces)
    activity=prep(clear_activity)
    tree_road=prep(roads if tree_road_surface is None else tree_road_surface)
    if report_detail:report_detail("Checking planting setbacks from roads, buildings, paths and parking")
    paths=[]
    for t,refs in ways.values():
        if t.get("highway") not in ("footway","pedestrian","cycleway","path","steps"):continue
        coords=[nodes[n] for n in refs if n in nodes]
        if len(coords)>1:paths.append(LineString(coords).buffer(1.25))
    hard=[p for _,t,p in polygons if t.get("amenity")=="parking" or t.get("surface") in ("asphalt","paved","concrete","paving_stones","gravel")]
    blocked=unary_union([roads.buffer(.5),buildings.buffer(.45),water,access,clear_activity,*paths,*hard])
    clear_ground=view.difference(blocked)
    woody_setback=motorway.woody_clearance if motorway is not None else Polygon()
    woody_safe=prep(woody_setback)
    crown_setback=motorway.crown_clearance if motorway is not None else Polygon()
    crown_nearby=prep(crown_setback.buffer(7.35)) if not crown_setback.is_empty else prep(crown_setback)
    safe=prep(clear_ground)
    wooded=woodland if woodland is not None and not woodland.is_empty else None
    if report_detail:report_detail("Preparing vegetation edge clearances")
    interior_surface,woodland_core,lawn_surface=_planting_edge_masks(view,blocked,wooded,walks if regional else None)
    interior=prep(interior_surface)
    lawn_edge=prep(lawn_surface) if lawn_surface is not None else None
    beds=prep(unary_union([p for _,t,p in polygons if t.get("landuse")=="flowerbed" or t.get("garden:type")=="flower_garden"]))
    lawn=prep(green);bins=defaultdict(list)
    forest_cover=prep(woodland if woodland is not None else Polygon())

    def regional_form(site, randomizer, reason):
        if forest_cover.covers(site):
            weights=(65,12,23) if regional=="new england" else (78,12,10) if regional=="atlantic south" else (72,12,16)
            return randomizer.choices(("shade","small","conifer"),weights)[0]
        if reason in ("rowEstimates","mappedTrees","surveyTrees","censusTrees","adjustedMappedTrees","overhangEstimates"):
            return randomizer.choices(("shade","small"),(68,32))[0]
        weights=(62,32,6) if regional=="new england" else (65,33,2) if regional=="atlantic south" else (63,30,7)
        return randomizer.choices(("shade","small","conifer"),weights)[0]

    def crown(x,z,base,top,radius,layer):
        if layer.startswith("Shrub") and (woody_safe.intersects(Point(x,z)) or
                (crown_nearby.intersects(Point(x,z)) and crown_setback.dwithin(Point(x,z),radius))):
            return False
        r=local_random(layer,x,z) if regional else rng
        batch=group(layer,(x,z),False);phase=r.random()*math.tau
        rings=[]
        for t,r,twist in [(0,.39,0),(.30,1,0),(.70,.83,.2),(1,.28,.35)]:
            rings.append([(x+math.cos(phase+j*math.tau/7+twist)*r*radius,base+(top-base)*t,
                           z+math.sin(phase+j*math.tau/7+twist)*r*radius) for j in range(7)])
        for a,b in zip(rings,rings[1:]):
            for j in range(7):
                k=(j+1)%7;face(batch,[a[j],b[j],b[k],a[k]],[(0,0)]*4,(98,130,70),0,[0,1,2,0,2,3])
        face(batch,rings[-1],[(0,0)]*7,(115,145,85),0,[v for j in range(1,6) for v in (0,j+1,j)])
        return True

    def branch(start,end,radius,layer="Tree branches"):
        x,y,z=start;ex,ey,ez=end;batch=group(layer,(x,z),False)
        for i in range(5):
            a=i*math.tau/5;b=(i+1)*math.tau/5
            coords=[(cx+r*math.cos(angle),cy,cz+r*math.sin(angle)) for cx,cy,cz,r,angle in (
                (x,y,z,radius,a),(ex,ey,ez,radius*.27,a),(ex,ey,ez,radius*.27,b),(x,y,z,radius,b))]
            face(batch,coords,[(0,0),(0,1),(1,1),(1,0)],(87,77,60),22,[0,1,2,0,2,3])

    def tree(x,z,t,reason,identifier=None):
        q=Point(x,z);key=(math.floor(x/8),math.floor(z/8))
        identified=reason in ("mappedTrees","surveyTrees","censusTrees")
        if (identified and activity.covers(q)) or woody_safe.intersects(q):return
        if not (mapped_safe if identified else safe).covers(q):return
        separation=2.6 if reason=="censusTrees" else 1.1 if identified else 5.2 if reason=="canopySurveyTrees" else 7.5 if reason=="overhangEstimates" else 6.3
        for i in range(-1,2):
            for j in range(-1,2):
                if any(math.hypot(x-a,z-b)<separation for a,b in bins.get((key[0]+i,key[1]+j),())):return
        r=rng
        if regional:
            if identifier:
                r=local_random(identifier,0,0)
            else:
                r=local_random("tree",round((origin[0]+x/scale[0])*400000),round((origin[1]+z/scale[1])*400000))
        genus=next(iter((t.get("genus") or t.get("species") or t.get("taxon","")).split()),"").lower()
        leaf=t.get("leaf_type")
        form=regional_form(q,r,reason) if regional and not (leaf or genus) else "shade"
        if regional in ("new england","atlantic south") and genus in ("lagerstroemia","cornus","amelanchier","pyrus"):
            form="small"
        needle_genus=genus if regional else t.get("genus","").lower()
        needle=leaf=="needleleaved" or needle_genus in ("pinus","picea","abies","pseudotsuga","cedrus","cupressus","juniperus") or form=="conifer"
        profile = tree_form(t,genus,woodland_edge=reason=="woodlandFringeEstimates") if regional and not needle else None
        if (regional and profile is None and not (needle or genus) and
                reason in ("mappedTrees","surveyTrees","rowEstimates","adjustedMappedTrees") and
                walks is not None and walks.dwithin(q,6.5)):
            # The walk identifies a street habit, not a species. Keep all recorded
            # dimensions and assign the missing silhouette by stable local seed.
            pick=local_random("street tree habit",x,z).choices(STREET_CROWNS,(5,3,2))[0]
            profile=pick
        span=(6.5,11.4)
        if regional:
            span=(5,8) if form=="small" else (10,17) if forest_cover.covers(q) else (7.5,13)
        if profile:
            span=profile.height
        tagged_height=measured_width(t.get("height")) if regional else None
        juvenile=profile in (YOUNG,SAPLING)
        minimum=1.0 if tagged_height is not None or juvenile else 3.5
        h=max(minimum,min(23,tagged_height or number(t.get("height"),r.uniform(*span))))
        width_range=(.45,.80)
        if regional:
            width_range=(.36,.56) if needle else (.50,.78)
        if profile:
            width_range=profile.crown_ratio
        width_ratio=r.uniform(*width_range)
        tagged_crown=measured_width(t.get("diameter_crown")) if regional else None
        width=max(.65 if juvenile or h<3.5 else 1.8,min(14,tagged_crown or number(t.get("diameter_crown"),h*width_ratio)))
        if crown_nearby.intersects(q) and crown_setback.dwithin(q,width*.5+.26):return
        circumference=measured_width(t.get("circumference")) if regional else None
        stem=max(.045 if juvenile or circumference is not None else .11,
                 min(.66,(circumference or number(t.get("circumference"),h*.14))/math.tau))
        footprint=q.buffer(stem,quad_segs=2)
        if activity.intersects(footprint) or tree_road.intersects(footprint):return
        if regional and not (mapped_safe if identified else safe).covers(q.buffer(stem+.08)):return
        bins[key].append((x,z));records[reason]+=1
        base=h*(profile.crown_start if profile else .26 if needle else r.uniform(.34,.46))
        near_walk=regional and walks is not None and walks.dwithin(q,width*.55)
        overhangs_activity=clear_activity.dwithin(q,width*.70)
        needs_headroom=near_walk or overhangs_activity
        if needs_headroom:
            base=max(base,min(2.65,h*.74) if regional else 2.65)
        solid("Tree trunks",footprint,-.10,min(base+h*.28,h*.86) if regional else base+h*.28,
              (94,79,63),22,wall_layer="District finish bark" if pedestrian_clearance is not None else None)
        # Keep the central stem inside its crown even where the sidewalk raises the branch start.
        support=min(base+h*.20,h*.81) if regional else base+h*.20
        branch((x,support,z),(x,h*.91,z),stem*.72,"Tree crown supports")
        angle=r.random()*math.tau
        art=tree_detail(reviewed_catalog,genus,regional and reason=="mappedTrees" and not needle
                        and not juvenile and profile is not FLOWERING and len(reviewed_trees)<24 and base>=2.65)
        if art:
            asset_id,triangles=art
            emit_branches(group,face,x,z,base,h,width,triangles)
            reviewed_catalog.include_object(asset_id)
            reviewed_trees[identifier]=asset_id
        else:
            for j in range(profile.branches if profile else 5):
                a=angle+j*2.40
                if profile or regional and h<5:
                    # A short, measured crown has its own available branch span.
                    rise=h-base
                    start=base+rise*(.06+j*.057) if needs_headroom else base*.85+rise*j*.058
                    end=min(h*.94,base+rise*(.30+j*.081))
                else:
                    start=(base if needs_headroom else base*.75)+j*h*.047
                    end=base+h*(.18+j*.048)
                branch((x,start,z),(x+width*.29*math.cos(a),end,z+width*.29*math.sin(a)),stem*.58)
        layer="Tree canopies conifer" if needle else "Tree canopies broadleaf"
        if regional and needle:layer+=" regional"
        fine=genus in ("fraxinus","gleditsia","sorbus","betula","larix","pinus") or (not genus and int(abs(x*3+z*7))%4==0)
        if pedestrian_clearance is not None and fine:layer+=" fine"
        crown(x,z,base,h,width*.5,layer)
        if regional and (profile or identified or reason in ("rowEstimates","adjustedMappedTrees")):
            details={"heightM":round(h,2),"crownM":round(width,2)}
            if profile:
                details["plantingForm"]=profile.name
                records[profile.name]+=1
            if profile is FLOWERING:
                tree_blossoms(q,base,h,width,group,face,local_random("tree blossoms",x,z))
            if not woody_setback.dwithin(q,.85):
                base_detail=tree_base(q,stem,profile,t,safe,lawn,walks,group,face,solid)
                if base_detail:
                    details["treeBase"]=base_detail
                    records[base_detail]+=1
            if locations is not None:
                planting_details[(round(x,3),round(z,3))]=details
        return True

    tagged_nodes=sorted(node_tags.items()) if regional else node_tags.items()
    displaced=[]
    if progress:progress(81,"Placing trees and other vegetation")
    if report_detail:report_detail(f"Checking {len(tagged_nodes)} mapped and inventoried vegetation points")
    for n,t in tagged_nodes:
        if t.get("natural")!="tree" or n not in nodes:continue
        x,z=nodes[n]
        if tree(x,z,t,"mappedTrees","node/"+n):
            if locations is not None:
                identity="node/"+n
                loc=dict(x=round(x,3),z=round(z,3),source="OpenStreetMap",id=identity)
                if identity in reviewed_trees:
                    loc["catalogGeometry"]={"id":reviewed_trees[identity],"shapeEvidence":"inferred"}
                locations.append(loc)
        elif regional:
            point=Point(x,z)
            if view.covers(point) and not mapped_safe.covers(point):
                displaced.append((n,t,point))
    for q,row in street_trees:
        species=row.get("spc_latin") or ""
        tags={"species":species,"genus":next(iter(species.split()),"").lower()}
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
    if regional=="new england" and cape_canopy:
        # A mapped crown can support a trunk over independently evidenced grass.
        # Woodland already has a separate placement pass, and canopy cannot classify ground cover.
        established=STRtree([Point(*p) for sites in bins.values() for p in sites])
        for patch in sorted(cape_canopy,key=lambda p:p.bounds):
            if patch.area<7 or not lawn.intersects(patch):continue
            if woodland is not None and patch.intersection(woodland).area>.1:continue
            if len(established.query(patch,predicate="intersects")):continue
            room=patch.intersection(green).intersection(clear_ground).buffer(-.45)
            if room.area<2:continue
            site=room.representative_point()
            key=patch.representative_point()
            identifier=f"cape-canopy/{key.x:.2f}/{key.y:.2f}"
            width=min(12,2*math.sqrt(patch.area/math.pi))
            if tree(site.x,site.y,{"diameter_crown":str(width)},"capeCanopyEstimates",identifier) and locations is not None:
                locations.append(dict(x=round(site.x,3),z=round(site.y,3),id=identifier,
                                      source="Cape Cod Commission canopy polygon; trunk inferred on supported grass"))
    if regional and overhanging is not None and not overhanging.is_empty:
        # Surveyed overhang can corroborate a curbside tree displaced by dissimilar
        # survey alignments. A legal trunk site still needs separate ground evidence.
        open_cover=green if woodland is None else green.union(woodland)
        verge=clear_ground.intersection(open_cover).buffer(-.48)
        clip_verge=_local_planting_intersections(verge)
        canopy=prep(overhanging.buffer(.85))
        ground_space=prep(view.difference(unary_union([roads,water,trunk_solids])))
        for identifier,t,point in displaced:
            if not ground_space.covers(point) or not canopy.covers(point):continue
            candidates=clip_verge(point.buffer(2.6))
            if candidates.is_empty:continue
            _,site=nearest_points(point,candidates)
            if not ground_space.covers(LineString([point,site])):continue
            identity="node/"+identifier
            if tree(site.x,site.y,t,"adjustedMappedTrees",identity) and locations is not None:
                locations.append(dict(x=round(site.x,3),z=round(site.y,3),id=identity,
                                      source="OpenStreetMap and Chesapeake canopy; trunk position inferred",
                                      mappedX=round(point.x,3),mappedZ=round(point.y,3)))
        for patch in getattr(overhanging,"geoms",(overhanging,)):
            if not 9<=patch.area<=170:continue
            candidates=clip_verge(patch.buffer(1.15))
            if candidates.is_empty:continue
            _,site=nearest_points(patch.representative_point(),candidates)
            identifier=f"overhang/{site.x:.2f}/{site.y:.2f}"
            if tree(site.x,site.y,{},"overhangEstimates",identifier) and locations is not None:
                locations.append(dict(x=round(site.x,3),z=round(site.y,3),id=identifier,
                                      source="Chesapeake canopy over paving; trunk inferred on adjacent vegetation"))
    tagged_ways=sorted(ways.items()) if regional else ways.items()
    for way,(t,refs) in tagged_ways:
        hedge=t.get("barrier")=="hedge"
        if not hedge and t.get("natural")!="tree_row":continue
        coords=[nodes[n] for n in refs if n in nodes]
        if len(coords)<2:continue
        alignment=LineString(coords)
        if regional and not hedge:
            # Stable chainage even if the view clips the mapped row.
            for index,d in enumerate(np.arange(3,alignment.length,9)):
                q=alignment.interpolate(d)
                identifier=f"way/{way}/tree/{index}"
                if tree(q.x,q.y,t,"rowEstimates",identifier) and locations is not None:
                    locations.append(dict(x=round(q.x,3),z=round(q.y,3),id=identifier,source="OpenStreetMap tree row; position inferred"))
            continue
        planned_hedge=hedge and hedge_lines is not None
        if planned_hedge:
            segments,width,height=hedge_lines.get(way,((),0,0))
        else:
            cut=alignment.intersection(view).difference(blocked)
            segments=getattr(cut,"geoms",(cut,))
            width=number(t.get("width"),.85)
            height=number(t.get("height"),1.05)
        for segment in segments:
            if segment.geom_type!="LineString" or (not planned_hedge and segment.length<1):continue
            if hedge:
                h=max(.45,min(2.4,height));r=max(.25,min(1.2,width*.5))
                core=segment.buffer(r*.82,cap_style=2).difference(woody_setback)
                if not planned_hedge:
                    core=core.difference(blocked)
                for band in getattr(core,"geoms",(core,)):
                    if band.geom_type=="Polygon" and (planned_hedge or band.area>.1):
                        solid("District finish hedge",band,.14,h,(70,94,54),0,(89,116,65))
                for d in np.arange(.3,segment.length,max(.95,r*2.2)):
                    q=segment.interpolate(d)
                    if safe.covers(q.buffer(r)):crown(q.x,q.y,.18,h*.94,r*.86,"Shrub crowns")
                records["hedges"]+=1
    x0,z0,x1,z1=view.bounds
    scrub_areas=[p for _,t,p in polygons if t.get("natural")=="scrub" or t.get("landuse")=="shrubbery"]
    if regional and scrub is not None:
        scrub_areas=list(getattr(scrub,"geoms",(scrub,)))
    for poly in scrub_areas:
        patch=poly.intersection(view).difference(blocked)
        if patch.is_empty:continue
        xlo,zlo,xhi,zhi=patch.bounds
        for x in np.arange(xlo+1,xhi,4):
            for z in np.arange(zlo+1,zhi,4):
                r=local_random("scrub",x,z) if regional else rng
                a,b=x+r.uniform(-.85,.85),z+r.uniform(-.85,.85)
                radius=r.uniform(.58,.95)
                if patch.covers(Point(a,b).buffer(radius,quad_segs=3)):
                    if crown(a,b,.15,r.uniform(.72,1.30),radius,"Shrub crowns"):
                        records["shrubPatches"]+=1
    for key,edge,doors in foundations:
        a,b=edge;length=math.dist(a,b)
        if length<3:continue
        dx,dz=(b[0]-a[0])/length,(b[1]-a[1])/length
        planted=[]
        for u in np.arange(1.15,length-.8,1.9):
            if any(abs(u-door)<1.65 for door in doors):continue
            x=a[0]+dx*u+dz*1.45;z=a[1]+dz*u-dx*1.45
            r=local_random(key,x,z) if regional else rng
            if regional and r.random()<.25:continue
            radius=.48+.15*r.random();foot=Point(x,z).buffer(radius)
            if safe.covers(foot) and lawn.covers(foot):
                if crown(x,z,.16,.70+.23*r.random(),radius,"Shrub crowns foundation"):
                    records["inferredFoundationShrubs"]+=1
                    if regional:
                        pad=Point(x,z).buffer(radius+.085,quad_segs=5)
                        if safe.covers(pad) and lawn.covers(pad):
                            planted.append(pad)
        if planted:
            # Round soil edges follow the supported shrubs and never bridge a doorway gap.
            for bed in get_parts(unary_union(planted)):
                if bed.geom_type=="Polygon":
                    solid("District finish mulch",bed,.118,.146,(104,82,57),collision=False)
                    records["foundationMulchBeds"]+=1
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
                        if not crown(q.x,q.y,.15,.42,.27,"Shrub crowns bed"):continue
                        batch=group("Planted ground cover",q.coords[0],False)
                        tone=rng.choice(((185,139,177),(208,185,112),(212,203,184)))
                        for j in range(5):
                            ang=j*math.tau/5+.45
                            dx,dz=.12*math.cos(ang),.12*math.sin(ang)
                            face(batch,[(q.x+dx,.38,q.y+dz),(q.x+dx*1.5-dz*.4,.46,q.y+dz*1.5+dx*.4),(q.x+dx*1.7,.46,q.y+dz*1.7),(q.x+dx*1.5+dz*.4,.46,q.y+dz*1.5-dx*.4)],[(0,0),(0,1),(1,1),(1,0)],tone,0,[0,2,1,0,3,2,0,1,2,0,2,3])
                        records["floweringClumps"]+=1
    if report_detail:report_detail("Fitting vegetation to woodland and open ground")
    if woodland is not None and not woodland.is_empty:
        if regional:
            clear_inset=_woodland_clearance(blocked)
            for patch in getattr(woodland,"geoms",(woodland,)):
                # The regular woodland grid can skip small roadside canopy patches.
                if not 12<=patch.area<=75:continue
                viable=clear_inset(patch.buffer(-.75))
                if viable.is_empty:continue
                site=viable.representative_point()
                identifier=f"canopy/{site.x:.2f}/{site.y:.2f}"
                if tree(site.x,site.y,{},"smallCanopyEstimates",identifier) and locations is not None:
                    locations.append(dict(x=round(site.x,3),z=round(site.y,3),id=identifier,source="Mapped or surveyed canopy; trunk inferred"))
        forest=prep(woodland_core)
        left,bottom,right,top=woodland.bounds
        spacing=7.5 if regional else 9.5
        start_x=math.floor(left/spacing)*spacing if regional else left+3
        start_z=math.floor(bottom/spacing)*spacing if regional else bottom+3
        for gx in np.arange(start_x,right,spacing):
            for gz in np.arange(start_z,top,spacing):
                r=local_random("woodland",gx,gz) if regional else rng
                x,z=gx+r.uniform(-2.1,2.1),gz+r.uniform(-2.1,2.1)
                if not forest.covers(Point(x,z)):continue
                tag={"leaf_type":"needleleaved"} if climate in ("NZ","CA","NO","SE","FI") and r.random()<.26 else {}
                if tree(x,z,tag,"woodlandEstimates") and locations is not None:
                    record=dict(x=round(x,3),z=round(z,3),source="Mapped woodland or ESA WorldCover; individual tree inferred")
                    if regional:
                        record.update(id=f"woodland/{gx:.2f}/{gz:.2f}",source="Mapped or surveyed woodland; individual tree inferred")
                    locations.append(record)
        if regional and surveyed_canopy is not None and not surveyed_canopy.is_empty:
            fringe=woodland.intersection(clear_ground).buffer(-1.1).difference(woodland_core)
            fringe=fringe.intersection(surveyed_canopy)
            for site,identifier in woodland_gap_sites(fringe,[p for group in bins.values() for p in group]):
                if tree(site.x,site.y,{},"woodlandFringeEstimates",identifier) and locations is not None:
                    evidence="Mapped or local survey canopy" if regional in ("new england","atlantic south") else "Chesapeake canopy"
                    locations.append(dict(x=round(site.x,3),z=round(site.y,3),id=identifier,
                                          source=f"{evidence} on a narrow woodland fringe; trunk inferred"))
    if reviewed_bed is not None and not reviewed_bed.is_empty and photo is not None:
        # A mapped planting pocket establishes use. Imagery supports vegetation
        # extent, while the low form, spacing and individual plants are inferred.
        pocket=reviewed_bed.intersection(clear_ground)
        for canopy in (surveyed_canopy,overhanging):
            if canopy is not None and not pocket.disjoint(canopy):
                pocket=pocket.difference(canopy)
        supported=photo.lawn_growth(pocket)
        records["reviewedBedVegetationSupportM2"]=round(supported.area,1)
        records["inferredLowBedClumps"]=low_bed_planting(supported,origin,group,face)
    # Short, clustered blades only on vegetated ground. No per-blade scripts or colliders.
    if regional:
        x0,z0,x1,z1=view.bounds
    tuft_spacing=max(3.4,math.sqrt(green.area/10000))
    rough_edge=prep(unary_union([g for g in (woodland,scrub) if g is not None]).buffer(2.35)) if regional else None
    for x in np.arange(x0+1,x1,tuft_spacing):
        for z in np.arange(z0+1,z1,tuft_spacing):
            a,b=x+rng.uniform(-1.2,1.2),z+rng.uniform(-1.2,1.2);q=Point(a,b)
            if not lawn.covers(q) or not interior.covers(q):continue
            flowers=beds.covers(q);batch=group("Planted ground cover",(a,b),False)
            mown=lawn_edge is not None and lawn_edge.covers(q)
            rough=not mown and rough_edge is not None and rough_edge.covers(q)
            height_range=(.054,.109) if mown else (.17,.30) if rough else (.10,.23)
            if mown:
                records["mownEdgeTufts"]+=1
            elif rough:
                records["unmownEdgeTufts"]+=1
            for j in range(10):
                dx,dz=a+rng.uniform(-.45,.45),b+rng.uniform(-.45,.45)
                if not lawn.covers(Point(dx,dz)):continue
                angle=rng.random()*math.tau;w=rng.uniform(.015,.035);h=rng.uniform(*height_range)
                sx,sz=w*math.cos(angle),w*math.sin(angle)
                face(batch,[(dx-sx,.135,dz-sz),(dx+sx,.135,dz+sz),(dx+sz*2,.14+h,dz-sx*2)],
                     [(0,0),(1,0),(.5,1)],(103,126,63) if not flowers or j%3 else (203,178,120),0,[0,1,2,2,1,0])
            records["grassTufts"]+=1
    if locations is not None and planting_details:
        for location in locations:
            details=planting_details.get((location["x"],location["z"]))
            if details:
                location.update(details)
    return dict(records)
