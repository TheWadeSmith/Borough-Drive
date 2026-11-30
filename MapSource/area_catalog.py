"""Spatial discovery of authoritative public GIS items, and supported Philadelphia layers."""
import html
import json
import gzip
import math
import re
from urllib.parse import urlencode
from urllib.request import urlopen, Request
from shapely import affinity, make_valid
from shapely.geometry import shape, Point
from area_downloads import cache_entry,cached,save_cache

PHL="https://services.arcgis.com/fLeGjb7u4uXqeF9q/arcgis/rest/services/"
LICENSE="https://opendataphilly.org/datasets/ppr-tree-canopy/"
def fetch(url):
    entry=cache_entry(url)
    hit=cached(entry,30)
    if hit:return json.loads(hit[0])
    with urlopen(Request(url,headers={"User-Agent":"Borough Drive geographic data"}),timeout=8) as reply:raw=reply.read(10000001)
    if len(raw)>10000000:raise ValueError("Geographic catalog exceeds page limit")
    result=json.loads(raw)
    if "error" in result:raise ValueError(str(result["error"])[:180])
    save_cache(entry,raw,{"url":url})
    return result

def discover(directory,bounds):
    west,south,east,north=map(float,bounds.split(","))
    x,y=(east+west)/2,(south+north)/2
    report={"bounds":bounds,"candidates":[],"queries":[]}
    url="https://www.arcgis.com/sharing/rest/search?"+urlencode(dict(f="json",bbox=bounds,num=42,q='contentstatus:public_authoritative AND type:"Feature Service" AND (title:buildings OR title:canopy OR title:trails OR title:parks OR title:heritage OR title:trees)'))
    try:
        for item in fetch(url).get("results",[]):
            ext=item.get("extent")
            if not ext or not ext[0][0]<=x<=ext[1][0] or not ext[0][1]<=y<=ext[1][1]:continue
            if ext[1][0]-ext[0][0]>20:continue
            report["candidates"].append(dict(title=item["title"],id=item["id"],owner=item.get("owner"),extent=ext,modified=item["modified"],status="metadata only; feature coverage and redistribution rights require verification"))
    except (ValueError,OSError) as e:report["catalogError"]=str(e)[:220]
    if -75.29<x<-74.94 and 39.86<y<40.15:
        fields="parcel_number,building_code_description,building_code_description_new,number_stories,year_built"
        # Return only architectural attributes and public parcel identifiers.
        sql=f"SELECT {fields},ST_X(the_geom) AS lon,ST_Y(the_geom) AS lat FROM opa_properties_public WHERE ST_Intersects(the_geom,ST_MakeEnvelope({west},{south},{east},{north},4326)) ORDER BY parcel_number LIMIT 40000"
        uri="https://phl.carto.com/api/v2/sql?"+urlencode({"q":sql})
        try:
            rows=fetch(uri)["rows"]
            if rows:
                (directory/"phl-assessments.json.gz").write_bytes(gzip.compress(json.dumps(rows,separators=(",",":")).encode(),mtime=0))
            report["queries"].append(dict(url=uri,kind="property classifications",matched=len(rows),source="Philadelphia Office of Property Assessment",fields=fields.split(",")))
        except (OSError,ValueError,KeyError) as exc:report["queries"].append(dict(url=uri,error=str(exc)[:160]))
        for key,layer,fields,itemid in (("canopy","PPR_Tree_Canopy_Outlines_2015","objectid,polyid","b9f4e1daf973473e8979de66bd8483d7"),("trails","PPR_Trails","objectid,trail_type,trail_surface,trail_status,pedestrian_access","48323d574068405bbf5336b9b5b29455")):
            service=PHL+layer+"/FeatureServer/0"
            try:
                item=fetch("https://www.arcgis.com/sharing/rest/content/items/"+itemid+"?f=json")
                meta=fetch(service+"?f=json")
                if item.get("owner")!="maps.phl.data" or not set(fields.split(",")).issubset(v["name"] for v in meta["fields"]):continue
                features=[]
                for page in range(12):
                    params=dict(f="geojson",where="1=1",geometry=bounds,geometryType="esriGeometryEnvelope",spatialRel="esriSpatialRelIntersects",outSR=4326,inSR=4326,outFields=fields,orderByFields="objectid",resultRecordCount=500,resultOffset=page*500)
                    result=fetch(service+"/query?"+urlencode(params))
                    rows=result.get("features",[])
                    features.extend(rows)
                    if len(rows)<500:break
                record=dict(url=service,kind=key,matched=len(features),fields=fields.split(","),terms=html.unescape(re.sub("<[^>]+>"," ",item.get("licenseInfo",""))).strip(),source="City of Philadelphia, Parks & Recreation",catalog=LICENSE if key=="canopy" else "https://www.arcgis.com/home/item.html?id="+itemid)
                report["queries"].append(record)
                (directory/("phl-"+key+".json.gz")).write_bytes(gzip.compress(json.dumps(dict(features=features,metadata=record),separators=(",",":")).encode(),mtime=0))
            except (ValueError,OSError,KeyError) as e:report["queries"].append(dict(url=service,error=str(e)[:180]))
    (directory/"source-catalog.json").write_text(json.dumps(report,indent=2),encoding="utf8")

def local_features(directory,key,origin,scale):
    file=directory/("phl-"+key+".json.gz")
    if not file.exists():return
    for row in json.loads(gzip.decompress(file.read_bytes()))["features"]:
        if not row.get("geometry"):continue
        geom=make_valid(shape(row["geometry"]))
        geom=affinity.scale(affinity.translate(geom,-origin[0],-origin[1]),*scale,origin=(0,0))
        yield geom,row["properties"]
