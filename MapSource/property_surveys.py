"""Enrich confirmed district/footprint matches from nearby Maryland existing-condition survey files."""
import json,re,subprocess,sys,tempfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from urllib.parse import urlencode
from shapely.geometry import Point,shape
from area_downloads import cached,cache_entry,save_cache,fetch,ServiceError

SERVICE="https://mdgeodata.md.gov/imap/rest/services/Historic/MD_InventoryHistoricProperties/MapServer/0/query"
def enrich(index,origin,scale,extent,normalize):
    if not index.records:return
    x,y=origin
    extent=[x+extent[0]/scale[0],y+extent[1]/scale[1],x+extent[2]/scale[0],y+extent[3]/scale[1]]
    url=SERVICE+"?"+urlencode(dict(f="geojson",where="1=1",geometry=",".join(f"{v:.5f}" for v in extent),
        geometryType="esriGeometryEnvelope",spatialRel="esriSpatialRelIntersects",inSR=4326,outSR=4326,
        outFields="FULLADDR,MIHPNO,PDFLINK",returnGeometry="true",maxAllowableOffset=.00001))
    try:
        hit=cached(cache_entry(url),30)
        raw=hit[0] if hit else fetch(url,3_000_000,4,lambda _:None)
        features=json.loads(raw)["features"]
        if not hit:save_cache(cache_entry(url),raw,{"source":SERVICE})
    except (ServiceError,OSError,KeyError,ValueError):return
    nearby={}
    for f in features:
        meta=f["properties"];pdf=meta.get("PDFLINK") or ""
        if not re.fullmatch(r"https://apps\.mht\.maryland\.gov/medusa/pdf/[a-z%0-9 -]+/[\w-]+\.pdf",pdf,re.I):continue
        m=re.match(r"^(\d+(?:\s*-\s*\d+)*)\s+(.+)$",meta.get("FULLADDR") or "")
        if not m:continue
        geom=shape(f["geometry"])
        for key,rows in index.records.items():
            _,tags,building=index.by_key[key]
            pt=building.representative_point()
            if not geom.covers(Point(x+pt.x/scale[0],y+pt.y/scale[1])):continue
            for row in rows:
                if row.get("feature") or row.get("scope") or normalize(row["street"])!=normalize(m[2]):continue
                if int(m[1].split("-")[0]) not in row["numbers"]:continue
                rank=(0 if tags.get("building") in ("retail","commercial") else 1,pt.distance(Point(0,0)))
                nearby[pdf]=(rank,row)
    def read(item):
        url,(_,row)=item;path=cache_entry(url+"-front-features-v1")
        try:
            hit=cached(path,60)
            if hit:facts=json.loads(hit[0])
            else:
                with tempfile.TemporaryDirectory() as d:
                    pdf=Path(d)/"survey.pdf";out=Path(d)/"facts.json"
                    pdf.write_bytes(fetch(url,7_000_000,5,lambda _:None))
                    subprocess.run([sys.executable,str(Path(__file__).with_name("inventory_extract.py")),str(pdf),str(out),"--property"],
                                   timeout=9,check=True,capture_output=True)
                    facts=json.loads(out.read_text())
                save_cache(path,json.dumps(facts).encode(),{"source":url})
            return row,url,facts
        except (ServiceError,OSError,ValueError,subprocess.SubprocessError):return row,url,None
    selected=sorted(nearby.items(),key=lambda kv:kv[1][0])[:8]
    with ThreadPoolExecutor(max_workers=4) as workers:
        for row,url,facts in workers.map(read,selected):
            if facts:
                row["facts"]={**row["facts"],**facts};row["propertySurvey"]=url

