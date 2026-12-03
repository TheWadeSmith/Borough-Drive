"""Bake small streetscape details into geographic tiles. Only loose leaves and paper move."""
import collections
import math
import random

import shapely
from shapely.geometry import MultiPolygon, Point
from shapely.geometry.polygon import orient
from shapely.strtree import STRtree


def draw_item(x,y,z,kind,rng,group,face):
    angle=rng.uniform(0,math.tau);co,si=math.cos(angle),math.sin(angle)
    phase=rng.uniform(0,6.28)
    g=group("Street litter and leaves",(x,z),False)
    def surface(points,tint,material=0):
        vertices=[(x+a*co-b*si,y+h,z+a*si+b*co) for a,h,b in points]
        idx=[k for i in range(1,len(points)-1) for k in (0,i,i+1)]
        uvs=[(phase,h) for a,h,b in points]
        face(g,vertices,uvs,tint,material,idx)
        face(g,vertices[::-1],uvs[::-1],tint,material,idx)
    if kind=="leaves":
        w=rng.uniform(.035,.073);l=w*rng.uniform(1.45,2.2)
        tone=rng.choice(((145,119,67),(151,108,57),(113,111,58),(139,101,70),(103,112,66)))
        for side in (-1,1):
            points=[(-l,0,0),(-w*.6,.013,side*w*.75),(w*.25,.006,side*w),(l,0,0),(0,.027,0)]
            surface(points,tone,26)
    elif kind=="leaf piles":
        for i in range(7):
            angle=rng.uniform(0,math.tau)
            radius=rng.uniform(.025,.145)
            a,b=math.cos(angle)*radius,math.sin(angle)*radius
            h=rng.uniform(.009,.026)
            tone=rng.choice(((130,99,54),(151,125,68),(159,104,57)))
            surface([(a-.042,h,b),(a-.02,h+.014,b-.026),(a+.042,h,b-.013),
                     (a+.055,h,b+.018),(a-.012,h,b+.029)],tone,26)
    elif kind=="paper":
        tint=rng.choice(((195,186,162),(159,178,177),(182,155,128)))
        surface([(-.12,0,-.075),(-.11,.018,.072),(.018,.04,.065),(.018,.03,-.078)],tint,26)
        surface([(.018,.03,-.078),(.018,.04,.065),(.11,.004,.057),(.098,0,-.068)],tint,26)
    elif kind=="cups":
        tint=rng.choice(((186,183,164),(169,142,104),(141,154,147)))
        for j in range(7):
            a,b=j*math.tau/7,(j+1)*math.tau/7
            def end(t,u,r):return (u,.043+r*.73*math.sin(t),r*math.cos(t))
            surface([end(a,-.052,.031),end(b,-.052,.031),end(b,.053,.046),end(a,.053,.046)],tint)
            surface([end(a,.052,.039),end(b,.052,.039),end(b,.055,.046),end(a,.055,.046)],(184,176,157))
            surface([(.046,.043,0),end(a,.052,.039),end(b,.052,.039)],(72,66,56))
    else:
        # A crushed drinks can lying on its side, with a rolled silver rim.
        body=rng.choice(((128,135,128),(131,94,73)))
        for j in range(8):
            a,b=j*math.tau/8,(j+1)*math.tau/8
            def end(t,u,r):return (u,.030+r*.74*math.sin(t),r*math.cos(t))
            surface([end(a,-.058,.042),end(b,-.058,.042),end(b,.058,.037),end(a,.058,.037)],body)
            surface([(.06,.03,0),end(a,.06,.039),end(b,.06,.039)],(145,151,148))


def _litter_masks(walk, allowed):
    """Keep the two area masks separate when only point clearance is needed."""
    if allowed is not None:
        if all(shapely.get_coordinate_dimension(s)==2 and not shapely.get_precision(s)
               for s in (walk,allowed)):
            area=allowed
            if area.geom_type=="GeometryCollection" and area.is_valid:
                def parts(shape):
                    if shape.geom_type=="Polygon":
                        yield shape
                    elif shape.geom_type in ("MultiPolygon","GeometryCollection"):
                        for child in shape.geoms:
                            yield from parts(child)
                # The previous final buffer(0) removes line and point contacts.
                area=MultiPolygon(parts(area))
            if (walk.geom_type in ("Polygon","MultiPolygon") and walk.is_valid and
                    area.geom_type in ("Polygon","MultiPolygon") and area.is_valid):
                return walk,area
    return (_clip_litter(walk,allowed),)


def _clip_litter(walk, allowed):
    if allowed is not None:
        walk=walk.intersection(allowed)
    return walk if walk.geom_type in ("Polygon","MultiPolygon") else walk.buffer(0)


def bake(play,roads,obstacles,water,green,paths,paved,street_objects,nodes,node_tags,group,face,sidewalk=None,*,litter_space=None,draw_gutter=True):
    rng=random.Random(671042)
    counts=collections.Counter()
    extra=random.Random(441071)
    pile_tiles=set()
    hotspots=STRtree([Point(o["x"],o["z"]) for o in street_objects if o["kind"] in
                      ("litter bin","recycling bin","bus stop","bench","newsstand")])
    trees=STRtree([Point(nodes[n]) for n,t in node_tags.items() if t.get("natural")=="tree" and t.get("leaf_type")!="needleleaved"])
    safe=play.difference(obstacles.union(water).buffer(.65))
    walk=safe.difference(roads).buffer(-.40)
    masks=_litter_masks(walk,litter_space)
    edges=tuple(mask.boundary for mask in masks)
    for geom in (*masks,roads,green,paths,paved):shapely.prepare(geom)

    def near_green(q):
        # Prepared distance tests stop at the first nearby edge. Keep the
        # original strict comparison for sites on the four-metre boundary.
        tolerance=1e-8
        if green.dwithin(q,4-tolerance):
            return True
        return green.dwithin(q,4+tolerance) and green.distance(q)<4

    clipped_edge=None

    def item(x,z,kind):
        nonlocal clipped_edge
        if not all(shapely.contains_xy(mask,x,z) for mask in masks):return
        if kind in ("leaf piles","cups"):
            # Inside both masks, the nearest point outside either mask also
            # determines clearance to the boundary of their intersection.
            at=Point(x,z)
            clearance=min(edge.distance(at) for edge in edges)
            if len(edges)>1 and abs(clearance-.18)<=1e-8:
                if clipped_edge is None:
                    clipped_edge=_clip_litter(walk,litter_space).boundary
                clearance=clipped_edge.distance(at)
            if clearance<.18:return
        y=(.12 if litter_space is not None else .152 if shapely.contains_xy(paved,x,z) else .14 if shapely.contains_xy(paths,x,z) else .12)+.007
        draw_item(x,y,z,kind,rng,group,face)
        counts[kind]+=1

    for poly in shapely.get_parts(roads.intersection(play)):
        if poly.geom_type!="Polygon":continue
        poly=orient(poly,1)
        for ring in (poly.exterior,*poly.interiors):
            length=ring.length;at=rng.uniform(2,8)
            while at<length-2:
                q=ring.interpolate(at);ahead=ring.interpolate(at+.8);dx,dz=ahead.x-q.x,ahead.y-q.y
                norm=math.hypot(dx,dz);at+=rng.uniform(4,11)
                if norm<.3:continue
                dx/=norm;dz/=norm
                # Rings are wound with the carriageway on the left.
                nx,nz=-dz,dx
                w=rng.uniform(.21,.59);l=rng.uniform(.65,2.6)
                start=(q.x+nx*.04,q.y+nz*.04)
                points=[(start[0]+dx*u+nx*v,start[1]+dz*u+nz*v) for u,v in ((-l,0),(-l*.7,w*.68),(l*.1,w),(l,w*.32),(l*.83,0))]
                if draw_gutter and (sidewalk is None or sidewalk.distance(q)<.1) and all(shapely.contains_xy(roads,x,z) for x,z in points) and safe.covers(q):
                    g=group("Kerb weathering",(q.x,q.y),False)
                    face(g,[(x,-.019,z) for x,z in points],[(0,0),(.68,0),(1,0),(.32,0),(0,0)],
                         (86,93,97),30,[0,1,2,0,2,3,0,3,4])
                    counts["gutterPatches"]+=1
                sx,sz=q.x-nx*rng.uniform(.55,1.45),q.y-nz*rng.uniform(.55,1.45)
                near_tree=len(trees.query(q,predicate="dwithin",distance=11)) or near_green(q)
                if near_tree and rng.random()<(.48 if litter_space is not None else .72):
                    for _ in range(rng.randint(2,5) if litter_space is not None else rng.randint(3,9)):
                        item(sx+rng.uniform(-.8,.8),sz+rng.uniform(-.8,.8),"leaves")
                tile=(math.floor(q.x/96),math.floor(q.y/96))
                if litter_space is not None and near_tree and tile not in pile_tiles and extra.random()<.13:
                    item(sx,sz,"leaf piles")
                    pile_tiles.add(tile)
                busy=len(hotspots.query(q,predicate="dwithin",distance=10))
                chance=(.18 if busy else .012) if litter_space is not None else (.29 if busy else .035)
                if rng.random()<chance:
                    paper=rng.random()<.81
                    item(sx,sz,"cups" if busy and litter_space is not None and extra.random()<.19 else "paper" if paper else "cans")
    # A few scraps near mapped stops and bins, including plazas away from a kerb.
    for center in hotspots.geometries:
        if rng.random()<.56:
            item(center.x+rng.uniform(-2,2),center.y+rng.uniform(-2,2),"paper" if rng.random()<.8 else "cans")
    return dict(counts)
