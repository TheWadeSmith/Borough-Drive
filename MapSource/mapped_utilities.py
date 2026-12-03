"""Meshes from mapped utility infrastructure. Coordinates and heights are in metres."""
import math

import numpy as np
from shapely import get_coordinates, prepare
from shapely.geometry import LineString, Point
from shapely.ops import unary_union

WATER_TOWER = "water_tower"
SUPPORT_TYPES = {"pole", "tower"}
WIRE_TYPES = {"line", "minor_line"}
ROAD_CLEARANCE = 5.8
UV = ((0, 0), (1, 0), (1, 1), (0, 1))


def outdoor(tags):
    return (tags.get("location") not in {"underground", "underwater", "indoor", "roof", "rooftop"}
            and tags.get("indoor") != "yes")


def ground_flagpole(tags):
    return (outdoor(tags) and tags.get("support") not in {"wall", "wall_mounted", "building", "roof"}
            and tags.get("level", "0") in ("0", ""))


def flag_identity(tags):
    # The first identity is the upper flag when the source describes a stack.
    for key in ("flag:wikidata", "flag:name"):
        identity = tags.get(key, "").split(";")[0].strip().casefold()
        if identity:
            return {"q42537": "US", "united states": "US", "q43192": "FR", "france": "FR"}.get(identity)
    return None


def flag_cloth(polygon, identity, top):
    """Small piecewise-curved cloth, painted on both sides in the furniture mesh."""
    length = min(2.7, top * .26)
    depth = length / (1.9 if identity == "US" else 1.5)
    red, white, blue = (176, 39, 52), (241, 239, 229), (40, 56, 90)
    def wave(u, v):
        return (.16 * u * math.sin(u * math.tau * 1.3 + v*.8), top-.25-depth*v-.11*u, -.035-length*u)
    def patch(vertices, color, relief=0):
        points = [wave(u, v) for u, v in vertices]
        for side in (-1, 1):
            polygon([(x+side*relief,y,z) for x,y,z in points], color, (side, 0, 0))
    def band(left, right, upper, lower, color):
        divisions = max(1, math.ceil((right-left)*14))
        for step in range(divisions):
            a = left+(right-left)*step/divisions
            b = left+(right-left)*(step+1)/divisions
            patch([(a,upper), (a,lower), (b,lower), (b,upper)], color)
    if identity == "FR":
        for i, color in enumerate((blue, white, red)):
            band(i/3, (i+1)/3, 0, 1, color)
    elif identity == "US":
        canton_w, canton_h = .40, 7/13
        for stripe in range(13):
            band(canton_w if stripe < 7 else 0, 1, stripe/13, (stripe+1)/13, red if stripe%2 == 0 else white)
        band(0, canton_w, 0, canton_h, blue)
        for row in range(9):
            for col in range(6-row%2):
                u = canton_w*(col+(.5 if row%2 == 0 else 1))/6
                v = canton_h*(row+1)/10
                rays = [(u+math.sin(j*math.tau/10)*(.010 if j%2==0 else .004),
                         v-math.cos(j*math.tau/10)*(.018 if j%2==0 else .007)) for j in range(10)]
                for j in range(10):
                    patch([(u,v),rays[j],rays[(j+1)%10]], white, .003)


def tower_areas(polygons):
    return [(tag.get("_osm", "way/"+key), tag, outline) for key, tag, outline in polygons
            if tag.get("man_made")==WATER_TOWER and outdoor(tag)]


def duplicate_tower_shell(outline, towers):
    """Reject an imported shell only when it matches the mapped tank footprint."""
    for _, _, tank in towers:
        if tank.intersects(outline) and tank.intersection(outline).area >= .72*max(tank.area, outline.area):
            return True
    return False


def tube(layer, start, stop, radius, color, group, face, *, end_radius=None, solid=False, sides=8, caps=False):
    a, b = np.asarray(start, dtype=float), np.asarray(stop, dtype=float)
    axis = b-a
    length = np.linalg.norm(axis)
    if length < .001:
        return
    axis /= length
    u = np.cross(axis, (0, 1, 0) if abs(axis[1]) < .8 else (1, 0, 0))
    u /= np.linalg.norm(u)
    v = np.cross(axis, u)
    ring = [u*math.cos(i*math.tau/sides)+v*math.sin(i*math.tau/sides) for i in range(sides)]
    ra, rb = [a+radius*n for n in ring], [b+(radius if end_radius is None else end_radius)*n for n in ring]
    mesh = group(layer, ((a[0]+b[0])/2, (a[2]+b[2])/2), solid)
    tiled = layer.startswith("District finish ")
    for i in range(sides):
        j = (i+1)%sides
        low,high=radius*math.tau*i/sides,radius*math.tau*(i+1)/sides
        uv=((low,0),(high,0),(high,length),(low,length)) if tiled else UV
        face(mesh, (ra[i],ra[j],rb[j],rb[i]), uv, color, 0, (0,1,2,0,2,3), world_space=True)
    if caps:
        fan = [i for k in range(1,sides-1) for i in (0,k,k+1)]
        for points in (ra[::-1],rb):
            uv=[(float(np.dot(p-a,u)),float(np.dot(p-a,v))) for p in points] if tiled else ((0,0),)*sides
            face(mesh, points, uv, color, 0, fan, world_space=True)


def add_water_towers(areas, nodes, node_tags, play, blocked, ground, group, face, nav, number):
    positions = [(key, tag, outline.representative_point(), outline) for key,tag,outline in areas]
    for node,tag in node_tags.items():
        if tag.get("man_made")!=WATER_TOWER or not outdoor(tag):
            continue
        at=Point(nodes[node])
        if not any(outline.distance(at)<2 for _,_,outline in areas):
            positions.append(("node/"+node,tag,at,None))
    rows = []
    for key, tag, center, outline in positions:
        fallback = max(14, min(37, math.sqrt(outline.area)*2.3)) if outline is not None else 26
        height = min(100, max(3, number(tag.get("height"),fallback)))
        radius = min(15, center.distance(outline.boundary)) if outline is not None else min(7,height*.19)
        if radius < .8:
            continue
        tank = center.buffer(radius)
        if not play.covers(center) or blocked.intersects(tank):
            continue
        x,z = center.coords[0]
        base = ground.height(x,z)
        layer, stem_color, tank_color = "Water tower", (159,159,148), (178,187,186)
        stem = max(.30,radius*.27)
        footing = stem*1.38
        def section(lo, hi, lower, upper, color, solid=False, caps=False, finish=layer):
            tube(finish, (x,base+lo,z), (x,base+hi,z), lower,color,group,face,
                 end_radius=upper,solid=solid,sides=20,caps=caps)
        section(-.35,.38,footing,footing,(106,109,104),True,True,"District finish castconcrete")
        section(.38,height*.72,stem*1.12,stem,stem_color,True)
        rings=((.66,.29),(.74,.63),(.81,.92),(.87,1.),(.92,.94),(.97,.58),(1.,.05))
        for (lo, r0),(hi, r1) in zip(rings, rings[1:]):
            section(lo*height,hi*height,r0*radius,r1*radius,tank_color,caps=hi==1.)
        nav.append(center.buffer(footing))
        rows.append(dict(osm=key,kind="water tower",name=tag.get("name",""),x=round(x,2),z=round(z,2),
                         height=round(height,2),heightSource="mapped" if number(tag.get("height"),0)>0 else "estimated",
                         diameter=round(radius*2,2)))
    return rows


def checked_supports(nodes, tags, play, blocked, ground, number):
    supports = {}
    for ref, tag in tags.items():
        kind = tag.get("power")
        if kind not in SUPPORT_TYPES or not outdoor(tag) or tag.get("support") in ("wall","building"):
            continue
        at = Point(nodes[ref])
        radius = .28 if kind == "pole" else 2.45
        if not play.covers(at) or blocked.intersects(at.buffer(radius)):
            continue
        default = 10.8 if kind == "pole" else 31
        height = min(80,max(2,number(tag.get("height"),default)))
        x,z = at.coords[0]
        supports[ref]=(kind,(x,ground.height(x,z),z),height,tag.get("material"),radius)
    return supports


def support_pairs(refs, nodes, supports, tags):
    previous=None
    bends=[]
    for ref in refs:
        if ref not in nodes or (tags.get(ref,{}).get("power") in SUPPORT_TYPES and ref not in supports):
            previous=None
            bends=[]
        elif ref in supports:
            if previous is not None and previous!=ref:
                line=LineString((nodes[previous],nodes[ref]))
                if line.length>3 and all(line.distance(Point(p))<=1.0 for p in bends):
                    yield previous,ref,line
            previous=ref
            bends=[]
        elif previous is not None:
            bends.append(nodes[ref])


def surface_clearance(points, ground, radius):
    """The wire and the terrain mesh are linear between their breakpoints."""
    line = LineString([(x,z) for x,_,z in points])
    distances = np.linspace(0,line.length,len(points))
    samples = list(distances)
    if hasattr(ground, "tree"):
        for i in ground.tree.query(line, predicate="intersects"):
            for x,z in get_coordinates(line.intersection(ground.tree.geometries[i])):
                samples.append(line.project(Point(x,z)))
    heights = [p[1] for p in points]
    clearance = math.inf
    for distance in samples:
        p = line.interpolate(distance)
        clearance = min(clearance, float(np.interp(distance,distances,heights))-ground.height(p.x,p.y)-.18-radius)
    return clearance


def overhead_attachment(tag):
    if tag.get("man_made")=="guy_wire" or tag.get("line")=="guy_wire":
        return "guy"
    if tag.get("power") in WIRE_TYPES | {"cable"} and (
            tag.get("line") in ("service","service_drop") or tag.get("cable")=="service_drop"):
        return "drop"
    return None


def pole_transformers(ref, nodes, tags, mounted):
    explicit=tags[ref].get("transformer","")
    count=tags[ref].get("transformer:count","")
    if count.isdecimal() and 1<=int(count)<=3:
        return int(count)
    if explicit in ("yes","distribution","pole_mounted"):
        return 1
    point=Point(nodes[ref])
    return min(3,len(mounted.query(point,predicate="dwithin",distance=.30)))


def distribution_transformer(x,y,z,angle,group,face):
    dx,dz=math.cos(angle),math.sin(angle)
    for lo,hi,r,end,color in ((-.36,.28,.179,.179,(132,141,137)),(.276,.335,.21,.194,(114,124,122)),
            (.326,.405,.082,.082,(73,80,74)),(.401,.48,.055,.050,(94,103,97))):
        tube("Electrical hardware",(x,y+lo,z),(x,y+hi,z),r,color,group,face,end_radius=end,caps=True,sides=10)
    tube("Electrical hardware",(x-dx*.31,y-.20,z-dz*.31),(x,y-.20,z),.036,(110,117,108),group,face)


def emit_explicit_attachments(nodes, tags, ways, supports, play, protected, buildings, bridges, ground, group, face, nav, number):
    from shapely.ops import substring

    emitted=set()
    rows=[]
    for key,(tag,refs) in ways.items():
        kind=overhead_attachment(tag)
        if kind is None or not outdoor(tag) or len(refs)!=2 or any(r not in nodes for r in refs):
            continue
        first,last=refs if refs[0] in supports else refs[::-1]
        if first not in supports or supports[first][0]!="pole" or last in supports:
            continue
        target=tags.get(last,{})
        if not outdoor(target) or (kind,first,last) in emitted:
            continue
        line=LineString([nodes[first],nodes[last]])
        if not play.covers(line) or not 1.6 < line.length < (24 if kind=="guy" else 48):
            continue
        x,z=nodes[last]
        a=supports[first][1]
        height=supports[first][2]
        world_end=ground.height(x,z)
        if kind=="guy":
            if target.get("power")!="anchor" and target.get("man_made")!="guy_anchor":
                continue
            if protected.intersects(line.buffer(.16)):
                continue
            start=(a[0],a[1]+height*.71,a[2])
            end=(x,world_end+.18,z)
            tube("Electrical hardware",start,end,.016,(85,88,80),group,face,sides=5)
            guard_stop=tuple(v+(u-v)*min(.88,1.75/math.dist(start,end)) for u,v in zip(start,end))
            tube("Electrical hardware",end,guard_stop,.057,(155,134,61),group,face,caps=True)
            tube("Electrical fittings",(x,world_end-.08,z),end,.09,(102,105,97),group,face,solid=True,caps=True)
            nav.append(Point(x,z).buffer(.10))
        else:
            if target.get("power") not in ("connection","terminal") or not (
                    target.get("location")=="building" or target.get("support") in ("wall","building")):
                continue
            fitting=number(target.get("height"),0)
            anchor=Point(x,z)
            if not 3.5<=fitting<=12 or buildings.boundary.distance(anchor)>.26:
                continue
            prefix=substring(line,0,line.length-.32).buffer(.10)
            if buildings.intersects(prefix) or bridges.intersects(line.buffer(.12)):
                continue
            start=(a[0],a[1]+height-.72,a[2])
            end=(x,world_end+fitting,z)
            sag=min(.64,line.length*.017)
            points=[tuple(u+(v-u)*t for u,v in zip(start,end)) for t in np.linspace(0,1,9)]
            points=[(q,h-4*sag*t*(1-t),w) for t,(q,h,w) in zip(np.linspace(0,1,9),points)]
            if surface_clearance(points,ground,.018)<ROAD_CLEARANCE:
                continue
            for u,v in zip(points,points[1:]):
                tube("Service drops",u,v,.018,(71,76,74),group,face,sides=5)
        emitted.add((kind,first,last))
        rows.append(dict(osm="way/"+key,kind="guy guard" if kind=="guy" else "service drop",support=first,
                         target=last,x=round(x,2),z=round(z,2),metres=round(line.length,2)))
    return rows


def emit_power(nodes, node_tags, ways, supports, play, buildings, bridged, ground, group, face, nav):
    from shapely.strtree import STRtree

    rows=[]
    mounted=STRtree([Point(nodes[n]) for n,t in node_tags.items() if n in nodes and t.get("power")=="transformer" and outdoor(t)
                    and (t.get("location") in ("pole","overhead") or t.get("transformer:mounting")=="pole")])
    for ref, (kind, base, height, material, radius) in supports.items():
        x,y,z=base
        layer="District finish worniron" if kind=="tower" else "Electrical supports"
        def part(a,b,r,color,solid=False,end=None):
            tube(layer,a,b,r,color,group,face,end_radius=end,solid=solid,caps=True)
        if kind=="pole":
            color=(126,133,137) if material in ("concrete","metal","steel") else (104,81,61)
            part((x,y-.38,z),(x,y+height,z),.18,color,True,.095)
            nav.append(Point(x,z).buffer(.20))
            kind_material="steel" if material in ("metal","steel") else "concrete" if material=="concrete" else "wood"
            if kind_material=="wood":
                part((x,y+.15,z),(x,y+.48,z),.183,(95,81,65))
                part((x,y+height-.44,z),(x,y+height-.38,z),.104,(103,108,99))
            count=pole_transformers(ref,nodes,node_tags,mounted) if height>=6. else 0
            bank=Point(x,z).buffer(.58)
            if count and play.covers(bank) and buildings.disjoint(bank) and bridged.disjoint(bank):
                angle=math.tau*(int(ref)%17)/17 if ref.isdecimal() else 0.
                for i in range(count):
                    turn=angle+i*math.tau/count
                    distribution_transformer(x+.30*math.cos(turn),y+height*.73,z+.30*math.sin(turn),turn,group,face)
                rows.append(dict(osm="node/"+ref,kind="pole transformer bank",count=count,x=round(x,2),z=round(z,2)))
            rows.append(dict(osm="node/"+ref,kind="power pole",material=kind_material,
                             x=round(x,2),z=round(z,2),height=round(height,2)))
            continue
        else:
            color=(124,135,137)
            corners=((-1,-1),(-1,1),(1,-1),(1,1))
            foot_heights={(dx,dz):ground.height(x+dx*1.52,z+dz*1.52) for dx,dz in corners}
            tower_top=y+height

            def leg_point(dx,dz,t):
                half=1.52-t*.98
                foot_y=foot_heights[dx,dz]-.35
                return (x+dx*half,foot_y+(tower_top-foot_y)*t,z+dz*half)

            for dx,dz in corners:
                low=leg_point(dx,dz,0)
                part(low,leg_point(dx,dz,1),.095,color,True,.066)
                nav.append(Point(low[0],low[2]).buffer(.15))
                for i in range(4):
                    a,b=i/4,(i+1)/4
                    start=leg_point(dx,dz,a)
                    part(start,leg_point(-dx,dz,b),.045,color)
                    part(start,leg_point(dx,-dz,b),.045,color)
        rows.append(dict(osm="node/"+ref,kind="power "+kind,x=round(x,2),z=round(z,2),height=round(height,2)))

    emitted=set()
    for key, (tag,refs) in ways.items():
        if tag.get("power") not in WIRE_TYPES or not outdoor(tag) or overhead_attachment(tag):
            continue
        for first,last,line in support_pairs(refs,nodes,supports,node_tags):
            pair=frozenset((first,last))
            if pair in emitted or not play.covers(line) or line.length>(600 if tag["power"]=="line" else 160):
                continue
            tower = supports[first][0]==supports[last][0]=="tower"
            count_tag=tag.get("cables","3")
            count=min(6,max(1,int(count_tag))) if count_tag.isdecimal() else 3
            radius=.029 if tower else .023
            wide=3.0 if tower else .75
            levels=2.6 if tower else .62
            xa,za=line.coords[0]
            xb,zb=line.coords[-1]
            dx,dz=(zb-za)/line.length,(xa-xb)/line.length
            start=supports[first][1][1]+supports[first][2]-.48
            end=supports[last][1][1]+supports[last][2]-.48
            count_steps=max(6,math.ceil(line.length/4))
            sag=min(11 if tower else 2.4,line.length*(.029 if tower else .022))
            clearance=math.inf
            conductors=[]
            for i in range(count):
                columns=min(3,count-i//3*3)
                offset=wide*(i%3-(columns-1)/2)
                cross=LineString([(xa+dx*offset,za+dz*offset),(xb+dx*offset,zb+dz*offset)])
                if not play.covers(cross) or buildings.intersects(cross.buffer(.12)) or bridged.intersects(cross):
                    break
                height_offset=levels*(i//3)
                points=[(xa+(xb-xa)*t+dx*offset,start+(end-start)*t-height_offset-4*sag*t*(1-t),
                         za+(zb-za)*t+dz*offset) for t in np.linspace(0,1,count_steps+1)]
                low=surface_clearance(points,ground,radius)
                # The terrain tree encloses real district meshes; exact chord/triangle crossings are sampled too.
                if low < ROAD_CLEARANCE:
                    break
                clearance=min(clearance,low)
                conductors.append(points)
            if len(conductors)!=count:
                continue
            emitted.add(pair)
            for points in conductors:
                for a,b in zip(points,points[1:]):
                    tube("Overhead electrical wires",a,b,radius,(70,74,74),group,face,sides=5)
                for x,z,wire in ((xa,za,points[0]),(xb,zb,points[-1])):
                    at=(wire[0],wire[1]-.16,wire[2])
                    origin=(x,at[1],z)
                    tube("Electrical hardware",origin,at,.067,(132,139,134),group,face)
                    tube("Electrical hardware",at,wire,.067,(101,104,88),group,face,caps=True)
            rows.append(dict(osm="way/"+key,kind="overhead span",supports=[first,last],conductors=count,
                             metres=round(line.length,2),clearance=round(clearance,2),sag=round(sag,2)))
    return rows


def bake(nodes, node_tags, ways, tower_footprints, play, traffic, pedestrian_surfaces, buildings, water,
         decks, ground, group, face, nav, number, *, occupied=()):
    bridges=unary_union([deck.footprint for deck in decks if deck.kind=="bridge"])
    blocked=unary_union([traffic, *pedestrian_surfaces, buildings, water, bridges, *occupied])
    prepare(blocked);prepare(buildings);prepare(bridges)
    rows=add_water_towers(tower_footprints,nodes,node_tags,play,blocked,ground,group,face,nav,number)
    supports=checked_supports(nodes,node_tags,play,blocked,ground,number)
    rows.extend(emit_power(nodes,node_tags,ways,supports,play,buildings,bridges,ground,group,face,nav))
    rows.extend(emit_explicit_attachments(nodes,node_tags,ways,supports,play,blocked,buildings,bridges,ground,group,face,nav,number))
    return rows
