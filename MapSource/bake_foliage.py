"""Assemble a street-tree spray from CC0 photographic leaves by Rico Cilliers (Poly Haven)."""
import hashlib
import io
import json
import math
import random
from pathlib import Path
from urllib.request import Request,urlopen
from PIL import Image,ImageDraw,ImageEnhance,ImageOps

def get(url):
    return urlopen(Request(url,headers={"User-Agent":"BoroughDrive Unity map material baker/1.6"}),timeout=40).read()
files=json.loads(get("https://api.polyhaven.com/files/tree_small_02"))
def channel(name):
    spec=files[name]["1k"]["jpg"];raw=get(spec["url"])
    if hashlib.md5(raw).hexdigest()!=spec["md5"]:raise ValueError("Bad leaf texture checksum")
    return Image.open(io.BytesIO(raw))
source=channel("leaves_diff").convert("RGBA");source.putalpha(channel("leaves_alpha").convert("L"))
leaf=source.crop((18,205,180,294))
# An elliptical crop isolates one leaf from neighboring twigs on the packed source UV map.
mask=Image.new("L",leaf.size);ImageDraw.Draw(mask).ellipse((4,7,153,84),fill=255)
from PIL import ImageChops
leaf.putalpha(ImageChops.multiply(mask,leaf.getchannel("A")))
rng=random.Random(1341);image=Image.new("RGBA",(512,512));draw=ImageDraw.Draw(image)
def leaves(x,y,angle):
    for i in range(3):
        length=rng.randrange(14,33);tile=leaf.resize((length,max(8,int(length*.53))),Image.Resampling.LANCZOS)
        lit=ImageEnhance.Brightness(tile).enhance(rng.uniform(.95,1.72))
        tile=lit.rotate(-math.degrees(angle)+rng.uniform(-60,60),Image.Resampling.BICUBIC,expand=True)
        ox=x+math.cos(angle)*length*.36;oy=y+math.sin(angle)*length*.36
        image.alpha_composite(tile,(int(ox-tile.width/2),int(oy-tile.height/2)))
def branch(x,y,angle,length,depth):
    dx,dy=math.cos(angle),math.sin(angle);ex=x+length*dx;ey=y+length*dy
    draw.line((x,y,ex,ey),fill=(77+depth*3,76+depth*2, 50,255),width=max(1,depth+1))
    if depth<=1:
        for j in range(4):
            t=(j+1)/4;leaves(x+(ex-x)*t,y+(ey-y)*t,angle+(.63 if j%2 else -.63))
    if depth:
        for side in [-1,1]:
            start=rng.uniform(.52,.89);branch(x+length*dx*start,y+length*dy*start,angle+side*rng.uniform(.32,.78),length*rng.uniform(.58,.76),depth-1)
        branch(ex,ey,angle+rng.uniform(-.25,.25),length*.61,depth-1)
for tilt in (-.85,-.38,.08,.53,.85):
    branch(256+rng.uniform(-15,15),495,-math.pi/2+tilt,rng.uniform(130,168),3)
image.save(Path(__file__).resolve().parents[1]/"Assets/Resources/StreetFoliage.png")

