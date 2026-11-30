"""Read georeferenced survey photos and project them onto a metric facade."""
import json
import math
from pathlib import Path

import numpy as np
from PIL import Image, ImageOps


def pixels(path):
    with Image.open(path) as image:
        if min(image.size)<300 or image.width*image.height>68_000_000:return None
        image=ImageOps.exif_transpose(image)
        image.thumbnail((4096,4096),Image.Resampling.LANCZOS)
        return np.asarray(image.convert("RGB"))


def exif_camera(path):
    with Image.open(path) as im:
        exif=im.getexif();gps=exif.get_ifd(34853);lens=exif.get_ifd(34665)
        # A magnetic bearing or the travel direction is not the optical heading.
        if str(gps.get(16,"")).strip()!="T" or 17 not in gps:return None
        def position(parts,ref):
            d,m,s=map(float,parts)
            return (d+m/60+s/3600)*(-1 if ref in ("S","W") else 1)
        focal=float(lens.get(41989,0))
        if focal<=0:return None
        w,h=im.size
        if exif.get(274,1) in (5,6,7,8):w,h=h,w
        sensor=math.hypot(36,24)*w/math.hypot(w,h)
        return dict(file=path.name,longitude=position(gps[4],gps[3]),latitude=position(gps[2],gps[1]),
                    heading=float(gps[17]),hfov=math.degrees(2*math.atan(sensor/(2*focal))),
                    creator=exif.get(315,"Area contributor"))


def local_photos(folder,bounds):
    west,south,east,north=map(float,bounds.split(","))
    root=Path(folder)
    photos=[];skipped=0
    if not root.is_dir():return photos,{"eligibleViews":0}
    folders=[root]+sorted((p for p in root.iterdir() if p.is_dir() and not p.is_symlink()),key=lambda p:p.name)
    for collection in folders[:101]:
        manifest=collection/"cameras.json"
        if manifest.is_file():
            try:
                if manifest.stat().st_size>4_000_000:raise ValueError()
                rows=json.loads(manifest.read_text(encoding="utf-8-sig"))["images"]
                if not isinstance(rows,list):raise ValueError()
            except (OSError,ValueError,TypeError,KeyError):skipped+=1;continue
        else:
            rows=[]
            for path in sorted(collection.iterdir())[:2500]:
                if path.suffix.lower() not in (".jpg",".jpeg"):continue
                try:
                    row=exif_camera(path)
                    if row:rows.append(row)
                    else:skipped+=1
                except (OSError,ValueError,TypeError,KeyError):skipped+=1
        for r in rows[:2500]:
            try:
                path=(collection/r["file"]).resolve()
                if path.parent!=collection.resolve() or path.suffix.lower() not in (".jpg",".jpeg",".png") or not path.is_file():raise ValueError()
                lon,lat=float(r["longitude"]),float(r["latitude"])
                if not west<=lon<=east or not south<=lat<=north:continue
                fov=float(r["hfov"]);yaw=float(r["heading"]);eye=float(r.get("eyeHeight",1.8))
                pitch=float(r.get("pitch",0));roll=float(r.get("roll",0))
                if (fov!=360 and not 20<=fov<=125) or not math.isfinite(yaw) or not .5<=eye<=5 or not abs(pitch)<=90 or not abs(roll)<=180:raise ValueError()
                radial=r.get("radial",[0.,0.])
                if len(radial)!=2 or not all(math.isfinite(float(k)) and abs(float(k))<=5 for k in radial):raise ValueError()
                photos.append(dict(radial=list(map(float,radial)),lonlat=(lon,lat),fov=fov,heading=yaw%360,eyeHeight=eye,pitch=pitch,roll=roll,local=path,
                    page=str(r.get("source") or path.name)[:450],creator=str(r.get("creator") or "Area contributor")[:160],
                    license=str(r.get("license") or "Contributor supplied")[:80],date=str(r.get("date",""))[:60],
                    provider=str(r.get("provider") or "Local survey")[:60],sequence=str(r.get("sequence",""))[:100]))
            except (KeyError,ValueError,TypeError,OSError):skipped+=1
        if len(photos)>=1500:break
    return photos[:1500],{"eligibleViews":min(1500,len(photos)),"skipped":skipped}


class WallView:
    """Camera projection for an upright wall, in a frame with X along the facade."""
    def __init__(self,image,cam,eye,a,b,base,height):
        self.image=image;self.cam=cam;self.eye=eye
        self.a=np.asarray(a);self.span=np.asarray(b)-a;self.length=np.linalg.norm(self.span)
        self.normal=np.array([self.span[1],-self.span[0]])/self.length
        self.base=base;self.height=height

    def parallel(self,offset):
        shift=self.normal*offset
        return WallView(self.image,self.cam,self.eye,self.a+shift,self.a+self.span+shift,self.base,self.height)

    def rays(self,xy,width,height):
        u=(xy[:,0]+.5)/width;v=1-(xy[:,1]+.5)/height
        xz=self.a+u[:,None]*self.span
        world=np.column_stack((xz[:,0],self.base+v*self.height,xz[:,1]))
        delta=world-self.eye
        return delta/np.linalg.norm(delta,axis=1)[:,None]

    def sample(self,width,height,depth=0):
        import cv2
        u=(np.arange(width)+.5)/width;v=1-(np.arange(height)+.5)/height
        dx=self.a[0]+u[None,:]*self.span[0]+self.normal[0]*depth-self.eye[0]
        dz=self.a[1]+u[None,:]*self.span[1]+self.normal[1]*depth-self.eye[2]
        dy=self.base+v[:,None]*self.height-self.eye[1]
        yaw,pitch,roll=map(math.radians,(self.cam["heading"],self.cam.get("pitch",0),self.cam.get("roll",0)))
        right=dx*math.cos(yaw)-dz*math.sin(yaw)
        forward=dx*math.sin(yaw)+dz*math.cos(yaw)
        up=dy*math.cos(pitch)-forward*math.sin(pitch)
        front=dy*math.sin(pitch)+forward*math.cos(pitch)
        side=right*math.cos(roll)+up*math.sin(roll)
        vertical=up*math.cos(roll)-right*math.sin(roll)
        h,w=self.image.shape[:2];fov=self.cam["fov"]
        if fov==360:
            px=(np.arctan2(side,front)/(2*math.pi)+.5)*w-.5
            py=(.5-np.arctan2(vertical,np.hypot(side,front))/math.pi)*h-.5
            border=cv2.BORDER_WRAP
        else:
            if (front<=.1).any():return None
            focal=w/(2*math.tan(math.radians(fov)/2))
            x,y=side/front,vertical/front
            k1,k2=self.cam.get("radial",(0.,0.))
            radius=x*x+y*y
            distortion=1+radius*(k1+k2*radius)
            if np.any(1+3*k1*radius+5*k2*radius*radius<=0):return None
            px=w*.5-.5+focal*x*distortion;py=h*.5-.5-focal*y*distortion
            if px.min()<0 or py.min()<0 or px.max()>w-1 or py.max()>h-1:return None
            border=cv2.BORDER_REPLICATE
        return cv2.remap(self.image,px.astype("float32"),py.astype("float32"),cv2.INTER_LINEAR,borderMode=border)
