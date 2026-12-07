"""Measure architectural parts in paired, rectified street photographs. All coordinates are metres."""
from functools import lru_cache
from pathlib import Path
import math

import cv2
import numpy as np

from facade_stereo import register, surface_agreement, W, H
from survey_camera import WallView


@lru_cache(maxsize=1)
def network():
    return cv2.dnn.readNetFromONNX(str(Path(__file__).with_name("PhotoModels")/"cmp-facade.onnx"))


def parse(rgb):
    """Tile long streets at a scale comparable to a single training elevation."""
    h,w=rgb.shape[:2]
    tiles=max(1,math.ceil(w/(h*1.65)))
    mask=np.empty((h,w),np.uint8)
    for i in range(tiles):
        l,r=round(i*w/tiles),round((i+1)*w/tiles)
        a,b=max(0,l-h//5),min(w,r+h//5)
        im=cv2.resize(rgb[:,a:b],(512,512),interpolation=cv2.INTER_LINEAR)
        x=(im.astype(np.float32)/255.-np.float32([.485,.456,.406]))/np.float32([.229,.224,.225])
        d=network()
        d.setInput(np.ascontiguousarray(x.transpose(2,0,1)[None]))
        scores=d.forward()[0].transpose(1,2,0)
        mask[:,l:r]=cv2.resize(scores,(b-a,h))[:,l-a:r-a].argmax(axis=2)
    return mask


def swatch(rgb,eligible,quantile=55):
    samples=rgb[eligible]
    if len(samples)<8:return None
    brightness=samples.mean(axis=1)
    middle=np.percentile(brightness,quantile)
    selected=samples[np.abs(brightness-middle)<=max(6,np.std(brightness)*.35)]
    return np.median(selected if len(selected) else samples,axis=0).astype(int).tolist()


def head_shape(gray,mask,l,t,r,b,scale):
    """Fit the arch spring and crown against actual edges in both rectified frames."""
    half=(r-l)*.5
    if half<5:return 0.,t
    xs=np.linspace(-.93,.93,max(15,round(half))).astype('float32')
    xx=np.clip(np.int32((l+r)/2+xs*half),0,gray.shape[1]-1)
    arc=1-np.sqrt(1-xs*xs)
    limit=min(half*.99,(b-t)*.43)
    best=(-1.,0,t)
    for rise in np.linspace(0,limit,9):
        for y in range(max(1,t-round(.26*scale)),min(b-3,t+round(.27*scale)+1),2):
            yy=np.int32(np.rint(y+rise*arc))
            if yy.max()+2>=gray.shape[0]:continue
            # A strong edge alone may be a sash. Reward glass directly beneath the bow.
            err=np.mean(mask[np.minimum(b-1,yy+round(.13*scale)),xx]>0)
            score=gray[yy,xx].mean()*(.75+.25*err)-.035*abs(y-t)/scale
            if score>best[0]:best=(score,rise,y)
    return (best[1] if best[1]/scale>.10 and best[1]>half*.16 else 0.),best[2]


def divisions(gray,axis,extent):
    """Locate distinct bright sash bars spanning most of the pane."""
    if min(gray.shape)<9:return []
    signal=np.median(gray,axis=axis).astype('float32')
    radius=max(2,round(len(signal)*.045))
    peaks=[]
    for i in range(radius+1,len(signal)-radius-1):
        u=(i+.5)/len(signal)
        if not .13<u<.87:continue
        prominence=signal[i]-max(signal[i-radius],signal[i+radius])
        if prominence>=9 and signal[i]>=signal[i-1] and signal[i]>=signal[i+1]:
            peaks.append((float(prominence),u))
    kept=[]
    for _,u in sorted(peaks,reverse=True):
        if all(abs(u-v)*extent>.22 for v in kept):kept.append(u)
        if len(kept)>=5:break
    return sorted(round(v,3) for v in kept)


def measure(rgb,other,scale,blocked=None,paired_geometry=False):
    h,w=rgb.shape[:2]
    labels=parse(rgb);second=parse(other)
    valid=surface_agreement(rgb,other)>.32
    if blocked is not None:valid &= blocked==0
    op=np.isin(labels,(3,4,12)).astype(np.uint8)
    paired=np.isin(second,(3,4,12)).astype(np.uint8)
    # Bridge meeting rails that divide an arched transom from its window.
    k=cv2.getStructuringElement(cv2.MORPH_RECT,(3,max(3,round(scale*.27))|1))
    joined=cv2.morphologyEx(op,cv2.MORPH_CLOSE,k)
    gray=cv2.cvtColor(rgb,cv2.COLOR_RGB2GRAY)
    def edges(im):
        e=cv2.Canny(cv2.GaussianBlur(im,(3,3),0),28,76)
        dist=cv2.distanceTransform(255-e,cv2.DIST_L2,3)
        return np.exp(-dist*dist/5)
    edge=np.minimum(edges(gray),cv2.dilate(edges(cv2.cvtColor(other,cv2.COLOR_RGB2GRAY)),np.ones((3,3),np.uint8)))
    parts=[]
    for contour in cv2.findContours(joined,cv2.RETR_EXTERNAL,cv2.CHAIN_APPROX_SIMPLE)[0]:
        l,t,dw,dh=cv2.boundingRect(contour);r,b=l+dw,t+dh
        if not (.36<dw/scale<5.1 and .44<dh/scale<5.0 and .16<dw/dh<3.3):continue
        if min(l,w-r)<2 or dh<8:continue
        ys,xs=np.s_[t:b],np.s_[l:r]
        interior=op[ys,xs]>0
        if interior.mean()<.42 or not interior.any():continue
        if (paired[ys,xs][interior]>0).mean()<.38 or valid[ys,xs][interior].mean()<.27:continue
        # Percentiles ignore isolated, far-reaching segmentation errors.
        yy,xx=np.where(interior);l0=l;t0=t
        l=l0+int(np.percentile(xx,3));r=l0+int(np.percentile(xx,97))+1
        t=t0+int(np.percentile(yy,2));b=t0+int(np.percentile(yy,98))+1
        rise,head=head_shape(edge,op,l,t,r,b,scale)
        slice_=np.s_[t:b,l:r];visible=valid[slice_]
        label=labels[slice_]
        door=(label==4).sum()>max(8,.18*interior.sum()) and (h-b)/scale<1.65
        interior_rgb=swatch(rgb[slice_],visible & np.isin(label,(3,4,12)),45)
        if interior_rgb is None:continue
        glass=gray[min(b-1,max(t,head+round(rise))):b,l:r]
        rim=round(.16*scale);frame_area=np.zeros((h,w),np.uint8)
        cv2.rectangle(frame_area,(l-rim,t-rim),(r+rim,b+rim),1,-1)
        cv2.rectangle(frame_area,(l+2,t+2),(r-2,b-2),0,-1)
        frame=swatch(rgb,(frame_area>0)&valid,73) or [122,116,104]
        shutter=round(.35*scale)
        flank=labels[t:b,max(0,l-shutter):l]
        opposite=labels[t:b,r:min(w,r+shutter)]
        has_blinds=all(f.size and (f==8).mean()>.18 for f in (flank,opposite))
        parts.append(dict(kind="door" if door else "window",box=[l/scale,(h-b)/scale,r/scale,(h-head)/scale],
                          rise=round(rise/scale,3),tone=interior_rgb,trim=frame,shutters=bool(has_blinds),
                          barsX=divisions(glass,0,(r-l)/scale),barsY=[round(1-v,3) for v in divisions(glass,1,(b-t)/scale)],
                          clipped=bool(t0<3 or h-(t0+dh)<3)))
    # The classifier often splits a shadowed doorway at the transom. Look for a
    # tall dark opening touching the entry level, corroborated by the second image.
    blur=cv2.GaussianBlur(gray,(3,3),0)
    peer_gray=cv2.cvtColor(other,cv2.COLOR_RGB2GRAY)
    shade=(blur<min(72,np.percentile(blur,32))) & (peer_gray<min(77,np.percentile(peer_gray,36)))
    shade=cv2.morphologyEx(shade.astype(np.uint8),cv2.MORPH_CLOSE,
                           np.ones((max(3,round(.19*scale)),max(3,round(.11*scale))),np.uint8))
    for contour in cv2.findContours(shade,cv2.RETR_EXTERNAL,cv2.CHAIN_APPROX_SIMPLE)[0]:
        l,t,dw,dh=cv2.boundingRect(contour);r,b=l+dw,t+dh
        if not (.70<dw/scale<1.75 and 1.70<dh/scale<3.85 and .08<(h-b)/scale<1.05 and 1.6<dh/dw<4.5):continue
        region=np.s_[t:b,l:r];mask=shade[region]>0
        if mask.mean()<.64 or valid[region][mask].mean()<.42:continue
        votes=np.isin(labels[region],(3,4,12))
        if votes.mean()<.075 or (labels[region]==4).mean()<.028:continue
        box_=[l/scale,(h-b)/scale,r/scale,(h-t)/scale]
        conflicts=[q for q in parts if abs((q["box"][0]+q["box"][2]-box_[0]-box_[2])/2)<dw/scale*.43
                   and min(q["box"][3],box_[3])>max(q["box"][1],box_[1])]
        if any(q["kind"]=="door" for q in conflicts):continue
        for q in conflicts:parts.remove(q)
        rise,head=head_shape(edge,shade,l,t,r,b,scale)
        box_[3]=(h-head)/scale
        tint=swatch(rgb[region],mask&valid[region],55) or [65,58,48]
        parts.append(dict(kind="door",box=box_,rise=round(rise/scale,3),tone=tint,trim=tint,
                          shutters=False,barsX=[],barsY=[.76],clipped=False))
    if paired_geometry:
        from survey_entries import entrances
        from survey_lights import paired_lights
        doors=entrances(rgb,other,labels,second,blocked,scale)
        lights=paired_lights(rgb,other,labels,second,blocked,scale,edge)
        def conflicts(part,known):
            a,b,c,d=part["box"]
            for item in known:
                x,y,z,t=item["box"]
                area=max(0,min(c,z)-max(a,x))*max(0,min(d,t)-max(b,y))
                if area>.24*min((c-a)*(d-b),(z-x)*(t-y)):return True
            return False
        measured=list(doors)
        measured.extend(p for p in lights if not conflicts(p,doors))
        # Keep an existing independent observation when the separate class
        # contours are inconclusive. A semantic shop region alone is no window.
        for p in parts:
            if conflicts(p,measured):continue
            l,lo,r,hi=p["box"]
            zone=labels[max(0,round(h-hi*scale)):min(h,round(h-lo*scale)),max(0,round(l*scale)):min(w,round(r*scale))]
            if zone.size and (p["kind"]=="door" or (zone==3).mean()>.36):
                measured.append(dict(p,evidence="paired appearance and aperture mask"))
        parts=measured
    paint=[]
    f=rgb.astype('float32');red,green,blue=f.transpose(2,0,1)
    foliage=(green>red*1.14)&(green>blue*1.2)
    sky=(blue>red*1.24)&(blue>145)
    wall=(labels==2)&(second==2)&valid&~foliage&~sky
    for left in np.arange(0,w/scale,.42):
        a=max(0,round((left-.32)*scale));b=min(w,round((left+.74)*scale))
        mask=wall[:,a:b]
        if mask.sum()<max(20,.11*mask.size):continue
        tone=swatch(rgb[:,a:b],mask,62)
        if tone:paint.append([round(left+.21,3),tone])
    bands=[]
    deco=(np.isin(labels,(5,6,9)) & valid).astype(np.uint8)
    deco=cv2.morphologyEx(deco,cv2.MORPH_CLOSE,np.ones((3,max(3,round(.20*scale))),np.uint8))
    for contour in cv2.findContours(deco,cv2.RETR_EXTERNAL,cv2.CHAIN_APPROX_SIMPLE)[0]:
        l,t,bw,bh=cv2.boundingRect(contour)
        if bw/scale<.56 or not .055<bh/scale<.63 or bw<bh*3 or cv2.contourArea(contour)<bw*bh*.34:continue
        region=np.s_[t:t+bh,l:l+bw]
        col=swatch(rgb[region],deco[region]>0,65)
        if col:bands.append([l/scale,(h-t-bh)/scale,(l+bw)/scale,(h-t)/scale,col])
    result=dict(openings=parts,paint=paint,bands=bands)
    if paired_geometry:
        from survey_thresholds import clipped_candidates
        # Evaluate the grain only on independently labelled wall, excluding
        # aperture edges, foreground and low-confidence correspondences.
        field=cv2.erode(wall.astype(np.uint8),np.ones((5,5),np.uint8))>0
        if field.sum()>.075*field.size:
            texture=[]
            for frame in (rgb,other):
                gray=cv2.cvtColor(frame,cv2.COLOR_RGB2GRAY).astype(np.float32)
                texture.append(float(np.percentile(abs(gray-cv2.GaussianBlur(gray,(7,7),0))[field],80)))
            # The standard pale lime finish is used only in a compatible palette.
            tone=swatch(rgb,field,65)
            def coursed(frame):
                g=cv2.cvtColor(frame,cv2.COLOR_RGB2GRAY).astype(float)
                dark=cv2.GaussianBlur(g,(1,7),0)-g
                line=((dark>3)&field).sum(axis=1)/np.maximum(1,field.sum(axis=1))
                peaks=np.flatnonzero((line[1:-1]>.48)&(line[1:-1]>line[:-2])&(line[1:-1]>=line[2:])&(field.sum(axis=1)[1:-1]>w*.22))+1
                gaps=np.diff(peaks)/scale
                return np.count_nonzero((gaps>.055)&(gaps<.32))>=4
            repeats=[bool(coursed(frame)) for frame in (rgb,other)]
            result["wallTextureEvidence"]=dict(region="paired wall mask excluding trim and apertures",
                residual80=[round(v,2) for v in texture], horizontalCourses=repeats,
                samplePitchM=round(1/scale,4),tone=tone,
                interpretation="unresolved" if max(texture)>=6.5 or any(repeats) else "smooth finish; substrate unresolved")
            if max(texture)<6.5 and not any(repeats) and min(tone)>108 and max(tone)-min(tone)<40:
                result["fieldSurface"]="smooth pale render"
        from shopfront_survey import shop_field, framed_lights, covers, apron_evidence, under_cover_bay
        clear = blocked==0 if blocked is not None else np.ones((h,w),bool)
        field = shop_field((rgb,other),(labels,second),clear,scale)
        if field:
            field["covers"]=covers((rgb,other),field,scale)
            field["textureEvidence"]=apron_evidence((rgb,other),clear,field,scale)
            lights=framed_lights((rgb,other),(labels,second),valid,field,scale)
            for cover in field["covers"]:
                bay=under_cover_bay((rgb,other),field,cover,scale)
                if bay:lights.append(bay)
            for light in lights:
                if not conflicts(light,parts):
                    parts.append(light)
            result["shopField"]=field
        result["_lowSeeds"]=[clipped_candidates(m,h,scale) for m in (labels,second)]
    return result


def commercial(im,other,scale,floor,base):
    """Measure street fascia heights, metal door slats and continuous upper piers."""
    h,w=im.shape[:2]
    gray=cv2.cvtColor(im,cv2.COLOR_RGB2GRAY).astype('float32')
    gray2=cv2.cvtColor(other,cv2.COLOR_RGB2GRAY).astype('float32')
    valid=surface_agreement(im,other)>.25
    levels=floor-base+(h-np.arange(h)-.5)/scale
    sections=[]
    axes=[]
    for y in np.flatnonzero(levels>5.5)[::max(3,round(.29*scale))]:
        row=np.median(gray[max(0,y-2):y+3],axis=0)
        dark,light=np.percentile(row,[28,86])
        if light-dark<39:continue
        bright=np.r_[False,row>dark+(light-dark)*.68,False]
        limits=np.flatnonzero(bright[1:]!=bright[:-1])
        runs=[(l+r)*.5/scale for l,r in limits.reshape(-1,2) if 0<l<r<w and .13<(r-l)/scale<.86]
        for a,b in zip(runs,runs[1:]):
            if 1.4<b-a<4.8:axes.append([round(a,3),round(b-a,3)])
    for left in range(0,w,max(1,round(3.0*scale))):
        right=min(w,left+round(3.0*scale))
        if right-left<.75*scale:continue
        low=(levels>.55)&(levels<3.5)
        slats=False
        if np.count_nonzero(low)>.85*scale:
            # A roller door has fine, repeated horizontal highlights over most of its width.
            def striated(channel):
                patch=channel[low,left:right]
                column=cv2.GaussianBlur(patch,(1,5),0)-cv2.GaussianBlur(patch,(1,15),0)
                z=np.median(column,axis=1)
                peaks=np.flatnonzero((z[1:-1]>z[:-2])&(z[1:-1]>z[2:])&(z[1:-1]>.6))+1
                intervals=np.diff(peaks)/scale
                return len(intervals)>=4 and np.mean((intervals>.045)&(intervals<.23))>.65 and np.mean(abs(z))>.78
            slats=striated(gray) and striated(gray2)
        profile=np.median(gray[:,left:right],axis=1)
        jump=max(2,round(.28*scale));candidates=np.where((levels>3.5)&(levels<7.3)&(np.arange(h)>jump)&(np.arange(h)<h-jump))[0]
        sill=None
        if len(candidates):
            delta=profile[candidates-jump]-profile[candidates+jump]
            pos=int(candidates[np.argmax(delta)])
            if max(delta)>38:sill=floor+(h-pos)/scale
        high=(levels>5.3)&(levels<12.5)
        rail=swatch(im,valid&high[:,None],86) if high.any() else None
        if low.any():
            mask=valid[low,left:right]
            tone=swatch(im[low,left:right],mask,43)
        else:tone=None
        sections.append(dict(l=left/scale,r=right/scale,y=sill-floor if sill is not None else 0,
                             fascia=sill is not None,slats=bool(slats),tone=tone,rail=rail,
                             axes=axes if left==0 else []))
    return sections


def survey(view,peer,edge,bottom,top,block_view=None,mask_rectified=False,extra_peers=(),verified_plane=False,peer_transform=None):
    """Prefer two full elevations. Fall back to the mutually visible survey section."""
    a,b=map(np.asarray,edge);axis=(b-a)/np.linalg.norm(b-a);mid=view.a+view.span*.5
    center=np.dot(mid-a,axis);length=np.linalg.norm(b-a)
    lo=max(0,center-17.5);hi=min(length,center+17.5)
    depth=np.dot(view.a-a,view.normal)
    def sample(camera,left,right,floor,ceiling,size):
        start=a+axis*left+view.normal*depth;end=a+axis*right+view.normal*depth
        return WallView(camera.image,camera.cam,camera.eye,start,end,floor,ceiling-floor).sample(*size)
    local_left=np.dot(view.a-a,axis)
    for left,right,floor,ceiling in [(lo,hi,bottom,min(top,bottom+14)),(local_left,local_left+view.length,view.base,view.base+view.height)]:
        width=right-left;height=ceiling-floor
        if min(width,height)<1:continue
        scale=min(52,1280/width,720/height)
        size=(round(width*scale),round(height*scale))
        im=sample(view,left,right,floor,ceiling,size);other=sample(peer,left,right,floor,ceiling,size)
        if im is None or other is None:continue
        first=cv2.resize(im,(W,H));second=cv2.resize(other,(W,H))
        same_frame=(abs(left-local_left)<.01 and abs(width-view.length)<.01
                    and abs(floor-view.base)<.01 and abs(height-view.height)<.01)
        affine=(peer_transform.copy() if peer_transform is not None and same_frame
                else register(first,second,verified_plane))
        if affine is None:continue
        # Conjugate the registration by the anisotropic resize.
        s=np.asarray(size)/(W,H)
        affine[:,:2]*=s[:,None]/s[None,:];affine[:,2]*=s
        other=cv2.warpAffine(other,affine,size,flags=cv2.INTER_LINEAR|cv2.WARP_INVERSE_MAP)
        mask=sample(block_view,left,right,floor,ceiling,size) if block_view is not None else None
        if mask_rectified:
            from photo_filter import obstacles
            mask=cv2.bitwise_or(obstacles(im),obstacles(other))
        result=measure(im,other,scale,mask,paired_geometry=mask_rectified)
        if mask_rectified:
            from survey_thresholds import recover
            result["pairedGeometry"]=True
            seeds=result.pop("_lowSeeds")
            def needs_view(seed):
                x=(seed[0]+seed[2])/(2*scale)
                return not any(p["kind"]=="door" and p["box"][0]-.18<x<p["box"][2]+.18 for p in result["openings"])
            seeds=[[s for s in row if needs_view(s)] for row in seeds]
            if any(seeds) and abs(floor-bottom)<.12:
                # Preserve the wall registration when extending below the first
                # crop. The new pixels are sampled from each original panorama.
                add=round(1.75*scale);new_size=(size[0],size[1]+add)
                images=[];sources=[];proposals=[]
                for i,camera in enumerate([view,peer,*extra_peers]):
                    lower=sample(camera,left,right,floor-add/scale,ceiling,new_size)
                    if lower is None:continue
                    if i:
                        alignment=affine if i==1 else register(first,cv2.resize(lower[:size[1]],(W,H)),verified_plane)
                        if alignment is None:continue
                        if i>1:
                            alignment[:,:2]*=s[:,None]/s[None,:];alignment[:,2]*=s
                        lower=cv2.warpAffine(lower,alignment,new_size,flags=cv2.INTER_LINEAR|cv2.WARP_INVERSE_MAP)
                    images.append(lower);sources.append(camera.cam["page"]);proposals.append(seeds[i] if i<2 else [])
                if len(images)>=2:
                    doors,unknown=recover(images,sources,size[1],scale,proposals,mask)
                    result["entryReframing"]=dict(belowCropM=add/scale,views=sources,unknown=unknown)
                    for door in doors:
                        l,lo,r,hi=door["box"]
                        if any(p["kind"]=="door" and min(r,p["box"][2])>max(l,p["box"][0]) for p in result["openings"]):continue
                        # Only replace a conflicting fragment of this aperture.
                        # Keep an independently observed display and its sill
                        # clear of the entrance casing. If the separating jamb
                        # is too narrow for a door, preserve the ambiguity.
                        for pane in result["openings"]:
                            if pane["kind"]!="shop_glazing":continue
                            pl,pb,pr,pt=pane["box"]
                            if min(pt,hi)<=max(pb,lo):continue
                            mid=(pl+pr)*.5
                            if mid<l and pr<r:l=max(l,pr+.215)
                            if mid>r and pl>l:r=min(r,pl-.215)
                        if r-l<.60:
                            unknown.append(dict(centerM=round((l+r)*.5,3),reason="insufficient clearance between displays"))
                            continue
                        door["box"]=[l,lo,r,hi]
                        def same_leaf(p):
                            a,b,c,d=p["box"]
                            return l<(a+c)*.5<r and min(hi,d)-max(lo,b)>.40*(d-b)
                        result["openings"]=[p for p in result["openings"] if not same_leaf(p)]
                        result["openings"].append(door)
        if top-bottom>14:result["storeys"]=commercial(im,other,scale,floor,bottom)
        result.update(start=(a+axis*left).tolist(),width=width,base=floor,height=height)
        result["_wallImage"]=im  # For ai_fronts; FacadePhotos removes it before saving.
        return result
    return {}


def on_edge(observation,edge,axis):
    section=observation["parts"];a,b=map(np.asarray,edge)
    start=np.asarray(section["start"]);length=math.dist(a,b)
    delta=np.dot(start-a,axis);left=max(0.,delta);right=min(length,delta+section["width"])
    if right-left<1.:return None
    shift=delta-left;span=right-left
    parts=[]
    for part in section["openings"]:
        l,lo,r,hi=part["box"];l+=shift;r+=shift
        if l<-.20 or r>span+.20:continue
        parts.append(dict(part,box=[max(0,l),lo,min(span,r),hi]))
    if not parts:return None
    paint=[[u+shift,col] for u,col in section["paint"] if 0<=u+shift<=span]
    bands=[[max(0,l+shift),lo,min(span,r+shift),hi,col] for l,lo,r,hi,col in section["bands"]
           if min(span,r+shift)-max(0,l+shift)>.45]
    start=(a+(b-a)*left/length).tolist()
    data=dict(start=start,width=span,base=section["base"],height=section["height"],openings=parts,paint=paint,bands=bands)
    return dict(observation,parts=data,sourceWall=[a.tolist(),b.tolist(),data["base"],data["height"]],
                registrationWall=observation["sourceWall"],candidateRects=[],openingProfiles=[],openingCandidates=len(parts))
