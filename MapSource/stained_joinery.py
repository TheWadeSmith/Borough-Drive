"""Offline authoring of the unlit grain, normal and varnish response of sawn joinery."""
from pathlib import Path
import numpy as np
from PIL import Image


def author(destination):
    size=1024
    y,x=np.indices((size,size),dtype=np.float32)/size
    rng=np.random.default_rng(38417)
    def noise(cols,rows):
        grid=rng.normal(0,1,(rows,cols)).astype(np.float32)
        u=x*cols;v=y*rows;i=u.astype(int);j=v.astype(int)
        u-=i;v-=j
        u=u*u*(3-2*u);v=v*v*(3-2*v)
        return ((1-u)*(1-v)*grid[j,i]+u*(1-v)*grid[j,(i+1)%cols]
                +(1-u)*v*grid[(j+1)%rows,i]+u*v*grid[(j+1)%rows,(i+1)%cols])
    # Eight lengths of flat-sawn stock across 1.92 m. Curved growth rings
    # intersect the saw plane. Fine pores run with the fibres.
    board=np.floor(y*8).astype(int)
    phase=rng.uniform(0,2*np.pi,8)[board]
    center=(y*8%1-.49)*.24 + .008*noise(3,15)
    depth=.08+.029*np.sin(2*np.pi*x+phase)+.008*noise(4,18)
    ring=np.hypot(center,depth)/.0048+.20*noise(5,26)
    latewood=np.exp(-((np.sin(np.pi*ring))/.31)**2)
    fibres=noise(12,495);pores=np.clip(-fibres-.89,0,2)
    figure=noise(4,82)
    value=1.01+.075*figure-.18*latewood-.060*pores+.021*fibres+.022*noise(15,155)
    relief=.023*figure-.085*pores-.052*latewood
    dx=(np.roll(relief,1,1)-np.roll(relief,-1,1))*.48
    dy=(np.roll(relief,1,0)-np.roll(relief,-1,0))*.48
    normal=np.stack((dx,dy,np.ones_like(dx)),axis=-1)
    normal/=np.linalg.norm(normal,axis=2)[:,:,None]
    response=np.zeros((size,size,4),np.uint8)
    response[:,:,3]=np.clip(130+6*figure-8*pores-5*latewood,0,255)
    Image.fromarray(np.uint8(np.clip(180*value,0,255))).save(destination/"stainedwood-grain.png")
    Image.fromarray(np.uint8((normal*.5+.5)*255)).save(destination/"stainedwood-normal.png")
    Image.fromarray(response).save(destination/"stainedwood-surface.png")

if __name__=="__main__":
    author(Path(__file__).with_name("StreetFinishes"))
