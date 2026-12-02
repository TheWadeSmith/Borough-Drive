
"""Measured-proportion restaurant façades bound to a mapped tenant and exposed wall."""
import json
import math
from functools import lru_cache
from pathlib import Path

from shapely.geometry import LineString, Point
from street_carpentry import Elevation
from survey_joinery import opening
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


PALE = "ivoryenamel"
STONE_DEPTH = .19

# Centerline strokes for the seven raised letters on the Shipley stone.
TABLET_STROKES = {
    "S": (((1,1),(0,1),(0,.5),(1,.5),(1,0),(0,0)),),
    "H": (((0,0),(0,1)),((1,0),(1,1)),((0,.5),(1,.5))),
    "I": (((.5,0),(.5,1)),((.18,1),(.82,1)),((.18,0),(.82,0))),
    "P": (((0,0),(0,1),(1,1),(1,.51),(0,.51)),),
    "L": (((0,1),(0,0),(1,0)),),
    "E": (((1,1),(0,1),(0,0),(1,0)),((0,.51),(.85,.51))),
    "Y": (((0,1),(.5,.48),(1,1)),((.5,.48),(.5,0))),
}


def tablet(kit, text, center, bottom):
    width=kit.span*.25
    left,right=center-width/2,center+width/2
    kit.block(left,right,bottom,bottom+.48,.17,.25,"cutstone")
    advance=(width-.24)/len(text)
    for i,letter in enumerate(text):
        for path in TABLET_STROKES[letter]:
            pts=[(left+.14+i*advance+x*advance*.69,bottom+.10+y*.28) for x,y in path]
            for (x,y),(xx,yy) in zip(pts,pts[1:]):
                stretch=math.hypot(xx-x,yy-y)
                nx,ny=(yy-y)*.017/stretch,(x-xx)*.017/stretch
                kit.surface([(x+nx,y+ny,.255),(x-nx,y-ny,.255),
                             (xx-nx,yy-ny,.255),(xx+nx,yy+ny,.255)],((105,94,73),0))
    return {"inscription":text,"widthM":round(width,2),"heightM":.48,"bottomM":round(bottom,2)}


def divided_sashes(kit,l,r,sill,head):
    """Fit two framed double-hung sashes within one shared masonry aperture."""
    box=kit.block
    center=(l+r)/2
    box(l,r,sill,head,.023,.038,((53,51,45),0))
    for left,right in ((l+.075,center-.041),(center+.041,r-.075)):
        box(left,right,sill+.06,head-.035,.039,.083,PALE)
        low,high=sill+.125,head-.105
        rail=low+(high-low)*.49
        for y0,y1 in ((low,rail-.034),(rail+.034,high)):
            box(left+.070,right-.070,y0,y1,.084,.095,((107,125,134),23))
            box(left+.055,right-.055,y0-.020,y0,.088,.107,PALE)
    box(center-.033,center+.033,sill+.025,head-.015,.042,.113,((77,67,55),0))
    box(l-.06,r+.06,sill-.078,sill,.091,.247,"cutstone")
    box(l-.036,r+.036,head+.012,head+.134,.178,.216,"pressedbrick")


def upper_wall(edge,top,record,group,face):
    """Carry the face's masonry UV datum through the whole upper elevation."""
    kit=Elevation(edge,group,face)
    box=kit.block
    wall=record["wall"]
    traits=record["upper"]
    kit.finishes["archbrick"]=wall
    if traits["style"]=="segmental":
        kit.finishes["displayglass"]=((114,131,138),23)
    pitch=(top-3.68)/(record["levels"]-1)
    count=0
    for row in range(record["levels"]-1):
        lo=3.68+row*pitch
        hi=lo+pitch
        prev=0
        for fraction in traits["axes"]:
            u=kit.span*fraction
            half=kit.span*traits["widthFraction"]*.5
            l,r=u-half,u+half
            segmental=traits["style"]=="segmental"
            sill=lo+pitch*(.11 if segmental else .22)
            head=min(hi-.195,lo+pitch*(.88 if segmental else .74))
            if not clearance.window(edge,l-.06,r+.06,sill-.082,head+.139):
                continue
            box(prev,l,lo,hi,.005,STONE_DEPTH,wall)
            box(l,r,lo,sill,.005,STONE_DEPTH,wall)
            if segmental:
                rise=min(.135,half*.23)
                opening(kit,u,half,sill,head-rise,rise,hi,.055,STONE_DEPTH,wall,PALE)
                box(l+.065,r-.065,sill+.046,sill+.091,.067,.118,PALE)
            else:
                box(l,r,head,hi,.005,STONE_DEPTH,wall)
                for side in (l,r):
                    jamb=[(side,sill,.023),(side,head,.023),(side,head,STONE_DEPTH),(side,sill,STONE_DEPTH)]
                    kit.surface(jamb if side==r else jamb[::-1],wall)
                kit.surface([(l,head,STONE_DEPTH),(r,head,STONE_DEPTH),(r,head,.023),(l,head,.023)],wall)
                divided_sashes(kit,l,r,sill,head)
            prev=r
            count+=1
        box(prev,kit.span,lo,hi,.005,STONE_DEPTH,wall)
    return kit,pitch,count


def front(group, face, edge, top, ground, sign, fitted, catalog=None):
    record, widths, name_band = fitted
    kit = Elevation(edge, group, face)
    span = kit.span
    wall = record["wall"]
    wall_depth = STONE_DEPTH
    frame = record.get("joinery") or (tuple(record["frameRGB"]),0)
    surround=(tuple(record["surroundRGB"]),0) if "surroundRGB" in record else frame
    backing=(tuple(record["bandRGB"]),0) if "bandRGB" in record else frame
    if record.get("joinery"):
        kit.finishes["archbrick"]=wall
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
            if kind=="door" and record.get("joinery"):
                leaf=min(.515,half-.10)
                glass_top=min(sill+2.10,head-rise-.12)-.085
                for y in (sill+.91,sill+1.25,sill+1.59):
                    kit.block(u-leaf+.08,u+leaf-.08,y,y+.027,recess+.061,recess+.079,frame)
                for x in (u-.13,u+.13):
                    kit.block(x-.014,x+.014,sill+.54,glass_top,recess+.061,recess+.079,frame)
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
    kit.block(l,r,2.86,3.43,.18,.225,backing)
    kit.block(l,r,3.43,3.52,.17,.31,surround)
    for x in (l,r):
        kit.block(x-.035,x+.035,.13,3.43,.16,.25,surround)
    u=(l+r)/2
    a=LineString(edge).interpolate(u)
    sign.update(x=a.x+sign["nx"]*.238,z=a.y+sign["nz"]*.238,y=ground+3.14,
                w=min(sign["w"],r-l-.20),h=min(sign.get("h",.75),.49))
    plaque=plaque_mount(widths,(l,r),span,ground,wall_depth)
    sign["frontagePlaque"]=plaque
    if plaque:sign["frontageDoorM"]=plaque["doorM"]

    # Keep the original footprint and roof envelope around the reconstructed face.
    stats = {"edge":edge,"tenant":record["tenantName"],"tenantOsm":f'node/{record["tenantNode"]}',
             "reference":record["reference"],"referenceDate":record["referenceDate"],
             "identitySource":record["identitySource"],"observed":record["observed"],
             "inferred":record["inferred"],"addressPlaque":plaque,"openings":[{"kind":k,"fromM":round(l*span,2),"toM":round(r*span,2)}
                                                       for l,r,k,_ in widths]}
    if record.get("upper"):
        upper_kit,pitch,count=upper_wall(edge,top,record,group,face)
        stats["upperGroups"]=count
        stats["upperUnitLayout"]=record["upper"]["description"]
        cornice_id=record.get("corniceAsset")
        if catalog is not None and catalog.document and cornice_id in catalog.document["assets"]:
            from commercial_donors import emit, part
            donor=part(catalog,cornice_id)
            if donor:
                emitted=emit(upper_kit,donor,.045,span-.045,top-.39,top-.10,.26,frame=((102,87,71),0))
                if emitted:
                    catalog.include_object(donor[0])
                    stats["catalogGeometry"]={"id":donor[0],"triangles":emitted,
                        "shapeEvidence":"observed dentil bed; adapted donor molding",
                        "selection":"exact Shipley frontage and matching cornice form"}
        if "tablet" in record:
            for row in range(record["levels"]-1):
                y=3.68+(row+.88)*pitch
                for center in record["upper"]["axes"]:
                    if row==0 and center==.5:
                        stats["tablet"]=tablet(upper_kit,record["tablet"],span*.5,y-.23)
                        continue
                    for offset in (-.038,0,.038):
                        x=(center+offset)*span
                        r=.095 if row==record["levels"]-2 else .18
                        upper_kit.surface([(x-r,y,.194),(x,y+r,.194),(x+r,y,.194),(x,y-r,.194)],"pressedbrick")
            upper_kit.block(0,span,top-.111,top-.033,.15,.46,((86,73,59),0))
            if not stats.get("catalogGeometry"):
                upper_kit.block(0,span,top-.35,top-.11,.17,.37,((99,83,67),0))
            for x in (.03,.32,.68,.97):
                for bottom,height,depth in ((.56,.17,.33),(.39,.18,.47),(.21,.13,.53)):
                    upper_kit.block(x*span-.115,x*span+.115,top-bottom,top-bottom+height,.15,depth,((79,65,54),0))
    return stats


