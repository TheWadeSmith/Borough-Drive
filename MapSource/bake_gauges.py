"""Bake the driver's instrument face from the bundled typefaces."""
from PIL import Image, ImageDraw, ImageFont
from pathlib import Path
import math
def bake(source,dest):
    im=Image.new("RGB",(768,304),"#252f32"); d=ImageDraw.Draw(im)
    small=ImageFont.truetype(str(source/"Interface.ttf"),20)
    big=ImageFont.truetype(str(source/"Display.ttf"),25)
    for cx,label,maximum,step in ((205,"MPH",180,20),(563,"RPM × 1000",8,1)):
        cy=160;radius=126
        d.ellipse((cx-radius,cy-radius,cx+radius,cy+radius),fill="#182226",outline="#697774",width=4)
        for i in range(37):
            a=math.radians(-135+i*270/36);dx,dy=math.sin(a),-math.cos(a)
            major=i%4==0 if maximum==180 else i%4==0
            d.line((cx+dx*115,cy+dy*115,cx+dx*(99 if major else 108),cy+dy*(99 if major else 108)),fill="#e8e5cb" if i<30 else "#de965b",width=3)
        for val in range(0,maximum+1,step):
            a=math.radians(-135+270*val/maximum)
            d.text((cx+math.sin(a)*82,cy-math.cos(a)*82),str(val),font=big,fill="#e9e7cf",anchor="mm")
        d.text((cx,cy+47),label,font=small,fill="#ccbe98",anchor="mm")
    im.save(dest/"Instruments.png")
if __name__=="__main__":
    res=Path(__file__).resolve().parents[1]/"Assets/Resources";bake(res,res)

