"""Use measured OSM building parts when a named site has no licensed exterior."""
import math
import numpy as np
import shapely
from shapely.geometry import Polygon
from shapely.geometry.polygon import orient
from shapely.strtree import STRtree
from shapely.ops import unary_union
from roof_forms import SHAPES, build as roof
from civic_roof_components import clock_faces, kind as roof_kind, roof_component


def metres(value):
    try:
        value=str(value).strip()
        return float(value[:-2])*.3048 if value.endswith("ft") else float(value.removesuffix("m"))
    except (ValueError,TypeError):
        return None


def reconstructions(xml,features,occupied,directory,covered):
    nodes={n.get("id"):(float(n.get("lon")),float(n.get("lat"))) for n in xml.iterfind("node")}
    parts=[]
    for w in xml.iterfind("way"):
        tags={e.get("k"):e.get("v") for e in w.iterfind("tag")}
        if tags.get("building:part") in (None,"no"):continue
        coords=[nodes[n.get("ref")] for n in w.iterfind("nd") if n.get("ref") in nodes]
        if len(coords)<4 or coords[0]!=coords[-1]:continue
        poly=Polygon(coords)
        if poly.is_valid and poly.area>0:parts.append((poly,tags,"way/"+w.get("id")))
    if not parts:return []
    index=STRtree([p[0] for p in parts]);out=[]
    for tags,aliases,center,site,identity in sorted(features,key=lambda f:f[4]):
        if identity in occupied or site is None or site.geom_type!="Polygon" or not covered.intersects(site):continue
        if tags.get("building:part") or not (tags.get("historic") or tags.get("heritage") or tags.get("tourism") in ("attraction","museum") or tags.get("amenity") in ("place_of_worship","theatre","townhall") or tags.get("wikidata") and tags.get("building")):continue
        if any(p.intersection(site).area>min(p.area,site.area)*.5 for p in occupied.values() if p is not None and p.intersects(site)):continue
        selected=[];unsupported=False
        for i in index.query(site,predicate="intersects"):
            p,t,ref=parts[i]
            if site.intersection(p).area < .95*p.area:continue
            height=metres(t.get("height"));bottom=metres(t.get("min_height","0"))
            shape=t.get("roof:shape","flat");rise=metres(t.get("roof:height","0"))
            if height is None or bottom is None or rise is None or not 0<=bottom<height<=900 or not 0<=rise<=height-bottom or shape not in SHAPES|{"flat"} or (shape!="flat" and rise<.1):
                unsupported=True;break
            selected.append((p,t,ref,bottom,height,rise))
        if unsupported or len(selected)<2 or len(selected)>180:continue
        if len({round(p[4],1) for p in selected})<2 or unary_union([p[0] for p in selected]).intersection(site).area<.88*site.area:continue
        sx=111320*math.cos(math.radians(center.y));sz=111070
        pieces=[]
        dials=[]
        stages={}
        roof_components=[]
        def vertex_rows(coords,color,indices):
            xyz=np.array(coords,dtype=np.float32)[indices]
            return np.column_stack((xyz,np.zeros((len(xyz),2)),np.broadcast_to(np.asarray(color)/255,(len(xyz),3))))
        def surface(_,coords,uv,color,mode,indices):
            pieces.append(vertex_rows(coords,color,indices))
        for polygon,t,ref,bottom,top,rise in selected:
            local=orient(Polygon([((x-center.x)*sx,(z-center.y)*sz) for x,z in polygon.exterior.coords]),1)
            eave=top-rise
            wall=(185,177,158)
            color=t.get("building:colour",tags.get("building:colour",""))
            if len(color)==7 and color.startswith("#"):
                try:wall=tuple(bytes.fromhex(color[1:]))
                except ValueError:pass
            ring=list(local.exterior.coords)
            for a,b in zip(ring,ring[1:]):
                surface(None,[(a[0],bottom,a[1]),(a[0],eave,a[1]),(b[0],eave,b[1]),(b[0],bottom,b[1])],None,wall,0,[0,1,2,0,2,3])
            if not roof(local,eave,top,t,lambda *args:None,surface):
                for tri in shapely.constrained_delaunay_triangles(local).geoms:
                    pts=list(orient(tri,-1).exterior.coords)[:3]
                    surface(None,[(x,top,z) for x,z in pts],None,(116,110,104),0,[0,1,2])
            if roof_kind(tags):
                roof_components.append(roof_component(ref,t,local,bottom,eave,top,"mapped height and roof rise","mapped 3D reconstruction"))
            stages[ref]=(local,bottom,eave)
        def dial_surface(_,coords,uv,color,mode,indices):
            dials.append(vertex_rows(coords,color,indices))
        clocks=clock_faces(identity,stages,dial_surface)
        key="osm3d-"+identity.replace("/","-")
        asset={}
        for layer,faces in (("stone",pieces),("clock",dials)):
            if faces:
                vertices,indices=np.unique(np.concatenate(faces).astype("float32"),axis=0,return_inverse=True)
                asset[layer+"_v"]=vertices
                asset[layer+"_i"]=indices.astype("int32").ravel()
        np.savez_compressed(directory/(key+".npz"),**asset)
        url="https://www.openstreetmap.org/"+identity
        out.append(dict(id=key,name=tags["name"],identity=identity,longitude=center.x,latitude=center.y,
                        footprint=list(site.exterior.coords),radius=0,altitude=0,modelSource=url,mapSource=url,
                        references=[url],parts=[p[2] for p in selected],license="OpenStreetMap contributors, ODbL 1.0",
                        status="mapped 3D reconstruction",verification="Measured mapped volumes. Facades, ornament and photographic resemblance need review."))
        if roof_components:out[-1]["roofComponents"]=roof_components
        if clocks:out[-1]["clockFaces"]=clocks
        occupied[identity]=site
    return out
