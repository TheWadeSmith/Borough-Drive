"""Register municipal roof heights to OSM footprints by area of intersection."""
import gzip
import json
import math
from pathlib import Path
from urllib.parse import urlencode
from urllib.request import Request, urlopen

from shapely.geometry import shape
from shapely.ops import transform
from shapely.strtree import STRtree

HERE=Path(__file__).resolve().parent
NYC="https://data.cityofnewyork.us/resource/5zhs-2jue.geojson"
COUNTY="https://fcgis.frederickcountymd.gov/server_pub/rest/services/Basemap/BuildingFootprints/MapServer/1/query"

def fetch(city):
    if city=="manhattan":
        url=NYC+"?"+urlencode({"$where":"intersects(the_geom, 'POLYGON ((-74.017 40.702,-74.004 40.702,-74.004 40.7095,-74.017 40.7095,-74.017 40.702))')","$select":"the_geom,bin,height_roof,construction_year","$limit":5000})
    else:
        url=COUNTY+"?"+urlencode(dict(where="1=1",geometry="-77.4193,39.4088,-77.4029,39.4195",inSR=4326,geometryType="esriGeometryEnvelope",spatialRel="esriSpatialRelIntersects",outFields="Bldg_ID,Height,NumberOfStories",returnGeometry="true",outSR=4326,f="geojson",resultRecordCount=1000,orderByFields="OBJECTID"))
    with urlopen(Request(url,headers={"User-Agent":"Borough Drive map baker"}),timeout=60) as response:
        data=json.load(response)
    features=list(data["features"])
    while data.get("exceededTransferLimit"):
        with urlopen(url+"&resultOffset="+str(len(features)),timeout=60) as response:data=json.load(response)
        if not data.get("features"):break
        features.extend(data["features"])
    with gzip.open(HERE/(city+"-roofs.geojson.gz"),"wt",encoding="utf8") as f:
        json.dump(dict(source=url,features=features),f,separators=(",",":"))
    print(city,len(features),features[0]["properties"])

class Heights:
    def __init__(self,city,origin,scale,directory=HERE):
        self.shapes=[];self.values=[];self.record_ids=[];self.matches=0
        source=directory/(city+"-roofs.geojson.gz")
        if source.exists():
            from shapely import affinity
            for f in json.loads(gzip.decompress(source.read_bytes()))["features"]:
                tags=f["properties"];h=float(tags.get("height_roof") or tags.get("Height") or 0)*.3048
                if not 2.5<h<490:continue
                poly=affinity.scale(affinity.translate(shape(f["geometry"]),-origin[0],-origin[1]),scale[0],scale[1],origin=(0,0))
                if poly.is_valid and poly.area>9:
                    self.shapes.append(poly)
                    self.values.append(h)
                    self.record_ids.append(tags.get("Bldg_ID"))
        self.tree=STRtree(self.shapes)
    def get(self,p):
        hit=self.match(p)
        return hit[0] if hit else None

    def match(self,p,*,count=True):
        score=.55;best=None
        for index in self.tree.query(p):
            area=self.shapes[index].intersection(p).area
            overlap=area/(p.area+self.shapes[index].area-area)
            if overlap>score:best=(self.values[index],self.record_ids[index]);score=overlap
        if count:self.matches+=best is not None
        return best

if __name__=="__main__":
    import sys
    fetch(sys.argv[1])

