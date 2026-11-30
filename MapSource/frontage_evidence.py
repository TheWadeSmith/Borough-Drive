"""Bind dated observations to a footprint and to the *visible named street* on that footprint."""
import gzip
import json
import math
import re
from collections import defaultdict
from functools import lru_cache
from pathlib import Path
from shapely.geometry import LineString,Point
from shapely.strtree import STRtree

DATA=Path(__file__).with_name("FacadeEvidence")
STREET={"street":"st","avenue":"ave","road":"rd","north":"n","south":"s","east":"e","west":"w","lane":"ln"}
def street_key(name):
    return " ".join(STREET.get(s,s) for s in re.findall(r"[a-z0-9]+",name.lower()))

@lru_cache(maxsize=8)
def catalog(path):
    return json.loads(path.read_text(encoding="utf8"))

class FrontageIndex:
    def __init__(self,origin,scale,buildings,roads,places,city,source,extent):
        self.records=defaultdict(list)
        self.photos={(r["way"],street_key(r["street"])):r for r in catalog(DATA/"shop-covers.json")}
        photographed={way for way,_ in self.photos}
        for key,_,_ in buildings:
            if key in photographed:self.records[key]=[]
        self.roads=roads
        self.streets=STRtree([r[2] for r in roads])
        self.solids=STRtree([b[2] for b in buildings])
        self.local=-79<origin[0]<-74 and 37.8<origin[1]<40.7
        numbers=defaultdict(list)
        from district_inventories import load
        discovered,self.coverage=load(origin,extent,scale)
        boundaries={}
        datasets=[]
        for data,geom in discovered:
            datasets.append(data)
            boundaries[data["source"]]=geom
        for filename in ("frederick.json",):
            data=catalog(DATA/filename)
            west,south,east,north=data["bounds"]
            if not west<=origin[0]<=east or not south<=origin[1]<=north:continue
            datasets.append(data)
        for data in datasets:
            for row in data["rows"]:
                row=dict(row,source=row.get("source",data["source"]),date=row.get("date",str(data["year"])))
                nums=row["numbers"]
                if max(nums)-min(nums)>80:continue
                for n in range(min(nums),max(nums)+1,2 if min(nums)%2==max(nums)%2 else 1):
                    numbers[n,street_key(row["street"])].append(row)
        if not numbers:return
        matches=defaultdict(dict)
        self.by_key={row[0]:row for row in buildings}
        def remember(key,number,street):
            for n in re.findall(r"\d+",number):
                for row in numbers.get((int(n),street_key(street)),()):
                    if row.get("feature") and row["feature"]!="way/"+key:continue
                    matches[(row["source"],row["street"],tuple(row["numbers"]))][key]=row
        for key,t,p in buildings:
            remember(key,t.get("addr:housenumber",""),t.get("addr:street",""))
        def point_address(x,z,number,street):
            pt=Point(x,z)
            ids=[i for i in self.solids.query(pt,predicate="dwithin",distance=.5)
                 if buildings[i][1].get("building") not in ("roof","shed","garage")]
            if len(ids)==1:remember(buildings[ids[0]][0],number,street)
        for place in places:
            m=re.match(r"^(\d+(?:-\d+)?)\s+(.+)$",place.get("address",""))
            if m:point_address(place["x"],place["z"],*m.groups())
        path=source/(city+"-addresses.json.gz")
        if path.exists():
            for _,n,st,x,z in json.loads(gzip.decompress(path.read_bytes()))["records"]:
                point_address((x-origin[0])*scale[0],(z-origin[1])*scale[1],str(n),st)
        # A historical range covering several modern polygons cannot safely assign a
        # whole-building bay count to each. Keep the material as neighbourhood evidence.
        for owners in matches.values():
            for key,row in owners.items():
                # The same street and number can recur outside a listed district.
                if row["source"] in boundaries:
                    _,tags,poly=self.by_key[key]
                    at=poly.representative_point()
                    if not boundaries[row["source"]].covers(Point(origin[0]+at.x/scale[0],origin[1]+at.y/scale[1])):continue
                    year=re.search(r"(?:18|19|20)\d{2}",tags.get("start_date",""))
                    if year and row["date"][:4].isdigit() and int(year[0])>int(row["date"][:4]):continue
                if len(owners)>1:
                    row=dict(row,facts={k:v for k,v in row["facts"].items() if k=="material"},scope="shared historic range")
                self.records[key].append(row)
        from property_surveys import enrich
        enrich(self,origin,scale,extent,street_key)
    def facing(self,edge):
        a,b=edge;length=math.dist(a,b)
        line=LineString(edge);mid=line.interpolate(.5,normalized=True)
        nx,nz=(b[1]-a[1])/length,(a[0]-b[0])/length
        options=[]
        for i in self.streets.query(mid,predicate="dwithin",distance=31):
            _,tags,road,_,_=self.roads[i]
            name=tags.get("name","")
            if not name:continue
            pt=road.interpolate(road.project(mid));distance=mid.distance(pt)
            cosine=((pt.x-mid.x)*nx+(pt.y-mid.y)*nz)/max(distance,.01)
            if cosine<.68:continue
            ray=LineString([(mid.x+nx*.38,mid.y+nz*.38),pt.coords[0]])
            if len(self.solids.query(ray,predicate="intersects")):continue
            options.append((distance/cosine,name))
        return min(options)[1] if options else ""
    def select(self,key,edges):
        by_street=defaultdict(list)
        for edge,(front,party) in edges.items():
            if front and not party and math.dist(*edge)>=3.5:
                by_street[street_key(self.facing(edge))].append(edge)
        result={}
        for street,faces in by_street.items():
            rows=[r for r in self.records.get(key,()) if street_key(r["street"])==street]
            if any(r.get("feature") for r in rows):rows=[r for r in rows if r.get("feature")]
            photo=self.photos.get((key,street))
            if photo:
                base=rows[0] if len(rows)==1 else photo
                facts={**base["facts"],**photo["facts"],"finishReference":photo["source"],"finishDate":photo["date"]}
                rows=[dict(base,facts=facts)]
            if len(rows)!=1:continue
            # Do not repeat an entire surveyed elevation on short offsets/returns.
            edge=max(faces,key=lambda e:math.dist(*e))
            result[edge]=rows[0]
        return result

