"""Metric East Coast park fixtures for mapped equipment and bounded playground infill."""
import math

import numpy as np
from shapely import union_all
from shapely.geometry import LineString, Point, Polygon
from shapely.ops import nearest_points
from shapely.strtree import STRtree
from town_object_donors import town_object_mesh

IRON = ("worniron", (113, 121, 117))
STEEL = ("metal", (153, 164, 161))
WOOD = ("boardwalk", (156, 127, 92))
STONE = ("stone", (187, 181, 167))
BRICK = ("brick", (172, 129, 107))
DARK = (None, (57, 65, 62))
WARM = (None, (166, 95, 49))
PLAY_BLUE = (None, (65, 113, 123))
IVORY = (None, (225, 223, 209))


def local(origin, axis, u, v):
    x, z = origin
    dx, dz = axis
    return x + dx*u - dz*v, z + dz*u + dx*v


def rectangle(origin, axis, width, depth):
    a, b = width/2, depth/2
    return Polygon([local(origin,axis,u,v) for u,v in ((-a,-b),(a,-b),(a,b),(-a,b))])


def heading(axis):
    return round(math.degrees(math.atan2(axis[0], axis[1])) % 360, 1)


class Fixture:
    """Shape parts in metres. Collision stays on structural solids."""
    def __init__(self, origin, axis, label, solid, group, face):
        self.origin, self.axis, self.label = origin, axis, label
        self.solid, self.group, self.face = solid, group, face

    def xz(self,u,v):
        return local(self.origin,self.axis,u,v)

    def xyz(self,point):
        u,y,v=point
        x,z=self.xz(u,v)
        return x,y,z

    def layer(self,finish):
        return "District finish "+finish[0] if finish[0] else self.label

    def block(self,u,v,width,depth,lo,hi,finish,collision=True):
        return self.solid(self.layer(finish),rectangle(self.xz(u,v),self.axis,width,depth),
                          lo,hi,finish[1],collision=collision)

    def post(self,u,v,radius,lo,hi,finish,collision=True):
        pad=Point(self.xz(u,v)).buffer(radius,quad_segs=3)
        self.solid(self.layer(finish),pad,lo,hi,finish[1],collision=collision)

    def panel(self,points,finish,*,collision=False,world_space=False,two_sided=False):
        coords=[self.xyz(p) for p in points]
        # The first and last edges provide metric UVs for the laid board or wall.
        u=math.dist(coords[0],coords[1]);v=math.dist(coords[0],coords[-1])
        uv=[(0,0),(u,0),(u,v),(0,v)]
        indices=[0,1,2,0,2,3]
        if two_sided:
            # Separate the back face so Unity can recalculate opposing normals.
            coords=coords+coords
            uv=uv+uv
            indices.extend((6,5,4,7,6,4))
        self.face(self.group(self.layer(finish),self.origin,collision),coords,uv,finish[1],0,indices,
                  world_space=world_space)

    def bar(self,a,b,r,finish,*,collision=False,world_space=False):
        start,end=np.asarray(a,dtype=float),np.asarray(b,dtype=float)
        axis=end-start
        ref=(0.,1.,0.) if abs(axis[1])<.9*np.linalg.norm(axis) else (1.,0.,0.)
        side=np.cross(ref,axis);side*=r/np.linalg.norm(side)
        up=np.cross(axis,side);up*=r/np.linalg.norm(up)
        ring=[side*math.cos(i*math.tau/6)+up*math.sin(i*math.tau/6) for i in range(6)]
        for i,offset in enumerate(ring):
            following=ring[(i+1)%len(ring)]
            self.panel((start+offset,start+following,end+following,end+offset),finish,
                       collision=collision,world_space=world_space)


def emit_donor(kit,catalog,role,base_y,*,collision=True,match=None):
    donor=town_object_mesh(catalog,role)
    if donor is None:
        return None
    asset_id,triangles=donor
    if match is not None:
        xmin,xmax,ymax,zmin,zmax=match
        if any(not (xmin<=v[0]<=xmax and base_y+v[1]<=ymax and zmin<=v[2]<=zmax)
               for _,triangle in triangles for v in triangle):
            return None
    for finish,triangle in triangles:
        coords=[kit.xyz(v[:3]) for v in triangle]
        painted_rocker=role=="two-seat-rocker" and finish=="shopframe"
        layer=kit.label if painted_rocker else "District finish "+finish
        tint=(67,113,79) if painted_rocker else (255,255,255)
        kit.face(kit.group(layer,kit.origin,collision),
                 [(x,y+base_y,z) for x,y,z in coords], [v[3:5] for v in triangle],
                 tint,17 if painted_rocker else 0,[0,1,2])
    catalog.include_object(asset_id)
    return asset_id


def special_kind(tags):
    if tags.get("amenity")=="drinking_water" and (tags.get("bottle")=="yes" or tags.get("bottle_filling")=="yes"):
        return "bottle filler"
    if tags.get("amenity")=="dog_waste" or (tags.get("amenity")=="waste_basket"
            and tags.get("waste") in ("dog_excrement","dog_waste")):
        return "dog waste station"
    return None


def street_variant(kind,box,tube,obstacle):
    """Use the placed street object's callbacks and ordinary collision registration."""
    if kind=="bottle filler":
        box(0,.66,0,.37,1.04,.30,IRON[1],True)
        box(0,1.15,.01,.43,.075,.38,STEEL[1],True)
        box(0,1.35,-.15,.39,.41,.08,STEEL[1],True)
        tube((0,1.48,-.12),(0,1.48,.06),.023,IRON[1])
        box(0,1.195,.092,.25,.018,.16,DARK[1])
        lip=(176,181,174)
        for x in (-.128,.128):
            box(x,1.207,.092,.012,.012,.171,lip)
        box(0,1.207,.175,.256,.012,.012,lip)
        box(0,1.266,-.107,.049,.034,.012,(102,113,111))
        for x in (-.149,.149):
            box(x,.793,.151,.011,.68,.005,(77,88,83))
        obstacle(.43,.38)
    elif kind=="dog waste station":
        tube((0,.12,0),(0,1.65,0),.038,IRON[1],solid=True)
        box(0,1.18,.10,.28,.30,.16,(78,108,79),True)
        box(0,1.132,.185,.15,.038,.016,DARK[1])
        box(0,1.59,0,.30,.17,.045,(82,115,83))
        box(0,.47,-.11,.34,.58,.33,(78,108,79),True)
        box(0,.79,-.11,.38,.065,.36,IRON[1])
        obstacle(.38,.52)
    else:
        return False
    return True


# Sizes include an operating and fall-clearance envelope, in metres.
PLAY_SIZE = {"swing":(3.8,5.8),"toddler swing":(3.5,4.8),
             "play tower":(4.6,4.2),"slide":(4.8,3.0),"climbing frame":(4.2,3.6),
             "seesaw":(4.2,2.25),"two-seat rocker":(4.0,2.40)}


def play_kind(tags):
    kind=tags.get("playground")
    if kind in ("swing","baby_swing","toddler_swing"):
        return ("toddler swing" if kind!="swing" or tags.get("baby")=="yes"
                or tags.get("baby_swing")=="yes" else "swing")
    if kind in ("springy","rocker","spring_rider") and (tags.get("seats")=="2" or tags.get("capacity")=="2"):
        return "two-seat rocker"
    return {"slide":"slide","climbingframe":"climbing frame","climbing_frame":"climbing frame",
            "seesaw":"seesaw","teeter_totter":"seesaw",
            "climbing":"climbing frame","structure":"play tower","frame":"play tower",
            "tower":"play tower"}.get(kind)


def play_piece(kit,kind,catalog=None):
    if kind in ("seesaw","two-seat rocker"):
        if kind=="two-seat rocker":
            authored=emit_donor(kit,catalog,"two-seat-rocker",.14,
                                match=(-1.04,1.04,1.38,-.40,.40))
            if authored:
                return authored
        kit.block(0,0,.53,.44,.12,.22,STONE)
        kit.bar((-.19,.21,0),(0,.64,0),.061,IRON,collision=True)
        kit.bar((.19,.21,0),(0,.64,0),.061,IRON,collision=True)
        kit.bar((-.04,.65,-.28),(-.04,.65,.28),.05,STEEL)
        y0=.64
        tilt=.105 if kind=="seesaw" else .02
        kit.bar((-1.15,y0+tilt,0),(1.15,y0-tilt,0),.067,PLAY_BLUE,collision=True)
        for sign in (-1,1):
            y=y0-sign*tilt
            kit.block(sign*1.03,0,.34,.31,y+.053,y+.127,WOOD,False)
            kit.bar((sign*.74,y+.03,0),(sign*.74,y+.34,0),.038,IRON)
            kit.bar((sign*.74,y+.34,-.17),(sign*.74,y+.34,.17),.033,IRON)
        return None
    if kind in ("swing","toddler swing"):
        toddler=kind=="toddler swing"
        top=1.99 if toddler else 2.46
        for u in (-1.42,1.42):
            for v in (-.74,.74):
                kit.bar((u,.12,v),(u,top,0),.06,PLAY_BLUE,collision=True)
        kit.bar((-1.54,top,0),(1.54,top,0),.057,IRON)
        seat=.51 if toddler else .56
        for u in (-.64,.64):
            for a in (-.17,.17):
                kit.bar((u+a,top,0),(u+a,seat,0),.011,STEEL)
            kit.block(u,0,.41,.29,seat,seat+.065,DARK,False)
            if toddler:
                kit.block(u,-.12,.40,.065,seat,seat+.34,PLAY_BLUE,False)
                kit.bar((u-.20,seat+.22,.12),(u+.20,seat+.22,.12),.025,PLAY_BLUE)
    elif kind=="climbing frame":
        for u in (-1.05,1.05):
            for v in (-.62,.62):
                kit.bar((u,.10,v),(u*.70,1.96,0),.042,PLAY_BLUE,collision=True)
        for n in range(5):
            y=.38+.29*n
            v=.62*(1-y/1.98)
            for side in (-1,1):
                kit.bar((-1.02+y*.15,y,v*side),(1.02-y*.15,y,v*side),.025,WOOD)
        kit.bar((-1.02,1.96,0),(1.02,1.96,0),.045,IRON)
    else:
        tower=kind=="play tower"
        platform=1.12 if tower else 1.23
        for u in (-.87,-.03):
            for v in (-.49,.49):
                kit.post(u,v,.065,.12,2.02 if tower else 1.79,WOOD)
        kit.block(-.45,0,.98,1.06,platform-.13,platform,WOOD)
        for i in range(4):
            y=.35+.23*i
            kit.bar((-1.10,y,-.31),(-1.10,y,.31),.038,IRON)
        kit.bar((-1.43,.14,-.34),(-.93,platform+.10,-.34),.052,IRON,collision=True)
        kit.bar((-1.43,.14,.34),(-.93,platform+.10,.34),.052,IRON,collision=True)
        for v in (-.49,.49):
            kit.bar((-.94,platform+.60,v),(.02,platform+.60,v),.042,WOOD)
            if tower:
                kit.panel(((-.99,2.10,v),(.07,2.10,v),(.07,2.40,0),(-.99,2.40,0)),PLAY_BLUE,two_sided=True)
        for a,b in zip(((0,platform),(.34,platform-.11),(1.38,.29)),
                       ((.34,platform-.11),(1.38,.29),(1.94,.24))):
            kit.panel(((a[0],a[1],-.28),(a[0],a[1],.28),(b[0],b[1],.28),(b[0],b[1],-.28)),
                      STEEL,collision=True,two_sided=True)
            for side in (-.29,.29):
                kit.bar((a[0],a[1]+.075,side),(b[0],b[1]+.075,side),.044,PLAY_BLUE)


def inferred_play(origin,axis,available,flat,solid,group,face,nav,*,edge=True):
    receipts=[];reserved=[]
    east,north=axis
    for kind,choices in (
            ("play tower",[(0,0)]),
            ("swing",[(-5.8,0),(5.8,0),(-7.3,0),(7.3,0)]),
            ("toddler swing",[(0,5.8),(0,-5.8),(-8,0),(8,0)]),
            ("climbing frame",[(-5.5,4),(5.5,4),(-5.5,-4),(5.5,-4)])):
        for u,v in choices:
            anchor=local(origin,(east,north),u,v)
            pad=rectangle(anchor,axis,*PLAY_SIZE[kind])
            if not available.covers(pad) or any(pad.intersects(other) for other in reserved):
                continue
            play_piece(Fixture(anchor,axis,"Playground equipment",solid,group,face),kind)
            reserved.append(pad)
            nav.append(rectangle(anchor,axis,1.95,1.28) if kind=="play tower" else
                       rectangle(anchor,axis,PLAY_SIZE[kind][0]-.45,1.65))
            receipts.append(dict(kind=kind,x=round(anchor[0],2),z=round(anchor[1],2)))
            break
    if edge and receipts:
        # Edging frames the equipment bed and leaves a broad opening at each end.
        bed=union_all([p.buffer(.25,quad_segs=2) for p in reserved]).convex_hull.buffer(.12)
        if available.buffer(-.17).covers(bed):
            boundary=bed.exterior.difference(LineString([local(origin,axis,-30,0),local(origin,axis,30,0)]).buffer(1.0))
            for line in getattr(boundary,"geoms",(boundary,)):
                if line.geom_type=="LineString" and line.length>.4:
                    solid("District finish boardwalk",line.buffer(.085,cap_style="flat"),.126,.24,WOOD[1],
                          collision=False)
            flat("District finish mulch",bed,.150,(140,117,88),0,False)
    return receipts


def axis_at(point,paths):
    if not paths.is_empty and paths.distance(point)<14:
        _,other=nearest_points(point,paths)
        dx,dz=other.x-point.x,other.y-point.y
        length=math.hypot(dx,dz)
        if length>.05:
            return dz/length,-dx/length     # the positive local Z faces the approach
    return (1.,0.)


def floodlight(kit):
    kit.post(0,0,.16,.12,9.4,STEEL)
    kit.bar((-.92,9.1,0),(.92,9.1,0),.085,STEEL)
    for u in (-.69,-.23,.23,.69):
        kit.block(u,.09,.32,.39,8.98,9.26,IRON,False)
        kit.block(u,.296,.26,.045,9.02,9.21,IVORY,False)


def bake(tags,nodes,ways,polygons,play,paths,protected,barriers,ground,solid,group,face,nav,*,catalog=None):
    """Place specialist equipment at mapped nodes and low seat walls on clear linework."""
    playgrounds=STRtree([p for _,t,p in polygons if t.get("leisure")=="playground"])
    fields=STRtree([p for _,t,p in polygons if t.get("leisure") in ("pitch","stadium","sports_centre")])
    # Snapshot existing solids once. Later placements reserve their own clear footprints.
    solid_index=STRtree([g for g in nav if not g.is_empty])
    placed=[];used=set();occupied=[]
    for key,t in tags.items():
        kind=play_kind(t)
        if not kind:
            if t.get("amenity")=="bbq":kind="park grill"
            elif t.get("man_made")=="scoreboard" or t.get("leisure")=="scoreboard":kind="scoreboard"
            elif t.get("man_made")=="lighting_mast" or (t.get("highway")=="street_lamp" and t.get("sport")):
                kind="field lights"
            else:continue
        if (key not in nodes or t.get("access") in ("no","private") or t.get("indoor")=="yes"
                or t.get("level","0") not in ("0","") or t.get("layer","0") not in ("0","")):
            continue
        at=Point(nodes[key])
        if not play.covers(at):
            continue
        uv=axis_at(at,paths)
        sizes=PLAY_SIZE.get(kind) or {"park grill":(1.25,1.23),"scoreboard":(4.,1.3),"field lights":(.95,.95)}[kind]
        pad=rectangle(nodes[key],uv,*sizes)
        if (not play.covers(pad) or protected.intersects(pad)
                or paths.intersects(pad) or len(solid_index.query(pad,predicate="intersects"))
                or any(pad.intersects(o) for o in occupied)
                or barriers is not None and len(barriers.query(pad,predicate="dwithin",distance=.20))):
            continue
        levels=[ground.height(x,z) for x,z in pad.exterior.coords[:-1]]
        if max(levels)-min(levels) > (.36 if kind in PLAY_SIZE else .31):
            continue
        if kind in PLAY_SIZE and len(playgrounds.geometries) and not any(
                playgrounds.geometries[i].covers(pad) for i in playgrounds.query(at,predicate="intersects")):
            continue
        if kind in ("scoreboard","field lights") and not len(fields.query(at,predicate="dwithin",distance=18)):
            continue
        kit=Fixture(nodes[key],uv,kind,solid,group,face)
        authored=None
        if kind in PLAY_SIZE:
            authored=play_piece(kit,kind,catalog)
            walk_foot=rectangle(nodes[key],uv,1.95,1.6)
        elif kind=="park grill":
            kit.post(0,0,.060,.11,.89,IRON)
            kit.block(0,0,.58,.41,.82,.94,DARK)
            kit.block(0,-.19,.58,.047,.92,1.13,IRON,False)
            for v in (-.15,.15):
                kit.block(0,v,.63,.028,.90,.965,IRON,False)
            for u in (-.275,.275):
                kit.block(u,0,.034,.42,.89,1.045,IRON,False)
            for u in (-.22,-.11,0,.11,.22):
                kit.bar((u,.965,-.166),(u,.965,.166),.008,STEEL)
            kit.bar((-.12,.996,.204),(.12,.996,.204),.024,WOOD)
            walk_foot=rectangle(nodes[key],uv,.62,.48)
        elif kind=="scoreboard":
            for u in (-1.42,1.42):kit.post(u,0,.08,.13,4.20,IRON)
            kit.block(0,0,3.76,.30,2.76,4.20,DARK)
            for u in (-.94,.94):
                kit.block(u,.162,1.26,.034,3.04,3.88,(None,(84,91,78)),False)
                kit.block(u,.185,.92,.02,3.91,3.98,IVORY,False)
            walk_foot=rectangle(nodes[key],uv,3.4,.35)
        else:
            floodlight(kit)
            walk_foot=Point(nodes[key]).buffer(.2)
        nav.append(walk_foot)
        occupied.append(pad);used.add(key)
        placed.append(dict(osm="node/"+key,kind=kind,x=round(at.x,2),z=round(at.y,2),
                           heading=heading(uv),source="mapped location; regional fixture shape inferred"))
        if authored:
            placed[-1].update(asset=authored,source="mapped equipment and fitted reviewed visual")
    for key,(t,refs) in ways.items():
        if (t.get("wall") not in ("seat","seating") or t.get("barrier") in ("wall","retaining_wall")
                or t.get("layer","0") not in ("0","") or t.get("access") in ("no","private")):
            continue
        if len(refs)<2 or any(ref not in nodes for ref in refs):
            continue
        line=LineString([nodes[ref] for ref in refs])
        if not 1.5<=line.length<=24:
            continue
        pad=line.buffer(.22,cap_style="flat",join_style="mitre")
        cap=line.buffer(.27,cap_style="flat",join_style="mitre")
        if (not play.covers(cap) or paths.intersects(cap) or protected.intersects(cap)
                or len(solid_index.query(cap,predicate="intersects")) or any(cap.intersects(o) for o in occupied)
                or barriers is not None and len(barriers.query(cap,predicate="dwithin",distance=.20))):
            continue
        solid("District finish brick" if t.get("material")=="brick" else "District finish stone",
              pad,.09,.48,BRICK[1] if t.get("material")=="brick" else STONE[1])
        solid("District finish stone",cap,.47,.54,STONE[1])
        if not nav or nav[-1] is not cap:
            nav.append(cap)
        occupied.append(cap)
        c=pad.centroid
        placed.append(dict(osm="way/"+key,kind="seat wall",x=round(c.x,2),z=round(c.y,2),
                           source="mapped seating alignment; cap inferred"))
    # A mapped "lit" court gives evidence for fixtures, even when the individual
    # mast nodes are missing. Limit fallback to complete, clear playing areas.
    explicit_lights=STRtree([Point(nodes[key]) for key,t in tags.items() if key in nodes and (
        t.get("man_made")=="lighting_mast" or t.get("highway")=="street_lamp" and t.get("sport"))])
    inferred_masts=[]
    for key,t,field in polygons:
        if (t.get("leisure")!="pitch" or t.get("lit")!="yes" or t.get("access") in ("no","private")
                or t.get("sport") not in ("baseball","softball","soccer","basketball","tennis","american_football")
                or not 90<=field.area<=13500 or not play.covers(field)
                or len(explicit_lights.query(field,predicate="dwithin",distance=12))):
            continue
        rect=field.minimum_rotated_rectangle
        corners=list(rect.exterior.coords)
        a,b=max(zip(corners,corners[1:]),key=lambda pair:math.dist(*pair))
        length=math.dist(a,b)
        if length<3:
            continue
        axis=((b[0]-a[0])/length,(b[1]-a[1])/length)
        width=rect.area/length
        for side in (-1,1):
            for offset in (0.,-.22,.22):
                center=local(rect.centroid.coords[0],axis,offset*length,side*(width*.5+1.45))
                pad=Point(center).buffer(.46)
                if (not play.covers(pad) or paths.intersects(pad) or protected.intersects(pad)
                        or len(fields.query(pad,predicate="intersects")) or len(solid_index.query(pad,predicate="intersects"))
                        or any(pad.distance(o)<.45 for o in occupied)
                        or any(math.dist(center,installed)<8. for installed in inferred_masts)
                        or barriers is not None and len(barriers.query(pad,predicate="dwithin",distance=.28))):
                    continue
                aim=(-side*axis[0],-side*axis[1])
                floodlight(Fixture(center,aim,"Field lights",solid,group,face))
                physical=Point(center).buffer(.18)
                if not nav or not nav[-1].covers(physical):
                    nav.append(physical)
                occupied.append(pad)
                inferred_masts.append(center)
                placed.append(dict(osm=t.get("_osm","way/"+key),kind="field lights",x=round(center[0],2),
                                   z=round(center[1],2),heading=heading(aim),
                                   source="mapped lit pitch; clearance-checked mast position and form inferred"))
                break
    return placed,used
