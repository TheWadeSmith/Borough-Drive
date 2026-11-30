"""Historical ground floor at 7 Hanover Square, NYC public space record 124.

The site plan shows an arcade on Water and Hanover and a passage from Water
to Pearl along the tower/podium join. Dimensions are scaled from that plan.
"""
import math

from shapely.geometry import Point, Polygon
from shapely.geometry.polygon import orient
from shapely.ops import unary_union


SOFFIT = 6.65


def ground_plans(buildings):
    members = {key: poly for key, tags, poly in buildings
               if tags.get("nycdoitt:bin") == "1000855" and key in ("278053553", "278053612")}
    if not members:
        return {}, []
    outline = unary_union(list(members.values()))
    cuts = []
    piers = []
    for poly in members.values():
        ring = list(orient(poly, 1).exterior.coords)
        for a, b in zip(ring, ring[1:]):
            length = math.dist(a, b)
            if length < 4:
                continue
            dx, dz = (b[0]-a[0])/length, (b[1]-a[1])/length
            nx, nz = dz, -dx
            mid = Point((a[0]+b[0])*.5+nx*.3, (a[1]+b[1])*.5+nz*.3)
            if outline.covers(mid) or nx < .42 or abs(nz) < .35:
                continue
            depth = 4.2 if nz < 0 else 7.8
            def at(u, d):
                return (a[0]+dx*u+nx*d, a[1]+dz*u+nz*d)
            cuts.append(Polygon([at(-depth,1),at(length+depth,1),
                                 at(length+depth,-depth),at(-depth,-depth)]))
            bays = max(1,round(length/7.6))
            for j in range(bays+1):
                u = .78+(length-1.56)*j/bays
                post = Polygon([at(u+x,-.88+d) for x,d in
                                ((-.53,-.53),(.53,-.53),(.53,.53),(-.53,.53))])
                if not any(post.distance(other)<1.0 for other in piers):
                    piers.append(post)
    if len(members)==2:
        tower = members["278053612"]
        shared = tower.boundary.intersection(members["278053553"].boundary)
        if shared.length>8:
            # The through-block corridor occupies the tower side of the joint.
            cuts.append(shared.buffer(6.6, cap_style=1, join_style=2).intersection(tower))
    opening = unary_union(cuts)
    plans = {}
    for key, poly in members.items():
        interior = poly.difference(opening)
        if interior.geom_type=="Polygon" and interior.area>poly.area*.24:
            plans[key]=orient(interior.simplify(.035,preserve_topology=True),1)
    return plans, piers if plans else []


def build_piers(piers, solid):
    # Gray rusticated stone at pedestrian height and brick above a narrow cap.
    for post in piers:
        solid("Arcade piers",post,.10,SOFFIT,(119,116,112),0)
        for i in range(4):
            low=.16+i*.47
            solid("Arcade stonework",post.buffer(.052,join_style=2),low,low+.44,
                  (173,171,164),65,collision=False)
        solid("Arcade stonework",post.buffer(.065,join_style=2),2.02,2.16,
              (179,176,168),65,collision=False)
        solid("Arcade brickwork",post.buffer(.025,join_style=2),2.16,SOFFIT-.34,
              (145,101,87),67,collision=False)
        solid("Arcade stonework",post.buffer(.09,join_style=2),SOFFIT-.34,SOFFIT,
              (169,168,158),65,collision=False)
