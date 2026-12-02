"""Rebuild surveyed planar roof sections inside a retained district footprint."""
import math
import numpy as np
import shapely
from shapely.geometry import Polygon,Point
from shapely.geometry.polygon import orient
from shapely.strtree import STRtree
from wall_surfaces import BRICK_LAYERS, wall_uv

class CityRoof:
    def __init__(self,row,local,p):
        self.poly=p;self.parts=[];self.planes=[];self.valid=False
        lows=[]
        for facet in row.get("facets",[]):
            if not facet or len(facet[0])<3:continue
            rings=[[local(v) for v in ring] for ring in facet]
            poly=Polygon(rings[0],rings[1:])
            if poly.area<.08 or not poly.is_valid:continue
            coords=np.array(rings[0])
            design=np.column_stack((coords,np.ones(len(coords))))
            heights=[v[2] for v in facet[0]]
            plane,_,rank,_=np.linalg.lstsq(design,heights,rcond=None)
            if rank<3 or np.max(np.abs(design@plane-heights))>.30:continue
            cut=poly.intersection(p)
            for piece in shapely.get_parts(cut):
                if piece.geom_type!="Polygon" or piece.area<.05:continue
                self.parts.append(piece);self.planes.append(plane);lows.append(min(heights))
        if not self.parts:return
        covered=shapely.union_all(self.parts)
        if covered.area<p.area*.985 or p.hausdorff_distance(covered)>.8:return
        self.eave=max(1.5,min(lows))
        self.index=STRtree(self.parts);self.valid=True

    def value(self,i,point):
        a,b,c=self.planes[i]
        return max(self.eave,a*point[0]+b*point[1]+c)

    def height_at(self,point):
        i=self.index.nearest(Point(point))
        return self.value(i,point)

    def build(self,wall,roof,group,face,wall_mode=0,roof_mode=0,*,wall_layer=None,metric_wall=False):
        g=group("Surveyed CityJSON roof",self.poly.centroid.coords[0])
        for i,part in enumerate(self.parts):
            for tri in shapely.constrained_delaunay_triangles(part).geoms:
                pts=list(orient(tri,-1).exterior.coords)[:3]
                face(g,[(x,self.value(i,(x,z)),z) for x,z in pts],pts,roof,roof_mode,[0,1,2])
        shell=group(wall_layer,self.poly.centroid.coords[0],True) if wall_layer else g
        boundary=orient(self.poly,1) if wall_layer or metric_wall else self.poly
        for ring in (boundary.exterior,*boundary.interiors):
            points=list(ring.segmentize(1.5).coords)
            for a,b in zip(points,points[1:]):
                lo=self.eave;h1=self.height_at(a);h2=self.height_at(b)
                if max(h1,h2)<lo+.025:continue
                vertices=[(a[0],lo,a[1]),(a[0],h1,a[1]),(b[0],h2,b[1]),(b[0],lo,b[1])]
                length=math.dist(a,b)
                if length<.001:continue
                uv=wall_uv(vertices,(a,b)) if metric_wall or wall_layer in BRICK_LAYERS else [(0,lo),(0,h1),(length,h2),(length,lo)]
                color=(255,255,255) if wall_layer in BRICK_LAYERS else wall
                face(shell,vertices,uv,color,0 if wall_layer else wall_mode,[0,1,2,0,2,3])
