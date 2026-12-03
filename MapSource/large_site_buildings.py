"""Evidence and low-cost exterior details for large, physically mapped buildings."""
from dataclasses import dataclass
from functools import lru_cache
import gzip
import json
import math
from pathlib import Path

from shapely import affinity
from shapely.geometry import LineString, Point, Polygon, shape
from shapely.ops import polygonize, unary_union
from shapely.strtree import STRtree

import awning_space
import opening_clearance as clearance
from street_carpentry import Elevation

_STORED = frozenset(("storage_rental", "self_storage"))
_RETAIL = frozenset(("retail", "shop", "supermarket", "commercial"))
_SCHOOL = frozenset(("school", "college", "kindergarten", "university"))
_NO_BUILDING = frozenset(("", "no", "roof", "construction", "proposed", "demolished"))
_BASE_REUSE = frozenset(("yes", *_RETAIL))
_GLASS = ((61, 79, 85), 23)
_FRAME = ((106, 110, 104), 0)
_SHUTTER = ((138, 142, 131), 0)
_PRIVATE = frozenset(("no", "private", "emergency", "delivery", "employees"))
STORAGE_PARCEL_SOURCE = "https://fcgis.frederickcountymd.gov/server/rest/services/Basemap/Parcels/MapServer/0/query"
KIT_PATH=Path(__file__).with_name("FacadeEvidence")/"large-site-kit.json"
KIT_MATERIALS={"glazing":_GLASS,"painted-frame":_FRAME,"stone":"cutstone",
               "metal":_FRAME,"rib":((93,103,99),0),"sheet":_SHUTTER}


@lru_cache(maxsize=1)
def kit_parts():
    if not KIT_PATH.is_file():return {}
    return json.loads(KIT_PATH.read_text(encoding="utf8"))["parts"]


def fit_kit(kit,identity,left,right,bottom,top):
    part=kit_parts().get(identity)
    if part is None:return False
    sx,sy=(right-left)/part["width"],(top-bottom)/part["height"]
    if not (.52<=sx<=1.7 and .54<=sy<=1.95):
        return False
    for role,faces in part["materials"].items():
        material=KIT_MATERIALS[role]
        for triangle in faces:
            kit.surface([(left+x*sx,bottom+y*sy,depth) for x,y,depth in triangle],material)
    return True


def site_family(tags):
    """These tags describe a site; they cannot authorize a building footprint."""
    if tags.get("shop") in _STORED or tags.get("industrial") in _STORED:
        return "self-storage"
    if tags.get("shop") in ("mall", "shopping_centre"):
        return "mall"
    if tags.get("amenity") in _SCHOOL or tags.get("landuse") == "education":
        return "school"
    if tags.get("landuse") == "depot" or tags.get("industrial") in ("warehouse", "storage"):
        return "storage yard"
    return None


def open_site(tags):
    if tags.get("building","") not in ("","no"):
        return False
    return tags.get("landuse") in ("depot","grass","meadow","greenfield") or tags.get("leisure") in (
        "pitch","park","playground") or tags.get("parking") == "surface" or site_family(tags) is not None


def physical(tags):
    return (tags.get("building","") not in _NO_BUILDING and tags.get("location")!="underground"
            and tags.get("building:part","") in ("","no"))


def rect_dimensions(poly):
    ring=list(poly.minimum_rotated_rectangle.exterior.coords)
    sides=[math.dist(a,b) for a,b in zip(ring,ring[1:])]
    return min(sides),max(sides)


def raw_id(key,tags):
    return tags.get("_osm","way/"+str(key))


def registered_storage_parcels(document, points):
    """A mapped storage POI can label its independently registered parcel."""
    candidates=[]
    for feature in document.get("features",()):
        identity=feature.get("properties",{}).get("OBJECTID")
        polygon=shape(feature["geometry"]) if feature.get("geometry") else None
        if identity and isinstance(polygon,Polygon) and polygon.is_valid and polygon.area>0:
            candidates.append((identity,polygon,feature["geometry"]))
    result={}
    grouped={}
    for node,x,z in points:
        owned=[(key,poly,geo) for key,poly,geo in candidates if poly.contains(Point(x,z))]
        if len(owned)==1:
            key,_,geo=owned[0]
            grouped.setdefault(key,[]).append(node)
            result[key]=geo
    return [{"id":"frederick-county/parcel/"+str(key),"point":"node/"+grouped[key][0],"geometry":geo}
            for key,geo in result.items() if len(grouped[key])==1]


def load_storage_rows(path,origin,scale):
    if not path.is_file():return []
    data=json.loads(gzip.decompress(path.read_bytes()))
    if data.get("source")!=STORAGE_PARCEL_SOURCE:return []
    rows=[]
    for entry in data["records"]:
        polygon=affinity.scale(affinity.translate(shape(entry["geometry"]),-origin[0],-origin[1]),
                               *scale,origin=(0,0))
        if isinstance(polygon,Polygon) and polygon.is_valid and 120<=polygon.area<=120000:
            rows.append((entry["id"],{"_osm":entry["id"],"shop":"storage_rental","_sitePoint":entry["point"]},polygon))
    return rows


def mapped_rows(ways,nodes,osm=None):
    """Use named-site and building polygons from the existing municipal OSM input."""
    rows=[]
    for key,(tags,refs) in ways.items():
        if not (physical(tags) or site_family(tags) or open_site(tags)) or len(refs)<4 or refs[0]!=refs[-1]:
            continue
        if all(n in nodes for n in refs):
            poly=Polygon([nodes[n] for n in refs])
            if poly.is_valid and poly.area>=9:
                rows.append((key,tags,poly))
    if osm is not None:
        for relation in osm.findall("relation"):
            tags={n.get("k"):n.get("v") for n in relation.findall("tag")}
            if not (tags.get("type")=="multipolygon" and (physical(tags) or site_family(tags) or open_site(tags))):
                continue
            rings={"outer":[],"inner":[]}
            for member in relation.findall("member"):
                refs=ways.get(member.get("ref"),({},[]))[1] if member.get("type")=="way" else []
                role=member.get("role") or "outer"
                if role in rings and len(refs)>1 and all(n in nodes for n in refs):
                    rings[role].append(LineString([nodes[n] for n in refs]))
            area=unary_union(list(polygonize(rings["outer"]))).difference(unary_union(list(polygonize(rings["inner"]))))
            for poly in (area,) if isinstance(area,Polygon) else getattr(area,"geoms",()):
                if isinstance(poly,Polygon) and poly.is_valid and poly.area>=9:
                    rows.append((relation.get("id"),{**tags,"_osm":"relation/"+relation.get("id")},poly))
    return rows


@dataclass(frozen=True)
class Use:
    family: str
    basis: str
    site: str | None = None


class SiteIndex:
    def __init__(self, rows):
        self.areas=[(raw_id(k,t),site_family(t),p) for k,t,p in rows
                    if not physical(t) and site_family(t) in ("school","mall","self-storage")]
        self.index=STRtree([p for _,_,p in self.areas])
        self.open=[p for _,t,p in rows if open_site(t)]
        self.open_index=STRtree(self.open)
        self.building_rows=[(t,p) for _,t,p in rows if physical(t) and p.area>=9]
        self.buildings=[p for _,p in self.building_rows]
        self.building_index=STRtree(self.buildings)

    def area_for(self,poly,family):
        hits=[]
        for i in self.index.query(poly.representative_point(),predicate="within"):
            identity,kind,area=self.areas[i]
            if kind==family and area.intersection(poly).area>=poly.area*.92:
                hits.append(identity)
        return hits[0] if len(hits)==1 else None

    def vendor_open_area(self,poly):
        """Reject only a vendor shell that closely duplicates a mapped open area."""
        if any(p.intersection(poly).area>.75*poly.area
               for i in self.building_index.query(poly,predicate="intersects") for p in [self.buildings[i]]):
            return False
        for i in self.open_index.query(poly.representative_point(),predicate="within"):
            mapped=self.open[i]
            common=mapped.intersection(poly).area
            if common >= .85*(poly.area+mapped.area-common):
                return True
        return False

    def vendor_use(self,props,poly):
        choices=[]
        for i in self.building_index.query(poly,predicate="intersects"):
            tags,p=self.building_rows[i]
            common=poly.intersection(p).area
            score=common/(poly.area+p.area-common)
            if score>=.76:
                choices.append(tags)
        if len(choices)==1:
            return self.classify(choices[0],poly)
        if len(choices)>1:
            return None
        return self.classify({"building":"yes",**props},poly)

    def classify(self,tags,poly):
        if not physical(tags):
            return None
        kind=tags["building"]
        active=tags.get("building:use")
        # Explicit present occupancy outranks the original structure type.
        if (tags.get("tourism") in ("hotel","motel","hostel") or tags.get("disused")=="yes"
                or active in ("residential","apartments","office","hotel","parking","garage")
                or kind in ("parking","garage","garages","roof","shed","farm_auxiliary","storage_tank")):
            return None
        if active in ("warehouse","distribution_centre") or kind=="warehouse":
            return Use("warehouse","mapped warehouse")
        if poly.area>=1800 and (kind in ("mall","shopping_centre") or kind in _BASE_REUSE and site_family(tags)=="mall"):
            return Use("mall","mapped shopping-centre shell")
        if kind in _BASE_REUSE and poly.area>=25:
            storage_site=self.area_for(poly,"self-storage")
            if storage_site or site_family(tags)=="self-storage":
                narrow,long=rect_dimensions(poly)
                if long>=12 and narrow>=3.2 and poly.area>=55:
                    return Use("storage row" if narrow<=16 and long>=2.15*narrow else "storage building",
                               "mapped self-storage building" if not storage_site else "contained storage-site structure",storage_site)
        current=tags.get("amenity")
        if active in _SCHOOL or kind in _SCHOOL:
            return Use("school","mapped school building",self.area_for(poly,"school"))
        if kind=="yes" and poly.area>=100 and not tags.get("shop"):
            campus=self.area_for(poly,"school")
            if campus or current in _SCHOOL and poly.area>=170:
                return Use("school","contained school-campus building" if campus else "mapped educational occupancy",campus)
        if kind in _RETAIL | {"yes"} and poly.area>=45:
            direct=kind in _RETAIL-{"commercial"} or tags.get("shop") not in (None,"","no","vacant") and site_family(tags) is None
            if direct:
                narrow,long=rect_dimensions(poly)
                return Use("big-box retail" if poly.area>=2100 else "retail strip" if poly.area>=450 and long>=2.5*narrow
                           else "retail shop","mapped retail footprint")
        return None


def fallback_height(use):
    """Used only if the existing height path has no mapped or measured answer."""
    return {"mall":8.5,"school":7.2,"warehouse":7.6,"storage row":3.4,"storage building":5.8,
            "retail shop":4.2,"retail strip":5.4,"big-box retail":7.0}.get(use.family)


def level_pitch(use):
    return {"mall":6.7,"school":3.55,"warehouse":6.6,"storage row":3.3,"storage building":4.3,
            "retail shop":3.45,"retail strip":4.3,"big-box retail":5.8}[use.family]


def fallback_roof(use,tags,poly,peak):
    """Put a shallow sheet-metal ridge inside an otherwise unknown row envelope."""
    if use.family!="storage row" or not 2.85<=peak<=4.8 or any(tags.get(k) for k in (
            "roof:shape","roof:height","roof:levels","roof:orientation","roof:direction","roof:min_height")):
        return None
    narrow,_=rect_dimensions(poly)
    rise=min(.62,max(.28,narrow*.066),peak-2.48)
    return {"roof:shape":"gabled","roof:height":str(round(rise,3)),"roof:orientation":"along",
            "roof:material":tags.get("roof:material") or "metal"},peak-round(rise,3)


def inferred_material(use):
    return {"school":"commonbrick","mall":"castconcrete","warehouse":"metal","storage row":"metal",
            "storage building":"metal","retail strip":"commonbrick","big-box retail":"castconcrete",
            "retail shop":"commonbrick"}[use.family]


class ServiceApproaches:
    def __init__(self, roads, solids, ground, blocked):
        self.roads=[(line,width) for _,t,line,width,_ in roads
                    if t.get("highway")=="service" and t.get("layer","0") in ("","0")
                    and t.get("service")!="drive-through" and t.get("access")!="no"
                    and t.get("motor_vehicle")!="no" and t.get("bridge","no")=="no"
                    and t.get("tunnel","no")=="no" and width>=2.]
        self.tree=STRtree([line for line,_ in self.roads])
        self.solids,self.ground,self.blocked=solids,ground,blocked

    def __call__(self,point,normal,minimum):
        nx,nz=normal
        for i in self.tree.query(point,predicate="dwithin",distance=13):
            road,width=self.roads[i]
            if width<minimum:
                continue
            target=road.interpolate(road.project(point))
            gap=point.distance(target)
            if gap<.55 or ((target.x-point.x)*nx+(target.y-point.y)*nz)/gap<.73:
                continue
            start=(point.x+nx*.18,point.y+nz*.18)
            # Flat caps avoid testing behind the closed leaf or its wall.
            # The width at the bay is measured parallel to the wall.
            half=minimum*.5
            near=Polygon([(start[0]+nz*w,start[1]-nx*w) for w in (-half,half)]+
                         [(target.x+nz*w,target.y-nx*w) for w in (half,-half)])
            if (self.blocked(near) or len(self.solids.query(near,predicate="intersects"))
                    or abs(self.ground(*start)-self.ground(target.x,target.y))/gap>.16):
                continue
            return True
        return False


def _joins(edge, u, service, minimum):
    """A service front may be identified by a driveway or parking aisle."""
    a,b=edge
    span=math.dist(a,b)
    dx,dz=(b[0]-a[0])/span,(b[1]-a[1])/span
    x,z=a[0]+u*dx,a[1]+u*dz
    return service(Point(x,z),(dz,-dx),minimum)


def _panes(edge, axis, span, rows, profile, kit):
    features=[]
    pitch={"school":3.4,"mall":5.2,"big-box retail":5.6,"retail strip":4.5,"retail shop":3.8,
           "warehouse":6.5}[profile]
    columns=min(20,max(1,round(span/pitch)))
    step=span/columns
    for storey,sill,head in rows:
        for i in range(columns):
            if profile in ("mall","big-box retail") and (axis is None or abs((i+.5)*step-axis)>max(8.,step*1.35)):
                continue
            mid=(i+.5)*step
            half=min(1.42 if profile=="school" else 1.95,step*.36)
            l,r=mid-half,mid+half
            if r-l<.7:
                continue
            if not clearance.window(edge,l-.07,r+.07,sill-.08,head+.075):
                continue
            asset="ordinary.school-sash"
            if profile=="school" and fit_kit(kit,asset,l,r,sill-.07,head):
                features.append(dict(axisM=round(mid,3),sillM=round(sill,3),headM=round(head,3),
                                     storey=storey,kit=asset))
                continue
            kit.block(l,r,sill,head,.006,.035,_GLASS)
            kit.block(l-.055,r+.055,sill-.07,sill,.006,.135,"cutstone")
            for x in (l,r-.045,mid-.023):
                kit.block(x,x+.045,sill,head,.032,.078,_FRAME)
            kit.block(l,r,head-.045,head,.032,.078,_FRAME)
            if profile=="school":
                rail=sill+(.56*(head-sill))
                kit.block(l,r,rail,rail+.042,.032,.078,_FRAME)
            features.append(dict(axisM=round(mid,3),sillM=round(sill,3),headM=round(head,3),storey=storey))
    return features


def upper_trim(use,edge,wall_top,group,face):
    span=math.dist(*edge)
    if use.family not in ("school","retail strip") or span<8 or wall_top<4.25:
        return False
    low=wall_top-.27
    if clearance.opening_conflict(edge,.13,span-.13,low,wall_top-.025):
        return False
    Elevation(edge,group,face).block(.13,span-.13,low,wall_top-.025,.005,.19,"cutstone")
    return "eave band"


def emit(use,edge,wall_top,floors,group,face,*,axis=None,sill=None,service=None,entry_mapped=False,front=False):
    """Add shallow, metric joinery to the real shell. Doors have solid backing."""
    span=math.dist(*edge)
    if span<3.7 or wall_top<2.6:
        return None
    kit=Elevation(edge,group,face)
    kit.detail_layer="Architectural relief large sites"
    kit.closed_blocks=True
    family=use.family
    entry=None
    asset_ids=set()
    if axis is not None and sill is not None:
        half=1.37 if family in ("school","mall","big-box retail") else .80
        l,r=axis-half,axis+half
        head=min(wall_top-.24,sill+2.6)
        if head-sill>=2.1 and not clearance.opening_conflict(edge,l-.18,r+.18,sill-.08,head+.24,observed=entry_mapped):
            clearance.reserve(edge,"large building entrance",l-.18,r+.18,sill-.08,head+.24)
            kit.block(l,r,sill,head,.016,.075,_GLASS)
            for x in (l-.125,r,axis-.028):
                kit.block(x,x+.105,sill,head+.12,.004,.22,_FRAME)
            asset="ordinary.retail-header"
            if family in ("retail shop","retail strip","big-box retail","mall") and fit_kit(
                    kit,asset,l-.16,r+.16,head-.06,head+.20):
                asset_ids.add(asset)
            else:
                kit.block(l-.16,r+.16,head-.06,head+.20,.004,.31,"cutstone")
            kit.block(l+.11,r-.11,sill+.83,sill+.89,.075,.125,_FRAME)
            entry={"axisM":round(axis,3),"sillM":round(sill,3),"widthM":round(r-l,3)}
    doors=[]
    if service is not None and family in ("storage row","warehouse"):
        n=min(24,int(span/(3.1 if family=="storage row" else 6.6)))
        pitch=span/max(1,n)
        half=min(pitch*.35,1.10 if family=="storage row" else 1.72)
        top=min(wall_top-.38,2.62 if family=="storage row" else 4.20)
        for i in range(n):
            u=(i+.5)*pitch
            l,r=u-half,u+half
            if not _joins(edge,u,service,2.12 if family=="storage row" else 3.15) or clearance.opening_conflict(edge,l-.13,r+.13,.18,top+.14):
                continue
            clearance.reserve(edge,"storage shutter" if family=="storage row" else "loading door",l-.13,r+.13,.18,top+.14)
            asset="ordinary.storage-shutter" if family=="storage row" else "ordinary.warehouse-shutter"
            if fit_kit(kit,asset,l-.07,r+.075,.18,top+.10):
                doors.append(round(u,3))
                asset_ids.add(asset)
                continue
            kit.block(l,r,.18,top,.005,.058,_SHUTTER)
            for y in range(1,int(top/.33)):
                kit.block(l,r,y*.33,y*.33+.033,.05,.081,_FRAME)
            for x in (l-.07,r):
                kit.block(x,x+.075,.18,top+.09,.004,.115,_FRAME)
            kit.block(l-.08,r+.08,top,top+.10,.004,.155,_FRAME)
            doors.append(round(u,3))
    windows=[]
    if front and family in ("school","mall","retail shop","retail strip","big-box retail","warehouse"):
        count=min(5, floors if floors and 2.45<=wall_top/floors<=5.6 else max(1,round(wall_top/3.8)))
        if family in ("mall","big-box retail","warehouse"):
            count=1 if family=="warehouse" else min(2,count)
        pitch=wall_top/count
        rows=[]
        for i in range(count):
            y=i*pitch
            if family=="warehouse":
                if service is not None or wall_top<5.4:
                    break
                sill,head=wall_top*.62,wall_top*.79
            elif family=="school":
                sill,head=y+pitch*.35,min(y+pitch*.82,wall_top-.26)
            else:
                sill,head=y+(.56 if i==0 else pitch*.33),min(y+pitch*.80,wall_top-.27)
            if head-sill>=.65:
                rows.append((i,sill,head))
        if family not in ("retail shop","retail strip") or entry:
            windows=_panes(edge,axis if entry else None,span,rows,family,kit)
    crown=False
    if front:
        crown=upper_trim(use,edge,wall_top,group,face)
    if not (entry or doors or windows or crown):
        return None
    asset_ids.update(window["kit"] for window in windows if "kit" in window)
    return {"edge":edge,"family":family,"entry":entry,"windows":windows,"serviceDoors":doors,
            "trimBand":crown,"kitParts":sorted(asset_ids),"source":use.basis,"site":use.site,
            "joinery":"inferred metric fittings on the retained shell"}


def dress(use,tags,edges,entrances,mapped_points,top,floors,group,face,*,approach,datum,service):
    """Select a real wall before proposing joinery. Site boundaries stay at grade."""
    recognized_public=(tags.get("access") not in _PRIVATE and tags.get("entrance") not in _PRIVATE
                       and all(tags.get(k)!="no" for k in ("doors","building:doors")))
    public=[edge for edge,(front,party) in edges.items() if front and not party
            and any(r-l>=2.2 for l,r in clearance.exposed_spans(edge))]
    primary=max(public,key=lambda e:(bool(entrances.get(e)),math.dist(*e)),default=None)
    candidates=sorted(public,key=lambda e:(e!=primary,-math.dist(*e)))[:4] if use.family=="school" else [primary] if primary else []
    if use.family=="storage row":
        candidates=[edge for edge,(_,party) in edges.items() if not party and math.dist(*edge)>=10]
        candidates=sorted(candidates,key=lambda e:-math.dist(*e))[:4]
    result=[]
    for edge in candidates:
        axis=sill=None
        observed=False
        if recognized_public and edge==primary and use.family!="storage row":
            line=LineString(edge)
            axes=entrances.get(edge,[])
            paired=[u for u in axes if any(line.interpolate(u).distance(p)<.12 for p in mapped_points)]
            # A mapped approach can establish a generic public entrance, but
            # claims from another tenant or another wall must stay with them.
            if not axes and use.family in ("school","mall","big-box retail"):
                axes=[line.length*.5]
            for u in paired or axes:
                half=1.37 if use.family in ("school","mall","big-box retail") else .8
                if not half+.18<=u<=line.length-half-.18:
                    continue
                samples=[approach(edge,u+d) for d in (-half+.42,0,half-.42)]
                if any(v is None for v in samples) or max(samples)-min(samples)>.09:
                    continue
                y=samples[1]-datum
                if not -.20<=y<=.38:
                    continue
                axis,sill,observed=u,y,u in paired
                break
        row=emit(use,edge,top,floors,group,face,axis=axis,sill=sill,front=edge in public,
                 service=service if use.family=="storage row" else None,entry_mapped=observed)
        if row:
            if row["entry"]:
                row["entry"].update(basis="mapped entrance" if observed else "inferred from rendered sidewalk approach",
                                    approach="grade and continuous approach checked")
            result.append(row)
    return result


def public_portals(use, tags, edges, entrances, eaves, datum, approach, ground, blocked, group, face):
    """Build an entrance headhouse on an independently mapped public bay."""
    if use.family not in ("mall", "big-box retail", "retail strip") or any(
            tags.get(key) == "no" for key in ("entrance", "door", "doors", "building:doors")):
        return []
    out = []
    for edge, axes in entrances.items():
        if edge not in edges or edges[edge][1]:
            continue
        wall = Elevation(edge, group, face)
        exposed = clearance.exposed_spans(edge)
        owned = []
        for axis in sorted(set(axes)):
            width = max((min(axis-lo, hi-axis) for lo, hi in exposed if lo < axis < hi), default=0.)
            half = min(4.6 if use.family == "mall" else 3.5, width-.19)
            if half < 2.10 or any(abs(axis-u) < half+w+.25 for u,w in owned):
                continue
            y = approach(edge, axis)
            if y is None:
                continue
            sill = y-datum
            left, right = axis-half, axis+half
            underside = max(sill+3.05, clearance.aperture_head(edge,left,right)+.15)
            roof = underside+.65
            crown = min(eaves[edge]-.12,roof+(1.18 if use.family=="mall" else .80))
            if crown < roof+.26 or clearance.opening_conflict(edge,left,right,underside,crown):
                continue
            x,z = wall.a
            def point(u,d):
                return x+wall.dx*u+wall.dz*d, z+wall.dz*u-wall.dx*d

            reach = None
            for depth in (2.05, 1.42, .98):
                pad = Polygon([point(u,d) for u,d in ((left-.05,.015),(right+.05,.015),
                                                      (right+.05,depth+.05),(left-.05,depth+.05))])
                if not blocked(pad,datum+underside,datum+crown) and all(
                        datum+underside-ground(*p) >= 2.48
                        for p in (*pad.exterior.coords,point(axis,depth))):
                    reach = depth
                    break
            if reach is None:
                continue
            owned.append((axis, half))
            clearance.reserve(edge,"public entry portal cover",left,right,underside,crown)
            # Closed rain canopy: metal roof and drip edge over a pale masonry
            # fascia, with a thinner return and underside visible along the walk.
            wall.closed_blocks = True
            wall.collision = True
            with awning_space.fabric():
                wall.block(left,right,underside,underside+.14,-.035,reach,"metal")
                wall.block(left,right,underside+.14,underside+.53,-.035,reach-.055,"castconcrete")
                wall.block(left-.045,right+.045,underside+.53,underside+.65,-.052,reach+.045,"metal")
                wall.block(left+.10,right-.10,roof,crown-.115,-.052,.41,"cutstone")
                wall.block(left+.045,right-.045,crown-.115,crown,-.052,.475,"metal")
            wall.collision = False
            for l,r in ((left+.015,left+.43),(right-.43,right-.015)):
                if not clearance.opening_conflict(edge,l,r,sill,underside-.03):
                    clearance.reserve(edge,"public portal masonry jamb",l,r,sill,underside-.03)
                    wall.block(l,r,sill,underside-.032,.005,.17,"cutstone")
                    wall.block(l,r,sill,sill+.29,.171,.204,"castconcrete")
            inner = min(1.38,half*.58)
            door = False
            head = sill+2.45
            if not clearance.opening_conflict(edge,axis-inner-.11,axis+inner+.11,sill-.035,head+.10):
                clearance.reserve(edge,"mapped public portal door",axis-inner-.11,axis+inner+.11,sill-.035,head+.10)
                wall.block(axis-inner,axis+inner,sill,head,.008,.037,_GLASS)
                for u in (axis-inner-.05,axis-.023,axis+inner-.005):
                    wall.block(u,u+.055,sill,head,.036,.089,_FRAME)
                wall.block(axis-inner-.05,axis+inner+.05,head-.055,head+.021,.036,.10,_FRAME)
                wall.block(axis-inner+.12,axis+inner-.12,sill+.91,sill+.96,.037,.107,_FRAME)
                door = True
            glass = []
            if all(tags.get(key) != "no" for key in ("windows","building:windows")):
                for l,r in ((left+.47,axis-inner-.19),(axis+inner+.19,right-.47)):
                    span = clearance.free_span(edge,l,r,sill+.58,underside-.12,minimum_width=.47)
                    if span is None:
                        continue
                    l,r = span
                    wall.block(l,r,sill+.64,underside-.16,.008,.039,_GLASS)
                    wall.block(l,r,sill+.58,sill+.64,.009,.12,"cutstone")
                    for u in (l,(l+r)*.5-.022,r-.044):
                        wall.block(u,u+.044,sill+.64,underside-.16,.038,.087,_FRAME)
                    wall.block(l,r,underside-.20,underside-.13,.038,.09,_FRAME)
                    glass.append([round(l,3),round(r,3)])
            out.append(dict(edge=edge,axisM=round(axis,3),widthM=round(half*2,3),
                            headroomAtSillM=round(underside-sill,3),reachM=reach,crownM=round(crown,3),
                            sillY=round(y,3),doorLeafEmitted=door,glazingSpans=glass,
                            source="mapped public entrance with checked grade and approach",
                            finish="inferred pale masonry fascia, metal roof and framed glazing"))
    return out
