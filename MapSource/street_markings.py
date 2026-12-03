"""Lane dividers for detailed streets and municipal mesh pages."""
import math
from functools import lru_cache
from bisect import bisect_right
from itertools import accumulate
from shapely import STRtree
from shapely.geometry import LineString
from shapely.ops import substring
from carriageways import lane_offset, travel_direction
from street_infrastructure import us_edge_lines

def _lines(geometry):
    if geometry.geom_type=="LineString":
        yield geometry
    else:
        for part in getattr(geometry,"geoms",()):
            yield from _lines(part)

def _legacy_dividers(width,lanes,t,left_hand):
    one=bool(travel_direction(t))
    # Offset every divider by its actual share of the carriageway. Keep an
    # unsurveyed odd two-way layout free of invented opposing-lane assignments.
    offsets=[]
    if 2<=lanes<=10:
        if one:
            offsets=[(lane_offset(width,lanes,j),True) for j in range(1,lanes)]
        else:
            forward=t.get("lanes:forward","")
            backward=t.get("lanes:backward","")
            split=int(forward) if str(forward).isdigit() else lanes-int(backward) if str(backward).isdigit() else lanes//2 if lanes%2==0 else 0
            if 0<split<lanes:
                if left_hand:split=lanes-split
                offsets=[(lane_offset(width,lanes,j),j!=split) for j in range(1,lanes)]
    return offsets


def dividers(ls,width,lanes,t,left_hand,junction_cut,surface_roads):
    for offset,dash in _legacy_dividers(width,lanes,t,left_hand):
        for seg in _lines(ls.offset_curve(offset) if abs(offset)>.01 else ls):
            for j in range(0,max(1,math.ceil(seg.length)),9 if dash else 100000):
                stroke=substring(seg,j,min(seg.length,j+(3.2 if dash else 100000)))
                if stroke.length<.42:continue
                paint=stroke.buffer(.064 if dash else .078,cap_style=2).difference(junction_cut).intersection(surface_roads)
                if not paint.is_empty:yield paint,dash

# US customary dimensions in MUTCD Part 3. Offsets are positive to the
# left of the way's node order, including on ways carrying reverse traffic.
_LINE_WIDTH = .127
_HALF_PAIR = .127
_DASH = 3.048
_PERIOD = 12.192
_MAJOR = {"motorway", "trunk", "primary", "secondary", "tertiary"}
_UNPAVED = {"unpaved", "gravel", "fine_gravel", "compacted", "dirt", "earth",
            "ground", "grass", "grass_paver", "mud", "sand", "woodchips", "pebblestone"}


def unpainted_surface(tags):
    """Return true only for a mapped unpaved road surface."""
    return tags.get("surface") in _UNPAVED


def _lane_count(value):
    raw = str(value)
    return int(raw) if raw.isascii() and raw.isdigit() and len(raw) <= 2 else None


def _passing(tags):
    # These attributes describe passing in the direction of, or against, the
    # way. A missing permission is never evidence for a broken yellow line.
    general = tags.get("overtaking")
    forward = tags.get("overtaking:forward", general)
    backward = tags.get("overtaking:backward", general)
    return forward in ("yes", "both", "forward"), backward in ("yes", "both", "backward")


def _lane_change_barred(tags, direction, count, from_right):
    # change:lanes is ordered left-to-right from the driver's perspective.
    key = "change:lanes:forward" if direction == 1 else "change:lanes:backward"
    changes = tags.get(key, tags.get("change:lanes", "") if travel_direction(tags) else "")
    lanes = changes.split("|")
    if len(lanes) != count:
        return False
    left, right = lanes[count-from_right-1:count-from_right+1]
    return (left in ("no", "not_right", "only_left") and
            right in ("no", "not_left", "only_right"))


def _us_dividers(width, lanes, tags, left_hand):
    """Yield stripe offset, color, and broken-line flag for the known lane layout."""
    if not 2 <= lanes <= 14:
        return
    direction = travel_direction(tags)
    if tags.get("oneway") in ("reversible", "alternating"):
        return
    if direction:
        groups = [(direction, lanes)]
    else:
        if tags.get("highway", "").removesuffix("_link") not in _MAJOR:
            # A lane count describes capacity. Even a mapped two-lane local
            # street can be entirely unpainted.
            if not (tags.get("lane_markings") == "yes" or "overtaking" in tags or
                    any(k in tags for k in ("overtaking:forward", "overtaking:backward", "lanes:both_ways",
                                            "turn:lanes:both_ways")) or lanes >= 4 and "lanes" in tags):
                return
        turn = "right" if left_hand else "left"
        shared_turn = tags.get("turn:lanes:both_ways") == turn or tags.get("centre_turn_lane") == "yes"
        middle = _lane_count(tags.get("lanes:both_ways"))
        if (middle not in (None, 0) and not (middle == 1 and shared_turn)) or (shared_turn and middle == 0):
            return
        through = lanes - int(shared_turn)
        forward = _lane_count(tags.get("lanes:forward"))
        backward = _lane_count(tags.get("lanes:backward"))
        if forward is None and backward is None:
            if through % 2:
                return
            forward = backward = through // 2
        elif forward is None:
            forward = through - backward
        elif backward is None:
            backward = through - forward
        if min(forward, backward) < 1 or forward + backward != through:
            return
        groups = [(1, forward), (-1, backward)]
        if shared_turn:
            groups.insert(1, (0, 1))
        if left_hand:
            groups.reverse()

    index = 0
    for group_index, (sign, count) in enumerate(groups):
        if group_index:
            offset = lane_offset(width, lanes, index)
            previous = groups[group_index-1][0]
            if 0 in (sign, previous):
                # A two-way turn lane has the broken stripe on the inside.
                yield offset-_HALF_PAIR, "yellow", previous == 0
                yield offset+_HALF_PAIR, "yellow", sign == 0
            else:
                forward_pass, backward_pass = _passing(tags) if lanes == 2 else (False, False)
                if forward_pass and backward_pass:
                    yield offset, "yellow", True
                else:
                    yield offset-_HALF_PAIR, "yellow", forward_pass if previous == 1 else backward_pass
                    yield offset+_HALF_PAIR, "yellow", forward_pass if sign == 1 else backward_pass
        for divider in range(1, count):
            lane_from_right = divider if sign == 1 else count-divider
            solid = _lane_change_barred(tags, sign, count, lane_from_right)
            yield lane_offset(width, lanes, index+divider), "white", not solid
        index += count


def us_paint_allowed(tags):
    return (not unpainted_surface(tags) and tags.get("lane_markings") not in ("no", "none")
            and all(tags.get(k) not in ("no", "private") for k in ("access", "vehicle", "motor_vehicle", "motorcar"))
            and tags.get("service") not in ("parking_aisle", "driveway", "drive-through"))


def painted_lane_divisions(width,lanes,tags,left_hand,*,us):
    """Return lane boundaries without counting the two strokes of a paired stripe twice."""
    if not us:
        return tuple(offset for offset,_ in _legacy_dividers(width,lanes,tags,left_hand))
    if not us_paint_allowed(tags):
        return ()
    return tuple(sorted({lane_offset(width,lanes,round((offset/width+.5)*lanes))
                         for offset,_,_ in _us_dividers(width,lanes,tags,left_hand)}))


def _dashes(stripe):
    coords=list(stripe.coords)
    stations=[0.,*accumulate(math.dist(a,b) for a,b in zip(coords,coords[1:]))]
    def at(distance, index):
        if index==len(coords):
            return coords[-1]
        a,b=coords[index-1],coords[index]
        fraction=(distance-stations[index-1])/(stations[index]-stations[index-1])
        return (a[0]+(b[0]-a[0])*fraction, a[1]+(b[1]-a[1])*fraction)

    for dash in range(math.ceil(stations[-1]/_PERIOD)):
        lo=dash*_PERIOD
        hi=min(stations[-1],lo+_DASH)
        if hi-lo<=.01:
            continue
        first,last=bisect_right(stations,lo),bisect_right(stations,hi)
        yield LineString([at(lo,first),*coords[first:last],at(hi,last)])


@lru_cache(maxsize=32)
def _stripe_index(axis, offset, dashed):
    """Retain a bounded set of complete source-way stripes while adjacent pages render."""
    polygons=[]
    for stripe in _lines(axis.offset_curve(offset) if offset else axis):
        if stripe.is_empty or stripe.length<=.01:
            continue
        for span in (_dashes(stripe) if dashed else (stripe,)):
            polygons.append(span.buffer(_LINE_WIDTH/2,cap_style=2))
    return STRtree(polygons)


def road_markings(line, width, lanes, tags, left_hand, junction_cut, surface, *,
                  us, defer_surveyed_shoulders=False, edge_opening=None):
    """Paint U.S. roads on the complete input way, then clip to the owning road surface."""
    if not us:
        for polygon, dashed in dividers(line,width,lanes,tags,left_hand,junction_cut,surface):
            yield polygon, "white" if dashed or left_hand else "yellow"
        return
    if not us_paint_allowed(tags):
        return
    for offset, color, dashed in _us_dividers(width, lanes, tags, left_hand):
        index=_stripe_index(line,offset,dashed)
        for i in sorted(index.query(surface)):
            paint=index.geometries[i].difference(junction_cut).intersection(surface)
            if not paint.is_empty:
                yield paint, color
    yield from us_edge_lines(line,width,tags,junction_cut,surface,lanes=lanes,left_hand=left_hand,
                             defer_surveyed_shoulders=defer_surveyed_shoulders,edge_opening=edge_opening)
