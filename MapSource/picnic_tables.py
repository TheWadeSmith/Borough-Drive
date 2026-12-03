"""Metric park picnic tables. Geometry stays in the street-furniture owner batches."""
import math

from shapely import get_coordinates
from shapely.geometry import LineString, Point, Polygon
from shapely.ops import nearest_points
from shapely.strtree import STRtree

TIMBER_MODE = 117  # Streetscape's metre UVs sample one board of the existing wood atlas.
TIMBER = ((151, 124, 90), TIMBER_MODE)
PAINTED = ((104, 118, 101), TIMBER_MODE)
STEEL = ((82, 93, 88), 17)
CONCRETE = ((156, 149, 137), 118)
FIXING = ((91, 96, 91), 17)


def finish(tags):
    name = tags.get("material", "").lower().replace(" ", "_")
    if name in ("concrete", "precast_concrete", "reinforced_concrete"):
        return "precast concrete", CONCRETE, CONCRETE
    if name in ("metal", "iron", "steel", "stainless_steel", "aluminium", "aluminum"):
        return "painted metal", STEEL, STEEL
    if name == "painted_wood":
        return "painted timber", PAINTED, PAINTED
    return "timber", TIMBER, TIMBER


def public_site(tags):
    table_keys = ("picnic_table", "picnic_tables", "table", "tables")
    return (tags.get("tourism") == "picnic_site"
            and tags.get("access") in (None, "", "yes", "public", "permissive", "designated")
            and tags.get("location") != "underground" and tags.get("indoor") != "yes"
            and tags.get("level", "0") in ("0", "")
            and all(tags.get(key) not in ("no", "0") for key in table_keys))


def on_plan(center, heading, x, z):
    nx, nz = heading
    return center.x+nz*x+nx*z, center.y-nx*x+nz*z


def footprint(center, heading, accessible=False):
    left = -1.23 if accessible else -.915
    return Polygon([on_plan(center, heading, x, z)
                    for x,z in ((left,-.786),(.915,-.786),(.915,.786),(left,.786))])


def accessible_end(center, heading):
    """Keep the clear floor space at the cantilevered approach end."""
    return Polygon([on_plan(center, heading, x, z)
                    for x,z in ((-2.05,-.46),(-.74,-.46),(-.74,.46),(-2.05,.46))])


def ground_fit(outline, ground):
    points = get_coordinates(ground.patches(outline))
    if not len(points):
        return False
    heights = [ground.height(x, z) for x,z in points]
    return max(heights)-min(heights) <= .18


def infer_pose(site, grills, play, paths, ground, clear):
    """Complete one usable seating pose near mapped grills and a real path."""
    usable = site.intersection(play.buffer(-2))
    if usable.is_empty or paths.is_empty:
        return None
    nearby_paths = paths.intersection(site.buffer(8))
    if nearby_paths.is_empty:
        return None
    grill_keepouts = STRtree([g.buffer(1.10) for g in grills])
    center = usable.representative_point()
    usable_grills = sorted((g for g in grills if usable.covers(g)), key=center.distance)
    for grill in usable_grills[:16]:
        nearest = nearest_points(grill, nearby_paths)[1]
        x,z = nearest.x-grill.x, nearest.y-grill.y
        length = math.hypot(x,z)
        if not .15 <= length <= 12:
            continue
        nx,nz = x/length,z/length
        for side,away in ((2.9,1.1),(-2.9,1.1),(3.8,0),(-3.8,0),(2.9,2.1),(-2.9,2.1)):
            x,z = on_plan(grill,(nx,nz),side,-away)
            at = Point(x,z)
            heading = nx,nz
            outline = footprint(at,heading).buffer(.10)
            if (not usable.covers(outline) or not clear(outline) or not ground_fit(outline,ground)
                    or outline.intersects(nearby_paths) or len(grill_keepouts.query(outline,predicate="intersects"))):
                continue
            for end in (-1.65,1.65):
                approach = Point(on_plan(at,heading,end,0))
                join = nearest_points(approach,nearby_paths)[1]
                route = LineString([approach,join]).buffer(.60,cap_style="flat")
                if (.60 <= approach.distance(join) <= 8 and usable.buffer(.08).covers(route.difference(nearby_paths))
                        and not outline.intersects(route) and clear(route)
                        and not len(grill_keepouts.query(route,predicate="intersects"))):
                    return at,heading
    return None


def _dot(a,b):
    return sum(x*y for x,y in zip(a,b))


def _cross(a,b):
    x,y,z=a
    u,v,w=b
    return y*w-z*v,z*u-x*w,x*v-y*u


def _unit(v):
    length=math.sqrt(_dot(v,v))
    return tuple(x/length for x in v),length


def _member(face,start,end,width,depth,reference,material,phase=0.,bevel=0.,solid=True):
    """Closed square or chamfered member. U runs along the piece, in metres."""
    axis,length=_unit(tuple(b-a for a,b in zip(start,end)))
    across,_=_unit(_cross(reference,axis))
    up=_cross(axis,across)
    w,h=width*.5,depth*.5
    if bevel:
        c=min(bevel,w*.45,h*.45)
        profile=[(-w+c,-h),(w-c,-h),(w,-h+c),(w,h-c),(w-c,h),(-w+c,h),(-w,h-c),(-w,-h+c)]
    else:
        profile=[(-w,-h),(w,-h),(w,h),(-w,h)]

    def ring(center):
        return [tuple(p+v*q+s*r for p,q,r in zip(center,across,up)) for v,s in profile]

    lo,hi=ring(start),ring(end)
    color,mode=material
    end_color=tuple(round(v*.88) for v in color) if mode==TIMBER_MODE else color
    end_mode=0 if mode==TIMBER_MODE else mode
    face(lo,end_color,tuple(-v for v in axis),solid,end_mode,source_uv=profile)
    face(hi,end_color,axis,solid,end_mode,source_uv=profile)
    for i,a in enumerate(profile):
        j=(i+1)%len(profile)
        b=profile[j]
        edge=math.dist(a,b)*.5
        normal=tuple((b[1]-a[1])*u-(b[0]-a[0])*v for u,v in zip(across,up))
        uv=[(phase,-edge),(phase,edge),(phase+length,edge),(phase+length,-edge)]
        face([lo[i],lo[j],hi[j],hi[i]],color,normal,solid,mode,source_uv=uv)


def emit(face, material, top, frame, accessible, foot):
    """Emit level boards, solid seating and the open frame at the final pose."""
    left=-1.23 if accessible else -.915
    concrete=material=="precast concrete"
    metal=material=="painted metal"
    wood=top[1]==TIMBER_MODE

    def beam(start,end,width,depth,finish,phase=0.,bevel=0.,side=(0,1,0),solid=True):
        _member(face,start,end,width,depth,side,finish,phase,bevel,solid)

    if concrete:
        beam((left,.852,0),(.915,.852,0),.735,.116,top,bevel=.018)
        for side in (-1,1):
            z=side*.615
            beam((-.915,.528,z),(.915,.528,z),.315,.095,top,bevel=.014)
            for x in (-.59,.59):
                beam((x,.435,z),(x,foot(x,z),z),.21,.17,frame,bevel=.012,side=(1,0,0))
        for x in (-.59,.59):
            beam((x,.796,0),(x,foot(x,0),0),.47,.19,frame,bevel=.016,side=(1,0,0))
        return

    thickness=.038 if metal else .058
    for index in range(5):
        z=(index-2)*.147
        color=tuple(c+(1,-4,5,-2,2)[index] for c in top[0]) if wood else top[0]
        beam((left,.91-thickness*.5,z),(.915,.91-thickness*.5,z),.136,thickness,
             (color,top[1]),index*.271,.004)
    for side in (-1,1):
        for index in (-1,1):
            z=side*.623+index*.079
            beam((-.915,.56-thickness*.5,z),(.915,.56-thickness*.5,z),.149,
                 thickness,top,(side+2)*.26+index*.09,.004)
    for x in (-.58,.58):
        # Two A frames with separate cross-bearers at seat and table height.
        beam((x,.466,-.76),(x,.466,.76),.105,.092,frame,.17,.005,(1,0,0))
        beam((x,.807,-.355),(x,.807,.355),.101,.095,frame,.24,.005,(1,0,0))
        for side in (-1,1):
            toe=side*.585
            beam((x,foot(x,toe),toe),(x,.797,side*.245),.105,.090,
                 frame,.13,.004,(1,0,0))
            x_inner=x-math.copysign(.052,x)
            beam((x_inner,.575,side*.38),(x_inner,.79,side*.19),.048,.038,
                 frame,.12,.003,(1,0,0))
            # Small fastener heads on the outside of the rail.
            x_outer=x+math.copysign(.052,x)
            x_tip=x+math.copysign(.061,x)
            beam((x_outer,.477,side*.397),(x_tip,.477,side*.397),.024,.022,
                 FIXING,bevel=.004,solid=False)
    # Longitudinal diagonal stiffeners attach to the end frames without closing the knee space.
    for side in (-1,1):
        beam((side*.565,.46,0),(side*.13,.796,0),.069,.065,frame,.32,.004,(0,0,1))
