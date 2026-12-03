"""White lane-use arrows on mapped U.S. intersection approaches (MUTCD 3B.23)."""
from collections import defaultdict
from functools import lru_cache
from math import hypot

from shapely.affinity import affine_transform
from shapely.geometry import LineString, Polygon, Point
from shapely.ops import unary_union

from carriageways import travel_direction
from road_grades import road_admitted
from street_markings import us_paint_allowed


@lru_cache(maxsize=7)
def _arrow(movements):
    # Local metres, positive x is right and positive y is forward.
    parts = []
    if "through" in movements:
        parts.append(Polygon([(-.15,-2),(.15,-2),(.15,.85),(.56,.60),(0,2),(-.56,.60),(-.15,.85)]))
    for movement,side in (("left",-1),("right",1)):
        if movement in movements:
            points = [(-.15,-2),(.15,-2),(.15,-.32),(.30,-.05),(.60,.12),
                      (.60,-.31),(1.22,.37),(.60,1.09),(.60,.55),(.17,.36),(-.15,-.15)]
            parts.append(Polygon([(side*x,y) for x,y in points]))
    return unary_union(parts)


def _lanes(tags, total, backwards, left_hand):
    direction = travel_direction(tags)
    if direction and backwards != (direction < 0):
        return
    suffix = ":backward" if backwards else ":forward"
    value = tags.get("turn:lanes"+suffix) or (tags.get("turn:lanes") if direction else None)
    if not value:
        return
    lanes = value.split("|")
    others = total-len(lanes)
    stated = tags.get("lanes"+suffix)
    if ((stated is not None and str(len(lanes)) != stated) or others<0
            or (direction and others!=0) or (not direction and others==0)):
        return
    other_suffix = ":forward" if backwards else ":backward"
    if not direction and tags.get("lanes"+other_suffix,str(others)) != str(others):
        return
    start = 0 if left_hand else others
    for j,lane in enumerate(lanes):
        movements = frozenset(lane.split(";"))
        if movements and movements <= {"left","right","through"}:
            yield start+j,movements


def mapped_turn_arrows(ways, nodes, dimensions, left_hand, crossings=()):
    """Plan on complete ways so clipping into map pages cannot create extra arrows."""
    candidates = {}
    for key in dimensions:
        tags,refs=ways[key]
        if (len(refs)<2 or not any(k in tags for k in ("turn:lanes","turn:lanes:forward","turn:lanes:backward"))
                or tags.get("oneway") in ("reversible","alternating") or "oneway:conditional" in tags
                or not us_paint_allowed(tags) or tags.get("markings")=="no"
                or tags.get("surface","asphalt") not in ("asphalt","paved","concrete","concrete:plates","chipseal")
                or tags.get("lanes:both_ways","0")!="0" or tags.get("junction") in ("roundabout","circular")
                or any(tags.get(k) in ("lane","parallel","diagonal","perpendicular") for k in
                       ("parking:left","parking:right","parking:both","parking:lane:left","parking:lane:right","parking:lane:both"))
                or not all(n in nodes for n in refs)):
            continue
        candidates[key]=refs
    if not candidates:
        return {}
    relevant_nodes={n for refs in candidates.values() for n in refs}
    walks={site.node:site.walk for site in crossings}
    arms=defaultdict(set)
    for tags,refs in ways.values():
        if not road_admitted(tags) or tags.get("service") in ("driveway","parking_aisle","drive-through"):
            continue
        for a,b in zip(refs,refs[1:]):
            if a in relevant_nodes: arms[a].add(b)
            if b in relevant_nodes: arms[b].add(a)
    result={}
    for key,refs in candidates.items():
        tags=ways[key][0]
        width,count=dimensions[key]
        if not 1<=count<=14 or not 2.5<=width/count<=4.8:
            continue
        excluded_walks=[walks[n] for n in refs if n in walks]
        markings=[]
        for backwards,end in ((False,refs[-1]),(True,refs[0])):
            if len(arms[end])<3:
                continue
            lanes=list(_lanes(tags,count,backwards,left_hand))
            if not lanes:
                continue
            line=LineString([nodes[n] for n in (reversed(refs) if backwards else refs)])
            # Keep the entire arrow upstream of the crossing/stop line.
            if line.length<22:
                continue
            distances=[line.length-17]
            if line.length>=48:
                distances.append(max(12,line.length-47))
            # Only use this approach beyond the preceding intersection on the way.
            interior=[line.project(Point(nodes[n])) for n in refs[1:-1] if len(arms[n])>=3]
            previous=max(interior, default=-20.)
            for distance in distances:
                if distance-previous<12:
                    continue
                p=line.interpolate(distance)
                a,b=line.interpolate(distance-2),line.interpolate(distance+2)
                dx,dz=b.x-a.x,b.y-a.y
                length=hypot(dx,dz)
                if length<3.85:
                    continue
                dx,dz=dx/length,dz/length
                for index,movements in lanes:
                    lateral=((index+.5)/count-.5)*width
                    arrow=affine_transform(_arrow(movements),
                        (dz,dx,-dx,dz,p.x+dz*lateral,p.y-dx*lateral))
                    if not any(arrow.intersects(walk) for walk in excluded_walks):
                        markings.append(arrow)
        if markings:
            result[key]=unary_union(markings)
    return result
