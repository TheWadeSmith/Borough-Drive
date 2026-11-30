"""Blender source for outdoor assemblies. Local -Y is the open/approach side."""
import bpy,sys,json,math
from mathutils import Vector
from pathlib import Path
sys.path.insert(0,str(Path(__file__).parent))
import author_kits as a
root=a.root;box=a.box;hull=a.hull
def beam(label,p,q,width,mat="shopframe"):
    # Build an oriented, square-section member between any two 3D points.
    p,q=Vector(p),Vector(q);axis=(q-p).normalized();side=axis.cross(Vector((0,1,0)))
    if side.length<.01:side=axis.cross(Vector((1,0,0)))
    side.normalize();up=axis.cross(side).normalized()
    def ring(v):return [tuple(v+(side*i+up*j)*width/2) for i,j in [(-1,-1),(1,-1),(1,1),(-1,1)]]
    hull(label,ring(p),ring(q),mat)
def ramp(label,l,r,d0,d1,y0,y1,mat):
    top=[(l,y0,d0),(l,y1,d1),(r,y1,d1),(r,y0,d0)]
    a.pitch(label,top,mat)
def garage(carriage):
    box("Recessed leaf",-1.30,1.30,.10,2.31,-.23,-.18,"weathertrim" if carriage else "shopframe")
    for x in (-1.47,1.30):box("Returned jamb",x,x+.17,.08,2.52,-.26,.17,"cutstone")
    box("Head flashing",-1.49,1.49,2.31,2.48,-.25,.24,"seamroof")
    if carriage:
        for x in (-1.23,.025):
            box("Timber leaf",x,x+1.20,.13,2.28,-.18,-.10,"weathertrim")
            beam("Diagonal brace",(x,.22,-.06),(x+1.15,1.48,-.06),.072,"weathertrim")
    else:
        for i in range(6):box("Folded slat",-1.29,1.29,.14+i*.34,.16+i*.34,-.18,-.106,"seamroof")
    for x in (-1.14,-.54,.06,.66):box("Top light",x,x+.46,1.84,2.12,-.10,-.07,"windowglass")
def cellar():
    box("Stone curb",-.70,.70,.03,.18,0,1.28,"cutstone")
    for side in (-1,1):
        points=[(side*.67,.18,0),(side*.67,.82,0),(side*.67,.24,1.25)]
        hull("Cheek",points,[(x-side*.08,h,d) for x,h,d in points],"cutstone")
    for l,r in [(-.64,-.018),(.018,.64)]:ramp("Paired sloping door",l,r,0,1.25,.83,.24,"shopframe")
    for x in (-.13,.13):box("Hasp",x-.03,x+.03,.47,.55,.58,.65,"seamroof")
def gate():
    for x in (-.76,.76):box("Gate post",x-.06,x+.06,.04,1.54,-.07,.07,"shopframe")
    for z in (.09,.46,.84):
        box("Open leaf upright",.70,.75,.16,1.34,z,z+.035,"shopframe")
    for h in (.2,1.22):box("Open gate rail",.69,.76,h,h+.055,0,.92,"shopframe")
def dock():
    box("Dock slab",-2.9,2.9,0,.76,-.05,1.34,"cutstone")
    for x in (-1.9,1.65):box("Dock bumper",x,x+.25,.35,.75,1.34,1.44,"shopframe")
    ramp("Cantilevered sheet roof",-3.05,3.05,-.12,1.86,4.35,4.19,"seamroof")
    for x in (-2.56,0,2.56):beam("Cantilever brace",(x,3.40,0),(x,4.14,1.60),.105)
    for i in range(4):box("End steps",2.88,3.62-i*.17,.02+i*.18,.19+i*.18,0,.81,"cutstone")
def rack():
    for x in (-.38,.38):beam("Rack leg",(x,.04,0),(x,.76,0),.053)
    beam("Rack crown",(-.38,.76,0),(-.31,.87,0),.053);beam("Top tube",(-.31,.87,0),(.31,.87,0),.053);beam("Return",(.31,.87,0),(.38,.76,0),.053)
def mesh_panel():
    for x in (0,2.4):box("Pipe post",x-.038,x+.038,.04,3.13,-.04,.04,"shopframe")
    for h in (.16,1.58,3.06):box("Horizontal frame",0,2.4,h,h+.045,-.035,.035,"shopframe")
    # Diamond mesh has real openings. Paired two-sided ribbons keep the wire count small.
    for sign in (-1,1):
        for j in range(-12,14):
            b=j*.31
            xs=[x for x in (0,2.4,(.17-b)/sign,(3.05-b)/sign) if -.001<=x<=2.401 and .168<=sign*x+b<=3.052]
            if len(xs)<2:continue
            l,r=min(xs),max(xs)
            if r-l<.05:continue
            points=[(l,sign*l+b,0),(l,sign*l+b+.018,0),(r,sign*r+b+.018,0),(r,sign*r+b,0)]
            a.solid("Woven wire",points,[(0,1,2,3),(3,2,1,0)],"seamroof")
def bench():
    for x in (-1.4,1.4):box("Bench foot",x-.06,x+.06,.04,.49,-.17,.22,"shopframe")
    for z in (-.16,.035):box("Seat plank",-1.7,1.7,.46,.53,z,z+.17,"weathertrim")
def dugout():
    bench()
    box("Rear windscreen",-2.4,2.4,.20,1.35,-.66,-.60,"bevelsiding")
    for x in (-2.35,2.35):
        for z in (-.65,.72):box("Shelter column",x-.055,x+.055,.10,2.31,z-.055,z+.055,"shopframe")
    ramp("Shelter roof",-2.60,2.60,-.84,.96,2.27,2.43,"seamroof")
def bleachers():
    for i in range(3):
        for x in (-1.3,1.3):box("Riser frame",x-.05,x+.05,.03,.42+i*.31,-i*.58,-i*.58+.20,"shopframe")
        box("Spectator bench",-1.63,1.63,.42+i*.31,.50+i*.31,-i*.58,-i*.58+.25,"weathertrim")
def kiosk():
    for x in (-.56,.56):box("Timber post",x-.07,x+.07,.06,2.20,-.065,.065,"weathertrim")
    box("Map frame",-.61,.61,.89,2.04,-.11,.09,"shopframe")
    box("Inset board",-.50,.50,1.03,1.92,.09,.105,"weathertrim")
    ramp("Map hood",-.78,.78,-.20,.27,2.30,2.19,"seamroof")
def rail():
    for x in (.04,1.46):box("Handrail post",x-.028,x+.028,.04,.93,-.03,.03,"shopframe")
    box("Top rail",0,1.5,.91,.968,-.034,.034,"shopframe")
def refuse():
    # L-shaped screen, open on the collection side.
    box("Rear slats",-1.21,1.21,.1,1.58,-.79,-.68,"bevelsiding")
    for x in (-1.21,1.13):box("Side slats",x,x+.08,.1,1.58,-.76,.65,"bevelsiding")
    box("Bin",-1.02,1.02,.16,1.18,-.55,.42,"shopframe");ramp("Hinged lids",-1.06,1.06,-.60,.45,1.31,1.19,"seamroof")
def shelter():
    for x in (-1.70,1.70):
        for z in (-.49,.48):box("Boarding canopy post",x-.045,x+.045,.05,2.34,z-.045,z+.045,"shopframe")
    ramp("Boarding canopy",-1.89,1.89,-.73,.83,2.38,2.49,"seamroof")
    bench()
def setup():
    bpy.ops.wm.read_factory_settings(use_empty=True);a.MATS.clear()
    scene=bpy.context.scene;scene.unit_settings.system="METRIC"
    layout={"garage_overhead":(lambda:garage(False),[3, .5,2.5]),"carriage_doors":(lambda:garage(True),[3,.5,2.5]),"cellar_hatch":(cellar,[1.4,1.28,.85]),
     "side_gate":(gate,[1.64,.96,1.54]),"dock":(dock,[6.7,1.98,4.35]),"bike_rack":(rack,[.82,.08,.90]),"backstop":(mesh_panel,[2.48,.10,3.14]),
     "team_bench":(bench,[3.4,.4,.53]),"dugout":(dugout,[5.2,1.80,2.43]),"bleachers":(bleachers,[3.26,1.42,1.12]),"trail_kiosk":(kiosk,[1.56,.47,2.3]),
     "handrail":(rail,[1.5,.068,.97]),"refuse_screen":(refuse,[2.42,1.44,1.58]),"boarding_shelter":(shelter,[3.78,1.56,2.49])}
    parts={};spec={}
    for i,(name,(builder,dimensions)) in enumerate(layout.items()):
        col=bpy.data.collections.new(name);a.collection=col;scene.collection.children.link(col);builder();parts[name]=a.compile_collection(col)
        col.asset_mark();col.asset_data.description=name.replace("_"," ")+"; metres; local -Y faces approach"
        scene.collection.children.unlink(col);ob=bpy.data.objects.new(name,None);ob.instance_collection=col;ob.instance_type='COLLECTION';scene.collection.objects.link(ob);ob.location=((i%4)*7,(i//4)*4,0);ob.empty_display_size=.1
        vertices=[v for _,tri in parts[name] for v in tri]
        dimensions=[round(max(v[i] for v in vertices)-min(v[i] for v in vertices),5) for i in (0,2,1)]
        spec[name]={"dimensions":dimensions,"openSide":"negative Blender Y","groundContactM":0}
    dest=root/"MapSource/RegionalKits/SiteStructures";dest.mkdir(exist_ok=True,parents=True)
    (dest/"meshes.json").write_text(json.dumps(dict(region="Site structures",units="metres",parts=parts,spec=spec),separators=(",",":")))
    bpy.context.preferences.filepaths.save_version=0;bpy.ops.wm.save_as_mainfile(filepath=str(Path(__file__).parent/"Site Structures.blend"),compress=True)
setup()

