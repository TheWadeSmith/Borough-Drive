"""Register NYC tax-lot building attributes and named park boundaries to the street map."""
import gzip
import json
from urllib.parse import urlencode
from urllib.request import Request, urlopen

from shapely import affinity, make_valid
from shapely.geometry import Point, shape
from shapely.strtree import STRtree

PLUTO="https://data.cityofnewyork.us/resource/64uk-42ks.json"
PARKS="https://data.cityofnewyork.us/resource/enfh-gkve.json"


def acquire(directory, slug, bounds):
    west,south,east,north=map(float,bounds.split(","))
    if not (-74.26<(west+east)/2<-73.70 and 40.49<(south+north)/2<40.92):return
    ring=f"{west} {south},{east} {south},{east} {north},{west} {north},{west} {south}"
    for suffix,url,fields,where in (
        ("street-trees","https://data.cityofnewyork.us/resource/uvpi-gqnh.json","tree_id,created_at,tree_dbh,spc_latin,latitude,longitude",
         f"latitude between {south} and {north} AND longitude between {west} and {east} AND status='Alive'"),
        ("parcels",PLUTO,"address,bbl,bldgclass,numfloors,yearbuilt,retailarea,latitude,longitude",
         f"latitude between {south} and {north} AND longitude between {west} and {east}"),
        ("parks",PARKS,"gispropnum,signname,typecategory,multipolygon",
         f"intersects(multipolygon,'POLYGON (({ring}))') AND retired=false")):
        source=url+"?"+urlencode({"$select":fields,"$where":where,"$limit":20000})
        path=directory/(slug+"-"+suffix+".json.gz")
        try:
            if path.exists() and json.loads(gzip.decompress(path.read_bytes()))["url"]==source:continue
            with urlopen(Request(source,headers={"User-Agent":"Borough Drive geographic data"}),timeout=18) as reply:rows=json.load(reply)
            path.write_bytes(gzip.compress(json.dumps(dict(url=source,rows=rows),separators=(",",":")).encode(),mtime=0))
        except (OSError,ValueError) as error:print(f"Optional {suffix} unavailable: {error}",flush=True)


class CitySurvey:
    def __init__(self,directory,slug,origin,scale,bounds):
        def rows(name):
            path=directory/(slug+"-"+name+".json.gz")
            return json.loads(gzip.decompress(path.read_bytes()))["rows"] if path.exists() else []
        self.canopy=[]
        from area_catalog import local_features
        import math
        for geom,row in local_features(directory,"canopy",origin,scale):
            for crown in getattr(geom,"geoms",[geom]):
                if crown.geom_type!="Polygon" or crown.area<2 or not bounds.intersects(crown):continue
                width=min(17,2*math.sqrt(crown.area/math.pi))
                if width<2:continue
                pt=crown.representative_point()
                if bounds.covers(pt):self.canopy.append((pt.x,pt.y,width,str(row.get("polyid") or row["objectid"])))
        self.trees=[]
        for row in rows("street-trees"):
            pt=Point((float(row["longitude"])-origin[0])*scale[0],(float(row["latitude"])-origin[1])*scale[1])
            if bounds.covers(pt):self.trees.append((pt,row))
        phl=directory/"phl-assessments.json.gz"
        self.assessments=json.loads(gzip.decompress(phl.read_bytes())) if phl.exists() else []
        self.assessment_points=STRtree([Point((r["lon"]-origin[0])*scale[0],(r["lat"]-origin[1])*scale[1]) for r in self.assessments])
        self.lots=rows("parcels")
        self.points=STRtree([Point((float(row["longitude"])-origin[0])*scale[0],(float(row["latitude"])-origin[1])*scale[1]) for row in self.lots])
        self.parks=[]
        for row in rows("parks"):
            poly=shape(row["multipolygon"])
            local=affinity.scale(affinity.translate(poly,-origin[0],-origin[1]),*scale,origin=(0,0))
            clipped=make_valid(local).intersection(bounds)
            if clipped.area>4:self.parks.append((row,clipped))

    def assessment(self,poly):
        matches=[self.assessments[i] for i in self.assessment_points.query(poly,predicate="covers")]
        facts={(r["building_code_description"],r["building_code_description_new"],r["number_stories"]) for r in matches}
        if len(facts)!=1:return {}
        r=matches[0]
        codes=" ".join(str(r.get(k) or "").upper() for k in ("building_code_description_new","building_code_description"))
        kind=""
        if "MIXED-COM" in codes or "STORE" in codes or "RETAIL" in codes:kind="retail"
        elif "ROW " in codes:kind="terrace"
        elif any(s in codes for s in ("APARTMENT","APTS","APT ","RES CONDO")):kind="apartments"
        elif any(s in codes for s in ("WAREHOUSE","WHSE","IND SHOP","INDUSTRIAL")):kind="warehouse"
        elif "OFFICE" in codes or "BANK/" in codes:kind="office"
        elif any(s in codes for s in ("RELIGIOUS","WORSHIP","LIBRARY","CULTURAL FACIL","MUNICIPAL")):kind="civic"
        elif "DET " in codes or "SEMI" in codes:kind="house"
        return dict(use=kind,storeys=r["number_stories"],construction=r["building_code_description"],yearBuilt=r["year_built"],parcel=r["parcel_number"],source="Philadelphia Office of Property Assessment")

    def parcel(self,poly):
        indices=self.points.query(poly,predicate="covers")
        # One tax-lot point per building is an unambiguous match. Large multi-building
        # lots are not assigned to their neighbours on the basis of proximity.
        return self.lots[indices[0]] if len(indices)==1 else {}
