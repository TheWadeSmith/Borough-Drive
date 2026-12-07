"""Fit photographed openings to architectural rows and bays in a single building frontage."""
import math
import numpy as np


def measurements(q):
    l,lo,r,hi=q["box"]
    return ((l+r)/2,lo,r-l,hi-lo)


def registration(reference,incoming):
    """Recover a small common camera-position error from multiple distinct joinery landmarks."""
    if min(len(reference),len(incoming))<3:return (0.,0.)
    pairs=[]
    for i,p in enumerate(reference):
        x,y,w,h=measurements(p)
        for j,q in enumerate(incoming):
            u,v,d,k=measurements(q)
            if p["kind"]!=q["kind"] or abs(x-u)>1.65 or abs(y-v)>1.5:continue
            if abs(w-d)>max(.48,w*.45) or abs(h-k)>max(.72,h*.48):continue
            pairs.append((x-u,y-v,i,j))
    if len(pairs)<3:return (0.,0.)
    def match(dx,dy):
        chosen=[];left=set();right=set()
        for error,x,y,i,j in sorted((math.hypot(x-dx,y-dy),x,y,i,j) for x,y,i,j in pairs):
            if error>.48:break
            if i not in left and j not in right:
                left.add(i);right.add(j);chosen.append((x,y,i))
        return chosen
    zero=match(0.,0.)
    best=(0,0,0);offset=(0.,0.)
    for dx,dy,_,_ in pairs:
        hits=match(dx,dy)
        if len(hits)<3:continue
        ref=[measurements(reference[i]) for _,_,i in hits]
        if np.ptp([v[0] for v in ref])<1.3:continue
        score=(len(hits),-sum(math.hypot(x-dx,y-dy) for x,y,_ in hits),-math.hypot(dx,dy))
        if score>best:
            best=score;offset=np.median([(x,y) for x,y,_ in hits],axis=0)
    if best[0]<max(3,len(zero)+1):return (0.,0.)
    return tuple(map(float,offset))


def rows(parts):
    groups=[]
    for q in sorted(parts,key=lambda p:measurements(p)[1]+.4*measurements(p)[3]):
        x,y,w,h=measurements(q);level=y+.40*h
        basement=y+h<1.68 and h<1.45
        for group in groups:
            if group["basement"]==basement and abs(level-np.median(group["levels"]))<1.12:
                group["items"].append(q);group["levels"].append(level);break
        else:groups.append(dict(items=[q],levels=[level],basement=basement))
    return groups


def bay_fit(centers,width):
    """Prefer a repeating pitch explaining distinct windows with the fewest empty bays."""
    if len(centers)<3:return None
    xs=sorted(centers);pitches=set()
    for i,x in enumerate(xs):
        for xx in xs[i+1:]:
            for gap in range(1,5):
                pitch=(xx-x)/gap
                if max(1.13,width*1.18)<pitch<5.:pitches.add(round(pitch,3))
    best=None
    for pitch in sorted(pitches):
        for anchor in xs:
            assigned={}
            for x in xs:
                k=round((x-anchor)/pitch);err=abs(x-anchor-k*pitch)
                if err<=min(.46,pitch*.245) and (k not in assigned or assigned[k][1]>err):assigned[k]=(x,err)
            if len(assigned)<3:continue
            holes=max(assigned)-min(assigned)+1-len(assigned)
            score=len(assigned)-.36*holes-sum((err/.65)**2 for _,err in assigned.values())
            if best is None or score>best[0]:
                # Least squares removes detector noise from the axis shared by the whole row.
                k=np.array(list(assigned));v=np.array([p[0] for p in assigned.values()])
                p,c=np.polyfit(k,v,1);best=(score,float(c),float(p),len(assigned))
    if best and best[3]>=max(3,math.ceil(.64*len(xs))):return best[1:]


def clusters(values,tol):
    result=[]
    for v in sorted(values):
        if result and v-np.median(result[-1])<tol:result[-1].append(v)
        else:result.append([v])
    return [float(np.median(v)) for v in result]


def fit(parts,bands,span):
    windows=[p for p in parts if p["kind"]=="window"]
    if not windows:return parts,bands
    doors=[p for p in parts if p["kind"]=="door"]
    result=list(doors);transform=[];stories=rows(windows)
    for row in stories:
        values=[measurements(q) for q in row["items"]];points=[a[0] for a in values]
        row["sill"]=float(np.median([a[1] for a in values]))
        row["width"]=float(np.median([a[2] for a in values]))
        complete=[a for a,q in zip(values,row["items"]) if not q.get("clipped")]
        row["height"]=float(np.percentile([a[3] for a in complete or values],65))
        if row["sill"]<2.5 and not row["basement"]:
            points.extend(measurements(d)[0] for d in doors if abs(d["box"][3]-(row["sill"]+row["height"]))<1.2)
        row["fit"]=bay_fit(clusters(points,.46),row["width"])
    narrow=[measurements(q)[2] for q in windows
            if .28<measurements(q)[2]/measurements(q)[3]<.87 and .56<measurements(q)[2]<1.90 and not q.get("clipped")]
    patterns=sorted((row for row in stories if row["fit"]),
                    key=lambda row:(row["fit"][2],len(row["items"])),reverse=True)
    for row in stories:
        group=row["items"];sill=row["sill"];height=row["height"];width=row["width"]
        points=[measurements(q)[0] for q in group]
        pattern=row["fit"];related=None
        for other in patterns:
            if other is row or other["basement"]:continue
            c,p,n=other["fit"]
            if pattern and abs(pattern[1]-p)>p*.17:continue
            errs=[abs(x-c-round((x-c)/p)*p) for x in points]
            tolerance=.51 if len(points)<=2 and sill>3 and other["sill"]>3 else .39
            if np.median(errs)>tolerance or max(errs)>.80:continue
            if pattern and patterns.index(other)>=patterns.index(row):continue
            related=other;pattern=other["fit"];break
        if not pattern:
            # With only one or two surviving windows, the neighbouring floor is the
            # strongest guide. Otherwise estimate a regular pitch from the clear sash.
            similar=[rr for rr in patterns if not rr["basement"] and abs(rr["sill"]-sill)<7 and
                     max(width,rr["width"])/max(.15,min(width,rr["width"]))<1.9]
            if similar and (sill>2.5 or row["basement"]):
                related=min(similar,key=lambda rr:abs(rr["sill"]-sill));pattern=related["fit"]
            else:
                anchors=clusters(points,.50)
                if not row["basement"] and sill<2.5:
                    anchors=clusters(anchors+[measurements(d)[0] for d in doors if abs(d["box"][3]-(sill+height))<1.2],.50)
                desired=max(1.75,min(3.65,width*2.1))
                if len(anchors)>=2:
                    spacing=np.diff(anchors)
                    useful=[gap/max(1,round(gap/desired)) for gap in spacing if gap>max(1.05,width*.9)]
                    pitch=float(np.median(useful)) if useful else desired
                    pattern=(anchors[0],pitch,len(anchors))
                else:
                    bays=max(1,round(span/desired))
                    pattern=(anchors[0],span/bays,1)
        if related and not row["basement"] and sill>3:
            if height<related["height"]*.72:height=related["height"]
            if width>related["width"]*1.65 or width<related["width"]*.60:width=related["width"]
        if sill>3 and len(narrow)>=2 and width>1.8*np.median(narrow) and width/height>1.0:
            width=float(np.median(narrow))
        centers=[]
        for x in points:
            if pattern:
                c,p,_=pattern;target=c+round((x-c)/p)*p
                if width*.5+.07<=target<=span-width*.5-.07:x=target
            centers.append(float(x))
        if pattern:
            c,p,_=pattern
            # Large regions containing an entire shutter pair cannot be a single pane wider than the bay.
            width=min(width,p*.72)
            # Continue the row behind missing observations. Keep real masonry at the
            # corners and check every proposed opening against doors below.
            pier=max(.20,min(.48,p*.15))
            margin=width*.5+pier
            first=math.ceil((margin-c)/p);last=math.floor((span-margin-c)/p)
            for k in range(first,last+1):
                x=c+k*p
                if not any(abs(x-u)<.49 for u in centers):centers.append(x)
        axes=clusters(centers,max(.45,min(.82,width*.63)))
        # Share a profile when the same arch occurs along the row. Keep a clear
        # individual arch if its neighbours consistently use square heads.
        arches=[q["rise"]/measurements(q)[2] for q in group if q["rise"]>.12]
        common_arch=float(np.median(arches))*width if arches and len(arches)>=max(2,len(group)*.43) else None
        for i,x in enumerate(axes):
            candidates=[q for q in group if abs(measurements(q)[0]-x)<max(.70,width*.70)]
            inferred=not candidates
            if inferred and not pattern:continue
            q=min(candidates or group,key=lambda item:abs(measurements(item)[0]-x)+
                  .38*abs(measurements(item)[3]-height)+(.34 if item.get("clipped") else 0))
            _,old_sill,ww,hh=measurements(q)
            w=width;wh=height
            if len(group)==1 and not related:wh=hh;w=ww
            # Oriel and picture windows can legitimately occupy multiple bays, when their neighbours leave room.
            if ww>width*1.75 and not q.get("clipped") and not q.get("shutters") and not pattern:w=ww
            if i>0:w=min(w,(x-axes[i-1])-.18)
            if i+1<len(axes):w=min(w,(axes[i+1]-x)-.18)
            w=min(w,2*(min(x,span-x)-.07))
            if w<.36:continue
            bounds=[round(x-w*.5,3),round(sill,3),round(x+w*.5,3),round(sill+wh,3)]
            def hits_door(d):
                l,lo,r,hi=d["box"]
                return min(r,bounds[2])>max(l,bounds[0])-.12 and min(hi,bounds[3])>max(lo,bounds[1])+.03
            if any(hits_door(d) for d in doors):continue
            arch=common_arch if common_arch is not None else q["rise"] if q["rise"]>.16 else 0.
            new=dict(q,box=bounds,rise=round(min(arch,w*.57,wh*.42),3),observedRise=q["rise"])
            if inferred:new["inferredBay"]=True
            result.append(new)
            if not inferred:transform.append((q["box"],bounds))
    adjusted=[]
    for old,col in bands:
        l,lo,r,hi=old;mid=(l+r)/2
        neighbors=[]
        for before,after in transform:
            a,bot,b,top=before
            if abs(mid-(a+b)/2)>max(.35,(b-a)*.34) or r-l>(b-a)*1.7:continue
            d=min(abs(hi-bot),abs(lo-top))
            if d<.44:neighbors.append((d,before,after))
        if neighbors:
            _,before,after=min(neighbors,key=lambda n:n[0])
            a,bot,b,top=before;aa,newbot,bb,newtop=after
            dy=newbot-bot if abs(hi-bot)<abs(lo-top) else newtop-top
            l=aa+(l-a)*(bb-aa)/(b-a);r=aa+(r-a)*(bb-aa)/(b-a);lo+=dy;hi+=dy
        adjusted.append(([max(0,l),lo,min(span,r),hi],col))
    return result,adjusted


def align_rows(parts,span):
    """One sill, head and width per row, keeping every measured window where it is.

    Paired-photo fronts are measured too exactly for bay fitting to add or move
    windows, but small differences between sashes of one row still read as noise."""
    windows=[p for p in parts if p["kind"]=="window"]
    out=[p for p in parts if p["kind"]!="window"]
    for row in rows(windows):
        items=sorted(row["items"],key=lambda p:measurements(p)[0])
        if len(items)<2:out.extend(items);continue
        sill=float(np.median([p["box"][1] for p in items]))
        head=float(np.median([p["box"][3] for p in items]))
        width=float(np.median([measurements(p)[2] for p in items]))
        height=head-sill
        centres=[measurements(p)[0] for p in items]
        # A picture or oriel window keeps its own width.
        target=[width if .70*width<measurements(p)[2]<1.40*width else measurements(p)[2] for p in items]
        def share(i,j):
            """Room for window i beside neighbour j, keeping a 0.18 m pier; equal windows split it evenly."""
            return 2*(abs(centres[j]-centres[i])-.18)*target[i]/(target[i]+target[j])
        for i,(p,x) in enumerate(zip(items,centres)):
            if not .70*height<measurements(p)[3]<1.40*height:out.append(p);continue  # e.g. a transom light
            w=target[i]
            if i>0:w=min(w,share(i,i-1))
            if i+1<len(items):w=min(w,share(i,i+1))
            if w<.36:out.append(p);continue
            w=min(w,2*(min(x,span-x)-.02))
            out.append(dict(p,box=[round(x-w/2,3),round(sill,3),round(x+w/2,3),round(head,3)]))
    return out


def fit_frontage(parts,bands,finishes,span):
    """Keep distinct attached properties independent when a survey has a shared outline."""
    cuts=[0.]
    if span>17:
        for (l,r,first),(left,right,second) in zip(finishes,finishes[1:]):
            x=(r+left)*.5
            if abs(left-r)>.72 or x-cuts[-1]<4.4 or span-x<4.4:continue
            diff=np.subtract(first,second)
            if np.linalg.norm(diff-diff.mean())+abs(diff.mean())*.35<24:continue
            if any(q["box"][0]-.16<x<q["box"][2]+.16 for q in parts):continue
            if min(sum(cuts[-1]<=measurements(q)[0]<x for q in parts),sum(measurements(q)[0]>=x for q in parts))<2:continue
            cuts.append(x)
    if len(cuts)==1:return fit(parts,bands,span)
    cuts.append(span);out=[];decoration=[]
    def translate(box,offset):
        l,lo,r,hi=box
        return [l+offset,lo,r+offset,hi]
    for lo,hi in zip(cuts,cuts[1:]):
        local=[dict(q,box=translate(q["box"],-lo)) for q in parts if lo<=measurements(q)[0]<hi]
        edges=[(translate(bounds,-lo),tone) for bounds,tone in bands if lo<=(bounds[0]+bounds[2])/2<hi]
        fitted,aligned=fit(local,edges,hi-lo)
        out.extend(dict(q,box=translate(q["box"],lo),unitBounds=[lo,hi]) for q in fitted)
        decoration.extend((translate(bounds,lo),tone) for bounds,tone in aligned)
    return out,decoration


def sash_bars(samples, field, fallback):
    """Keep divisions that recur on separate sashes, ignoring stray image edges."""
    groups=[]
    for i,sample in enumerate(samples):
        for u in sorted(sample[field]):
            near=[g for g in groups if i not in g and abs(u-np.median(list(g.values())))<.10]
            if near:
                group=min(near,key=lambda g:abs(u-np.median(list(g.values()))))
                group[i]=u
            else:
                groups.append({i:u})
    threshold=max(2,math.ceil(len(samples)*.5))
    accepted=[g for g in groups if len(g)>=threshold]
    positions=sorted(float(np.median(list(g.values()))) for g in accepted)
    if not positions:return fallback
    # Vertically divided sashes normally have equally spaced lights. Keep a
    # repeated asymmetric division when it clearly departs from this pattern.
    if field=="barsX":
        even=[(j+1)/(len(positions)+1) for j in range(len(positions))]
        if max(abs(a-b) for a,b in zip(even,positions))<.13:positions=even
        else:
            # A shadow on one jamb often appears as an off-centre vertical bar.
            # Retain an asymmetric design only if independent windows agree closely.
            required=max(3,math.ceil(len(samples)*.75))
            if not all(len(g)>=required and np.ptp(list(g.values()))<.06 for g in accepted):
                return [.5] if any(abs(u-.5)<.11 for u in positions) else fallback
    return [round(v,3) for v in positions]


def consistent_sashes(parts, finishes, span):
    """Specify the joinery once per row. Only observed windows vote on its design."""
    units={}
    for part in parts:
        if part["kind"]!="window":continue
        lo,hi=part.get("unitBounds",(0.,span))
        # Even narrow pairs of attached houses can share a survey footprint.
        for (a,b,first),(c,d,second) in zip(finishes,finishes[1:]):
            split=(b+c)/2
            if abs(b-c)>.72 or min(split-a,d-split)<3.4 or not lo<split<hi:continue
            diff=np.subtract(first,second)
            if np.linalg.norm(diff-diff.mean())+abs(diff.mean())*.35<24:continue
            if measurements(part)[0]<split:hi=split
            else:lo=split
        part["unitBounds"]=[lo,hi]
        units.setdefault((lo,hi),[]).append(part)
    for windows in units.values():
        floors=rows(windows)
        for floor in floors:
            observed=[dict(q) for q in floor["items"] if not q.get("inferredBay")]
            floor["samples"]=[q for q in observed if not q.get("clipped")] or observed
        for floor in floors:
            samples=floor["samples"]
            if len(samples)<2:
                width=np.median([measurements(q)[2] for q in floor["items"]])
                others=[r for r in floors if r is not floor and r["basement"]==floor["basement"] and r["samples"]
                        and .65<np.median([measurements(q)[2] for q in r["samples"]])/width<1.55]
                if others:
                    level=np.median(floor["levels"])
                    donor=min(others,key=lambda r:abs(level-np.median(r["levels"])))
                    samples=[*samples,*donor["samples"]]
            samples=samples or floor["items"][:1]
            trim=np.median([q["trim"] for q in samples],axis=0).round().astype(int).tolist()
            glass=np.median([q["tone"] for q in samples],axis=0)
            rises=[q.get("observedRise",q["rise"])/measurements(q)[2] for q in samples]
            curved=[r for r in rises if r>.085]
            rise=float(np.median(curved)) if len(curved)*2>=len(rises) else 0.
            aspect=np.median([measurements(q)[3]/measurements(q)[2] for q in floor["items"]])
            vertical=sash_bars(samples,"barsX",[])
            horizontal=sash_bars(samples,"barsY",[.5] if aspect>1.15 and not floor["basement"] else [])
            shutters=sum(bool(q["shutters"]) for q in samples)>len(samples)/2
            for q in floor["items"]:
                _,_,w,h=measurements(q)
                tone=glass if q.get("inferredBay") else glass+np.clip(np.subtract(q["tone"],glass),-32,32)*.2
                q.update(rise=round(min(rise*w,w*.57,h*.42),3),trim=trim,tone=tone.round().astype(int).tolist(),
                         barsX=vertical,barsY=horizontal,shutters=shutters)

