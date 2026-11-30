"""Fill unmapped shells using Microsoft's openly licensed imagery-derived polygons."""
from concurrent.futures import ThreadPoolExecutor
import csv,gzip,hashlib,io,json,math,time
from pathlib import Path
from urllib.parse import urlsplit
from area_downloads import cache_entry,cached,save_cache,fetch,ServiceError
from area_progress import activity
from shapely import affinity
from shapely.geometry import shape,box
from shapely.geometry.polygon import orient
from shapely.strtree import STRtree

INDEX="https://bfppub.blob.core.windows.net/%24web/2026-07-24/dataset-links.csv"
NAME="global-footprints.json.gz"
def tile(lon,lat):
    return min(511,max(0,int((lon+180)/360*512))),int((1-math.asinh(math.tan(math.radians(lat)))/math.pi)*256)
def acquire(source,bounds):
    west,south,east,north=map(float,bounds.split(","))
    x0,y0=tile(west,north);x1,y1=tile(east,south)
    keys={''.join(str(((x>>i)&1)+2*((y>>i)&1)) for i in range(8,-1,-1)) for x in range(x0,x1+1) for y in range(y0,y1+1)}
    footprints=[];sources=[];issues=[]
    with gzip.open(Path(__file__).with_name("building-tile-index.csv.gz"),"rt",encoding="utf-8-sig") as index:
        rows=[r for r in csv.DictReader(index) if r["QuadKey"] in keys]
    def read_tile(row):
        url=row["Url"]
        if urlsplit(url).hostname!="bfppub.z5.web.core.windows.net":return [],None,None
        try:
            size=row["Size"].upper()
            if size.endswith("GB") or size.endswith("MB") and float(size[:-2])>28:raise ValueError("tile exceeds download budget")
            entry=cache_entry(url);prior=cached(entry,90)
            raw=prior[0] if prior else fetch(url,28_000_000,18,activity)
            used=[];read=0
            with gzip.GzipFile(fileobj=io.BytesIO(raw)) as fh:
                for line in fh:
                    read+=len(line)
                    if read>220_000_000:raise ValueError("tile exceeds unpacked budget")
                    f=json.loads(line);geom=f.get("geometry") or {}
                    if geom.get("type")!="Polygon" or not geom.get("coordinates"):continue
                    a,b=geom["coordinates"][0][0][:2]
                    if west-.0003<=a<=east+.0003 and south-.0003<=b<=north+.0003:used.append(f)
            if not prior:save_cache(entry,raw,{"name":"Microsoft Global ML Building Footprints"})
            return used,url,None
        except (OSError,EOFError,ValueError,KeyError,ServiceError) as e:return [],None,str(e)[:180]

    # Border tiles can contain independent country extracts. Keep their
    # acquisition bounded and consume results in the original catalog order.
    with ThreadPoolExecutor(max_workers=2) as pool:
        for used,url,issue in pool.map(read_tile,rows):
            footprints.extend(used)
            if url:sources.append(url)
            if issue:issues.append(issue)
    (source/NAME).write_bytes(gzip.compress(json.dumps(dict(index=INDEX,sources=sources,issues=issues,features=footprints),separators=(",",":")).encode(),mtime=0))
    activity(f"Found {len(footprints)} independent footprint candidates; {len(issues)} unavailable tiles")

def combine(buildings,source,origin,scale,view,roads,water,polys,street_lines):
    file=source/NAME
    if not file.exists():return buildings
    result=list(buildings);blocks=STRtree([g for _,_,g in buildings])
    residential=STRtree([g for _,t,g in polys if t.get("landuse")=="residential"])
    business=STRtree([g for _,t,g in polys if t.get("landuse") in ("retail","commercial","industrial")])
    streets=STRtree([line for _,t,line,_,_ in street_lines if t.get("highway") in ("residential","living_street")])
    parsed=[]
    for f in json.loads(gzip.decompress(file.read_bytes()))["features"]:
        poly=shape(f["geometry"])
        geom=affinity.scale(affinity.translate(poly,-origin[0],-origin[1]),*scale,origin=(0,0))
        if not geom.is_valid or not 23<geom.area<60000 or not view.covers(geom):continue
        if roads.intersection(geom).area>geom.area*.035 or water.intersection(geom).area>geom.area*.03:continue
        if any(geom.intersection(blocks.geometries[i]).area>min(geom.area,blocks.geometries[i].area)*.05 for i in blocks.query(geom)):continue
        parsed.append((f,geom))
    others=STRtree([g for _,g in parsed]);accepted=set()
    for i,(f,g) in enumerate(parsed):
        if any(j in accepted and g.intersection(others.geometries[j]).area>min(g.area,others.geometries[j].area)*.06 for j in others.query(g)):continue
        accepted.add(i)
        ident=int.from_bytes(hashlib.blake2b(shape(f["geometry"]).wkb,digest_size=6).digest(),"big")
        home=(g.area<330 and (len(residential.query(g.centroid,predicate="intersects")) or
              len(streets.query(g,predicate="dwithin",distance=28))) and not len(business.query(g.centroid,predicate="intersects")))
        tags={"building":"house" if home else "yes","_osm":"ms-footprint/"+str(ident),"_mlFootprint":True}
        height=f["properties"].get("height")
        if isinstance(height,(float,int)) and 2<height<450:tags.update(height=str(height),_mlHeight=True)
        result.append((str(-10**16-ident),tags,orient(g,1)))
    return result
