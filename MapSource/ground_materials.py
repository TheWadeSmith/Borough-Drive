"""Build and reuse the deterministic drive and terrain rasters for generated areas."""
import base64
from hashlib import sha256
import io
import json
from functools import lru_cache
import math
from pathlib import Path
import platform
import struct
import sys
import zlib

import numpy as np
import PIL
from PIL import Image, ImageFilter, features
import shapely
from shapely.errors import ShapelyError
from shapely.geometry import MultiPolygon
from shapely.ops import unary_union

import geometry_reuse
from area_downloads import cache_folder, cached, save_cache
from area_progress import activity

_BUDGET = 8 * 1024 * 1024
_REQUIRED = {"roadCells", "roadCols", "roadRows"}
_OPTIONAL = {"groundBlend", "gaiaTerrain"}


def road_dimensions(half_x, half_z):
    return tuple(min(1536, max(2, math.ceil(2 * span))) for span in (half_x, half_z))


def ground_dimensions(half_x, half_z):
    metres = max(1., 2 * max(half_x, half_z) / 1536)
    return max(2, round(2 * half_x / metres)), max(2, round(2 * half_z / metres)), metres


def terrain_resolution(half_x, half_z):
    return 128 if max(half_x, half_z) <= 375 else 256


def _contains_ground_pixels(surface, xs, zs):
    if surface.geom_type != "GeometryCollection":
        return shapely.contains_xy(surface, xs[None, :], zs[:, None])

    polygons, contacts = [], []
    parts = list(surface.geoms)
    while parts:
        part = parts.pop()
        if part.is_empty:
            continue
        kind = part.geom_type
        if kind == "GeometryCollection" or kind.startswith("Multi"):
            parts.extend(part.geoms)
        elif kind == "Polygon":
            polygons.append(part)
        else:
            contacts.append(part.bounds)

    if not polygons or not np.isfinite(contacts).all():
        return shapely.contains_xy(surface, xs[None, :], zs[:, None])
    area = polygons[0] if len(polygons) == 1 else MultiPolygon(polygons)
    if not area.is_valid:
        return shapely.contains_xy(surface, xs[None, :], zs[:, None])

    # GEOS can index the polygonal part. Only centers inside a line or point
    # envelope need the original collection predicate to preserve its boundary semantics.
    mask = shapely.contains_xy(area, xs[None, :], zs[:, None])
    if contacts:
        possible = np.zeros(mask.shape, dtype=bool)
        ascending_z = zs[::-1]
        for west, south, east, north in contacts:
            first_col = xs.searchsorted(west)
            last_col = xs.searchsorted(east, side="right")
            first_row = len(zs) - ascending_z.searchsorted(north, side="right")
            last_row = len(zs) - ascending_z.searchsorted(south)
            possible[first_row:last_row, first_col:last_col] = True
        if possible.any():
            shapely.contains_xy(surface, xs[None, :], zs[:, None], out=mask, where=possible)
    return mask


def compute(half_x, half_z, play, surface_roads, water, building_union, hard, mapped_walks,
            remaining, lawn, coast, transit_cut):
    data={}
    # A set bit certifies the entire cell inside the modeled carriageway.
    rw,rh=road_dimensions(half_x,half_z)
    rx,rz=2*half_x/rw,2*half_z/rh
    driveable=surface_roads.difference(unary_union([water,building_union,hard,mapped_walks]))
    inset=driveable.buffer(-math.hypot(rx,rz)*.5)
    mask=shapely.contains_xy(inset,(-half_x+(np.arange(rw)+.5)*rx)[None,:],(-half_z+(np.arange(rh)+.5)*rz)[:,None])
    data["roadCells"]=base64.b64encode(np.packbits(mask.ravel(),bitorder="little").tobytes()).decode("ascii")
    data["roadCols"],data["roadRows"]=rw,rh
    res=terrain_resolution(half_x,half_z)
    dx,dz=2*half_x/res,2*half_z/res
    xx,zz=np.meshgrid(-half_x+(np.arange(res)+.5)*dx,-half_z+(np.arange(res)+.5)*dz)
    land_layers=np.zeros((res,res),dtype=np.uint8)
    for code,surface in ((1,remaining),(2,lawn),(3,coast)):
        if surface.is_empty:continue
        inset=surface.buffer(-math.hypot(dx,dz)*.51)
        if not inset.is_empty:land_layers[shapely.contains_xy(inset,xx,zz)]=code
    # Soften the visual transition between natural owners without expanding
    # polygon edges at rasterization. The physical surface stays exact.
    natural=[remaining,lawn,coast]
    if sum(not geom.is_empty for geom in natural)>1:
        w,h,metres=ground_dimensions(half_x,half_z)
        xs=-half_x+(np.arange(w)+.5)*(2*half_x/w)
        zs=half_z-(np.arange(h)+.5)*(2*half_z/h)
        owners=np.zeros((h,w),dtype=np.uint8)
        for code,geom in enumerate(natural,1):
            if not geom.is_empty:
                owners[_contains_ground_pixels(geom.intersection(play),xs,zs)]=code
        # Exact pixel-center ownership is exclusive even where curved polygons
        # share an edge. Keep the feather local to the material boundary.
        feather=ImageFilter.GaussianBlur(.55/metres)
        bands=[Image.fromarray((owners==code).astype(np.uint8)*255).filter(feather)
               for code in (1,2,3)]
        encoded=io.BytesIO()
        Image.merge("RGB",bands).save(encoded,"PNG")
        data["groundBlend"]=base64.b64encode(encoded.getvalue()).decode("ascii")
    if not transit_cut.is_empty:
        land_layers[shapely.contains_xy(transit_cut.buffer(math.hypot(dx,dz)*.51),xx,zz)]=0
    if np.any(land_layers):
        data["gaiaTerrain"]={"resolution":res,"cells":base64.b64encode(land_layers.tobytes()).decode("ascii")}
    return data


@lru_cache(maxsize=1)
def _version():
    worker = geometry_reuse.worker_identity(Path(__file__).parent)
    if worker is None:
        return None
    version = sha256(repr(("ground-materials-v1", sys.version, sys.platform, platform.machine(),
                           np.__version__, shapely.__version__, shapely.geos_capi_version_string,
                           PIL.__version__, features.version_codec("zlib"))).encode())
    version.update(worker)
    for path in (__file__, geometry_reuse.__file__):
        version.update(sha256(Path(path).read_bytes()).digest())
    return version.digest()


def path_for(half_x, half_z, shapes):
    folder = cache_folder()
    if folder is None:
        return None
    try:
        version = _version()
        if version is None:
            return None
        digest = sha256(version)
        digest.update(struct.pack("<dd", half_x, half_z))
        if not geometry_reuse.add_ordered_geometries(digest, shapes):
            return None
    except (OSError, ValueError, TypeError, ShapelyError):
        return None
    return folder / "GroundMaterials" / (digest.hexdigest() + ".cache")


def _valid(data, half_x, half_z, blend):
    if not isinstance(data, dict) or not _REQUIRED <= data.keys() <= _REQUIRED | _OPTIONAL:
        return False
    rw, rh = road_dimensions(half_x, half_z)
    if (data["roadCols"], data["roadRows"]) != (rw, rh):
        return False
    if len(base64.b64decode(data["roadCells"], validate=True)) != (rw * rh + 7) // 8:
        return False
    if ("groundBlend" in data) != blend:
        return False
    if blend:
        image = base64.b64decode(data["groundBlend"], validate=True)
        width, height, _ = ground_dimensions(half_x, half_z)
        if (not image.startswith(b"\x89PNG\r\n\x1a\n\x00\x00\x00\rIHDR")
                or image[16:26] != struct.pack(">IIBB", width, height, 8, 2)):
            return False
    if "gaiaTerrain" in data:
        terrain = data["gaiaTerrain"]
        res = terrain_resolution(half_x, half_z)
        if not isinstance(terrain, dict) or terrain.keys() != {"resolution", "cells"} or terrain["resolution"] != res:
            return False
        cells = base64.b64decode(terrain["cells"], validate=True)
        if len(cells) != res * res or max(cells) > 3:
            return False
    return True


def restore(path, half_x, half_z, blend):
    try:
        entry = cached(path, 14, max_bytes=_BUDGET)
        if entry is not None:
            raw, meta = entry
            if (isinstance(meta, dict) and meta.get("inputs") == path.stem
                    and meta.get("sha256") == sha256(raw).hexdigest()):
                result = json.loads(raw)
                if _valid(result, half_x, half_z, blend):
                    return result
    except (OSError, RuntimeError, ValueError, TypeError, EOFError, zlib.error):
        pass
    return None


def store(path, result):
    data = json.dumps(result, separators=(",", ":")).encode()
    if len(data) < _BUDGET:
        save_cache(path, data, {"inputs": path.stem, "sha256": sha256(data).hexdigest()},
                   budget=_BUDGET, compress=True)


def bake(half_x, half_z, play, surface_roads, water, building_union, hard, mapped_walks,
         remaining, lawn, coast, transit_cut):
    shapes = (play, surface_roads, water, building_union, hard, mapped_walks,
              remaining, lawn, coast, transit_cut)
    path = path_for(half_x, half_z, shapes)
    if path is not None:
        blend = sum(not geometry.is_empty for geometry in (remaining, lawn, coast)) > 1
        result = restore(path, half_x, half_z, blend)
        if result is not None:
            activity("Reused drivable and ground material rasters")
            return result
    result = compute(half_x, half_z, *shapes)
    if path is not None:
        store(path, result)
    return result
