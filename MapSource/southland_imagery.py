"""Trace the licensed Southland RGB/NIR survey using only visible COG overview blocks."""
import io
import json
import math
import numpy as np
from PIL import Image
from PIL.TiffImagePlugin import ImageFileDirectory_v2
from area_catalog import fetch
from world_cover import byte_range

ROOT="https://nz-imagery.s3.ap-southeast-2.amazonaws.com/southland/southland_2023_0.25m/rgbnir/2193/"
CREDIT="Southland 2023 aerial imagery, Environment Southland, Landpro and Toitū Te Whenua Land Information New Zealand. CC BY 4.0 https://creativecommons.org/licenses/by/4.0/. Reprojected and classified into game ground-cover boundaries."
def nztm(lon,lat):
    # NZTM2000, GRS80 ellipsoid with central meridian 173 E and scale .9996.
    rad=np.radians(lat);s=np.sin(rad);c=np.cos(rad);t=np.tan(rad)**2
    e=.0066943800229;ep=e/(1-e);v=6378137/np.sqrt(1-e*s*s);cc=ep*c*c
    a=np.radians(lon-173)*c
    m=6378137*((1-e/4-3*e**2/64-5*e**3/256)*rad-(3*e/8+3*e**2/32+45*e**3/1024)*np.sin(2*rad)+(15*e**2/256+45*e**3/1024)*np.sin(4*rad)-35*e**3/3072*np.sin(6*rad))
    return (1600000+.9996*v*(a+(1-t+cc)*a**3/6+(5-18*t+t*t+72*cc-58*ep)*a**5/120),
            10000000+.9996*(m+v*np.tan(rad)*(a*a/2+(5-t+9*cc+4*cc*cc)*a**4/24+(61-58*t+t*t+600*cc-330*ep)*a**6/720)))

def acquire(directory,bounds,width,depth):
    west,south,east,north=map(float,bounds.split(","))
    if not (167.25<west<169.35 and -46.70<south<-44.62):return
    try:
        import zstandard
        catalog=fetch(ROOT+"collection.json")
        if catalog.get("license")!="CC-BY-4.0":return
        allowed={l["href"] for l in catalog["links"] if l["rel"]=="item"}
        cols,rows=math.ceil((width+230)/1.6),math.ceil((depth+230)/1.6)
        lon=west+(np.arange(cols)+.5)*(east-west)/cols
        lat=north-(np.arange(rows)+.5)*(north-south)/rows
        ex,ny=nztm(lon[None,:],lat[:,None])
        tx=np.floor((ex-1180000)/4800).astype(int)
        ty=np.floor((5046000-ny)/7200).astype(int)
        data=np.zeros((rows,cols,4),dtype="uint8");items=[]
        for ix,iy in set(zip(tx.ravel().tolist(),ty.ravel().tolist())):
            row=ord("B")+iy//5
            if not ord("A")<=row<=ord("H"):continue
            name=f"C{chr(row)}{8+ix//5:02d}_10000_{1+iy%5:02d}{1+ix%5:02d}"
            if "./"+name+".json" not in allowed:continue
            meta=fetch(ROOT+name+".json")
            l,b,r,t=meta["bbox"]
            if east<l or west>r or north<b or south>t:continue
            if meta["assets"]["visual"]["href"]!="./"+name+".tiff":continue
            url=ROOT+name+".tiff"
            raw=io.BytesIO(byte_range(url,0,65536));header=raw.read(8);d=ImageFileDirectory_v2(header)
            raw.seek(d.next);d.load(raw);tie=d[33922];pixel=d[33550][0];basew=d[256]
            while d.next and pixel*basew/d[256]<1.5:
                raw.seek(d.next);d=ImageFileDirectory_v2(header);d.load(raw)
            resolution=pixel*basew/d[256]
            if d[259]!=50000 or d[284]!=1 or d[277] not in (4,5) or d.get(317,1) not in (1,2):continue
            px=np.floor((ex-tie[3])/resolution).astype(int);py=np.floor((tie[4]-ny)/resolution).astype(int)
            valid=(px>=0)&(py>=0)&(px<d[256])&(py<d[257]); yy,xx=np.where(valid)
            tw,th=d[322],d[323];blocks=(py[valid]//th)*math.ceil(d[256]/tw)+px[valid]//tw
            for block in np.unique(blocks):
                j=int(block);n=tw*th*d[277]
                payload=byte_range(url,d[324][j],d[325][j])
                decoded=zstandard.ZstdDecompressor().decompress(payload,max_output_size=n)
                if len(decoded)!=n:raise ValueError("Invalid aerial overview block")
                tile=np.frombuffer(decoded,dtype="uint8").reshape(th,tw,d[277])
                if d.get(317,1)==2:tile=np.cumsum(tile,axis=1,dtype="uint8")
                by,bx=yy[blocks==block],xx[blocks==block]
                data[by,bx]=tile[py[by,bx]%th,px[by,bx]%tw,:4]
            items.append(dict(item=ROOT+name+".json",acquired=meta["properties"].get("start_datetime"),pixelMetres=resolution))
        if not items or np.mean(data[:,:,:3].max(axis=2)>10)<.10:return
        tags=ImageFileDirectory_v2();tags[33922]=(0.,0.,0.,west,north,0.);tags[33550]=((east-west)/cols,(north-south)/rows,0.)
        Image.fromarray(data).save(directory/"southland-ir.tif",tiffinfo=tags,compression="tiff_deflate")
        (directory/"southland-imagery.json").write_text(json.dumps(dict(credit=CREDIT,collection=ROOT+"collection.json",items=items),indent=2),encoding="utf8")
    except (ImportError,OSError,ValueError,KeyError,RuntimeError) as exc:
        print("Southland aerial reference unavailable:",exc,flush=True)
