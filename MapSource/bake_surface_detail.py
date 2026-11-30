"""Pack CC0 Poly Haven scans into two mipmapped atlases. Keep colour and physical size together."""
import concurrent.futures
import hashlib
import io
import json
from pathlib import Path
import sys
from urllib.request import Request,urlopen
import numpy as np
from PIL import Image

ROOT=Path(__file__).resolve().parents[1]
NAMES=("clean_asphalt","concrete_floor_03","red_brick_03","sandstone_blocks_08",
       "herringbone_brick","cobblestone_01","plastered_wall","wood_planks_grey")
cache=Path(sys.argv[1]) if len(sys.argv)>1 else ROOT/"Temp"/"surface-downloads"
cache.mkdir(parents=True,exist_ok=True)
def fetch(url):
    with urlopen(Request(url,headers={"User-Agent":"BoroughDrive Unity map material baker/1.6"}),timeout=45) as response:return response.read()
def material(name):
    info=json.loads(fetch("https://api.polyhaven.com/info/"+name))
    files=json.loads(fetch("https://api.polyhaven.com/files/"+name))
    sources={}
    def channel(key):
        options=files[key]["1k"]
        item=options.get("jpg") or options["png"]
        target=cache/(name+"-"+key)
        if not target.exists():target.write_bytes(fetch(item["url"]))
        blob=target.read_bytes()
        if item.get("md5") and hashlib.md5(blob).hexdigest()!=item["md5"]:raise ValueError("Bad hash for "+name+" "+key)
        sources[key]=item["url"]
        return Image.open(io.BytesIO(blob)).convert("RGB").resize((496,496),Image.Resampling.LANCZOS)
    color=channel("Diffuse" if "Diffuse" in files else "color")
    n=channel("nor_gl")
    rough=channel("Rough" if "Rough" in files else "rough")
    nr=Image.merge("RGB",(n.getchannel("R"),n.getchannel("G"),rough.getchannel("R")))
    return color,nr,dict(asset=name,authors=info["authors"],metres=[round(x/1000,3) for x in info["dimensions"]],
                         source="https://polyhaven.com/a/"+name,files=sources)
def pad(im):
    return Image.fromarray(np.pad(np.asarray(im),((8,8),(8,8),(0,0)),mode="wrap"))
colorAtlas=Image.new("RGB",(2048,1024));normalAtlas=colorAtlas.copy();credits=[]
with concurrent.futures.ThreadPoolExecutor(4) as pool:
    for k,(color,normal,credit) in enumerate(pool.map(material,NAMES)):
        corner=(k%4*512,k//4*512)
        colorAtlas.paste(pad(color),corner);normalAtlas.paste(pad(normal),corner);credits.append(credit)
for atlas,name in ((colorAtlas,"ScannedSurfaces"),(normalAtlas,"SurfaceNormalsRoughness")):atlas.save(ROOT/"Assets/Resources"/(name+".png"))
(ROOT/"MapSource"/"SurfaceSources.json").write_text(json.dumps({"license":"CC0","assets":credits},indent=2),encoding="utf8")
print([(c["asset"],c["metres"]) for c in credits])
