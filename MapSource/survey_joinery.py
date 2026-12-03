"""Parameterized cut openings. The front face, jambs and soffit surround actual negative space."""
import json
import opening_clearance as clearance
import math
from pathlib import Path
from functools import lru_cache
from street_carpentry import Elevation

def painted_elevation(edge,facts,group,face):
    kit=Elevation(edge,group,face)
    paint=facts.get("paint") or facts.get("inferredPaint")
    if paint in ("iron","ivory","umber"):
        kit.finishes.update(sashenamel=paint+"enamel",shopbase=paint+"base")
    if facts.get("material")=="buffbrick":kit.finishes["archbrick"]="buffarch"
    return kit

def fabric_cover(kit,left,right,style,cloth):
    import awning_space
    with awning_space.fabric():
        return _fabric_mesh(kit,left,right,style,cloth)

def _fabric_mesh(kit,left,right,style,cloth):
    """Suspended fabric and two metal side arms. Dimensions in sidewalk metres."""
    if style=="dome":
        from shop_sign_parts import dome
        return dome(kit,left,right,cloth)
    reach={"folded":.21,"short":.57,"barrel":1.05}.get(style,1.26)
    high=2.99
    drop={"folded":.09,"short":.24,"barrel":.49}.get(style,.46)
    wall=.24
    def point(t):
        if style=="barrel":
            angle=t*math.pi/2
            return high-drop*(1-math.cos(angle)),wall+reach*math.sin(angle)
        return high-drop*t,wall+reach*t
    count=8 if style=="barrel" else 1
    for i in range(count):
        y,d=point(i/count);yy,dd=point((i+1)/count)
        top=[(left,yy,dd),(left,y,d),(right,y,d),(right,yy,dd)]
        uv=[(u,math.hypot(h-high,z-wall)) for u,h,z in top]
        kit.surface(top,cloth,uv)
        kit.surface([(u,h-.024,z) for u,h,z in reversed(top)],cloth,uv[::-1])
        if style=="barrel":
            for u in (left,right):
                points=[(u,high-drop,d),(u,y-.024,d),(u,yy-.024,dd),(u,high-drop,dd)]
                # The last rib ends at the spring line. Close it with one triangle.
                if i==count-1:points=[points[0],points[1],(u,high-drop,dd)]
                kit.surface(points if u==right else points[::-1],cloth)
    y,d=point(1)
    hems=max(2,round((right-left)/.30))*6 if style=="scalloped" else 1
    for i in range(hems):
        l=left+(right-left)*i/hems;r=left+(right-left)*(i+1)/hems
        def hem(j):return y-.13-(.065*math.sin(math.pi*(j%6)/6) if style=="scalloped" else 0)
        flap=[(l,hem(i),d),(l,y,d),(r,y,d),(r,hem(i+1),d)]
        kit.surface(flap,cloth)
        kit.surface([(u,h,d-.012) for u,h,_ in reversed(flap)],cloth)
    if style!="folded":
        for u in (left+.075,right-.095):
            # A strut and wall bracket are visible from beneath the open canopy.
            kit.block(u-.04,u+.06,y-.17,y-.01,.20,wall+.075,"ironenamel")
            p=[(u,y-.12,wall+.07),(u,y-.085,wall+.07),(u,y-.028,d-.04),(u,y-.062,d-.04)]
            kit.surface(p,"ironenamel")
            kit.surface([(x+.025,h,z) for x,h,z in reversed(p)],"ironenamel")
    return round(reach,2)

def dress_covers(edge,facts,units,group,face):
    kit=Elevation(edge,group,face)
    for spec in facts.get("cloth",[]):
        which=spec.get("unit",0)
        if which>=len(units) or (spec.get("singleOnly") and len(units)!=1):continue
        unit=units[which]
        if unit["use"]!="shop":continue
        l,r=unit["fromM"]+.10,unit["toM"]-.10
        if spec.get("scope")=="door":
            l=max(l,unit["doorM"]-1.02);r=min(r,unit["doorM"]+1.02)
        if r-l<1.0:continue
        reach=fabric_cover(kit,l,r,spec["style"],spec["fabric"])
        unit["awning"]={**spec,"fromM":round(l,2),"toM":round(r,2),"projectionM":reach}

@lru_cache(maxsize=1)
def arch_mesh():
    return json.loads((Path(__file__).with_name("FacadeEvidence")/"arch.json").read_text())

def opening(kit,u,half,sill,spring,rise,cap,back,front,wall,frame,door=False,lights=1,sash=""):
    box=kit.block
    l,r=u-half,u+half
    glass="displayglass"
    # Arched spandrels fill only the area above the aperture. Everything
    # inside the arch remains open down to the separate inset door or sash.
    if rise>.01:
        arc_length=math.pi*(half+rise)/2
        for poly in arch_mesh():
            points=[(u+x*half,spring+h*rise,back+d*(front+.08-back)) for x,h,d in poly["points"]]
            uv=[(s*arc_length,.30+t*(front-back if poly["surface"]=="reveal" else 1)) for s,t in poly["uv"]]
            material=frame if poly["surface"]=="sash" else "archbrick" if poly["surface"]=="archbrick" else wall
            kit.surface(points,material,uv)
        for i in range(16):
            t=math.pi*i/16;k=math.pi*(i+1)/16
            x,y=u+half*math.cos(t),spring+rise*math.sin(t)
            xx,yy=u+half*math.cos(k),spring+rise*math.sin(k)
            kit.surface([(xx,yy,front),(xx,cap,front),(x,cap,front),(x,y,front)],wall)
            kit.surface([(u,spring,back+.005),(xx,yy,back+.005),(x,y,back+.005)],glass)
    else:
        box(l,r,spring,cap,back,front,wall)
    for side in (l,r):
        kit.surface([(side,sill,back),(side,spring,back),(side,spring,front),(side,sill,front)]
                    [::1 if side==r else -1],wall)
    box(l,r,sill,spring,back-.045,back,frame)
    if door:
        # A human-scale door inside a wider vestibule, with separate sidelights.
        leaf=min(.515,half-.10);door_top=min(sill+2.10,spring-.12)
        for a,b in ((l+.065,u-leaf-.07),(u+leaf+.07,r-.065)):
            box(a,b,sill+.32,door_top,back,back+.018,glass)
        box(u-leaf,u+leaf,sill+.06,door_top,back,back+.046,frame)
        box(u-leaf+.078,u+leaf-.078,sill+.54,door_top-.085,back+.046,back+.062,glass)
        box(l+.065,r-.065,door_top+.08,spring-.05,back,back+.018,glass)
        box(u+leaf-.15,u+leaf-.108,sill+.91,sill+1.26,back+.062,back+.135,"cutstone")
        kit.surface([(l,sill,front),(r,sill,front),(r,sill,back),(l,sill,back)],"cutstone")
    else:
        box(l+.055,r-.055,sill+.06,spring-.05,back,back+.012,glass)
        box(l-.075,r+.075,sill-.095,sill,front-.09,front+.10,"cutstone")
        rail=sill+(spring-sill)*.48
        box(l,r,rail,rail+.045,back+.012,back+.048,frame)
        for j in range(1,lights):
            x=l+(r-l)*j/lights
            box(x-.033,x+.033,sill,spring,back+.012,back+.055,frame)
        if sash=="small-pane double sash":
            pale=((200,198,183),0)
            for x in (l,l+(r-l)/3,l+2*(r-l)/3,r):
                kit.surface([(x-.017,sill,back+.064),(x-.017,spring,back+.064),(x+.017,spring,back+.064),(x+.017,sill,back+.064)],pale)
            for y in (sill,sill+(rail-sill)*.5,rail,rail+(spring-rail)*.5,spring-.025):
                kit.surface([(l,y,back+.065),(l,y+.03,back+.065),(r,y+.03,back+.065),(r,y,back+.065)],pale)
        if sash=="6/1":
            cross=(rail+spring)/2
            for j in (1,2):
                x=l+(r-l)*j/3
                box(x-.017,x+.017,rail+.045,cross,back+.016,back+.042,frame)
                box(x-.017,x+.017,cross+.033,spring,back+.016,back+.042,frame)
            box(l,r,cross,cross+.033,back+.012,back+.044,frame)

def upper(edge,top,facts,group,face,pitch=None,height_limit=None):
    kit=painted_elevation(edge,facts,group,face)
    span=kit.span
    wall=facts.get("material","pressedbrick")
    level_count=facts.get("levels",max(2,1+round((top-3.68)/3.5)))
    zones=facts.get("zones",[{"lo":0,"hi":1}])
    if level_count<2 or top<5.55:return 0
    pitch=pitch or (top-3.68)/(level_count-1)
    frame="weathertrim" if facts.get("head")=="round" or facts.get("sash") else "sashenamel"
    count=0
    for zone in zones:
        left,right=zone["lo"]*span,zone["hi"]*span
        n=zone.get("bays",facts.get("bays",max(1,round((right-left)/2.7))))
        # Subdivide the clear opening between pier caps. The outer piers can
        # be set in from the wall ends, so dividing the full wall loses sash.
        grid_l,grid_r=left,right
        for axis in facts.get("pierAxes",[]):
            u=axis*span
            if abs(u-left)<=.40:grid_l=max(grid_l,u+.315)
            if abs(u-right)<=.40:grid_r=min(grid_r,u-.315)
        bay=(grid_r-grid_l)/n
        if bay<.95:
            n=max(1,int((grid_r-grid_l)/1.35))
            bay=(grid_r-grid_l)/n
        end=3.68
        for i in range(level_count-1):
            lo=3.68+i*pitch;hi=min(top,lo+pitch)
            if hi-lo<2.05 or zone.get("blank") or facts.get("coveredUpper"):break
            shape=zone.get("upperHead",facts.get("upperHead")) if i else None
            shape=shape or zone.get("head",facts.get("head","square"))
            sill=lo+.20*pitch;head=min(hi-.26,lo+.82*pitch)
            half=min(bay*.31,1.5 if facts.get("group")==3 else .83)
            rise=min(half,.64) if shape=="round" else min(.31,half*.46) if shape=="segmental" else 0
            prev=left
            for j in range(n):
                u=grid_l+(j+.5)*bay;l,r=u-half,u+half
                observed="bays" in zone or "bays" in facts
                if not clearance.window(edge,l-.075,r+.075,sill-.095,head+.07,observed=observed):continue
                kit.block(prev,l,lo,hi,.005,.22,wall)
                kit.block(l,r,lo,sill,.005,.22,wall)
                opening(kit,u,half,sill,head-rise,rise,hi,.041,.22,wall,frame,lights=facts.get("group",1),sash=facts.get("sash",""))
                prev=r;count+=1
            kit.block(prev,right,lo,hi,.005,.22,wall);end=hi
        kit.block(left,right,end,top,.005,.22,wall)
    if facts.get("pierAxes"):
        from elevation_plan import profile
        for axis in facts["pierAxes"]:
            profile(kit,"pier",span*axis,.12,.24,1,min(top,35)-.12)
        if facts.get("parapetCrown"):
            peak=min(height_limit if height_limit is not None else top+.85,top+1.05)
            rise=max(.48,min(.95,peak-top+.04))
            foot=peak-rise
            center=span*facts["parapetCrown"];width=min(3.4,span*.24)
            profile(kit,"parapet_gable",center,foot,.22,width,rise/.42)
            if facts.get("fanlight"):
                radius=min(width*.19,rise*.57)
                y=foot+.16
                for j in range(12):
                    a=math.pi*j/12;b=math.pi*(j+1)/12
                    kit.surface([(center,y,.45),(center+radius*math.cos(b),y+radius*math.sin(b),.45),(center+radius*math.cos(a),y+radius*math.sin(a),.45)],((81,102,109),23))
                kit.block(center-radius,center+radius,y-.04,y+.01,.42,.48,"limestoneband")
    if facts.get("cornice"):
        for dy,d in ((.27,.29),(.18,.37),(.095,.47)):
            kit.block(0,span,top-dy,top-dy+.09,.02,d,wall if facts["cornice"]=="corbel" else "weathertrim")
    if facts.get("tileBrow"):
        # A shallow, sloping tile skirt along the eave; repeated convex tile
        # laps catch the light even when the street is viewed obliquely.
        n=max(2,round(span/.19))
        for j in range(n):
            l,r=span*j/n,span*(j+1)/n
            for a,b,da,db in ((l,(l+r)/2,0,.042),((l+r)/2,r,.042,0)):
                kit.surface([(a,top-.47,.48+da),(a,top+.05,da),(b,top+.05,db),(b,top-.47,.48+db)],((91,105,89),0))
        kit.block(0,span,top-.53,top-.46,.02,.50,"weathertrim")
    return count

def shop_intervals(w,facts,doors,signs):
    left,right=[f*w for f in facts.get("frontage",(.025,.975))]
    if right-left<3.2:return None
    # Confirmed shop boundaries take precedence. Without them, cluster entry
    # anchors and infer interior divisions, always inset from the party piers.
    anchors=sorted(doors) or sorted(signs)
    centers=[]
    for u in anchors:
        if left+.65<u<right-.65 and (not centers or u-centers[-1]>2.7):centers.append(u)
    if "portal" in facts and not doors:centers=[w*facts["portal"]]
    if not centers:centers=[(left+right)/2]
    bounds=[left]+[(a+b)/2 for a,b in zip(centers,centers[1:])]+[right]
    if facts.get("pairedShopEntries") and right-left>=8 and len(doors)<=3:
        width=right-left
        centers=[left+f*width for f in (.22,.50,.78)]
        for door in doors:
            j=min(range(3),key=lambda i:abs(door-centers[i]))
            if abs(door-centers[j])<width*.09:centers[j]=door
        bounds=[left,left+.425*width,left+.575*width,right]
    observed=facts.get("storeLimit")
    if facts.get("photoSplit") and observed and w>=7.2:
        cut=w*observed
        bounds=[left,cut,right]
        centers=[min((d for d in doors if a+.86<d<b-.86),key=lambda d:abs(d-(a+b)/2),default=(a+b)/2)
                 for a,b in zip(bounds,bounds[1:])]
    if observed and len(centers)==1 and min(observed,1-observed)*w>3.6:
        cut=w*observed
        if abs(centers[0]-cut)>.9:
            centers=sorted([centers[0],(left+cut)/2 if centers[0]>cut else (cut+right)/2])
            bounds=[left,cut,right]
    if observed and len(centers)==2 and centers[0]+1<w*observed<centers[1]-1:bounds[1]=w*observed
    intervals=[]
    for i,(a,b,u) in enumerate(zip(bounds,bounds[1:],centers)):
        private=facts.get("pairedShopEntries") and i==1 and len(centers)==3
        margin=.47 if private else .85
        if b-a<2*margin+.10:return None
        u=min(b-margin,max(a+margin,u))
        intervals.append((a,b,u))
    return intervals

def storefront(edge,facts,doors,signs,group,face,*,wall_finish=None,metric_wall=False,
               display=None):
    from elevation_plan import display_profile, window_display
    display=display or display_profile(facts,(),None,edge)
    kit=painted_elevation(edge,facts,group,face);w=kit.span
    wall=facts.get("material",wall_finish or "pressedbrick")
    if metric_wall and "material" not in facts:kit.metric_field=wall
    intervals=shop_intervals(w,facts,doors,signs)
    if not intervals:return None
    if clearance.attached(edge) and not (facts.get("pairedShopEntries") or "portal" in facts):
        fitted=[]
        for a,b,u in intervals:
            if not any(abs(door-u)<.18 for door in doors):
                outer=min(1.05,(b-a)*.5-.11)+.08
                u=clearance.fit_entry(edge,u,outer,a,b)
                if u is None:return None
            fitted.append((a,b,u))
        intervals=fitted
    for axis in facts.get("pierAxes",[]):
        clearance.reserve(edge,"structural pier",w*axis-.275,w*axis+.275,.12,35)
    for i,(a,b,u) in enumerate(intervals):
        private=facts.get("pairedShopEntries") and i==1 and len(intervals)==3
        radius=min(.48 if private else 1.05,u-a-.11,b-u-.11)
        crown=facts.get("entryCrown")=="pediment"
        outer=max(radius,.82*min(1.28,radius*1.7)) if crown else radius
        clearance.reserve(edge,"shop entrance",u-outer,u+outer,.12,3.50 if crown or facts.get("entryHead")=="round" else 2.84)
    left,right=intervals[0][0],intervals[-1][1]
    kit.block(0,left,.12,3.68,-.30,.22,wall)
    kit.block(right,w,.12,3.68,-.30,.22,wall)
    for i,(a,b,u) in enumerate(intervals):
        private=facts.get("pairedShopEntries") and i==1 and len(intervals)==3
        radius=min(.48 if private else 1.05,u-a-.11,b-u-.11)
        arch=facts.get("entryHead")=="round"
        depth=sum(facts["recess"])/2 if "recess" in facts else .42
        for l,r in ((a,u-radius),(u+radius,b)):
            if r-l<.08:continue
            if private:
                kit.block(l,r,.12,3.68,-.30,.22,wall)
                continue
            if arch and r-l>1.55:
                mid=(l+r)/2;hw=min(.63,(r-l)*.30)
                kit.block(l,mid-hw,.12,3.68,-.17,.22,wall)
                kit.block(mid+hw,r,.12,3.68,-.17,.22,wall)
                kit.block(mid-hw,mid+hw,.12,.50,-.17,.22,wall)
                if clearance.window(edge,mid-hw,mid+hw,.50,2.77):
                    opening(kit,mid,hw,.50,2.35,.40,3.68,-.22,.22,wall,"sashenamel")
                else:kit.block(mid-hw,mid+hw,.5,3.68,-.22,.22,wall)
                continue
            post=wall if arch else "sashenamel"
            if r-l<=.20:
                kit.block(l,r,.12,3.68,-.35,.22,post)
                continue
            kit.block(l,l+.10,.12,3.68,-.35,.22,post)
            kit.block(r-.10,r,.12,3.68,-.35,.22,post)
            l+=.10;r-=.10
            kit.block(l,r,.12,.77,-.38,.10,wall if facts.get("bulkhead")=="brick" else "shopbase")
            kit.block(l,r,.77,.84,-.38,.16,"cutstone")
            if not clearance.window(edge,l,r,.84,2.92):
                # A pier can touch the outside edge of a broad shop window.
                # Keep the unobstructed display inside the adjoining posts.
                bounds=clearance.free_span(edge,l,r,.84,2.92)
                if not bounds:
                    kit.block(l,r,.84,3.68,-.3,.22,wall);continue
                new_l,new_r=bounds
                kit.block(l,new_l,.84,2.92,-.3,.22,wall)
                kit.block(new_r,r,.84,2.92,-.3,.22,wall)
                l,r=new_l,new_r
            window_display(kit,l,r,.84,2.92,-.60,display,pane=-.20)
            n=max(1,round((r-l)/1.65))
            for j in range(1,n):
                x=l+(r-l)*j/n;kit.block(x-.035,x+.035,.84,2.92,-.30,.015,"sashenamel")
            for j in range(n):
                start=l+(r-l)*j/n+(.035 if j else 0)
                end=l+(r-l)*(j+1)/n-(.035 if j<n-1 else 0)
                kit.block(start,end,2.45,2.51,-.30,-.16,"sashenamel")
            kit.block(l,r,2.92,3.68,-.38,.22,wall if arch else "sashenamel")
        opening(kit,u,radius,.16,2.50 if arch else 2.84,.76 if arch else 0,3.68,-depth,.22,wall,"sashenamel",door=True)
        if facts.get("entryCrown")=="pediment":
            from elevation_plan import entry_crown
            entry_crown(kit,u,2.68,min(1.28,radius*1.7))
        elif not arch:kit.block(a+.12,b-.12,3.42,3.55,.02,.30,"weathertrim")
    return [{"fromM":round(a,2),"toM":round(b,2),"doorM":round(u,2),
             "use":"upstairs entry" if facts.get("pairedShopEntries") and i==1 and len(intervals)==3 else "shop",
             "depthM":round(sum(facts["recess"])/2 if "recess" in facts else .42,2)} for i,(a,b,u) in enumerate(intervals)]

