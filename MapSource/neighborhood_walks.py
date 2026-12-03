"""Build pedestrian surfaces from road-side tags, nearby frontages and public entrances."""
from collections import defaultdict
import math
import re
from shapely import union_all
from shapely.geometry import LineString,Point,Polygon
from shapely.ops import nearest_points, linemerge
from shapely.strtree import STRtree

def slow_town_street(tags):
    if tags.get("highway") != "primary" or not tags.get("name"):
        return False
    if tags.get("motorroad") == "yes" or tags.get("access") in ("private", "no") or tags.get("foot") in ("no", "private"):
        return False
    posted = re.fullmatch(r"(\d+(?:\.\d+)?)\s*(mph|km/h|kmh)?", tags.get("maxspeed", "").strip().lower())
    if not posted:
        return False
    speed = float(posted[1]) * (1.609344 if posted[2] == "mph" else 1)
    return 0 < speed <= 50


def street_walks(roads,carriageway,surveyed,buildings,water,bounds):
    recorded=[];estimated=[]
    shells=list(getattr(buildings,"geoms",[buildings]))
    tree=STRtree(shells)
    for _,tags,line,width,_ in roads:
        if tags.get("bridge","no")!="no" or tags.get("layer","0")!="0" or tags.get("tunnel","no")!="no":continue
        both=tags.get("sidewalk:both",tags.get("sidewalk",""))
        for side,sign in (("left",1),("right",-1)):
            which=tags.get("sidewalk:"+side,both)
            if which not in ("yes","both",side,""):continue
            edge=line.offset_curve(sign*width*.5)
            if edge.is_empty:continue
            strip=edge.buffer(1.85,cap_style="square")
            if which:recorded.append(strip);continue
            if not tags.get("name") or (tags.get("highway") not in ("residential","unclassified","tertiary","secondary","living_street") and not slow_town_street(tags)):continue
            if tags.get("foot") in ("no","private") or tags.get("access") in ("no","private"):continue
            reach=38 if slow_town_street(tags) else 25
            near=tree.query(edge,predicate="dwithin",distance=reach)
            if len(near)<2:continue
            # Limit the estimate to built frontages. Mapped paths across even a
            # narrow verge have priority over a guessed walk at the curb.
            frontage=union_all([shells[i].buffer(reach) for i in near]).buffer(7).buffer(-7)
            estimated.append(strip.intersection(frontage))
    occupied=union_all([carriageway,buildings,water,surveyed],grid_size=.025)
    tagged=union_all(recorded).intersection(bounds).difference(occupied)
    inferred=union_all(estimated).intersection(bounds).difference(occupied.union(surveyed.buffer(3)).union(tagged))
    return tagged,inferred

def imagery_walk_corridors(ways, nodes, surveyed_frontage):
    """Trace aerial pavement only on unmapped stretches of a pedestrian alignment."""
    # Regional inventories often give us one district-wide MultiPolygon.
    # Index each slab so a footway only buffers the nearby measured geometry.
    polygons=[_polygonal_area(geometry) for geometry in surveyed_frontage]
    slabs=[slab for geometry in polygons if not geometry.is_empty
           for slab in getattr(geometry,"geoms",(geometry,))]
    measured=STRtree(slabs)
    corridors=[]
    for tags,refs in ways.values():
        if tags.get("highway") not in ("footway","path","pedestrian") or tags.get("footway")=="crossing":
            continue
        if (tags.get("area")=="yes" or tags.get("tunnel")=="yes" or tags.get("indoor")=="yes"
                or tags.get("bridge")=="yes" or tags.get("level","0")!="0"):
            continue
        points=[nodes[ref] for ref in refs if ref in nodes]
        if len(points)<2:
            continue
        line=LineString(points)
        if tags.get("footway")=="sidewalk":
            # Keep the footprint (and its setbacks) along measured runs. A
            # missing span elsewhere must not reopen the whole line for tracing.
            support=measured.query(line,predicate="dwithin",distance=.35)
            if len(support):
                covered=union_all(measured.geometries[support]).buffer(.35)
                missing=line.difference(covered)
                for part in getattr(missing,"geoms",(missing,)):
                    if part.geom_type=="LineString" and part.length>.30:
                        corridors.append(part.buffer(2.2,cap_style="flat"))
                continue
        corridors.append(line.buffer(2.2,cap_style="flat"))
    return corridors


def _polygonal_area(geometry):
    if geometry.geom_type in ("Polygon", "MultiPolygon"):
        return geometry
    if geometry.geom_type != "GeometryCollection":
        return Polygon()
    # Overlay operations can retain lines and points alongside filled surfaces.
    # A GeometryCollection has no boundary in Shapely, even when it has area.
    return union_all([_polygonal_area(part) for part in geometry.geoms])


def surveyed_walk_recesses(road, surveyed_walks):
    """Preserve small curbside cutouts inside individual surveyed slabs."""
    if road.is_empty:
        return Polygon()
    recesses=[]
    for surveyed in surveyed_walks:
        footprint=_polygonal_area(surveyed)
        if footprint.is_empty:
            continue
        for slab in getattr(footprint,"geoms",(footprint,)):
            # Comparing individual slabs keeps gaps between different surveyed
            # segments eligible for continuity repair.
            cutouts=_polygonal_area(slab.convex_hull.difference(slab))
            for cutout in getattr(cutouts,"geoms",(cutouts,)):
                if not .35<=cutout.area<=8:
                    continue
                # Disregard narrow survey-registration slivers at the mouth.
                core=cutout.buffer(-.12)
                if core.is_empty or core.area<.22:
                    continue
                x0,z0,x1,z1=core.bounds
                if max(x1-x0,z1-z0)<=3.2 and cutout.distance(road)<=.40:
                    recesses.append(cutout)
    return union_all(recesses,grid_size=.025) if recesses else Polygon()


def sidewalk_seams(road, sidewalks, available):
    """Join short breaks in established curbside walks on unclassified ground."""
    if road.is_empty or sidewalks.is_empty or available.is_empty:
        return Polygon()
    near_road=road.buffer(2.25)
    # Avoid buffering every off-street path and trace in a whole district.
    support=sidewalks.intersection(near_road)
    if support.is_empty:
        return Polygon()
    closed=support.buffer(.55).buffer(-.55)
    cracks=closed.difference(support)
    # Bring narrow road-facing shoulders back to the mapped carriageway edge.
    # Stay inside the normal modeled curbside walk reach (1.85 m).
    shoulder=support.buffer(1.8)
    road_edge=road.boundary.intersection(shoulder)
    overlaps=road_edge.buffer(1.8,cap_style="flat").intersection(shoulder)
    joined=union_all([cracks,overlaps],grid_size=.025).intersection(available).difference(road)
    return _polygonal_area(joined)


def curb_edges(road, sidewalks, crossings, vehicle_access, bounds):
    """Street-facing sidewalk edges with mapped crossing and driveway openings."""
    road = _polygonal_area(road)
    sidewalks = _polygonal_area(sidewalks)
    if road.is_empty or sidewalks.is_empty:
        return []
    contact = road.boundary.intersection(sidewalks.buffer(.13)).intersection(bounds)
    openings = union_all([*crossings, vehicle_access], grid_size=.025).buffer(.20)
    contact = contact.difference(openings)
    lines = [part for part in getattr(contact, "geoms", (contact,))
             if part.geom_type == "LineString" and part.length > .01]
    if not lines:
        return []
    merged = linemerge(lines)
    return [line for line in getattr(merged, "geoms", (merged,)) if line.length >= .7]


def surface_entrance(tags):
    return (tags.get("entrance") not in (None,"no","garage")
            and tags.get("door") not in ("garage","overhead","roll-up","rolling_shutter")
            and tags.get("barrier")!="garage_door"
            and tags.get("level","0") in ("","0") and tags.get("location")!="underground")


def entrance_links(nodes,tags,walks,buildings,roads,water,ground=None):
    if walks.is_empty:return Polygon()
    links=[]
    for node,t in tags.items():
        if not surface_entrance(t) or t.get("entrance") not in ("yes","main","shop") or t.get("access") in ("no","private"):continue
        door=Point(nodes[node])
        if not .3<walks.distance(door)<14:continue
        at=nearest_points(door,walks)[1]
        line=LineString([door,at])
        pad=line.buffer(.85,cap_style="square")
        if line.intersection(buildings).length>.45 or pad.intersects(water) or pad.intersects(roads):continue
        if ground is not None:
            run=line.length
            dx,dz=(at.x-door.x)/run,(at.y-door.y)/run
            count=max(1,math.ceil(run/.35))
            step=run/count
            grades=[[ground(door.x+dx*i*step+dz*u,door.y+dz*i*step-dx*u)
                     for u in (-.60,0,.60)] for i in range(count+1)]
            if (any(abs(a-b)>.32*step for row,nxt in zip(grades,grades[1:]) for a,b in zip(row,nxt)) or
                    any(abs(a-b)>.16*.60 for row in grades for a,b in zip(row,row[1:]))):
                continue
        links.append(pad)
    return union_all(links,grid_size=.025).difference(buildings)

def corner_crossings(roads,ways,nodes,walks,existing):
    arms=defaultdict(dict)
    for key,t,_,width,_ in roads:
        if t.get("highway") in ("service","primary","primary_link","secondary_link") or t.get("layer","0")!="0" or t.get("bridge","no")!="no" or t.get("tunnel","no")!="no":continue
        refs=ways[key][1]
        for a,b in zip(refs,refs[1:]):
            if a in nodes and b in nodes:
                arms[a][b]=width;arms[b][a]=width
    known=union_all(existing)
    for node,edges in arms.items():
        if len(edges)<3:continue
        x,z=nodes[node]
        for other,width in edges.items():
            dx,dz=nodes[other][0]-x,nodes[other][1]-z
            length=math.hypot(dx,dz);setback=max(edges.values())*.5+2
            if length<setback+2 or width>13:continue
            dx/=length;dz/=length;cx=x+dx*setback;cz=z+dz*setback
            if not known.is_empty and known.distance(Point(cx,cz))<10:continue
            reach=width*.5+2.2
            a=Point(cx+dz*reach,cz-dx*reach);b=Point(cx-dz*reach,cz+dx*reach)
            if max(a.distance(walks),b.distance(walks))>1.6:continue
            yield LineString([a,b]).buffer(1.15,cap_style="square"),dict(x=round(cx,3),z=round(cz,3),dx=round(dz,5),dz=round(-dx,5),reach=round(reach+1,2))
