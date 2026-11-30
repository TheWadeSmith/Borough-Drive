"""Two original 1.92 m stone finishes, color, tangent normal and metallic/smoothness."""
import sys
from pathlib import Path
import numpy as np
from PIL import Image
out=Path(sys.argv[1])
size=512
y,x=np.indices((size,size))/size
for name,rows,tone in [('brownstoneashlar',4,(135,91,72)),('limestoneband',2,(191,176,148))]:
    rng=np.random.default_rng(410+rows)
    course=np.floor(y*rows).astype(int)
    col=x*2+course*.5
    u,v=col%1,(y*rows)%1
    edge=np.minimum(np.minimum(u,1-u)/2,np.minimum(v,1-v)/rows)*1.92
    block=np.clip((edge-.002)/.007,0,1)
    speck=rng.normal(0,1,(size,size))
    tooling=np.cos((x+y)*2*np.pi*180)*(edge<.038)
    face=.6*block+.049*tooling*block+.025*speck
    shade=rng.normal(0,5,(rows,2))[course,np.floor(col).astype(int)%2]
    rgb=np.array((135,126,113))+(np.array(tone)-np.array((135,126,113)))*block[:,:,None]+(shade*block+1.6*tooling+2.1*speck)[:,:,None]
    if name=="limestoneband":
        # Four 480 mm trim lanes over a 1.92 m repeat. Tool marks, bed mould,
        # square-cut dentils and a smooth cap each have their own relief.
        lane=np.floor((1-y)*4).astype(int)%4
        phase=((1-y)*4)%1
        repeat=(x*16)%1
        tooling=np.cos(x*2*np.pi*192)*.05
        mould=np.maximum(0,1-abs(phase-.61)*12)*.46
        dentil=np.clip(np.minimum(repeat,1-repeat)*20-.7,0,1)*np.clip((phase-.19)*16,0,1)*np.clip((.69-phase)*16,0,1)
        face=np.choose(lane,[dentil*.66+mould*.35,mould,tooling,.08*np.cos(phase*np.pi*2)])+speck*.018
        rgb=np.array(tone)+(face*12+1.7*speck)[:,:,None]
    normal=np.stack((np.roll(face,1,1)-np.roll(face,-1,1),np.roll(face,-1,0)-np.roll(face,1,0),np.ones_like(x)),axis=-1)
    normal/=np.linalg.norm(normal,axis=-1)[:,:,None]
    mask=np.zeros((size,size,4),dtype=np.uint8);mask[:,:,3]=np.clip(48+14*block+speck*2,0,255)
    for channel,data in [('color',np.clip(rgb,0,255)),('normal',(normal*.5+.5)*255),('surface',mask)]:
        Image.fromarray(data.astype('uint8')).save(out/(name+'-'+channel+'.png'))
