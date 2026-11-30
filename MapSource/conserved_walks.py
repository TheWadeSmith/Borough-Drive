"""Fit an inferred covered frontage only to a row of individually conserved, narrow adjoining buildings."""
import math
from shapely.geometry import Point,LineString,Polygon
from shapely.ops import unary_union
from shapely.strtree import STRtree
from world_sites import axis,position,strip

def fit(buildings,ways,nodes,existing):
    faces=[];built=[];posts=[];plans={};details={}
    geoms=[p for k,t,p in buildings];index=STRtree(geoms)
    streets=[]
    for t,refs in ways.values():
        if t.get("area")=="yes" or t.get("highway") not in ("pedestrian","residential","living_street","tertiary","unclassified","secondary","primary") or t.get("layer","0")!="0" or t.get("tunnel")=="yes":continue
        pts=[nodes[i] for i in refs if i in nodes]
        if len(pts)>1:streets.append(LineString(pts))
    if not streets:return plans,Polygon(),posts,details
    street_index=STRtree(streets)
    for i,(key,t,p) in enumerate(buildings):
        if key in existing or not t.get("_conservationId") or not 40<p.area<420:continue
        if t.get("building") in ("church","temple","train_station","hotel","industrial","warehouse"):continue
        peers=[geoms[j] for j in index.query(p.buffer(.32)) if i!=j and buildings[j][1].get("_conservationId") and p.boundary.intersection(geoms[j].boundary.buffer(.32)).length>4.8]
        if not peers:continue
        candidates=[]
        for a,b in zip(p.exterior.coords,list(p.exterior.coords)[1:]):
            width=math.dist(a,b)
            if not 3.3<width<10.5 or p.area/width<width*1.3:continue
            edge=LineString([a,b]);mid=edge.interpolate(.5,normalized=True);near=streets[street_index.nearest(mid)]
            if near.distance(mid)>14 or any(edge.intersection(other.buffer(.32)).length>width*.45 for other in peers):continue
            street=near.interpolate(near.project(mid));v=axis(a,b);n=(v[1],-v[0])
            if not p.contains(Point(position(mid.coords[0],n,.28))):n=(-n[0],-n[1])
            if (street.x-mid.x)*n[0]+(street.y-mid.y)*n[1]>-1:continue
            candidates.append((near.distance(mid),a,b,n))
        if not candidates:continue
        _,a,b,n=min(candidates);v=axis(a,b);width=math.dist(a,b)
        inset=1.95
        cut=strip(position(a,v,-2.8),v,0,width+5.6,2*inset)
        inner=p.difference(cut)
        if inner.geom_type!="Polygon" or inner.area<p.area*.68:continue
        walk=p.difference(inner)
        if walk.area<width*1.25 or walk.area>width*3.25:continue
        plans[key]=inner;built.append(walk)
        details[key]=dict(basis="inferred from individually conserved narrow frontage, adjoining similarly designated row and public street",depthM=inset,front=[a,b],date=t["_conservationDate"])
        for along in (.23,width-.23):
            center=position(position(a,v,along),n,.25)
            if p.covers(Point(center)) and not any(Point(center).distance(Point(q[1]))<.52 for q in posts):
                posts.append((key,center,v))
    return plans,unary_union(built),posts,details

