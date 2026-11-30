"""Join the Dutch BAG / AHN CityJSON survey to retained local footprints."""
import gzip
import json
import math
import numpy as np
import shapely
from shapely.geometry import Point
from shapely.ops import nearest_points
from urllib.parse import urlencode, urlparse, urljoin
from urllib.request import Request, urlopen
from shapely.geometry import Polygon
from shapely.strtree import STRtree

ENDPOINT = "https://api.3dbag.nl/collections/pand/items"
CREDIT = "© 3DBAG by tudelft3d and 3DGI. https://docs.3dbag.nl/en/copyright/ (CC BY 4.0 https://creativecommons.org/licenses/by/4.0/). Footprints projected and LiDAR roof elevations reduced to local ground."

def rd(lon,lat):
    # Dutch national grid (RD New) approximation about Amersfoort.
    p=(lat-52.15517440)*.36
    q=(lon-5.38720621)*.36
    return (155000+190094.945*q-11832.228*p*q-114.221*p*p*q-32.391*q**3-.705*p-2.340*p**3*q-.608*p*q**3-.008*q*q+.148*p*p*q**3,
            463000+309056.544*p+3638.893*q*q+73.077*p*p-157.984*p*q*q+59.788*p**3+.433*q-6.439*p*p*q*q-.032*p*q+.092*q**4-.054*p*q**4)

def acquire(directory,bounds):
    west,south,east,north=map(float,bounds.split(","))
    corners=[rd(x,y) for x in (west,east) for y in (south,north)]
    xs,ys=zip(*corners)
    first=ENDPOINT+"?"+urlencode(dict(bbox=",".join(str(round(v)) for v in (min(xs)-2,min(ys)-2,max(xs)+2,max(ys)+2)),limit=50))
    path=directory/"dutch-survey.json.gz"
    if path.exists():
        prior=json.loads(gzip.decompress(path.read_bytes()))
        if prior.get("url")==first and prior.get("schema")==2:return
    rows=[]
    url=first
    try:
        for _ in range(40):
            with urlopen(Request(url,headers={"User-Agent":"Borough Drive geographic data"}),timeout=12) as reply:
                raw=reply.read(20000001)
            if len(raw)>20000000:raise ValueError("CityJSON page exceeds size budget")
            page=json.loads(raw)
            transform=page["metadata"]["transform"]
            for item in page["features"]:
                pts=item["vertices"]
                for key,obj in item["CityObjects"].items():
                    if obj["type"]!="Building":continue
                    attr=obj["attributes"]
                    if attr.get("eindgeldigheid") or attr.get("status")!="Pand in gebruik":continue
                    survey=attr.get("b3_pw_datum") or 0
                    if not survey or (attr.get("oorspronkelijkbouwjaar") or 0)>survey or attr.get("b3_pw_onvoldoende"):continue
                    ground=attr.get("b3_h_maaiveld")
                    peak=attr.get("b3_h_dak_max")
                    if ground is None or peak is None or not 2<=peak-ground<=350:continue
                    roofs=[]
                    for child in obj.get("children",[]):
                        for lod in item["CityObjects"].get(child,{}).get("geometry",[]):
                            if str(lod.get("lod"))!="2.2" or lod.get("type")!="Solid":continue
                            semantic=lod.get("semantics",{})
                            for shell,ids in zip(lod["boundaries"],semantic.get("values",[])):
                                for rings,index in zip(shell,ids):
                                    if index is None or semantic["surfaces"][index]["type"]!="RoofSurface":continue
                                    roofs.append([[[round(pts[i][d]*transform["scale"][d]+transform["translate"][d]-(ground if d==2 else 0),3) for d in range(3)] for i in ring] for ring in rings])
                    for geom in obj.get("geometry",[]):
                        if str(geom.get("lod"))!="0" or geom["type"]!="MultiSurface":continue
                        for shell in geom["boundaries"]:
                            rings=[[[round(pts[i][d]*transform["scale"][d]+transform["translate"][d],3) for d in (0,1)] for i in ring] for ring in shell]
                            rows.append(dict(id=key,rings=rings,facets=roofs,height=round(peak-ground,2),roof=attr.get("b3_dak_type"),survey=survey,record=attr.get("begingeldigheid")))
            nxt=next((v["href"] for v in page.get("links",[]) if v.get("rel")=="next"),None)
            if not nxt:break
            url=urljoin(ENDPOINT,nxt)
            if urlparse(url).netloc!="api.3dbag.nl" or urlparse(url).scheme!="https":break
    except (OSError,ValueError,KeyError,TypeError) as exc:
        print("Dutch CityJSON coverage incomplete:",exc,flush=True)
    if rows:path.write_bytes(gzip.compress(json.dumps(dict(schema=2,url=first,credit=CREDIT,records=rows),separators=(",",":")).encode(),mtime=0))


class Survey:
    def __init__(self,source,origin,scale):
        self.shapes=[];self.rows=[]
        path=source/"dutch-survey.json.gz"
        if path.is_file():
            ox,oy=rd(*origin)
            east=rd(origin[0]+1/scale[0],origin[1])
            north=rd(origin[0],origin[1]+1/scale[1])
            a,b=east[0]-ox,north[0]-ox
            c,d=east[1]-oy,north[1]-oy
            det=a*d-b*c
            def local(pt):
                x,y=pt[0]-ox,pt[1]-oy
                return ((d*x-b*y)/det,(a*y-c*x)/det)
            self.local=local
            for row in json.loads(gzip.decompress(path.read_bytes()))["records"]:
                rings=[[local(p) for p in ring] for ring in row["rings"]]
                poly=Polygon(rings[0],rings[1:])
                if poly.is_valid and poly.area>2:self.rows.append(row);self.shapes.append(poly)
        self.index=STRtree(self.shapes)
    def match(self,p):
        hits=[]
        for i in self.index.query(p):
            shape=self.shapes[i]
            overlap=shape.intersection(p).area/max(shape.area,p.area)
            if overlap>.72:hits.append((overlap,i))
        hits.sort(reverse=True)
        if hits and (len(hits)==1 or hits[0][0]-hits[1][0]>.15):return self.rows[hits[0][1]]
