"""Discover georeferenced, individually authored exteriors for a player-selected place."""
from datetime import date
import time
import json
import math
import re
from shutil import copyfile
import unicodedata
from pathlib import Path
from urllib.error import HTTPError
from urllib.parse import quote, urlencode
from urllib.request import Request, urlopen
import xml.etree.ElementTree as ET
from zipfile import ZipFile, ZIP_DEFLATED

import numpy as np
from shapely.geometry import MultiPoint, Point, Polygon, box
from shapely.ops import polygonize, unary_union
from shapely.geometry import LineString
from area_progress import activity
from area_downloads import cache_entry, cached, save_cache
from scenery_exterior import convert, safe_name

TILES="https://flightgear.sourceforge.net/scenery/Objects/"
DATABASE="https://scenery.flightgear.org/api/models"
OSM="https://api.openstreetmap.org/api/0.6/map?"
ERRORS=(OSError, ValueError, KeyError, IndexError, TypeError, ET.ParseError, OverflowError)
GENERIC={"tower","church","statue","museum","bridge","cathedral","stadium","monument","building","castle","lighthouse","gate","hotel","hospital","airport","terminal","water tower"}


_deadline = None


def fetch(url, limit=6000000, *, current_only=False):
    entry=None if current_only else cache_entry("landmark-v1:"+url)
    saved=cached(entry,30) if entry else None
    if saved is not None:
        if len(saved[0])>limit:raise ValueError("asset exceeds supported size")
        return saved[0]
    remaining=_deadline-time.monotonic() if _deadline else 6
    try:
        if remaining<=0:raise TimeoutError("landmark service time budget reached")
        request=Request(url,headers={"User-Agent":"Borough Drive geographic landmark builder/1.0"})
        with urlopen(request,timeout=min(6,remaining)) as response:
            raw=response.read(limit+1)
    except OSError:
        prior=cached(entry,3650) if entry else None
        if prior and len(prior[0])<=limit:return prior[0]
        raise
    if len(raw)>limit:
        raise ValueError("asset exceeds supported size")
    if entry:save_cache(entry,raw,{"url":url})
    return raw


def tile_urls(bounds):
    west,south,east,north=bounds
    def directory(x,y):
        return f"{'w' if x<0 else 'e'}{abs(x):03}{'s' if y<0 else 'n'}{abs(y):02}"
    for j in range(math.floor(south*8),math.floor(north*8)+1):
        lat=j/8
        span=next(v for threshold,v in [(76,1),(62,.5),(22,.25),(0,.125)] if abs(lat+.0625)>=threshold)
        for i in range(math.floor(west/span),math.floor(east/span)+1):
            lon=((i*span+180)%360)-180
            x,y=math.floor(lon),math.floor(lat)
            index=((x+180)<<14)+((y+90)<<6)+((j%8)<<3)+int((lon-x)/span)
            yield TILES+directory(x//10*10,y//10*10)+"/"+directory(x,y)+"/"+str(index)+".stg"


def normal(text):
    text=unicodedata.normalize("NFKD",text.casefold())
    return "".join(c for c in text if c.isalnum() and not unicodedata.combining(c))


def features(xml):
    nodes={e.get("id"):(float(e.get("lon")),float(e.get("lat"))) for e in xml.iterfind("node")}
    ways={e.get("id"):[nodes[n.get("ref")] for n in e.findall("nd") if n.get("ref") in nodes] for e in xml.iterfind("way")}
    result=[]
    for e in xml:
        t={n.get("k"):n.get("v") for n in e.findall("tag")}
        if not t.get("name") or not any(k in t for k in ("building","historic","tourism","heritage","bridge","man_made","amenity","leisure","wikidata","memorial","artwork_type")):
            continue
        if t.get("military") or t.get("landuse")=="military":continue
        ring=None
        if e.tag=="node": point=Point(nodes[e.get("id")])
        elif e.tag=="way":
            coords=ways[e.get("id")]
            if len(coords)<2:continue
            if len(coords)>3 and coords[0]==coords[-1]:ring=Polygon(coords).buffer(0)
            point=LineString(coords).centroid if ring is None else ring.centroid
        elif e.tag=="relation":
            lines=[LineString(ways[m.get("ref")]) for m in e.findall("member") if m.get("role") in ("outer","") and m.get("type")=="way" and len(ways.get(m.get("ref"),[]))>=2]
            polys=list(polygonize(lines))
            if not polys:continue
            ring=max(polys,key=lambda p:p.area);point=ring.centroid
        else:continue
        if point.is_empty:continue
        aliases=set()
        for key,v in t.items():
            if key in ("name","alt_name","official_name","short_name","loc_name") or key.startswith("name:"):
                aliases.update(normal(a) for a in v.split(";") if len(normal(a))>=4 and a.casefold() not in GENERIC)
        if aliases:result.append((t,aliases,point,ring,e.tag+"/"+e.get("id")))
    return result


def match(rows,names,lon,lat,sx):
    keys=[normal(name) for name in names]
    ranked=[]
    for row in rows:
        tags,aliases,p,ring,identity=row
        dx=(p.x-lon)*sx;dz=(p.y-lat)*111070;distance=math.hypot(dx,dz)
        if distance>160 and (ring is None or not ring.covers(Point(lon,lat))):continue
        best=0
        for alias in aliases:
            for key in keys:
                if alias==key:best=max(best,3)
                elif len(alias)>=6 and alias in key:best=max(best,2)
                elif len(key)>=6 and key in alias and len(key)>=len(alias)*.65:best=max(best,1)
        if best:ranked.append(((best,ring is not None,-distance),row))
    return max(ranked,key=lambda a:a[0])[1] if ranked else None


def enrich_refs(tags):
    refs=[tags[k] for k in ("heritage:website","website","contact:website","image") if tags.get(k)]
    commons=tags.get("wikimedia_commons")
    if commons:refs.append("https://commons.wikimedia.org/wiki/"+quote(commons.replace(" ","_"),safe=":"))
    lang,_,article=tags.get("wikipedia","").partition(":")
    if article and re.fullmatch(r"[a-z-]{2,16}",lang):
        refs.append("https://"+lang+".wikipedia.org/wiki/"+quote(article.replace(" ","_")))
    height=None
    value=tags.get("height","")
    m=re.fullmatch(r"([0-9]+(?:\.[0-9]+)?)\s*(m|ft)?",value)
    if m:height=float(m[1])*(.3048 if m[2]=="ft" else 1)
    if tags.get("wikidata") and re.fullmatch(r"Q\d+",tags["wikidata"]):
        q=tags["wikidata"];refs.append("https://www.wikidata.org/wiki/"+q)
        try:
            claims=json.loads(fetch("https://www.wikidata.org/wiki/Special:EntityData/"+q+".json",4000000))["entities"][q]["claims"]
            for key in ("P856","P18","P2048"):
                for claim in claims.get(key,[])[:3]:
                    snak=claim["mainsnak"]
                    if claim.get("rank")=="deprecated" or "datavalue" not in snak:continue
                    v=snak["datavalue"]["value"]
                    if key=="P18":refs.append("https://commons.wikimedia.org/wiki/File:"+quote(v.replace(" ","_")))
                    if key=="P856":refs.append(v)
                    if key=="P2048" and height is None and v["unit"].endswith("/Q11573"):height=float(v["amount"])
        except ERRORS:
            pass
    return list(dict.fromkeys(refs)),height


def _closed_franchise(tags):
    states=("abandoned","disused","demolished","razed","construction")
    if (tags.get("closed")=="yes" or tags.get("opening_hours","").strip().casefold() in ("closed","off")
            or tags.get("building:condition") in (*states,"ruins")
            or tags.get("building") in (*states,"ruins")
            or any(tags.get(state)=="yes" or any(
                tags.get(f"{state}:{key}") not in (None,"","no") for key in ("amenity","building","shop"))
                for state in states)
            or tags.get("access") in ("no","private","permit","employees")):
        return True
    # A partial date is past only after its entire month or year has elapsed.
    end=tags.get("end_date","")
    if not re.fullmatch(r"[0-9]{4}(?:-[0-9]{2}){0,2}",end):
        return False
    try:
        date.fromisoformat({4:end+"-01-01",7:end+"-01"}.get(len(end),end))
    except ValueError:
        return False
    today=date.today().isoformat()
    return end<today[:len(end)] if len(end)<10 else end<=today


def _municipal_franchise_row(site,detail_bounds,detail_ids,issues):
    point=Point(site["longitude"],site["latitude"])
    identity=site["identity"]
    if detail_bounds.covers(point) or identity in detail_ids or not re.fullmatch(r"way/[0-9]+",identity):
        return None
    url="https://api.openstreetmap.org/api/0.6/"+identity+"/full"
    try:
        # A cached active branch cannot establish that a missing or deleted way is still in use.
        xml=ET.fromstring(fetch(url,262144,current_only=True))
        exact=xml.findall(f"way[@id='{identity[4:]}']")
        nodes={node.get("id") for node in xml.iterfind("node")}
        if len(exact)!=1 or exact[0].get("visible")=="false" or any(
                node.get("ref") not in nodes for node in exact[0].iterfind("nd")):
            raise ValueError("Exact OSM building outline is unavailable or incomplete")
        return next((row for row in features(xml) if row[4]==identity),None)
    except ERRORS as exc:
        issues.append(dict(feature=identity,source=url,issue=str(exc)[:180]))
        return None


def franchise_sites(features, area, directory, *, municipal_lookup=None):
    """Load reviewed, branch-specific exteriors only while the mapped owner and outline agree."""
    assets = Path(__file__).with_name("Landmarks")
    records = []
    for site in json.loads((assets / "franchise-sites.json").read_text(encoding="utf8")):
        if not area.covers(Point(site["longitude"], site["latitude"])):
            continue
        row = next((row for row in features if row[4] == site["identity"]), None)
        if row is None and municipal_lookup is not None:
            row = municipal_lookup(site)
        if row is None:
            continue
        tags, _, _, footprint, _ = row
        if (tags.get("brand:wikidata") != site["brandWikidata"] or tags.get("amenity") != site["amenity"]
                or tags.get("building") in (None, "no", "roof") or _closed_franchise(tags)
                or footprint is None or footprint.is_empty):
            continue
        reference = Polygon(site["sourceFootprint"])
        if reference.intersection(footprint).area < .985 * reference.union(footprint).area:
            continue
        filename = site["id"] + ".npz"
        copyfile(assets / filename, directory / filename)
        records.append(site)
    return records


def acquire(source,c,xml,municipality=None,*,detail_bounds=None):
    global _deadline
    _deadline=time.monotonic()+90
    directory=source/"DiscoveredLandmarks";directory.mkdir(exist_ok=True)
    (directory/"catalog.json").write_text("[]","utf8")
    origin=(c["longitude"],c["latitude"]);sx=111320*math.cos(math.radians(origin[1]));sz=111070
    hw,hd=c["width"]/2,c["depth"]/2
    core_bounds=box(origin[0]-hw/sx,origin[1]-hd/sz,origin[0]+hw/sx,origin[1]+hd/sz)
    area=municipality[1] if municipality else core_bounds
    west,south,east,north=area.bounds
    urls=list(tile_urls((west-3500/sx,south-3500/sz,east+3500/sx,north+3500/sz)))
    core=features(xml)
    installed=json.loads((Path(__file__).with_name("Landmarks")/"catalog.json").read_text("utf8"))
    entries=[];issues=[];records=[]
    municipal_lookup=None
    if municipality:
        detailed=box(*detail_bounds) if detail_bounds is not None else core_bounds
        detailed_ids={"way/"+way.get("id") for way in xml.iterfind("way") if way.get("id")}
        def municipal_lookup(site):
            return _municipal_franchise_row(site,detailed,detailed_ids,issues)
    franchises=franchise_sites(core,area,directory,municipal_lookup=municipal_lookup)
    assigned={r["identity"] for r in installed+franchises}
    for url in urls[:60]:
        try:raw=fetch(url,1200000)
        except HTTPError as exc:
            if exc.code!=404:issues.append({"source":url,"issue":str(exc)})
            continue
        except ERRORS as exc:issues.append({"source":url,"issue":str(exc)});continue
        for line in raw.decode("utf8","replace").splitlines():
            parts=line.split()
            if len(parts)<6 or parts[0]!="OBJECT_STATIC":continue
            try:
                name=safe_name(parts[1]);lon,lat,elev,hdg=map(float,parts[2:6])
                if not all(map(math.isfinite,(lon,lat,elev,hdg))) or any(abs(float(v))>.05 for v in parts[6:8]):continue
            except ValueError:continue
            if Path(name).suffix.lower() not in (".ac",".xml"):continue
            p=Point(lon,lat);near=area.covers(p)
            edge=area.boundary.interpolate(area.boundary.project(p))
            dist=0 if near else math.hypot((lon-edge.x)*sx,(lat-edge.y)*sz)
            if dist<=3500:entries.append((dist,math.hypot((lon-origin[0])*sx,(lat-origin[1])*sz),url,name,lon,lat,elev,hdg,line))
    if len(urls)>60:issues.append({"issue":"tile budget reached","total":len(urls)})
    candidates=sorted(set(entries))
    if len(candidates)>32:issues.append({"issue":"placement review budget reached","total":len(candidates)})
    archive_path=directory/"sources.zip"
    with ZipFile(archive_path,"w",ZIP_DEFLATED,compresslevel=3) as archive:
        for dist,_,tile,name,lon,lat,elev,heading,line in candidates[:32]:
            stem=Path(name).stem
            # An installed surveyed exterior always wins over its database counterpart.
            if any(math.hypot((lon-r["longitude"])*sx,(lat-r["latitude"])*sz)<80 and
                   (normal(stem) in normal(r["modelSource"]) or (r.get("modelSource","").rsplit("/",1)[-1].split(".")[0].lower() in stem.lower())) for r in installed):continue
            try:
                row=match(core,[stem],lon,lat,sx)
                dburl=DATABASE+"?"+urlencode({"search":stem,"limit":60})
                entries_db=json.loads(fetch(dburl,350000)).get("models",[])
                model=next((r for r in entries_db if r.get("isStatic") and Path(r["filename"]).stem.casefold()==stem.casefold()),None)
                if not model:continue
                names=[model["name"],stem]
                row=match(core,names,lon,lat,sx) or row
                if row is None and not core_bounds.covers(Point(lon,lat)):
                    d1,d2=125/sx,125/sz
                    bbox=f"{lon-d1:.6f},{lat-d2:.6f},{lon+d1:.6f},{lat+d2:.6f}"
                    row=match(features(ET.fromstring(fetch(OSM+urlencode({"bbox":bbox}),3000000))),names,lon,lat,sx)
                if row is None:continue
                tags,aliases,point,foot,identity=row
                if identity in assigned or any(math.hypot((point.x-r["longitude"])*sx,(point.y-r["latitude"])*sz)<95 and (normal(r["name"]) in aliases or r["identity"]=="wikidata/"+tags.get("wikidata","")) for r in installed):continue
                key="survey-"+identity.replace("/","-")
                root=tile.rsplit("/",1)[0]+"/";files={}
                def asset(n):
                    n=safe_name(n)
                    if n not in files:
                        if len(files)>=20 or sum(map(len,files.values()))>18000000:raise ValueError("asset bundle too large")
                        files[n]=fetch(root+quote(n))
                    return files[n]
                actual=name
                if name.lower().endswith(".xml"):
                    wrapper=ET.fromstring(asset(name));actual=safe_name(wrapper.findtext("path") or "")
                    if wrapper.find("model") is not None or wrapper.find("offsets") is not None or any(a.findtext("type") not in ("range","material","shader") for a in wrapper.findall("animation")):
                        raise ValueError("wrapper requires unsupported scene transforms or animation")
                if not actual.lower().endswith(".ac"):raise ValueError("unsupported geometry")
                mesh=convert(asset(actual),asset,heading)
                low,high=mesh[:,:3].min(axis=0),mesh[:,:3].max(axis=0)
                height=float(high[1]-low[1])
                if not 1<height<1200 or max(high-low)>1800:raise ValueError("unusable model extent")
                if dist and math.degrees(math.atan2(height,dist))<.75:continue
                refs,h=enrich_refs(tags)
                if h and h>0 and not .88<h/height<1.13:raise ValueError(f"source height conflict: map {h:g} m, mesh {height:.1f} m")
                if h and h>0:mesh[:,1]=(mesh[:,1]-low[1])*(h/height)
                else:mesh[:,1]-=low[1]
                cloud=MultiPoint(mesh[::max(1,len(mesh)//10000),:][:,[0,2]]).convex_hull
                if cloud.geom_type!="Polygon":raise ValueError("unsupported footprint")
                correction=[0.0,0.0]
                if foot is not None and foot.geom_type=="Polygon" and foot.area*sx*sz>8:
                    bounds=foot.bounds
                    if max((high[0]-low[0])/max(1,(bounds[2]-bounds[0])*sx),(high[2]-low[2])/max(1,(bounds[3]-bounds[1])*sz))>2.2:raise ValueError("mesh extends beyond matched footprint")
                    # Correct small source placement offsets against the independent
                    # map footprint without stretching the building or changing its facing.
                    cx=(bounds[0]+bounds[2])/2;cz=(bounds[1]+bounds[3])/2
                    dx=(cx-lon)*sx-float(low[0]+high[0])*.5
                    dz=(cz-lat)*sz-float(low[2]+high[2])*.5
                    if math.hypot(dx,dz)>max(24,min(65,float(max(high[0]-low[0],high[2]-low[2]))*.4)):
                        raise ValueError("map and model horizontal placement disagree")
                    mesh[:,0]+=dx;mesh[:,2]+=dz
                    correction=[round(dx,2),round(dz,2)]
                    ring=list(foot.exterior.coords)
                else:ring=[(lon+x/sx,lat+z/sz) for x,z in cloud.exterior.coords]
                vertices,indices=np.unique(mesh.round(4),axis=0,return_inverse=True)
                np.savez_compressed(directory/(key+".npz"),stone_v=vertices,stone_i=indices.astype("int32").ravel())
                for n,b in files.items():archive.writestr(key+"/"+n,b)
                archive.writestr(key+"/placement.stg",line+"\n")
                rec=dict(id=key,name=tags["name"],identity=identity,longitude=lon,latitude=lat,footprint=ring,
                         altitude=elev,radius=max(200,min(3500,(h or height)*70)),author=model["author"]["name"],
                         record=DATABASE+"/"+str(model["id"]),modelSource=root+quote(actual),placementSource=tile,
                         mapSource="https://www.openstreetmap.org/"+identity,license="FlightGear World Scenery, GNU GPL v2",
                         references=refs,modelHeightM=round(height,2),mappedHeightM=h,heading=heading,meshOffsetEastNorthM=correction,
                         status="source-matched model",verification="Matched map identity and georeferenced exterior. Driver-view appearance requires review.")
                records.append(rec);assigned.add(identity)
                activity("Matched geographic landmark model: "+rec["name"])
            except ERRORS as exc:
                issues.append({"placement":name,"source":tile,"issue":str(exc)[:180]})
        if records:
            with ZipFile(Path(__file__).with_name("Landmarks")/"FlightGear-model-sources.zip") as license_pack:
                archive.writestr("COPYING",license_pack.read("COPYING"))
            archive.writestr("Credits.json",json.dumps(records,ensure_ascii=False))
    from mapped_landmark_parts import reconstructions
    records.extend(franchises)
    occupied={r["identity"]:Polygon(r["footprint"]).buffer(0) if r["footprint"] else None for r in installed+records}
    records.extend(reconstructions(xml,core,occupied,directory,area))
    (directory/"catalog.json").write_text(json.dumps(records,ensure_ascii=False),"utf8")
    (directory/"discovery.json").write_text(json.dumps(dict(provider=DATABASE,tiles=urls[:60],geographicPlacements=len(candidates),matched=[r["identity"] for r in records],issues=issues),ensure_ascii=False),"utf8")
    from landmark_photos import collect
    _deadline=time.monotonic()+25
    photos=collect(records,core,area,fetch,normal,ERRORS)
    (directory/"references.json").write_text(json.dumps(photos,ensure_ascii=False),"utf8")
    return records
