"""Reuse a completed, expensive union only for the exact ordered geometry operands."""
import hashlib
import math
from pathlib import Path
import platform
import sys
import zlib

import numpy as np
import shapely
from shapely.errors import ShapelyError
from shapely.ops import unary_union

from area_downloads import cache_folder, cached, save_cache


_MAX_BYTES = 8 * 1024 * 1024
_VERSION = f"borough:union-v2:{shapely.__version__}:{shapely.geos_capi_version_string}:{sys.platform}:{platform.machine()}:"


def _plain(geometries):
    # WKB preserves ordered rings and holes. It cannot encode the GEOS precision
    # model; use the ordinary operation for reduced-precision or mixed collections.
    for shape in geometries:
        if shape.geom_type not in ("Polygon", "MultiPolygon") and not shape.is_empty:
            return False
        if (shapely.get_precision(shape) != 0 or shapely.get_srid(shape) != 0
                or shapely.get_coordinate_dimension(shape) != 2):
            return False
        if shape.geom_type == "MultiPolygon":
            parts = shapely.get_parts(shape)
            if (shapely.get_precision(parts).any() or shapely.get_srid(parts).any()
                    or (shapely.get_coordinate_dimension(parts) != 2).any()):
                return False
    return True


def _valid_result(shape, bounds):
    # Check the union envelope against the inputs themselves. The digest stored
    # beside the WKB detects corruption but cannot authenticate a writable file.
    return (shape.geom_type in ("Polygon", "MultiPolygon") and not shape.is_empty
            and _plain((shape,)) and shape.bounds == bounds and shape.is_valid)


def cached_surface_union(geometries):
    folder = cache_folder()
    if (folder is None or sum(shapely.get_num_coordinates(geometries)) < 30000
            or not _plain(geometries)):
        return unary_union(geometries)
    # The extent of a union of nonempty planar polygons is the envelope of its
    # constituents. The coordinate threshold above guarantees a nonempty input.
    boxes = [shape.bounds for shape in geometries if not shape.is_empty]
    if not all(math.isfinite(edge) for box in boxes for edge in box):
        return unary_union(geometries)
    west, south, east, north = zip(*boxes)
    bounds = min(west), min(south), max(east), max(north)
    # The supplied operands include the clipped extent, all source geometry and
    # whichever exclusions the active settings select. A changed vertex is a miss.
    signature = hashlib.sha256(_VERSION.encode("ascii"))
    for shape in geometries:
        raw = shape.wkb
        signature.update(len(raw).to_bytes(8, "little"))
        signature.update(raw)
    key = signature.hexdigest()
    # Keep derived results out of the original download LRU, even when it is full.
    path = folder / "SurfaceMasks" / (key + ".cache")
    try:
        saved = cached(path, 14, max_bytes=_MAX_BYTES)
        if saved:
            raw, meta = saved
            if (isinstance(meta, dict) and meta.get("inputs") == key
                    and meta.get("result") == hashlib.sha256(raw).hexdigest()):
                decoded = shapely.from_wkb(raw)
                if _valid_result(decoded, bounds):
                    return decoded
    except (ShapelyError, RuntimeError, TypeError, EOFError, zlib.error):
        pass  # Malformed optional cache entries must fall through to the source.
    result = unary_union(geometries)
    if shapely.get_num_coordinates(result) <= _MAX_BYTES // 16 and _valid_result(result, bounds):
        raw = result.wkb
        if len(raw) < _MAX_BYTES:
            save_cache(path, raw, {"inputs": key, "result": hashlib.sha256(raw).hexdigest()},
                       budget=_MAX_BYTES, compress=True)
    return result


def hash_frame(digest, raw):
    digest.update(len(raw).to_bytes(4, "little"))
    digest.update(raw)


def worker_identity(source):
    """Return the installed package identity or a separate developer identity."""
    root = source.resolve().parent
    marker = root / "GeneratorFingerprint.txt"
    installed = root.name.casefold() == "areabuilder" or (root / "Runtime").exists()
    try:
        if installed or marker.exists():
            with marker.open("rb") as file:
                value = file.read(129)
            if len(value) > 128:
                return None
            value = value.strip()
            if len(value) != 64 or any(c not in b"0123456789abcdefABCDEF" for c in value):
                return None
            return b"installed:" + bytes.fromhex(value.decode("ascii"))

        project = root / "ProjectSettings" / "ProjectVersion.txt"
        if not (root / ".git").exists() or not project.is_file():
            return None
        # The checkout has no installed fingerprint. Bind the source-only
        # identity to the version and the same runtime archives the packer uses.
        digest = hashlib.sha256(b"source-worker-v1")
        for path in (project, *(root / "AreaTools" / name for name in
                                 ("runtime.zip", "zstandard.zip", "pmtiles-reader.zip"))):
            with path.open("rb") as file:
                digest.update(hashlib.file_digest(file, "sha256").digest())
        return b"source:" + digest.digest()
    except OSError:
        return None


_MAX_KEY_MEMBERS = 100000
_MAX_KEY_COORDINATES = 1200000
_WKB_BATCH = 256


def add_ordered_geometries(digest, geometries):
    if len(geometries) > _MAX_KEY_MEMBERS:
        return False
    shapes = np.asarray(geometries, dtype=object)
    members = shapes
    total_members = len(shapes)
    coordinates = 0
    # Preflight the entire tree before serializing. Empty collection members
    # still count toward the bound, even though they contribute no coordinates.
    for _ in range(32):
        if not len(members):
            break
        kinds = shapely.get_type_id(members)
        if ((kinds < 0).any() or shapely.get_precision(members).any()
                or shapely.get_srid(members).any()):
            return False
        leaves = members[kinds < 4]
        coordinates += int(shapely.get_num_coordinates(leaves).sum())
        if coordinates > _MAX_KEY_COORDINATES:
            return False
        collections = members[kinds >= 4]
        children = int(shapely.get_num_geometries(collections).sum())
        if not children:
            break
        total_members += children
        if total_members > _MAX_KEY_MEMBERS:
            return False
        members = shapely.get_parts(collections)
    else:
        return False

    if (shapely.get_coordinate_dimension(shapes) != 2).any():
        return False
    digest.update(len(shapes).to_bytes(4, "little"))
    for start in range(0, len(shapes), _WKB_BATCH):
        for raw in shapely.to_wkb(shapes[start:start+_WKB_BATCH]):
            hash_frame(digest, raw)
    return True
