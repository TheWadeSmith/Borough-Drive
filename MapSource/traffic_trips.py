"""Bounded civilian itineraries to mapped curbside arrivals on the core road network."""
from collections import defaultdict
from dataclasses import dataclass
import heapq
import math

import numpy as np
from shapely.geometry import LineString, MultiPoint, Point
from shapely.strtree import STRtree
from shapely.ops import nearest_points, unary_union

from carriageways import (PARALLEL_PARKING_WIDTH, curb_layout, curb_orientation, measured_width,
                          surface_level, travel_direction)
from traffic_routes import HIGHWAYS, RESTRICTED_ACCESS, road_spans

TRIP_LIMIT = 24
CURB_HALF_WIDTH = 1.30
CURB_HALF_LENGTH = 2.80
MIN_TRAVEL_LANE = 2.75
CURB_SETBACKS = (0., .15, .20, .25, .30, .35)
LOCAL_ROADS = {"primary", "secondary", "tertiary", "residential", "unclassified",
               "living_street", "primary_link", "secondary_link", "tertiary_link"}


PARKING_LANES = {"lane", "on_street", "street_side", "parallel", "marked"}
ALLOWED_PARKING_ACCESS = {"", "yes", "public", "permissive"}
ALLOWED_PARKING_CONDITIONS = ALLOWED_PARKING_ACCESS | {"free", "ticket", "disc", "fee"}
TRIP_ACCESS = ("access", "vehicle", "motor_vehicle", "motorcar")
CLOSED_TO_CIVILIANS = RESTRICTED_ACCESS | {"forestry", "emergency", "bus", "psv", "authorized"}


def permits_vehicle(tags, direction=0):
    suffix = ":forward" if direction==1 else ":backward" if direction==-1 else ""
    for key in TRIP_ACCESS:
        tag = key+suffix
        if (tags.get(tag,"").strip().lower() in CLOSED_TO_CIVILIANS
                or tag+":conditional" in tags
                or suffix and key+":conditional"+suffix in tags):
            return False
    return True


def vehicle_gate_open(tags):
    return (tags.get("locked")!="yes" and all(permits_vehicle(tags,sign) for sign in (0,1,-1))
            and any(tags.get(k) in ("yes","designated","permissive") for k in TRIP_ACCESS))


def known_oneway(tags):
    return (tags.get("oneway", "").lower() in ("", "yes", "true", "1", "no", "false", "0", "-1", "reverse")
            and not any(key.startswith(("oneway:conditional", "oneway:vehicle", "oneway:motor_vehicle", "oneway:motorcar"))
                        for key in tags))


def curb_parking_permitted(tags, side, *, metered=False):
    side = "left" if side<0 else "right"
    sides = (side,"both")
    layout=curb_layout(tags,side)
    orientation=curb_orientation(tags,side)
    if orientation not in ("","parallel"):
        return False
    if layout not in PARKING_LANES and not (layout=="yes" and orientation=="parallel" or metered and layout in ("","yes")):
        return False
    access_keys = ["parking", "parking:access", "parking:lane:access", "parking:condition:access"]
    condition_keys = ["parking:condition"]
    access_keys.extend(f"parking:{vehicle}" for vehicle in TRIP_ACCESS)
    for name in sides:
        access_keys.extend((f"parking:{name}:access",f"parking:lane:{name}:access",f"parking:condition:{name}:access"))
        condition_keys.extend((f"parking:condition:{name}",f"parking:{name}:condition"))
        access_keys.extend(f"{prefix}:{vehicle}" for prefix in (f"parking:{name}",f"parking:lane:{name}")
                           for vehicle in TRIP_ACCESS)
    if any(tags.get(key,"").strip().lower() not in ALLOWED_PARKING_ACCESS for key in access_keys):
        return False
    if any(tags.get(key,"").strip().lower() not in ALLOWED_PARKING_CONDITIONS for key in condition_keys):
        return False
    # Unknown timed restrictions cannot certify a public bay for an ambient trip.
    return not any(key.startswith("parking:") and ("conditional" in key or "restriction" in key)
                   and (not {"left", "right"}.intersection(key.split(":")) or side in key.split(":"))
                   for key in tags)


def physical_parking_width(tags, side, *, metered=False):
    side = "left" if side<0 else "right"
    sides = (side,"both")
    prefixes = tuple(key for name in sides for key in (f"parking:{name}",f"parking:lane:{name}"))
    value = curb_layout(tags,side)
    layout = {value} if value else set()
    absent = {"no","none","separate","no_parking","no_stopping","no_standing"}
    angled = {"diagonal","angled","perpendicular"}
    orientation = {curb_orientation(tags,side)}-{""}
    if layout=={"yes"} and (orientation=={"parallel"} or metered):layout={"parallel"}
    if not layout or layout<=absent:
        return 0
    if layout&absent or layout-(PARKING_LANES|angled):
        return None
    for level in (prefixes[:2],prefixes[2:],("parking",)):
        values = [measured_width(tags[key+":width"]) for key in level if key+":width" in tags]
        if values:
            return values[0] if values[0] and all(v==values[0] for v in values) else None
    return PARALLEL_PARKING_WIDTH if not layout&angled and orientation<={"parallel"} else None


def travel_lanes(tags, width, lanes, direction, left):
    """Locate the outer travel lane after accounting for tagged parking bands."""
    one_way = travel_direction(tags)!=0
    count = max(lanes,1 if one_way else 2)
    driving_side = -1 if left else 1
    curb_side = direction*driving_side
    near = physical_parking_width(tags,curb_side)
    far = physical_parking_width(tags,-curb_side)
    if near is None or far is None or near+far>=width:
        return None
    if not near and not far:
        old_offset = min(2.45,width*.23) if not one_way or lanes>1 else 0
        return driving_side*old_offset
    lane = (width-near-far)/count
    return driving_side*(width/2-near-lane/2)


def curb_leaves_lanes(tags, side, width, lanes, lateral, travel_offset, forward_side):
    count = max(lanes,1 if travel_direction(tags) else 2)
    far = physical_parking_width(tags,-side)
    if far is None:
        return False
    width_left = width/2-far+lateral-CURB_HALF_WIDTH
    through_gap = abs(lateral*forward_side-travel_offset)
    return width_left>=MIN_TRAVEL_LANE*count and through_gap>=CURB_HALF_WIDTH+.95


def curb_vehicle_sweep(line, start, end_heading=None):
    """Sweep a passenger car's full rectangle along the rounded approach."""
    count = max(1,math.ceil((line.length-start)/.7))
    poses = []
    for i in range(count+1):
        d = start+(line.length-start)*i/count
        center = np.asarray(line.interpolate(d).coords[0])
        u = np.asarray(line.interpolate(min(line.length,d+1.7)).coords[0])
        v = np.asarray(line.interpolate(max(0,d-1.7)).coords[0])
        axis = u-v
        axis = axis/np.linalg.norm(axis)
        if end_heading is not None:
            parking_blend=max(0,1-(line.length-d)/3)
            axis=axis*(1-parking_blend)+np.asarray(end_heading)*parking_blend
            axis=axis/np.linalg.norm(axis)
        right = np.array([axis[1],-axis[0]])
        poses.append([center+a*CURB_HALF_LENGTH*axis+b*CURB_HALF_WIDTH*right
                      for a in (-1,1) for b in (-1,1)])
    return unary_union([MultiPoint(a+b).convex_hull for a,b in zip(poses,poses[1:])])


def curb_pull_in(start, axis, shift):
    for t in (0,.2,.4,.6,.8,1):
        yield start+12*t*axis+shift*(t*t*(3-2*t))


def curb_candidate(way, index, side, center, mid, tangent, tags, width, lanes, left,
                   view, pavement, blocked, barriers=None):
    """Keep a tagged curb bay only when an inset fits without taking the travel lanes."""
    if not curb_parking_permitted(tags,side):
        return None
    way_direction = travel_direction(tags)
    driving_side = -1 if left else 1
    if way_direction and lanes>1 and side!=way_direction*driving_side:
        return None
    direction = way_direction or side*driving_side
    forward = np.asarray(tangent)*direction
    right = np.array([forward[1],-forward[0]])
    offset = travel_lanes(tags,width,lanes,direction,left)
    if offset is None:
        return None
    mid = np.asarray(mid)
    outward = right*side*direction
    nominal = np.asarray(center)
    curb_distance = float((nominal-mid)@outward)
    start = mid-12*forward+offset*right
    linear_end = mid+offset*right
    for inset in CURB_SETBACKS:
        if not curb_leaves_lanes(tags,side,width,lanes,curb_distance-inset,offset,side*direction):
            continue
        target = nominal-inset*outward
        shift = target-linear_end
        approach = LineString(list(curb_pull_in(start,forward,shift)))
        swept = curb_vehicle_sweep(approach,0,forward)
        if (not view.covers(swept) or not pavement.covers(swept) or blocked.intersects(swept)
                or barriers is not None and len(barriers.query(swept,predicate="intersects"))):
            continue
        return dict(id=f"{way}/{side}/{index}",way=str(way),center=tuple(target),
                    direction=tuple(forward),inset=inset)
    return None


@dataclass(frozen=True)
class Edge:
    a: str
    b: str
    way: str
    direction: int
    length: float
    offset: float

    @property
    def key(self):
        return self.a, self.b, self.way


def route_graph(query, ways, nodes, play, left_hand, blocked_nodes):
    incoming = defaultdict(list)
    by_way = defaultdict(list)
    seen = set()
    for way, tags, _, width, lanes in query:
        if (tags.get("highway") not in LOCAL_ROADS or tags.get("highway") in HIGHWAYS
                or not surface_level(tags) or not permits_vehicle(tags)
                or not known_oneway(tags)):
            continue
        direction = travel_direction(tags)
        refs = ways[way][1]
        for a, b in zip(refs, refs[1:]):
            if a not in nodes or b not in nodes or a in blocked_nodes or b in blocked_nodes:
                continue
            source, target = nodes[a], nodes[b]
            length = math.dist(source, target)
            if length < .25 or not play.covers(LineString([source, target])):
                continue
            for sign in (direction,) if direction else (1,-1):
                if not permits_vehicle(tags,sign):
                    continue
                offset = travel_lanes(tags,width,lanes,sign,left_hand)
                if offset is None:
                    continue
                edge = Edge(a,b,way,sign,length,offset) if sign == 1 else Edge(b,a,way,sign,length,offset)
                if edge.key in seen:
                    continue
                seen.add(edge.key)
                incoming[edge.b].append(edge)
                by_way[way].append(edge)
    return incoming, by_way


def turn_filter(restrictions, ways):
    """Use node restrictions and omit ambiguous via-way movements conservatively."""
    by_origin = restrictions.starts if restrictions else {}
    via_starts = {}
    for rules in by_origin.values():
        for _, _, via, _ in rules:
            if via and via[0] in ways and via[0] not in via_starts:
                via_starts[via[0]] = set(ways[via[0]][1])

    def permits(first, second):
        if first.a == second.b:
            return False
        for rule, via_node, via_ways, targets in by_origin.get(first.way, ()):
            only = rule.startswith("only_")
            if via_ways:
                junctions = via_starts.get(via_ways[0])
                if second.way == via_ways[0] or only and (junctions is None or first.b in junctions):
                    return False
                continue
            if via_node != first.b:
                continue
            matched = second.way in targets
            if first.way == second.way and rule.endswith("u_turn"):
                matched = first.a == second.b
            if matched != only:
                return False
        return True

    return permits


def ground_place_tags(place, ways, node_tags, relation_tags):
    kind, _, key = place["osm"].partition("/")
    if kind=="way":
        return ways.get(key,({},()))[0]
    return (relation_tags if kind=="relation" else node_tags).get(key,{})


def ground_place(tags):
    return (tags.get("level","") in ("","0","0.0") and tags.get("layer","") in ("","0")
            and tags.get("location") not in ("underground","basement","roof","rooftop","overground")
            and tags.get("access") not in ("no","private") and tags.get("tunnel") in (None,"","no")
            and (tags.get("indoor") not in ("yes","room","area") or tags.get("level") in ("0","0.0")))


def pedestrian_evidence(curb, place, walking, buildings, hazards, barriers):
    direct = LineString([curb,place])
    exterior = direct.difference(buildings) if buildings is not None else direct
    if exterior.is_empty or exterior.geom_type!="LineString" or Point(exterior.coords[0]).distance(curb)>.05:
        return None
    if Point(exterior.coords[-1]).distance(place)>.05 and not buildings.covers(place):
        return None
    if hazards is not None and hazards.intersects(exterior):
        return None
    if barriers is not None and len(barriers.query(exterior,predicate="intersects")):
        return None
    if walking is not None:
        frontage = Point(exterior.coords[-1])
        corridor = exterior.buffer(2.2,cap_style="square")
        local = walking.intersection(corridor)
        if buildings is not None:
            local = local.difference(buildings)
        if hazards is not None:
            local = local.difference(hazards)
        if barriers is not None:
            local = local.difference(unary_union(barriers.geometries[barriers.query(corridor,predicate="intersects")]))
        parts = (local,) if local.geom_type=="Polygon" else getattr(local,"geoms",())
        for part in parts:
            if part.geom_type!="Polygon" or part.area<1 or part.distance(curb)>4 or part.distance(frontage)>3.5:
                continue
            links = [LineString([end,nearest_points(end,part)[1]]) for end in (curb,frontage)]
            if any(buildings is not None and buildings.intersection(link).length>.05
                   or hazards is not None and hazards.intersects(link)
                   or barriers is not None and len(barriers.query(link,predicate="intersects")) for link in links):
                continue
            return "checked generated same-side pedestrian connection"
    return "nearby curb; pedestrian connection unverified"


def barrier_shapes(rows):
    return STRtree([line.buffer(row.width/2,cap_style="flat") for row in rows for line in row.lines])


def trip_barriers(rows, nodes, node_tags):
    shapes = list(barrier_shapes(rows).geometries)
    gates = {"gate","lift_gate","swing_gate","chain","bollard","cycle_barrier","kissing_gate"}
    for node,tags in node_tags.items():
        if node not in nodes or tags.get("barrier") not in gates or vehicle_gate_open(tags):
            continue
        width=measured_width(tags.get("width")) or 1.8
        shapes.append(Point(nodes[node]).buffer(width/2))
    return STRtree(shapes)


def destination_options(places, bays, by_way, nodes, occupied, ways, node_tags, relation_tags,
                        walking, buildings, hazards, barriers):
    named = [p for p in places if p.get("osm") and p.get("name","").strip() and p.get("icon")
             and ground_place(p) and ground_place(ground_place_tags(p,ways,node_tags,relation_tags))]
    positions = [Point(p["x"],p["z"]) for p in named]
    index = STRtree(positions)
    for bay in bays:
        center = np.asarray(bay["center"])
        travel = np.asarray(bay["direction"])
        point = Point(center)
        for edge in by_way.get(bay["way"], ()):
            origin = np.asarray(nodes[edge.a])
            axis = (np.asarray(nodes[edge.b]) - origin) / edge.length
            if axis @ travel < .98:
                continue
            normal = np.asarray([axis[1],-axis[0]])
            station = float((center-origin) @ axis)
            side = float((center-origin) @ normal)
            # Room to ease into the bay before stopping. Do not finish at a junction.
            if not 18 < station < edge.length-7 or abs(side-edge.offset) < 1.5:
                continue
            if occupied and occupied(point):
                continue
            near = []
            for i in index.query(point,predicate="dwithin",distance=32):
                displacement = np.array([named[i]["x"],named[i]["z"]])-origin
                if (displacement @ normal)*side <= 0:
                    continue
                access = pedestrian_evidence(point,positions[i],walking,buildings,hazards,barriers)
                if not access or ("unverified" in access and
                        ground_place_tags(named[i],ways,node_tags,relation_tags).get("indoor") in ("yes","room","area")):
                    continue
                near.append((positions[i].distance(point),named[i]["osm"],named[i],access))
            if near:
                distance, _, place, access = min(near,key=lambda item:item[:2])
                yield distance, bay, place, edge, station, access


def incoming_paths(end, end_station, incoming, permits):
    costs = {end.key:end_station}
    follow = {}
    pending = [(end_station, end.key, end)]
    while pending:
        cost, _, edge = heapq.heappop(pending)
        if cost != costs[edge.key]:
            continue
        if 125 <= cost <= 700 and edge.length >= 13 and edge.way != end.way:
            path = [edge]
            while path[-1].key in follow:
                path.append(follow[path[-1].key])
            if len({item.a for item in path}) == len(path):
                yield path
        for prior in incoming.get(edge.a, ()):
            next_cost = cost+prior.length
            if next_cost > 700 or next_cost >= costs.get(prior.key,math.inf) or not permits(prior,edge):
                continue
            costs[prior.key] = next_cost
            follow[prior.key] = edge
            heapq.heappush(pending,(next_cost,prior.key,prior))


def route_geometry(path, nodes, end_station, arrival):
    points, starts, turns = [], [], []
    distance = 0.
    def push(point):
        nonlocal distance
        if points:
            distance += math.dist(points[-1],point)
        points.append(point)

    for i, edge in enumerate(path):
        origin = np.asarray(nodes[edge.a])
        direction = (np.asarray(nodes[edge.b])-origin)/edge.length
        normal = np.array([direction[1],-direction[0]])
        offset = normal*edge.offset
        inset = min(4.6,edge.length*.34)
        first = origin+offset+direction*(max(5.,inset) if i==0 else inset)
        last = origin+offset+direction*(end_station-12 if i==len(path)-1 else edge.length-inset)
        if i:
            prev, turn_start = points[-1], distance
            curve = np.linalg.norm(first-prev)*.42
            for t in (.2,.4,.6,.8):
                u = 1-t
                push(u**3*prev+3*u*u*t*(prev+prev_direction*curve)+3*u*t*t*(first-direction*curve)+t**3*first)
            push(first)
            turns.append((turn_start,distance,prev,first))
        else:
            push(first)
        starts.append(distance)
        push(last)
        prev_direction = direction
    shift = arrival-(last+direction*12)
    for point in list(curb_pull_in(last,direction,shift))[1:]:
        push(point)
    return LineString(points), [*starts[1:],distance], turns


def route_elevations(points, step, path, ends, turns, nodes, height_at):
    transitions = []
    for (first,second),(start,end,a,b) in zip(zip(path,path[1:]),turns):
        joint=nodes[first.b]
        if abs(height_at(first.way,*joint)-height_at(second.way,*joint))>.4:
            return None
        transitions.append((start,end,height_at(first.way,*a),height_at(second.way,*b)))

    heights = []
    edge_index = 0
    for i,(x,z) in enumerate(points):
        station = i*step
        while edge_index+1<len(path) and station>=ends[edge_index]:
            edge_index += 1
        if edge_index<len(transitions) and station>=transitions[edge_index][0]:
            start,end,low,high=transitions[edge_index]
            height=high if end<=start else low+(high-low)*(station-start)/(end-start)
        else:
            height=height_at(path[edge_index].way,x,z)
        if not math.isfinite(height) or heights and abs(heights[-1]-height)>max(.24,step*.18):
            return None
        heights.append(round(height,3))
    return heights


def route_stops(line, controls):
    stops = []
    for index, control in enumerate(controls):
        at = Point(control["x"],control["z"])
        if line.distance(at)>3.9:
            continue
        station = line.project(at)
        if not .65 < station < line.length-.65:
            continue
        before, after = line.interpolate(station-.65), line.interpolate(station+.65)
        yaw = math.degrees(math.atan2(after.x-before.x,after.y-before.y))
        if abs((yaw-control["yaw"]+180)%360-180)<42:
            stops.append(dict(at=round(station,3),control=index))
    return stops


def bake_trips(query, ways, nodes, play, roads, controls, places, bays, parked, restrictions,
               left_hand=False, limit=TRIP_LIMIT, node_tags=None, arrival_roads=None, *, height_at,
               relation_tags=None, walking=None, buildings=None, hazards=None, barriers=None):
    """Find multiple lawful origin/POI pairs while keeping the shared route table small."""
    if limit<=0 or not places or not bays or play.is_empty:
        return []
    blocked_nodes = {node for node,tags in (node_tags or {}).items()
                     if tags.get("barrier") not in (None,"no","entrance","kerb")
                     and not vehicle_gate_open(tags)}
    incoming, by_way = route_graph(query,ways,nodes,play,left_hand,blocked_nodes)
    permits = turn_filter(restrictions,ways)
    from parking_sites import CURB_CAR_LENGTH, CURB_CAR_WIDTH, TRAFFIC_SIDE_CLEARANCE, orient, rect
    solid = STRtree([Point(c["x"],c["z"]) for c in parked])
    curb_cars = STRtree([rect((c["x"],c["z"]),orient(c["yaw"]),CURB_CAR_WIDTH,CURB_CAR_LENGTH)
                        for c in parked if c.get("role")=="curb"])
    occupied = lambda point: len(solid.query(point,predicate="dwithin",distance=5))>0
    valid = roads.buffer(-.78)
    arrival_roads = roads if arrival_roads is None else arrival_roads
    options = sorted(destination_options(places,bays,by_way,nodes,occupied,ways,node_tags or {},relation_tags or {},
                                         walking,buildings,hazards,barriers),
                     key=lambda row:(row[0],row[2]["osm"],row[1]["id"]))
    trips, used_bays, explored = [], set(), defaultdict(int)
    origins = defaultdict(list)
    for _, bay, place, final, end_station, access in options:
        arrival = np.asarray(bay["center"])
        if bay["id"] in used_bays or origins[place["osm"]] or explored[place["osm"]]>=4:
            continue
        explored[place["osm"]] += 1
        for attempt, path in enumerate(incoming_paths(final,end_station,incoming,permits)):
            if attempt>=60:
                break
            start = nodes[path[0].a]
            if any(math.dist(start,p)<70 for p in origins[place["osm"]]):
                continue
            line, ends, turns = route_geometry(path,nodes,end_station,arrival)
            if line.length<100 or not line.is_simple or not play.covers(line) or not valid.covers(line):
                continue
            count = math.ceil(line.length/1.75)
            step = line.length/count
            points = [tuple(round(v,2) for v in line.interpolate(i*step).coords[0]) for i in range(count+1)]
            sampled = LineString(points)
            if not play.covers(sampled) or not valid.covers(sampled):
                continue
            sweep = curb_vehicle_sweep(sampled,max(0,sampled.length-12),bay["direction"])
            if (not arrival_roads.covers(sweep)
                    or barriers is not None and barriers.query(sweep,predicate="intersects").size
                    or curb_cars.query(sweep,predicate="intersects").size
                    or curb_cars.query(sampled,predicate="dwithin",distance=TRAFFIC_SIDE_CLEARANCE).size):
                continue
            elevations = route_elevations(points,step,path,ends,turns,nodes,height_at)
            if elevations is None:
                continue
            edges = [(e.a,e.b) for e in path]
            edgeways = {(e.a,e.b):e.way for e in path}
            flows = {(e.a,e.b):e.direction for e in path}
            trips.append(dict(open=True,destinationRoute=True,step=step,points=[dict(x=x,y=y) for x,y in points],
                stops=route_stops(line,controls),elevations=elevations,roadSpans=road_spans(edges,edgeways,flows,ways,{},ends),
                trip=dict(placeId=place["osm"],name=place["name"],arrivalId=bay["id"],
                          arrivalWay=final.way,arrivalKind="mapped curb near place",access=access,
                          curbInset=bay["inset"],arrivalForwardX=round(bay["direction"][0],5),
                          arrivalForwardZ=round(bay["direction"][1],5),distanceToPlace=round(math.dist(arrival,(place["x"],place["z"])),2))))
            used_bays.add(bay["id"])
            origins[place["osm"]].append(start)
            if len(trips)>=min(limit,TRIP_LIMIT):
                return trips
            if len(origins[place["osm"]])>=2:
                break
    return trips
