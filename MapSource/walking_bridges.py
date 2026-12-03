"""Grade-separated pedestrian decks shared by rendering, collision and navigation."""
import math
from collections import defaultdict

import numpy as np
from shapely.geometry import LineString, Point, Polygon
from shapely import union_all
from shapely.ops import substring
from road_grades import _propagate
from east_coast_town_edges import add_row, rail_post, raised_rail
from shapely.strtree import STRtree
from mapped_ground import measured_width

WALK_TYPES = {"footway", "cycleway", "path", "steps", "pedestrian"}
# Below the 32-degree NPC limit as well as the player's 43-degree limit.
MAX_GRADE = .40


def road_sidewalks(ways, nodes, decks):
    """Match an explicitly mapped sidewalk to the parallel carriageway on its bridge."""
    keys = [key for key, deck in decks.items() if deck.kind == "bridge"]
    if not keys:return {},{}
    tree = STRtree([decks[key].footprint for key in keys])
    matches, cuts = {}, defaultdict(list)
    for key, (tags, refs) in ways.items():
        if (tags.get("footway") != "sidewalk" or tags.get("bridge") in (None, "no")
                or len(refs) < 2 or any(n not in nodes for n in refs)):
            continue
        line = LineString([nodes[n] for n in refs])
        if line.length < .3:
            continue
        width = measured_width(tags.get("width")) or 1.8
        best = None
        for i in tree.query(line, predicate="dwithin", distance=width*.5+2.5):
            road = keys[i]
            deck = decks[road]
            if ways[road][0].get("layer","0") != tags.get("layer","0"):
                continue
            if not deck.footprint.buffer(width*.5+2.5).covers(line):
                continue
            stations = [deck.line.project(Point(v)) for v in (line.coords[0], line.coords[-1])]
            if abs(stations[0]-stations[1]) < .90*line.length:
                continue
            # A parallel path down the middle of a carriageway is not its sidewalk.
            middle = line.interpolate(.5, normalized=True)
            distance = deck.line.distance(middle)
            if distance < deck.width*.5-width:
                continue
            score = (abs(distance-deck.width*.5),road)
            if best is None or score < best:
                best = score
        if best is not None:
            road = best[1]
            matches[key] = road
            # A lane estimate can leave a narrow unmapped strip between the
            # sidewalk and the deck rim. Close it only on this accepted side.
            cuts[road].append(line.buffer(width*.5+2.5,cap_style="square"))
    return matches,{key:union_all(parts) for key,parts in cuts.items()}


def bank_ramp(line, start, width, elevation, ground, walk_index, widths, surfaces, water, solids, barriers, nearby_roads):
    """Extend a raised portal along a clear, corroborated bank walkway."""
    at=0 if start else line.length
    end=line.interpolate(at)
    inside=line.interpolate(min(.5,line.length) if start else max(0,line.length-.5))
    norm=end.distance(inside)
    if norm<.01:return None
    dx,dz=(end.x-inside.x)/norm,(end.y-inside.y)/norm
    first=(end.x+dx*.5,end.y+dz*.5)
    reach=32.
    local=end.buffer(reach+width)
    candidates=[LineString([end.coords[0],(end.x+dx*reach,end.y+dz*reach)])]
    support=[area.intersection(local) for area in surfaces if area.intersects(local)]
    for i in walk_index.query(local,predicate="intersects"):
        walkway=walk_index.geometries[i]
        support.append(walkway.intersection(local).buffer(widths[i]*.5,cap_style="flat"))
    if not support:return None
    ground_walk=union_all(support).buffer(.12)
    # The centerline may be unsnapped or turn once it reaches the bank path.
    for axis in bank_ramp_axes(walk_index, end, first, reach):
        candidates.append(axis)
    for axis in candidates:
        # A measured carriageway may extend a short distance past the OSM
        # bridge endpoint. Maintain its entire clearance before descending.
        # An unrelated road encountered farther along is always a blocker.
        hold=0.
        for shape,shared in nearby_roads:
            crossing=axis.intersection(shape.buffer(width*.5))
            if crossing.is_empty or not shared or shape.distance(end)>width*.5:continue
            vertices=[xy for part in getattr(crossing,"geoms",(crossing,)) if part.geom_type=="LineString" for xy in part.coords]
            if vertices:
                exit_at=max(axis.project(Point(xy)) for xy in vertices)
                if exit_at<=3.:hold=max(hold,exit_at)
        n=max(1,math.ceil(axis.length/.50))
        pts=[];heights=[];stations=[];previous=None;toe=None
        for i in range(n+1):
            station=axis.length*i/n
            point=axis.interpolate(station)
            h=max(ground.height(point.x,point.y),elevation-max(0.,station-hold)*MAX_GRADE)
            if previous is not None:
                run=previous.distance(point)
                if run<.01 or abs(h-heights[-1])>(MAX_GRADE+.005)*run:break
            pts.append(point.coords[0]);heights.append(h);stations.append(station);previous=point
            if h<=ground.height(point.x,point.y)+.01:
                if toe is None:toe=station
                if station-toe>=.65:break
            else:toe=None
        if toe is None or stations[-1]-toe<.65 or len(pts)<3:continue
        ramp=LineString(pts)
        footprint=ramp.buffer(width*.5,cap_style="flat",join_style="mitre")
        # Allow a short survey seam at the abutment only; the remainder needs
        # measured walkway area or the full width of a mapped walking path.
        if (not ground_walk.covers(footprint.difference(end.buffer(1.75)))
                or not ground_walk.covers(Point(pts[-1]).buffer(min(.32,width*.3)))
                or water is not None and footprint.intersection(water).area>.005
                or solids is not None and footprint.intersects(solids)
                or barriers is not None and len(barriers.query(footprint,predicate="intersects"))
                or any(footprint.intersection(shape).area>.005 and
                       (not shared or hold<=0. or
                        footprint.intersection(shape).difference(substring(axis,0.,hold).buffer(width*.5+.02)).area>.005 or
                        any(elevation+.12-ground.height(x,z)<4.65 for x,z in
                            footprint.intersection(shape).convex_hull.exterior.coords))
                       for shape,shared in nearby_roads)):
            continue
        lengths=[0.]
        for a,b in zip(pts,pts[1:]):lengths.append(lengths[-1]+math.dist(a,b))
        return ramp,dict(zip(lengths,heights))
    return None


def bank_ramp_axes(index, end, first, reach):
    # Follow the mapped walking direction on either side of its projection.
    for i in index.query(end,predicate="dwithin",distance=2.):
        axis=index.geometries[i]
        station=axis.project(Point(first))
        for target in (max(0.,station-reach),min(axis.length,station+reach)):
            sub=substring(axis,station,target)
            if sub.geom_type!="LineString" or sub.length<1:continue
            coords=[end.coords[0],first]
            for xy in sub.coords:
                if math.dist(coords[-1],xy)>.02:coords.append(xy)
            result=LineString(coords)
            if result.is_simple and result.length>2:yield result


def humpback_spans(ways, nodes, spans, sidewalk_decks, view):
    """Find an explicitly mapped deck shape, with one shared crest for split steps."""
    shapes = {}
    ends = defaultdict(list)
    for span in spans:
        key, tags, refs, line, _ = span
        ends[refs[0]].append(span)
        if refs[-1] != refs[0]:
            ends[refs[-1]].append(span)
        if (key not in sidewalk_decks and tags.get("bridge:structure") == "humpback"
                and line.is_simple and not line.is_ring):
            shapes[key] = (key, line, 0., 1, line.length * .5, line.length * .5)
    outlines = []
    layers = []
    for tags, refs in ways.values():
        if (tags.get("man_made") != "bridge" or tags.get("bridge:structure") != "humpback"
                or len(refs) < 4 or refs[0] != refs[-1] or any(ref not in nodes for ref in refs)):
            continue
        polygon = Polygon([nodes[ref] for ref in refs])
        if polygon.is_valid and view.intersects(polygon):
            outlines.append(polygon)
            layers.append(tags.get("layer", "0"))
    if not outlines:
        return shapes
    outline_index = STRtree(outlines)
    proposals = {}
    for key, tags, refs, line, _ in spans:
        # A mapped main landing between two incident step runs is the crest.
        # The parent polygon supplies the profile type, never an extra deck.
        if (key in sidewalk_decks or tags.get("highway") == "steps" or tags.get("bridge:structure")
                or not line.is_simple or line.is_ring):
            continue
        layer = tags.get("layer", "0")
        for i in outline_index.query(line, predicate="intersects"):
            outline = outlines[i]
            if layers[i] != layer or not outline.covers(line):
                continue
            wings = []
            for inner, opposite in ((refs[0], refs[-1]), (refs[-1], refs[0])):
                if len(ends[inner]) != 2:
                    break
                step = next(span for span in ends[inner] if span[0] != key)
                step_key, step_tags, step_refs, step_line, _ = step
                if (step_key in sidewalk_decks or step_tags.get("bridge:structure")
                        or step_tags.get("highway") != "steps" or step_tags.get("layer", "0") != layer
                        or not step_line.is_simple or step_line.is_ring
                        or outline.intersection(step_line).length < .4 * step_line.length):
                    break
                outer = step_refs[-1] if step_refs[0] == inner else step_refs[0]
                # Reject a switchback or a wing that leads toward the other landing.
                dx, dz = (a - b for a, b in zip(nodes[outer], nodes[inner]))
                lx, lz = (a - b for a, b in zip(nodes[opposite], nodes[inner]))
                if dx * lx + dz * lz >= -.7 * math.hypot(dx, dz) * math.hypot(lx, lz):
                    break
                wings.append((step_key, step_refs[0] == outer, step_line))
            if len(wings) != 2 or wings[0][0] == wings[1][0]:
                continue
            (first, first_forward, first_run), (last, last_backward, last_run) = wings
            left, right = first_run.length, first_run.length + line.length
            axis = LineString([
                *(first_run.coords if first_forward else reversed(first_run.coords)),
                *list(line.coords)[1:],
                *list(reversed(last_run.coords) if last_backward else last_run.coords)[1:],
            ])
            if not axis.is_simple:
                continue
            proposals[first,key,last] = {
                first: (key, axis, 0. if first_forward else left, 1 if first_forward else -1, left, right),
                key: (key, axis, left, 1, left, right),
                last: (key, axis, axis.length if last_backward else right, -1 if last_backward else 1, left, right),
            }
            break
    claimed = defaultdict(int)
    for parts in proposals:
        for part in parts:
            claimed[part] += 1
    for parts, proposal in proposals.items():
        if all(claimed[part] == 1 for part in parts):
            shapes.update(proposal)
    return shapes


def humpback_height(shape, ground):
    """Ease in and out of a grade-limited crest while keeping both bank portals."""
    _, axis, offset, direction, left, right = shape
    start = ground.height(*axis.coords[0])
    end = ground.height(*axis.coords[-1])
    grade = (end - start) / axis.length
    left_run, right_run = left, axis.length - right
    left_ease, right_ease = min(.75, left_run * .25), min(.75, right_run * .25)
    # Reserve grade for the slope between banks. The OSM outline supplies
    # the profile type without measured heights.
    lift = min(2., (MAX_GRADE - abs(grade)) * min(left_run-left_ease, right_run-right_ease))
    if lift <= 0:
        return None

    def progress(station, run, ease):
        distance = min(station, run - station)
        edge = .5 * distance * distance / ease if distance < ease else distance - .5 * ease
        return (edge if station <= run * .5 else run - ease - edge) / (run - ease)

    def height(local):
        at = max(0., min(axis.length, offset + direction * local))
        if at < left:
            fraction = progress(at, left_run, left_ease)
        elif at > right:
            fraction = progress(axis.length - at, right_run, right_ease)
        else:
            fraction = 1.
        return start + grade * at + lift * fraction

    return height


def ribbon_sections(line,refs,width,ends,samples,ids):
    """Share the actual mesh section across profile validation and emission."""
    for d,node in zip(samples,ids):
        p=line.interpolate(d);a=line.interpolate(max(0,d-.22));b=line.interpolate(min(line.length,d+.22))
        length=a.distance(b)
        if length<.001:continue
        nx,nz=(b.y-a.y)/length,-(b.x-a.x)/length
        if d < 1e-6 or line.length-d < 1e-6:
            # Two aligned spans sharing an OSM endpoint use the same edge
            # section. Leave genuine junctions and sharp turns independent.
            ref=refs[0] if d < 1e-6 else refs[-1]
            incident=ends[ref]
            if len(incident)==2:
                (ax,az,wa,la),(bx,bz,wb,lb)=incident
                if la==lb and abs(wa-wb)<.02 and ax*bx+az*bz<-.75:
                    dx,dz=ax-bx,az-bz
                    mag=math.hypot(dx,dz)
                    if nx*dz-nz*dx<0:mag=-mag
                    nx,nz=dz/mag,-dx/mag
        yield d,node,p,[(p.x+side*nx*width*.5,p.y+side*nz*width*.5) for side in (-1,1)]


def safe_crown(spans,profiles,ends,ground,solved,lifted):
    """Check triangle slopes in the same float32 coordinates as BD01 collision."""
    for key,_,refs,line,width in spans:
        samples,ids,approach=profiles[key]
        if all(lifted.get(node,-math.inf)<=solved.get(node,-math.inf)+1e-6 for node in ids):
            continue
        changed,after=[],[]
        for _,node,p,edges in ribbon_sections(line,refs,width,ends,samples,ids):
            base=ground.height(p.x,p.y)
            old=solved.get(node,base)
            new=max(old,lifted.get(node,-math.inf))
            if approach:
                old,new=max(base,old),max(base,new)
            changed.append(new-old>1e-6)
            after.append([(x,new+.12,z) for x,z in edges])
        for i in range(1,len(after)):
            if not (changed[i-1] or changed[i]):
                continue
            a,b,c,d=np.asarray([*after[i-1],*after[i]],dtype=np.float32).astype(np.float64)
            for first,second in ((c-a,d-a),(d-a,b-a)):
                normal=np.cross(first,second)
                if math.hypot(normal[0],normal[2]) > .401*abs(normal[1]) or abs(normal[1]) < 1e-9:
                    return False
    return True


def build(ways,nodes,view,ground,roads,group,face,*,water=None,water_height=None,edge_rows=None,barriers=None,sidewalk_decks=None,walking_surfaces=(),solid_ground=None,rail_face=None):
    walks=[]
    approaches=[]
    for key,(tags,refs) in ways.items():
        if tags.get("highway") not in WALK_TYPES or tags.get("bridge","no")!="no" or tags.get("tunnel","no")!="no":continue
        if len(refs)<2 or any(n not in nodes for n in refs):continue
        line=LineString([nodes[n] for n in refs])
        walks.append(line)
        if tags.get("area")!="yes" and tags.get("indoor")!="yes":
            approaches.append((key,tags,refs,line))
    tree=STRtree(walks)
    ground_roads=[(ls,w) for _,t,ls,w,_ in roads if t.get("layer","0") in ("","0") and t.get("bridge","no")=="no"]
    road_tree=STRtree([axis for axis,_ in ground_roads])
    road_masks={}
    def road_mask(i):
        if i not in road_masks:
            axis,width=ground_roads[i]
            road_masks[i]=axis.buffer(width*.5,cap_style="flat")
        return road_masks[i]
    decks=[]
    sidewalk_decks=sidewalk_decks or {}
    spans=[]
    ends=defaultdict(list)
    endpoint_posts=defaultdict(list)
    for key,(tags,refs) in ways.items():
        if tags.get("bridge") in (None,"no") or tags.get("highway") not in ("footway","cycleway","path","steps","pedestrian"):continue
        if any(n not in nodes for n in refs) or len(refs)<2:continue
        line=LineString([nodes[n] for n in refs])
        if not view.intersects(line) or line.length<=.30:continue
        width=measured_width(tags.get("width")) or (2.4 if tags.get("highway")=="cycleway" else 1.8)
        spans.append((key,tags,refs,line,width))
        for ref,at,out in ((refs[0],0,min(.4,line.length)),
                           (refs[-1],line.length,max(0,line.length-.4))):
            p=line.interpolate(at);q=line.interpolate(out)
            mag=p.distance(q)
            if mag>.001:
                ends[ref].append(((q.x-p.x)/mag,(q.y-p.y)/mag,width,tags.get("layer","0")))

    if not spans:return decks
    humpbacks=humpback_spans(ways,nodes,spans,sidewalk_decks,view)
    graph=defaultdict(list)
    limits={}
    shape_limits=defaultdict(dict)
    profiles={}
    def profile(key,refs,line,anchors,is_approach=False,shape=None):
        # Include bends and real OSM nodes so a split bridge has one elevation
        # at a shared junction and a grade change cannot cut across a corner.
        along=0.
        shared={0.:refs[0]}
        for ref,a,b in zip(refs[1:],line.coords,list(line.coords)[1:]):
            along+=math.dist(a,b)
            shared[along]=ref
        n=max(1,math.ceil(line.length/1.5))
        stations=sorted({round(d,7) for d in (*anchors,*shared,*(line.length*i/n for i in range(n+1)))})
        shared={round(d,7):ref for d,ref in shared.items()}
        ids=[(0,shared[d],0.) if d in shared else (1,key,d) for d in stations]
        for a,b,first,second in zip(stations,stations[1:],ids,ids[1:]):
            graph[first].append((second,(b-a)*MAX_GRADE))
            graph[second].append((first,(b-a)*MAX_GRADE))
        profiles[key]=(stations,ids,is_approach)
        if is_approach:return
        knots=sorted(anchors.items())
        j=0
        for d,node in zip(stations,ids):
            while j+2<len(knots) and d>knots[j+1][0]:j+=1
            (a,lo),(b,hi)=knots[j:j+2]
            h=lo+(hi-lo)*(d-a)/(b-a)
            if shape is not None:
                crest=shape_limits[humpbacks[key][0]]
                crest[node]=max(crest.get(node,-math.inf),shape(d))
            limits[node]=max(limits.get(node,-math.inf),h)

    for key,tags,refs,line,width in spans:
        deck=sidewalk_decks.get(key)
        if deck is not None:
            # The sidewalk and road share one slab, including its approaches.
            n=max(1,math.ceil(line.length/1.5))
            anchors={line.length*i/n:deck.height(*line.interpolate(line.length*i/n).coords[0]) for i in range(1,n)}
            for at in (0.,line.length):
                xy=line.interpolate(at).coords[0]
                anchors[at]=max(deck.height(*xy),ground.height(*xy))
            profile(key,refs,line,anchors)
            continue
        start,end=ground.height(*line.coords[0]),ground.height(*line.coords[-1])
        clear=[]
        for i in tree.query(line,predicate="crosses"):
            hit=line.intersection(tree.geometries[i])
            for p in getattr(hit,"geoms",[hit]):
                if p.geom_type!="Point":continue
                at=line.project(p)
                if min(at,line.length-at)>1.2:clear.append((at,ground.height(p.x,p.y)+2.55))
        for i in road_tree.query(line,predicate="crosses"):
            # A single spike over the centerline leaves the road edges beneath
            # its ramps. Constrain the full width including the walking hull.
            overlap=line.intersection(road_mask(i).buffer(width*.5))
            for segment in getattr(overlap,"geoms",(overlap,)):
                if segment.geom_type!="LineString":continue
                for xy in segment.segmentize(1.5).coords:
                    clear.append((line.project(Point(xy)),ground.height(*xy)+4.65))
        if water_height is not None and water is not None and not water.is_empty:
            # Keep the walkway clear of water on short stretches between dry landings.
            # Ramp through the existing approach span instead of moving either portal.
            wet = line.intersection(water)
            for span in getattr(wet, "geoms", (wet,)):
                if span.geom_type != "LineString" or span.is_empty or span.length < .4:
                    continue
                for sample in (span.interpolate(0), span.interpolate(.5, normalized=True), span.interpolate(span.length)):
                    at = line.project(sample)
                    if min(at, line.length - at) > .8:
                        clear.append((at, water_height(sample.x, sample.y) + .32))
        anchors = {0: start, line.length: end}
        for at, height in clear:
            baseline = start + (end - start) * at / line.length
            if height>baseline:
                anchors[at] = max(anchors.get(at, baseline), height)
        shape=humpback_height(humpbacks[key],ground) if key in humpbacks else None
        profile(key,refs,line,anchors,shape=shape)

    # Carry required clearance through the mapped landing, even when an OSM
    # bridge is cut into several ways at steps, intermediate nodes or a bank.
    # Only prepare nearby approach ways; emit just the raised part of each.
    landings=STRtree([Point(nodes[ref]) for ref in ends])
    for key,tags,refs,line in approaches:
        if line.length<.3 or not len(landings.query(line,predicate="dwithin",distance=45)):continue
        width=measured_width(tags.get("width")) or (2.4 if tags.get("highway")=="cycleway" else 1.8)
        profile(key,refs,line,{},True)
        spans.append((key,tags,refs,line,width))
    solved=_propagate(graph,limits)
    # Keep neighbouring decks on their own profiles, including sidewalks
    # owned by a carriageway. Only the crown and its bank approaches can rise.
    if shape_limits:
        deck_owners=defaultdict(set)
        for key,(_, ids, approach) in profiles.items():
            if not approach:
                for node in ids:
                    deck_owners[node].add(key)
        crown_members=defaultdict(set)
        for key,shape in humpbacks.items():
            crown_members[shape[0]].add(key)
        for owner,crest in sorted(shape_limits.items()):
            lifted=_propagate(graph,crest)
            if any(height>solved.get(node,-math.inf)+1e-6
                   and deck_owners.get(node,set())-crown_members[owner]
                   for node,height in lifted.items()):
                continue
            if not safe_crown(spans,profiles,ends,ground,solved,lifted):
                continue
            for node,height in lifted.items():
                if height>solved.get(node,-math.inf):
                    solved[node]=height
    # An endpoint fixed above grade needs an actual route back to its bank.
    # Verify terminals of raised approach ways as well as the bridge itself.
    owners=defaultdict(set)
    for key,tags,refs,line,width in spans:
        for ref in refs:owners[ref].add(key)
    dangling=[]
    for key,tags,refs,line,width in spans:
        for start,ref in ((True,refs[0]),(False,refs[-1])):
            node=(0,ref,0.)
            if (key not in sidewalk_decks and len(owners[ref])==1 and node in solved
                    and solved[node]-ground.height(*nodes[ref])>.12):
                dangling.append((key,tags,ref,line,start,width,solved[node]))
    if dangling:
        eligible=[(t,l) for _,t,_,l in approaches if t.get("layer","0") in ("","0")
                  and t.get("access") not in ("no","private") and t.get("foot") not in ("no","private")]
        axes=[l for _,l in eligible]
        widths=[measured_width(t.get("width")) or (2.4 if t.get("highway")=="cycleway" else 1.8) for t,_ in eligible]
        # Index centerlines only, buffer the small local set at each bank.
        walk_index=STRtree(axes)
        suppressed=set()
        added=[]
        for key,tags,ref,line,start,width,h in dangling:
            bank=Point(nodes[ref])
            nearby=[(road_mask(i),ground_roads[i][0].crosses(line)) for i in
                    road_tree.query(bank,predicate="dwithin",distance=50.)]
            ramp=bank_ramp(line,start,width,h,ground,walk_index,widths,walking_surfaces,water,solid_ground,barriers,nearby)
            if ramp is None:
                suppressed.add(key)
                continue
            axis,anchors=ramp
            ramp_key="@landing/"+str(key)+"/"+str(ref)
            stations=list(anchors);ids=[(2,ramp_key,i) for i in range(len(stations))]
            solved.update(zip(ids,anchors.values()))
            profiles[ramp_key]=(stations,ids,True)
            added.append((key,(ramp_key,tags,(ref,ramp_key),axis,width)))
        if suppressed:
            # A split way must not leave an orphan half hovering over a crossing.
            # Ground-level junctions still serve unrelated bridges.
            elevated=defaultdict(set)
            for ref,keys in owners.items():
                if len(keys)>1 and solved.get((0,ref,0.),-math.inf)>ground.height(*nodes[ref])+.12:
                    for key in keys:elevated[key].update(keys)
            pending=list(suppressed)
            while pending:
                failed=pending.pop()
                adjacent=elevated[failed]-suppressed
                suppressed.update(adjacent);pending.extend(adjacent)
            omitted=[str(k) for k,_,_,_,_ in spans if k in suppressed and not profiles[k][2]]
            if omitted:
                print(f"Skipped {len(omitted)} bridge spans without a clear landing: {', '.join(omitted[:8])}",flush=True)
            spans=[span for span in spans if span[0] not in suppressed]
        spans.extend(span for parent,span in added if parent not in suppressed)
    for key,tags,refs,line,width in spans:
        samples,ids,is_approach=profiles[key]
        if is_approach and not any(node in solved for node in ids):continue
        deck=sidewalk_decks.get(key)
        allowed=tags.get("access") not in ("private","no") and tags.get("foot") not in ("no","private")
        prev=None
        previous_distance=0.
        rail_count=0
        has_wet_span=not is_approach and water is not None and line.intersection(water).length>.7
        rail_tag=tags.get("bridge:parapet") or tags.get("railing")
        infer_rail=(not is_approach and edge_rows is not None and (has_wet_span or deck is not None or rail_tag=="yes")
                    and rail_tag not in ("no","none") and not tags.get("barrier"))
        wood=tags.get("bridge:material")=="wood" or tags.get("surface")=="wood"

        def add_post(point,axis,ref=None):
            if ref is not None:
                token=(ref,tags.get("layer","0"),wood,*[round(v,3) for v in point])
                headings=endpoint_posts[token]
                if any(abs(axis[0]*dx+axis[1]*dz)>.985 for dx,dz in headings):
                    return
                headings.append(axis)
            rail_post(point,axis,group,rail_face or face,wood)

        previous_lift=0.
        for d,node,p,edges in ribbon_sections(line,refs,width,ends,samples,ids):
            base=ground.height(p.x,p.y)
            h=solved.get(node,base)
            lift=h-base
            if is_approach:h=max(base,h)
            h+=.12
            pair=[(x,h,z) for x,z in edges]
            if deck is not None:
                inner=min(range(2),key=lambda i:deck.line.distance(Point(pair[i][0],pair[i][2])))
                ix,iy,iz=pair[inner]
                edge=Point(ix,iz)
                station=deck.line.project(edge)
                center=deck.line.interpolate(station)
                distance=center.distance(edge)
                if distance>deck.width*.5:
                    fraction=(deck.width*.5-.03)/distance
                    pair[inner]=(center.x+(ix-center.x)*fraction,iy,center.y+(iz-center.y)*fraction)
            if prev is not None and (not is_approach or max(lift,previous_lift)>.015):
                quad=[prev[0],pair[0],pair[1],prev[1]]
                if not view.intersects(Polygon([(x,z) for x,_,z in quad])):
                    prev=pair
                    previous_distance=d
                    previous_lift=lift
                    continue
                indices=[0,1,2,0,2,3]
                if (quad[1][2]-quad[0][2])*(quad[2][0]-quad[0][0])-(quad[1][0]-quad[0][0])*(quad[2][2]-quad[0][2])<0:indices=[0,2,1,0,3,2]
                label="District finish boardwalk" if tags.get("surface")=="wood" else "Walking bridge"
                face(group(label,(p.x,p.y),True),quad,[(v[0],v[2]) for v in quad],(143,140,128),0,indices,world_space=True)
                if allowed:decks.append((quad,indices))
                if infer_rail:
                    for rail_a,rail_b in zip(prev,pair):
                        rail_line=LineString(((rail_a[0],rail_a[2]),(rail_b[0],rail_b[2])))
                        if deck is not None:
                            other=pair[1] if rail_b is pair[0] else pair[0]
                            if deck.line.distance(Point(rail_b[0],rail_b[2]))<deck.line.distance(Point(other[0],other[2])):
                                continue
                        if (rail_line.length<.12 or not view.covers(rail_line)
                                or barriers is not None and len(barriers.query(rail_line,predicate="dwithin",distance=.27))):
                            continue
                        raised_rail(rail_a,rail_b,group,rail_face or face,wood)
                        axis=((rail_b[0]-rail_a[0])/rail_line.length,(rail_b[2]-rail_a[2])/rail_line.length)
                        add_post(rail_a,axis,refs[0] if previous_distance<1e-6 else None)
                        if d==samples[-1]:
                            add_post(rail_b,axis,refs[-1])
                        rail_count+=1
            prev=pair
            previous_distance=d
            previous_lift=lift
        if rail_count:
            center=line.interpolate(.5,normalized=True)
            a,b=line.coords[0],line.coords[-1]
            add_row(edge_rows,"way/"+key,"trail bridge rails",(center.x,center.y),(b[0]-a[0],b[1]-a[1]),
                    "mapped pedestrian deck and observed water or railing tag; rail form inferred")
            edge_rows[-1]["spans"]=rail_count
    return decks
