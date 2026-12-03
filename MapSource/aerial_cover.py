"""Estimate vegetation and roof colors from georeferenced USDA NAIP red and infrared bands."""
import json
import io
import math
from pathlib import Path
from urllib.parse import urlencode
from urllib.request import Request,urlopen
import numpy as np
from PIL import Image
from shapely import contains_xy, disjoint_subset_union_all
from shapely.geometry import box,Polygon
from shapely.ops import unary_union

SERVICE="https://imagery.nationalmap.gov/arcgis/rest/services/USGSNAIPImagery/ImageServer/exportImage"

def acquire(source,bounds,width,depth,roof_detail=False):
    # Four-metre samples keep the mesh cost bounded even in dense tree cover.
    spacing=max(.65,(max(width,depth)+230)/1600) if roof_detail else max(1.25,(max(width,depth)+230)/820)
    params=dict(bbox=bounds,bboxSR=4326,imageSR=4326,size=f"{math.ceil((width+230)/spacing)},{math.ceil((depth+230)/spacing)}",
                format="tiff",pixelType="U8",bandIds="0,1,2,3",interpolation="RSP_BilinearInterpolation",
                renderingRule=json.dumps({"rasterFunction":"None"}),adjustAspectRatio="false",f="image")
    annual="https://imagery.geoplatform.gov/iipp/rest/services/NAIP/NAIP{}_CONUS/ImageServer/exportImage"
    services=[annual.format(2023),annual.format(2022),SERVICE]
    name="roof-ortho" if roof_detail else "naip"
    path=source/(name+".tif");stamp=source/(name+"-source.txt")
    urls=[service+"?"+urlencode(params) for service in services]
    if path.exists() and stamp.exists() and any(url in stamp.read_text() for url in urls):
        try:
            with Image.open(path) as image: validate_image(image)
            return
        except (ValueError,OSError):pass
    for url in urls:
        if fetch_surface(path,stamp,url):return
    path.unlink(missing_ok=True);stamp.unlink(missing_ok=True)

def validate_image(image):
    if len(image.getbands())!=4 or 33922 not in image.tag_v2 or 33550 not in image.tag_v2:
        raise ValueError("Four-band georeferenced imagery unavailable")
    sample=np.asarray(image)[::max(1,image.height//80),::max(1,image.width//80)]
    if np.mean(sample[:,:,:3].max(axis=2)>10)<.01 or np.ptp(sample[:,:,3])<3:
        raise ValueError("No usable infrared coverage in this mosaic")

def fetch_surface(path,stamp,url):
    try:
        from area_downloads import cached,cache_entry,save_cache
        entry=cache_entry(url);saved=cached(entry,30)
        if saved:data=saved[0]
        else:
            with urlopen(Request(url,headers={"User-Agent":"BoroughDrive/1.17"}),timeout=22) as reply:data=reply.read(16_000_001)
        if len(data)>16_000_000:raise ValueError("Imagery tile exceeds size limit")
        with Image.open(io.BytesIO(data)) as image:validate_image(image)
        if not saved:save_cache(entry,data,{"name":"USDA NAIP"})
        path.write_bytes(data)
        stamp.write_text("USGS, USDA, The National Map: Orthoimagery.\n"+url+"\n")
        return True
    except (ValueError,OSError) as exc:
        print("Aerial cover unavailable. Using mapped land cover. "+str(exc),flush=True)

class Cover:
    def __init__(self,path,origin,scale,spacing=0,visible_only=False):
        self.rgb=None
        self.nir=None
        if not hasattr(path,"read") and not path.exists():return
        with Image.open(path) as im:
            tie=im.tag_v2[33922];pixel=im.tag_v2[33550]
            step=max(1,round(spacing/(pixel[0]*scale[0])))
            offset=step//2
            a=np.asarray(im)[offset::step,offset::step].astype(np.float32)
        if a.ndim!=3 or a.shape[2]!=(3 if visible_only else 4):return
        # An out-of-coverage mosaic can still be a valid, georeferenced TIFF.
        if np.count_nonzero(a[:,:,:3].max(axis=2)>10)<a.shape[0]*a.shape[1]*.01:return
        self.rgb=a[:,:,:3];self.nir=None if visible_only else a[:,:,3]
        self.x=(tie[3]-origin[0])*scale[0];self.z=(tie[4]-origin[1])*scale[1]
        self.x+=(offset+.5-step*.5)*pixel[0]*scale[0];self.z-=(offset+.5-step*.5)*pixel[1]*scale[1]
        self.dx=pixel[0]*scale[0]*step;self.dz=pixel[1]*scale[1]*step
        red=self.rgb[:,:,0];nir=self.nir
        if visible_only:
            green,blue=self.rgb[:,:,1],self.rgb[:,:,2]
            self.green=(green>red*1.15+3)&(green>blue*1.20+3)&(green>40)
            return
        self.green=(nir-red)>.25*(nir+red+1)
        self.green &= (nir>38)&(nir-red>12)
        # NAIP's infrared band alone can mark gray shingles as vegetation.
        # Require a visible green signature as well as the infrared response.
        green,blue=self.rgb[:,:,1],self.rgb[:,:,2]
        leaf_color=(green-blue>.06*(green+blue+1))&(green>red*1.015)
        strong_ir=(nir-red>.49*(nir+red+1))&(green>blue*1.05)
        self.green &= leaf_color|strong_ir

    def clear_roof_pixels(self,x,z):
        """Locations independently visible as non-vegetated in four-band imagery."""
        if self.rgb is None:return np.zeros_like(x,dtype=bool)
        i=np.floor((x-self.x)/self.dx).astype(int);j=np.floor((self.z-z)/self.dz).astype(int)
        valid=(i>=0)&(j>=0)&(i<self.rgb.shape[1])&(j<self.rgb.shape[0])
        clear=np.zeros_like(valid)
        clear[valid]=~self.green[j[valid],i[valid]] & (self.rgb[j[valid],i[valid]].max(axis=1)>20)
        return clear

    def pixel(self,x,z,fallback):
        i=math.floor((x-self.x)/self.dx);j=math.floor((self.z-z)/self.dz)
        if not (0<=i<self.rgb.shape[1] and 0<=j<self.rgb.shape[0]) or self.green[j,i]:return fallback
        value=self.rgb[j,i]
        # Shadows, nodata and displaced roof edges should not paint grass or sky onto a house.
        if value.min()<20 or max(abs(float(v)-f) for v,f in zip(value,fallback))>80:return fallback
        return tuple(int(v) for v in value)
    def trace(self, mask, tolerance):
        """Polygonize connected sample runs in survey coordinates, keeping gaps and holes."""
        runs=[]
        for row,values in enumerate(mask):
            ends=np.flatnonzero(np.diff(np.r_[False,values,False]))
            for start,end in zip(ends[::2],ends[1::2]):
                runs.append(box(self.x+start*self.dx,self.z-(row+1)*self.dz,self.x+end*self.dx,self.z-row*self.dz))
        return unary_union(runs).simplify(tolerance,preserve_topology=True) if runs else Polygon()

    def vegetation(self):
        if self.rgb is None:return Polygon()
        return self.contour(self.green,self.x,self.z,self.dx,self.dz)

    @staticmethod
    def contour(mask,x,z,dx,dz):
        # Trace the half-coverage contour between aerial samples. A cell's square
        # footprint is sampling resolution, not the outline of a lawn.
        import cv2
        spacing=min(dx,dz)
        scale=3
        mask=np.pad(mask.astype(np.float32),1)
        smooth=cv2.GaussianBlur(mask,(3,3),.60)
        dense=cv2.resize(smooth,None,fx=scale,fy=scale,interpolation=cv2.INTER_LINEAR)
        contours,tree=cv2.findContours((dense>=.5).astype(np.uint8),cv2.RETR_CCOMP,cv2.CHAIN_APPROX_SIMPLE)
        if tree is None:return Polygon()
        def ring(index):
            points=contours[index][:,0].astype(float)
            return np.column_stack((x+((points[:,0]+.5)/scale-1)*dx,
                                    z-((points[:,1]+.5)/scale-1)*dz))
        patches=[]
        for i,(_,_,child,parent) in enumerate(tree[0]):
            if parent>=0 or len(contours[i])<3:continue
            holes=[]
            while child>=0:
                if len(contours[child])>=3:holes.append(ring(child))
                child=tree[0,child,0]
            polygon=Polygon(ring(i),holes)
            if not polygon.is_valid:polygon=polygon.buffer(0)
            if polygon.area>=dx*dz:
                patches.append(polygon.simplify(spacing*.23,preserve_topology=True))
        # Aerial contours are mostly separate islands. Dissolve only the
        # connected subsets so isolated vegetation patches skip the global overlay.
        return disjoint_subset_union_all(patches) if patches else Polygon()

    def path_surface(self, corridor, *, max_spacing=2, verify_mineral=False):
        """Follow visible neutral, non-vegetated pavement around a mapped pedestrian alignment."""
        if self.rgb is None or corridor.is_empty or max(self.dx,self.dz)>max_spacing:return Polygon()
        x0,z0,x1,z1=corridor.bounds
        i=max(0,math.floor((x0-self.x)/self.dx));j=max(0,math.floor((self.z-z1)/self.dz))
        k=min(self.green.shape[1],math.ceil((x1-self.x)/self.dx));l=min(self.green.shape[0],math.ceil((self.z-z0)/self.dz))
        if k<=i or l<=j:return Polygon()
        rgb=self.rgb[j:l,i:k]
        neutral=(rgb.max(axis=2)-rgb.min(axis=2)<39)&(rgb.mean(axis=2)>55)&(~self.green[j:l,i:k])
        if verify_mineral:
            # Shaded turf can be neutral in RGB while still reflecting near infrared.
            if self.nir is None:return Polygon()
            red=rgb[:,:,0];nir=self.nir[j:l,i:k]
            neutral &= (nir>0)&(nir-red<.23*(nir+red+1))
        allowed=contains_xy(corridor,(self.x+(np.arange(i,k)+.5)*self.dx)[None,:],
                            (self.z-(np.arange(j,l)+.5)*self.dz)[:,None])
        boxes=[]
        for row,line in enumerate(neutral & allowed,j):
            ends=np.flatnonzero(np.diff(np.r_[False,line,False]))
            for a,b in zip(ends[::2],ends[1::2]):
                boxes.append(box(self.x+(i+a)*self.dx,self.z-(row+1)*self.dz,
                                 self.x+(i+b)*self.dx,self.z-row*self.dz))
        return unary_union(boxes).intersection(corridor).simplify(.25) if boxes else Polygon()
    def lawn_growth(self, footprint):
        """Complement a grass survey within admitted margins using colour and infrared."""
        if self.rgb is None or self.nir is None or footprint.is_empty or max(self.dx,self.dz)>2.5:
            return Polygon()
        x0,z0,x1,z1=footprint.bounds
        i=max(0,math.floor((x0-self.x)/self.dx));j=max(0,math.floor((self.z-z1)/self.dz))
        k=min(self.green.shape[1],math.ceil((x1-self.x)/self.dx))
        l=min(self.green.shape[0],math.ceil((self.z-z0)/self.dz))
        if k<=i or l<=j:
            return Polygon()
        r,g,b=self.rgb[j:l,i:k].transpose(2,0,1)
        nir=self.nir[j:l,i:k]
        plants=(g>r*1.065)&(g>=b*1.05)&(g>45)&(nir>110)&(nir-r>.30*(nir+r+1))
        traced=self.contour(plants,self.x+i*self.dx,self.z-j*self.dz,self.dx,self.dz)
        # A mixed footprint intersected with an empty raster trace can fail in GEOS.
        return traced if traced.is_empty else traced.intersection(footprint)

    def exposed_play_surface(self, footprint):
        """Trace distinct exposed tan cover inside a mapped play area; its material is unspecified."""
        if self.rgb is None or self.nir is None or footprint.is_empty or max(self.dx,self.dz)>2.5:
            return Polygon()
        x0,z0,x1,z1=footprint.bounds
        i=max(0,math.floor((x0-self.x)/self.dx));j=max(0,math.floor((self.z-z1)/self.dz))
        k=min(self.green.shape[1],math.ceil((x1-self.x)/self.dx))
        l=min(self.green.shape[0],math.ceil((self.z-z0)/self.dz))
        if k<=i or l<=j:
            return Polygon()
        r,g,b=self.rgb[j:l,i:k].transpose(2,0,1)
        nir=self.nir[j:l,i:k]
        warm=(r>=112)&(r>=g+2)&(g>=b+8)&(r-b<41)
        bare=(nir>32)&(nir-r<.28*(nir+r+1))&~self.green[j:l,i:k]
        if np.count_nonzero(warm&bare)<3:
            return Polygon()
        traced=self.contour(warm&bare,self.x+i*self.dx,self.z-j*self.dz,self.dx,self.dz)
        return traced if traced.is_empty else traced.intersection(footprint)

    def crown_peaks(self,surface,ground):
        """A green patch must also stand above ground in the independent surface survey."""
        if self.rgb is None or surface is None or surface.data is None:return
        import cv2
        # Work on the aerial grid. Only support a crown if adjacent samples
        # also rise above the terrain, to reject poles and isolated returns.
        xs=self.x+(np.arange(self.green.shape[1])+.5)*self.dx
        zs=self.z-(np.arange(self.green.shape[0])+.5)*self.dz
        cols=np.floor((xs-surface.x)/surface.dx).astype(int)
        rows=np.floor((surface.z-zs)/surface.dz).astype(int)
        raw=surface.data[np.clip(rows,0,surface.data.shape[0]-1)[:,None],np.clip(cols,0,surface.data.shape[1]-1)]
        gx=np.clip((xs-ground.x)/ground.step,0,ground.values.shape[1]-1.001)
        gz=np.clip((zs-ground.z)/ground.step,0,ground.values.shape[0]-1.001)
        i=gx.astype(int);j=gz.astype(int)[:,None];u=gx-i;t=gz[:,None]-j
        v=ground.values
        a,b,c,d=v[j,i],v[j,i+1],v[j+1,i],v[j+1,i+1]
        terrain=a+np.where(u>=t,u*(b-a)+t*(d-b),t*(c-a)+u*(d-c))
        h=raw-terrain-ground.datum
        valid=self.green & np.isfinite(h) & (h>3) & (h<40)
        valid &= ((rows>=0)&(rows<surface.data.shape[0]))[:,None] & ((cols>=0)&(cols<surface.data.shape[1]))
        heights=np.where(valid,h,0).astype(np.float32)
        support=cv2.boxFilter(valid.astype(np.float32),-1,(3,3),normalize=False)
        peaks=(heights>4.5)&(support>=6)&(heights==cv2.dilate(heights,np.ones((7,7),np.uint8)))
        rr,cc=np.nonzero(peaks)
        for k in np.argsort(-heights[rr,cc],kind="stable"):
            yield float(xs[cc[k]]),float(zs[rr[k]]),float(heights[rr[k],cc[k]])

    def roof(self,poly):
        return self.surface_color(poly,45)

    def surface_color(self,poly,min_area=2):
        if self.rgb is None or poly.area<min_area:return None
        x0,z0,x1,z1=poly.bounds
        i=max(0,math.floor((x0-self.x)/self.dx));j=max(0,math.floor((self.z-z1)/self.dz))
        end_i=min(self.rgb.shape[1],math.ceil((x1-self.x)/self.dx));end_j=min(self.rgb.shape[0],math.ceil((self.z-z0)/self.dz))
        if end_i<=i or end_j<=j:return None
        xs=self.x+(np.arange(i,end_i)+.5)*self.dx;zs=self.z-(np.arange(j,end_j)+.5)*self.dz
        inside=contains_xy(poly,xs[None,:],zs[:,None]) & ~self.green[j:end_j,i:end_i]
        pixels=self.rgb[j:end_j,i:end_i][inside]
        if len(pixels)<3:return None
        return tuple(int(v) for v in np.clip(np.median(pixels,axis=0),55,208))

