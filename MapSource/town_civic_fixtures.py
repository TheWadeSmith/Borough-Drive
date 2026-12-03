"""Metric civic fixtures fitted by the existing street-object clearance pass."""
import math
import re

from shapely import get_coordinates
from shapely.geometry import LineString

STEEL = (62, 74, 74)
IRON = (49, 54, 54)
GALVANIZED = (132, 141, 137)
WOOD = (128, 92, 62)
STONE = (155, 149, 135)
BRICK = (126, 78, 63)
PALE = (193, 191, 174)
BLUE = (43, 74, 116)
GREEN = (83, 110, 89)

PARKING_SIGNS = {
    "R7-1": "NO PARKING",
    "R8-3": "NO PARKING",
    "R7-8": "RESERVED PARKING",
}
FITTINGS = frozenset(("fire hydrant", "blue collection box", "library return", "bike share",
    "noticeboard", "signal cabinet", "pad transformer", "telecom pedestal", "parking sign",
    "school flasher", "civic wayfinding", "cemetery gate", "bell tower"))


def sign_code(tags):
    """Use only mapped US signs, not a guessed sign from a parking restriction."""
    return re.fullmatch(r"US:([RS]\d+-\d+)", tags.get("traffic_sign", "").strip(), re.I)


def fixture_kind(tags):
    if tags.get("location") in ("underground", "underwater", "indoor", "roof", "rooftop") or tags.get("indoor") == "yes":
        return None
    if tags.get("level", "0") not in ("", "0") or tags.get("layer", "0") not in ("", "0"):
        return None
    if tags.get("building") not in (None, "no") or tags.get("support") in ("wall","wall_mounted","building","roof"):
        return None
    amen = tags.get("amenity")
    accessory = tags.get("man_made")
    if tags.get("emergency") == "fire_hydrant":
        return "fire hydrant"
    if amen == "post_box" and any((tags.get("operator:short", "").upper() == "USPS",
            tags.get("operator:wikidata") == "Q668687",
            tags.get("operator", "").casefold() in ("usps", "united states postal service"))):
        return "blue collection box"
    if amen in ("book_return", "book_drop") or tags.get("library") in ("book_return", "book_drop"):
        return "library return"
    if (amen == "bicycle_rental" and tags.get("bicycle_rental") not in
            ("dropoff_point", "free_floating", "virtual", "shop")):
        if tags.get("bicycle_rental") in ("docking_station", "dock") or tags.get("docking_station") == "yes":
            return "bike share"
    if accessory in ("street_cabinet", "utility_box"):
        utility = tags.get("utility", "")
        if utility in ("traffic_signals", "traffic_signal", "traffic_control"):
            return "signal cabinet"
        if utility in ("telecom", "telecommunications", "telephone"):
            return "telecom pedestal"
    if tags.get("telecom") in ("distribution_point", "street_cabinet"):
        return "telecom pedestal"
    if tags.get("power") == "transformer" and (tags.get("location") in ("ground", "outdoor")
            or tags.get("transformer:mounting") in ("pad", "pad_mounted")):
        return "pad transformer"
    if tags.get("tourism") == "information":
        if tags.get("information") in ("board", "notice_board"):
            return "noticeboard"
        if tags.get("information") in ("guidepost", "route_marker") and tags.get("destination"):
            return "civic wayfinding"
    if tags.get("barrier") in ("gate", "swing_gate") and (
            tags.get("cemetery") == "entrance" or tags.get("gate:type") == "cemetery"):
        return "cemetery gate"
    if accessory == "tower" and tags.get("tower:type") == "bell_tower" and tags.get("building") in (None, "no"):
        return "bell tower"
    if code := sign_code(tags):
        design = code[1].upper()
        if design in PARKING_SIGNS:
            return "parking sign"
        if design == "S5-1" and tags.get("flashing", tags.get("flashing_lights")) == "yes":
            return "school flasher"
    return None


def head_label(tags):
    return (tags.get("name") or tags.get("ref") or "").strip()


def _hydrant(tags, box, tube, obstacle):
    style = tags.get("fire_hydrant:type", "pillar")
    if style in ("underground", "flush"):
        tube((0, .128, 0), (0, .158, 0), .18, IRON, sides=12)
        return
    if style in ("wall", "pipe", "suction_point"):
        return
    tone = {"yellow": (213, 169, 48), "green": GREEN, "silver": GALVANIZED,
            "blue": BLUE, "red": (153, 58, 49)}.get(tags.get("colour"), (153, 58, 49))
    nut = tuple(round(c*.72) for c in tone)
    tube((0, .12, 0), (0, .22, 0), .20, tone, solid=True, sides=12)
    tube((0, .21, 0), (0, .75, 0), .135, tone, .128, True, sides=12)
    tube((0, .73, 0), (0, .81, 0), .164, tone, .147, sides=12)
    tube((0, .81, 0), (0, .90, 0), .147, tone, .060, sides=12)
    tube((0, .89, 0), (0, .947, 0), .051, nut, sides=5)
    for side in (-1, 1):
        tube((side*.11, .55, 0), (side*.232, .55, 0), .078, tone, sides=8)
        tube((side*.224, .55, 0), (side*.263, .55, 0), .084, nut, .069, sides=8)
    tube((0, .60, .08), (0, .60, .225), .105, tone, sides=10)
    tube((0, .60, .223), (0, .60, .263), .103, nut, .082, sides=8)
    box(0, .60, .27, .06, .063, .036, nut)
    obstacle(.53, .47)


def _cabinet(kind, box, tube, obstacle):
    if kind == "telecom pedestal":
        box(0, .44, 0, .28, .63, .245, GREEN, True)
        box(0, .79, 0, .31, .08, .264, GREEN)
        box(0, .83, 0, .27, .027, .23, GREEN)
        box(0, .67, .126, .21, .013, .006, IRON)
        box(0, .49, .128, .023, .035, .012, GALVANIZED)
        obstacle(.31, .27)
        return
    if kind == "pad transformer":
        box(0, .17, 0, 1.23, .11, .91, STONE, True)
        box(0, .61, 0, 1.06, .79, .74, GREEN, True)
        box(0, 1.03, 0, 1.11, .07, .78, GREEN)
        box(.22, .59, .374, .008, .68, .008, IRON)
        box(.31, .62, .385, .15, .10, .015, (179, 143, 61))
        obstacle(1.23, .91)
        return
    box(0, .18, 0, .82, .13, .58, STONE, True)
    box(0, .79, 0, .74, 1.13, .52, GALVANIZED, True)
    box(0, 1.39, 0, .77, .075, .55, GALVANIZED)
    for i in range(6):
        box(0, .48 + i*.042, .266, .45, .012, .008, IRON)
    box(.25, .91, .274, .055, .085, .018, STEEL)
    tube((-.23, .145, -.20), (-.23, .41, -.20), .036, STEEL)
    obstacle(.82, .58)


def _blue_box(box, polygon, obstacle):
    w, r = .60, .265
    for side in (-1, 1):
        box(side*.219, .29, 0, .093, .31, .37, BLUE, True)
    box(0, .815, 0, w, .78, .53, BLUE, True)
    divisions = 16
    arch = [(1.20 + r*math.sin(i*math.pi/divisions), r*math.cos(i*math.pi/divisions))
            for i in range(divisions+1)]
    rolled_edge = (48, 75, 114)
    for i, ((y,z),(yy,zz)) in enumerate(zip(arch, arch[1:])):
        angle = (i+.5)*math.pi/divisions
        normal = (0,math.sin(angle),math.cos(angle))
        polygon([(-w/2,y,z),(w/2,y,z),(w/2,yy,zz),(-w/2,yy,zz)], BLUE, normal)
        # Two narrow rolled seams follow the cap without changing the collision box.
        dy,dz = .0016*normal[1],.0016*normal[2]
        for x in (-.283,.283):
            polygon([(x-.005,y+dy,z+dz),(x+.005,y+dy,z+dz),
                     (x+.005,yy+dy,zz+dz),(x-.005,yy+dy,zz+dz)], rolled_edge, normal)
    for side in (-1, 1):
        polygon([(side*w/2,y,z) for y,z in arch], BLUE, (side,0,0))
    box(0, 1.18, .27, .42, .046, .014, IRON)
    box(0, 1.14, .285, .46, .037, .035, BLUE)
    box(0, .91, .267, .30, .11, .012, PALE)
    box(0, .91, .276, .21, .052, .014, BLUE)
    # Rear service door seam and lock. Keep the paint in the original palette.
    seam = (35, 56, 87)
    for x in (-.221,.221):
        box(x,.797,-.267,.009,.494,.005,seam)
    for y in (.55,1.044):
        box(0,y,-.267,.442,.009,.005,seam)
    box(.145,.78,-.270,.024,.033,.010,(89,105,121))
    obstacle(w, .55)


def _book_return(tags, box, obstacle, sign):
    box(0,.66,0,.82,1.05,.67,STEEL,True)
    box(0,1.22,0,.87,.085,.71,GALVANIZED)
    box(0,.99,.345,.49,.087,.027,IRON)
    box(0,1.02,.367,.53,.045,.061,GALVANIZED)
    box(.25,.52,.349,.05,.088,.018,GALVANIZED)
    for x in (-.373,.373):
        box(x,.55,.337,.010,.64,.005,IRON)
    box(0,.229,.337,.756,.010,.005,IRON)
    sign("BOOK RETURN", "",0,.798,.365,.55,.14,"schedule")
    obstacle(.88,.73)


def _docks(tags, width, shape, box, tube, obstacle):
    count = tags.get("capacity", "")
    if not str(count).isdecimal():
        count = 5
    count = min(12, max(2, int(count)))
    if shape.geom_type == "Polygon":
        count = min(count, math.floor((width-.38)/.54))
    if count < 2:
        return
    length = count*.54+.26
    box(0,.19,0,length,.09,.30,GALVANIZED,True)
    for i in range(count):
        x = (i-(count-1)/2)*.54
        box(x,.38,0,.16,.36,.29,IRON,True)
        box(x,.55,.012,.19,.091,.34,BLUE)
        tube((x,.555,.16),(x,.555,.30),.031,GALVANIZED, sides=6)
    obstacle(length,.65)


def _board(kind, tags, box, tube, sign, obstacle):
    title = head_label(tags)
    if kind == "civic wayfinding":
        tube((0,.12,0),(0,2.77,0),.047,STEEL,solid=True)
        for i, label in enumerate(tags["destination"].split(";")[:2]):
            x = .30 if i == 0 else -.30
            y = 2.61-i*.29
            box(x,y,0,1.04,.241,.044,GREEN)
            sign(label.strip(),"",x,y,.027,.995,.215,"plaque")
        obstacle(.13,.13)
        return
    boxed = tags.get("support") not in ("wall", "building") and tags.get("board_type") not in ("map", "history")
    w, y = (1.29, 1.45) if boxed else (1.07, 1.13)
    for x in (-w*.42,w*.42):
        box(x,y*.64,0,.105,y*1.13,.105,WOOD,True)
    box(0,y,0,w,.71,.12,WOOD,True)
    box(0,y,.069,w-.12,.59,.026,STEEL if boxed else PALE)
    if boxed:
        box(0,y+.397,0,w+.13,.085,.26,WOOD)
    if title:
        sign(title,"",0,y,.087,w-.17,.53,"plaque")
    obstacle(w+.13,.27)


def _road_sign(kind, tags, box, tube, sign, obstacle):
    pole_y = 3.65 if kind == "school flasher" else 2.75
    tube((0,.12,0),(0,pole_y,0),.042,GALVANIZED,solid=True)
    if kind == "parking sign":
        code=sign_code(tags)[1].upper()
        legend=PARKING_SIGNS[code]
        box(0,2.39,.026,.32,.51,.027,PALE)
        style="accessible-parking" if code=="R7-8" else "regulatory"
        sign(legend,"",0,2.39,.042,.29,.46,style)
    else:
        box(0,2.70,.028,.63,.84,.038,(201,190,64))
        speed=tags.get("maxspeed","")
        match=re.fullmatch(r"([0-9]{1,2})(?: mph)?",speed)
        sign("SCHOOL","",0,2.93,.052,.60,.28,"school")
        if match and 5<=int(match[1])<=45:
            sign(match[1]+" MPH","",0,2.63,.052,.57,.26,"regulatory")
        for y in (2.16,3.26):
            box(0,y,.03,.31,.29,.18,IRON)
            tube((0,y,.11),(0,y,.223),.107,IRON,sides=12)
            tube((0,y,.217),(0,y,.229),.083,(108,79,25),sides=12)
    obstacle(.12,.12)


def _cemetery_gate(width, box, tube, obstacle):
    if not 2.35 <= width <= 6.3:
        return
    for side in (-1, 1):
        x = side*(width*.5+.24)
        box(x,.84,0,.46,1.48,.45,BRICK,True)
        box(x,1.62,0,.52,.125,.51,STONE)
        tube((x,1.67,0),(x,1.83,0),.12,IRON,.048, sides=6)
        obstacle(.53,.52,x,0)
        # Open leaves occupy the side of the entrance, clear of the aperture.
        for j in range(6):
            z = -.17-j*.16
            tube((x,.18,z),(x,1.49-j*.045,z),.014,IRON, sides=5)
        tube((x,1.44,-.17),(x,1.22,-.97),.024,IRON, sides=6)
        tube((x,.31,-.17),(x,.31,-.97),.024,IRON, sides=6)


def _bell_tower(tags, box, tube, obstacle, number):
    height = max(3.7,min(10.,number(tags.get("height"),5.5)))
    for x in (-.53,.53):
        box(x,(height-.53)/2,0,.39,height-.67,.78,STONE,True)
        box(x,.24,0,.58,.21,.91,STONE,True)
        box(x,height-.68,0,.48,.19,.84,STONE)
        obstacle(.58,.91,x,0)
    box(0,height-.50,0,1.49,.20,.90,STONE)
    box(0,height-.31,0,1.60,.18,.98,STONE)
    tube((0,height-1.67,0),(0,height-1.16,0),.30,(118,94,59),.16,sides=12)
    tube((0,height-1.74,0),(0,height-1.65,0),.345,(118,94,59),.295,sides=12)
    tube((0,height-1.93,0),(0,height-1.74,0),.043,IRON,sides=8)


def walk_past(outline, toward, clearance, walls):
    if clearance.sidewalks.disjoint(outline):
        return True
    nx,nz=toward
    coords=get_coordinates(outline)
    front=coords[:,0]*nx+coords[:,1]*nz
    width=coords[:,0]*nz-coords[:,1]*nx
    ends=(width.min()-.18,width.max()+.18)
    for normal in (front.min()-.64,front.max()+.64):
        corridor=LineString([(u*nz+normal*nx,-u*nx+normal*nz) for u in ends]).buffer(.60,cap_style="flat")
        if (clearance.sidewalks.covers(corridor) and clearance.protected.disjoint(corridor)
                and not len(walls.query(corridor,predicate="intersects"))
                and not any(corridor.intersects(s) for s in clearance.occupied)):
            return True
    return False


def emit(kind, tags, shape, width, box, tube, polygon, obstacle, sign, number):
    if kind == "fire hydrant":
        _hydrant(tags,box,tube,obstacle)
    elif kind in ("pad transformer","telecom pedestal","signal cabinet"):
        _cabinet(kind,box,tube,obstacle)
    elif kind == "blue collection box":
        _blue_box(box,polygon,obstacle)
    elif kind == "library return":
        _book_return(tags,box,obstacle,sign)
    elif kind == "bike share":
        _docks(tags,width,shape,box,tube,obstacle)
    elif kind in ("noticeboard","civic wayfinding"):
        _board(kind,tags,box,tube,sign,obstacle)
    elif kind in ("parking sign","school flasher"):
        _road_sign(kind,tags,box,tube,sign,obstacle)
    elif kind == "cemetery gate" and shape.geom_type == "LineString":
        _cemetery_gate(width,box,tube,obstacle)
    elif kind == "bell tower" and shape.geom_type == "Point":
        _bell_tower(tags,box,tube,obstacle,number)
