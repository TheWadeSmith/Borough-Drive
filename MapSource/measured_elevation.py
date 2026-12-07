"""Assemble corroborated street-side building parts and construct their mesh in wall coordinates."""
import math
import opening_clearance as clearance
import numpy as np
import mapbox_earcut as earcut
from shapely.geometry import Polygon, box
from shapely.geometry.polygon import orient
from shapely.ops import unary_union
import window_rows


def overlap(a,b):
    return max(0,min(a[2],b[2])-max(a[0],b[0]))*max(0,min(a[3],b[3])-max(a[1],b[1]))


def layout(items,edge,base):
    a,b=map(np.asarray,edge);width=np.linalg.norm(b-a);axis=(b-a)/width
    openings=[];samples=[];courses=[];coverage=[];storeys=[];calibrated={};features=[]
    shop_fields=[]
    for item in sorted(items,key=lambda m:(m.get("triangulatedTracks",0),len(m.get("parts",{}).get("openings",[]))),reverse=True):
        section=item.get("parts")
        if not section:continue
        left=np.dot(np.subtract(section["start"],a),axis);bottom=section["base"]-base
        def rect(bounds):
            l,lo,r,hi=bounds
            return [round(max(0,left+l),3),round(max(.12,bottom+lo),3),
                    round(min(width,left+r),3),round(bottom+hi,3)]
        area_seen=rect([0,0,section["width"],section["height"]])
        coverage.append(area_seen)
        calibrated_views=calibrated.setdefault(item["page"],[])
        reliable=item.get("triangulatedTracks",0)>=6
        incoming=[]
        for part in section["openings"]:
            bounds=rect(part["box"])
            inside=any(l-.45<=(bounds[0]+bounds[2])/2<=r+.45 and lo-.45<=(bounds[1]+bounds[3])/2<=hi+.45
                       for l,lo,r,hi in calibrated_views)
            if not reliable and inside:continue
            if bounds[2]-bounds[0]>.35 and bounds[3]-bounds[1]>.39:
                kind="window" if part["kind"]=="door" and bounds[1]>1.65 else part["kind"]
                incoming.append(dict(part,box=bounds,kind=kind))
        if reliable:calibrated_views.append(area_seen)
        dx,dy=window_rows.registration(openings,incoming)
        for part in incoming:
            l,lo,r,hi=part["box"]
            if l+dx<-.18 or r+dx>width+.18:continue
            part["box"]=[max(.015,l+dx),max(.13,lo+dy),min(width-.015,r+dx),hi+dy]
            if part["box"][3]-part["box"][1]>.35:openings.append(part)
        shop = section.get("shopField")
        if shop:
            bounds=rect(shop["box"])
            if bounds[2]-bounds[0]>.65 and not any(overlap(bounds,prior["box"]) for prior in shop_fields):
                shop_fields.append(dict(shop,box=bounds,boardJoints=[left+x for x in shop.get("textureEvidence",{}).get("measuredJointPositionsM",[])],covers=[
                    dict(cover,box=rect(cover["box"])) for cover in shop.get("covers",[])]))
        for x,col in section["paint"]:samples.append((left+x+dx,col))
        for l,lo,r,hi,col in section["bands"]:courses.append((rect([l+dx,lo+dy,r+dx,hi+dy]),col))
        # Awnings, balconies and pilasters the AI saw; overlapping photos repeat them.
        for feature in section.get("aiFeatures",[]):
            if not feature.get("colour"):continue
            l,lo,r,hi=feature["box"];bounds=rect([l+dx,lo+dy,r+dx,hi+dy])
            if bounds[2]-bounds[0]<.1 or bounds[3]-bounds[1]<.1:continue
            area=(bounds[2]-bounds[0])*(bounds[3]-bounds[1])
            if any(f["kind"]==feature["kind"] and overlap(f["box"],bounds)>.4*area for f in features):continue
            features.append(dict(feature,box=bounds))
        for detail in section.get("storeys",[]):
            storeys.append({**detail,"l":left+detail["l"],"r":left+detail["r"],"y":bottom+detail["y"],
                            "axes":[[left+x,spacing] for x,spacing in detail.get("axes",[])]})
    if not coverage:return {}
    paired=all(item.get("parts",{}).get("pairedGeometry") for item in items)
    def area(q):
        l,lo,r,hi=q
        return (hi-lo)*(r-l)
    kept=[]
    def merged_panes(part):
        l,lo,r,hi=part["box"];width=r-l
        if width<1.8:return False
        # A low-resolution mask can swallow two sashes and the pier between them.
        centers=[(a+b)*.5 for q in openings for a,y,b,t in [q["box"]] if q is not part
                 and b-a<width*.70 and l-.1<(a+b)*.5<r+.1 and min(hi,t)-max(lo,y)>.62*min(hi-lo,t-y)]
        return len(centers)>=2 and max(centers)-min(centers)>max(.72,width*.38)
    for part in sorted((q for q in openings if not merged_panes(q)),key=lambda p:(not p["clipped"],area(p["box"])),reverse=True):
        bounds=part["box"]
        if all(overlap(bounds,q["box"])<.34*min(area(bounds),area(q["box"])) for q in kept):
            kept.append(part)
    # A meeting rail can separate the segmenter's transom from the lower sash.
    for lower in list(kept):
        if lower not in kept:continue
        l,lo,r,hi=lower["box"]
        if r-l>2.1 or hi-lo<.9:continue
        for upper in list(kept):
            ul,ub,ur,ut=upper["box"]
            if upper is lower or abs(l-ul)+abs(r-ur)>.58 or not -.04<ub-hi<.61 or not .22<ut-ub<1.22:continue
            lower["box"]=[l,lo,r,ut];lower["rise"]=max(upper["rise"],lower["rise"])
            lower["barsY"]=[round((hi-lo)/(ut-lo),3)]
            kept.remove(upper);break
    bands=[]
    for bounds,col in sorted(courses,key=lambda q:-area(q[0])):
        if bounds[2]-bounds[0]<.5:continue
        if all(overlap(bounds,old)<.50*min(area(bounds),area(old)) for old,_ in bands):
            bands.append((bounds,col))
    # Use color change points, with several neighbouring samples on each side.
    # Grouping RGB strips individually would paint every window shadow onto the wall.
    finishes=[]
    if samples:
        xs=np.arange(.24,width,.48);colors=[]
        for x in xs:
            local=[tone for u,tone in samples if abs(u-x)<.65]
            colors.append(np.median(local,axis=0) if local else None)
        groups=[];group=[]
        for i,v in enumerate(colors):
            if v is None:
                if group:groups.append(group);group=[]
                continue
            if group:
                ref=np.median([colors[j] for j in group],axis=0)
                following=[z for z in colors[i:i+4] if z is not None]
                aft=np.median(following,axis=0)
                # Compare chroma separately so shade does not masquerade as a new property.
                def delta(x,y):
                    d=x-y
                    return np.linalg.norm(d-d.mean())+abs(d.mean())*.34
                if len(group)>=4 and delta(ref,v)>15 and delta(ref,aft)>15:
                    groups.append(group);group=[]
            group.append(i)
        if group:groups.append(group)
        for inds in groups:
            if len(inds)<3:continue
            col=np.median([colors[i] for i in inds],axis=0).astype(int).tolist()
            finishes.append([round(max(0,xs[inds[0]]-.24),3),round(min(width,xs[inds[-1]]+.24),3),col])
    if paired:
        # Short interruptions usually coincide with architectural trim, a shadow
        # or an aperture. Interpolate only inside the photographed wall section.
        regions=[]
        for l,r,col in finishes:
            if regions:
                left,last,previous,votes=regions[-1]
                diff=np.subtract(col,previous)
                chroma=np.linalg.norm(diff-diff.mean())
                if l-last<2.2 and chroma<21 and abs(diff.mean())<43:
                    votes.append((r-l,col))
                    tone=np.average([v for _,v in votes],weights=[w for w,_ in votes],axis=0)
                    regions[-1]=[left,r,tone.round().astype(int).tolist(),votes]
                    continue
            regions.append([l,r,col,[(r-l,col)]])
        for region in regions:
            for l,_,r,_ in coverage:
                if 0<=region[0]-l<=.88:region[0]=l
                if 0<=r-region[1]<=.88:region[1]=r
        finishes=[v[:3] for v in regions]
        kept=window_rows.align_rows(kept,width)
        for part in kept:part["unitBounds"]=[0.,width]
        return dict(parts=kept,paint=finishes,bands=bands,coverage=coverage,storeys=storeys,
                    rowFit=2,pairedGeometry=True,shopFields=shop_fields,aiFeatures=features,
                    fieldSurface="smooth pale render" if all(item.get("parts",{}).get("fieldSurface")=="smooth pale render" for item in items) else None,unmeasured="unknown within the photographed face")
    fitted,bands=window_rows.fit_frontage(kept,bands,finishes,width)
    return dict(parts=fitted,paint=finishes,bands=bands,coverage=coverage,storeys=storeys,rowFit=2,aiFeatures=features)


def pigment(tone):
    # Estimate diffuse daylight colour from a street exposure; preserve channel ratios.
    return np.uint8(np.clip(np.array(tone)*1.26+9,0,246)).tolist()


def arch(l,r,lo,hi,rise):
    if rise<.065:return [(l,lo),(l,hi),(r,hi),(r,lo)]
    half=(r-l)/2;rise=min(rise,half*1.2,(hi-lo)*.6)
    return [(l,lo)]+[(l+half-half*math.cos(i*math.pi/16),hi-rise+rise*math.sin(i*math.pi/16)) for i in range(17)]+[(r,lo)]


def polygons(geom):
    if geom.is_empty:return
    if geom.geom_type=="Polygon":
        yield geom
    elif geom.geom_type in ("MultiPolygon","GeometryCollection"):
        for child in geom.geoms:yield from polygons(child)


class Front:
    def __init__(self,edge,group,face):
        a,b=edge;self.a=a;self.dx,self.dz=np.subtract(b,a)/math.dist(a,b);self.emit=face
        self.edge=edge;self.groups=group;self.vertical_grain=False
        self.group=group("Reconstructed street facades",np.mean(edge,axis=0),False)

    def finish(self,key):
        result=Front(self.edge,self.groups,self.emit)
        result.group=self.groups("District finish "+key,np.mean(self.edge,axis=0),False)
        return result

    def face(self,points,color,mode,indices=(0,1,2,0,2,3)):
        dx,dz=self.dx,self.dz;a=self.a
        uv=[(u,y) for u,y,d in points]
        if len(points)==4:
            # Carry the physical texture scale around reveals and across soffits.
            u0,y0,d0=points[0];spanD=max(p[2] for p in points)-min(p[2] for p in points)
            if spanD>.001:
                du=max(p[0] for p in points)-min(p[0] for p in points)
                dy=max(p[1] for p in points)-min(p[1] for p in points)
                uv=[(u0+d-d0,y) if dy>du else (u,y0+d-d0) for u,y,d in points]
        if self.vertical_grain:uv=[(v,-u) for u,v in uv]
        self.emit(self.group,[(a[0]+dx*u+dz*d,y,a[1]+dz*u-dx*d) for u,y,d in points],uv,color,mode,indices)

    def fill(self,shape,d,color,mode=0):
        for poly in polygons(shape):
            if poly.area<.0003:continue
            poly=orient(poly,sign=1)
            rings=[np.array(r.coords[:-1]) for r in [poly.exterior,*poly.interiors]]
            coords=np.concatenate(rings)
            idx=earcut.triangulate_float64(coords,np.uint32(np.cumsum([len(r) for r in rings])))
            self.face([(u,y,d) for u,y in coords],color,mode,idx.reshape(-1,3)[:,::-1].flatten().tolist())

    def pane(self,l,r,lo,hi,d,col,mode=0):
        if r-l>.005 and hi-lo>.005:self.face([(l,lo,d),(l,hi,d),(r,hi,d),(r,lo,d)],col,mode)

    def shelf(self,l,r,lo,hi,front,back,col):
        self.pane(l,r,lo,hi,front,col)
        self.face([(l,hi,front),(l,hi,back),(r,hi,back),(r,hi,front)],col,0)
        self.face([(l,lo,back),(l,hi,back),(l,hi,front),(l,lo,front)],col,0)
        self.face([(r,lo,front),(r,hi,front),(r,hi,back),(r,lo,back)],col,0)


def build(edge,profile,height,material,color,entrances,group,face):
    """Carve actual opening outlines out of each street-side finish plane."""
    span=math.dist(*edge);data=profile["survey"];front=Front(edge,group,face)
    upper_only=profile.get("upperOnly")
    if data.get("rowFit")!=2:
        fitted,adjusted=window_rows.fit_frontage(data["parts"],data["bands"],data["paint"],span)
        data=dict(data,parts=fitted,bands=adjusted,rowFit=2)
    observations=data["parts"]
    parts=[dict(p) for p in observations if p["kind"]!="door" or not entrances or
           any(abs((p["box"][0]+p["box"][2])/2-x)<1 for x in entrances)]
    for x in entrances:
        nearby=next((p for p in parts if p["kind"]=="door" and abs((p["box"][0]+p["box"][2])/2-x)<1),None)
        if nearby:
            l,lo,r,hi=nearby["box"];nearby["box"]=[x-(r-l)/2,lo,x+(r-l)/2,hi];continue
        bounds=[max(.015,x-.51),.18,min(span-.015,x+.51),2.46]
        parts=[p for p in parts if not overlap(p["box"],bounds)]
        parts.append(dict(kind="door",box=bounds,trim=[140,133,117],tone=[68,66,60],rise=0,barsX=[],barsY=[],shutters=False))
    paired=data.get("pairedGeometry",False)
    # Every row shares one window design, also on paired-photo fronts: the
    # measured size and position stay, small per-sash differences do not.
    window_rows.consistent_sashes(parts,data["paint"],span)
    # A hidden storey inherits the surveyed bay axes in its own frontage.
    units={}
    for part in parts:
        if part["kind"]=="window" and not paired and upper_only is None:
            units.setdefault(tuple(part.get("unitBounds",(0.,span))),[]).append(part)
    for unit,openings in units.items():
        floors=[row for row in window_rows.rows(openings) if not row["basement"]]
        floors.sort(key=lambda row:np.median(row["levels"]))
        if not floors:continue
        sills=[float(np.median([p["box"][1] for p in row["items"]])) for row in floors]
        gaps=np.diff(sills)
        observed=gaps[(gaps>=2.5)&(gaps<=5.2)]
        typical=float(np.median([p["box"][3]-p["box"][1] for p in openings]))
        step=float(np.median(observed)) if len(observed) else max(2.85,min(4.1,typical+1.38))
        def complete(row,delta):
            for item in row["items"]:
                l,lo,r,hi=item["box"];bounds=[l,lo+delta,r,hi+delta]
                if bounds[1]<.38 or bounds[3]>height-.19:continue
                if any(overlap([l-.12,bounds[1]-.12,r+.12,bounds[3]+.12],p["box"]) for p in parts):continue
                parts.append(dict(item,box=bounds,inferredBay=True))
        for i,gap in enumerate(gaps):
            if gap<step*1.70:continue
            count=round(gap/step)
            for level in range(1,count):complete(floors[i],gap*level/count)
        for offset in np.arange(step,height-sills[-1],step):complete(floors[-1],offset)
        for offset in np.arange(step,sills[0]-.34,step):complete(floors[0],-offset)
    faces=[];holes=[]
    for part in sorted(parts,key=lambda v:(v["kind"]!="door",bool(v.get("inferredBay")))):
        l,lo,r,hi=part["box"]
        if hi-height>min(.32,(hi-lo)*.20):continue
        l=max(.015,l);r=min(span-.015,r);lo=max(.14,lo);hi=min(height-.035,hi)
        if r-l<.3 or hi-lo<.34:continue
        if part["kind"]=="door":
            if part.get("approachRise") is not None:
                lo=min(lo,max(.14,part["approachRise"]+.10))
            center=(l+r)*.5
            half=(r-l)*.5
            if part.get("hood"):
                hood,crest,hoodrise=part["hood"];foot=hi+crest-hoodrise
                def room(low,high,desired):
                    for other in parts:
                        if other is part or other["kind"]=="door":continue
                        x,y,u,t=other["box"]
                        if low>t+.16 or high<y-.13:continue
                        if u<=l:desired=min(desired,center-u-.135)
                        if x>=r:desired=min(desired,x-center-.135)
                    return max(half+.08,desired)
                jamb=room(lo,foot,half+.38)
                hood=room(foot-.075,hi+crest,hood)
                part=dict(part,jambHalf=jamb,hood=[hood,crest,hoodrise])
                clearance.reserve(edge,"entry jambs",center-jamb,center+jamb,lo,foot-.07)
                # Reserve the curved top in strips so its empty corners remain
                # available beside the sills of windows on the next floor.
                for i in range(8):
                    a=-1+i*.25;b=a+.25;u=max(0,a,-b)
                    clearance.reserve(edge,"entry crown",center+a*hood,center+b*hood,
                                      foot-.07,hi+crest-hoodrise*u*u+.01)
            clearance.reserve(edge,"measured entrance",l-.10,r+.10,.12,hi+.08)
        else:
            outer=.055+min(.34,(r-l)*.36) if part.get("shutters") else .085
            if not clearance.window(edge,max(0,l-outer),min(span,r+outer),lo-.09,hi+.12,
                                    observed=not part.get('inferredBay')):continue
        shape=Polygon(arch(l,r,lo,hi,part["rise"]))
        faces.append((part,shape));holes.append(shape)
    cut=unary_union(holes)
    from ai_fronts import finish_tile
    finishes=data["paint"]
    boundaries=sorted({0.,span,*[min(span,max(0,v)) for l,r,_ in finishes for v in [l,r]]})
    for l,r in zip(boundaries,boundaries[1:]):
        u=(l+r)/2
        match=next((col for a,b,col in finishes if a-.01<=u<=b+.01),None)
        mode=31 if material==10 else 64+material
        if match:
            red,green,blue=match
            if material in (1,3,13) and (green>=red*.94 or red-blue>1.7*max(8,red-green)):
                mode=77
        wall=pigment(match) if match else color
        if match and mode>=64:mode+=32
        # A measured smooth render wins; otherwise the AI's reading of the wall material picks the texture.
        ai_tile=finish_tile(data.get("aiMaterial"),match) if match else None
        field=(front.finish("limestucco") if match and data.get("fieldSurface")=="smooth pale render" and len(finishes)==1
               else front.finish(ai_tile) if ai_tile else front)
        field.fill(box(l,upper_only if upper_only is not None else .10,r,height).difference(cut),.205,wall,mode)
    from shopfront_survey import build_shop, wood_finish
    for shop in data.get("shopFields",[]):
        build_shop(front,shop,cut,height)
    for part,shape in faces:
        l,lo,r,hi=shape.bounds;rise=part["rise"];door=part["kind"]=="door"
        trim=pigment(part["trim"]);tone=pigment(part["tone"])
        entry=bool(part.get("entryEvidence"));hood=part.get("hood")
        back=.020 if entry or part["kind"]=="shop_recess" else .064
        border=min(.09,(r-l)*.08);inside=shape.buffer(-border,join_style=2)
        if inside.is_empty:continue
        masonry=front.finish("cutstone") if hood and len(part.get("jambJoints",[]))>=2 else front
        shop_key=next((wood_finish(field) for field in data.get("shopFields",[])
                       if field["box"][0]-.08<=(l+r)*.5<=field["box"][2]+.08
                       and hi<=field["box"][3]+.05),None)
        if shop_key:masonry=front.finish(shop_key)
        upright=masonry
        if shop_key:
            upright=front.finish(shop_key)
            upright.vertical_grain=True
        loop=list(shape.exterior.coords)
        for (x,y),(u,v) in zip(loop,loop[1:]):
            reveal=upright if abs(v-y)>abs(u-x) else masonry
            reveal.face([(x,y,back),(x,y,.207),(u,v,.207),(u,v,back)],trim,0)
        upright.fill(shape.difference(inside),back+.002,trim)
        # Glazing is set back from the trim; the sampled colour separates dark glass from pale sashes.
        front.fill(inside,back-.012,tone,0 if door or part["kind"]=="shop_recess" else 23)
        if rise>.10 or door:
            surround=shape.buffer(.09 if rise>.15 else .055,join_style=2).difference(shape)
            front.fill(surround,.223,trim)
        if hood:
            half,crest,hoodrise=hood;center=(l+r)*.5;top=hi+crest;foot=top-hoodrise
            left=max(.01,center-half);right=min(span-.01,center+half)
            stone=pigment(part.get("stoneTone",part["trim"]))
            jamb=part["jambHalf"]
            panel=box(center-jamb,lo,center+jamb,foot).difference(shape)
            masonry.fill(panel,.252,stone)
            for poly in polygons(panel):
                for ring in [poly.exterior,*poly.interiors]:
                    for (x,y),(u,v) in zip(ring.coords, list(ring.coords)[1:]):
                        masonry.face([(x,y,.205),(x,y,.252),(u,v,.252),(u,v,.205)],stone,0)
            xs=np.linspace(left,right,25)
            outline=[(u,top-hoodrise*((u-center)/half)**2) for u in xs]
            cap=Polygon([(left,foot-.035),*outline,(right,foot-.035)])
            masonry.fill(cap,.286,stone)
            for level in part.get("jambJoints",[]):
                v=lo+level
                if v>=hi-rise-.06:continue
                for x,u in ((center-jamb,l),(r,center+jamb)):
                    front.pane(x,u,v-.005,v+.005,.253,trim)
                    inner=l if u==l else r
                    front.face([(inner,v-.005,.025),(inner,v+.005,.025),(inner,v+.005,.252),(inner,v-.005,.252)],trim,0)
            lip=pigment([min(242,c+9) for c in part["trim"]])
            masonry.shelf(left,right,foot-.065,foot+.015,.35,.245,lip)
            for (x,y),(u,v) in zip(outline,outline[1:]):
                masonry.face([(x,y-.06,.337),(x,y,.337),(u,v,.337),(u,v-.06,.337)],lip,0)
                masonry.face([(x,y,.337),(x,y,.25),(u,v,.25),(u,v,.337)],trim,0)
        if door:
            front.pane(l+.11,r-.11,lo+.12,lo+(hi-lo)*.53,.072,tone)
            if part.get("glazingPanel"):
                x,y,u,v=part["glazingPanel"];pw=r-l;ph=hi-lo
                glazed=inside.intersection(box(l+x*pw,lo+y*ph,l+u*pw,lo+v*ph))
                front.fill(glazed.difference(glazed.buffer(-.028,join_style=2)),.083,trim)
                front.fill(glazed.buffer(-.028,join_style=2),.081,[99,113,115],23)
            if part.get("pairedLeaves"):
                mid=(l+r)*.5;stile=[min(245,c+10) for c in tone]
                front.fill(inside.intersection(box(mid-.023,lo,mid+.023,hi)),.079,stile)
                for x,u in ((l+.10,mid-.075),(mid+.075,r-.10)):
                    inset=box(x,lo+.17,u,lo+(hi-lo)*.64)
                    front.fill(inset.difference(inset.buffer(-.033)),.081,stile)
            front.pane(r-.17,r-.134,lo+.83,min(hi-.10,lo+1.12),.085,[167,157,132])
            if .25<lo<1.42:
                steps=max(1,round((lo-.13)/.17))
                for j in range(steps):
                    top=.13+(lo-.13)*(j+1)/steps
                    front.shelf(l-.14,r+.14,.12,top,.27+(steps-j)*.25,.07,trim)
        elif part["kind"]!="shop_recess":
            masonry.shelf(l-.08,r+.08,max(.11,lo-.09),lo+.015,.31,.06,trim)
        bars=part["barsX"];rails=part["barsY"]
        for x in bars:
            u=l+(r-l)*x
            front.fill(inside.intersection(box(u-.017,lo,u+.017,hi)),.075,trim)
        for y in rails:
            v=lo+(hi-lo)*y
            front.fill(inside.intersection(box(l,v-.022,r,v+.022)),.076,trim)
        if part.get("shutterCover"):
            # Closed leaves occupy the measured aperture. Repeated louvres are
            # an inferred surface treatment; hinges and opening angle are unknown.
            mid=(l+r)/2
            for x,u in ((l,mid-.022),(mid+.022,r)):
                leaf=inside.intersection(box(x,lo,u,hi))
                front.fill(leaf,.095,trim)
                for v in np.arange(lo+.14,hi-.10,.11):
                    front.fill(leaf.intersection(box(x+.035,v,u-.035,v+.018)),.102,tone)
        if part.get("shutters"):
            w=min(.34,(r-l)*.36)
            for a,b in [(max(0,l-w-.055),l-.055),(r+.055,min(span,r+w+.055))]:
                front.pane(a,b,lo,hi,.238,[53,51,46])
    # Every window already has a modeled sill. A short band earns a separate
    # lintel only when the same detail is visible over multiple bays in the row.
    lintels={}
    for (l,lo,r,hi),tone in data["bands"]:
        if hi>height or lo<(upper_only if upper_only is not None else .12) or hi<=lo+.02:continue
        if r-l<3.5:
            for part,shape in faces:
                a,_,b,head=shape.bounds
                if part["kind"]!="window" or abs(l+r-a-b)>.45 or abs(lo-head)>.22:continue
                if not .80<(r-l)/(b-a)<1.55:continue
                key=(tuple(part["unitBounds"]),round(head,2))
                lintels.setdefault(key,{})[round((a+b)/2,2)]=(min(.19,hi-lo),tone)
            continue
        if any(overlap((l,lo,r,hi),s.bounds)>.04 for _,s in faces):continue
        thick=min(hi-lo,.32);tone=pigment(tone)
        front.shelf(l,r,hi-thick,hi-.035,.285,.195,tone)
        front.shelf(max(0,l-.026),min(span,r+.026),hi-.035,hi,.33,.195,tone)
    for part,shape in faces:
        if part["kind"]!="window":continue
        l,_,r,head=shape.bounds
        sightings=lintels.get((tuple(part["unitBounds"]),round(head,2)),{})
        if len(sightings)<2:continue
        thickness=float(np.median([t for t,_ in sightings.values()]))
        if head+thickness>height:continue
        tone=pigment(np.median([c for _,c in sightings.values()],axis=0))
        front.shelf(max(0,l-.075),min(span,r+.075),head,head+thickness,.30,.195,tone)
    if data.get("aiFeatures"):
        from facade_features import draw
        floor=upper_only if upper_only is not None else 0.
        shown=[f for f in data["aiFeatures"] if f["box"][1]>=floor-.05]
        profile["aiFeaturesDrawn"]=draw(front,shown,[s.bounds for _,s in faces],height,span)
    if paired or upper_only is not None:
        profile["renderedOpenings"]=[dict(kind=p["kind"],box=[round(x,3) for x in shape.bounds],
            rise=round(p["rise"],3),source=p.get("entryEvidence") or p.get("evidence") or "mapped entrance",
            hood=p.get("hood"),approachRise=p.get("approachRise"),pairedLeaves=p.get("pairedLeaves",False),shutterCover=p.get("shutterCover",False)) for p,shape in faces]
    profile["inferredOpenings"]=sum(1 for part,_ in faces if part.get("inferredBay"))
    return len(faces)


def tower(edge,height,story,profile,entrances,estimate_entry,group,face):
    front=Front(edge,group,face);width=math.dist(*edge);samples=profile["survey"]["storeys"]
    bases=[s["y"] for s in samples if s["fascia"] and 3.5<s["y"]<7.7]
    ceiling=float(np.median(bases)) if bases else story*1.30
    ceiling=min(height*.48,max(3.8,ceiling))
    candidates=[p for s in samples for p in s.get("axes",[])]
    pitch=profile.get("pitch") or 2.9;phase=0.
    if len(candidates)>=2:
        spacing=np.array([p[1] for p in candidates])
        best=max(spacing,key=lambda p:np.sum(abs(spacing-p)<.24))
        good=[a for a,p in candidates if abs(p-best)<.24]
        pitch=float(np.median(spacing[abs(spacing-best)<.24]))
        # Keep the measured phase as well as the spacing at the photographed bays.
        phases=np.mod(good,pitch)
        phase=min(phases,key=lambda f:np.sum(abs((phases-f+pitch/2)%pitch-pitch/2)))
    axes=sorted({0.,width,*[float(x) for x in np.arange(phase,width,pitch) if .52<x<width-.52]})
    colors=[s["rail"] for s in samples if s.get("rail")]
    rail=pigment(np.median(colors,axis=0)) if colors else pigment(profile["body"] or [178,179,169])
    glazing=[max(26,int(v*.74)) for v in profile.get("frame") or [72,79,80]]
    for l,r in zip(axes,axes[1:]):
        x=(l+r)/2
        front.pane(l,r,ceiling,height,.039,glazing,23)
        front.pane(x-.025,x+.025,ceiling,height,.085,[59,62,60])
    pier=min(.50,max(.16,pitch*.155))
    for x in axes:
        front.shelf(max(0,x-pier/2),min(width,x+pier/2),ceiling,height,.42,.038,rail)
    floors=max(1,round((height-ceiling)/story));step=(height-ceiling)/floors
    for row in range(1,floors+1):
        y=ceiling+row*step
        front.pane(0,width,y-step*.105,y,.12,rail,65)
        front.pane(0,width,y-step*.105-.045,y-step*.105,.137,[66,68,66])
    front.shelf(0,width,ceiling-.05,min(height,ceiling+.57),.53,.032,rail)
    # Wider retail and loading bays sit behind the projecting tower transfer beam.
    recorded=[(part["box"][0]+part["box"][2])*.5 for part in profile["survey"]["parts"] if part["kind"]=="door"]
    door_axes=list(entrances) or recorded or profile.get("entranceCandidates",[]) or ([width*.5] if estimate_entry else [])
    portals=[(x-.78,x+.78,.11,2.66) for x in door_axes]
    def infill(draw,l,r,b,t,*style):
        for piece in clearance.cut_portals((l,r,b,t),portals):draw(*piece,*style)
    supports=[*axes[:-1:2],width]
    for l,r in zip(supports,supports[1:]):
        if r-l<.15:continue
        x=(l+r)/2
        votes=[s for s in samples if s["tone"] and l<s["r"] and r>s["l"]]
        dark=pigment(np.median([s["tone"] for s in votes],axis=0)) if votes else glazing
        shutter=any(s["slats"] and s["r"]>l+.10 and s["l"]<r-.10 for s in votes)
        header=min(1.03,ceiling*.20)
        infill(front.pane,l,r,.13,ceiling-header,.035,dark,0 if shutter else 23)
        infill(front.shelf,l,r,ceiling-header,ceiling-.05,.15,.033,[int(v*.57) for v in dark])
        if shutter:
            for y in np.arange(.24,ceiling-header,.13):
                infill(front.pane,l+.07,r-.07,y,y+.025,.058,[round(v*.66) for v in dark])
            infill(front.shelf,l,r,.12,.22,.085,.035,[99,100,95])
        else:
            for u in (l+(r-l)*.34,l+(r-l)*.67):
                infill(front.pane,u-.038,u+.038,.16,ceiling-header,.09,[59,61,59])
            infill(front.pane,l,r,2.68,2.75,.09,[60,62,60])
    for x in supports:
        infill(front.shelf,max(0,x-.25),min(width,x+.25),.13,ceiling,.48,.032,rail)
    for x in door_axes:
        front.pane(max(0,x-.74),min(width,x+.74),.14,2.61,.102,[51,49,46])
        for l,r in [(x-.67,x-.05),(x+.05,x+.67)]:
            if min(width,r)>max(0,l):front.pane(max(0,l),min(width,r),.34,2.46,.113,glazing,23)
    return len(profile["survey"]["parts"])
