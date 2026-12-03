"""Read the shipped BD01 triangle format without starting Unity.

Positions are metres in Unity X/elevation/Z. Blender X/Y/Z are east/north/up.
Reverse triangle order with the handedness change. Raw UV and shader bytes are
kept on vertices; the finish mapping applies 1/1.92 only in the material.
"""
import re
import struct
import numpy as np

VERTEX = np.dtype([("p", "<f4", 3), ("uv", "<f4", 2), ("rgba", "u1", 4)])
TILE = re.compile(r"^(.*?) \[(-?\d+),\s*(-?\d+)\]$")


def pieces(archive, bounds, native_crowns=None):
    data = archive.read("District.borough")
    if data[:4] != b"BD01":
        raise ValueError("Unsupported district geometry")
    count, = struct.unpack_from("<i", data, 4)
    cursor = 8
    for _ in range(count):
        size, = struct.unpack_from("<H", data, cursor)
        cursor += 2
        name = data[cursor:cursor+size].decode("utf-8")
        cursor += size
        collision, nv, ni = struct.unpack_from("<?ii", data, cursor)
        cursor += 9
        end = cursor + nv * 24 + ni * 4
        if nv < 0 or ni < 0 or ni % 3 or end > len(data):
            raise ValueError("Invalid BD01 tile " + name)
        # Test triangle bounds too: large roofs and roads cross ownership tiles.
        verts = np.frombuffer(data, VERTEX, nv, cursor)
        faces = np.frombuffer(data, "<i4", ni, cursor + nv * 24).reshape((-1, 3))
        cursor = end
        if not nv or not ni:
            continue
        pos = verts["p"]
        lo, hi = pos.min(axis=0), pos.max(axis=0)
        tile = TILE.fullmatch(name)
        layer = tile[1] if tile else name
        for scene, (x0, z0, x1, z1) in bounds.items():
            if hi[0] < x0 or hi[2] < z0 or lo[0] > x1 or lo[2] > z1:
                continue
            if layer.startswith(("Tree canopies", "Shrub crowns")) and len(verts) % 91 == 0:
                if native_crowns is not None:
                    seed=pos.reshape(-1,91,3)
                    low,high=seed.min(axis=1),seed.max(axis=1)
                    needed=np.flatnonzero((high[:,0]>=x0)&(high[:,2]>=z0)&(low[:,0]<=x1)&(low[:,2]<=z1))
                    native_crowns.check(scene,name,needed)
                    continue
                from street_context import foliage
                sprays, indices = foliage(layer, verts, (x0,z0,x1,z1))
                if len(indices):
                    yield scene, name, layer, False, sprays, indices
                continue
            tri = pos[faces]
            keep = ((tri[:, :, 0].max(1) >= x0) & (tri[:, :, 0].min(1) <= x1)
                    & (tri[:, :, 2].max(1) >= z0) & (tri[:, :, 2].min(1) <= z1))
            if keep.any():
                used, remapped = np.unique(faces[keep], return_inverse=True)
                yield scene, name, layer, collision, verts[used], remapped.reshape(-1, 3)[:, ::-1]
    if cursor != len(data):
        raise ValueError("Unexpected trailing geometry data")


def ground_height(ground, x, z):
    col = np.clip((x-ground["x"])/ground["step"], 0, ground["cols"]-1.000001)
    row = np.clip((z-ground["z"])/ground["step"], 0, ground["rows"]-1.000001)
    i, j = int(col), int(row)
    u, v = col-i, row-j
    h = np.asarray(ground["values"]).reshape(ground["rows"], ground["cols"])
    a,b,c,d = h[j,i], h[j,i+1], h[j+1,i], h[j+1,i+1]
    return a+u*(b-a)+v*(d-b) if u>=v else a+v*(c-a)+u*(d-c)
