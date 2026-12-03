"""Export selected triangles from Create Area emitters for the town art library."""

import gzip
import json
from pathlib import Path
from struct import Struct


VERTEX = Struct("<5f4B")


def mark(chunks):
    """Mark existing indices before emitting an individual asset into worker chunks."""
    return {key: len(indices) for key, (_, indices) in chunks.items()}


def capture(chunks, name, pivot, source, *, since=None, provenance=None):
    """Copy just the newly referenced vertices, including the worker's final heights."""
    parts = []
    for key, (vertices, indices) in chunks.items():
        start = (since or {}).get(key, 0)
        if start == len(indices):
            continue
        if start > len(indices) or start % 3 or len(indices) % 3:
            raise ValueError(f"{name}: invalid triangle range in {key}")
        layer = key if isinstance(key, str) else key[0]
        part = dict(layer=layer, positions=[], uv=[], rgba=[], indices=[])
        remap = {}
        for index in indices[start:]:
            if index not in remap:
                if not 0 <= index < len(vertices):
                    raise ValueError(f"{name}: vertex {index} outside {layer}")
                if hasattr(vertices, "buffer"):
                    row = VERTEX.unpack_from(vertices.buffer, index * VERTEX.size)
                else:
                    row = vertices[index]
                if len(row) != 9:
                    raise ValueError(f"{name}: expected BD01 position, UV and RGBA")
                remap[index] = len(part["positions"])
                part["positions"].append(list(row[:3]))
                part["uv"].append(list(row[3:5]))
                part["rgba"].append(list(row[5:]))
            part["indices"].append(remap[index])
        parts.append(part)
    if not parts:
        raise ValueError(f"{name}: no geometry emitted")
    item = dict(name=name, pivot=list(pivot), source=source, parts=parts)
    if provenance is not None:
        item["provenance"] = provenance
    return item


def write_library(path, items):
    """Write the same explicit metre/Y-up interface used by Blender and Unity QA."""
    path = Path(path)
    data = dict(units="metres", axes="unity-x-east-y-up-z-north", items=list(items))
    raw = json.dumps(data, ensure_ascii=False, allow_nan=False, separators=(",", ":")).encode("utf-8")
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(gzip.compress(raw, compresslevel=6, mtime=0) if path.suffix == ".gz" else raw)
