"""Fill residential footprint and occupancy gaps from FEMA/ORNL USA Structures."""
import gzip
import json
from area_downloads import cached, cache_entry, save_cache
from urllib.parse import urlencode
from urllib.request import Request,urlopen

from shapely import affinity
from shapely.geometry import shape
from shapely.geometry.polygon import orient
from shapely.strtree import STRtree

SERVICE="https://services2.arcgis.com/FiaPA4ga0iQKduv3/arcgis/rest/services/USA_Structures_View/FeatureServer/0"
NAME="us-residential-footprints.geojson.gz"


def acquire(source,bounds):
    west,south,east,north=map(float,bounds.split(","))
    path=source/NAME
    if not (-180<=west<east<=-60 and 18<=south<north<=73):
        path.unlink(missing_ok=True);return
    try:
        if path.exists() and json.loads(gzip.decompress(path.read_bytes())).get("bounds")==bounds:return
        entry=cache_entry(SERVICE+"|all-heights-v1|"+bounds)
        saved=cached(entry,14)
        if saved:
            path.write_bytes(saved[0]);return
        rows=[]
        for page in range(30):
            params=dict(f="geojson",geometry=bounds,inSR=4326,outSR=4326,geometryType="esriGeometryEnvelope",
                        spatialRel="esriSpatialRelIntersects",where="1=1",
                        outFields="BUILD_ID,OCC_CLS,HEIGHT,OUTBLDG",returnGeometry="true",orderByFields="OBJECTID",
                        resultOffset=page*500,resultRecordCount=500)
            request=Request(SERVICE+"/query?"+urlencode(params),headers={"User-Agent":"BoroughDrive map generator"})
            with urlopen(request,timeout=18) as response:result=json.load(response)
            features=result["features"];rows.extend(features)
            if len(features)<500:break
        else:raise ValueError("Footprint layer exceeds district budget")
        data=gzip.compress(json.dumps(dict(source=SERVICE,bounds=bounds,features=rows),separators=(",",":")).encode(),mtime=0)
        path.write_bytes(data);save_cache(entry,data,{"name":"FEMA/ORNL USA Structures"})
    except (OSError,KeyError,ValueError) as error:
        path.unlink(missing_ok=True)
        print("National housing footprints unavailable:",type(error).__name__,flush=True)


def combine(buildings,source,origin,scale,view,roads,water):
    path=source/NAME
    if not path.is_file():return buildings
    result=list(buildings);old=STRtree([p for _,_,p in buildings]);candidates=[];ids=set()
    for f in json.loads(gzip.decompress(path.read_bytes()))["features"]:
        t=f["properties"];ident=t.get("BUILD_ID")
        if not ident or ident in ids or not f.get("geometry") or str(t.get("OUTBLDG")).lower() in ("true","1","yes","y"):continue
        ids.add(ident)
        p=affinity.scale(affinity.translate(shape(f["geometry"]),-origin[0],-origin[1]),*scale,origin=(0,0))
        if p.geom_type!="Polygon" or not p.is_valid or not 25<p.area<90000 or not view.covers(p):continue
        hits=[]
        for i in old.query(p):
            q=old.geometries[i];overlap=q.intersection(p).area
            if overlap>max(.75,min(p.area,q.area)*.05):hits.append((int(i),overlap/(p.area+q.area-overlap)))
        reference="FEMA/ORNL USA Structures "+str(ident)
        occupancy=str(t.get("OCC_CLS") or "").lower()
        use={"residential":"residential","commercial":"commercial","industrial":"industrial","education":"school","government":"civic"}.get(occupancy)
        details={"_housingRecord":reference}
        try:height=float(t.get("HEIGHT") or 0)
        except (TypeError,ValueError):height=0
        if 2.1<height<450:details.update(height=str(round(height,2)),_structureHeight=True)
        if hits:
            if len(hits)==1 and hits[0][1]>.68:
                i=hits[0][0];k,tags,q=result[i]
                if tags.get("height") or tags.get("building:levels"):
                    details.pop("height",None);details.pop("_structureHeight",None)
                if use and tags.get("building")=="yes" and not any(tags.get(k) for k in ("building:use","shop","amenity","office","historic","tourism")):
                    details["building:use"]=use
                result[i]=(k,{**tags,**details},q)
            continue
        if roads.intersection(p).area>p.area*.035 or water.intersection(p).area>p.area*.03:continue
        candidates.append((int(ident),orient(p,1),{**details,"building":use or "yes"}))
    new=STRtree([p for _,p,_ in candidates]);accepted=set()
    for i,(ident,p,details) in enumerate(candidates):
        if any(int(j) in accepted and p.intersection(new.geometries[j]).area>min(p.area,new.geometries[j].area)*.06
               for j in new.query(p)):continue
        accepted.add(i)
        tags={**details,"_osm":"usa-structures/"+str(ident)}
        result.append((str(-10**13-ident),tags,p))
    return result
