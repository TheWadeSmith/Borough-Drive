"""Coordinate-scoped open surveys. All feature geometry is converted to local metres."""
import gzip
import hashlib
import io
import itertools
import json
import math
import re
import zipfile
from datetime import date
from pathlib import Path
from urllib.parse import urlencode, urlsplit
from urllib.request import Request, urlopen
from xml.etree import ElementTree as ET
from shapely.geometry import Point, Polygon
from shapely.strtree import STRtree
from area_downloads import cache_entry, cached, save_cache, fetch

CATALOG="https://api.plateauview.mlit.go.jp/datacatalog/plateau-datasets"
EXITS="d_b39d3a0871985372d7e1637193335da5"
LTA="https://data.gov.sg/datasets/"+EXITS+"/view"
def data(url,limit=16000000):
    path=cache_entry(url);hit=cached(path,14)
    if hit:return hit[0]
    raw=fetch(url,limit,18,lambda _:None)
    save_cache(path,raw,{"url":url,"retrieved":date.today().isoformat()})
    return raw

class SurveyZip(io.RawIOBase):
    """A bounded seekable HTTP reader for a municipal CityGML ZIP or ZIP64."""
    def __init__(self,url):
        with urlopen(Request(url,headers={"Range":"bytes=0-0","User-Agent":"BoroughDrive"}),timeout=16) as rep:
            if rep.status!=206:raise ValueError("Municipal archive does not support byte ranges")
            self.url=rep.geturl();self.size=int(rep.headers["Content-Range"].split("/")[-1])
        self.at=0;self.spent=0;self.buffer=b"";self.buffer_at=0
    def seekable(self):return True
    def tell(self):return self.at
    def seek(self,n,whence=0):
        self.at=(0 if whence==0 else self.at if whence==1 else self.size)+n
        if self.at<0:raise OSError("negative archive offset")
        return self.at
    def read(self,n=-1):
        end=self.size if n<0 else min(self.size,self.at+n)
        if self.at>=end:return b""
        if self.buffer_at<=self.at and end<=self.buffer_at+len(self.buffer):
            start=self.at;self.at=end;return self.buffer[start-self.buffer_at:end-self.buffer_at]
        count=end-self.at
        if count>32000000 or self.spent+count>90000000:raise ValueError("Municipal survey download budget")
        target=self.url;key=cache_entry(target+f"#bytes={self.at}-{end-1}");hit=cached(key,45)
        if hit:raw=hit[0]
        else:
            req=Request(target,headers={"Range":f"bytes={self.at}-{end-1}","User-Agent":"BoroughDrive"})
            with urlopen(req,timeout=22) as rep:
                if rep.status!=206 or not rep.headers.get("Content-Range","").startswith(f"bytes {self.at}-{end-1}/"):raise ValueError("Inconsistent archive byte range")
                raw=rep.read(count+1)
            save_cache(key,raw,{"url":target.split("?")[0],"offset":self.at})
        if len(raw)!=count:raise ValueError("Incomplete archive range")
        self.at=end;self.spent+=count;return raw

def meshcode(lat,lon):
    a=int(lat*1.5);b=int(lon)-100
    y=(lat*1.5-a)*8;x=(lon-int(lon))*8
    return f"{a:02}{b:02}{int(y)}{int(x)}{int((y%1)*10)}{int((x%1)*10)}"

def survey_model(stream,origin,scale,view,year,records):
    lon,lat=origin;sx,sz=scale
    def rings(el):
        if el is None:return []
        result=[]
        for line in el.findall(".//{*}exterior//{*}posList"):
            xyz=list(map(float,line.text.split()))
            if len(xyz)%3 or len(xyz)<12:continue
            ring=[((x-lon)*sx,(y-lat)*sz,z) for y,x,z in zip(xyz[0::3],xyz[1::3],xyz[2::3])]
            result.append(ring)
        return result
    for _,el in ET.iterparse(stream,events=("end",)):
        if not el.tag.endswith("}Building"):continue
        base=rings(el.find("{*}lod0FootPrint")) or rings(el.find(".//{*}GroundSurface"))
        solid=rings(el.find("{*}lod1Solid"))
        if not base and solid:base=[min(solid,key=lambda p:sum(z for x,y,z in p)/len(p))]
        if base:
            shell=max((Polygon([(x,y) for x,y,z in p]) for p in base),key=lambda p:p.area)
            if shell.is_valid and shell.area>6 and view.intersects(shell):
                h=el.findtext("{*}measuredHeight");levels=el.findtext("{*}storeysAboveGround");basez=min(z for p in base for x,y,z in p)
                top=max((z for p in solid for x,y,z in p),default=basez)
                roof=[[(round(x,3),round(y,3),round(z-basez,3)) for x,y,z in ring] for surface in el.findall(".//{*}RoofSurface") for ring in rings(surface)]
                records.append(dict(id=next((v for k,v in el.attrib.items() if k.endswith("}id")),""),ring=list(shell.exterior.coords),height=float(h) if h else top-basez,levels=levels,name=el.findtext("{*}name") or "",year=year,roof=roof))
        el.clear()

def acquire(source,origin,scale,view):
    lon,lat=origin;records=[];exits=[];sources=[];heritage=[]
    target=source/"world-surveys.json.gz"
    area_key=cache_entry("local-world-surveys-v4:"+repr((origin,scale,view.bounds)))
    hit=cached(area_key,7)
    if hit:
        try:
            obj=json.loads(gzip.decompress(hit[0]))
            target.write_bytes(hit[0])
            return obj["buildings"],obj["entrances"],obj["sources"]
        except (OSError,ValueError,KeyError):pass
    if 122<lon<155 and 24<lat<47:
        try:
            codes=set()
            for p in [view.centroid, *(Point(pt) for pt in list(view.exterior.coords)[:-1])]:
                url="https://mreversegeocoder.gsi.go.jp/reverse-geocoder/LonLatToAddress?"+urlencode(dict(lat=round(lat+p.y/scale[1],6),lon=round(lon+p.x/scale[0],6)))
                codes.add(json.loads(data(url))["results"]["muniCd"])
            rows=json.loads(data(CATALOG))["citygml"]
            for code in sorted(codes):
                options=[v for v in rows if v["city_code"]==code and "bldg" in v["feature_types"]]
                if not options:continue
                row=max(options,key=lambda v:str(v["year"]));reader=SurveyZip(row["url"])
                xmin,ymin,xmax,ymax=view.bounds
                mesh={meshcode(lat+y/scale[1],lon+x/scale[0]) for x in [*range(math.floor(xmin),math.ceil(xmax),350),xmax] for y in [*range(math.floor(ymin),math.ceil(ymax),350),ymax]}
                with zipfile.ZipFile(reader) as archive:
                    files=[f for f in archive.infolist() if "/bldg/" in "/"+f.filename and f.filename.endswith(".gml") and Path(f.filename).name[:8] in mesh]
                    for f in files:
                        if f.file_size<=400000000:
                            reader.seek(f.header_offset);reader.buffer=b"";reader.buffer_at=f.header_offset
                            reader.buffer=reader.read(min(reader.size-f.header_offset,f.compress_size+65536))
                            with archive.open(f) as stream:survey_model(stream,origin,scale,view,row["year"],records)
                sources.append(dict(provider="MLIT Project PLATEAU",url=row["url"],year=row["year"],terms="PLATEAU open data, CC BY 4.0",resolution="CityGML exterior polygons and measured heights",tiles=len(files),records=len(records),licenseUrl="https://www.mlit.go.jp/plateau/site-policy/"))
        except Exception as exc:sources.append(dict(provider="MLIT Project PLATEAU",error=str(exc)[:220],url=CATALOG))
    if 103.58<lon<104.09 and 1.14<lat<1.49:
        try:
            meta=json.loads(data("https://api-production.data.gov.sg/v2/public/api/datasets/"+EXITS+"/metadata"))["data"]
            key=cache_entry(LTA+"#"+meta["lastUpdatedAt"]);hit=cached(key,45)
            if hit:raw=hit[0]
            else:
                url=json.loads(fetch("https://api-open.data.gov.sg/v1/public/api/datasets/"+EXITS+"/poll-download",100000,12,lambda _:None))["data"]["url"]
                raw=fetch(url,3000000,15,lambda _:None);save_cache(key,raw,{"provider":LTA})
            for item in json.loads(raw)["features"]:
                g=item["geometry"];pt=g["coordinates"];pt=pt[0] if g["type"]=="MultiPoint" else pt
                x,y=((pt[0]-lon)*scale[0],(pt[1]-lat)*scale[1]);t=item["properties"]
                if view.covers(Point(x,y)):exits.append(dict(point=[x,y],name=t["STATION_NA"],ref=str(t["EXIT_CODE"]),id=str(t["OBJECTID"]),date=meta["lastUpdatedAt"][:10]))
            sources.append(dict(provider="Land Transport Authority",url=LTA,date=meta["lastUpdatedAt"][:10],resolution="individual entrance point",terms="Singapore Open Data Licence v1.0",records=len(exits)))
        except Exception as exc:sources.append(dict(provider="Land Transport Authority",error=str(exc)[:220],url=LTA))
        from heritage_footprints import acquire as conserved, PAGE
        try:
            heritage,credit=conserved(origin,scale,view)
            sources.append(credit)
        except Exception as exc:sources.append(dict(provider="Urban Redevelopment Authority",url=PAGE,error=str(exc)[:220]))
    (source/"world-surveys.json.gz").write_bytes(gzip.compress(json.dumps(dict(sources=sources,buildings=records,entrances=exits,conserved=heritage),ensure_ascii=False).encode()))
    if sources and all("error" not in s for s in sources):
        save_cache(area_key,target.read_bytes(),{"name":"Local municipal surveys","retrieved":date.today().isoformat()})
    return records,exits,sources

def join_buildings(buildings,records,road,water,view):
    if not records:return buildings
    # CityGML code lists use 9999 for unknown. Apply at consumption too so
    # previously cached survey tiles are safe to reuse.
    def usable_levels(rec):
        try:levels=int(rec["levels"])
        except (ValueError,TypeError):return False
        h=rec["height"]
        return 1<=levels<=220 and (not 2<h<900 or 1.8<=h/levels<=10)
    existing=STRtree([b[2] for b in buildings])
    polys=[Polygon(r["ring"]) for r in records];index=STRtree(polys);used=set();out=[]
    for j,(k,t,p) in enumerate(buildings):
        options=[]
        for i in index.query(p,predicate="intersects"):
            g=polys[i];area=p.intersection(g).area
            if area/max(g.area,p.area)>.65:options.append((area/p.union(g).area,int(i)))
        if options:
            score,i=max(options);rec=records[i];used.add(i)
            t={**t,"_plateau":rec["id"],"_surveyYear":str(rec["year"])}
            if 2<rec["height"]<900 and not t.get("height"):t["height"]=str(rec["height"]);t["_plateauHeight"]="yes"
            surveyed=polys[i]
            if score>.74 and view.covers(surveyed) and not any(a!=j for a in existing.query(p.buffer(.15).union(surveyed),predicate="intersects")) and not road.intersects(surveyed) and not water.intersects(surveyed):
                p=surveyed;t["_plateauFootprint"]="yes"
            if usable_levels(rec):t.setdefault("building:levels",rec["levels"])
            if rec["name"] and not t.get("name"):t["name"]=rec["name"]
        out.append((k,t,p))
    for i,(p,rec) in enumerate(zip(polys,records)):
        if not view.covers(p) or i in used or len(existing.query(p.buffer(-.15),predicate="intersects")) or p.intersection(road).area>p.area*.08 or water.intersection(p).area>p.area*.15:continue
        t={"building":"yes","_plateau":rec["id"],"_surveyYear":str(rec["year"])}
        if 2<rec["height"]<900:t["height"]=str(rec["height"]);t["_plateauHeight"]="yes"
        if usable_levels(rec):t["building:levels"]=rec["levels"]
        if rec["name"]:t["name"]=rec["name"]
        ident=int.from_bytes(hashlib.blake2b(rec["id"].encode(),digest_size=6).digest(),"big")
        out.append((str(-3*10**17-ident),t,p))
    return out


