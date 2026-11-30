"""Recover clipped entry leaves from the lower part of independently registered panoramas."""
import cv2
import numpy as np


def clipped_candidates(labels, cut, scale):
    seeds=[]
    for c in cv2.findContours(np.uint8(labels==4),cv2.RETR_EXTERNAL,cv2.CHAIN_APPROX_SIMPLE)[0]:
        x,y,w,h=cv2.boundingRect(c)
        if .32*scale<w<2.35*scale and .65*scale<h<4.1*scale and y<cut-.13*scale and y+h>cut-.78*scale:
            seeds.append([x,y,x+w,y+h])
    return seeds


def traces(im,seed,cut,scale):
    """Fit jambs, a head rail and a local sill; a dark patch alone provides none."""
    gray=cv2.GaussianBlur(cv2.cvtColor(im,cv2.COLOR_RGB2GRAY),(3,3),0).astype(np.float32)
    gx=np.abs(cv2.Sobel(gray,-1,1,0,ksize=3))/8
    gy=np.abs(cv2.Sobel(gray,-1,0,1,ksize=3))/8
    h,w=gray.shape
    l,t,r,b=seed;cx=(l+r)/2
    # The old framing may cut through the lower leaf. Look below that cut,
    # while leaving enough observed pixels below the sill to verify an approach.
    upper=max(2,round(t-.44*scale));lower=min(h-3,round(cut+1.04*scale))
    y1=max(upper+3,round(t+.25*scale));y2=min(lower-4,max(round(b),round(cut-.1*scale)))
    if y2-y1<.70*scale:return
    def jamb(x):
        reach=round(.34*scale)
        a=max(2,round(x)-reach);e=min(w-2,round(x)+reach+1)
        if e<=a:return
        signal=np.percentile(gx[y1:y2,a:e],58,axis=0)
        # Strength and continuity are both needed for a recessed or glazed leaf.
        continuity=np.mean(gx[y1:y2,a:e]>3,axis=0)
        score=np.minimum(signal,25)*continuity/(1+abs(np.arange(a,e)-x)/(.36*scale))
        i=int(np.argmax(score))
        if continuity[i]<.43 or score[i]<1.75:return
        return a+i
    left,right=jamb(l),jamb(r)
    if left is None or right is None or not .55*scale<right-left<2.25*scale:return
    if abs((left+right)*.5-cx)>.33*scale:return
    margin=max(2,round((right-left)*.14));sl=slice(left+margin,right-margin)
    stripe=gy[:,sl]
    lines=np.minimum(20,np.percentile(stripe,55,axis=1))*(stripe>2.4).mean(axis=1)
    def rail(a,b):
        if b<=a:return
        i=a+int(np.argmax(lines[a:b]))
        return i if lines[i]>2.6 else None
    top=rail(upper,min(round(cut-.88*scale),round(t+.40*scale)))
    if top is None:return
    low=max(round(cut-.06*scale),round(top+1.68*scale))
    bottom=rail(low,min(lower,round(top+3.45*scale)))
    if bottom is None or (bottom-top)/(right-left)<1.37:return
    # Reject an image edge, panorama seam or padded strip as an approach.
    approach=gray[bottom+2:bottom+max(5,round(.18*scale)),sl]
    if not approach.size or (approach<3).mean()>.14:return
    side=int(.20*scale)
    # A line traversing the adjacent display or wall may be a kerb or belt.
    outside=np.r_[gy[bottom,max(0,left-side):left-1],gy[bottom,right+1:min(w,right+side)]]
    if len(outside) and np.median(outside)>1.6*np.median(stripe[bottom])+1:return
    return np.array([left,top,right,bottom],float)


def recover(images,pages,cut,scale,seeds_by_view,blocked):
    from survey_parts import parse
    votes=[list(s) for s in seeds_by_view]
    for i,im in enumerate(images):
        votes[i]+=clipped_candidates(parse(im),cut,scale)
    groups=[]
    for i,seeds in enumerate(votes):
        for seed in seeds:
            x=(seed[0]+seed[2])*.5
            hit=next((g for g in groups if abs(x-np.median([(v[0]+v[2])*.5 for _,v in g]))<.44*scale),None)
            if hit is None:groups.append([(i,seed)])
            else:hit.append((i,seed))
    doors=[];unknown=[]
    for group in groups:
        ids=set(i for i,_ in group)
        seed=np.median([v for _,v in group],axis=0)
        x=(seed[0]+seed[2])*.5/scale
        if len(ids)<2:
            unknown.append(dict(centerM=round(x,3),reason="door suggestion in one camera only"));continue
        # Prefer complete leaf masks over isolated glazing or transom fragments.
        ranked=sorted(group,key=lambda v:(v[1][2]-v[1][0])*(v[1][3]-v[1][1]),reverse=True)
        candidates=[]
        for _,seed in ranked[:4]:
            fits=[traces(im,seed,cut,scale) for im in images]
            for i,a in enumerate(fits):
                if a is None:continue
                for j,b in enumerate(fits[:i]):
                    if b is None or not {i,j}.issubset(ids):continue
                    errors=abs(a-b)/scale
                    if max(errors[[0,2]])>.34 or errors[1]>.38 or errors[3]>.27:continue
                    box=(a+b)*.5;l,t,r,bot=box.round().astype(int)
                    visible=slice(t,min(bot,cut)),slice(l,r)
                    if blocked is not None and blocked[visible].size and np.mean(blocked[visible]>0)>.45:continue
                    candidates.append((float(np.mean(errors)),i,j,box))
        if not candidates:
            unknown.append(dict(centerM=round(x,3),reason="jambs, head and sill not corroborated"));continue
        _,i,j,box=min(candidates,key=lambda c:c[0]);l,t,r,b=box.round().astype(int)
        # A projecting outer casing can share an edge with a display. Retain
        # the leaf on the inside of jambs that also carry independent door votes.
        leaves=[]
        for camera in sorted(ids):
            robust=[v for idx,v in group if idx==camera and (v[2]-v[0])>.50*scale]
            if robust:leaves.append(max(robust,key=lambda v:(v[2]-v[0])*(v[3]-v[1])))
        if len(leaves)>=2:
            edges=np.median(leaves,axis=0)
            left=max(l,round(edges[0]));right=min(r,round(edges[2]))
            if right-left>=.62*scale:l,r=left,right
        interior=images[i][t+(b-t)//3:b-(b-t)//6,l+(r-l)//4:r-(r-l)//4]
        frame=images[i][t:b,max(0,l-4):l]
        if not interior.size or not frame.size:continue
        # An inset lighter, less saturated rectangle within a wooden leaf can
        # support a glazed panel. Measure it separately in both exposures.
        panels=[]
        for image in (images[j],images[i]):
            patch=image[t:b,l:r].astype(float)
            red,green,blue=patch.transpose(2,0,1)
            warm=(red-blue)/(red+blue+1)
            mid=warm[int(.18*(b-t)):int(.70*(b-t))]
            rails=np.concatenate((mid[:,:max(2,(r-l)//8)],mid[:,-max(2,(r-l)//8):]),axis=1)
            glass=np.uint8(warm<np.median(rails)-.10)
            glass=cv2.morphologyEx(glass,cv2.MORPH_CLOSE,np.ones((3,3),np.uint8))
            options=[]
            for c in cv2.findContours(glass,cv2.RETR_EXTERNAL,cv2.CHAIN_APPROX_SIMPLE)[0]:
                x,y,w,h=cv2.boundingRect(c);pw=r-l;ph=b-t
                if .25<w/pw<.88 and .22<h/ph<.83 and .22<(x+w*.5)/pw<.78 and y/ph<.45 and (y+h)/ph<.93:
                    if cv2.contourArea(c)>.55*w*h:options.append((w*h,[x/pw,1-(y+h)/ph,(x+w)/pw,1-y/ph]))
            if options:panels.append(max(options)[1])
        panel=np.mean(panels,axis=0).round(3).tolist() if len(panels)==2 and max(abs(np.subtract(*panels)))<.22 else None
        doors.append(dict(kind="door",box=[l/scale,(cut-b)/scale,r/scale,(cut-t)/scale],rise=0.,
            tone=np.median(interior,axis=(0,1)).astype(int).tolist(),trim=np.median(frame,axis=(0,1)).astype(int).tolist(),
            shutters=False,barsX=[],barsY=[],clipped=False,glazingPanel=panel,entryEvidence="reframed jambs, head rail and low sill in two registered cameras",
            entryViews=[pages[j],pages[i]],leafDepth="inferred",thresholdRelativeToSurveyM=round((cut-b)/scale,3)))
    return doors,unknown
