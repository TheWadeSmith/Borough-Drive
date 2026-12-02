"""Plan structural bays and entrance axes in metres before emitting a building's openings."""
import math
import re
import json
from functools import lru_cache
from pathlib import Path


def construction(use, retail, tags, historic, assessment):
    original = historic.get("build_type","").lower()
    documented = (assessment.get("construction") or "").lower()
    if "powrhse" in documented or "powerhouse" in original:
        return "powerhouse"
    if original in ("bank","savings bank"):
        return "banking hall"
    if "row house" in original or use in ("terrace","row_house","townhouse"):
        return "shop house" if retail else "row house"
    if use=="factory" or "factory" in original or tags.get("industrial")=="factory":
        return "factory"
    if use in ("warehouse","industrial","distribution_centre"):
        return "warehouse"
    if use in ("office","offices") or tags.get("office") or "office" in original:
        return "office"
    if use in ("church","civic","townhall","public","government") or tags.get("amenity") in ("library","courthouse","townhall"):
        return "civic hall"
    if use=="apartments" or "apartment" in original:
        return "shops below flats" if retail else "apartments"
    if original in ("garage","carriage house","club building","church rectory","church","store"):
        return {"garage":"garage","carriage house":"carriage house","club building":"civic hall",
                "church rectory":"house","church":"civic hall","store":"shop"}[original]
    if retail:
        return "shop"
    return "house" if use in ("detached","semidetached_house","house","residential") else "unclassified"


def layout(span, family, role, door, style):
    width={"row house":2.25,"shop house":2.25,"civic hall":3.75,"banking hall":3.05,"office":4.35,
           "carriage house":3.8,"garage":4.5,"factory":4.7,"warehouse":5.2,"powerhouse":4.9,"apartments":3.45,"shops below flats":3.45}.get(family,3.0)
    count=max(1,min(32,round(span/width)))
    if role!="street":
        count=max(1,round(count*.65))
    weights=[1.0]*count
    if role=="street" and count>=2:
        axis=min(count-1,max(0,int(door/span*count))) if door is not None else 0
        if family in ("row house","shop house","apartments","shops below flats"):
            weights[axis]=.78
        elif family in ("civic hall","office"):
            weights[axis]=1.36
    bounds=[0.]
    total=sum(weights)
    for w in weights:
        bounds.append(bounds[-1]+span*w/total)
    bounds[-1]=span
    bays=[]
    for i,(l,r) in enumerate(zip(bounds,bounds[1:])):
        width=r-l
        group=1
        if role=="street" and width>=2.9 and family in ("factory","office","shops below flats","apartments"):
            group=3 if width>=4.05 else 2
        if role=="street" and "gothic" in style.lower() and width>=2.1:
            group=2
        solid=role in ("side","rear") and (family in ("warehouse","powerhouse") or role=="side" and count>2 and i%3!=1)
        bays.append(dict(left=round(l,3),right=round(r,3),lights=group,solid=solid))
    return bays


def design(use, retail, tags, historic, lot, assessment, edges, doors, floors, height, roof, wings):
    family=construction(use,retail,tags,historic,assessment)
    raw=historic.get("date_combo") or tags.get("start_date") or assessment.get("yearBuilt") or lot.get("yearbuilt") or ""
    date=re.search(r"\b(?:1[5-9]|20)\d\d\b",str(raw))
    year=int(date[0]) if date else None
    style=historic.get("style_prim","")
    primary=max((e for e,(front,party) in edges.items() if front and not party),
                key=lambda e:(bool(doors.get(e)),math.dist(*e)),default=None)
    rise=height/max(1,floors or round(height/(3.9 if family in ("factory","civic hall","warehouse") else 3.15)))
    plans={}
    for edge,(front,party) in edges.items():
        span=math.dist(*edge)
        if span<.5:continue
        role="party" if party else "street" if front else "side"
        if role=="side" and primary:
            a,b=edge;c,d=primary
            dot=sum((b[i]-a[i])*(d[i]-c[i]) for i in (0,1))
            if dot<-.72*span*math.dist(*primary):role="rear"
        locations=doors.get(edge,[])
        door=locations[0] if locations else None
        if edge==primary and door is None and span>=3:
            door=span*(.19 if family in ("row house","shop house") else .5)
        plans[edge]=dict(role=role,door=door,bays=[] if party else layout(span,family,role,door,style))
    record=dict(construction=family,year=year,style=style,floorPitchM=round(rise,2),
        roof=roof,wingCount=wings,primary=primary,originalType=historic.get("build_type"),
        floorSource="mapped or assessed storeys" if floors else "inferred from eave and use",
        layoutSource="regional construction inference",layoutConfidence="low",layoutDate=None,
        streetWalls=[dict(edge=e,**v) for e,v in plans.items() if v["role"]=="street"])
    if historic:
        record["preservationRecord"]=historic
    source=historic.get("source")
    # Catalog fetch time is carried separately in preservationRecord. The
    # designation database does not date each inspection or material observation.
    observation_date=None
    era_source=(source if historic.get("date_combo") else "mapped start date" if tags.get("start_date")
                else assessment.get("source") or "tax lot" if raw else None)
    def evidence(value, origin, date, confidence):
        return dict(value=value,source=origin,date=date,confidence=confidence)
    record["evidence"]={
        "originalUse":evidence(historic.get("use_orig"),source,observation_date,"inventory") if historic.get("use_orig") else None,
        "era":evidence(str(raw) or None,era_source,observation_date,"documented range" if year else "unknown"),
        "cladding":evidence(historic.get("mat_prim") or tags.get("building:material"),source if historic.get("mat_prim") else "mapped material",observation_date,"inventory or mapping" if historic.get("mat_prim") or tags.get("building:material") else "inferred"),
        "axes":evidence("derived from frontage width and use","regional reconstruction",None,"inferred"),
        "entrances":evidence(sum(map(len,doors.values())),"mapped openings and path endpoints",None,"located where mapped; other doors inferred"),
    }
    if historic.get("alterations"):
        for feature,value in historic["alterations"].items():
            record["evidence"]["alteration_"+feature]=evidence(value,source,None,"documented; date of work unknown")
    return record,plans


BRICK_FIELD = "commonbrick"
WOOD_SIDING = frozenset(("wood", "weatherboard", "clapboard", "siding", "vinyl"))


def mid_atlantic_home(use, retail, surface, edges, height):
    """Choose one ordinary frontage from footprint and street-face evidence."""
    street = [edge for edge, (front, party) in edges.items()
              if front and not party and math.dist(*edge) >= 3.8]
    if not street or not 4.4 <= height <= 16:
        return None
    primary = max(street, key=lambda edge: math.dist(*edge))
    width = math.dist(*primary)
    if not 3.8 <= width <= 15:
        return None
    shared = any(party for _, party in edges.values())
    if retail:
        if surface not in ("", "brick") or height < 5.4:
            return None
        ax, az = (primary[1][i] - primary[0][i] for i in (0, 1))
        corner = any(
            min(math.dist(a, b) for a in primary for b in edge) <= .4
            and abs(ax * (edge[1][1] - edge[0][1]) - az * (edge[1][0] - edge[0][0]))
                >= .65 * width * math.dist(*edge)
            for edge in street
        )
        if not corner:
            return None
        family = "brick corner shop-house"
    elif use not in ("terrace", "townhouse", "row_house", "house", "residential", "detached", "semidetached_house"):
        return None
    elif shared and surface in ("", "brick") and width <= 9.6 and height >= 5.1:
        family = "brick rowhouse"
    elif not shared and (surface in WOOD_SIDING or not surface) and width >= 5.2 and height <= 10.7:
        family = "clapboard porch house"
    else:
        return None
    return dict(family=family, source="Mid-Atlantic footprint and street-face inference", confidence="inferred")


def mid_atlantic_row(span, material):
    return max(2, min(4, round(span / 2.2))), "transom", "box", "", material, False


@lru_cache(maxsize=1)
def profiles():
    return json.loads((Path(__file__).with_name("RegionalKits")/"elevation-parts.json").read_text())


def profile(wall, name, u, bottom, depth, width, height):
    for material,vertices in profiles()[name]:
        points=[(u+x*width,bottom+y*height,depth+d) for x,y,d in vertices]
        uv=None
        if material=="limestoneband":
            lane={"entry_hood":0,"parapet_gable":1,"fluted_jamb":2,"pier":3}[name]
            lo=min(y for x,y,d in points);hi=max(y for x,y,d in points)
            uv=[(x+d,(lane+.04+.92*(y-lo)/max(hi-lo,.001))*.48) for x,y,d in points]
        wall.surface(points,material,uv)


def entry_crown(wall, u, head, width):
    profile(wall,"fluted_jamb",u,.14,.24,width,head-.14)
    profile(wall,"entry_hood",u,head,.23,width*1.48,width*1.4)


def period_row(span, style, material):
    style=style.lower()
    stone=material in ("brownstone","sandstone")
    bays=max(2,min(4,round(span/(2.45 if stone else 2.0))))
    entry=("pointed" if "gothic" in style else "stone arch" if "italianate" in style or "romanesque" in style
           else "pediment" if "revival" in style else "transom")
    return bays,entry,"bracket" if "italianate" in style else "dentil","",("brownstoneashlar" if stone else "brick"),False


def doorstep(edge,u,walks,roads,water,solids,barriers,level_entry=False):
    """Prove a clear approach from the entrance into a pedestrian surface."""
    from shapely.geometry import LineString, Point
    from shapely.ops import nearest_points
    (x,z),(xx,zz)=edge
    span=math.dist(*edge);dx=(xx-x)/span;dz=(zz-z)/span
    door=Point(x+dx*u,z+dz*u)
    test=LineString([(door.x+dz*.06,door.y-dx*.06),(door.x+dz*8,door.y-dx*8)])
    hit=test.intersection(walks)
    if hit.is_empty:return None
    target=nearest_points(door,hit)[1]
    # If paving already meets the door, keep room between the stair and traffic.
    clearance=door.distance(roads)-1.65
    if clearance<.45:return None
    landing=min(3.1,clearance,max(1.05,door.distance(target)))
    end=Point(door.x+dz*landing,door.y-dx*landing)
    path=LineString([test.coords[0],end])
    pad=path.buffer(.73,cap_style="flat")
    if pad.intersects(water) or pad.intersects(roads) or len(solids.query(pad,predicate="intersects")) or len(barriers.query(pad,predicate="intersects")):return None
    # A level entry has no stair footprint to bridge the threshold and footway.
    if level_entry:
        end=Point(test.coords[0])
    link=LineString([end,nearest_points(end,walks)[1]])
    approach=link.buffer(.62,cap_style="flat") if link.length>.08 else None
    if approach is not None and (link.length>8 or approach.intersects(water) or approach.intersects(roads) or len(solids.query(approach,predicate="intersects")) or len(barriers.query(approach,predicate="intersects"))):return None
    return landing,approach


def dressed_front(edge,top,family,plan,group,face):
    from street_carpentry import Elevation
    kit=Elevation(edge,group,face)
    if family=="banking hall" and 6<=kit.span<=33 and 5.4<=top<=19:
        for bay in plan["bays"]:
            u=max(.24,bay["left"])
            profile(kit,"pier",u,.18,.32,1.05,top-.8)
        profile(kit,"pier",kit.span-.24,.18,.32,1.05,top-.8)
        for offset,depth in ((.62,.46),(.40,.59),(.16,.69)):
            kit.block(0,kit.span,top-offset,top-offset+.14,.10,depth,"limestoneband")
    elif family=="shop house" and 3.8<=kit.span<17 and top>=6:
        for u in (.16,kit.span-.16):
            profile(kit,"pier",u,.14,.18,.62,3.4)
        kit.section("ogee_cornice",0,kit.span,top-.23,.24)


DISPLAY_BACK_FINISH = ((87,83,73),0)


def window_display(kit,l,r,bottom,top,back,kind):
    if r-l<.53 or top-bottom<.75:
        return
    # Backing and props are physically behind the front sash. Leave a clear
    # view through the aperture instead of painting objects on an opaque pane.
    old_layer=kit.detail_layer
    kit.detail_layer="Display interiors"
    wood=((96,76,57),0)
    def panel(l,r,b,t,d,mat):
        kit.surface([(l,b,d),(l,t,d),(r,t,d),(r,b,d)],mat)
    mid=(l+r)/2
    panel(l,r,bottom,top,back,DISPLAY_BACK_FINISH)
    for pos in (l,r):
        points=[(pos,bottom,back),(pos,top,back),(pos,top,back+.27),(pos,bottom,back+.27)]
        kit.surface(points if pos==r else points[::-1],wood)
    kit.surface([(l,bottom,back+.29),(r,bottom,back+.29),(r,bottom,back),(l,bottom,back)],wood)
    hw=min(.35,(r-l)*.32)
    if kind=="gallery":
        panel(mid-hw,mid+hw,bottom+.36,bottom+1.13,back+.06,((204,193,166),0))
        panel(mid-hw+.055,mid+hw-.055,bottom+.42,bottom+1.07,back+.069,((99,123,110),0))
        kit.surface([(mid-hw+.07,bottom+.43,back+.075),(mid,bottom+.91,back+.075),(mid+hw-.07,bottom+.43,back+.075)],((56,78,88),0))
    else:
        kit.block(l+.06,r-.06,bottom+.26,bottom+.32,back+.03,back+.26,wood)
        for i,tint in enumerate(((166,132,90),(158,166,151),(128,85,74))):
            u=mid+(i-1)*hw*.71
            kit.block(u-hw*.21,u+hw*.21,bottom+.32,bottom+.51+.10*(i%2),back+.09,back+.21,(tint,0))
    kit.detail_layer=old_layer
