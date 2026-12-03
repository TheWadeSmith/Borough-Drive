"""Set up Blender Asset Browser catalogs, mesh-derived thumbnails and a working gallery."""
import math
import uuid
import tempfile
from pathlib import Path
import bpy
import numpy as np
from mathutils import Vector

SWATCH = {"worniron":(.13,.16,.16),"castconcrete":(.55,.54,.48),"commonbrick":(.56,.27,.19),
          "pressedbrick":(.53,.24,.17),"cutstone":(.68,.62,.51),"weathertrim":(.54,.49,.40),
          "bevelsiding":(.58,.54,.45),"bark":(.30,.22,.16),"seamroof":(.27,.31,.31),
          "displayglass":(.33,.49,.52),"shopframe":(.24,.28,.26),"hedge":(.28,.42,.20),
          "ivoryenamel":(.80,.77,.66),"ivorybase":(.76,.71,.62),"boardwalk":(.48,.36,.25)}


def geometry(asset):
    objs=asset.all_objects if isinstance(asset,bpy.types.Collection) else [asset]
    for obj in objs:
        if obj.type!="MESH":
            continue
        m=obj.data
        m.calc_loop_triangles()
        points=np.empty(len(m.vertices)*3,np.float32)
        m.vertices.foreach_get("co",points)
        points=points.reshape(-1,3)
        matrix=np.asarray(obj.matrix_world)
        points=points@matrix[:3,:3].T+matrix[:3,3]
        inds=np.empty(len(m.loop_triangles)*3,np.int32)
        m.loop_triangles.foreach_get("vertices",inds)
        inds=inds.reshape(-1,3)
        colors=np.tile((.52,.48,.41),(len(inds),1))
        tint=m.color_attributes.get("Borough tint")
        if tint and len(tint.data)==len(points):
            rgb=np.empty(len(points)*4,np.float32)
            tint.data.foreach_get("color_srgb",rgb)
            colors=rgb.reshape(-1,4)[inds[:,0],:3].copy()
        mids=np.empty(len(inds),np.int32)
        m.loop_triangles.foreach_get("material_index",mids)
        for i,slot in enumerate(m.materials):
            if slot and slot.name.startswith("Finish / "):
                key=slot.name.partition(" / ")[2]
                colors[mids==i]=SWATCH.get(key,(.55,.50,.43))
        if len(inds):
            yield points[inds],colors


def thumbnail(asset):
    chunks=list(geometry(asset))
    if not chunks:
        return np.zeros(3),np.ones(3)
    triangles=np.concatenate([p for p,_ in chunks])
    colors=np.concatenate([c for _,c in chunks])
    low=triangles.min(axis=(0,1))
    high=triangles.max(axis=(0,1))
    if isinstance(asset,bpy.types.Collection) and any(o.get("source_texture") for o in asset.all_objects):
        render_cutout_preview(asset,low,high)
        return low,high
    view=np.array([.55,-.92,.53])
    view/=np.linalg.norm(view)
    right=np.cross([0,0,1],view)
    right/=np.linalg.norm(right)
    basis=np.array([right,np.cross(view,right),view])
    coords=triangles@basis.T
    a,b=coords[:,:,:2].min(axis=(0,1)),coords[:,:,:2].max(axis=(0,1))
    size=128
    xy=(coords[:,:,:2]-(a+b)*.5)*(size-12)/max(*(b-a),.01)+size/2
    normals=np.cross(triangles[:,1]-triangles[:,0],triangles[:,2]-triangles[:,0])
    normals/=np.maximum(np.linalg.norm(normals,axis=1)[:,None],1e-9)
    shade=.60+.36*np.abs(normals@np.array([-.4,-.53,.75]))
    colors=np.clip(colors*shade[:,None]+.06,0,1)
    img=np.zeros((size,size,4),np.float32)
    depth=np.full((size,size),-np.inf)
    for tri,h,c in zip(xy,coords[:,:,2],colors):
        lo=np.maximum(0,np.floor(tri.min(axis=0)).astype(int))
        hi=np.minimum(size-1,np.ceil(tri.max(axis=0)).astype(int))
        if np.any(hi<lo):
            continue
        x0,y0=tri[0];x1,y1=tri[1];x2,y2=tri[2]
        denom=(y1-y2)*(x0-x2)+(x2-x1)*(y0-y2)
        if abs(denom)<.01:
            continue
        grid_y,grid_x=np.ogrid[lo[1]:hi[1]+1,lo[0]:hi[0]+1]
        u=((y1-y2)*(grid_x+.5-x2)+(x2-x1)*(grid_y+.5-y2))/denom
        v=((y2-y0)*(grid_x+.5-x2)+(x0-x2)*(grid_y+.5-y2))/denom
        w=1-u-v
        z=u*h[0]+v*h[1]+w*h[2]
        slices=(slice(lo[1],hi[1]+1),slice(lo[0],hi[0]+1))
        mask=(u>=0)&(v>=0)&(w>=0)&(z>depth[slices])
        depth[slices][mask]=z[mask]
        img[slices][mask]=[*c,1]
    preview=asset.preview_ensure()
    preview.image_size=(size,size)
    preview.image_pixels_float=img.ravel()
    return low,high


def render_cutout_preview(asset,low,high):
    """Render the actual atlas and transparent card edges for foliage catalog entries."""
    scene=bpy.data.scenes.new("Foliage preview")
    camera=bpy.data.cameras.new("Preview camera")
    eye=bpy.data.objects.new(camera.name,camera)
    sun=bpy.data.lights.new("Preview sun","SUN")
    light=bpy.data.objects.new(sun.name,sun)
    sky=bpy.data.worlds.new("Preview sky")
    try:
        scene.collection.children.link(asset)
        scene.collection.objects.link(eye)
        scene.collection.objects.link(light)
        scene.camera=eye
        scene.world=sky
        sky.use_nodes=True
        sky.node_tree.nodes.get("Background").inputs[0].default_value=(.76,.80,.85,1)
        sun.energy=2.2
        light.rotation_euler=Vector((.45,.65,-.9)).to_track_quat("-Z","Y").to_euler()
        direction=Vector((.45,-1,.27)).normalized()
        center=Vector((low+high)*.5)
        span=float(np.linalg.norm(high-low))
        eye.location=center+direction*max(2*span,1.)
        eye.rotation_euler=(-direction).to_track_quat("-Z","Y").to_euler()
        camera.type="ORTHO"
        # Project the actual vertices to frame narrow columnar trees and broad crowns.
        points=np.concatenate([tri.reshape(-1,3) for tri,_ in geometry(asset)])
        basis=np.asarray(eye.rotation_euler.to_matrix())
        projected=(points-np.asarray(center))@basis
        lo,hi=projected[:,:2].min(0),projected[:,:2].max(0)
        eye.location+=Vector(basis[:,:2]@((lo+hi)*.5))
        camera.ortho_scale=max(float(max(hi-lo))*1.09,.05)
        camera.clip_end=max(span*4,100.)
        scene.render.engine="CYCLES"
        scene.cycles.samples=8
        scene.cycles.transparent_max_bounces=32
        scene.render.film_transparent=True
        scene.render.resolution_x=scene.render.resolution_y=128
        scene.render.resolution_percentage=100
        scene.render.image_settings.file_format="PNG"
        scene.render.image_settings.color_mode="RGBA"
        with tempfile.TemporaryDirectory() as scratch:
            scene.render.filepath=str(Path(scratch)/"foliage.png")
            bpy.ops.render.render(write_still=True,scene=scene.name)
            with bpy.context.temp_override(id=asset):
                bpy.ops.ed.lib_id_load_custom_preview(filepath=scene.render.filepath)
    finally:
        bpy.data.scenes.remove(scene)
        bpy.data.objects.remove(eye,do_unlink=True)
        bpy.data.objects.remove(light,do_unlink=True)
        bpy.data.cameras.remove(camera)
        bpy.data.lights.remove(sun)
        bpy.data.worlds.remove(sky)


def finish_catalog(scene,masters,out):
    assets=[o for o in masters.all_objects if o.asset_data]
    assets.extend(c for c in masters.children_recursive if c.asset_data)
    cats={}
    x=y=row_depth=0.
    for asset in sorted(assets,key=lambda a:(a["family"],a.name)):
        family=asset["family"]
        cats[family]=str(uuid.uuid5(uuid.NAMESPACE_URL,"borough-drive/authoring/"+family))
        asset.asset_data.catalog_id=cats[family]
        asset.asset_data.tags.new(family)
        lo,hi=thumbnail(asset)
        if isinstance(asset,bpy.types.Object):
            source=bpy.data.collections.new("Original / "+asset.name)
            source.objects.link(asset)
        else:
            source=asset
        if x+hi[0]-lo[0]>62:
            x=0
            y+=row_depth+3
            row_depth=0
        instance=bpy.data.objects.new("Study / "+asset.name,None)
        instance.empty_display_size=.15
        instance.instance_type="COLLECTION"
        instance.instance_collection=source
        instance.location=(x-lo[0],y-lo[1],-lo[2])
        scene.collection.objects.link(instance)
        row_depth=max(row_depth,float(hi[1]-lo[1]))
        x+=max(float(hi[0]-lo[0]),1.)+1.3
    focus=Vector((31.,(y+row_depth)*.5,0.))
    rotation=Vector((-.26,.82,-.77)).to_track_quat("-Z","Y")
    for screen in bpy.data.screens:
        for area in screen.areas:
            if area.type=="VIEW_3D":
                space=area.spaces.active
                space.region_3d.view_rotation=rotation
                space.region_3d.view_location=focus
                space.region_3d.view_distance=max(57.,(y+row_depth)*1.1)
                space.overlay.show_extras=False
                space.shading.color_type="MATERIAL"
    catalog=["# Blender Asset Library Catalog Definition File","VERSION 1",""]
    catalog.extend(f"{uid}:Borough Drive/{family}:{family}" for family,uid in sorted(cats.items()))
    (out/"blender_assets.cats.txt").write_text("\n".join(catalog)+"\n",encoding="utf-8")
