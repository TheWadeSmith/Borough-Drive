"""Blender -b 'Region Street Kit.blend' --python export_edited_kit.py -- output/meshes.json"""
from pathlib import Path
import bpy,json,sys
from mathutils import Vector

def export(target):
    region=Path(bpy.data.filepath).stem.removesuffix(" Street Kit")
    refs={"Baltimore":"https://apps.mht.maryland.gov/Medusa/PDF/BaltimoreCity/B-3703.pdf",
          "Delaware Valley":"https://www.phila.gov/media/20190530143425/Historic-District-Society-Hill.pdf",
          "Lancaster":"https://figlancaster.com/articles/lancaster-neighborhoods-west-end"}
    deps=bpy.context.evaluated_depsgraph_get();parts={}
    for collection in sorted((c for c in bpy.data.collections if c.asset_data),key=lambda c:c.name):
        faces=[]
        for source in sorted(collection.all_objects,key=lambda o:o.name):
            if source.type!="MESH":continue
            obj=source.evaluated_get(deps);mesh=obj.to_mesh()
            try:
                mesh.calc_loop_triangles();uv=mesh.uv_layers.active
                if not uv:raise ValueError("Missing UV on "+source.name)
                for tri in mesh.loop_triangles:
                    loops=tri.loops if obj.matrix_world.to_3x3().determinant()<0 else reversed(tri.loops)
                    face=[]
                    for i in loops:
                        v=obj.matrix_world@mesh.vertices[mesh.loops[i].vertex_index].co
                        face.append([round(n,5) for n in (v.x,v.z,-v.y,*uv.data[i].uv)])
                    faces.append([mesh.materials[tri.material_index].name,face])
            finally:obj.to_mesh_clear()
        if not faces:raise ValueError("Empty asset collection: "+collection.name)
        parts[collection.name]=faces
    if region=="Site Structures":
        spec={}
        for name,faces in parts.items():
            vertices=[v for _,triangle in faces for v in triangle]
            bounds=[[min(v[i] for v in vertices),max(v[i] for v in vertices)] for i in (0,2,1)]
            spec[name]=dict(dimensions=[round(hi-lo,5) for lo,hi in bounds],
                            openSide="negative Blender Y",groundContactM=0)
        data=dict(region="Site structures",units="metres",parts=parts,spec=spec)
    else:
        data=dict(region=region,reference=refs[region],units="metres",parts=parts)
    Path(target).write_text(json.dumps(data,separators=(",",":")),encoding='utf8')

if __name__=="__main__":export(sys.argv[sys.argv.index("--")+1])

