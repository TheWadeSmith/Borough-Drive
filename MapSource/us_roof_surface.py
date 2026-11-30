"""Discover a covering USGS 3DEP survey and rasterize roof returns in district coordinates."""
import io
import json
import math
import re
from collections import Counter
from concurrent.futures import ThreadPoolExecutor
from urllib.request import Request, urlopen

import numpy as np
from PIL import Image, TiffImagePlugin

CATALOG = "https://usgs.entwine.io/boundaries/resources.geojson"
RADIUS = 6378137


def read(url, limit):
    with urlopen(Request(url, headers={"User-Agent": "BoroughDrive/1.16 (map generation)"}), timeout=18) as response:
        data = response.read(limit + 1)
    if len(data) > limit:
        raise ValueError("Unexpectedly large survey tile")
    return data


def mercator(lon, lat):
    return RADIUS * np.radians(lon), RADIUS * np.arcsinh(np.tan(np.radians(lat)))


def covering_surveys(bounds):
    from shapely.geometry import box, shape
    extent=box(*bounds)
    candidates=[]
    for item in json.loads(read(CATALOG,24_000_000))["features"]:
        name=item["properties"]["name"]
        if not re.fullmatch(r"[A-Za-z0-9_().-]+",name):continue
        area=shape(item["geometry"])
        if not area.is_valid or not area.covers(extent.centroid):continue
        covered=area.intersection(extent).area/extent.area
        years=[int(x) for x in re.findall(r"(?:19|20)\d{2}",name)]
        years.extend(2000+int(x) for x in re.findall(r"[_-][DB](\d{2})(?:[_-]|$)",name))
        candidates.append((round(covered,2),max(years,default=0),name))
    return [name for _,_,name in sorted(candidates,reverse=True)]

def acquire(source,bounds,width,depth):
    import hashlib
    from zipfile import ZipFile,BadZipFile
    from area_downloads import cache_entry,cached,save_cache
    terrain=next(source.glob("*-3dep.tif"),None)
    if terrain is None:return
    entry=cache_entry("3dep-roofs-v2|"+bounds+"|"+hashlib.sha256(terrain.read_bytes()).hexdigest())
    names=("roof-surface.tif","roof-surface.json","vegetation-returns.npz","ground-control.npz")
    prior=cached(entry,30)
    if prior:
        try:
            with ZipFile(io.BytesIO(prior[0])) as pack:files={n:pack.read(n) for n in names}
            for name,data in files.items():(source/name).write_bytes(data)
            print("Reusing classified roof and vegetation survey",flush=True);return
        except (BadZipFile,KeyError,OSError):pass
    build_surface(source,bounds,width,depth)
    if all((source/name).is_file() for name in names):
        buffer=io.BytesIO()
        with ZipFile(buffer,"w") as pack:
            for name in names:pack.write(source/name,name)
        save_cache(entry,buffer.getvalue(),{"name":"USGS roof and vegetation survey"})

def build_surface(source, bounds, width, depth):
    west, south, east, north = map(float, bounds.split(","))
    if not (-180<=west<east<=-60 and 18<=south<north<=73):
        return
    target = source / "roof-surface.tif"
    meta = source / "roof-surface.json"
    valid_roof=False
    if target.exists() and meta.exists():
        saved=json.loads(meta.read_text())
        valid_roof=saved.get("bounds")==bounds and saved.get("catalog")==CATALOG and saved.get("cellMetres")==.75
        if valid_roof and (source/"vegetation-returns.npz").exists():
            with np.load(source/"vegetation-returns.npz",allow_pickle=False) as saved_veg:
                if "samples" in saved_veg and str(saved_veg["bounds"])==bounds:return
    if not valid_roof:
        target.unlink(missing_ok=True);meta.unlink(missing_ok=True)
        (source/"vegetation-returns.npz").unlink(missing_ok=True)
    try:
        import laspy
        for dataset in covering_surveys((west,south,east,north))[:4]:
            service="https://usgs-lidar-public.s3.amazonaws.com/"+dataset
            try:manifest=json.loads(read(service+"/ept.json",150_000))
            except (OSError,ValueError):continue
            if str(manifest.get("srs",{}).get("horizontal"))=="3857" and manifest.get("dataType")=="laszip":break
        else:
            print("No supported USGS point-cloud survey covers this area.",flush=True)
            return
        bounds3 = manifest["bounds"]
        base = np.asarray(bounds3[:3])
        span = np.asarray(bounds3[3:]) - base
        lower = np.array([*mercator(west, south), -550.])
        upper = np.array([*mercator(east, north), 7000.])
        max_depth = max(0,math.ceil(math.log2(span[0]*math.cos(math.radians(south))/(manifest["span"]*.95))))
        def touches(key):
            d, x, y, z = map(int, key.split("-"))
            step = span/(2**d)
            edge = base + np.array([x,y,z])*step
            return d <= max_depth and np.all(edge<=upper) and np.all(edge+step>=lower)
        blocks = []
        pending = ["0-0-0-0"]
        while pending:
            subtree = pending.pop()
            hierarchy = json.loads(read(f"{service}/ept-hierarchy/{subtree}.json", 8_000_000))
            for key, n in hierarchy.items():
                if not touches(key): continue
                if n == -1 and key != subtree: pending.append(key)
                elif n > 0: blocks.append(key)
        cols, rows = math.ceil((width+230)/.75), math.ceil((depth+230)/.75)
        dx, dy = (east-west)/cols, (north-south)/rows
        surface = np.full((rows,cols), -9999., dtype=np.float32)
        singles = np.full_like(surface, -9999.)
        # Keep the actual lowest and highest classified woody returns in each four-cell block.
        shape_veg=((rows+3)//4,(cols+3)//4)
        veg_top=np.full(shape_veg,-np.inf,np.float32);veg_low=np.full(shape_veg,np.inf,np.float32)
        classes = Counter()
        ground_checks=[];sample_blocks=[]
        def tile(key):
            cloud = laspy.read(io.BytesIO(read(f"{service}/ept-data/{key}.laz", 20_000_000)))
            x, y = np.asarray(cloud.x), np.asarray(cloud.y)
            keep = (x>=lower[0]) & (x<upper[0]) & (y>=lower[1]) & (y<upper[1])
            if hasattr(cloud, "withheld"): keep &= ~np.asarray(cloud.withheld,dtype=bool)
            kind = np.asarray(cloud.classification)
            class_counts = np.bincount(kind[keep].astype(int),minlength=1)
            gi=np.flatnonzero(keep & (kind==2))
            gi=gi[::max(1,len(gi)//24)][:24]
            ground_points=np.column_stack((np.degrees(x[gi]/RADIUS),np.degrees(np.arctan(np.sinh(y[gi]/RADIUS))),np.asarray(cloud.z)[gi]))
            woody=keep & ((kind==4)|(kind==5))
            gx=(np.degrees(x[woody]/RADIUS)-west)/(dx*4)
            gy=(north-np.degrees(np.arctan(np.sinh(y[woody]/RADIUS))))/(dy*4)
            vc=np.clip(gx.astype(int),0,shape_veg[1]-1);vr=np.clip(gy.astype(int),0,shape_veg[0]-1)
            vh=np.asarray(cloud.z)[woody]
            # Keep an actual return in every occupied 3 x 3 x 2.5 m volume.
            keys=(vr*shape_veg[1]+vc).astype(np.int64)*8192+np.floor(vh/2.5).astype(int)+512
            _,first=np.unique(keys,return_index=True)
            veg=(vr,vc,vh,np.column_stack((gx[first],gy[first],vh[first])).astype(np.float32))
            # Some 3DEP surveys classify only ground. Single unclassified returns
            # may describe roofs; the baker checks the footprint, independent
            # building heights or multispectral imagery, and surface fit.
            keep &= (kind == 6) | ((kind <= 1) & (cloud.number_of_returns == 1))
            lon = np.degrees(x[keep]/RADIUS)
            lat = np.degrees(np.arctan(np.sinh(y[keep]/RADIUS)))
            c = np.clip(((lon-west)/dx).astype(int),0,cols-1)
            r = np.clip(((north-lat)/dy).astype(int),0,rows-1)
            return r,c,np.asarray(cloud.z)[keep],kind[keep]==6,class_counts,ground_points,veg
        from area_progress import activity
        tile_keys=sorted(set(blocks))
        activity(f"Reading {len(tile_keys)} roof and vegetation survey tiles")
        with ThreadPoolExecutor(max_workers=4) as pool:
            for tile_number,(r,c,heights,roof,counts,checks,veg) in enumerate(pool.map(tile,tile_keys),1):
                vr,vc,vh,samples=veg
                if len(samples):sample_blocks.append(samples)
                np.maximum.at(veg_top,(vr,vc),vh);np.minimum.at(veg_low,(vr,vc),vh)
                np.maximum.at(surface,(r[roof],c[roof]),heights[roof])
                np.maximum.at(singles,(r[~roof],c[~roof]),heights[~roof])
                classes.update({i:int(n) for i,n in enumerate(counts) if n})
                if checks.size:ground_checks.append(checks)
                if tile_number%max(1,len(tile_keys)//8)==0 or tile_number==len(tile_keys):
                    activity(f"Processed {tile_number} of {len(tile_keys)} roof and vegetation survey tiles")
        # Compare independent ground elevations to reject wrong units or vertical datums.
        terrain_path=next(source.glob("*-3dep.tif"),None)
        if terrain_path is None or not ground_checks:raise ValueError("No independent vertical control")
        with Image.open(terrain_path) as dtm:
            tie=dtm.tag_v2[33922];pix=dtm.tag_v2[33550];terrain=np.asarray(dtm)
            gx,gy,gz=np.vstack(ground_checks).T
            col=np.clip(((gx-tie[3])/pix[0]).astype(int),0,dtm.width-1)
            row=np.clip(((tie[4]-gy)/pix[1]).astype(int),0,dtm.height-1)
            errors=gz-terrain[row,col];errors=errors[np.isfinite(errors)]
        if not len(errors) or abs(np.median(errors))>5 or np.median(np.abs(errors-np.median(errors)))>3.5:
            raise ValueError("Survey heights disagree with terrain")
        bias=float(np.median(errors))
        np.savez_compressed(source/"ground-control.tmp.npz",points=np.column_stack((gx,gy,gz)),source=service+"/ept.json")
        (source/"ground-control.tmp.npz").replace(source/"ground-control.npz")
        samples=np.vstack(sample_blocks) if sample_blocks else np.empty((0,3),np.float32)
        keys=(samples[:,1].astype(np.int64)*shape_veg[1]+samples[:,0].astype(np.int64))*8192+np.floor(samples[:,2]/2.5).astype(int)+512
        samples=samples[np.unique(keys,return_index=True)[1]];samples[:,2]-=bias
        np.savez_compressed(source/"vegetation-returns.tmp.npz",top=veg_top-bias,low=veg_low-bias,samples=samples,
                            west=west,north=north,dx=dx*4,dy=dy*4,bounds=bounds,source=service+"/ept.json")
        (source/"vegetation-returns.tmp.npz").replace(source/"vegetation-returns.npz")
        classified = bool((surface > -9998.).any())
        if not classified: surface = singles
        good = surface > -9998.
        if not good.any():
            print("No classified roof returns in the requested area.",flush=True)
            return
        surface[good]-=bias
        tags = TiffImagePlugin.ImageFileDirectory_v2()
        tags[34264]=(dx,0.,0.,west, 0.,-dy,0.,north, 0.,0.,1.,0., 0.,0.,0.,1.)
        tags[34735]=(1,1,0,3, 1024,0,1,2, 1025,0,1,1, 2048,0,1,4326)
        Image.fromarray(surface).save(target,tiffinfo=tags,compression="tiff_deflate")
        meta.write_text(json.dumps(dict(url=service+"/ept.json",source="USGS 3DEP "+dataset,catalog=CATALOG,bounds=bounds,
            groundBiasMetres=round(bias,3),classified=classified,cells=int(good.sum()),classCounts=dict(classes),cellMetres=.75,tiles=len(set(blocks))),indent=2))
        print(f"USGS roofs: {good.sum()} occupied cells; building-classified={classified}",flush=True)
    except (ImportError, OSError, ValueError, KeyError, RuntimeError) as exc:
        if not valid_roof:
            target.unlink(missing_ok=True);meta.unlink(missing_ok=True)
        print("USGS roof survey unavailable:",exc,flush=True)
