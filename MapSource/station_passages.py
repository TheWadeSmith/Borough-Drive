"""Continue a surveyed entrance along its linked subsurface pedestrian way."""
import math
from shapely.geometry import LineString,Point
from shapely.ops import substring
from world_sites import axis,position

def routes(plans,ways,nodes,ground,view):
    claimed=[]
    for rec in plans:
        if not rec.get("axis") or rec.get("construction")=="station pavilion":continue
        linked=ways.get(rec.get("linkedWay"))
        if not linked:continue
        tags,refs=linked
        # Only a mapped pedestrian passage on a lower level can extend the walk.
        if tags.get("highway") not in ("footway","pedestrian","path") or not (tags.get("level","").startswith("-") or tags.get("layer","").startswith("-")):continue
        if rec["id"] not in (refs[0],refs[-1]):continue
        if refs[-1]==rec["id"]:refs=refs[::-1]
        pts=[nodes[k] for k in refs if k in nodes]
        if len(pts)<2:continue
        line=LineString(pts)
        start=position(rec["point"],rec["axis"],rec["totalRun"])
        s=line.project(Point(start))
        if line.interpolate(s).distance(Point(start))>.76 or line.length-s<2.4:continue
        stop=min(line.length,s+34)
        section=substring(line,s,stop).simplify(.08)
        if section.geom_type!="LineString":continue
        points=[start]+list(section.coords)[1:]
        coords=[points[0]]
        for pt in points[1:]:
            if math.dist(pt,coords[-1])>.25:coords.append(pt)
        if len(coords)<2:continue
        alignment=axis(*coords[:2]);v=rec["axis"]
        if v[0]*alignment[0]+v[1]*alignment[1]<.5:continue
        path=LineString(coords)
        if not view.covers(path.buffer(rec["width"]/2+.3)) or any(path.buffer(rec["width"]/2).intersection(old).area>1 for old in claimed):continue
        datum=ground.height(*rec["point"])+.12-rec["rise"]
        # Retain the landing datum. Keep the roof below outside paving, with
        # enough room above the floor for the walking controller and handrails.
        cut=[]
        for p in path.segmentize(1.0).coords:
            clearance=ground.height(*p)-datum
            if not 2.03<=clearance<=2.88:break
            cut.append(p)
        if len(cut)<4:continue
        kept=LineString(cut).simplify(.08);distance=kept.length
        if distance<2.4:continue
        rec["passage"]=dict(way=rec["linkedWay"],level=tags.get("level") or tags.get("layer"),centerline=list(kept.coords),lengthM=round(distance,2),widthM=rec["width"],headroomM=1.98,extent="mapped way endpoint" if abs(distance-(line.length-s))<.5 else "bounded section of mapped way",dimensionBasis="mapped path centreline and level; inferred floor datum, section and finish")
        claimed.append(kept.buffer(rec["width"]/2))

def build(rec,datum,group,face):
    passage=rec.get("passage")
    if not passage:return []
    pts=passage["centerline"];w=passage["widthM"]/2;h=passage["headroomM"]
    cross=[]
    for i,pt in enumerate(pts):
        a=rec["axis"] if i==0 else axis(pts[i-1],pt)
        b=axis(pt,pts[i+1]) if i+1<len(pts) else a
        # Shared miter vertices connect walls, ceiling, floor and navigation.
        u=(a[0]+b[0],a[1]+b[1]);norm=math.hypot(*u)
        if norm<.2:u=b;norm=1
        direction=(u[0]/norm,u[1]/norm)
        span=w/max(.55,direction[0]*a[0]+direction[1]*a[1])
        if i==0:direction=rec["axis"];span=w
        cross.append((position(pt,direction,0,-span),position(pt,direction,0,span)))
    nav=[]
    def quad(layer,verts,uv,two=False):
        g=group(layer,(verts[0][0],verts[0][2]))
        face(g,verts,uv,(174,174,164),0,[0,1,2,0,2,3],world_space=True)
        if two:face(g,verts,uv,(174,174,164),0,[2,1,0,3,2,0],world_space=True)
    def xyz(p,dy=0):return p[0],datum+dy,p[1]
    for (a,d),(b,c) in zip(cross,cross[1:]):
        uv=[a,b,c,d];floor=[xyz(p) for p in uv]
        quad("District finish stairaggregate",floor,uv)
        nav.append((floor,[0,1,2,0,2,3]))
        roof=[xyz(p,h) for p in (d,c,b,a)];quad("Passage ceiling",roof,[(x,z) for x,y,z in roof],True)
        for p,q in ((a,b),(c,d)):
            length=math.dist(p,q)
            quad("District finish stationtile",[xyz(p),xyz(q),xyz(q,h),xyz(p,h)],[(0,0),(length,0),(length,h),(0,h)],True)
    a,b=cross[-1];quad("District finish stationtile",[xyz(a),xyz(b),xyz(b,h),xyz(a,h)],[(0,0),(w*2,0),(w*2,h),(0,h)],True)
    return nav

