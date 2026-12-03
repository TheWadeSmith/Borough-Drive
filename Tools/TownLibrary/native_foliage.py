"""Use renderer-emitted visible leaves with their source normals and alpha atlas."""
from pathlib import Path
import gzip
import json
import bpy
import numpy as np


def leaf_material(atlas):
    atlas=Path(atlas).resolve()
    name="Native cutout / "+atlas.name
    mat=bpy.data.materials.get(name)
    if mat:
        return mat
    mat=bpy.data.materials.new(name)
    mat.use_nodes=True
    nodes=mat.node_tree.nodes
    link=mat.node_tree.links.new
    bs=nodes.get("Principled BSDF")
    bs.inputs["Roughness"].default_value=.86
    image=nodes.new("ShaderNodeTexImage")
    image.image=bpy.data.images.load(str(atlas))
    image.image.pack()
    image.image.filepath="//Packed/"+atlas.name
    color=nodes.new("ShaderNodeVertexColor")
    color.layer_name="Native leaf tint"
    mult=nodes.new("ShaderNodeMixRGB")
    mult.blend_type="MULTIPLY"
    mult.inputs[0].default_value=1
    link(image.outputs["Color"],mult.inputs[1])
    link(color.outputs["Color"],mult.inputs[2])
    link(mult.outputs[0],bs.inputs["Base Color"])
    mask=nodes.new("ShaderNodeMath")
    mask.operation="GREATER_THAN"
    mask.inputs[1].default_value=.36
    link(image.outputs["Alpha"],mask.inputs[0])
    link(mask.outputs[0],bs.inputs["Alpha"])
    return mat


def apply_native_leaf(obj,part,folder):
    m=obj.data
    atlas=(Path(folder)/part["textureFile"]).resolve()
    root=Path(folder).resolve()
    if not atlas.is_relative_to(root) or not atlas.is_file():
        raise ValueError("Missing foliage atlas "+str(atlas))
    mat=leaf_material(atlas)
    tint=m.color_attributes.new(name="Native leaf tint",type="FLOAT_COLOR",domain="POINT")
    rgba=np.asarray(part["rgba"],np.float32)/255
    rgba[:,:3]*=(.91,.84,.80)
    tint.data.foreach_set("color",rgba.flatten())
    m.materials.clear()
    m.materials.append(mat)
    normals=np.array(part["normals"],np.float32)
    if normals.shape!=(len(m.vertices),3):
        raise ValueError("Incomplete foliage normal array")
    m.polygons.foreach_set("use_smooth",np.ones(len(m.polygons),bool))
    m.normals_split_custom_set_from_vertices(normals[:,[0,2,1]].tolist())
    obj["foliage_lod"]=part.get("lod","")
    obj["foliage_texture_file"]=part["textureFile"]
    obj["species_mode"]=part.get("speciesMode","")
    obj["source_texture"]=part.get("textureMember",atlas.name)
    obj["source_layer"]=part["layer"]


class StudyCrowns:
    """Load render buffers exported for the same saved district and study rectangles."""
    def __init__(self,path,area_hash,bounds):
        self.folder=path.parent
        self.data=json.loads(gzip.decompress(path.read_bytes()))
        if self.data["archiveSHA256"]!=area_hash or self.data["bounds"]!={k:list(v) for k,v in bounds.items()}:
            raise ValueError("Foliage archive or study bounds differ from the selected source")
        self.sources={}
        for item in self.data["items"]:
            key=(item["tile"],item["crown"])
            if key in self.sources:
                raise ValueError("Duplicate native foliage record "+str(key))
            self.sources[key]=item
        self.checked=set()

    def check(self,scene,tile,indices):
        for index in indices:
            key=(tile,int(index))
            if key not in self.sources:
                raise ValueError("Missing native crown "+str(key))
            self.checked.add((scene,key))

    def add(self,scenes,mesh,materials):
        counts={label:0 for label in scenes}
        for label,key in sorted(self.checked):
            part=self.sources[key]["part"]
            faces=np.asarray(part["indices"],np.int32).reshape(-1,3)[:,::-1]
            obj=mesh(key[0]+" / "+str(key[1]),part["positions"],part["uv"],part["rgba"],
                     faces,["Leaf spray"]*len(faces),scenes[label].collection,materials)
            apply_native_leaf(obj,part,self.folder)
            counts[label]+=1
        return counts
