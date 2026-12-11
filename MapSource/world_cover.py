"""Read the 10 m ESA WorldCover classes in the selected rectangle from public COG tiles."""
import io,json,math,time,zlib
from http.client import HTTPException
from pathlib import Path
from queue import Empty, Queue
from struct import error as StructError
from threading import Thread
from urllib.request import Request,urlopen
import numpy as np
import shapely
from PIL.TiffImagePlugin import ImageFileDirectory_v2
from shapely.geometry import Polygon
from shapely.ops import unary_union
from shapely.prepared import prep
from aerial_cover import Cover
from area_downloads import cache_entry,cached,save_cache
from area_progress import activity

RANGE_ERRORS = (ValueError,OSError,HTTPException,EOFError,KeyError,IndexError,TypeError,
                SyntaxError,StructError,OverflowError,zlib.error)


def byte_range(url, start, length, deadline=None, *, decode=bytes):
    """Read one range. Callers with a shared deadline validate their decoded data before caching."""
    key = cache_entry(f"{url}|{start}+{length}")
    previous = cached(key, 90, max_bytes=length)
    if previous and len(previous[0]) == length:
        try:
            return decode(previous[0])
        except RANGE_ERRORS:
            pass  # Revalidate a fresh response before replacing a damaged entry.
    if deadline is None:
        deadline = time.monotonic() + 9
    if time.monotonic() >= deadline:
        raise TimeoutError("Geographic range download deadline reached")
    result = Queue(maxsize=1)
    request = Request(url, headers={"Range":f"bytes={start}-{start+length-1}",
                                    "User-Agent":"BoroughDrive geographic area generator"})

    def read():
        try:
            left = deadline - time.monotonic()
            if left <= 0:
                raise TimeoutError("Geographic range download deadline reached")
            with urlopen(request, timeout=min(9, left)) as reply:
                if reply.status != 206 or not reply.headers.get("Content-Range","").startswith(
                        f"bytes {start}-{start+length-1}/"):
                    raise ValueError("Range unavailable")
                data = bytearray()
                while len(data) < length:
                    if time.monotonic() >= deadline:
                        raise TimeoutError("Geographic range download deadline reached")
                    chunk = reply.read1(min(131072, length-len(data)))
                    if not chunk:
                        break
                    data.extend(chunk)
                if len(data) != length:
                    raise ValueError("Incomplete geographic data range")
            result.put(bytes(data))
        except Exception as error:
            result.put(error)

    # DNS and slow HTTP headers may outlast a socket timeout. A late reader may
    # finish its response, but only the waiting caller can publish cache or output.
    Thread(target=read, daemon=True).start()
    try:
        raw = result.get(timeout=max(0, deadline-time.monotonic()))
    except Empty:
        raise TimeoutError("Geographic range download deadline reached") from None
    if isinstance(raw, Exception):
        raise raw
    decoded = decode(raw)
    save_cache(key, raw, {"url":url})
    return decoded


def _directory(payload, sample_step=1):
    fp = io.BytesIO(payload)
    d = ImageFileDirectory_v2(fp.read(8))
    fp.seek(d.next)
    d.load(fp)
    ox,oy = d[33922][3:5]
    dx,dy = d[33550][:2]
    width,height = d[256],d[257]
    if width <= 0 or height <= 0:
        raise ValueError("Invalid WorldCover raster dimensions")
    # The 2021 COG stores categorical overviews in following TIFF directories.
    # Each covers the original extent, including the non-power-of-two last level.
    seen = set()
    while sample_step > 1 and d.next and d.next < len(payload) and d.next not in seen:
        seen.add(d.next)
        fp.seek(d.next)
        overview = ImageFileDirectory_v2(payload[:8])
        overview.load(fp)
        if (overview.get(254,0) != 1 or overview[256] <= 0 or overview[257] <= 0 or
                width / overview[256] > sample_step or height / overview[257] > sample_step):
            break
        d = overview
    dx,dy = dx*width/d[256],dy*height/d[257]
    if (d[258],d[259],d[277],d.get(317,1)) != ((8,),8,1,1):
        raise ValueError("Unsupported WorldCover encoding")
    w,h = d[322],d[323]
    if not (0 < w <= 2048 and 0 < h <= 2048 and d[256] > 0 and d[257] > 0):
        raise ValueError("Unsupported WorldCover block size")
    if not (dx > 0 and dy > 0 and all(map(math.isfinite,(ox,oy,dx,dy)))):
        raise ValueError("Invalid WorldCover georeferencing")
    count = math.ceil(d[256]/w)*math.ceil(d[257]/h)
    if (len(d[324]) != count or len(d[325]) != count or
            any(offset < 0 or not 0 <= length <= w*h+65536 for offset,length in zip(d[324],d[325]))):
        raise ValueError("Invalid WorldCover block ranges")
    return d,(ox,oy,dx,dy)


def _classes(raw, w, h):
    decoder = zlib.decompressobj()
    data = decoder.decompress(raw, w*h+1)
    if len(data) != w*h or not decoder.eof:
        raise ValueError("Invalid WorldCover tile")
    return np.frombuffer(data,np.uint8).reshape(h,w)

def acquire(source,bounds,*,regional=False):
    # CLI rerenders reuse this source directory; coverage belongs to this request.
    raster=source/"world-cover.npz"
    receipt=source/"world-cover.json"
    raster.unlink(missing_ok=True)
    receipt.unlink(missing_ok=True)
    deadline=time.monotonic()+12
    west,south,east,north=map(float,bounds.split(","))
    pixel=3/36000
    sample_step=1
    if regional:
        # Keep a single shared municipal raster below 1024² cells, and never
        # walk a large envelope of source tiles just to find a narrow outline.
        tile_count=(math.floor(east/3)-math.floor(west/3)+1)*(math.floor(north/3)-math.floor(south/3)+1)
        if tile_count>16 or not (-180<=west<east<=180 and -90<=south<north<=90):return
        sample_step=2**max(0,math.ceil(math.log2(max(east-west,north-south)/(1024*pixel))))
        pixel*=sample_step
    requested=0
    def region_range(url,offset,length,decode):
        nonlocal requested
        if regional and requested+length>16*1024*1024:
            raise ValueError("Municipal WorldCover range budget reached")
        requested+=length
        return byte_range(url,offset,length,deadline,decode=decode)
    cols=math.ceil((east-west)/pixel);rows=math.ceil((north-south)/pixel)
    if rows*cols>2_000_000:return
    xs=west+(np.arange(cols)+.5)*pixel;ys=north-(np.arange(rows)+.5)*pixel
    grid=np.zeros((rows,cols),np.uint8);urls=[]
    for ax in range(math.floor(west/3)*3,math.floor(east/3)*3+1,3):
        for ay in range(math.floor(south/3)*3,math.floor(north/3)*3+1,3):
            name=f"{'N' if ay>=0 else 'S'}{abs(ay):02d}{'E' if ax>=0 else 'W'}{abs(ax):03d}"
            url=f"https://esa-worldcover.s3.eu-central-1.amazonaws.com/v200/2021/map/ESA_WorldCover_10m_2021_v200_{name}_Map.tif"
            try:
                d,(ox,oy,dx,dy)=region_range(url,0,32768,lambda raw: _directory(raw,sample_step))
                w,h=d[322],d[323]
                stride=math.ceil(d[256]/w)
                ix=np.floor((xs-ox)/dx).astype(int);iy=np.floor((oy-ys)/dy).astype(int)
                for tx in np.unique(ix[(ix>=0)&(ix<d[256])]//w):
                    for ty in np.unique(iy[(iy>=0)&(iy<d[257])]//h):
                        i=int(tx+ty*stride)
                        offset,length=d[324][i],d[325][i]
                        if length==0:continue  # An omitted sparse block contains no class observations.
                        tile=region_range(url,offset,length,lambda raw: _classes(raw,w,h))
                        xx=np.where((ix<d[256])&(ix//w==tx))[0];yy=np.where((iy<d[257])&(iy//h==ty))[0]
                        values=tile[np.ix_(iy[yy]%h,ix[xx]%w)]
                        grid[np.ix_(yy,xx)]=values
                        if url not in urls and values.any():urls.append(url)
            except RANGE_ERRORS as e:
                activity("WorldCover tile unavailable: "+str(e)[:90])
    if grid.any():
        np.savez_compressed(raster,classes=grid,west=west,north=north,pixel=pixel)
        receipt.write_text(json.dumps({"source":"ESA WorldCover 2021 v200, ESA WorldCover project consortium, CC BY 4.0","urls":urls,"license":"https://creativecommons.org/licenses/by/4.0/","gridStepDegrees":pixel,"classes":{"10":"tree cover","20":"shrubland","30":"grassland","40":"cropland"},"use":"Broad land cover on otherwise unclaimed ground."}))
        activity("Matched municipal satellite land-cover classes" if regional else "Matched 10 m satellite land-cover classes")

def vegetation(source,origin,scale,*,include_cropland=False,aerial=None):
    classes=(30,10,20,40) if include_cropland else (30,10,20)
    file=source/"world-cover.npz"
    if not file.exists():return (Polygon(),)*len(classes)
    with np.load(file,allow_pickle=False) as data:
        grid=data["classes"];x=(float(data["west"])-origin[0])*scale[0];z=(float(data["north"])-origin[1])*scale[1]
        dx=float(data["pixel"])*scale[0];dz=float(data["pixel"])*scale[1]
        return _contours(grid,x,z,dx,dz,classes,aerial)


def _prefer_aerial(grid,x,z,dx,dz,aerial):
    # Four-band imagery resolves vegetation locally but cannot identify cultivated land.
    if aerial is not None and aerial.nir is not None:
        rows,cols=grid.shape
        ax=np.floor((x+(np.arange(cols)+.5)*dx-aerial.x)/aerial.dx).astype(int)
        az=np.floor((aerial.z-z+(np.arange(rows)+.5)*dz)/aerial.dz).astype(int)
        ix=np.flatnonzero((ax>=0)&(ax<aerial.nir.shape[1]))
        iz=np.flatnonzero((az>=0)&(az<aerial.nir.shape[0]))
        cells=np.ix_(iz,ix)
        pixels=np.ix_(az[iz],ax[ix])
        valid=(aerial.nir[pixels]>0)&(aerial.rgb[pixels].max(axis=2)>10)
        grid[cells]=np.where(valid & (grid[cells]!=40),0,grid[cells])


def _contours(grid,x,z,dx,dz,classes,aerial):
    _prefer_aerial(grid,x,z,dx,dz,aerial)
    contours=[]
    for kind in classes:
        mask=grid==kind
        contours.append(Cover.contour(mask,x,z,dx,dz) if mask.any() else Polygon())
    return tuple(contours)


class MunicipalCover:
    """One small, immutable job raster per reader. Polygonize only the current outer page."""
    def __init__(self, source, origin, scale):
        self.grid=None
        raster=source/"world-cover.npz"
        if raster.is_file():
            with np.load(raster,allow_pickle=False) as data:
                self.grid=data["classes"]
                self.x=(float(data["west"])-origin[0])*scale[0]
                self.z=(float(data["north"])-origin[1])*scale[1]
                self.dx=float(data["pixel"])*scale[0]
                self.dz=float(data["pixel"])*scale[1]

    def window(self, bounds, aerial):
        if self.grid is None:
            return None
        left,bottom,right,top=bounds
        rows,cols=self.grid.shape
        i=max(0,math.floor((left-self.x)/self.dx))
        j=max(0,math.floor((self.z-top)/self.dz))
        end_i=min(cols,math.ceil((right-self.x)/self.dx))
        end_j=min(rows,math.ceil((self.z-bottom)/self.dz))
        if i>=end_i or j>=end_j:
            return None
        grid=self.grid[j:end_j,i:end_i].copy()
        if not np.isin(grid,(10,20,30,40)).any():return None
        _prefer_aerial(grid,self.x+i*self.dx,self.z-j*self.dz,self.dx,self.dz,aerial)
        return (i,j,grid) if np.isin(grid,(10,20,30,40)).any() else None

    def page(self, window, eligible):
        if window is None or eligible.is_empty:return (Polygon(),)*3
        i,j,grid=window
        def surface(selected):
            # Runs use global pixel indices. Adjacent pages cut exactly the same
            # source cells, including where the page boundary passes through one.
            edges=np.diff(np.pad(selected.astype(np.int8),((0,0),(1,1))),axis=1)
            row,start=np.nonzero(edges==1)
            if not len(row):return Polygon()
            _,end=np.nonzero(edges==-1)
            runs=shapely.box(self.x+(i+start)*self.dx,self.z-(j+row+1)*self.dz,
                             self.x+(i+end)*self.dx,self.z-(j+row)*self.dz)
            return shapely.union_all(runs).intersection(eligible)
        return surface(grid==30),surface((grid==10)|(grid==20)),surface(grid==40)

def polygon_surface_owner(tags):
    """A closed street's surface describes its carriageway unless the feature owns an area."""
    if not tags.get("highway") or tags.get("area:highway"):
        return True
    return tags.get("area")!="no" and (tags.get("area")=="yes" or tags.get("type")=="multipolygon"
        or tags["highway"] in ("services","rest_area","platform","elevator") or tags.get("amenity")=="parking")


def field_finish(cropland, remaining, buildings, mapped_polygons, exclusions, route_corridors=()):
    """Limit the 10 m class to exposed ground without a more specific owner."""
    if cropland.is_empty or remaining.is_empty:
        return Polygon()
    field = remaining.intersection(cropland)
    if field.area <= 0:
        return Polygon()
    for mask in exclusions:
        if not field.disjoint(mask):
            field = field.difference(mask)
    # A mixed pixel touching a building is poor evidence of cultivation in its yard.
    if not field.is_empty and field.dwithin(buildings, 10):
        nearby = buildings.intersection(field.envelope.buffer(10))
        field = field.difference(nearby.buffer(10))
    if field.area <= 0:
        return Polygon()
    query = prep(field)
    incompatible = ("landcover", "leisure", "natural", "amenity", "aeroway",
                    "railway", "man_made", "garden:type", "area:highway")
    mapped = [outline for _, tags, outline in mapped_polygons
              if (tags.get("landuse") not in (None, "", "farmland") or any(tags.get(k) for k in incompatible)
                  or ((tags.get("highway") or tags.get("surface")) and polygon_surface_owner(tags)))
              and query.intersects(outline)]
    mapped.extend(corridor for corridor in route_corridors if query.intersects(corridor))
    if mapped:
        field = field.difference(unary_union(mapped))
    # Discard line contacts at shared boundaries before partitioning the soil.
    return field if field.geom_type in ("Polygon","MultiPolygon") else field.buffer(0)
