"""Model surveyed residential accessory footprints and vehicle entrances."""
import math
from shapely.geometry import Point, LineString, box
from shapely.geometry.polygon import orient
from shapely.strtree import STRtree

def kind(tags):
    for field in ("building:part","building","man_made"):
        name=tags.get(field)
        if name in ("porch","veranda","verandah","carport","garage","garages"):return name
    return None

def canopy(poly,tags,feature,solid,number):
    top=max(1.9,number(tags.get("height"),2.7))
    floor=.18 if feature!="carport" else .09
    if feature!="carport":
        solid("Mapped porch decks",poly,.04,floor,(153,143,125))
    if tags.get("roof")=="no" or tags.get("covered")=="no":return
    solid("Accessory roofs",poly,top-.18,top,(110,112,108))
    # Model framing inside the mapped outline; a clipped boundary need not be rectangular.
    inset=poly.buffer(-.12,join_style=2)
    if inset.geom_type!="Polygon" or inset.is_empty:return
    ring=inset.simplify(.10,preserve_topology=True).exterior
    last=None
    for x,z in list(ring.coords)[:-1]:
        if last is not None and math.dist(last,(x,z))<.5:continue
        post=box(x-.075,z-.075,x+.075,z+.075).intersection(poly)
        if post.geom_type=="Polygon":solid("Accessory posts",post,floor,top-.18,(190,185,169))
        last=(x,z)

class VehicleEntries:
    def __init__(self,nodes,tags,driveways):
        entries=[(Point(nodes[k]),t) for k,t in tags.items() if
                 (t.get("entrance")=="garage" or t.get("door") in ("garage","overhead","roll-up","rolling_shutter") or
                  t.get("barrier")=="garage_door") and t.get("level","0") in ("0","")]
        self.index=STRtree([pt for pt,_ in entries]);self.tags=[t for _,t in entries]
        self.driveways=driveways

    def draw(self,poly,height,group,face,number,garage=False):
        ring=list(orient(poly,1).exterior.coords)
        edges=[LineString([a,b]) for a,b in zip(ring,ring[1:]) if math.dist(a,b)>=1.8]
        if not edges:return []
        openings=[]
        for idx in self.index.query(poly.boundary,predicate="dwithin",distance=.5):
            pt=self.index.geometries[idx]
            line=min(edges,key=lambda e:e.distance(pt))
            if line.distance(pt)<=.5:openings.append((line,line.project(pt),number(self.tags[idx].get("width"),2.65)))
        if garage and not openings:
            matches=[]
            for idx in self.driveways.query(poly.boundary,predicate="dwithin",distance=2):
                driveway=self.driveways.geometries[idx]
                for coords in (driveway.coords[0],driveway.coords[-1]):
                    pt=Point(coords);line=min(edges,key=lambda e:e.distance(pt))
                    if line.distance(pt)<=2:matches.append((line.distance(pt),line,line.project(pt)))
            if matches:
                _,line,u=min(matches,key=lambda v:v[0]);openings.append((line,u,2.65))
        centers=[]
        for line,u,width in openings:
            a,b=line.coords;span=line.length
            left=max(.03,u-width/2);right=min(span-.03,u+width/2)
            if right-left<.7:continue
            dx,dz=(b[0]-a[0])/span,(b[1]-a[1])/span
            mid=line.interpolate(u);centers.append((line,mid,(right-left)/2))
            batch=group("Mapped garage doors",mid.coords[0],False)
            def panel(l,r,lo,hi,depth,color):
                uv=[(l,lo),(l,hi),(r,hi),(r,lo)]
                face(batch,[(a[0]+x*dx+dz*depth,y,a[1]+x*dz-dx*depth) for x,y in uv],uv,color,0,[0,1,2,0,2,3])
            top=min(2.5,height-.14)
            panel(left,right,.12,top,.13,(92,92,86))
            panel(left+.07,right-.07,.16,top-.07,.15,(181,180,167))
            for i in range(1,5):
                y=.16+(top-.23)*i/5
                panel(left+.07,right-.07,y,y+.027,.16,(117,118,111))
        return centers
