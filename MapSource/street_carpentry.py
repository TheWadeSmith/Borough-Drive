"""Full-depth street elevations in metres. Positive depth points towards the pavement."""
import opening_clearance as clearance
import math
from pathlib import Path
from shapely.geometry import MultiPoint, Polygon
from shapely.geometry import LineString

# Factual observations from Philadelphia Historical Commission, Society Hill inventory pp. 136–140.
# Coordinates, dimensions, side of entry when unmapped, pigments and unlisted features are estimates.
INVENTORY = {
    433:(2,"turret","box","","flemish",True), 415:(2,"stair sash","box","","brick",True), 435:(2,"recessed","box","mansard","brick",False),
    406: (2,"fan","plain","gable","flemish",False), 408:(2,"fan","box","gable","brick",False),
    410: (2,"transom","box","gable","brick",True), 412:(2,"fan","dentil","arched","flemish",False),
    414: (3,"stone arch","bracket","","brick",False), 416:(2,"pilaster","dentil","","paintedbrick",False),
    417: (3,"pilaster","bracket","arched","brick",False),419:(3,"transom","box","gable","brick",False),
    423: (3,"transom","box","gable","flemish",False),425:(3,"fan","dentil","gable","flemish",False),
    427: (3,"fan","bracket","gable","flemish",False),429:(3,"pediment","bracket","gable","flemish",False),
    431: (3,"pediment","bracket","gable","flemish",False)
}
SURVEY="Philadelphia Historical Commission, Society Hill Historic District inventory (1999), Spruce Street 400 block"
def schedule(tags, origin):
    if not (-75.158<origin[0]<-75.141 and 39.936<origin[1]<39.954):return None
    if tags.get("addr:street","").lower()!="spruce street":return None
    return INVENTORY.get(int(tags["addr:housenumber"])) if tags.get("addr:housenumber","").isdigit() else None

def street_edge(edges, doors, roads, street, allow_setback=False):
    options=[]
    for e,(front,party) in edges.items():
        length=math.dist(*e)
        if party or not 3.1<=length<=24:continue
        wall=LineString(e); mid=wall.interpolate(.5,normalized=True)
        for _,name,line in roads:
            distance=line.distance(mid)
            if distance>(24 if allow_setback else 18):continue
            if street and name.casefold()!=street.casefold():continue
            near=line.interpolate(line.project(mid))
            (x,z),(xx,zz)=e
            facing=((near.x-mid.x)*(zz-z)-(near.y-mid.y)*(xx-x))/length
            if facing<max(1.8,.82*distance):continue
            if not front and not street and not allow_setback:continue
            options.append(((bool(street and name.casefold()==street.casefold()),bool(doors.get(e)),front,-distance),e))
    return max(options)[1] if options else None

def section_library():
    parts={}
    for obj in sorted(Path(__file__).with_name("StreetSections").glob("*.obj")):
        vertices=[];faces=[];material=None
        for line in obj.read_text(encoding="ascii").splitlines():
            fields=line.split()
            if not fields:continue
            if fields[0]=="v":vertices.append(tuple(map(float,fields[1:])))
            elif fields[0]=="f":faces.append([vertices[int(i)-1] for i in fields[1:]])
            elif fields[0]=="usemtl":material=fields[1]
        if not material or not faces:raise ValueError("Incomplete street module: "+obj.name)
        parts[obj.stem]=(material,faces)
    return parts

SECTIONS=section_library()

from wall_surfaces import BRICK_FIELDS, wall_local_uv


class Elevation:
    def __init__(self,edge,group,face):
        self.a,self.b=edge
        self.span=math.dist(*edge)
        self.dx=(self.b[0]-self.a[0])/self.span
        self.dz=(self.b[1]-self.a[1])/self.span
        self.center=LineString(edge).centroid.coords[0]
        self.group,self.face=group,face
        self.finishes={}
        self.detail_layer="Street carpentry"
        self.collision=False
        self.closed_blocks=False
        self.entry_vertices=None
        self.metric_field=None
    def publish_entry(self, footprints):
        if self.entry_vertices:
            outline=MultiPoint(self.entry_vertices).convex_hull
            if outline.area>0:
                footprints.append(outline)
        self.entry_vertices=None
    def surface(self,points,material,uv=None):
        # Per-face projection preserves course height and measures returns in metres.
        x,z=self.a
        pts=[(x+self.dx*u+self.dz*d,h,z+self.dz*u-self.dx*d) for u,h,d in points]
        if self.entry_vertices is not None:
            self.entry_vertices.extend((x,z) for x,_,z in pts)
        material=self.finishes.get(material,material)
        if uv is None:
            if material in BRICK_FIELDS or material==self.metric_field:uv=wall_local_uv(points,(self.a,self.b))
            elif max(p[1] for p in points)-min(p[1] for p in points)<.001:uv=[(u,d) for u,h,d in points]
            elif max(p[0] for p in points)-min(p[0] for p in points)<.001:uv=[(d,h) for u,h,d in points]
            else:uv=[(u,h) for u,h,d in points]
        is_tile=isinstance(material,str)
        mesh=self.group("District finish "+material if is_tile else self.detail_layer,self.center,self.collision)
        color,mode=((255,255,255),0) if is_tile else material
        ix=[0,1,2,0,2,3] if len(pts)==4 else [0,1,2]
        self.face(mesh,pts,uv,color,mode,ix)
    def block(self,l,r,b,t,near,far,mat):
        if r<=l or t<=b or far<=near:return
        self.surface([(l,b,far),(l,t,far),(r,t,far),(r,b,far)],mat)
        self.surface([(l,t,far),(l,t,near),(r,t,near),(r,t,far)],mat)
        self.surface([(l,b,near),(l,t,near),(l,t,far),(l,b,far)],mat)
        self.surface([(r,b,far),(r,t,far),(r,t,near),(r,b,near)],mat)
        self.surface([(l,b,near),(l,b,far),(r,b,far),(r,b,near)],mat)
        if self.closed_blocks:
            self.surface([(r,b,near),(r,t,near),(l,t,near),(l,b,near)],mat)
    def section(self,name,l,r,y,back):
        material,faces=SECTIONS[name]
        for poly in faces:
            self.surface([(l+(r-l)*u,y+h,back+d) for u,h,d in poly],material)
    def arch(self,u,h,r,mat,rise=None):
        rise=r if rise is None else rise
        for i in range(14):
            a,b=math.pi*i/14,math.pi*(i+1)/14
            def v(t,rad,d):return (u+rad*math.cos(t),h+(rise+rad-r)*math.sin(t),d)
            self.surface([v(b,r,.41),v(b,r+.17,.41),v(a,r+.17,.41),v(a,r,.41)],mat)
            self.surface([v(a,r,.41),v(a,r,.08),v(b,r,.08),v(b,r,.41)],mat)
    def rail(self,l,r,h,d):
        iron=((42,49,48),0)
        self.block(l,r,h+.83,h+.89,d-.04,d+.04,iron)
        self.block(l,r,h+.09,h+.14,d-.025,d+.025,iron)
        n=max(2,round((r-l)/.21))
        for i in range(n+1):
            x=l+(r-l)*i/n
            self.block(x-.018,x+.018,h,h+.85,d-.018,d+.018,iron)

def row(edge,doors,height,spec,seed,levels,group,face,documented=False,library=None,approach=None,regional=False,entry_footprints=None):
    kit=Elevation(edge,group,face); box=kit.block; span=kit.span
    bays,entry,crown,dormer,brick,balcony=spec
    trim="weathertrim"; stone="cutstone"; glass=((51,65,68),23)
    frames=((189,184,164),0);paint=((50+seed%21,65+seed%16,61+seed%14),0)
    levels=max(2,min(4,levels or round(height/3.1)))
    step=.54 if approach is None else min(1.55,max(.18,.15+int(max(0,approach-.56)/.30)*.17))
    if regional:
        # Match the existing reference-face datum at pavement. Only add a rise
        # where the verified approach leaves enough room for a tread.
        step=.26 if approach is not None else .15
    pitch=(height-step)/levels
    weights=[1.0]*bays
    if not documented and doors and not regional:
        weights[0 if doors[0]<span*.5 else -1]=.80
    centers=[span*(sum(weights[:i])+w*.5)/sum(weights) for i,w in enumerate(weights)]
    u=min(centers,key=lambda x:abs(x-doors[0])) if doors else centers[0 if seed%2 else -1]
    door=doors[0] if regional and doors else min(span-.80,max(.80,doors[0])) if doors else u
    door_half=min(.61,span/bays*.31)
    door_top=min(step+pitch-.30,step+2.18)
    clearance.reserve(edge,"entry surround",door-door_half-.29,door+door_half+.29,.10,door_top+.82)
    clearance.reserve(edge,"cornice",0,span,height-(.65 if crown=="bracket" else .38),height+.07)
    if balcony:clearance.reserve(edge,"balcony deck",.12,span-.12,.52+pitch-.18,.52+pitch+.04)
    # Build a perforated masonry face. The original shell closes the pockets at depth zero.
    for floor in range(levels):
        lo=.12 if floor==0 else step+pitch*floor
        hi=step+pitch*(floor+1)
        openings=[]
        for center in centers:
            frontdoor=floor==0 and center==u
            pos=door if frontdoor else center
            hw=min(.61 if frontdoor else .64,span/bays*.31)
            sill=step if frontdoor else (step+.76 if floor==0 and approach is not None else lo+(.80 if floor==0 else .54))
            top=min(hi-.30,sill+(2.18 if frontdoor else min(1.92,pitch*.59)))
            if not frontdoor:
                outer=hw+(.17 if entry=="stone arch" else .095)
                if not clearance.window(edge,pos-outer,pos+outer,sill-.105,top+(.34 if entry=="stone arch" else .145)):
                    continue
            openings.append((pos-hw,pos+hw,sill,top,frontdoor))
        end=0
        for l,r,s,t,isdoor in sorted(openings):
            box(end,l,lo,hi,.005,.265,brick);box(l,r,lo,s,.005,.265,brick)
            box(l,r,t,hi,.005,.265,brick);end=r
            if isdoor:
                box(l,r,s,t,.012,.044,paint)
                for v in (l,r-.10):box(v,v+.10,s,t,.04,.36,stone if entry=="stone arch" else trim)
                mid=(l+r)*.5
                for cx in (mid-.22,mid+.22):
                    for y in (s+.22,s+.93):box(cx-.15,cx+.15,y,y+.48,.044,.066,paint)
                box(l+.10,r-.10,t-.38,t-.05,.047,.06,glass)
                if entry in ("stone arch","fan","pediment"):
                    radius=(r-l)*.5
                    for i in range(14):
                        a=math.pi*i/14;b=math.pi*(i+1)/14
                        kit.surface([(mid,t,.29),(mid+radius*math.cos(b),t+radius*math.sin(b),.29),(mid+radius*math.cos(a),t+radius*math.sin(a),.29)],glass)
                    kit.arch(mid,t,radius,stone if entry=="stone arch" else trim)
                else:box(l-.14,r+.14,t-.03,t+.18,.18,.46,trim)
                if entry=="pointed":
                    for side in (-1,1):
                        kit.surface([(mid,t+.65,.44),(mid,t+.48,.44),(mid+side*(hw+.09),t-.025,.44),(mid+side*(hw+.18),t+.07,.44)][::side],stone)
                if entry=="pediment":
                    kit.surface([(l-.2,t+.08,.48),(mid,t+.60,.48),(r+.2,t+.08,.48)],trim)
                if entry_footprints is not None:
                    kit.entry_vertices=[]
                if regional and approach is not None:
                    kit.collision=True
                    box(l-.12,r+.12,.10,step,.03,min(.75,approach),stone)
                    kit.collision=False
                elif approach is not None and approach>.3:
                    steps=max(1,round((step-.13)/.17))
                    for j in range(steps):
                        depth=.48+(steps-j)*.30
                        tread=.13+(j+1)*(step-.13)/steps
                        box(l-.15,r+.15,.10,tread,.03,min(depth,approach),stone)
                    for side in (l-.12,r+.12):
                        for depth,h in ((.37,step),(.49+steps*.26,.23)):
                            box(side-.026,side+.026,h,h+.80,depth-.027,depth+.027,((55,58,51),0))
                        kit.surface([(side,step+.8,.37),(side,step+.86,.37),(side,1.09,.49+steps*.26),(side,1.03,.49+steps*.26)],((55,58,51),0))
                if library:
                    if approach is None and not regional:library.place(kit,"stoop",mid,.0,0,((r-l+.44)/1.78,1,1))
                    if not regional and entry in ("stone arch","pilaster","transom"):
                        library.place(kit,"entrance_"+("victorian" if entry=="stone arch" else "early"),mid,step,.10,((r-l)/1.18,(t-step)/2.23,1))
                elif approach is None and not regional:
                    for i in range(3):
                        box(l-.22,r+.22,.11+i*.145,.25+i*.145,.05,1.05-i*.24,stone)
                        kit.section("stair_nose",l-.23,r+.23,.20+i*.145,1.05-i*.24)
                kit.publish_entry(entry_footprints)
            else:
                box(l,r,s,t,.015,.05,glass)
                for x in (l,r-.057):box(x,x+.057,s,t,.05,.12,frames)
                box(l,r,(s+t)*.5-.029,(s+t)*.5+.034,.05,.14,frames)
                box((l+r)/2-.018,(l+r)/2+.018,s,t,.05,.10,frames)
                box(l-.095,r+.095,s-.105,s+.013,.10,.39,stone)
                if entry=="stone arch":kit.arch((l+r)/2,t,(r-l)*.5,stone,.17)
                else:box(l-.065,r+.065,t,t+.145,.20,.32,stone)
        box(end,span,lo,hi,.005,.265,brick)
    for left,right in ((0,door-door_half-.10),(door+door_half+.10,span)):
        box(left,right,.13,.46,0,.32,stone)
    if library:
        library.cornice(kit,height,crown)
    else:
        for lower,upper,depth in [(height-.37,height-.27,.36),(height-.26,height-.14,.47),(height-.14,height+.045,.62)]:
            box(-.015,span+.015,lower,upper,.01,depth,trim)
        kit.section("ogee_cornice",0,span,height-.22,.24)
        if crown in ("dentil","bracket"):
            n=max(3,round(span/(.80 if crown=="bracket" else .30)))
            for j in range(n):
                x=(j+.5)*span/n
                box(x-.079,x+.079,height-(.63 if crown=="bracket" else .32),height-.12,.26,.52,trim)
                if crown=="bracket":kit.section("console",x-.105,x+.105,height-.65,.26)
    if balcony and library:
        library.balcony(kit,.12,span-.12,.52+pitch)
    elif balcony:
        box(.12,span-.12,.52+pitch-.18,.52+pitch,.06,1.04,stone)
        kit.rail(.16,span-.16,.52+pitch,1.)
    if dormer and library:
        library.place(kit,"arched_dormer" if dormer=="arched" else "gable_dormer",span*.5,height+.12,-.48,(min(1,span*.20),1,1))
    elif dormer:
        # Cheeks run into the host roof. The roof is flashed behind the visible dormer front.
        x=span*.5; w=min(.80,span*.18); y=height+.22
        box(x-w,x+w,y-.25,y+1.22,-2.18,-.62,trim)
        box(x-w*.75,x+w*.75,y+.12,y+1.09,-.623,-.60,glass)
        box(x-.034,x+.034,y+.12,y+1.10,-.60,-.56,frames)
        def roof_strip(left,right):
            # Local Z is the negative of outward depth. This vertex order faces the sky.
            u,v=left;uu,vv=right
            kit.surface([(u,v,-.46),(u,v,-2.26),(uu,vv,-2.26),(uu,vv,-.46)],"seamroof",
                        [(0,0),(0,1.80),(math.dist(left,right),1.80),(math.dist(left,right),0)])
        if dormer=="arched":
            curve=[(x+(w+.11)*math.cos(t*math.pi/12),y+1.16+.51*math.sin(t*math.pi/12)) for t in range(12,-1,-1)]
            for left,right in zip(curve,curve[1:]):
                kit.surface([(x,y+1.15,-.53),(left[0],left[1],-.53),(right[0],right[1],-.53)],trim)
                roof_strip(left,right)
        else:
            kit.surface([(x-w-.12,y+1.17,-.53),(x,y+1.83,-.53),(x+w+.12,y+1.17,-.53)],trim)
            peak=(x,y+1.86)
            roof_strip((x-w-.14,y+1.18),peak);roof_strip(peak,(x+w+.14,y+1.18))
    return dict(type="rowhouse",entrance=entry,cornice=crown,roofProjection=dormer,balcony=balcony,
                bond=brick,bays=bays,storeys=levels,doorM=round(door,3),thresholdM=round(step,2),front=edge,source=SURVEY if documented else "Mid-Atlantic attached-house pattern (inferred)")


def byerly_upper(edge,top,group,face):
    """Byerly Building, Market elevation. Grouping observed, dimensions inferred."""
    kit=Elevation(edge,group,face)
    width=kit.span
    brick="buffbrick"
    trim=((208,201,179),0)
    glass=((68,85,89),23)
    bottom=3.68
    # Leave room for the documented 1915 masonry panel above the upper sash.
    spring=top-1.33
    pitch=(spring-bottom)/2
    axes=[width*u for u in (.14,.36,.50,.64,.86)]
    for row in range(2):
        lo=bottom+row*pitch
        sill=lo+.18*pitch
        head=lo+.79*pitch
        last=0
        for u in axes:
            half=min(.56,width*.055)
            l,r=u-half,u+half
            kit.block(last,l,lo,lo+pitch,0,.24,brick)
            kit.block(l,r,lo,sill,0,.24,brick)
            kit.block(l,r,head,lo+pitch,0,.24,brick)
            kit.block(l,r,sill,head,.016,.065,trim)
            kit.block(l+.073,r-.073,sill+.09,head-.09,.065,.081,glass)
            kit.block(l+.05,r-.05,(sill+head)/2-.035,(sill+head)/2+.035,.081,.12,trim)
            kit.block(l-.075,r+.075,sill-.10,sill,.15,.32,trim)
            last=r
        kit.block(last,width,lo,lo+pitch,0,.24,brick)
    kit.block(0,width,spring,top,-.08,.24,brick)
    for u in (.14,.86):
        kit.arch(width*u,spring-.15,width*.084,brick,rise=.56)
    kit.arch(width*.50,spring-.18,width*.225,brick,rise=1.12)
    # Low arched parapet with a stone coping and two projecting end cornices.
    l,r=.27*width,.73*width
    def crest(u):
        return top+.16+.39*math.sin(math.pi*(u-l)/(r-l))
    for i in range(12):
        a,b=l+(r-l)*i/12,l+(r-l)*(i+1)/12
        h,k=crest(a),crest(b)
        kit.surface([(a,top,.24),(a,h,.24),(b,k,.24),(b,top,.24)],brick)
        kit.surface([(b,top,-.1),(b,k,-.1),(a,h,-.1),(a,top,-.1)],brick)
        kit.surface([(a,h,.30),(a,h+.08,.30),(b,k+.08,.30),(b,k,.30)],trim)
        kit.surface([(a,h+.08,.30),(a,h+.08,-.12),(b,k+.08,-.12),(b,k+.08,.30)],trim)
    for a,b in ((0,l),(r,width)):
        kit.block(a,b,top-.24,top-.10,0,.39,trim)
        kit.block(a,b,top-.10,top+.045,-.10,.45,trim)
    return len(axes)*2

def mount_shop_sign(kit, sign, ground, top, height, trim_depth):
    """Seat an inferred print on its shop header above the glazed openings."""
    if any(sign.get(key) for key in ("mark","signReference","signStudy","observedArt","mount","printPath")):
        return
    x,z=kit.a
    u=(sign["x"]-x)*kit.dx+(sign["z"]-z)*kit.dz
    half=sign["w"]/2
    rise=(sign.get("h") or .75)/2
    lower,upper=top-.48+.025+rise,height-.025-rise
    if upper<lower or u-half<.045 or u+half>kit.span-.045:
        return
    center=max(lower,min(upper,sign["y"]-ground))
    back=trim_depth+.008
    front=back+.045
    for mount in (u-half*.70,u+half*.70):
        kit.block(mount-.045,mount+.045,center-.09,center+.09,.16,back,"shopframe")
    kit.block(u-half-.025,u+half+.025,center-rise-.012,center+rise+.012,back,front,"shopframe")
    sign.update(x=x+kit.dx*u+kit.dz*(front+.006),
                z=z+kit.dz*u-kit.dx*(front+.006),y=ground+center,headerMounted=True)


def shop(edge,height,door,group,face,library=None,roof_trim=True,joinery=None,reviewed_trim=None,
         display_insert=None,*,inferred_sign=None,ground=None,display=None,entry_insert=None):
    from elevation_plan import display_profile, window_display
    display=display or display_profile({},(),None,edge)
    kit=Elevation(edge,group,face);box=kit.block;span=kit.span
    top=min(3.58,height-.32); frame="ivoryenamel" if joinery=="pale divided" else "shopframe";glazing=((50,73,77),23)
    if span<4.3 or top<2.95:return False
    # Deep open vestibule inside the shell's 1.10 m ground-floor recess.
    zones=[(0,span)]
    inserted=False
    if door is not None:
        if entry_insert is not None:
            u,half=entry_insert(kit,edge,span,door,top,frame)
            zones=[(0,u-half),(u+half,span)]
        else:
            u=min(span-1.15,max(1.15,door));zones=[(0,u-1.0),(u+1.0,span)]
            clearance.reserve(edge,"shop entrance",u-1,u+1,.14,top-.45)
            for side in (-1,1):
                outer=u+side;inner=u+side*.70
                v=[(outer,.16,.02),(outer,top-.45,.02),(inner,top-.45,-.81),(inner,.16,-.81)]
                kit.surface(v if side<0 else v[::-1],frame)
            box(u-.70,u+.70,.14,top-.43,-.96,-.83,frame)
            box(u-.57,u+.57,.47,top-.65,-.83,-.80,glazing)
            box(u-.10,u-.055,.91,1.34,-.80,-.71,((162,143,98),0))
            kit.surface([(u-1,.15,.03),(u+1,.15,.03),(u+.7,.15,-.82),(u-.7,.15,-.82)],"cutstone")
    for l,r in zones:
        if r-l<.15:continue
        box(l,r,.13,.56,-.90,.08,frame);box(l,r,.56,.65,-.70,.18,"cutstone")
        n=max(1,round((r-l)/2.35))
        for j in range(n+1):
            u=l+(r-l)*j/n
            box(max(l,u-.062),min(r,u+.062),.65,top-.48,-.76,.01,frame)
        for j in range(n):
            start=l+(r-l)*j/n+.062;end=l+(r-l)*(j+1)/n-.062
            if not clearance.window(edge,start,end,.65,top-.48):
                fit=clearance.free_span(edge,start,end,.65,top-.48)
                if not fit:
                    box(start,end,.65,top-.48,-.30,.01,frame);continue
                box(start,fit[0],.65,top-.48,-.30,.01,frame)
                box(fit[1],end,.65,top-.48,-.30,.01,frame)
                start,end=fit
            adjacent=(door is not None and ((r<door and j==n-1) or (l>door and j==0)))
            donated=adjacent and not inserted and display_insert is not None and bool(
                display_insert(kit,start,end,.65,top-.48,frame))
            window_display(kit,start,end,.65,top-.48,-.90,display,pane=None if donated else -.12)
            if donated:
                inserted=True
                continue
            if joinery=="pale divided":
                for u in (start,end):
                    box(u-.055,u+.055,.65,top-.48,-.1,.10,frame)
                divisions=max(2,round((end-start)/.54))
                for index in range(1,divisions):
                    u=start+(end-start)*index/divisions
                    box(u-.018,u+.018,.65,top-.48,-.03,.06,frame)
                for fraction in (.34,.68):
                    y=.65+fraction*(top-.48-.65)
                    box(start,end,y-.018,y+.018,-.03,.06,frame)
            box(start,end,top-1.00,top-.92,-.72,-.60,frame)
    box(0,span,top-.48,top-.14,-.91,.19,frame)
    box(0,span,top-.14,top+.04,-.15,.48,"weathertrim")
    if inferred_sign is not None and library is None and reviewed_trim is None:
        trim_depth=max(.48,.28+max(d for poly in SECTIONS["drip_cap"][1] for _,_,d in poly))
        # Match the regular shop profile. Authored kits and reviewed trim own
        # their own projection and are handled by their existing fitters.
        mount_shop_sign(kit,inferred_sign,ground,top,height,trim_depth)
    if reviewed_trim and door is not None and top >= 3.25:
        from reviewed_art import SHOP_FASCIA_BACKING_DEPTH, emit_fascia
        triangles,datum=reviewed_trim
        emit_fascia(kit,datum,triangles,SHOP_FASCIA_BACKING_DEPTH)
    elif library:library.fascia(kit,top-.19)
    else:kit.section("drip_cap",0,span,top,.28)
    if roof_trim and height>top+2.4:
        box(0,span,height-.29,height-.13,.01,.33,frame)
        box(0,span,height-.13,height+.07,.01,.54,"weathertrim")
    return True

def dock(edge,wall_height,group,face):
    kit=Elevation(edge,group,face); w=kit.span
    # Keep both wall ends clear. Canopy is a folded section on cantilever brackets.
    if w<8 or wall_height<5.6:return False
    l,r=.65,w-.65
    kit.block(l,r,.11,.51,.07,1.13,"cutstone")
    kit.block(l,r,4.58,4.73,0,1.62,"seamroof")
    for i in range(max(2,round(w/4))):
        u=l+.3+(r-l-.6)*i/max(1,round(w/4)-1)
        kit.surface([(u,3.90,.02),(u,4.58,1.38),(u,4.58,.02)],"shopframe")
    return True


def recess_plan(poly,edge,depth):
    (x,z),(ex,ez)=edge;length=math.dist(*edge);dx=(ex-x)/length;dz=(ez-z)/length
    def vertex(u,d):return x+dx*u+dz*d,z+dz*u-dx*d
    cut=Polygon([vertex(-.012,.12),vertex(length+.012,.12),vertex(length+.012,-depth),vertex(-.012,-depth)])
    return poly.difference(cut)

def setback_house(edge,height,design,group,face,library=None):
    kit=Elevation(edge,group,face); box=kit.block; w=kit.span; pitch=height/3
    brick="brick"; metal="shopframe"; glass=((49,71,76),23)
    def glazing(l,r,b,t,d,n):
        box(l,r,b,t,d-.10,d,glass)
        for i in range(n+1):
            v=l+(r-l)*i/n;box(v-.035,v+.035,b,t,d,d+.07,metal)
        box(l,r,b,b+.07,d,d+.09,metal);box(l,r,t-.08,t,d,d+.09,metal)
        box(l,r,b+(t-b)*.7,b+(t-b)*.7+.045,d,d+.07,metal)
    # A full-height return on each party line closes the volume removed for the entry court.
    for l in (0,w-.20):box(l,l+.20,.12,height-pitch*.85,-1.23,.025,brick)
    door=w*.75
    box(.2,w-.20,.14,pitch,-1.25,-.98,brick)
    box(door-.52,door+.52,.25,2.64,-.98,-.92,metal)
    glazing(door-.39,door+.39,1.08,2.49,-.90,1)
    box(door-.78,door+.78,.12,.26,-1.05,.08,"cutstone")
    if design=="mansard":
        for i in range(2):
            y=i*pitch
            l=.2;r=w*.57 if i==0 else w-.2
            box(l,r,max(.12,y),y+.82,-1.21,.08,brick)
            glazing(l+.14,r-.14,y+.82,y+pitch-.48,-.22,3)
            box(l,r,y+pitch-.48,y+pitch,-1.20,.09,brick)
        # Upper floor retreats behind the lower cornice. The sloping front and box dormer
        # occupy the setback while both party-wall edges stay on the survey boundary.
        box(0,w,2*pitch-.24,2*pitch,-1.22,.32,"weathertrim")
        y=2*pitch
        kit.surface([(0,y,.05),(0,height,-1.18),(w,height,-1.18),(w,y,.05)],"seamroof",[(0,0),(0,pitch),(w,pitch),(w,0)])
        for x in (0,w):
            kit.surface([(x,y,.05),(x,height,-1.18),(x,y,-1.18)] if x==0 else [(x,y,-1.18),(x,height,-1.18),(x,y,.05)],brick)
        l=w*.17;r=w*.83
        box(l,r,y+.56,height-.61,-1.20,-.18,metal)
        glazing(l+.12,r-.12,y+.69,height-.78,-.15,5)
        box(l-.15,r+.15,height-.76,height-.56,-1.22,-.03,"seamroof")
    else:
        # Two-storey arched stair sash alongside a sheltered entry and cantilevered balcony.
        l=.25;r=w*.56
        box(l,r,.15,.60,-1.22,.08,brick)
        glazing(l+.12,r-.12,.61,2*pitch-.94,-.32,4)
        for i in range(1,8):
            y=.61+(2*pitch-1.55)*i/8
            box(l+.12,r-.12,y,y+.045,-.31,-.24,metal)
        for x in (l,r-.16):box(x,x+.16,.6,2*pitch-.72,-1.20,.13,brick)
        kit.arch((l+r)/2,2*pitch-.96,min((r-l)*.46,.94),brick)
        box(r,w-.2,pitch,pitch+.65,-1.21,.19,brick)
        glazing(r+.10,w-.30,pitch+.65,2*pitch-.52,-.35,2)
        box(0,w,2*pitch-.53,2*pitch,-1.22,.69,brick)
        box(0,w,2*pitch,2*pitch+.65,-1.22,.66,brick)
        for x in (.10,w-.33):box(x,x+.23,2*pitch+.65,height-.46,-1.22,.30,brick)
        glazing(.34,w-.34,2*pitch+.65,height-.46,-.60,3)
        box(0,w,height-.46,height,-1.22,.34,brick)
        if library:library.balcony(kit,.18,w-.18,2*pitch+.08)
        else:kit.rail(.18,w-.18,2*pitch+.08,.64)
    return {"type":"rowhouse","front":edge,"upperForm":design,"entryDepthM":.92,
            "roofProjection":"five-light dormer" if design=="mansard" else "upper balcony","source":SURVEY}


def street_parapet(edge,eave,group,face):
    kit=Elevation(edge,group,face);w=kit.span
    kit.block(0,w,eave-.10,eave+.50,-.21,.06,"brick")
    kit.section("ogee_cornice",0,w,eave+.20,-.04)
    kit.block(-.035,w+.035,eave+.49,eave+.60,-.27,.17,"cutstone")
    for u in (0,w-.16):
        # Party-wall return descends to the roof behind the taller street parapet.
        kit.block(u,u+.16,eave-.05,eave+.32,-1.43,-.16,"brick")
        kit.block(u,u+.16,eave-.20,eave+.11,-2.35,-1.42,"brick")

def turret_fronts(edges,roads,street,height,group,face):
    nearby=[line for _,name,line in roads if name==street]
    if not nearby:return []
    measured=[]
    for edge in edges:
        (x,z),(ex,ez)=edge;length=math.dist(*edge)
        if not .63<length<4.1:continue
        line=LineString(edge);mid=line.centroid;rd=min(nearby,key=lambda r:r.distance(mid));q=rd.interpolate(rd.project(mid));d=q.distance(mid)
        facing=((q.x-mid.x)*(ez-z)-(q.y-mid.y)*(ex-x))/length
        if 2<d<14 and facing>.31*d:measured.append((d,edge))
    if not measured:return []
    nearest=min(d for d,e in measured)
    active=[(d,e) for d,e in measured if d<nearest+3.3]
    for d,edge in active:
        kit=Elevation(edge,group,face);w=kit.span;box=kit.block
        if d<nearest+1.65:
            for i in range(3):
                b=i*height/3+.66;t=(i+1)*height/3-.48
                if w<.92:continue
                box(.11,w-.11,b,t,.01,.10,"shopframe")
                for j in range(2):
                    l=.16+(w-.32)*j/2;r=.16+(w-.32)*(j+1)/2
                    box(l+.025,r-.025,b+.07,t-.07,.10,.115,((67,84,91),23))
                box(.075,w-.075,b-.12,b,.03,.22,"cutstone")
            box(0,w,height-.24,height+.12,-.06,.20,"brick")
        elif w>=1.69:
            box(.12,w-.12,.15,2.56,.01,.055,"shopframe")
            for u in (.12,w-.22):box(u,u+.11,.13,2.70,.055,.25,"cutstone")
            box(0,w,height/3-.19,height/3,.015,.73,"cutstone");kit.rail(.06,w-.06,height/3,.70)
    return [e for d,e in active]


def glazed_bay_facet(kit,a,b,eave,stone,wood):
    """Frame one facet in its own plane and fit the glass behind the joinery."""
    length=math.dist(a,b)
    dx,dz=(b[0]-a[0])/length,(b[1]-a[1])/length
    stile=min(.062,length*.16)
    sill,head=.89,eave-.28
    left,right=(a[0]+dx*stile,a[1]+dz*stile),(b[0]-dx*stile,b[1]-dz*stile)
    def back(p):
        return p[0]+dz*.026,p[1]-dx*.026
    rear_l,rear_r=back(left),back(right)
    def panel(l,r,y,top,material):
        kit.surface([(l[0],y,l[1]),(l[0],top,l[1]),(r[0],top,r[1]),(r[0],y,r[1])],material)
    for y,top,mat in ((.22,.74,stone),(.74,sill,wood),(head,eave-.12,wood)):
        panel(a,b,y,top,mat)
    panel(a,left,sill,head,wood)
    panel(right,b,sill,head,wood)
    panel(rear_l,rear_r,sill,head,((70,91,96),23))
    panel(left,rear_l,sill,head,wood)
    panel(rear_r,right,sill,head,wood)
    reveal=[left,rear_l,rear_r,right]
    kit.surface([(u,sill,d) for u,d in reveal],wood)
    kit.surface([(u,head,d) for u,d in reversed(reveal)],wood)


def covered_entry(edge,door,height,offset_to_curb,with_bay,group,face,library=None,shed=False,entry_footprints=None,nav_solids=None,wide=None,walk_deck=None,*,residential_style=None,landing=None,absolute_face=None):
    from residential_assets import porch_trim, turned_post
    kit=Elevation(edge,group,face);w=kit.span
    style=residential_style or {}
    if residential_style is not None:
        # The porch and its optional bay use painted joinery. Separate row trim keeps its weathering.
        kit.finishes["weathertrim"]="paintedporch"
    clear=min(1.72,offset_to_curb-2.0)
    if w<3.45 or clear<.77 or height<(2.72 if wide else 4.8):return None
    door=max(.79,min(w-.79,door))
    l,r=wide or (max(.06,door-1.36),min(w-.06,door+1.36))
    if entry_footprints is not None:
        kit.entry_vertices=[]
    if shed:
        eave=min(2.73,height-.26) if wide else min(2.70,height*.48)
        peak=eave+.20
        if eave<(2.42 if wide else 2.35):return None
        # The walking space below the front canopy still has doors and sash.
        clearance.reserve(edge,"shed porch",l-.16,r+.16,eave-.09 if wide or style else .10,peak+.09)
        kit.collision=True
        deck_near,deck_top=.025,.26
        deck_finish="boardwalk" if style.get("wood") else "cutstone"
        kit.block(l,r,-.24 if wide else .10,deck_top,deck_near,clear,deck_finish)
        post_half=.075 if style.get("turned") else .06
        for x in (l+.16,r-.16):
            if style:
                clearance.reserve(edge,"porch post",x-post_half,x+post_half,deck_top,eave)
            if style.get("turned"):
                turned_post(kit,x,clear-.20,.26,eave)
            else:
                kit.block(x-post_half,x+post_half,.26,eave,clear-.26,clear-.14,"weathertrim")
            if nav_solids is not None:
                a,z=kit.a
                nav_solids.append(Polygon([
                    (a+kit.dx*u+kit.dz*d,z+kit.dz*u-kit.dx*d)
                    for u,d in ((x-post_half,clear-.20-post_half),(x+post_half,clear-.20-post_half),
                                (x+post_half,clear-.20+post_half),(x-post_half,clear-.20+post_half))
                ]))
        if style.get("wood"):
            porch_trim(kit,l,r,door,clear,deck_top,nav_solids,
                       skirting=style.get("lattice",False),rails=style.get("rails",False))
        if walk_deck is not None:
            x,z=kit.a
            walk_deck(Polygon([(x+kit.dx*u+kit.dz*d,z+kit.dz*u-kit.dx*d)
                               for u,d in ((l,deck_near),(r,deck_near),(r,clear),(l,clear))]),deck_top)
        kit.collision=False
        kit.block(l-.12,r+.12,eave-.09,eave+.035,clear-.14,clear+.10,"weathertrim")
        kit.surface([(l-.13,eave+.035,clear+.12),(l-.13,peak,.018),
                     (r+.13,peak,.018),(r+.13,eave+.035,clear+.12)],"seamroof")
        kit.publish_entry(entry_footprints)
        return dict(type="southern cottage front porch" if wide else "clapboard shed porch",
                    front=edge,porchDepthM=round(clear,2),projectingBay=False,
                    deckFinish=deck_finish,posts="turned timber" if style.get("turned") else "square timber",
                    source="regional shed porch on a verified approach; dimensions inferred")
    from house_fronts import portico_frame_heights
    eave,beam_bottom=portico_frame_heights(height)
    peak=eave+min(.76,(r-l)*.27)
    clearance.reserve(edge,"porch",l-.18,r+.18,.10,peak+.08)
    metal="shopframe"; wood="weathertrim";stone="cutstone"
    # Tall columns and a pitched triangular porch roof shade the walk up to the front door.
    deck_finish="boardwalk" if style.get("wood") else stone
    if landing:
        base=Elevation(edge,group,absolute_face)
        base.finishes.update(kit.finishes)
        base.closed_blocks=True
        base.collision=True
        y=landing["level"]
        base.block(l,r,landing["foundation"],y,landing["near"],landing["far"],deck_finish)
        if entry_footprints is not None:entry_footprints.extend((landing["deck"],landing["approach"]))
        if walk_deck is not None:walk_deck(landing["deck"],y)
        for near,far,step_y,foot,outline in landing["treads"]:
            base.block(*landing["stair_span"],foot,step_y,near,far,stone)
            if walk_deck is not None:walk_deck(outline,step_y)
    else:
        kit.block(l,r,.11,.26,.02,clear-.10,deck_finish)
    if library and not (style.get("turned") or style.get("square")):
        library.place(kit,"porch",(l+r)*.5,.25,0,((r-l)/2.72,(eave-.25)/2.50,clear/1.5))
    else:
        for x in (l+.17,r-.17):
            if landing:
                foot=landing["level"]
                column_top=landing["datum"]+eave-.18
                footing_depth=min(clear-.06,landing['far'])
                base.block(x-.13,x+.13,foot,foot+.21,clear-.32,footing_depth,stone)
                if style.get("turned"):
                    turned_post(base,x,clear-.185,foot+.21,column_top)
                else:
                    base.block(x-.075,x+.075,foot+.21,column_top,clear-.26,clear-.11,wood)
                if nav_solids is not None:
                    from residential_assets import footprint
                    nav_solids.append(footprint(base,x-.13,x+.13,clear-.32,footing_depth))
            else:
                kit.block(x-.13,x+.13,.26,.47,clear-.32,clear-.06,stone)
                if style.get("turned"):
                    turned_post(kit,x,clear-.185,.47,eave-.18)
                else:
                    kit.block(x-.075,x+.075,.47,eave-.18,clear-.26,clear-.11,wood)
            kit.block(x-.12,x+.12,eave-.27,eave-.09,clear-.31,clear-.07,wood)
        kit.block(l-.07,r+.07,beam_bottom,eave,clear-.16,clear+.08,wood)
        cx=(l+r)/2
        kit.surface([(l-.13,eave,clear+.08),(cx,peak,clear+.08),(r+.13,eave,clear+.08)],wood)
        for left,right in [((l-.18,eave-.015),(cx,peak+.045)),((cx,peak+.045),(r+.18,eave-.015))]:
            a,y=left;b,t=right
            kit.surface([(a,y,clear+.16),(a,y,-.06),(b,t,-.06),(b,t,clear+.16)],"seamroof",
                        [(0,0),(0,clear+.22),(math.dist(left,right),clear+.22),(math.dist(left,right),0)])
    bay=False
    if with_bay:
        lo,hi=(r+.17,w-.20) if w-door>door else (.20,l-.17)
        if hi-lo>1.80:
            bx=(lo+hi)*.5;half=min((hi-lo)*.48,1.60);deep=min(clear-.14,.84)
            clearance.reserve(edge,"projecting bay",bx-half-.12,bx+half+.12,.15,eave+.35)
            if library:
                library.place(kit,"canted_bay",bx,.18,0,(half/1.35,(eave-.18)/2.32,deep/.85))
                kit.publish_entry(entry_footprints)
                return dict(type="covered residential entrance",front=edge,porchDepthM=round(clear,2),projectingBay=True,source="regional porch and bay reference; dimensions and placement inferred")
            poly=[(bx-half,.06),(bx-half*.65,deep),(bx+half*.65,deep),(bx+half,.06)]
            for a,b in zip(poly,poly[1:]):
                glazed_bay_facet(kit,a,b,eave,stone,wood)
                kit.surface([(a[0],eave-.12,a[1]),(bx,eave+.30,.012),
                             (b[0],eave-.12,b[1])],"seamroof")
            bay=True
    kit.publish_entry(entry_footprints)
    receipt=dict(type="covered residential entrance",front=edge,porchDepthM=round(clear,2),projectingBay=bay,
                 source="regional porch and bay reference; dimensions and placement inferred")
    if landing:
        receipt.update(landingY=round(landing["level"],3),treads=len(landing["treads"]),
                       riserM=round(landing["rise"],3),entryAxisM=round(landing["axis"],3))
    return receipt

