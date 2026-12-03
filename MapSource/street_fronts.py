"""Street-facing entrances, window reveals and documented landmark frontage details."""
import opening_clearance as clearance
import math
from dataclasses import dataclass
from functools import cache, partial
from shapely import (coverage_is_valid, geos_version, get_coordinate_dimension, get_parts, get_precision,
                     get_srid, get_type_id)
from shapely.errors import GEOSException
from shapely.geometry import GeometryCollection, LineString, MultiPolygon, Point, Polygon, box
from shapely.geometry.polygon import orient
from shapely.prepared import prep
from shapely.strtree import STRtree
from street_carpentry import Elevation
from wall_surfaces import wall_local_uv


RETAIL_RECESS_DEPTH = 1.10
SHOP_THRESHOLD = .19


@dataclass(frozen=True)
class ShopGrade:
    datum: float
    height: float
    recess_head: float
    upper_part: int | None
    upper_edge: tuple | None
    roof_cut: Polygon

    def absolute_face(self, face, ground):
        def emit(mesh, points, uv, color, mode, indices):
            # Only the foot of the skirt follows terrain. Keep sash and threshold level.
            placed = [(x, min(self.datum+y,ground(x,z)-.10) if y<=.11 else self.datum+y,z)
                      for x,y,z in points]
            face(mesh,placed,uv,color,mode,indices,world_space=True)
        return emit


def _floating_entry_geometry(geometry):
    return (not get_precision(geometry).any() and not get_srid(geometry).any()
            and (get_coordinate_dimension(geometry) == 2).all())


def _entry_mask_parts(surface):
    kind = surface.geom_type
    if (kind not in ("Polygon", "MultiPolygon", "GeometryCollection")
            or not _floating_entry_geometry(surface) or not surface.is_valid):
        return None
    if kind == "Polygon":
        return ()
    members = get_parts(surface)
    kinds = get_type_id(members)
    # A collection may have fixed-precision members despite a floating parent.
    if not ((kinds == 0) | (kinds == 1) | (kinds == 3)).all() or not _floating_entry_geometry(members):
        return None
    if kind == "GeometryCollection" and (geos_version < (3, 12, 0)
                                          or not coverage_is_valid(members[kinds == 3])):
        return None
    return members


def entry_surface_difference(surface):
    """Defer mask setup until a doorway needs it, and preserve partial overlays."""
    empty = Polygon()

    @cache
    def shortcut():
        members = _entry_mask_parts(surface)
        if members is None:
            return None

        if surface.geom_type == "Polygon":
            prepared = prep(surface)
            def probe(approach):
                if not prepared.intersects(approach):
                    return approach
                if prepared.contains_properly(approach):
                    return empty
                return None
            return probe

        index = STRtree(members)

        def probe(approach):
            hits = index.query(approach)
            if not len(hits):
                return approach
            for member in members[hits]:
                if member.geom_type == "Polygon" and member.contains_properly(approach):
                    return empty
            # Keep GEOS's original noding for coverage boundaries, including
            # contacts with more than one component and near-zero remainders.
            return None

        return probe

    def subtract(approach):
        try:
            kind = approach.geom_type
            if (kind in ("Polygon", "MultiPolygon") and _floating_entry_geometry(approach)
                    and (kind == "Polygon" or _floating_entry_geometry(get_parts(approach)))
                    and approach.is_valid):
                probe = shortcut()
                if probe is not None:
                    result = probe(approach)
                    if result is not None:
                        return result
        except GEOSException:
            # A failed shortcut may still have a valid original overlay.
            pass
        return approach.difference(surface)

    return subtract


def entry_surface_coverage(pavement, margin, survey_paths, rendered):
    """Check pedestrian support with an exact fallback for partial boundaries."""
    cut_pavement = entry_surface_difference(pavement)
    cut_margin = entry_surface_difference(margin) if margin is not None else None
    # The millimetre of separation is only a shortcut guard. Boundary cases
    # keep the ordered overlay and its exact coverage checks.
    separation = .001

    def prepare_mask(surface):
        return prep(surface) if _entry_mask_parts(surface) is not None else None

    @cache
    def prepared_walks():
        return tuple(prepare_mask(surface) for surface in (pavement, survey_paths, rendered))

    @cache
    def prepared_margin():
        return prepare_mask(margin)

    def decision(approach, surveyed_frontage):
        if (approach.geom_type != "Polygon" or not _floating_entry_geometry(approach)
                or approach.interiors or not approach.is_valid):
            return None
        corners = list(approach.exterior.coords)
        if len(corners) != 5:
            return None
        x0,z0,x1,z1 = approach.bounds
        if max(map(abs,(x0,z0,x1,z1))) > 1_000_000:
            return None

        main, surveyed, laid = prepared_walks()
        extension = prepared_margin() if surveyed_frontage and margin is not None else None
        if (main is None or surveyed is None or laid is None
                or surveyed_frontage and margin is not None and extension is None):
            return None
        expanded = box(x0-separation,z0-separation,x1+separation,z1+separation)
        if (main.covers(expanded) or extension is not None and extension.covers(expanded)
                or surveyed.covers(expanded) and laid.covers(expanded)):
            return True

        # A small unsupported area strictly inside the approach proves that
        # cutting both pavements still leaves at least that area unsupported.
        center = approach.centroid
        samples = [(center.x,center.y)]
        samples.extend((x*.96+center.x*.04,z*.96+center.y*.04) for x,z in corners[:-1])
        for x,z in samples:
            witness = box(x-separation,z-separation,x+separation,z+separation)
            if (approach.contains_properly(witness) and main.disjoint(witness)
                    and (extension is None or extension.disjoint(witness))
                    and (surveyed.disjoint(witness) or laid.disjoint(witness))):
                return False
        return None

    def supports(approach, surveyed_frontage=False):
        try:
            answer = decision(approach, surveyed_frontage)
            if answer is not None:
                return answer
        except GEOSException:
            pass
        remainder = cut_pavement(approach)
        if surveyed_frontage and cut_margin is not None and not remainder.is_empty:
            remainder = cut_margin(remainder)
        return remainder.is_empty or (survey_paths.covers(remainder) and rendered.covers(remainder))

    return supports


def inferred_entry_surface_coverage(pavement, margin, survey_paths, rendered):
    """Check a new inferred approach against nearby, original walking surfaces."""
    @cache
    def prepare_mask(name):
        surface = {"pavement": pavement, "margin": margin, "survey": survey_paths, "rendered": rendered}[name]
        parts = _entry_mask_parts(surface)
        if parts is None:
            return None
        if surface.geom_type == "Polygon":
            parts = (surface,)
        # Lines and points cannot supply walking area. Keep the original
        # polygon coordinates, precision, and component order for subtraction.
        polygons = [part for part in parts if part.geom_type == "Polygon" and not part.is_empty]
        return surface.geom_type, STRtree(polygons)

    def subset(mask, approach):
        kind, index = mask
        hits = index.query(approach, predicate="intersects")
        if not len(hits):
            return Polygon()
        if len(hits) == 1:
            return index.geometries[hits[0]]
        polygons = index.geometries[sorted(hits)]
        return GeometryCollection(polygons) if kind == "GeometryCollection" else MultiPolygon(polygons)

    def supports(approach, surveyed_frontage=False):
        try:
            if (approach.geom_type != "Polygon" or approach.is_empty or not approach.is_valid
                    or not _floating_entry_geometry(approach)):
                return False
            primary = prepare_mask("pavement")
            if primary is None:
                return False
            remainder = approach.difference(subset(primary, approach))
            if remainder.is_empty:
                return True
            if surveyed_frontage and margin is not None:
                extension = prepare_mask("margin")
                if extension is None:
                    return False
                remainder = remainder.difference(subset(extension, remainder))
                if remainder.is_empty:
                    return True
            # Both authoritative masks must cover all residual geometry. A
            # traced path or rendered slab by itself is insufficient.
            for name in ("survey", "rendered"):
                mask = prepare_mask(name)
                if mask is None or not subset(mask, remainder).covers(remainder):
                    return False
            return True
        except GEOSException:
            # The new inferred lane can withhold a doorway when coverage at
            # a difficult boundary is indeterminate.
            return False

    return supports


def fit_shop_grade(edge, doors, signs, ground, walk, datum, shell, upper_parts):
    """Fit stock shop geometry between the entrance approach and the existing eave."""
    span=math.dist(*edge)
    if len(doors)!=1 or not 4.5<=span<=32:
        return None
    (x,z),(ex,ez)=edge
    dx,dz=(ex-x)/span,(ez-z)/span
    def point(u,d):
        return x+dx*u+dz*d,z+dz*u-dx*d

    # Use the same walk lift as the native mapped/surveyed sidewalks. Look
    # across the entrance width and its approach, not at the building center.
    door=doors[0]
    if not 1.0<=door<=span-1.0:
        return None
    approach=[]
    for u in (door-.78,door,door+.78):
        samples=[ground(*p)+.12 for p in (point(u,d) for d in (.15,.55,1.25)) if walk(*p)]
        if not samples:
            return None
        approach.extend(samples)
    threshold=max(approach)+.04
    if threshold-min(approach)>.16:
        return None
    level=threshold-SHOP_THRESHOLD
    if level-datum<.50:
        return None

    # Check the entire ground-floor run and the depth used by the awnings.
    # The 1.2 m interval also samples the worst target slope near the ground grid seams.
    intervals=math.ceil(span/1.2)
    grades=[ground(*point(span*i/intervals,d))+.12
            for i in range(intervals+1) for d in (0.,-.35,1.05)]
    if max(grades)-min(grades)>.30 or level+.48-max(grades)<.19:
        return None
    if level+2.73-max(grades)<2.28:
        return None

    recess_head=level+3.68-datum
    cut=Polygon([*edge,point(span,-RETAIL_RECESS_DEPTH),point(0,-RETAIL_RECESS_DEPTH)])
    owner=None
    upper_edge=None
    eave=shell
    if recess_head>shell-.18:
        # A single upper part must carry this entire exact facing wall and
        # cover the recessed pocket. A divided or ambiguous wall keeps its stock owner.
        overlapping=[(i,p,h) for i,p,h in upper_parts if p.intersection(cut).area>.01]
        if len(overlapping)!=1:
            return None
        owner,part,eave=overlapping[0]
        if not part.buffer(.015).covers(cut):
            return None
        ring=list(orient(part,1).exterior.coords)
        upper_edge=next(((a,b) for a,b in zip(ring,ring[1:])
                         if math.dist(a,edge[0])<.015 and math.dist(b,edge[1])<.015),None)
        if upper_edge is None:
            return None

    height=datum+eave-level
    for sign in signs:
        # Match the stock awning lift, with space for the complete sign board.
        half=(sign.get("h") or .75)/2
        center=max(sign["y"]-datum,3.42-.18+half+.081)
        if center+half+.08>height:
            return None
    return ShopGrade(level,height,recess_head,owner,upper_edge,cut)


def grade_doorway_has_room(sill, ceiling):
    return ceiling >= sill + 2.10 + .09


def stock_frontage_top(height):
    return min(height-.18, 3.68)


def graded_doorway(kit, left, right, sill, ceiling, commercial, *, glass_leaf=False):
    """Dress the clear area below the existing fascia. Return the masonry start."""
    leaf_head = sill + 2.10
    if not grade_doorway_has_room(sill, ceiling):
        return None

    # The threshold owns collision. The entrance is a painted frame and
    # recessed leaf, with a short light only where there is room above the head.
    block = kit.block
    kit.closed_blocks = False
    jamb = min(.045, (right-left)*.12)
    frame = ((91,96,92) if commercial else (161,155,139),0)
    casing = ((116,119,112) if commercial else (186,179,159),0)
    leaf = ((85,69,53) if commercial else (62,78,74),0)
    panel = ((68,55,44) if commercial else (49,65,62),0)
    glass = ((52,70,70),23)

    rail_top = leaf_head + .075
    glazed = ceiling - rail_top >= .23
    head = min(ceiling, sill + 2.62) if glazed else rail_top
    inside_l, inside_r = left+jamb, right-jamb
    block(left,inside_l,sill,head,-.36,.015,frame)
    block(inside_r,right,sill,head,-.36,.015,frame)
    block(left,right,head-.035,head,-.047,.044,casing)
    block(inside_l,inside_r,leaf_head,rail_top if glazed else head-.035,-.33,-.035,frame)
    if glazed:
        block(inside_l,inside_r,rail_top,head-.035,-.265,-.225,glass)

    # A single timber leaf. The glass and panel occupy the two recessed
    # fields between proud stiles and rails.
    l, r = inside_l+.009, inside_r-.009
    stile = min(.105, (r-l)*.22)
    inner_l, inner_r = l+stile, r-stile
    block(l,r,sill+.025,leaf_head,-.30,-.225,leaf)
    block(l,inner_l,sill+.025,leaf_head,-.225,-.177,leaf)
    block(inner_r,r,sill+.025,leaf_head,-.225,-.177,leaf)
    for lo,hi in ((.025,.20),(.87,1.10),(1.87,2.10)):
        block(inner_l,inner_r,sill+lo,sill+hi,-.225,-.177,leaf)
    block(inner_l,inner_r,sill+.20,sill+.87,-.225,-.214,glass if glass_leaf else panel)
    block(inner_l,inner_r,sill+1.10,sill+1.87,-.225,-.206,glass)
    handle = r-stile*.52
    plate = ((135,120,91),0)
    block(handle-.022,handle+.022,sill+.93,sill+1.06,-.177,-.159,plate)
    block(handle-.049,handle+.016,sill+.995,sill+1.026,-.159,-.116,plate)
    return head


class Frontages:
    def __init__(self, buildings, roads):
        self.solids=STRtree([p for _,_,p in buildings])
        self.roads=STRtree([line for _,_,line,_,_ in roads])
        self.edges=0

    def frontage(self,a,b,*,check_exposure=False):
        length=math.dist(a,b)
        if length<.25:return False,False
        nx,nz=(b[1]-a[1])/length,(a[0]-b[0])/length
        exposed=clearance.exposed_spans((a,b)) if check_exposure else [(0.,length)]
        # Resolve a return half hidden by its neighbour at the remaining opening,
        # not at a midpoint that happens to fall inside the shared wall.
        spans=[(l,r) for l,r in exposed if r-l>=min(.75,length)]
        if not spans:return False,True
        party=True
        for l,r in spans:
            at=(l+r)*.5/length
            mid=Point(a[0]+(b[0]-a[0])*at,a[1]+(b[1]-a[1])*at)
            outside=Point(mid.x+nx*.38,mid.y+nz*.38)
            if len(self.solids.query(outside,predicate="within")):continue
            party=False
            for i in self.roads.query(mid,predicate="dwithin",distance=30):
                road=self.roads.geometries[i]
                dest=road.interpolate(road.project(mid))
                if (dest.x-mid.x)*nx+(dest.y-mid.y)*nz<max(1,mid.distance(dest)*.42):continue
                if not len(self.solids.query(LineString([outside,dest]),predicate="intersects")):return True,False
        return False,party

    def build(self,poly,height,kind,color,retail,landmark,edges,bay_width,face,group,tenants,entrances,allow_fallback=True,reserved=(),display_fronts=(),*,infer_ground_windows=True,wall_finish=None,
              shop_grades=None,ground=None,inferred_front=None,inferred_entry=None,absolute_face=None,edge_face=None,wall_datum=None,
              fascia_openings=None,entry_cutouts=None,recovered_entry=None,recovery=None,recovered_window_edge=None,
              stock_portal=None):
        ring=list(orient(poly,1).exterior.coords)
        if landmark in ("citizens","square","acnb","jeweler"):
            ring=list(orient(poly.simplify(.17,preserve_topology=True),1).exterior.coords)
            edges={(a,b):self.frontage(a,b) for a,b in zip(ring,ring[1:])}
        trim=tuple(round(v*.73) for v in color)
        eligible=[edge for edge,(front,party) in edges.items() if front and not party and math.dist(*edge)>=3]
        primary=max(eligible,key=lambda e:math.dist(*e),default=None)
        metal=(55,61,60)
        if landmark:
            wall_finish=None
        for a,b in zip(ring,ring[1:]):
            length=math.dist(a,b)
            if (a,b) in reserved:continue
            short_corner=landmark in ("delmonico","pavilion","criterion")
            if length<(.28 if short_corner else 1.8) or not edges.get((a,b),(False,False))[0]:continue
            dx,dz=(b[0]-a[0])/length,(b[1]-a[1])/length
            nx,nz=dz,-dx
            self.edges+=1
            fit=shop_grades.get((a,b)) if shop_grades else None
            emit=fit.absolute_face(face,ground) if fit else face
            if edge_face is not None:
                emit=edge_face((a,b),emit)
            g=group("Architectural relief",((a[0]+b[0])*.5,(a[1]+b[1])*.5),False)
            def vertex(u,y,d):return (a[0]+dx*u+nx*d,y,a[1]+dz*u+nz*d)
            def panel(points,col,material=0,uvs=None,mesh=None,*,datum=None):
                # A clockwise elevation faces the street. Triangulate convex panels only.
                verts=[vertex(*pt) for pt in points]
                emitter=emit
                if datum is not None:
                    verts=[(x,y+datum,z) for x,y,z in verts]
                    emitter=absolute_face
                emitter(g if mesh is None else mesh,verts,uvs if uvs is not None else [(u,y) for u,y,d in points],col,material,[v for i in range(1,len(verts)-1) for v in (0,i,i+1)])
            def box(l,r,lo,hi,d,col,back=.008,material=0,*,field=None,mesh=None,datum=None):
                if hi<=lo or r<=l:return
                front=[(l,lo,d),(l,hi,d),(r,hi,d),(r,lo,d)]
                top=[(l,hi,d),(l,hi,back),(r,hi,back),(r,hi,d)]
                left=[(l,lo,back),(l,hi,back),(l,hi,d),(l,lo,d)]
                right=[(r,lo,d),(r,hi,d),(r,hi,back),(r,lo,back)]
                bottom=[(l,lo,back),(l,lo,d),(r,lo,d),(r,lo,back)]
                draw=panel if datum is None else partial(panel,datum=datum)
                if field is not None:
                    mesh,tint,mode=field
                    for points,direction in ((front,(0,0)),(top,(0,1)),(left,(-1,0)),
                                             (right,(1,0)),(bottom,(0,-1))):
                        uv=wall_local_uv(points,(a,b),d,unfold=direction)
                        draw(points,tint,mode,uv,mesh)
                    return
                draw(front,col,material,mesh=mesh)
                shade=tuple(round(v*.78) for v in col)
                wrap=material if material>=64 else 0
                inset=abs(d-back) if wrap else 0
                draw(top,col,wrap,[(l,hi),(l,hi+inset),(r,hi+inset),(r,hi)],mesh=mesh)
                draw(left,shade,wrap,[(l-inset,lo),(l-inset,hi),(l,hi),(l,lo)],mesh=mesh)
                draw(right,shade,wrap,[(r,lo),(r,hi),(r+inset,hi),(r+inset,lo)],mesh=mesh)
                draw(bottom,shade,wrap,[(l,lo-inset),(l,lo),(r,lo),(r,lo-inset)],mesh=mesh)
            def arch(center,half,lo,spring,d,col,material=0):
                points=[(center-half,lo,d)]
                for i in range(13):
                    angle=math.pi*(1-i/12)
                    points.append((center+half*math.cos(angle),spring+half*math.sin(angle),d))
                points.append((center+half,lo,d))
                panel(points,col,material)
            def column(u,lo,hi,r):
                for i in range(10):
                    a1=math.pi*i/10;a2=math.pi*(i+1)/10
                    l=u-r*math.cos(a1);rr=u-r*math.cos(a2)
                    dl=.07+r*math.sin(a1);dr=.07+r*math.sin(a2)
                    panel([(l,lo,dl),(l,hi,dl),(rr,hi,dr),(rr,lo,dr)],color)
                box(u-r*1.18,u+r*1.18,lo,lo+.18,r+.12,color)
                box(u-r*1.28,u+r*1.28,hi-.20,hi,r+.16,color)
            def sash(l,r,lo,hi,d):
                box(l,r,lo,hi,d,(52,70,70),back=d-.045,material=23)
                mid=(r+l)*.5
                box(mid-.034,mid+.034,lo,hi,d+.025,metal,back=d)
                rail=lo+(hi-lo)*.68
                box(l,mid-.034,rail,rail+.065,d+.025,metal,back=d)
                box(mid+.034,r,rail,rail+.065,d+.025,metal,back=d)

            if landmark in ("criterion","pavilion"):
                # Historic England 1265753 and 1226674. The Pavilion's long
                # street fronts have giant porticos and mezzanine oculi.
                pavilion=landmark=="pavilion"
                ornate=(nx<.35 or nz<-.35) if pavilion else nz>.35
                if length<2.2:
                    for lo,hi,d in ((.015,.032,.15),(.296,.31,.38),(.706,.717,.27),(.936,.95,.44)):
                        box(0,length,height*lo,height*hi,d,color)
                    continue
                stone=color;dark=(58,68,70)
                ground_top=height*.30
                box(.01,length-.01,.18,height,.045,stone)
                box(.01,length-.01,.18,.55,.18,trim)
                bays=max(1,round(length/(4.2 if pavilion else 3.8)))
                if pavilion and ornate and length>30:bays=9 if nz<-.6 else 11
                if not pavilion and nz>.72 and length>15:bays=5
                pitch=length/bays
                for j in range(bays):
                    u=(j+.5)*pitch;r=min(1.49,pitch*.37)
                    arch(u,r,.24,ground_top-r-.27,.12,dark,23)
                    spring=ground_top-r-.27
                    # Glazed storefront under the original arched stone opening.
                    # Jambs, voussoirs and the fanlight have separate shadow planes.
                    for side in (-1,1):
                        edge=u+side*r
                        box(edge-.085,edge+.085,.22,spring,.27,stone,back=.09)
                    for k in range(13):
                        aa=k*math.pi/13+.008;bb=(k+1)*math.pi/13-.008
                        def at(angle,radius,d):return (u+math.cos(angle)*radius,spring+math.sin(angle)*radius,d)
                        panel([at(bb,r+.14,.28),at(aa,r+.14,.28),at(aa,r,.28),at(bb,r,.28)],stone)
                        panel([at(bb,r,.28),at(aa,r,.28),at(aa,r,.12),at(bb,r,.12)],trim)
                    frame=(66,71,68)
                    box(u-r+.08,u+r-.08,.21,.48,.21,trim,back=.09)
                    box(u-r+.05,u+r-.05,spring-.075,spring+.035,.205,frame,back=.09)
                    transom=min(spring-.22,2.75)
                    box(u-r+.05,u+r-.05,transom,transom+.09,.202,frame,back=.09)
                    for offset in (-.40,.40):
                        bar=u+r*offset
                        box(bar-.033,bar+.033,.48,spring,.19,frame,back=.09)
                    if j==bays//2 or j==0:
                        box(u-r*.38,u+r*.38,.19,transom,.157,(77,90,90),back=.11,material=23)
                        box(u-.025,u+.025,.19,transom,.19,frame,back=.13)
                        for side in (-1,1):
                            box(u+side*.12-.018,u+side*.12+.018,.90,1.38,.25,(163,150,116),back=.16)
                    for offset in (-.50,0,.50):
                        bar=u+r*offset
                        box(bar-.026,bar+.026,spring,spring+math.sqrt(r*r-(r*offset)**2)-.06,.18,frame,back=.10)
                    if pavilion and ornate:
                        arch(u,r,height*.34,height*.68-r,.12,dark,23)
                        box(u-.035,u+.035,height*.34,height*.62,.165,metal,back=.10)
                        cy=height*.63;ry=min(.75,pitch*.16)
                        for rad,depth,tone in ((ry+.14,.135,trim),(ry,.15,dark)):
                            panel([(u+rad*math.cos(-i*math.tau/20),cy+rad*math.sin(-i*math.tau/20),depth) for i in range(20)],tone)
                        sash(u-r*.77,u+r*.77,height*.76,height*.90,.14)
                        if j<bays-1:column((j+1)*pitch,height*.33,height*.68,min(.23,pitch*.055))
                    else:
                        sash(u-r,u+r,height*.38,height*.56,.14)
                        arch(u,r,height*.65,height*.89-r,.14,dark,23)
                    if j and ornate:
                        column(j*pitch,height*(.48 if pavilion else .62),height*.92,min(.37,pitch*.083))
                for level,thickness,projection in ((.30,.26,.53),(.71 if pavilion else .60,.19,.33),(.94,.36,.55)):
                    box(.015,length-.015,height*level,height*level+thickness,projection,stone)
                if ornate:
                    for j in range(max(1,round(length/.82))):
                        u=(j+.5)*length/max(1,round(length/.82))
                        box(u-.09,u+.09,height*.94-.18,height*.94,.34,trim)
                    if pavilion:
                        box(.04,length-.04,height*.30+.79,height*.30+.88,.50,stone,back=.34)
                        for j in range(round(length/.55)):
                            u=(j+.5)*length/round(length/.55)
                            box(u-.075,u+.075,height*.30+.26,height*.30+.79,.46,stone,back=.34)
                if ornate and length>9:
                    span=min(length*.40,15) if pavilion else min(pitch,4.8)
                    centers=[length*.5] if pavilion else [pitch*.5,length-pitch*.5]
                    for u in centers:
                        peak=height+min(2.1,span*.21)
                        panel([(u-span*.5,height*.96,.62),(u,peak,.62),(u+span*.5,height*.96,.62)],stone)
                        for sign in (-1,1):
                            far=u+sign*span*.5
                            slope=[(far,height*.96,.66),(u,peak+.03,.66),(u,peak+.03,-.9),(far,height*.96,-.9)]
                            panel(slope[::-1] if sign<0 else slope,trim)
                        if pavilion:
                            for off in (-.46,-.155,.155,.46):column(u+off*span,height*.48,height*.94,.38)
                        else:
                            box(max(.02,u-span*.50),min(length-.02,u+span*.50),3.4,3.66,1.28,(73,77,72))
                continue

            if length>=3 and landmark not in ("citizens","square","jeweler","acnb","exchange","delmonico","tower","treasury","inn"):
                hotel=landmark in ("indigo","express")
                indigo=landmark=="indigo"
                hanover=landmark=="hanover"
                top=min((fit.height if fit else height)-.18,
                        6.2 if indigo else 5.35 if hanover else 4.3) if hotel or hanover else stock_frontage_top(fit.height if fit else height)
                signs=[s for s in tenants if tuple(s["edge"][0])==a and tuple(s["edge"][1])==b]
                def glass(points):
                    tile=group("Storefront glazing",((a[0]+b[0])*.5,(a[1]+b[1])*.5),False)
                    emit(tile,[vertex(*pt) for pt in points],[(u,y) for u,y,d in points],(165,195,196),0,[0,1,2,0,2,3])
                def display(l,r,lo,hi):
                    if r-l<.14 or hi-lo<.2:return
                    interior=(147,115,81) if hotel else (115,109,93)
                    lining=-.98
                    box(l,r,lo,hi,lining,interior,back=-1.07)
                    box(l,r,lo,min(lo+.26,hi),-.44,(89,76,63),back=lining)
                    box(l,r,hi-.12,hi,-.21,(172,166,145),back=lining)
                    if r-l>1.2:
                        box(l+.14,r-.18,lo+.22,lo+.39,-.70,(124,105,78),back=-.95)
                        box(l+.18,r-.24,hi-.31,hi-.27,-.70,(235,209,155))
                        if hanover and any(s.get("mark")=="hallmark" for s in signs):
                            inks=((207,155,139),(143,169,167),(180,148,157),(192,174,128))
                            count=max(3,int((r-l-.35)/.20))
                            for row in range(3):
                                base=lo+.32+row*.24
                                depth=-.39-row*.08
                                box(l+.12,r-.12,base-.035,base,depth+.02,(164,144,112),back=depth-.14)
                                for j in range(count):
                                    u=l+.17+(j+.5)*(r-l-.34)/count
                                    box(u-.073,u+.073,base,base+.20,depth,inks[(row+j)%4],back=depth-.025)
                                    box(u-.035,u+.035,base+.11,base+.14,depth+.003,(230,217,187),back=depth)
                    glass([(l,lo,-.12),(l,hi,-.12),(r,hi,-.12),(r,lo,-.12)])
                    box(l,r,hi-.065,hi,-.10,metal,back=-.18)
                def along(sign):return (sign["x"]-a[0])*dx+(sign["z"]-a[1])*dz
                openings_supported=infer_ground_windows or (a,b)==inferred_front or (a,b)==recovered_window_edge
                portals=sorted(entrances.get((a,b),[]))
                fitted=(recovered_entry if recovered_entry and recovered_entry.edge==(a,b)
                        and not (signs or portals) else None)
                if (not entrances and allow_fallback and (signs or recovered_entry is None)
                        and (infer_ground_windows or (a,b)==inferred_front)):
                    portals=sorted(along(s) for s in signs)
                    if hotel and signs:portals=[length*(.70 if indigo else .73)]
                    withheld_center=(recovery is not None and (a,b)==recovered_window_edge
                                     and recovery["entry"]["status"]=="withheld")
                    if not tenants and not withheld_center and (a,b)==(inferred_front or primary):
                        portals=[length*.5]
                    fitted_axes=[clearance.fit_entry((a,b),u,min(.94 if retail else .65,length*.18)+.08) for u in portals]
                    portals=sorted({u for u in fitted_axes if u is not None})
                local_sills={}
                if (a,b)==inferred_front and not entrances and inferred_entry is not None:
                    half=min(.94 if retail else .65,length*.18)
                    for u in portals:
                        for offset in (0.,-.10,.10,-.20,.20,-.30,.30):
                            axis=u+offset
                            # Keep mapped entrances at their supplied location. A fallback
                            # stays on this exposed address face and needs continuous paving.
                            if offset and (clearance.fit_entry((a,b),axis,half+.08)!=axis
                                           or clearance.opening_conflict((a,b),axis-half,axis+half,.10,top-.29)):
                                continue
                            grade=inferred_entry((a,b),axis,continuous=bool(offset))
                            if grade is not None:
                                local_sills[axis]=grade
                                break
                    portals=sorted(local_sills)
                if fitted:
                    portals=[fitted.axis]
                    local_sills={fitted.axis:fitted.sill}
                # Place one lobby or shop door at each tenant's own position. Lay out
                # the window bays in the remaining spans so a mullion cannot bisect a door.
                bays=[]
                start=.08
                for i,u in enumerate(portals):
                    half=fitted.width*.5+.08 if fitted else min(.94 if retail else .65,length*.18)
                    stop=(u+portals[i+1])*.5 if i+1<len(portals) else length-.08
                    left,right=max(start,u-half),min(stop,u+half)
                    if right<=left:continue
                    bays.append((start,left,None));bays.append((left,right,u));start=right
                bays.append((start,length-.08,None))
                if (a,b) not in display_fronts:
                    for l,r,portal in bays:
                        if portal is not None:clearance.reserve((a,b),"entrance",l,r,.10,top-.29)
                trimcol=(135,91,75) if hanover else (83,87,87) if hotel or kind==2 else trim
                plinth=(93,97,94) if kind==2 or hotel else tuple(round(v*.75) for v in color)
                cladding=64+kind if kind in (1,3,10,13) and not hotel else 0
                wall_tint=color if cladding else trimcol
                field=None
                if (a,b) not in display_fronts and wall_finish is not None:
                    if isinstance(wall_finish,str):
                        mesh=group("District finish "+wall_finish,((a[0]+b[0])*.5,(a[1]+b[1])*.5),False)
                        field=(mesh,(255,255,255),0)
                    else:
                        field=(g,*wall_finish)

                cut=entry_cutouts.get((a,b)) if entry_cutouts else None
                def wall_box(l,r,lo,hi,d,tint,material,*,datum=None):
                    pieces=clearance.cut_portals((l,r,lo,hi),(cut,)) if cut else ((l,r,lo,hi),)
                    for l,r,lo,hi in pieces:
                        box(l,r,lo,hi,d,tint,back=-.36,material=material,field=field,datum=datum)
                fascia=(.01,length-.01,top-.24,top)
                if fascia_openings and (a,b) in fascia_openings:
                    # The raised stock band would sit in front of the documented panes.
                    for l,r,lo,hi in clearance.cut_portals(fascia,fascia_openings[(a,b)]):
                        wall_box(l,r,lo,hi,.14,wall_tint,cladding)
                else:
                    wall_box(*fascia,.14,wall_tint,cladding)
                if (a,b) in display_fronts:bays=[]
                for left,right,portal in bays:
                    door=portal is not None
                    if right-left<.12:continue
                    n=1 if door else max(1,round((right-left)/(3.2 if retail else 2.6)))
                    for j in range(n):
                        l=left+(right-left)*j/n;r=left+(right-left)*(j+1)/n
                        if r-l<.24:continue
                        pier=.08 if fitted and door else min(.17 if retail else .27,(r-l)*.17)
                        wall_box(l,l+pier,.10,top-.16,.08,wall_tint,cladding)
                        wall_box(r-pier,r,.10,top-.16,.08,wall_tint,cladding)
                        l+=pier;r-=pier
                        if door and local_sills:
                            kit=Elevation((a,b),group,absolute_face)
                            sill=local_sills[portal]
                            kit.detail_layer="Inferred entrance threshold"
                            kit.collision=True
                            kit.closed_blocks=True
                            kit.block(l,r,sill-.20,sill,-.36,.24,(plinth,0))
                            kit.collision=False
                            kit.detail_layer="Architectural relief"
                            datum=wall_datum
                            head=None
                            if datum is not None and top-.19>=2.82:
                                head=graded_doorway(kit,l,r,sill,datum+top-.32,retail or hotel or bool(fitted and fitted.glazed),
                                                   glass_leaf=bool(fitted and fitted.glazed))
                                if head is not None:
                                    if fitted and recovery is not None:
                                        fitted.emit_record(recovery,.60)
                                    # Match the piers' field and UV phase. The top
                                    # seats 5 cm inside the opaque fascia.
                                    wall_box(l,r,head-datum,top-.19,.08,wall_tint,cladding,datum=datum)
                            if head is None:
                                kit.block(l,r,sill,sill+2.18,-.35,-.25,(metal,0))
                                kit.block(l+.035,r-.035,sill+.025,sill+2.10,-.25,-.19,((85,69,53),0))
                                kit.block(l+.09,r-.09,sill+1.05,sill+1.85,-.19,-.15,((52,70,70),23))
                            if (stock_portal is not None and not tenants and (fitted or (a,b)==inferred_front)
                                    and not (shop_grades and (a,b) in shop_grades)):
                                stock_portal.update(edge=(a,b),openingM=(l,r),openingY=(sill,head if head is not None else sill+2.18))
                                if head is not None and cut is None:
                                    stock_portal["backing"]=(head,datum+top-.19,.08)
                                if fitted is None:
                                    stock_portal["legacyEntry"]=dict(status="emitted",axisM=round(portal,3),
                                        sillY=round(sill,3),widthM=round(r-l,3),source="legacy addressed frontage joinery")
                        elif door:
                            # Walkable-grade sill and a shaded door behind the facade plane.
                            threshold=group("Shop entrance thresholds",((a[0]+b[0])*.5,(a[1]+b[1])*.5),True) if fit else None
                            box(l,r,.10,SHOP_THRESHOLD,.10,plinth,back=-.35,mesh=threshold)
                            box(l,r,.19,2.55,-.25,metal,back=-.35)
                            if retail or hotel:
                                sash(l+.05,r-.05,.39,2.45,-.205)
                                for side in (-1,1):
                                    mid=(l+r)/2+side*(r-l)*.14
                                    box(mid-.018,mid+.018,.95,1.41,-.13,(179,171,146),back=-.20)
                            else:
                                box(l+.07,r-.07,.27,2.44,-.19,(85,69,53),back=-.24)
                                sash(l+.15,r-.15,1.30,2.30,-.15)
                            sash(l,r,2.58,top-.29,-.21)
                        else:
                            if not openings_supported:
                                wall_box(l,r,.10,top-.16,.055,wall_tint,cladding)
                                continue
                            sill=.48 if retail or hotel else 1.03
                            wall_box(l,r,.10,sill,.055,color if cladding else plinth,cladding)
                            if not clearance.window((a,b),l-.02,r+.02,sill-.085,top-.31):
                                fit=clearance.free_span((a,b),l-.02,r+.02,sill-.085,top-.31)
                                if not fit:
                                    wall_box(l,r,sill,top-.31,.055,color,0);continue
                                new_l,new_r=fit[0]+.02,fit[1]-.02
                                wall_box(l,new_l,sill,top-.31,.055,color,0)
                                wall_box(new_r,r,sill,top-.31,.055,color,0)
                                l,r=new_l,new_r
                            if retail:
                                display(l,r,sill,top-.31)
                                box((l+r)/2-.027,(l+r)/2+.027,sill,top-.31,-.08,metal,back=-.16)
                            else:sash(l,r,sill,top-.31,-.17)
                            box(l-.02,r+.02,sill-.085,sill,.11,trimcol,back=-.20)
                            if (a,b)==recovered_window_edge and recovery is not None:
                                windows=recovery["windows"]
                                windows.update(status="inferred",count=windows.get("count",0)+1,
                                               source="ordinary ground frontage joinery")
                                windows.pop("reason",None)
                if hanover and signs:
                    box(.025,length-.025,2.80,4.06,.20,(64,68,66),back=-.10)
                    box(.025,length-.025,4.06,4.15,.26,(148,140,123))
                for sign in signs:
                    u=along(sign);half=sign["w"]*.5
                    # Box backing ends just behind the sign face, which sits 23 cm from the wall.
                    if not (hanover or hotel or sign.get("headerMounted")):
                        backing=(208,208,200) if sign.get("mark") in ("Q487907","Q5310380") else trimcol
                        box(u-half-.035,u+half+.035,2.735,3.565,.215,backing,back=-.02)
                    if sign["kind"]=="bank" and sign["tenant"]=="Bank of America":
                        side=min(length-.64,u+half+.64)
                        if side>u+1:
                            box(side-.38,side+.38,.48,1.98,.20,metal)
                            box(side-.25,side+.25,1.18,1.56,.22,(91,123,138))
                            box(side-.15,side+.15,.87,.94,.25,(166,169,165))
                if hanover:
                    box(.01,length-.01,top-.18,top,.14,(106,103,95))
                if hotel and signs:
                    # Glazed canopies and steelwork follow street-level reference photos at 120 and 126 Water.
                    left=.05 if indigo else length*.53;right=length-.04
                    eave=4.39 if indigo else 3.63
                    steel=(85,51,64) if indigo else (123,133,134)
                    glass([(left,eave,.02),(left,eave,1.26),(right,eave,1.26),(right,eave,.02)])
                    box(left,right,eave-.08,eave+.035,1.28,steel,back=1.18)
                    for u in [left+.07+(right-left-.14)*j/4 for j in range(5)]:
                        box(u-.044,u+.044,eave-.09,eave+.035,1.27,steel,back=.01)
                    if not indigo:
                        box(.03,length*.54,2.68,3.65,.17,(182,179,167))
                        for u in (length*.53,length*.93):
                            box(u-.23,u+.23,.18,.79,.37,(150,147,129))
                    else:
                        for l,r in ((.12,length*.19),(length*.39,length*.27),(length*.39,length*.55),(length-.30,length*.90)):
                            panel([(l,.18,.19),(r,top,.19),(r+.29,top,.19),(l+.26,.18,.19)],steel)
                        for l,r in ((length*.04,length*.16),(length*.48,length*.66)):
                            box(l,r,2.90,eave-.10,.16,(152,150,143),back=.07)
                            for slat in range(12):
                                y=3.00+slat*.095
                                box(l+.075,r-.075,y,y+.047,.18,(69,70,67),back=.16)
                        for u in (length*.12,length*.55,length*.91):
                            box(u-.11,u+.11,2.48,2.66,.22,(210,181,139))
                        # The completed hotel has a projecting upper lounge and small glass balconies.
                        for level in range(5,25,3):
                            y=height*level/28
                            box(length*.71,length-.1,y,y+.13,.65,trimcol)
                            box(length*.71,length-.1,y+.13,y+.95,.61,(111,139,146),back=.56,material=23)
                        y=height*24/28
                        box(.08,length-.08,y,y+.30,1.10,trimcol)
                continue

            if landmark in ("citizens","square"):
                # Stone bank halls with tall openings. The 1908 bank has a chamfered,
                # columned entrance; the northwest bank has round-headed windows.
                citizens=landmark=="citizens"
                entry=citizens and nx<-.35 and nz>.32
                n=1 if entry else max(1,round(length/(5.1 if citizens else 4.3)))
                pitch=length/n
                top=height*(.81 if citizens else .65)
                box(.01,length-.01,.22,height,.035,color)
                box(.02,length-.02,.28,.87,.18,tuple(round(v*.86) for v in color))
                for j in range(n):
                    center=(j+.5)*pitch
                    half=min(pitch*.32,1.7)
                    bottom=.28 if entry else 1.15
                    if citizens:
                        sash(center-half,center+half,bottom,top-.18,.10)
                        box(center-half,center+half,top*.66,top*.66+.14,.15,metal)
                        if entry:
                            # The limestone portal surrounds a single pair of bronze doors.
                            box(center-half*.90,center+half*.90,.24,top*.62,.175,(172,167,150))
                            sash(center-half*.64,center+half*.64,.30,top*.53,.20)
                            box(center-half*.68,center+half*.68,top*.48,top*.54,.23,(75,69,56))
                            for side in (-1,1):
                                box(center+side*.16-.025,center+side*.16+.025,1.05,1.34,.27,(165,149,105))
                            box(center-half*.97,center+half*.97,top*.59,top*.63,.26,color)
                            # Round clock in the transom, separate from the door glazing.
                            y=top*.82;r=min(half*.51,top*.105)
                            for radius,col,depth in [(r,(71,63,48),.19),(r*.83,(187,184,153),.20)]:
                                panel([(center+radius*math.cos(-i*math.tau/24),y+radius*math.sin(-i*math.tau/24),depth) for i in range(24)],col)
                            box(center-.027,center+.027,y,y+r*.63,.22,metal)
                            box(center,center+r*.44,y-.025,y+.025,.22,metal)
                    else:
                        arch(center,half+.13,bottom-.06,top-half,.09,trim)
                        arch(center,half,bottom,top-half,.13,(51,65,66),23)
                        box(center-.036,center+.036,bottom,top-.06,.15,metal)
                        box(center-half,center+half,top-half-.06,top-half+.04,.15,metal)
                    if n>1 and j<n-1:column((j+1)*pitch,.88,top+.22,min(.39,pitch*.095))
                    if not citizens:
                        sash(center-half*.7,center+half*.7,height*.73,height*.86,.11)
                if entry or citizens:
                    for u in (.42,length-.42):column(u,.88,top+.22,.31)
                box(.02,length-.02,top+.17,top+.43,.25,color)
                box(.02,length-.02,height-.64,height-.30,.32,color)
                if citizens and not entry and length>5:
                    spacing=length/max(2,round(length/.46))
                    for baluster in range(int(round(length/spacing))):
                        u=(baluster+.5)*spacing
                        box(u-.095,u+.095,height-.32,height-.09,.16,trim)
                continue

            # A glazed ground floor belongs on an occupied street front. Rear
            # walls and party walls get their own surface modes in the baker.
            bays=max(1,round(length/bay_width));width=length/bays
            if landmark=="acnb":
                box(.02,length-.02,2.81,3.75,.16,(208,202,185))
                box(.03,length-.03,2.77,2.89,.68,(80,87,91))
            if landmark=="jeweler":
                n=max(1,round(length/3.8))
                for j in range(n):
                    u=(j+.5)*length/n;half=min(length/n*.35,1.35)
                    arch(u,half+.11,.54,2.90,.081,color)
                    arch(u,half,.59,2.90,.105,(62,78,76),23)
                    box(u-.034,u+.034,.59,2.88,.13,metal)
                continue
            if landmark in ("exchange","delmonico","tower"):
                stone=(156,136,117) if landmark=="delmonico" else (156,151,142)
                base=min(height*.34,7.6)
                box(.01,length-.01,.24,base,.065,stone)
                n=max(1,round(length/4.0))
                for j in range(n):
                    center=(j+.5)*length/n;half=min(1.3,length/n*.32)
                    if landmark=="delmonico":
                        if length<2:continue
                        arch(center,half,.38,base-1.85,.11,(64,66,60),23)
                    else:sash(center-half,center+half,.85,base-.76,.115)
                box(.01,length-.01,base-.22,base,.21,stone)
                continue
            if landmark=="inn":
                box(.01,length-.01,height-.29,height-.08,.16,(89,66,58))
            elif kind!=2 and length>5:
                box(.02,length-.02,height-.12,height,.10,trim)
            if length<3:continue
            center=(bays//2+.5)*width
            door=(49,55,51) if retail else (87,72,60)
            if landmark=="treasury":door=(79,66,48)
            box(center-.54,center+.54,.20,2.38,.055,door)
            if retail:
                sash(center-.41,center+.41,.47,2.23,.071)
                for j in range(bays):
                    if j==bays//2:continue
                    # Solid kickplate and narrow framing give the display bay a base.
                    box(j*width+.06,(j+1)*width-.06,.24,.49,.065,trim)
            else:
                for j in (0,1):box(center-.37+j*.40,center-.05+j*.40,.49,1.35,.069,trim)
            box(center+.33,center+.37,.93,1.16,.112,(152,135,100))


def porch_axis(poly):
    # Outward bisector of the two long street walls at Beaver and South William.
    nx,nz=.86,.5103
    coords=list(poly.exterior.coords)
    # Use the middle of the surveyed rounded nose, excluding the two side walls.
    tip=max(x*nx+z*nz for x,z in coords)
    arc=[(x,z) for x,z in coords[:-1] if x*nx+z*nz>tip-.55]
    side=sum(-nz*x+nx*z for x,z in arc)/len(arc)
    return (nx*(tip-1.45)-nz*side,nz*(tip-1.45)+nx*side,nx,nz)


def delmonico_porch(poly,solid,group,face):
    from shapely.geometry import Polygon
    cx,cz,nx,nz=porch_axis(poly)
    def point(u,d):return (cx-nz*u+nx*d,cz+nx*u+nz*d)
    def apron(radius):
        return Polygon([point(-radius,-.4),point(radius,-.4)]+[
            point(radius*math.cos(j*math.pi/20),radius*math.sin(j*math.pi/20)) for j in range(21)])
    stone=(146,113,90);cornice=(120,92,77)
    for i in range(3):
        solid("Entrance steps",apron(3.30-i*.19),.14,.24+i*.12,stone,0)
    solid("Entrance stonework",apron(3.15),4.20,4.72,stone,0,collision=False)
    solid("Entrance stonework",apron(3.23),4.69,4.83,cornice,0,collision=False)
    solid("Entrance stonework",apron(3.15).exterior.buffer(.075),5.38,5.50,cornice,0,collision=False)
    for j in range(19):
        angle=j*math.pi/18
        post=Point(point(3.07*math.cos(angle),3.07*math.sin(angle)))
        solid("Entrance balustrade",post.buffer(.10,quad_segs=2),4.82,5.39,stone,0,collision=False)
    for u,d in [(-2.65,.65),(-1.79,2.3),(1.79,2.3),(2.65,.65)]:
        post=Point(point(u,d))
        for r,lo,hi in ((.32,.44,.67),(.245,.66,3.93),(.31,3.92,4.08),(.38,4.07,4.23)):
            solid("Portico columns",post.buffer(r,quad_segs=4),lo,hi,stone,0,collision=lo<1)
    g=group("Architectural relief",(cx,cz),False)
    def panel(l,r,lo,hi,d,col,kind=0):
        # Wind front panels outward along the bisector of the corner.
        left,right=point(l,d),point(r,d)
        pts=[(left[0],lo,left[1]),(left[0],hi,left[1]),(right[0],hi,right[1]),(right[0],lo,right[1])]
        face(g,pts,[(0,lo),(0,hi),(r-l,hi),(r-l,lo)],col,kind,[0,1,2,0,2,3])
    panel(-1.35,1.35,.48,3.79,1.55,(132,112,89))
    panel(-1.05,1.05,.49,3.26,1.59,(57,67,63),23)
    panel(-.036,.036,.49,3.26,1.62,(50,47,40))
    panel(-1.05,1.05,2.66,2.75,1.62,(50,47,40))
    panel(-1.05,1.05,.49,.66,1.62,(152,128,79))

