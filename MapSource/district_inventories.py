"""Resolve Maryland register boundaries to NPS nominations and cache extracted facts by revision."""
import io
import json
import re
import subprocess
import sys
import tempfile
from pathlib import Path
from urllib.parse import urlencode
from shapely.geometry import shape
from area_downloads import cache_entry,cached,save_cache,fetch,ServiceError

LAYER="https://mdgeodata.md.gov/imap/rest/services/Historic/MD_NationalRegisterHistoricPlaces/MapServer/0/query"
BASE="https://npgallery.nps.gov"
def load(origin,extent,scale):
    x,y=origin
    if not (-79.6<x<-74.95 and 37.88<y<39.74):return [],[]
    # Cache the service response across nearby selections on this geographic grid.
    import math
    west,south,east,north=extent
    envelope=[math.floor((x+west/scale[0])*100)/100,math.floor((y+south/scale[1])*100)/100,
              math.ceil((x+east/scale[0])*100)/100,math.ceil((y+north/scale[1])*100)/100]
    url=LAYER+"?"+urlencode(dict(f="geojson",where="CATEGORY='District'",geometry=",".join(map(str,envelope)),
        inSR=4326,outSR=4326,geometryType="esriGeometryEnvelope",spatialRel="esriSpatialRelIntersects",
        outFields="NRREFNO,NRNAME,LISTEDDATE,REVISEDATE",returnGeometry="true",maxAllowableOffset=.00002))
    sets=[];report=[]
    try:
        hit=cached(cache_entry(url),21)
        raw=hit[0] if hit else fetch(url,3_000_000,6,lambda _:None)
        features=json.loads(raw)["features"]
        if not hit:save_cache(cache_entry(url),raw,{"url":url})
        from shapely.geometry import box
        actual=box(x+west/scale[0],y+south/scale[1],x+east/scale[0],y+north/scale[1])
        features=[f for f in features if shape(f["geometry"]).intersects(actual)]
        for item in features[:2]:
            props=item["properties"];ident=props["NRREFNO"]
            if not re.fullmatch(r"[A-Za-z0-9]{7,12}",ident):continue
            page=BASE+"/AssetDetail/NRIS/"+ident
            date=(props.get("REVISEDATE") or "").strip() or props.get("LISTEDDATE","")
            path=cache_entry(page+"-numbered-entries-v5-"+date)
            prior=cached(path,60)
            if prior:data=json.loads(prior[0])
            else:
                html=fetch(page,2_000_000,5,lambda _:None).decode("utf8","replace")
                match=re.search(r'id="nrhpImage1"\s+src="/GetAsset/([0-9a-fA-F-]{36})/proxy',html)
                if not match:
                    report.append({"district":ident,"state":"no nomination link"});continue
                pdf=BASE+"/GetAsset/"+match[1]+"/"
                with tempfile.TemporaryDirectory() as temp:
                    fn=Path(temp)/"nomination.pdf";result=Path(temp)/"facts.json"
                    fn.write_bytes(fetch(pdf,18_000_000,8,lambda _:None))
                    subprocess.run([sys.executable,str(Path(__file__).with_name("inventory_extract.py")),str(fn),str(result)],
                                   check=True,timeout=23,capture_output=True)
                    rows=json.loads(result.read_text(encoding="utf8"))
                data=dict(rows=rows,source=pdf,year=date)
                save_cache(path,json.dumps(data).encode(),{"source":pdf})
            sets.append((data,shape(item["geometry"])))
            report.append(dict(district=props["NRNAME"],source=data["source"],register=ident,date=date,
                               rows=len(data["rows"]),cache=bool(prior),state="matched extent"))
    except (ServiceError,OSError,KeyError,ValueError,subprocess.SubprocessError) as exc:
        report.append(dict(state="inventory unavailable",reason=type(exc).__name__))
    return sets,report

