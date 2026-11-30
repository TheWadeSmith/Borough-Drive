"""Print the ONE WAY and DO NOT ENTER faces used by Assets/Drive/OneWaySigns.cs.

The cell layout is shared with that script. Rebake after changing it:
    python MapSource/bake_one_way_signs.py
"""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont

ROOT=Path(__file__).resolve().parents[1]
SCALE=4
WHITE,BLACK,RED,METAL="#f4f2ea","#151716","#b3262b","#5d6b6c"

def font(size):
    return ImageFont.truetype(str(ROOT/"Assets/Resources/Interface.ttf"),size*SCALE)

def centred(draw,box,text,face,fill,weight):
    left,top,right,bottom=draw.textbbox((0,0),text,font=face,stroke_width=weight*SCALE)
    x=(box[0]+box[2])*SCALE/2-(left+right)/2;y=(box[1]+box[3])*SCALE/2-(top+bottom)/2
    draw.text((x,y),text,font=face,fill=fill,stroke_width=weight*SCALE,stroke_fill=fill)

def one_way(draw,top,right):
    def s(*v):return [n*SCALE for n in v]
    draw.rectangle(s(0,top,384,top+128),fill=BLACK)
    draw.rounded_rectangle(s(5,top+5,379,top+123),radius=9*SCALE,outline=WHITE,width=4*SCALE)
    arrow=[(20,38),(270,38),(270,15),(366,64),(270,113),(270,90),(20,90)]
    if not right:arrow=[(384-x,y) for x,y in arrow]
    draw.polygon([(x*SCALE,(top+y)*SCALE) for x,y in arrow],fill=WHITE)
    box=(28,top+38,300,top+90) if right else (84,top+38,356,top+90)
    centred(draw,box,"ONE WAY",font(43),BLACK,1)

def do_not_enter(draw,top):
    def s(*v):return [n*SCALE for n in v]
    draw.rectangle(s(0,top,256,top+256),fill=WHITE)
    draw.ellipse(s(12,top+12,244,top+244),fill=RED)
    draw.rectangle(s(34,top+105,222,top+151),fill=WHITE)
    centred(draw,(40,top+52,216,top+100),"DO NOT",font(36),WHITE,1)
    centred(draw,(40,top+156,216,top+204),"ENTER",font(36),WHITE,1)

def bake(destination=None):
    sheet=Image.new("RGB",(512*SCALE,512*SCALE),METAL);draw=ImageDraw.Draw(sheet)
    one_way(draw,0,True);one_way(draw,128,False);do_not_enter(draw,256)
    out=destination or ROOT/"Assets/Resources/OneWaySigns.png"
    sheet.resize((512,512),Image.Resampling.LANCZOS).save(out,optimize=True)
    print("wrote",out,Path(out).stat().st_size,"bytes")

if __name__=="__main__":
    bake()
