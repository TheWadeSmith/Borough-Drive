"""Build a pierced elevation from openings measured as fractions of a photographed face."""
import math

import opening_clearance as clearance
from street_carpentry import Elevation


def curved_head(kit, left, right, spring, rise, top, field, trim, sash, glazing):
    """Fill the spandrel above the arch, leaving the glass recessed behind its soffit."""
    mid = (left + right) / 2
    radius = (right - left) / 2
    segments = max(10, math.ceil(radius * 12))
    for i in range(segments):
        a, b = (math.pi * j / segments for j in (i, i + 1))
        x1, x2 = mid + radius * math.cos(a), mid + radius * math.cos(b)
        y1, y2 = spring + rise * math.sin(a), spring + rise * math.sin(b)
        kit.surface([(x2,y2,.26),(x2,top,.26),(x1,top,.26),(x1,y1,.26)], field)
        kit.surface([(x2,y2,.07),(x2,y2,.26),(x1,y1,.26),(x1,y1,.07)], trim)
        kit.surface([(mid,spring,.07),(x2,y2,.07),(x1,y1,.07)], glazing)
        def inner(t):
            return (mid+(radius-.048)*math.cos(t), spring+(rise-.046)*math.sin(t), .12)
        kit.surface([inner(b),(x2,y2,.12),(x1,y1,.12),inner(a)],sash)
    kit.arch(mid, spring, radius, trim, rise)


def opening(kit, left, right, sill, head, top, spec, palette):
    box = kit.block
    field, trim, sash, timber = palette
    glass = ((61, 78, 84), 23)
    radius = (right-left)/2
    rise = min(radius * spec.get("rise", 0), (head-sill)*.60)
    spring = head-rise
    door = spec.get("type") == "door"
    box(left,right,sill,spring,.025,.07,timber if door else glass)
    if rise:
        curved_head(kit,left,right,spring,rise,top,field,trim,sash,glass)
    else:
        box(left,right,head,top,.01,.26,field)
        box(left-.065,right+.065,head,head+.105,.24,.35,trim)
    for x in (left,right-.052):
        box(x,x+.052,sill,spring,.07,.17,sash)
    if rise:
        for x in (left-.08,right+.08):
            box(x-.075,x+.075,spring-.105,spring+.035,.18,.42,trim)
    box(left,right,spring-.045,spring+.015,.07,.145,sash)
    if spec.get("sillTrim",True):
        box(left-.07,right+.07,sill-.075,sill,.09,.33,trim)
    divisions = spec.get("lights", 1)
    for i in range(1, divisions):
        u = left+(right-left)*i/divisions
        crown = spring + rise*math.sqrt(max(0,1-((u-(left+right)/2)/radius)**2))
        box(u-.033,u+.033,sill,crown-.025,.07,.15,sash)
    if door:
        for i in range(divisions):
            l,r = left+(right-left)*i/divisions,left+(right-left)*(i+1)/divisions
            panel = glass if spec.get("glazedLeaves") else timber
            box(l+.08,r-.08,sill+.54,spring-.18,.07,.09,panel)
            box(l+.085,r-.085,sill+.115,sill+.44,.07,.105,timber)
        kit.block(right-.16,right-.128,sill+.92,sill+1.04,.09,.165,((168,137,84),17))
    else:
        y = sill+(spring-sill)*.52
        box(left,right,y-.027,y+.027,.07,.13,sash)


def stoop(kit, axis, width, step, run, material):
    if run <= .3:
        return
    count = max(1,round((step-.13)/.17))
    landing = min(.45,run/2)
    tread = min(.30,(run-landing)/count)
    l,r = axis-width/2-.13,axis+width/2+.13
    for i in range(count):
        depth = landing+(count-i)*tread
        kit.block(l,r,.11,.13+(i+1)*(step-.13)/count,.025,depth,material)
    for l,r in ((l-.14,l),(r,r+.14)):
        start,end = landing,landing+count*tread
        kit.block(l,r,.11,step+.47,.025,start,material)
        for u in (l,r):
            face=[(u,.11,start),(u,step+.47,start),(u,.46,end),(u,.11,end)]
            kit.surface(face if u==r else face[::-1],material)
        kit.surface([(l,step+.47,start),(r,step+.47,start),(r,.46,end),(l,.46,end)],material)
        kit.block(l,r,.11,.46,end-.06,end,material)


def basement(kit, edge, step, data):
    """Build the visible base only, clipping each rusticated course to its openings."""
    stone = (tuple(data["base"]),97)
    kit.block(0,kit.span,.11,step,.005,.07,stone)
    holes = []
    for axis,width in data.get("basementWindows",[]):
        l,r = (axis-width/2)*kit.span,(axis+width/2)*kit.span
        sill,head = .19,step-.27
        if head-sill<.36 or not clearance.window(edge,l-.03,r+.03,sill-.02,head+.02,observed=True):
            continue
        holes.append((l,r,sill,head))
        kit.block(l,r,sill,head,.075,.09,((54,62,66),23))
        for j in range(1,6):
            x=l+(r-l)*j/6
            kit.block(x-.011,x+.011,sill,head,.09,.125,((54,53,50),17))
    count = max(1,round((step-.11)/.34))
    for row in range(count):
        b = .11+row*(step-.11)/count
        t = .11+(row+1)*(step-.11)/count
        start = -.44 if row%2 else 0
        while start<kit.span:
            rect = (max(0,start)+.008,min(kit.span,start+.88)-.008,b+.009,t-.009)
            for l,r,lo,hi in clearance.cut_portals(rect,holes):
                kit.block(l,r,lo,hi,.07,.278,stone)
            start += .88


def build(edge, height, door, run, survey, group, face, entry_footprints=None):
    kit = Elevation(edge,group,face)
    data = survey["openingSchedule"]
    # The surveyed-paint modes preserve pigment and surface grain without shader-generated windows.
    field, trim = (tuple(data["field"]),109), (tuple(data["trim"]),97)
    sash, timber = (tuple(data["sash"]),0), (tuple(data["doorColour"]),0)
    palette = field,trim,sash,timber
    step = min(1.55,max(.18,.15+int(max(0,run-.56)/.30)*.17))
    usable = height-step
    floors = data["floors"]
    portal = next(spec for floor in floors for spec in floor["openings"] if spec.get("type")=="door")
    door_width = portal["width"]*kit.span
    door_left = door-door_width/2
    door_right = door+door_width/2
    door_top = step+usable*next(f["head"] for f in floors if portal in f["openings"])
    clearance.reserve(edge,"entry surround",door_left-.19,door_right+.19,.10,door_top+.18)
    clearance.reserve(edge,"cornice",0,kit.span,step+usable*.87,height)
    basement(kit,edge,step,data)
    if entry_footprints is not None:
        kit.entry_vertices=[]
    stoop(kit,door,door_width,step,run,(tuple(data["base"]),0))
    kit.publish_entry(entry_footprints)
    scheduled = []
    for floor in floors:
        lo,hi,sill,head = (step+usable*floor[k] for k in ("bottom","top","sill","head"))
        cursor = 0
        placed = []
        for spec in floor["openings"]:
            is_door = spec.get("type")=="door"
            axis = door if is_door else spec["axis"]*kit.span
            half = spec["width"]*kit.span/2
            l,r = axis-half,axis+half
            bottom = step if is_door else sill
            if not is_door and not clearance.window(edge,l-.18,r+.18,bottom-.08,head+.18,observed=True):
                continue
            kit.block(cursor,l,lo,hi,.01,.26,field)
            kit.block(l,r,lo,bottom,.01,.26,field)
            opening(kit,l,r,bottom,head,hi,spec,palette)
            cursor = r
            placed.append(dict(type="door" if is_door else "window",axisM=round(axis,3),
                               widthM=round(2*half,3),riseRatio=spec.get("rise",0)))
        kit.block(cursor,kit.span,lo,hi,.01,.26,field)
        scheduled.append(placed)
    for fraction in data["courses"]:
        y = step+usable*fraction
        kit.block(0,kit.span,y-.045,y+.07,.22,.37,trim)
        kit.block(0,kit.span,y+.07,y+.115,.22,.405,trim)
    y = step+usable*.87
    crown = (tuple(data["crown"]),0)
    kit.block(0,kit.span,y,height,.01,.27,crown)
    for level,depth in ((y,.39),(y+.16,.44),(height-.22,.45),(height-.10,.53)):
        kit.block(0,kit.span,level,min(level+.10,height),.23,depth,crown)
    if data.get("dentils"):
        count = max(2,round(kit.span/.205))
        for i in range(count):
            u = (i+.5)*kit.span/count
            kit.block(u-.052,u+.052,height-.315,height-.215,.26,.39,crown)
    return dict(type="rowhouse",front=edge,source=survey["source"],date=survey["date"],
                confidence=survey["confidence"],storeys=len(floors),thresholdM=round(step,2),
                doorM=round(door,3),openingRows=scheduled,surfaceFinish=data["finishDescription"])
