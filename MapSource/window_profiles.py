"""Find upright or arched openings which recur in two calibrated street views."""
import cv2
import numpy as np

def outlines(reference,other,width,height):
    h,w=reference.shape[:2]
    def edge_likelihood(image):
        gray=cv2.cvtColor(image,cv2.COLOR_RGB2GRAY)
        edges=cv2.Canny(cv2.GaussianBlur(gray,(3,3),0),37,98)
        distance=cv2.distanceTransform(255-edges,cv2.DIST_L2,3)
        return np.exp(-distance*distance/3.2).astype("float32")
    common=np.minimum(edge_likelihood(reference),edge_likelihood(other))
    candidates=[]
    for mw in (.75,1.1,1.45):
        bw=round(mw/width*w)
        if not 5<=bw<=w//2:continue
        for mh in (1.25,1.65,2.15):
            bh=round(mh/height*h)
            if not 9<=bh<h*.8:continue
            rise=max(2,round(mw*.40/height*h))
            if rise>=bh*.48:continue
            def score(points):
                kernel=np.zeros((bh+1,bw+1),np.float32)
                for x,y in points:kernel[round(y),round(x)]=1
                kernel/=max(1,kernel.sum())
                return cv2.matchTemplate(common,kernel,cv2.TM_CCORR)
            ys=np.linspace(rise+1,bh-1,13)
            sides=np.minimum(score([(0,y) for y in ys]),score([(bw,y) for y in ys]))
            xx=np.linspace(1,bw-1,11)
            bottom=score([(x,bh) for x in xx])
            flat=score([(x,0) for x in xx])
            arc=score([(x,rise*(1-np.sqrt(max(0,1-(x/(bw*.5)-1)**2)))) for x in xx])
            arched=(arc>flat+.13)&(arc>.64)
            head=np.where(arched,arc,flat)
            measure=sides*.42+head*.38+bottom*.20
            peaks=(measure>=cv2.dilate(measure,np.ones((7,7),np.uint8))-.00001)&(sides>.61)&(bottom>.44)&(head>.59)&(measure>.70)
            for y,x in zip(*np.where(peaks)):
                if x<3 or y<2 or x+bw>=w-3 or y+bh>=h-2:continue
                interior=reference[y+rise+1:y+bh-1,x+2:x+bw-1]
                if not interior.size:continue
                rim=np.concatenate((reference[y+rise:y+bh,x-3:x-1].reshape(-1,3),reference[y+rise:y+bh,x+bw+1:x+bw+3].reshape(-1,3)))
                color=np.median(interior.reshape(-1,3),axis=0);wall=np.median(rim,axis=0)
                if np.linalg.norm(color-wall)<21 or color[1]>1.17*color[0] and color[1]>1.12*color[2]:continue
                candidates.append((float(measure[y,x]),x,y,bw,bh,bool(arched[y,x])))
    keep=[]
    for confidence,x,y,bw,bh,arch in sorted(candidates,reverse=True):
        if any(max(0,min(x+bw,l+rw)-max(x,l))*max(0,min(y+bh,t+rh)-max(y,t))>.32*min(bw*bh,rw*rh) for l,t,rw,rh,_ in keep):continue
        keep.append((x,y,bw,bh,arch))
        if len(keep)==32:break
    return [[round(x/w,4),round(1-(y+bh)/h,4),round(bw/w,4),round(bh/h,4),arch] for x,y,bw,bh,arch in keep]