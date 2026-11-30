"""Reusable Blender forecourt parts. Local Y is island length, Z is height."""
import bpy,math,json,sys
from pathlib import Path
from mathutils import Vector
out=Path(sys.argv[sys.argv.index("--")+1]);out.mkdir(parents=True,exist_ok=True)
bpy.ops.wm.read_factory_settings(use_empty=True)
palette={"concrete":(.62,.61,.57),"steel":(.54,.56,.56),"porcelain":(.86,.87,.84),"charcoal":(.11,.12,.13),"screen":(.14,.22,.22),"safety":(.89,.67,.18),"glass":(.26,.40,.44),"light":(.96,.91,.68),"trim":(.47,.22,.16),"hose":(.055,.058,.06)}
materials={}
for k,c in palette.items():
 m=bpy.data.materials.new(k);m.diffuse_color=(*c,1);materials[k]=m
parts={};active=None
def start(name):
 global active
 active=bpy.data.collections.new(name);bpy.context.scene.collection.children.link(active);parts[name]=[]
def finish(ob,mat):
 for col in list(ob.users_collection):col.objects.unlink(ob)
 active.objects.link(ob);ob.data.materials.append(materials[mat]);return ob
def box(name,x,y,z,w,d,h,mat):
 bpy.ops.mesh.primitive_cube_add(size=1,location=(x,y,z));ob=bpy.context.object;ob.name=name;ob.scale=(w,d,h);return finish(ob,mat)
def cylinder(name,x,y,z,rad,h,mat):
 bpy.ops.mesh.primitive_cylinder_add(vertices=12,radius=rad,depth=h,location=(x,y,z));ob=bpy.context.object;ob.name=name;return finish(ob,mat)
def line(a,b,rad,mat):
 a,b=Vector(a),Vector(b);v=b-a;ob=cylinder('Hose section',*((a+b)/2),rad,v.length,mat);ob.rotation_euler=v.to_track_quat('Z','Y').to_euler()
start("dispenser")
box('Pedestal',0,0,.12,.75,1,.24,'charcoal');box('Cabinet',0,0,.82,.6,1.02,1.35,'porcelain');box('Head',0,0,1.65,.66,1.13,.44,'steel');box('Cap',0,0,1.93,.69,1.18,.13,'trim')
for side in (-1,1):
 box('Display and card slot',side*.34,0,1.61,.035,.69,.28,'screen');box('Keypad',side*.324,.19,1.22,.035,.21,.14,'charcoal')
 pts=[(side*.20,-.54,1.78),(side*.41,-.75,1.65),(side*.45,-.83,.45),(side*.46,-.70,.28),(side*.42,-.59,.36),(side*.35,-.52,1.14)]
 for a,b in zip(pts,pts[1:]):line(a,b,.033,'hose')
 line(pts[-1],(side*.31,-.39,1.27),.055,'charcoal')
start("island");box('Raised island',0,0,.10,1.4,4.8,.20,'concrete')
start("bollard");cylinder('Protective steel post',0,0,.49,.105,.98,'safety');cylinder('Reflective band',0,0,.76,.108,.075,'porcelain')
start("column");box('Canopy support',0,0,.5,.46,.48,1,'porcelain')
start("canopy");box('Fascia',0,0,.15,1,1,.30,'porcelain');box('Roof flashing',0,0,.335,1.006,1.006,.07,'steel');box('Fascia band',0,0,.025,1.003,1.003,.09,'trim')
start("pitched_canopy")
# A shallow folded roof, with an overhanging metal edge and a light soffit.
verts=[(-.5,-.5,0),(.5,-.5,0),(0,-.5,.62),(-.5,.5,0),(.5,.5,0),(0,.5,.62)]
mesh=bpy.data.meshes.new("Folded canopy");mesh.from_pydata(verts,[],[(0,1,2),(5,4,3),(0,3,4,1),(2,5,3,0),(1,4,5,2)])
ob=bpy.data.objects.new("Pitched metal roof",mesh);bpy.context.scene.collection.objects.link(ob);finish(ob,"steel")
box("Soffit",0,0,-.02,.995,.998,.07,"porcelain")
for side in (-1,1):box("Drip edge",side*.50,0,.045,.014,1.003,.14,"charcoal")
start("light");box('Recessed light',0,0,0,.47,.70,.045,'light')
start("pylon");box('Post',0,0,1.7,.42,.45,3.4,'steel');box('Roadside identity panel',0,0,3.85,.34,2.1,1.08,'porcelain');box('Lower band',0,0,3.40,.35,2.12,.17,'trim')
start("store_entry");box('Left jamb',0,-.97,1.36,.19,.12,2.72,'steel');box('Right jamb',0,.97,1.36,.19,.12,2.72,'steel');box('Header',0,0,2.66,.24,2.04,.15,'steel')
for y in (-.48,.48):box('Glazed leaf',0,y,1.36,.08,.89,2.46,'glass')
bpy.context.view_layer.update()
for name in parts:
 for ob in bpy.data.collections[name].objects:
  mesh=ob.data;mesh.calc_loop_triangles();mat=ob.data.materials[0].name
  for t in mesh.loop_triangles:
   parts[name].append([mat,[[round(v,4) for v in ob.matrix_world@mesh.vertices[i].co] for i in t.vertices]])
(out/'forecourt-parts.json').write_text(json.dumps(parts,separators=(',',':')))
bpy.ops.wm.save_as_mainfile(filepath=str(out/'Forecourt.blend'))
