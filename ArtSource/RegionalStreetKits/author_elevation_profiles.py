"""Authored metre-scale architectural profiles. Blender Z is up, -Y faces the sidewalk."""
import bpy, json, sys
from pathlib import Path
from mathutils import Vector
out = Path(sys.argv[sys.argv.index("--")+1])
bpy.ops.wm.read_factory_settings(use_empty=True)
parts = {}
def prism(name, outline, near, far, mat):
    n=len(outline)
    verts=[(u,-d,y) for d in (near,far) for u,y in outline]
    faces=[list(range(n)),list(reversed(range(n,2*n)))]
    faces += [[i,(i+1)%n,(i+1)%n+n,i+n] for i in range(n)]
    mesh=bpy.data.meshes.new(name);mesh.from_pydata(verts,[],faces);mesh.update()
    obj=bpy.data.objects.new(name,mesh);bpy.context.collection.objects.link(obj)
    material=bpy.data.materials.get(mat) or bpy.data.materials.new(mat);mesh.materials.append(material)
    mesh.calc_loop_triangles()
    # Native Unity front faces use clockwise winding viewed from outside.
    for tri in mesh.loop_triangles:
        points=[verts[i] for i in tri.vertices]
        normal=(Vector(points[1])-Vector(points[0])).cross(Vector(points[2])-Vector(points[0]))
        center=sum((Vector(p) for p in verts),Vector())/len(verts)
        if normal.dot(sum((Vector(p) for p in points),Vector())/3-center)>0:points.reverse()
        parts.setdefault(name.split('.')[0],[]).append([mat,[[x,z,-y] for x,y,z in points]])
def rect(name,l,r,b,t,near,far,mat):prism(name,[(l,b),(r,b),(r,t),(l,t)],near,far,mat)
for name,material in [('entry_hood','formedstone'),('parapet_gable','limestoneband')]:
    prism(name,[(-.50,0),(.50,0),(0,.36)],0,.22,material)
    prism(name+'.rake',[(-.54,.025),(0,.42),(.54,.025),(.5,-.006),(0,.35),(-.5,-.006)],.04,.32,material)
    rect(name+'.bed',-.55,.55,-.085,.012,0,.33,material)
rect('pier',-.22,.22,0,1,0,.38,'formedstone')
rect('pier.cap',-.275,.275,.95,1,0,.46,'limestoneband')
rect('pier.plinth',-.25,.25,0,.08,0,.43,'formedstone')
for i in (-1,1):
    rect('fluted_jamb.'+str(i),i*.61-.095,i*.61+.095,0,1,0,.21,'formedstone')
    for dx in (-.058,0,.058):rect('fluted_jamb.reed',i*.61+dx-.012,i*.61+dx+.012,.06,.95,.19,.235,'limestoneband')
# Spread profiles out in the editable file. Export uses each part's local coordinates.
for obj in bpy.context.scene.objects:
    obj.location.x=3*list(parts).index(obj.name.split('.')[0])
bpy.ops.wm.save_as_mainfile(filepath=str(out/'Street elevation profiles.blend'))
(out/'elevation-parts.json').write_text(json.dumps(parts,separators=(',',':')))
