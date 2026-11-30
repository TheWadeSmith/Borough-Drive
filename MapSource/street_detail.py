"""Street-facing attachments derived from scoped photographic observations."""
import math
from street_carpentry import Elevation

def bay_dimensions(span,u):
    half=min(1.40,span*.22)
    return min(span-half-.16,max(half+.16,u)),half

def oriel(kit,u,half,bottom,top):
    # Three glazed outer planes share the corner stiles and a metal apron.
    metal=((115,124,122),0);light=((171,176,167),0);glass=((53,78,88),23)
    outline=[(u-half,.03),(u-half*.75,.99),(u+half*.75,.99),(u+half,.03)]
    def rectangle(a,b,y,h,mat):
        kit.surface([(a[0],y,a[1]),(a[0],h,a[1]),(b[0],h,b[1]),(b[0],y,b[1])],mat)
    kit.surface([(x,bottom,d) for x,d in outline],metal)
    kit.surface([(x,top,d) for x,d in reversed(outline)],light)
    def mix(a,b,t):return tuple(x+(y-x)*t for x,y in zip(a,b))
    for a,b in zip(outline,outline[1:]):
        mid=(top+bottom)/2
        for lo,hi in [(bottom,mid),(mid,top)]:
            sill=lo+.38;head=hi-.24
            rectangle(a,b,lo,sill,metal);rectangle(a,b,head,hi,light)
            rectangle(a,mix(a,b,.07),sill,head,metal);rectangle(mix(a,b,.93),b,sill,head,metal)
            # Recess the glazing inside the folded metal stiles on each plane.
            # Independent sash surfaces need depth separation at oblique angles.
            left,right=mix(a,b,.07),mix(a,b,.93)
            length=math.dist(a,b)
            normal=(-(b[1]-a[1])/length,(b[0]-a[0])/length)
            def offset(p,d):return (p[0]+normal[0]*d,p[1]+normal[1]*d)
            gl,gr=offset(left,-.065),offset(right,-.065)
            rectangle(gl,gr,sill,head,glass)
            rectangle(left,gl,sill,head,metal);rectangle(gr,right,sill,head,metal)
            for y in (sill,head):
                kit.surface([(left[0],y,left[1]),(gl[0],y,gl[1]),(gr[0],y,gr[1]),(right[0],y,right[1])],metal)
            rail=(sill+head)*.5
            rectangle(offset(left,.016),offset(right,.016),rail-.034,rail+.034,light)
            if length>1.4:
                rectangle(offset(mix(a,b,.487),.016),offset(mix(a,b,.513),.016),sill,head,metal)
        for y in (bottom+.08,mid+.06,top-.09):
            rectangle((a[0],a[1]+.025),(b[0],b[1]+.025),y,y+.07,light)

def observed_parts(edge,h,survey,doors,group,face):
    kit=Elevation(edge,group,face);span=kit.span
    if survey.get("oriel") and doors and h>8:
        u,half=bay_dimensions(span,doors[0])
        oriel(kit,u,half,h*.31,h*.85)
    if survey.get("parapet")=="balustrade" and h>5 and span>5:
        # Keep cap and base within the surveyed parapet crest.
        for y in (h-.67,h-.12):kit.block(0,span,y,y+.105,.11,.44,"cutstone")
        count=max(4,round(span/.51))
        for i in range(count+1):
            u=.13+i*(span-.26)/count
            for w,y,high in ((.094,h-.565,.08),(.052,h-.485,.26),(.081,h-.225,.106)):
                kit.block(u-w,u+w,y,y+high,.18,.35,"cutstone")
    if survey.get("awning"):
        from survey_joinery import fabric_cover
        if survey["awning"]=="canvaswine":kit.finishes["canvaswine"]=((85,25,42),0)
        fabric_cover(kit,.12,span-.12,survey.get("reach","straight"),survey["awning"])

