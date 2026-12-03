"""Evidence-led ordinary detached homes for the eastern US."""
from dataclasses import dataclass
import math
import re

from shapely.geometry import LineString, Point, Polygon
from shapely.ops import nearest_points

RESIDENTIAL = {"house","residential","detached","semidetached_house","bungalow","cottage"}
MOBILE = {"mobile_home","manufactured_home","static_caravan"}
SIDING = {"wood","weatherboard","clapboard","siding","vinyl"}


@dataclass(frozen=True)
class Home:
    family: str
    basis: str
    finish: str | None
    roof_ratio: float
    tall_default: float
    bay_pitch: float
    porch: bool = False


def region(lon, lat, country):
    if country != "US":
        return None
    # Eastern CT/RI through mainland Maine. Leave the NYC commuter edge and
    # western inland boundary to their existing rules.
    if (-73.45 <= lon <= -66.85 and 41.22 <= lat <= 45.55
            or -70.9 <= lon <= -66.85 and 45.55 < lat <= 47.5):
        return "new england"
    # Atlantic Coastal Plain and the eastern Piedmont, excluding the Gulf and
    # subtropical Florida. The envelope selects defaults, not statutory regions.
    if (-82.7 <= lon <= -75.35 and 31.1 <= lat < 37.55
            and lon >= -82.7+(lat-32)*.23):
        return "atlantic south"
    return None


def mapped_mobile(tags):
    return tags.get("building") in MOBILE or tags.get("building:use") in MOBILE


def story_count(value):
    match=re.match(r"\s*(\d+(?:\.\d+)?)",str(value or ""))
    if not match:return None
    floors=float(match[1])
    # MassGIS Salem records can carry an attic suffix instead of a fraction.
    return floors+(.5 if str(value)[match.end():].strip().upper() in ("A","H") else 0)


def assessor_dimensions(storeys, roof_shape, roof_height, roof_ratio):
    """Estimate an envelope from full floors and occupied attic separately."""
    eave=math.floor(storeys)*2.95+.24
    attic=storeys-math.floor(storeys)
    if roof_shape=="flat":
        return eave,0
    rise=roof_height if roof_height>0 else max(attic*3.6,min(2.4,eave*roof_ratio/(1-roof_ratio)))
    return eave,rise


def choose(area, use, tags, assessment, historic, footprint, material, retail, shared):
    if not area or retail or footprint.is_empty:
        return None
    rect=list(footprint.minimum_rotated_rectangle.exterior.coords)
    if len(rect)!=5:return None
    short,long=sorted(math.dist(*pair) for pair in zip(rect,rect[1:]))[::2]
    if not short or footprint.area/(short*long)<.61:
        return None
    mobile=mapped_mobile(tags)
    if mobile and not shared and 28 <= footprint.area <= 210 and long/short >= 1.45:
        finish="bevelsiding" if not material or material in SIDING else "metal" if material in ("aluminum","aluminium","steel","metal") else None
        return Home("manufactured home","mapped mobile or manufactured dwelling; dimensions inferred where absent",
                    finish,.12,3.1,3.35)
    if (use not in RESIDENTIAL or shared or not 48 <= footprint.area <= 275
            or any(tags.get(k) for k in ("amenity","tourism","office","shop"))):
        return None
    siding=material in SIDING or not material
    exterior="commonbrick" if material=="brick" else "bevelsiding" if siding else None
    style=" ".join(str(v) for v in (tags.get("building:architecture"),tags.get("_assessorStyle"),historic.get("style_prim")) if v).lower()
    floors=story_count(tags.get("building:levels") or tags.get("_assessorStoreys") or assessment.get("storeys"))
    time=historic.get("date_combo") or tags.get("start_date") or assessment.get("yearBuilt")
    date=re.search(r"\b(?:17|18|19|20)\d\d\b",str(time))
    year=int(date[0]) if date else None
    roof=tags.get("roof:shape")
    if area=="new england":
        if re.search(r"\bcape(?: cod)?\b",style) and long/short<=2.25 and roof in (None,"gabled","gambrel"):
            return Home("cape house","documented house style and compact footprint",exterior,.35,5.8,2.45)
        if ("federal" in style or year is not None and 1780<=year<=1835 and floors in (2,2.5)) and roof in (None,"gabled","hipped"):
            basis="documented Federal-style house" if "federal" in style else "Federal-period dwelling; joinery inferred"
            return Home("federal-period house",basis,exterior,.19,7.8,2.55)
        return Home("new england vernacular house","residential use and regional fallback",exterior,.25,6.8,3)
    cottage=(siding and footprint.area<=165 and long/short<=2.25 and roof in (None,"gabled","hipped")
             and (use in ("bungalow","cottage") or floors is not None and 1<=floors<=1.5))
    if cottage:
        return Home("southern cottage","low-rise detached dwelling with eligible proportions",exterior,.24,5.25,2.8,True)
    return Home("atlantic southern vernacular house","residential use and regional fallback",exterior,.22,7.1,3.0)


def porch_style(tags, material, home, regional):
    """Use the residence and mapped joinery to select a compatible porch."""
    wood=(tags.get("porch:material") in SIDING or material in SIDING or
          home is not None and home.family=="southern cottage" or
          regional is not None and regional.get("family")=="clapboard porch house")
    turned=tags.get("porch:columns")=="turned"
    if not turned and tags.get("porch:columns") not in ("square","metal") and home is not None:
        turned=home.family=="federal-period house" and wood
    return dict(wood=wood,turned=turned,rails=tags.get("porch:railings")!="no",
                lattice=wood and tags.get("porch:skirting")!="no",
                square=tags.get("porch:columns")=="square")


def porch_outline(edge, door, setback, run):
    """Plan the full eave/deck footprint before collision or decoration is emitted."""
    a,b=edge
    span=math.dist(a,b)
    depth=min(1.72,setback-2.0,run)
    if span<5 or depth<.88 or not .79<=door<=span-.79:
        return None
    dx,dz=(b[0]-a[0])/span,(b[1]-a[1])/span
    left,right=.28,span-.28
    def point(u,d):return a[0]+dx*u+dz*d,a[1]+dz*u-dx*d
    outline=Polygon([point(l,d) for l,d in ((left-.15,.018),(right+.15,.018),
                                           (right+.15,depth+.14),(left-.15,depth+.14))])
    return left,right,depth,outline


def cottage_approach(edge, door, depth, walks, ground, deck_y, blocked):
    """Fit one full-width, gently graded route into an existing surface."""
    a,b=edge
    span=math.dist(a,b)
    dx,dz=(b[0]-a[0])/span,(b[1]-a[1])/span
    def point(u,d):
        return a[0]+dx*(door+u)+dz*d,a[1]+dz*(door+u)-dx*d

    start=Point(point(0,depth))
    hit=LineString([start,point(0,8)]).intersection(walks)
    if hit.is_empty:return None
    end=depth+start.distance(nearest_points(start,hit)[1])+.40
    half=.65
    # A small overlap survives footprint and float conversion at rotated deck edges.
    nose=depth-.035
    link=Polygon([point(u,d) for u,d in ((-half,nose),(half,nose),(half,end),(-half,end))])
    landing=Polygon([point(u,d) for u,d in ((-half,end-.22),(half,end-.22),(half,end),(-half,end))])
    if not walks.covers(landing) or blocked(link):return None
    count=max(2,math.ceil((end-depth)/.24))
    step=(end-depth)/count
    samples=[[ground(*point(u,depth+i*step)) for u in (-half,0,half)] for i in range(count+1)]
    # Allow a shallow deck lip. Check along and across the whole connector.
    if any(abs(deck_y-(h+.145))>.15 for h in samples[0]):return None
    if any(abs(a-b)>.22*step for row,next_row in zip(samples,samples[1:]) for a,b in zip(row,next_row)):return None
    if any(abs(a-b)>.14*half for row in samples for a,b in zip(row,row[1:])):return None
    return link
