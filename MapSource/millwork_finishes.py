"""Author repeating 1.92 metre PBR tiles. Run offline to refresh the shipped PNG assets."""
from pathlib import Path
import numpy as np
from PIL import Image

NAMES=("flemish","cutstone","seamroof","weathertrim","shopframe","bevelsiding")

def maps(kind):
    rng=np.random.default_rng(98231+NAMES.index(kind))
    size=512
    y,x=np.indices((size,size))/size
    def grain(cols,rows):
        ix=x*cols;iy=y*rows
        field=rng.normal(size=(rows,cols));u=ix%1;v=iy%1
        u=u*u*(3-2*u);v=v*v*(3-2*v)
        i=ix.astype(int);j=iy.astype(int)
        return (1-v)*((1-u)*field[j,i]+u*field[j,(i+1)%cols])+v*((1-u)*field[(j+1)%rows,i]+u*field[(j+1)%rows,(i+1)%cols])
    coarse=grain(8,8);fine=grain(96,96);pixel=rng.normal(size=x.shape)
    metal=0
    if kind=="flemish":
        row=(y*24).astype(int); repeat=6
        a=(x*repeat+(row%2)*.5)%1; b=(y*24)%1
        header=a<1/3
        edge=np.minimum(np.minimum.reduce([a,1-a,abs(a-1/3)])/repeat,np.minimum(b,1-b)/24)
        fired=np.clip((edge-.0016+fine*.0004)*450,0,1)
        unit=rng.uniform(-11,11,(24,12))[row,((x*repeat+row%2*.5).astype(int)*2+(~header))%12]
        rgb=np.array([163,150,132])+(np.array([-22,-74,-76])+unit[:,:,None]-header[:,:,None]*[14,8,4])*fired[:,:,None]
        h=.63*fired+.09*fine+.024*pixel;rough=.86-.16*header*fired;light=coarse*5+fine*4+pixel*3
    elif kind=="cutstone":
        vein=np.exp(-np.abs(np.sin(2*np.pi*(x*2+y+coarse*.07)))*15)
        tool=grain(24,160)
        rgb=np.array([177,174,164]);light=coarse*7+tool*2.5-vein*14+pixel*2
        h=tool*.10+fine*.07-vein*.09;rough=.71+vein*.06
    elif kind=="seamroof":
        u=(x*5)%1; seam=np.exp(-(np.minimum(u,1-u)/.038)**2)
        pan=np.cos(2*np.pi*u)
        rgb=np.array([89,99,99]); light=seam*21+coarse*4+pan*2+fine*1.6
        h=.84*seam+.065*pan+.012*fine;rough=.60+.07*coarse;metal=135
    elif kind=="bevelsiding":
        course=(y*13)%1;grainline=grain(4,180)
        h=course*.75-.32*(course<.048)+grainline*.07
        rgb=np.array([178,173,149]);light=course*9+grainline*4+coarse*3;rough=.76
    elif kind=="weathertrim":
        timber=grain(4,110);wear=np.clip((grain(15,63)+.28*timber-1.1)*2,0,1)
        rgb=np.array([178,168,141])+wear[:,:,None]*[-61,-57,-49]
        light=timber*3+coarse*3;h=-wear*.17+timber*.075;rough=.57+wear*.28
    else:
        brushed=grain(3,235); worn=np.clip((grain(22,70)-1.45)*1.2,0,1)
        rgb=np.array([48,57,55])+worn[:,:,None]*[38,28,12]
        light=brushed*3+coarse*2;h=.026*brushed-.07*worn;rough=.42+worn*.18;metal=100
    dx=(np.roll(h,1,1)-np.roll(h,-1,1))*.9;dy=(np.roll(h,-1,0)-np.roll(h,1,0))*.9
    n=np.stack([dx,dy,np.ones_like(x)],axis=2);n/=np.linalg.norm(n,axis=2)[:,:,None]
    mask=np.zeros((size,size,4),dtype=np.uint8);mask[:,:,0]=metal;mask[:,:,3]=np.clip((1-rough)*255,0,255)
    return (np.clip(rgb+light[:,:,None],0,255).astype("uint8"),((n*.5+.5)*255).astype("uint8"),mask)

if __name__=="__main__":
    dest=Path(__file__).parent/"StreetFinishes";dest.mkdir(exist_ok=True)
    for kind in NAMES:
        for channel,pixels in zip(("color","normal","surface"),maps(kind)):
            Image.fromarray(pixels).save(dest/(kind+"-"+channel+".png"))

