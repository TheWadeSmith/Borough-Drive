"""Original East Coast commercial furniture built from local metric materials."""

from town_commercial_mesh import Mesh

IRON = "worniron"
WOOD = "weathertrim"
STONE = "castconcrete"
INK = ((56,60,58),0)
RUBBER = ((57,53,48),0)
PAPER = ((225,219,195),0)
SAFETY = ((203,155,47),0)
RED = ((144,58,44),0)
GREEN = ((96,115,71),0)
LEAF = ((78,107,58),0)
LENS = ((221,208,167),8)
BLUE = ((49,93,146),0)


def planter(m, hanging=False):
    stem = .21 if hanging else .36
    m.round(0,0,0,stem*.75,stem,.28 if hanging else .36,"buffbrick" if not hanging else "umberenamel")
    top = .28 if hanging else .36
    m.round(0,top,0,stem,stem,.045,IRON)
    m.round(0,top+.045,0,stem*.88,stem*.48,.24,LEAF)
    for x,z,h in ((-.13,0,.23),(.12,.07,.29),(0,-.13,.28)):
        m.round(x,top+.04,z,stem*.47,stem*.19,h,GREEN,6)
    if hanging:
        for x,z in ((-.16,0),(.15,.08),(0,-.16)):
            m.beam((x,top,z),(0,.69,0),.017,IRON)
        m.beam((0,.69,-.37),(0,.69,.02),.027,IRON)


def a_board(m):
    for x in (-.24,.24):
        for z in (-.22,.22):
            m.beam((x,.02,z),(x,.92,0),.048,IRON)
    for sign in (-1,1):
        m.polygon([(-.245,.16,sign*.19),(.245,.16,sign*.19),(.245,.85,sign*.019),
                   (-.245,.85,sign*.019)][::sign],INK)
        for y in (.39,.51,.66):
            d = sign*(.22*(.92-y)/.90+.006)
            m.block(0,y,d,.28,.014,.010,PAPER)


def lectern(m):
    m.block(0,0,0,.43,.10,.36,STONE)
    m.block(0,.10,0,.32,.89,.24,WOOD)
    m.polygon([(-.24,.99,-.19),(-.24,1.10,.21),(.24,1.10,.21),(.24,.99,-.19)],IRON)


def pickup(m):
    m.block(0,0,0,.68,.83,.34,WOOD)
    m.block(0,.83,0,.72,.055,.39,STONE)
    m.block(0,.46,.179,.40,.18,.018,BLUE)
    for x in (-.21,-.08,.05):
        m.block(x,.885,.01,.105,.17,.105,PAPER)


def blade(m, palette):
    m.block(0,.58,-.46,.11,.27,.065,IRON)
    m.beam((0,.84,-.46),(0,.84,.27),.035,IRON)
    m.beam((0,.59,-.46),(0,.84,.05),.026,IRON)
    for z in (-.14,.20):
        m.beam((0,.62,z),(0,.84,z),.017,IRON)
    m.block(0,.20,.03,.062,.43,.58,IRON)
    for x in (-.038,.038):
        m.block(x,.23,.03,.014,.36,.52,palette)
        m.block(x*1.3,.40,.03,.010,.095,.15,PAPER)


def table(m, umbrella=False, square=False):
    if square:
        m.block(0,.72,0,.72,.055,.72,WOOD)
        for x in (-.28,.28):
            for z in (-.28,.28):
                m.block(x,.03,z,.047,.70,.047,IRON)
    else:
        m.round(0,.03,0,.26,.26,.055,IRON)
        m.round(0,.085,0,.045,.045,.635,IRON)
        m.round(0,.72,0,.39,.39,.055,WOOD,12)
    for sign in (-1,1):
        x = sign*.71
        m.block(x,.43,0,.39,.047,.41,WOOD)
        for dx in (-.15,.15):
            for z in (-.15,.15):
                m.block(x+dx,.03,z,.035,.41,.035,IRON)
        for z in (-.15,.15):
            m.block(x+sign*.17,.47,z,.030,.39,.031,IRON)
        for y in (.63,.765):
            m.block(x+sign*.17,y,0,.034,.071,.36,WOOD)
    if umbrella:
        m.round(0,.76,0,.027,.027,1.89,IRON)
        m.round(0,2.33,0,1.04,.045,.30,"canvaswine",10)
        m.round(0,2.31,0,1.04,1.04,.035,"canvaswine",10)


def rail(m):
    for x in (-.61,.61):
        m.block(x,0,0,.075,.96,.075,IRON)
        m.round(x,.96,0,.064,.056,.04,IRON)
    for y in (.20,.83):
        m.block(0,y,0,1.22,.046,.041,IRON)
    for x in (-.43,-.22,0,.22,.43):
        m.block(x,.23,0,.024,.60,.024,IRON)


def festoon(m):
    for x in (-1.15,1.15):
        m.round(x,0,0,.041,.037,2.96,IRON)
        m.round(x,0,0,.105,.105,.12,STONE)
    anchors = [(-1.15,2.94,0),(-.58,2.76,0),(0,2.70,0),(.58,2.76,0),(1.15,2.94,0)]
    for a,b in zip(anchors,anchors[1:]):
        m.beam(a,b,.015,IRON)
    for x,y,z in anchors[1:-1]:
        m.round(x,y-.11,z,.024,.017,.085,LENS,6)


def exhaust(m):
    m.block(0,0,-.07,.66,.56,.17,IRON)
    m.block(0,.09,.028,.56,.36,.045,WOOD)
    for y in (.15,.22,.29,.36):
        m.block(0,y,.060,.46,.023,.024,INK)
    m.block(0,.54,.015,.74,.085,.31,IRON)


def grease(m):
    m.block(0,0,0,.73,.70,.53,IRON)
    m.block(0,.70,0,.80,.072,.59,WOOD)
    m.block(0,.40,.275,.24,.12,.025,SAFETY)
    m.round(-.22,.77,0,.044,.044,.09,IRON)


def service_post(m, kind):
    if kind=="squeegee":
        m.block(0,0,0,.30,.56,.23,IRON)
        m.block(0,.49,.014,.27,.059,.17,INK)
        m.beam((-.06,.52,.04),(.06,.91,.06),.025,WOOD)
        m.block(.06,.89,.06,.175,.036,.037,BLUE)
    else:
        m.block(0,0,0,.57,.15,.53,STONE)
        m.block(0,.15,0,.37,.92,.29,BLUE if kind=="air" else RED)
        m.block(0,.87,.157,.29,.13,.030,INK)
        m.block(.045,.91,.178,.09,.035,.012,PAPER)
        points=[(.17,1,.13),(.28,.83,.17),(.27,.39,.17),(.19,.24,.15),(.09,.39,.16)]
        for a,b in zip(points,points[1:]):
            m.beam(a,b,.031,RUBBER)


def tire_rack(m):
    for x in (-.49,.49):
        for z in (-.20,.20):
            m.block(x,0,z,.048,1.18,.050,IRON)
    for height in (.13,.67):
        for z in (-.17,.17):
            m.block(0,height,z,1.03,.063,.048,IRON)
        for x in (-.31,0,.31):
            m.ring(x,height+.07,0,.106,.20,.105,RUBBER,10)


def bay_surround(m, width, height):
    half=width/2
    for x in (-half-.049,half+.049):
        m.block(x,.02,-.012,.090,height+.09,.102,IRON)
        m.block(x,.04,.050,.070,.43,.026,SAFETY)
    m.block(0,height+.085,-.006,width+.24,.12,.106,IRON)
    m.block(0,height+.071,.064,.47,.05,.09,LENS)


def _hardware(m, original, visual, *args):
    # Keep the .22 collision triangles verbatim. The importer's dedicated
    # collision batch omits a renderer; the new finish casts its own shadows.
    layer, collides = m.layer, m.collision
    try:
        if collides:
            m.layer="Commercial hardware collision"
            original(m,*args)
            m.layer=layer
            m.collision=False
        visual(m,*args)
    finally:
        m.layer, m.collision = layer, collides


def _price_board_collision(m, compact):
    span,height=(1.14,2.20) if compact else (1.75,3.33)
    m.block(0,0,0,.54,.19,.43,STONE)
    for sign in (-1,1):
        m.block(sign*span*.27,.19,0,.075,height-.19,.070,IRON)
    m.block(0,height-.84,0,span,.86,.18,IRON)
    for side in (-1,1):
        m.block(0,height-.28,side*.096,span*.89,.20,.025,BLUE)
        for y in (height-.72,height-.53):
            m.block(0,y,side*.096,span*.86,.13,.020,INK)
            # Separate grade patches and dash-shaped price placeholders, no asserted prices.
            m.block(-span*.25,y+.031,side*.11,span*.23,.065,.013,PAPER)
            for x in (-.10,.02,.14):
                m.block(span*x,y+.044,side*.111,span*.068,.021,.014,RED)


def _clipped_corners(x,y,width,height,cx,cy):
    a,b=x-width/2,x+width/2
    c,d=y-height/2,y+height/2
    return [(a+cx,c),(b-cx,c),(b,c+cy),(b,d-cy),(b-cx,d),(a+cx,d),(a,d-cy),(a,c+cy)]


def _ring(m, outer, inner, material):
    for i in range(len(outer)):
        j=(i+1)%len(outer)
        m.polygon([outer[i],outer[j],inner[j],inner[i]],material)


def _price_board_visual(m, compact):
    span,height=(1.14,2.20) if compact else (1.75,3.33)
    footing=span*.54+.23
    m.block(0,0,0,footing,.163,.43,STONE)
    m.block(0,.161,0,footing-.05,.029,.39,STONE)
    paint=((68,77,75),0)
    gasket=((45,50,48),0)
    blue=((63,99,133),0)
    digit=((140,67,52),0)
    for side in (-1,1):
        x=side*span*.27
        m.block(x,.19,0,.075,height-.80,.070,IRON)
        m.block(x,.19,0,.119,.055,.116,IRON)
        m.beam((x,.23,-.033),(x,.48,.020),.025,paint)
        m.block(x,height-.91,0,.119,.14,.091,IRON)

    y=height-.41
    outer=_clipped_corners(0,y,span,.86,.034,.034)
    rim=_clipped_corners(0,y,span-.022,.838,.026,.026)
    opening=_clipped_corners(0,y,span-.089,.778,.019,.019)
    for side in (1,-1):
        def profile(shape,depth):
            pts=[(x,h,side*depth) for x,h in shape]
            return pts[::side]
        a,b,c=profile(outer,.070),profile(rim,.090),profile(opening,.090)
        _ring(m,a,b,IRON)
        _ring(m,b,c,paint)
        cover=profile(opening,.071)
        _ring(m,c,cover,gasket)
        m.polygon(cover,gasket)
        m.block(0,height-.27,side*.079,span-.144,.177,.009,blue)
        for row in (height-.719,height-.507):
            m.block(0,row,side*.080,span-.166,.148,.012,INK)
            m.block(-span*.24,row+.023,side*.088,span*.24,.047,.006,PAPER)
            for col in (-.08,.04,.16):
                m.block(span*col,row+.012,side*.088,span*.064,.024,.006,digit)
        for x in (-span*.43,span*.43):
            for h in (height-.76,height-.13):
                m.block(x,h,side*.093,.016,.016,.006,IRON)
    back=[(x,y,-.070) for x,y in outer]
    front=[(x,y,.070) for x,y in outer]
    _ring(m,back,front,IRON)


def price_board(m, compact):
    _hardware(m,_price_board_collision,_price_board_visual,compact)


def inspection(m):
    m.block(0,0,0,.12,1.52,.12,IRON)
    m.block(0,1.44,0,.53,.34,.045,BLUE)
    m.block(0,1.51,.028,.38,.18,.015,PAPER)
    m.block(0,1.57,.040,.20,.020,.010,INK)


def _wheel_stop_collision(m):
    m.block(0,0,0,1.54,.093,.18,STONE)
    m.block(0,.092,0,.87,.014,.16,SAFETY)


def _wheel_stop_visual(m):
    def profile(width, depth, height, corner):
        return [(x,height,z) for x,z in _clipped_corners(0,0,width,depth,*corner)]
    base=profile(1.54,.18,0.,(.080,.026))
    edge=profile(1.54,.18,.036,(.080,.026))
    top=profile(1.44,.132,.093,(.080,.026))
    m.polygon(base,STONE)
    _ring(m,edge,base,STONE)
    _ring(m,top,edge,STONE)
    m.polygon(top[::-1],STONE)

    # Pigment stays nearly flush with the crest, around the two anchor pockets.
    paint=((178,136,49),0)
    for x in (-.28,.28):
        m.block(x,.093,0,.224,.002,.122,paint)
    for x in (-.476,.476):
        m.round(x,.093,0,.027,.027,.002,INK,10)
        m.round(x,.095,0,.012,.010,.007,IRON,8)


def wheel_stop(m):
    _hardware(m,_wheel_stop_collision,_wheel_stop_visual)


def access_sign(m):
    m.round(0,0,0,.028,.028,1.85,IRON)
    m.block(0,1.34,0,.29,.43,.035,BLUE)
    m.round(0,1.66,.022,.03,.03,.023,PAPER,8)
    m.beam((-.01,1.59,.037),(.035,1.51,.037),.023,PAPER)
    m.beam((.035,1.51,.037),(.090,1.51,.037),.016,PAPER)
    # A white ring made of short strokes on the plate's front.
    for a,b in (((-.062,1.56),(-.074,1.51)),((-.074,1.51),(-.045,1.465)),
                ((-.045,1.465),(.009,1.466)),((.009,1.466),(.04,1.505))):
        m.beam((*a,.037),(*b,.037),.014,PAPER)


def pay_station(m):
    m.block(0,0,0,.49,.13,.44,STONE)
    m.block(0,.13,0,.34,1.12,.29,IRON)
    m.block(0,.86,.159,.23,.23,.035,BLUE)
    m.block(0,.99,.182,.17,.065,.014,INK)
    m.block(0,.86,.180,.11,.024,.022,PAPER)


PARKING_LAMP_REACH = .82
PARKING_LAMP_FORWARD = (0.,1.)


def pole_light(m):
    # FixtureMeshes collects these four native groups into a single breakaway owner.
    # The head is centered at the one registered lens and fits the stock collider.
    base=((143,140,130),0)
    finish=((64,78,82),0)
    arm=((78,88,92),0)
    m.layer="Lamp posts"
    m.round(0,0,0,.111,.108,.44,base)
    m.round(0,.44,0,.074,.055,5.65,finish)
    m.layer="Lamp arms"
    m.beam((0,6.04,0),(0,6.04,PARKING_LAMP_REACH),.087,arm)
    m.layer="Lamp heads"
    m.block(0,5.94,PARKING_LAMP_REACH,.29,.115,.44,finish)
    m.layer="Lamp glass"
    for x in (-.060,.060):
        m.block(x,5.90,PARKING_LAMP_REACH,.104,.036,.34,LENS)


def island_shrubs(m):
    for x,z,h in ((-.35,0,.35),(.20,.18,.47),(.32,-.17,.32)):
        m.round(x,0,z,.27,.13,h,GREEN,7)


def emit(name, model, at, forward, height, group, face, *args, collision=False):
    model(Mesh(name,at,forward,height,group,face,collision),*args)
