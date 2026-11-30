"""Distant city massing. The skyline is context and has no landmark coverage identity."""
import gzip
import json
import numpy as np
import mapbox_earcut
from shapely import affinity
from shapely.geometry import Polygon,shape
from shapely.ops import unary_union

def build(path,sites,view,origin,scale,datum,group,face):
    if not any(site[0]["id"]=="freedom-tower" for site in sites):return
    with gzip.open(path,"rt",encoding="utf8") as f:data=json.load(f)
    def project(geom):
        shifted=affinity.translate(geom,xoff=-origin[0],yoff=-origin[1])
        return affinity.scale(shifted,xfact=scale[0],yfact=scale[1],origin=(0,0))
    ground=(2.5-datum)*1.5
    mesh=group("Surveyed skyline stone",(0,0),False)
    def lid(p,h,color):
        rings=[np.array(p.exterior.coords[:-1])]+[np.array(hole.coords[:-1]) for hole in p.interiors]
        xy=np.concatenate(rings)
        stops=np.cumsum([len(r) for r in rings]).astype(np.uint32)
        triangles=mapbox_earcut.triangulate_float64(xy,stops).reshape(-1,3)
        xyz=np.column_stack((xy[:,0],np.full(len(xy),h),xy[:,1]))
        face(mesh,xyz,xy,color,255,triangles[:,::-1].ravel(),world_space=True)
    land=project(shape(data["land"])).difference(view)
    for p in getattr(land,"geoms",[land]):
        if p.geom_type=="Polygon" and p.area>1:lid(p,ground,(103,108,99))
    named=unary_union([site[3] for site in sites])
    for index,(bin_id,height,ring) in enumerate(data["roofs"]):
        xy=(np.array(ring[:-1])-origin)*scale
        p=Polygon(xy)
        if not p.is_valid:p=p.buffer(0)
        if p.geom_type!="Polygon" or p.area<5 or p.intersects(view):continue
        if p.intersects(named) and p.intersection(named).area>min(4,p.area*.25):continue
        tone=int(bin_id or index)%21-10
        base=(135,151,157) if height>96 else (152,145,131)
        color=tuple(c+tone for c in base)
        top=ground+height
        lid(p,top,tuple(min(230,c+16) for c in color))
        ring_xy=np.asarray(p.exterior.coords)
        a,b=ring_xy[:-1],ring_xy[1:]
        n=len(a)
        wall=np.empty((n,4,3))
        for i,(pts,y) in enumerate([(a,ground-.2),(a,top),(b,top),(b,ground-.2)]):
            wall[:,i,0]=pts[:,0];wall[:,i,1]=y;wall[:,i,2]=pts[:,1]
        indices=(np.arange(n)[:,None]*4+np.array([0,1,2,0,2,3])).ravel()
        face(mesh,wall.reshape(-1,3),np.zeros((n*4,2)),color,255,indices,world_space=True)
