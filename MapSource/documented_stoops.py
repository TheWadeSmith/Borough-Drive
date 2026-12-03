"""Fit a documented residential entrance to the saved facade and public walk."""
import math

from shapely.geometry import Polygon

import opening_clearance as clearance
from residential_assets import profile_beam, rounded_grip
from street_carpentry import Elevation

_NEAR = .025
_BYPASS = 1.20
_TREAD = .28
_LANDING = .72
_RISE = .165
_TRIM = ((204, 198, 176), 0)
_GLASS = ((57, 77, 81), 23)
_IRON = ((47, 49, 47), 0)
_TIMBER = ((118, 104, 81), 0)


def _point(kit, u, d):
    x,z=kit.a
    return x+kit.dx*u+kit.dz*d,z+kit.dz*u-kit.dx*d


def _outline(kit, left, right, far):
    return Polygon([_point(kit,u,d) for u,d in ((left,_NEAR),(right,_NEAR),(right,far),(left,far))])


def _fit(kit, u, half, count, ground, walk, blocked):
    left,right=u-half,u+half
    if left<.08 or right>kit.span-.08 or clearance.fit_entry((kit.a,kit.b),u,half+.045)!=u:
        return None
    run=_LANDING+(count-1)*_TREAD
    pad=_outline(kit,left,right,run)
    corridor=_outline(kit,left,right,run+_BYPASS)
    if blocked(corridor):
        return None
    # Match the existing paired walk-up support test. Only bridge digitization seams.
    local=walk.intersection(corridor.envelope.buffer(.10))
    if not local.buffer(.016).buffer(-.016).covers(corridor):
        return None
    def grades(d):
        return [ground(*_point(kit,x,d))+.12 for x in (left,u,right)]
    toe=grades(run+.05)
    sampled=[y for d in (_NEAR,_LANDING,run,run+_BYPASS*.5,run+_BYPASS) for y in grades(d)]
    if max(sampled)-min(sampled)>.14 or max(toe)-min(toe)>.046:
        return None
    sill=toe[1]+count*_RISE
    # The bottom step must clear the sloping walk at both ends of the nose.
    if sill-(count-1)*_RISE<max(toe)+.11:
        return None
    treads=[]
    near=_NEAR
    for i in range(count):
        far=_LANDING+i*_TREAD
        top=sill-i*_RISE
        if max(y for d in (near,(near+far)*.5,far) for y in grades(d))>top-.015:
            return None
        treads.append((near,far,top))
        near=far
    return sill,min(sampled)-.20,treads,pad,run


def _rails(kit, left, right, treads, federal):
    near=.37
    far=treads[-1][1]-.065
    top,bottom=treads[0][2],treads[-1][2]
    material=_IRON if federal else _TIMBER
    for u in (left+.073,right-.073):
        for d in (near,far):
            y=top if d==near else bottom
            r=.018 if federal else .036
            kit.block(u-r,u+r,y,y+.86,d-r,d+r,material)
            if not federal:
                kit.block(u-.046,u+.046,y+.84,y+.885,d-.046,d+.046,material)
        if federal:
            rounded_grip(kit,u-.024,u+.024,(top+.79,top+.835),(bottom+.79,bottom+.835),near,far)
        else:
            def ring(y,d):
                return [(x,h,d) for x,h in ((u-.033,y),(u+.033,y),(u+.033,y+.051),(u-.033,y+.051))]
            profile_beam(kit,ring(top+.782,near),ring(bottom+.782,far),material)
        count=max(2,math.ceil((far-near)/.17))
        for i in range(1,count):
            f=i/count
            d=near+(far-near)*f
            y=next(high for a,b,high in treads if a<=d<=b)
            cap=top+(bottom-top)*f+.797
            r=.010 if federal else .018
            kit.block(u-r,u+r,y,cap,d-r,d+r,material)


def _door(kit, u, sill, federal):
    leaf=((63, 67, 63), 0) if federal else ((58, 58, 51), 0)
    inset=((45, 49, 46), 0) if federal else ((41, 42, 37), 0)
    half=.447 if federal else .468
    surround=.749 if federal else .623
    l,r=u-half,u+half
    head=sill+2.10
    # Build the visible assembly against the existing opaque wall. Its frame
    # projects beyond the shallow stock masonry, with the leaf behind the trim.
    kit.detail_layer="Documented entrance leaf"
    kit.block(l,r,sill+.012,head,-.034,.165,leaf)
    n=2 if federal else 4
    for i in range(n):
        low,high=sill+.20+i*1.65/n,sill+.20+(i+1)*1.65/n-.09
        for a,b in ((l+.105,u-.036),(u+.036,r-.105)):
            kit.block(a,b,low,high,.165,.176,inset)
            kit.block(a-.024,b+.024,low-.026,low,.165,.195,leaf)
            kit.block(a-.024,b+.024,high,high+.026,.165,.195,leaf)
            kit.block(a-.024,a,low,high,.165,.195,leaf)
            kit.block(b,b+.024,low,high,.165,.195,leaf)
    kit.block(r-.116,r-.073,sill+.91,sill+1.07,.165,.182,((136,117,81),0))
    kit.block(r-.140,r-.074,sill+.975,sill+1.015,.182,.223,((167,146,102),0))

    kit.detail_layer="Documented entrance joinery"
    transom=head+.30
    glass_left,glass_right=u-surround+.085,u+surround-.085
    kit.block(glass_left,glass_right,head+.055,transom+.012,.091,.164,_GLASS)
    kit.block(u-surround,u+surround,head-.005,head+.059,.09,.225,_TRIM)
    for a,b in ((u-surround,u-surround+.089),(u+surround-.089,u+surround)):
        kit.block(a,b,sill,transom+.036,.071,.256,_TRIM)
        kit.block(a-.019,b+.019,sill+.033,sill+.18,.149,.273,_TRIM)
    for x,y in ((l-.049,l),(r,r+.049)):
        kit.block(x,y,sill,head+.015,.118,.23,_TRIM)
    if federal:
        for a,b in ((u-surround+.089,l-.049),(r+.049,u+surround-.089)):
            kit.block(a,b,sill+.087,sill+.59,.07,.181,leaf)
            kit.block(a,b,sill+.60,head-.055,.07,.159,_GLASS)
            for lift in (.61,1.09,1.57,2.035):
                kit.block(a,b,sill+lift,sill+lift+.027,.15,.199,_TRIM)
        for lo,hi,depth in ((.015,.079,.260),(.079,.128,.296),(.128,.177,.325)):
            kit.block(u-surround-.038,u+surround+.038,transom+lo,transom+hi,.071,depth,_TRIM)
    else:
        kit.block(u-surround-.08,u+surround+.08,transom+.016,transom+.090,.052,.335,_TRIM)
        # The projecting triangular cap follows the surveyed Victorian surround.
        a,b=u-surround-.052,u+surround+.052
        y=transom+.090
        kit.surface(((a,y,.277),(u,y+.244,.277),(b,y,.277)),_TRIM)
        for start,end in (((a,y),(u,y+.244)),((u,y+.244),(b,y))):
            x,h=start
            xx,hh=end
            kit.surface(((x,h,.344),(x,h,-.006),(xx,hh,-.006),(xx,hh,.344)),_TRIM)
    return head,transom


def build(edge, eave, wall_datum, evidence, ground, walk, blocked, group, absolute_face, occupied, nav_solids):
    spec=evidence["stoopEntry"]
    kit=Elevation(edge,group,absolute_face)
    u=spec["axis"]*kit.span
    federal=spec["style"]=="federal"
    half,count=(.825,2) if federal else (.71,5)
    fit=_fit(kit,u,half,count,ground,walk,blocked)
    if fit is None:
        return None
    sill,bottom,treads,pad,run=fit
    left,right=u-half,u+half
    upper=sill+(2.60 if federal else 2.76)
    if upper+.06>wall_datum+eave or clearance.opening_conflict(
            edge,left-.026,right+.026,sill-wall_datum-.04,upper-wall_datum):
        return None
    clearance.reserve(edge,"sourced stoop entrance",left-.026,right+.026,sill-wall_datum-.04,upper-wall_datum)
    kit.detail_layer="Documented entrance treads"
    kit.collision=True
    kit.closed_blocks=True
    tread_mat=((155, 153, 145), 5) if federal else _TIMBER
    for d0,d1,y in treads:
        kit.block(left,right,bottom,y,d0,d1,tread_mat)
    kit.collision=False
    kit.closed_blocks=False
    kit.detail_layer="Documented entrance railing"
    _rails(kit,left,right,treads,federal)
    head,transom=_door(kit,u,sill,federal)
    occupied.append(pad)
    nav_solids.append(pad)
    # Mount the existing address number on the jamb-side masonry, away from glass.
    plaque_u,plaque_y=right+.218,sill+1.28
    plaque=None
    if not clearance.opening_conflict(edge,plaque_u-.14,plaque_u+.14,
                                      plaque_y-wall_datum-.132,plaque_y-wall_datum+.132):
        kit.detail_layer="Documented entrance joinery"
        kit.block(plaque_u-.138,plaque_u+.138,plaque_y-.133,plaque_y+.133,.025,.098,_IRON)
        plaque={"edge":edge,"alongM":plaque_u,"depthM":.101,"widthM":.27,"worldY":plaque_y}
    return dict(source=evidence["source"],basis=spec["basis"],edge=edge,axisM=u,sillY=sill,
                leafHeadY=head,openingWidthM=.894 if federal else .936,risers=count,riseM=_RISE,
                landingM=_LANDING,treadM=_TREAD,runM=run,clearSidewalkM=_BYPASS,clearWidthM=2*(half-.12),
                treads=treads,plaque=plaque)
