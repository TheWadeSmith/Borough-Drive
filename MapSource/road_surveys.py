"""Fetch official roadbed geometry or pavement widths for the footprint, when available."""
import gzip
import json
import re
from urllib.parse import urlencode
from urllib.request import Request,urlopen

from shapely import affinity, make_valid
from shapely.geometry import shape
from shapely.strtree import STRtree


def fetch(directory,slug,bounds):
    west,south,east,north=map(float,bounds.split(","))
    lon=(west+east)/2;lat=(south+north)/2
    if -74.26<lon<-73.70 and 40.49<lat<40.92:
        base="https://data.cityofnewyork.us/resource/i36f-5ih7.geojson"
        ring=f"{west} {south},{east} {south},{east} {north},{west} {north},{west} {south}"
        params={"$where":f"intersects(the_geom, 'POLYGON (({ring}))')","$limit":5000}
        kind="NYC planimetric roadbed"
    elif -77.55<lon<-77.30 and 39.32<lat<39.50:
        base="https://spires.cityoffrederick.com/arcgis/rest/services/Sidewalks/MapServer/3/query"
        params=dict(f="geojson",geometry=bounds,geometryType="esriGeometryEnvelope",inSR=4326,outSR=4326,
                    where="PAVE_WIDTH > 0",outFields="OBJECTID,ST_FULL,PAVE_WIDTH",returnGeometry="true")
        kind="Frederick pavement inventory"
    else:return
    url=base+"?"+urlencode(params)
    path=directory/(slug+"-road-survey.json.gz")
    try:
        if path.exists() and json.loads(gzip.decompress(path.read_bytes()))["url"]==url:return
        with urlopen(Request(url,headers={"User-Agent":"Borough Drive road geometry"}),timeout=22) as response:
            features=json.load(response)["features"]
        path.write_bytes(gzip.compress(json.dumps(dict(url=url,source=kind,features=features),separators=(",",":")).encode(),mtime=0))
    except (OSError,ValueError,KeyError) as exc:
        print("Municipal road survey unavailable; using mapped roads:",exc,flush=True)


def street_name(name):
    words={"north":"n","south":"s","east":"e","west":"w","street":"st","avenue":"ave","road":"rd",
           "drive":"dr","place":"pl","court":"ct","lane":"ln","boulevard":"blvd"}
    return " ".join(words.get(w,w) for w in re.findall(r"[a-z0-9]+",name.lower()))


class Survey:
    def __init__(self,path,origin,scale,view):
        self.polygons=[];self.widths=[];lines=[]
        data=json.loads(gzip.decompress(path.read_bytes())) if path.exists() else {}
        for f in data.get("features",[]):
            geom=f.get("geometry")
            if not geom:continue
            p=shape(geom)
            p=affinity.scale(affinity.translate(p,-origin[0],-origin[1]),*scale,origin=(0,0))
            p=make_valid(p).intersection(view)
            if p.is_empty:continue
            if p.geom_type in ("Polygon","MultiPolygon"):self.polygons.append(p)
            elif p.geom_type in ("LineString","MultiLineString"):
                t=f["properties"];w=float(t.get("PAVE_WIDTH") or 0)*.3048
                if 1.5<w<45:lines.append(p);self.widths.append((street_name(t["ST_FULL"]),w))
        self.lines=STRtree(lines)

    def width(self,t,line):
        name=street_name(t.get("name",""))
        if not name:return None
        probes=[line.interpolate(f,normalized=True) for f in (.2,.5,.8)]
        choices=[]
        for i in self.lines.query(probes[1],predicate="dwithin",distance=5):
            if self.widths[i][0]!=name:continue
            ds=[self.lines.geometries[i].distance(p) for p in probes]
            if max(ds)<6:choices.append((sum(ds),self.widths[i][1]))
        return min(choices)[1] if choices else None

