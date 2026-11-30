"""URA conserved footprints. Retain the designated outline and record date per building."""
import json
from shapely.geometry import shape,box
from shapely import affinity
from shapely.strtree import STRtree
from world_sources import data
from area_downloads import cache_entry,cached,save_cache,fetch
DATASET="d_a328030a7344573a34fd92808cb5713c"
PAGE="https://data.gov.sg/datasets/"+DATASET+"/view"
def acquire(origin,scale,extent):
    meta=json.loads(data("https://api-production.data.gov.sg/v2/public/api/datasets/"+DATASET+"/metadata"))["data"]
    stamp=meta["lastUpdatedAt"][:10]
    entry=cache_entry(PAGE+"#"+stamp);hit=cached(entry,30)
    if hit:raw=hit[0]
    else:
        signed=json.loads(fetch("https://api-open.data.gov.sg/v1/public/api/datasets/"+DATASET+"/poll-download",120000,12,lambda _:None))["data"]["url"]
        raw=fetch(signed,30_000_000,22,lambda _:None)
        if "features" not in json.loads(raw):raise ValueError("URA download lacks features")
        save_cache(entry,raw,{"name":"URA conserved buildings","url":PAGE,"date":stamp})
    lon,lat=origin;sx,sz=scale;x0,y0,x1,y1=extent.bounds
    bounds=box(lon+x0/sx,lat+y0/sz,lon+x1/sx,lat+y1/sz)
    out=[]
    for f in json.loads(raw)["features"]:
        g=shape(f["geometry"])
        if not bounds.intersects(g):continue
        p=affinity.scale(affinity.translate(g,-lon,-lat),sx,sz,origin=(0,0))
        if p.geom_type!="Polygon" or not p.is_valid or p.area<6:continue
        tags=f['properties']
        out.append(dict(id=str(tags["OBJECTID"]),ring=list(p.exterior.coords),holes=[list(r.coords) for r in p.interiors],name=tags.get("NAME") or "",date=stamp))
    return out,dict(provider="Urban Redevelopment Authority",url=PAGE,date=stamp,terms="Singapore Open Data Licence v1.0",resolution="indicative conserved building footprint",records=len(out))

def attach(buildings,records):
    from shapely.geometry import Polygon
    if not records:return buildings
    polygons=[Polygon(r["ring"],r["holes"]) for r in records];tree=STRtree(polygons)
    out=[]
    for k,t,p in buildings:
        choices=[]
        for i in tree.query(p,predicate="intersects"):
            poly=polygons[i];score=p.intersection(poly).area/max(p.area,poly.area)
            if score>.68:choices.append((score,i))
        if choices:
            score,i=max(choices);r=records[i]
            t={**t,"_conservationId":r["id"],"_conservationDate":r["date"],"_conservationMatch":round(score,3)}
        out.append((k,t,p))
    return out

