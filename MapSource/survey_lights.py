"""Match aperture-sized components across two independently segmented wall views."""
import cv2
import numpy as np


def components(labels,classes,scale):
    mask=np.uint8(np.isin(labels,classes))
    k=max(3,round(scale*.11))|1
    mask=cv2.morphologyEx(mask,cv2.MORPH_CLOSE,np.ones((k,k),np.uint8))
    return [cv2.boundingRect(c) for c in cv2.findContours(mask,cv2.RETR_EXTERNAL,cv2.CHAIN_APPROX_SIMPLE)[0]
            if cv2.contourArea(c)>.12*scale*scale]


def overlap(a,b):
    l,t,w,h=a;x,y,d,k=b
    return max(0,min(l+w,x+d)-max(l,x))*max(0,min(t+h,y+k)-max(t,y))


def paired_lights(rgb,peer,labels,second,blocked,scale,edge):
    from survey_parts import head_shape,divisions,swatch
    h,w=labels.shape;gray=cv2.cvtColor(rgb,cv2.COLOR_RGB2GRAY)
    result=[]
    for kind,classes in (("shop_glazing",(3,12)),("window",(3,8))):
        mask=np.isin(labels,classes);peer_mask=np.isin(second,classes)
        others=components(second,classes,scale)
        for first in components(labels,classes,scale):
            x,y,d,k=first
            if not (.41<d/scale<(5.2 if kind=="shop_glazing" else 2.65) and .42<k/scale<3.65 and .22<d/k<3.0):continue
            options=[]
            for other in others:
                area=overlap(first,other)
                if area<.58*min(d*k,other[2]*other[3]) or area<.38*max(d*k,other[2]*other[3]):continue
                options.append((area/(d*k+other[2]*other[3]-area),other))
            if not options:continue
            score,other=max(options)
            l,t,dw,dh=np.rint((np.array(first)+other)*.5).astype(int);r,b=l+dw,t+dh
            region=np.s_[t:b,l:r];joint=mask[region]&peer_mask[region]
            visible=joint if blocked is None else joint & (blocked[region]==0)
            if visible.mean()<.19 or visible.sum()<joint.sum()*.50:continue
            primary,secondary=labels[region],second[region]
            if kind=="shop_glazing":
                # 'Shop' describes a use, not a pane. Require a shop panel and
                # window pixels, with a glazed counterface in the peer image.
                if (h-b)/scale>1.25 or dw/scale<.85 or min(np.mean(z==3) for z in (primary,secondary))<.08:continue
                if max(np.mean(z==12) for z in (primary,secondary))<.18:continue
                if dw/dh<.56 or dh/scale<1.2:continue
            elif max(np.mean(z==3) for z in (primary,secondary))<.075:
                # Closed shutter pairs can cover all of the glazing. Require
                # independent blind masks and horizontal slats in both images.
                if min((z==8).mean() for z in (primary,secondary))<.46:continue
                def slatted(im):
                    sample=cv2.cvtColor(im[region],cv2.COLOR_RGB2GRAY)
                    stripe=np.median(sample[:,dw//4:3*dw//4],axis=1)
                    return np.count_nonzero((stripe[1:-1]>stripe[:-2]+1)&(stripe[1:-1]>stripe[2:]+1))>=4
                if not all(slatted(im) for im in (rgb,peer)):continue
            if kind=="window" and any(overlap((l,t,dw,dh),p["pixels"])>.26*dw*dh for p in result):continue
            # Head curvature needs an edge in both images. Do not use shutters
            # at the jambs as evidence for the curvature of the glazing.
            rise,head=head_shape(edge,np.uint8(mask),l,t,r,b,scale)
            if (primary==8).mean()>.30 or kind=="shop_glazing":rise=0;head=t
            tone=swatch(rgb[region],visible,44)
            if tone is None:continue
            rim=max(2,round(scale*.10))
            flanks=np.concatenate((rgb[t:b,max(0,l-rim):l],rgb[t:b,r:min(w,r+rim)]),axis=1)
            trim=np.median(flanks,axis=(0,1)).astype(int).tolist() if flanks.size else tone
            leaf=min((z==8).mean() for z in (primary,secondary))>.32
            glass=gray[max(t,round(head+rise)):b,l:r]
            if not glass.size:continue
            result.append(dict(kind=kind,pixels=(l,t,dw,dh),box=[l/scale,(h-b)/scale,r/scale,(h-head)/scale],
                  tone=tone,trim=trim,rise=round(rise/scale,3),barsX=divisions(glass,0,dw/scale),
                  barsY=[round(1-u,3) for u in divisions(glass,1,dh/scale)],shutters=False,
                  shutterCover=bool(leaf and kind=="window"),clipped=bool(min(t,h-b,l,w-r)<3),
                  evidence="paired semantic aperture outlines",outlineIoU=round(float(score),2)))
    for p in result:p.pop("pixels")
    return result
