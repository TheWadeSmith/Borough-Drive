"""Physical upper bays of a conserved, narrow masonry row over a covered public walk."""
import math
from shapely.geometry import Point
import opening_clearance as clearance

def build(outline,edge,soffit,top,floors,tag,group,face,observation=None):
    a,b=edge;span=math.dist(a,b)
    if span<3.3 or top-soffit<2 or tag.get("window")=="no":return None
    dx,dz=(b[0]-a[0])/span,(b[1]-a[1])/span;nx,nz=dz,-dx
    if outline.contains(Point((a[0]+b[0])*.5+nx*.2,(a[1]+b[1])*.5+nz*.2)):nx,nz=-nx,-nz
    layer=group("Architectural relief conserved row",a,False)
    def pt(u,h,d):return (a[0]+u*dx+d*nx,h,a[1]+u*dz+d*nz)
    def panel(points,tone):
        verts=[pt(*p) for p in points]
        # Give the moulding a consistent outward face on either ring orientation.
        idx=[i for j in range(1,len(verts)-1) for i in (0,j,j+1)]
        face(layer,verts,[(u,y) for u,y,d in points],tone,0,idx)
        face(layer,verts,[(u,y) for u,y,d in points],tone,0,[i for j in range(0,len(idx),3) for i in idx[j:j+3][::-1]])
    def block(l,r,lo,hi,d,tone,back=.018):
        panel([(l,lo,d),(l,hi,d),(r,hi,d),(r,lo,d)],tone)
        for aa,bb in [((l,lo),(l,hi)),((l,hi),(r,hi)),((r,hi),(r,lo)),((r,lo),(l,lo))]:
            panel([(*aa,back),(*aa,d),(*bb,d),(*bb,back)],tone)
    body=(218,206,177);trim=(228,222,200);joinery=(81,99,83)
    colour=tag.get("building:colour","").strip("#")
    if len(colour)==6:
        try:body=tuple(bytes.fromhex(colour))
        except ValueError:pass
    paint=(observation or {}).get("rowPaint",{})
    body=tuple(paint.get("field",body));trim=tuple(paint.get("surround",trim));joinery=tuple(paint.get("shutter",joinery))
    # A plain rendered finish is inferred only for this conserved row type.
    panel([(0,soffit,.025),(0,top,.025),(span,top,.025),(span,soffit,.025)],body)
    # The display is inset against the back of the covered walk, with a 1.6 m clear route.
    # Only offer case goods on a frontage observed to have merchandise at the threshold.
    if paint.get("display"):
        left,right=.28,min(1.35,span*.29)
        for y in (.66,.99,1.33):
            block(left,right,y,y+.047,-1.63,(104,89,72),-1.92)
            for j in range(3):
                u=left+.19+j*.28
                if u+.16<right:block(u,u+.16,y+.05,y+.24,-1.68,[(135,75,61),(205,186,144),(118,145,145)][j],-1.81)
    for l,r in ((0,.20),(span-.20,span)):
        clearance.reserve(edge,"masonry pier",l,r,soffit,top)
        block(l,r,soffit,top,.14,trim);block(l,r,top-.43,top-.24,.20,trim)
    upper=max(1,min(4,floors-1 if 2<=floors<=5 else round((top-soffit)/3.3)))
    pitch=(top-soffit)/upper;bays=max(2,min(4,round((span-.45)/1.95)));bay=(span-.52)/bays;count=0
    bays=paint.get("bays",bays);bay=(span-.52)/bays
    for j in range(upper):
        base=soffit+j*pitch
        for low,high,depth in ((base+.04,base+.15,.17),(base+pitch-.19,base+pitch-.08,.22)):
            clearance.reserve(edge,"masonry course",.22,span-.22,low,high);block(.20,span-.20,low,high,depth,trim)
        for i in range(bays):
            mid=.26+(i+.5)*bay;w=min(1.08,bay*.53);lo=base+.38;spring=base+pitch-.47-w*.48
            if spring<lo+.62:continue
            half=w*.5;outer=half+.115;shutter=min(.34,(bay-2*outer)*.41)
            if shutter<.07 or not clearance.window(edge,mid-outer-shutter-.018,mid+outer+shutter+.018,lo-.08,spring+outer+.055):continue
            block(mid-half,mid+half,lo,spring,.066,(61,77,77))
            # Segmental fanlight and projecting masonry archivolt.
            for k in range(10):
                t0=math.pi*k/10;t1=math.pi*(k+1)/10
                ring=lambda r,t,d:(mid+math.cos(t)*r,spring+math.sin(t)*r*.86,d)
                panel([(mid,spring,.067),ring(half,t0,.067),ring(half,t1,.067)],(89,108,106))
                panel([ring(half,t0,.16),ring(outer,t0,.16),ring(outer,t1,.16),ring(half,t1,.16)],trim)
                panel([ring(outer,t0,.025),ring(outer,t1,.025),ring(outer,t1,.16),ring(outer,t0,.16)],trim)
            for sign in (-1,1):
                u=mid+sign*half
                l,r=sorted([u,u+sign*.09]);block(l,r,lo,spring,.16,trim)
                l,r=sorted([mid+sign*outer,mid+sign*(outer+shutter)])
                block(l,r,lo+.06,spring-.04,.144,joinery)
                for k in range(1,7):
                    h=lo+(spring-lo)*k/7;block(l,r,h,h+.026,.17,tuple(min(255,c+12) for c in joinery),.144)
            block(mid-.025,mid+.025,lo,spring,.13,trim)
            block(mid-outer,mid+outer,lo-.07,lo+.045,.23,trim)
            if paint.get("closedLeaves"):
                block(mid-half,mid+half,lo+.04,spring,.175,joinery)
                block(mid-.018,mid+.018,lo+.04,spring,.192,trim)
                for k in range(1,max(2,round((spring-lo)/.115))):
                    h=lo+.04+k*.115
                    if h<spring-.03:block(mid-half+.035,mid+half-.035,h,h+.018,.195,joinery,.175)
            count+=1
    return dict(bays=bays,upperFloors=upper,windows=count,construction="painted masonry piers, segmental heads and shuttered sash",basis="inferred from the individually conserved narrow attached frontage and URA shophouse construction guidance",reference="https://www.ura.gov.sg/conservation/conservation-resources/understanding-the-shophouse")

