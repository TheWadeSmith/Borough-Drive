"""Outdoor play and court layouts inside the mapped activity footprints."""
import math
from statistics import median
from shapely.geometry import LineString, Point, Polygon
from shapely import union_all
from shapely.strtree import STRtree
from sports_surfaces import PitchSurfaces, pitch_finish, sport_values
from recreation_details import grave_markers
from east_coast_park_assets import inferred_play

def basketball(layout, point, available, path, flat, solid, pieces, group, face, nav):
    """Fit a regulation-scale layout with inferred hoop positions inside the mapped court."""
    length, width = layout
    if not (12 <= length <= 36 and 9 <= width <= 22):
        return None
    full = length >= 24 and width >= 11
    span = min(14.325, length / 2 - .9) if full else min(8.5, length / 2 - .9)
    side = min(7.62, width / 2 - .7)
    # Small offsets and insets keep the complete paint clear of existing paths.
    # A badly clipped court keeps its mapped surface without invented markings.
    axis_point = point
    fits = []
    clearance = available.buffer(-.08)
    offsets = ((0,0), (-.6,0), (.6,0), (0,-.6), (0,.6), (0,-1.2), (0,1.2))
    for scale in (1., .96, .92, .88, .84):
        u, v = span * scale, side * scale
        corners = ((-u,-v), (u,-v), (u,v), (-u,v))
        for du, dv in offsets:
            court = Polygon([axis_point(x + du, z + dv) for x, z in corners])
            if clearance.covers(court):
                fits.append((u, v, du, dv))
                break
        if fits:
            break
    if not fits:
        return None
    span, side, du, dv = fits[0]
    def point(u, v):
        return axis_point(u + du, v + dv)
    end = 1
    if not full and not path.is_empty:
        # Keep the inferred support at the end farther from mapped approaches.
        end = max((-1, 1), key=lambda sign: path.distance(Point(point(sign * span, 0))))

    def stripe(points):
        paint = LineString([point(u, v) for u, v in points]).buffer(.045, cap_style="flat")
        for part in pieces(paint.intersection(available), "Polygon"):
            flat("Park court lines", part, .157, (234, 231, 205), 0, False)

    def arc(u, radius, start, sweep, scale=1):
        stripe([(u + scale * radius * math.cos(start + sweep * i / 24),
                 radius * math.sin(start + sweep * i / 24)) for i in range(25)])

    stripe([(-span, -side), (span, -side), (span, side), (-span, side), (-span, -side)])
    if full:
        stripe([(0, -side), (0, side)])
        arc(0, 1.78, 0, math.tau)
    hoops = []
    for sign in (-1, 1) if full else (end,):
        baseline = sign * span
        key = min(5.79, span * .70 if full else span)
        lane = min(2.44, side * .43)
        foul = baseline - sign * key
        stripe([(baseline, -lane), (foul, -lane), (foul, lane), (baseline, lane)])
        arc(foul, min(1.8, lane * .76), -math.pi / 2, math.pi, -sign)
        hoop = baseline - sign * 1.57
        radius = min(6.75, side * .87, span - 1.57 if full else span)
        if radius >= 3.25:
            arc(hoop, radius, -math.pi / 2, math.pi, -sign)

        support = point(sign * min(length / 2 - .36, span + .47), 0)
        foot = Point(support).buffer(.24)
        if not available.covers(foot):
            support = point(baseline - sign * .32, 0)
            foot = Point(support).buffer(.24)
            if not available.covers(foot):
                continue
        steel = (80, 89, 90)
        rim = (191, 81, 43)
        solid("Court hoop posts", Point(support).buffer(.08, quad_segs=3), .145, 3.32, steel)
        board = baseline - sign * 1.18
        arm = LineString([support, point(board, 0)]).buffer(.052, cap_style="flat")
        solid("Court hoop arms", arm, 3.13, 3.25, steel, collision=False)
        mesh = group("Court backboard", point(board, 0), False)
        a, b = point(board, -.9), point(board, .9)
        board_points=[(a[0], 2.92, a[1]), (b[0], 2.92, b[1]), (b[0], 3.97, b[1]), (a[0], 3.97, a[1])]
        face(mesh,board_points*2,[(0,0),(1.8,0),(1.8,1.05),(0,1.05)]*2,(224,224,207),0,
             [0,1,2,0,2,3,6,5,4,7,6,4])
        center = Point(point(hoop, 0))
        ring = center.buffer(.24, quad_segs=5).difference(center.buffer(.195, quad_segs=5))
        solid("Court hoop rims", ring, 3.025, 3.075, rim, collision=False)
        hoops.append([round(center.x, 2), round(center.y, 2)])
        nav.append(foot)
    return dict(model="full basketball court" if full else "single-basket court",
                layoutSource="mapped court footprint; markings and hoop locations inferred",
                dimensionsM=[round(span * 2, 2), round(side * 2, 2)], hoops=hoops)


def running_lanes(footprint, tags, available, draw):
    """Infer stripe positions only between mapped track boundaries."""
    holes=sorted((Polygon(r) for r in footprint.interiors),key=lambda poly:poly.area,reverse=True)
    if not holes or holes[0].area < 800:
        return {}
    interior = holes[0]
    inner = interior.exterior
    outer = footprint.exterior
    widths = sorted(outer.distance(inner.interpolate(i/64,normalized=True)) for i in range(64))
    width = median(widths)
    lane_text = tags.get("lanes","")
    lanes = int(lane_text) if lane_text.isdecimal() else round(width/1.22)
    if (not 3<=lanes<=10 or not .85<=width/lanes<=1.65 or widths[55]-widths[8]>2.7
            or not 210<=inner.length<=490):
        return {}
    for lane in range(1,lanes):
        # Use the surveyed inner curb as the datum and keep the mapped infield.
        offset = interior.buffer(width*lane/lanes).exterior
        draw(offset, available)
    return dict(model="running track with lane stripes", lanes=lanes,
                laneWidthM=round(width/lanes,2), trackInnerLengthM=round(inner.length,1),
                layoutSource="mapped inner and outer track boundaries; stripe positions inferred",
                laneCountSource="mapped" if lane_text.isdecimal() else "inferred from track width")


def field_layout(sport, frame, point, footprint, available, play, draw, solid):
    """Fit common field markings to a mapped pitch, then clip at the playable edge."""
    length, width = frame
    football = sport == "american_football"
    if football:
        if not (101 <= length <= 116 and 43 <= width <= 57):
            return {}
        u,v = min(54.864,length/2-.52), min(24.384,width/2-.25)
    else:
        if not (42 <= length <= 122 and 24 <= width <= 83 and 1.22 <= length/width <= 2.25):
            return {}
        u,v = min(55.,length/2-.35), min(37.5,width/2-.35)
    playable=Polygon([point(a,b) for a,b in ((-u,-v),(u,-v),(u,v),(-u,v))])
    in_bounds=playable.intersection(play)
    if (playable.intersection(footprint).area < .97*playable.area or
            in_bounds.area < .32*playable.area or
            available.intersection(in_bounds).area < .93*in_bounds.area):
        return {}

    def stripe(coords):
        draw(LineString([point(a,b) for a,b in coords]),available)
    stripe([(-u,-v),(u,-v),(u,v),(-u,v),(-u,-v)])
    goal_count=0
    if football:
        for yard in range(-50,51,5):
            at=u*yard/60
            stripe([(at,-v),(at,v)])
        for yard in range(-49,50):
            if yard%5==0:continue
            at=u*yard/60
            for offset in (-v+.35,-v*.34,v*.34,v-.7):
                stripe([(at,offset),(at,offset+.36)])
        for sign in (-1,1):
            at=sign*(u+.11)
            pad=Point(point(at,0)).buffer(.21)
            if not available.covers(pad):
                continue
            gold=(214,175,59)
            solid("Football goal posts",pad,.145,3.15,gold)
            bar=LineString([point(at,-2.79),point(at,2.79)]).buffer(.06,cap_style="flat")
            solid("Football goal crossbars",bar,3.12,3.25,gold,collision=False)
            for side in (-2.79,2.79):
                top=Point(point(at,side)).buffer(.055,quad_segs=3)
                solid("Football goal uprights",top,3.2,6.1,gold,collision=False)
            goal_count+=1
    else:
        stripe([(0,-v),(0,v)])
        radius=min(9.15,.30*v)
        stripe([(radius*math.cos(i*math.tau/40),radius*math.sin(i*math.tau/40)) for i in range(41)])
        for sign in (-1,1):
            goal=sign*u
            for depth, span in ((min(5.5,.18*u),min(9.16,.35*v)),(min(16.5,.37*u),min(20.16,.78*v))):
                stripe([(goal,-span),(goal-sign*depth,-span),(goal-sign*depth,span),(goal,span)])
            half=min(3.66,.16*v)
            ends=[Point(point(goal,side)).buffer(.075,quad_segs=3) for side in (-half,half)]
            if not all(available.covers(post) for post in ends):
                continue
            for post in ends:
                solid("Soccer goal posts",post,.145,2.50,(213,215,211))
            bar=LineString([point(goal,-half),point(goal,half)]).buffer(.055,cap_style="flat")
            solid("Soccer goal crossbars",bar,2.40,2.53,(213,215,211),collision=False)
            goal_count+=1

    return dict(model="marked American football field" if football else "marked soccer pitch",
                dimensionsM=[round(2*u,2),round(2*v,2)], goals=goal_count,
                markedFraction=round(in_bounds.area/playable.area,3),
                layoutSource="mapped pitch dimensions and orientation; markings and goal positions inferred")


def build(polygons, tags, nodes, play, paths, solids, water, roads, flat, solid, pieces, group, face,
          *, cover=None, lawn=None, hard=None, barriers=None, nav=None, activity_surfaces=None,catalog=None,
          known_lawn=None):
    facilities=[]
    occupied=None
    pitch_surfaces=PitchSurfaces(polygons)
    lawn_index=None
    nav = [] if nav is None else nav
    mapped=STRtree([Point(nodes[n]) for n,t in tags.items() if n in nodes and t.get("playground") not in (None,"yes","no","map")])
    for key,t,p in polygons:
        cemetery = t.get("landuse") == "cemetery" or t.get("amenity") == "grave_yard"
        what = "cemetery" if cemetery else t.get("leisure")
        if what not in ("pitch","playground","track","cemetery") or t.get("access") in ("private","no") or t.get("indoor")=="yes" or t.get("layer","0")!="0":continue
        if not play.intersects(p):continue
        if occupied is None:occupied=union_all([solids,water,roads,paths])
        available=p.intersection(play).difference(occupied)
        if what in ("pitch","track"):
            children=pitch_surfaces.children(p)
            if children:
                available=available.difference(union_all(children))
        if available.area<8:continue
        if barriers is not None:
            edges = [barriers.geometries[i] for i in barriers.query(p, predicate="dwithin", distance=.6)]
            available = available.difference(union_all(edges).buffer(.45))
            if available.area < 8:
                continue
        if cemetery:
            interior_walk = paths.intersection(p.buffer(-1.0)).intersection(play)
            if lawn is None:
                continue
            greens = available.intersection(lawn)
            if hard is not None:
                greens = greens.difference(hard)
            usable_lawn = [part for part in pieces(greens, "Polygon") if part.area >= 12]
            if interior_walk.area < 8 and not usable_lawn:
                continue
            for part in usable_lawn:
                flat("Park activity surfaces", part, .147, (111, 134, 89), 6, False)
            plot = union_all(usable_lawn)
            cemetery_assets=set()
            markers, inferred = grave_markers(t.get("_osm", "way/"+str(key)), p, plot, paths, hard, nav,
                                              tags, nodes, solid, group, face,catalog=catalog,assets=cemetery_assets)
            entry = interior_walk.representative_point() if interior_walk.area >= 8 else plot.representative_point()
            facilities.append(dict(osm=key, kind=what, sport="", name=t.get("name", ""),
                                  model="cemetery grounds and blank grave markers", x=round(entry.x,2), z=round(entry.y,2),
                                  walkAreaM2=round(interior_walk.area), lawnAreaM2=round(sum(p.area for p in usable_lawn)),
                                  mappedMarkers=markers,inferredMarkers=inferred,assets=sorted(cemetery_assets),
                                  layoutSource="mapped boundary and available vegetation; marker rows inferred and uninscribed"))
            continue
        sport=t.get("sport","")
        surface=t.get("surface","")
        finish = pitch_finish(t)
        grass_pitch = finish == "turf"
        tone=(97,125,83) if (grass_pitch or surface=="grass") else (117,143,125) if sport=="tennis" else (142,128,113) if what=="playground" else (138,138,130)
        if what == "track" and sport == "running" and p.interiors:
            tone = (125,83,77) if surface not in ("paved","asphalt","concrete") else (116,117,113)
        if sport == "basketball":
            fallback = (135, 120, 104) if surface == "clay" else (130, 132, 127)
            sampled = cover.surface_color(available) if cover is not None else None
            tone = tuple(round(.65 * base + .35 * pixel) for base, pixel in zip(fallback, sampled)) if sampled else fallback
        activity_parts=list(pieces(available,"Polygon"))
        if activity_surfaces is not None:
            activity_surfaces.extend(activity_parts)
        if grass_pitch:
            # Reuse the continuous colliding Gardens mesh wherever it already owns
            # the field. Only missing turf receives geometry, using the same datum,
            # world-metre UVs and landscape material as the surrounding grass.
            if lawn is not None and lawn_index is None:
                lawn_index=STRtree(list(pieces(lawn,"Polygon")))
            missing=available
            if lawn_index is not None:
                nearby=lawn_index.query(available,predicate="intersects")
                if len(nearby):
                    missing=missing.difference(union_all(lawn_index.geometries[nearby]))
            if hard is not None and not missing.is_empty:
                missing=missing.difference(hard)
            for part in pieces(missing,"Polygon"):
                flat("Gardens",part,.12,(118,153,79),6,True)
        elif what=="playground" and not surface:
            # The mapped outline marks use, not coverage. Retain the underlying grass,
            # woodland and paths outside positively observed exposed surfacing.
            exposed=cover.exposed_play_surface(available) if cover is not None else Polygon()
            if hard is not None:
                exposed=exposed.difference(hard)
            if known_lawn is not None:
                exposed=exposed.difference(known_lawn)
            for part in pieces(exposed,"Polygon"):
                if part.area>=8:
                    flat("District finish earth",part,.145,tone,0,True)
        elif what != "pitch" or finish or sport in ("tennis", "skateboard", "skateboarding"):
            # An unclassified pitch outline says where people play. Keep the
            # existing ground visible unless the finish or court type is known.
            layer,mode="Park activity surfaces",6 if surface=="grass" else 4 if sport=="basketball" and surface!="clay" else 0
            if what=="pitch" and surface in ("asphalt","concrete","concrete:plates"):
                mode=4 if surface=="asphalt" else 5
            if what=="playground":
                layer,mode={
                    "asphalt":(layer,4),"concrete":(layer,5),"concrete:plates":(layer,5),
                    "woodchips":("District finish mulch playground",0),"mulch":("District finish mulch playground",0),
                    "gravel":("District finish gravel",0),"fine_gravel":("District finish gravel",0),
                    "dirt":("District finish earth",0),"ground":("District finish earth",0),
                }.get(surface,(layer,mode))
            for part in activity_parts:
                flat(layer,part,.145,tone,mode,True)
        rect=list(p.minimum_rotated_rectangle.exterior.coords)
        a,b=max(zip(rect,rect[1:]),key=lambda e:math.dist(*e))
        if b < a:
            a,b = b,a
        length=math.dist(a,b); width=p.minimum_rotated_rectangle.area/length
        dx,dz=(b[0]-a[0])/length,(b[1]-a[1])/length
        q=p.minimum_rotated_rectangle.centroid
        anchor = available.representative_point()
        def pt(u,v):return (q.x+dx*u-dz*v,q.y+dz*u+dx*v)
        def stripe(a,b):
            for part in pieces(LineString([pt(*a),pt(*b)]).buffer(.045,cap_style="flat").intersection(available),"Polygon"):
                flat("Park court lines",part,.157,(217,214,194),0,False)
        def field_stripe(line, drawing_area):
            paint=line.buffer(.055,cap_style="flat").intersection(drawing_area)
            for part in pieces(paint,"Polygon"):
                flat("Park court lines",part,.132 if grass_pitch else .157,(224,221,202),0,False)
        detail = {}
        model="mapped playground boundary" if what=="playground" and not surface else "mapped surface"
        if what=="track" and sport=="running":
            detail=running_lanes(p,t,available,field_stripe)
        elif what=="pitch" and (layout_sports:=sport_values(t)) in ({"soccer"},{"american_football"}):
            def field_member(layer, shape, bottom, top, color, **options):
                drop=.025 if grass_pitch else 0.
                solid(layer,shape,bottom-drop,top-drop,color,**options)
            detail=field_layout(next(iter(layout_sports)),(length,width),pt,p,available,play,field_stripe,field_member)
        elif sport=="basketball":
            detail = basketball((length, width), pt, available, paths, flat, solid, pieces, group, face, nav) or {}
        elif sport=="tennis" and 20<=length<=48 and 8<=width<=29:
            u=min(11.885,length*.46);v=min(5.485,width*.46)
            for k in (-v,-v*.75,v*.75,v):stripe((-u,k),(u,k))
            for k in (-u,-u*.54,u*.54,u):stripe((k,-v if abs(k)==u else -v*.75),(k,v if abs(k)==u else v*.75))
            stripe((-u*.54,0),(u*.54,0))
            net=LineString([pt(0,-v),pt(0,v)]).buffer(.035,cap_style="square")
            if available.covers(net):
                solid("Tennis net",net,.20,1.07,(99,105,96),0,(215,214,201))
                for side in (-v,v):solid("Tennis posts",Point(pt(0,side)).buffer(.065,quad_segs=2),.12,1.18,(73,86,74))
            model="tennis court measured to pitch"
        elif sport in ("skateboard","skateboarding") and length>=9 and width>=5 and not len(mapped.query(p,predicate="intersects")):
            # A low concrete bank across one end of the mapped deck. Keep the
            # runout and pedestrian approaches clear; equipment dimensions are inferred.
            u=min(length*.26,6);v=min(width*.32,3.0)
            bank=LineString([pt(u,-v),pt(u,v)]).buffer(.95,cap_style="flat")
            if available.covers(bank):
                rise=min(.82,width*.095)
                # Wind the top upward, and close the two flanks and high back.
                corners=[pt(u-.95,-v),pt(u-.95,v),pt(u+.95,v),pt(u+.95,-v)]
                top=[(x,.16+(rise if i>=2 else 0),z) for i,(x,z) in enumerate(corners)]
                bottom=[(x,.145,z) for x,z in corners]
                mesh=group("Skate bank",pt(u,0),True)
                face(mesh,top,corners,(156,155,145),0,[0,1,2,0,2,3])
                for i in range(4):
                    j=(i+1)%4
                    face(mesh,[bottom[i],bottom[j],top[j],top[i]],[(0,0),(1,0),(1,1),(0,1)],(133,133,127),0,[0,1,2,0,2,3])
                rail=LineString([pt(-u,-v*.43),pt(-u,v*.43)]).buffer(.038,cap_style="flat")
                if available.covers(rail):
                    solid("Skate rail",rail,.47,.54,(89,97,99),collision=True)
                    for off in (-v*.38,v*.38):
                        solid("Skate rail legs",Point(pt(-u,off)).buffer(.04,quad_segs=2),.14,.47,(98,105,105))
                model="inferred bank and runout in mapped skate area"
        elif what=="playground" and available.area>=40 and not len(mapped.query(p,predicate="intersects")):
            ornaments=inferred_play((anchor.x,anchor.y),(dx,dz),available,flat,solid,group,face,nav)
            if ornaments:
                detail=dict(model="inferred play equipment in mapped playground",
                            layoutSource="mapped playground; regional equipment and positions inferred",
                            equipment=ornaments)
        facility = dict(osm=key,kind=what,sport=sport,model=model,x=round(anchor.x,2),z=round(anchor.y,2))
        facility.update(detail)
        if grass_pitch:facility["playingSurface"]="regional grass"
        facilities.append(facility)
    return facilities
