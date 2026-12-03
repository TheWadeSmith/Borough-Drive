"""Find closed motor-vehicle circuits on directed OSM roads and round lane corners."""
from collections import defaultdict, deque
import math
import random
import re
import numpy as np
from shapely.geometry import Point, LineString
from carriageways import ambient_lane_offset, lane_offset, surface_level, travel_direction
from street_markings import unpainted_surface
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


def lane_edge_ends(points, line):
    """Station each directed edge end where the lane enters the next edge."""
    raw=np.asarray(points+[points[0]])
    raw_stations=np.r_[0,np.cumsum(np.linalg.norm(np.diff(raw,axis=0),axis=1))]
    retained=np.asarray(line.coords)
    stations=np.r_[0,np.cumsum(np.linalg.norm(np.diff(retained,axis=0),axis=1))]
    # Simplify keeps source vertices. Match in traversal order so a crossing
    # cannot project a transition onto another visit to the same location.
    indices=[0]
    index=0
    for point in retained[1:-1]:
        index+=1
        while not np.array_equal(raw[index],point):
            index+=1
        indices.append(index)
    indices.append(len(raw)-1)
    return np.interp(raw_stations[6::6],raw_stations[indices],stations)


def road_spans(edges,edgeways,flows,ways,place_nodes,edge_ends):
    spans=[]
    for (a,b),end in zip(edges,edge_ends):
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
        span["endMeters"]=float(end)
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

def approach_paint(tags, width, lanes, direction, control_tags=None):
    """Place stop/yield paint across the approach lanes with a known cross-section."""
    control_tags=control_tags or {}
    marking="yield_line" if control_tags.get("highway")=="give_way" else "stop_line"
    if unpainted_surface(tags) or any(t.get(marking)=="no" for t in (tags,control_tags)):
        return dict(unpaintedApproach=True)
    if (not surface_level(tags) or not 1<=lanes<=14 or not 2.4<=width/lanes<=4.2
            or tags.get("lanes:both_ways","0")!="0"
            or tags.get("oneway") in ("alternating","reversible")
            or any(k.startswith(("parking:", "cycleway:")) and v not in ("no","none","separate")
                   for k,v in tags.items()) or tags.get("cycleway") in ("lane","opposite_lane")):
        return {}
    one=travel_direction(tags)
    if one:
        return dict(paintSpan=round(width-.30,3),paintOffset=0.) if direction==one else {}
    # Split the through carriageway between the two legal approaches. Preserve
    # the former single-lane treatment if mapped counts conflict or are unknown.
    forward,backward=tags.get("lanes:forward"),tags.get("lanes:backward")
    if any(v is not None and (not v.isascii() or not v.isdecimal() or len(v)>2) for v in (forward,backward)):
        return {}
    if forward is not None and backward is not None and int(forward)+int(backward)!=lanes:
        return {}
    if forward is not None:
        forward=int(forward)
    elif backward is not None:
        forward=lanes-int(backward)
    elif lanes==2:
        forward=1
    else:
        return {}
    if not 0<forward<lanes:
        return {}
    approach_width=width*(forward if direction==1 else lanes-forward)/lanes
    return dict(paintSpan=round(approach_width-.30,3),paintOffset=round((width-approach_width)/2,3))


def controls_for(query,ways,nodes,node_tags,play,roads,buildings,left_hand=False,*,us_markings=False):
    controls=[];clusters=[]
    junction_degree=defaultdict(int)
    if us_markings:
        for key in dict.fromkeys(row[0] for row in query):
            refs=ways[key][1]
            for a,b in zip(refs,refs[1:]):
                if a!=b:
                    junction_degree[a]+=1
                    junction_degree[b]+=1
    for key,t,_,width,lanes in query:
        refs=ways[key][1];one=travel_direction(t) if us_markings else t.get("oneway","")
        for i,n in enumerate(refs):
            tag=node_tags.get(n,{})
            kind=tag.get("highway")
            if kind not in ("traffic_signals","stop","give_way") or not play.covers(Point(nodes[n])):continue
            direction=tag.get("traffic_signals:direction",tag.get("direction",""))
            for sign in (1,-1):
                if sign==1 and (one in (-1,"-1") or direction=="backward") or sign==-1 and (one in (1,"1","yes") or direction=="forward"):continue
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
                paint=approach_paint(t,width,lanes,sign,tag) if us_markings else {}
                if "paintSpan" in paint:
                    # A translated full-width bar needs a straight supporting approach. Bound
                    # its upstream reach at the first bend, junction or source-way endpoint.
                    reach=0.
                    k=j
                    while 0<=k<len(refs) and refs[k] in nodes:
                        delta=p-np.array(nodes[refs[k]])
                        along=float(np.dot(delta,v))
                        if along<=reach or abs(float(np.dot(delta,right)))>.15:
                            break
                        reach=min(60.,along)
                        if reach==60. or junction_degree[refs[k]]>2:
                            break
                        k-=sign
                    paint["paintRoom"]=round(max(0.,reach-.30),3)
                controls.append(dict(x=float(stop[0]),z=float(stop[1]),poleX=float(mast[0]),poleZ=float(mast[1]),yaw=yaw,
                    group=cluster,phase=int(abs(np.dot(v,clusters[cluster][1]))<.68),kind={"traffic_signals":0,"stop":1,"give_way":2}[kind],
                    **paint))
    return controls

def bake(query,ways,nodes,play,roads,controls,left_hand=False,restrictions=None,decks=None,ground=None,public_services=False,*,place_nodes=None,limit=36,attempts=2200,quiet=False,height_at=None):
    edgeways={}
    flows={}
    graph=defaultdict(dict);rng=random.Random(8201)
    for key,t,_,width,lanes in query:
        if any(t.get(k) in ("private","no","customers","delivery","destination","permit","agricultural") for k in ("access","vehicle","motor_vehicle","motorcar")):continue
        if t.get("highway")=="service" and (not public_services or t.get("service","") not in ("","alley","parking_aisle") or t.get("access:conditional") or t.get("motor_vehicle:conditional")):continue
        refs=ways[key][1];one=t.get("oneway","yes" if t.get("junction") in ("roundabout","circular") else "").lower()
        if one=="true":one="yes"
        if one=="reverse":one="-1"
        for a,b in zip(refs,refs[1:]):
            if a not in nodes or b not in nodes or math.dist(nodes[a],nodes[b])<.03:continue
            if not play.covers(Point(nodes[a])) or not play.covers(Point(nodes[b])):continue
            offset=ambient_lane_offset(width,lanes,one in ("yes","1","-1"),left_hand)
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
        for _ in range(attempts):
            start=rng.choice(seeds);path=[start];at=start
            for _ in range(rng.randint(5,30)):
                options=[b for b in graph[at] if b not in path]
                if not options:break
                at=rng.choice(options);path.append(at)
            if len(path)>=4:yield path,False
        if not circuits and not quiet:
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
            circuits[-1]["roadSpans"]=road_spans(route_edges,edgeways,flows,ways,place_nodes,lane_edge_ends(points,line))
        if height_at or decks and any(key in decks for key in route_ways):
            raw=np.array(points+[points[0]])
            distances=np.r_[0,np.cumsum(np.linalg.norm(np.diff(raw,axis=0),axis=1))]
            heights=[]
            for i,p in enumerate(circuits[-1]["points"]):
                j=int(np.searchsorted(distances,distances[-1]*i/count,side="right")-1)//6
                way=route_ways[min(j,len(route_ways)-1)]
                deck=decks.get(way) if decks else None
                y=height_at(way,p["x"],p["y"]) if height_at else (deck.height if deck else ground.height)(p["x"],p["y"])
                heights.append(round(y,3))
            circuits[-1]["elevations"]=heights
        if len(circuits)>=limit:break
    if not circuits and not public_services:
        return bake(query,ways,nodes,play,roads,controls,left_hand,restrictions,decks,ground,True,place_nodes=place_nodes)
    if not circuits and not quiet:print("No closed traffic circuit. Enlarge this area to include a connected block.")
    if not quiet:print("Directed traffic circuits:",len(circuits))
    return circuits

# A traffic route ID occupies one byte; 255 represents an inactive vehicle.
MAX_TRAFFIC_ROUTES = 255
HIGHWAYS = {"motorway", "motorway_link", "trunk", "trunk_link"}
RESTRICTED_ACCESS = {"private", "no", "customers", "delivery", "destination", "permit", "agricultural"}


def vehicle_access(tags):
    return not any(tags.get(k) in RESTRICTED_ACCESS for k in ("access", "vehicle", "motor_vehicle", "motorcar"))


def line_parts(geometry):
    if geometry.geom_type == "LineString":
        if not geometry.is_empty:
            yield geometry
    else:
        for part in getattr(geometry, "geoms", ()):
            yield from line_parts(part)


def _link_sides(main, links, *, merging=False):
    """Travel-relative sides of directed ramps at the shared junction."""
    dx, dz = np.subtract(main[3], main[2])
    sides = set()
    for link in links:
        x, z = np.subtract(link[3], link[2])
        side = (x*dz - z*dx) * (-1 if merging else 1)
        # A tangent or opposing arm does not identify a lane taper side.
        if x*dx + z*dz > 0 and abs(side) > .035 * math.hypot(dx, dz) * math.hypot(x, z):
            sides.add(1 if side > 0 else -1)
    return sides


def _portal_exit_lane_count(turns, side):
    name = "right" if side > 0 else "left"
    allowed = {name, "slight_"+name, "sharp_"+name}
    for index, turn in enumerate(reversed(turns) if side > 0 else turns):
        if not set(turn.split(";")) <= allowed:
            return index
    return len(turns)


def open_motorways(query, ways, nodes, play, roads, height, left_hand=False, restrictions=None, limit=48, *, controls=()):
    """Connect true outer-boundary portals through directed, shared OSM junctions."""
    from shapely import prepare
    from shapely.ops import unary_union
    from shapely.geometry import Polygon

    if play.is_empty or roads.is_empty or limit <= 0:
        return []
    polygons = (play,) if play.geom_type == "Polygon" else play.geoms
    outer = unary_union([poly.exterior for poly in polygons if isinstance(poly, Polygon)])
    inset = play.buffer(-4.7)
    lane_inset = play.buffer(-4.8)
    drivable = roads.buffer(-.65)
    prepare(play)
    prepare(drivable)
    edges = defaultdict(list)
    incoming = defaultdict(list)
    outgoing_links = defaultdict(list)
    layout = {}
    entries = []
    exits = set()

    motorway=[row for row in query if row[1].get("highway") in HIGHWAYS and vehicle_access(row[1])]
    edge_nodes=set()
    for key,_,_,_,_ in motorway:
        refs=ways[key][1]
        for a,b in zip(refs,refs[1:]):
            if a not in nodes or b not in nodes:
                continue
            for near,far in ((a,b),(b,a)):
                if near in edge_nodes:
                    continue
                at=Point(nodes[near])
                if outer.distance(at)<.005 and not play.covers(Point(nodes[far])):
                    edge_nodes.add(near)

    for key, tags, _, width, lanes in motorway:
        direction = travel_direction(tags)
        if direction == 0 and tags.get("highway") == "motorway" and not tags.get("oneway"):
            direction = 1
        layout[key] = (width, lanes, bool(direction))
        link = tags["highway"].endswith("_link") and bool(direction)
        refs = ways[key][1]
        for i, (a,b) in enumerate(zip(refs, refs[1:])):
            if a not in nodes or b not in nodes or math.dist(nodes[a], nodes[b]) < .03:
                continue
            center = LineString((nodes[a], nodes[b]))
            if not play.intersects(center):
                continue
            for cut, part in enumerate(line_parts(center.intersection(play))):
                if part.length < .03:
                    continue
                coords = list(part.coords)
                if center.project(Point(coords[0])) > center.project(Point(coords[-1])):
                    coords.reverse()
                pa,pb = coords[0],coords[-1]
                # Map an untouched point back to the real intersection. Synthetic ends
                # cannot cross a hole or join a parallel road with the same XY.
                start = a if math.dist(pa,nodes[a]) < .002 else (key,i,cut,0)
                end = b if math.dist(pb,nodes[b]) < .002 else (key,i,cut,1)
                before = (a in edge_nodes or not play.covers(Point(nodes[a]))) and outer.distance(Point(pa)) < .05
                after = (b in edge_nodes or not play.covers(Point(nodes[b]))) and outer.distance(Point(pb)) < .05
                for sign in (1,-1) if direction == 0 else (direction,):
                    u,v,origin,dest,enter,leave = (start,end,pa,pb,before,after) if sign == 1 else (end,start,pb,pa,after,before)
                    edge=(u,v,origin,dest,key,sign)
                    edges[u].append(edge)
                    incoming[v].append(edge)
                    if link:
                        outgoing_links[u].append(edge)
                    if enter: entries.append(edge)
                    if leave: exits.add((u,v,key))

    # Via-way restrictions do not name a single via node. Preserve the
    # junction at the start of the first via way so an only_* cannot leak
    # through any of its other exits.
    via_starts={}
    if restrictions:
        for rules in restrictions.starts.values():
            for _,_,via,_ in rules:
                if via and via[0] in ways:
                    via_starts[via[0]]=set(ways[via[0]][1])

    def can_turn(previous, following):
        if following[1] == previous[0]:
            return False
        a=np.asarray(previous[3])-previous[2]
        b=np.asarray(following[3])-following[2]
        if np.dot(a,b) < -.35*np.linalg.norm(a)*np.linalg.norm(b):
            return False
        if restrictions:
            for rule,node,via,targets in restrictions.starts.get(previous[4],()):
                if via:
                    # No via-way trips are synthesized until their complete
                    # movement can be represented. For only_* also omit every
                    # alternative exit at the affected source junction.
                    junction=via_starts.get(via[0])
                    if following[4]==via[0] or (rule.startswith("only_") and
                            (junction is None or previous[1] in junction)):
                        return False
                elif node == previous[1] and (following[4] in targets)==rule.startswith("no_"):
                    return False
        return True

    curb = -1 if left_hand else 1
    prefer_lane = max if curb > 0 else min
    lane_sets = {key: frozenset(range(count if one_way else 1))
                 for key, (_,count,one_way) in layout.items()}

    def known_link(edge):
        key = edge[4]
        return layout[key][2] and ways[key][0]["highway"].endswith("_link")

    def mainline(edge):
        return layout[edge[4]][2] and not known_link(edge)

    def turn_lanes(edge):
        key = edge[4]
        tags = ways[key][0]
        direction = "forward" if edge[5] == 1 else "backward"
        turns = tags.get("turn:lanes:"+direction, tags.get("turn:lanes", "")).split("|")
        return turns if len(turns) == layout[key][1] else ()

    def lane_join(a, b, available):
        """Propagate feasible lane ranks and retain the inverse for route emission."""
        if a[4:] == b[4:] and (a[1] not in outgoing_links or not mainline(a)):
            return available, 0, None
        old, new = len(lane_sets[a[4]]), len(lane_sets[b[4]])
        if mainline(a) and mainline(b):
            branches = _link_sides(b, outgoing_links.get(a[1], ()))
            turns = turn_lanes(a) if branches or old > new else ()
            low = _portal_exit_lane_count(turns, -1) if -1 in branches else 0
            high = old - (_portal_exit_lane_count(turns, 1) if 1 in branches else 0)
            sides = branches
            if old < new:
                ramps = (edge for edge in incoming.get(a[1], ()) if known_link(edge))
                sides = _link_sides(a, ramps, merging=True)
            elif old > new and turns:
                if turns[-1] == "merge_to_left":
                    sides = {1}
                elif turns[0] == "merge_to_right":
                    sides = {-1}
            # A right-side taper preserves lane numbers counted from the left.
            # If no side is evidenced, preserve distance in lanes from the curb.
            side = next(iter(sides)) if len(sides) == 1 else -curb
            shift = new-old if side < 0 else 0
            return frozenset(lane+shift for lane in available if low <= lane < high
                             and 0 <= lane+shift < new), shift, None

        # A verified ramp must use the adjacent lane bands on both ends.
        # If the route would later require a lane change, the search can still
        # consider another portal or a different approach with viable lanes.
        arrivals = lane_sets[b[4]]
        if mainline(a) and known_link(b):
            sides = _link_sides(a, (b,))
            if sides:
                side = next(iter(sides))
                reserved = max(1, _portal_exit_lane_count(turn_lanes(a), side))
                first = old-reserved if side > 0 else 0
                available = frozenset(lane for lane in available if first <= lane < first+reserved)
                if reserved == new:
                    return frozenset(lane-first for lane in available), -first, None
        elif known_link(a) and mainline(b):
            through = [edge for edge in incoming.get(b[0], ()) if mainline(edge)]
            main = through[0] if len(through) == 1 else b
            added = max(1, new-len(lane_sets[main[4]]))
            sides = _link_sides(main, (a,), merging=True)
            if sides:
                first = new-added if 1 in sides else 0
                if added == old:
                    return frozenset(lane+first for lane in available), first, None
                arrivals = frozenset(range(first,first+added))
        return (arrivals, 0, prefer_lane(available)) if available else (frozenset(), 0, None)

    def find_path(entry):
        initial = lane_sets[entry[4]]
        queue = deque([(((entry, 0, None),), initial)])
        visited = {(entry[:2], entry[4], initial)}
        while queue and len(visited) < 25000:
            path, available = queue.popleft()
            edge = path[-1][0]
            if (edge[0],edge[1],edge[4]) in exits:
                lane = prefer_lane(available)
                offsets = []
                for span, shift, prior_lane in reversed(path):
                    width, count, one_way = layout[span[4]]
                    offset = lane_offset(width, count, lane+.5) if one_way else curb*min(2.45,width*.23)
                    offsets.append(offset)
                    lane = lane-shift if prior_lane is None else prior_lane
                yield [span for span,_,_ in path], offsets[::-1]
                continue
            for following in edges.get(edge[1],()):
                if not can_turn(edge,following):
                    continue
                arrival, shift, prior_lane = lane_join(edge, following, available)
                key = (following[:2], following[4], arrival)
                if not arrival or key in visited:
                    continue
                visited.add(key)
                queue.append((path+((following, shift, prior_lane),), arrival))

    routes=[]
    used=set()
    for entry in entries:
        for path, offsets in find_path(entry):
            key=(entry[0],path[-1][1])
            if key in used:
                continue
            pieces=[]
            for i,(edge,offset) in enumerate(zip(path,offsets)):
                a,b=np.array(edge[2]),np.array(edge[3])
                vector=b-a;length=np.linalg.norm(vector);vector/=length
                lateral=np.array([vector[1],-vector[0]])*offset
                trim=min(4.6,length*.32)
                pieces.append((a+lateral+(trim*vector if pieces else -10*vector),
                    b+lateral-(trim*vector if i+1<len(path) else -10*vector),vector))
            shape=[]
            for i,(a,b,direction) in enumerate(pieces):
                if i:
                    prev=pieces[i-1]
                    curve=np.linalg.norm(a-prev[1])*.42
                    for t in (.2,.4,.6,.8):
                        s=1-t;shape.append(s**3*prev[1]+3*s*s*t*(prev[1]+prev[2]*curve)+3*s*t*t*(a-direction*curve)+t**3*a)
                shape.extend((a,b))
            center=LineString(shape)
            clipped=list(line_parts(center.intersection(lane_inset)))
            if len(clipped)!=1 or clipped[0].length<38:
                continue
            lane=clipped[0]
            if center.project(Point(lane.coords[0]))>center.project(Point(lane.coords[-1])):
                lane=LineString(list(lane.coords)[::-1])
            if max(outer.distance(Point(v)) for v in (lane.coords[0],lane.coords[-1]))>15 or not drivable.covers(lane):
                continue
            length=lane.length
            count=math.ceil(length/1.75);step=length/count
            points=[lane.interpolate(i*step) for i in range(count+1)]
            chord=LineString([(round(p.x,2),round(p.y,2)) for p in points])
            if not inset.covers(chord) or not drivable.covers(chord):
                continue
            # Monotonic source-segment choice keeps elevated decks resolved by
            # their source ways, even if a tunnel or opposite lane runs nearby.
            edge_lines=[LineString((edge[2],edge[3])) for edge in path]
            elevations=[]
            index=0
            for p in points:
                while index+1<len(path) and edge_lines[index+1].distance(p)+.02<edge_lines[index].distance(p):
                    index+=1
                elevations.append(round(height(path[index][4],p.x,p.y),3))
            stops=[]
            for index,control in enumerate(controls):
                location=Point(control["x"],control["z"])
                if lane.distance(location)>3.9:
                    continue
                at=lane.project(location)
                if not .65<at<length-.65:
                    continue
                a,b=lane.interpolate(at-.65),lane.interpolate(at+.65)
                yaw=math.degrees(math.atan2(b.x-a.x,b.y-a.y))
                if abs((yaw-control["yaw"]+180)%360-180)<42:
                    stops.append(dict(at=round(at,3),control=index))
            routes.append(dict(open=True,step=step,points=[dict(x=round(p.x,2),y=round(p.y,2)) for p in points],
                elevations=elevations,stops=stops,entryWay=entry[4],exitWay=path[-1][4],
                entryDirection=entry[5],exitDirection=path[-1][5]))
            used.add(key)
            if len(routes)>=limit:
                return routes
            # One continuous route per directed inlet. Other inlet lanes remain independent.
            break
    return routes


def append_municipal(path, query, ways, nodes, play, roads, height, *, left_hand=False, restrictions=None,
                     circuit_coverage=None):
    """Append distributed ambient routes to the same route table used by a saved core."""
    import json
    data=json.loads(path.read_text(encoding="utf-8"))
    # Keep core destinations. Only portals and regional routes are rebuilt here.
    core=[route for route in data["routes"] if not route.get("municipal") and (not route.get("open") or route.get("destinationRoute"))]
    spare=MAX_TRAFFIC_ROUTES-len(core)
    regional=open_motorways(query,ways,nodes,play,roads,height,left_hand,restrictions,
                            limit=min(48,spare),controls=data["controls"])
    regional.extend(distributed_circuits(query,ways,nodes,play,roads,data["controls"],height,left_hand,restrictions,
                                         budget=spare-len(regional),coverage=circuit_coverage))
    for route in regional:
        route["municipal"]=True
    data["routes"]=core+regional
    temp=path.with_suffix(".tmp")
    temp.write_text(json.dumps(data,separators=(",",":")),encoding="utf-8")
    temp.replace(path)
    return len(data["routes"])


def distributed_circuits(query,ways,nodes,play,roads,controls,height,left_hand,restrictions,*,budget,coverage=None):
    from shapely.geometry import box
    from shapely.strtree import STRtree

    routes=[]
    local=[item for item in query if item[1].get("highway") not in HIGHWAYS]
    tree=STRtree([item[2] for item in local])
    if not local or play.is_empty or roads.is_empty or budget<=0:
        return routes
    cell=560
    def cells(region):
        west,south,east,north=region.bounds
        return ((x,z) for x in range(math.floor(west/cell),math.ceil(east/cell))
                for z in range(math.floor(south/cell),math.ceil(north/cell)))
    scan=cells(play) if coverage is None else sorted({point for region in coverage for point in cells(region)})
    windows=[]
    for x,z in scan:
        neighborhood=box(x*cell-105,z*cell-105,(x+1)*cell+105,(z+1)*cell+105)
        indices=tree.query(neighborhood,predicate="intersects")
        if len(indices)>=3:
            windows.append((neighborhood,indices))
    # Budget the route table across the municipality, even if the viewport has
    # more populated cells than route IDs available in the multiplayer format.
    if len(windows)>budget:
        windows=[windows[(2*i+1)*len(windows)//(2*budget)] for i in range(budget)]
    for index,(neighborhood,indices) in enumerate(windows):
        per_cell=min(4,max(1,(budget-len(routes))//(len(windows)-index)))
        if len(routes)>=budget:
            break
        window=play.intersection(neighborhood).buffer(-6)
        window_roads=roads.intersection(window)
        if window_roads.is_empty:
            continue
        candidates=[local[i] for i in sorted(indices)]
        routes.extend(bake(candidates,ways,nodes,window,window_roads,controls,left_hand,
            restrictions,public_services=True,limit=per_cell,attempts=100,quiet=True,height_at=height))
    return routes
