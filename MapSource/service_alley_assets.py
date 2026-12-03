"""Metric service-yard assemblies for the East Coast town worker.

Front is positive local depth, toward the service approach. Closed gates, bins
and stairs have collision. Surface patches share the road's existing collider.
"""
from contextlib import contextmanager
from dataclasses import dataclass
import math
import re
from zlib import crc32

from shapely.geometry import LineString, Point, Polygon
from shapely.geometry.polygon import orient
from shapely.ops import unary_union
from shapely.strtree import STRtree

from carriageways import concrete_road, surface_level
from street_carpentry import Elevation


COMMERCIAL = {"commercial", "retail", "shop", "supermarket", "industrial", "warehouse", "manufacture"}
WAREHOUSE = {"industrial", "warehouse", "manufacture"}
MOTOR_ACCESS = {"no", "agricultural", "forestry"}
EXCLUDED_ROAD = {"parking_aisle", "driveway", "drive-through", "emergency_access"}
STEEL = ((64, 71, 72), 0)
IRON = ((47, 52, 49), 0)
RUBBER = ((37, 39, 37), 0)
BOARD = "boardwalk"
CARDBOARD = ((156, 123, 83), 0)
STRAP = ((99, 92, 68), 0)
DIGITS = {
    "0": ("111", "101", "101", "101", "111"), "1": ("010", "110", "010", "010", "111"),
    "2": ("111", "001", "111", "100", "111"), "3": ("111", "001", "111", "001", "111"),
    "4": ("101", "101", "111", "001", "001"), "5": ("111", "100", "111", "001", "111"),
    "6": ("111", "100", "111", "101", "111"), "7": ("111", "001", "010", "010", "010"),
    "8": ("111", "101", "111", "101", "111"), "9": ("111", "101", "111", "001", "111"),
    "A": ("010", "101", "111", "101", "101"), "B": ("110", "101", "110", "101", "110"),
    "C": ("111", "100", "100", "100", "111"), "D": ("110", "101", "101", "101", "110"),
}


def seed(key):
    return crc32(str(key).encode("utf-8"))


@dataclass(frozen=True)
class Wall:
    start: tuple
    dx: float
    dz: float
    length: float

    @classmethod
    def of(cls, a, b):
        length = math.dist(a, b)
        return cls(a, (b[0]-a[0])/length, (b[1]-a[1])/length, length)

    def at(self, along, depth=0.):
        x, z = self.start
        return (x+self.dx*along+self.dz*depth, z+self.dz*along-self.dx*depth)

    def rect(self, left, right, near, far):
        return Polygon([self.at(u, d) for u,d in ((left,near),(right,near),(right,far),(left,far))])

    def along(self, point):
        return (point.x-self.start[0])*self.dx+(point.y-self.start[1])*self.dz


def _tub(mesh, low, high, finish):
    def rim(w, h, d0, d1):
        return [(-w,h,d1), (w,h,d1), (w,h,d0), (-w,h,d0)]
    a, b = rim(*low), rim(*high)
    for i in range(4):
        j=(i+1)%4
        mesh.surface([a[i], b[i], b[j], a[j]], finish)
    mesh.surface(a, finish)
    mesh.surface(list(reversed(b)), finish)


def _wheel(mesh, u, h, depth, width, radius):
    for i in range(10):
        a,b=(i*math.tau/10,(i+1)*math.tau/10)
        y0,y1=h+math.cos(a)*radius,h+math.cos(b)*radius
        z0,z1=depth+math.sin(a)*radius,depth+math.sin(b)*radius
        l,r=u-width*.5,u+width*.5
        mesh.surface([(l,y0,z0),(r,y0,z0),(r,y1,z1),(l,y1,z1)],RUBBER)
        mesh.surface([(r,h,depth),(r,y1,z1),(r,y0,z0)],RUBBER)
        mesh.surface([(l,h,depth),(l,y0,z0),(l,y1,z1)],RUBBER)


def _cart(mesh, recycling, variant):
    body=((48,83,120),0) if recycling else (((63,76,58),0) if variant%2 else ((68,69,63),0))
    lid=((48,102,148),0) if recycling else ((52,60,52),0)
    _tub(mesh,(.229,.145,.105,.445),(.299,1.015,.045,.65),body)
    mesh.block(-.312,.312,1.005,1.059,.035,.661,lid)
    mesh.block(-.245,.245,1.055,1.091,.106,.583,lid)
    mesh.block(-.232,.232,.957,1.019,.003,.061,body)
    for u in (-.238,.238):
        mesh.block(u-.041,u+.041,.940,1.023,.045,.139,STEEL)
    mesh.block(-.211,.211,.121,.151,.084,.137,STEEL)
    for u in (-.247,.247):_wheel(mesh,u,.117,.105,.083,.117)
    mesh.block(-.176,.176,.829,.851,.585,.624,body)


def _dumpster(mesh, large, variant):
    half=.94 if large else .72
    lid=1.38 if large else 1.14
    finish=((65,82,64),0) if variant%2 else ((76,93,90),0)
    _tub(mesh,(half-.13,.12,.17,1.05),(half,lid-.08,.06,1.29),finish)
    mesh.block(-half-.021,half+.021,lid-.11,lid-.036,.045,1.306,finish)
    for left,right in ((-half,-.014),(.014,half)):
        mesh.block(left,right,lid-.04,lid+.045,.077,1.285,RUBBER)
        for i in range(1,5):
            u=left+(right-left)*i/5
            mesh.block(u-.016,u+.016,lid+.034,lid+.061,.158,1.197,RUBBER)
        mesh.block(left+.11,right-.11,lid-.021,lid+.025,1.276,1.331,IRON)
    for u in (-half,half):
        mesh.block(u-.06,u+.06,.43,.60,.21,1.14,STEEL)
        mesh.block(u-.05,u+.05,0,.145,.20,.48,IRON)
        mesh.block(u-.05,u+.05,0,.145,.89,1.13,IRON)
    with _close_up(mesh):
        _dumpster_detail(mesh,half,lid,finish)


@contextmanager
def _close_up(mesh):
    """Keep the service assembly collider on its original physical faces."""
    collision,layer=mesh.collision,mesh.detail_layer
    mesh.collision=False
    mesh.detail_layer="Architectural relief alley details"
    try:
        yield
    finally:
        mesh.collision=collision
        mesh.detail_layer=layer


def _front_folds(mesh, left, right, profile, finishes):
    for (h0,d0),(h1,d1),finish in zip(profile,profile[1:],finishes):
        mesh.surface([(left,h0,d0),(left,h1,d1),(right,h1,d1),(right,h0,d0)],finish)


def _face_bolt(mesh, u, h, depth, radius):
    rim=[(u+radius*math.cos(a*math.tau/6),h+radius*math.sin(a*math.tau/6),depth) for a in range(6)]
    for i in range(1,5):
        mesh.surface([rim[0],rim[i+1],rim[i]],((100,104,96),0))


def _dumpster_detail(mesh, half, lid, finish):
    color,_=finish
    shade=lambda offset: (tuple(c+offset for c in color),0)

    def front(h):
        return 1.05+.24*(h-.12)/(lid-.20)

    # Raised box pressings on the sloped front sheet. The returns identify a
    # reinforcement rather than a second, full-width surface over the body.
    pitch=(half-.085)*.63
    low,high=.30,lid-.24
    rib=((-.062,.003),(-.036,.017),(.036,.017),(.062,.003))
    for center in (-pitch,0.,pitch):
        for (a,da),(b,db),offset in zip(rib,rib[1:],(9,4,-9)):
            mesh.surface([(center+a,low,front(low)+da),(center+a,high,front(high)+da),
                          (center+b,high,front(high)+db),(center+b,low,front(low)+db)],shade(offset))
        for h,direction in ((low,-1),(high,1)):
            end=h+direction*.037
            tip=(center,end,front(end)+.003)
            vertices=[(center+u,h,front(h)+depth) for u,depth in rib]
            if direction<0:vertices.reverse()
            for a,b in zip(vertices,vertices[1:]):
                mesh.surface([a,tip,b],shade(3))

    _front_folds(mesh,-half+.019,half-.019,
                 [(lid-.109,1.307),(lid-.097,1.314),(lid-.059,1.314),(lid-.048,1.307)],
                 [shade(-9),shade(3),shade(12)])
    for left,right in ((-half,-.014),(.014,half)):
        _front_folds(mesh,left+.032,right-.032,
                     [(lid+.012,1.286),(lid+.027,1.303),(lid+.051,1.304),(lid+.058,1.269)],
                     [((37,41,39),0),((51,56,52),0),((63,68,62),0)])
        # A short hinge barrel and pins at the rear of each molded leaf.
        u=(left+right)*.5
        mesh.block(u-.106,u+.106,lid+.024,lid+.058,.105,.163,STEEL)
        mesh.block(u-.124,u-.095,lid+.023,lid+.054,.111,.153,IRON)
        mesh.block(u+.095,u+.124,lid+.023,lid+.054,.111,.153,IRON)
    for side in (-1,1):
        # The sidewalls are tapered like the front. Let a shallow pressed
        # channel catch the light just above the pickup sleeve.
        cleat=half-.13
        def side_point(h,lift,depth):
            return (side*(cleat+.13*(h-.12)/(lid-.20)+lift),h,depth)
        profile=((.664,.003),(.681,.015),(.728,.015),(.751,.003))
        for (h0,s0),(h1,s1),offset in zip(profile,profile[1:],(-10,2,10)):
            vertices=[side_point(h0,s0,1.027),side_point(h1,s1,1.027),
                      side_point(h1,s1,.294),side_point(h0,s0,.294)]
            if side<0:vertices.reverse()
            mesh.surface(vertices,shade(offset))
        # A shadowed pocket mouth surrounded by the original steel fork housing.
        l,r=sorted((side*(half-.022),side*(half+.049)))
        _front_folds(mesh,l,r,[(.459,1.141),(.555,1.141)],[((28,31,29),0)])
        for h in (.449,.562):
            _front_folds(mesh,l-.007,r+.007,[(h,1.142),(h+.012,1.143)],[((92,98,94),0)])
        _face_bolt(mesh,side*(half-.024),lid-.077,1.315,.009)


def _enclosure(mesh, variant):
    post, panels=IRON, "metal" if variant%2 else "bevelsiding"
    half=1.33
    for u in (-half,half):
        for d in (.07,1.72):
            mesh.block(u-.042,u+.042,0,1.70,d-.038,d+.038,post)
        mesh.block(u-.03,u+.03,.073,1.59,.09,1.69,panels)
        for h in (.17,1.41):
            mesh.block(u-.04,u+.04,h,h+.054,.09,1.70,post)
    for l,r in ((-1.286,-.017),(.017,1.286)):
        mesh.block(l,r,.085,1.57,1.688,1.74,panels)
        for h in (.09,1.50):
            mesh.block(l,r,h,h+.061,1.678,1.751,post)
    for u in (-1.27,1.27):
        for h in (.29,1.34):
            mesh.block(u-.062,u+.062,h,h+.075,1.735,1.781,STEEL)
    mesh.block(-.105,.105,.81,.863,1.744,1.80,STEEL)
    mesh.block(-half,half,.082,1.58,.022,.052,panels)


def _pallet(mesh, stacked):
    for h in ((0.,.149) if stacked else (0.,)):
        for u in (-.415,0.,.415):
            mesh.block(u-.046,u+.046,h+.025,h+.123,.026,.827,BOARD)
            mesh.block(u-.065,u+.065,h,h+.025,.018,.844,BOARD)
        for i in range(6):
            d=.019+i*.143
            mesh.block(-.49,.49,h+.12,h+.149,d,d+.107,BOARD)


def _cardboard(mesh, variant):
    _pallet(mesh,False)
    count=2+variant%2
    for i in range(count):
        h=.149+i*.107
        l=-.386+(i%2)*.06
        mesh.block(l,l+.715,h,h+.096,.092+i*.016,.749-i*.014,CARDBOARD)
        mesh.block(l+.043,l+.654,h+.016,h+.04,.747-i*.014,.754-i*.014,STRAP)
    for u in (-.247,.199):
        mesh.block(u,u+.025,.152,.146+count*.107,.747,.762,STRAP)
        mesh.block(u,u+.025,.137+count*.107,.153+count*.107,.105,.752,STRAP)


def _loading_door(mesh, half, height, paired):
    inset=.035
    leaf=((101,110,105),0) if paired else ((137,144,138),0)
    mesh.block(-half,half,.14,height,inset,.07,leaf)
    for u in (-half,half):
        mesh.block(u-.075,u+.075,.126,height+.17,.027,.133,STEEL)
    if paired:
        mesh.block(-.014,.014,.17,height,.071,.082,IRON)
        for u in (-half+.12,half-.12):
            for h in (.37,height-.25):
                mesh.block(u-.10,u+.10,h,h+.09,.069,.105,IRON)
        for u in (-.11,.11):mesh.block(u-.027,u+.027,1.04,1.17,.074,.139,IRON)
    else:
        for j in range(1,math.floor((height-.14)/.145)):
            h=.14+j*.145
            mesh.block(-half,half,h,h+.019,.066,.092,STEEL)
    mesh.block(-half-.14,half+.14,height-.035,height+.17,.025,.189,STEEL)


def _bumpers(mesh, width, height):
    for u in (-width/2,width/2) if width else (0.,):
        mesh.block(u-.098,u+.098,height,height+.30,.025,.15,"worniron")
        for h in (height+.024,height+.11,height+.196):
            mesh.block(u-.081,u+.081,h,h+.072,.144,.229,RUBBER)


def _wall_pack(mesh, height, variant):
    shell=STEEL if variant%2 else ((92,87,73),0)
    mesh.block(-.168,.168,height,height+.185,.022,.108,shell)
    mesh.block(-.156,.156,height+.089,height+.181,.10,.213,shell)
    mesh.block(-.141,.141,height+.023,height+.089,.106,.208,((209,195,158),8))
    mesh.block(-.14,.14,height+.01,height+.028,.101,.211,shell)


def _conduit(mesh, low, high):
    for h in (low+.11,(low+high)*.5,high-.14):
        mesh.block(-.031,.031,h,h+.032,.023,.071,IRON)
    mesh.block(-.013,.013,low,high,.039,.064,STEEL)
    mesh.block(-.10,.10,low-.18,low+.073,.031,.131,STEEL)
    mesh.block(-.076,.076,low-.153,low+.052,.129,.146,((113,122,114),0))
    mesh.block(-.031,.031,high-.045,high+.066,.028,.082,STEEL)


def _number(mesh, value):
    step=.025
    start=-len(value)*step*2
    width=len(value)*step*4
    mesh.block(-width/2-.022,width/2+.022,1.49,1.658,.028,.067,IRON)
    for i,letter in enumerate(value):
        for row,line in enumerate(DIGITS[letter]):
            for col,on in enumerate(line):
                if on=="1":
                    u=start+(4*i+col+.5)*step
                    h=1.518+(4-row)*step
                    mesh.surface([(u,h,.07),(u,h+step,.07),(u+step,h+step,.07),(u+step,h,.07)],
                                 ((224,219,197),0))


def _rail(mesh, start, end, depth, rise0, rise1):
    n=max(1,math.ceil((end-start)/.65))
    for i in range(n+1):
        u=start+(end-start)*i/n
        h=rise0+(rise1-rise0)*i/n
        mesh.block(u-.021,u+.021,h,h+.955,depth-.022,depth+.022,IRON)
    for h in (.49,.94):
        mesh.surface([(start,rise0+h,depth-.019),(start,rise0+h+.044,depth-.019),
                      (end,rise1+h+.044,depth-.019),(end,rise1+h,depth-.019)],IRON)
        mesh.surface([(end,rise1+h,depth+.019),(end,rise1+h+.044,depth+.019),
                      (start,rise0+h+.044,depth+.019),(start,rise0+h,depth+.019)],IRON)
        mesh.surface([(start,rise0+h+.044,depth-.019),(start,rise0+h+.044,depth+.019),
                      (end,rise1+h+.044,depth+.019),(end,rise1+h+.044,depth-.019)],IRON)


def _stairs(mesh, rise, run, escape):
    left=-.58
    mesh.block(left,left+1.16,rise-.108,rise,.077,1.064,"metal")
    _rail(mesh,left,left+1.16,1.036,rise,rise)
    if escape:
        # An upper fire escape, with its drop ladder stowed above the yard.
        for u in (-.38,.38):
            mesh.block(u-.026,u+.026,rise-.72,rise+.76,1.055,1.124,IRON)
        for i in range(7):
            h=rise-.70+i*.235
            mesh.block(-.392,.392,h,h+.036,1.071,1.123,IRON)
        for u in (-.49,.49):
            mesh.surface([(u,rise-.07,1.012),(u,rise-.11,1.012),(u,rise-.72,.087),(u,rise-.63,.087)],IRON)
            mesh.surface([(u,rise-.63,.087),(u,rise-.72,.087),(u,rise-.11,1.012),(u,rise-.07,1.012)],IRON)
        with _close_up(mesh):
            _landing_detail(mesh,rise,escape)
        return
    n=math.ceil(rise/.179)
    for i in range(n):
        u=.58+i*run/n
        h=rise*(1-i/n)
        mesh.block(u,u+run/n,h-.085,h,.09,1.035,"metal")
        for depth in (.10,.98):
            mesh.block(u,u+run/n,h-.18,h-.076,depth,depth+.06,IRON)
    for depth in (.096,1.036):
        _rail(mesh,.58,.58+run,depth,rise,0.)
    for u in (-.48,.48):
        mesh.block(u-.043,u+.043,0,rise-.07,.958,1.038,IRON)
    with _close_up(mesh):
        _landing_detail(mesh,rise,escape)
        for i in range(n):
            u=.58+i*run/n
            h=rise*(1-i/n)
            _tread_detail(mesh,u,u+run/n,h)


def _landing_detail(mesh, rise, escape):
    # Discrete bars read as a steel deck in a close-up. The previously full
    # deck stays as the walking surface, including under the sketched slots.
    dark=((51,57,54),0)
    grate=((82,88,83),0)
    mesh.surface([(-.532,rise+.002,1.008),(-.532,rise+.002,.133),
                  (.532,rise+.002,.133),(.532,rise+.002,1.008)],dark)
    for i in range(17):
        u=-.516+i*.064
        mesh.block(u,u+.018,rise+.003,rise+.014,.15,.995,grate)
    if escape:
        _front_folds(mesh,-.578,.578,[(rise-.092,1.066),(rise-.081,1.077),
                     (rise-.033,1.077),(rise-.021,1.067),(rise+.017,1.067)],
                     [IRON,STEEL,grate,IRON])
        for u in (-.46,.46):
            _face_bolt(mesh,u,rise-.057,1.078,.011)
        for u in (-.49,.49):
            _knee_brace(mesh,u,rise)
        for h in (rise-.445,rise+.25,rise+.63):
            for u in (-.38,.38):
                mesh.block(u-.036,u+.036,h,h+.036,1.049,1.111,grate)
    else:
        _front_folds(mesh,-.578,.578,[(rise+.001,1.064),(rise+.010,1.064),
                     (rise+.017,1.046)],[IRON,grate])


def _knee_brace(mesh, u, rise):
    h0,d0=rise-.664,.106
    h1,d1=rise-.100,.990
    length=math.hypot(h1-h0,d1-d0)
    dh,dd=-(d1-d0)/length*.024,(h1-h0)/length*.024
    outline=[(h0-dh,d0-dd),(h1-dh,d1-dd),(h1+dh,d1+dd),(h0+dh,d0+dd)]
    left=[(u-.017,h,d) for h,d in outline]
    right=[(u+.017,h,d) for h,d in outline]
    mesh.surface(left,STEEL)
    mesh.surface(list(reversed(right)),STEEL)
    for i in range(4):
        j=(i+1)%4
        mesh.surface([left[j],left[i],right[i],right[j]],IRON)
    mesh.block(u-.049,u+.049,rise-.711,rise-.534,.063,.102,"worniron")
    for h in (rise-.688,rise-.562):
        _face_bolt(mesh,u,h,.103,.012)


def _tread_detail(mesh, left, right, h):
    # A dark tread insert and thin return on the exposed edge. Keeping these
    # within the existing 85 mm tread and rail envelope leaves the steps intact.
    edge=((81,87,81),0)
    dark=((60,65,60),0)
    start=right-.036
    mesh.surface([(start,h+.004,.977),(start,h+.004,.142),
                  (right-.006,h+.004,.142),(right-.006,h+.004,.977)],dark)
    mesh.surface([(right+.002,h-.079,1.018),(right+.002,h-.018,1.018),
                  (right+.002,h-.018,.104),(right+.002,h-.079,.104)],IRON)
    mesh.surface([(right+.003,h-.035,1.01),(right+.003,h-.019,1.01),
                  (right+.003,h-.019,.112),(right+.003,h-.035,.112)],edge)


GROUND_PARTS = {
    "trash cart": (.32,.69), "recycling cart": (.32,.69),
    "compact dumpster": (.83,1.36), "front-load dumpster": (1.05,1.36),
    "wood enclosure and gates": (1.39,1.81), "metal enclosure and gates": (1.39,1.81),
    "pallet stack": (.51,.87), "bundled cardboard": (.51,.87),
}


class ServiceYard:
    def __init__(self, play, road_surface, traffic, walks, water, buildings, barriers, occupied,
                 entries, hardstand, ground, group, face, flat, parts, parking):
        self.play,self.roads,self.walks,self.water=play,road_surface,walks,water
        stalls=[]
        for stall in (parking or {}).get("stalls",()):
            angle=math.radians(stall["yaw"])
            x,z=stall["x"],stall["z"]
            w,l=stall["width"]/2,stall["length"]/2
            w += .28
            l += .28
            s,c=math.sin(angle),math.cos(angle)
            stalls.append(Polygon([(x+u*c+v*s,z-u*s+v*c) for u,v in ((-w,-l),(w,-l),(w,l),(-w,l))]))
        self.traffic=unary_union([road_surface,traffic,*stalls])
        self.walls=STRtree([row[2] for row in buildings])
        self.barriers=barriers
        self.existing=STRtree([*occupied,*entries])
        self.owned=[]
        self.hardstand,self.ground=hardstand,ground
        self.group,self.face,self.flat,self.parts=group,face,flat,parts
        self.rows=[]

    def clear(self, outline, *, roof=False, paint=False):
        if not self.play.covers(outline) or self.water.intersects(outline):
            return False
        if len(self.walls.query(outline,predicate="intersects")):
            return False
        if len(self.barriers.query(outline,predicate="dwithin",distance=.18)):
            return False
        if (not paint and outline.intersects(self.traffic)) or (not roof and outline.intersects(self.walks)):
            return False
        return not len(self.existing.query(outline,predicate="intersects")) and all(
            shape.disjoint(outline) for shape in self.owned)

    def emit(self, name, key, road, wall, u, near, half, depth, source, draw, *,
             height=0., roof=False, collide=False, floor=False, anchor=None, ground_offset=0., run=0.):
        outline=wall.rect(u-half,u+half+run,max(.012,near-.025),near+depth+.025)
        if not self.clear(outline,roof=roof):
            return None
        center=wall.at(u,near)
        y=self.ground.height(*(anchor or center))+ground_offset
        if floor:
            heights=[self.ground.height(x,z) for x,z in list(outline.exterior.coords)[:-1]]
            if max(heights)-min(heights)>(.085 if name.endswith("gates") else .055):
                return None
            y=max(heights)+(.146 if self.hardstand.covers(outline) else .116)
        def emit_face(mesh, vertices, uv, tint, material, triangles):
            self.face(mesh,[(x,y+h,z) for x,h,z in vertices],uv,tint,material,triangles)
        mesh=Elevation((center,wall.at(u+1,near)),self.group,emit_face)
        mesh.detail_layer="Service alleys"
        mesh.collision=collide
        mesh.closed_blocks=True
        draw(mesh)
        self.owned.append(outline)
        if collide and not roof:self.parts.append(outline)
        row=dict(part=name,feature=key,serviceWay=road,source=source,x=round(center[0],3),
                 y=round(y+height,3),z=round(center[1],3),yaw=round(math.degrees(math.atan2(wall.dz,-wall.dx))%360,2),
                 footprint=[[round(x,3),round(z,3)] for x,z in list(outline.exterior.coords)[:-1]])
        self.rows.append(row)
        return row

    def ground_part(self, kind, key, road, wall, u, near, source, variant):
        half,depth=GROUND_PARTS[kind]
        if kind.endswith("cart"):
            draw=lambda mesh: _cart(mesh,kind=="recycling cart",variant)
        elif kind.endswith("dumpster"):
            draw=lambda mesh: _dumpster(mesh,kind=="front-load dumpster",variant)
        elif kind.endswith("gates"):
            def draw(mesh):
                mesh.block(-1.39,1.39,-.105,.014,.012,1.80,"castconcrete")
                _enclosure(mesh,kind.startswith("metal"))
                _dumpster(mesh,False,variant)
        elif kind=="pallet stack":
            draw=lambda mesh: _pallet(mesh,variant%2==0)
        else:
            draw=lambda mesh: _cardboard(mesh,variant)
        return self.emit(kind,key,road,wall,u,near,half,depth,source,draw,collide=True,floor=True)

    def patch(self, road, tags, line, width):
        if line.length<12 or tags.get("surface","asphalt") not in ("asphalt","paved","concrete","concrete:plates"):
            return
        for i,fraction in enumerate((.31,.67)):
            p=line.interpolate(fraction,normalized=True)
            off=line.project(p)
            a,b=(line.interpolate(off-.5).coords[0],line.interpolate(off+.5).coords[0])
            if math.dist(a,b)<.2:
                continue
            wall=Wall.of(a,b)
            edge=min(.98,width*.29)
            points=[(-1.20,-edge*.73),(-.84,-edge),(.61,-edge*.85),(1.15,-edge*.38),
                    (.96,edge*.65),(.22,edge),(-.97,edge*.77)]
            poly=Polygon([wall.at(u+.5,d) for u,d in points])
            if not self.roads.covers(poly.buffer(.12)) or not self.clear(poly,paint=True):
                continue
            mode=5 if concrete_road(tags) else 4
            tint=((163,161,153) if mode==5 else (70,76,78)) if i==0 else (
                  (170,165,155) if mode==5 else (77,81,82))
            for cell in self.ground.patches(poly):
                if cell.geom_type=="Polygon":
                    self.flat("Alley pavement patches",cell,-.019,tint,mode,False,False)
            self.rows.append(dict(part="alley pavement patch",feature=road,serviceWay=road,
                                  source="surface finish on mapped at-grade alley",x=round(p.x,3),
                                  y=round(self.ground.height(p.x,p.y)-.019,3),z=round(p.y,3),
                                  yaw=round(math.degrees(math.atan2(wall.dx,wall.dz))%360,2)))


def _entrances(node_tags, nodes, buildings, yard):
    owned={}
    for key,tags in node_tags.items():
        if key not in nodes or not (tags.get("entrance") not in (None,"no") or tags.get("door") not in (None,"no")
                                   or tags.get("emergency")=="fire_escape"):
            continue
        if tags.get("location")=="underground" or tags.get("indoor")=="yes":
            continue
        point=Point(nodes[key])
        options=sorted((buildings[i][2].boundary.distance(point),i)
                       for i in yard.walls.query(point,predicate="dwithin",distance=.45))
        try:level=float(tags.get("level","0") or "0")
        except ValueError:level=0.
        if level<=0:
            yield point.buffer(.9),None,None
        if not options or options[0][0]>.43 or (len(options)>1 and options[1][0]<options[0][0]+.16):
            continue
        i=options[0][1]
        if level<=0 and tags.get("entrance") not in ("no","emergency"):
            ring=list(orient(buildings[i][2],1.).exterior.coords)
            edge=min((LineString([a,b]) for a,b in zip(ring,ring[1:]) if math.dist(a,b)>.1),
                     key=lambda segment:segment.distance(point),default=None)
            if edge is not None and edge.distance(point)<=.43:
                wall=Wall.of(*edge.coords)
                u=wall.along(point)
                wide=tags.get("entrance") in ("garage","loading") or tags.get("door") in ("garage","overhead","roll-up")
                width,reach=(1.53,2.60) if wide else (.76,1.85)
                yield wall.rect(u-width,u+width,.013,reach),None,None
        owned.setdefault(i,[]).append((key,tags,point,level))
    for i,doors in owned.items():
        yield None,i,doors


def _context_choices(poly, services, index, yard, preferred, explicit):
    ring=list(orient(poly,1.).exterior.coords)
    for a,b in zip(ring,ring[1:]):
        if math.dist(a,b)<3.8:
            continue
        wall=Wall.of(a,b)
        edge=LineString([a,b])
        verified=bool(preferred and LineString(preferred).distance(edge.centroid)<.10)
        door_positions=[wall.along(point) for _,_,point,_ in explicit
                        if edge.distance(point)<.40 and .28<wall.along(point)<wall.length-.28]
        for u in (*door_positions,wall.length*.5,wall.length*.32,wall.length*.68):
            here=Point(wall.at(u))
            for i in index.query(here,predicate="dwithin",distance=16):
                key,tags,line,width,_=services[i]
                toward=line.interpolate(line.project(here))
                gap=here.distance(toward)
                if not .65<gap<16 or (toward.x-here.x)*wall.dz-(toward.y-here.y)*wall.dx<.72*gap:
                    continue
                approach=LineString([wall.at(u,.27),toward.coords[0]])
                if len(yard.walls.query(approach,predicate="intersects")) or yard.water.intersects(approach):
                    continue
                if len(yard.barriers.query(approach,predicate="dwithin",distance=.20)):
                    continue
                if abs(yard.ground.height(*here.coords[0])-yard.ground.height(*toward.coords[0]))>.16*gap:
                    continue
                rank=(not verified,not bool(door_positions),tags.get("service")!="alley",
                      max(0.,2.7-(gap-width*.5)),gap,abs(u-wall.length*.5),str(key))
                yield rank,wall,u,key,line,toward,width


def bake(road_query, buildings, node_tags, nodes, architecture, play, road_surface, furniture,
         walks, hardstand, water, barriers, occupied, entry_pads, parking, ground, group, face, flat, nav):
    """Produce baked mesh rows plus the feature, source and pose of each part."""
    services=[row for row in road_query if row[1].get("highway")=="service" and surface_level(row[1])
              and row[1].get("service","") not in EXCLUDED_ROAD and row[1].get("access")!="no"
              and row[1].get("motor_vehicle",row[1].get("vehicle")) not in MOTOR_ACCESS]
    if not services:
        return []
    yard=ServiceYard(play,road_surface,furniture.protected,walks,water,buildings,barriers,
                    [*furniture.occupied,*occupied],entry_pads,hardstand,ground,group,face,flat,nav,parking)
    doors={}
    entry_keep=[]
    for outline,i,parts in _entrances(node_tags,nodes,buildings,yard):
        if outline is not None:entry_keep.append(outline)
        else:doors[i]=parts
    yard.existing=STRtree([*yard.existing.geometries,*entry_keep])
    index=STRtree([row[2] for row in services])
    plans=[]
    for i,(key,tags,poly) in enumerate(buildings):
        if poly.geom_type!="Polygon" or not index.query(poly,predicate="dwithin",distance=14).size:
            continue
        record=architecture.get(key,{})
        uses={tags.get("building:use"),tags.get("building"),record.get("resolvedUse")}
        warehouse=bool(uses & WAREHOUSE)
        explicit=[part for part in doors.get(i,()) if part[1].get("entrance") in ("service","loading","emergency")
                  or part[1].get("emergency")=="fire_escape"]
        preferred=record.get("serviceFrontage")
        business=bool(uses & COMMERCIAL) or tags.get("shop") not in (None,"no") or bool(preferred)
        if not business and not explicit:
            continue
        if record.get("landmark") or tags.get("historic") or record.get("conservedElevation"):
            continue
        choices=sorted(_context_choices(poly,services,index,yard,preferred,explicit),key=lambda row:row[0])
        if not choices:
            continue
        if preferred and record.get("loadingBays"):
            _,wall,_,_,service_line,_,_=choices[0]
            if LineString(preferred).distance(Point(wall.at(wall.length*.5)))<.10:
                n=record["loadingBays"]
                half=min(1.95,wall.length/n*.39)+.23
                for bay in range(n):
                    u=(bay+.5)*wall.length/n
                    here=Point(wall.at(u))
                    toward=service_line.interpolate(service_line.project(here))
                    if here.distance(toward)>.35:
                        yard.owned.append(_approach(wall,u,half,toward,.34))
        plans.append((choices,str(key),tags,poly,record,explicit,business,warehouse))
    _mapped_refuse(yard,services,index,node_tags,nodes)
    for choices,key,tags,poly,record,explicit,business,warehouse in plans:
        style=seed(key)
        why="service fittings inferred from building use and unobstructed mapped service approach"
        if explicit and not business:
            why="mapped service entrance and unobstructed mapped service approach; fittings inferred"
        tried=set()
        for _,wall,u,road,_,toward,width in choices:
            if wall in tried:
                continue
            tried.add(wall)
            before=len(yard.rows)
            _dress_wall(yard,key,road,wall,u,toward,width,tags,warehouse,record,explicit,style,why,poly.centroid.coords[0])
            if business or any(Point(wall.at(u)).distance(door[2])<4. for door in explicit):
                _dress_yard(yard,key,road,wall,u,poly.area,business,style,why)
            if len(yard.rows)>before or len(tried)>=3:
                break
    for road,tags,line,width,_ in services:
        if tags.get("service")=="alley":
            yard.patch(road,tags,line,width)
    furniture.occupied.extend(yard.owned)
    return yard.rows


def _mapped_refuse(yard, services, index, node_tags, nodes):
    for key,tags in node_tags.items():
        if key not in nodes or not surface_level(tags):
            continue
        if tags.get("amenity")!="waste_disposal" or tags.get("waste_disposal") not in ("dumpster","container"):
            continue
        position=Point(nodes[key])
        candidates=[]
        for i in index.query(position,predicate="dwithin",distance=10):
            road,_,line,_,_=services[i]
            target=line.interpolate(line.project(position))
            if position.distance(target)<.25:
                continue
            candidates.append((position.distance(target),str(road),target))
        if not candidates:
            continue
        _,road,target=min(candidates,key=lambda row:row[:2])
        nx,nz=target.x-position.x,target.y-position.y
        scale=math.hypot(nx,nz)
        nx,nz=nx/scale,nz/scale
        start=(position.x-nx*.94,position.y-nz*.94)
        wall=Wall(start,-nz,nx,2.)
        kind="front-load dumpster" if tags.get("waste_disposal")=="dumpster" else "compact dumpster"
        yard.ground_part(kind,"node/"+str(key),road,wall,0.,.29,
                         "mapped waste disposal point; bin dimensions inferred",seed(key))


def _dress_yard(yard, key, road, wall, u, area, business, style, why):
    # Work to the sides of the approach so the vehicle aisle and the door are usable.
    for kind in (("trash cart","recycling cart") if not business or area<130 else (
        ("metal enclosure and gates" if style%2 else "wood enclosure and gates"),
        ("front-load dumpster" if area>360 else "compact dumpster"),"trash cart","recycling cart")):
        half,_=GROUND_PARTS[kind]
        positions=[u+side*offset for offset in (2.45,3.2,4.2,5.6,6.7) for side in (-1,1)]
        placed=None
        for pos in positions:
            if not half+.23<pos<wall.length-half-.23:
                continue
            for d in (.41,1.32):
                placed=yard.ground_part(kind,key,road,wall,pos,d,why,style)
                if placed:break
            if placed:break
        if placed and kind.endswith(("dumpster","gates")):
            break
    if business:
        for kind in ("bundled cardboard","pallet stack"):
            for pos in (u+2.05,u-2.05,u+4.85,u-4.85,u+6.9,u-6.9):
                if .78<pos<wall.length-.78 and yard.ground_part(kind,key,road,wall,pos,.29,why,style):
                    break


def _approach(wall, u, half, toward, near):
    return Polygon([wall.at(u-half,near),wall.at(u+half,near),
                    (toward.x+half*wall.dx,toward.y+half*wall.dz),
                    (toward.x-half*wall.dx,toward.y-half*wall.dz)])


def _dress_wall(yard, key, road, wall, u, toward, width, tags, warehouse, record, explicit, style, why, building_center):
    height=record.get("heightMetres",3.65)
    preferred=record.get("serviceFrontage")
    observed=record.get("faceFinishes",())
    line=LineString([wall.start,wall.at(wall.length)])
    if any(line.distance(LineString(row["edge"]).centroid)<.14 for row in observed):
        return
    same=[(ident,data,pt,level) for ident,data,pt,level in explicit
          if line.distance(pt)<.40 and .28<wall.along(pt)<wall.length-.28]
    hook=min(same,key=lambda item:abs(u-wall.along(item[2])),default=None)
    plan=record.get("elevationPlan",{})
    primary=record.get("primaryFrontage") or plan.get("primary")
    mapped_bay=bool(preferred and line.distance(LineString(preferred).centroid)<.13 and record.get("loadingBays"))
    if primary and not (hook or mapped_bay) and line.distance(LineString(primary).centroid)<.13:
        return
    if hook is not None:
        ident,door,point,level=hook
        at=wall.along(point)
        value=(door.get("ref") or door.get("addr:housenumber") or tags.get("addr:housenumber") or "").upper()
        if re.fullmatch(r"[0-9]{1,4}[A-D]?",value) and level==0:
            half=.05*len(value)+.023
            for side in (-1,1):
                pos=at+side*(1.05+half)
                if half<pos<wall.length-half and yard.emit("service door number",key,road,wall,pos,.022,half,.075,
                    "mapped service door "+str(ident)+" and recorded number",lambda mesh:_number(mesh,value),height=1.56):
                    break
        pitch=plan.get("floorPitchM",3.05) or 3.05
        if .75<=level<=2 and 2.6<=pitch<=4.05 and height>level*pitch+1.07:
            escape=door.get("emergency")=="fire_escape" or door.get("entrance")=="emergency"
            _upper_access(yard,key,road,wall,at,ident,building_center,level*pitch,escape)
    bay=mapped_bay
    door_top=2.79
    dock_width=None
    if bay:
        n=record["loadingBays"]
        at=min(((i+.5)*wall.length/n for i in range(n)),key=lambda step:abs(u-step))
        dock_width=2*min(1.95,wall.length/n*.39)
        door_top=min(4.45,height-.45)
        # The stock dock includes its own platform. Put bumpers on the wall
        # only when its wall meets the yard rather than covering that platform.
        if record.get("servicePlatform"):dock_width=None
    elif warehouse and not hook and wall.length>=5.2 and height>=3.55:
        gap=Point(wall.at(u)).distance(toward)
        extent=1.59 if width>=3.1 else 1.23
        if extent+.42<u<wall.length-extent-.42 and width>=2.5 and gap>=width/2+2.5:
            # Straight receiving sweep, aside from the road it connects to.
            sweep=_approach(wall,u,extent,toward,.29)
            outside_road=sweep.difference(yard.roads.buffer(.12))
            if (not len(yard.walls.query(sweep,predicate="intersects")) and sweep.disjoint(yard.walks)
                    and outside_road.disjoint(yard.traffic)
                    and not len(yard.existing.query(sweep,predicate="intersects"))
                    and all(sweep.disjoint(outline) for outline in yard.owned)
                    and not len(yard.barriers.query(sweep,predicate="dwithin",distance=.18)) and sweep.disjoint(yard.water)):
                paired=width<3.1 or style%3==0
                def draw(mesh):
                    _loading_door(mesh,extent,door_top,paired)
                    _bumpers(mesh,(extent+.24)*2,.25)
                row=yard.emit("paired loading door" if paired else "roll-up loading door",key,road,
                              wall,u,.019,extent+.36,.24,why,draw,height=1.45)
                if row:
                    row["fittings"]=["rubber dock bumpers"]
                    yard.owned.append(sweep)
    if dock_width is not None:
        for side in (-1,1):
            pos=at+side*(dock_width/2+.24)
            if .21<pos<wall.length-.21:
                yard.emit("dock bumper",key,road,wall,pos,.022,.12,.24,
                          "beside existing service bay; hardware inferred",
                          lambda mesh:_bumpers(mesh,0.,.32),height=.49)
    if .95<u<wall.length-.95 and height>=3.15:
        h=min(height-.35,max(2.27,door_top+.25 if bay else 2.57))
        for pos in (u+.57,u-.57,u+1.03,u-1.03,u+2.28,u-2.28):
            if .30<pos<wall.length-.30 and yard.emit("wall-pack light",key,road,wall,pos,.022,.183,.22,why,
                lambda mesh:_wall_pack(mesh,h,style),height=h,roof=True):
                break
    for pos in (u-1.64,u+1.64,u-2.18,u+2.18):
        if .21<pos<wall.length-.21 and height>2.75 and yard.emit("surface conduit",key,road,wall,pos,.023,.113,.146,why,
            lambda mesh:_conduit(mesh,.53,2.52),height=1.26):
            break


def _upper_access(yard, key, road, wall, at, ident, building_center, storey_y, escape):
    threshold=yard.ground.height(*building_center)+storey_y
    ground=yard.ground.height(*wall.at(at,.60))
    difference=threshold-ground
    if at<=.75 or difference<1.7 or difference>6.2:
        return
    near=.022
    run=0.
    if escape:
        # No drop ladder, hard edge or structural member can enter the foot envelope.
        underneath=[yard.ground.height(*wall.at(at+side,depth))
                    for side in (-.63,.63) for depth in (.05,1.2)]
        if threshold-max(underneath)-.74<2.20:
            return
        anchor=wall.at(at,.60)
        offset=0.
    else:
        run=math.ceil(difference/.179)*.246
        anchor=wall.at(at+run-.10,.60)
        foot=yard.ground.height(*anchor)
        if abs(foot-ground)>.21:
            return
        difference=threshold-foot-.12
        offset=.12
    if at+.67+run>=wall.length:
        return
    kind="metal fire escape" if escape else "metal rear stairs"
    def draw(mesh):
        _stairs(mesh,difference,run,escape)
        # The mapped upper opening is represented at its own landing datum.
        # The static shell stays intact as with other closed district entries.
        mesh.collision=False
        mesh.block(-.46,.46,difference,difference+1.93,.005,.052,STEEL)
        mesh.block(-.498,-.452,difference-.018,difference+1.98,.012,.073,IRON)
        mesh.block(.452,.498,difference-.018,difference+1.98,.012,.073,IRON)
        mesh.block(-.498,.498,difference+1.927,difference+1.977,.012,.073,IRON)
        mesh.block(.284,.355,difference+.87,difference+.922,.045,.086,"worniron")
    yard.emit(kind,key,road,wall,at,near,.63,1.17,
              "mapped upper service/egress door "+str(ident)+"; steel assembly inferred",
              draw,collide=True,roof=escape,run=run,height=difference,anchor=anchor,ground_offset=offset)
