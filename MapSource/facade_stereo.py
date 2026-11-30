"""Recover facade relief from overlapping street photos registered to a surveyed wall."""
import math
import cv2
import numpy as np

W,H=320,192
COLS,ROWS=25,17
DEPTHS=np.array([0.,.25,.5,.8,1.15,1.55,2.,2.5],np.float32)


def gray(rgb):
    return cv2.cvtColor(rgb,cv2.COLOR_RGB2GRAY)


def register(reference,other,verified_plane=False):
    """Register the dominant plane. Residual parallax is kept for stereo."""
    sift=cv2.SIFT_create(nfeatures=650,contrastThreshold=.014)
    a,da=sift.detectAndCompute(gray(reference),None)
    b,db=sift.detectAndCompute(gray(other),None)
    if da is None or db is None or len(db)<2:return None
    pairs=cv2.BFMatcher().knnMatch(da,db,k=2)
    good=[m for m,n in pairs if m.distance<.77*n.distance]
    if len(good)<10:return None
    x=np.float32([a[m.queryIdx].pt for m in good]);y=np.float32([b[m.trainIdx].pt for m in good])
    transform,inliers=cv2.estimateAffine2D(x,y,method=cv2.RANSAC,ransacReprojThreshold=2.6,maxIters=1400)
    if transform is None:return None
    if inliers.sum()<9 or inliers.mean()<.42:
        if not verified_plane:return None
        # Repeated windows create distant lookalikes in the descriptor list.
        # On a triangulated plane, check reciprocal matches near their projected
        # positions and require visible image agreement across the elevation.
        reverse=cv2.BFMatcher().match(db,da)
        mutual=[m for m in good if reverse[m.trainIdx].trainIdx==m.queryIdx
                and abs(a[m.queryIdx].pt[0]-b[m.trainIdx].pt[0])<W*.09
                and abs(a[m.queryIdx].pt[1]-b[m.trainIdx].pt[1])<H*.09]
        if len(mutual)<14:return None
        x=np.float32([a[m.queryIdx].pt for m in mutual]);y=np.float32([b[m.trainIdx].pt for m in mutual])
        transform,inliers=cv2.estimateAffine2D(x,y,ransacReprojThreshold=2.6)
        if transform is None or inliers.sum()<13 or inliers.mean()<.58:return None
        corners=np.float32([[0,0],[W,0],[0,H],[W,H]])
        if np.max(abs((corners@transform[:,:2].T+transform[:,2]-corners)/(W,H)))>.11:return None
        agree=(agreement(reference,warp(other,transform))>.52).astype(np.float32)
        if np.count_nonzero(cv2.resize(agree,(2,2),interpolation=cv2.INTER_AREA)>.20)<3:return None
    keep=x[inliers.ravel()>0]
    if np.ptp(keep[:,0])<W*.27 or np.ptp(keep[:,1])<H*.23:return None
    corners=np.array([[0,0],[W,0],[W,H],[0,H]],np.float32)
    moved=corners@transform[:,:2].T+transform[:,2]
    stretch=np.linalg.svd(transform[:,:2],compute_uv=False)
    if np.linalg.det(transform[:,:2])<=0 or min(stretch)<.70 or max(stretch)>1.35 or np.max(abs((moved-corners)/(W,H)))>.28:return None
    return transform


def warp(image,transform):
    return cv2.warpAffine(image,transform,(W,H),flags=cv2.INTER_LINEAR|cv2.WARP_INVERSE_MAP,borderMode=cv2.BORDER_CONSTANT)


def agreement(a,b):
    a=gray(a).astype(np.float32);b=gray(b).astype(np.float32)
    avg=lambda x:cv2.boxFilter(x,-1,(13,13))
    ma,mb=avg(a),avg(b)
    va=np.maximum(0,avg(a*a)-ma*ma);vb=np.maximum(0,avg(b*b)-mb*mb)
    corr=(avg(a*b)-ma*mb)/np.sqrt(va*vb+16.)
    corr[(va<36)|(vb<36)|(b<3)]=-1.
    return np.clip(corr,-1,1)


def surface_agreement(photo,aligned):
    # On plain masonry and glass an intensity correlation has no texture to
    # measure. Matching colour in aligned low-contrast patches supplies evidence.
    corr=agreement(photo,aligned)
    smooth=cv2.GaussianBlur(photo,(7,7),0).astype(np.float32)
    other=cv2.GaussianBlur(aligned,(7,7),0).astype(np.float32)
    error=np.max(np.abs(smooth-other),axis=2)
    quiet=np.max(np.abs(smooth-photo),axis=2)<7
    consistent=cv2.blur((quiet & (error<17) & (other.mean(axis=2)>12)).astype(np.float32),(11,11))
    return np.maximum(corr,np.where(consistent>.82,.7,-1))


def opening_rectangles(photo,other,length,height):
    """Accept framed rectangles only when their edges recur in a second photograph."""
    edges=cv2.Canny(cv2.GaussianBlur(gray(photo),(3,3),0),35,105)
    other_edges=cv2.dilate(cv2.Canny(gray(other),32,102),np.ones((5,5),np.uint8))
    closed=cv2.morphologyEx(edges,cv2.MORPH_CLOSE,np.ones((3,3),np.uint8))
    found=[]
    for curve in cv2.findContours(closed,cv2.RETR_LIST,cv2.CHAIN_APPROX_SIMPLE)[0]:
        x,y,w,h=cv2.boundingRect(curve);mw=w/W*length;mh=h/H*height
        if not (.42<mw<2.8 and .52<mh<2.85 and .28<mw/mh<2.6):continue
        if min(x,y)<3 or x+w>=W-3 or y+h>=H-2 or w*h<100:continue
        if cv2.contourArea(curve)<.68*w*h:continue
        rect=other_edges[y:y+h,x:x+w]
        if min(np.mean(rect[:3].max(0)>0),np.mean(rect[-3:].max(0)>0),
               np.mean(rect[:,:3].max(1)>0),np.mean(rect[:,-3:].max(1)>0))<.49:continue
        inside=photo[y+2:y+h-2,x+2:x+w-2]
        tint=inside.mean(axis=(0,1))
        if tint[1]>1.13*tint[0] and tint[1]>1.12*tint[2]:continue
        # Contrast with the surrounding wall helps reject siding courses and blind panels.
        rim=np.vstack([photo[y-3,x:x+w],photo[y+h+1,x:x+w],photo[y:y+h,x-3],photo[y:y+h,x+w+1]])
        if np.linalg.norm(np.median(inside.reshape(-1,3),axis=0)-np.median(rim,axis=0))<23:continue
        found.append((w*h,x,y,w,h))
    accepted=[]
    for area,x,y,w,h in sorted(found,reverse=True):
        if any(max(0,min(x+w,l+ww)-max(x,l))*max(0,min(y+h,t+hh)-max(y,t))>.25*min(area,ww*hh) for l,t,ww,hh in accepted):continue
        accepted.append((x,y,w,h))
        if len(accepted)>=20:break
    return [[round(x/W,4),round(1-(y+h)/H,4),round(w/W,4),round(h/H,4)] for x,y,w,h in accepted]


def locate_wall(reference,photo,others,local_matches=False):
    """Fit a facade plane from calibrated rays which converge from three cameras."""
    if len(others)<2:return None
    sift=cv2.SIFT_create(nfeatures=800,contrastThreshold=.012)
    features,desc=sift.detectAndCompute(gray(photo),None)
    if desc is None:return None
    xy=np.float32([key.pt for key in features])
    tracks=[[(reference.eye,ray)] for ray in reference.rays(xy,W,H)]
    matcher=cv2.BFMatcher()
    for view,rgb in others:
        features2,desc2=sift.detectAndCompute(gray(rgb),None)
        if desc2 is None or len(desc2)<2:continue
        if local_matches:
            # Search within the projected wall neighbourhood. Identical sashes
            # several bays away otherwise displace genuine three-camera tracks.
            target=np.float32([key.pt for key in features2])
            delta=np.abs(xy[:,None,:]-target[None,:,:])
            allowed=np.uint8((delta[:,:,0]<W*.17)&(delta[:,:,1]<H*.13))
            nearest=matcher.knnMatch(desc,desc2,k=2,mask=allowed)
            back={m.queryIdx:m.trainIdx for m in matcher.match(desc2,desc,mask=allowed.T.copy())}
            pairs=[pair[0] for pair in nearest if len(pair)==2 and pair[0].distance<.76*pair[1].distance
                   and back.get(pair[0].trainIdx)==pair[0].queryIdx]
        else:
            pairs=[a for a,b in matcher.knnMatch(desc,desc2,k=2) if a.distance<.72*b.distance]
        if not pairs:continue
        match_xy=np.float32([features2[m.trainIdx].pt for m in pairs])
        for m,ray in zip(pairs,view.rays(match_xy,W,H)):
            track=tracks[m.queryIdx]
            if all(np.linalg.norm(eye-view.eye)>.8 for eye,_ in track):track.append((view.eye,ray))
    points=[]
    for i,track in enumerate(tracks):
        if len(track)<3:continue
        eyes=np.array([eye for eye,_ in track]);rays=np.array([ray for _,ray in track])
        projectors=np.eye(3)-rays[:,:,None]*rays[:,None,:]
        matrix=projectors.sum(axis=0)
        if np.linalg.cond(matrix)>450:continue
        position=np.linalg.solve(matrix,np.einsum("nij,nj->i",projectors,eyes))
        vectors=position-eyes
        miss=np.linalg.norm(np.einsum("nij,nj->ni",projectors,vectors),axis=1)
        if miss.max()>.22 or (vectors*rays).sum(axis=1).min()<2:continue
        depth=(position[[0,2]]-reference.a)@reference.normal
        points.append((xy[i,0],xy[i,1],depth))
    if len(points)<6:return None
    points=np.asarray(points)
    middle=np.median(points[:,2])
    inliers=points[np.abs(points[:,2]-middle)<.38]
    if len(inliers)<6 or len(inliers)<.65*len(points):return None
    if np.ptp(inliers[:,0])<W*.22 or np.ptp(inliers[:,1])<H*.2:return None
    return float(np.median(inliers[:,2])),len(inliers)


def recover(reference,base,others,projected_registration=False):
    """Plane-sweep matching with independently aligned views and texture/occlusion rejection."""
    others=list(others)
    fit=locate_wall(reference,base,others)
    if fit is None and projected_registration:
        fit=locate_wall(reference,base,others,local_matches=True)
    if fit:
        offset,tracks=fit
        # Distant foreground planes cannot anchor a surveyed building.
        if abs(offset)>2.8:return None
        reference=reference.parallel(offset)
        base=reference.sample(W,H)
        if base is None:return None
        aligned=[]
        for view,_ in others:
            view=view.parallel(offset)
            img=view.sample(W,H)
            if img is not None:aligned.append((view,img))
        others=aligned
    valid=[]
    tangent=reference.span/reference.length
    for view,photo in others:
        offset=(view.eye-reference.eye)[[0,2]]
        if abs(offset@tangent)<1.0 or np.linalg.norm(offset)>min(18.,reference.length*1.7):continue
        transform=register(base,photo,projected_registration and bool(fit))
        if transform is None:continue
        candidate=warp(photo,transform)
        if (agreement(base,candidate)>.52).mean()<.16:continue
        valid.append((view,transform,candidate))
        if len(valid)==4:break
    if not valid:return None
    # Expose agreement from distinct camera positions in the reference frame.
    scores=np.stack([surface_agreement(base,candidate) for _,_,candidate in valid])
    support=np.sort(scores,axis=0)[-min(2,len(valid))]
    openings=opening_rectangles(base,valid[0][2],reference.length,reference.height)
    from window_profiles import outlines
    shaped=outlines(base,valid[0][2],reference.length,reference.height) if fit else []
    result=dict(shaped=shaped,cols=COLS,rows=ROWS,depth=np.zeros((ROWS,COLS),np.float32),openings=openings,
                photo=base,view=reference,peer=valid[0][0],peerTransform=valid[0][1],peers=[v for v,_,_ in valid],planeFit=fit,support=support,sources=[view.cam for view,_,_ in valid])
    if len(valid)<3 or fit is None:return result
    # Keep a third camera out of plane selection and use it to reject spurious relief.
    check,check_transform,flat_check=valid[-1]
    valid=valid[:-1]
    scores=[]
    for depth in DEPTHS:
        ref=reference.sample(W,H,float(depth))
        if ref is None:break
        votes=[]
        for view,transform,_ in valid:
            image=view.sample(W,H,float(depth))
            if image is None:continue
            score=agreement(ref,warp(image,transform))
            votes.append(cv2.resize(score,(COLS,ROWS),interpolation=cv2.INTER_AREA))
        if len(votes)<2:break
        # A projection must improve correspondence in two separate cameras.
        scores.append(np.sort(np.stack(votes),axis=0)[-2])
    if len(scores)<3:return result
    scores=np.stack(scores)
    index=np.argmax(scores-np.arange(len(scores))[:,None,None]*.009,axis=0)
    best=np.take_along_axis(scores,index[None],axis=0)[0]
    depths=DEPTHS[index]
    color=cv2.resize(base,(COLS,ROWS),interpolation=cv2.INTER_AREA).astype(float)
    green=(color[:,:,1]>color[:,:,0]*1.12)&(color[:,:,1]>color[:,:,2]*1.12)
    use=(best>.55)&(best-scores[0]>.12)&~green
    use[[0,-1],:]=False;use[:,[0,-1]]=False
    depths[~use]=0
    depths=cv2.medianBlur(depths,3)
    # Keep coherent patches. Isolated parallax can come from passing people or branches.
    n,labels,stats,_=cv2.connectedComponentsWithStats((depths>0).astype(np.uint8))
    for i in range(1,n):
        if stats[i,cv2.CC_STAT_AREA]<4:depths[labels==i]=0
    depths[depths>1.15]=0
    if np.any(depths):
        dense=cv2.resize(depths,(W,H),interpolation=cv2.INTER_LINEAR)
        trial=check.sample(W,H,dense)
        trial_ref=reference.sample(W,H,dense)
        if trial is not None and trial_ref is not None:
            improved=agreement(trial_ref,warp(trial,check_transform))-agreement(base,flat_check)
            for i in range(1,n):
                region=(labels==i)&(depths>0)
                mask=cv2.resize(region.astype(np.uint8),(W,H),interpolation=cv2.INTER_NEAREST)>0
                if mask.any() and np.median(improved[mask])<.06:depths[region]=0
        else:depths.fill(0)
    result["depth"]=depths
    return result
