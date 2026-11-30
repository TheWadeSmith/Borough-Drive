"""Cape Cod Commission 2025 planimetric outlines and selected street-tree points."""
import gzip
import json
from collections import defaultdict
from concurrent.futures import ThreadPoolExecutor
from shapely.geometry import box,shape,mapping
from shapely import make_valid,union_all
from massachusetts_landscape import request,local_features
from area_progress import activity

BASE="https://gis-services.capecodcommission.org/arcgis/rest/services/Planimetrics/Planimetrics2025/MapServer"
LAYERS={2:"SURFTYPE",7:"SURFTYPE",11:"SURFUSE,SURFTYPE",13:"HEIGHT,GENUS,SPECIES",20:"VegetationType"}

def filename(layer):return f"cape-plan-{layer}.geojson.gz"

def acquire(source,bounds):
    extent=box(*map(float,bounds.split(",")))
    if not extent.intersects(box(-70.72,41.47,-69.89,42.10)):return
    for layer,fields in LAYERS.items():
        path=source/filename(layer);url=f"{BASE}/{layer}"
        try:
            if path.is_file():
                with gzip.open(path,"rt",encoding="utf8") as f:
                    if json.load(f).get("bounds")==bounds:continue
                path.unlink()
            ids=sorted(request(url,where="1=1",geometry=bounds,inSR=4326,geometryType="esriGeometryEnvelope",
                spatialRel="esriSpatialRelIntersects",returnIdsOnly="true",f="json").get("objectIds") or [])
            def fetch(batch):
                data=request(url,objectIds=",".join(map(str,batch)),outFields="OBJECTID,"+fields,returnGeometry="true",
                    returnZ="false",returnM="false",outSR=4326,maxAllowableOffset=.000001,geometryPrecision=7,f="geojson")
                rows=data["features"]
                if data.get("exceededTransferLimit") or len(rows)!=len(batch):raise ValueError("Incomplete survey page")
                out=[]
                for row in rows:
                    if not row.get("geometry"):continue
                    g=shape(row["geometry"])
                    if not g.is_valid:g=make_valid(g)
                    g=g.intersection(extent)
                    if g.geom_type in ("Polygon","MultiPolygon","Point") and not g.is_empty:
                        row["geometry"]=mapping(g);out.append(row)
                return out
            rows=[]
            with ThreadPoolExecutor(max_workers=3) as pool:
                for page in pool.map(fetch,[ids[i:i+100] for i in range(0,len(ids),100)]):rows.extend(page)
            doc=dict(type="FeatureCollection",service=url,bounds=bounds,features=rows,
                     credit="Cape Cod Commission, spring 2025 planimetric update")
            temp=path.with_suffix(".tmp");temp.write_bytes(gzip.compress(json.dumps(doc,separators=(",",":")).encode(),mtime=0));temp.replace(path)
            activity(f"Read {len(rows)} Cape Cod survey features (layer {layer})")
        except (ValueError,KeyError,OSError) as error:
            activity(f"Cape Cod survey layer {layer} unavailable: {error}")

class Survey:
    def __init__(self,source,origin,scale,view):
        groups=defaultdict(list);self.trees=[];self.canopy=[];self.counts=defaultdict(int)
        for layer in LAYERS:
            for a,g in local_features(source,filename(layer),origin,scale,view):
                surface=a.get("SURFTYPE") or "Unknown"
                if layer==13:
                    if g.geom_type=="Point":self.trees.append((g,a))
                    continue
                if g.area<.015:continue
                kind=""
                if layer==2 and surface in ("Lawn","Sports Turf"):kind="Lawn"
                if layer==2 and surface=="Shrub":kind="Shrub bed"
                if layer==20 and a.get("VegetationType")=="Grassland":kind="Lawn"
                if layer==20 and a.get("VegetationType")=="Canopy":self.canopy.append(g)
                if layer==7:kind="Sidewalk"
                if layer==11:kind=a.get("SURFUSE") or ""
                if kind not in ("Lawn","Shrub bed","Driveway","Sidewalk","Walking Path","Bike Path","Golf Cart Path","Parking Lot","Street","Bridge or Overpass"):continue
                groups[kind,surface if kind!="Lawn" else ""].append(g);self.counts[kind]+=1
        self.surfaces={k:union_all(items,grid_size=.025) for k,items in groups.items()}
        def merged(names):return union_all([g for (k,_),g in self.surfaces.items() if k in names],grid_size=.025)
        self.shrub_beds=merged({"Shrub bed"})
        self.lawn=merged({"Lawn"});self.streets=merged({"Street","Bridge or Overpass"})
        self.sidewalks=merged({"Sidewalk"});self.paths=merged({"Walking Path","Bike Path","Golf Cart Path"})
        self.hard=merged({"Driveway","Sidewalk","Walking Path","Bike Path","Golf Cart Path","Parking Lot"})
        self.counts=dict(self.counts)

