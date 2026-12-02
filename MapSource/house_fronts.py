"""Low-rise residential joinery for street faces without registered imagery."""
import opening_clearance as clearance
import math
from shapely.geometry import LineString, Point, Polygon

def build(edges,entrances,roof_height,floors,color,ground,group,face,driveways,street_tree,pavement,painted=None,survey_roof=None,unsplit_faces=None,garage_entries=(),entry_footprints=None,home_plan=None,porch=None):
    fronts=[edge for edge,(front,party) in edges.items() if front and not party and edge!=painted and math.dist(*edge)>2.]
    exposed=[edge for edge,(_,party) in edges.items() if not party and edge!=painted and math.dist(*edge)>.10]
    if not exposed:return
    def middle(edge):return Point((edge[0][0]+edge[1][0])/2,(edge[0][1]+edge[1][1])/2)
    trim=(217,218,208);frames=(191,196,184);glass=(62,83,90)
    garage_candidates=[]
    for edge in fronts:
        if math.dist(*edge)<4.2:continue
        wall=LineString(edge);a,b=edge
        for idx in driveways.query(wall,predicate="dwithin",distance=2):
            line=driveways.geometries[idx]
            for at,near in ((0,min(3,line.length)),(line.length,max(0,line.length-3))):
                end,prev=line.interpolate(at),line.interpolate(near)
                length=end.distance(prev)
                if length<.5:continue
                u=wall.project(end);distance=wall.distance(end)
                approach=((prev.x-end.x)*(b[1]-a[1])-(prev.y-end.y)*(b[0]-a[0]))/(length*wall.length)
                if distance<=2 and approach>.65 and min(u,wall.length-u)>=1.3:
                    garage_candidates.append((distance,edge,u))
    _,garage,garage_u=min(garage_candidates) if garage_candidates else (0,None,0)
    garage_half=min(1.65,garage_u,math.dist(*garage)-garage_u) if garage else 0
    garage_id=None
    # A roof setback can split the upstairs at the middle of a garage door.
    # Detect the driveway against the continuous ground-floor wall first.
    measured=pavement.garage(unsplit_faces or exposed)
    if measured:garage,garage_u,garage_half,garage_id=measured
    def opening(edge):
        if not garage:return None
        if edge==garage:return garage_u
        a,b=garage;x,z=edge[0];length=math.dist(a,b)
        dx,dz=(b[0]-a[0])/length,(b[1]-a[1])/length
        if any(abs((v[0]-a[0])*dz-(v[1]-a[1])*dx)>.02 for v in edge):return None
        if (edge[1][0]-x)*dx+(edge[1][1]-z)*dz<=0:return None
        u=garage_u-(x-a[0])*dx-(z-a[1])*dz
        return u if -garage_half-.12<u<math.dist(*edge)+garage_half+.12 else None
    openings={edge:u for edge in exposed if (u:=opening(edge)) is not None}
    if garage_entries:openings={};garage_id=None
    if not openings or any(abs(u-door)<garage_half+.77 for edge,u in openings.items() for door in entrances.get(edge,())):
        openings={};garage_id=None
    for edge in exposed:
        if survey_roof:roof_height=survey_roof.wall_height(*edge)
        inferred=max(1,min(3,round((roof_height-.35)/2.9)))
        levels=min(floors,inferred) if floors>0 else inferred
        if home_plan and home_plan.family=="manufactured home":levels=1
        pitch=(roof_height-.35)/levels
        a,b=edge;span=math.dist(a,b)
        dx,dz=(b[0]-a[0])/span,(b[1]-a[1])/span;nx,nz=dz,-dx
        g=group("Residential joinery",middle(edge).coords[0],False)
        def panel(l,r,lo,hi,depth,tint,mode=0):
            l,r=max(0,l),min(span,r)
            if r<=l or hi<=lo:return
            uv=[(l,lo),(l,hi),(r,hi),(r,lo)]
            coords=[(a[0]+u*dx+depth*nx,h,a[1]+u*dz+depth*nz) for u,h in uv]
            face(g,coords,uv,tint,mode,[0,1,2,0,2,3])
        def shelf(l,r,h,near,far,tint):
            l,r=max(0,l),min(span,r)
            if r<=l:return
            coords=[(a[0]+u*dx+n*nx,h,a[1]+u*dz+n*nz) for u,n in ((l,near),(l,far),(r,far),(r,near))]
            face(g,coords,[(l,near),(l,far),(r,far),(r,near)],tint,0,[0,2,1,0,3,2])
        panel(0,span,.10,.34,.025,(148,147,136))
        if not survey_roof:panel(0,span,max(.6,roof_height-.14),roof_height,.09,trim)
        for side in (.06,span-.12):panel(side,side+.075,.35,roof_height,.045,trim)
        bay_pitch=home_plan.bay_pitch if home_plan else 3.15
        bays=max(1,round(span/(bay_pitch if edge in fronts else 4.5)));width=span/bays
        porch_wall=LineString(porch) if porch else None
        covered=porch_wall is not None and all(porch_wall.distance(Point(pt))<.03 for pt in edge)
        center=openings.get(edge)
        line=LineString(edge)
        vehicle_bays=[(line.project(pt),half) for wall,pt,half in garage_entries if wall.intersection(line).length>.05 and line.distance(pt)<half+.8]
        doors=sorted(set(entrances.get(edge,())))
        if center is not None:clearance.reserve(edge,"garage door",center-garage_half-.12,center+garage_half+.12,.1,2.58)
        for v,half in vehicle_bays:clearance.reserve(edge,"vehicle opening",v-half-.12,v+half+.12,.1,3.0)
        for d in doors:clearance.reserve(edge,"door and hood",d-.77,d+.77,.1,2.52)
        for level in range(levels if span>=1.9 else 0):
            for i in range(bays):
                u=(i+.5)*width
                hw=min(.59,width*.24)
                bottom=.35+level*pitch+max(.52,pitch*.25);top=min(roof_height-.26,bottom+1.26)
                shutters=(not home_plan and edge in fronts and width>2.75 and span>5
                          and (level or all(abs(u-d)>1.8 for d in doors)))
                outer=hw+(.38 if shutters else .095)
                if not clearance.window(edge,u-outer,u+outer,bottom-.095,top+.075):
                    if not shutters or not clearance.window(edge,u-hw-.095,u+hw+.095,bottom-.095,top+.075):continue
                    shutters=False
                if shutters:
                    for shutter in (u-hw-.38,u+hw+.11):
                        panel(shutter,shutter+.27,bottom,top,.059,(72,83,78))
                panel(u-hw-.072,u+hw+.072,bottom-.075,top+.075,.055,trim)
                panel(u-hw,u+hw,bottom,top,.072,glass,23)
                panel(u-hw,u+hw,(bottom+top)/2-.024,(bottom+top)/2+.024,.083,frames)
                panel(u-.017,u+.017,bottom,top,.082,frames)
                panel(u-hw-.095,u+hw+.095,bottom-.095,bottom-.036,.097,trim)
        if center is not None:
            left,right=center-garage_half,center+garage_half
            panel(max(0,left-.12),min(span,right+.12),.16,2.58,.06,trim)
            panel(max(0,left),min(span,right),.17,2.46,.08,(182,184,175))
            for i in range(1,5):panel(max(0,left),min(span,right),.17+i*.46,.19+i*.46,.087,(128,135,132))
        for door in doors:
            # A shallow weather hood and a projecting sill give the entrance
            # visible depth while leaving its footprint and collider intact.
            if not covered:
                panel(door-.77,door+.77,2.42,2.52,.38,trim)
                shelf(door-.77,door+.77,2.52,.015,.38,(114,120,115))
            panel(door-.56,door+.56,.23,2.42,.08,trim)
            panel(door-.46,door+.46,.27,2.32,.093,(64,84,81))
            panel(door-.31,door+.31,1.37,2.08,.106,glass,23)
            panel(door+.31,door+.36,1.10,1.16,.12,(157,145,113))
            if covered:continue
            panel(door-.77,door+.77,.10,.26,.68,(157,156,145))
            shelf(door-.77,door+.77,.26,.02,.68,(178,174,158))
            if entry_footprints is not None:
                left,right=max(0,door-.77),min(span,door+.77)
                if left<right:
                    entry_footprints.append(Polygon([
                        (a[0]+u*dx+d*nx,a[1]+u*dz+d*nz)
                        for u,d in ((left,.02),(right,.02),(right,.68),(left,.68))
                    ]))
    return garage_id
