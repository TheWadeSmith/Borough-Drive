"""Street-edge details and traffic fixtures grounded in mapped US roads."""
import math
import re
from collections import defaultdict
from itertools import combinations

from shapely import prepare, union_all
from shapely.geometry import LineString, Point
from shapely.strtree import STRtree

from carriageways import measured_width, surface_level, travel_direction

ARTERIAL = {"trunk", "primary", "secondary", "tertiary"}
PUBLIC = ARTERIAL | {"residential", "unclassified", "living_street"}
SIGN_HALF_WIDTH = .305
ACCESS_KEYS = ("access", "vehicle", "motor_vehicle", "motorcar")
RESTRICTED = {"private", "no", "customers", "delivery", "destination", "permit", "agricultural"}


def public_road(tags):
    return (tags.get("highway") in PUBLIC and surface_level(tags)
            and all(tags.get(key) not in RESTRICTED and not tags.get(key+":conditional")
                    for key in ACCESS_KEYS))


def lines(geometry):
    if geometry.geom_type == "LineString":
        yield geometry
    for part in getattr(geometry, "geoms", ()):
        yield from lines(part)


def ramp_edge_openings(query, ways, nodes):
    """Reserve the actual shared travel strip where a mapped ramp joins another road."""
    rows = defaultdict(list)
    ramp_nodes = set()
    for key,tags,line,width,_ in query:
        if key not in ways:
            continue
        rows[key].append((line,width))
        refs = ways[key][1]
        if refs and tags.get("highway","").endswith("_link"):
            ramp_nodes.update((refs[0],refs[-1]))
    junctions = defaultdict(dict)
    for key in rows:
        tags,refs = ways[key]
        for i,node in enumerate(refs):
            if node in ramp_nodes and node in nodes:
                neighbors = set(refs[max(0,i-1):i]) | set(refs[i+1:i+2])
                junctions[node][key] = (tags.get("highway","").endswith("_link"),neighbors)
    cuts = defaultdict(list)
    for node,incident in junctions.items():
        if len(set().union(*(adjacent for _,adjacent in incident.values()))) < 3:
            continue
        q = Point(nodes[node])
        strips = {}
        for key in incident:
            strips[key] = union_all([line.buffer(width/2, cap_style="flat", quad_segs=2)
                                     for line,width in rows[key] if line.distance(q) < .02])
        # A single way may later pass over this ramp. Select only the shared
        # pavement connected to the actual junction node, at either road's grade.
        for k1,k2 in combinations(incident,2):
            if not (incident[k1][0] or incident[k2][0]):
                continue
            overlap = strips[k1].intersection(strips[k2])
            for part in getattr(overlap,"geoms",(overlap,)):
                if part.geom_type=="Polygon" and part.distance(q)<.02:
                    cuts[k1].append(part)
                    cuts[k2].append(part)
    return {key:union_all(parts) for key,parts in cuts.items()}


def _edge_line_plan(tags, width, lanes, left_hand):
    # 11th ed. MUTCD 3B.09-10. A "trunk" tag alone does not establish an
    # expressway. Use rural context and daily volume for the rural warrant.
    kind = tags.get("highway")
    freeway = kind in ("motorway", "motorway_link")
    expressway = tags.get("expressway") == "yes"
    rural = tags.get("rural") == "yes" or tags.get("urban") == "no"
    volume = str(tags.get("aadt", tags.get("adt", "")))
    widths = {}
    for side in ("left", "right"):
        shoulder = tags.get("shoulder:"+side, tags.get("shoulder"))
        measured = measured_width(tags.get("shoulder:"+side+":width") or tags.get("shoulder:width"))
        if measured and shoulder not in ("no", "none", "0") and (shoulder not in ("left","right") or shoulder == side):
            widths[side] = measured
    # The motorway width owner already excludes shoulders. Other OSM roads
    # can include both shoulders in the total mapped width.
    included = {} if freeway or measured_width(tags.get("width:carriageway")) else widths
    traveled = width - sum(included.values())
    rural_warrant = (rural and kind in ARTERIAL and traveled >= 6.096
                     and volume.isdecimal() and len(volume) <= 9 and int(volume) >= 3000)
    highway_edges = freeway or expressway or rural_warrant
    if not highway_edges and (kind not in ARTERIAL or not widths):
        return
    if traveled < max(2.4, lanes * 2.5):
        return
    direction = travel_direction(tags)
    for side, sign in (("left", 1), ("right", -1)):
        if tags.get("parking:"+side, tags.get("parking:both")) in ("lane", "street_side", "on_street", "parallel", "marked"):
            continue
        if tags.get("cycleway:"+side,tags.get("cycleway:both",tags.get("cycleway"))) in ("lane", "shared_lane", "share_busway"):
            continue
        if not highway_edges and not .55 <= widths.get(side,0.) <= 4.:
            continue
        # Keep the full 6-inch stroke inside paved travel width. Color is
        # relative to legal travel, including ways mapped in reverse.
        inset = included.get(side, 0.)
        color = "yellow" if sign == (-direction if left_hand else direction) else "white"
        yield sign * (width/2 - inset - .0762), color, inset, highway_edges


def us_edge_lines(line, width, tags, junctions, surface, *, lanes, left_hand=False, defer_surveyed_shoulders=False, edge_opening=None):
    for offset, color, _, highway_edges in _edge_line_plan(tags, width, lanes, left_hand):
        if defer_surveyed_shoulders and not highway_edges and public_road(tags):
            continue
        paint = line.offset_curve(offset).buffer(.0762,cap_style="flat").intersection(surface).difference(junctions)
        if edge_opening is not None:
            paint = paint.difference(edge_opening)
        if not paint.is_empty:
            yield paint, color


def edges(roads, kerbs, openings, junctions, query, by_way, *, ramp_openings=None):
    from street_markings import us_paint_allowed
    # Kerb finish and surveyed shoulder strips use the final driveway and stall cuts.
    kerb_edge = union_all([kerb.buffer(.28, cap_style="flat") for kerb in kerbs])
    yield "kerb", kerb_edge.intersection(roads).difference(openings)
    for way, tags, line, width, lanes in query:
        own=by_way.get(way)
        if own is None or own.is_empty or not public_road(tags) or not us_paint_allowed(tags):
            continue
        for offset, color, inset, highway_edges in _edge_line_plan(tags, width, lanes, False):
            if highway_edges:
                continue
            paint = line.offset_curve(offset).buffer(.0762,cap_style="flat")
            if ramp_openings and way in ramp_openings:
                paint=paint.difference(ramp_openings[way])
            yield color, paint.intersection(own).intersection(roads).difference(openings.buffer(inset)).difference(junctions)


def offset(point, along, across, advance=0., lateral=0.):
    return Point(point.x + along[0]*advance + across[0]*lateral,
                 point.y + along[1]*advance + across[1]*lateral)


def curb(centre, along, right, road):
    ray = LineString([centre, offset(centre, along, right, lateral=24.)])
    for part in lines(ray.intersection(road)):
        if part.distance(centre) < .04 and .9 < part.length < 22:
            return max((Point(part.coords[i]) for i in (0, -1)), key=centre.distance)
    return None


def roadside(edge, along, right, span, radius, bounds, occupied_surface, walks, positions):
    for shift in (.55, .85, 1.25, 1.7, 2.15):
        at = offset(edge, along, right, lateral=shift)
        footprint = LineString([offset(at, along, right, lateral=-span),
                                offset(at, along, right, lateral=span)]).buffer(radius) if span else at.buffer(radius)
        if (not bounds.covers(footprint) or occupied_surface.intersects(footprint)
                or any(at.distance(old) < 1.65 for old in positions)):
            continue
        if walks.intersects(footprint):
            for side in (1, -1):
                passage = offset(at, along, right, lateral=side * (span + radius + .68))
                corridor = LineString([offset(passage, along, right, advance=d) for d in (-.8, .8)]).buffer(.61, cap_style="flat")
                if walks.covers(corridor) and not occupied_surface.intersects(corridor):
                    break
            else:
                continue
        return at
    return None


def overhead(controls, query, ways, nodes, node_tags, road, blocked, walks, bounds, arm_clearance, ground, occupied):
    approaches = {}
    for way, tags, line, width, _ in query:
        if not public_road(tags):
            continue
        name = tags.get("name") or tags.get("ref")
        if not name:
            continue
        refs = ways[way][1]
        flow = travel_direction(tags)
        for i, key in enumerate(refs):
            if (key not in nodes or node_tags.get(key, {}).get("highway") != "traffic_signals"
                    or node_tags[key].get("button_operated") == "yes"):
                continue
            for sign in (1, -1):
                j = i + sign
                if not 0 <= j < len(refs) or refs[j] not in nodes:
                    continue
                x, z = (b-a for a,b in zip(nodes[key],nodes[refs[j]]))
                length = math.hypot(x,z)
                if length > .25:
                    approaches.setdefault(key, []).append((name, x/length, z/length, flow in (0, sign), line, width))
    keys = [key for key, arms in approaches.items() if len({name for name, *_ in arms}) > 1]
    junctions = STRtree([Point(nodes[key]) for key in keys])
    positions = [*occupied, *(Point(c["poleX"], c["poleZ"]) for c in controls)]
    for area in (road, blocked, walks, bounds, arm_clearance):
        prepare(area)
    for control in controls:
        if control["kind"] != 0:
            continue
        yaw = math.radians(control["yaw"])
        along, right = (math.sin(yaw), math.cos(yaw)), (math.cos(yaw), -math.sin(yaw))
        origin = offset(Point(control["x"], control["z"]), along, right, advance=3.7)
        hits = junctions.query(origin, predicate="dwithin", distance=.04)
        if not len(hits):
            continue
        key = min((keys[i] for i in hits), key=lambda k: (math.dist(nodes[k], (origin.x, origin.y)), k))
        # A far-side head follows the continuing approach, not a nearby road
        # crossing its projected axis past a T junction.
        continuations = [(line, width) for _, x, z, outgoing, line, width in approaches[key]
                         if outgoing and x*along[0]+z*along[1] > .8]
        if not continuations:
            continue
        node = Point(nodes[key])
        for advance in (10., 12., 15., 18., 21.):
            centre = offset(node, along, right, advance=advance)
            if not any(line.distance(centre) < min(2.25, width*.25) for line, width in continuations):
                continue
            edge = curb(centre, along, right, road)
            if edge is None:
                continue
            head = offset(edge, along, right, lateral=-min(1.75, centre.distance(edge)*.57))
            if not road.covers(head.buffer(.32)):
                continue
            pole = roadside(edge, along, right, 0., .21, bounds, blocked, walks, positions)
            if pole is None:
                continue
            arm = LineString([pole, head])
            if not 1.5 <= arm.length <= 11 or arm_clearance.intersects(arm.buffer(.28)):
                continue
            samples = [arm.interpolate(i/math.ceil(arm.length*4), normalized=True)
                       for i in range(math.ceil(arm.length*4)+1)]
            grades = [ground.height(p.x, p.y) for p in samples if road.covers(p)]
            if not grades:
                continue
            head_y = max(grades) + 5.25 + .64
            height = head_y - (ground.height(pole.x, pole.y) + .12)
            if not 5.0 <= height <= 8. or head_y + .64 - min(grades) > 7.75:
                continue
            control.update(mastX=pole.x, mastZ=pole.y, mastSpan=arm.length, mastHeight=height)
            positions.append(pole)
            break
    return positions


def posted_speed_tag(tags, direction):
    side = "forward" if direction == 1 else "backward"
    if any(tags.get(field) for field in ("maxspeed:conditional", "maxspeed:"+side+":conditional", "maxspeed:variable")):
        return None
    return tags.get("maxspeed:"+side, tags.get("maxspeed"))


def posted_mph(tags, direction):
    posted = re.fullmatch(r"\s*(\d{1,2})\s*mph\s*", posted_speed_tag(tags,direction) or "", re.I)
    if posted and 5 <= int(posted[1]) <= 85:
        return int(posted[1])
    return None


def speed_zones(query, ways):
    plans = []
    starts = defaultdict(list)
    for way, tags, line, _, _ in sorted(query, key=lambda row: row[0]):
        if not public_road(tags):
            continue
        name = tags.get("name") or tags.get("ref")
        if not name:
            continue
        flow = travel_direction(tags)
        for direction in (flow,) if flow else (1, -1):
            mph = posted_mph(tags, direction)
            if mph is None:
                continue
            refs = ways[way][1]
            start, end = (refs[0], refs[-1]) if direction == 1 else (refs[-1], refs[0])
            group = (name.casefold(), mph)
            starts[group, start].append(len(plans))
            plans.append((way, line, direction, mph, group, end))
    parent = list(range(len(plans)))
    def root(index):
        while parent[index] != index:
            parent[index] = parent[parent[index]]
            index = parent[index]
        return index
    internal = set()
    for i, (way, _, _, _, group, end) in enumerate(plans):
        for j in starts[group, end]:
            if plans[j][0] != way:
                parent[root(j)] = root(i)
                internal.add(j)
    # Give speed changes and corridor entries first opportunity to place a sign.
    for i in sorted(range(len(plans)), key=lambda n: n in internal):
        yield root(i), plans[i][:4]


def speed_signs(query, ways, road, blocked, walks, bounds, junctions, positions):
    signs, prior = [], {}
    prepare(junctions)
    for zone, (way, line, direction, mph) in speed_zones(query, ways):
        if line.length < 22:
            continue
        seen = prior.setdefault(zone, [])
        for dist in (15., 23., 34., 49., 72., 100., 139., 191., 259.):
            if dist > line.length - 5:
                break
            station = dist if direction == 1 else line.length - dist
            a, b = (line.interpolate(station + direction*d) for d in (-1., 1.))
            length = a.distance(b)
            if length < .25:
                continue
            along = ((b.x-a.x)/length, (b.y-a.y)/length)
            right = (along[1], -along[0])
            centre = line.interpolate(station)
            if (not bounds.covers(centre) or junctions.covers(centre) or
                    any(old.distance(centre) < 180. and sum(x*y for x, y in zip(heading, along)) > .5
                        for old, heading in seen)):
                continue
            edge = curb(centre, along, right, road)
            if edge is None:
                continue
            pole = roadside(edge, along, right, SIGN_HALF_WIDTH, .065, bounds, blocked, walks, positions)
            if pole is None:
                continue
            signs.append(dict(x=pole.x, z=pole.y, yaw=math.degrees(math.atan2(*along)), mph=mph, way=way))
            positions.append(pole)
            seen.append((centre, along))
            break
    return signs


def _crossing_axis(at, approaches, query):
    matches=[row for row in approaches if math.hypot(at.x-row["x"],at.y-row["z"])<1.25]
    if matches:
        best=min(matches,key=lambda row:math.hypot(at.x-row["x"],at.y-row["z"]))
        length=math.hypot(best["dx"],best["dz"])
        if length>.5:
            return best["dx"]/length,best["dz"]/length
    candidates=[]
    for _,tags,line,_,_ in query:
        if not public_road(tags) or line.distance(at)>.15:
            continue
        dist=line.project(at)
        a,b=(line.interpolate(min(line.length,max(0.,dist+d))) for d in (-1.,1.))
        length=a.distance(b)
        if length>.50:
            candidates.append(((a.y-b.y)/length,(b.x-a.x)/length))
    if candidates and all(abs(x*candidates[0][0]+z*candidates[0][1])>.96 for x,z in candidates):
        return candidates[0]
    return None


def pedestrian_models(at, toward, button, ground, group, face):
    """Passive crossing hardware. Display state remains with the existing signal runtime."""
    from mapped_utilities import tube

    x,z=at.coords[0]
    base=ground.height(x,z)+.11
    nx,nz=toward
    label="Civic traffic hardware"
    galvanized,iron,visor,faceplate=(132,141,137),(55,61,59),(39,42,41),(160,150,83)

    def box(cx,cy,d,w,h,length,color):
        low=(-w*.5,-h*.5,-length*.5)
        high=(w*.5,h*.5,length*.5)
        mesh=group(label,(x,z),False)
        for axis in range(3):
            i,j=(axis+1)%3,(axis+2)%3
            for side in (0,1):
                ring=((0,0),(1,0),(1,1),(0,1))
                if side==0:ring=ring[::-1]
                points=[]
                for a,b in ring:
                    v=list(low)
                    v[axis]=(low,high)[side][axis]
                    v[i]=(low,high)[a][i]
                    v[j]=(low,high)[b][j]
                    u,y,n=v
                    points.append((x+nz*(u+cx)+nx*(n+d),base+cy+y,z-nx*(u+cx)+nz*(n+d)))
                uv=((0,0),(w,0),(w,h),(0,h))
                face(mesh,points,uv,color,0,(0,1,2,0,2,3),world_space=True)

    tube(label,(x,base-.12,z),(x,base+2.63,z),.076,galvanized,group,face,solid=True,sides=10,caps=True)
    tube(label,(x,base-.08,z),(x,base+.08,z),.105,galvanized,group,face,solid=True,sides=10,caps=True)
    box(0,2.35,.155,.36,.39,.225,iron)
    box(0,2.35,.275,.288,.313,.027,(58,65,64))
    box(0,2.53,.31,.396,.045,.17,visor)
    for side in (-1,1):
        box(side*.169,2.41,.303,.033,.233,.133,visor)
    if button:
        box(0,1.04,.082,.104,.146,.082,iron)
        box(0,1.04,.135,.076,.098,.029,faceplate)
        tube(label,(x+nx*.152,base+1.034,z+nz*.152),(x+nx*.171,base+1.034,z+nz*.171),
             .028,(98,105,101),group,face,sides=8,caps=True)


def pedestrian_controls(node_tags,nodes,crossings,query,road,blocked,walks,bounds,ground,occupied,group,face,nav):
    """Fit each side from an explicit mapped pedestrian signal and its verge."""
    if walks.is_empty:
        return []
    signal_nodes=[]
    for key,tag in node_tags.items():
        if tag.get("highway") not in ("crossing","traffic_signals") or not (
                tag.get("crossing:signals")=="yes" or tag.get("crossing")=="traffic_signals"):
            continue
        if tag.get("location") in ("underground","indoor") or tag.get("level","0") not in ("","0"):
            continue
        signal_nodes.append((key,tag))
    rows=[]
    stations=[]
    for key,tag in sorted(signal_nodes,key=lambda row:(row[1].get("button_operated")!="yes",row[0])):
        if key not in nodes:
            continue
        centre=Point(nodes[key])
        if not bounds.covers(centre) or not road.covers(centre) or any(centre.distance(p)<4.5 for p in stations):
            continue
        across=_crossing_axis(centre,crossings,query)
        if across is None:
            continue
        along=(across[1],-across[0])
        for side in (-1,1):
            outward=(side*across[0],side*across[1])
            edge=curb(centre,along,outward,road)
            if edge is None or walks.distance(edge)>2.1:
                continue
            for shoulder in (1.65,-1.65,2.15,-2.15):
                probe=offset(edge,along,outward,advance=shoulder)
                pole=roadside(probe,along,outward,0.,.29,bounds,blocked,walks,occupied)
                if pole is None or walks.distance(pole)>.48:
                    continue
                facing=(-outward[0],-outward[1])
                active_button=tag.get("button_operated")=="yes"
                pedestrian_models(pole,facing,active_button,ground,group,face)
                occupied.append(pole)
                nav.append(pole.buffer(.108))
                rows.append(dict(osm="node/"+key,kind="pedestrian signal hardware",button=active_button,
                                 x=round(pole.x,2),z=round(pole.y,2),yaw=round(math.degrees(math.atan2(*facing)),2),
                                 indication="unlit"))
                break
        if rows and rows[-1]["osm"]=="node/"+key:
            stations.append(centre)
    return rows
