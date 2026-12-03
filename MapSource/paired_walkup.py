"""Photo-registered arched walk-up fronts on intact street shells."""
import math

from shapely.geometry import Polygon

import opening_clearance as clearance
from observed_row import opening
from residential_assets import rounded_grip
from street_carpentry import Elevation

RISERS = 6
RISE = .163
TREAD = .25
LANDING = .55
RUN = LANDING + (RISERS - 1) * TREAD
BYPASS = 1.20
HALF = .70
NEAR = .035


def material(values):
    return tuple(values[:3]), values[3]


def stair_fit(kit, center, ground, walk, blocked):
    left, right = center-HALF, center+HALF
    if left<.14 or right>kit.span-.14:
        return None
    x,z=kit.a
    def point(u,d):
        return x+kit.dx*u+kit.dz*d,z+kit.dz*u-kit.dx*d
    def outline(d):
        return Polygon([point(u,v) for u,v in ((left,NEAR),(right,NEAR),(right,d),(left,d))])

    pad=outline(RUN)
    corridor=outline(RUN+BYPASS)
    if blocked(corridor):
        return None
    # Allow only seam-width breaks in the two independently digitised concrete
    # surfaces. The same allowance applies under the treads and to the bypass.
    local=walk.intersection(corridor.envelope.buffer(.10))
    if not local.buffer(.016).buffer(-.016).covers(corridor):
        return None

    grades=[ground(*point(u,d))+.12 for u in (left,center,right) for d in (NEAR,LANDING,RUN,RUN+BYPASS)]
    toe=[ground(*point(u,RUN+.05))+.12 for u in (left,center,right)]
    if max(grades)-min(grades)>.14 or max(toe)-min(toe)>.046:
        return None
    level=toe[1]+RISERS*RISE
    if level-(RISERS-1)*RISE<max(toe)+.11:
        return None
    return left,right,level,min(grades)-.22,pad


def draw_stoop(kit, fit, finish, rail):
    left,right,level,bottom,_=fit
    near=NEAR
    kit.detail_layer="Authored walk-up treads"
    kit.collision=True
    kit.closed_blocks=True
    treads=[]
    for i in range(RISERS):
        far=LANDING+i*TREAD
        top=level-i*RISE
        kit.block(left,right,bottom,top,near,far,finish)
        treads.append((near,far,top))
        near=far
    kit.collision=False
    kit.detail_layer="Authored walk-up trim"
    if rail:
        for u in (left+.047,right-.047):
            for d,y in ((.16,level),(.48,level),(RUN-.06,treads[-1][2])):
                kit.block(u-.018,u+.018,y,y+.83,d-.018,d+.018,"worniron")
            rounded_grip(kit,u-.026,u+.026,(level+.80,level+.86),(level+.80,level+.86),.16,.48)
            bottom=treads[-1][2]
            rounded_grip(kit,u-.026,u+.026,(level+.80,level+.86),(bottom+.80,bottom+.86),.48,RUN-.06)
    else:
        for l,r in ((left,left+.115),(right-.115,right)):
            for d0,d1,y in treads:
                kit.block(l,r,y,y+.16,d0,d1,finish)
    return treads


def build(edge, eave, wall_datum, evidence, ground, walk, blocked, group, absolute_face, occupied, nav_solids, *, allow_door):
    spec=evidence["walkup"]
    span=math.dist(*edge)
    datum=ground(*((a+b)*.5 for a,b in zip(*edge)))+.12
    top=wall_datum+eave-datum
    if not 6.75<=top<=8.60:
        return None
    if not any(l<=.025 and r>=span-.025 for l,r in clearance.exposed_spans(edge)):
        return None

    def leveled(g,points,uv,color,mode,indices):
        absolute_face(g,[(x,y+datum,z) for x,y,z in points],uv,color,mode,indices)
    kit=Elevation(edge,group,leveled)
    kit.detail_layer="Authored walk-up façade"
    kit.collision=True
    kit.metric_field=field=material(spec["wall"])
    kit.closed_blocks=True
    palette=(field,material(spec["arch"]),material(spec["sash"]),material(spec["doorPaint"]))
    split=3.97
    windows=[]
    for axis,width,sill,head,rise,lights in (
            (spec["largeWindow"],1.80,1.23,3.55,.59,2),
            *((u,.88,4.22,5.99,.39,1) for u in spec["upperWindows"])):
        u=axis*span
        l,r=u-width*.5,u+width*.5
        if clearance.window(edge,l-.17,r+.17,sill-.08,head+.18):
            windows.append((l,r,sill,head,{"rise":rise,"lights":lights}))

    if not windows:
        return None
    fit=None
    door=None
    center=spec["door"]*span
    l,r=center-.465,center+.465
    if allow_door and clearance.fit_entry(edge,center,.63)==center:
        fit=stair_fit(kit,center,ground,walk,blocked)
        if fit:
            sill=fit[2]-datum
            head=sill+2.43
            if head+.16<split and not clearance.opening_conflict(edge,l-.16,r+.16,sill-.06,head+.16):
                clearance.reserve(edge,"entrance",l-.16,r+.16,sill-.06,head+.16)
                door=(l,r,sill,head,{"type":"door","rise":.76,"glazedLeaves":True,"sillTrim":False})

    items=windows+([door] if door else [])
    for low,hi in ((-.22,split),(split,top)):
        cursor=0.
        for l,r,sill,head,shape in sorted(row for row in items if low<=row[2]<hi):
            kit.block(cursor,l,low,hi,.012,.26,field)
            kit.block(l,r,low,sill,.012,.032 if shape.get("type")=="door" else .26,field)
            opening(kit,l,r,sill,head,hi,shape,palette)
            cursor=r
        kit.block(cursor,span,low,hi,.012,.26,field)
    kit.collision=False
    cornice=material(spec["cornice"])
    for low,hi,d in ((-.67,-.55,.28),(-.54,-.44,.32),(-.44,-.32,.30),
                     (-.32,-.22,.35),(-.22,-.11,.34),(-.11,-.025,.39)):
        kit.block(.018,span-.018,top+low,top+hi,.20,d,cornice)

    entry=None
    if door:
        stair_kit=Elevation(edge,group,absolute_face)
        treads=draw_stoop(stair_kit,fit,material(spec["step"]),spec["rail"])
        occupied.append(fit[-1])
        nav_solids.append(fit[-1])
        entry=dict(axisM=center, openingWidthM=door[1]-door[0], sillY=fit[2], runM=RUN, risers=RISERS,
                   riseM=RISE, treadM=TREAD, clearSidewalkM=BYPASS, treads=treads)
    mount=dict(edge=edge,alongM=spec["plaque"]*span,depthM=.278,widthM=.27,
               worldY=fit[2]+1.33 if door else datum+1.76)
    return dict(source=evidence["source"],basis=evidence["basis"],edge=edge,visualStoreys=2,
                shellEaveY=wall_datum+eave,windowCount=len(windows),entrance=entry,plaque=mount)
