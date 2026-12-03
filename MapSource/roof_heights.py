"""Register municipal roof heights to OSM footprints by area of intersection."""
import gzip
import json
import math
from pathlib import Path
from urllib.parse import urlencode, urlsplit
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
        self.shapes=[];self.values=[];self.record_ids=[];self.measurement_ids=[];self.matches=0
        source=directory/(city+"-roofs.geojson.gz")
        if source.exists():
            from shapely import affinity
            survey=json.loads(gzip.decompress(source.read_bytes()))
            provider=urlsplit(survey.get("source","")).hostname
            for f in survey["features"]:
                tags=f["properties"];h=float(tags.get("height_roof") or tags.get("Height") or 0)*.3048
                if not 2.5<h<490:continue
                poly=affinity.scale(affinity.translate(shape(f["geometry"]),-origin[0],-origin[1]),scale[0],scale[1],origin=(0,0))
                if poly.is_valid and poly.area>9:
                    self.shapes.append(poly)
                    self.values.append(h)
                    self.record_ids.append(tags.get("Bldg_ID"))
                    stable_id=None
                    if provider=="fcgis.frederickcountymd.gov" and tags.get("Bldg_ID"):
                        stable_id="frederick-county-md/"+str(tags["Bldg_ID"])
                    elif provider=="data.cityofnewyork.us" and tags.get("bin"):
                        stable_id="nyc-bin/"+str(tags["bin"])
                    self.measurement_ids.append(stable_id)
        self.tree=STRtree(self.shapes)
    def get(self,p):
        hit=self.match(p)
        return hit[0] if hit else None

    def match(self,p,*,count=True,include_overlap=False):
        score=.55;best=None
        for index in self.tree.query(p):
            area=self.shapes[index].intersection(p).area
            overlap=area/(p.area+self.shapes[index].area-area)
            if overlap>score:best=index;score=overlap
        if best is None:return None
        if count:self.matches+=1
        hit=(self.values[best],self.record_ids[best])
        return (*hit,score,self.measurement_ids[best]) if include_overlap else hit


def measured_training_height(municipal_hit, classified_samples):
    """Only overlapping municipal surveys and interior, classified roof returns are labels."""
    county=municipal_hit[0] if municipal_hit and municipal_hit[2]>=.80 and municipal_hit[3] else None
    lidar=None
    if classified_samples is not None and len(classified_samples)>=24:
        import numpy as np
        low,upper,high=np.percentile(classified_samples[:,2],(10,85,95))
        if high-low<=12:
            lidar=float(upper)
    if county is not None:
        if lidar is not None and abs(county-lidar)>max(2.,county*.15):return None
        return county,"municipal",municipal_hit[3]
    return (lidar,"lidar",None) if lidar is not None else None


def fallback_options(building, style_city):
    if building=="bungalow":return (3.6,4.4,5.2)
    if building in ("house","detached","semidetached_house","terrace"):return (5.6,6.8,7.8,8.6)
    if building in ("industrial","warehouse","retail","supermarket"):return (5.5,7,8.5)
    return (13.2,16.4,20,23,27) if style_city=="manhattan" else (7,8.5,10,11.5,14)

if __name__=="__main__":
    import sys
    fetch(sys.argv[1])

