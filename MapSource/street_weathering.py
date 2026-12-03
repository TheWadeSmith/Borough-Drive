"""Bake small streetscape details into geographic tiles. Only loose leaves and paper move."""
import collections
import math
import random

import shapely
from shapely.geometry import Point
from shapely.geometry.polygon import orient
from shapely.strtree import STRtree


def bake(play,roads,obstacles,water,green,paths,paved,street_objects,nodes,node_tags,group,face,sidewalk=None,*,litter_space=None,draw_gutter=True):
    rng=random.Random(671042)
    counts=collections.Counter()
    hotspots=STRtree([Point(o["x"],o["z"]) for o in street_objects if o["kind"] in
                      ("litter bin","recycling bin","bus stop","bench","newsstand")])
    trees=STRtree([Point(nodes[n]) for n,t in node_tags.items() if t.get("natural")=="tree" and t.get("leaf_type")!="needleleaved"])
    safe=play.difference(obstacles.union(water).buffer(.65))
    walk=safe.difference(roads).buffer(-.40)
    if litter_space is not None:
        walk = walk.intersection(litter_space)
    for geom in (walk,roads,green,paths,paved):shapely.prepare(geom)

    def item(x,z,kind):
        if not shapely.contains_xy(walk,x,z):return
        y=(.12 if litter_space is not None else .152 if shapely.contains_xy(paved,x,z) else .14 if shapely.contains_xy(paths,x,z) else .12)+.007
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
        elif kind=="paper":
            tint=rng.choice(((195,186,162),(159,178,177),(182,155,128)))
            surface([(-.12,0,-.075),(-.11,.018,.072),(.018,.04,.065),(.018,.03,-.078)],tint,26)
            surface([(.018,.03,-.078),(.018,.04,.065),(.11,.004,.057),(.098,0,-.068)],tint,26)
        else:
            # A crushed drinks can lying on its side, with a rolled silver rim.
            body=rng.choice(((128,135,128),(131,94,73)))
            for j in range(8):
                a,b=j*math.tau/8,(j+1)*math.tau/8
                def end(t,u,r):return (u,.030+r*.74*math.sin(t),r*math.cos(t))
                surface([end(a,-.058,.042),end(b,-.058,.042),end(b,.058,.037),end(a,.058,.037)],body)
                surface([(.06,.03,0),end(a,.06,.039),end(b,.06,.039)],(145,151,148))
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
                near_tree=len(trees.query(q,predicate="dwithin",distance=11)) or green.distance(q)<4
                if near_tree and rng.random()<(.48 if litter_space is not None else .72):
                    for _ in range(rng.randint(2,5) if litter_space is not None else rng.randint(3,9)):
                        item(sx+rng.uniform(-.8,.8),sz+rng.uniform(-.8,.8),"leaves")
                busy=len(hotspots.query(q,predicate="dwithin",distance=10))
                chance=(.18 if busy else .012) if litter_space is not None else (.29 if busy else .035)
                if rng.random()<chance:item(sx,sz,"paper" if rng.random()<.81 else "cans")
    # A few scraps near mapped stops and bins, including plazas away from a kerb.
    for center in hotspots.geometries:
        if rng.random()<.56:
            item(center.x+rng.uniform(-2,2),center.y+rng.uniform(-2,2),"paper" if rng.random()<.8 else "cans")
    return dict(counts)
