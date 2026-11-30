"""Compare complete fabric and valance volumes with the printed sign meshes before saving."""
import math
import struct
from contextlib import contextmanager
from shapely.geometry import MultiPoint, LineString, mapping
from shapely.strtree import STRtree

covers=[]
_active=None

@contextmanager
def fabric():
    global _active
    prev=_active;_active=[]
    try:yield
    finally:
        points=[(x,y,z) for segment in _active for x,y,z in segment]
        if points:
            hull=MultiPoint([(x,z) for x,y,z in points]).convex_hull
            covers.append((hull,min(y for x,y,z in points),max(y for x,y,z in points)))
        _active=prev

def emitted(vertices,offset,count):
    if _active is not None:
        _active.append([struct.unpack_from("<fff",vertices.buffer,24*i) for i in range(offset,offset+count)])

def panel(s):
    nx,nz=s["nx"],s["nz"];raw=s.get("printPath")
    pairs=zip(raw[::2],raw[1::2]) if raw else ((-s["w"]/2,0),(s["w"]/2,0))
    return LineString([(s["x"]-u*nz+d*nx,s["z"]+u*nx+d*nz) for u,d in pairs]).buffer(.035,cap_style=3)

def arrange(signs):
    # A single index includes the two sides of a street corner and contiguous tenancies.
    index=STRtree([v[0] for v in covers]);near=adjusted=intentional=0;checks=[];remaining=0
    for s in signs:
        line=panel(s);ids=sorted(int(i) for i in index.query(line.buffer(.10),predicate="intersects"))
        if not ids:continue
        near+=len(ids);height=s.get("h") or .75;start=s["y"]
        own=None
        if s.get("printPath") and s.get("signStudy"):
            matching=[i for i in ids if covers[i][0].distance(line)<.045 and covers[i][1]-.08<=start<=covers[i][2]+.08]
            if matching:own=min(matching,key=lambda i:abs(start-covers[i][1]));intentional+=1
        if others_needed(s,start,height,ids,line):
            # A sign band above the canopy can still sit behind the projecting
            # fascia. Seat the separate board on its own brackets beyond the trim.
            edge=s.get("edge")
            if edge:
                nx,nz=s["nx"],s["nz"]
                dist=(s["x"]-edge[0][0])*nx+(s["z"]-edge[0][1])*nz
                lift=max(0,.87-dist)
                s["x"]+=nx*lift;s["z"]+=nz*lift;s["separateBoard"]=True
                line=panel(s)
                ids=sorted(set(ids)|set(int(i) for i in index.query(line.buffer(.10),predicate="intersects")))
        # Preserve the art and its panel dimensions. The 75 mm reveal separates
        # the letters from the fabric hem even when seen at a raking angle.
        others=[i for i in ids if i!=own]
        for _ in range(len(others)+1):
            clashes=[i for i in others if s["y"]-height/2<covers[i][2]+.075 and s["y"]+height/2>covers[i][1]-.075]
            if not clashes:break
            if own is not None or s.get("signStudy"):break
            s["y"]=max(covers[i][2] for i in clashes)+height/2+.081
        bad=[i for i in others if s["y"]-height/2<covers[i][2]+.05 and s["y"]+height/2>covers[i][1]-.05 and line.intersects(covers[i][0])]
        remaining+=len(bad)
        if s["y"]!=start:adjusted+=1;s["awningClearanceM"]=round(s["y"]-start,3)
        checks.append(dict(name=s.get("tenant") or s.get("signStudy"),beforeY=start,afterY=s["y"],nearby=ids,printedOn=own,conflicts=bad))
    return dict(awnings=len(covers),signs=len(signs),nearbyPairs=near,adjusted=adjusted,printedOnAwning=intentional,unresolved=remaining,checks=checks)



def others_needed(sign,y,height,ids,line):
    return not sign.get("signStudy") and any(y-height/2<covers[i][2]+.075 and y+height/2>covers[i][1]-.075 for i in ids)

def backings(signs,group,face):
    for s in signs:
        if not s.get("separateBoard"):continue
        x,z,y=s["x"],s["z"],s["y"];nx,nz=s["nx"],s["nz"];w=s["w"]/2;h=(s.get("h") or .75)/2
        def vertex(u,v,d):return (x-u*nz+d*nx,y+v,z+u*nx+d*nz)
        mesh=group("Shop sign fitting",(x,z),False)
        def quad(pts):
            face(mesh,[vertex(*p) for p in pts],[(0,0),(1,0),(1,1),(0,1)],(66,57,50),0,[0,1,2,0,2,3,2,1,0,3,2,0],world_space=True)
        for d in (-.024,-.115):
            quad([(-w,-h,d),(-w,h,d),(w,h,d),(w,-h,d)])
        for u in (-w,w):quad([(u,-h,-.115),(u,h,-.115),(u,h,-.024),(u,-h,-.024)])
        for v in (-h,h):quad([(-w,v,-.115),(w,v,-.115),(w,v,-.024),(-w,v,-.024)])
        for u in (-w*.72,w*.72):quad([(u,-.07,-.82),(u,.07,-.82),(u,.07,-.115),(u,-.07,-.115)])
