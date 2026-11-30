"""Measure entry outlines in two independently projected views of a street wall."""
import cv2
import numpy as np


def dark_leaf(rgb, bounds, scale):
    """Trace a door leaf against its own jambs under this camera's exposure."""
    x,y,w,h=bounds
    gray=cv2.GaussianBlur(cv2.cvtColor(rgb,cv2.COLOR_RGB2GRAY),(5,5),0)
    pad=max(3,round(.18*w))
    l=max(0,x-pad);r=min(gray.shape[1],x+w+pad)
    t=max(0,y-pad);b=min(gray.shape[0],y+h+round(.45*scale))
    flank=gray[y+h//3:y+3*h//4,l:r]
    center=np.median(flank[:,x-l+w//3:x-l+2*w//3])
    jamb=np.median(np.concatenate((flank[:,:pad].ravel(),flank[:,-pad:].ravel())))
    if jamb-center<17:return
    dark=(gray[t:b,l:r] < center+.48*(jamb-center)).astype(np.uint8)
    dark=cv2.morphologyEx(dark,cv2.MORPH_CLOSE,np.ones((3,3),np.uint8))
    _,cc,_,_=cv2.connectedComponentsWithStats(dark)
    seed=cc[y-t+h//3:y-t+2*h//3,x-l+w//3:x-l+2*w//3]
    counts=np.bincount(seed.ravel())
    if len(counts)<2 or counts[1:].max()<seed.size*.58:return
    mask=cc==1+np.argmax(counts[1:])
    mids=mask[y-t+h//3:y-t+2*h//3].mean(axis=0)>.75
    mid=np.flatnonzero(mids)
    if not len(mid):return
    left,right=mid[0],mid[-1]+1
    if not .65*w<right-left<1.21*w:return
    cols=np.linspace(left+1,right-2,41).round().astype(int)
    # Isolated dark pixels away from the filled core do not define its perimeter.
    top=[];bottom=[]
    for col in cols:
        ys=np.flatnonzero(mask[:,col])
        if len(ys)<.35*h:return
        top.append(ys[0]);bottom.append(ys[-1])
    u=(cols+.5-(left+right)/2)/((right-left)/2)
    arc=1-np.sqrt(np.maximum(0,1-u*u));yy=np.asarray(top)
    # Robust fit ignores a few connected patches of dark masonry above the leaf.
    offsets=np.linspace(0,min(w*.53,h*.30),33)
    scores=[]
    for rise in offsets:
        crown=np.median(yy-rise*arc)
        scores.append((np.median(abs(yy-crown-rise*arc)),rise,crown))
    err,rise,crown=min(scores)
    if err>max(3,scale*.12):return
    if rise<.11*scale or scores[0][0]-err<1.5:rise=0;crown=np.median(yy)
    return np.array([l+left,t+np.median(bottom),l+right,t+crown,rise],float)


def crown_outline(gray, leaf, scale):
    """Find a raised curved hood whose outer shoulders lie beyond the jambs."""
    l,b,r,t,_=leaf;half=(r-l)*.5;center=(l+r)*.5
    u=np.linspace(-.94,.94,49)
    gradient=cv2.Sobel(cv2.GaussianBlur(gray,(5,5),0),cv2.CV_32F,0,1,ksize=3)/8
    best=None
    for width in np.arange(half*1.30,half*1.95,3):
        xx=np.rint(center+width*u).astype(int)
        if xx.min()<2 or xx.max()>=gray.shape[1]-2:continue
        for rise in np.arange(width*.22,width*.66,3):
            crests=np.arange(max(3,t-2.15*scale),t-.33*scale-rise,2)
            if not len(crests):continue
            yy=np.rint(crests[:,None]+rise*u*u).astype(int)
            values=np.maximum.reduce([-gradient[yy+i,xx] for i in (-1,0,1)])
            sides=[values[:,u<-.32],values[:,u>.32]]
            score=np.minimum(*[np.mean(np.clip(side,0,30),axis=1) for side in sides])
            support=np.minimum(*[(side>2.8).mean(axis=1) for side in sides])
            # A horizontal belt course must not earn credit as a curved hood.
            flat=np.maximum.reduce([-gradient[np.rint(crests[:,None]+rise*.52).astype(int)+i,xx] for i in (-1,0,1)])
            score-=.38*np.mean(np.clip(flat,0,30),axis=1)
            score[(support<.55)|(score<3.6)]=0
            i=int(np.argmax(score))
            if score[i]>0 and (best is None or score[i]>best[0]):
                best=(score[i],width,crests[i],rise)
    return np.array(best[1:]) if best is not None else None


def entrances(rgb,peer,labels,second,blocked,scale):
    h,w=labels.shape
    peer_doors=second==4
    result=[]
    for contour in cv2.findContours(np.uint8(labels==4),cv2.RETR_EXTERNAL,cv2.CHAIN_APPROX_SIMPLE)[0]:
        x,y,dw,dh=cv2.boundingRect(contour);mask=labels[y:y+dh,x:x+dw]==4
        if not (.64<dw/scale<3.5 and 1.55<dh/scale<4.5 and (h-y-dh)/scale<1.3 and x>2 and x+dw<w-2):continue
        agreement=peer_doors[y:y+dh,x:x+dw][mask].mean()
        if mask.mean()<.54:continue
        if blocked is not None and (blocked[y:y+dh,x:x+dw][mask]!=0).mean()>.33:continue
        traces=[dark_leaf(im,(x,y,dw,dh),scale) for im in (rgb,peer)]
        if any(v is None for v in traces):continue
        a,b=traces
        if max(abs(a[[0,2]]-b[[0,2]]))>min(.38*scale,dw*.22) or max(abs(a[[1,3]]-b[[1,3]]))>.30*scale:continue
        l,bottom,r,top,rise=(a+b)/2
        rise=rise if min(a[4],b[4])>.10*scale and abs(a[4]-b[4])<.26*scale else 0
        if bottom-top<1.65*scale or (h-bottom)/scale>1.1:continue
        if agreement<.58:
            # A one-view semantic vote needs a low, tall leaf in both cameras,
            # with evidence immediately below it. Cropped feet remain uncertain.
            nearby=[]
            for win in cv2.findContours(np.uint8(labels==3),cv2.RETR_EXTERNAL,cv2.CHAIN_APPROX_SIMPLE)[0]:
                wx,wy,ww,wh=cv2.boundingRect(win)
                if wh>1.2*scale and abs(wy-top)<.85*scale and abs(wx+ww*.5-(l+r)*.5)>r-l:
                    nearby.append(wy+wh)
            low_for_row=len(nearby)>=2 and bottom-np.median(nearby)>.52*scale
            if (h-bottom)/scale>(1.02 if low_for_row else .73) or h-bottom<.10*scale or (bottom-top)/(r-l)<1.55:continue
        tone=np.median(rgb[round(top+(bottom-top)*.4):round(top+(bottom-top)*.8),round(l+.22*(r-l)):round(r-.22*(r-l))],axis=(0,1)).astype(int).tolist()
        ys=slice(round(top+.2*(bottom-top)),round(bottom-.15*(bottom-top)))
        jamb=int(max(2,scale*.16))
        trim=np.median(np.concatenate((rgb[ys,max(0,round(l)-jamb):round(l)],rgb[ys,round(r):min(w,round(r)+jamb)]),axis=1),axis=(0,1)).astype(int).tolist()
        part=dict(kind="door",box=[l/scale,(h-bottom)/scale,r/scale,(h-top)/scale],
                  rise=round(rise/scale,3),tone=tone,trim=trim,shutters=False,barsX=[],barsY=[],clipped=False,
                  entryEvidence=("two door labels and paired leaf outlines" if agreement>=.58 else "one door label, paired low leaf and threshold outlines"),leafDepth="inferred")
        if rise:
            profiles=[crown_outline(cv2.cvtColor(im,cv2.COLOR_RGB2GRAY),leaf,scale) for im,leaf in zip((rgb,peer),traces)]
            if profiles[0] is not None and profiles[1] is None:
                half,crest,hoodrise=profiles[0]
                cx=(a[0]+a[2])/2
                # Verify the traced hood on either side of the crown separately.
                # Normalised correlation tolerates washout from the oblique camera.
                dy=[];margin=max(3,round(.17*scale))
                for left,right in ((cx-half,cx),(cx,cx+half)):
                    l0,r0=round(left),round(right);t0,b0=round(crest-margin),round(crest+hoodrise+margin)
                    if l0-margin<0 or r0+margin>w or t0-margin<0 or b0+margin>h:break
                    template=cv2.cvtColor(rgb[t0:b0,l0:r0],cv2.COLOR_RGB2GRAY)
                    search=cv2.cvtColor(peer[t0-margin:b0+margin,l0-margin:r0+margin],cv2.COLOR_RGB2GRAY)
                    if min(template.std(),search.std())<6:break
                    _,score,_,pt=cv2.minMaxLoc(cv2.matchTemplate(search,template,cv2.TM_CCOEFF_NORMED))
                    if score<.69:break
                    dy.append(pt[1]-margin)
                if len(dy)==2 and abs(dy[0]-dy[1])<.14*scale:
                    profiles[1]=profiles[0]+np.array([0,np.mean(dy),0])
            if all(v is not None for v in profiles) and max(abs(profiles[0]-profiles[1]))<.30*scale:
                half,crest,hoodrise=np.mean(profiles,axis=0)
                part["hood"]=[round(half/scale,3),round((top-crest)/scale,3),round(hoodrise/scale,3)]
        def horizontal_profile(im,left,right):
            return np.median(cv2.cvtColor(im[:,left:right],cv2.COLOR_RGB2GRAY),axis=1)
        # A threshold sits above its own approach. The mapped shell datum and
        # the floor of a rectified camera image need not coincide on a slope.
        ground=[]
        for im,leaf in zip((rgb,peer),traces):
            x,y,u,_,_=leaf
            line=horizontal_profile(im,round(x+(u-x)*.15),round(u-(u-x)*.15))
            start=round(y)+2;end=min(h-3,round(y+.65*scale))
            if end<=start:break
            grad=line[start+2:end+2]-line[start-2:end-2]
            j=int(np.argmax(grad))
            if grad[j]<22:break
            ground.append((start+j-y)/scale)
        if len(ground)==2 and abs(ground[0]-ground[1])<.15:
            part["approachRise"]=round(float(np.mean(ground)),3)
        # Centre stiles and courses are independent observations. Compare each
        # feature under the two camera exposures before dressing the entry.
        center_scores=[];joints=[];stones=[]
        for im,leaf in zip((rgb,peer),traces):
            x,bot,u,head,arc=leaf
            gray=cv2.cvtColor(im,cv2.COLOR_RGB2GRAY).astype(float)
            mid=round((x+u)/2);side=max(2,round(.08*scale))
            vertical=np.median(gray[round(head+.30*(bot-head)):round(bot-.13*(bot-head))],axis=0)
            center_scores.append(np.ptp(vertical[mid-side:mid+side+1]))
            if "hood" not in part:continue
            rim=max(3,round(.25*scale))
            strips=[im[round(head):round(bot),int(x)-rim:int(x)-2],im[round(head):round(bot),int(u)+2:int(u)+rim]]
            if any(v.size==0 for v in strips):continue
            pixels=np.concatenate(strips,axis=1)
            stones.append(np.percentile(pixels.reshape(-1,3),68,axis=0))
            left=horizontal_profile(im,int(x)-rim,int(x)-2)
            right=horizontal_profile(im,int(u)+2,int(u)+rim)
            ledges=[]
            for j in range(round(head)+3,round(bot)-3):
                def trough(signal):return min(signal[j-3],signal[j+3])-signal[j]
                if min(trough(left),trough(right))>=3 and (not ledges or j-ledges[-1]>.16*scale):
                    ledges.append(j)
            joints.append([(bot-j)/scale for j in ledges])
        part["pairedLeaves"]=min(center_scores)>4 and (r-l)/scale>1.25
        part["pairedLeaves"]=bool(part["pairedLeaves"])
        if len(stones)==2:
            part["stoneTone"]=np.mean(stones,axis=0).round().astype(int).tolist()
            part["jambJoints"]=[round(y,3) for y in joints[0] if any(abs(y-v)<.10 for v in joints[1])]
        result.append(part)
    return result
