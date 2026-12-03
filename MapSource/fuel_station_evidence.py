"""Verified fuel-station appearance and conservative footprint association."""
from dataclasses import dataclass
from math import dist

from shapely.geometry import LineString, Point, Polygon
from shapely.ops import unary_union
from shapely.strtree import STRtree


@dataclass(frozen=True)
class Profile:
    name: str
    store_id: str
    source: str
    photo: str
    address: str
    parcel_ids: tuple
    facade_coat: str
    panel_palette: tuple
    display_asset: str
    flat_roof_height_m: float
    rejected_municipal_peak: tuple
    asphalt_parking_record: str


PROFILES = {
    "966565126": Profile(
        "A-1 Choice", "966565125",
        "https://www.mdlottery.com/wp-content/uploads/2026/10/ADA-Compliant-Retailer-List-October-2026.pdf#page=6",
        "https://www.loopnet.com/Listing/300-S-Jefferson-St-Frederick-MD/19105471/",
        "300 South Jefferson Street", ("1102022052", "1102022036"), "8d6350", ("#e3bb45", "#25427b"),
        "detail.corbin-fuel-glazing", 4.20, ("47706", 6.37), "128660",
    ),
}

# Snapshot of adjacent forecourt and shop parcels verified against the two
# independent mapped footprints. Frederick County Parcel MapServer, layer 0.
PARCELS = {
    "1102022052": ((-77.42560889, 39.40885395), (-77.42585309, 39.40912424),
                   (-77.42617914, 39.40895818), (-77.42593540, 39.40868839)),
    "1102022036": ((-77.42610501, 39.40860470), (-77.42596466, 39.40867395),
                   (-77.42593540, 39.40868839), (-77.42617914, 39.40895818),
                   (-77.42636199, 39.40886820), (-77.42613121, 39.40859177)),
}

PARCEL_SOURCE = "https://fcgis.frederickcountymd.gov/server/rest/services/Basemap/Parcels/MapServer/0"

GERMANTOWN_STORE = "169294738"
GERMANTOWN_DRIVE = "169294743"
GERMANTOWN_ENTRANCE = "1804609240"
GERMANTOWN_MODEL = "detail.gluttonia-three-island-canopy"
GERMANTOWN_OPERATOR = "https://www.7-eleven.com/locations/md/germantown/21040-henderson-corner-rd-34140"
GERMANTOWN_PLAN = "https://montgomeryplanningboard.org/agenda/2009/documents/20090212_ser_henderson_corner.pdf#page=2"
GERMANTOWN_CLEARANCE = 14.5*.3048
GERMANTOWN_FASCIA = 4*.3048


def germantown_canopy(key,tags):
    return (str(key)=="169294737" and tags.get("brand:wikidata")=="Q259340"
            and tags.get("addr:housenumber")=="21040"
            and tags.get("addr:street","").casefold()=="henderson corner road")


def reviewed_canopy_islands(supports,center,axis,width,depth,roof,yard,keepout):
    """Fit all nine donor supports onto three islands outside mapped travel."""
    if not (25<=width<=28 and 10<=depth<=12) or len(supports)!=9:
        return ()
    across=(-axis[1],axis[0])
    def world(x,z):
        return (center[0]+axis[0]*x+across[0]*z,
                center[1]+axis[1]*x+across[1]*z)
    envelope=Polygon([world(x*width,z*depth) for x,z in ((-.5,-.5),(.5,-.5),(.5,.5),(-.5,.5))])
    if roof.symmetric_difference(envelope).area>roof.area*.045:
        return ()
    layout=[]
    for i in range(0,9,3):
        row=sorted(supports[i:i+3],key=lambda bounds:bounds[1])
        x=sum((a+c)/2 for a,_,c,_ in row)*width/3
        half=max(.70,max(max(abs(a*width-x),abs(c*width-x)) for a,_,c,_ in row)+.13)
        z0=min(b for _,b,_,_ in row)*depth-.14
        z1=max(d for _,_,_,d in row)*depth+.14
        island=Polygon([world(x+sign*half,z) for sign,z in ((-1,z0),(1,z0),(1,z1),(-1,z1))])
        if (half>.94 or not roof.covers(island) or not yard.covers(island)
                or not keepout.disjoint(island.buffer(.18))):
            return ()
        pads=[]
        for lower,upper in zip(row,row[1:]):
            clear_span=(upper[1]-lower[3])*depth
            if clear_span<1.7:
                return ()
            pads.append(world(x,(lower[3]+upper[1])*depth/2))
        layout.append((island,world(x,(z0+z1)/2),half*2,z1-z0,pads))
    return layout


def mapped_fuel_canopy(tags):
    """An explicitly mapped open fuel roof owns a canopy, not an enclosed shell."""
    return (tags.get("amenity")=="fuel" and
            (tags.get("building") in ("roof","canopy","pavilion") or tags.get("building:part")=="roof"))


def fallback_canopy_levels(tags, *, default=2.55):
    """Use the mapped structure when it cannot serve a generated forecourt."""
    from carriageways import measured_width
    low=measured_width(tags.get("min_height"))
    top=measured_width(tags.get("height"))
    if top is not None:
        # An inverted pair cannot determine the slab; retain the mapped top.
        return (low if low is not None and .12<=top-low<=1.6 else max(.10,top-.24),top)
    if low is None:
        signed=measured_width(tags.get("maxheight"))
        low=max(2.55,signed) if signed is not None else default
    return low,low+.24


def profile_for(key, tags):
    profile = PROFILES.get(str(key))
    if profile and tags.get("name", "").strip().casefold() == profile.name.casefold():
        return profile
    return None


def storefront_roof_height(profile, explicit_height, surveyed_height, lidar_height, municipal, overture):
    """Use an independent building height when the photo only settles the roof form."""
    rejected=None
    if municipal and (str(municipal[1]),round(municipal[0],2))==profile.rejected_municipal_peak:
        rejected=dict(source="Frederick County roof footprint",feature=municipal[1],
                      heightMetres=round(municipal[0],3),
                      reason="matched peak reproduced the sloping roof contradicted by the storefront photograph")
    if explicit_height or (surveyed_height is not None and lidar_height is None and rejected is None):
        return None,None,rejected
    if isinstance(overture,(float,int)) and 2<=overture<=500:
        return overture,"Overture building height",rejected
    return profile.flat_roof_height_m,"estimated from storefront photograph",rejected


def curated_parcels(profile, origin, scale, roof, store):
    if profile is None or roof is None or store is None:
        return None
    merged = unary_union([
        Polygon([((lon-origin[0])*scale[0], (lat-origin[1])*scale[1])
                 for lon, lat in PARCELS[key]])
        for key in profile.parcel_ids
    ])
    if merged.geom_type == "Polygon" and merged.covers(roof.centroid) and merged.covers(store.centroid):
        return merged
    return None


def reviewed_forecourt_asphalt(stations, buildings, origin, scale, unspecified_parking):
    """Use the observed asphalt on reviewed parcels when the county says only paved."""
    reviewed=[]
    for key,tags,_,roof,_ in stations:
        profile=profile_for(key,tags)
        if not profile or profile.asphalt_parking_record not in unspecified_parking:
            continue
        store=next((p for bid,t,p in buildings if str(bid)==profile.store_id
                    and store_compatible(t,verified_or_roof=True)),None)
        parcel=curated_parcels(profile,origin,scale,roof,store)
        if parcel is None:
            continue
        footprint=unspecified_parking[profile.asphalt_parking_record]
        # The surveyed asphalt matches the site and its two short aprons
        # across the parcel line. Reject a substantially changed record.
        if (footprint.intersection(parcel).area>=.90*footprint.area
                and parcel.buffer(4).covers(footprint)):
            reviewed.append(footprint)
    return unary_union(reviewed) if reviewed else Polygon()


def store_compatible(tags, *, verified_or_roof=False):
    building = tags.get("building", "yes")
    use = tags.get("building:use", "")
    if (building not in ("yes", "commercial", "retail", "convenience")
            or use not in ("", "commercial", "retail", "convenience")
            or tags.get("amenity") or tags.get("office") or tags.get("healthcare")
            or tags.get("shop") not in (None, "", "convenience", "general")):
        return False
    positive = tags.get("shop") == "convenience" or "retail" in (building, use) or "convenience" in (building, use)
    return positive or verified_or_roof


def store_matches(stations, buildings, parcels):
    """Use specific evidence or a unique plausible shop on the same parcel."""
    if not stations:
        return {}
    by_id = {str(key): (key, geom, tags) for key, tags, geom in buildings}
    nearby_index = STRtree([geom for _, _, geom in buildings])
    result = {}
    for key, tags, point, roof, _ in stations:
        profile = profile_for(key, tags)
        owned_store = profile.store_id if profile else GERMANTOWN_STORE if germantown_canopy(key,tags) else None
        verified = by_id.get(owned_store) if roof is not None else None
        if (verified and verified[1].distance(roof) < 24 and verified[1].disjoint(roof)
                and store_compatible(verified[2], verified_or_roof=True)):
            result[key] = verified[:2]
            continue
        parcel = next((geom for geom, _ in parcels if geom.covers(point)), None)
        if roof is None and parcel is None:
            continue
        anchor = point if roof is None else roof
        nearby = []
        for i in nearby_index.query(anchor, predicate="dwithin", distance=27):
            bkey, info, geom = buildings[i]
            if (85 <= geom.area <= 1200 and geom.disjoint(anchor)
                    and store_compatible(info, verified_or_roof=roof is not None and parcel is not None)):
                nearby.append((bkey, geom, info))
        operator = tags.get("brand:wikidata")
        if roof is not None and operator and parcel is None:
            branded = [(bkey,geom) for bkey,geom,info in nearby
                       if info.get("brand:wikidata")==operator and store_compatible(info)
                       and geom.distance(roof)<24]
            if len(branded)==1:
                result[key] = branded[0]
                continue
        if parcel is not None:
            nearby = [(bkey, geom, info) for bkey, geom, info in nearby
                      if parcel.intersection(geom).area > geom.area*.75]
        else:
            nearby = [(bkey, geom, info) for bkey, geom, info in nearby if geom.distance(roof) < 12 and
                      store_compatible(info)]
        if len(nearby) == 1:
            result[key] = nearby[0][:2]
    return result


def shop_front(edges, target, entrances):
    """Choose a frontage facing the forecourt, preferring a mapped door on it."""
    options = []
    for edge in edges:
        a, b = edge
        span = dist(a, b)
        if span < 4:
            continue
        nx, nz = (b[1]-a[1])/span, (a[0]-b[0])/span
        mid = LineString(edge).centroid
        distance = mid.distance(target)
        if (target.x-mid.x)*nx + (target.y-mid.y)*nz < .55*distance:
            continue
        doors = entrances.get(edge, ())
        at = min(doors, key=lambda u: LineString(edge).interpolate(u).distance(target)) if doors else span/2
        options.append((not bool(doors), distance, -span, edge, at))
    return min(options)[-2:] if options else None


def fuel_display(emit, donor, kit, left, right, bottom, top, frame):
    """Fit one adapted display assembly inside its already checked aperture."""
    sill = bottom + .16
    head = min(sill + 1.80, top - .12)
    if not 2.0 <= right-left <= 4.2 or not .85 <= head-sill <= 1.85:
        return None
    rear_depth = -.06
    from elevation_plan import DISPLAY_BACK_FINISH
    # Keep the frame at the opening. Set the rear pane just ahead of the
    # common display backing, behind its shelf and products.
    if not emit(kit, donor, left, right, sill, head, rear_depth, frame=frame,
                glass=(DISPLAY_BACK_FINISH,-.885)):
        return None
    kit.block(left,right,bottom,sill,-.19,.018,frame)
    kit.block(left,right,head,top,-.19,.018,frame)
    return dict(fromM=round(left,3), toM=round(right,3), sillM=round(sill,3), headM=round(head,3))


def fascia_backing(kit, sign, ground):
    """Support the sign in front of the full opaque shop head and trim."""
    half_width = sign["w"]/2
    mid = kit.span/2
    height = sign["y"]-ground
    half_height = sign["h"]/2
    kit.block(mid-half_width,mid+half_width,height-half_height,height+half_height,
              .02,.55,((222,181,62),0))


def store_sign(profile, edge, key, source_key, elevation, wall_top):
    a, b = edge
    span = dist(a, b)
    nx, nz = (b[1]-a[1])/span, (a[0]-b[0])/span
    width = min(12., span*.86)
    return dict(
        x=(a[0]+b[0])/2+nx*.565, z=(a[1]+b[1])/2+nz*.565,
        y=elevation+min(3.84,wall_top-.44), nx=nx, nz=nz, w=width, h=.77,
        edge=edge, building=key, tenant=profile.name, tenantAddress=profile.address,
        sourceOsm="way/"+str(source_key), kind="convenience",
        referencePalette=profile.panel_palette, signReference=profile.photo,
        signBasis="photographed fascia palette and placement; name typeset",
    )
