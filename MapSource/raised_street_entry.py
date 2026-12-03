"""Photo-registered raised entries fitted inside an existing street-wall recess."""
import math

from shapely.geometry import Polygon

import opening_clearance as clearance
from residential_assets import rounded_grip
from street_carpentry import Elevation
from wall_surfaces import wall_local_uv


OUTER_WALL = .060
RECESS = -.345
BRICK = "commonbrick"
IRON = "worniron"
GLASS = ((59, 77, 81), 23)


def build(edge, eave, datum, spec, ground, walk, blocked, group, face, entry_footprints, nav_solids):
    kit = Elevation(edge, group, face)
    axis = spec["axis"] * kit.span
    radius = spec["openingM"] / 2
    left, right = axis-radius, axis+radius
    half = radius + .025
    count, rise, tread = spec["risers"]
    landing = spec["landingM"]
    run = landing+(count-1)*tread
    exterior = .025
    bypass = 1.20

    def at(u, d):
        x,z = kit.a
        return (x+kit.dx*u+kit.dz*d, z+kit.dz*u-kit.dx*d)

    def outline(start, end):
        return Polygon([at(axis+u,d) for u,d in ((-half,start),(half,start),(half,end),(-half,end))])

    pad = outline(exterior, run)
    corridor = outline(exterior,run+bypass)
    if left<.34 or right>kit.span-.34 or blocked(corridor):
        return None
    # Use the actual rendered walk and survey together. Bridge only digitizing seams.
    local_walk = walk.intersection(corridor.envelope.buffer(.11))
    if not local_walk.buffer(.016).buffer(-.016).covers(corridor):
        return None

    def grades(d):
        return [ground(*at(axis+u,d))+.120 for u in (-half,0,half)]

    toe = grades(run+.045)
    approach = toe + grades(run+bypass*.5) + grades(run+bypass)
    if max(toe)-min(toe)>.085 or max(approach)-min(approach)>.15:
        return None
    sill = toe[1]+count*rise
    spring = sill+spec["springM"]
    crown = spring+radius
    cap = crown+.18
    cut_left,cut_right = left-.18,right+.18
    # The stock shell already has a 0.36 m lower recess. Stay within its soffit.
    if (cap-datum>min(eave-.18,3.68)-.028 or
            clearance.opening_conflict(edge,cut_left,cut_right,sill-datum-.015,cap-datum)):
        return None
    treads=[]
    start=RECESS
    for i in range(count):
        stop=landing+i*tread
        top=sill-i*rise
        sampled=[y for depth in (max(exterior,start),(max(exterior,start)+stop)/2,stop) for y in grades(depth)]
        if max(sampled)>top-.04:
            return None
        treads.append((start,stop,top,min(sampled)-.19))
        start=stop
    clearance.reserve(edge,"sourced raised entrance",cut_left,cut_right,sill-datum-.015,cap-datum)
    nav_solids.append(pad)
    entry_footprints.append(pad)

    is_stone=spec["kind"]=="stone portal"
    stair_finish=((165,159,145),0) if is_stone else "commonbrick"
    kit.detail_layer="Sourced entrance treads"
    kit.collision=True
    kit.closed_blocks=True
    for near,far,y,bottom in treads:
        kit.block(axis-half,axis+half,bottom,y,near,far,stair_finish)
    kit.detail_layer="Sourced entrance joinery"
    kit.collision=False

    # Replace only the clipped lower masonry box. Match the stock field phase and
    # leave the original shell behind this shallow, physically closed recess.
    bottom=min(grades(exterior))-.16
    def field(points):
        uv=wall_local_uv([(u,h-datum,d) for u,h,d in points],edge)
        kit.surface(points,BRICK,uv)
    def face_rect(l,r,lo,hi,d=OUTER_WALL):
        field([(l,lo,d),(l,hi,d),(r,hi,d),(r,lo,d)])
    face_rect(cut_left,left+.004,bottom,cap+.012)
    face_rect(right-.004,cut_right,bottom,cap+.012)
    face_rect(left,right,bottom,sill)
    angles=[math.pi*(1-i/16) for i in range(17)]
    inner=[(axis+radius*math.cos(a),spring+radius*math.sin(a)) for a in angles]
    rim=[(axis+(radius+.135)*math.cos(a),spring+(radius+.135)*math.sin(a)) for a in angles]
    for (l,lo),(r,hi),outer_a,outer_b in zip(inner,inner[1:],rim,rim[1:]):
        field([(l,lo,OUTER_WALL),(l,cap+.01,OUTER_WALL),(r,cap+.01,OUTER_WALL),(r,hi,OUTER_WALL)])
        kit.surface([(l,lo,.133),(*outer_a,.133),(*outer_b,.133),(r,hi,.133)],
                    "commonbrick")
        kit.surface([(r,hi,.133),(r,hi,-.267),(l,lo,-.267),(l,lo,.133)],
                    ((105,82,68),0))
    for u,side in ((left,1),(right,-1)):
        a,b=sorted((u,u-side*.122))
        kit.block(a,b,sill,spring-.005,OUTER_WALL,.134,"commonbrick")
        points=[(u,sill,-.267),(u,spring,-.267),(u,spring,.134),(u,sill,.134)]
        kit.surface(points if side<0 else points[::-1],((112,88,73),0))

    if is_stone:
        kit.block(axis-.105,axis+.105,crown-.04,crown+.125,.126,.181,"cutstone")
        for l,r in ((left-.17,left-.005),(right+.005,right+.17)):
            kit.block(l,r,spring-.36,spring-.24,OUTER_WALL,.165,"cutstone")
    timber = ((57,52,43),0) if is_stone else ((191,180,152),0)
    bead = ((113,101,77),0) if is_stone else ((158,147,121),0)
    back=-.287
    leaf_half=spec["leafM"]*.5
    leaf_top=sill+spec["leafHeadM"]
    # An opaque backing behind the joinery closes the visual recess.
    kit.block(left,right,sill,crown,RECESS,back,((56,47,42),0))
    kit.block(axis-leaf_half,axis+leaf_half,sill,leaf_top,back,-.226,timber)
    for l,r in ((axis-leaf_half+.064,axis-.029),(axis+.029,axis+leaf_half-.064)):
        kit.block(l,r,sill+.10,sill+.73,-.226,-.210,bead)
        kit.block(l+.026,r-.026,sill+.126,sill+.704,-.210,-.196,timber)
        kit.block(l,r,sill+.86,leaf_top-.12,-.226,-.210,GLASS if is_stone else bead)
        if not is_stone:
            kit.block(l+.022,r-.022,sill+.885,leaf_top-.145,-.210,-.195,timber)
    for offset in (-.052,.052):
        kit.block(axis+offset-.012,axis+offset+.012,sill+.86,sill+1.02,-.226,-.174,IRON)
    if spec["fanlight"]:
        fan_radius = leaf_half
        for a,b in zip(angles,angles[1:]):
            l,r=axis+fan_radius*math.cos(a),axis+fan_radius*math.cos(b)
            va,vb=leaf_top+(fan_radius*.74)*math.sin(a),leaf_top+(fan_radius*.74)*math.sin(b)
            kit.surface([(axis,leaf_top,-.213),(l,va,-.213),(r,vb,-.213)],GLASS)
        kit.block(axis-leaf_half-.03,axis+leaf_half+.03,leaf_top-.025,leaf_top+.028,-.23,-.183,timber)

    for side in (-1,1):
        u=axis+side*(half-.095)
        far=run-.085
        for depth,floor in ((.16,sill),(landing-.055,sill),(far,treads[-1][2])):
            kit.block(u-.018,u+.018,floor,floor+.85,depth-.018,depth+.018,IRON)
        rounded_grip(kit,u-.028,u+.028,(sill+.81,sill+.87),(sill+.81,sill+.87),.16,landing-.055)
        lower=treads[-1][2]
        rounded_grip(kit,u-.028,u+.028,(sill+.81,sill+.87),(lower+.81,lower+.87),landing-.055,far)

    plaque=dict(edge=edge,alongM=axis,depthM=-.209,widthM=.31,heightM=.14,worldY=leaf_top+.095)
    if is_stone:
        board_axis,board_y=right+1.23,sill+.92
        board_width,board_height=2.03,.19
        # The adjacent stock pier is 80 mm out from the wall reference.
        # Embed the mount into both brick planes and keep the print ahead of it.
        kit.detail_layer="Sourced entrance sign mount"
        kit.closed_blocks=True
        kit.block(board_axis-board_width*.5,board_axis+board_width*.5,
                  board_y-board_height*.5,board_y+board_height*.5,.050,.092,((155,151,138),0))
        plaque["extra"] = dict(alongM=board_axis,depthM=.096,widthM=board_width,heightM=board_height,
                               worldY=board_y,text="YMCA AUSHERMAN ARTS CENTER")
    else:
        # The old photograph shows the trim and leaf but no legible number mount.
        plaque.update(alongM=left-.36,depthM=.101,worldY=sill+1.42)

    return dict(axisM=round(axis,3),widthM=spec["openingM"],sillY=round(sill,3),
                centerXZ=at(axis,0),landingM=landing,runM=round(run,3),
                treadM=tread,riseM=rise,risers=count,clearSidewalkM=bypass,
                panelDepthM=-.196,source=spec["source"],
                treads=[(near,far,y) for near,far,y,_ in treads],
                publicApproachXZ=at(axis,run+.72),landedXZ=at(axis,.27)), (
                    cut_left,cut_right,.10,cap-datum), plaque
