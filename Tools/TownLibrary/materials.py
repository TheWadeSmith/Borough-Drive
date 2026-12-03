"""Portable preview materials for saved Borough Drive finishes."""
from pathlib import Path
import bpy

RELIEF = {
    "canvasspruce": "canvaswine", "canvasflax": "canvaswine", "buffarch": "archbrick",
    **{v + "enamel": "sashenamel" for v in ("ivory", "iron", "umber")},
    **{v + "base": "shopbase" for v in ("ivory", "iron", "umber")},
}


class Materials:
    def __init__(self, archive, cache, finish_archive=None):
        self.archive = archive
        self.extra = finish_archive
        self.extra_members = set(finish_archive.namelist()) if finish_archive else set()
        self.members = set(archive.namelist()) | self.extra_members
        self.cache = Path(cache)
        self.cache.mkdir(parents=True, exist_ok=True)
        self.materials = {}

    def image(self, member, data=False):
        if member not in self.members:
            return None
        name = Path(member).name
        img = bpy.data.images.get(name)
        if img:
            return img
        path = self.cache / name
        source = self.extra if member in self.extra_members else self.archive
        path.write_bytes(source.read(member))
        img = bpy.data.images.load(str(path))
        if data:
            img.colorspace_settings.name = "Non-Color"
        img.pack()
        img.filepath = "//Packed/" + name
        return img

    def material(self, key):
        if key in self.materials:
            return self.materials[key]
        mat = bpy.data.materials.new(key)
        mat.use_nodes = True
        self.materials[key] = mat
        nodes = mat.node_tree.nodes
        link = mat.node_tree.links.new
        bs = nodes.get("Principled BSDF")
        bs.inputs["Roughness"].default_value = .76
        if key == "Leaf spray":
            leaf = nodes.new("ShaderNodeTexImage")
            leaf.image = self.image("Finishes/leaf-sprays.png")
            link(leaf.outputs["Color"],bs.inputs["Base Color"])
            link(leaf.outputs["Alpha"],bs.inputs["Alpha"])
            return mat
        if key.startswith("Atlas / "):
            atlas = nodes.new("ShaderNodeTexImage")
            atlas.image = self.image(key.partition(" / ")[2] + ".png")
            link(atlas.outputs["Color"], bs.inputs["Base Color"])
            link(atlas.outputs["Alpha"], bs.inputs["Alpha"])
            return mat

        uv = nodes.new("ShaderNodeTexCoord")
        attr = nodes.new("ShaderNodeVertexColor")
        attr.layer_name = "Borough tint"
        link(attr.outputs["Color"], bs.inputs["Base Color"])
        if key.startswith("Finish / "):
            name = key.partition(" / ")[2]
            tex = self.image("Finishes/" + name + "-color.png")
            if tex:
                mapped = nodes.new("ShaderNodeVectorMath")
                mapped.operation = "SCALE"
                mapped.inputs["Scale"].default_value = 1 / 1.92
                link(uv.outputs["UV"], mapped.inputs[0])
                relief = RELIEF.get(name, name)
                for prefix in ("paintedbrick", "stainedwood"):
                    if name.startswith(prefix):
                        relief = prefix
                for channel, image in (("color", tex), ("normal", self.image("Finishes/" + relief + "-normal.png", True)), ("surface", self.image("Finishes/" + relief + "-surface.png", True))):
                    if not image:
                        continue
                    node = nodes.new("ShaderNodeTexImage")
                    node.image = image
                    link(mapped.outputs[0], node.inputs["Vector"])
                    if channel == "color":
                        link(node.outputs["Color"], bs.inputs["Base Color"])
                    elif channel == "normal":
                        normal = nodes.new("ShaderNodeNormalMap")
                        normal.inputs["Strength"].default_value = .7
                        link(node.outputs["Color"], normal.inputs["Color"])
                        link(normal.outputs[0], bs.inputs["Normal"])
                    else:
                        separate = nodes.new("ShaderNodeSeparateColor")
                        link(node.outputs["Color"], separate.inputs["Color"])
                        link(separate.outputs["Red"], bs.inputs["Metallic"])
                        inv = nodes.new("ShaderNodeMath")
                        inv.operation = "SUBTRACT"
                        inv.inputs[0].default_value = 1
                        link(node.outputs["Alpha"], inv.inputs[1])
                        link(inv.outputs[0], bs.inputs["Roughness"])
            return mat

        if key in ("Saved display glass", "Saved window glass", "Saved lit sash"):
            if key == "Saved lit sash":
                bs.inputs["Emission Color"].default_value=(1.,.52,.19,1)
                bs.inputs["Emission Strength"].default_value=0
            bs.inputs["Roughness"].default_value = .14
            bs.inputs["Metallic"].default_value = .26
            if key == "Saved display glass":
                transparent = nodes.new("ShaderNodeBsdfTransparent")
                mix = nodes.new("ShaderNodeMixShader")
                mix.inputs[0].default_value = .79
                link(bs.outputs[0], mix.inputs[1])
                link(transparent.outputs[0], mix.inputs[2])
                link(mix.outputs[0], nodes.get("Material Output").inputs["Surface"])
        elif key in ("Asphalt", "Concrete", "Ground cover", "Brick veneer"):
            # Unity's procedural streetscape shader has no standalone material.
            # These preview shaders preserve saved tint and metre-scale UV.
            if key == "Brick veneer":
                brick = nodes.new("ShaderNodeTexBrick")
                brick.offset = .5
                brick.inputs["Scale"].default_value = 1
                brick.inputs["Brick Width"].default_value = .205
                brick.inputs["Row Height"].default_value = .072
                brick.inputs["Mortar Size"].default_value = .003
                brick.inputs["Mortar"].default_value = (.42,.32,.24,1)
                link(attr.outputs["Color"], brick.inputs["Color1"])
                link(attr.outputs["Color"], brick.inputs["Color2"])
                link(uv.outputs["UV"], brick.inputs["Vector"])
                link(brick.outputs["Color"], bs.inputs["Base Color"])
            else:
                noise = nodes.new("ShaderNodeTexNoise")
                noise.inputs["Scale"].default_value = 22 if key == "Ground cover" else 85
                link(uv.outputs["UV"], noise.inputs["Vector"])
                bump = nodes.new("ShaderNodeBump")
                bump.inputs["Strength"].default_value = .22
                bump.inputs["Distance"].default_value = .014
                link(noise.outputs["Fac"], bump.inputs["Height"])
                link(bump.outputs[0], bs.inputs["Normal"])
        elif key == "Display interior":
            link(attr.outputs["Color"], bs.inputs["Emission Color"])
            bs.inputs["Emission Strength"].default_value = .32
        return mat


PHYSICAL_FINISH = {
    "Sidewalks (survey) / broomconcrete": "broomconcrete",
    "Surveyed paths / broomconcrete": "broomconcrete",
    "Driveways / broomconcrete": "broomconcrete",
    "Surveyed parking / broomconcrete": "broomconcrete",
    "Granite curbs / castconcrete": "castconcrete",
}


def surface_key(layer, mode):
    if layer in PHYSICAL_FINISH:
        return "Finish / " + PHYSICAL_FINISH[layer]
    if layer.startswith("District finish "):
        return "Finish / " + layer.split()[2]
    if layer.startswith(("Tree canopies","Shrub crowns")):
        return "Leaf spray"
    if layer.startswith("Storefront glazing"):
        return "Saved display glass"
    if layer.startswith("Display interiors"):
        return "Display interior"
    if mode == 28:
        return "Saved lit sash"
    if mode == 23:
        return "Saved window glass"
    if mode in (4, 30):
        return "Asphalt"
    if mode in (5, 11, 12, 119):
        return "Concrete"
    if mode in (1, 3, 33, 35, 65, 67, 97, 99):
        return "Brick veneer"
    if mode == 6:
        return "Ground cover"
    return "District vertex colour"
