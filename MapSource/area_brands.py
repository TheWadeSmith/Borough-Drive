"""Resolve mapped brand IDs to logo artwork while a new district is being authored."""
import io
import json
import re
import time
from pathlib import Path
from urllib.parse import urlencode, urlparse
from urllib.request import Request, urlopen
from PIL import Image


def acquire(source,osm):
    library=json.loads((Path(__file__).parent/"BrandMarks/sources.json").read_text(encoding="utf8"))
    known={record.get("wikidata",key) for key,record in library.items()}
    candidates={}
    for feature in osm:
        tags={attr.get("k"):attr.get("v") for attr in feature.findall("tag")}
        key=tags.get("brand:wikidata","")
        if key in known or not re.fullmatch(r"Q[1-9][0-9]{0,12}",key):continue
        if tags.get("shop") or tags.get("tourism")=="hotel" or tags.get("amenity") in ("bank","cafe","pub","bar","restaurant","fast_food","pharmacy"):
            candidates[key]=tags.get("brand") or tags.get("name",key)
    if not candidates:return
    folder=source/"BrandMarks";folder.mkdir(exist_ok=True)
    manifest=folder/"sources.json"
    marks=json.loads(manifest.read_text(encoding="utf8")) if manifest.exists() else {}
    keys=[k for k in sorted(candidates) if k not in marks][:24]
    deadline=time.monotonic()+18
    def fetch(url,limit=5_000_000):
        remaining=deadline-time.monotonic()
        if remaining<=0:raise TimeoutError("Brand lookup time budget reached")
        req=Request(url,headers={"User-Agent":"BoroughDrive geographic authoring / Wikimedia map mark lookup"})
        with urlopen(req,timeout=min(5,remaining)) as response:
            raw=response.read(limit+1)
        if len(raw)>limit:raise ValueError("Oversized logo response")
        return raw
    def api(host,**params):
        return json.loads(fetch("https://"+host+"/w/api.php?"+urlencode(dict(format="json",**params))))
    failures=0
    for start in range(0,len(keys),6):
        if time.monotonic()>=deadline:break
        try:
            data=api("www.wikidata.org",action="wbgetentities",props="claims",ids="|".join(keys[start:start+6]))
            titles={}
            for key,entity in data["entities"].items():
                claims=[c for c in entity.get("claims",{}).get("P154",[]) if c.get("rank")!="deprecated" and "P582" not in c.get("qualifiers",{}) and "datavalue" in c["mainsnak"]]
                if not claims:continue
                claim=max(claims,key=lambda c:c.get("rank")=="preferred")
                name=claim["mainsnak"]["datavalue"]["value"]
                if isinstance(name,str) and any(s in name.lower() for s in ("logo","wordmark","logotype","emblem")):titles["File:"+name.replace("_"," ")]=key
            if not titles:continue
            query=api("commons.wikimedia.org",action="query",prop="imageinfo",titles="|".join(titles),iiprop="url|extmetadata",iiurlwidth=330)["query"]
            for page in query["pages"].values():
                key=titles.get(page.get("title"))
                if not key or not page.get("imageinfo"):continue
                info=page["imageinfo"][0];meta=info.get("extmetadata",{})
                license=meta.get("LicenseShortName",{}).get("value","")
                if license not in ("Public domain","CC0"):continue
                url=info.get("thumburl") or info["url"]
                if urlparse(url).hostname not in ("thumb.wikimedia.org","upload.wikimedia.org"):continue
                with Image.open(io.BytesIO(fetch(url,2_000_000))) as im:
                    if im.width*im.height>2_000_000:continue
                    im=im.convert("RGBA")
                    if not im.getbbox():continue
                    im=im.crop(im.getbbox());im.thumbnail((512,320));im.save(folder/(key+".png"))
                marks[key]=dict(name=candidates[key],source=info["descriptionurl"],art=url,rights=license,
                                credit=re.sub("<[^>]*>","",meta.get("Artist",{}).get("value",candidates[key])))
        except (OSError,ValueError,KeyError) as exc:
            failures+=1
            print("Optional logo source unavailable:",str(exc)[:110],flush=True)
            if failures>=2 or getattr(exc,"code",0)==429:break
    manifest.write_text(json.dumps(marks,ensure_ascii=False),encoding="utf8")
