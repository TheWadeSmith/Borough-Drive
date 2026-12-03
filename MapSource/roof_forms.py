"""Construct the tagged roof as planar facets clipped to its footprint, including courtyards."""
import math

import shapely
from shapely.geometry import LineString, Polygon
from shapely.geometry.polygon import orient

from wall_surfaces import BRICK_LAYERS, wall_uv

SHAPES={"gabled","hipped","half-hipped","side_hipped","pyramidal","cone","dome","skillion","round","mansard","gambrel","saltbox"}
COLORS={"slate":(74,80,85),"roof_tiles":(148,91,67),"tile":(148,91,67),"copper":(101,136,120),
        "metal":(116,124,128),"zinc":(133,140,144),"thatch":(143,124,80),"red":(149,85,66),
        "grey":(105,109,110),"gray":(105,109,110),"brown":(110,89,73),"black":(66,69,71),
        "green":(86,106,88),"white":(213,211,199),"gold":(183,151,76),
        "darkgrey":(75,77,78),"lightgrey":(163,164,159),"silver":(161,167,171),"felt":(77,80,79)}


# Vertex material codes consumed by Borough/Streetscape. Code 27 is also used in older house meshes.
SHINGLE, MEMBRANE, METAL, TILE, CONCRETE, SHAKE, THATCH, GLASS = (27,120,121,122,123,124,125,126)
FINISHES = {
    SHINGLE: {"slate","shingle","shingles","asphalt_shingles","fibre_cement"},
    MEMBRANE: {"felt","tar_paper","bitumen","asphalt","membrane","rubber","epdm","gravel"},
    METAL: {"metal","sheet_metal","corrugated_metal","metal_sheet","metal_sheets","zinc","copper","tin","steel","aluminium","aluminum","lead"},
    TILE: {"roof_tiles","tile","tiles","clay","clay_tiles","terracotta","pantiles","concrete_tiles"},
    CONCRETE: {"concrete","cement","stone"}, SHAKE: {"wood","wood_shingles","wooden_shingles","shake"},
    THATCH: {"thatch","reed","straw"}, GLASS: {"glass","glass_panels"}, 6: {"grass","vegetation","green_roof"}
}
FINISH_TONES = {SHINGLE:(85,88,89),MEMBRANE:(89,90,88),METAL:(127,135,137),TILE:(151,94,71),
                CONCRETE:(153,150,141),SHAKE:(126,112,94),THATCH:(146,130,91),GLASS:(116,141,147),6:(95,122,79)}

def documented_rise(tags,number):
    """Roof height is a rise above the eaves, not height above the ground."""
    if tags.get("roof:shape")=="flat":return 0.
    return max(0.,number(tags.get("roof:height"),number(tags.get("roof:levels"),0)*2.65))

def level_based_top(tags,number,pitch=3.45):
    """OSM building:levels excludes any attic storeys in roof:levels."""
    rise=documented_rise(tags,number)
    recorded_eave=number(tags.get("roof:min_height"),0)
    if recorded_eave>0 and rise>0:return recorded_eave+rise
    eave=number(tags.get("building:levels"),0)*pitch
    if eave<=0:return 0.
    if not rise and tags.get("roof:shape") in SHAPES:
        # Invert the standard eave deduction so an inferred pitch still leaves
        # the full estimated above-ground floors below it.
        rise=min(3.2,eave*.23/.77)
    return eave+rise

def roof_finish(tags,pitched=False):
    material=tags.get("roof:material","").strip().lower().replace(" ","_")
    for code,names in FINISHES.items():
        if material in names:return code
    use=tags.get("building","")
    wall=tags.get("building:material","")
    if use in ("greenhouse","conservatory") and wall not in ("brick","stone"):return GLASS
    if use in ("industrial","warehouse","hangar","barn","farm_auxiliary") or wall in ("metal","steel","corrugated_metal"):return METAL
    if pitched:return SHINGLE
    return CONCRETE if wall in ("concrete","reinforced_concrete") else MEMBRANE

def roof_color(tags,default):
    pigment=tags.get("roof:colour","").lower().lstrip("#")
    if len(pigment)==6:
        try:return tuple(bytes.fromhex(pigment))
        except ValueError:pass
    return COLORS.get(pigment,COLORS.get(tags.get("roof:material",""),default))


def bearing(value):
    compass=("N","NNE","NE","ENE","E","ESE","SE","SSE","S","SSW","SW","WSW","W","WNW","NW","NNW")
    try:return math.radians(float(value))
    except (TypeError,ValueError):
        return math.radians(compass.index(value)*22.5) if value in compass else None


def build(poly,eave,top,tags,group,face,wall=None,wall_mode=0,wall_layer=None,*,metric_wall=False):
    form=tags.get("roof:shape")
    if form not in SHAPES or top-eave<.1 or poly.area<.1:return False
    poly=orient(poly,1)
    finish=roof_finish(tags,pitched=True)
    col=roof_color(tags,FINISH_TONES[finish])
    g=group("Shaped roofs",poly.centroid.coords[0],True)
    gables=group(wall_layer,poly.centroid.coords[0],True) if wall_layer else g
    delta=top-eave
    def panels(geometry,height):
        for patch in shapely.get_parts(geometry):
            if patch.geom_type!="Polygon" or patch.area<1e-5:continue
            for tri in shapely.constrained_delaunay_triangles(patch).geoms:
                coords=list(orient(tri,-1).exterior.coords)[:3]
                face(g,[(x,eave+delta*height(x,z),z) for x,z in coords],coords,col,finish,[0,1,2])

    rect=list(poly.minimum_rotated_rectangle.exterior.coords)
    a,b=max(zip(rect,rect[1:]),key=lambda edge:math.dist(*edge))
    length=math.dist(a,b)
    rx,rz=(b[0]-a[0])/length,(b[1]-a[1])/length
    if tags.get("roof:orientation")=="across":rx,rz=-rz,rx
    direction=bearing(tags.get("roof:direction"))
    if direction is not None:rx,rz=math.cos(direction),-math.sin(direction)
    nx,nz=-rz,rx
    def axes(x,z):return (x*rx+z*rz,x*nx+z*nz)
    projected=[axes(*p) for p in poly.exterior.coords]
    u0,v0=map(min,zip(*projected));u1,v1=map(max,zip(*projected))
    # The clipping facets extend ever so slightly beyond the boundary.
    u0-=.001;v0-=.001;u1+=.001;v1+=.001
    length,width=u1-u0,v1-v0
    if min(length,width)<.1:return False
    def world(u,v):return (rx*u+nx*v,rz*u+nz*v)
    shell_edges=[(a,b,LineString([a,b])) for ring in (poly.exterior,*poly.interiors)
                 for a,b in zip(ring.coords,list(ring.coords)[1:])]
    def facet(vertices):
        a,b,c=vertices[:3]
        den=(b[0]-a[0])*(c[1]-a[1])-(b[1]-a[1])*(c[0]-a[0])
        if abs(den)<1e-7:return
        gu=((b[2]-a[2])*(c[1]-a[1])-(c[2]-a[2])*(b[1]-a[1]))/den
        gv=((b[0]-a[0])*(c[2]-a[2])-(c[0]-a[0])*(b[2]-a[2]))/den
        def height(x,z):
            u,v=axes(x,z)
            return max(0,min(1,a[2]+gu*(u-a[0])+gv*(v-a[1])))
        shape=Polygon([world(u,v) for u,v,h in vertices])
        panels(poly.intersection(shape),height)
        # Join raised ends and clipped-in wings to the top of the vertical shell.
        for a_edge,b_edge,shell_edge in shell_edges:
            span=shell_edge.length
            if span<.001:continue
            dx,dz=(b_edge[0]-a_edge[0])/span,(b_edge[1]-a_edge[1])/span
            for line in shapely.get_parts(shell_edge.intersection(shape)):
                if line.geom_type!="LineString":continue
                for a0,b0 in zip(line.coords,list(line.coords)[1:]):
                    h0,h1=height(*a0),height(*b0)
                    if max(h0,h1)<.001:continue
                    pts=[(a0[0],eave,a0[1]),(a0[0],eave+delta*h0,a0[1]),(b0[0],eave+delta*h1,b0[1]),(b0[0],eave,b0[1])]
                    # Keep one origin and direction across all facets on a shell edge.
                    u0=(a0[0]-a_edge[0])*dx+(a0[1]-a_edge[1])*dz
                    u1=(b0[0]-a_edge[0])*dx+(b0[1]-a_edge[1])*dz
                    v=eave if wall_layer else 0
                    uv=(wall_uv(pts,(a_edge,b_edge)) if metric_wall or wall_layer in BRICK_LAYERS
                        else [(u0,v),(u0,v+h0*delta),(u1,v+h1*delta),(u1,v)])
                    color=(255,255,255) if wall_layer in BRICK_LAYERS else (wall or col)
                    face(gables,pts,uv,color,0 if wall_layer else wall_mode,[0,1,2,0,2,3])
    if form in ("mansard","cone","dome","pyramidal"):
        if form!="mansard" and poly.equals(poly.convex_hull):
            center=poly.centroid
            def vertex(p,r,h):return (center.x+(p[0]-center.x)*r,eave+delta*h,center.y+(p[1]-center.y)*r)
            steps=8 if form=="dome" else 1
            ring=list(poly.exterior.coords)
            for i in range(steps):
                alpha=i/steps*math.pi*.5;beta=(i+1)/steps*math.pi*.5
                for a,b in zip(ring,ring[1:]):
                    verts=[vertex(b,math.cos(alpha),math.sin(alpha)),vertex(a,math.cos(alpha),math.sin(alpha)),
                           vertex(a,math.cos(beta),math.sin(beta))]
                    if i+1<steps:verts.append(vertex(b,math.cos(beta),math.sin(beta)))
                    face(g,verts,[(x,z) for x,y,z in verts],col,finish,[0,1,2] if len(verts)==3 else [0,1,2,0,2,3])
            return True
        inset=min(width,length)*.48
        if form=="mansard":inset=min(inset*.62,max(1,delta*.49))
        last=poly
        steps=([(.83,.85),(1,1)] if form=="mansard" else
               [(j/8,math.sqrt(1-(1-j/8)**2)) for j in range(1,9)] if form=="dome" else [(1,1)])
        previous=0.
        for fraction,h in steps:
            current=poly.buffer(-inset*fraction,join_style=2)
            band=last.difference(current)
            def level(x,z,outer=last.boundary,lower=previous,upper=h):
                d=outer.distance(shapely.Point(x,z))
                if d<.00005:return lower
                return upper
            if current.is_empty:
                for island in shapely.get_parts(last):
                    if island.geom_type!="Polygon":continue
                    # Keep a summit on narrow footprint wings even when the offset collapses.
                    inner=island.buffer(-min(inset*fraction,inset*.15),join_style=2)
                    if not inner.is_empty:
                        panels(island.difference(inner),level)
                        panels(inner,lambda x,z:h)
                    else:panels(island,lambda x,z:previous)
                return True
            panels(band,level)
            last=current;previous=h
        panels(last,lambda x,z:1.)
        return True
    if form in ("hipped","half-hipped","side_hipped"):
        tuck=min(length*.499,width*.5)*(.55 if form!="hipped" else 1)
        a,b,c,d=(u0,v0,0),(u1,v0,0),(u1,v1,0),(u0,v1,0)
        m=(v0+v1)*.5
        left,right=(u0+tuck,m,1),(u1-tuck,m,1)
        for plane in ((a,b,right,left),(b,c,right),(c,d,left,right),(d,a,left)):facet(plane)
    else:
        profile={"skillion":[(0,1),(1,0)],"saltbox":[(0,0),(.34,1),(1,0)],
                 "round":[(j/10,math.sin(math.pi*j/10)) for j in range(11)],
                 "gambrel":[(0,0),(.20,.69),(.5,1),(.80,.69),(1,0)]}.get(form,[(0,0),(.5,1),(1,0)])
        for (left,h0),(right,h1) in zip(profile,profile[1:]):
            l,r=v0+width*left,v0+width*right
            facet([(u0,l,h0),(u1,l,h0),(u1,r,h1),(u0,r,h1)])
    return True
