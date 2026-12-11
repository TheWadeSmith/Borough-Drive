"""Recover hosted map and terrain downloads independently during area creation."""
import gzip
import hashlib
import io
import json
import math
import os
import tempfile
import time
import zlib
import xml.etree.ElementTree as ET
from http.client import HTTPException
from pathlib import Path
from urllib.error import HTTPError
from urllib.parse import urlencode, urlsplit
from urllib.request import Request, urlopen
from zipfile import BadZipFile, ZIP_DEFLATED, ZIP_STORED, ZipFile

import numpy as np
from PIL import Image, TiffImagePlugin


TERRARIUM = "https://s3.amazonaws.com/elevation-tiles-prod/terrarium"
TERRAIN_CREDITS = "https://github.com/tilezen/joerd/blob/master/docs/attribution.md"
TERRAIN_NAME = "Mapzen Terrain Tiles on AWS Open Data"


TERRAIN_ATTRIBUTION = """• ArcticDEM terrain data DEM(s) were created from DigitalGlobe, Inc., imagery and
  funded under National Science Foundation awards 1043681, 1559691, and 1542736;
• Australia terrain data © Commonwealth of Australia (Geoscience Australia) 2017;
• Austria terrain data © offene Daten Österreichs – Digitales Geländemodell (DGM)
  Österreich;
• Canada terrain data contains information licensed under the Open Government
  Licence – Canada;
• Europe terrain data produced using Copernicus data and information funded by the
  European Union - EU-DEM layers;
• Global ETOPO1 terrain data U.S. National Oceanic and Atmospheric Administration
• Mexico terrain data source: INEGI, Continental relief, 2016;
• New Zealand terrain data Copyright 2011 Crown copyright (c) Land Information New
  Zealand and the New Zealand Government (All rights reserved);
• Norway terrain data © Kartverket;
• United Kingdom terrain data © Environment Agency copyright and/or database right
  2015. All rights reserved;
• United States 3DEP (formerly NED) and global GMTED2010 and SRTM terrain data
  courtesy of the U.S. Geological Survey."""


class ServiceError(Exception):
    """A network or payload error for which an alternate source can be tried."""
    status = None


def fetch(url, limit, timeout, activity, *, transfer_budget=None):
    host = urlsplit(url).hostname
    request = Request(url, headers={"User-Agent": "Borough Drive area generator/1.19"})
    try:
        with urlopen(request, timeout=timeout) as reply:
            data = bytearray()
            started = last = time.monotonic()
            if transfer_budget is not None:
                transfer_budget.check_length(reply.headers.get("Content-Length"))
            while chunk := (reply.read(131072) if transfer_budget is None else transfer_budget.read(reply, 131072)):
                data.extend(chunk)
                now = time.monotonic()
                if len(data) > limit or now-started > timeout*2:
                    raise ServiceError(f"{host} exceeded the download limit")
                if now-last >= 5:
                    activity(f"Received {len(data)/1048576:.1f} MB from {host}")
                    last = now
            return bytes(data)
    except HTTPError as exc:
        exc.close()
        error=ServiceError(f"{host} returned HTTP {exc.code}")
        error.status=exc.code
        raise error from exc
    except (OSError, HTTPException) as exc:
        raise ServiceError(f"{host} did not complete the download ({type(exc).__name__})") from exc


def cached(path, days, *, max_bytes=None):
    if not path:
        return None
    try:
        if time.time()-path.stat().st_mtime <= days*86400:
            with ZipFile(path) as entry:
                if max_bytes is not None and (entry.getinfo("data").file_size > max_bytes
                                              or entry.getinfo("source.json").file_size > 4096):
                    return None
                return entry.read("data"), json.loads(entry.read("source.json"))
    except (OSError, BadZipFile, KeyError, ValueError, EOFError, RuntimeError, zlib.error):
        pass
    return None


def save_cache(path, data, info, *, budget=160 * 1024 * 1024, compress=False):
    if not path or len(data) >= budget:
        return
    tmp = None
    try:
        path.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.NamedTemporaryFile(dir=path.parent, suffix=".part", delete=False) as file:
            tmp = Path(file.name)
            with ZipFile(file, "w", ZIP_DEFLATED if compress else ZIP_STORED,
                         compresslevel=1 if compress else None) as entry:
                entry.writestr("data", data)
                entry.writestr("source.json", json.dumps(info))
        os.replace(tmp, path)
        # Multiple players may share this cache. Published entries are immutable
        # during reads and writers use separate temporary files.
        entries = []
        for item in path.parent.glob("*.cache"):
            try:
                stat = item.stat()
                entries.append((stat.st_mtime, stat.st_size, item))
            except FileNotFoundError:
                continue
        size = 0
        for _, length, old in sorted(entries, reverse=True):
            size += length
            if size > budget:
                try:
                    old.unlink(missing_ok=True)
                except PermissionError:
                    continue
    except OSError:
        pass  # A read-only or full cache must not stop a build.
    finally:
        if tmp:
            try:
                tmp.unlink(missing_ok=True)
            except OSError:
                pass


def cache_folder():
    if os.getenv("BOROUGH_AREA_CACHE_DISABLED") == "1":
        return None
    folder = os.getenv("BOROUGH_AREA_CACHE")
    if not folder and os.getenv("LOCALAPPDATA"):
        folder = str(Path(os.environ["LOCALAPPDATA"])/"Borough Drive"/"AreaDownloads")
    return Path(folder) if folder else None


def cache_entry(url):
    folder = cache_folder()
    if folder:
        return folder/(hashlib.sha256(url.encode()).hexdigest()+".cache")


def osm_document(raw):
    try:
        doc = ET.fromstring(raw)
    except ET.ParseError as exc:
        raise ServiceError("the response was not a complete OSM extract") from exc
    if doc.tag != "osm" or doc.find("remark") is not None or doc.find("error") is not None:
        raise ServiceError("the map service returned an incomplete extract")
    return doc


def street_quadrants(url,bounds,activity):
    west,south,east,north=map(float,bounds.split(","))
    features={}
    urls=[]

    def split(x0,y0,x1,y1,depth):
        mx,my=(x0+x1)/2,(y0+y1)/2
        for left,right in ((x0,mx),(mx,x1)):
            for bottom,top in ((y0,my),(my,y1)):
                read_tile(left,bottom,right,top,depth)

    def read_tile(x0,y0,x1,y1,depth):
        tile=",".join(f"{v:.8f}" for v in (x0,y0,x1,y1))
        endpoint=url.split("?")[0]+"?"+urlencode({"bbox":tile})
        key=cache_entry(endpoint)
        saved=cached(key,2)
        if saved:
            try:
                part=osm_document(saved[0])
            except ServiceError:
                saved=None
        if not saved:
            try:
                raw=fetch(endpoint,24*1024*1024,18,activity)
                part=osm_document(raw)
                save_cache(key,raw,{"url":endpoint})
            except ServiceError as error:
                if depth>=3 or not (error.status==400 or "exceeded the download limit" in str(error)):
                    raise
                split(x0,y0,x1,y1,depth+1)
                return
        for feature in part:
            if feature.tag not in ("node","way","relation"):continue
            identity=(feature.tag,feature.attrib["id"])
            current=features.get(identity)
            if current is None or int(feature.get("version",0))>int(current.get("version",0)):
                features[identity]=feature
        urls.append(endpoint)

    split(west,south,east,north,1)
    doc=ET.Element("osm",version="0.6",generator="Borough Drive")
    ET.SubElement(doc,"bounds",minlon=str(west),minlat=str(south),maxlon=str(east),maxlat=str(north))
    for kind in ("node","way","relation"):
        doc.extend(feature for (tag,_),feature in features.items() if tag==kind)
    return gzip.compress(ET.tostring(doc,encoding="utf-8"),mtime=0),{"name":"OpenStreetMap","tiles":urls}


def street_data(url, bounds, activity):
    west,south,east,north = bounds.split(",")
    bbox = ",".join((south,west,north,east))
    # Include the same mapped features and their referenced members on failover.
    query = f"[out:xml][timeout:25];(way({bbox});rel[type=restriction]({bbox});rel[building]({bbox});rel[natural=water]({bbox});node({bbox}););(._;>>;);out body;"
    suffix = "?"+urlencode({"data":query})
    backup = "https://overpass-api.de/api/interpreter"+suffix
    alternate = "https://overpass.private.coffee/api/interpreter"+suffix
    errors = []
    for name, endpoint, timeout in (("OpenStreetMap",url,16),("Overpass",backup,32),("Private.coffee Overpass",alternate,32)):
        if errors:
            activity(f"{errors[-1]}. Trying {name} for the street map")
        try:
            data = fetch(endpoint,48*1024*1024,timeout,activity)
            osm_document(data)
            return gzip.compress(data,mtime=0), {"name":name,"url":endpoint}
        except ServiceError as exc:
            errors.append(str(exc))
            if endpoint==url and exc.status in (None,400,408,502,504):
                activity(f"{exc}. Trying four smaller OpenStreetMap extracts for the same area")
                try:
                    return street_quadrants(url,bounds,activity)
                except ServiceError as tile_error:
                    errors.append(str(tile_error))
    raise ValueError("Street map unavailable. "+"; ".join(errors)+". Retry this area when a map service responds.")


def tiled_terrain(bounds, width, height, activity, spacing=10):
    west,south,east,north = map(float,bounds.split(","))
    latitude = math.radians((south+north)/2)
    zoom = min(14,round(math.log2(156543.0339*math.cos(latitude)/spacing)))
    pixels = 256*(2**zoom)
    dx,dy = (east-west)/width,(north-south)/height
    lon = west+(np.arange(width)+.5)*dx
    lat = np.deg2rad(north-(np.arange(height)+.5)*dy)
    x = (lon+180)/360*pixels-.5
    y = (1-np.arcsinh(np.tan(lat))/np.pi)*.5*pixels-.5
    x0,x1 = int(np.floor(x.min()))//256,(int(np.floor(x.max()))+1)//256
    y0,y1 = int(np.floor(y.min()))//256,(int(np.floor(y.max()))+1)//256
    mosaic = np.empty(((y1-y0+1)*256,(x1-x0+1)*256),dtype=np.float32)
    urls = []
    for ty in range(y0,y1+1):
        for tx in range(x0,x1+1):
            url = f"{TERRARIUM}/{zoom}/{tx % (2**zoom)}/{ty}.png"
            try:
                with Image.open(io.BytesIO(fetch(url,1024*1024,12,activity))) as image:
                    if image.format!="PNG" or image.size!=(256,256) or image.mode not in ("RGB","RGBA"):
                        raise ServiceError("invalid elevation tile")
                    rgb = np.asarray(image.convert("RGB"),dtype=np.float32)
            except (OSError,ValueError) as exc:
                raise ServiceError("unreadable elevation tile") from exc
            row,col = (ty-y0)*256,(tx-x0)*256
            elevations = rgb[:,:,0]*256+rgb[:,:,1]+rgb[:,:,2]/256-32768
            elevations[(elevations < -500) | (elevations > 9000)] = np.nan
            mosaic[row:row+256,col:col+256] = elevations
            urls.append(url)
    x -= x0*256
    y -= y0*256
    ix,iy = np.floor(x).astype(int),np.floor(y).astype(int)[:,None]
    fx,fy = x-ix,y[:,None]-iy
    z = (1-fy)*((1-fx)*mosaic[iy,ix]+fx*mosaic[iy,ix+1])+fy*((1-fx)*mosaic[iy+1,ix]+fx*mosaic[iy+1,ix+1])
    missing=~np.isfinite(z)
    resolutions=[zoom]
    if missing.any():
        if spacing>=80:raise ServiceError("No measured elevation covers this district at the available resolutions")
        coarse,info=tiled_terrain(bounds,width,height,activity,spacing*2)
        with Image.open(io.BytesIO(coarse)) as image:z[missing]=np.asarray(image)[missing]
        urls.extend(info["tiles"]);resolutions.extend(info["zoomLevels"])
    tags = TiffImagePlugin.ImageFileDirectory_v2()
    tags.tagtype[33550] = tags.tagtype[33922] = 12  # DOUBLE
    tags[33550],tags[33922] = (dx,dy,0.),(0.,0.,0.,west,north,0.)
    tags.tagtype[34735] = 3  # SHORT: geographic, PixelIsArea, EPSG:4326
    tags[34735] = (1,1,0,3,1024,0,1,2,1025,0,1,1,2048,0,1,4326)
    encoded = io.BytesIO()
    Image.fromarray(z.astype(np.float32)).save(encoded,format="TIFF",tiffinfo=tags)
    return encoded.getvalue(), {"name":TERRAIN_NAME,"tiles":urls,"zoomLevels":resolutions,"filledAtCoarserZoom":int(missing.sum()),"attribution":TERRAIN_CREDITS}


def validate_terrain(data):
    try:
        with Image.open(io.BytesIO(data)) as image:
            if image.format!="TIFF" or (33922 not in image.tag_v2 and 34264 not in image.tag_v2):
                raise ServiceError("the response was not georeferenced terrain")
            if max(image.size)>4096 or min(image.size)<2:
                raise ServiceError("unexpected terrain dimensions")
            values=np.asarray(image)
            if values.ndim!=2 or not np.any(np.isfinite(values)&(values>=-500)&(values<=9000)):
                raise ServiceError("no usable ground heights in the returned raster")
    except (OSError,ValueError,Image.DecompressionBombError) as exc:
        raise ServiceError("the elevation service returned an unreadable raster") from exc


def regional_surface(bounds, local_surface=None):
    from copernicus_dem import NAME as copernicus_name, acquire as copernicus_terrain, valid_cached_crop
    entry=cache_entry("copernicus-glo30-v2:"+bounds)
    for saved in (local_surface,cached(entry,30,max_bytes=8*1024*1024)):
        if not (saved and isinstance(saved[1],dict) and saved[1].get("name")==copernicus_name
                and saved[1].get("bounds")==bounds and saved[1].get("gridVersion")==2):
            continue
        if valid_cached_crop(saved[0],bounds):
            return saved
    try:
        data,info=copernicus_terrain(bounds)
        validate_terrain(data)
    except (OSError,HTTPException,ValueError,KeyError,IndexError,ServiceError) as exc:
        raise ServiceError(f"{copernicus_name}: {exc}") from exc
    save_cache(entry,data,info)
    return data,info


def ground_data(url, name, bounds, c, activity, local_surface=None):
    errors=[]
    if not url.startswith("terrarium:"):
        try:
            ground=fetch(url,8*1024*1024,22,activity)
            validate_terrain(ground)
            return ground, {"name":name,"url":url}
        except ServiceError as exc:
            errors.append(f"{name}: {exc}")
            activity(errors[-1]+". Switching to measured terrain tiles")
    try:
        data,info=tiled_terrain(bounds,math.ceil((c["width"]+230)/9),math.ceil((c["depth"]+230)/9),activity)
        validate_terrain(data)
        return data,info
    except ServiceError as exc:
        errors.append(f"{TERRAIN_NAME}: {exc}")
        activity(errors[-1]+". Trying Copernicus GLO-30 regional surface heights")
    try:
        return regional_surface(bounds,local_surface)
    except ServiceError as exc:
        errors.append(str(exc))
        raise ValueError("Ground elevation unavailable. "+"; ".join(errors)+". Retry this area to reuse its downloaded streets.") from exc


def acquire_inputs(c, source, bounds, osm, dem, england, terrain_name, check_streets, stage, activity):
    from copernicus_dem import NAME as copernicus_name, CREDIT as copernicus_credit, TERMS as copernicus_terms
    key="ea_dtm" if england else "terrarium" if dem.startswith("terrarium:") else "usgs"
    osmfile=source/(c["id"]+".osm.gz")
    tif=source/(c["id"]+("-dtm.tif" if england else "-3dep.tif"))
    stamp=source/"sources.json"
    previous=json.loads(stamp.read_text()) if stamp.exists() else {}
    sources={"osm":osm,key:dem}
    for is_map,url,path,days in ((True,osm,osmfile,2),(False,dem,tif,30)):
        title="streets and buildings" if is_map else "ground elevations"
        stage(3 if is_map else 12,"Loading "+title)
        meta="streetSource" if is_map else "terrainSource"
        entry=cache_entry(url)
        local=previous.get("osm" if is_map else key)==url and path.is_file()
        saved=(path.read_bytes(),previous.get(meta,{"name":"OpenStreetMap" if is_map else terrain_name,"url":url})) if local else cached(entry,days)
        local_surface=None
        if not is_map and saved and isinstance(saved[1],dict) and saved[1].get("name")==copernicus_name:
            local_surface=saved
            preferred=cached(entry,days) if local else None
            saved=preferred if preferred and isinstance(preferred[1],dict) and preferred[1].get("name")!=copernicus_name else None
            local=False
        if saved:
            try:
                data,info=saved
                if not isinstance(info,dict) or not isinstance(info.get("name"),str):
                    raise ValueError("invalid source record")
                if is_map: doc=osm_document(gzip.decompress(data))
                else:
                    validate_terrain(data)
                    if info.get("name")==TERRAIN_NAME and not info.get("zoomLevels"):
                        with Image.open(io.BytesIO(data)) as im:
                            values=np.asarray(im)
                            if not np.all(np.isfinite(values)&(values>=-500)&(values<=9000)):raise ServiceError("Incomplete cached tile mosaic")
                activity("Reusing downloaded "+title)
            except (OSError,EOFError,ValueError,ServiceError):
                saved=None
        if not saved:
            if is_map:
                data,info=street_data(url,bounds,activity)
                doc=osm_document(gzip.decompress(data))
            else:
                data,info=ground_data(url,terrain_name,bounds,c,activity,local_surface)
            # Cache a DSM under its own key so a temporary primary outage doesn't
            # prevent the next district job from receiving available ground surveys.
            if is_map or info["name"]!=copernicus_name:
                save_cache(entry,data,info)
        if is_map:
            check_streets(doc,c)
            activity(f"Received {len(doc.findall('way')):,} mapped ways")
        if not local or not saved:path.write_bytes(data)
        sources[meta]=info
    stamp.write_text(json.dumps(sources,indent=2))
    credit=sources["terrainSource"]["name"]
    if credit==TERRAIN_NAME:
        credit+=". "+TERRAIN_ATTRIBUTION
    elif credit==copernicus_name:
        credit+=". "+copernicus_credit+". "+copernicus_terms
    return stamp,osmfile,tif,credit
