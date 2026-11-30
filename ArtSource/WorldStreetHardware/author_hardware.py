"""Author site hardware in metres. +Y is the direction of travel, Z is up."""
import bpy,math,json,sys
from pathlib import Path
from mathutils import Vector
out=Path(sys.argv[sys.argv.index("--")+1]);out.mkdir(exist_ok=True,parents=True)
bpy.ops.wm.read_factory_settings(use_empty=True)
palette={"metal":(.45,.49,.49),"dark":(.12,.16,.16),"stone":(.59,.58,.54),"paint":(.7,.65,.46),"tile":(.79,.80,.77),"glass":(.43,.62,.65),"rubber":(.10,.11,.10),"body":(.38,.28,.23)}
materials={}
for k,v in palette.items():
 mat=bpy.data.materials.new(k);mat.diffuse_color=(*v,1);materials[k]=mat
parts={};active=None
def start(name,anchors,clearance):
 global active
 active=bpy.data.collections.new(name);bpy.context.scene.collection.children.link(active)
 parts[name]=dict(anchors=anchors,clearance=clearance,faces=[])
def adopt(mat):
 ob=bpy.context.object
 for c in list(ob.users_collection):c.objects.unlink(ob)
 active.objects.link(ob);ob.data.materials.append(materials[mat]);return ob
def box(name,x,y,z,w,d,h,m):
 bpy.ops.mesh.primitive_cube_add(size=1,location=(x,y,z));ob=adopt(m);ob.name=name;ob.scale=(w,d,h)
def rod(a,b,r,m,verts=10):
 a,b=Vector(a),Vector(b);v=b-a;bpy.ops.mesh.primitive_cylinder_add(vertices=verts,radius=r,depth=v.length,location=(a+b)/2);ob=adopt(m);ob.rotation_euler=v.to_track_quat('Z','Y').to_euler()
start("guard_post",{"floor":[0,0,0],"rail":[0,0,1.03]},[.15,.15,1.04])
box("Base plate",0,0,.02,.13,.14,.04,'metal');rod((0,0,.04),(0,0,1.02),.033,'metal');rod((-.052,0,1.02),(.052,0,1.02),.039,'dark')
start("tile_column",{"base":[0,0,0],"beam":[0,0,1]},[.34,.34,1])
box("Square pier",0,0,.5,.30,.30,1,'tile');box("Capital",0,0,.965,.37,.37,.07,'stone');box("Plinth",0,0,.062,.35,.35,.124,'stone')
start("roller_shutter",{"sill":[0,0,0]},[1,.14,1])
box("Recessed shutter",0,0,.5,1,.08,.97,'metal')
for j in range(11):box("Slat shadow",0,-.048,.075+j*.079,.98,.018,.009,'dark')
box("Hood",0,-.035,.98,1.04,.23,.09,'metal')
start("balcony",{"ledger":[0,0,0]},[1,1,1.05])
box("Slab",0,-.5,.02,1,1,.14,"stone");box("Front rail",0,-.95,1.02,1,.055,.06,"metal")
for x in (-.48,-.24,0,.24,.48):box("Baluster",x,-.95,.54,.026,.035,.92,"metal")
for x in (-.47,.47):box("Return",x,-.5,1.02,.04,.92,.05,"metal")
start("scooter",{"axleFront":[0,.53,.23],"axleRear":[0,-.53,.23]},[.66,1.65,1.12])
for y in (-.54,.54):rod((-.065,y,.22),(.065,y,.22),.215,"rubber",14);rod((-.071,y,.22),(.071,y,.22),.105,"metal")
box("Footboard",0,0,.30,.36,.91,.095,"dark");box("Cowl",0,-.28,.49,.41,.66,.34,"body");box("Seat",0,-.27,.7,.39,.58,.13,"rubber");rod((0,.53,.22),(0,.31,.98),.08,"body");rod((-.31,.31,.98),(.31,.31,.98),.028,"metal")
bpy.context.view_layer.update()
for name,part in parts.items():
 for ob in bpy.data.collections[name].objects:
  mesh=ob.data;mesh.calc_loop_triangles()
  for tri in mesh.loop_triangles:part["faces"].append([ob.data.materials[0].name,[[round(v,4) for v in ob.matrix_world@mesh.vertices[i].co] for i in tri.vertices]])
(out/'world-hardware.json').write_text(json.dumps(dict(units="metres",up="Z",parts=parts),separators=(',',':')))
bpy.ops.wm.save_as_mainfile(filepath=str(out/'Street and transit hardware.blend'))
