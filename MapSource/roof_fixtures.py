"""Place surveyed rooftop installations only on their containing building."""
import math
from shapely.geometry import Point, Polygon
from shapely.strtree import STRtree


class RoofFixtures:
    def __init__(self,nodes,node_tags,ways):
        self.features=[]
        def add(tags,shape):
            if tags.get("man_made")=="chimney":
                kind="chimney"
            elif tags.get("generator:source")=="solar" and tags.get("location",tags.get("generator:place")) in ("roof","rooftop"):
                kind="solar"
            elif tags.get("man_made")=="skylight" or tags.get("roof:feature")=="skylight":
                kind="skylight"
            else:return
            self.features.append((kind,shape))
        for key,tags in node_tags.items():
            if tags.get("man_made") or tags.get("roof:feature") or tags.get("generator:source"):
                add(tags,Point(nodes[key]))
        for key,(tags,refs) in ways.items():
            if not (tags.get("man_made")=="chimney" or tags.get("roof:feature")=="skylight" or
                    tags.get("man_made")=="skylight" or tags.get("generator:source")=="solar"):continue
            coords=[nodes[n] for n in refs if n in nodes]
            if len(coords)>=4 and coords[0]==coords[-1]:
                shape=Polygon(coords)
                if shape.is_valid and shape.area>.20:add(tags,shape)
        self.tree=STRtree([shape for _,shape in self.features])

    def build(self,poly,height_at,solid,face,group):
        count=0
        for i in self.tree.query(poly,predicate="covers"):
            kind,shape=self.features[i];center=shape.centroid;h=height_at(center.coords[0])
            if kind=="chimney":
                if shape.area>25:continue
                base=shape if shape.geom_type=="Polygon" else center.buffer(.36,quad_segs=3)
                solid("Mapped rooftop chimneys",base,h-.15,h+1.15,(131,104,86),67,collision=False)
                solid("Chimney caps",base.buffer(.07,join_style=2),h+1.15,h+1.28,(98,93,86),0,collision=False)
            elif shape.geom_type=="Polygon":
                # Preserve the surveyed array/skylight outline, including its orientation.
                import shapely
                g=group("Mapped roof glazing",center.coords[0],False)
                for tri in shapely.constrained_delaunay_triangles(shape).geoms:
                    coords=list(shapely.orient_polygons(tri,exterior_cw=True).exterior.coords)[:3]
                    verts=[(x,height_at((x,z))+.21,z) for x,z in coords]
                    face(g,verts,coords,(53,73,92) if kind=="solar" else (118,144,150),23,[0,1,2])
            else:continue
            count+=1
        return count
