"""Author the Frederick twin spires and the Exchange from their mapped component outlines.
Run with the AreaBuilder Python environment from the Unity project root.
"""
import gzip
import json
import math
from pathlib import Path
import xml.etree.ElementTree as ET

import mapbox_earcut
import numpy as np
from shapely.geometry import Polygon

ROOT=Path(__file__).resolve().parents[2]
OUT=ROOT/"MapSource/Landmarks"


class Exterior:
    def __init__(self,source,osm_id):
        tree=ET.parse(gzip.open(ROOT/"MapSource"/(source+".osm.gz")))
        nodes={n.get("id"):(float(n.get("lon")),float(n.get("lat"))) for n in tree.findall("node")}
        self.ways={w.get("id"):[nodes[n.get("ref")] for n in w.findall("nd") if n.get("ref") in nodes] for w in tree.findall("way")}
        self.ring=self.ways[osm_id]
        center=Polygon(self.ring).centroid
        self.lon,self.lat=center.x,center.y
        self.scale=np.array((111320*math.cos(math.radians(center.y)),111070))
        self.mesh={}
    def outline(self,way):
        return Polygon((np.asarray(self.ways[str(way)])-(self.lon,self.lat))*self.scale)
    def face(self,points,color,tex="stone",uv=None):
        a=np.array(points,dtype=float)
        indices=[0,1,2] if len(a)==3 else [0,1,2,0,2,3]
        vt=np.zeros((len(a),2)) if uv is None else np.asarray(uv)
        values=np.column_stack((a,vt,np.broadcast_to(np.array(color)/255.,(len(a),3))))
        self.mesh.setdefault(tex,[]).extend(values[indices])
    def solid(self,poly,bottom,top,color,roof=None):
        if poly.is_empty:return
        if poly.geom_type=="MultiPolygon":
            for p in poly.geoms:self.solid(p,bottom,top,color,roof)
            return
        ring=np.asarray(poly.exterior.coords)[:-1]
        if len(ring)<3:return
        for a,b in zip(ring,np.roll(ring,-1,axis=0)):
            self.face([(a[0],bottom,a[1]),(a[0],top,a[1]),(b[0],top,b[1]),(b[0],bottom,b[1])],color)
        indices=mapbox_earcut.triangulate_float64(ring,np.array([len(ring)],dtype=np.uint32))
        for tri in indices.reshape(-1,3):
            self.face([(ring[i,0],top,ring[i,1]) for i in tri],roof or color)
    def save(self,key):
        data={}
        for texture,values in self.mesh.items():
            vertices,indices=np.unique(np.array(values,dtype=np.float32).round(4),axis=0,return_inverse=True)
            data[texture+"_v"]=vertices
            data[texture+"_i"]=indices.ravel().astype(np.int32)
        np.savez_compressed(OUT/(key+".npz"),**data)


def church(m):
    ivory=(223,220,207);slate=(63,66,67);window=(54,61,65)
    # East Church Street runs along the south-facing gable and both towers.
    west=m.outline(1557971737).centroid;east=m.outline(1557971735).centroid
    across=np.array((east.x-west.x,east.y-west.y));across/=np.linalg.norm(across)
    back=np.array((-across[1],across[0]))
    center=np.array(((west.x+east.x)/2,(west.y+east.y)/2))
    def xyz(x,y,z):
        q=center+across*x+back*z
        return (q[0],y,q[1])
    def face(points,color):
        m.face([xyz(*p) for p in points],color)
    def wall_panel(x,z,width,bottom,top,color):
        face([(x-width/2,bottom,z),(x-width/2,top,z),(x+width/2,top,z),(x+width/2,bottom,z)],color)
    def pointed(x,z,w,b,h):
        wall_panel(x,z,w,b,h-w*.54,window)
        face([(x-w/2,h-w*.54,z),(x,h,z),(x+w/2,h-w*.54,z)],window)
    def rim(cx,z,w,h,n=8):
        return [np.array((cx+w*math.cos(k*math.tau/n+math.pi/n),h,z+w*math.sin(k*math.tau/n+math.pi/n))) for k in range(n)]
    for way,h in [(1557971727,4.3),(1557971728,8.5),(1557971729,8),(1557971731,5.2),(1557971732,5.2),(1557971733,6.8)]:
        m.solid(m.outline(way),-.18,h,ivory,slate)
    nave=m.outline(1557971730)
    m.solid(nave,-.2,10.7,ivory,slate)
    dims=(np.array(nave.exterior.coords)-center)@np.array([across,back]).T
    l,z0=dims.min(axis=0);r,z1=dims.max(axis=0);mid=(l+r)/2
    for x in (l,r):
        face([(x,10.7,z0),(mid,17.4,z0),(mid,17.4,z1),(x,10.7,z1)],slate)
    for z in (z0,z1):
        face([(l,10.7,z),(r,10.7,z),(mid,17.4,z)],ivory)
    pointed(mid,z0-.035,2.7,4.3,10.2)
    for x in (mid-4.4,mid+4.4):pointed(x,z0-.04,1.25,4.4,8.8)
    for way in (1557971735,1557971737):
        outline=m.outline(way)
        pos=(np.array(outline.centroid.coords[0])-center)@np.array([across,back]).T
        cx,z=pos
        m.solid(outline,-.2,16.2,ivory)
        # The octagonal belfry stands above square corner towers and four dark pointed gables.
        sections=[(3.18,16.2),(2.83,19.4),(2.83,28.6),(3.01,29.0),(2.62,29.5),(.40,43.0),(.08,45.72)]
        for j,((lo,h),(hi,top)) in enumerate(zip(sections,sections[1:])):
            a=rim(cx,z,lo,h);b=rim(cx,z,hi,top)
            for k in range(8):
                f=(k+1)%8;face([a[k],a[f],b[f],b[k]],ivory if j<3 else slate)
                if j==1 and k%2==1:
                    left=a[k]*.80+a[f]*.20;right=a[k]*.20+a[f]*.80
                    middle=(left+right)/2
                    offset=middle-np.array((cx,h,z));offset[1]=0;offset*=.012
                    points=[left+[0,1.0,0],left+[0,5.5,0],right+[0,5.5,0],right+[0,1.0,0]]
                    face([v+offset for v in points],window)
                    face([points[1]+offset,middle+[0,6.5,0]+offset,points[2]+offset],window)
                if j==3 and k%2==1:
                    tip=(a[k]+a[f])*.5;tip[1]+=3.1
                    face([a[k],a[f],tip],slate)
        front=z-2.78
        for h in (3.3,9.7):
            pointed(cx-.77,front,1.0,h,h+4.6);pointed(cx+.77,front,1.0,h,h+4.6)
    # The original roof and window proportions are estimated from public elevation photographs.


def exchange(m):
    stone=(206,201,188);trim=(225,218,201);glass=(85,107,119)
    outline=m.outline(278053530)
    ring=np.asarray(outline.exterior.coords)
    left,right=ring[8],ring[6];axis=right-left;width=np.linalg.norm(axis);axis/=width
    outside=np.array((axis[1],-axis[0]))
    def xy(t,d):return left+axis*t+outside*d
    def xyz(t,y,d):
        x,z=xy(t,d);return (x,y,z)
    def plane(t,b,r,h,d,color):
        m.face([xyz(t,b,d),xyz(t,h,d),xyz(r,h,d),xyz(r,b,d)],color)
    def band(t,r,d,back,lo,hi,color):
        m.solid(Polygon([xy(t,d),xy(r,d),xy(r,back),xy(t,back)]),lo,hi,color)
    recess=Polygon([xy(-.15,1),xy(width+.15,1),xy(width+.15,-3.1),xy(-.15,-3.1)])
    # Preserve the taller Wall Street annex and mapped setbacks behind the 1903 temple front.
    heights=[104.8,96,39.3,104.8,104.8,104.8,104.8,78.5,45,34.9,82.9]
    for wid,h in zip(range(378259074,378259085),heights):
        p=m.outline(wid).difference(recess)
        m.solid(p,-.25,h,stone,(145,151,148))
        for floor in np.arange(8,h-2,3.8):
            # Window ribbons stop short of each masonry corner.
            shape=p if p.geom_type=="Polygon" else max(p.geoms,key=lambda part:part.area)
            for a,b in zip(shape.exterior.coords,list(shape.exterior.coords)[1:]):
                a,b=np.array(a),np.array(b);delta=b-a;span=np.linalg.norm(delta)
                if span<4:continue
                step=delta/span;center=np.array(shape.centroid.coords[0]);normal=np.array((step[1],-step[0]))
                if np.dot((a+b)/2-center,normal)<0:normal=-normal
                slots=max(1,int(span/3.1))
                for j in range(slots):
                    q=a+delta*(j+.5)/slots+normal*.025;u=q-step*.65;v=q+step*.65
                    m.face([(u[0],floor,u[1]),(u[0],floor+1.85,u[1]),(v[0],floor+1.85,v[1]),(v[0],floor,v[1])],glass)
    band(0,width,.0,-3.3,-.18,6.7,stone)
    for t in np.linspace(4,width-4,7):
        plane(t-1.05,.35,t+1.05,4.4,.03,(60,67,69))
    plane(1.1,6.7,width-1.1,22.7,-3.04,(81,101,109))
    for t in np.linspace(1.2,width-1.2,25):
        band(t-.055,t+.055,-2.96,-3.08,6.7,22.7,trim)
    for h in np.linspace(7,22.4,6):band(1,width-1,-2.95,-3.1,h,h+.10,trim)
    for t in np.linspace(3.7,width-3.7,6):
        cx,cz=xy(t,-.85)
        previous=None
        for h,r in [(6.7,1.18),(7.03,1.18),(7.36,.90),(20.9,.75),(21.15,.97),(21.8,1.12),(22.24,1.28),(22.70,1.28)]:
            current=[]
            for i in range(64):
                angle=math.tau*i/64;radius=r*(.92 if i%4==2 and 7.35<h<21 else 1)
                current.append((cx+radius*math.cos(angle),h,cz+radius*math.sin(angle)))
            if previous:
                for i in range(64):
                    j=(i+1)%64;m.face([previous[i],current[i],current[j],previous[j]],trim)
            previous=current
    band(.0,width,.52,-3.25,22.70,25.5,trim)
    tri=[xyz(0,25.48,.48),xyz(width/2,32.75,.48),xyz(width,25.48,.48)]
    m.face(tri,(252,252,252),"exchange-pediment",[(0,.29),(.52,.955),(1,.38)])
    for a,b in ((0,width/2),(width/2,width)):
        y1=25.5 if a==0 else 32.78;y2=32.78 if a==0 else 25.5
        m.face([xyz(a,y1,.55),xyz(a,y1+.48,.55),xyz(b,y2+.48,.55),xyz(b,y2,.55)],trim)


if __name__=="__main__":
    catalog=json.loads((OUT/"catalog.json").read_text("utf8"))
    for key,title,source,way,radius,draw,url in [
        ("twin-spires","Evangelical Lutheran Church","frederick","178348788",1400,church,"https://www.twinspires.org/campus"),
        ("stock-exchange","New York Stock Exchange","district","278053530",330,exchange,"https://s-media.nyc.gov/agencies/lpc/lp/1529.pdf")]:
        m=Exterior(source,way);draw(m);m.save(key)
        item=dict(id=key,name=title,longitude=m.lon,latitude=m.lat,radius=radius,altitude=92 if key=="twin-spires" else 5,
                  footprint=m.ring,identity="way/"+way,modelSource="Original Borough Drive exterior from mapped building parts",reference=url)
        if key=="stock-exchange":
            item["textureCredit"]="New York Stock Exchange pediment, Beyond My Ken, CC BY-SA 4.0. Texture adapted for the modeled pediment."
            item["textureSource"]="https://commons.wikimedia.org/wiki/File:New_York_Stock_Exchange_pediment.jpg"
            item["textureLicense"]="https://creativecommons.org/licenses/by-sa/4.0/"
        catalog=[s for s in catalog if s["id"]!=key]+[item]
    (OUT/"catalog.json").write_text(json.dumps(catalog,indent=2),encoding="utf8")

