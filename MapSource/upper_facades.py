"""Street-level mesh detail on upper floors. The original shell remains the physical envelope."""
import opening_clearance as clearance
from facade_records import PUNCHED_MASONRY_SURFACES
from wall_surfaces import wall_local_uv
import math


def punched_masonry_sash(material, construction, floors, span, shared, surveyed_wall="", historic=False, *, masonry_agreement=False):
    """Select compact wall openings for ordinary, evidence-backed masonry."""
    masonry = material in PUNCHED_MASONRY_SURFACES if material else masonry_agreement
    return (masonry and
            construction in ("shop","shop house","shops below flats","apartments","house","row house") and
            1<=floors<=4 and 3.2<=span<=13.5 and
            (historic or (shared and bool(surveyed_wall or masonry_agreement))))


def build(a,b,bottom,top,floors,bay,mode,color,period,group,face,profile="",roof_rise=0,storey_pitch=None,layout=None,punched=False,*,persistent_glass=False,wall_finish=None,upper_clearance=None):
    span=math.dist(a,b)
    if span<2.1 or top<=bottom or (storey_pitch is None and top-bottom<2.1):return 0
    dx,dz=(b[0]-a[0])/span,(b[1]-a[1])/span
    nx,nz=dz,-dx
    if any(k=="masonry course" for _,_,_,_,k in clearance.features((a,b))):return 0
    home=mode in (10,14,15,16)
    glass=mode==2
    masonry=mode in (1,3,14,15)
    # An office curtain wall has deep mullions and shallow slab bands.
    # Masonry openings sit behind the face of the piers and projecting sills.
    depth=.12 if glass else .22 if punched else .20 if home else .31 if masonry else .22
    pitch=(top/max(1,floors)) if floors else (3.05 if home else 3.65)
    rows=max(1,round((top-bottom)/max(2.45,pitch)))
    step=(top-bottom)/rows
    listed=profile in ("regent","quadrant")
    if listed:
        rows=4
        step=(top-bottom)/rows
    if storey_pitch is not None:
        step=storey_pitch
        # Keep heads and sills level around a corner. A lower wing can carry
        # the last row only if its entire opening clears the local roof.
        rows=max(0,math.floor((top-bottom)/step+(.09 if glass else .18)-.10/step+1e-8))
    if profile=="regent":
        # Blomfield's main Lower Regent elevation is eight bays across.
        # Short returns facing the Circus have a two-window rhythm.
        if span>30 and abs(nx)>.8:bay=span/8
        elif nz>.72 and span<13:bay=span/2
        else:bay=4.0
    columns=max(1,round(span/bay));width=span/columns
    piers=.085 if glass else .42 if home else .36 if masonry else .22
    half=width*(1-piers)*.5
    axes=layout["bays"] if layout else [dict(left=j*width,right=(j+1)*width,lights=1,solid=False) for j in range(columns)]
    openings=[]
    for axis in axes:
        if axis["solid"]:continue
        w=axis["right"]-axis["left"];mid=(axis["right"]+axis["left"])*.5
        lights=axis["lights"]
        clear=w*(1-piers) if lights==1 else w*.81
        for j in range(lights):
            u=mid-clear*.5+(j+.5)*clear/lights
            half_width=max(.13,clear/lights*.5-(.06 if lights>1 else 0))
            if punched:
                half_width=min(half_width,.56 if lights==1 else .43)
            openings.append((u,half_width))
    surface=64+mode
    trim=tuple(min(255,round(c*(1.035 if masonry else .80))) for c in color)
    reveals=tuple(round(c*(.73 if masonry else .67)) for c in color)
    frame=(67,70,66) if masonry else (64,72,74)
    g=group("Upper facade bays",((a[0]+b[0])*.5,(a[1]+b[1])*.5),False)
    field=(layout or {}).get("fieldFinish")
    tile={"pale ashlar":"cutstone","brown ashlar":"brownstoneashlar","sandstone":"brownstoneashlar","red brick":"pressedbrick"}.get(field)
    tile=tile or (wall_finish if isinstance(wall_finish,str) else None)
    finish_group=group("District finish "+tile,((a[0]+b[0])*.5,(a[1]+b[1])*.5),False) if tile else None
    field=((255,255,255),0) if tile else wall_finish
    def quad(points,tint,material=0,field_return=False):
        use_field=field is not None and (material==surface or field_return)
        uv=wall_local_uv(points,(a,b),depth) if use_field else [(u,y) for u,y,d in points]
        face(finish_group if tile and use_field else g,[(a[0]+dx*u+nx*d,y,a[1]+dz*u+nz*d) for u,y,d in points],
             uv,*(field if use_field else (tint,material)),[0,1,2,0,2,3])
    def wall(l,r,lo,hi,d,tint,material):
        quad([(l,lo,d),(l,hi,d),(r,hi,d),(r,lo,d)],tint,material)
    def course(l,r,y,h,d,tint):
        wall(l,r,y,y+h,d,tint,0)
        quad([(l,y+h,d),(l,y+h,depth),(r,y+h,depth),(r,y+h,d)],tint)
        quad([(l,y,depth),(l,y,d),(r,y,d),(r,y,depth)],reveals)
        quad([(l,y,depth),(l,y+h,depth),(l,y+h,d),(l,y,d)],reveals)
        quad([(r,y,d),(r,y+h,d),(r,y+h,depth),(r,y,depth)],reveals)
    # Street-facing bays reach the eaves. Glass and masonry share the same
    # tiled mesh, and the original shell supplies the distant LOD.
    detailed=rows
    placed=0
    for row in range(detailed):
        lo=bottom+row*step;hi=lo+step
        sill=lo+step*(.11 if glass else .23 if home else .19)
        head=hi-step*(.09 if glass else .18)
        hi=min(hi,top)
        if punched:
            height=min(1.88,step*.59)
            sill=lo+step*.52-height*.5
            head=min(hi-.16,sill+height)
            if head-sill<.90:
                wall(0,span,lo,hi,depth,color,surface)
                continue
        wall(0,span,lo,sill,depth,color,surface)
        wall(0,span,head,hi,depth,color,surface)
        start=0
        for j,(u,half) in enumerate(openings):
            l=u-half;r=u+half
            trim_pad=.065 if punched or (masonry and not glass) else 0.
            if punched and r-l<.54:continue
            clearance_top=head+.075 if punched else head
            minimum_width=.54+2*trim_pad if punched else .42
            # Only the complete bay and surround may clear a lower roof.
            if not clearance.window((a,b),l-trim_pad,r+trim_pad,sill-.095,clearance_top,
                                    upper_clearance=upper_clearance):
                fitted=clearance.free_span((a,b),l-trim_pad,r+trim_pad,sill-.095,clearance_top,
                                            minimum_width=minimum_width,upper_clearance=upper_clearance)
                if not fitted:continue
                l,r=fitted[0]+trim_pad,fitted[1]-trim_pad
                u=(l+r)*.5
            placed+=1
            wall(start,l,sill,head,depth,color,surface);start=r
            back=.025
            # Four reveals join a genuinely recessed pane to the front wall.
            quad([(l,sill,depth),(l,head,depth),(l,head,back),(l,sill,back)],reveals,field_return=True)
            quad([(r,sill,back),(r,head,back),(r,head,depth),(r,sill,depth)],reveals,field_return=True)
            quad([(l,sill,back),(l,sill,depth),(r,sill,depth),(r,sill,back)],trim,field_return=True)
            quad([(l,head,depth),(l,head,back),(r,head,back),(r,head,depth)],reveals,field_return=True)
            # Glazing reflects the district sky. Wood sash and metal transoms
            # sit at a different depth from both glass and surrounding masonry.
            seed=(round(a[0]*13)+round(a[1]*19)+j*37+row*61)%101
            tint=(83+seed//9,107+seed//7,117+seed//6) if glass else (58+seed//5,73+seed//6,78+seed//6)
            glass_mode=28 if seed<20 else 23
            if persistent_glass:
                pane=group("Planned window glazing",((a[0]+b[0])*.5,(a[1]+b[1])*.5),False)
                uv=[(l,sill),(l,head),(r,head),(r,sill)]
                face(pane,[(a[0]+dx*u+nx*back,y,a[1]+dz*u+nz*back) for u,y in uv],
                     uv,tint,glass_mode,[0,1,2,0,2,3])
            else:wall(l,r,sill,head,back,tint,glass_mode)
            if layout and home and seed%3==0:
                wall(l+.04,r-.04,head-(head-sill)*(.20+.22*(seed%5)/4),head-.025,back+.016,(169,156,132),0)
            if punched:
                light_trim=(194,190,174)
                for left,right,low,high in ((l,l+.054,sill,head),(r-.054,r,sill,head),
                                             (l,r,sill,sill+.048),(l,r,head-.048,head)):
                    wall(left,right,low,high,back+.048,light_trim,0)
                rail=sill+(head-sill)*.48
                wall(l+.051,r-.051,rail,rail+.046,back+.061,light_trim,0)
                course(l-.055,r+.055,sill-.085,.085,depth+.065,light_trim)
                course(l-.045,r+.045,head+.010,.060,depth+.018,trim)
            else:
                if home or width>2.8:
                    wall(u-.027,u+.027,sill,head,back+.036,frame,0)
                if home or not glass and width>2.6:
                    rail=sill+(head-sill)*(.51 if home else .73)
                    wall(l,r,rail,rail+.056,back+.041,frame,0)
                if masonry and not glass:
                    if row<4 or period:course(l-.065,r+.065,sill-.095,.095,depth+.11,trim)
            if listed and row==0:
                for band in range(1,6):
                    y=lo+band*step/6
                    course(max(0,l-width*.15),l,y,.085,depth+.07,trim)
            if profile=="regent" and columns>=3 and j in (0,columns-1) and row==2:
                course(l-.16,r+.16,sill-.14,.15,depth+.53,trim)
                wall(l-.12,r+.12,sill+.61,sill+.66,depth+.46,frame,0)
                for k in range(8):
                    u=l+(r-l)*k/7
                    wall(u-.022,u+.022,sill,sill+.63,depth+.46,frame,0)
        wall(start,span,sill,head,depth,color,surface)
        if (period and masonry and (row==0 or row==rows-1)) or glass:
            course(0,span,hi-.13,.13,depth+(.17 if masonry else .075),trim)
    # Seal the returns at exposed corners and the cut-off below distant floors.
    end=min(top,bottom+detailed*step)
    if end<top-.0001:
        wall(0,span,end,top,depth,color,surface)
        end=top
    for u in (0,span):
        p=[(u,bottom,.005),(u,end,.005),(u,end,depth),(u,bottom,depth)]
        quad(p if u==0 else p[::-1],reveals,field_return=True)
    quad([(0,end,depth),(0,end,.005),(span,end,.005),(span,end,depth)],trim,field_return=True)
    if period and not glass:
        course(0,span,top-.32,.18,depth+.14,trim)
        course(0,span,top-.14,.14,depth+.26,trim)
    if listed and roof_rise>1.6:
        # The listed slate mansards have a row of dormers. Each box has a
        # glazed face, two cheeks and a pitched hood entering the roof slope.
        for j in range(columns):
            u=(j+.5)*width
            h=min(1.55,roof_rise*.45);w=min(.75,width*.31)
            lo=top+.18;hi=lo+h;peak=hi+.28;d=-.13;rear=-max(1.3,roof_rise*.49)
            wall(u-w,u+w,lo,hi,d,trim,0)
            wall(u-w+.12,u+w-.12,lo+.13,hi-.12,d+.018,(66,82,89),23)
            wall(u-.027,u+.027,lo+.13,hi-.12,d+.035,frame,0)
            for sign in (-1,1):
                end=u+w*sign
                side=[(end,lo,d),(end,hi,d),(end,hi,rear),(end,lo,rear)]
                quad(side[::-1] if sign<0 else side,reveals)
                hood=[(end,hi,d+.07),(u,peak,d+.07),(u,peak,rear),(end,hi,rear)]
                quad(hood[::-1] if sign<0 else hood,(86,90,94))
            quad([(u-w,hi,d+.07),(u,peak,d+.07),(u+w,hi,d+.07),(u,hi,d+.07)],trim)
    return placed

