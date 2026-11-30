"""Use Overture building evidence in uncovered space. Existing shells keep their coordinates."""
from collections import defaultdict
import functools
import gzip
import hashlib
import io
import json
import math
import re
import time
from urllib.parse import urlparse

import numpy as np
import shapely
from shapely.geometry import shape,mapping,box
from shapely.geometry.polygon import orient
from shapely.strtree import STRtree
from area_catalog import fetch
from world_cover import byte_range

CATALOG="https://stac.overturemaps.org/catalog.json"
CREDIT="Overture Maps Foundation buildings (ODbL 1.0), © OpenStreetMap contributors and upstream providers listed per feature. Clipped, spatially matched and converted to game geometry. https://docs.overturemaps.org/attribution/"

def acquire(directory,bounds):
    west,south,east,north=map(float,bounds.split(","))
    try:
        import mapbox_vector_tile
        from pmtiles.reader import Reader
        cat=fetch(CATALOG)
        releases=[l["href"].split("/")[-2] for l in cat["links"] if l["rel"]=="child" and re.fullmatch(r"https://stac\.overturemaps\.org/\d{4}-\d\d-\d\d\.\d+/catalog\.json",l["href"])]
        if not releases:return
        release=max(releases)
        url=f"https://overturemaps-extras-us-west-2.s3.amazonaws.com/tiles/{release}/buildings.pmtiles"
        @functools.lru_cache(32)
        def read(off,n):
            if n>12000000:raise ValueError("Oversized tile")
            return byte_range(url,off,n)
        reader=Reader(read)
        z=reader.header()["max_zoom"]
        if not 14<=z<=16:return
        count=2**z
        def tile(lon,lat):
            return int((lon+180)/360*count),int((1-math.asinh(math.tan(math.radians(lat)))/math.pi)*count*.5)
        x0,y0=tile(west,north);x1,y1=tile(east,south)
        if (x1-x0+1)*(y1-y0+1)>20:return
        clips=defaultdict(list);attributes={};aoi=box(west,south,east,north)
        for x in range(x0,x1+1):
            for y in range(y0,y1+1):
                raw=reader.get(z,x,y)
                if not raw:continue
                if raw[:2]==b"\x1f\x8b":
                    with gzip.GzipFile(fileobj=io.BytesIO(raw)) as f:raw=f.read(20000001)
                if len(raw)>20000000:raise ValueError("Oversized vector tile")
                tile_data=mapbox_vector_tile.decode(raw,default_options={"y_coord_down":True})
                for layer in ("building","building_part"):
                    layer_data=tile_data.get(layer,{})
                    extent=layer_data.get("extent",4096)
                    clip=box(0,0,extent,extent)
                    def project(points):
                        lon=((x+points[:,0]/extent)/count)*360-180
                        lat=np.degrees(np.arctan(np.sinh(math.pi*(1-2*(y+points[:,1]/extent)/count))))
                        return np.column_stack((lon,lat))
                    for feat in layer_data.get("features",[]):
                        prop=feat["properties"];key=prop.get("id")
                        if not key or prop.get("is_underground") or not isinstance(key,str):continue
                        g=shapely.make_valid(shape(feat["geometry"])).intersection(clip)
                        if g.is_empty or not g.area:continue
                        geom=shapely.transform(g,project)
                        if not aoi.intersects(geom):continue
                        ident=(layer,key);clips[ident].append(geom);attributes[ident]=prop
        tiles=[]
        for (kind,key),fragments in sorted(clips.items()):
            geom=shapely.union_all(fragments,grid_size=1e-10)
            if geom.geom_type!="Polygon" or not aoi.covers(geom):continue
            tiles.append(dict(kind=kind,props=attributes[kind,key],geometry=mapping(geom)))
        result=dict(release=release,url=url,credit=CREDIT,records=tiles)
        (directory/"overture-buildings.json.gz").write_bytes(gzip.compress(json.dumps(result,separators=(",",":")).encode(),mtime=0))
    except (ImportError,ValueError,OSError,KeyError,IndexError,RuntimeError) as error:
        print("Overture optional coverage unavailable:",error,flush=True)


def tags(props):
    attrs={"num_floors":"building:levels","facade_material":"building:material","facade_color":"building:colour","roof_shape":"roof:shape","roof_material":"roof:material","roof_color":"roof:colour","roof_height":"roof:height"}
    return {name:str(props[key]) for key,name in attrs.items() if props.get(key) not in (None,"","unknown",0)}


def combine(source,origin,scale,view,buildings,parts,roads,water,polygons,ways,nodes):
    path=source/"overture-buildings.json.gz"
    if not path.exists():return buildings,parts
    data=json.loads(gzip.decompress(path.read_bytes()))
    from shapely.geometry import LineString
    protected=STRtree([p for _,t,p in polygons if t.get("building") in ("roof","shelter","carport") or t.get("man_made")=="canopy" or t.get("leisure") in ("pitch","playground","bandstand")]+[LineString([nodes[n] for n in refs]) for t,refs in ways.values() if t.get("highway") in ("footway","path","steps","pedestrian") and t.get("area")!="yes" and t.get("level","0")=="0" and len(refs)>=2 and all(n in nodes for n in refs)])
    original=STRtree([p for _,_,p in buildings])
    result=list(buildings);extra=list(parts)
    mapped_parts=STRtree([p for _,_,p in parts])
    parents={}
    new=[];claimed=set();deferred=[]
    def local(points):return (points-np.asarray(origin))*np.asarray(scale)
    def identity(key):return str(-2*10**17-int.from_bytes(hashlib.blake2b(key.encode(),digest_size=6).digest(),"big"))
    for row in data["records"]:
        props=row["props"];key=props["id"];geom=shapely.transform(shape(row["geometry"]),local)
        if geom.area<5 or not view.covers(geom):continue
        if row["kind"]=="building_part":
            deferred.append((key,props,geom));continue
        matches=[]
        for j in original.query(geom):
            other=original.geometries[j];area=geom.intersection(other).area
            if area>.035*min(geom.area,other.area):matches.append((area/max(geom.area,other.area),int(j)))
        props_tags=tags(props)
        use=props.get("class")
        known={"apartments","residential","house","detached","terrace","retail","warehouse","industrial","office","school","church","chapel","civic","shed","garage","garages","toilets","greenhouse","hut","hotel","hospital"}
        if use in ("roof","canopy","carport","shelter","ruins","construction") or props.get("subtype")=="underground":continue
        use=use if use in known else "yes"
        h=props.get("height")
        if matches:
            qual,j=max(matches)
            if len(matches)>1 or qual<.78 or j in claimed:continue
            old,t,p=result[j]
            inferred={k:v for k,v in props_tags.items() if not t.get(k)}
            if use!="yes" and t.get("building")=="yes":inferred["building:use"]=t.get("building:use",use)
            result[j]=(old,{**t,**inferred,"_ovId":key,"_ovFields":list(inferred),"_ovHeight":h},p)
            parents[key]=p;claimed.add(j)
        elif not roads.intersects(geom) and water.intersection(geom).area<.02*geom.area and not len(protected.query(geom.buffer(-.12),predicate="intersects")):
            new.append((key,props_tags,use,h,geom))
    index=STRtree([row[-1] for row in new]);kept=set()
    for i,(key,t,use,h,geom) in enumerate(new):
        if any(j in kept and geom.intersection(index.geometries[j]).area>.04*min(geom.area,index.geometries[j].area) for j in index.query(geom)):continue
        kept.add(i);parents[key]=geom
        result.append((identity(key),{**t,"building":use,"_osm":"overture/"+key,"_ovId":key,"_ovFields":list(t),"_ovHeight":h},orient(geom,1)))
    for key,props,geom in deferred:
        parent=parents.get(props.get("building_id"));height=props.get("height")
        if parent is None or geom.intersection(parent).area<.93*geom.area:continue
        if len(mapped_parts.query(geom,predicate="intersects")):continue
        t=tags(props);t["building:part"]="yes"
        for name in ("height","min_height"):
            if isinstance(props.get(name),(float,int)):t[name]=str(props[name])
        extra.append((identity(key),t,geom))
    return result,extra
