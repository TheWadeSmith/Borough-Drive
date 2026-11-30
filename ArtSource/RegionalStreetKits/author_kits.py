"""Build editable Blender asset libraries and export evaluated faces with their material UVs."""
import bpy,bmesh,json,math
from pathlib import Path
from mathutils import Vector
root=Path(__file__).resolve().parents[2]
refs={"Delaware Valley":"https://www.phila.gov/media/20190530143425/Historic-District-Society-Hill.pdf",
      "Baltimore":"https://apps.mht.maryland.gov/Medusa/PDF/BaltimoreCity/B-3703.pdf"}
refs["Lancaster"]="https://figlancaster.com/articles/lancaster-neighborhoods-west-end"
MATS={}
def material(name):
    if name in MATS:return MATS[name]
    m=bpy.data.materials.new(name);m.use_nodes=True
    shader=m.node_tree.nodes.get("Principled BSDF")
    if name=="windowglass":
        m.diffuse_color=(.17,.23,.24,1);shader.inputs["Base Color"].default_value=m.diffuse_color
        shader.inputs["Roughness"].default_value=.23
    else:
        for ch in ("color","normal","surface"):
            path=root/"MapSource/StreetFinishes"/(name+"-"+ch+".png")
            im=bpy.data.images.load(str(path),check_existing=True);im.pack()
            if ch!="color":im.colorspace_settings.name="Non-Color"
            tex=m.node_tree.nodes.new("ShaderNodeTexImage");tex.image=im
            links=m.node_tree.links
            if ch=="color":links.new(tex.outputs["Color"],shader.inputs["Base Color"])
            elif ch=="normal":
                normal=m.node_tree.nodes.new("ShaderNodeNormalMap");links.new(tex.outputs["Color"],normal.inputs[1]);links.new(normal.outputs[0],shader.inputs["Normal"])
            else:
                inv=m.node_tree.nodes.new("ShaderNodeMath");inv.operation="SUBTRACT";inv.inputs[0].default_value=1
                links.new(tex.outputs["Alpha"],inv.inputs[1]);links.new(inv.outputs[0],shader.inputs["Roughness"])
                sep=m.node_tree.nodes.new("ShaderNodeSeparateColor");links.new(tex.outputs["Color"],sep.inputs[0]);links.new(sep.outputs[0],shader.inputs["Metallic"])
    MATS[name]=m;return m

def solid(label,points,faces,mat,lane=None):
    # Source dimensions are expressed in width, elevation, outward projection.
    mesh=bpy.data.meshes.new(label);mesh.from_pydata([(x,-d,h) for x,h,d in points],[],faces);mesh.update()
    bm=bmesh.new();bm.from_mesh(mesh);bmesh.ops.recalc_face_normals(bm,faces=list(bm.faces));bm.to_mesh(mesh);bm.free()
    obj=bpy.data.objects.new(label,mesh);collection.objects.link(obj);mesh.materials.append(material(mat))
    uv=mesh.uv_layers.new(name="Metres")
    for face in mesh.polygons:
        normal=face.normal;axis=max(range(3),key=lambda i:abs(normal[i]))
        for i in face.loop_indices:
            x,y,z=mesh.vertices[mesh.loops[i].vertex_index].co
            u,v=(x,-y) if axis==2 else ((-y,z) if axis==0 else (x,z))
            # Leave a gutter inside the lane for bilinear texture filtering.
            uv.data[i].uv=(u/1.92,v/1.92 if lane is None else 1-(lane+.16+.68*((v/1.92)%1))/4)
    return obj
def hull(label,ring1,ring2,mat,lane=None):
    n=len(ring1)
    return solid(label,ring1+ring2,[tuple(range(n)),tuple(range(n,n*2))]+[(i,(i+1)%n,(i+1)%n+n,i+n) for i in range(n)],mat,lane)
def box(label,l,r,b,t,back,front,mat,lane=None):
    return hull(label,[(l,b,back),(r,b,back),(r,t,back),(l,t,back)],[(l,b,front),(r,b,front),(r,t,front),(l,t,front)],mat,lane)
def run(label,profile,l,r,mat,lane=None):
    return hull(label,[(l,h,d) for d,h in profile],[(r,h,d) for d,h in profile],mat,lane)
def arch(label,cx,h,rad,rise,thick,mat,depth=.22):
    for n in range(12):
        a=n*math.pi/12;b=(n+1)*math.pi/12
        def arc(t,extra,d):return (cx+(rad+extra)*math.cos(t),h+(rise+extra)*math.sin(t),d)
        def ring(d):return [arc(a,0,d),arc(b,0,d),arc(b,thick,d),arc(a,thick,d)]
        hull(label,ring(.045),ring(depth),mat)
def pitch(label,points,mat):
    return hull(label,points,[(x,h-.06,d) for x,h,d in points],mat)
def cornice(era):
    old=json.loads((root/"MapSource/StreetSections.json").read_text())
    if era=="modern":box("Folded coping",0,1,.14,.24,-.10,.34,atlas,metal_lane);box("Shadow recess",0,1,0,.14,-.05,.16,"shopframe");return
    run("Continuous ogee",old["ogee_cornice"]["section"],0,1,atlas,wood_lane)
    if era=="victorian":
        for x in ([.18,.75] if region=="Baltimore" else [.23]):
            run("Sawn console",[(d+.02,h-.37) for d,h in old["console"]["section"]],x,x+.11,atlas,wood_lane)
    else:
        for x in [.10,.38,.66,.94]:box("Dentil",x-.038,x+.038,-.11,.03,.06,.21,atlas,wood_lane)
def stoop():
    for i in range(3):
        front=1.05-i*.265;r=.89-i*.025
        box("Marble tread "+str(i+1),-r,r,.11+i*.155,.265+i*.155,.015,front,"cutstone")
        run("Bullnose",[(front,.218+i*.155),(front+.035,.219+i*.155),(front+.057,.241+i*.155),(front+.043,.271+i*.155),(front,.271+i*.155)],-r,r,atlas,0)
def balcony(era):
    box("Threshold slab",0,1.8,-.16,0,-.035,.91,"cutstone")
    box("Upper handrail",0,1.8,.87,.935,.79,.87,atlas,metal_lane)
    box("Lower rail",0,1.8,.12,.165,.80,.84,"shopframe")
    for i in range(8):
        x=.035+i*(1.73/7)
        box("Picket",x-.017,x+.017,0,.89,.81,.85,"shopframe")
        if era!="modern" and i%2==0:
            # Pierced diamond insert, extruded in the plane of the railing.
            for side in (-1,1):
                ring=[(x,.32,.84),(x+side*.094,.49,.84),(x,.66,.84),(x+side*.062,.49,.84)]
                hull("Pierced iron",ring,[(u,h,d-.024) for u,h,d in ring],"shopframe")
    for x in (.03,1.77):box("Rail return",x-.026,x+.026,.87,.935,0,.85,"shopframe")
def dormer(roundhead):
    w=.86;top=1.22
    box("Dormer cheeks",-w,w,0,top,-1.55,0,atlas,wood_lane)
    box("Sash reveal",-.64,.64,.13,1.1,.006,.076,"shopframe")
    box("Dormer glass",-.55,.55,.20,1.0,.078,.088,"windowglass")
    box("Meeting rail",-.56,.56,.56,.60,.089,.115,"weathertrim")
    box("Muntin",-.022,.022,.20,1.01,.089,.112,"weathertrim")
    profile=[(-w-.12,top),(0,1.86),(w+.12,top)]
    if roundhead:profile=[((w+.10)*math.cos(t*math.pi/12),top+.51*math.sin(t*math.pi/12)) for t in range(12,-1,-1)]
    outline=[(x,h,.025) for x,h in profile]+[(w,top-.06,.025),(-w,top-.06,.025)]
    hull("Tympanum",outline,[(x,h,-1.52) for x,h,d in outline],atlas,wood_lane)
    for (x,h),(xx,hh) in zip(profile,profile[1:]):
        pitch("Sloped metal cap",[(x,h+.06,.10),(x,h+.06,-1.67),(xx,hh+.06,-1.67),(xx,hh+.06,.10)],"seamroof")
def canted_bay():
    shape=[(-1.35,.02),(-.90,.85),(.90,.85),(1.35,.02)]
    def band(label,lo,hi,mat,lane=None):
        hull(label,[(x,lo,d) for x,d in shape],[(x,hi,d) for x,d in shape],mat,lane)
    band("Faceted plinth",0,.52,"cutstone");band("Sill",.52,.64,atlas,wood_lane)
    band("Recessed glazing",.64,2.11,"windowglass");band("Moulded head",2.11,2.27,atlas,wood_lane)
    for (x,d),(xx,dd) in zip(shape,shape[1:]):
        for t in (0,.5,.965):
            u=x+(xx-x)*t;v=d+(dd-d)*t
            box("Facet stile",u-.035,u+.035,.61,2.14,v-.025,v+.07,"weathertrim")
        h=2.32
        pitch("Bay roof",[(x,h,d),(xx,h,dd),(0,2.71,-.04)],"seamroof")
def storefront(era):
    box("Sign band",0,1,0,.34,-.12,.14,atlas,metal_lane)
    if era=="modern":box("Metal return",0,1,.34,.415,-.08,.36,atlas,metal_lane)
    else:
        profile=json.loads((root/"MapSource/StreetSections.json").read_text())["ogee_cornice"]["section"]
        run("Shop cornice",[(d+.04,.34+h*.57) for d,h in profile],0,1,atlas,wood_lane)
def entrance(era):
    for x in (-.78,.58):
        box("Jamb",x,x+.20,0,2.23,0,.27,atlas,0 if era=="victorian" else wood_lane)
        box("Plinth",x-.05,x+.25,0,.31,0,.38,"cutstone")
        box("Capital",x-.05,x+.25,2.08,2.24,0,.37,atlas,wood_lane)
    if era=="victorian":arch("Segmental stone head",0,2.23,.68,.37,.16,"cutstone",.36)
    else:
        box("Frieze",-.86,.86,2.23,2.46,0,.31,atlas,wood_lane)
        box("Head cap",-.92,.92,2.46,2.55,-.04,.43,atlas,wood_lane)
def porch():
    # Width 2.72 m, front depth 1.50 m. The threshold stays at the original facade.
    for x in (-1.15,1.15):
        box("Post base",x-.14,x+.14,0,.24,1.11,1.41,"cutstone")
        box("Stop-chamfered post",x-.08,x+.08,.24,2.35,1.19,1.35,atlas,wood_lane)
        box("Capital",x-.13,x+.13,2.25,2.40,1.14,1.40,atlas,wood_lane)
        if region=="Lancaster":
            for side in (-1,1):
                points=[(x,1.98,1.29),(x+.40*side,2.37,1.29),(x,2.37,1.29)]
                hull("Diagonal timber knee",points,[(u,h,d-.08) for u,h,d in points],atlas,wood_lane)
    box("Beam",-1.34,1.34,2.34,2.50,1.12,1.50,atlas,wood_lane)
    if region=="Baltimore":
        pitch("Shallow hood",[(-1.49,2.91,-.05),(-1.49,2.52,1.58),(1.49,2.52,1.58),(1.49,2.91,-.05)],"seamroof")
    else:
        peak=3.26 if region=="Lancaster" else 3.08
        tri=[(-1.46,2.46,1.51),(0,peak,1.51),(1.46,2.46,1.51)]
        hull("Gable end",tri,[(u,h,d-.14) for u,h,d in tri],"bevelsiding" if region=="Lancaster" else atlas, None if region=="Lancaster" else wood_lane)
        for l,r in [((-1.51,2.48),(0,peak+.04)),((0,peak+.04),(1.51,2.48))]:
            pitch("Pitched canopy",[(l[0],l[1],1.58),(l[0],l[1],-.12),(r[0],r[1],-.12),(r[0],r[1],1.58)],"seamroof")

def compile_collection(col):
    faces=[]
    for obj in col.objects:
        me=obj.data
        # Tessellate concave moulding caps using Blender's evaluated triangle indices.
        me.calc_loop_triangles()
        for tri in me.loop_triangles:
            loops=list(reversed(tri.loops));out=[]
            for i in loops:
                v=me.vertices[me.loops[i].vertex_index].co;uv=me.uv_layers.active.data[i].uv
                out.append([round(k,5) for k in (v.x,v.z,-v.y,*uv)])
            faces.append([me.materials[0].name,out])
    return faces
if __name__=="__main__":
    for region in refs:
        bpy.ops.wm.read_factory_settings(use_empty=True);MATS.clear()
        scene=bpy.context.scene;scene.unit_settings.system="METRIC"
        atlas={"Baltimore":"chesapeaketrim","Lancaster":"lancastertrim","Delaware Valley":"delawaretrim"}[region]
        metal_lane=1 if region=="Baltimore" else 2;wood_lane=3-metal_lane
        exports={}; parent=bpy.data.collections.new(region+" • modular street kit");scene.collection.children.link(parent)
        builders={"porch":porch,"stoop":stoop,"canted_bay":canted_bay,"gable_dormer":lambda:dormer(False),"arched_dormer":lambda:dormer(True)}
        for era in ("early","victorian","modern"):
            builders["cornice_"+era]=lambda era=era:cornice(era)
        for era in ("historic","modern"):
            builders["balcony_"+era]=lambda era=era:balcony(era)
            builders["fascia_"+era]=lambda era=era:storefront(era)
        for era in ("early","victorian"):builders["entrance_"+era]=lambda era=era:entrance(era)
        for idx,(name,build) in enumerate(builders.items()):
            collection=bpy.data.collections.new(name);bpy.context.scene.collection.children.link(collection);build()
            exports[name]=compile_collection(collection);collection.asset_mark();collection.asset_data.description=region+" — "+name.replace("_"," ")+", pivot at the architectural attachment plane"
            scene.collection.children.unlink(collection)
            inst=bpy.data.objects.new(name+" • assembly",None);inst.instance_type="COLLECTION";inst.instance_collection=collection
            parent.objects.link(inst);inst.location=((idx%4)*4.2,(idx//4)*3.8,0)
            inst.empty_display_size=.12
        coll=root/"MapSource/RegionalKits"/region.replace(" ","");coll.mkdir(exist_ok=True,parents=True)
        package={"region":region,"reference":refs[region],"units":"metres","parts":exports}
        (coll/"meshes.json").write_text(json.dumps(package,separators=(",",":")),encoding="utf8")
        # Keep surfaces and sources embedded in the editable file.
        for screen in bpy.data.screens:
            for area in screen.areas:
                if area.type=="VIEW_3D":
                    space=area.spaces.active;space.region_3d.view_distance=23
                    space.region_3d.view_location=(6,5,1);space.overlay.show_floor=False
                    space.shading.color_type="MATERIAL";space.shading.light="STUDIO"
        bpy.context.preferences.filepaths.save_version=0
        bpy.ops.wm.save_as_mainfile(filepath=str(Path(__file__).parent/(region+" Street Kit.blend")),compress=True)
    
