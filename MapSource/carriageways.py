"""Reconstruct surface roads from mapped areas, crossing kerbs, widths and lane tags."""
import math
import re
from collections import defaultdict

import numpy as np
from shapely import make_valid
from shapely.geometry import LineString, Point, Polygon
from shapely.ops import unary_union

MOTORWAYS = {"motorway","motorway_link"}
ROAD_TYPES = {"motorway","motorway_link","trunk","trunk_link","primary", "primary_link", "secondary", "secondary_link", "tertiary",
             "tertiary_link", "residential", "unclassified", "living_street", "service"}


ASPHALT_ROAD = ((86, 93, 97), 4)
CONCRETE_ROAD = ((182, 179, 170), 5)
PARALLEL_PARKING_WIDTH = 2.37


def lane_offset(width, lanes, division):
    """Offset of a lane boundary or half-integer center across lane-only width."""
    return width * (division / lanes - .5)


def ambient_lane_offset(width, lanes, one_way, left_hand):
    """Lateral position used by regular and distributed traffic circuits."""
    offset = min(2.45, width * .23) if not one_way or lanes > 1 else 0
    return -offset if left_hand else offset


def concrete_road(tags):
    return tags.get("surface") in ("concrete", "concrete:lanes", "concrete:plates")


def measured_width(value):
    match = re.fullmatch(r"\s*(\d+(?:\.\d+)?)\s*(m|metres?|meters?|ft|feet|')?\s*(?:(\d+(?:\.\d+)?)\s*\x22)?\s*", value or "", re.I)
    if match:
        width = float(match[1])
        if (match[2] or "").lower() in ("ft", "feet", "'"):
            width = width * .3048 + float(match[3] or 0) * .0254
        if 0 < width <= 90:
            return width


def travel_direction(tags):
    """Legal travel along a way's node order: 1 forward, -1 reverse, 0 both ways or unrecorded."""
    value=str(tags.get("oneway","")).lower()
    if value in ("yes","true","1"):return 1
    if value in ("-1","reverse"):return -1
    # Roundabouts are one-way in node order unless a tag says otherwise.
    if not value and (tags.get("junction") in ("roundabout","circular") or tags.get("highway") in MOTORWAYS):return 1
    return 0


def shoulder_widths(tags, us_motorway, available=None, *, left_hand=False):
    """Physical left/right edges in OSM node order, separate from driving lanes."""
    general=tags.get("shoulder")
    defaults=(.9,2.4) if tags.get("highway")=="motorway_link" else (1.2,3.05)
    direction=travel_direction(tags)
    if direction and ((direction<0) != (us_motorway and left_hand)):defaults=defaults[::-1]
    if direction==0:defaults=(2.4,2.4)
    result=[]
    for i,side in enumerate(("left","right")):
        value=tags.get("shoulder:"+side,general)
        raw=tags.get("shoulder:"+side+":width") or tags.get("shoulder:width")
        width=measured_width(raw)
        if value in ("no","none","0") or (value in ("left","right") and value!=side):
            result.append(0.)
        elif width is not None:
            result.append(width)
        elif raw or value in ("narrow","limited"):
            result.append(.6 if value in ("narrow","limited") else 0.)
        else:
            result.append(defaults[i] if us_motorway else 0.)
    total=sum(result)
    if available is not None and total>available:
        return tuple(w*available/total for w in result)
    return tuple(result)


def road_strip(line,left,right):
    return line.buffer(left,single_sided=True,quad_segs=4).union(
        line.buffer(-right,single_sided=True,quad_segs=4))


def surface_level(tags):
    return (tags.get("layer","0") in ("0","") and tags.get("level","0") in ("0","")
            and tags.get("location")!="underground" and tags.get("indoor")!="yes"
            and tags.get("bridge") in (None,"no") and tags.get("tunnel") in (None,"no"))


def curb_layout(tags, side):
    """Side-specific parking overrides a both-sides default, including legacy OSM tagging."""
    for name in (side,"both"):
        for key in ("parking:"+name,"parking:lane:"+name):
            if key in tags:
                return tags[key].strip().lower()
    return ""


def curb_orientation(tags, side):
    for key in (f"parking:{side}:orientation",f"parking:lane:{side}:orientation",
                "parking:both:orientation","parking:lane:both:orientation","parking:orientation","orientation"):
        if key in tags:return tags[key].strip().lower()
    return ""


class Carriageways:
    def __init__(self, ways, nodes, node_tags, polygons, survey):
        self.survey=survey
        self.crossings = defaultdict(list)
        self.widths = {}
        self.samples = {}
        self.shoulders = {}
        self.mapped = unary_union(survey.polygons+[p for _,t,p in polygons if surface_level(t)
            and (t.get("area:highway") in ROAD_TYPES or t.get("area")=="yes" and t.get("highway") in ROAD_TYPES)])
        self.pedestrian = unary_union([p for _,t,p in polygons if surface_level(t) and (
            t.get("area:highway") in ("traffic_island","footway","pedestrian","steps","cycleway")
            or t.get("traffic_calming")=="island" or t.get("area")=="yes" and t.get("highway") in ("pedestrian","footway"))])
        drivable = {n for t,refs in ways.values() if t.get("highway") in ROAD_TYPES and surface_level(t) for n in refs}
        for wid,(t,refs) in ways.items():
            if t.get("footway")!="crossing" or not surface_level(t):
                continue
            banks=[i for i,n in enumerate(refs) if node_tags.get(n,{}).get("barrier")=="kerb" and n in nodes]
            for lo,hi in zip(banks,banks[1:]):
                axes=[n for n in refs[lo+1:hi] if n in drivable]
                if len(axes)==1:
                    self.crossings[axes[0]].append((wid,nodes[refs[lo]],nodes[refs[hi]]))

    def make(self, key, tags, line, refs, nodes, us=False, *, left_hand=False):
        kind = tags["highway"]
        one = bool(travel_direction(tags))
        default = 2 if kind=="motorway" else 1 if one or kind in ("living_street","service") else 2
        lane_tag=tags.get("lanes","")
        lanes=int(lane_tag) if lane_tag.isdecimal() and 0<int(lane_tag)<=14 else default
        pitch=3.65 if kind in MOTORWAYS else 3.15 if kind in ("trunk","trunk_link","primary","secondary","primary_link","secondary_link") else 2.9
        width=lanes*pitch+.35
        if not lane_tag and kind in ("service","living_street"):
            width=3.4 if kind=="service" else 4.5
        for side in ("left","right"):
            layout=curb_layout(tags,side)
            if layout in ("lane","parallel","on_street") or layout=="yes" and curb_orientation(tags,side)=="parallel":
                width+=PARALLEL_PARKING_WIDTH
        lane_width=width
        carriageway=measured_width(tags.get("width:carriageway"))
        explicit=carriageway or measured_width(tags.get("width"))
        estimate=measured_width(tags.get("est_width"))
        inventory=self.survey.width(tags,line) if surface_level(tags) else None
        width=explicit or inventory or estimate or width
        if kind in MOTORWAYS:
            total=not carriageway and (explicit or inventory or estimate)
            cap=max(0.,width-lanes*min(3.4,lane_width/lanes)) if total else None
            shoulders=shoulder_widths(tags,us,cap,left_hand=left_hand)
            if total:
                width-=sum(shoulders)
            self.shoulders[key]=shoulders
            self.widths[key]="tagged width" if explicit else "Frederick pavement inventory" if inventory else "estimated width tag" if estimate else "motorway lane estimate"
            self.samples[key]=[]
            return road_strip(line,width/2+shoulders[0],width/2+shoulders[1]),width,lanes
        source="tagged width" if explicit else "Frederick pavement inventory" if inventory else "estimated width tag" if estimate else "lane estimate"
        observations=[]
        if surface_level(tags):
            for n in refs:
                if n not in self.crossings:continue
                center=Point(nodes[n]);d=line.project(center)
                before=line.interpolate(max(0,d-1.0));after=line.interpolate(min(line.length,d+1.0))
                axis=np.array([after.x-before.x,after.y-before.y]);norm=np.linalg.norm(axis)
                if norm<.05:continue
                normal=np.array([-axis[1],axis[0]])/norm
                for crossing,a,b in self.crossings[n]:
                    ends=np.array([a,b])-np.array(nodes[n])
                    l,r=sorted(ends@normal)
                    if l>=-.5 or r<=.5 or r-l<1.8 or r-l>36 or (r-l)<math.dist(a,b)*.68:continue
                    observations.append((d,r,-l,crossing,n))
        self.samples[key]=[dict(crossing=s[3],node=s[4],left=round(s[1],2),right=round(s[2],2)) for s in observations]
        if observations:
            source="crossing kerbs"
            # Vary each side independently. Beyond a short surveyed approach,
            # blend back to the tagged width or the lane-based estimate.
            coords=list(line.coords)
            stations=[0.0]
            for a,b in zip(coords,coords[1:]):stations.append(stations[-1]+math.dist(a,b))
            stations=sorted(set(stations+[max(0,min(line.length,d+off)) for d,*_ in observations for off in (-48,-15,0,15,48)]))
            banks=[[],[]]
            for d in stations:
                l=r=width/2
                near=min(observations,key=lambda s:abs(s[0]-d))
                blend=max(0,min(1,(48-abs(d-near[0]))/33))
                l+=(near[1]-l)*blend;r+=(near[2]-r)*blend
                p=line.interpolate(d)
                a=line.interpolate(max(0,d-.12));b=line.interpolate(min(line.length,d+.12))
                mag=math.dist(a.coords[0],b.coords[0])
                if mag<.0001:continue
                nx=(a.y-b.y)/mag;ny=(b.x-a.x)/mag
                banks[0].append((p.x+nx*l,p.y+ny*l));banks[1].append((p.x-nx*r,p.y-ny*r))
            hull=make_valid(Polygon(banks[0]+banks[1][::-1])).buffer(0)
            # Round the ends where OSM splits continuous roads at intersections.
            caps=[Point(line.coords[i]).buffer(min(math.dist(line.coords[i],bank[i]) for bank in banks),quad_segs=4) for i in (0,-1)]
            shape=unary_union([hull,*caps])
            width=float(np.median([l+r for _,l,r,_,_ in observations]))
        else:
            shape=line.buffer(width/2,quad_segs=4)
        if not self.mapped.is_empty and surface_level(tags):
            # A mapped road area replaces the buffer wherever this centerline
            # is inside it. Keep only the uncovered approach stubs.
            covered=line.intersection(self.mapped)
            if covered.length>.1:
                remaining=line.difference(self.mapped)
                # Survey polygons are added once for the district. This way
                # contributes only approach stubs beyond their boundary.
                if remaining.is_empty or remaining.length<.04:
                    shape=Polygon()
                else:
                    stubs=remaining.buffer(width/2,cap_style="flat",quad_segs=4)
                    shape=shape.intersection(stubs,grid_size=.005).buffer(0)
                source="NYC/OSM mapped carriageway" if self.survey.polygons else "OSM mapped carriageway"
                widths=[]
                for frac in (.25,.5,.75):
                    d=line.length*frac;p=line.interpolate(d)
                    a=line.interpolate(max(0,d-.75));b=line.interpolate(min(line.length,d+.75))
                    mag=math.dist(a.coords[0],b.coords[0])
                    if mag<.1:continue
                    n=np.array([a.y-b.y,b.x-a.x])/mag
                    ray=LineString([np.array(p.coords[0])-n*48,np.array(p.coords[0])+n*48])
                    section=self.mapped.intersection(ray)
                    parts=getattr(section,"geoms",[section])
                    widths.extend(v.length for v in parts if v.distance(p)<.02 and 1.6<v.length<45)
                if widths:width=float(np.median(widths))
        self.widths[key]=source
        return shape,width,lanes

