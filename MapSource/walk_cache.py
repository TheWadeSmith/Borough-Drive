"""Keep exact pedestrian-navigation results for repeated generated-area renders."""
from functools import lru_cache
from hashlib import sha256
import json
from pathlib import Path
from zlib import error as ZlibError
import platform
import struct
import sys

import mapbox_earcut
import numpy as np
import shapely
from shapely.errors import ShapelyError

from area_downloads import cache_folder, cached, save_cache
from elevation import Ground
import geometry_reuse

_BUDGET = 16 * 1024 * 1024
_MAX_GEOMETRIES = 100000
_HEADER = struct.Struct("<4siiii")


@lru_cache(maxsize=1)
def _version():
    import elevation

    source = Path(__file__)
    worker = geometry_reuse.worker_identity(source.parent)
    if worker is None:
        return None
    identity = (
        "walking-nav-v1", sys.version, sys.platform, platform.machine(),
        shapely.__version__, shapely.geos_capi_version_string,
        np.__version__, mapbox_earcut.__version__,
    )
    version = sha256(repr(identity).encode())
    version.update(worker)
    for path in (source, source.with_name("bake_walks.py"), Path(elevation.__file__),
                 Path(geometry_reuse.__file__)):
        version.update(sha256(path.read_bytes()).digest())
    return version.digest()


def _add_bridge_walks(digest, walks):
    """Hash ordered span coordinates and indices with no aggregate JSON allocation."""
    digest.update(struct.pack("<I", len(walks)))
    vertices_seen = indices_seen = 0
    for vertices, indices in walks:
        vertices_seen += len(vertices)
        indices_seen += len(indices)
        if vertices_seen > 65536 or indices_seen > 196608 or len(indices) % 3:
            return False
        digest.update(struct.pack("<II", len(vertices), len(indices)))
        for xyz in vertices:
            if (len(xyz) != 3 or any(type(coord) not in (int, float, np.float64)
                                     or not -1000000 <= coord <= 1000000 for coord in xyz)):
                return False
            digest.update(struct.pack("<ddd", *xyz))
        for index in indices:
            if not isinstance(index, (int, np.integer)) or not 0 <= index < len(vertices):
                return False
            digest.update(struct.pack("<I", index))
    return True


def path_for(play, sidewalk, roads, green, solid, crossings, ground, bridge_walks):
    """Key the inputs after the worker has appended all mapped crossings."""
    folder = cache_folder()
    if (folder is None or type(ground) is not Ground or ground._play_values is None
            or len(bridge_walks) > 16384):
        return None
    heights = ground._play_values
    if (heights.ndim != 2 or heights.dtype != np.float64 or heights.nbytes > 1024 * 1024
            or not np.isfinite(heights).all() or len(ground.tiles) > _MAX_GEOMETRIES):
        return None
    tree_tiles = ground.tree.geometries
    if len(tree_tiles) != len(ground.tiles) or any(a is not b for a, b in zip(tree_tiles, ground.tiles)):
        return None
    try:
        version = _version()
        if version is None:
            return None
        digest = sha256(version)
        grid = (ground.x, ground.z, ground.step, heights.shape)
        geometry_reuse.hash_frame(digest, json.dumps(grid, allow_nan=False, default=lambda v: v.item()).encode())
        geometry_reuse.hash_frame(digest, heights.astype("<f8", copy=False).tobytes())
        if not _add_bridge_walks(digest, bridge_walks):
            return None
        for geometries in ((play, sidewalk, roads, green), solid, crossings, ground.tiles):
            if not geometry_reuse.add_ordered_geometries(digest, geometries):
                return None
    except (OSError, ValueError, TypeError, AttributeError, ShapelyError):
        return None
    return folder / "Navigation" / (digest.hexdigest() + ".cache")


def _valid_output(data, summary):
    if len(data) < _HEADER.size or len(data) >= _BUDGET:
        return False
    magic, vertices, indices, anchors, split = _HEADER.unpack_from(data)
    if (magic != b"BDW2" or vertices <= 0 or indices <= 0 or indices % 3
            or not 0 <= split <= indices or split % 3 or anchors < 4
            or len(data) != _HEADER.size + 12 * vertices + 4 * indices + 12 * anchors):
        return False
    if (not isinstance(summary, list) or len(summary) != 3
            or any(type(n) is not int or not 0 <= n < 10**10 for n in summary)
            or summary[2] != anchors):
        return False
    offset = _HEADER.size + vertices * 12
    triangles = np.frombuffer(data, "<i4", indices, offset=offset)
    return (triangles.min() >= 0 and triangles.max() < vertices
            and np.isfinite(np.frombuffer(data, "<f4", vertices * 3, offset=_HEADER.size)).all()
            and np.isfinite(np.frombuffer(data, "<f4", anchors * 3, offset=offset + 4 * indices)).all())


def restore(cache, output):
    try:
        saved = cached(cache, 14, max_bytes=_BUDGET)
    except (OSError, ValueError, RuntimeError, EOFError, ZlibError):
        return None
    if saved is None:
        return None
    data, meta = saved
    if (not isinstance(meta, dict) or meta.get("inputs") != cache.stem
            or meta.get("sha256") != sha256(data).hexdigest()
            or not _valid_output(data, meta.get("summary"))):
        return None
    output.write_bytes(data)
    return meta["summary"]


def store(cache, output, summary):
    try:
        if output.stat().st_size >= _BUDGET:
            return
        data = output.read_bytes()
    except OSError:
        return
    if _valid_output(data, summary):
        save_cache(cache, data, {"inputs": cache.stem, "sha256": sha256(data).hexdigest(),
                                "summary": summary}, budget=_BUDGET, compress=True)
