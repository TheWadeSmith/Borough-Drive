"""Read-through planar clip results for large, identically ordered surveyed pavement inputs."""
import hashlib
import json
import math
import platform
import struct
import sys
import zlib
from concurrent.futures import ThreadPoolExecutor
from functools import lru_cache
from pathlib import Path

import shapely
from shapely.errors import ShapelyError
from shapely.geometry import Polygon
from area_downloads import cached, cache_folder, save_cache

_LIMIT = 8 * 1024 * 1024
_MAX_INPUT_PARTS = 8192
_MAX_TOTAL_PARTS = 32768
_MAX_INPUT_COORDINATES = 131072
_MAX_TOTAL_COORDINATES = 262144


@lru_cache(maxsize=1)
def _version():
    runtime = f"paving-clips-v2/{shapely.__version__}/{shapely.geos_capi_version_string}/{sys.platform}/{platform.machine()}"
    # This module owns every operation contributing cached geometry. The key
    # separately binds exact ordered source masks, including the land extent.
    h = hashlib.sha256(runtime.encode("ascii"))
    h.update(Path(__file__).read_bytes())
    return h.digest()


def _supported(g):
    if (g.geom_type not in ("Polygon", "MultiPolygon") or shapely.get_srid(g)
            or shapely.get_precision(g) or shapely.get_coordinate_dimension(g) != 2):
        return False
    if g.geom_type == "MultiPolygon":
        parts = shapely.get_parts(g)
        if (shapely.get_srid(parts).any() or shapely.get_precision(parts).any()
                or (shapely.get_coordinate_dimension(parts) != 2).any()):
            return False
    return g.is_empty or all(math.isfinite(v) for v in g.bounds)


def _inside(inner, outer, tolerance):
    return (inner[0] >= outer[0]-tolerance and inner[1] >= outer[1]-tolerance
            and inner[2] <= outer[2]+tolerance and inner[3] <= outer[3]+tolerance)


def _within_input_budget(geometries):
    # Count GEOS members before inspecting their coordinates or cloning members
    # for precision validation. Neither counting step creates geometry copies.
    parts = coordinates = 0
    for shape in geometries:
        if shape.geom_type not in ("Polygon", "MultiPolygon"):
            return False
        count = int(shapely.get_num_geometries(shape))
        parts += count
        if count > _MAX_INPUT_PARTS or parts > _MAX_TOTAL_PARTS:
            return False
        count = int(shapely.get_num_coordinates(shape))
        coordinates += count
        if count > _MAX_INPUT_COORDINATES or coordinates > _MAX_TOTAL_COORDINATES:
            return False
    return coordinates >= 30000


class SurveyClipCache:
    def __init__(self, land, roads, buildings, surfaces, ordered, enabled):
        self.path = None
        self.hit = None
        self.new = {}
        self.coordinates = 0
        if not enabled:
            return
        root = cache_folder()
        if root is None or not ordered or len(ordered) > 128:
            return
        geometries = [land, roads, buildings, *(surfaces[k] for k in ordered)]
        if not _within_input_budget(geometries):
            return
        if not all(_supported(g) for g in geometries):
            return
        try:
            h = hashlib.sha256(_version())
        except OSError:
            return
        h.update(json.dumps(ordered, ensure_ascii=True, separators=(",", ":")).encode())
        for g in geometries:
            data = g.wkb
            h.update(len(data).to_bytes(8, "little"))
            h.update(data)
        self.key = h.hexdigest()
        self.path = root / "SurfaceMasks" / (self.key + ".cache")
        self.keys = [*ordered, None]
        self.land = land.bounds
        self.sources = surfaces
        try:
            found = cached(self.path, 14, max_bytes=_LIMIT)
            if found:
                data, info = found
                if (isinstance(info, dict) and info.get("inputs") == self.key
                        and hashlib.sha256(data).hexdigest() == info.get("result")):
                    self.hit = self._read(data)
        except (ShapelyError, RuntimeError, ValueError, TypeError, EOFError, zlib.error):
            pass

    def _okay(self, key, shape):
        if not _supported(shape) or not shape.is_valid:
            return False
        if shape.is_empty:
            return True
        bounds = shape.bounds
        # The final union snaps to the existing 2.5 cm grid. Individual input
        # intersections have no precision reduction and cannot exceed their source.
        if not _inside(bounds, self.land, .025 if key is None else 1e-7):
            return False
        if key is None:
            return True
        return _inside(bounds, self.sources[key].bounds, 1e-7)

    def _read(self, data):
        rows = {}
        offset = 0
        for key in self.keys:
            if offset + 4 > len(data):
                return None
            size, = struct.unpack_from("<I", data, offset)
            offset += 4
            if size < 9 or offset + size > len(data):
                return None
            geom = shapely.from_wkb(data[offset:offset+size])
            if not self._okay(key, geom):
                return None
            rows[key] = geom
            offset += size
        if offset != len(data):
            return None
        return rows if self._coverage_matches(rows) else None

    def _coverage_matches(self, rows):
        edges = [g.bounds for k,g in rows.items() if k is not None and not g.is_empty]
        if not edges:
            return rows[None].is_empty
        if rows[None].is_empty:
            return False
        x0, y0, x1, y1 = zip(*edges)
        return all(abs(a-b) <= .025 for a,b in zip(rows[None].bounds, (min(x0), min(y0), max(x1), max(y1))))

    def record(self, key, surface):
        if self.path:
            self.coordinates += int(shapely.get_num_coordinates(surface))
            if self.coordinates > _LIMIT // 16 or not _supported(surface):
                self.path = None
                self.new.clear()
            else:
                self.new[key] = surface

    def finish(self, drawn):
        if self.hit is not None:
            return self.hit[None]
        if self.path:
            self.new[None] = drawn
            packed = bytearray()
            if not self._coverage_matches(self.new):
                return drawn
            for key in self.keys:
                shape = self.new[key]
                if not self._okay(key, shape) or shapely.get_num_coordinates(shape) > _LIMIT // 16:
                    return drawn
                data = shape.wkb
                if len(packed)+4+len(data) >= _LIMIT:
                    return drawn
                packed.extend(struct.pack("<I", len(data)))
                packed.extend(data)
            save_cache(self.path, packed, {"inputs": self.key, "result": hashlib.sha256(packed).hexdigest()},
                       budget=_LIMIT, compress=True)
        return drawn


def _polygon_parts(shape):
    if shape.is_empty:
        return
    if shape.geom_type == "Polygon":
        yield shape
    elif hasattr(shape, "geoms"):
        for part in shape.geoms:
            yield from _polygon_parts(part)


def survey_clips(surfaces, ordered, land, roads, buildings, plan, *, threaded):
    drawn = Polygon()
    if plan.hit is not None:
        for key in ordered:
            surface = plan.hit[key]
            yield key, surface, list(_polygon_parts(surface)), drawn
        return

    usable = land.difference(roads).difference(buildings)

    def clip(key, claimed):
        surface = surfaces[key].intersection(usable).difference(claimed)
        parts = list(_polygon_parts(surface))
        return surface, parts, shapely.union_all([claimed, *parts], grid_size=.025) if parts else claimed

    if threaded and len(ordered) > 1:
        with ThreadPoolExecutor(max_workers=1) as worker:
            pending = worker.submit(clip, ordered[0], drawn)
            for i, key in enumerate(ordered):
                surface, parts, drawn = pending.result()
                if i + 1 < len(ordered):
                    pending = worker.submit(clip, ordered[i + 1], drawn)
                plan.record(key, surface)
                yield key, surface, parts, drawn
    else:
        for key in ordered:
            surface, parts, drawn = clip(key, drawn)
            plan.record(key, surface)
            yield key, surface, parts, drawn
