"""Place surveyed print on the physical storefront parts in metre coordinates."""
import math
from street_carpentry import Elevation

def dome(kit,left,right,cloth):
    half=(right-left)*.5; center=(right+left)*.5; reach=min(1.12,half*1.04)
    spring=2.74; drop=.31; height=.62; wall=.24
    def vertex(angle,latitude):
        radial=math.cos(latitude)
        return center+half*radial*math.sin(angle),spring+height*math.sin(latitude),wall+reach*radial*math.cos(angle)
    for i in range(16):
        a,b=(i-8)*math.pi/16,(i-7)*math.pi/16
        for j in range(5):
            lo=j*math.pi/10;hi=(j+1)*math.pi/10
            poly=[vertex(a,lo),vertex(a,hi),vertex(b,hi),vertex(b,lo)] if j<4 else [vertex(a,lo),vertex(0,hi),vertex(b,lo)]
            # Project along gores, keeping the fabric scale independent of hood width.
            uv=[(angle*half,lat*height) for angle,lat in ([(a,lo),(a,hi),(b,hi),(b,lo)] if j<4 else [(a,lo),((a+b)/2,hi),(b,lo)])]
            kit.surface(poly,cloth,uv)
            kit.surface([(u,s-.016,d) for u,s,d in reversed(poly)],cloth,uv[::-1])
        l,y,d=vertex(a,0);r,_,dd=vertex(b,0)
        panel=[(l,y-drop,d),(l,y,d),(r,y,dd),(r,y-drop,dd)]
        uv=[(a*half,0),(a*half,drop),(b*half,drop),(b*half,0)]
        kit.surface(panel,cloth,uv)
        kit.surface([(center+(u-center)*.99,h,wall+(z-wall)*.99) for u,h,z in reversed(panel)],cloth,uv[::-1])
    return reach

def mount(sign,edge,unit,ground,top,group,face):
    kind=sign.get("mount")
    if not kind:return []
    def fitting(layer, center, collides):
        return group(layer+" sign fitting",center,collides)
    kit=Elevation(edge,fitting,face)
    dx,dz=kit.dx,kit.dz;nx,nz=dz,-dx
    def position(u,d):
        return edge[0][0]+dx*u+nx*d,edge[0][1]+dz*u+nz*d
    l,r=unit["fromM"]+.14,unit["toM"]-.14
    if r-l<1:return []
    if kind=="valance":
        cover=unit.get("awning",{})
        if cover.get("style")!="dome":return []
        half=(cover["toM"]-cover["fromM"])*.5
        x,z=position(cover["fromM"]+half,.24)
        # Use the same panel boundaries as the valance. The lettering clears the cloth by 8 mm.
        reach=cover["projectionM"]
        path=[]
        for i in range(-5,6):
            t=i*math.pi/16
            path.extend(((half+.008)*math.sin(t),(reach+.008)*math.cos(t)))
        sign.update(signStudy=sign["observedArt"],x=x,z=z,y=ground+2.585,h=.225,w=2*half*math.sin(5*math.pi/16),printPath=path)
        return []
    if kind=="fascia":
        width=r-l
        kit.block(l,r,3.035,3.53,.20,.35,"umberenamel")
        x,z=position((l+r)/2,.359)
        sign.update(signStudy=sign["observedArt"],x=x,z=z,y=ground+3.2825,w=width-.045,h=.465)
        return []
    if kind=="hanger":
        u=unit["doorM"]-1.17
        if u<l+.08:return []
        reach=.96; center=.23+reach*.55; width=.82
        kit.block(u-.027,u+.027,3.08,3.14,.19,.23+reach,"ironenamel")
        kit.block(u-.04,u+.04,2.94,3.26,.18,.25,"ironenamel")
        for depth in (center-.21,center+.18):kit.block(u-.012,u+.012,2.91,3.09,depth-.012,depth+.012,"ironenamel")
        x,z=position(u+.013,center)
        sign.update(signStudy=sign["observedArt"],x=x,z=z,nx=dx,nz=dz,w=width,h=.53,y=ground+2.67)
        x,z=position(u-.013,center)
        extra=[dict(x=x,z=z,nx=-dx,nz=-dz,w=width,h=.53,y=ground+2.67,signStudy="gallery-hanger",
                    signReference=sign["signReference"],building=sign["building"])]
        glassLeft=unit["doorM"]+1.15
        if r-glassLeft>1.2:
            panes=max(1,round((r-glassLeft)/1.65))
            pane=(r-glassLeft)/panes
            x,z=position(glassLeft+pane*.5,-.275)
            extra.append(dict(x=x,z=z,nx=nx,nz=nz,w=min(1.02,pane*.82),h=.31,y=ground+2.13,
                              signStudy="gallery-window",signReference=sign["signReference"],building=sign["building"]))
        return extra
    if kind!="door-and-blade":return []
    center=unit["doorM"];width=min(2.32,2*min(center-l,r-center))
    if width<.5:return []
    x,z=position(center,.36)
    kit.block(center-width/2,center+width/2,2.86,3.52,.20,.35,"ironenamel")
    sign.update(signStudy=sign["observedArt"],x=x,z=z,y=ground+3.19,w=width-.026,h=.63)
    high=min(6.55,top-.32);low=high-2.26
    if low<3.1:return []
    u=r-.32;back=.54;front=1.27
    for y in (low+.16,high-.16):kit.block(u-.025,u+.025,y,y+.055,.05,back,"ironenamel")
    kit.block(u-.075,u+.075,low,high,back,front,((99,57,53),0))
    faces=[]
    for side in (-1,1):
        x,z=position(u+side*.082,(front+back)/2)
        faces.append(dict(x=x,z=z,y=ground+(high+low)/2,nx=dx*side,nz=dz*side,w=front-back-.025,h=high-low-.025,
                          turnPrint=True,signStudy="craigs-blade",signReference=sign["signReference"],building=sign["building"]))
    return faces
