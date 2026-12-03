"""Original raised retail frontage modules. A mapped tenant owns only its registered wall bay."""
from collections import defaultdict
import math

from shapely.geometry import LineString, Point, Polygon
from shapely.strtree import STRtree
from street_carpentry import Elevation

# Brands are exact OSM brand identities. These permissions describe useful wall
# width in metres; the actual fitted span is limited by the wall and its tenants.
PROFILES = {
    "Q483551": ("Walmart", 17., (40,102,169), "#2866a9", "#ffffff", {"supermarket","department_store","wholesale"}),
    "Q533415": ("Best Buy", 14., (35,72,146), "#f7d637", "#17242a", {"electronics"}),
    "Q5558336": ("Giant Food", 14., (218,208,185), "#ded5bc", "#713881", {"supermarket"}),
    "Q3442791": ("Ross Dress for Less", 12., (209,202,187), "#d6cfbe", "#204f8d", {"department_store","clothes"}),
    "Q967265": ("Kohl's", 14., (193,179,158), "#d9d0ba", "#47332b", {"department_store"}),
}
# Local photographed orientation; no appearance or size override for unrelated branches.
CROSSING = "https://images2.loopnet.com/d2/wVZuuFd_Mqk5ODGUl6AI814cSGlY1JsZMrUZZ4ZxxBU/document.pdf#page=3"
LOCAL = {
    "way/157797266": ("Q483551",(-.09,-.996),"https://www.mapillary.com/app/?pKey=1183989313613848"),
    "way/165189420": ("Q533415",(.194,-.981),CROSSING),
    "way/160423032": ("Q5558336",(-.762,.648),"https://www.saulcenters.com/Marketing%20Brochures/ShopsatMonocacyMarketingPackage.pdf"),
    "node/5178480124": ("Q3442791",(.991,.136),CROSSING),
    "way/165189424": ("Q967265",(-.097,-.995),"https://www.kohls.com/stores/md/frederick-350.shtml"),
}
def identity(tags):
    brand = tags.get("brand:wikidata")
    if brand not in PROFILES or tags.get("shop") not in PROFILES[brand][5]:
        return None
    if (str(tags.get("level","0")) not in ("","0") or tags.get("location")=="underground"
            or tags.get("access") in ("private","no") or tags.get("indoor")=="yes"
            or any(tags.get(k) not in (None,"no") for k in ("disused","abandoned","construction"))):
        return None
    return brand

def documented_direction(source,tags):
    observed=LOCAL.get(source)
    return observed[1] if observed and observed[0]==identity(tags) else None

def _gable(wall,l,r,y,rise,depth,color,cap):
    mid=(l+r)*.5
    wall.surface([(l,y,depth),(mid,y+rise,depth),(r,y,depth)],color)
    for a,ay,b,by in ((l,y,mid,y+rise),(mid,y+rise,r,y)):
        wall.surface([(a,ay,depth),(a,ay,0),(b,by,0),(b,by,depth)],cap)

def roof_return(wall,brand,l,r,top,crest,lower,depth):
    """Enclose the raised entrance mass back onto the main roof."""
    if crest<top+.2 or depth<.55:return
    mid=(l+r)*.5
    rise=(crest-lower)*(.36 if brand=="Q5558336" else .26)
    peak=brand in ("Q483551","Q3442791","Q5558336")
    if brand=="Q3442791":
        inset=(r-l)*.055;l+=inset;r-=inset
    eave=crest-rise if peak else crest
    eave=max(top+.1,eave)
    body=(PROFILES[brand][2],0)
    roof=((116,144,129),0) if brand=="Q5558336" else ((132,132,126),0)
    for u,flip in ((l,False),(r,True)):
        pts=[(u,top,-depth),(u,eave,-depth),(u,eave,0),(u,top,0)]
        wall.surface(pts[::-1] if flip else pts,body)
    wall.surface([(r,top,-depth),(r,eave,-depth),(l,eave,-depth),(l,top,-depth)],body)
    if peak:
        wall.surface([(r,eave,-depth),(mid,crest,-depth),(l,eave,-depth)],body)
        for a,ay,b,by in ((l,eave,mid,crest),(mid,crest,r,eave)):
            wall.surface([(a,ay,0),(a,ay,-depth),(b,by,-depth),(b,by,0)],roof)
    else:
        wall.surface([(l,eave,0),(l,eave,-depth),(r,eave,-depth),(r,eave,0)],roof)

def _portico(wall,brand,l,r,b,reach):
    """A shallow entrance roof with a closed soffit and solid end returns."""
    mid=(l+r)*.5; width=r-l
    overhang={"Q483551":.77,"Q533415":.52,"Q5558336":1.25,
              "Q3442791":.83,"Q967265":.96}[brand]
    d=min(reach,overhang)
    back=.17
    if d<=back+.12:return
    finish="cutstone" if brand in ("Q5558336","Q3442791","Q967265") else ((91,100,100),0)
    # Side brackets support the soffit; the lower shop door/approach stays open.
    for x in (l+.24,r-.44):
        wall.block(x,x+.20,b-.22,b+.01,-.035,back+.15,finish)
    wall.block(l,r,b+.015,b+.145,back,d,finish)
    wall.block(l,r,b+.145,b+.215,d-.06,d+.035,((83,92,89),0))
    if brand=="Q5558336":
        # Paired ribs and standing-seam sloping metal roof on the arcade.
        metal=((126,147,131),0)
        wall.surface([(l,b+.20,d),(l,b+.37,back),(r,b+.37,back),(r,b+.20,d)],metal)
        for k in range(1,max(2,round(width/.82))):
            x=l+k*width/max(2,round(width/.82))
            wall.surface([(x,b+.209,d),(x,b+.379,back),(x+.026,b+.379,back),(x+.026,b+.209,d)],((107,128,111),0))
    elif brand=="Q967265":
        wall.block(mid-.35*width,mid+.35*width,b+.20,b+.34,back,d*.81,finish)

def _emit(wall,brand,l,r,b,h,local):
    """Top of a storefront only; the observed wall, glazing, doors and walks stay visible."""
    _,_,panel,*_=PROFILES[brand];panel=(panel,0)
    mid=(l+r)*.5; span=r-l
    trim=((220,215,200),0); dark=((65,67,64),0)
    hr=h-b
    if brand=="Q483551":
        crown=h-hr*.26
        wall.block(l,r,b,crown,-.04,.26,panel)
        _gable(wall,l,r,crown,h-crown,.26,panel,trim)
        for a in (l,r-.34):wall.block(a,a+.34,b-.24,crown,-.04,.31,panel)
        wall.block(l+.30,r-.30,b-.005,b+.095,.20,.42,dark)
        return "blue entrance gable",.26
    if brand=="Q533415":
        wall.block(l,r,b,h,-.04,.27,panel)
        wall.block(l,r,h-.14,h+.015,.24,.36,dark)
        for a in (l+.16,r-.30):wall.block(a,a+.14,b,h-.14,.27,.32,((47,94,170),0))
        # Clipped corner reads as the chain's price-tag shape. The sign retains
        # its original brand artwork or typeset name, on the frontmost plane.
        x0=l+.16*span;x1=r-.16*span;y0=b+.16*hr;y1=h-.16*hr
        tip=x0-.70
        pts=[(tip,(y0+y1)/2,.34),(x0,y1,.34),(x1,y1,.34),(x1,y0,.34),(x0,y0,.34)]
        for i in range(1,len(pts)-1):wall.surface([pts[0],pts[i],pts[i+1]],((246,212,53),0))
        return "cobalt fascia and clipped yellow tag",.34
    if brand=="Q5558336":
        top=h-hr*.36 if local else h
        wall.block(l,r,b,top,-.04,.26,panel)
        if local:_gable(wall,l,r,top,h-top,.26,panel,((121,142,125),0))
        for a in (l,r-.36):
            wall.block(a,a+.36,b-.22,top,-.04,.29,"commonbrick")
        wall.block(l+.36,r-.36,b,b+.14,.26,.47,"cutstone")
        return ("gabled grocery arcade" if local else "masonry grocery fascia"),.26
    if brand=="Q3442791":
        top=h-.26*hr
        wall.block(l,r,b,top,-.04,.26,panel)
        _gable(wall,l+.055*span,r-.055*span,top,h-top,.26,panel,trim)
        for a in (l,r-.32):wall.block(a,a+.32,b-.24,top,-.04,.31,"commonbrick")
        wall.block(l,r,b,b+.10,.26,.36,"cutstone")
        return "peaked tenant entry with brick returns",.26
    wall.block(l,r,b,h-.24,-.04,.24,panel)
    wall.block(l,r,h-.24,h-.13,.16,.32,"cutstone")
    wall.block(l-.08,r+.08,h-.13,h,.20,.39,trim)
    for a in (l,r-.40):
        wall.block(a,a+.40,b-.20,h-.24,-.04,.29,"commonbrick")
    return "stepped department-store cornice and masonry returns",.24

def build(buildings,architecture,signs,ways,node_tags,nodes,ground,group,absolute_face,covers=(),road=None,
          *,wall_index=None,wall_datum=None,eaves=None,aperture_head=None):
    by_owner=defaultdict(list)
    for sign in signs:
        by_owner[sign.get("building")].append(sign)
    if wall_index is None:wall_index=STRtree([p for _,_,p in buildings])
    result=[]
    for key,t,p in buildings:
        if key not in by_owner:continue
        rec=architecture.get(key,{})
        if (p.area<230 or rec.get("landmark") or rec.get("parkingStructure")
                or t.get("building") in ("roof","construction","warehouse","mall")
                or rec.get("heightMetres",0)<3.95):
            continue
        if str(t.get("building:levels","1")) not in ("","1","1.0"):continue
        items=by_owner[key]
        for sign in items:
            source=sign.get("sourceOsm","");kind,_,ref=source.partition("/")
            tags=node_tags.get(ref,{}) if kind=="node" else ways.get(ref,({},()))[0] if kind=="way" else {}
            brand=identity(tags)
            if not brand or kind=="way" and key!=ref:continue
            if kind=="node" and (ref not in nodes or not p.covers(Point(nodes[ref]))):continue
            if any(sign.get(k) for k in ("observedArt","printPath","signStudy","headerMounted","separateBoard")):continue
            edge=sign.get("edge")
            if not edge or p.boundary.distance(Point(edge[0]))>.22 or p.boundary.distance(Point(edge[1]))>.22:continue
            wall=Elevation(edge,group,absolute_face)
            if wall.span<5.5:continue
            nx,nz=wall.dz,-wall.dx
            if sign["nx"]*nx+sign["nz"]*nz<.995:continue
            observed=LOCAL.get(source)
            if observed and (brand!=observed[0] or nx*observed[1][0]+nz*observed[1][1]<.88):continue
            axis=LineString(edge).project(Point(sign["x"],sign["z"]))
            half=min(PROFILES[brand][1]/2,axis-.45,wall.span-axis-.45)
            for other in items:
                if other is sign:continue
                point=Point(other["x"],other["z"])
                if LineString(edge).distance(point)<2.:
                    other_axis=LineString(edge).project(point)
                    half=min(half,(abs(other_axis-axis)-max(1.,other["w"]*.5)-.6)*.5)
            if half<2.5:continue
            l,r=axis-half,axis+half
            def at(u,d):
                return (wall.a[0]+wall.dx*u+nx*d,wall.a[1]+wall.dz*u+nz*d)
            placement=Polygon([at(l,-.01),at(r,-.01),at(r,1.3),at(l,1.3)])
            outer=Polygon([at(l,.02),at(r,.02),at(r,1.3),at(l,1.3)])
            if (p.intersection(outer).area>.01 or any(wall_index.geometries[i].intersection(outer).area>.01
                    for i in wall_index.query(outer,predicate="intersects"))
                    or road is not None and road.intersects(outer)):continue
            base=wall_datum if wall_datum is not None else ground.height(p.centroid.x,p.centroid.y)
            protected_head=aperture_head(edge,l-.12,r+.12) if aperture_head else 0.
            y0=max(base+3.25,base+protected_head+.28,max(ground.height(*at(u,.4)) for u in (l,axis,r))+3.25)
            eave=(eaves or {}).get(tuple(map(tuple,edge)),rec["heightMetres"])
            crest=sign.get("retailCrestY")
            top=crest if crest is not None else min(base+eave-.12,y0+3.0)
            if top-y0<1.2 or any(poly.intersects(placement) and lo<top+.03 and hi>y0-.25 for poly,lo,hi in covers):continue
            # Keep the baseline of the print visible past the projecting canopy
            # from a pedestrian's eye at the sidewalk, including shallow shells.
            w=min(half*(1.35 if crest else 1.05),10.2 if crest else 7.2)
            height=min((top-y0)*(.38 if crest else .29),1.65 if crest else .88)
            mid_y=max(y0+.55*(top-y0),y0+.46+.60+height*.5)
            head=mid_y+height*.5
            if head>top-.16:continue
            if brand in ("Q483551","Q3442791") or brand=="Q5558336" and observed:
                rise=(top-y0)*(.36 if brand=="Q5558336" else .26)
                roof_half=half*(.89 if brand=="Q3442791" else 1.)
                w=min(w,2*roof_half*min(1.,(top-head)/rise)-.20)
            if brand=="Q533415" and (head>top-.16*(top-y0) or mid_y-height*.5<y0+.16*(top-y0)):continue
            if w<2.1:continue
            design,depth=_emit(wall,brand,l,r,y0,top,observed is not None)
            if crest and top>base+eave+.20:
                rear_depth=min(4.8,half*.49)
                while rear_depth>=.55:
                    rear=Polygon([at(l,-.01),at(r,-.01),at(r,-rear_depth),at(l,-rear_depth)])
                    if p.covers(rear):break
                    rear_depth*=.5
                roof_return(wall,brand,l,r,base+eave,top,y0,rear_depth)
            _portico(wall,brand,l,r,y0,1.25)
            sign["x"],sign["z"]=at(axis,depth+.025);sign.update(y=mid_y,w=w,h=height)
            sign["referencePalette"]=list(PROFILES[brand][3:5])
            sign["signReference"]=observed[2] if observed else tags.get("website") or "mapped retail identity; inferred sign palette"
            detail=dict(brand=PROFILES[brand][0],brandWikidata=brand,sourceOsm=source,edge=edge,
                        model=design,widthM=round(half*2,3),axisM=round(axis,3),bottomY=round(y0,3),
                        topY=round(top,3),placement="mapped tenant and outward face; dimensions inferred")
            if observed:detail["reference"]=observed[2]
            rec.setdefault("retailExteriors",[]).append(detail);result.append(detail)
    return result
