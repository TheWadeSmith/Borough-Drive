"""Discover dated GSI aerial coverage and reproject the observed pixels into district metres."""
from concurrent.futures import ThreadPoolExecutor
from datetime import date
import io,json,math
import numpy as np
from PIL import Image,TiffImagePlugin
from area_downloads import cached,cache_entry,save_cache,fetch
TILES="https://cyberjapandata.gsi.go.jp/xyz/nendophoto"
CATALOG="https://maps.gsi.go.jp/development/ichiran.html"
def acquire(source,bounds):
    west,south,east,north=map(float,bounds.split(","))
    metres=(east-west)*111320*math.cos(math.radians((south+north)/2))
    zoom=18 if metres<880 else 17
    world=256*2**zoom
    def merc(lat):
        return (1-np.arcsinh(np.tan(np.deg2rad(lat)))/np.pi)*world/2
    rows=max(2,min(1800,math.ceil((north-south)*111070/.56)))
    cols=max(2,min(1800,math.ceil(metres/.56)))
    x=((west+(np.arange(cols)+.5)*(east-west)/cols+180)*world/360).astype(int)
    y=merc(north-(np.arange(rows)+.5)*(north-south)/rows).astype(int)
    tiles=[(i,j) for i in range(x.min()//256,x.max()//256+1) for j in range(y.min()//256,y.max()//256+1)]
    mid=(x[len(x)//2]//256,y[len(y)//2]//256)
    for yr in range(date.today().year,date.today().year-8,-1):
        def read(ij):
            a,b=ij;url=f"{TILES}{yr}/{zoom}/{a}/{b}.png"
            key=cache_entry(url);hit=cached(key,90)
            if hit:raw=hit[0]
            else:
                raw=fetch(url,800000,5,lambda _:None);save_cache(key,raw,{"name":"GSI aerial photograph","url":url,"year":yr})
            with Image.open(io.BytesIO(raw)) as im:
                if im.size!=(256,256):raise ValueError("Unexpected tile size")
                data=np.asarray(im.convert("RGBA"))
                return ij,data,url
        try:
            _,sample,_=read(mid)
            if sample[128,128,3]==0:continue
            picture=np.zeros((rows,cols,3),np.uint8);urls=[]
            with ThreadPoolExecutor(5) as pool:
                for (a,b),tile,url in pool.map(read,tiles):
                    xx=np.where(x//256==a)[0];yy=np.where(y//256==b)[0];pixels=tile[(y[yy]%256)[:,None],(x[xx]%256)[None,:]]
                    if not np.all(pixels[:,:,3]>0):raise ValueError("Incomplete coverage")
                    picture[np.ix_(yy,xx)]=pixels[:,:,:3];urls.append(url)
            tags=TiffImagePlugin.ImageFileDirectory_v2();tags.tagtype[33550]=tags.tagtype[33922]=12
            tags[33922]=(0.,0.,0.,west,north,0.);tags[33550]=((east-west)/cols,(north-south)/rows,0.)
            Image.fromarray(picture).save(source/"gsi-aerial.tif",tiffinfo=tags,compression="tiff_deflate")
            credit=dict(provider="Geospatial Information Authority of Japan",collection="annual GSI aerial photographs",year=yr,url=CATALOG,tiles=urls,nativePixelM=round(156543.0339*math.cos(math.radians(north))/2**zoom,3),terms="GSI website content terms; derived pavement and vegetation observations",licenseUrl="https://www.gsi.go.jp/kikakuchousei/kikakuchousei40182.html")
            (source/"gsi-aerial.json").write_text(json.dumps(credit,indent=2))
            return credit
        except (ValueError,OSError,RuntimeError) as exc:continue
        except Exception as exc:
            from area_downloads import ServiceError
            if not isinstance(exc,ServiceError):raise
    return None

