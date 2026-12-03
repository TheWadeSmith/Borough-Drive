"""Low-rise residential joinery for street faces without registered imagery."""
import opening_clearance as clearance
import math
from shapely.geometry import LineString, Point, Polygon
from shapely.geometry.polygon import orient

def opening_clear(edge, center, half_width, bottom, top, depth, ground, datum, *, entrance=False):
    """Check the world-space opening against grade using the reference facade datum."""
    (x,z),(xx,zz)=edge
    span=math.dist(*edge)
    dx,dz=(xx-x)/span,(zz-z)/span
    for u in (center-half_width,center,center+half_width):
        wx,wz=x+u*dx+depth*dz,z+u*dz-depth*dx
        grade=ground(wx,wz)
        if entrance:
            blend=min(1,max(0,(bottom-.22)/.12))
            threshold=bottom+blend*(datum-grade)
            if not .04<=threshold<=.30 or top+datum-grade<1.98:return False
        elif bottom+datum-grade<.10:
            return False
    return True


def entrance_wall_ring(poly, doors):
    """OSM often inserts an entrance as a vertex in a straight wall."""
    ring=list(orient(poly,1).exterior.coords)[:-1]
    if doors:
        points={(round(p.x,2),round(p.y,2)) for p in doors}
        ring=[q for i,q in enumerate(ring) if
              (round(q[0],2),round(q[1],2)) not in points or
              LineString([ring[i-1],ring[(i+1)%len(ring)]]).distance(Point(q))>.012]
    return [*ring,ring[0]]


def door_half_width(edge,u):
    """A centered frame needs a corner reveal and space for a 0.60 m leaf."""
    half=min(.53,u-.025,math.dist(*edge)-u-.025)
    return half if half>=.345 else None


def confirmed_threshold(edge, u, edge_top, ground, datum):
    """Keep the documented bay and fit its threshold to the exposed wall."""
    wall=LineString(edge)
    p=wall.interpolate(u)
    a,b=edge
    nx,nz=(b[1]-a[1])/wall.length,(a[0]-b[0])/wall.length
    span=door_half_width(edge,u)
    if span is None:return None
    face_grade=max(ground(q.x+nx*.10,q.y+nz*.10)
                   for q in (wall.interpolate(u-span),p,wall.interpolate(u+span)))
    desired=max(datum+.26,face_grade+.08)
    ceiling=datum+edge_top-1.89
    return min(desired,ceiling) if ceiling>=face_grade+.06 else None


def entry_steps(edge, u, threshold, ground, blocked, group, face, footprints, *, finish=None):
    """Build a level landing and short steps only where the complete run fits."""
    from street_carpentry import Elevation
    kit=Elevation(edge,group,face)
    half=min(.65,u-.03,kit.span-u-.03)
    if half<.46:return 0
    x,z=kit.a
    def point(offset,depth):
        along=u+offset
        return x+kit.dx*along+kit.dz*depth,z+kit.dz*along-kit.dx*depth
    def grade(depth):
        # Most district paving and finish layers sit about 0.12 m
        # above the sampled terrain, including beneath a partly paved stoop.
        heights=[ground(*point(offset,depth))+.10 for offset in (-half,0,half)]
        return min(heights),max(heights)
    for count in range(1,5):
        depths=[.74+i*.29 for i in range(count)]
        nose=depths[-1]
        toe_low,toe_high=grade(nose+.05)
        riser=(threshold-toe_high)/count
        if not .045<=riser<=.18 or riser+toe_high-toe_low>.205:continue
        far_low,far_high=grade(nose+.38)
        if max(abs(toe_high-far_low),abs(far_high-toe_low))>.18:continue
        surfaces=[threshold-i*riser for i in range(count)]
        start=[.015,*depths[:-1]]
        if any(max(grade(d)[1] for d in (lo,(lo+hi)*.5,hi))>top-.015
               for lo,hi,top in zip(start,depths,surfaces)):
            continue
        def outline(end):
            return Polygon([point(offset,depth) for offset,depth in
                            ((-half,.015),(half,.015),(half,end),(-half,end))])
        if blocked(outline(nose+.38)):continue
        kit.collision=True
        kit.closed_blocks=True
        runs=[(min(grade(lo)[0],grade((lo+hi)*.5)[0],grade(hi)[0],top)-.20,top,lo,hi)
              for lo,hi,top in zip(start,depths,surfaces)]
        if finish is None:
            for bottom,top,lo,hi in runs:
                kit.block(u-half,u+half,bottom,top,lo,hi,"cutstone")
        else:
            from residential_assets import steps
            steps(kit,u-half,u+half,runs,finish)
        if footprints is not None:footprints.append(outline(nose+.38))
        return count
    return 0


def portico_frame_heights(height):
    """Gabled porch eave and front beam underside above the host datum."""
    eave=min(2.89,height*.48)
    return eave,eave-.15


def portico_landing(edge,u,height,reach,ground,datum,blocked):
    """Fit a level deck and risers under an otherwise supported porch entrance."""
    a,b=edge; span=math.dist(a,b)
    if span<3.45 or not .79<=u<=span-.79:return None
    if clearance.fit_entry(edge,u,.79) != u:return None
    dx,dz=(b[0]-a[0])/span,(b[1]-a[1])/span
    left,right=max(.06,u-1.36),min(span-.06,u+1.36)
    near,far=.025,min(1.72,reach)-.10
    if far<.67:return None
    def at(x,d):return a[0]+dx*x+dz*d,a[1]+dz*x-dx*d
    def outline(l,r,n,f):return Polygon([at(x,d) for x,d in ((l,n),(r,n),(r,f),(l,f))])
    def samples(l,r,n,f):
        return [ground(*at(x,d)) for x in (l,(l+r)/2,r) for d in (n,(n+f)/2,f)]
    deck=outline(left,right,near,far)
    grades=samples(left,right,near,far)
    if max(grades)-min(grades)>.29 or blocked(deck):return None
    level=max(grades)+.24
    _,beam_bottom=portico_frame_heights(height)
    if level-datum+1.94>beam_bottom:return None
    half=min(.65,u-left-.025,right-u-.025)
    if half<.46:return None
    start,end=u-half,u+half
    for count in range(1,5):
        toe=far+(count-1)*.29
        if toe+.38>reach:continue
        stair_path=outline(start,end,far,toe+.38)
        if blocked(stair_path):continue
        toe_grades=samples(start,end,toe+.04,toe+.13)
        bottom=max(toe_grades)+.10
        riser=(level-bottom)/count
        if not .08<=riser<=.18 or riser+max(toe_grades)-min(toe_grades)>.205:continue
        target=samples(start,end,toe+.27,toe+.38)
        if max(abs(h-bottom+.10) for h in target)>.16:continue
        treads=[]
        for i in range(1,count):
            d0=far+(i-1)*.29; d1=d0+.29
            y=level-i*riser
            footing=samples(start,end,d0,d1)
            if max(footing)>y-.025:break
            treads.append((d0,d1,y,min(y,*footing)-.13,outline(start,end,d0,d1)))
        if len(treads)!=count-1:continue
        return dict(level=level,datum=datum,axis=u,edge=edge,left=left,right=right,near=near,far=far,
                    foundation=min(grades)-.17,deck=deck,treads=treads,stair_span=(start,end),
                    approach=stair_path,rise=riser)


def build(edges,entrances,roof_height,floors,color,ground,group,face,driveways,street_tree,pavement,painted=None,survey_roof=None,unsplit_faces=None,garage_entries=(),entry_footprints=None,home_plan=None,porch=None,wall_datum=None,confirmed_doors=(),step_blocked=None,absolute_face=None,*,residential_assets=None,portico=None,frontage_recovery=None,recovered_entry=None):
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
    emitted_garage=False
    if residential_assets:
        import residential_assets as fittings
        tags=residential_assets["tags"]
        plan=fittings.profile(tags,residential_assets["family"],residential_assets["material"],residential_assets["key"])
        service=max((edge for edge in exposed if edge not in fronts and math.dist(*edge)>=2.8),
                    key=lambda edge:math.dist(*edge),default=None)
        gutters=fittings.eaves(residential_assets["footprint"],edges,residential_assets["roof"],survey_roof)
        recorded=residential_assets["issued"]
        ac_hint=tags.get("air_conditioning") in ("window","window_unit") or tags.get("window_ac")=="yes"
    for edge in exposed:
        edge_top=survey_roof.wall_height(*edge) if survey_roof else roof_height
        if edge_top<.60:continue
        inferred=max(1,min(3,round((edge_top-.35)/2.9)))
        levels=min(floors,inferred) if floors>0 else inferred
        if home_plan and home_plan.family=="manufactured home":levels=1
        pitch=(edge_top-.35)/levels
        a,b=edge;span=math.dist(a,b)
        dx,dz=(b[0]-a[0])/span,(b[1]-a[1])/span;nx,nz=dz,-dx
        g=group("Residential joinery",middle(edge).coords[0],False)
        def panel(l,r,lo,hi,depth,tint,mode=0,emit=face):
            l,r=max(0,l),min(span,r)
            if r<=l or hi<=lo:return
            uv=[(l,lo),(l,hi),(r,hi),(r,lo)]
            coords=[(a[0]+u*dx+depth*nx,h,a[1]+u*dz+depth*nz) for u,h in uv]
            emit(g,coords,uv,tint,mode,[0,1,2,0,2,3])
        def shelf(l,r,h,near,far,tint):
            l,r=max(0,l),min(span,r)
            if r<=l:return
            coords=[(a[0]+u*dx+n*nx,h,a[1]+u*dz+n*nz) for u,n in ((l,near),(l,far),(r,far),(r,near))]
            face(g,coords,[(l,near),(l,far),(r,far),(r,near)],tint,0,[0,2,1,0,3,2])
        panel(0,span,.10,.34,.025,(148,147,136))
        if not survey_roof:panel(0,span,max(.6,edge_top-.14),edge_top,.09,trim)
        for side in (.06,span-.12):panel(side,side+.075,.35,edge_top,.045,trim)
        bay_pitch=home_plan.bay_pitch if home_plan else 3.15
        bays=max(1,round(span/(bay_pitch if edge in fronts else 4.5)));width=span/bays
        porch_wall=LineString(porch) if porch else None
        covered=porch_wall is not None and all(porch_wall.distance(Point(pt))<.03 for pt in edge)
        center=openings.get(edge)
        line=LineString(edge)
        vehicle_bays=[(line.project(pt),half) for wall,pt,half in garage_entries if wall.intersection(line).length>.05 and line.distance(pt)<half+.8]
        doors=sorted(set(entrances.get(edge,())))
        fitted=recovered_entry if recovered_entry and recovered_entry.edge==edge else None
        if fitted and (center is not None or vehicle_bays or covered or edge_top<2.65):
            if frontage_recovery is not None:
                frontage_recovery["entry"]["reason"]="vehicle bay, fitted porch or low roof retains ownership"
            fitted=None
        if fitted and fitted.axis not in doors:
            doors.append(fitted.axis)
        if center is not None:clearance.reserve(edge,"garage door",center-garage_half-.12,center+garage_half+.12,.1,2.58)
        for v,half in vehicle_bays:clearance.reserve(edge,"vehicle opening",v-half-.12,v+half+.12,.1,3.0)
        confirmed={}
        for d in doors:
            pt=line.interpolate(d)
            if fitted and d==fitted.axis:
                half=fitted.width*.5
                confirmed[d]=(fitted.sill,half)
                clearance.reserve(edge,"inferred low threshold",d-half,d+half,
                                  fitted.sill-wall_datum,fitted.sill-wall_datum+1.88)
                continue
            porch_door=portico is not None and pt.distance(LineString(portico["edge"]).interpolate(portico["axis"]))<.03
            if porch_door:
                half=door_half_width(edge,d)
                y=portico["level"]
                if half is None or y-wall_datum+1.94>edge_top:
                    confirmed[d]=None
                    continue
                confirmed[d]=(y,half)
                clearance.reserve(edge,"fitted porch doorway",d-half,d+half,y-wall_datum,y-wall_datum+1.88)
                continue
            if wall_datum is not None and absolute_face is not None and any(pt.distance(p)<.05 for p in confirmed_doors):
                half=door_half_width(edge,d)
                threshold=confirmed_threshold(edge,d,edge_top,ground.height,wall_datum)
                if half is None or threshold is None:
                    confirmed[d]=None
                    continue
                if covered:
                    threshold=min((2*ground.height(pt.x,pt.y)+wall_datum)/3+.26,wall_datum+edge_top-1.89)
                confirmed[d]=(threshold,half)
                clearance.reserve(edge,"mapped door",d-half,d+half,threshold-wall_datum,threshold-wall_datum+1.88)
            else:
                clearance.reserve(edge,"door and hood",d-.77,d+.77,.1,2.52)
        for level in range(levels if span>=1.9 else 0):
            for i in range(bays):
                u=(i+.5)*width
                hw=min(.59,width*.24)
                bottom=.35+level*pitch+max(.52,pitch*.25);top=min(edge_top-.26,bottom+1.26)
                if top-bottom<.36:continue
                shutters=(not home_plan and edge in fronts and width>2.75 and span>5
                          and (level or all(abs(u-d)>1.8 for d in doors)))
                outer=hw+(.38 if shutters else .095)
                if wall_datum is not None and not opening_clear(
                        edge,u,hw+.095,bottom-.095,top,.095,ground.height,wall_datum):
                    continue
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
                if frontage_recovery is not None and edge==frontage_recovery["edge"]:
                    windows=frontage_recovery["windows"]
                    windows.update(status="inferred",count=windows.get("count",0)+1,source="house joinery")
                    windows.pop("reason",None)
                if (residential_assets and "window AC" not in recorded and not covered and not tags.get("heritage")
                        and (ac_hint or edge==service and not level and plan["token"]%19==3)):
                    if fittings.air_conditioner(edge,u-hw,u+hw,bottom,top,group,face):
                        recorded.add("window AC")
        if center is not None and edge_top>=2.64:
            left,right=max(0,center-garage_half),min(span,center+garage_half)
            safe=right>left and (wall_datum is None or opening_clear(
                edge,(left+right)*.5,(right-left)*.5,.23,2.46,.087,ground.height,wall_datum,entrance=True))
            emitted_garage|=safe
            if safe:
                panel(left-.12,right+.12,.16,2.58,.06,trim)
                panel(left,right,.17,2.46,.08,(182,184,175))
                for i in range(1,5):panel(left,right,.17+i*.46,.19+i*.46,.087,(128,135,132))
        for door in doors:
            if door in confirmed:
                if confirmed[door] is None:continue
                y,half=confirmed[door]
                leaf=half-.045
                panel(door-half,door+half,y,y+1.88,.08,trim,emit=absolute_face)
                panel(door-leaf,door+leaf,y+.015,y+1.83,.093,(64,84,81),emit=absolute_face)
                panel(door-leaf*.67,door+leaf*.67,y+1.06,y+1.60,.106,glass,23,emit=absolute_face)
                panel(door+leaf*.67,door+leaf*.81,y+.85,y+.90,.12,(157,145,113),emit=absolute_face)
                if residential_assets:
                    recorded.update(fittings.entry_fittings(edge,door,y,half,tags,plan,group,face,
                                                             absolute=absolute_face,datum=wall_datum))
                if fitted and door==fitted.axis:
                    from street_carpentry import Elevation
                    kit=Elevation(edge,group,absolute_face)
                    kit.detail_layer="Inferred entrance threshold"
                    kit.collision=True
                    kit.closed_blocks=True
                    if fitted.setback and fitted.setback.landing is not None:
                        fitted.setback.emit_step(kit,door)
                    else:
                        kit.block(door-half,door+half,y-.12,y,.01,.32,((165,157,141),0))
                    if entry_footprints is not None:
                        entry_footprints.append(fitted.approach)
                    if frontage_recovery is not None:
                        fitted.emit_record(frontage_recovery,.31)
                elif step_blocked is not None and not covered:
                    ramp_requested=(residential_assets and any(line.interpolate(door).distance(p)<.05
                                                                for p in residential_assets["ramp_points"]))
                    ramp_fit=(ramp_requested and fittings.ramp(edge,door,y,ground.height,
                        residential_assets["paths"],step_blocked,group,absolute_face,
                        residential_assets["walk_surface"],entry_footprints))
                    if ramp_fit:
                        recorded.add("ramp and landings")
                    elif ramp_requested:
                        residential_assets["unresolved"].add("mapped ramp lacks a clear graded route to receiving pavement")
                    else:
                        count=entry_steps(edge,door,y,ground.height,step_blocked,group,absolute_face,entry_footprints,
                                          finish=plan["stoop"] if residential_assets else None)
                        if count and residential_assets:
                            recorded.add(plan["stoop"]+" stoop")
                            if count>=3:recorded.add("metal handrails")
                continue
            if edge_top<(2.47 if covered else 2.57):continue
            if wall_datum is not None and not covered and not all(
                    opening_clear(edge,door,.50,.26,2.32,depth,ground.height,wall_datum,entrance=True)
                    for depth in (.10,.68)):
                continue
            # A shallow weather hood and a projecting sill give the entrance
            # visible depth while leaving its footprint and collider intact.
            if not covered:
                panel(door-.77,door+.77,2.42,2.52,.38,trim)
                shelf(door-.77,door+.77,2.52,.015,.38,(114,120,115))
            panel(door-.56,door+.56,.23,2.42,.08,trim)
            panel(door-.46,door+.46,.27,2.32,.093,(64,84,81))
            panel(door-.31,door+.31,1.37,2.08,.106,glass,23)
            panel(door+.31,door+.36,1.10,1.16,.12,(157,145,113))
            if residential_assets:
                recorded.update(fittings.entry_fittings(edge,door,.23,.54,tags,plan,group,face))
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
        if residential_assets:
            recorded.update(fittings.wall_fittings(edge,edge_top,plan,tags,group,face,absolute_face,
                ground.height,wall_datum,eave=edge in gutters,service=edge==service,front=edge in fronts,
                foundation=bool(home_plan is None or home_plan.family!="manufactured home"),
                blocked=residential_assets["blocked"],nav=residential_assets["nav"],
                protected=entry_footprints))
    return garage_id if emitted_garage else None
