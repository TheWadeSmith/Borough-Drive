"""Build a portable asset browser library and street studies from a .borougharea.

Use Blender --background --factory-startup --python build_library.py -- --help.
All game-space positions and authored fixture pivots are in metres.
"""
import argparse
from contextlib import ExitStack
import gzip
import hashlib
import json
import math
from pathlib import Path
import sys
import tempfile
from zipfile import ZipFile

import bpy
import numpy as np
from mathutils import Vector

sys.path.insert(0, str(Path(__file__).resolve().parent))
from district_io import pieces, ground_height
from materials import Materials, surface_key
from street_context import parked_cars
from library_browser import finish_catalog
from native_foliage import apply_native_leaf, StudyCrowns

SITES = {
    "01 West South row houses": ((252.,-251.,1.67), (253.,-235.8,2.2), 53),
    "02 South Bentz corner": ((210.6,7.2,1.67), (222.,-3.7,2.4), 53),
    "03 South Market lot at dusk": ((602.,25.85,1.67), (581.6,24.5,1.5), 58),
}
FAMILIES = {"SiteStructures":"Site structures", "ReviewedProps":"Reviewed furniture",
            "ReviewedDecorations":"Regional details", "ReviewedCommercial":"Reviewed commercial"}
# These commercial parts have a normalized X axis; use a studied fitting envelope for display.
DONOR_ENVELOPES = {
    "corbin-fuel-glazing": (2.288, 1.8, 1.),
    "neville-restaurant-cornice": (10.8, .27, 1.),
    "gluttonia-three-island-canopy": (26.9, 1.22, 10.8),
    "neville-restaurant-hip": (7.2, 1.3, 7.2),
}


def mesh(name, pos, uv, rgba, faces, keys, collection, materials):
    # All faces here arrive in Blender winding. foreach_set avoids per-loop Python calls.
    pos = np.asarray(pos, dtype=np.float32)
    faces = np.asarray(faces, dtype=np.int32).reshape(-1,3)
    loops = faces.flatten()
    m = bpy.data.meshes.new(name)
    m.vertices.add(len(pos))
    m.vertices.foreach_set("co", pos[:,[0,2,1]].flatten())
    m.loops.add(len(loops))
    m.loops.foreach_set("vertex_index", loops)
    m.polygons.add(len(faces))
    m.polygons.foreach_set("loop_start", np.arange(0,len(loops),3,dtype=np.int32))
    uv_layer = m.uv_layers.new(name="Source UV")
    uv_layer.data.foreach_set("uv", np.asarray(uv,np.float32)[loops].flatten())
    rgb = np.asarray(rgba, np.uint8).copy()
    modes = m.attributes.new("Borough shader mode", "INT", "POINT")
    modes.data.foreach_set("value", np.ascontiguousarray(rgb[:,3],dtype=np.int32))
    rgb[:,3] = 255
    tint = m.color_attributes.new(name="Borough tint", type="BYTE_COLOR", domain="POINT")
    tint.data.foreach_set("color_srgb", (rgb.astype(np.float32)/255).flatten())
    names, ids = np.unique(keys, return_inverse=True)
    for key in names:
        m.materials.append(materials.material(str(key)))
    m.polygons.foreach_set("material_index", np.asarray(ids,np.int32).flatten())
    m.update(calc_edges=True)
    obj = bpy.data.objects.new(name, m)
    collection.objects.link(obj)
    return obj


def layer_faces(layer, rgba, faces):
    modes = rgba[faces[:,0],3]
    keys = {m:surface_key(layer,int(m)) for m in np.unique(modes)}
    return [keys[v] for v in modes]


def collection(name, parent):
    c = bpy.data.collections.new(name)
    parent.children.link(c)
    return c


def mark(asset, source, note, rights):
    asset.asset_mark()
    asset.asset_data.description = note[:240]
    asset.asset_data.author = rights.get("attribution","Borough Drive")
    asset.asset_data.tags.new("Borough Drive")
    asset["source"] = source
    asset["provenance"] = json.dumps(rights, ensure_ascii=False)
    asset["units"] = "metres"


def kit_items(repo, lib, materials, report):
    sys.path.insert(0,str(repo/"MapSource"))
    from commercial_donors import metric_uv
    for group, label in FAMILIES.items():
        path = repo / "MapSource" / "RegionalKits" / group / "meshes.json"
        kit = json.loads(path.read_bytes())
        family = collection(label, lib)
        for name, part in kit.get("parts",kit).items():
            spec = kit.get("spec",{}).get(name, {})
            commercial = group == "ReviewedCommercial"
            if commercial:
                spec, rows = part, part["triangles"]
            else:
                rows = part
            scale = DONOR_ENVELOPES.get(name,(1.,1.,1.))
            pos, uv, keys = [], [], []
            for key, triangle in rows:
                for x, y, z, u, v in triangle:
                    if name == "gluttonia-three-island-canopy":
                        pos.append((x*scale[0], 4.42 + y*scale[1] if key == "weathertrim" else 4.43*y, z*scale[2]))
                    elif name == "neville-restaurant-hip":
                        pos.append((x*scale[0], y*scale[1], z*scale[2]))
                    else:
                        pos.append((x*scale[0], y*scale[1], -z*scale[2]))
                    uv.append((1.92*u,1.92*v))
                if commercial:
                    uv[-3:] = metric_uv(pos[-3:],downhill=name=="neville-restaurant-hip")
                if name == "gluttonia-three-island-canopy" and key == "shopframe":
                    key = "pressedbrick"
                keys.append("Finish / " + key if key != "windowglass" else "Saved window glass")
            indices = np.arange(len(pos)).reshape(-1,3)
            # SiteStructures is published via Elevation along +X (local depth is -Z).
            # Commercial import additionally reverses frontage source triangles.
            if not commercial or name in ("neville-restaurant-hip","gluttonia-three-island-canopy"):
                indices = indices[:,::-1]
            rgb = np.tile([150,162,164,0],(len(pos),1))
            obj = mesh(name, pos, uv, rgb, indices, keys, family, materials)
            origin = str(path.relative_to(repo)).replace("\\","/")
            rights = spec.get("provenance",{"attribution":"Borough Drive","license":"LicenseRef-Borough-Drive-Project"})
            mark(obj, origin, ("Reviewed fitted sample. " if commercial else "") + label + " / " + name, rights)
            obj["demonstration_fit_xyz"] = list(scale)
            obj["family"] = label
            report["items"].append({"name":name,"family":label,"triangles":len(rows),"source":origin,"provenance":rights})


def fixture_items(paths,lib,materials,report):
    family = collection("Town library specimens",lib)
    for path in paths:
        raw = path.read_bytes()
        report["fixtureFiles"][path.name]=hashlib.sha256(raw).hexdigest()
        doc = json.loads(gzip.decompress(raw) if path.suffix == ".gz" else raw)
        if doc.get("units") != "metres" or doc.get("axes") != "unity-x-east-y-up-z-north":
            raise ValueError("Unexpected specimen units/axes: "+str(path))
        for item in doc["items"]:
            if item["name"] in {entry["name"] for entry in report["items"]}:
                raise ValueError("Duplicate specimen name "+item["name"]+" in "+str(path))
            pivot = np.asarray(item["pivot"],np.float64)
            coll = collection(item["name"],family)
            count = 0
            for part in item["parts"]:
                pos = np.asarray(part["positions"],np.float64) - pivot
                rgba = np.asarray(part["rgba"],np.uint8)
                faces = np.asarray(part["indices"],np.int32).reshape(-1,3)[:,::-1]
                if len(faces):
                    obj=mesh(part["layer"],pos,part["uv"],rgba,faces,layer_faces(part["layer"],rgba,faces),coll,materials)
                    obj["source_layer"]=part["layer"]
                    if part.get("textureFile") and "normals" in part:
                        apply_native_leaf(obj,part,path.parent)
                    count += len(faces)
            if not count:
                raise ValueError("Empty specimen " + item["name"])
            rights = item.get("provenance", {"attribution":"Borough Drive","license":"LicenseRef-Borough-Drive-Project"})
            mark(coll,item["source"],item["source"],rights)
            coll["source_pivot"] = list(pivot)
            coll["family"] = path.parent.name
            report["items"].append({"name":item["name"],"family":path.parent.name,"triangles":count,"source":item["source"],"provenance":rights})


def signs(scene, rows, atlas, x0,z0,x1,z1,materials):
    for s in rows:
        x, z = s["x"], s["z"]
        if not (x0 <= x <= x1 and z0 <= z <= z1):
            continue
        h = s.get("h",0)/2 or .375
        path = s.get("printPath") or [-s["w"]/2,0,s["w"]/2,0]
        pos, uv, faces = [], [], []
        for i,(u,d) in enumerate(zip(path[::2],path[1::2])):
            t = i / (len(path)//2-1)
            px = x-u*s["nz"]+d*s["nx"]
            pz = z+u*s["nx"]+d*s["nz"]
            pos.extend(((px,s["y"]-h,pz),(px,s["y"]+h,pz)))
            if s.get("turnPrint"):
                uv.extend(((s["u"]+s["uw"],s["v"]+t*s["vh"]),(s["u"],s["v"]+t*s["vh"])))
            else:
                uv.extend(((s["u"]+t*s["uw"],s["v"]),(s["u"]+t*s["uw"],s["v"]+s["vh"])))
            if i:
                j=2*(i-1)
                faces.extend(((j,j+3,j+1),(j,j+2,j+3)))
        mesh(s.get("tenant") or atlas,pos,uv,np.tile([255]*4,(len(pos),1)),faces,["Atlas / "+atlas]*len(faces),scene.collection,materials)


def camera_and_light(scene,pose,ground,dusk):
    world = bpy.data.worlds.new(scene.name+" sky")
    world.use_nodes = True
    scene.world = world
    bg = world.node_tree.nodes.get("Background")
    bg.inputs[0].default_value = (.26,.32,.45,1) if dusk else (.51,.68,.91,1)
    bg.inputs[1].default_value = .83 if dusk else .85
    sky = world.node_tree.nodes.new("ShaderNodeTexSky")
    sky.sky_type = "MULTIPLE_SCATTERING"
    sky.sun_elevation = math.radians(2 if dusk else 31)
    sky.sun_rotation = math.radians(205)
    sky.sun_disc = False
    path = world.node_tree.nodes.new("ShaderNodeLightPath")
    mix = world.node_tree.nodes.new("ShaderNodeMixRGB")
    mix.inputs[1].default_value = bg.inputs[0].default_value
    world.node_tree.links.new(path.outputs["Is Camera Ray"], mix.inputs[0])
    world.node_tree.links.new(sky.outputs["Color"], mix.inputs[2])
    world.node_tree.links.new(mix.outputs[0],bg.inputs[0])
    sun = bpy.data.lights.new("Low evening sun" if dusk else "Afternoon sun","SUN")
    sun.energy = .9 if dusk else 3.2
    sun.angle = math.radians(3)
    sun.color = (1.,.56,.30) if dusk else (1.,.88,.73)
    obj = bpy.data.objects.new(sun.name,sun)
    scene.collection.objects.link(obj)
    obj.rotation_euler = Vector((.35,.64,-.55 if not dusk else -.20)).to_track_quat("-Z","Y").to_euler()
    cam = bpy.data.cameras.new(scene.name)
    obj = bpy.data.objects.new("View / "+scene.name,cam)
    scene.collection.objects.link(obj)
    eye, look, fov = pose
    def position(p):
        return Vector((p[0],p[1],float(ground_height(ground,*p[:2]))+p[2]))
    obj.location=position(eye)
    obj.rotation_euler=(position(look)-obj.location).to_track_quat("-Z","Y").to_euler()
    cam.sensor_fit="VERTICAL"
    cam.sensor_height=24.
    cam.lens=12/math.tan(math.radians(fov/2))
    cam.clip_end=320.
    scene.camera=obj


def dusk_sashes(scene):
    original=bpy.data.materials.get("Saved lit sash")
    if not original:
        return
    evening=original.copy()
    evening.name="Dusk / saved lit sash"
    evening.node_tree.nodes.get("Principled BSDF").inputs["Emission Strength"].default_value=.34
    for obj in scene.objects:
        for slot in obj.material_slots:
            if slot.material==original:
                slot.material=evening


def render_setup(scene, size, samples, device):
    scene.render.engine="CYCLES"
    scene.cycles.samples=samples
    scene.cycles.use_denoising=True
    scene.cycles.max_bounces=4
    if device != "CPU":
        prefs=bpy.context.preferences.addons["cycles"].preferences
        prefs.compute_device_type=device
        prefs.get_devices()
        usable=[d for d in prefs.devices if d.type==device]
        if not usable:
            raise RuntimeError(device+" requested but unavailable")
        for d in prefs.devices:
            d.use=d.type==device
        scene.cycles.device="GPU"
    scene.render.resolution_x=size
    scene.render.resolution_y=round(size*9/16)
    scene.render.resolution_percentage=100
    scene.render.image_settings.file_format="PNG"
    scene.unit_settings.system="METRIC"


def write_artist_note(out,report):
    lines=["Borough Drive | East Coast town library", "",
           "Open Borough Drive town library.blend in Blender 5.3 or later. The Asset library scene displays the specimens at their metric dimensions. To drag them into another project, add this folder in Preferences > File Paths > Asset Libraries. In an Asset Browser choose Borough Drive, then select a family.", "",
           "Scene axes are X east, Y north, Z up. A Blender unit is one metre. Each assembly has a base anchor. Source UVs are preserved, named finishes repeat every 1.92 m, and texture images and mesh thumbnails are embedded. Detailed provenance and modification records are in the file under Sources and attribution.", "",
           "The seven procedural families include assemblies and variants. The Sketchfab family presents three donor components separately for source inspection. The library also includes existing site structures and reviewed kit masters. Placement, access and collision depend on the game generator.", "",
           "Third-party credits", ""]
    seen=set()
    for row in report["items"]:
        r=row["provenance"]
        url=r.get("sourceUrl") or r.get("source","")
        identity=(url,r.get("title"),r.get("modifications"))
        if identity in seen or not url.startswith("http"):
            continue
        seen.add(identity)
        lines.extend([r.get("title") or row["name"],r.get("attribution") or r.get("author",""),
                      r.get("license",""),url,r.get("licenseUrl",""),r.get("modifications",""),""])
    lines.extend(["Project-authored components and finish assets are credited to Borough Drive. The rights of each third-party contributor apply to their component."])
    (out/"Using the library and credits.txt").write_text("\n".join(lines)+"\n",encoding="utf-8")


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--area",type=Path,required=True)
    parser.add_argument("--repo",type=Path,default=Path(__file__).resolve().parents[2])
    parser.add_argument("--out",type=Path,required=True)
    parser.add_argument("--fixture",type=Path,action="append",default=[])
    parser.add_argument("--finishes",type=Path,help="Optional worker-emitted finish PNG ZIP")
    parser.add_argument("--foliage",type=Path,help="Archive-bound renderer crown buffers for the three scenes")
    parser.add_argument("--width",type=int,default=1280)
    parser.add_argument("--samples",type=int,default=20)
    parser.add_argument("--device",default="CPU",choices=("CPU","CUDA","OPTIX","HIP","METAL"))
    parser.add_argument("--render",action="store_true")
    parser.add_argument("--studies-out",type=Path,help="Separate output folder for the study .blend and three images")
    mode=parser.add_mutually_exclusive_group()
    mode.add_argument("--studies-only",action="store_true")
    mode.add_argument("--assets-only",action="store_true")
    args=parser.parse_args(sys.argv[sys.argv.index("--")+1:])
    args.out.mkdir(parents=True,exist_ok=True)
    bpy.ops.wm.read_factory_settings(use_empty=True)
    lib_scene=bpy.context.scene
    lib_scene.name="Asset library"
    bpy.context.preferences.filepaths.save_version=0
    study_dir=args.studies_out or args.out.parent/"Frederick street studies"
    # Keep enough nearby context for oblique street sight lines while retaining full triangles.
    bounds={name:(look[0]-77,look[1]-77,look[0]+77,look[1]+77) for name,(_,look,_) in SITES.items()}
    with args.area.open("rb") as stream:
        area_hash=hashlib.file_digest(stream,"sha256").hexdigest()
    report={"sourceArea":args.area.name,"sha256":area_hash,"fixtureFiles":{},"items":[],"scenes":{}}
    with ExitStack() as stack, tempfile.TemporaryDirectory() as temp:
        archive=stack.enter_context(ZipFile(args.area))
        extra=stack.enter_context(ZipFile(args.finishes)) if args.finishes else None
        mats=Materials(archive,temp,extra)
        city=json.loads(archive.read("Streets.json"))
        if not args.studies_only:
            masters=bpy.data.collections.new("Source masters")
            masters.use_fake_user=True
            kit_items(args.repo,masters,mats,report)
            fixture_items(args.fixture,masters,mats,report)
            finish_catalog(lib_scene,masters,args.out)
            bpy.data.texts.new("Sources and attribution").write(json.dumps(report,indent=2,ensure_ascii=False))
            write_artist_note(args.out,report)
            bpy.ops.wm.save_as_mainfile(filepath=str(args.out/"Borough Drive town library.blend"),compress=True)
            (args.out/"Library inventory.json").write_text(json.dumps(report,indent=2,ensure_ascii=False),encoding="utf-8")
        if args.assets_only:
            return
        bpy.ops.wm.read_factory_settings(use_empty=True)
        bpy.context.preferences.filepaths.save_version=0
        mats=Materials(archive,temp,extra)
        first,*rest=SITES
        bpy.context.scene.name=first
        scenes={first:bpy.context.scene,**{name:bpy.data.scenes.new(name) for name in rest}}
        study_dir.mkdir(parents=True,exist_ok=True)
        native_crowns=StudyCrowns(args.foliage,area_hash,bounds) if args.foliage else None
        foliage_digest=hashlib.sha256(args.foliage.read_bytes()).hexdigest() if args.foliage else None
        for label,name,layer,collides,verts,faces in pieces(archive,bounds,native_crowns):
            obj=mesh(name,verts["p"],verts["uv"],verts["rgba"],faces,layer_faces(layer,verts["rgba"],faces),scenes[label].collection,mats)
            obj["native_collision"]=collides
            obj["source_layer"]=layer
        counts=native_crowns.add(scenes,mesh,mats) if native_crowns is not None else {}
        for idx,(label,scene) in enumerate(scenes.items()):
            for field,atlas in (("shopSigns","Storefronts"),("plaques","BuildingPlaques"),("civicSigns","CivicSigns")):
                signs(scene,city[field],atlas,*bounds[label],mats)
            parking=city.get("parkingLayout",{})
            if isinstance(parking,str):
                parking=json.loads(parking)
            occupied=parked_cars(scene,parking.get("cars",[]),bounds[label],mesh,mats)
            camera_and_light(scene,SITES[label],city["ground"],idx==2)
            if idx==2:
                dusk_sashes(scene)
            render_setup(scene,args.width,args.samples,args.device)
            report["scenes"][label]={"meshObjects":sum(o.type=="MESH" for o in scene.objects),
                                     "triangles":sum(len(o.data.polygons) for o in scene.objects if o.type=="MESH"),"pose":SITES[label],"occupancyScaleModels":occupied,
                                     "nativeCrownCount":counts.get(label),"foliageSourceSHA256":foliage_digest}
        notes=bpy.data.texts.new("Sources and interpretation")
        leaves=("The crowns use the supplied renderer buffers, source normals and cutout atlases." if native_crowns is not None
                else "The foliage cards are fitted to saved crown envelopes.")
        notes.write("Borough Drive metric town library\n\nStreet studies use saved district triangles and sign atlases. Lighting is Blender Cycles. Saved parked-car poses use class-scale stand-ins. "+leaves+"\n\n"+json.dumps(report,indent=2,ensure_ascii=False))
        bpy.context.window.scene=next(iter(scenes.values()))
        for screen in bpy.data.screens:
            for area in screen.areas:
                if area.type=="VIEW_3D":
                    area.spaces.active.region_3d.view_perspective="CAMERA"
        bpy.ops.wm.save_as_mainfile(filepath=str(study_dir/"Frederick street studies.blend"),compress=True)
        (study_dir/"Street studies receipt.json").write_text(json.dumps({"sourceArea":report["sourceArea"],"sha256":area_hash,"scenes":report["scenes"]},indent=2),encoding="utf-8")
        if args.render:
            for label,scene in scenes.items():
                scene.render.filepath=str(study_dir/(label+".png"))
                bpy.ops.render.render(write_still=True,scene=scene.name)


if __name__=="__main__":
    main()
