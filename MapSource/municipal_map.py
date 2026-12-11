"""Build offline, metre-scale municipal mesh pages from OpenMapTiles and measured elevations."""
import contextlib
import gzip
import io
import json
import math
import re
import struct
import time
import zlib
import xml.etree.ElementTree as ET
from pathlib import Path
from collections import defaultdict
from types import SimpleNamespace
from modern_city import place as modern_city_sites
from street_markings import road_markings
from street_infrastructure import ramp_edge_openings
from turn_lane_arrows import mapped_turn_arrows
from area_country import us_road_markings
from municipal_water import MunicipalWater
from parking_structures import StreamedGarageSources, outer_garage_height
from parking_garage_model import emit_garage
from municipal_openings import OPENING, append_openings, frontage_barriers, page_openings
from urllib.parse import urlencode

import mapbox_earcut
import mapbox_vector_tile
import numpy as np
import shapely
from PIL import Image, ImageDraw
from google.protobuf.message import DecodeError
from shapely.geometry import Point, Polygon, box, mapping, shape

from area_downloads import ServiceError, TERRAIN_ATTRIBUTION, cache_entry, cached, fetch, save_cache, tiled_terrain
from area_progress import activity, stage

TILES = "https://tiles.openfreemap.org/planet"
ZOOM = 14
WORLD = 2**ZOOM
# The mesh and street records in one page are loaded together by TownPages.
GROUND, GRASS, WATER, WALL, ROOF, ROAD, PAVING, WOODY, PALE_PAINT, YELLOW_PAINT = range(10)
GARAGE_FINISHES = ("castconcrete","commonbrick","broomconcrete")  # TWN5, in TownPages.GarageFinishes order
DRIVE = {"motorway":12, "trunk":10, "primary":8, "secondary":7, "tertiary":6,
         "minor":6, "service":4, "residential":6, "unclassified":6, "living_street":5}


def download(url, limit):
    key = cache_entry(url)
    saved = cached(key, 7)
    if saved:
        return saved[0]
    raw = fetch(url, limit, 35, activity)
    save_cache(key, raw, {"url":url})
    return raw


class TileDownloadLimit(ServiceError):
    pass


class OpenFreeMapDownload:
    """Meter one user-started Whole City download, including failed tile attempts."""
    def __init__(self):
        self.remaining = 50_000_000
        self.requests = 0

    def check_length(self, length):
        if length and int(length) > self.remaining:
            self.exhausted()

    def exhausted(self):
        raise TileDownloadLimit("OpenFreeMap's offline download limit was reached. Choose a smaller outline.")

    def read(self, reply, size):
        if not self.remaining:
            if reply.length == 0:
                return b""
            self.exhausted()
        chunk = reply.read(min(self.remaining, size))
        self.remaining -= len(chunk)
        return chunk

    def fetch(self, url, limit, timeout, progress):
        if not self.remaining or (url != TILES and self.requests >= 3000):
            self.exhausted()
        if url != TILES:
            self.requests += 1
        return fetch(url, limit, timeout, progress, transfer_budget=self)


def municipal_data(url, byte_limit, decode, *, download=fetch, fresh_days=7):
    """Keep only decoded sources. Recover temporary service failures from a valid older response."""
    key = cache_entry(url)
    fresh = cached(key, fresh_days, max_bytes=byte_limit)
    stale = fresh or cached(key, 45, max_bytes=byte_limit)
    older = None
    if stale:
        try:
            older = decode(stale[0])
        except (ValueError, TypeError, OSError, EOFError, zlib.error, DecodeError):
            pass
        if older is not None and fresh:
            return older
    for attempt in range(3):
        try:
            raw = download(url, byte_limit, 35, activity)
            result = decode(raw)
            save_cache(key, raw, {"url": url})
            return result
        except (ValueError, TypeError, OSError, EOFError, zlib.error, DecodeError, ServiceError) as error:
            retryable = not isinstance(error, ServiceError) or error.status in (None, 408, 429, 500, 502, 503, 504)
            if older is not None:
                activity("Reusing a previously downloaded municipal source after " + str(error))
                return older
            if isinstance(error, TileDownloadLimit):
                raise
            if not retryable or attempt == 2:
                raise ServiceError("Could not read a municipal source: " + str(error)) from error
            time.sleep(1.5 * (attempt + 1))


def json_shape(raw, expected):
    payload = json.loads(raw)
    if not isinstance(payload, expected):
        raise ValueError("Unexpected municipal source response")
    return payload


def boundary(config):
    lon, lat = config["longitude"], config["latitude"]
    point = Point(lon, lat)
    requested = (config.get("municipality") or "").strip()
    kinds = {"city", "town", "village", "municipality", "borough"}
    if requested:
        kinds.add("administrative")

    def matching(item, name):
        if (not isinstance(item, dict) or item.get("addresstype") not in kinds or
                not item.get("name") or "osm_id" not in item or
                (name and item["name"].casefold() != name.casefold())):
            return None
        try:
            geom = shapely.make_valid(shape(item["geojson"]))
            polygons = list(parts(geom, "Polygon"))
            geom = shapely.union_all(polygons)
            return geom if not geom.is_empty and geom.covers(point) else None
        except (ValueError, TypeError, KeyError, shapely.errors.GEOSException):
            return None

    url = "https://nominatim.openstreetmap.org/reverse?" + urlencode(dict(
        format="jsonv2", lon=lon, lat=lat, zoom=10, polygon_geojson=1, polygon_threshold=.00002))
    reverse = None
    try:
        reverse = municipal_data(url, 16 << 20, lambda raw: json_shape(raw, dict))
    except ServiceError:
        if not requested:
            raise
    geom = matching(reverse, requested)
    if geom is not None:
        return reverse["name"], geom, url, reverse["osm_id"]

    if not requested and reverse:
        address = reverse.get("address", {})
        requested = next((address[key] for key in ("city", "town", "village", "municipality") if address.get(key)), "")
    if requested:
        time.sleep(1.1)
        region = config["region"].strip()
        query = region if region.split(",")[0].strip().casefold() == requested.casefold() else requested + ", " + region
        lookup = "https://nominatim.openstreetmap.org/search?" + urlencode(dict(
            format="jsonv2", q=query, limit=8, polygon_geojson=1, polygon_threshold=.00002, dedupe=0))
        matches = municipal_data(lookup, 16 << 20, lambda raw: json_shape(raw, list))
        for item in matches:
            geom = matching(item, requested)
            if geom is not None:
                return item["name"], geom, lookup, item["osm_id"]
        raise ValueError("Could not verify the mapped boundary for " + requested + ". Choose its municipal search result.")

    raise ValueError("No mapped town or city boundary contains this location. Choose a municipal place or a district size.")


def vector_tile(raw):
    data = raw
    if raw[:2] == b"\x1f\x8b":
        with gzip.GzipFile(fileobj=io.BytesIO(raw)) as stream:
            data = stream.read((32 << 20) + 1)
        if len(data) > 32 << 20:
            raise ValueError("Municipal tile exceeds the decoded size limit")
    return mapbox_vector_tile.decode(data, default_options={"y_coord_down": True}) if data else {}


def acquire_vector_tile(template, tx, ty, budget):
    # A dated snapshot cannot become a newer tile. TileJSON and undated endpoints still expire.
    immutable = re.fullmatch(re.escape(TILES) + r"/\d{8}_\d{6}_pt/\{z\}/\{x\}/\{y\}\.pbf", template)
    url = template.format(z=ZOOM, x=tx, y=ty)
    return municipal_data(url, 12 << 20, lambda raw: (raw, vector_tile(raw)),
                          download=budget.fetch, fresh_days=math.inf if immutable else 7)


def apply_user_boundary(source, config, outline):
    if outline is None:
        return source
    name, official, url, relation = source
    lon, lat = config["longitude"], config["latitude"]
    scale = 111320*math.cos(math.radians(lat))
    edited = shapely.transform(outline, lambda xy: xy / [scale,111070] + [lon,lat])
    if not box(*official.bounds).buffer(.000001).covers(edited):
        raise ValueError("Keep edited points within the displayed municipal extent.")
    center = Point(lon,lat)
    selected = []
    for polygon in parts(official,"Polygon"):
        if polygon.covers(center):
            holes = shapely.union_all([Polygon(ring) for ring in polygon.interiors])
            selected.append(edited.difference(holes))
        else:
            selected.append(polygon)
    return name, shapely.union_all(selected), url, relation


# Terrain steps covered by one clipping window in near_triangles.
NEAR_SPAN=4


def near_triangles(geom, triangles, step):
    """geom, or for large sets of terrain triangles, geom clipped to a window around each.

    Overlaying a whole section's ground with every terrain triangle cost hours on
    the busiest Whole City sections. Each window reaches 1 m past the triangles
    whose lower corner lies in it, so it keeps the part each triangle shares."""
    if len(triangles)<=NEAR_SPAN*NEAR_SPAN*2:
        return geom
    span=step*NEAR_SPAN
    windows={}
    near=[]
    for x,z in np.floor(shapely.bounds(triangles)[:,:2]/span).astype(int).tolist():
        window=windows.get((x,z))
        if window is None:
            bounds=(x*span-1,z*span-1,(x+1)*span+step+1,(z+1)*span+step+1)
            try:
                window=shapely.clip_by_rect(geom,*bounds)
            except shapely.errors.GEOSException:
                # The rectangle clipper rejects some degenerate rings that the overlay accepts.
                window=None
            if window is None or not window.is_valid:
                window=geom.intersection(box(*bounds))
            windows[x,z]=window
        near.append(window)
    return near


def parts(geom, kind):
    if geom.is_empty:
        return
    if geom.geom_type == kind:
        yield geom
    else:
        for g in getattr(geom, "geoms", ()):
            yield from parts(g, kind)


def tile_xy(lon, lat):
    return ((lon+180)/360*WORLD, (1-math.asinh(math.tan(math.radians(lat)))/math.pi)*WORLD/2)


def lonlat(x, y):
    return x/WORLD*360-180, np.degrees(np.arctan(np.sinh(math.pi*(1-2*y/WORLD))))


def sample(grid, x, z):
    step=grid["step"]; values=grid["array"]
    u=np.clip((x-grid["x"])/step,0,values.shape[1]-1.000001)
    v=np.clip((z-grid["z"])/step,0,values.shape[0]-1.000001)
    i,j=u.astype(int),v.astype(int);u,v=u-i,v-j
    a,b,c,d=values[j,i],values[j,i+1],values[j+1,i],values[j+1,i+1]
    return np.where(u>=v,a+u*(b-a)+v*(d-b),a+v*(c-a)+u*(d-c))


class Mesh:
    def __init__(self):
        self.positions=[];self.indices=[];self.count=0

    def add(self, xyz, idx):
        self.positions.append(np.asarray(xyz,dtype="<f4"));self.indices.append(np.asarray(idx,dtype="<u4")+self.count)
        self.count+=len(xyz)

    def surface(self, poly, height, offset=0, down=False):
        rings=[np.asarray(r.coords[:-1]) for r in [poly.exterior,*poly.interiors]]
        xy=np.concatenate(rings);idx=mapbox_earcut.triangulate_float64(xy,np.cumsum([len(r) for r in rings],dtype=np.uint32))
        if not len(idx):return
        self.add(np.column_stack((xy[:,0],height(xy[:,0],xy[:,1])+offset,xy[:,1])),
                 idx if down else idx.reshape(-1,3)[:,::-1].ravel())

    def road_edge(self,line,base,top):
        coords=list(line.coords)
        for a,b in zip(coords,coords[1:]):
            self.add([(a[0],base(*a),a[1]),(a[0],top(*a),a[1]),
                      (b[0],base(*b),b[1]),(b[0],top(*b),b[1])],
                     [0,1,2,2,1,3,2,1,0,3,1,2])

    def walls(self,poly,height,roof,raised_base=None):
        for ring in [poly.exterior,*poly.interiors]:
            xy=np.asarray(ring.coords);x,z=xy.T
            bottom=np.minimum(height(x,z)-.15,roof-.05) if raised_base is None else np.full_like(x,raised_base)
            lo=np.column_stack((x,bottom,z));hi=lo.copy();hi[:,1]=roof
            both=np.empty((len(x)*2,3));both[::2],both[1::2]=lo,hi
            a=np.arange(len(x)-1)[:,None]*2
            # Emit both windings for clipped rings and interior courtyards.
            self.add(both,(a+np.array([0,1,2,2,1,3,2,1,0,3,1,2])).ravel())

    def write(self,f):
        f.write(struct.pack("<ii",self.count,sum(i.size for i in self.indices)))
        if self.positions:
            f.write(np.concatenate(self.positions).tobytes());f.write(np.concatenate(self.indices).astype("<u4").tobytes())


class GarageMesh(Mesh):
    def add_face(self, xyz, uv, indices):
        # Keep the generator's metre-space UVs, including height on vertical bays.
        self.add(np.column_stack((xyz,uv)),indices)


def write_town_page(stream,groups,garage_meshes,roads,scenery,openings):
    # The existing archive reader admits 96 MiB per section. Reserve the exact
    # mandatory tail first so optional joinery can never displace a legacy page.
    tail=io.BytesIO()
    tail.write(struct.pack("<i",len(roads)))
    for title,width,xy in roads:
        title=title.encode("utf8")[:1024]
        tail.write(struct.pack("<H",len(title))+title+struct.pack("<fi",width,len(xy)))
        tail.write(np.asarray(xy,dtype="<f4").tobytes())
    raw=json.dumps(scenery,separators=(",",":")).encode("utf8")
    tail.write(struct.pack("<I",len(raw))+raw)
    garages=any(mesh.count for mesh in garage_meshes.values())
    stream.write(b"TWN5" if garages else b"TWN4")
    for group in groups:group.write(stream)
    garage_bytes=sum(8+20*mesh.count+4*sum(v.size for v in mesh.indices) for mesh in garage_meshes.values())
    with_openings=bool(openings) and stream.tell()+garage_bytes+tail.tell()+4+OPENING.size*len(openings)<=96*1024**2
    if garages or with_openings:
        for finish in GARAGE_FINISHES:garage_meshes[finish].write(stream)
    stream.write(tail.getbuffer())
    return append_openings(stream,openings) if with_openings else False


def town_cover(bounds, lon, lat, sx, sz):
    from aerial_cover import Cover, SERVICE, validate_image
    from area_downloads import ServiceError
    west,south,east,north=bounds
    if not (-170<lon<-52 and 18<lat<72):return None,None
    spacing=max(1.4,(east-west)/1800,(north-south)/1800)
    width,height=max(2,round((east-west)/spacing)),max(2,round((north-south)/spacing))
    params=urlencode(dict(bbox=",".join(map(str,(lon+west/sx,lat+south/sz,lon+east/sx,lat+north/sz))),
        bboxSR=4326,imageSR=4326,size=f"{width},{height}",format="tiff",pixelType="U8",bandIds="0,1,2,3",
        interpolation="RSP_BilinearInterpolation",adjustAspectRatio="false",f="image"))
    for service in ["https://imagery.geoplatform.gov/iipp/rest/services/NAIP/NAIP2023_CONUS/ImageServer/exportImage",SERVICE]:
        source=service+"?"+params
        try:
            raw=download(source,16<<20)
            with Image.open(io.BytesIO(raw)) as im:
                validate_image(im)
            return Cover(io.BytesIO(raw),(lon,lat),(sx,sz)),source
        except (ServiceError,OSError,ValueError,KeyError) as exc:
            activity("Municipal aerial coverage unavailable from this source: "+str(exc))
    return None,None


def trace_town_grass(reference, vegetation=None):
    import cv2
    if reference.rgb is None:return Polygon()
    # Trace a local majority of green samples so isolated leaves and shadows do not become square lawns.
    scale=min(reference.dx,reference.dz)
    observations=reference.green if vegetation is None else vegetation
    smooth=cv2.GaussianBlur(observations.astype(np.float32),(0,0),max(.6,2.2/reference.dx),
                            sigmaY=max(.6,2.2/reference.dz),borderType=cv2.BORDER_REPLICATE)
    # Interpolate across sample centres before tracing the 50-percent boundary.
    detail=cv2.resize(smooth,None,fx=2,fy=2,interpolation=cv2.INTER_LINEAR)
    contours,tree=cv2.findContours((detail>=.5).astype(np.uint8),cv2.RETR_CCOMP,cv2.CHAIN_APPROX_SIMPLE)
    if tree is None:return Polygon()
    rows,cols=detail.shape
    def ring(contour):
        xy=cv2.approxPolyDP(contour,max(.7,1.25/scale),True).reshape(-1,2).astype(float)
        if len(xy)<3:return []
        # Outer sample centres at the page edge represent the full half-cell.
        xy+=.5
        xy[:,0]=np.where(xy[:,0]==.5,0,np.where(xy[:,0]==cols-.5,cols,xy[:,0]))
        xy[:,1]=np.where(xy[:,1]==.5,0,np.where(xy[:,1]==rows-.5,rows,xy[:,1]))
        return np.column_stack((reference.x+xy[:,0]*reference.dx/2,reference.z-xy[:,1]*reference.dz/2))
    patches=[]
    for i,(_,_,child,parent) in enumerate(tree[0]):
        if parent>=0:continue
        outline=ring(contours[i])
        if len(outline)<3:continue
        holes=[]
        while child>=0:
            hole=ring(contours[child])
            if len(hole)>=3:holes.append(hole)
            child=tree[0,child,0]
        patch=Polygon(outline,holes)
        patches.extend(parts(patch if patch.is_valid else shapely.make_valid(patch),"Polygon"))
    return shapely.union_all(patches,grid_size=.025) if patches else Polygon()


def municipal_terrain(perimeter, lon, lat, sx, sz, local_grid, core_source=None):
    from area_downloads import regional_surface
    from copernicus_dem import NAME as copernicus_name
    from elevation import playable_grid, source_heights
    west, south, east, north = perimeter.bounds
    step = max(40, math.ceil(max(east - west, north - south) / 768 / 10) * 10)
    x0, z0 = math.floor(west / step) * step, math.floor(south / step) * step
    cols, rows = math.ceil((east - x0) / step) + 1, math.ceil((north - z0) / step) + 1
    bounds = ",".join(map(str, [lon + (x0 - step / 2) / sx, lat + (z0 - step / 2) / sz,
                                 lon + (x0 + (cols - .5) * step) / sx, lat + (z0 + (rows - .5) * step) / sz]))
    try:
        raw, source = tiled_terrain(bounds, cols, rows, activity, spacing=step)
    except ServiceError as first:
        activity(f"Municipal terrain tiles unavailable ({first}). Trying Copernicus GLO-30")
        try:
            raw, source = regional_surface(bounds)
        except ServiceError as last:
            raise ServiceError(f"Municipal terrain unavailable: {first}; {last}") from last
    if source["name"] == copernicus_name:
        # GLO-30 carries native geographic point samples; they rarely coincide with
        # the metre lattice used to serialize municipal pages.
        at = source_heights(io.BytesIO(raw), (lon,lat), (sx,sz))
        x, z = np.meshgrid(x0+np.arange(cols)*step,z0+np.arange(rows)*step)
        measured = at(np.stack((x,z),axis=-1))
        if not np.isfinite(measured).all():
            raise ValueError("Incomplete Copernicus elevations on the municipal grid")
    else:
        with Image.open(io.BytesIO(raw)) as im:
            measured = np.asarray(im)[::-1].astype(float)
    if core_source != source["name"] and copernicus_name in (source["name"],core_source):
        # The detailed survey may use a different vertical reference. Register a
        # single offset on shared measurements, before smoothing or relief scaling.
        local = np.asarray(local_grid["measuredValues"]).reshape(local_grid["rows"],local_grid["cols"])
        stride = max(1, math.ceil(max(local.shape)/32))
        x, z = np.meshgrid(local_grid["x"]+np.arange(0,local.shape[1],stride)*local_grid["step"],
                           local_grid["z"]+np.arange(0,local.shape[0],stride)*local_grid["step"])
        at = source_heights(io.BytesIO(raw), (lon,lat), (sx,sz))
        delta = local[::stride,::stride]+local_grid["datum"]-at(np.stack((x,z),axis=-1))
        overlap = delta[np.isfinite(delta)]
        if not overlap.size:
            raise ValueError("Regional elevation has no samples in common with the detailed survey")
        offset = float(np.median(overlap))
        measured += offset
        source = dict(source, coreRegistration=dict(offsetMetres=offset, samples=int(overlap.size),
                      method="Median elevation difference at shared detailed survey coordinates"))
    measured -= local_grid["datum"]
    heights = playable_grid(measured) * local_grid.get("reliefScale", 1)
    reg = dict(x=x0, z=z0, step=step, cols=cols, rows=rows, datum=local_grid["datum"],
               values=np.round(heights, 2).ravel().tolist())
    return reg, source


def municipal_height(local, region):
    def grid(values):
        return {**values, "array": np.asarray(values["values"]).reshape(values["rows"], values["cols"])}

    local_grid, regional = grid(local), grid(region)
    west, south = local_grid["x"], local_grid["z"]
    east = west + (local_grid["cols"] - 1) * local_grid["step"]
    north = south + (local_grid["rows"] - 1) * local_grid["step"]

    def height(x, z):
        d = np.maximum.reduce([west - x, x - east, south - z, z - north])
        t = np.clip(d / 60, 0, 1)
        return sample(local_grid, x, z) * (1 - t) + sample(regional, x, z) * t

    return height


def municipal_catalog(download=fetch):
    def tile_index(raw):
        catalog = json_shape(raw, dict)
        tiles = catalog.get("tiles")
        if not isinstance(tiles, list) or not tiles or not isinstance(tiles[0], str):
            raise ValueError("Municipal tile catalog is missing its URL")
        return catalog

    return municipal_data(TILES, 2 << 20, tile_index, download=download)


def municipal_tiles(perimeter, core, lon, lat, sx, sz, meta=None):
    if meta is None:
        meta = municipal_catalog()
    template = meta["tiles"][0]
    if not template.startswith("https://tiles.openfreemap.org/"):
        raise ValueError("Unexpected municipal tile source")
    west, south, east, north = perimeter.bounds
    minx, miny = tile_xy(lon + west / sx, lat + north / sz)
    maxx, maxy = tile_xy(lon + east / sx, lat + south / sz)
    outer = perimeter.difference(core)
    pages = []
    for ty in range(math.floor(miny), math.floor(maxy) + 1):
        for tx in range(math.floor(minx), math.floor(maxx) + 1):
            left, top = lonlat(tx, ty)
            right, bottom = lonlat(tx + 1, ty + 1)
            rect = box((left - lon) * sx, (bottom - lat) * sz, (right - lon) * sx, (top - lat) * sz)
            mask = outer.intersection(rect)
            if mask.area > 1:
                pages.append((tx, ty, mask, rect))
                if len(pages) > 3000:
                    raise ValueError("This outline exceeds OpenFreeMap's 3,000-tile offline limit. Choose a smaller outline.")
    return meta, template, pages


def municipal_features(tile, layer, tx, ty, local, mask, *, clip=True):
    layer = tile.get(layer, {})

    def coords(xy):
        a, b = lonlat(tx + xy[:, 0] / layer["extent"], ty + xy[:, 1] / layer["extent"])
        return local(np.column_stack((a, b)))

    for f in layer.get("features", ()):
        geometry = shapely.transform(shape(f["geometry"]), coords)
        if not geometry.is_valid:
            geometry = shapely.make_valid(geometry)
        if geometry.intersects(mask):
            yield f["properties"], geometry.intersection(mask) if clip else geometry, f.get("id")


def streamed_canopy_heights(tags,roof,height):
    from fuel_station_evidence import fallback_canopy_levels
    low,top=fallback_canopy_levels(tags,default=4.4)
    center=roof.representative_point()
    grade=float(height(np.asarray(center.x),np.asarray(center.y)))
    if not any(tags.get(key) for key in ("height","min_height","maxheight")):
        # Raise the unsurveyed slab above the whole frontage, not individual vertices.
        points=shapely.get_coordinates(roof.segmentize(2.5))
        grade=max(grade,float(np.max(height(points[:,0],points[:,1]))))
    return grade+low,grade+top


def emit_streamed_canopy(roof,mask,soffit,top,wall,cap,*,height=None,keepout=None):
    """Clip each horizontal cap at the page boundary without adding seam walls."""
    def level(y):
        return lambda x,z:np.full_like(x,y)
    for section in parts(roof.intersection(mask),"Polygon"):
        cap.surface(section,level(top))
        cap.surface(section,level(soffit),down=True)
    for edge in parts(roof.boundary.intersection(mask),"LineString"):
        wall.road_edge(edge,lambda *_:soffit,lambda *_:top)
    supports=0
    if height is not None and keepout is not None:
        outline=roof.minimum_rotated_rectangle
        cx,cz=outline.centroid.coords[0]
        for x,z in list(outline.exterior.coords)[:-1]:
            x,z=cx+.76*(x-cx),cz+.68*(z-cz)
            pad=box(x-.17,z-.17,x+.17,z+.17)
            if roof.covers(pad) and mask.covers(pad) and not keepout.intersects(pad):
                wall.walls(pad,height,soffit)
                supports+=1
    return supports


def outer_building_span(properties,outline,height):
    """OpenMapTiles render heights are metres above the original building grade."""
    def metres(value,default):
        try:value=float(value)
        except (TypeError,ValueError):return default
        return value if math.isfinite(value) else default
    point=outline.representative_point()
    grade=float(height(np.asarray(point.x),np.asarray(point.y)))
    top=max(2.,metres(properties.get("render_height"),5.) or 5.)
    bottom=metres(properties.get("render_min_height"),0.)
    return top,grade+top,grade+bottom if 0.<bottom<top-.05 else None


def outer_road_plan(config, path, geo, perimeter, core, height, core_tracks, core_osm=None, saved=None):
    from municipal_road_recovery import merge_documents, recover
    from municipal_roads import acquire, network, page_height, tunnel_water_covers
    from road_grades import Profile, solve, tunnel_portals

    lon, lat = config["longitude"], config["latitude"]
    scale = (111320 * math.cos(math.radians(lat)), 111070)
    snapshot=path.with_name("municipal-road-source.xml.gz")
    outer=perimeter.difference(core)
    recovery=None
    if saved is None:
        road_osm, road_source = acquire(geo, municipal_data, activity)
        render_osm = road_osm is not None
        if not render_osm:
            from area_downloads import osm_document
            core_doc=core_osm
            if core_osm is not None and not isinstance(core_osm, ET.Element):
                core_doc=osm_document(gzip.decompress(core_osm.read_bytes()))
            core_lonlat=shapely.transform(core,lambda xy:xy/np.asarray(scale)+np.asarray((lon,lat)))
            recovered,coverage,sources=recover(geo,activity=activity,exclude=core_lonlat)
            local_coverage=shapely.transform(coverage,lambda xy:(xy-np.asarray((lon,lat)))*np.asarray(scale))
            outer_match=outer.intersection(local_coverage) if recovered is not None else Polygon()
            road_osm=merge_documents((core_doc,recovered)) if recovered is not None else core_doc
            recovery=dict(outer=mapping(outer_match),sources=sources,core=core_doc is not None)
            percent=100*outer_match.area/outer.area if outer.area else 0
            activity(f"Verified road identity covers {percent:.1f}% of the outer area. Other sections retain tile roads and walking paths.")
    else:
        road_source, render_osm = saved["source"], saved["render"]
        recovery=saved.get("recovery")
        if saved["xml"]:
            with gzip.open(snapshot,"rb") as stream:
                road_osm=ET.parse(stream).getroot()
        else:
            road_osm=None
    if render_osm:
        outer_identity,traffic_scope,solve_scope=outer,perimeter,perimeter
    else:
        outer_identity=shape(recovery["outer"]) if recovery else Polygon()
        core_identity=core if recovery is None or recovery["core"] else Polygon()
        solve_scope=core_identity.union(outer_identity)
        traffic_scope=solve_scope.intersection(perimeter)
    roads, ways, nodes, lanes, shoulders = (
        network(road_osm,(lon,lat),scale,solve_scope,us_road_markings(config),left_hand=config.get("drivingSide")=="left")
        if road_osm is not None else ([],{},{},{},{}))
    by_id={road.key:road for road in roads}
    terrain=lambda x,z:float(height(np.asarray(x),np.asarray(z)))
    if saved is None:
        tracks,crossings=solve(roads,terrain)
        if road_osm is not None:
            with gzip.open(snapshot,"wb",compresslevel=1) as stream:
                ET.ElementTree(road_osm).write(stream,encoding="utf-8")
        saved=dict(source=road_source,render=render_osm,xml=road_osm is not None,crossings=crossings,
                   tracks={key:[list(profile.anchors),list(profile.anchors.values())] for key,profile in tracks.items()})
        if recovery is not None:
            saved["recovery"]=recovery
    else:
        crossings=saved["crossings"]
        tracks={key:Profile(by_id[key],positions,heights) for key,(positions,heights) in saved["tracks"].items()}
    road_at=page_height(height,tracks,core_tracks,by_id,core)
    shown=roads if render_osm else [road for road in roads if road.footprint.intersects(outer_identity)]
    openings={key:tunnel_portals(profile,terrain,lambda x,z:road_at(key,x,z))
              for key,profile in tracks.items() if profile.kind=="underpass" and
              (render_osm or by_id[key].footprint.intersects(outer_identity))}
    road_ground=shapely.union_all([road.footprint for road in shown if road.kind=="ground"])
    portal_cut=shapely.union_all(list(openings.values())).difference(road_ground)
    if not render_osm:
        road_ground=road_ground.intersection(outer_identity)
        portal_cut=portal_cut.intersection(outer_identity)
    covers=tuple(tunnel_water_covers(shown,road_at,openings,outer_identity))
    return SimpleNamespace(osm=road_osm,source=road_source,render_osm=render_osm,roads=roads,
                           ways=ways,nodes=nodes,lanes=lanes,shoulders=shoulders,tracks=tracks,
                           crossings=crossings,road_at=road_at,road_ground=road_ground,
                           portal_cut=portal_cut,openings=openings,covers=covers,manifest=saved,
                           outer_identity=outer_identity,traffic_scope=traffic_scope,shown=shown)


def prepare_municipal_water(config, path, perimeter, core, local_grid, water, ocean,
                            tagged, ways, nodes, decks, landmarks, *, core_osm=None, core_tracks=None):
    from hydrography import FLOW_WIDTHS, open_waterway
    from water_surfaces import WaterSurfaces

    lon, lat = config["longitude"], config["latitude"]
    sx, sz = 111320 * math.cos(math.radians(lat)), 111070
    source_manifest = Path(path).parent / "sources.json"
    core_source = (json.loads(source_manifest.read_text(encoding="utf8")).get("terrainSource", {}).get("name")
                   if source_manifest.is_file() else None)
    regional, dem = municipal_terrain(perimeter, lon, lat, sx, sz, local_grid, core_source)
    height = municipal_height(local_grid, regional)
    budget = OpenFreeMapDownload()
    meta, template, pages = municipal_tiles(perimeter, core, lon, lat, sx, sz, municipal_catalog(budget.fetch))
    # Pin the catalog and bytes for this job. Page workers must see the same
    # tile as the water pass even if the shared download cache is evicted.
    tile_dir = Path(path).parent / "municipal-tiles"
    tile_dir.mkdir(exist_ok=True)
    (tile_dir / "catalog.json").write_text(json.dumps(meta), encoding="utf8")
    area_bytes = 0
    outer = perimeter.difference(core)
    def local(xy):
        return (xy - np.array([lon, lat])) * np.array([sx, sz])
    geo=shapely.transform(perimeter,lambda xy:xy/np.array([sx,sz])+np.array([lon,lat]))
    core_tracks=core_tracks or {}
    roads=outer_road_plan(config,path,geo,perimeter,core,height,core_tracks,core_osm)

    water_classes,flow,tile_road_masks=defaultdict(list),[],[]
    standing_classes = {"lake": "lake", "pond": "pond", "reservoir": "reservoir",
                        "basin": "basin", "swimming_pool": "pool"}
    for number, (tx, ty, mask, rect) in enumerate(pages, 1):
        try:
            raw, tile = acquire_vector_tile(template, tx, ty, budget)
            area_bytes += len(raw)
            if area_bytes > 50_000_000:
                budget.exhausted()
            (tile_dir / f"{tx}-{ty}.pbf").write_bytes(raw)
        except TileDownloadLimit:
            raise
        except ServiceError as error:
            raise ValueError(f"Municipal water section {number} of {len(pages)} could not be downloaded. "
                             f"Retry Whole City to reuse completed downloads. {error}") from error
        # Keep an overlap from the vector tile buffer. Assemble uncut feature
        # surfaces first, so internal tile boundaries never become banks.
        window = rect.buffer(1.)
        for props, geometry, _ in municipal_features(tile, "water", tx, ty, local, window):
            water_classes[props.get("class")].extend(parts(geometry, "Polygon"))
        for props, geometry, _ in municipal_features(tile, "waterway", tx, ty, local, rect):
            if (props.get("class") in FLOW_WIDTHS and props.get("brunnel") != "tunnel"
                    and props.get("intermittent") not in (True, 1, "1") and open_waterway(props)):
                flow.extend(parts(geometry.intersection(outer), "LineString"))
        if not roads.render_osm:
            # Fallback tile carriageways are rendered at terrain grade.
            fallback=mask.difference(roads.outer_identity)
            for props, geometry, _ in municipal_features(tile,"transportation",tx,ty,local,fallback):
                kind=props.get("class")
                if kind in DRIVE and props.get("brunnel")!="tunnel":
                    tile_road_masks.extend(line.buffer(DRIVE[kind]/2,quad_segs=2).intersection(fallback)
                                           for line in parts(geometry,"LineString") if line.length>=1)

    classified = {kind: shapely.union_all(areas, grid_size=.025).intersection(outer)
                  for kind, areas in water_classes.items()}
    dry=shapely.union_all([roads.road_ground,roads.portal_cut,*tile_road_masks])
    town_water=shapely.union_all(list(classified.values())).difference(dry)
    town_sea=shapely.union_all([classified[kind] for kind in ("ocean","sea") if kind in classified]).intersection(town_water)
    from municipal_roads import bridge_water_limits
    limits=bridge_water_limits(
        roads.shown,roads.road_at,roads.tracks,core_tracks,
        town_water if roads.render_osm else town_water.intersection(roads.outer_identity)) if roads.shown else ()
    town_tagged = [(f"municipal/{kind}", {"water": standing_classes[kind]}, part)
                   for kind, wet in classified.items() if kind in standing_classes
                   for part in parts(wet, "Polygon")]
    sea_level = -local_grid["datum"] * local_grid.get("reliefScale", 1)
    profiles = WaterSurfaces(
        water.union(town_water), ocean.union(town_sea), [*tagged, *town_tagged], ways, nodes,
        core.union(perimeter),decks,height,sea_level,landmarks,flow_lines=flow,bridge_limits=limits)
    if profiles.ocean_conflicts:
        activity(f"Sea datum exceeds water clearance at {profiles.ocean_conflicts} modeled road decks")
    shared=MunicipalWater(profiles.surfaces,core,regional["step"],height,roads.covers)
    cover_conflicts=shared.cover_conflicts()
    if cover_conflicts:
        activity(f"Water elevation limits modeled cover over {cover_conflicts} tunnel spans")
    shared.write(path,regional,dem,roads.manifest)
    return shared, profiles


class PageEffects:
    """One rendered section's contributions to the whole-city atlas and records, in emission order."""
    def __init__(self, idx):
        self.idx=idx
        self.drawing=[];self.places=[];self.candidates=[];self.fuel=[];self.fuel_aliases=[]
        self.reference_urls=[];self.path_areas=[];self.grass_areas=[]
        self.roadside=None;self.finishes=[];self.index=None
    def poly(self, polygon, color):
        self.drawing.append(("poly",polygon,color))
    def line(self, points, color, width):
        self.drawing.append(("line",points,color,width))
    def paste(self, tint, mask):
        self.drawing.append(("paste",tint,mask))


_section_renderers={}

def _render_section(task):
    """Pool entry: rebuild the shared Whole City setup once per worker, then render one section."""
    job,idx=task
    key=job[1]
    renderer=_section_renderers.get(key)
    if renderer is None:
        c,output,directory,source_boundary,discovered,water_plan,core_osm=job
        output=Path(output)
        streets=json.loads((output/"Streets.json").read_text(encoding="utf8"))
        with contextlib.redirect_stdout(io.StringIO()):
            # The main worker already reported the shared setup.
            renderer=build(c,streets,output,Path(directory),source_boundary,discovered,
                           water_plan=Path(water_plan),core_osm=core_osm,section_worker=True)
        _section_renderers.clear()
        _section_renderers[key]=renderer
    return renderer(idx)


def render_sections(name, count, render_page, job):
    """Yield each section's effects in page order, from a process pool when cores allow."""
    from parallel_pool import run_ordered, worker_count
    workers=worker_count(count)
    if not workers:
        for idx in range(count):
            stage(65+int(29*idx/max(1,count)),f"{name} \u00b7 rendering section {idx+1} of {count}")
            yield render_page(idx)
        return
    activity(f"Rendering {count} sections with {workers} worker processes")
    ready={};following=0;done=0
    for (_,idx),page in run_ordered(_render_section,[(job,idx) for idx in range(count)],workers,
                                     f"rendering {name} sections"):
        done+=1
        stage(65+int(29*done/count),f"{name} \u00b7 rendered section {idx+1} ({done} of {count})")
        ready[idx]=page
        while following in ready:
            yield ready.pop(following)
            following+=1


def build(c, streets, output, directory, source_boundary, discovered=None, *, water_plan, core_osm=None, section_worker=False):
    us_markings=us_road_markings(c)
    name,geo,url,osm_id=source_boundary
    stage(65,"Rendering the full municipality of "+name)
    directory.mkdir(exist_ok=True)
    lon,lat=c["longitude"],c["latitude"];sx=111320*math.cos(math.radians(lat));sz=111070
    from temperate_ground import airfield_axis_width, humid_east, keep_finish, keep_tile_landuse, plausible_grass, tile_route_margin
    temperate=humid_east((lon,lat),c.get("countryCode",""))
    def local(xy):return (xy-np.array([lon,lat]))*np.array([sx,sz])
    perimeter=shapely.make_valid(shapely.transform(geo,local))
    west,south,east,north=perimeter.bounds
    hx=math.ceil(max(-west,east,c["width"]/2+80));hz=math.ceil(max(-south,north,c["depth"]/2+80))
    core=box(-c["width"]/2-67,-c["depth"]/2-63,c["width"]/2+67,c["depth"]/2+63)
    from real_landmarks import LandmarkDistrict, append_municipal_exteriors, district_mesh_budget
    landmarks=LandmarkDistrict((lon,lat),(sx,sz),perimeter,perimeter,discovered)
    with gzip.open(water_plan, "rt", encoding="utf-8") as stream:
        hydrography=json.load(stream)
    reg,dem=hydrography["terrain"],hydrography["terrainSource"]
    step,x0,z0=reg["step"],reg["x"],reg["z"]
    height=municipal_height(streets["ground"],reg)
    tile_dir = Path(water_plan).parent / "municipal-tiles"
    catalog = json.loads((tile_dir / "catalog.json").read_text(encoding="utf8"))
    meta,template,pages=municipal_tiles(perimeter,core,lon,lat,sx,sz,catalog)
    from world_cover import MunicipalCover, acquire as acquire_cover
    cover_dir=Path(water_plan).parent/"municipal-cover"
    if not section_worker and pages:
        cover_dir.mkdir(exist_ok=True)
        acquire_cover(cover_dir,",".join(map(str,geo.bounds)),regional=True)
    regional_cover=MunicipalCover(cover_dir,(lon,lat),(sx,sz))
    from carriageways import concrete_road
    from grade_separation import BRIDGE_SOFFIT_DEPTH
    from road_grades import StationCuts
    from municipal_roadside import PageRoads, RoadsideArchive, mapped_rows, concrete_deck_index, fitted_deck_guards, deck_guard_returns
    from municipal_roads import sample_page
    from road_grades import ROAD_HEADROOM
    from route_rules import Restrictions
    from traffic_routes import append_municipal
    outer=perimeter.difference(core)
    core_tracks=streets.get("coreRoadGrades",{})
    grade=outer_road_plan(c,water_plan,geo,perimeter,core,height,core_tracks,core_osm,hydrography.get("roads"))
    shared_water=MunicipalWater.read(hydrography,core,height,grade.covers)
    road_osm,road_source,render_osm=grade.osm,grade.source,grade.render_osm
    roads_osm,road_ways,road_nodes,road_lanes,road_shoulders=grade.roads,grade.ways,grade.nodes,grade.lanes,grade.shoulders
    from site_replacements import streamed_fuel_roofs, streamed_shell_alias
    fuel_canopies=[(key,roof,*streamed_canopy_heights(tags,roof,height))
                   for key,tags,roof in streamed_fuel_roofs(road_osm,road_ways,road_nodes,outer)
                   if not landmarks.owns(roof)]
    fuel_index=shapely.STRtree([roof for _,roof,_,_ in fuel_canopies])
    fuel_receipt={}
    garage_sources=StreamedGarageSources(road_ways,road_nodes,road_osm)
    from large_site_buildings import SiteIndex, mapped_rows as mapped_large_site_rows, fallback_height as large_site_height
    municipal_large_sites=SiteIndex(mapped_large_site_rows(road_ways,road_nodes,road_osm))
    from sports_surfaces import PitchSurfaces, closed_sport_ways
    sports=PitchSurfaces(closed_sport_ways(road_ways,road_nodes))
    road_tracks,road_crossings,road_at=grade.tracks,grade.crossings,grade.road_at
    station_cuts={road.key:StationCuts(road.line,road.footprint,road_tracks.get(road.key),core_tracks.get(road.key,()))
                  for road in roads_osm if road.key in road_tracks or road.key in core_tracks}
    ramp_marking_cuts=(ramp_edge_openings(((r.key,r.tags,r.line,r.width,road_lanes[r.key]) for r in roads_osm),
                                        road_ways,road_nodes) if us_markings else {})
    turn_arrows={}
    def grade_height(x,z):
        return float(height(np.asarray(x),np.asarray(z)))
    page_road_index=shapely.STRtree([road.footprint for road in roads_osm])
    boundary_roads=[(road.key,road.tags,line,road.width,road_lanes[road.key])
                    for road in roads_osm for line in parts(road.line.intersection(grade.traffic_scope),"LineString") if line.length>.25]
    outer_crosswalks={}
    if us_markings and road_osm is not None:
        from us_crosswalks import mapped_crossings
        crossing_nodes={n.get("id"):{p.get("k"):p.get("v") for p in n.findall("tag")}
                        for n in road_osm.iter("node") if n.find("tag") is not None}
        crossing_sites=list(mapped_crossings(grade.shown,road_ways,road_nodes,crossing_nodes))
        turn_arrows=mapped_turn_arrows(road_ways,road_nodes,
            {road.key:(road.width,road_lanes[road.key]) for road in roads_osm},streets.get("drivingSide")=="left",crossing_sites)
        for crossing in crossing_sites:
            for key,marks in crossing.paint:
                outer_crosswalks.setdefault(key,[]).append(marks)
    roadside_archive=RoadsideArchive(directory)
    barriers=mapped_rows(road_ways,road_nodes,grade.outer_identity) if grade.shown else []
    barrier_index=shapely.STRtree([row.source for row in barriers])
    concrete_decks=concrete_deck_index(road_ways,road_nodes,grade.outer_identity) if grade.shown else {}
    openings=[((float(n.get("lon"))-lon)*sx,(float(n.get("lat"))-lat)*sz,
               {p.get("k"):p.get("v") for p in n.findall("tag")})
              for n in road_osm.iter("node") if any(t.get("k") in ("entrance","barrier") for t in n.findall("tag"))] if road_osm is not None else []
    opening_index=shapely.STRtree([Point(x,z) for x,z,_ in openings])
    building_access_barriers=frontage_barriers(road_ways,road_nodes,openings)
    size=(max(8,round(2304*hx/max(hx,hz))),max(8,round(2304*hz/max(hx,hz))))
    atlas=Image.new("RGB",size,"#172b31");draw=ImageDraw.Draw(atlas)
    def pixel(x,z):return ((x/hx+1)*size[0]*.5,(1-z/hz)*size[1]*.5)
    def draw_poly(poly,color):
        draw.polygon([pixel(x,z) for x,z in poly.exterior.coords],fill=color)
        for ring in poly.interiors:draw.polygon([pixel(x,z) for x,z in ring.coords],fill="#172b31")
    for p in parts(perimeter,"Polygon"):draw_poly(p,"#525c55")
    reference_urls=[]
    index=[]
    from map_icons import tile_category
    municipal_places={}
    municipal_candidates={}
    trace_grass_area=trace_path_area=0.0
    from walking_bridges import build as build_footbridges, road_sidewalks
    from bake_walks import clipped_deck_faces
    # Solve once on the uncut way. Clip the same raised deck into both pages
    # so streaming and navigation agree at their common edge.
    bridge_faces=[];rail_faces=[]
    road_keys,rim_openings=road_sidewalks(road_ways,road_nodes,road_tracks)
    matches={}
    for key,road_key in road_keys.items():
        road=road_tracks[road_key]
        matches[key]=SimpleNamespace(line=road.line,footprint=road.footprint,width=road.width,
                                     height=lambda x,z,k=road_key:road_at(k,x,z))
    water_index=shapely.STRtree([s.footprint for s in shared_water.surfaces])
    def surface_level(x,z):
        index=water_index.query(Point(x,z),predicate="dwithin",distance=.001)
        return max(shared_water.surfaces[i].height(x,z) for i in index) if len(index) else grade_height(x,z)
    def collect_bridge(_,vertices,uv,color,mode,indices,**kwargs):
        bridge_faces.append((vertices,indices))
    def collect_rail(_,vertices,uv,color,mode,indices,**kwargs):
        rail_faces.append((vertices,indices))
    bridge_nav=build_footbridges(road_ways,road_nodes,outer,SimpleNamespace(height=grade_height),
                                 boundary_roads,lambda label,*args:label,collect_bridge,
                                 water=shared_water.water,water_height=surface_level,sidewalk_decks=matches,edge_rows=[],barriers=barrier_index,rail_face=collect_rail)
    public_faces={id(vertices) for vertices,_ in bridge_nav}
    face_index=shapely.STRtree([Polygon([(x,z) for x,_,z in v]) for v,_ in bridge_faces])
    # A rail panel can be vertical. Give its entire tiny collider to the page
    # containing its center instead of flattening it through a 2D deck clip.
    rail_centers=shapely.STRtree([Point(np.mean([p[0] for p in v]),np.mean([p[2] for p in v])) for v,_ in rail_faces])
    placed_rails=set()
    # Each section renders from the shared setup alone and returns its effects on the
    # whole-city records. Serial and pooled builds replay them in page order.
    rail_owner={}
    fuel_first_page={}
    for idx,(_,_,mask,_) in enumerate(pages):
        for i in rail_centers.query(mask,predicate="intersects"):
            rail_owner.setdefault(int(i),idx)
        for i in fuel_index.query(mask,predicate="intersects"):
            if fuel_canopies[i][1].intersection(mask).area>.01:
                fuel_first_page.setdefault(int(i),idx)
    def render_page(idx):
        tx,ty,mask,_=pages[idx]
        page=PageEffects(idx)
        tile = vector_tile((tile_dir / f"{tx}-{ty}.pbf").read_bytes())
        groups=[Mesh() for _ in range(10)];roads=[]
        garage_meshes={finish:GarageMesh() for finish in GARAGE_FINISHES}
        concrete_ranges=[];fallback_pavement=[];deck_guards=[]
        for i in rail_centers.query(mask,predicate="intersects"):
            if rail_owner[int(i)]==idx:
                groups[WALL].add(*rail_faces[i])
        for index_ in face_index.query(mask,predicate="intersects"):
            vertices,indices=bridge_faces[index_]
            kind=PAVING if id(vertices) in public_faces else ROAD
            for triangle in clipped_deck_faces(vertices,indices,mask):
                groups[kind].add(triangle,[0,1,2])
        paint_roads=[];road_ends={};nominal_walks=[];roadside_walks=[];walk_axes=[]
        opening_candidates=[]
        shells=[];architecture={};road_query=[];road_surfaces=[];protected=[];land_use=[]

        mapped_grass=[];mapped_paving=[];walk_corridors=[];hard_land=[];woody_cover=[];grass_exclusions=[]

        def features(layer,with_id=False):
            for props, geometry, feature_id in municipal_features(tile,layer,tx,ty,local,mask):
                yield (props,geometry,feature_id) if with_id else (props,geometry)
        # The outer pages come from OpenMapTiles. A vector feature ID is not an OSM way ID.
        for layer in ("poi","transportation_name"):
            for props,shape_part,feature_id in features(layer,with_id=True):
                kind={props.get("class"),props.get("subclass")}
                interest=kind & {"attraction","monument","memorial","museum","theatre","artwork",
                                 "castle","ruins","place_of_worship","town_hall","tower","viewpoint"}
                named_bridge=layer=="transportation_name" and props.get("brunnel")=="bridge"
                title=props.get("name")
                icon=tile_category(props) if layer=="poi" else ""
                if not (icon or (title and (interest or named_bridge))):continue
                center=shape_part.representative_point()
                token=str(feature_id) if feature_id else f"{center.x:.0f},{center.y:.0f}"
                identity=f"OpenMapTiles/{layer}/{token}/{title}"
                if icon:
                    page.places.append((identity,dict(osm=identity,name=title or "",icon=icon,x=round(center.x,2),z=round(center.y,2))))
                if not title or not (interest or named_bridge):continue
                page.candidates.append((identity,dict(osm="",sourceId=identity,name=title,
                    status="needs model or visual verification",x=round(center.x,2),z=round(center.y,2))))
        # Subdivide terrain and wide surface polygons at grid triangles so roads follow grade.
        page_bounds=mask.bounds
        page_west,page_south,page_east,page_north=page_bounds
        if not (all(map(math.isfinite,page_bounds)) and page_west<page_east and page_south<page_north):
            raise ValueError(f"Invalid bounds for municipal section {idx+1}")
        grids=[]
        for zz in range(z0+math.floor((page_south-z0)/step)*step,math.ceil(page_north),step):
            for xx in range(x0+math.floor((page_west-x0)/step)*step,math.ceil(page_east),step):
                grids.extend([Polygon([(xx,zz),(xx+step,zz),(xx+step,zz+step)]),Polygon([(xx,zz),(xx+step,zz+step),(xx,zz+step)])])
        tree=shapely.STRtree(grids)
        def graded(kind,g,offset,surface_height=height,down=False,stations=None):
            ids=tree.query(g,predicate="intersects")
            triangles=tree.geometries[ids]
            for cut in shapely.intersection(near_triangles(g,triangles,step),triangles):
                for p in parts(cut,"Polygon"):
                    if p.area>.002:
                        for part in stations.surface(p) if stations is not None else (p,):
                            groups[kind].surface(part,surface_height,offset,down=down)
        def road_top(shape,offset,surface_height,concrete,stations=None):
            start=groups[ROAD].count
            graded(ROAD,shape,offset,surface_height,stations=stations)
            count=groups[ROAD].count-start
            if concrete and count:
                if concrete_ranges and concrete_ranges[-2]+concrete_ranges[-1]==start:
                    concrete_ranges[-1]+=count
                else:
                    concrete_ranges.extend((start,count))
        raw_mask=mask if render_osm else mask.intersection(grade.outer_identity)
        fallback_mask=Polygon() if render_osm else mask.difference(grade.outer_identity)
        page_roads=[roads_osm[i] for i in page_road_index.query(raw_mask,predicate="intersects")]
        road_ground=shapely.union_all([road.footprint for road in page_roads if road.kind=="ground"])
        ground_concrete=shapely.union_all([road.footprint for road in page_roads
                                           if road.kind=="ground" and concrete_road(road.tags)])
        if not render_osm:
            road_ground=road_ground.intersection(raw_mask)
        portal_cut=grade.portal_cut.intersection(mask)
        wet=shared_water.water.intersection(mask)
        land=mask.difference(wet)
        background=land.difference(road_ground.union(portal_cut))
        tile_pitches=[]
        for props,g in features("landuse"):
            usage=props.get("class")
            if temperate and keep_tile_landuse(props):grass_exclusions.append(g)
            if usage=="pitch":tile_pitches.append((0,props,g))
            if usage in ("parking","railway"):hard_land.append(g)
            if usage in ("forest","scrub","shrubbery"):woody_cover.append(g)
            if usage in ("grass","meadow") or (usage!="pitch" and props.get("surface")=="grass"):mapped_grass.append(g)
            if usage:land_use.append((0,{"landuse":usage},g))
        for props,g in features("park"):
            protected.append(g)
            if temperate and keep_finish({**props,"leisure":props.get("leisure") or props.get("class")}):
                grass_exclusions.append(g)
            if (props.get("leisure") or props.get("class"))=="pitch":
                tile_pitches.append((0,props,g))
        field_surfaces=sports.page(mask,tile_pitches)
        mapped_grass.extend(field_surfaces["turf"])
        hard_land.extend(field_surfaces["bare"])
        mapped_paving.extend(field_surfaces["hard"])
        for props,g in features("landcover"):
            protected.append(g)
            if temperate and (props.get("class") in ("sand","rock","ice","farmland","wetland") or
                              keep_finish({**props,"natural":props.get("subclass")})):
                grass_exclusions.append(g)
            if props.get("class") in ("wood","forest","scrub") or props.get("subclass") in ("wood","forest","scrub","shrubbery"):
                woody_cover.append(g)
            if props.get("class")=="grass" or props.get("subclass") in ("grass","grassland","meadow"):
                mapped_grass.append(g)
        # Buffer an axis before clipping to the page, so a diagonal runway keeps
        # its full width at a section edge. The largest supported half-width is 45 m.
        airways=municipal_features(tile,"aeroway",tx,ty,local,mask.buffer(45),clip=False) if "aeroway" in tile else ()
        for props,g,_ in airways:
            kind=props.get("class")
            if kind not in ("runway","taxiway","apron","helipad") or props.get("brunnel") in ("bridge","tunnel"):
                continue
            surfaces=list(parts(g,"Polygon"))
            width=airfield_axis_width(props)
            if width:
                surfaces.extend(line.buffer(width/2,cap_style=2) for line in parts(g,"LineString"))
            if props.get("surface") in ("grass","turf"):
                mapped_grass.extend(surfaces)
            else:
                hard_land.extend(surfaces)
        if not wet.is_empty:
            protected.append(wet)
            for bed,_,xyz,faces in shared_water.clipped_meshes(mask):
                groups[GROUND if bed else WATER].add(xyz,faces)
            for p in parts(wet,"Polygon"):page.poly(p,"#51818a")
        labels=[(p.get("name",""),g) for p,g in features("transportation_name") if p.get("name") and g.geom_type in ("LineString","MultiLineString")]
        names=shapely.STRtree([g for _,g in labels])
        for road in page_roads:
            road_tags=road.tags;key=road.key;width=road.width
            section=road.footprint.intersection(raw_mask)
            if section.area<=.002:
                continue
            road_surfaces.append(section)
            road_y=sample_page(road_at,key) if key in road_tracks or key in core_tracks else height
            stations=station_cuts.get(key)
            if road.kind=="ground" and not concrete_road(road_tags) and section.intersects(ground_concrete):
                road_top(section.difference(ground_concrete),-.025,road_y,False,stations)
                road_top(section.intersection(ground_concrete),-.025,road_y,True,stations)
            else:
                road_top(section,-.025,road_y,concrete_road(road_tags),stations)
            if key in turn_arrows:
                for arrow in parts(turn_arrows[key],"Polygon"):
                    if road.footprint.covers(arrow):
                        graded(PALE_PAINT,arrow.intersection(section),-.009,road_y,stations=stations)
            for marks in outer_crosswalks.get(key,()):
                graded(PALE_PAINT,marks.intersection(section),.002,road_y,stations=stations)
            if road.kind=="bridge":
                graded(ROAD,section,-BRIDGE_SOFFIT_DEPTH,road_y,down=True,stations=stations)
            if road.kind!="ground":
                opening=grade.openings.get(key)
                def edge_top(x,z):
                    floor=road_at(key,x,z)
                    if road.kind=="bridge":
                        return floor+.68
                    if opening is not None and not opening.covers(Point(x,z)):
                        return min(grade_height(x,z),floor+ROAD_HEADROOM)
                    return max(floor+.14,grade_height(x,z))
                for side,shoulder in zip((1,-1),road_shoulders.get(key,(0,0))):
                    rim=road.line.offset_curve(side*(width/2+shoulder)).intersection(raw_mask)
                    fitted, replaced=fitted_deck_guards(road,side,shoulder,rim,raw_mask.intersection(grade.outer_identity),
                                                         page_roads,concrete_decks)
                    if fitted:
                        deck_height=lambda x,z,road_key=key:road_at(road_key,x,z)
                        deck_guards.extend((barrier,deck_height) for barrier in fitted)
                    if key in rim_openings:
                        rim=rim.difference(rim_openings[key])
                    for edge in parts(rim.difference(replaced.buffer(.001,cap_style="flat")) if fitted else rim,"LineString"):
                        for section_edge in stations.edge(edge) if stations is not None else (edge,):
                            groups[WALL].road_edge(section_edge.segmentize(3),
                                lambda x,z:road_at(key,x,z)-BRIDGE_SOFFIT_DEPTH,edge_top)
                    for edge in parts(replaced,"LineString"):
                        for section_edge in stations.edge(edge) if stations is not None else (edge,):
                            groups[WALL].road_edge(section_edge.segmentize(3),
                                lambda x,z:road_at(key,x,z)-BRIDGE_SOFFIT_DEPTH,
                                lambda x,z:road_at(key,x,z)-.025)
                    if fitted:
                        for edge in deck_guard_returns(fitted,replaced):
                            groups[WALL].road_edge(edge,
                                lambda x,z:road_at(key,x,z)-.025,edge_top)
            clipped_axes=list(parts(road.line.intersection(raw_mask),"LineString"))
            if us_markings and not any(segment.length>=.25 for segment in clipped_axes):
                # The road's paved flank can enter a page without its centreline.
                paint_roads.append((key,road.line,width,road_lanes[key],road_tags,section,road_y,-.009,road.line))
            for line in clipped_axes:
                if line.length<.25:
                    continue
                lanes=road_lanes[key]
                road_query.append((key,road_tags,line,width,lanes))
                for end in (line.coords[0],line.coords[-1]):
                    point=tuple(round(v,1) for v in end)
                    road_ends[point]=road_ends.get(point,0)+1
                if lanes>=2 or us_markings:
                    paint_roads.append((key,line,width,lanes,road_tags,section,road_y,-.009,road.line if us_markings else line))
                road_name=road_tags.get("name") or road_tags.get("ref") or "Unnamed road"
                xy=list(line.coords);roads.append((road_name,width,xy))
                page.line([pixel(x,z) for x,z in xy],"#d2cbb9",max(1,round(width*size[0]/(2*hx))))
        for props,raw_feature,_ in municipal_features(tile,"transportation",tx,ty,local,mask,clip=not us_markings):
            g=raw_feature.intersection(mask) if us_markings else raw_feature
            kind=props.get("class")
            if props.get("brunnel")=="tunnel":continue
            if kind not in DRIVE:
                route_margin=tile_route_margin(props) if temperate or regional_cover.grid is not None else 0
                if route_margin:grass_exclusions.append(g.buffer(route_margin))
                if (props.get("brunnel")!="bridge" and props.get("subclass",kind) in ("footway","pedestrian","sidewalk")
                    and props.get("surface") not in ("unpaved","grass","dirt","ground","earth","sand","gravel","fine_gravel","compacted","woodchips")):
                    mapped_paving.extend(parts(g,"Polygon"))
                    for line in parts(g,"LineString"):
                        walk_corridors.append(line.buffer(2.2,cap_style=2))
                        # Unknown footways through open land need photographic or mapped
                        # paving evidence. Accept the unmeasured roadside part as a sidewalk.
                        marked=props.get("subclass",kind) in ("sidewalk","pedestrian") or props.get("surface") in ("paved","asphalt","concrete","paving_stones","cobblestone","sett","brick")
                        (nominal_walks if marked else roadside_walks).append(line.buffer(.825,cap_style=2))
                        walk_axes.append(line)
                else:
                    protected.append(g.buffer(3))
                continue
            if fallback_mask.is_empty:
                continue
            if not raw_mask.is_empty:
                g=g.intersection(fallback_mask)
            if us_markings:
                # Vector tiles retain a feature-local axis; their provider may have already
                # divided a longer OSM way before we receive it.
                spans=((axis,line) for axis in parts(raw_feature,"LineString")
                       for line in parts(axis.intersection(fallback_mask),"LineString"))
            else:
                spans=((line,line) for line in parts(g,"LineString"))
            for axis,line in spans:
                if line.length<1:continue
                width=DRIVE[kind];roadname=props.get("name","")
                if labels and not roadname:
                    mid=line.interpolate(.5,normalized=True);near=names.query(mid.buffer(3))
                    if len(near):
                        match=max(near,key=lambda j:line.intersection(labels[j][1].buffer(2)).length)
                        if line.intersection(labels[match][1].buffer(2)).length>=min(6,line.length*.65):roadname=labels[match][0]
                surface=line.buffer(width/2,quad_segs=2).intersection(fallback_mask)
                road_surfaces.append(surface)
                for end in (line.coords[0],line.coords[-1]):
                    point=tuple(round(v,1) for v in end)
                    road_ends[point]=road_ends.get(point,0)+1
                raw_lanes=str(props.get("lanes",""))
                # OpenMapTiles omits lane counts on many minor roads. Reserve a two-lane
                # divider for broad arterial roads, and leave ambiguous streets unpainted.
                lanes=int(raw_lanes) if raw_lanes.isdigit() else 2 if kind in ("primary","secondary") and width>=7 else 0
                one=props.get("oneway")
                tags={**props,"oneway":"yes" if one in (True,1,"1","yes") else "-1" if one in (-1,"-1") else "no"}
                if not raw_lanes.isdigit() and (tags["oneway"]!="no" or props.get("ramp") or props.get("brunnel")):lanes=0
                key=f"{tx}/{ty}/{len(roads)}"
                if us_markings:
                    # Vector tiles use class/ramp and often omit explicit one-way state.
                    # Preserve that distinction so a motorway never gets an opposing line.
                    tags["highway"] = kind+"_link" if props.get("ramp") in (1, "1", True, "yes") else kind
                    if one is None:
                        tags.pop("oneway",None)
                    else:
                        tags["oneway"]=str(one).lower()
                if lanes>=2 or us_markings:
                    paint_roads.append((key,line,width,lanes,tags,surface,height,.124,axis))
                road_query.append((key,{**props,"name":roadname,"highway":"residential" if kind=="minor" else kind},line,width,0))
                fallback_pavement.append((surface,concrete_road(props)))
                xy=list(line.coords);roads.append((roadname or "Unnamed road",width,xy))
                page.line([pixel(x,z) for x,z in xy],"#d2cbb9",max(1,round(width*size[0]/(2*hx))))
        junctions=shapely.union_all([Point(xz).buffer(8.8,quad_segs=4) for xz,count in road_ends.items() if count>=3])
        left_hand=streets.get("drivingSide")=="left"
        lines=[rec[2] for rec in road_query]
        road_index=shapely.STRtree(lines)
        paint_jobs={}
        for key,line,width,lanes,tags,surface,road_y,paint_offset,axis in paint_roads:
            # A bent road may enter a page more than once. Paint its full axis
            # once after collecting all local cuts and visible surface components.
            owner=id(axis)
            if owner not in paint_jobs:
                paint_jobs[owner]=SimpleNamespace(key=key,axis=axis,width=width,lanes=lanes,tags=tags,
                    road_y=road_y,offset=paint_offset,cuts=[junctions],surfaces={})
            job=paint_jobs[owner]
            job.surfaces[id(surface)]=surface
            # Tiles can keep an arterial continuous at a side-street junction.
            # Leave shared endpoints of a continuous, two-segment road painted.
            for other_idx in road_index.query(line,predicate="intersects"):
                other=lines[other_idx]
                if other is line:continue
                for hit in parts(line.intersection(other),"Point"):
                    if page_roads and abs(road_at(key,hit.x,hit.y)-road_at(road_query[other_idx][0],hit.x,hit.y))>2.5:
                        continue
                    d1=line.project(hit);d2=other.project(hit)
                    if min(d1,line.length-d1)>.25 or min(d2,other.length-d2)>.25:
                        job.cuts.append(hit.buffer(8.8,quad_segs=4))
        for job in paint_jobs.values():
            surfaces=list(job.surfaces.values())
            surface=surfaces[0] if len(surfaces)==1 else shapely.union_all(surfaces)
            for marks,color in road_markings(job.axis,job.width,job.lanes,job.tags,left_hand,shapely.union_all(job.cuts),surface,
                                              us=us_markings,edge_opening=ramp_marking_cuts.get(job.key)):
                graded(PALE_PAINT if color=="white" else YELLOW_PAINT,marks,job.offset,job.road_y,
                       stations=station_cuts.get(job.key))
        for i in fuel_index.query(mask,predicate="intersects"):
            key,roof,soffit,top=fuel_canopies[i]
            if roof.intersection(mask).area <= .01:
                continue
            keepout=shapely.union_all([road_ground.intersection(roof),
                    *[g.intersection(roof) for g,_ in fallback_pavement if g.intersects(roof)],
                    *[g.intersection(roof) for g in protected if g.intersects(roof)]])
            supports=emit_streamed_canopy(roof,mask,soffit,top,groups[WALL],groups[ROOF],
                                          height=height,keepout=keepout)
            page.fuel.append((int(i),dict(feature=key,owner="mapped streamed fuel canopy",
                    center=list(roof.centroid.coords[0]),soffitY=round(soffit,3),topY=round(top,3),
                    pages=[],tileAliases=[],supportCount=0),supports))
        large_site_counts={}
        for props,outline,tile_id in municipal_features(tile,"building",tx,ty,local,mask,clip=False):
            for footprint in parts(outline,"Polygon"):
                alias=next((i for i in fuel_index.query(footprint,predicate="intersects")
                            if fuel_first_page.get(int(i),len(pages))<=idx
                            and streamed_shell_alias(fuel_canopies[i][1],footprint,mask)),None)
                if alias is not None:
                    page.fuel_aliases.append((int(alias),dict(page=idx,feature=tile_id)))
                    continue
                top,roof,raised_base=outer_building_span(props,footprint,height)
                garage=garage_sources.resolve(props,footprint) if raised_base is None else None
                family=None
                if garage is None and raised_base is None:
                    if municipal_large_sites.vendor_open_area(footprint):
                        continue
                    family=municipal_large_sites.vendor_use(props,footprint)
                    if family and props.get("render_height") is None:
                        top,roof,raised_base=outer_building_span({**props,"render_height":large_site_height(family)},footprint,height)
                for poly in parts(footprint.intersection(mask),"Polygon"):
                    if poly.area<2 or landmarks.owns(poly):continue
                    key=len(shells);shells.append((key,props,poly))
                    architecture[key]={"heightMetres":top}
                    if family:
                        architecture[key]["largeSiteBuilding"]={"family":family.family,"source":family.basis,"site":family.site}
                        large_site_counts[family.family]=large_site_counts.get(family.family,0)+1
                    if garage:
                        tags,full_outline,entries=garage
                        garage_height=outer_garage_height(tags,props)
                        point=full_outline.representative_point()
                        base=float(height(np.asarray(point.x),np.asarray(point.y)))
                        def page_garage_face(material,vertices,uv,indices,collides):
                            if material=="stall-paint":
                                groups[PALE_PAINT].add(vertices,indices)
                            else:
                                garage_meshes[material].add_face(vertices,uv,indices)
                        owned=emit_garage(full_outline,tags,base,garage_height,page_garage_face,
                                         entrance=entries,ground=lambda x,z:float(height(np.asarray(x),np.asarray(z))),
                                         clip=poly,detail=False)
                        if owned is not None:
                            architecture[key].update(heightMetres=garage_height,parkingStructure=owned)
                            page.poly(poly,"#405052")
                            continue
                    if raised_base is None and garage is None:
                        opening_candidates.append((key,footprint,roof))
                    groups[WALL].walls(poly,height,roof,raised_base)
                    groups[ROOF].surface(poly,lambda x,z:np.full_like(x,roof))
                    page.poly(poly,"#405052")
        # A photograph supplies boundaries only. Render traced ground with the same materials as mapped land.
        def area_union(geometries):
            polygons=[p for geom in geometries for p in parts(geom,"Polygon")]
            return shapely.union_all(polygons,grid_size=.025) if polygons else Polygon()
        def clip_area(geom,boundary):
            return area_union([shapely.intersection(geom,boundary,grid_size=.025)])
        def exclude_area(geom,obstacles):
            return area_union([shapely.difference(geom,obstacles,grid_size=.025)])
        hard=area_union([landmarks.mask.intersection(mask),*road_surfaces,*hard_land,*[p for _,_,p in shells]])
        available=exclude_area(area_union([land]),hard)
        road_area=area_union(road_surfaces)
        roadside=clip_area(area_union(roadside_walks),road_area.buffer(4.5)) if roadside_walks else Polygon()
        paths=clip_area(area_union([*mapped_paving,*nominal_walks,roadside]),available)
        reference,reference_url=town_cover(mask.bounds,lon,lat,sx,sz)
        if reference is not None:
            page.reference_urls.append(reference_url)
            corridor=clip_area(area_union(walk_corridors),available)
            traced_paths=area_union([reference.path_surface(corridor)])
            paths=area_union([paths,traced_paths])
            page.path_areas.append(traced_paths.area)
        plantable=exclude_area(available,paths)
        grass=clip_area(area_union(mapped_grass),plantable)
        if reference is not None:
            traced_grass=clip_area(trace_town_grass(reference),exclude_area(plantable,area_union(woody_cover)))
            page.grass_areas.append(traced_grass.area)
            grass=area_union([grass,traced_grass])
        broad_grass=broad_woody=broad_crop=Polygon()
        cover_window=regional_cover.window(mask.bounds,reference)
        if cover_window is not None:
            # Respect the vector sources, including mapped land uses that do not
            # emit a dedicated mesh. Use imagery-derived grass and paths first.
            reserved=area_union([hard,wet,paths,portal_cut,road_ground,*protected,
                                 *[g for _,_,g in land_use],*woody_cover,*grass_exclusions,grass])
            # Keep coarse cells clear of the page writer's 25 mm vector snap.
            eligible=background.difference(reserved.buffer(.035,quad_segs=2))
            broad_grass,broad_woody,broad_crop=regional_cover.page(cover_window,eligible)
        inferred=Polygon()
        if temperate:
            fallback=exclude_area(plantable,area_union([*woody_cover,*grass_exclusions]))
            if reference is not None and reference.rgb is not None:
                vegetation=plausible_grass(reference.rgb,reference.nir)
                fallback=clip_area(trace_town_grass(reference,vegetation),fallback)
            # Keep inferred turf at the existing base grade. Split the page base
            # once so this material does not add another ground collider below it.
            inferred=exclude_area(clip_area(fallback,background),area_union([grass,broad_crop,broad_woody]))
        base_grass=area_union([broad_grass,inferred])
        if not broad_grass.is_empty or not broad_woody.is_empty or not broad_crop.is_empty:
            base_grass=base_grass.intersection(background).difference(broad_woody).difference(broad_crop)
        if base_grass.is_empty and broad_woody.is_empty:
            graded(GROUND,background,0)
        else:
            base_plain=background.difference(base_grass).difference(broad_woody)
            graded(GROUND,base_plain,0)
            graded(GRASS,base_grass,0)
            graded(WOODY,broad_woody,0)
        display_grass=area_union([grass,base_grass])
        def grade_cover(kind,geom,offset,surface_height=height):
            # Clip complex traces into small windows before intersecting individual terrain triangles.
            if geom.is_empty:return
            x1,z1,x2,z2=geom.bounds
            span=step*4
            for x in range(math.floor(x1/span)*span,math.ceil(x2),span):
                for z in range(math.floor(z1/span)*span,math.ceil(z2),span):
                    window=shapely.clip_by_rect(geom,x,z,x+span,z+span)
                    if window.is_empty:continue
                    if not window.is_valid:window=shapely.make_valid(window)
                    graded(kind,window,offset,surface_height)
        woody=exclude_area(clip_area(area_union(woody_cover),plantable),grass)
        grade_cover(WOODY,woody,.025)
        grade_cover(GRASS,grass,.025)
        # Lower the walk only where its mapped axis actually enters a road.
        road_boundary=road_area.boundary
        tile_boundary=mask.boundary
        shapely.prepare(paths)
        lips=[]
        for axis in walk_axes:
            if not axis.intersects(road_area):continue
            for hit in parts(axis.intersection(road_boundary),"Point"):
                if tile_boundary.distance(hit)<=.1 or not paths.intersects(hit.buffer(.15)):continue
                station=axis.project(hit)
                ends=[axis.interpolate(max(0,station-1)),axis.interpolate(min(axis.length,station+1))]
                if min(point.distance(road_area) for point in ends)<.02 and max(point.distance(road_area) for point in ends)>.35:
                    lips.append(hit)
        anchors=shapely.union_all(lips)
        shoulders=anchors.buffer(1.8,quad_segs=5)
        ramps=clip_area(paths,shoulders) if lips else Polygon()
        grade_cover(PAVING,exclude_area(paths,ramps) if lips else paths,.225)
        if not ramps.is_empty:
            toe=clip_area(ramps,anchors.buffer(.80,quad_segs=5))
            grade_cover(PAVING,toe,.122)
            def sloped_walk(x,z):
                fraction=np.clip((shapely.distance(shapely.points(x,z),anchors)-.8),0,1)
                return height(x,z)+.122+.103*fraction
            grade_cover(PAVING,exclude_area(ramps,toe),0,sloped_walk)
            protected.append(ramps)
        # Passing paths as paving below reserves them for pedestrians while allowing street furniture on wide stretches.
        for geometry,tint in ((area_union([woody,broad_woody]),"#3c5748"),(display_grass,"#698953"),(paths,"#b2ac9e")):
            if geometry.is_empty:continue
            overlay=Image.new("1",size);brush=ImageDraw.Draw(overlay)
            for patch in sorted(parts(geometry,"Polygon"),key=lambda p:-p.area):
                brush.polygon([pixel(x,z) for x,z in patch.exterior.coords],fill=1)
                for ring in patch.interiors:brush.polygon([pixel(x,z) for x,z in ring.coords],fill=0)
            page.paste(tint,overlay)
        plots,site_footprints,extra_buildings=modern_city_sites(
            mask,SimpleNamespace(height=lambda x,z:height(np.array(x),np.array(z))),{},{},{},
            land_use,shapely.union_all(road_surfaces),road_query,shells,architecture,
            [landmarks.mask,*protected,*[p for _,_,p in shells]],grass,paths,paths,
            {"signs":[],"streetObjects":[],"lamps":[],"shopSigns":[]},[],page=True)
        for site in plots:
            if site["model"] in ("Bench","Trash Bin","Umbrella Table","News Box 02") and paths.covers(Point(site["x"],site["z"])):
                site["y"]=round(site["y"]+.105,3)
        for p in extra_buildings:page.poly(p,"#405052")
        if fallback_pavement:
            concrete=shapely.union_all([surface for surface,is_concrete in fallback_pavement if is_concrete])
            asphalt=shapely.union_all([surface for surface,is_concrete in fallback_pavement if not is_concrete])
            road_top(asphalt.difference(concrete),.105,height,False)
            road_top(concrete,.105,height,True)
        if page_roads:
            reviewed_barriers=[barriers[i] for i in barrier_index.query(mask,predicate="intersects")]
            access=[((openings[i][0],openings[i][1]),openings[i][2])
                    for i in opening_index.query(mask.buffer(15),predicate="intersects")]
            grade_clearance=[portal_cut,*[r.footprint for r in page_roads
                                                    if r.kind=="ground" and r.key in road_tracks]]
            page_context=PageRoads.from_solved(
                page_roads,grade_height,grade_clearance=grade_clearance,entrance_nodes=access)
            scrub=shapely.union_all([g for props,g in features("landcover")
                                    if props.get("class")=="scrub" or props.get("subclass")=="scrub"])
            plant_roads=area_union([road_ground,*[surface for surface,_ in fallback_pavement]])
            section_roadside=RoadsideArchive(directory)
            section_roadside.page(idx,raw_mask,grade.outer_identity,page_context,paths,wet,shapely.union_all([p for _,_,p in shells]),
                          shapely.union_all(woody_cover),scrub,mapped=reviewed_barriers,deck_guards=deck_guards,
                          tree_road_surface=plant_roads)
            page.roadside=section_roadside
        facade_openings,opening_counts=page_openings(opening_candidates,shells,architecture,road_query,land_use,
            list(features("housenumber")),list(features("poi")),mask,paths,ramps,height,site_footprints,building_access_barriers)
        scenery={"sites":plots,"matchedRoadPaving":True,"concreteRoadRanges":concrete_ranges}
        used_finishes=[finish for finish,mesh in garage_meshes.items() if mesh.count]
        page.finishes=used_finishes
        with (directory/f"{idx}.bin").open("wb") as f:
            wrote_openings=write_town_page(f,groups,garage_meshes,roads,scenery,facade_openings)
        page.index=dict(west=page_west,south=page_south,east=page_east,north=page_north,
                          crossingApproaches=len(lips),rampAreaM2=round(ramps.area,2),largeSiteBuildings=large_site_counts)
        if broad_grass.area+broad_woody.area+broad_crop.area>0:
            page.index["worldCoverM2"]=dict(grass=round(broad_grass.area,2),woody=round(broad_woody.area,2),
                                            agriculturalBase=round(broad_crop.area,2))
        if wrote_openings:
            page.index["inferredFacadeOpenings"]=opening_counts
        return page
    if section_worker:
        return render_page
    def apply(page):
        nonlocal trace_path_area,trace_grass_area
        for op,*args in page.drawing:
            if op=="poly":draw_poly(*args)
            elif op=="line":draw.line(args[0],fill=args[1],width=args[2])
            else:atlas.paste(args[0],(0,0,*size),args[1])
        for identity,record in page.places:municipal_places.setdefault(identity,record)
        for identity,record in page.candidates:municipal_candidates.setdefault(identity,record)
        for i,record,supports in page.fuel:
            receipt=fuel_receipt.setdefault(i,record)
            receipt["pages"].append(page.idx)
            receipt["supportCount"]+=supports
        for i,alias in page.fuel_aliases:
            fuel_receipt[i]["tileAliases"].append(alias)
        reference_urls.extend(page.reference_urls)
        for area in page.path_areas:trace_path_area+=area
        for area in page.grass_areas:trace_grass_area+=area
        if page.roadside is not None:roadside_archive.merge(page.roadside)
        if page.finishes:
            streets["finishTiles"]=sorted(set(streets.get("finishTiles",()))|set(page.finishes))
        index.append(page.index)
    section_job=(c,str(output),str(directory),source_boundary,discovered,str(water_plan),core_osm)
    for page in render_sections(name,len(pages),render_page,section_job):
        apply(page)
    roadside_archive.finish()
    if boundary_roads:
        restrictions=Restrictions(road_osm)
        if not render_osm:
            from municipal_road_recovery import verified_route_rows
            boundary_roads=verified_route_rows(boundary_roads,road_osm,restrictions)
        traffic_footprint=shapely.union_all([road.footprint for road in roads_osm]).intersection(grade.traffic_scope)
        # Missing-source seams never stand in for the municipality's real portals.
        append_municipal(output/"TrafficRoutes.json",boundary_roads,road_ways,road_nodes,
                         perimeter,traffic_footprint,road_at,left_hand=streets.get("drivingSide")=="left",
                         restrictions=restrictions,
                         circuit_coverage=None if render_osm else list(parts(grade.traffic_scope,"Polygon")))
    with Image.open(output/"DistrictMap.png") as coremap:
        left,top=pixel(-c["width"]/2,c["depth"]/2);right,bottom=pixel(c["width"]/2,-c["depth"]/2)
        atlas.paste(coremap.resize((max(1,round(right)-round(left)),max(1,round(bottom)-round(top))),Image.Resampling.LANCZOS),(round(left),round(top)))
    atlas.save(output/"DistrictMap.png")
    streets["landmarks"]=append_municipal_exteriors(output/"District.borough",landmarks,height,streets["ground"]["datum"],
        district_mesh_budget(c["width"],c["depth"]))
    modeled={r["osm"]:r["status"] for r in streets["landmarks"]}
    for row in streets.get("landmarkInventory",[]):
        if row["osm"] in modeled:row["status"]=modeled[row["osm"]]
    streets.setdefault("landmarkInventory",[]).extend(municipal_candidates.values())
    streets["places"].extend(municipal_places.values())
    streets["ground"]["regional"]=reg
    streets["town"]=dict(name=name,halfX=hx,halfZ=hz,pages=index,
                         roadGeometrySource="OpenStreetMap" if render_osm else "OpenMapTiles fallback",
                         outerTrafficSource="OpenStreetMap route identities" if render_osm else "Unavailable",
                         roadGradeCrossings=road_crossings if render_osm else [])
    if fuel_receipt:
        streets["town"]["fuelCanopies"]=list(fuel_receipt.values())
    coverage_report={}
    if not render_osm:
        coverage_report["trafficCoverage"]=dict(outerAreaM2=round(outer.area),
            matchedAreaM2=round(grade.outer_identity.area),
            sources=grade.manifest.get("recovery",{}).get("sources",[]))
        streets["town"].update(coverage_report)
        if not grade.outer_identity.is_empty:
            streets["town"].update(roadGeometrySource="OpenStreetMap and OpenMapTiles fallback",
                outerTrafficSource="Partial OpenStreetMap route identities",roadGradeCrossings=road_crossings)
    (output/"Streets.json").write_text(json.dumps(streets,separators=(",",":")),encoding="utf8")
    cover_report={}
    if pages and regional_cover.grid is not None:
        cover_report=json.loads((cover_dir/"world-cover.json").read_text(encoding="utf8"))
        counts={kind:round(sum(page.get("worldCoverM2",{}).get(kind,0) for page in index),2)
                for kind in ("grass","woody","agriculturalBase")}
        cover_report.update(classAreasM2=counts,appliedM2=round(sum(counts.values()),2))
    (directory/"sources.json").write_text(json.dumps(dict(municipality=name,boundaryURL=url,osmRelation=osm_id,
        boundary=mapping(geo),boundaryAdjusted=bool(c.get("boundary")),roadSource=road_source,groundReferences=reference_urls,tracedGrassM2=round(trace_grass_area),tracedPathM2=round(trace_path_area),worldCover=cover_report,tiles=template,zoom=ZOOM,credit=meta["attribution"],terrain=dem,terrainCredit=(dem["attribution"]+". "+dem["license"] if dem.get("license") else TERRAIN_ATTRIBUTION),**coverage_report)),encoding="utf8")
    return name
