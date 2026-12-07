import opening_clearance as clearance
"""Rebuild a whole surveyed elevation with the game's existing surface materials."""
import math
import numpy as np
from shapely.geometry import LineString,Point
from upper_facades import build as upper_bays
import measured_elevation


def appearance(image,support,blocked):
    """Sample repeatable opaque surfaces and framing, omitting sky, leaves and traffic."""
    rgb=image.astype(float)
    r,g,b=rgb.transpose(2,0,1)
    mask=(support>.53)&(blocked==0)&~((g>r*1.14)&(g>b*1.12))&~((b>r*1.28)&(b>150))
    swatch=rgb[mask]
    if len(swatch)<400:return {}
    lum=swatch.mean(axis=1)
    light=swatch[(lum>=np.percentile(lum,67))&(lum<=np.percentile(lum,91))]
    dark=swatch[(lum>=np.percentile(lum,12))&(lum<=np.percentile(lum,33))]
    def tone(pixels):return np.median(pixels,axis=0).astype(int).tolist()
    strips=[]
    for i in range(12):
        start,end=i*image.shape[1]//12,(i+1)*image.shape[1]//12
        strip=rgb[:,start:end][mask[:,start:end]]
        if len(strip)<110:continue
        values=strip.mean(axis=1)
        # Trim, foliage and black window openings should not dye a row of brick houses.
        use=strip[(values>=np.percentile(values,45))&(values<=np.percentile(values,85))]
        if len(use):strips.append([(i+.5)/12,tone(use)])
    return dict(body=tone(light),frame=tone(dark),strips=strips)


def elevations(observations,edges,base,*,upper_starts=None):
    """Map measurements from short photo sections back onto complete footprint edges."""
    upper_starts=upper_starts or {}
    grouped={}
    for obs in observations:
        a,b,y,h=obs["sourceWall"]
        mid=Point((a[0]+b[0])*.5,(a[1]+b[1])*.5)
        section=np.subtract(b,a);width=np.linalg.norm(section)
        candidates=[]
        for edge,(_,party) in edges.items():
            if party and edge not in upper_starts:continue
            span=np.subtract(edge[1],edge[0]);length=np.linalg.norm(span)
            if length<3.5 or np.dot(section,span)<.998*width*length:continue
            error=LineString(edge).distance(mid)
            if error<.20:candidates.append((error,edge))
        if not candidates:continue
        edge=min(candidates)[1]
        grouped.setdefault(edge,[]).append(obs)
    layouts={}
    for edge,items in grouped.items():
        raised=upper_starts.get(edge)
        if raised is not None:
            items=[m for m in items if m.get("registeredViews",0)>=2 or m.get("triangulatedTracks",0)>=6]
            if not items:continue
        elif len(items)<2 and not any(m.get("triangulatedTracks",0)>=6 or len(m.get("parts",{}).get("openings",[]))>=3 for m in items):continue
        span=np.subtract(edge[1],edge[0]);length=np.linalg.norm(span);axis=span/length
        rectangles=[];heads=[];door_centers=[];colors=[];frames=[];swatches=[]
        for m in items:
            a,b,y,h=m["sourceWall"];width=math.dist(a,b)
            offset=np.dot(np.subtract(a,edge[0]),axis)
            if m.get("palette"):
                colors.append(m["palette"]["body"]);frames.append(m["palette"]["frame"])
                if m.get("triangulatedTracks",0)>=6:
                    swatches.extend((offset+u*width,tone) for u,tone in m["palette"].get("strips",[]))
            for u,v,w,hh,arch in m.get("openingProfiles",[]):
                l=offset+u*width;bottom=y-base+v*h
                if arch:heads.append([l+w*width*.5,bottom+hh*h])
            shapes=[r[:4] for r in m.get("openingProfiles",[])]
            for u,v,w,hh in [*shapes,*m.get("candidateRects",[])]:
                l=offset+u*width;bottom=y-base+v*h
                rw,rh=w*width,hh*h
                if m.get("triangulatedTracks",0)>=6 and .65<=rw<=1.45 and 1.75<=rh<=2.65 and -.05<=bottom<=.43 and .4<l+rw/2<length-.4:
                    center=round(l+rw*.5,2)
                    if not any(abs(center-u)<1.2 for u in door_centers):door_centers.append(center)
                if .48<=rw<=2.65 and .70<=rh<=2.65 and .3<=rw/rh<=1.8 and .14<l<length-rw-.14:
                    rectangles.append([round(l,3),round(bottom,3),round(rw,3),round(rh,3)])
        # An individual repeated rectangle may be a poster or a sash pane.
        # Aligned neighbors of similar dimensions provide a window-row hypothesis.
        windows=[]
        for l,y,w,h in sorted(rectangles,key=lambda q:(-q[2]*q[3],q[0])):
            center=l+w/2
            if not any(abs(yy-y)<.34 and abs(hh-h)<.38 and .62<ww/w<1.55 and
                       .9<abs(ll+ww/2-center)<6. for ll,yy,ww,hh in rectangles):continue
            if any(abs(center-ll-ww/2)<(w+ww)*.46 and abs(y-yy)<max(h,hh)*.7 for ll,yy,ww,hh in windows):continue
            windows.append([l,y,w,h])
        spacing=[abs((l+w/2)-(ll+ww/2)) for i,(l,y,w,h) in enumerate(windows) for ll,yy,ww,hh in windows[:i]
                 if abs(y-yy)<.34 and 1.55<abs((l+w/2)-(ll+ww/2))<4.9]
        def median(values):return np.median(values,axis=0).astype(int).tolist() if values else None
        finishes=[]
        # Use several metres of consistent observations to separate attached units.
        for start in np.arange(0,length,3.2):
            samples=[tone for u,tone in swatches if start<=u<start+3.2]
            if len(samples)<1:continue
            tint=np.median(samples,axis=0)
            if np.max(np.ptp(np.asarray(samples),axis=0))>100:continue
            finishes.append([round(float(min(length,start+1.6)),2),tint.astype(int).tolist()])
        layouts[edge]=dict(finishes=finishes,archedHeads=heads,windows=windows,entranceCandidates=sorted(door_centers),pitch=round(float(np.percentile(spacing,30)),2) if len(spacing)>=2 else None,
                           body=median(colors),frame=median(frames),views=len({s["page"] for m in items for s in [m,*m.get("supportingViews",[])]}),
                           calibrated=sum(m.get("triangulatedTracks",0)>0 for m in items),sources=[m["page"] for m in items])
        survey=measured_elevation.layout(items,edge,base)
        if raised is not None:
            panes=[p for p in survey.get("parts",[]) if p["kind"]=="window" and not p.get("inferredBay")
                   and not p.get("clipped") and p["box"][1]-.09>=raised]
            if not panes:
                del layouts[edge]
                continue
            survey.update(parts=panes,shopFields=[])
            layouts[edge].update(upperOnly=raised,entranceCandidates=[])
        if survey:
            from ai_fronts import wall_finish
            material=wall_finish(items)
            if material:survey["aiMaterial"]=material
            layouts[edge]["survey"]=survey
    return layouts


def build(edge,profile,height,material,color,home,retail,floors,entrances,estimate_entry,group,face):
    """Solid infill, recessed glass, sill returns and frames in one architectural elevation."""
    a,b=edge;span=math.dist(a,b)
    if height<2.8 or span<3:return
    dx,dz=(b[0]-a[0])/span,(b[1]-a[1])/span;nx,nz=dz,-dx
    part=group("Reconstructed street facades",((a[0]+b[0])*.5,(a[1]+b[1])*.5),False)
    def blend(a,b,f):return tuple(np.clip(np.rint(np.array(a)*(1-f)+np.array(b)*f),0,255).astype(int))
    curtain=material==2 and height>12
    fallback_door=clearance.fit_entry(edge,span*.5,1.12) if estimate_entry else None
    survey=profile.get("survey",{})
    if profile.get("upperOnly") is not None or not curtain and (survey.get("shopFields") or survey.get("parts") or (survey.get("pairedGeometry") and survey.get("fieldSurface") and survey.get("paint"))):
        return measured_elevation.build(edge,profile,height,material,color,entrances,group,face)
    home=home and not retail and not curtain
    wall=blend(color,profile["body"],.74 if curtain else .44) if profile["body"] else color
    trim=blend(wall,(205,201,187),.48 if home else .28)
    frame=blend((54,56,55),profile["frame"],.35) if profile["frame"] else (65,67,66)
    glass=(66,84,90);mat=31 if material==10 else 64+material
    def quad(pts,col,mode):
        face(part,[(a[0]+dx*u+nx*d,y,a[1]+dz*u+nz*d) for u,y,d in pts],[(u,y) for u,y,_ in pts],col,mode,[0,1,2,0,2,3])
    def pane(l,r,lo,hi,d,col,mode=0):
        if r-l>.005 and hi-lo>.005:quad([(l,lo,d),(l,hi,d),(r,hi,d),(r,lo,d)],col,mode)
    def arch_trim(l,r,head,tint):
        half=(r-l)*.5;middle=(l+r)*.5;rise=min(.58,half*.75)
        for i in range(12):
            theta=np.pi*i/12;theta2=np.pi*(i+1)/12
            def shell(t,outer,d):
                return (middle+np.cos(t)*(half+outer),head-rise+np.sin(t)*(rise+outer),d)
            # Fill the corners above the arch with the same masonry as the wall.
            v1=shell(theta,0,.15);v2=shell(theta2,0,.15)
            quad([v2,(v2[0],head+.10,.15),(v1[0],head+.10,.15),v1],tint,mat)
            quad([shell(theta2,0,.175),shell(theta2,.09,.175),shell(theta,.09,.175),shell(theta,0,.175)],trim,65)
    def ledge(l,r,y,thick,depth,col):
        pane(l,r,y,y+thick,depth,col)
        quad([(l,y+thick,depth),(l,y+thick,.02),(r,y+thick,.02),(r,y+thick,depth)],col,0)
        quad([(l,y,.02),(l,y+thick,.02),(l,y+thick,depth),(l,y,depth)],col,0)
        quad([(r,y,depth),(r,y+thick,depth),(r,y+thick,.02),(r,y,.02)],col,0)
    pitch=profile["pitch"] or (2.65 if home else 3.25 if retail else 3.65)
    cols=max(1,round(span/pitch));bay=span/cols
    def panel_color(u):
        if curtain or height>17:return wall
        nearby=[(abs(x-u),tone) for x,tone in profile.get("finishes",[]) if abs(x-u)<3.5]
        if not nearby:return wall
        return blend(color,min(nearby,key=lambda x:x[0])[1],.68)
    story=height/floors if floors and 2.5<=height/floors<=5.5 else 3.15 if home else 3.7
    stories=max(1,round(height/story))
    if curtain:
        street=survey.get("storeys",[])
        if street:
            return measured_elevation.tower(edge,height,story,profile,entrances,estimate_entry,group,face)
        # Continuous pale structural piers and reflective glazing describe a curtain wall.
        # Recess the street entrance and carry the same mullion axes to the roof.
        dark=profile["frame"] or (61,74,80)
        glazing=blend((52,73,85),dark,.50)
        separation=np.clip((np.mean(wall)-np.mean(dark))/155.,0,1)
        pier=max(.17,min(.67,bay*(.10+.075*separation)))
        rail=blend(wall,(202,200,187),.13);step=height/stories
        door_axes=list(entrances) or profile.get("entranceCandidates",[]) or ([fallback_door] if fallback_door is not None else [])
        portals=[]
        for u in door_axes:
            w=min(.90,bay*.41,max(.1,min(u,span-u)))
            portals.append((u-w-.04,u+w+.04,.12,min(2.85,step-.19)+.04))
        def outside_door(l,r,lo,hi,d,col,mode=0):
            for piece in clearance.cut_portals((l,r,lo,hi),portals):pane(*piece,d,col,mode)
        for col in range(cols):
            l,r=col*bay,(col+1)*bay
            outside_door(l,r,.16,height,.028,glazing,23)
            u=l+bay*.5
            outside_door(u-.024,u+.024,.18,height,.052,frame)
            left=l if col==0 else l-pier/2
            outside_door(left,l+pier/2,.12,height,.245,rail,65)
            for _,__,bottom,top in clearance.cut_portals((l+pier/2-.003,l+pier/2+.003,.12,height),portals):
                quad([(l+pier/2,bottom,.245),(l+pier/2,top,.245),(l+pier/2,top,.028),(l+pier/2,bottom,.028)],blend(rail,(74,76,78),.2),65)
        outside_door(span-pier/2,span,.12,height,.245,rail,65)
        for row in range(1,stories+1):
            y=row*step;band=step*(.16+.07*(1-separation))
            outside_door(0,span,y-band,y,.080,rail,65)
            outside_door(0,span,y-band-.055,y-band,.095,frame)
        for u in list(entrances) or profile.get("entranceCandidates",[]) or ([fallback_door] if fallback_door is not None else []):
            w=min(.90,bay*.41,max(.1,min(u,span-u)))
            pane(u-w,u+w,.14,min(2.85,step-.19),.078,frame)
            for side in (-1,1):
                l=u+(-w+.075 if side<0 else .035);r=u+(-.035 if side<0 else w-.075)
                pane(l,r,.32,min(2.62,step-.28),.089,glazing,23)
        return len(profile["windows"])
    # Continue the observed bay scale above the photograph with existing window LOD meshes.
    detail_rows=min(stories,3 if home else 2)
    step=height/stories;cap=step*detail_rows
    doors=list(entrances) or list(profile.get("entranceCandidates",[]))
    if not doors and estimate_entry:
        door=clearance.fit_entry(edge,span*.5,.90)
        if door is not None:doors=[door]
    observed=profile["windows"];detected=len(observed)
    # Weakly surveyed fronts still use a single sash schedule per floor. A
    # rectangle from a partial photograph must not offset one opening mid-row.
    schedules={}
    for i in range(detail_rows):
        base=i*step
        samples=[q for q in observed if base+.24<q[1] and q[1]+q[3]<base+step-.08 and
                 not (i==0 and any(abs(q[0]+q[2]/2-d)<bay*.40 for d in doors))]
        if not samples:continue
        sill,w,h=np.median([[q[1]-base,q[2],q[3]] for q in samples],axis=0)
        arches=sum(any(abs(l+w0/2-x)<min(.45,w0*.35) and abs(y+h0-head)<.38
                       for x,head in profile.get("archedHeads",[])) for l,y,w0,h0 in samples)
        schedules[i]=(sill,w,h,arches*2>len(samples))
    for row in range(detail_rows):
        lo=.12 if row==0 else row*step;hi=(row+1)*step
        default=(step*(.23 if home else .15),min(bay*(.46 if home else .77),1.52 if home else 3.9),
                 min(step*.60,1.85 if home else 3.45),False)
        schedule=schedules.get(row)
        if schedule is None:
            neighbors=[i for i in schedules if not retail or (i==0)==(row==0)]
            schedule=schedules[min(neighbors,key=lambda i:abs(i-row))] if neighbors else default
        sill0,width0,height0,arched=schedule
        sill0=row*step+min(step*.55,max(.25,sill0))
        width0=min(width0,bay*.84)
        height0=min(height0,hi-.14-sill0)
        openings=[]
        if row==0:
            for u in sorted(set(doors)):
                half=min(.55 if home else .825,bay*.38)
                l=max(.015,u-half);r=min(span-.015,u+half)
                if r-l>.35:openings.append((l,r,.18,min(2.54,hi-.14),True))
        for left,right,low,high,_ in openings:
            clearance.reserve(edge,"photo entrance",left-.15,right+.15,low,high+.1)
        doorway_spans=tuple((l,r) for l,r,*_ in openings)
        for c in range(cols):
            center=(c+.5)*bay
            l=max(c*bay+.07,center-width0/2);r=min((c+1)*bay-.07,center+width0/2)
            if any(l<right+.12 and r>left-.12 for left,right in doorway_spans):continue
            head=min(hi-.14,sill0+height0)
            outer=.075+min(.27,(bay-(r-l))*.26) if home and bay>2.15 and np.mean(frame)<98 and r-l<1.75 else .12
            if r-l>.35 and head-sill0>.45 and clearance.window(edge,l-outer,r+outer,sill0-.055,head+.12):
                openings.append((l,r,sill0,head,False))
        openings.sort()
        cursor=0.;front=.145
        for l,r,sill,head,door in openings:
            tint=panel_color((l+r)*.5)
            pane(cursor,l,lo,hi,front,tint,mat)
            pane(l,r,lo,sill,front,tint,mat);pane(l,r,head,hi,front,tint,mat)
            inside=.035
            quad([(l,sill,inside),(l,head,inside),(l,head,front),(l,sill,front)],trim,0)
            quad([(r,sill,front),(r,head,front),(r,head,inside),(r,sill,inside)],trim,0)
            quad([(l,head,front),(l,head,inside),(r,head,inside),(r,head,front)],trim,0)
            pane(l,r,sill,head,inside,frame)
            inset=.085 if door else .065
            pane(l+inset,r-inset,sill+(.55 if door else inset),head-inset,.045,glass,23)
            if arched and not door:
                arch_trim(l,r,head,tint)
            if not door:
                if home and bay>2.15 and np.mean(frame)<98 and r-l<1.75:
                    shutter=min(.27,(bay-(r-l))*.26)
                    for x in (l-shutter-.075,r+.075):
                        pane(max(.02,x),min(span-.02,x+shutter),sill+.01,head-.01,.162,frame)
                    pane(l-.055,l,sill,head,.159,trim)
                    pane(r,r+.055,sill,head,.159,trim)
                if home:pane(l+.05,r-.05,(sill+head)/2-.025,(sill+head)/2+.025,.061,frame)
                if r-l>1.45:pane((r+l)/2-.03,(r+l)/2+.03,sill+.05,head-.05,.061,frame)
                ledge(l-.035,r+.035,sill-.055,.065,.21,trim)
            else:
                pane(l-.085,l,sill,head,.16,trim);pane(r,r+.085,sill,head,.16,trim)
                ledge(l-.15,r+.15,head,.10,.22,trim)
                pane(r-.15,r-.116,sill+.84,min(head,sill+1.18),.07,trim)
            cursor=r
        pane(cursor,span,lo,hi,front,panel_color((cursor+span)*.5),mat)
        ledge(0,span,hi-.11,.105,.18,trim)
    if cap<height-.1:upper_bays(a,b,cap,height,floors,pitch,material,wall,False,group,face,"",0)
    return detected
