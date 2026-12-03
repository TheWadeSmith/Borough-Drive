"""Reviewed cafe elevations and compatible glazing within native display bays."""
from functools import lru_cache
from pathlib import Path
import json
import math

from shapely.geometry import LineString, Point, Polygon

import opening_clearance as clearance
from commercial_donors import fixed_plate_light, emit
from street_carpentry import Elevation


@lru_cache(maxsize=1)
def evidence():
    return json.loads((Path(__file__).with_name("FacadeEvidence")/"service-cafes.json").read_text(encoding="utf-8"))


def select(key, tags, footprint, origin, scale):
    """Use the reviewed business only on its mapped, still-matching envelope."""
    profile=evidence().get(str(key))
    if (not profile or tags.get("amenity") not in ("cafe","restaurant")
            or tags.get("name","").strip().casefold().removeprefix("the ")!=profile["name"].casefold()
            or tags.get("addr:housenumber")!=profile["number"]
            or tags.get("addr:street","").casefold()!=profile["street"].casefold()
            or tags.get("building:levels") not in (None,"","1")):
        return None
    expected=Polygon([project(point,origin,scale) for point in profile["outline"]])
    if expected.hausdorff_distance(footprint)>.35:
        return None
    return profile


def project(point,origin,scale):
    return tuple((v-o)*s for v,o,s in zip(point,origin,scale))


def layout(profile,edge,doors,top,traffic,origin,scale):
    if top<2.8:
        return None
    span=math.dist(*edge)
    spec=None
    for candidate in profile["fronts"]:
        anchor=[project(p,origin,scale) for p in candidate["edge"]]
        if all(math.dist(a,b)<.22 for a,b in zip(anchor,edge)):
            spec=candidate
            break
    if spec is None:
        return None
    a,b=edge
    nx,nz=(b[1]-a[1])/span,(a[0]-b[0])/span
    apron=Polygon([a,b,(b[0]+nx*.22,b[1]+nz*.22),(a[0]+nx*.22,a[1]+nz*.22)])
    if traffic.intersects(apron) or not any(l<.055 and r>span-.055 for l,r in clearance.exposed_spans(edge)):
        return None
    role=spec["role"]
    if doors and (role!="office" or len(doors)!=1):
        return None
    head=min(2.70,top-.24)
    if role=="office":
        door=doors[0] if doors else span*spec["door"]
        if not .82<=door<=span-.82:
            return None
        left,right=(.24,door-.75) if door>span*.5 else (door+.75,span-.24)
        if not 1.8<=right-left<=4.0:
            return None
        openings=[(left,right,.69,head,"plate glass"),(door-.50,door+.50,.15,min(2.20,head),"entry")]
    elif role=="office return":
        openings=[(span*spec["from"],span*spec["to"],.69,head,"plate glass")]
    else:
        step=span/3
        openings=[(j*step+.55,(j+1)*step-.55,.13,head,"former garage door") for j in range(3)]
    if any(clearance.opening_conflict(edge,l,r,s,h,observed=True) for l,r,s,h,_ in openings):
        return None
    return role, sorted(openings)


def front(profile,edge,fitted,top,wall_color,group,face,catalog):
    """Emit only the vetted elevation. The ordinary building remains its solid shell."""
    role,openings=fitted
    kit=Elevation(edge,group,face)
    donor=fixed_plate_light(catalog)
    wall=(wall_color,77)
    wood="ivoryenamel"
    screen=((165,195,196),0)
    donor_triangles=0
    start=0.
    for l,r,sill,head,kind in openings:
        kit.block(start,l,.12,top,-.13,.18,wall)
        kit.block(l,r,.12,sill,-.13,.18,wall)
        kit.block(l,r,head,top,-.13,.18,wall)
        if kind=="plate glass":
            kit.block(l,r,sill,head,-.62,-.60,((81,89,81),0))
            kit.detail_layer="Storefront glazing"
            if donor and 1.8<=r-l<=4.0:
                donor_triangles+=emit(kit,donor,l,r,sill,head,.06,frame=wood,glass=(screen,.079))
            if not donor or not 1.8<=r-l<=4.0:
                kit.surface([(l,sill,.079),(l,head,.079),(r,head,.079),(r,sill,.079)],screen)
                for x in (l,r-.045):
                    kit.block(x,x+.045,sill,head,.08,.125,wood)
                for y in (sill,head-.045):
                    kit.block(l,r,y,y+.045,.08,.125,wood)
            kit.detail_layer="Street carpentry"
            clearance.reserve(edge,"reviewed plate glass",l,r,sill,head)
        elif kind=="entry":
            kit.block(l,r,sill,head,-.10,.005,wood)
            kit.block(l+.13,r-.13,sill+.40,head-.17,.005,.029,((93,116,118),23))
            kit.block(r-.16,r-.10,sill+.77,sill+1.04,.029,.061,"shopframe")
            clearance.reserve(edge,"reviewed entry",l,r,sill,head)
        else:
            rail="weathertrim"
            kit.block(l,r,sill,head,-.083,-.055,rail)
            step=(r-l)/4
            rise=(head-sill-.70)/3
            for i in range(4):
                for j in range(3):
                    low=sill+.54+j*rise
                    kit.block(l+i*step+.042,l+(i+1)*step-.042,low,low+rise-.042,-.054,-.028,((93,116,118),23))
            clearance.reserve(edge,"reviewed garage door",l,r,sill,head)
        start=r
    kit.block(start,kit.span,.12,top,-.13,.18,wall)
    result=dict(role=role,source=profile["source"],inventory=profile["inventory"],
                shapeEvidence="published elevation arrangement; opening dimensions inferred",
                openings=[dict(kind=k,leftM=round(l,3),rightM=round(r,3)) for l,r,_,_,k in openings])
    if donor_triangles:
        catalog.include_object(donor[0])
        result["catalogGeometry"]=dict(id=donor[0],adaptation="isolated fixed glazing without metal mullions",
                                       triangles=donor_triangles)
    return result


def restaurant_display(catalog, key, tags, footprint, signs, nodes, node_tags):
    """Use an inferred frame only within an ordinary single-tenant dining bay."""
    if (len(signs)!=1 or any(signs[0].get(k) for k in ("observedArt","mark","signStudy"))
            or signs[0].get("kind") not in ("restaurant","cafe","fast_food")):
        return None
    source=signs[0].get("sourceOsm","")
    amenity=osm_name=None
    if source==f"way/{key}":
        amenity,osm_name=tags.get("amenity"),tags.get("name")
    elif source.startswith("node/"):
        uid=source[5:]
        tenant=node_tags.get(uid,{})
        if uid in nodes and footprint.covers(Point(nodes[uid])) and (
                tenant.get("level","0") in ("","0") and tenant.get("location")!="underground"):
            amenity,osm_name=tenant.get("amenity"),tenant.get("name")
    if (amenity not in ("restaurant","cafe","fast_food") or not osm_name
            or osm_name!=signs[0].get("tenant")):
        return None
    return fixed_plate_light(catalog)


def insert_confirmed_display(kit,donor,left,right,bottom,top,frame):
    """Add an unbranded fixed-light frame to one already reserved display bay."""
    if donor is None or not 1.55<=right-left<=3.85 or not 1.30<=top-bottom<=2.50:
        return None
    # Match the stock display depth and use the game's transparent glass material.
    layer=kit.detail_layer
    kit.detail_layer="Storefront glazing"
    try:
        triangles=emit(kit,donor,left,right,bottom,top,-.095,
                       frame=frame,glass=(((165,195,196),0),-.079))
    finally:
        kit.detail_layer=layer
    if triangles:
        return dict(id=donor[0],shapeEvidence="inferred fixed-light frame in an existing dining display bay",
                    fromM=round(left,3),toM=round(right,3),triangles=triangles)
    return None
