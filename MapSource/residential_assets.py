"""Metre-scale residential fittings for existing openings, eaves and clear service walls."""
import math
import zlib

from shapely.geometry import Polygon

import opening_clearance as clearance
from roof_forms import bearing

IRON = "worniron"
ZINC = ((171, 174, 169), 18)
CONCRETE = "castconcrete"
GLASS = ((103, 129, 132), 23)
LAMP = ((237, 211, 148), 0)


def point(kit, u, depth):
    x, z = kit.a
    return x + kit.dx*u + kit.dz*depth, z + kit.dz*u - kit.dx*depth


def footprint(kit, left, right, near, far):
    return Polygon([point(kit,u,d) for u,d in ((left,near),(right,near),(right,far),(left,far))])


def kit_for(edge, group, face):
    from street_carpentry import Elevation
    kit=Elevation(edge,group,face)
    kit.detail_layer="Residential hardware"
    kit.closed_blocks=True
    return kit


def profile(tags, family, material, seed):
    token=zlib.crc32(str(seed).encode("utf-8"))
    step=tags.get("steps:material",tags.get("step:material","")).lower()
    if step in ("stone","limestone","sandstone","granite"):
        stoop="stone"
    elif step in ("brick","masonry"):
        stoop="brick"
    elif step in ("concrete","cement"):
        stoop="concrete"
    else:
        stoop=("brick" if material=="brick" and family=="row house" and token%3!=0 else
               "stone" if material in ("stone","limestone","brownstone") else "concrete")
    return dict(token=token,stoop=stoop,wood=material in ("wood","weatherboard","clapboard","siding","vinyl") or "cottage" in family,
                turned=tags.get("porch:columns")=="turned")


def slope_box(kit, l, r, start, end, near, far, material):
    """Closed extrusion. start/end supply lower and upper heights at each depth."""
    a,b=start; c,d=end
    p=[(l,a,near),(r,a,near),(r,c,far),(l,c,far),(l,b,near),(r,b,near),(r,d,far),(l,d,far)]
    for indices in ((3,7,6,2),(7,4,5,6),(0,4,7,3),(2,6,5,1),(0,3,2,1),(1,5,4,0)):
        kit.surface([p[i] for i in indices],material)


def profile_beam(kit, start, end, material):
    """Close a low-poly profiled member without moving its fittings."""
    for i in range(len(start)):
        j=(i+1)%len(start)
        kit.surface([start[i],end[i],end[j],start[j]],material)
    for ring in (start,end[::-1]):
        for i in range(1,len(ring)-1):
            kit.surface([ring[0],ring[i],ring[i+1]],material)


def clipped_corners(l, r, b, t, inset):
    return [(l+inset,b),(r-inset,b),(r,b+inset),(r,t-inset),
            (r-inset,t),(l+inset,t),(l,t-inset),(l,b+inset)]


def rounded_grip(kit, l, r, start, end, near, far):
    rings=[[(u,y,depth) for u,y in clipped_corners(l,r,*heights,.012)]
           for heights,depth in ((start,near),(end,far))]
    profile_beam(kit,*rings,IRON)


def moulded_cap(kit, l, r, bottom, top, near, far, material, bevel):
    # Inset the outer shoulder, retaining the existing height and deck overhang.
    section=[(bottom,near),(top,near),(top,far-bevel),
             (top-bevel,far),(bottom,far)]
    profile_beam(kit,[(l,h,d) for h,d in section],[(r,h,d) for h,d in section],material)


def faced_casing(kit, l, r, bottom, top, near, far, material, bevel):
    # The long face has a narrow pressed return around the same outside envelope.
    shoulder=clipped_corners(l,r,bottom,top,bevel)
    face=clipped_corners(l+bevel*.45,r-bevel*.45,bottom+bevel*.45,top-bevel*.45,bevel*.55)
    start=[(u,y,near) for u,y in shoulder]
    corner=[(u,y,far-bevel) for u,y in shoulder]
    front=[(u,y,far) for u,y in face]
    for i in range(len(start)):
        j=(i+1)%len(start)
        kit.surface([start[i],corner[i],corner[j],start[j]],material)
        kit.surface([corner[i],front[i],front[j],corner[j]],material)
    for ring in (start,front[::-1]):
        for i in range(1,len(ring)-1):
            kit.surface([ring[0],ring[i],ring[i+1]],material)


def steps(kit, l, r, runs, kind):
    mat={"stone":"cutstone","concrete":CONCRETE,"brick":"commonbrick"}[kind]
    for bottom, top, near, far in runs:
        tread=.045 if kind=="brick" else 0
        if tread:
            kit.block(l,r,bottom,top-tread,near,far,mat)
            moulded_cap(kit,l,r,top-tread,top,near,far+.024,"cutstone",.009)
        else:
            moulded_cap(kit,l,r,bottom,top,near,far,mat,.010)
    if len(runs)>=3:
        # The grip follows the stair pitch. Its posts stay on the outside of the tread.
        for center in (l+.045,r-.045):
            near=runs[0][2]+.11; far=runs[-1][3]-.045
            y0,y1=runs[0][1],runs[-1][1]
            d0=min(far-.02,runs[0][3]-.04)
            for depth,y in ((near,y0),(d0,y0),(far,y1)):
                kit.block(center-.019,center+.019,y,y+.87,depth-.021,depth+.021,IRON)
            rounded_grip(kit,center-.03,center+.03,(y0+.82,y0+.88),(y0+.82,y0+.88),near,d0)
            rounded_grip(kit,center-.03,center+.03,(y0+.82,y0+.88),(y1+.82,y1+.88),d0,far)


def turned_post(kit, u, depth, bottom, top):
    mat="weathertrim"
    kit.block(u-.075,u+.075,bottom,bottom+.17,depth-.075,depth+.075,mat)
    kit.block(u-.072,u+.072,top-.14,top,depth-.072,depth+.072,mat)
    levels=[(bottom+.14,.065),(bottom+.245,.065),(bottom+.31,.044),
            (bottom+.52,.047),(top-.33,.037),(top-.16,.058)]
    for (lo,r),(hi,s) in zip(levels,levels[1:]):
        for j in range(8):
            a=j*math.tau/8;b=(j+1)*math.tau/8
            kit.surface([(u+r*math.cos(a),lo,depth+r*math.sin(a)),
                         (u+s*math.cos(a),hi,depth+s*math.sin(a)),
                         (u+s*math.cos(b),hi,depth+s*math.sin(b)),
                         (u+r*math.cos(b),lo,depth+r*math.sin(b))][::-1],mat)


def porch_trim(kit, l, r, u, depth, y, nav_solids, *, skirting=True, rails=True):
    """Dress only the porch wings. The stair/walk throat stays at least 1.36 m."""
    for a,b in ((l+.04,min(r-.04,u-.71)),(max(l+.04,u+.71),r-.04)):
        if b-a<.55:continue
        if rails:
            near,far=depth-.07,depth-.025
            cap=[(y+.78,near-.014),(y+.832,near-.014),(y+.846,near+.002),
                 (y+.846,far-.002),(y+.832,far+.014),(y+.78,far+.014)]
            profile_beam(kit,[(a,h,d) for h,d in cap],[(b,h,d) for h,d in cap],"weathertrim")
            kit.block(a,b,y+.105,y+.145,near,far,"weathertrim")
            count=max(2,math.ceil((b-a)/.13))
            for i in range(count+1):
                x=a+(b-a)*i/count
                half=.026 if i in (0,count) else .014
                kit.block(x-half,x+half,y+.12,y+.80,near,far,"weathertrim")
            if nav_solids is not None:
                nav_solids.append(footprint(kit,a-.026,b+.026,near-.014,far+.014))
        if skirting:
            # Diagonal ribbons backed by the shadow under the deck.
            lo=max(.035,y-.24);hi=y-.055
            if hi-lo<.10:continue
            z=depth+.005
            kit.surface([(a,lo,z),(a,hi,z),(b,hi,z),(b,lo,z)],((70,72,64),0))
            for sign in (-1,1):
                for i in range(math.ceil((b-a)/.125)+2):
                    center=a-.14+i*.125
                    x0=max(a,min(b,center-sign*.10));x1=max(a,min(b,center+sign*.10))
                    if abs(x1-x0)<.012:continue
                    kit.surface([(x0-.014,lo,z+.008),(x1-.014,hi,z+.008),
                                 (x1+.014,hi,z+.008),(x0+.014,lo,z+.008)],"weathertrim")


def ramp(edge, u, y, height, paths, blocked, group, face, walk_surface, protected):
    """Fit an explicit step-free entrance to existing pavement at up to 1:12."""
    if paths is None or paths.is_empty:return False
    kit=kit_for(edge,group,face)
    l,r=u-.60,u+.60
    if l<.025 or r>kit.span-.025:return False
    for length in (3.0,3.6,4.2,4.8,5.4,6.0,6.6,7.2):
        end=length-1.2
        grade=[height(*point(kit,x,d))+.145 for x in (l,u,r) for d in (end,length)]
        toe=sum(grade)/len(grade)
        if max(grade)-min(grade)>.045 or not .045<=y-toe<=(end-1.20)/12.0:continue
        outline=footprint(kit,l-.075,r+.075,.025,length)
        if not paths.covers(footprint(kit,l,r,end,length)) or blocked(outline):continue
        def at(depth):
            return y+(toe-y)*max(0,min(1,(depth-1.20)/(end-1.20)))
        if any(height(*point(kit,x,d))>at(d)-.025 for x in (l,u,r)
               for d in (0.04,.6,1.2,(1.2+end)*.5,end,length)):continue
        kit.collision=True
        for near,far in ((.025,1.20),(1.20,end),(end,length)):
            bottom=min(at(near),at(far),*(height(*point(kit,x,d)) for x in (l,r) for d in (near,far)))-.08
            slope_box(kit,l,r,(bottom,at(near)),(bottom,at(far)),near,far,CONCRETE)
            if walk_surface is not None:
                def world_y(x,z, start=near, stop=far):
                    depth=(x-kit.a[0])*kit.dz-(z-kit.a[1])*kit.dx
                    return at(max(start,min(stop,depth)))
                walk_surface(footprint(kit,l,r,near,far),world_y)
        for side in (l-.035,r+.035):
            for d in (1.22,end-.045):
                top=at(d)
                kit.block(side-.016,side+.016,top-.03,top+.80,d-.019,d+.019,IRON)
            slope_box(kit,side-.032,side+.032,(y+.77,y+.82),(toe+.77,toe+.82),1.22,end,IRON)
        if protected is not None:protected.append(outline)
        return True
    return False


def eaves(poly, edges, roof_tags, surveyed_roof=None):
    """Choose horizontal drainage edges, leaving gable ends clean."""
    if roof_tags.get("gutter")=="no":return set()
    form=roof_tags.get("roof:shape")
    rect=list(poly.minimum_rotated_rectangle.exterior.coords)
    if len(rect)!=5:return set()
    a,b=max(zip(rect,rect[1:]),key=lambda pair:math.dist(*pair))
    vx,vz=b[0]-a[0],b[1]-a[1]
    if roof_tags.get("roof:orientation")=="across":vx,vz=-vz,vx
    direction=bearing(roof_tags.get("roof:direction"))
    if direction is not None:vx,vz=math.cos(direction),-math.sin(direction)
    accepted=set()
    for edge,(_,party) in edges.items():
        (x,z),(xx,zz)=edge;span=math.dist(*edge)
        if party or span<2.45:continue
        if surveyed_roof:
            sample=[]
            for f in (.08,.25,.5,.75,.92):
                px=x+(xx-x)*f-surveyed_roof.cx
                pz=z+(zz-z)*f-surveyed_roof.cz
                sample.append(surveyed_roof.local_height(px*surveyed_roof.u+pz*surveyed_roof.v,
                                                       -px*surveyed_roof.v+pz*surveyed_roof.u))
            if max(sample)-min(sample)>.16:continue
        elif form in ("gabled","gambrel","half-hipped"):
            if abs((xx-x)*vx+(zz-z)*vz)<span*math.hypot(vx,vz)*.93:continue
        elif form not in ("hipped","pyramidal","mansard") and roof_tags.get("gutter")!="yes":
            continue
        accepted.add(edge)
    return accepted


def has_room(edge, l, r, b, t):
    if not any(a+.025<=l<r<=z-.025 for a,z in clearance.exposed_spans(edge)):return False
    return not any(l<x+.025 and r>a-.025 and b<y+.025 and t>h-.025
                   for a,x,h,y,_ in clearance.features(edge))


def choose_slot(edge, orbits, half, bottom, top, blocked=None):
    for u in orbits:
        if has_room(edge,u-half,u+half,bottom,top) and (blocked is None or not blocked(u)):
            return u
    return None


def entry_fittings(edge, door, threshold, half, tags, style, group, face, *, absolute=None, datum=0.):
    """Separate attached joinery, with side hardware fitted only to spare jamb wall."""
    kit=kit_for(edge,group,absolute or face)
    y=threshold; rel=y-datum
    rules=style["token"]; issued=[]
    storm=tags.get("storm_door")
    storm=storm=="yes" or (storm is None and not tags.get("heritage") and style["wood"] and rules%4==0)
    if storm and half>=.39:
        l,r=door-half+.028,door+half-.028
        for a,b,lo,hi in ((l,l+.052,.05,1.81),(r-.052,r,.05,1.81),
                          (l+.052,r-.052,.05,.105),(l+.052,r-.052,.97,1.018),
                          (l+.052,r-.052,1.758,1.81)):
            faced_casing(kit,a,b,y+lo,y+hi,.135,.168,"shopframe",.006)
        kit.block(l+.05,r-.05,y+1.02,y+1.75,.158,.164,GLASS)
        kit.block(r-.14,r-.09,y+.87,y+1.03,.163,.202,IRON)
        issued.append("storm door")
    anchors=(door+half+.27,door-half-.27)
    bell=choose_slot(edge,anchors,.042,rel+1.02,rel+1.22)
    if bell is not None and tags.get("doorbell")!="no":
        kit.block(bell-.024,bell+.024,y+1.03,y+1.13,.023,.080,IRON)
        kit.block(bell-.011,bell+.011,y+1.064,y+1.088,.079,.086,LAMP)
        clearance.reserve(edge,"doorbell",bell-.03,bell+.03,rel+1.02,rel+1.14)
        issued.append("doorbell")
    lamp=choose_slot(edge,(door-half-.36,door+half+.36),.13,rel+1.85,rel+2.12)
    if lamp is not None and tags.get("porch_light")!="no":
        kit.block(lamp-.095,lamp+.095,y+2.03,y+2.08,.025,.16,IRON)
        kit.block(lamp-.067,lamp+.067,y+1.88,y+2.04,.10,.225,LAMP)
        # A flared lantern hat catches a distinct light edge inside the old box.
        def hat(half, h, rear, front):
            return [(lamp-half,h,rear),(lamp-half,h,front),
                    (lamp+half,h,front),(lamp+half,h,rear)]
        profile_beam(kit,hat(.083,y+2.04,.084,.245),hat(.052,y+2.105,.108,.217),IRON)
        kit.block(lamp-.082,lamp+.082,y+1.85,y+1.89,.085,.245,IRON)
        for x in (lamp-.057,lamp+.057):
            kit.block(x-.009,x+.009,y+1.89,y+2.04,.221,.231,IRON)
        clearance.reserve(edge,"porch light",lamp-.10,lamp+.10,rel+1.85,rel+2.11)
        issued.append("porch light")
    if tags.get("mailbox")=="wall" or tags.get("mailbox") is None and tags.get("mail_slot")!="yes" and rules%3==1:
        slot=choose_slot(edge,(door-half-.42,door+half+.42),.175,rel+.80,rel+1.44)
        if slot is not None:
            kit.block(slot-.132,slot+.132,y+1.14,y+1.37,.021,.14,IRON)
            moulded_cap(kit,slot-.151,slot+.151,y+1.35,y+1.40,.032,.166,"metal",.012)
            kit.block(slot-.075,slot+.075,y+1.295,y+1.31,.137,.144,ZINC)
            clearance.reserve(edge,"wall mailbox",slot-.16,slot+.16,rel+1.14,rel+1.41)
            issued.append("wall mailbox")
    elif tags.get("mail_slot","yes" if rules%5==2 else "no")=="yes" and half>=.39:
        kit.block(door-.115,door+.115,y+.77,y+.838,.119,.144,ZINC)
        kit.block(door-.088,door+.088,y+.79,y+.818,.142,.15,IRON)
        issued.append("mail slot")
    return issued


def meter_dial(kit,u):
    y=1.37
    for i in range(10):
        a,b=(i+1)*math.tau/10,i*math.tau/10
        def rim(t,r,d):
            return (u+r*math.cos(t),y+r*math.sin(t),d)
        kit.surface([rim(a,.085,.117),rim(a,.068,.151),
                     rim(b,.068,.151),rim(b,.085,.117)],ZINC)
        kit.surface([(u,y,.152),rim(a,.068,.152),rim(b,.068,.152)],GLASS)


def wall_fittings(edge, edge_top, style, tags, group, face, absolute, ground, datum, *,
                  eave=False, service=False, front=False, foundation=False, blocked=None, nav=None, protected=None):
    kit=kit_for(edge,group,face)
    span=kit.span;token=style["token"];issued=[]
    ends=(span-.32,.32) if token%2 else (.32,span-.32)
    if eave and edge_top>=2.25 and span>=2.45 and has_room(edge,.075,span-.075,edge_top-.15,edge_top):
        top=edge_top-.08
        kit.block(.075,span-.075,top-.09,top-.066,.048,.19,ZINC)
        kit.block(.075,span-.075,top-.068,top+.018,.151,.191,ZINC)
        kit.block(.075,span-.075,top-.068,top+.012,.038,.064,ZINC)
        clearance.reserve(edge,"gutter",.075,span-.075,top-.10,top+.018)
        issued.append("gutter")
        u=choose_slot(edge,ends,.13,.23,top-.14)
        if u is not None:
            offset=tags.get("downspout","offset" if token%2==0 else "straight")=="offset"
            elbow=.14 if offset else 0
            kit.block(u-.042,u+.042,top-.35,top-.09,.086,.157,ZINC)
            kit.block(u-.04,u+.04,top-.40,top-.329,.027,.160,ZINC)
            kit.block(u-.039,u+.039,.27,top-.34,.027,.101,ZINC)
            kit.block(u-.039,u+.039,.22,.30,.033,.116+elbow,ZINC)
            clearance.reserve(edge,"downspout",u-.06,u+.06,.20,top-.09)
            issued.append("offset downspout" if offset else "straight downspout")
            pad=footprint(kit,u-.15,u+.15,.045,.42)
            if not front and blocked is not None and not blocked(pad):
                kit.block(u-.14,u+.14,.105,.145,.06,.40,CONCRETE)
                if protected is not None:protected.append(pad)
                issued.append("splash block")
    if service and span>=2.8:
        opts=(span*.20,span*.79,span*.36,span*.62)
        if tags.get("electricity")!="no":
            mast=tags.get("service_mast")=="yes" or token%4==1
            u=choose_slot(edge,opts,.21,.47,min(edge_top-.17,3.15) if mast else 1.95)
            if u is not None:
                kit.block(u-.122,u+.122,1.17,1.53,.016,.117,"metal")
                meter_dial(kit,u)
                kit.block(u-.025,u+.025,.50,1.17,.038,.082,ZINC)
                issued.append("electric meter")
                if mast and edge_top>=3.0:
                    end=min(3.10,edge_top-.14)
                    kit.block(u-.023,u+.023,1.53,end,.040,.085,ZINC)
                    kit.block(u-.031,u+.031,end-.08,end,.023,.167,IRON)
                    issued.append("service mast")
                clearance.reserve(edge,"electric meter",u-.15,u+.15,.47,min(edge_top-.14,3.15) if mast else 1.53)
        fuel=" ".join(tags.get(k,"") for k in ("heating","heating:energy","energy_source","fuel")).lower()
        if "gas" in fuel:
            u=choose_slot(edge,opts,.30,.25,1.16)
            if u is not None:
                kit.block(u-.175,u+.175,.61,.83,.07,.192,ZINC)
                kit.block(u-.101,u+.101,.69,.79,.19,.245,IRON)
                for x in (u-.18,u+.18):
                    kit.block(x-.019,x+.019,.27,.96,.082,.128,IRON)
                kit.block(u+.17,u+.28,.87,.92,.078,.136,IRON)
                clearance.reserve(edge,"gas regulator",u-.28,u+.28,.25,.98)
                issued.append("gas regulator")
        u=choose_slot(edge,opts,.12,.36,.78)
        if u is not None:
            kit.block(u-.026,u+.026,.44,.59,.018,.124,"metal")
            kit.block(u-.025,u+.025,.43,.482,.105,.15,ZINC)
            kit.block(u-.075,u+.075,.575,.603,.097,.129,IRON)
            clearance.reserve(edge,"hose bib",u-.08,u+.08,.42,.61)
            issued.append("hose bib")
        if absolute is not None and tags.get("heat_pump")!="no" and ("heat_pump" in fuel or "heat pump" in fuel or tags.get("heat_pump")=="yes"):
            u=choose_slot(edge,opts,.45,.10,1.2,lambda u:
                          blocked is None or blocked(footprint(kit,u-.45,u+.45,.08,.69)))
            if u is not None:
                pad=footprint(kit,u-.45,u+.45,.08,.69)
                wet=[ground(*q) for q in pad.exterior.coords]
                if max(wet)-min(wet)<=.12:
                    site=kit_for(edge,group,absolute)
                    site.collision=True
                    y=max(wet)+.14
                    site.block(u-.45,u+.45,y-.16,y,.08,.69,CONCRETE)
                    faced_casing(site,u-.36,u+.36,y,y+.652,.17,.61,ZINC,.014)
                    site.block(u-.36,u+.36,y+.652,y+.67,.17,.225,ZINC)
                    site.block(u-.36,u+.36,y+.652,y+.67,.555,.61,ZINC)
                    for a,b in ((u-.36,u-.18),(u+.18,u+.36)):
                        site.block(a,b,y+.652,y+.67,.225,.555,ZINC)
                    # Recess the dark fan guard within the existing top envelope.
                    site.collision=False
                    d=.39; fan=.145
                    ring=[(u+fan*math.cos(i*math.tau/12),y+.657,d+fan*math.sin(i*math.tau/12))
                          for i in range(12)]
                    for a,b in zip(ring,ring[1:]+ring[:1]):
                        site.surface([(u,y+.657,d),a,b],IRON)
                    for offset in (-.10,-.065,-.03,.005,.04,.075,.11):
                        half=math.sqrt(fan*fan-offset*offset)*.95
                        site.block(u-half,u+half,y+.658,y+.666,d+offset-.005,d+offset+.005,ZINC)
                    site.collision=True
                    site.block(u-.28,u+.28,y+.14,y+.56,.605,.627,IRON)
                    for row in range(8):
                        h=y+.17+row*.047
                        site.block(u-.25,u+.25,h,h+.015,.625,.637,ZINC)
                    if nav is not None:nav.append(pad)
                    if protected is not None:protected.append(pad)
                    clearance.reserve(edge,"heat pump pad",u-.45,u+.45,.10,1.20)
                    issued.append("heat pump")
    if foundation and span>=2.35:
        u=choose_slot(edge,(span*.31,span*.71,span*.50),.29,.18,.54)
        if u is not None and all(ground(*point(kit,at,.075))+.08<datum+.36 for at in (u-.26,u,u+.26)):
            kit.block(u-.24,u+.24,.29,.45,.022,.061,"cutstone")
            kit.block(u-.185,u+.185,.316,.425,.059,.071,IRON)
            for h in (.336,.364,.393):
                kit.block(u-.175,u+.175,h,h+.011,.069,.081,ZINC)
            clearance.reserve(edge,"foundation vent",u-.25,u+.25,.27,.46)
            issued.append("foundation vent")
    if service and absolute is not None and blocked is not None:
        # Surface covers require direct feature evidence. A grating never fabricates an open terrain cut.
        hatch=tags.get("cellar_bulkhead")=="yes"
        well=tags.get("basement:window_well")=="yes" or tags.get("window_well")=="yes"
        if hatch or well:
            treatment="cellar bulkhead" if hatch else "basement well"
            half,far=(.61,1.18) if hatch else (.52,.56)
            u=choose_slot(edge,(span*.67,span*.25,span*.50),half,.02,.91,
                          lambda u:blocked(footprint(kit,u-half,u+half,.045,far)))
            if u is not None:
                pad=footprint(kit,u-half,u+half,.045,far)
                ys=[ground(*pt) for pt in pad.exterior.coords]
                if max(ys)-min(ys)<.15:
                    base=max(ys)+.12
                    site=kit_for(edge,group,absolute);site.collision=True
                    site.block(u-half,u+half,min(ys)-.05,base+.09,.045,far,"cutstone")
                    if hatch:
                        for l,r in ((u-half+.06,u-.012),(u+.012,u+half-.06)):
                            slope_box(site,l,r,(base+.15,base+.23),(base+.06,base+.12),.07,far-.045,IRON)
                        site.block(u+.07,u+.115,base+.167,base+.21,far*.67,far*.76,ZINC)
                    else:
                        site.block(u-half+.05,u+half-.05,base+.090,base+.10,.08,far-.035,IRON)
                        for j in range(9):
                            x=u-half+.075+(2*half-.15)*j/8
                            site.block(x-.009,x+.009,base+.10,base+.116,.083,far-.038,ZINC)
                    if nav is not None:nav.append(pad)
                    if protected is not None:protected.append(pad)
                    clearance.reserve(edge,treatment,u-half,u+half,.02,.91)
                    issued.append(treatment)
    return issued


def air_conditioner(edge, l, r, bottom, top, group, face):
    """A small insert carried by the lower part of its own emitted sash."""
    u=(l+r)*.5
    if r-l<.78 or top-bottom<.78:return False
    kit=kit_for(edge,group,face)
    faced_casing(kit,u-.23,u+.23,bottom-.016,bottom+.27,.073,.30,ZINC,.013)
    kit.block(u-.182,u+.182,bottom+.034,bottom+.224,.298,.317,IRON)
    for i in range(6):
        height=bottom+.048+i*.029
        kit.block(u-.17,u+.17,height,height+.009,.316,.327,ZINC)
    return True
