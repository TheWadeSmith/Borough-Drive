"""Select surveyed landmark exteriors in the same metre frame as the streets."""
import json
import math
from pathlib import Path

import numpy as np
from shapely import affinity
from shapely.geometry import LineString, Point, Polygon, box
from shapely.ops import unary_union

ASSETS = Path(__file__).with_name("Landmarks")


class LandmarkDistrict:
    def __init__(self, origin, scale, play, view, discovered=None):
        self.sites = []
        self.reserved = []
        self.walk_obstacles = []
        self.origin, self.scale = origin, scale
        self.view=view
        self.asset_paths = {}
        records = json.loads((ASSETS/"catalog.json").read_text(encoding="utf8"))
        if discovered and (discovered/"catalog.json").is_file():
            for record in json.loads((discovered/"catalog.json").read_text(encoding="utf8")):
                self.asset_paths[record["id"]] = discovered/(record["id"]+".npz")
                records.append(record)
        for record in records:
            x,z = self.project((record["longitude"],record["latitude"]))
            site = Point(x,z)
            if play.distance(site) > record["radius"]:
                continue
            ring = record["footprint"]
            if ring:
                footprint = Polygon([self.project(v) for v in ring]).buffer(0)
            else:
                footprint = affinity.rotate(box(x-35.7,z-35.7,x+35.7,z+35.7),10,origin=(x,z))
            self.sites.append((record,x,z,footprint,view.intersects(footprint)))
            if view.intersects(footprint):
                self.reserved.append(footprint)
                if record["id"]=="eiffel":
                    # The public esplanade passes between the feet.
                    for corner in list(footprint.minimum_rotated_rectangle.exterior.coords)[:-1]:
                        self.walk_obstacles.append(footprint.intersection(Point(corner).buffer(25)))
                else:
                    self.walk_obstacles.append(footprint)
        self.mask = unary_union(self.reserved)

    def project(self, xy):
        return ((xy[0]-self.origin[0])*self.scale[0],(xy[1]-self.origin[1])*self.scale[1])

    def owns(self, polygon):
        if self.mask.is_empty or not self.mask.intersects(polygon):
            return False
        overlap=self.mask.intersection(polygon).area
        # Suppress replacement shells and substantial intrusions. Adjacent cadastral
        # outlines sometimes share a narrow rounding sliver along their party wall.
        return overlap > polygon.area*.5 or (overlap > 1 and not self.mask.intersection(polygon).buffer(-.25).is_empty)

    def build(self, ground, group, face):
        records=[]
        for site,x,z,footprint,local in self.sites:
            key=site["id"]
            base=ground.height(x,z) if local else (site["altitude"]-ground.datum)*1.5
            if key=="liberty" and not local:
                island=Polygon([self.project(p) for p in site["island"]])
                # Water and the distant island use the district sea datum.
                base=-ground.datum*1.5+1.5
                self.island(island,base,group,face)
            if key=="carillon":
                self.carillon(x,z,base,group,face)
            else:
                with np.load(self.asset_paths.get(key, ASSETS/(key+".npz")),allow_pickle=False) as mesh:
                    for name in mesh.files:
                        if not name.endswith("_v"):continue
                        texture=name[:-2]
                        verts=mesh[name]
                        coords=verts[:,:3]+(x,base,z)
                        colors=(verts[:,5:8].clip(0,1)*255).astype(int)
                        indices=mesh[texture+"_i"].reshape(-1,3)
                        if key in ("white-house","liberty"):
                            indices=indices[:,[0,2,1]]
                        if texture=="clock":
                            target=group("Landmark "+key+"-dials stone",(x,z),False)
                        else:
                            target=group("Landmark "+key+" "+texture,(x,z),local)
                        face(target,coords,verts[:,3:5],(255,255,255),255,indices.ravel(),vertex_colors=colors,world_space=True)
            records.append(dict(id=key,name=site["name"],osm=site["identity"],x=round(x,3),z=round(z,3),
                y=round(base,3),context="district" if local else "skyline",status=site.get("status","specific model"),source=site["modelSource"]))
            if site.get("roofComponents"):records[-1]["roofComponents"]=site["roofComponents"]
            if site.get("clockFaces"):records[-1]["clockFaces"]=site["clockFaces"]
        from skyline_context import build as build_skyline
        build_skyline(ASSETS/"lower-manhattan-skyline.json.gz",self.sites,self.view,
                      self.origin,self.scale,ground.datum,group,face)
        return records

    @staticmethod
    def island(island, height, group, face):
        import mapbox_earcut
        points=np.asarray(island.exterior.coords[:-1],dtype=np.float64)
        indices=mapbox_earcut.triangulate_float64(points,np.array([len(points)],dtype=np.uint32)).reshape(-1,3)
        mesh=group("Landmark liberty-island stone",island.centroid.coords[0],False)
        face(mesh,[(x,height,z) for x,z in points],points,(93,112,73),255,indices[:,::-1].ravel(),world_space=True)
        for a,b in zip(points,np.roll(points,-1,axis=0)):
            face(mesh,[(a[0],height-2,a[1]),(b[0],height-2,b[1]),(b[0],height,b[1]),(a[0],height,a[1])],
                 [(0,0)]*4,(116,113,102),255,[0,1,2,0,2,3],world_space=True)

    @staticmethod
    def carillon(x,z,base,group,face):
        mesh=group("Landmark carillon granite",(x,z))
        yaw=math.radians(3)
        def panel(coords,color):
            world=[(x+a*math.cos(yaw)+c*math.sin(yaw),base+b,z-a*math.sin(yaw)+c*math.cos(yaw)) for a,b,c in coords]
            uv=[(i[0]/2.8 if max(v[0] for v in coords)-min(v[0] for v in coords)>.05 else i[2]/2.8,i[1]/2.8) for i in coords]
            face(mesh,world,uv,color,255,[0,1,2,0,2,3],world_space=True)
        def block(cx,cz,w,d,lo,hi,color):
            a,b=cx-w/2,cx+w/2;c,e=cz-d/2,cz+d/2
            for p,q in [((a,c),(b,c)),((b,c),(b,e)),((b,e),(a,e)),((a,e),(a,c))]:
                panel([(p[0],lo,p[1]),(p[0],hi,p[1]),(q[0],hi,q[1]),(q[0],lo,q[1])],color)
            panel([(a,hi,c),(a,hi,e),(b,hi,e),(b,hi,c)],color)
        granite=(210,202,187);trim=(230,221,204)
        block(0,0,4.88,4.88,-.32,.48,trim)
        block(0,0,4.56,4.56,.48,13.65,granite)
        for a in (-1.93,1.93):
            for b in (-1.93,1.93):
                block(a,b,1.02,1.02,.48,14.0,trim)
                block(a,b,.88,.88,14,20.45,granite)
        for turn in range(4):
            ang=turn*math.pi/2
            def side(u,h,depth):
                return (u*math.cos(ang)+depth*math.sin(ang),h,-u*math.sin(ang)+depth*math.cos(ang))
            # Four open, round-headed belfry apertures. Bell silhouettes sit behind the masonry.
            for a,b in [(-2.24,-.96),(.96,2.24)]:
                panel([side(a,13.62,2.26),side(a,19,2.26),side(b,19,2.26),side(b,13.62,2.26)],granite)
            for i in range(14):
                a,b=np.linspace(i*math.pi/14,(i+1)*math.pi/14,2)
                u,v=math.cos(a)*.96,math.cos(b)*.96
                ha,hb=18.7+math.sin(a)*.96,18.7+math.sin(b)*.96
                panel([side(u,ha,2.26),side(v,hb,2.26),side(v,20.52,2.26),side(u,20.52,2.26)],trim)
            for h in (14.45,16.0,17.55):
                panel([side(-.41,h,.62),side(-.23,h+.48,.62),side(.23,h+.48,.62),side(.41,h,.62)],(60,59,49))
        block(0,0,4.73,4.73,20.42,20.86,trim)
        block(0,0,4.52,4.52,20.86,21.34,granite)


def inventory(xml,nodes,ways,play,modeled):
    """Keep OSM identity and coverage even when an attraction has no dedicated model."""
    complete={r["osm"]:r["status"] for r in modeled}
    found=[]
    for el in xml:
        tags={t.get("k"):t.get("v") for t in el.findall("tag")}
        name=tags.get("name") or ("Unidentified artwork" if tags.get("tourism")=="artwork" else None)
        if not name or not (tags.get("tourism") in ("attraction","artwork","museum","gallery","viewpoint") or
            tags.get("historic") or tags.get("heritage") or tags.get("bridge") not in (None,"no") or (tags.get("building") and tags.get("wikidata")) or
            tags.get("amenity") in ("theatre","place_of_worship","townhall") or
            tags.get("man_made") in ("tower","bridge","lighthouse","obelisk")):continue
        refs=[n.get("ref") for n in el.findall("nd")]
        if el.tag=="relation":
            refs=[n for m in el.findall("member") if m.get("type")=="way" and m.get("role") in ("outer","")
                  for n in ways.get(m.get("ref"),({},[]))[1]]
        pts=[nodes[n] for n in refs if n in nodes]
        if el.tag=="node" and el.get("id") in nodes:shape=Point(nodes[el.get("id")])
        elif len(pts)>2 and pts[0]==pts[-1]:shape=Polygon(pts).buffer(0)
        elif len(pts)>1:shape=LineString(pts)
        else:continue
        if not play.intersects(shape):continue
        key=el.tag+"/"+el.get("id")
        refs=["https://www.openstreetmap.org/"+key]
        if tags.get("wikidata"):refs.append("https://www.wikidata.org/wiki/"+tags["wikidata"])
        for field in ("website","heritage:website","image"):
            if tags.get(field):refs.append(tags[field])
        found.append(dict(osm=key,name=name,status=complete.get(key,"needs model or visual verification"),references=refs))
    return sorted({row["osm"]:row for row in found}.values(),key=lambda row:row["osm"])



def district_mesh_budget(width, depth):
    longest=max(width,depth)
    if longest>3000:return 1792*1024*1024
    if longest>1500:return 768*1024*1024
    return 320*1024*1024


def append_municipal_exteriors(path, landmarks, height, datum, mesh_budget):
    """Append the municipality's single exterior set to its core BD01 stream."""
    import struct
    from types import SimpleNamespace
    groups={}
    layout=np.dtype([("xyz","<f4",3),("uv","<f4",2),("rgba","u1",4)])
    def group(name,at,collidable=True):
        key=(name,int(at[0]//96),int(at[1]//96),collidable)
        return groups.setdefault(key,[[],[],0])
    def face(target,coords,uv,color,mode,indices,vertex_colors=None,world_space=False):
        vertices=np.empty(len(coords),dtype=layout)
        vertices["xyz"]=coords
        vertices["uv"]=uv
        vertices["rgba"][:,:3]=vertex_colors if vertex_colors is not None else color
        vertices["rgba"][:,3]=mode
        target[0].append(vertices)
        target[1].append(np.asarray(indices,dtype="<i4")+target[2])
        target[2]+=len(coords)
    ground=SimpleNamespace(height=lambda x,z:float(height(np.asarray(x),np.asarray(z))),datum=datum)
    rows=landmarks.build(ground,group,face)
    with path.open("r+b") as file:
        if file.read(4)!=b"BD01":raise ValueError("Unexpected district stream")
        count=struct.unpack("<i",file.read(4))[0]
        file.seek(0,2)
        entries=[(f"{name} [{x},{z}]".encode(),collides,vertices,indices,n)
                 for (name,x,z,collides),(vertices,indices,n) in groups.items()]
        extra=sum(11+len(title)+n*layout.itemsize+sum(block.nbytes for block in indices)
                  for title,_,_,indices,n in entries)
        if file.tell()+extra>mesh_budget:
            raise ValueError("Municipal core exceeds the district geometry budget. Reduce the detailed width or depth.")
        for title,collides,vertices,indices,n in entries:
            idx=np.concatenate(indices)
            file.write(struct.pack("<H",len(title))+title+struct.pack("<?ii",collides,n,len(idx)))
            file.write(np.concatenate(vertices).tobytes())
            file.write(idx.tobytes())
        file.seek(4)
        file.write(struct.pack("<i",count+len(groups)))
    return rows


def water_context(origin, scale, view):
    """Surveyed surface beyond the normal 67 m scenery margin, including island holes."""
    from shapely.geometry import shape
    masks={}
    for key,range_deg in (("harbor",(-74.074,40.662,-73.993,40.724)),("seine",(2.274,48.844,2.315,48.875))):
        west,south,east,north=range_deg
        rect=box((west-origin[0])*scale[0],(south-origin[1])*scale[1],
                 (east-origin[0])*scale[0],(north-origin[1])*scale[1])
        if not view.intersects(rect):continue
        data=json.loads((ASSETS/(key+"-water.json")).read_text("utf8"))
        geom=affinity.translate(shape(data["geometry"]),xoff=-origin[0],yoff=-origin[1])
        masks[key]=affinity.scale(geom,xfact=scale[0],yfact=scale[1],origin=(0,0))
    return masks
