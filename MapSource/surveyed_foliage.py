"""Measure canopy height at a separately mapped tree position."""
import numpy as np

class Heights:
    def __init__(self,path,origin,scale):
        self.top=None
        if not path.is_file():return
        with np.load(path,allow_pickle=False) as values:
            self.top=values["top"]
            self.dx=float(values["dx"])*scale[0];self.dz=float(values["dy"])*scale[1]
            self.west=(float(values["west"])-origin[0])*scale[0]
            self.north=(float(values["north"])-origin[1])*scale[1]

    def at(self,x,z,ground):
        if self.top is None:return None
        row=int(np.floor((self.north-z)/self.dz));col=int(np.floor((x-self.west)/self.dx))
        if not 0<=row<self.top.shape[0] or not 0<=col<self.top.shape[1]:return None
        sample=self.top[row,col]
        if not np.isfinite(sample):return None
        height=float(sample)-ground.measured_height(x,z)-ground.datum
        return height if 2.0<=height<=45 else None

    def crowns(self,ground):
        """Distinct peaks in contiguous, classified medium/high vegetation returns."""
        if self.top is None:return
        import cv2
        valid=np.isfinite(self.top)
        if not valid.any():return
        z=self.north-(np.arange(self.top.shape[0])+.5)*self.dz
        x=self.west+(np.arange(self.top.shape[1])+.5)*self.dx
        # Sample the measured triangular terrain grid in survey coordinates.
        v=ground.values
        gx=np.clip((x-ground.x)/ground.step,0,v.shape[1]-1.000001)
        gz=np.clip((z-ground.z)/ground.step,0,v.shape[0]-1.000001)
        i=gx.astype(int);j=gz.astype(int)[:,None];u=gx-i;t=gz[:,None]-j
        a,b,c,d=v[j,i],v[j,i+1],v[j+1,i],v[j+1,i+1]
        terrain=a+np.where(u>=t,u*(b-a)+t*(d-b),t*(c-a)+u*(d-c))
        h=np.where(valid,self.top-ground.datum-terrain,0).astype(np.float32)
        support=cv2.boxFilter(((h>=3)&(h<=45)).astype(np.float32),-1,(3,3),normalize=False,borderType=cv2.BORDER_CONSTANT)
        radius=max(1,int(np.ceil(4/min(self.dx,self.dz))))
        kernel=cv2.getStructuringElement(cv2.MORPH_ELLIPSE,(2*radius+1,2*radius+1))
        peaks=(h>=5)&(h<=45)&(support>=5)&(h==cv2.dilate(h,kernel))
        rows,cols=np.nonzero(peaks)
        for k in np.argsort(-h[rows,cols],kind="stable"):
            r,c=rows[k],cols[k]
            yield float(x[c]),float(z[r]),float(h[r,c])
