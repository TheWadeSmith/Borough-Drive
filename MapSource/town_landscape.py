"""Metric East Coast yard and planting parts for the detailed area worker."""
from dataclasses import dataclass
import math
from shapely.geometry import LineString, Point, Polygon, box

from mapped_ground import measured_width
from street_carpentry import Elevation

# Breakable panels must stay in their native owner mesh. Modes 125 and 17
# reuse the streetscape shader's scanned wood grain and iron lighting there.
TIMBER = ((148, 122, 91), 125)
PAINTED_WOOD = ((209, 196, 167), 125)
IRON = ((65, 70, 67), 17)
GALVANIZED = ((111, 121, 119), 17)
CHAIN_LINK_FINISH = ((147, 154, 150), 17)


def brace(kit, a, b, width, depth, material, *, inset=0):
    """Closed oblique member in the elevation's local metre coordinates."""
    u, h = a
    v, k = b
    length = math.hypot(v-u, k-h)
    if length < width:
        return
    du, dh = (k-h)*width/(2*length), (u-v)*width/(2*length)
    outline = [(u+du,h+dh), (u-du,h-dh), (v-du,k-dh), (v+du,k+dh)]
    near, far = inset-depth/2, inset+depth/2
    kit.surface([(x,y,far) for x,y in outline], material, outline)
    kit.surface([(x,y,near) for x,y in reversed(outline)], material, list(reversed(outline)))
    for j in range(4):
        x,y = outline[j]
        v,k = outline[(j+1)%4]
        edge = math.hypot(v-x,k-y)
        kit.surface([(v,k,far),(x,y,far),(x,y,near),(v,k,near)], material,
                    [(edge,depth),(0,depth),(0,0),(edge,0)])


def fence_tube(kit, start, end, radius, finish, *, depth=0., sides=8):
    """Closed tube in the fence elevation, using metric side and cap UVs."""
    dx, dy = end[0]-start[0], end[1]-start[1]
    length = math.hypot(dx,dy)
    if length < .001:
        return
    ring = [(radius*math.cos(i*math.tau/sides),radius*math.sin(i*math.tau/sides)) for i in range(sides)]

    def at(point, radial):
        v, d = radial
        return (point[0]-dy*v/length,point[1]+dx*v/length,depth+d)

    a,b = [[at(point,radial) for radial in ring] for point in (start,end)]
    arc = radius*math.tau/sides
    for i in range(sides):
        j=(i+1)%sides
        v,w=i*arc,(i+1)*arc
        kit.surface((a[i],b[i],b[j],a[j]),finish,((0,v),(length,v),(length,w),(0,w)))
    for i in range(1,sides-1):
        kit.surface((a[0],a[i],a[i+1]),finish,(ring[0],ring[i],ring[i+1]))
        kit.surface((b[0],b[i+1],b[i]),finish,(ring[0],ring[i+1],ring[i]))


def chain_link_panel(kit, height, posts, end_post, finish):
    span=kit.span
    bottom=min(.10,height*.16)
    top=height-.038
    # Separate panel owners share a line post through their common rail end.
    if posts:
        fence_tube(kit,(0,-.015),(0,height+.038),.032,finish)
        if end_post:
            fence_tube(kit,(span,-.015),(span,height+.038),.032,finish)
    else:
        for x in (.021,span-.021):
            fence_tube(kit,(x,bottom),(x,top),.021,finish)
    fence_tube(kit,(0,top),(span,top),.022,finish)
    fence_tube(kit,(0,bottom),(span,bottom),.004 if posts else .021,finish,sides=6)
    # Alternate the wire families on the two sides of the weave. A closed
    # three-sided strand retains collision on both approaches with eight faces.
    pitch=.10
    rise=top-bottom
    for sign in (1,-1):
        for i in range(-math.ceil(rise/pitch),math.ceil(span/pitch)+1):
            start=(i+(0 if sign==1 else .5))*pitch
            left,right=max(.010,start),min(span-.010,start+rise)
            if right-left<.012:
                continue
            a,b=(left,bottom+left-start),(right,bottom+right-start)
            if sign<0:
                a,b=(span-a[0],a[1]),(span-b[0],b[1])
            fence_tube(kit,a,b,.0045,finish,depth=sign*.0035,sides=3)


def fence_panel(kit, style, height, *, posts=True, material=None, end_post=True):
    """Fill one existing fence owner. The same insert can hang as a static gate leaf."""
    span = kit.span
    kit.closed_blocks = True
    if style == "chain_link":
        chain_link_panel(kit,height,posts,end_post,material or CHAIN_LINK_FINISH)
        return
    wood = style in ("boards", "picket", "split rail")
    finish = material or (PAINTED_WOOD if style == "picket" else TIMBER if wood else GALVANIZED if style in ("mesh","wire") else IRON)
    bottom = min(.15, height*.20)
    if posts:
        half = min(.055 if wood else .037, span*.12)
        for end in (half,span-half):
            kit.block(end-half,end+half,min(.08,bottom),height+.036,-half,half,finish)
            kit.block(end-half-.008,end+half+.008,height+.036,height+.057,-half-.008,half+.008,finish)
    if style == "split rail":
        for fraction in (.39,.77):
            y = height*fraction
            # Slightly irregular timber sections preserve a split rail silhouette.
            brace(kit,(.008,y+.025),(span-.008,y-.015),.088,.10,finish)
        return
    if style in ("boards","picket"):
        for y in (.27*height,.77*height):
            kit.block(.008,span-.008,y,y+.053,-.060,-.008,finish)
        step = .15 if style=="boards" else .132
        count = max(1,round(span/step))
        for j in range(count):
            slot = span/count
            middle = (j+.5)*slot
            half = slot*(.47 if style=="boards" else .25)
            top = height-(.022 if style=="boards" and j%5==1 else 0)
            shoulder = max(bottom,top-.080)
            board_finish=finish
            if material is None:
                # Keep collision and owner ranges byte-stable. The native wood scan
                # still supplies the grain; this is just a subtle plank tone shift.
                phase=round(kit.center[0]*13+kit.center[1]*19)
                tone=(0,3,-2,1,-4,2,-1)[(phase+j*3)%7]
                color,mode=finish
                board_finish=tuple(c+tone for c in color),mode
            kit.block(middle-half,middle+half,bottom,top if style=="boards" else shoulder,-.024,.024,board_finish)
            if style == "picket":
                peak = [(middle-half,shoulder),(middle,top),(middle+half,shoulder)]
                kit.surface([(x,y,.024) for x,y in peak],board_finish)
                kit.surface([(x,y,-.024) for x,y in reversed(peak)],board_finish)
                for (u,h),(v,k) in zip(peak,peak[1:]):
                    edge=math.hypot(v-u,k-h)
                    kit.surface([(u,h,.024),(u,h,-.024),(v,k,-.024),(v,k,.024)],board_finish,
                                [(0,.048),(0,0),(edge,0),(edge,.048)])
        return
    if style == "wire":
        # The generic wire tag does not specify a woven diamond fabric.
        count=max(3, min(12, round(height/.19)))
        for j in range(1,count+1):
            y=bottom+(height-bottom-.045)*j/count
            kit.block(.012,span-.012,y-.006,y+.006,-.006,.006,finish)
        return
    if style == "rails":
        for y in (max(.22,height*.32),height-.06):
            kit.block(.015,span-.015,y,min(height+.04,y+.064),-.034,.034,finish)
        return
    low, high = max(.085,bottom), height-.063
    for y in (low, high):
        kit.block(.011,span-.011,y,y+.036,-.023,.023,finish)
    if style == "iron":
        bars = max(1,round(span/.141))
        for j in range(1,bars):
            u=j*span/bars
            kit.block(u-.011,u+.011,low*.79,height-.020,-.012,.012,finish)
            brace(kit,(u,height-.050),(u,height+.038),.033,.026,finish)
        return
    if style == "mesh" and high-low > .08:
        # Open diamond mesh. Each member is closed and belongs to the panel.
        pitch = .18
        for sign in (1,-1):
            depth = sign*.006
            for j in range(-math.ceil((high-low)/pitch),math.ceil(span/pitch)+1):
                start = j*pitch
                left, right = max(.02,start), min(span-.02,start+high-low)
                if right-left < .024:
                    continue
                a,b = (left,low+left-start),(right,low+right-start)
                if sign<0:
                    a,b = (span-a[0],a[1]),(span-b[0],b[1])
                brace(kit,a,b,.010,.010,finish,inset=depth)


@dataclass(frozen=True)
class TreeForm:
    name: str
    height: tuple
    crown_ratio: tuple
    crown_start: float
    branches: int


YOUNG = TreeForm("young", (3.2,4.8), (.35,.48), .43, 3)
SAPLING = TreeForm("woodland sapling", (2.8,5.2), (.37,.53), .32, 3)
MAPLE = TreeForm("mature maple", (8.,13.), (.67,.81), .36, 6)
OAK = TreeForm("mature oak", (9.,15.), (.73,.92), .41, 7)
FLOWERING = TreeForm("flowering ornamental", (4.9,7.2), (.64,.84), .34, 5)
NARROW = TreeForm("narrow crown", (6.6,10.2), (.29,.43), .37, 4)
STREET_CROWNS = (
    TreeForm("rounded street crown",(7.5,11.5),(.59,.73),.37,5),
    TreeForm("spreading street crown",(8.7,12.7),(.69,.81),.40,6),
    TreeForm("compact street crown",(5.7,8.0),(.44,.59),.37,4),
)
FLOWERING_GENERA = {"amelanchier","cercis","cornus","lagerstroemia","magnolia","malus","prunus","pyrus"}
NARROW_CULTIVARS = ("columnar","columnaris","fastigiata","fastigiate","pyramidalis","upright")


def tree_form(tags, genus, *, woodland_edge=False):
    """Recorded age, habit and species win. The fringe rule requires canopy evidence upstream."""
    habit = " ".join(tags.get(key,"") for key in ("species","taxon","cultivar","crown:shape")).lower()
    age = tags.get("age","").lower()
    denotation = tags.get("denotation","").lower()
    measured = measured_width(tags.get("height"))
    circumference = measured_width(tags.get("circumference"))
    young = age in ("young","sapling","juvenile") or denotation in ("young","sapling") or (
        measured is not None and measured <= 4.8 and circumference is not None and circumference <= .34)
    if woodland_edge and not measured:
        return SAPLING
    if young:
        return SAPLING if woodland_edge else YOUNG
    if any(word in habit for word in NARROW_CULTIVARS):
        return NARROW
    if genus in FLOWERING_GENERA or tags.get("flowering") == "yes":
        return FLOWERING
    return {"acer":MAPLE,"quercus":OAK}.get(genus)


def tree_base(site, stem, form, tags, safe, lawn, walks, group, face, solid):
    """Dress a trunk only on existing clear ground. Roots never overlap walks."""
    x,z=site.coords[0]
    young = form is YOUNG
    near_walk = walks is not None and walks.dwithin(site,4.2)
    pit = tags.get("tree:pit") in ("yes","grate","mulch") or tags.get("tree_pit") in ("yes","grate","mulch")
    grate = tags.get("tree:grate") == "yes" or tags.get("tree:pit") == "grate" or tags.get("tree_pit") == "grate"
    if not (young or near_walk or pit):
        return
    size = min(.73,max(.49,stem+.29))
    center = site.buffer(size,quad_segs=5)
    if grate:
        pad = box(x-size,z-size,x+size,z+size)
        if safe.covers(pad):
            hole = site.buffer(stem+.08,quad_segs=3)
            solid("District finish earth",pad.difference(hole),.119,.138,(116,101,79),collision=False)
            kit = Elevation(((x-size,z),(x+size,z)),group,face)
            kit.detail_layer = "Tree ground grille"
            iron = "worniron"
            # Closed frame and slats surround the trunk without covering it.
            kit.block(0,.052,.140,.170,-size,size,iron)
            kit.block(size*2-.052,size*2,.140,.170,-size,size,iron)
            for side in (-size,size-.052):
                kit.block(.052,size*2-.052,.140,.170,side,side+.052,iron)
            clear=stem+.084
            for j in range(1,12):
                at=size*2*j/12
                if abs(at-size)<clear:
                    for left,right in ((-size+.048,-clear),(clear,size-.048)):
                        kit.block(at-.009,at+.009,.142,.164,left,right,iron)
                else:
                    kit.block(at-.009,at+.009,.142,.164,-size+.048,size-.048,iron)
            return "grated tree pit"
        return
    if not safe.covers(center) or not lawn.covers(center):
        return
    solid("District finish mulch",center.difference(site.buffer(stem*.82,quad_segs=3)),
          .119,.146,(106,83,56),collision=False)
    kit = Elevation(((x,z),(x+1,z)),group,face)
    kit.detail_layer = "Tree branches planting details"
    if young and tags.get("tree:support") != "no":
        kit.closed_blocks = True
        for side in (-.29,.29):
            kit.block(side-.028,side+.028,.11,1.26,-.025,.025,TIMBER)
            kit.block(min(side,0)-.018,max(0,side)+.018,.96,1.01,-.027,.027,((62,68,56),0))
        return "staked mulched pit"
    if stem >= .19:
        for angle in (.42,2.41,4.36):
            a,b = math.cos(angle), math.sin(angle)
            point = (x+a*(stem*.83),z+b*(stem*.83))
            tip = (x+a*(size-.085),z+b*(size-.085))
            root = Elevation((point,tip),group,face)
            root.detail_layer = kit.detail_layer
            # Broaden the root where it meets the stem, and submerge its toe in mulch.
            height = min(.31,.19+stem*.18)
            stations = [(0,.050,height),(root.span*.55,.031,.194),(root.span,.011,.149)]
            for (u,wide,top),(v,narrow,tip_top) in zip(stations,stations[1:]):
                root.surface([(u,top,wide),(u,top,-wide),(v,tip_top,-narrow),(v,tip_top,narrow)],"bark",
                             [(u,wide),(u,-wide),(v,-narrow),(v,narrow)])
                root.surface([(u,.143,wide),(u,top,wide),(v,tip_top,narrow),(v,.143,narrow)],"bark",
                             [(u,.143),(u,top),(v,tip_top),(v,.143)])
                root.surface([(v,.143,-narrow),(v,tip_top,-narrow),(u,top,-wide),(u,.143,-wide)],"bark",
                             [(v,.143),(v,tip_top),(u,top),(u,.143)])
        return "mulched pit with soil roots"
    return "mulched tree pit"


def tree_blossoms(site, base, height, width, group, face, randomizer):
    """Close-LOD flower accents for an evidenced flowering form."""
    x,z=site.coords[0]
    layer=group("Tree branches blossoms",(x,z),False)
    for j in range(24):
        angle=j*2.40
        t=.34+.49*randomizer.random()
        reach=width*(.38+.115*randomizer.random())*(1-.40*t)
        cx,cz=x+math.cos(angle)*reach,z+math.sin(angle)*reach
        y=base+(height-base)*t
        size=.061+.036*randomizer.random()
        color=randomizer.choice(((206,172,171),(220,202,188),(198,155,158)))
        for dx,dz in ((size,0),(0,size)):
            points=[(cx-dx,y,cz-dz),(cx,y+size,cz),(cx+dx,y,cz+dz),(cx,y-size,cz)]
            uv=[(0,.5),(.5,1),(1,.5),(.5,0)]
            # Split front and back vertices so the importer can recalculate a
            # separate lit normal on each face of the petal.
            face(layer,points,uv,color,0,[0,1,2,0,2,3])
            face(layer,points[::-1],uv[::-1],color,0,[0,1,2,0,2,3])
