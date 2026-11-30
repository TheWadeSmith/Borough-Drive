"""MassGIS land cover and address street centerlines for Massachusetts location packs."""
import gzip
import json
import math
import re
from urllib.parse import urlencode
from urllib.request import Request, urlopen

from shapely import affinity, make_valid
from shapely.geometry import shape
from shapely.ops import unary_union
from shapely.strtree import STRtree

from area_progress import activity

COVER_SERVICE = "https://arcgisserver.digital.mass.gov/arcgisserver/rest/services/AGOL/LandCoverLandUse2016/FeatureServer/0"
ROAD_SERVICE = "https://services1.arcgis.com/hGdibHYSPO59RG1h/arcgis/rest/services/MassGIS_Roads_Hosted_Feature_Layer/FeatureServer/0"
PARCEL_SERVICE = "https://services1.arcgis.com/hGdibHYSPO59RG1h/arcgis/rest/services/Massachusetts_Property_Tax_Parcels/FeatureServer/0"
PARCEL_FILE = "mass-residential-assessments.geojson.gz"
COVER_FILE = "mass-land-cover.geojson.gz"
ROAD_FILE = "mass-street-names.geojson.gz"
FOREST = {"Deciduous Forest", "Evergreen Forest", "Mixed Forest", "Palustrine Forested Wetland", "Estuarine Forested Wetland"}
SCRUB = {"Scrub/Shrub", "Palustrine Scrub/Shrub Wetland", "Estuarine Scrub/Shrub Wetland"}
GRASS = {"Grassland", "Pasture/Hay"}
BARE = {"Bare Land", "Unconsolidated Shore"}

def request(service, **params):
    url = service + "/query?" + urlencode(params)
    with urlopen(Request(url,headers={"User-Agent":"Borough Drive location builder"}),timeout=25) as result:
        data = json.load(result)
    if "error" in data:
        raise ValueError(data["error"].get("message","GIS service error"))
    return data

def acquire(source, bounds):
    west,south,east,north = map(float,bounds.split(","))
    if east < -73.52 or west > -69.90 or north < 41.22 or south > 42.89:
        return
    for service,field,filename,label in (
        (COVER_SERVICE,"COVERNAME",COVER_FILE,"Massachusetts land cover"),
        (ROAD_SERVICE,"ST_NAME_STD",ROAD_FILE,"Massachusetts street names"),
        (PARCEL_SERVICE,"LOC_ID,SITE_ADDR,USE_CODE,STYLE,STORIES",PARCEL_FILE,"MassGIS residential assessments")):
        path=source/filename
        try:
            if path.exists():
                with gzip.open(path,"rt",encoding="utf8") as f: cached=json.load(f)
                if cached.get("bounds")==bounds and cached.get("service")==service:continue
            activity("Reading "+label)
            query=dict(geometry=bounds,geometryType="esriGeometryEnvelope",inSR=4326,spatialRel="esriSpatialRelIntersects",where="1=1")
            if service==PARCEL_SERVICE:query["where"]="USE_CODE LIKE '101%'"
            ids=sorted(request(service,**query,returnIdsOnly="true",f="json").get("objectIds") or [])
            features=[]
            for first in range(0,len(ids),160):
                batch=ids[first:first+160]
                page=request(service,objectIds=",".join(map(str,batch)),outFields=field,returnGeometry="true",outSR=4326,
                             maxAllowableOffset=.000005,geometryPrecision=7,f="geojson")
                if page.get("exceededTransferLimit") or len(page["features"])!=len(batch):
                    raise ValueError("incomplete feature response")
                features.extend(page["features"])
            document=dict(type="FeatureCollection",service=service,bounds=bounds,features=features)
            path.write_bytes(gzip.compress(json.dumps(document,separators=(",",":")).encode(),mtime=0))
            activity(f"Read {len(features):,} {label} features")
        except (OSError,ValueError,KeyError) as error:
            activity(f"{label} unavailable ({type(error).__name__}); using the other map sources")

def local_features(source, filename, origin, scale, view):
    path=source/filename
    if not path.exists():return
    with gzip.open(path,"rt",encoding="utf8") as f: document=json.load(f)
    for item in document["features"]:
        if not item.get("geometry"):continue
        geom=shape(item["geometry"])
        geom=affinity.affine_transform(geom,[scale[0],0,0,scale[1],-origin[0]*scale[0],-origin[1]*scale[1]])
        if not geom.is_valid:geom=make_valid(geom)
        geom=geom.intersection(view)
        if not geom.is_empty:yield item["properties"],geom

def residential_assessments(buildings, source, origin, scale, view):
    """A single-family parcel describes its primary dwelling, not every shed on the lot."""
    footprints=STRtree([p for _,_,p in buildings])
    result=list(buildings)
    assignments={}
    def address_parts(text):
        return re.findall(r"[a-z0-9]+",text.lower().split(",")[0])
    for fields,parcel in local_features(source,PARCEL_FILE,origin,scale,view):
        if not str(fields.get("USE_CODE","")).startswith("101"):continue
        assessed=address_parts(fields.get("SITE_ADDR") or "")
        candidates=[];matched=[]
        for idx in footprints.query(parcel,predicate="intersects"):
            _,tags,p=buildings[idx]
            if tags.get("building") not in ("yes","house","residential","detached","semidetached_house"):continue
            if any(tags.get(k) for k in ("shop","office","amenity","tourism","historic")):continue
            if tags.get("building:use") not in (None,"residential","house","detached"):continue
            if p.area<45 or not parcel.covers(p.representative_point()) or parcel.intersection(p).area<p.area*.92:continue
            number=tags.get("addr:housenumber","")
            if number and (not assessed or number.lower()!=assessed[0]):continue
            candidates.append(int(idx))
            if number and tags.get("addr:street") and [number.lower(),*address_parts(tags["addr:street"])]==assessed:matched.append(int(idx))
        eligible=matched or candidates
        if len(eligible)==1:assignments.setdefault(eligible[0],[]).append(fields)
    for idx,records in assignments.items():
        if len(records)!=1:continue
        fields=records[0];key,t,p=buildings[idx]
        result[idx]=(key,{**t,"building:use":t.get("building:use","house"),
            "_assessorParcel":fields["LOC_ID"],"_assessorStyle":fields.get("STYLE") or "",
            "_assessorStoreys":fields.get("STORIES") or ""},p)
    return result


class Landscape:
    def __init__(self,source,origin,scale,view):
        types={}
        for fields,p in local_features(source,COVER_FILE,origin,scale,view):
            if p.area>.5:types.setdefault(fields["COVERNAME"],[]).append(p)
        def merge(labels):
            return unary_union([p for label in labels for p in types.get(label,())]).simplify(.55,preserve_topology=True)
        self.forest=merge(FOREST)
        self.evergreen=merge({"Evergreen Forest"})
        self.scrub=merge(SCRUB)
        self.open_space=merge({"Developed Open Space"})
        self.grass=merge(GRASS)
        self.bare=merge(BARE)
        self.hard=merge({"Impervious"})
        self.wet=merge({"Water","Palustrine Aquatic Bed","Estuarine Aquatic Bed"})
        self.available=bool(types)

class StreetNames:
    def __init__(self,source,origin,scale,view):
        lines=[];self.names=[]
        for fields,geom in local_features(source,ROAD_FILE,origin,scale,view):
            name=(fields.get("ST_NAME_STD") or "").strip()
            if not name or name.upper() in {"UNNAMED","UNKNOWN","PRIVATE WAY"}:continue
            for part in getattr(geom,"geoms",[geom]):
                if part.geom_type=="LineString" and part.length>=4:
                    lines.append(part);self.names.append(name)
        self.lines=lines
        self.index=STRtree(lines)
    def match(self,line):
        if line.length<8 or not self.lines:return None
        # Require one name to follow the way at four separated locations, including its heading.
        shared=None
        for fraction in (.15,.38,.62,.85):
            d=fraction*line.length;p=line.interpolate(d)
            def tangent(ls,dist):
                a=ls.interpolate(max(0,dist-2));b=ls.interpolate(min(ls.length,dist+2))
                x,z=b.x-a.x,b.y-a.y;length=math.hypot(x,z)
                return (x/length,z/length) if length else (0,0)
            ax,az=tangent(line,d);names=set()
            for i in self.index.query(p,predicate="dwithin",distance=6):
                other=self.lines[i];bx,bz=tangent(other,other.project(p))
                if abs(ax*bx+az*bz)>.9:names.add(self.names[i])
            shared=names if shared is None else shared&names
            if not shared:return None
        return next(iter(shared)) if len(shared)==1 else None

def official_label(name,existing):
    if existing:
        if name==existing.upper():return existing
        letters=[c for c in existing if c.isalnum()]
        if "".join(letters).upper()!="".join(c for c in name if c.isalnum()):return existing
        casing=iter(letters)
        return "".join(next(casing) if c.isalnum() else c for c in name)
    return " ".join(s if s in {"US","MA","NE","NW","SE","SW"} or s[:1].isdigit()
                    else re.sub(r"'S\b","'s",s.title()) for s in name.split())

def road_label(tags):
    return (tags.get("name") or tags.get("official_name") or tags.get("ref") or
            {"driveway":"Unnamed driveway","parking_aisle":"Parking aisle","alley":"Unnamed alley"}.get(tags.get("service")) or
            ("Unnamed service road" if tags.get("highway")=="service" else "Unnamed road"))
