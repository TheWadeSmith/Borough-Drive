"""Evidence and original geometry shared by Create Area roof/component owners."""
from functools import cache
import json
import math
from pathlib import Path

from shapely.geometry.polygon import orient

WORSHIP_TYPES = frozenset(("church", "chapel", "cathedral", "mosque", "synagogue", "temple", "shrine"))
BELLS = frozenset(("bell", "bell_tower"))
CLOCKS = frozenset(("clock", "clock_tower"))
WALL_MOUNTS = frozenset(("wall", "building", "wall_mounted"))


def kind(tags):
    """Record an explicitly supported structure or fixture without borrowing its neighbor's use."""
    tower = tags.get("tower:type")
    if tower in CLOCKS or (tags.get("clock")=="yes" and "tower" in (tags.get("man_made"),tags.get("building"))):
        return "clock tower"
    if tower in BELLS:
        return "bell tower"
    if tags.get("amenity") == "clock":
        if tags.get("display") == "sundial":
            return "sundial"
        return "wall clock" if tags.get("support") in WALL_MOUNTS else "clock with unresolved mounting"
    if tags.get("building") in WORSHIP_TYPES or tags.get("amenity") == "place_of_worship":
        return "worship roof"
    if tags.get("building") == "steeple" or tags.get("building:part") in ("steeple", "spire", "belfry"):
        return "steeple or belfry"
    return None


def reference(feature):
    return "https://www.openstreetmap.org/" + feature if feature.startswith(("node/", "way/", "relation/")) else None


def row(feature, category, source, **facts):
    return dict(feature=feature, kind=category, source=source, **facts)


def roof_component(feature, tags, polygon, base, eave, top, basis, rendered):
    return row(feature, kind(tags) or "roof component", reference(feature) or basis,
        shape=tags.get("roof:shape", "flat"), footprintM2=round(polygon.area, 2),
        baseM=round(base, 2), eaveM=round(eave, 2), topM=round(top, 2),
        heightBasis=basis, geometry=rendered, bounds=[round(a, 3) for a in polygon.bounds])


@cache
def catalog():
    path=Path(__file__).with_name("FacadeEvidence")/"tower-clock-faces.json"
    return json.loads(path.read_text(encoding="utf-8"))


def clock_faces(owner, stages, face):
    """Fit only documented directions into their modeled clock stage.

    The callback receives separate decorative geometry in the landmark's metre
    frame. An incomplete or changed footprint leaves the face unresolved.
    """
    evidence=catalog().get(owner)
    if not evidence or evidence["part"] not in stages:
        return []
    polygon, bottom, eave = stages[evidence["part"]]
    if not polygon.is_valid or not polygon.equals(polygon.convex_hull):
        return []
    ring=list(orient(polygon,1).exterior.coords)
    edges=[]
    for a,b in zip(ring,ring[1:]):
        length=math.dist(a,b)
        if length<1.30:
            continue
        tangent=((b[0]-a[0])/length,(b[1]-a[1])/length)
        edges.append((a,b,length,tangent,(tangent[1],-tangent[0])))
    chosen=[]
    center_y=eave-evidence["belowEaveM"]
    for heading in evidence["directions"]:
        theta=math.radians(heading)
        east,north=math.sin(theta),math.cos(theta)
        matching=[edge for edge in edges if edge[4][0]*east+edge[4][1]*north>=.965]
        if len(matching)!=1:
            return []
        a,b,length,t,n=matching[0]
        radius=min(evidence["maxDiameterM"]*.5,length*evidence["widthRatio"]*.5)
        if radius<.35 or center_y-radius<max(bottom,evidence["aboveM"])+.08 or center_y+radius>eave-.12:
            return []
        chosen.append((heading, ((a[0]+b[0])*.5,(a[1]+b[1])*.5),t,n,radius))
    result=[]
    for heading,center,t,n,radius in chosen:
        dial(face,center,t,n,center_y,radius)
        result.append(dict(part=evidence["part"],direction=heading,axisXZ=list(center),centerHeightM=round(center_y,3),
                           coordinateFrame="landmark local metres",
                           diameterM=round(2*radius,3),observation=evidence["references"],
                           placement="observed face count, fitted dimensions and display time"))
    return result


def dial(face, center, tangent, normal, y, radius):
    brass=(167,146,84)
    black=(44,48,44)

    def panel(points, depth, color):
        edges=zip(points,points[1:]+points[:1])
        if sum(a[0]*b[1]-a[1]*b[0] for a,b in edges)>0:
            points=points[::-1]
        pts=[(center[0]+u*tangent[0]+depth*normal[0],y+v,center[1]+u*tangent[1]+depth*normal[1]) for u,v in points]
        indices=[i for k in range(1,len(pts)-1) for i in (0,k,k+1)]
        face(None,pts,points,color,0,indices)

    def polar(theta, fraction):
        return radius*fraction*math.sin(theta),radius*fraction*math.cos(theta)

    def stroke(a,b,width,depth,color):
        span=math.dist(a,b)
        dx,dz=(b[1]-a[1])*width/span,(a[0]-b[0])*width/span
        panel([(a[0]-dx,a[1]-dz),(a[0]+dx,a[1]+dz),(b[0]+dx,b[1]+dz),(b[0]-dx,b[1]-dz)],depth,color)

    for i in range(36):
        a,b=(j*math.tau/36 for j in (i,i+1))
        panel([(0.,0.),polar(a,.90),polar(b,.90)],.026,black)
        panel([polar(a,.90),polar(a,1.),polar(b,1.),polar(b,.90)],.030,brass)
    for tick in range(12):
        theta=tick*math.tau/12
        stroke(polar(theta,.70),polar(theta,.84),radius*(.025 if tick%3 else .036),.034,brass)
    for theta,length,width in ((10.15*math.tau/12,.52,.031),(8*math.tau/60,.78,.023)):
        stroke(polar(theta,-.12),polar(theta,length),radius*width,.038,brass)
