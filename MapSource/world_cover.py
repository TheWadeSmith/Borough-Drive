"""Read the 10 m ESA WorldCover classes in the selected rectangle from public COG tiles."""
import io,json,math,zlib
from pathlib import Path
from urllib.request import Request,urlopen
import numpy as np
from PIL.TiffImagePlugin import ImageFileDirectory_v2
from shapely.geometry import Polygon
from aerial_cover import Cover
from area_downloads import cache_entry,cached,save_cache
from area_progress import activity

def byte_range(url,start,length):
    key=cache_entry(f"{url}|{start}+{length}")
    previous=cached(key,90)
    if previous and len(previous[0])==length:return previous[0]
    req=Request(url,headers={"Range":f"bytes={start}-{start+length-1}","User-Agent":"BoroughDrive geographic area generator"})
    with urlopen(req,timeout=9) as reply:
        if reply.status!=206 or not reply.headers.get("Content-Range","").startswith(f"bytes {start}-"):raise ValueError("Range unavailable")
        data=reply.read(length+1)
    if len(data)!=length:raise ValueError("Incomplete WorldCover block")
    save_cache(key,data,{"name":"ESA WorldCover 2021"});return data

def acquire(source,bounds):
    west,south,east,north=map(float,bounds.split(","))
    pixel=3/36000
    cols=math.ceil((east-west)/pixel);rows=math.ceil((north-south)/pixel)
    if rows*cols>2_000_000:return
    xs=west+(np.arange(cols)+.5)*pixel;ys=north-(np.arange(rows)+.5)*pixel
    grid=np.zeros((rows,cols),np.uint8);urls=[]
    for ax in range(math.floor(west/3)*3,math.floor(east/3)*3+1,3):
        for ay in range(math.floor(south/3)*3,math.floor(north/3)*3+1,3):
            name=f"{'N' if ay>=0 else 'S'}{abs(ay):02d}{'E' if ax>=0 else 'W'}{abs(ax):03d}"
            url=f"https://esa-worldcover.s3.eu-central-1.amazonaws.com/v200/2021/map/ESA_WorldCover_10m_2021_v200_{name}_Map.tif"
            try:
                fp=io.BytesIO(byte_range(url,0,32768));d=ImageFileDirectory_v2(fp.read(8));fp.seek(d.next);d.load(fp)
                if (d[259],d[277],d.get(317,1))!=(8,1,1):raise ValueError("Unsupported WorldCover encoding")
                w,h=d[322],d[323];stride=math.ceil(d[256]/w)
                ox,oy=d[33922][3:5];dx,dy=d[33550][:2]
                ix=np.floor((xs-ox)/dx).astype(int);iy=np.floor((oy-ys)/dy).astype(int)
                for tx in np.unique(ix[(ix>=0)&(ix<d[256])]//w):
                    for ty in np.unique(iy[(iy>=0)&(iy<d[257])]//h):
                        i=int(tx+ty*stride);raw=byte_range(url,d[324][i],d[325][i])
                        data=zlib.decompressobj().decompress(raw,w*h+1)
                        if len(data)!=w*h:raise ValueError("Invalid WorldCover tile")
                        tile=np.frombuffer(data,np.uint8).reshape(h,w)
                        xx=np.where(ix//w==tx)[0];yy=np.where(iy//h==ty)[0]
                        grid[np.ix_(yy,xx)]=tile[np.ix_(iy[yy]%h,ix[xx]%w)]
                urls.append(url)
            except (ValueError,OSError,KeyError,IndexError,zlib.error) as e:activity("WorldCover tile unavailable: "+str(e)[:90])
    if grid.any():
        np.savez_compressed(source/"world-cover.npz",classes=grid,west=west,north=north,pixel=pixel)
        (source/"world-cover.json").write_text(json.dumps({"source":"ESA WorldCover 2021 v200, ESA WorldCover project consortium, CC BY 4.0","urls":urls,"license":"https://creativecommons.org/licenses/by/4.0/","use":"10 m broad vegetation classes; edges clipped against mapped paving and buildings"}))
        activity("Matched 10 m satellite land-cover classes")

def vegetation(source,origin,scale):
    file=source/"world-cover.npz"
    if not file.exists():return Polygon(),Polygon(),Polygon()
    with np.load(file,allow_pickle=False) as data:
        grid=data["classes"];x=(float(data["west"])-origin[0])*scale[0];z=(float(data["north"])-origin[1])*scale[1]
        dx=float(data["pixel"])*scale[0];dz=float(data["pixel"])*scale[1]
        return tuple(Cover.contour(grid==kind,x,z,dx,dz) for kind in (30,10,20))
