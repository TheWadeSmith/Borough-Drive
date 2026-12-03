"""Footprint-driven commercial shells, with registered local studies where available."""
import math
from collections import defaultdict
from shapely.geometry import LineString, Point, Polygon
from shapely.geometry.polygon import orient
from street_carpentry import Elevation, shop
from retail_exteriors import LOCAL, identity
import opening_clearance as clearance

# Dominant roof tones generalize Maryland iMAP three-inch orthophotography.
# Wall finishes and spacing are modeling estimates from the street references.
# Roof heights remain on the current generator's measured or estimated datum.
SITES = {
    "157797266": ("way/157797266", (68,77,86), (175,169,155), (148,143,132), 19., 11.),
    "165189420": ("way/165189420", (214,213,208), (191,181,166), (154,146,133), 14., 9.),
    "160423032": ("way/160423032", (150,149,148), (185,162,139), "commonbrick", 18., 7.),
    "239526916": ("node/5178480124", (132,133,136), (207,195,170), (160,145,121), 11., 7.),
    "165189424": ("way/165189424", (219,217,211), (199,186,162), (163,144,118), 14., 10.),
}
DINING = {"restaurant", "cafe", "fast_food"}
RETAIL_AMENITIES = {None, "pharmacy"} | DINING

# If no local study matches, choose the building type from occupancy, footprint
# and tenancy. A brand name by itself supplies neither an exterior nor a colour.
def shell_profile(key,tags,poly,signs,ways,node_tags,nodes):
    if not signs or poly.area<45 or tags.get("building","yes") not in {
            "yes","retail","commercial","store","supermarket","shop","department_store",*DINING}:
        return None
    if (str(tags.get("building:levels","1")) not in {"","1","1.0"}
            or tags.get("amenity") not in RETAIL_AMENITIES or tags.get("historic") or tags.get("heritage")
            or any(tags.get(k)=="no" for k in ("building:windows","windows","entrance","doors","building:doors"))
            or tags.get("access") in {"no","private"} or tags.get("indoor")=="yes"):
        return None
    full_edges=set()
    ring=list(orient(poly,1.).exterior.coords)
    full_edges.update(zip(ring,ring[1:]))
    occupied=[];addressed_node=False
    for sign in signs:
        edge=tuple(map(tuple,sign.get("edge",())))
        if edge not in full_edges or math.dist(*edge)<5.25:return None
        line=LineString(edge);axis=line.project(Point(sign["x"],sign["z"]))
        if not any(lo+1.15<=axis<=hi-1.15 for lo,hi in clearance.exposed_spans(edge)):return None
        source=sign.get("sourceOsm","")
        kind,_,ref=source.partition("/")
        item=ways.get(ref,({},()))[0] if kind=="way" else node_tags.get(ref,{}) if kind=="node" else {}
        if kind=="node" and (ref not in nodes or not poly.covers(Point(nodes[ref]))):return None
        if kind=="way" and ref!=key:return None
        if kind=="node" and item.get("addr:housenumber") and item.get("addr:street") and not item.get("addr:unit"):
            addressed_node=True
        amenity=item.get("amenity")
        use=item.get("shop") or ("chemist" if amenity=="pharmacy" else amenity)
        if (use in (None,"no","vacant","mall","fuel","car_repair","tyres","closed","disused","construction")
                or amenity not in RETAIL_AMENITIES or item.get("access") in {"no","private"}
                or str(item.get("level","0")) not in {"","0"}
                or any(item.get(k) not in (None,"no") for k in ("abandoned","construction","disused"))
                or any(sign.get(k) for k in ("observedArt","printPath","signStudy","headerMounted","separateBoard"))):
            return None
        occupied.append(use)
    if key in SITES:
        source=SITES[key][0]
        if any(s.get("sourceOsm")==source and s.get("retailBrand")==LOCAL[source][0] for s in signs):
            return SITES[key]
        return None
    owner=tags.get("shop") not in (None,"no","vacant","mall") or tags.get("amenity") in DINING
    explicit=tags.get("building") in {"retail","store","shop","supermarket","department_store"}
    if not (owner or explicit or len(occupied)>=2 or addressed_node and poly.area>=180):return None
    if not tags.get("building:levels") and poly.area<180 and tags.get("building")=="yes" and not owner:return None
    if len(occupied)>1:
        return ("mapped shopping center",None,None,None,9.,7.)
    if occupied[0] in DINING:
        return ("mapped single-tenant restaurant",None,None,None,4.8,5.)
    if poly.area>=1600 or "supermarket" in occupied and poly.area>=650:
        return ("mapped large retail store",None,None,None,12.,9.)
    return ("mapped small retail store",None,None,None,4.8,5.)

DECK_METRES={"157797266":6.28,"165189420":7.69,"160423032":8.00,"165189424":6.07}
def source_grade(key,signs,ground):
    sign=next(s for s in signs if s.get("sourceOsm")==SITES[key][0])
    return ground.height(sign["x"],sign["z"])

def kohls_rear_bar(poly,origin,scale):
    # The contiguous 8.6�9.6 m cluster extends along 52 m of the back wall,
    # not the full 97 m store width. Clip its two measured section stations
    # to the real stepped north wall and preserve the front and east roof.
    x=(-77.4140072-origin[0])*scale[0];z=(39.3973036-origin[1])*scale[1]
    dx=.9954;dz=-.0966
    xy=lambda u,v:(x+dx*u-dz*v,z+dz*u+dx*v)
    bar=poly.intersection(Polygon([xy(-3,75),xy(54.2,75),xy(54.2,95),xy(-3,95)]))
    # Both the cap and the equipment sampler need one supported raised field.
    if bar.geom_type!="Polygon" or bar.area<=.002 or bar.interiors:
        return Polygon()
    return bar

def retail_roof_surface(key,top,origin,scale,poly):
    if key=="165189424":
        bar=kohls_rear_bar(poly,origin,scale)
        return lambda xy:top+3.08 if bar.covers(Point(xy)) else top
    if key!="160423032":return lambda xy:top
    # USGS 2021 single roof returns at Giant fall ~2 cm/m from the NW wall:
    # 8.56 m at the edge, 8.19 m at 11�24 m, and 7.17 m beyond 60 m.
    x0=(-77.3834575-origin[0])*scale[0];z0=(39.4483105-origin[1])*scale[1]
    def height(xy):
        depth=(xy[0]-x0)*.762-(xy[1]-z0)*.648
        return top+.56-.021*depth
    return height

def registered_bay(edge,start,end,station):
    line=LineString(edge)
    if not start or not end:return None
    if max(line.distance(Point(v)) for v in (start,end))>.45:return None
    reference=LineString([start,end])
    return line.project(reference.interpolate(station))

def _material(value):
    return value if isinstance(value,str) else (value,0)

def _panel(kit,l,r,b,t,depth,material):
    if r-l>.0001 and t-b>.0001:
        kit.surface([(l,b,depth),(l,t,depth),(r,t,depth),(r,b,depth)],_material(material))

def _bays(edge,signs,doors,half_span):
    line=LineString(edge)
    stations=[(line.project(Point(s["x"],s["z"])),s) for s in signs]
    # Match mapped portals to their nearest tenant. Distinct unsponsored
    # mapped entrances on a service face keep an independent small recess.
    centers=[(u,s,False) for u,s in stations]
    for door in doors:
        i=min(range(len(centers)),key=lambda j:abs(centers[j][0]-door),default=None)
        if i is not None and not centers[i][2] and abs(centers[i][0]-door)<half_span:
            centers[i]=(door,centers[i][1],True)
        else:centers.append((door,None,True))
    centers.sort(key=lambda c:c[0])
    exposed=clearance.exposed_spans(edge)
    bays=[]
    for j,(u,s,mapped) in enumerate(centers):
        available=next(((a,b) for a,b in exposed if a+1.15<=u<=b-1.15),None)
        if available is None:continue
        radius=half_span if s else 2.6
        left=max(available[0]+.05,u-radius,(centers[j-1][0]+u)/2+.08 if j else .08)
        right=min(available[1]-.05,u+radius,(centers[j+1][0]+u)/2-.08 if j+1<len(centers) else line.length-.08)
        if right-left>=4.3 and left+1.15<=u<=right-1.15:
            bays.append((left,right,u,s,mapped))
    return bays

def _opaque(kit,l,r,base,top,palette,field,bands,party,front,skin):
    if r-l<.001:return
    lower=min(top-.25,2.45 if front else 1.22)
    kit.collision=True
    _panel(kit,l,r,base,lower,0,field)
    _panel(kit,l,r,lower,top,0,skin)
    kit.collision=False
    if party:return
    # Inset joints read across broad opaque panels without fake window grids.
    kit.block(l,r,lower-.035,lower+.035,-.012,.028,_material(tuple(round(c*.81) for c in palette)))
    n=max(1,round((r-l)/bands))
    for j in range(1,n):
        x=l+(r-l)*j/n
        kit.block(x-.027,x+.027,lower+.04,top-.14,-.01,.011,_material(tuple(round(c*.79) for c in palette)))

def roof_fields(key,poly,origin,scale,tone):
    if key!="239526916":return [(poly,tone)]
    # Roof membrane transition across the northern anchor and southern tenant
    # wing. Endpoints measured on the Maryland orthophoto, in lon/lat.
    def xy(lon,lat):
        return ((lon-origin[0])*scale[0],(lat-origin[1])*scale[1])
    a=xy(-77.417216,39.396023)
    b=xy(-77.416513,39.396107)
    dx,dz=b[0]-a[0],b[1]-a[1]
    mask=Polygon([(a[0]-20*dx,a[1]-20*dz),(b[0]+20*dx,b[1]+20*dz),
                  (b[0]+20*dx+20*dz,b[1]+20*dz-20*dx),(a[0]-20*dx+20*dz,a[1]-20*dz-20*dx)])
    return [(p,color) for geom,color in ((poly.intersection(mask),(160,151,143)),(poly.difference(mask),tone))
            for p in ([geom] if geom.geom_type=="Polygon" else getattr(geom,"geoms",())) if p.geom_type=="Polygon" and p.area>.002]

def sliding_entry(kit,edge,span,door,top,frame):
    half=min(1.65,door-.08,span-door-.08)
    left,right=door-half,door+half
    inner=half-.19;head=min(top-.45,2.63)
    clearance.reserve(edge,"shop entrance",left,right,.14,top-.45)
    metal=((85,90,90),0);glass=((76,104,111),23)
    for side in (-1,1):
        outer=door+side*half;back=door+side*inner
        pts=[(outer,.16,0),(outer,top-.45,0),(back,top-.45,-.82),(back,.16,-.82)]
        kit.surface(pts if side<0 else pts[::-1],metal)
    for j in range(2):
        l=door-inner+j*inner;r=l+inner;d=-.75-j*.05
        kit.block(l,r,.16,head,-.96,d,frame)
        kit.block(l+.055,r-.055,.30,head-.10,d,d+.018,glass)
        kit.block(l+.055,r-.055,1.00,1.06,d+.012,d+.026,metal)
    kit.block(door-inner,door+inner,head,top-.43,-.97,-.74,metal)
    if top-.48>head+.10:
        kit.block(door-inner+.06,door+inner-.06,head+.04,top-.49,-.74,-.728,glass)
    kit.surface([(left,.15,.03),(right,.15,.03),(door+inner,.15,-.82),(door-inner,.15,-.82)],"cutstone")
    return door,half

def _arcade_posts(kit,left,right,door,top):
    """Paired round columns within the grocery vestibule, clear of the entry axis."""
    y=min(3.61,top-.22)
    for centre in (left+.65,right-.65):
        if abs(centre-door)<1.70:continue
        for offset in (-.22,.22):
            u=centre+offset
            # The planted radius is wholly within the existing recessed slab.
            for bottom,head,radius,finish in ((.10,.31,.19,"commonbrick"),(.31,y-.12,.142,"cutstone"),
                                              (y-.12,y,.182,"cutstone")):
                for j in range(10):
                    a,b=math.tau*j/10,math.tau*(j+1)/10
                    x,z=u+radius*math.cos(a),-.27+radius*math.sin(a)
                    xx,zz=u+radius*math.cos(b),-.27+radius*math.sin(b)
                    kit.surface([(xx,bottom,zz),(xx,head,zz),(x,head,z),(x,bottom,z)],finish)

def build_shell(key,poly,top,signs,entrances,edges,group,face,flat,roof_mode,origin,scale,*,profile,wall_color,roof_color,wall_field=None,flat_roof=True,nodes=None,entry_grade=None,obstructed=None,absolute_face=None,approaches=None,datum=0.,roof_at=None,dining_display=None):
    """Own colliding wall fields and cap, leaving the higher fitted roof owner intact."""
    source,tone,palette,field,half_span,pitch=profile
    tone=tone or roof_color
    palette=palette or wall_color
    skin=wall_field or {"157797266":"castconcrete","165189420":"castconcrete","239526916":"limestucco",
                        "165189424":"limestucco","160423032":"limestucco"}.get(key,palette)
    field=wall_field or {"157797266":"cutstone","165189420":"cutstone","239526916":"buffbrick",
                        "165189424":"buffbrick"}.get(key,field) or tuple(round(c*.84) for c in palette)
    by_edge=defaultdict(list)
    nodes=nodes or {}
    for s in signs:by_edge[tuple(map(tuple,s["edge"]))].append(s)
    geometry=orient(poly,1.)
    raw_face=face
    if roof_at and key=="160423032":
        def face(mesh,points,uvs,color,mode,indices):
            # Carry the upper wall and coping to the very same sloped roof.
            # The lower storefront remains on its original entrance grade.
            moved=[(x,y+(roof_at((x,z))-top)*max(0,min(1,(y-3.68)/(top-3.68))),z) for x,y,z in points]
            raw_face(mesh,moved,uvs,color,mode,indices)
    walls=[];entry_records=[];withheld=[]
    for outer,ring in enumerate((geometry.exterior,*geometry.interiors)):
        for a,b in zip(ring.coords,list(ring.coords)[1:]):
            edge=(a,b);length=math.dist(a,b)
            if length<.001:continue
            kit=Elevation(edge,group,face);party=edges.get(edge,(False,False))[1]
            signs_on_wall=by_edge[edge]
            if key=="165189420":
                # The mapped kitchen concession is inside Best Buy. Preserve
                # its independent label without inferring a rear display bay.
                for tenant in signs_on_wall:
                    if tenant["sourceOsm"]!=SITES[key][0]:
                        withheld.append(dict(edge=edge,tenant=tenant["tenant"],reason="interior concession"))
                signs_on_wall=[s for s in signs_on_wall if s["sourceOsm"]==SITES[key][0]]
            bays=[] if party or outer!=0 else _bays(edge,signs_on_wall,entrances.get(edge,()),half_span)
            other_walmart=None
            if key=="157797266" and not bays and not party:
                other_walmart=registered_bay(edge,nodes.get("1700510714"),nodes.get("1700510719"),12.)
                if other_walmart is not None and 7.<other_walmart<length-7:
                    bays=[(other_walmart-6.5,other_walmart+6.5,other_walmart,None,False)]
            cap=min(3.68,top-.18)
            front=bool(bays)
            last=0.
            for l,r,axis,s,mapped in bays:
                _opaque(kit,last,l,.10,top,palette,field,pitch,party,front,skin)
                def at(u):return (a[0]+kit.dx*u,a[1]+kit.dz*u)
                # Close every side of the recessed cavity, including its cap.
                kit.collision=True
                grocery=key=="160423032" and s is not None
                _panel(kit,l,r,.10,cap,-1.10,"commonbrick" if grocery else (83,80,73))
                kit.surface([(l,.12,-1.10),(r,.12,-1.10),(r,.12,0),(l,.12,0)],"cutstone")
                _panel(kit,l,r,cap,top,0,skin)
                kit.surface([(l,cap,0),(l,cap,-1.1),(r,cap,-1.1),(r,cap,0)],((172,168,153),0))
                for u in (l,r):
                    verts=[(u,.10,0),(u,cap,0),(u,cap,-1.1),(u,.10,-1.1)]
                    kit.surface(verts if u==l else verts[::-1],_material(field))
                kit.collision=False
                # The Giant arcade has brick-backed bays beside the glazing.
                # Preserve the deep covered walk and its freestanding columns.
                gl=max(l,axis-5.) if grocery else l
                gr=min(r,axis+5.) if grocery else r
                segment=(at(gl),at(gr))
                ground_pad=Polygon([(a[0]+kit.dx*u+kit.dz*d,a[1]+kit.dz*u-kit.dx*d)
                                    for u,d in ((axis-.44,.03),(axis+.44,.03),(axis+.44,1.20),(axis-.44,1.20))])
                access=entry_grade(edge,axis,ground_pad) if entry_grade else None
                if obstructed is not None and obstructed(ground_pad):access=None
                # Photos establish public doors in these particular shop bays.
                # Other tenant markers identify glazing; a new unsigned doorway
                # also needs a supported sidewalk approach and an exposed wall.
                documented=(s is not None and key in SITES and s["sourceOsm"]==SITES[key][0]
                            and key not in ("165189424",)) or other_walmart is not None
                # Pacific Kitchen was a concession inside Best Buy. Its retained
                # location/sign is independent from a customer door on this wall.

                door=mapped or documented or access is not None
                shop(segment,top,axis-gl if door else None,group,face,roof_trim=False,
                     display_insert=dining_display if door and s and source=="mapped single-tenant restaurant" else None,
                     inferred_sign=s if s and (key not in SITES or s["sourceOsm"]!=SITES[key][0]) else None,ground=datum,
                     entry_insert=sliding_entry if key in SITES or source=="mapped large retail store" else None)
                info=dict(edge=edge,axisM=round(axis,3),tenant=s.get("tenant") if s else None)
                if door:
                    info["placement"]=("mapped door" if mapped else "documented entrance; position fitted"
                                      if documented else "inferred exterior entrance on supported approach")
                    if access is not None and absolute_face is not None:
                        floor=Elevation(edge,group,absolute_face)
                        floor.collision=True;floor.closed_blocks=True
                        floor.block(axis-.68,axis+.68,access-.12,access,-.84,.245,"cutstone")
                        info["thresholdY"]=round(access,3)
                        if approaches is not None:approaches.append(ground_pad)
                    entry_records.append(info)
                else:
                    info["reason"]="exterior approach unconfirmed"
                    withheld.append(info)
                if key=="160423032" and s is not None:
                    kit.collision=True
                    _arcade_posts(kit,l,r,axis,top)
                    kit.collision=False
                if other_walmart is not None:
                    from retail_exteriors import _emit,_portico,roof_return
                    _emit(kit,"Q483551",l,r,3.70,max(top+.9,11.1),True)
                    roof_return(kit,"Q483551",l,r,top,11.1,3.70,2.8)
                    _portico(kit,"Q483551",l,r,3.70,1.)
                last=r
            _opaque(kit,last,length,.10,top,palette,field,pitch,party,front,skin)
            # Low coping with an inside upstand. All geometry stays above the
            # eave; wall and footprint geometry provide the collision below.
            if flat_roof and not party and outer==0:
                height=.38 if front else .20
                kit.closed_blocks=True
                kit.block(0,length,top,top+height,-.22,0,_material(palette))
                kit.block(0,length,top+height,top+height+.07,-.26,.025,((117,117,108),0))
            walls.append(dict(edge=edge,role="party" if party else "customer" if front else "opaque service",bays=len(bays)))
    fields=roof_fields(key,poly,origin,scale,tone) if flat_roof else [(poly,tone)]
    raised_roof_fields=0
    if key=="165189424" and roof_at and flat_roof:
        bar=kohls_rear_bar(poly,origin,scale)
        if bar.geom_type=="Polygon" and not bar.is_empty:
            high=top+3.08
            rim=orient(bar,1.)
            for a,b in zip(rim.exterior.coords,list(rim.exterior.coords)[1:]):
                if math.dist(a,b)<.001:continue
                kit=Elevation((a,b),group,raw_face);kit.collision=True
                _panel(kit,0,kit.span,top,high,0,skin)
            flat("Buildings",bar,high,tone,roof_mode,True)
            raised_roof_fields=1
            low=poly.difference(bar)
            fields=[(g,tone) for g in ([low] if low.geom_type=="Polygon" else low.geoms) if g.area>.002]
    for roof,color in fields:
        cap=(lambda x,z:datum+roof_at((x,z))) if roof_at and key=="160423032" else top
        flat("Buildings",roof,cap,color,roof_mode,True)
    return dict(source=source,roofFinishSource="Maryland iMAP three-inch orthoimagery" if key in SITES else "existing Create Area roof material",walls=walls,entrances=entry_records,withheldDoors=withheld,
                footprintM2=round(poly.area,2),roofFields=len(fields)+raised_roof_fields,roofBaseM=round(top,3),
                treatment=("site footprint and roof finish observed; shell articulation and unsigned entrance dimensions inferred"
                           if key in SITES else "mapped footprint and tenants; wall articulation, finishes and unsigned openings inferred"))
