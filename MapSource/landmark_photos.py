"""Save public photographic references for each generation; no credentials required."""
import html
import io
import json
import math
import re
from urllib.parse import urlencode, urlsplit, unquote


def identity_images(features, fetch, errors):
    """Look up the article image for the exact identities attached to mapped sites."""
    ids = sorted({row[0].get("wikidata", "") for row in features
                  if re.fullmatch(r"Q[0-9]+", row[0].get("wikidata", ""))})
    if not ids:
        return {}
    params = dict(action="wbgetentities", ids="|".join(ids), props="claims", format="json")
    try:
        entities = json.loads(fetch("https://www.wikidata.org/w/api.php?" + urlencode(params), 4000000))["entities"]
    except errors:
        return {}
    result = {}
    for key, entity in entities.items():
        images = [claim.get("mainsnak", {}).get("datavalue", {}).get("value")
                  for claim in entity.get("claims", {}).get("P18", []) if claim.get("rank") != "deprecated"]
        if images and isinstance(images[0], str):
            result[key] = "File:" + images[0].replace("_", " ")
    return result


def estimated_wall_tone(info, fetch):
    """Estimate only a repeated warm midtone from the middle of a documented exterior."""
    from PIL import Image
    import numpy as np
    raw = fetch(info["thumburl"], 700000)
    with Image.open(io.BytesIO(raw)) as image:
        if image.width * image.height > 2000000 or image.width < 120:
            return None
        pixels = np.asarray(image.convert("RGB").resize((200, 160)), dtype=float)[55:120, 30:170]
    red, green, blue = pixels.transpose(2, 0, 1)
    warm = (red > green * 1.18) & (green > blue * 1.09) & (red > blue * 1.35) & (red > 65) & (red < 236)
    if warm.mean() < .23 or sum(part.mean() > .20 for part in np.array_split(warm, 5, axis=1)) < 3:
        return None
    return "".join(f"{int(c):02x}" for c in np.median(pixels[warm], axis=0))


def collect(records, features, area, fetch, normal, errors):
    tasks=[]
    for rec in records:
        tasks.append((rec["identity"],rec["name"],rec["longitude"],rec["latitude"],rec.get("references",[])))
    modeled={v[0] for v in tasks}
    seen=set(modeled)
    for tags,aliases,point,foot,identity in features:
        if identity in seen or not area.covers(point) or not (tags.get("heritage") or tags.get("historic") or tags.get("wikidata") and tags.get("amenity") in ("courthouse","townhall","place_of_worship","theatre") or tags.get("tourism") in ("attraction","museum","artwork")):continue
        tasks.append((identity,tags["name"],point.x,point.y,[tags[k] for k in ("heritage:website","website","image") if tags.get(k)]))
        seen.add(identity)
    by_id={r[4]:r for r in features}
    primary_images = identity_images([by_id[t[0]] for t in tasks[:12] if t[0] in by_id], fetch, errors)
    results=[]
    for identity,name,lon,lat,refs in tasks[:12]:
        aliases={normal(name)}
        if identity in by_id:aliases.update(by_id[identity][1])
        item=dict(osm=identity,name=name,longitude=lon,latitude=lat,references=list(refs),photos=[])
        params=dict(action="query",format="json",generator="geosearch",ggsnamespace=6,ggsradius=800,
            ggscoord=f"{lat:.6f}|{lon:.6f}",ggslimit=42,prop="imageinfo|coordinates",iiprop="extmetadata|url",
            iiextmetadatafilter="Artist|LicenseShortName|LicenseUrl|GPSImgDirection|ImageDescription")
        try:
            pages={}
            # Search around the approaches too. A center-only query at a popular
            # observation tower can return dozens of images taken inside it.
            offsets=[(0,0),(160,0),(-130,70),(0,-180)] if identity in modeled else [(0,0)]
            for dx,dz in offsets:
                params["ggscoord"]=f"{lat+dz/111070:.6f}|{lon+dx/(111320*math.cos(math.radians(lat))):.6f}"
                try:
                    response=json.loads(fetch("https://commons.wikimedia.org/w/api.php?"+urlencode(params),1500000))
                    if "error" in response:raise ValueError(response["error"].get("info","Commons lookup failed"))
                    pages.update(response.get("query",{}).get("pages",{}))
                except errors as exc:
                    item["issue"]=str(exc)[:160]
                    break
            portraits=[unquote(urlsplit(u).path.rsplit("/wiki/",1)[-1]).replace("_"," ") for u in refs
                       if u.startswith("https://commons.wikimedia.org/wiki/File:")]
            tags = by_id[identity][0] if identity in by_id else {}
            selected = primary_images.get(tags.get("wikidata"))
            if selected and selected not in portraits:
                portraits.append(selected)
            if portraits:
                query={k:v for k,v in params.items() if not k.startswith("ggs") and k!="generator"}
                query["iiurlwidth"]=500
                query["titles"]="|".join(portraits[:3])
                try:
                    primary=json.loads(fetch("https://commons.wikimedia.org/w/api.php?"+urlencode(query),700000))
                    pages.update(primary.get("query",{}).get("pages",{}))
                except errors as exc:item["issue"]=str(exc)[:160]
            views=[]
            for page in pages.values():
                info=page.get("imageinfo",[{}])[0]
                if not urlsplit(info.get("url","")).path.lower().endswith((".jpg",".jpeg",".png",".webp")):continue
                meta=info.get("extmetadata",{})
                def field(key):
                    return html.unescape(re.sub(r"<[^>]+>"," ",meta.get(key,{}).get("value",""))).strip()
                primary=page["title"] in portraits
                title=page["title"]
                if not primary and (re.search(r"\bfrom (?:the )?"+re.escape(name),title,re.I) or re.search(r"glass floor|interior|looking down|inside |view from|ausblick|aussicht vom",title,re.I)):continue
                if not primary and not any(len(a)>=4 and a in normal(title) for a in aliases):continue
                pos=next(iter(page.get("coordinates",[])),{})
                if not primary and ("lat" not in pos or "lon" not in pos):continue
                x=(pos.get("lon",lon)-lon)*111320*math.cos(math.radians(lat));z=(pos.get("lat",lat)-lat)*111070
                dist=math.hypot(x,z);sector=int((math.degrees(math.atan2(x,z))%360)//45)
                view=dict(title=page["title"],filePage=info.get("descriptionurl"),credit=field("Artist")[:350],
                   license=field("LicenseShortName"),licenseURL=field("LicenseUrl"),reportedLatitude=pos.get("lat"),
                   reportedLongitude=pos.get("lon"),reportedHeading=field("GPSImgDirection"))
                if (primary and title == selected and tags.get("building") and info.get("thumburl")
                        and any(len(a) >= 6 and a in normal(title) for a in aliases)
                        and not re.search(r"interior|inside|statue|monument|plaque|signage|demolition|aerial|historical map", title, re.I)
                        and field("LicenseShortName").lower() in ("public domain", "cc0")):
                    try:
                        tone = estimated_wall_tone(info, fetch)
                        if tone:
                            item["wallToneEstimate"] = dict(rgb=tone, source=info["descriptionurl"],
                                method="Repeated warm midtone in an identity-matched exterior photograph; inferred wall color")
                    except errors as exc:
                        item["colorIssue"] = str(exc)[:160]
                views.append((not primary,dist,sector,page["pageid"],view))
            sectors=set()
            for secondary,dist,sector,_,view in sorted(views):
                if secondary and (sector in sectors or dist<35):continue
                sectors.add(sector);item["photos"].append(view)
                if len(sectors)==4:break
            item["status"]="reference locations found" if item["photos"] else "needs matched viewpoint photographs"
        except errors as exc:
            item["status"]="photograph lookup incomplete";item["issue"]=str(exc)[:160]
        results.append(item)
    return dict(sites=results,sitesDeferred=max(0,len(tasks)-len(results)),
                note="File coordinates may describe the subject. A person must confirm the viewpoint, visible details and image rights before using a photograph as artwork.")
