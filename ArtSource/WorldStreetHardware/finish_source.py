"""Bake a 1.92 m glazed ceramic wall and a pale aggregate stair finish."""
from pathlib import Path
import sys
import numpy as np
from PIL import Image
def bake(out):
 out.mkdir(parents=True,exist_ok=True)
 y,x=np.indices((512,512));rng=np.random.default_rng(2412)
 for name in ("stationtile","stairaggregate"):
  grain=rng.normal(0,1,x.shape)
  if name=="stationtile":
   # Each 192 by 96 mm tile includes a 3 mm grout joint.
   u=x/512*10;v=y/512*20
   joint=np.minimum(np.minimum(u%1,1-u%1)*192,np.minimum(v%1,1-v%1)*96)
   bevel=np.clip((joint-1.5)/1.8,0,1)
   variation=rng.normal(0,3,(20,10))[(v.astype(int))%20,(u.astype(int))%10]
   shade=(bevel*(variation+36)+grain*1.3)[:,:,None]
   color=np.array([151,154,148])+shade
   height=bevel*.85;smooth=.23+.39*bevel
  else:
   flecks=rng.random(x.shape);height=grain*.08
   color=np.array([156,155,146])+(grain*5+np.where(flecks>.94,18,np.where(flecks<.06,-20,0)))[:,:,None]
   smooth=np.full(x.shape,.29)
  nx=(np.roll(height,1,1)-np.roll(height,-1,1))*.45
  ny=(np.roll(height,1,0)-np.roll(height,-1,0))*.45
  norm=np.sqrt(1+nx*nx+ny*ny)
  normal=np.stack([nx/norm,ny/norm,1/norm],2)*127+128
  response=np.zeros((*x.shape,4));response[:,:,3]=smooth*255
  for channel,data in (("color",color),("normal",normal),("surface",response)):
   Image.fromarray(data.clip(0,255).astype('uint8')).save(out/(name+'-'+channel+'.png'))
if __name__=='__main__':bake(Path(sys.argv[1]))
