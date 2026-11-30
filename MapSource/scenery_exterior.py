"""Read static AC3D scenery, retaining hierarchy, polygon winding and surface colour."""
import io
import re
import shlex

import mapbox_earcut
import numpy as np
from PIL import Image


def safe_name(name):
    # Asset dependencies must live beside the model in the same public tile.
    if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._ -]{0,126}", name) or ".." in name:
        raise ValueError("unsupported asset dependency")
    return name


def convert(raw, texture_bytes, heading):
    stream = io.BytesIO(raw)
    if not stream.readline().startswith(b"AC3D"):
        raise ValueError("expected AC3D geometry")
    materials, textures, blocks = [], {}, []
    triangle_count = 0

    def line():
        data = stream.readline()
        if not data:
            raise ValueError("incomplete AC3D model")
        return data.decode("latin1").strip()

    def object_mesh(parent, translation, depth=0):
        nonlocal triangle_count
        if depth > 48:
            raise ValueError("AC3D hierarchy too deep")
        rot = np.eye(3)
        offset = np.zeros(3)
        verts = None
        texture = None
        repeat = np.ones(2)
        shift = np.zeros(2)
        mat, surface = 0, 0
        while True:
            command, _, value = line().partition(" ")
            if command == "data":
                size = int(value)
                if not 0 <= size <= len(raw):
                    raise ValueError("invalid AC3D data size")
                stream.read(size)
            elif command == "loc":
                offset = np.array(value.split(), dtype=float).reshape(3)
            elif command == "rot":
                rot = np.array(value.split(), dtype=float).reshape(3, 3)
            elif command == "texture":
                texture = safe_name(shlex.split(value, posix=False)[0].strip('"'))
                if texture not in textures:
                    with Image.open(io.BytesIO(texture_bytes(texture))) as image:
                        if image.width * image.height > 16777216:
                            raise ValueError("oversized scenery texture")
                        image.thumbnail((512,512))
                        textures[texture] = np.asarray(image.convert("RGB"),dtype=float)/255
            elif command == "texrep":
                repeat = np.array(value.split(),dtype=float).reshape(2)
            elif command == "texoff":
                shift = np.array(value.split(),dtype=float).reshape(2)
            elif command == "numvert":
                count = int(value)
                if not 0 <= count <= 400000:
                    raise ValueError("invalid vertex count")
                verts = np.array([line().split()[:3] for _ in range(count)],dtype=float).reshape(count,3)
                verts = (verts @ rot + offset) @ parent + translation
            elif command == "SURF":
                surface = int(value,0)
            elif command == "mat":
                mat = int(value)
            elif command == "refs":
                count = int(value)
                if not 0 <= count <= 8192 or verts is None:
                    raise ValueError("invalid face")
                refs = [line().split() for _ in range(count)]
                if count < 3 or surface & 15:
                    continue
                ix = np.array([int(r[0]) for r in refs])
                if ix.min()<0 or ix.max()>=len(verts) or not 0<=mat<len(materials):
                    raise ValueError("invalid face index")
                color,trans = materials[mat]
                if trans >= .98:
                    continue
                xyz = verts[ix]
                if count==3:
                    tris = np.array([[0,1,2]])
                else:
                    normal = np.cross(xyz,np.roll(xyz,-1,axis=0)).sum(axis=0)
                    flat = np.delete(xyz,np.argmax(np.abs(normal)),axis=1)
                    tris = mapbox_earcut.triangulate_float64(flat,np.array([count],dtype=np.uint32)).reshape(-1,3)
                    points=xyz[tris]
                    reverse=(np.cross(points[:,1]-points[:,0],points[:,2]-points[:,0]) @ normal)<0
                    tris[reverse] = tris[reverse][:,[0,2,1]]
                if not len(tris):
                    continue
                points=xyz[tris]
                if texture:
                    uv=np.array([r[1:3] for r in refs],dtype=float)*repeat+shift
                    coords=uv[tris]
                    # Bake the texture into vertex colours so packs work offline with
                    # the same landmark shader as the installed exteriors.
                    for _ in range(3):
                        if len(points)*4+triangle_count>180000 or np.max(np.linalg.norm(points[:,1]-points[:,0],axis=1))<3:
                            break
                        def split(a):
                            b=(a+np.roll(a,-1,axis=1))*.5
                            return np.concatenate((np.stack((a[:,0],b[:,0],b[:,2]),1),
                                np.stack((b[:,0],a[:,1],b[:,1]),1),np.stack((b[:,2],b[:,1],a[:,2]),1),b))
                        points,coords=split(points),split(coords)
                    uv=coords.reshape(-1,2)%1
                    pixels=textures[texture]
                    colours=pixels[np.minimum(((1-uv[:,1])*len(pixels)).astype(int),len(pixels)-1),
                                   (uv[:,0]*pixels.shape[1]).astype(int)]*color
                else:
                    colours=np.broadcast_to(color,(points.size//3,3))
                triangle_count+=len(points)
                if triangle_count>250000:
                    raise ValueError("model exceeds district mesh budget")
                points=points.reshape(-1,3)
                blocks.append(np.column_stack((points,np.zeros((len(points),2)),colours)).astype('float32'))
            elif command == "kids":
                for _ in range(int(value)):
                    if not line().startswith("OBJECT "):
                        raise ValueError("invalid child")
                    object_mesh(rot@parent,offset@parent+translation,depth+1)
                return
    while stream.tell()<len(raw):
        record=line()
        if record.startswith("MATERIAL "):
            rgb=record.split(" rgb ")[1].split()[:3]
            materials.append((np.array(rgb,dtype=float),float(record.split(" trans ")[1].split()[0])))
        elif record.startswith("OBJECT "):
            object_mesh(np.eye(3),np.zeros(3))
    if not blocks:
        raise ValueError("no supported model surfaces")
    mesh=np.concatenate(blocks)
    if not np.isfinite(mesh).all():
        raise ValueError("invalid mesh coordinates")
    x,z=mesh[:,0].copy(),mesh[:,2].copy()
    a=np.radians(heading)
    # AC +X is south, +Z west. STG rotates counterclockwise about local up.
    mesh[:,0]=-z*np.cos(a)+x*np.sin(a)
    mesh[:,2]=-z*np.sin(a)-x*np.cos(a)
    return mesh
