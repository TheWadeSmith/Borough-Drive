"""Reconstruct surface roads from mapped areas, crossing kerbs, widths and lane tags."""
import math
import re
from collections import defaultdict

import numpy as np
from shapely import make_valid
from shapely.geometry import LineString, Point, Polygon
from shapely.ops import unary_union

ROAD_TYPES = {"trunk","trunk_link","primary", "primary_link", "secondary", "secondary_link", "tertiary",
             "tertiary_link", "residential", "unclassified", "living_street", "service"}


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
    if not value and tags.get("junction") in ("roundabout","circular"):return 1
    return 0


def surface_level(tags):
    return (tags.get("layer","0") in ("0","") and tags.get("level","0") in ("0","")
            and tags.get("location")!="underground" and tags.get("indoor")!="yes"
            and tags.get("bridge") in (None,"no") and tags.get("tunnel") in (None,"no"))


class Carriageways:
    def __init__(self, ways, nodes, node_tags, polygons, survey):
        self.survey=survey
        self.crossings = defaultdict(list)
        self.widths = {}
        self.samples = {}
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

    def make(self, key, tags, line, refs, nodes):
        kind = tags["highway"]
        one = tags.get("oneway") in ("yes","1","true","-1") or tags.get("junction")=="roundabout"
        default = 1 if one or kind in ("living_street","service") else 2
        lane_tag=tags.get("lanes","")
        lanes=int(lane_tag) if lane_tag.isdecimal() and 0<int(lane_tag)<=14 else default
        pitch=3.15 if kind in ("trunk","trunk_link","primary","secondary","primary_link","secondary_link") else 2.9
        width=lanes*pitch+.35
        if not lane_tag and kind in ("service","living_street"):
            width=3.4 if kind=="service" else 4.5
        for side in ("left","right"):
            if tags.get("parking:"+side,tags.get("parking:both"))=="lane":
                width+=2.05
        explicit=measured_width(tags.get("width:carriageway")) or measured_width(tags.get("width"))
        estimate=measured_width(tags.get("est_width"))
        inventory=self.survey.width(tags,line) if surface_level(tags) else None
        width=explicit or inventory or estimate or width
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

