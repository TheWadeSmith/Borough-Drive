
"""Measured-proportion restaurant façades bound to a mapped tenant and exposed wall."""
import json
import math
from functools import lru_cache
from pathlib import Path

from shapely.geometry import LineString, Point
from street_carpentry import Elevation
from survey_joinery import opening, upper
import opening_clearance as clearance


@lru_cache(maxsize=1)
def evidence():
    path = Path(__file__).with_name("FacadeEvidence") / "restaurant-fronts.json"
    return json.loads(path.read_text(encoding="utf8"))


def match(key, edge, footprint, node_tags, nodes, origin, scale, signs, doors, traffic, top, floors):
    """Reject changed tenants, moved façades and conflicting measured portals."""
    record = evidence().get(str(key))
    if not record or floors not in (0, record["levels"]):
        return None
    tenant = record["tenantNode"]
    mapped = node_tags.get(tenant, {})
    if (tenant not in nodes or mapped.get("name") != record["tenantName"]
            or mapped.get("amenity") not in ("restaurant", "cafe", "fast_food")
            or mapped.get("level", "0") not in ("0", "") or mapped.get("location") == "underground"
            or not footprint.covers(Point(nodes[tenant]))):
        return None
    if (len(signs) != 1 or signs[0].get("sourceOsm") != f"node/{tenant}"
            or any(signs[0].get(k) for k in ("observedArt", "signStudy", "mark"))):
        return None
    anchor = [tuple((p[i] - origin[i]) * scale[i] for i in range(2)) for p in record["edge"]]
    direct = all(math.dist(a, b) <= .30 for a, b in zip(anchor, edge))
    reverse = all(math.dist(a, b) <= .30 for a, b in zip(anchor[::-1], edge))
    if not (direct or reverse) or top < record["minimumEave"]:
        return None
    wall = LineString(edge)
    # The projected band and backing stay inside the pedestrian-side façade envelope.
    if traffic.intersects(wall.buffer(.55, cap_style="flat")):
        return None
    widths = record["openings"]
    if reverse and not direct:
        widths = [[1-r, 1-l, kind, lights] for l, r, kind, lights in reversed(widths)]
    portals = [(l * wall.length, r * wall.length) for l, r, kind, _ in widths if kind in ("entry", "door")]
    if any(not any(l-.28 <= u <= r+.28 for l, r in portals) for u in doors):
        return None
    left,right = record["nameBand"]
    name_band = (left,right) if direct else (1-right,1-left)
    return record,widths,name_band


def plaque_mount(openings, posts, span, ground, wall_depth):
    """Pick an exposed piece of a built pier immediately beside an entry."""
    options=[]
    for i,(left,right,kind,_) in enumerate(openings):
        if kind!="entry":continue
        previous=openings[i-1][1]*span if i else 0
        following=openings[i+1][0]*span if i+1<len(openings) else span
        for edge,lo,hi in ((left*span,previous,left*span),(right*span,right*span,following)):
            areas=[(lo,hi)]
            for post in posts:
                # Inset from each projecting vertical trim and from the aperture.
                areas=[piece for a,b in areas for piece in
                       ((a,min(b,post-.06)),(max(a,post+.06),b)) if piece[1]>piece[0]]
            for a,b in areas:
                width=min(.48,b-a-.05)
                if width<.26:continue
                inset=width/2+.025
                along=min(b-inset,max(a+inset,edge))
                options.append((width,-abs(along-edge),along,(left+right)*span/2))
    if not options:return None
    width,_,along,door=max(options)
    return {"alongM":along,"widthM":width,"depthM":wall_depth+.012,"worldY":ground+1.62,"doorM":door}


def front(group, face, edge, top, ground, sign, fitted, catalog=None):
    record, widths, name_band = fitted
    kit = Elevation(edge, group, face)
    span = kit.span
    wall = record["wall"]
    wall_depth = .19
    frame = tuple(record["frameRGB"]),0
    kit.collision = True
    kit.closed_blocks = True
    # Solid brick returns and piers surround the individually recessed openings.
    prev = 0
    for left,right,kind,lights in widths:
        l,r = left*span,right*span
        u,half = (l+r)/2,(r-l)/2
        kit.block(prev,l,.10,3.68,-.035,wall_depth,wall)
        sill = .13 if kind in ("entry","door") else .53
        head = 2.75 if kind == "entry" else 2.74 if kind == "display" else 2.49
        recess = -.26 if kind == "entry" else -.11 if kind == "door" else .02
        kit.block(l,r,.10,sill,-.035,.19,wall)
        clearance.reserve(edge, "restaurant "+kind, l, r, sill, head)
        if kind in ("entry","door"):
            rise = min(.23,half*.50) if kind=="door" and record.get("archedSideDoor") else 0
            opening(kit,u,half,sill,head-rise,rise,2.85,recess,.19,wall,frame,door=True)
        else:
            # Shallow backing, sills and fine subdivisions behind the forward trim.
            kit.block(l,r,sill,head,recess-.26,recess-.23,((58,51,46),0))
            opening(kit,u,half,sill,head,0,2.85,recess,.19,wall,frame,lights=lights)
            for frac in record.get("displayRails",[]):
                h = sill+(head-sill)*frac
                kit.block(l,r,h,h+.031,recess+.015,.10,frame)
        kit.block(l,r,2.85,3.68,-.035,.19,wall)
        prev=r
    kit.block(prev,span,.10,3.68,-.035,wall_depth,wall)

    l,r = [x*span for x in name_band]
    kit.block(l,r,2.86,3.43,.18,.225,frame)
    kit.block(l,r,3.43,3.52,.17,.31,frame)
    for x in (l,r):
        kit.block(x-.035,x+.035,.13,3.43,.16,.25,frame)
    u=(l+r)/2
    a=LineString(edge).interpolate(u)
    sign.update(x=a.x+sign["nx"]*.238,z=a.y+sign["nz"]*.238,y=ground+3.14,
                w=min(sign["w"],r-l-.20),h=min(sign.get("h",.75),.49))
    plaque=plaque_mount(widths,(l,r),span,ground,wall_depth)
    sign["frontagePlaque"]=plaque
    if plaque:sign["frontageDoorM"]=plaque["doorM"]

    # The shared upper-elevation routine retains every floor and door clearance.
    # Matching dressings remain bounded to this façade and keep the original roof envelope.
    stats = {"edge":edge,"tenant":record["tenantName"],"tenantOsm":f'node/{record["tenantNode"]}',
             "reference":record["reference"],"referenceDate":record["referenceDate"],
             "identitySource":record["identitySource"],"observed":record["observed"],
             "inferred":record["inferred"],"addressPlaque":plaque,"openings":[{"kind":k,"fromM":round(l*span,2),"toM":round(r*span,2)}
                                                       for l,r,k,_ in widths]}
    if record.get("upper"):
        traits = {**record["upper"],"material":wall,"levels":record["levels"]}
        cornice_id=record.get("corniceAsset")
        if catalog is not None and catalog.document and cornice_id in catalog.document["assets"]:
            from commercial_donors import emit, part
            donor=part(catalog,cornice_id)
            if donor:
                kit.collision=False
                emitted=emit(kit,donor,.045,span-.045,top-.36,top-.09,.20,frame=((103,88,73),0))
                kit.collision=True
                if emitted:
                    traits.pop("cornice")
                    catalog.include_object(donor[0])
                    stats["catalogGeometry"]={"id":donor[0],"triangles":emitted,
                        "shapeEvidence":"observed dentil bed; adapted donor molding",
                        "selection":"exact Shipley frontage and matching cornice form"}
        stats["upperGroups"] = upper(edge,top,traits,group,face)
        stats["upperUnitLayout"]="One masonry aperture per bay, divided by a central mullion"
        pitch=(top-3.68)/(record["levels"]-1)
        for row in range(record["levels"]-1):
            y=3.68+(row+.9)*pitch
            for center in (.17,.50,.83):
                for offset in (-.038,0,.038):
                    x=(center+offset)*span
                    r=.125
                    kit.surface([(x-r,y,.233),(x,y+r,.233),(x+r,y,.233),(x,y-r,.233)],"pressedbrick")
        for x in (.03,.32,.68,.97):
            bracket_depth=.41 if stats.get("catalogGeometry") else .36
            kit.block(x*span-.11,x*span+.11,top-.50,top-.17,.16,bracket_depth,((79,65,54),0))
    return stats


