"""Find closed motor-vehicle circuits on directed OSM roads and round lane corners."""
from collections import defaultdict, deque
import math
import random
import re
import numpy as np
from shapely.geometry import Point, LineString
from carriageways import surface_level
from street_infrastructure import posted_speed_tag


def mapped_route_places(places,nodes,node_tags):
    """Index named places sharing a surface road node, without a proximity join."""
    result={}
    for place in places:
        osm=place.get("osm","")
        if not osm.startswith("node/") or not place.get("name","").strip():continue
        node=osm[5:]
        tags=node_tags.get(node,{})
        if node not in nodes or not surface_level(tags) or tags.get("access") in ("no","private"):continue
        # Saved place coordinates are rounded to centimetres. A relocated pin
        # with the same ID is evidence for a place, but no longer for this node.
        if math.dist(nodes[node],(place["x"],place["z"]))<=.02:
            result[node]=osm
    return result


def road_spans(edges,edgeways,flows,ways,place_nodes):
    spans=[]
    for a,b in edges:
        way=edgeways[a,b]
        direction=flows[a,b]
        tags=ways[way][0]
        if spans and spans[-1]["osmWay"]==way and spans[-1]["direction"]==direction:
            span=spans[-1]
            span["toNode"]=b
        else:
            span=dict(osmWay=way,direction=direction,fromNode=a,toNode=b)
            # A bare numeric OSM maxspeed is in km/h. Preserve explicit mph.
            m=re.fullmatch(r"\s*(\d{1,3}(?:\.\d+)?)\s*(mph|km/h|kmh)?\s*",posted_speed_tag(tags,direction) or "",re.I)
            if m and (value:=float(m[1]))>0:
                span["postedSpeed"]=dict(value=int(value) if value.is_integer() else value,
                                         unit="mph" if (m[2] or "").lower()=="mph" else "km/h")
            spans.append(span)
        if surface_level(tags):
            for node in (a,b):
                if node not in place_nodes:continue
                places=span.setdefault("placeIds",[])
                if place_nodes[node] not in places:places.append(place_nodes[node])
    return spans


def route_evidence_summary(routes):
    spans=[span for route in routes for span in route.get("roadSpans",())]
    if not spans:return None
    return dict(roadSpans=len(spans),spansWithPostedSpeed=sum("postedSpeed" in span for span in spans),
                spansWithMappedPlace=sum("placeIds" in span for span in spans),
                mappedPlaces=len({place for span in spans for place in span.get("placeIds",())}))

def controls_for(query,ways,nodes,node_tags,play,roads,buildings,left_hand=False):
    controls=[];clusters=[]
    for key,t,_,width,_ in query:
        refs=ways[key][1];one=t.get("oneway","")
        for i,n in enumerate(refs):
            tag=node_tags.get(n,{})
            kind=tag.get("highway")
            if kind not in ("traffic_signals","stop","give_way") or not play.covers(Point(nodes[n])):continue
            direction=tag.get("traffic_signals:direction",tag.get("direction",""))
            for sign in (1,-1):
                if sign==1 and (one=="-1" or direction=="backward") or sign==-1 and (one in ("1","yes") or direction=="forward"):continue
                j=i-sign
                if not 0<=j<len(refs) or refs[j] not in nodes:continue
                p=np.array(nodes[n]);v=p-np.array(nodes[refs[j]]);length=np.linalg.norm(v)
                if length<.25:continue
                v/=length;right=np.array([v[1],-v[0]])*(-1 if left_hand else 1);stop=p-v*3.7
                yaw=math.degrees(math.atan2(v[0],v[1]))
                if any(math.dist(stop,(c["x"],c["z"]))<5 and abs((yaw-c["yaw"]+180)%360-180)<30 for c in controls):continue
                options=[p+right*(width/2+offset)-v*back for back in (3.7,6,9,12) for offset in (1.1,2.3,3.5)]
                mast=next((q for q in options if not roads.covers(Point(q)) and buildings.distance(Point(q))>.32),None)
                if mast is None:continue
                cluster=next((k for k,(pos,axis) in enumerate(clusters) if math.dist(pos,p)<29),None)
                if cluster is None:cluster=len(clusters);clusters.append((p,v))
                controls.append(dict(x=float(stop[0]),z=float(stop[1]),poleX=float(mast[0]),poleZ=float(mast[1]),yaw=yaw,
                    group=cluster,phase=int(abs(np.dot(v,clusters[cluster][1]))<.68),kind={"traffic_signals":0,"stop":1,"give_way":2}[kind]))
    return controls

def bake(query,ways,nodes,play,roads,controls,left_hand=False,restrictions=None,decks=None,ground=None,public_services=False,*,place_nodes=None):
    edgeways={}
    flows={}
    graph=defaultdict(dict);rng=random.Random(8201)
    for key,t,_,width,lanes in query:
        if any(t.get(k) in ("private","no","customers","delivery","destination","permit","agricultural") for k in ("access","vehicle","motor_vehicle","motorcar")):continue
        if t.get("highway")=="service" and (not public_services or t.get("service","") not in ("","alley","parking_aisle") or t.get("access:conditional") or t.get("motor_vehicle:conditional")):continue
        refs=ways[key][1];one=t.get("oneway","yes" if t.get("junction") in ("roundabout","circular") else "").lower()
        if one=="true":one="yes"
        for a,b in zip(refs,refs[1:]):
            if a not in nodes or b not in nodes or math.dist(nodes[a],nodes[b])<.03:continue
            if not play.covers(Point(nodes[a])) or not play.covers(Point(nodes[b])):continue
            offset=min(2.45,width*.23) if one not in ("yes","1","-1") or lanes>1 else 0
            if left_hand:offset=-offset
            if one!="-1":graph[a][b]=offset;edgeways[a,b]=key
            if one not in ("yes","1"):graph[b][a]=offset;edgeways[b,a]=key
            if place_nodes is not None:
                if one!="-1":flows[a,b]=1
                if one not in ("yes","1"):flows[b,a]=-1
    valid=roads.buffer(-.78);seeds=list(graph);circuits=[];known=set()
    if not seeds:return []
    # Try small complete blocks explicitly after the original search. Dense OSM
    # streets can contain dozens of survey vertices between two junctions.
    def paths():
        for _ in range(2200):
            start=rng.choice(seeds);path=[start];at=start
            for _ in range(rng.randint(5,30)):
                options=[b for b in graph[at] if b not in path]
                if not options:break
                at=rng.choice(options);path.append(at)
            if len(path)>=4:yield path,False
        if not circuits:
            for a in seeds:
                for b in graph[a]:
                    if len(graph[a])<2 and len(graph[b])<2:continue
                    for c in graph[b]:
                        if c!=a:yield [a,b,c],True
    for path,shortest in paths():
        start=path[0];at=path[-1]
        prev={at:None};queue=deque([at]);forbidden=set(path[1:-1])
        while queue and start not in prev:
            cur=queue.popleft()
            for n in graph[cur]:
                if n in forbidden or n in prev:continue
                prev[n]=cur;queue.append(n)
        if start not in prev:continue
        back=[];at=start
        while prev[at] is not None:back.append(at);at=prev[at]
        loop=path+list(reversed(back))[0:-1]
        key=frozenset(zip(loop,loop[1:]+loop[:1]))
        if key in known:continue
        known.add(key)
        if restrictions and not restrictions.permits(loop,edgeways):continue
        segments=[]
        for a,b in zip(loop,loop[1:]+loop[:1]):
            aa,bb=np.array(nodes[a]),np.array(nodes[b]);v=bb-aa;length=np.linalg.norm(v);v/=length
            offset=np.array([v[1],-v[0]])*graph[a][b]
            inset=min(4.6,length*.34);segments.append((aa+offset+v*inset,bb+offset-v*inset,v))
        points=[]
        for k,(a,b,v) in enumerate(segments):
            c,_,n=segments[(k+1)%len(segments)]
            points.extend([a,b])
            curve=np.linalg.norm(c-b)*.42
            for t in (.2,.4,.6,.8):
                u=1-t;points.append(u**3*b+3*u*u*t*(b+v*curve)+3*u*t*t*(c-n*curve)+t**3*c)
        line=LineString(points+[points[0]]).simplify(.15)
        if not 120<line.length<2700 or not valid.covers(line):continue
        # Metre-spaced samples give a continuous distance parameter shared by both players.
        count=math.ceil(line.length/1.75);ds=line.length/count
        stops=[]
        for index,control in enumerate(controls):
            pt=Point(control["x"],control["z"]);at=line.project(pt)
            if line.distance(pt)>3.9:continue
            a=line.interpolate((at-.65)%line.length);b=line.interpolate((at+.65)%line.length)
            yaw=math.degrees(math.atan2(b.x-a.x,b.y-a.y))
            if abs((yaw-control["yaw"]+180)%360-180)<42:stops.append(dict(at=round(at,3),control=index))
        circuits.append(dict(step=ds,points=[dict(x=round(q.x,2),y=round(q.y,2)) for i in range(count) for q in [line.interpolate(i*ds)]],stops=stops))
        route_edges=list(zip(loop,loop[1:]+loop[:1]))
        route_ways=[edgeways[a,b] for a,b in route_edges]
        if place_nodes is not None:
            circuits[-1]["roadSpans"]=road_spans(route_edges,edgeways,flows,ways,place_nodes)
        if decks and any(key in decks for key in route_ways):
            raw=np.array(points+[points[0]])
            distances=np.r_[0,np.cumsum(np.linalg.norm(np.diff(raw,axis=0),axis=1))]
            heights=[]
            for i,p in enumerate(circuits[-1]["points"]):
                j=int(np.searchsorted(distances,distances[-1]*i/count,side="right")-1)//6
                deck=decks.get(route_ways[j])
                heights.append(round((deck.height if deck else ground.height)(p["x"],p["y"]),3))
            circuits[-1]["elevations"]=heights
        if len(circuits)>=36:break
    if not circuits and not public_services:
        return bake(query,ways,nodes,play,roads,controls,left_hand,restrictions,decks,ground,True,place_nodes=place_nodes)
    if not circuits:print("No closed traffic circuit. Enlarge this area to include a connected block.")
    print("Directed traffic circuits:",len(circuits))
    return circuits
