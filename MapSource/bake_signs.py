"""Print front-facing NYC-style sign artwork into one atlas for the Unity meshes."""
import json
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

ROOT=Path(__file__).resolve().parents[1]
def board_text(name,english,font):
    words=name.split()
    words[-1]={"Street":"St","Square":"Sq","Place":"Pl","Lane":"Ln"}.get(words[-1],words[-1])
    text=name.upper() if english else " ".join(words)
    return text,round(font.getlength(text))+56

def bake(source=None, destination=None):
    source=source or ROOT/'Assets/Resources'
    dest=destination or source
    data=json.loads((source/'Streets.json').read_text(encoding='utf8'))
    names=sorted({s[k] for s in data['signs'] for k in ('a','b')})
    font=ImageFont.truetype(str(ROOT/'Assets/Resources/Interface.ttf'),53)
    english=data.get("drivingSide")=="left"
    board_color="#f0eee5" if english else "#225649"
    atlas=Image.new("RGB",(4096 if english else 2048,2048),board_color)
    faces=[];px=py=8;height=80;padding=8
    for name in names:
        text,width=board_text(name,english,font)
        if px+width+padding>atlas.width:
            px=8;py+=height+padding*2
        if py+height>atlas.height:raise ValueError("Street sign atlas overflow")
        board=Image.new("RGB",(width,height),board_color);d=ImageDraw.Draw(board)
        d.rounded_rectangle((3,3,width-4,height-4),radius=8,outline="#393c3a" if english else "#bbd5bb",width=2)
        bounds=font.getbbox(text)
        d.text(((width-(bounds[2]-bounds[0]))/2-bounds[0],(height-(bounds[3]-bounds[1]))/2-bounds[1]),text,font=font,fill="#222525" if english else "#fffdf0")
        for i in (13,width-14):
            d.ellipse((i-2,height/2-2,i+2,height/2+2),fill="#a0b8a8")
        atlas.paste(board,(px,py))
        faces.append({"name":name,"width":round(width/height*.405,3),"x":px,"y":py,"w":width,"h":height})
        px+=width+padding*2
    h=1<<(py+height+padding-1).bit_length()
    atlas=atlas.crop((0,0,atlas.width,h))
    atlas.save(dest/"StreetBlades.png")
    (dest/"StreetBladeLayout.json").write_text(json.dumps({"faces":faces,"width":atlas.width,"height":atlas.height},separators=(",",":")))
    print(f"{len(faces)} printed street faces, atlas {atlas.size}")
if __name__=="__main__":
    bake()


