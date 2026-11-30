"""An original pinnate-leaf and needle atlas for fine-branched district trees."""
import io
import math
import random
from PIL import Image, ImageDraw

def atlas():
    image=Image.new("RGBA",(1024,512))
    for needle in (False,True):
        rng=random.Random(164 if needle else 363)
        canvas=Image.new("RGBA",(768,768))
        d=ImageDraw.Draw(canvas)
        def twig(x,y,angle,length,level):
            ux,uy=math.cos(angle),math.sin(angle)
            nx,ny=-uy,ux
            ex,ey=x+ux*length,y+uy*length
            d.line((x,y,ex,ey),fill=(110,99,72,255),width=max(2,level*2))
            if level:
                for k in range(2,6):
                    t=k/6
                    for sign in (-1,1):
                        twig(x+ux*length*t,y+uy*length*t,angle+sign*rng.uniform(.38,.86),length*rng.uniform(.38,.57),level-1)
            else:
                count=14 if needle else 6
                for i in range(count):
                    t=(i+.4)/count
                    for sign in (-1,1):
                        a=angle+sign*rng.uniform(.55,1.2)
                        vx,vy=math.cos(a),math.sin(a)
                        size=rng.uniform(12,23) if needle else rng.uniform(17,31)
                        xx=x+ux*length*t;yy=y+uy*length*t
                        tone=rng.randrange(-17,28)
                        base=(70,103,73) if needle else (107,144,67)
                        ink=tuple(max(0,min(255,c+tone)) for c in base)+(255,)
                        if needle:d.line((xx,yy,xx+size*vx,yy+size*vy),fill=ink,width=3)
                        else:
                            w=size*.23
                            d.polygon([(xx,yy),(xx+size*.44*vx-vy*w,yy+size*.44*vy+vx*w),(xx+size*vx,yy+size*vy),(xx+size*.62*vx+vy*w,yy+size*.62*vy-vx*w)],fill=ink)
                            d.line((xx,yy,xx+size*.72*vx,yy+size*.72*vy),fill=(ink[0]+8,ink[1]+8,ink[2]+4,255),width=1)
        for a in (-.64,-.31,0,.31,.64):twig(384+rng.uniform(-22,22),738,-math.pi/2+a,345+rng.uniform(-20,25),2)
        image.paste(canvas.resize((512,512),Image.Resampling.LANCZOS),(512 if needle else 0,0))
    out=io.BytesIO();image.save(out,format="PNG");return out.getvalue()
