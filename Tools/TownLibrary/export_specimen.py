"""Export one edited Blender library collection to the local worker fixture format.

blender -b library.blend --python export_specimen.py -- --collection NAME --out specimen.json.gz
Output is for geometry review. Production admission still belongs to the relevant emitter.
"""
import argparse
import gzip
import json
from pathlib import Path
import sys

import bpy
import numpy as np

sys.path.insert(0,str(Path(__file__).resolve().parent))
from materials import surface_key


def export(collection):
    pivot=np.asarray(collection.get("source_pivot",[0.,0.,0.]),np.float64)
    parts=[]
    for obj in collection.all_objects:
        if obj.type!="MESH":
            continue
        deps=bpy.context.evaluated_depsgraph_get()
        evaluated=obj.evaluated_get(deps)
        m=evaluated.to_mesh(preserve_all_data_layers=True,depsgraph=deps)
        try:
            m.calc_loop_triangles()
            uv=m.uv_layers.active
            if not uv:
                raise ValueError("Missing metric UV layer: "+obj.name)
            tint=m.color_attributes.get("Borough tint")
            modes=m.attributes.get("Borough shader mode")
            groups={}
            for tri in m.loop_triangles:
                mat=m.materials[tri.material_index] if len(m.materials) else None
                layer=obj.get("source_layer",obj.name)
                if mat and mat.name.startswith("Finish / ") and mat.name != surface_key(layer,0):
                    layer="District finish "+mat.name.partition(" / ")[2]
                part=groups.setdefault(layer,dict(layer=layer,positions=[],uv=[],rgba=[],indices=[]))
                if obj.get("foliage_texture_file") and "normals" not in part:
                    part.update(normals=[],textureFile=obj["foliage_texture_file"],textureMember=obj["source_texture"],
                                lod=obj["foliage_lod"],speciesMode=obj["species_mode"],alphaMode="cutout",cull="off")
                    normal_matrix=evaluated.matrix_world.to_3x3().inverted_safe().transposed()
                # Swapping Y and Z changes handedness; restore original game winding.
                for loop in reversed(list(tri.loops)):
                    vi=m.loops[loop].vertex_index
                    co=evaluated.matrix_world@m.vertices[vi].co
                    p=np.asarray([co.x,co.z,co.y])+pivot
                    idx=vi if tint and tint.domain=="POINT" else loop
                    color=tint.data[idx].color_srgb[:3] if tint else (1.,1.,1.)
                    mode=int(modes.data[vi].value) if modes else 0
                    part["indices"].append(len(part["positions"]))
                    part["positions"].append(p.tolist())
                    part["uv"].append(list(uv.data[loop].uv))
                    if "normals" in part:
                        n=(normal_matrix@m.corner_normals[loop].vector).normalized()
                        part["normals"].append([n.x,n.z,n.y])
                    part["rgba"].append([*(round(v*255) for v in color),mode])
            parts.extend(groups.values())
        finally:
            evaluated.to_mesh_clear()
    if not parts:
        raise ValueError("No editable triangle faces in "+collection.name)
    return {"units":"metres","axes":"unity-x-east-y-up-z-north","items":[{
        "name":collection.name,"pivot":pivot.tolist(),"source":collection.get("source","Blender edit"),
        "provenance":json.loads(collection.get("provenance","{}")),"parts":parts}]}


def main():
    parser=argparse.ArgumentParser()
    parser.add_argument("--collection",required=True)
    parser.add_argument("--out",type=Path,required=True)
    args=parser.parse_args(sys.argv[sys.argv.index("--")+1:])
    data=json.dumps(export(bpy.data.collections[args.collection]),separators=(",",":"),allow_nan=False).encode()
    args.out.write_bytes(gzip.compress(data,mtime=0) if args.out.suffix==".gz" else data)


if __name__=="__main__":
    main()
