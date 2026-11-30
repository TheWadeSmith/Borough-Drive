"""Public parking and fuel evidence. Cache source responses and keep address checks local."""
from datetime import datetime, timezone
import json
from urllib.parse import urlencode
from shapely import affinity
from shapely.geometry import shape
from area_downloads import fetch, cache_entry, cached, save_cache

CAM="https://raw.githubusercontent.com/cambridgegis/cambridgegis_data/main/"
COUNTY="https://services1.arcgis.com/kOChldNuKsox8qZD/arcgis/rest/services/Montgomery_County_Parcels/FeatureServer/6"
TANK="https://services1.arcgis.com/Nifc7wlHaBPig3Q3/arcgis/rest/services/Active_Storage_Tanks/FeatureServer/0"
def response(url):
    entry=cache_entry(url);hit=cached(entry,14)
    if hit:return json.loads(hit[0])
    raw=fetch(url,24000000,12,lambda _:None);obj=json.loads(raw)
    if obj.get("error"):raise ValueError(str(obj["error"])[:160])
    save_cache(entry,raw,{"url":url,"retrieved":datetime.now(timezone.utc).date().isoformat()})
    return obj

def collect(origin,scale,view):
    lon,lat=origin; sx,sz=scale
    bounds=view.bounds;box=[lon+bounds[0]/sx,lat+bounds[1]/sz,lon+bounds[2]/sx,lat+bounds[3]/sz]
    collection={k:[] for k in ("public","lots","meters","access","parcels","stations","sources")}
    def read(key,url,fields=None):
        try:
            date=None
            if fields:
                meta=response(url+"?f=json")
                stamp=meta.get("editingInfo",{}).get("dataLastEditDate")
                if stamp:date=datetime.fromtimestamp(stamp/1000,timezone.utc).date().isoformat()
                query=url+"/query?"+urlencode(dict(f="geojson",geometry=",".join(map(str,box)),geometryType="esriGeometryEnvelope",spatialRel="esriSpatialRelIntersects",inSR=4326,outSR=4326,outFields=fields,returnGeometry="true"))
            else:query=url
            for item in response(query)["features"]:
                geom=shape(item["geometry"])
                if geom.is_empty:continue
                l,b,r,t=geom.bounds
                if r<box[0] or l>box[2] or t<box[1] or b>box[3]:continue
                local=affinity.scale(affinity.translate(geom,-lon,-lat),sx,sz,origin=(0,0))
                if local.is_valid:collection[key].append((local,item["properties"]))
            collection["sources"].append(dict(layer=key,url=url,date=date,records=len(collection[key])))
        except Exception as ex:collection["sources"].append(dict(layer=key,url=url,error=str(ex)[:150]))
    if -71.17<lon<-71.06 and 42.34<lat<42.41:
        for k,tail in (("public","Traffic/Municipal_Parking_Lots/TRAFFIC_MunicipalParkingLots"),("lots","Basemap/Parking_Lots/BASEMAP_ParkingLots"),("meters","Traffic/Metered_Parking_Spaces/TRAFFIC_MeteredParkingSpaces"),("access","Traffic/Public_Handicap_Parking_Spaces/TRAFFIC_PublicHandicapParkingSpaces")):
            read(k,CAM+tail+".geojson")
    if -75.76<lon<-75 and 39.97<lat<40.47:
        read("parcels",COUNTY,"TAXPIN,LAND_USE")
    if -80.53<lon<-74.67 and 39.71<lat<42.52:read("stations",TANK,"FACILITY_I,FACILITY_N,FACILITY_A")
    return collection
