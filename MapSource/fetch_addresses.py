"""Refresh public street-address coordinates for the two local OSM extracts."""
import gzip
import json
import math
from pathlib import Path
from urllib.parse import urlencode
from urllib.request import Request, urlopen

ROOT=Path(__file__).resolve().parent
SOURCES={
    "frederick":("https://fcgis.frederickcountymd.gov/server_pub/rest/services/Basemap/Addresses/MapServer/0",
                 -77.4109832,39.414176,600,480,"NUM_FULL,ST_FULL"),
    "manhattan":("https://services6.arcgis.com/yG5s3afENB5iO9fj/arcgis/rest/services/AddressPoint_view/FeatureServer/0",
                 -74.01055,40.70535,310,200,"HOUSE_NUMBER,HOUSE_NUMBER_SUFFIX,FULL_STREET_NAME,ADDRESS_STATUS"),
}
for city,(source,lon,lat,hx,hz,fields) in SOURCES.items():
    dx=(hx+67)/(111320*math.cos(math.radians(lat)))
    dz=(hz+63)/111070
    params=dict(f="json",where="1=1",geometry=f"{lon-dx},{lat-dz},{lon+dx},{lat+dz}",
                inSR=4326,outSR=4326,geometryType="esriGeometryEnvelope",spatialRel="esriSpatialRelIntersects",
                outFields="OBJECTID,"+fields,orderByFields="OBJECTID",returnGeometry="true",resultRecordCount=500)
    records=[];offset=0
    while True:
        url=source+"/query?"+urlencode(dict(params,resultOffset=offset))
        with urlopen(Request(url,headers={"User-Agent":"BoroughDrive-map-baker/1.6"}),timeout=30) as response:data=json.load(response)
        features=data["features"]
        for f in features:
            a=f["attributes"];g=f.get("geometry")
            if not g:continue
            if city=="frederick":number=a["NUM_FULL"];street=a["ST_FULL"]
            else:
                if str(a.get("ADDRESS_STATUS","")).lower() in ("retired","inactive","deleted"):continue
                number=str(a["HOUSE_NUMBER"] or "")+str(a["HOUSE_NUMBER_SUFFIX"] or "");street=a["FULL_STREET_NAME"]
            if number and street:
                records.append([a["OBJECTID"],str(number).strip(),street.title().strip(),round(g["x"],7),round(g["y"],7)])
        if not data.get("exceededTransferLimit") or not features:break
        offset+=len(features)
    with gzip.open(ROOT/(city+"-addresses.json.gz"),"wt",encoding="utf8") as f:
        json.dump(dict(source=source,records=records),f,separators=(",",":"))
    print(city,len(records))
