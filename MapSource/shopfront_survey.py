"""Detect a continuous shop surround underneath a separately observed upper wall."""
import cv2
import numpy as np


def runs(mask):
    changes = np.flatnonzero(np.diff(np.r_[False, mask, False].astype(int)))
    return zip(changes[::2], changes[1::2])


def shop_field(images, labels, clear, scale):
    height, width = clear.shape
    low = max(0, height - round(2.35 * scale))
    if width < scale * 2.8 or min((mask[low:] == 12).mean() for mask in labels) < .085:
        return
    # A semantic shop label includes the wall, products and people. Find the
    # actual joinery head from a long horizontal boundary in both photographs.
    strip = max(2, round(.18 * scale))
    frames = [cv2.blur(im.astype(np.float32), (strip, strip)) for im in images]
    best = None
    for y in range(max(strip, height - round(4.6 * scale)), height - round(2.45 * scale)):
        differences = [f[y-strip] - f[y+strip] for f in frames]
        supported = (np.linalg.norm(differences[0], axis=1) > 42) & (np.linalg.norm(differences[1], axis=1) > 42)
        supported &= (differences[0] * differences[1]).sum(axis=1) > 0
        supported &= clear[y-strip] & clear[y+strip]
        if supported.mean() < .48:
            continue
        strength = np.minimum(*(np.linalg.norm(d, axis=1) for d in differences))
        score = np.median(strength) * supported.mean()
        if best is None or score > best[0]:
            best = score, y, supported
    if best is None:
        return
    _, y, supported = best
    cols = np.flatnonzero(supported)
    # Only extend to the edge when the header is visible there. Keep blanks
    # outside the photographed frontage and decline large gaps between tenants.
    if np.diff(cols).max(initial=0) > width * .22:
        return
    l, r = int(cols[0]), int(cols[-1]) + 1
    if r-l < 2.6*scale:
        return
    tones = []
    for f in frames:
        strip_pixels = f[y+strip:y+3*strip, l:r]
        mask = clear[y+strip:y+3*strip, l:r]
        if mask.mean() < .48:
            return
        tones.append(np.median(strip_pixels[mask], axis=0))
    if np.linalg.norm(tones[0]-tones[1]) > 45:
        return
    # Persistent vertical strips below the sign band isolate painted stiles
    # from seasonal decorations, printed lettering and changing reflections.
    low_slice = slice(height-round(1.8*scale), height-round(.63*scale))
    strips = [f[low_slice,l:r] for f in frames]
    medians = [np.median(v,axis=0) for v in strips]
    uniform = np.logical_and.reduce([(np.linalg.norm(v-m,axis=2)<13).mean(axis=0)>.52
                                     for v,m in zip(strips,medians)])
    uniform &= clear[low_slice,l:r].mean(axis=0)>.68
    uniform &= np.linalg.norm(medians[0]-medians[1],axis=1)<24
    fascia_tone=np.median(tones,axis=0).round().astype(int).tolist()
    if uniform.sum()>max(6,.12*(r-l)):
        tones=[m[uniform] for m in medians]
        tones=[np.percentile(m,65,axis=0) for m in tones]
    tone = np.median(tones, axis=0).round().astype(int).tolist()
    return dict(box=[l/scale, 0., r/scale, (height-y)/scale], tone=tone,fasciaTone=fascia_tone,
                evidence="paired shop masks and continuous fascia boundary")


def framed_lights(images, labels, valid, field, scale):
    """Look for jambs, head and sill of a display inside the measured shop."""
    h, w = valid.shape
    left, _, right, cap = field["box"]
    grays = [cv2.cvtColor(im, cv2.COLOR_RGB2GRAY).astype(np.float32) for im in images]
    # Use signed gradients: opposite contrasts in the other image often come
    # from reflections. Allow a small registration error in the peer.
    def common(axis):
        grads = [cv2.Sobel(g, cv2.CV_32F, 1-axis, axis, ksize=3)/4 for g in grays]
        kernel = np.ones((3,3),np.uint8)
        return np.maximum.reduce([np.minimum(np.maximum(sign*grads[0],0),
                       cv2.dilate(np.maximum(sign*grads[1],0),kernel)) for sign in (-1,1)])
    xedge, yedge = common(0), common(1)
    sub = xedge[h-round(1.72*scale):h-round(.77*scale)]
    if not sub.size:
        return []
    score = (sub > 3.5).mean(axis=0) * np.clip(sub,0,22).mean(axis=0)
    peaks = []
    for x in np.argsort(-score):
        if score[x] < 1.35:
            break
        if left*scale <= x <= right*scale and all(abs(x-v) > .22*scale for v in peaks):
            peaks.append(int(x))
    found = []
    peaks.sort()
    for l,r in zip(peaks,peaks[1:]):
        if not .54*scale < r-l < 3.5*scale:
            continue
        margin = max(2,round((r-l)*.12))
        strip = yedge[:,l+margin:r-margin]
        line = (strip > 3.5).mean(axis=1) * np.clip(strip,0,24).mean(axis=1)
        def rail(lo,hi):
            a,b=max(1,h-round(hi*scale)),min(h-1,h-round(lo*scale))
            if b <= a:return None
            y=a+int(line[a:b].argmax())
            return y if line[y] > 1.7 else None
        top, bottom = rail(1.65,min(cap-.20,2.95)), rail(.12,.95)
        if top is None or bottom is None or bottom-top < .95*scale:
            continue
        roi = np.s_[top+2:bottom-2,l+margin:r-margin]
        if valid[roi].mean()<.38 or min((m[roi]==12).mean() for m in labels)<.12:
            continue
        pixels = images[0][roi][valid[roi]]
        if len(pixels)<10 or np.std(pixels.mean(axis=1))<6:
            continue
        found.append(dict(kind="shop_glazing",box=[l/scale,(h-bottom)/scale,r/scale,(h-top)/scale],
                tone=np.median(pixels,axis=0).astype(int).tolist(),trim=field["tone"],
                rise=0,barsX=[],barsY=[],shutters=False,clipped=False,
                evidence="paired display jambs with a head and sill"))
    return found


def covers(images, field, scale):
    """Require matching rows of colored panels with a projecting lower edge."""
    h, w = images[0].shape[:2]
    left, _, right, cap = field["box"]
    row_sets=[]
    for image in images:
        hsv=cv2.cvtColor(image,cv2.COLOR_RGB2HSV)
        y0=max(0,h-round((cap-.12)*scale));y1=h-round(1.85*scale)
        if y1-y0<.22*scale:return []
        panels=[]
        # A hue bin may wrap around red. Restrict detections to the actual field.
        for hue in range(0,180,12):
            distance=np.abs(hsv[:,:,0].astype(int)-hue)
            mask=(np.minimum(distance,180-distance)<8)&(hsv[:,:,1]>95)&(hsv[:,:,2]>50)
            mask[:y0]=False;mask[y1:]=False
            mask[:,:round(left*scale)]=False;mask[:,round(right*scale):]=False
            binary=cv2.morphologyEx(np.uint8(mask),cv2.MORPH_CLOSE,np.ones((3,3),np.uint8))
            for c in cv2.findContours(binary,cv2.RETR_EXTERNAL,cv2.CHAIN_APPROX_SIMPLE)[0]:
                x,y,bw,bh=cv2.boundingRect(c)
                if not (.52*scale<bw<4.8*scale and .24*scale<bh<1.05*scale and bw>bh and cv2.contourArea(c)>.65*bw*bh):continue
                crop=binary[y:y+bh,x:x+bw].astype(bool)
                upper=crop[max(1,bh//6):max(2,bh//3)].mean(axis=0)>.55
                lower=crop[bh*2//3:bh*6//7].mean(axis=0)>.55
                # Adjacent valances can touch in projection. Read each span at
                # its attachment and again below, before matching viewpoints.
                tops=[(a,b) for a,b in runs(upper) if b-a>.47*scale]
                feet=[(a,b) for a,b in runs(lower) if b-a>.38*scale]
                if len(tops)!=len(feet):continue
                for (a,b),(f,g) in zip(tops,feet):
                    if abs((f+g-a-b)/2)>.55*scale:continue
                    if any(abs(x+a-v[0])<.24*scale and abs(x+b-v[1])<.25*scale for v in panels):continue
                    tone=np.median(image[y:y+bh,x+a:x+b][crop[:,a:b]],axis=0).astype(int).tolist()
                    panels.append((x+a,x+b,y,y+bh,x+(f+g)/2,tone))
        row_sets.append(panels)
    result=[]
    for l,r,t,b,foot,tone in row_sets[0]:
        for a,z,y,u,other_foot,color in row_sets[1]:
            if max(abs(l-a),abs(r-z))>.23*scale or max(abs(t-y),abs(b-u))>.23*scale:continue
            if np.linalg.norm(np.subtract(tone,color))>44:continue
            if abs((foot-(l+r)/2)-(other_foot-(a+z)/2))<.065*scale:continue
            result.append(dict(box=[l/scale,(h-b)/scale,r/scale,(h-t)/scale],tone=tone,
                           evidence="paired upper attachments and parallax of hem",projection="inferred"))
            break
    return [p for p in result if any(q is not p and abs(p["box"][3]-q["box"][3])<.22 for q in result)]


def wood_finish(field):
    if field.get("textureEvidence",{}).get("surface")!="stained timber":return None
    sample=np.array(field["fasciaTone"],dtype=float)
    value=np.clip(sample*1.65+10,12,222).round().astype(int)
    return "stainedwood"+"".join(f"{v:02x}" for v in value)


def build_shop(front,field,cut,height):
    from shapely.geometry import box
    import awning_space
    l,lo,r,top=field["box"]
    top=min(height,top)
    if r-l<.6 or top-lo<1.5:return
    # Use the game's existing joinery relief in physical metre coordinates.
    # The substrate behind an opaque painted frame cannot be read from color.
    red,green,blue=field["tone"]
    if min(red,green,blue)>155:finish="ivoryenamel"
    elif red>green*1.10 and red>blue*1.17:finish="umberenamel"
    elif green>red*1.04 and green>=blue:finish="sashenamel"
    else:finish="ironenamel"
    wood=wood_finish(field)
    if wood:finish=wood
    frame=front.finish(finish)
    # Rails follow the run of the street. Stiles and plinth boards run up it.
    upright=front.finish(finish)
    upright.vertical_grain=wood
    tint=field["tone"]
    upright.fill(box(l,lo,r,top).difference(cut),.212,tint)
    if wood:
        fascia_low=max(lo,top-.52)
        frame.fill(box(l,fascia_low,r,top).difference(cut),.222,tint)
        frame.fill(box(l,fascia_low-.045,r,fascia_low).difference(cut),.254,tint)
        for x in field.get("boardJoints",[]):
            if l+.02<x<r-.02:
                joint=box(x-.009,lo,x+.009,min(lo+.38,fascia_low))
                front.fill(joint.difference(cut),.219,[52,28,15])
        for aperture in getattr(cut,"geoms",[cut]):
            if aperture.is_empty:continue
            a,y,b,v=aperture.bounds
            if v>top or a<l-.1 or b>r+.1:continue
            for x in (a-.06,b):
                upright.fill(box(max(l,x),y,min(r,x+.06),v).difference(cut),.23,tint)
            if y>.32:
                frame.fill(box(max(l,a-.06),y-.05,min(r,b+.06),y).difference(cut),.235,tint)
    # Stop the applied moulding at every observed opening.
    for bottom,upper,depth in ((top-.065,top,.30),(top-.13,top-.065,.25)):
        strip=box(l,bottom,r,upper)
        if strip.intersects(cut):
            frame.fill(strip.difference(cut),depth,tint)
        else:
            frame.shelf(l,r,bottom,upper,depth,.212,tint)
    for cover in field.get("covers",[]):
        a,hem,b,head=cover["box"]
        a=max(l,a);b=min(r,b);head=min(head,top-.16)
        hem=max(2.15,head-min(.42,max(.16,(head-hem)*.58)))
        if b-a<.40 or head<hem+.10:continue
        tone=cover["tone"]
        # Drape and reach are inferred. Attachment span, height and color
        # come from the images. Register the whole fabric with sign clearance.
        reach=min(.92,.37+(b-a)*.22)
        with awning_space.fabric():
            front.face([(a,hem,.22+reach),(a,head,.22),(b,head,.22),(b,hem,.22+reach)],tone,0,
                       (0,1,2,0,2,3,2,1,0,3,2,0))
            front.pane(a,b,hem-.085,hem,.22+reach,tone)


def apron_evidence(images,clear,field,scale):
    """Look for repeated upright board joints across the plinth in both exposures."""
    h,w=clear.shape
    l,_,r,_=field["box"]
    a,b=round(l*scale),round(r*scale)
    t=h-round(.38*scale)
    signals=[]
    for im in images:
        strip=cv2.cvtColor(im[t:h-2,a:b],cv2.COLOR_RGB2GRAY).astype(np.float32)
        high=cv2.GaussianBlur(strip,(9,1),2)-strip
        # Dark grooves must persist down the stock, unlike a single printed line.
        signals.append(np.percentile(high,30,axis=0))
    score=np.minimum(signals[0],cv2.dilate(signals[1][None,:],np.ones((1,5),np.uint8))[0])
    eligible=clear[t:h-2,a:b].mean(axis=0)>.7
    peaks=[x for x in range(3,len(score)-3) if eligible[x] and score[x]>.85
           and score[x]==max(score[x-3:x+4])]
    joints=[x for x,y in zip(peaks,peaks[1:]) if .085<(y-x)/scale<.38]
    chroma=np.asarray(field["tone"])
    # Framed boards establish the joinery. Preserved warm, graduated color
    # supports exposed wood; uniform opaque paint keeps its separate finish.
    warm=chroma[0]>1.35*chroma[1] and chroma[1]>1.18*chroma[2]
    return dict(surface="stained timber" if warm and len(joints)>=3 else "opaque joinery",
                jointAxis="vertical",pairedApronJoints=len(joints),
                measuredJointPositionsM=[round((a+x)/scale,3) for x in joints],
                confidence="probable" if warm and len(joints)>=3 else "substrate unresolved",
                limitations="grain below photo resolution; species and varnish inferred")


def under_cover_bay(images,field,cover,scale):
    """A projecting cover can mark a bay. Verify the two jambs below it."""
    h,w=images[0].shape[:2]
    l,_,r,head=cover["box"]
    # A decorated sign or blank wall has no persistent upright edges here.
    frames=[]
    for im in images:
        crop=im[-round(2.8*scale):]
        gray=cv2.cvtColor(crop,cv2.COLOR_RGB2GRAY)
        lines=cv2.createLineSegmentDetector().detect(gray)[0]
        edges=[]
        for x,t,u,b in ([] if lines is None else lines[:,0]):
            if abs(b-t)<.48*scale or abs(x-u)>.11*abs(b-t):continue
            lo,hi=(len(gray)-max(t,b))/scale,(len(gray)-min(t,b))/scale
            if lo<1.45 and hi>1.18:edges.append((float(x+u)*.5/scale,lo,hi))
        strip=im[h-round(1.75*scale):h-round(.60*scale)].astype(np.float32)
        avg=np.median(strip,axis=0)
        color=np.asarray(field["tone"])
        chroma=np.linalg.norm(avg/(avg.mean(axis=1)[:,None]+12)-color/(color.mean()+12),axis=1)
        paint=(chroma<.35)&((np.linalg.norm(strip-avg,axis=2)<12).mean(axis=0)>.7)
        for a,b in runs(paint):
            if .07*scale<b-a<.48*scale:edges.append(((a+b)*.5/scale,.60,1.75))
        # Segment detectors break a jamb at a shelf or at a transfer decal.
        # Vote down the upright over several separate height intervals as well.
        gray=cv2.cvtColor(strip.astype(np.uint8),cv2.COLOR_RGB2GRAY).astype(np.float32)
        gx=cv2.Sobel(gray,cv2.CV_32F,1,0)/4
        for sign in (1,-1):
            votes=np.min([(sign*chunk>2.2).mean(axis=0) for chunk in np.array_split(gx,3)],axis=0)
            profile=votes*np.maximum(sign*gx,0).mean(axis=0)
            for x in range(2,len(profile)-2):
                if votes[x]>.26 and profile[x]>1.2 and profile[x]==max(profile[x-2:x+3]):
                    edges.append((x/scale,.60,1.75))
        frames.append(edges)
    jambs=[]
    for expected in (l,r):
        matches=[(abs(x-expected),x,y,lo,hi) for x,lo,hi in frames[0] for y,bot,top in frames[1]
                 if abs(x-y)<.15 and abs(x-expected)<.25 and min(hi,top)-max(lo,bot)>.37]
        if not matches:return
        jambs.append(min(matches)[1])
    l,r=jambs
    if r-l<.62:return
    a,b=round((l+.11)*scale),round((r-.11)*scale)
    if b-a<12:return
    # The head is hidden by the cloth. Its contact height is approximate.
    # Keep the lower extent unknown unless both images show a sill.
    rail=[]
    for im in images:
        gray=cv2.cvtColor(im[:,a:b],cv2.COLOR_RGB2GRAY).astype('f')
        change=np.abs(cv2.Sobel(gray,cv2.CV_32F,0,1)/4)
        band=change[-round(.85*scale):-round(.15*scale)]
        support=(band>3).mean(axis=1)*np.clip(band,0,20).mean(axis=1)
        rail.append((round(.85*scale)/scale-int(np.argmax(support))/scale,float(support.max())))
    sill=abs(rail[0][0]-rail[1][0])<.115 and min(rail[0][1],rail[1][1])>2.4
    lip=float(np.mean([v[0] for v in rail]))
    if sill:
        # A counter deep inside a shop can mimic a horizontal sill in two
        # pictures. The spandrel beneath a true sill stays on the wall plane.
        from facade_stereo import surface_agreement
        strip=np.s_[h-round((lip-.045)*scale):h-round(.025*scale),a:b]
        views=[im[strip] for im in images]
        sill=(min(views[0].shape[:2])>=5 and
              (surface_agreement(*views)>.55).mean()>.58)
    lo=lip if sill else .015
    tone=np.median(images[0][h-round(1.65*scale):h-round(.70*scale),a:b],axis=(0,1))
    return dict(kind="shop_glazing" if sill else "shop_recess",box=[l,lo,r,head-.16],
                trim=field["tone"],tone=tone.astype(int).tolist(),rise=0,shutters=False,
                clipped=not sill,barsX=[],barsY=[],evidence="paired jambs below measured canopy; "+
                ("paired sill" if sill else "threshold unknown; depth inferred"))
