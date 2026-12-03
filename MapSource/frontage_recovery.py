"""Recover an ordinary street entrance only when the frontage and grade support it."""
from dataclasses import dataclass
import math

from shapely.geometry import LineString, Point, Polygon

import opening_clearance as clearance
from frontage_evidence import street_key
from street_fronts import grade_doorway_has_room, stock_frontage_top
from residential_approach import SetbackFit


HOUSING = frozenset(("house","residential","detached","semidetached_house","terrace","apartments",
                     "row_house","townhouse","dormitory","bungalow","duplex"))
COMMERCIAL = frozenset(("retail","commercial","shop","office","hotel","restaurant","supermarket"))
CIVIC = frozenset(("school","college","university","hospital","public","civic","library","townhall",
                   "community_centre","church","place_of_worship","fire_station","train_station"))
SERVICE = frozenset(("garage","garages","shed","roof","service","warehouse","industrial","barn","farm_auxiliary",
                      "agricultural","greenhouse","silo","parking","carport","hangar","substation","ruins",
                      "construction","storage_tank","transformer_tower"))
ACCESSORY_BUILDINGS = frozenset(("shed","garage","garages","hut","service","kiosk","greenhouse","outbuilding","toilets"))
RESTRICTED = frozenset(("no","private","permit","employees","emergency","delivery","residents"))
ROAD_EXCLUSIONS = frozenset(("service","track","motorway","motorway_link","trunk_link","construction","proposed",
                              "path","steps","cycleway","bridleway"))
APPROACH = 1.20


def inactive_building(tags):
    states=("abandoned","disused","demolished","razed","ruins","construction")
    return (tags.get("building") in states or tags.get("building:condition") in states
            or any(tags.get(state)=="yes" or tags.get(state+":building") not in (None,"","no")
                   for state in states))


def occupied_public_place(tags):
    if (not public_access(tags) or tags.get("level","0") not in ("","0") or tags.get("location")=="underground"
            or inactive_building(tags)
            or tags.get("indoor") in ("room","corridor") or not tags.get("name")):
        return False
    return tags.get("amenity") in ("arts_centre","cinema","clinic","community_centre","dentist","doctors",
                                    "events_venue","library","social_centre","theatre","townhall")


def occupied_place_owners(solids,buildings,nodes,node_tags):
    """Only an interior point with one footprint owner can establish occupied use."""
    owners={}
    for node,tags in node_tags.items():
        if node in nodes and occupied_public_place(tags):
            hits=solids.query(Point(nodes[node]),predicate="within")
            if len(hits)==1:
                owners.setdefault(buildings[hits[0]][0],"node/"+node)
    return owners


def surveyed_frontage_use(record):
    """A parcel usage class alone cannot distinguish a shop from its storage shed."""
    if not record.get("source") or record.get("match") not in (
            "parcel point inside footprint","street address","municipal entrance address"):
        return None
    style=(record.get("style") or "").upper()
    if style.startswith(("WAREHOUSE","AUTO ","STORAGE","INDUSTRY","PARKING","UTILITY","AGRICULTURE")):
        return "service"
    if style.startswith(("OFFICE ","HOUSING ","STORE ","CARE ","REC CLUB HOUSE","REC FRATERNAL BUILDING",
                         "RESTAURANT","PUBLIC GOVERNMENT BUILDING","SCHOOL ")):
        return "occupied"
    return None


def public_access(tags):
    return not any(tags.get(key) in RESTRICTED for key in ("access","foot","entrance")) and tags.get("entrance") not in (
        "service","exit","emergency","staircase","garage","delivery","private")


def street_access(tags):
    return (public_access(tags) and tags.get("highway") not in ROAD_EXCLUSIONS and
            tags.get("level","0") in ("0","") and tags.get("layer","0") in ("0","") and
            tags.get("tunnel","no")=="no" and tags.get("bridge","no")=="no")


@dataclass(frozen=True)
class EntryFit:
    edge: tuple
    axis: float
    width: float
    sill: float
    approach: Polygon
    glazed: bool
    setback: SetbackFit | None = None

    def emit_record(self, record, threshold_run):
        record["entry"].update(status="inferred",axisM=round(self.axis,3),sillY=round(self.sill,3),
                               widthM=round(self.width,3),thresholdRunM=threshold_run,
                               clearApproachM=APPROACH,threshold="level low threshold")
        if self.setback:
            self.setback.record(record["entry"])
        for field in ("reason","withheldBy","setbackWithheldBy"):
            record["entry"].pop(field,None)


def assessment(owner,entry,windows,*,status="withheld",edge=None,street="",basis="",role="primary"):
    return dict(edge=edge,street=street,owner=owner,basis=basis,buildingRole=role,
                entry=dict(status=status,reason=entry),windows=dict(status=status,reason=windows))


def _road(index, at, normal, addresses):
    mid=Point(at)
    choices=[]
    for idx in index.streets.query(mid,predicate="dwithin",distance=26):
        _,tags,line,_,_=index.roads[idx]
        street=tags.get("name","")
        name=street_key(street)
        if not street_access(tags) or (addresses and name not in addresses):
            continue
        dest=line.interpolate(line.project(mid))
        distance=mid.distance(dest)
        if distance<1.3:
            continue
        nx,nz=normal
        direction=((dest.x-mid.x)*nx+(dest.y-mid.y)*nz)/distance
        if direction<.65:
            continue
        ray=LineString([(mid.x+nx*.08,mid.y+nz*.08),dest.coords[0]])
        if len(index.solids.query(ray,predicate="intersects")):
            continue
        choices.append((distance/direction,street))
    return min(choices,default=None)


def _fit(edge, lows, road, index, addresses, width, datum, top, ground, supports, blocked, glazed, stock_height, *, stock_bays=False):
    a,b=edge
    span=math.dist(a,b)
    tx,tz=(b[0]-a[0])/span,(b[1]-a[1])/span
    nx,nz=tz,-tx
    half=.5*width+.13
    evidence=set()
    unsupported_axes=[]
    for lo,hi in lows:
        if hi-lo < max(2.3,2*half+.18):
            continue
        center=(lo+hi)*.5
        # Try the existing bay rhythm, then a few bounded nearby stations.
        options=(center,center-(hi-lo)*.21,center+(hi-lo)*.21)
        if stock_bays:
            # Try the remaining ground-floor bay centres on the selected wall.
            # The outer edge of the stock threshold projects .24 m from the wall.
            count=max(1,min(12,round((hi-lo)/(3.2 if glazed else 2.6))))
            options=sorted((lo+(j+.5)*(hi-lo)/count for j in range(count)),key=lambda u:abs(u-center))
        for axis in options:
            if axis-half<lo+.095 or axis+half>hi-.095:
                continue
            def at(u,d):
                return a[0]+tx*u+nx*d,a[1]+tz*u+nz*d
            actual=_road(index,at(axis,0.),(nx,nz),addresses)
            if not actual or actual[1]!=road:
                continue
            approach=Polygon([at(axis+u,d) for u,d in ((-half,.06),(half,.06),(half,APPROACH),(-half,APPROACH))])
            if blocked(approach):
                evidence.add("physical approach blocked")
                continue
            walk=approach
            if stock_bays:
                # The collision threshold covers the toe. Require a continuous
                # full-width walk with overlap under the threshold at the joint.
                walk=Polygon([at(axis+u,d) for u,d in ((-half,.21),(half,.21),(half,APPROACH),(-half,APPROACH))])
            if not supports(walk):
                evidence.add("continuous rendered walk missing")
                unsupported_axes.append(axis)
                continue
            evidence.add("public walk fits")
            depths=(.06,.30,.70,APPROACH)
            y=[tuple(ground(*at(axis+u,d))+.120 for u in (-half,0.,half)) for d in depths]
            if any(max(run)-min(run)>.036 for run in y):
                evidence.add("cross slope exceeds fit")
                continue
            if any(abs(left-right)>(d2-d1)*.065+.005 for y1,y2,d1,d2 in zip(y,y[1:],depths,depths[1:])
                   for left,right in zip(y1,y2)):
                evidence.add("approach slope exceeds fit")
                continue
            # Keep the threshold close to the adjacent slab and above its high side.
            sill=max(y[0])+ .009
            if sill-min(y[0])>.025 or abs(ground(*at(axis,-.20))+.120-sill)>.065:
                evidence.add("threshold and backing grades differ")
                continue
            if sill-datum+2.27>min(top-.16,3.40):
                evidence.add("insufficient supported opening height")
                continue
            if stock_height is not None:
                stock_top=stock_frontage_top(stock_height)
                if stock_top-.19<2.82 or not grade_doorway_has_room(sill,datum+stock_top-.32):
                    evidence.add("insufficient stock portal headroom")
                    continue
            if clearance.opening_conflict(edge,axis-width*.5-.08,axis+width*.5+.08,sill-datum-.07,sill-datum+2.25):
                evidence.add("window, joinery or wall clearance conflict")
                continue
            return EntryFit(edge,axis,width,sill,approach,glazed),evidence,unsupported_axes
    return None,evidence,unsupported_axes


def assess(index,key,tags,use,family,edges,*,known_entries,protected,authored_entry,blank,
           ground,datum,face_top,supports,blocked,owner,preferred=None,stock_height=None,setback=None,reuse_setback=None,
           ordinary_infill=False,occupancy_evidence=None):
    """Return a face ledger and possibly one supported infill, with no geometry side effects."""
    active=tags.get("building:use") or use
    if (active in SERVICE or tags.get("building") in SERVICE or tags.get("building") in ACCESSORY_BUILDINGS
            or family=="warehouse" or tags.get("man_made") in ("water_tower","chimney","silo") or
            inactive_building(tags)):
        return assessment(owner,"service or non-occupied use","service or non-occupied use",status="not_applicable",role="outbuilding or service"),None
    if authored_entry:
        return assessment(owner,"existing sourced or fitted entrance owns this building",
                          "existing facade owner",status="unknown"),None
    if blank or not public_access(tags) or any(tags.get(k)=="no" for k in ("door","doors","building:doors","entrance")):
        return assessment(owner,"explicit negative, blank wall, or restricted access",
                          "explicit negative or existing owner" if blank else "existing window owner"),None
    if not index:
        return assessment(owner,"public circulation data unavailable","frontage unresolved",status="unknown"),None
    addresses=set(index.address_streets.get(key,()))
    if tags.get("addr:street") and tags.get("addr:housenumber"):
        addresses.add(street_key(tags["addr:street"]))
    use_supported=(active in HOUSING or active in COMMERCIAL or active in CIVIC or
                   family in ("house","row house","apartments","office","shop","shops below flats","civic hall","banking hall"))
    if not addresses and not use_supported and not (ordinary_infill and occupancy_evidence):
        return assessment(owner,"occupancy and public orientation unknown","use or exposure unknown",status="unknown"),None
    if len(addresses)>1:
        return assessment(owner,"multiple addressed streets need a resolved entry owner","street frontage ambiguous"),None
    # Stock relief opens behind the shell plane only on a full recessed face.
    if stock_height is not None and stock_height<3.2:
        return assessment(owner,"stock shell does not recess at this height","public wall unresolved"),None
    min_span=3. if stock_height is not None else 2.6
    if reuse_setback is not None:
        preferred=reuse_setback[0]
    candidates=[]
    for edge,val in edges.items():
        if val!=(True,False) or math.dist(*edge)<min_span or edge in protected or (preferred and edge!=preferred):
            continue
        top=face_top(edge)
        if top is None or top<2.65:
            continue
        a,b=edge;span=math.dist(a,b)
        nx,nz=(b[1]-a[1])/span,(a[0]-b[0])/span
        spans=[(lo,hi) for lo,hi in clearance.exposed_spans(edge) if hi-lo>=2.3]
        if not spans:
            continue
        lo,hi=max(spans,key=lambda s:s[1]-s[0])
        f=(lo+hi)*.5/span
        at=((1-f)*a[0]+f*b[0],(1-f)*a[1]+f*b[1])
        facing=_road(index,at,(nx,nz),addresses)
        if facing:
            candidates.append((facing[0],edge,facing[1],spans,top))
    if not candidates:
        return assessment(owner,"no unclaimed exposed wall on the public street","public wall unresolved"),None
    candidates.sort(key=lambda v:(v[0],v[1]))
    _,front,street,spans,top=candidates[0]
    basis="matched street address and public approach" if addresses else "public street and occupied use"
    if ordinary_infill and addresses:
        basis="matched street address and exposed public wall"
    if ordinary_infill and occupancy_evidence and not addresses and not use_supported:
        basis=occupancy_evidence+" and exposed public street"
    item=assessment(owner,"no supported low-grade threshold","no new windows confirmed",edge=front,street=street,basis=basis)
    if len(candidates)>1 and (candidates[1][0]-candidates[0][0]<2.25):
        item["entry"]["reason"]="more than one similarly supported street face"
        item["windows"]["reason"]="ambiguous public frontage"
        item["edge"]=None
        return item,None
    # An access-restricted/rear mapped node belongs to its old owner. A mapped public
    # front or *any* mapped location on this wall bars a duplicate inferred leaf.
    face_has_door=any(("door" in kind or "entrance" in kind or "portal" in kind) and
                      not any(word in kind for word in ("garage","vehicle","bulkhead","cellar"))
                      for *_,kind in clearance.features(front))
    if (known_entries.get(front) and reuse_setback is None) or face_has_door:
        item["entry"].update(status="unknown",reason="existing entry owner or mapped position")
        return item,None
    retail=active in ("retail","shop","supermarket","restaurant") or family in ("shop","shops below flats")
    if reuse_setback is not None:
        axis=reuse_setback[1]
        item["entry"].update(status="unknown",reason="existing inferred doorway retains its axis")
        if any(lo+.715<=axis<=hi-.715 for lo,hi in spans) and _road_for_axis(index,front,axis,street,addresses):
            fit,failures=_setback_fit(front,(axis,),width=.98,datum=datum,top=top,setback=setback)
            if fit:
                item["entry"].update(status="withheld",reason="retained doorway axis pending supported approach",retainedAxis=True)
                return item,fit
            item["entry"]["setbackWithheldBy"]=sorted(failures)
        return item,None
    fit,checks,unsupported_axes=_fit(front,spans,street,index,addresses,1.18 if retail else .98,datum,top,ground,supports,blocked,retail,stock_height)
    if ordinary_infill and stock_height is not None:
        item["exposedWindowFront"]=True
        if fit is None and not any(known_entries.values()):
            fit,extra,_=_fit(front,spans,street,index,addresses,1.18 if retail else .98,datum,top,
                             ground,supports,blocked,retail,stock_height,stock_bays=True)
            checks.update(extra)
    item["supportedPublicWalk"]="public walk fits" in checks
    if not fit:
        failures=checks-{"public walk fits"}
        if failures:
            item["entry"]["reason"]=sorted(failures)[0]
            item["entry"]["withheldBy"]=sorted(failures)
    if fit is None and setback is not None and unsupported_axes:
        fit,failures=_setback_fit(front, unsupported_axes, width=.98, datum=datum, top=top, setback=setback)
        if failures:
            item["entry"]["setbackWithheldBy"]=sorted(failures)
    return item,fit


def _road_for_axis(index, edge, axis, street, addresses):
    a,b=edge
    span=math.dist(a,b)
    tx,tz=(b[0]-a[0])/span,(b[1]-a[1])/span
    match=_road(index,(a[0]+tx*axis,a[1]+tz*axis),(tz,-tx),addresses)
    return match is not None and match[1]==street


def _setback_fit(edge, axes, width, datum, top, setback):
    failures=set()
    for axis in axes:
        plan,reason=setback(edge,axis,datum,top)
        if plan is None:
            failures.add(reason)
            continue
        if clearance.opening_conflict(edge,axis-width*.5-.08,axis+width*.5+.08,plan.sill-datum-.07,plan.sill-datum+1.89):
            failures.add("window, joinery or wall clearance conflict")
            continue
        return EntryFit(edge,axis,width,plan.sill,plan.approach,False,plan),set()
    return None,failures
