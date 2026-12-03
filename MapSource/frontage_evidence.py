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
# County address points and mapped road names can use different ordinal spellings.
ORDINAL_NUMBERS = {
    "first": "1st", "second": "2nd", "third": "3rd", "fourth": "4th", "fifth": "5th",
    "sixth": "6th", "seventh": "7th", "eighth": "8th", "ninth": "9th", "tenth": "10th",
    "eleventh": "11th", "twelfth": "12th", "thirteenth": "13th", "fourteenth": "14th",
    "fifteenth": "15th", "sixteenth": "16th", "seventeenth": "17th", "eighteenth": "18th",
    "nineteenth": "19th", "twentieth": "20th",
}
DIRECTIONS = frozenset(("n", "s", "e", "w", "ne", "nw", "se", "sw"))


def street_key(name):
    words = [STREET.get(s, s) for s in re.findall(r"[a-z0-9]+", name.lower())]
    start = 1 if words and words[0] in DIRECTIONS else 0
    end = len(words) - 1 if words and words[-1] in DIRECTIONS else len(words)
    if end - start == 2 and words[start + 1] in ("st", "ave", "rd", "ln"):
        words[start] = ORDINAL_NUMBERS.get(words[start], words[start])
    return " ".join(words)


@lru_cache(maxsize=8)
def catalog(path):
    return json.loads(path.read_text(encoding="utf8"))

class FrontageIndex:
    def __init__(self,origin,scale,buildings,roads,places,city,source,extent):
        self.records=defaultdict(list)
        self.opening_surveys={(entry["feature"] if "feature" in entry else entry["way"]):entry
                              for entry in catalog(DATA/"street-openings.json")}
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
        self.address_streets=defaultdict(set)
        self.address_identities=defaultdict(set)
        matches=defaultdict(dict)
        self.by_key={row[0]:row for row in buildings}
        def remember(key,number,street):
            for n in re.findall(r"\d+",number):
                for row in numbers.get((int(n),street_key(street)),()):
                    if row.get("feature") and row["feature"]!="way/"+key:continue
                    matches[(row["source"],row["street"],tuple(row["numbers"]))][key]=row
        for key,t,p in buildings:
            remember(key,t.get("addr:housenumber",""),t.get("addr:street",""))
        def historical_candidates(ids):
            return [i for i in ids if buildings[i][1].get("building") not in ("roof","shed","garage")]

        if numbers:
            for place in places:
                m=re.match(r"^(\d+(?:-\d+)?)\s+(.+)$",place.get("address",""))
                if m:
                    ids=historical_candidates(self.solids.query(Point(place["x"],place["z"]),
                                                                  predicate="dwithin",distance=.5))
                    if len(ids)==1:remember(buildings[ids[0]][0],*m.groups())
        path=source/(city+"-addresses.json.gz")
        if path.exists():
            for _,n,st,x,z in json.loads(gzip.decompress(path.read_bytes()))["records"]:
                pt=Point((x-origin[0])*scale[0],(z-origin[1])*scale[1])
                ids=self.solids.query(pt,predicate="dwithin",distance=.5)
                if numbers:
                    historic_ids=historical_candidates(ids)
                    if len(historic_ids)==1:remember(buildings[historic_ids[0]][0],str(n),st)
                if n and st:
                    close=[i for i in ids if self.solids.geometries[i].distance(pt)<=.40]
                    if len(close)==1:
                        key=buildings[close[0]][0]
                        street=street_key(st)
                        self.address_streets[key].add(street)
                        self.address_identities[key].add((str(n).strip().casefold(),street))
        if not numbers:return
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
    def addressed_row_front(self,key,tags,polygon,edges):
        """Find one address-backed street entrance on a narrow attached footprint."""
        streets=self.address_streets.get(key,set())
        if tags.get("addr:housenumber") and tags.get("addr:street"):
            streets=streets | {street_key(tags["addr:street"])}
        if len(streets)!=1 or not 35<=polygon.area<=245:
            return None
        boundary=polygon.boundary
        if not any(not neighbor.equals(polygon) and
                   boundary.intersection(neighbor.boundary.buffer(.18)).length>4.8
                   for index in self.solids.query(polygon,predicate="dwithin",distance=.20)
                   for neighbor in (self.solids.geometries[index],)):
            return None
        choices=[edge for edge,status in edges.items() if status==(True,False)
                 and 3.6<=math.dist(*edge)<=8.5
                 and street_key(self.facing(edge)) in streets]
        return choices[0] if len(choices)==1 else None

    def documented_opening_face(self,key,tags,edges,*,feature=None):
        evidence=self.opening_surveys.get(feature) or self.opening_surveys.get(key)
        if evidence is None:
            return None
        street=street_key(evidence["street"])
        addresses=self.address_streets.get(key,set())
        if tags.get("addr:street"):
            addresses=addresses | {street_key(tags["addr:street"])}
        if street not in addresses:
            return None
        matches=[]
        nx,nz=evidence["normal"]
        for edge,status in edges.items():
            a,b=edge
            span=math.dist(*edge)
            if status!=(True,False) or abs(span-evidence["span"])>.40:
                continue
            if ((b[1]-a[1])*nx+(a[0]-b[0])*nz)/span<.94:
                continue
            if street_key(self.facing(edge))==street:
                matches.append(edge)
        return (matches[0],evidence) if len(matches)==1 else None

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

