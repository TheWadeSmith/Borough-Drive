"""Build a mapped photovoltaic carport over a surface parking lot."""
import math

from shapely.geometry import LineString, Point, Polygon
from shapely.ops import nearest_points


def emit(roof, clear, grade, underside, thickness, polygon, member, nav):
    """Vertices passed to the emitters use absolute (east, elevation, north)."""
    corners = list(roof.exterior.coords)[:-1]
    if len(corners) != 4 or roof.interiors or not roof.is_valid or not roof.equals(roof.convex_hull):
        return False
    # The two long edges define the module rows and the short direction the rafters.
    if math.dist(corners[0], corners[1]) < math.dist(corners[1], corners[2]):
        corners = corners[1:] + corners[:1]
    a, b, c, d = corners
    length = min(math.dist(a,b), math.dist(d,c))
    width = min(math.dist(a,d), math.dist(b,c))
    if not (4 <= width <= 40 and 6 <= length <= 160):
        return False
    def point(u,v):
        return tuple((1-v)*(a[i]+(b[i]-a[i])*u)+v*(d[i]+(c[i]-d[i])*u) for i in (0,1))
    frames = max(2, math.ceil(length/8))
    # Posts fit between marked bays. Find the clear section before allocating any mesh.
    free = roof.buffer(-.16).difference(clear.buffer(.16))
    posts = []
    for i in range(frames):
        u = (i+.5)/frames
        du = min(2.4/length, .45/frames)
        pair = []
        for v,lo,hi in ((.22,.03,.46),(.78,.54,.97)):
            band=Polygon([point(u-du,lo),point(u+du,lo),point(u+du,hi),point(u-du,hi)])
            available=band.intersection(free)
            if available.is_empty:return False
            pair.append(nearest_points(Point(point(u,v)),available)[1])
        dx,dz=pair[1].x-pair[0].x,pair[1].y-pair[0].y
        distance=math.hypot(dx,dz)
        if distance<width*.28:return False
        reach=2*width/distance
        beam=LineString([(pair[0].x-dx*reach,pair[0].y-dz*reach),
                         (pair[1].x+dx*reach,pair[1].y+dz*reach)]).intersection(roof)
        if beam.geom_type!="LineString":return False
        posts.append((beam,pair))
    def at(u,v,h):
        x,z=point(u,v)
        return x,h,z
    roof_top = underside+thickness
    ring = [(0,0),(1,0),(1,1),(0,1)]
    polygon([at(u,v,underside) for u,v in ring],(124,132,134),(0,-1,0),True)
    polygon([at(u,v,roof_top) for u,v in ring],(119,132,140),(0,1,0),True)
    centre=roof.centroid
    for i,(u,v) in enumerate(ring):
        s,t=ring[(i+1)%4]
        x,z=point((u+s)/2,(v+t)/2)
        polygon([at(u,v,underside),at(s,t,underside),at(s,t,roof_top),at(u,v,roof_top)],
                (105,116,123),(x-centre.x,0,z-centre.y),False)

    # Module boundaries use the exposed frame between adjacent dark glass panels.
    cols=max(1,round(length/2.1))
    rows=max(1,round(width/1.14))
    gu,gv=.018/length,.018/width
    for i in range(cols):
        for j in range(rows):
            l,r=i/cols+gu,(i+1)/cols-gu
            near,far=j/rows+gv,(j+1)/rows-gv
            polygon([at(l,near,roof_top+.009),at(r,near,roof_top+.009),
                     at(r,far,roof_top+.009),at(l,far,roof_top+.009)],
                    (44,62,76),(0,1,0),False)
    for beam,pair in posts:
        ends=[beam.interpolate(t,normalized=True) for t in (.012,.988)]
        member((ends[0].x,underside-.15,ends[0].y),(ends[1].x,underside-.15,ends[1].y),.19,False)
        for p in pair:
            floor=grade(p.x,p.y)
            member((p.x,floor-.08,p.y),(p.x,underside-.12,p.y),.13,True)
            nav.append(p.buffer(.15,quad_segs=4))
    return True
