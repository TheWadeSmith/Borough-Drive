"""Wall-space reservations for independent joinery, structural and storefront passes."""
from collections import defaultdict
from functools import lru_cache
import math
import os
import csv
from shapely import get_coordinates, get_parts
from shapely.geometry import Polygon

# Coordinates are in metres along the wall datum and above the base of the shell.
GAP = .025
_walls = defaultdict(list)
_building = None
_stats = {}
_trace = None
_solids = None
_owner = None
_roof_top = None
_base = 0.
_blank = False
ROOF_MARGIN = .15
_blocked = {}


def begin(building, solids=None, *, owner=None, blank=False, roof_top=None, base=0.):
    global _building, _stats, _trace, _solids, _owner, _blank, _roof_top, _base
    _walls.clear()
    _blocked.clear()
    _solids, _owner, _blank = solids, owner, blank
    _roof_top, _base = roof_top, base
    _building = building
    _stats = {"windows": 0, "withheld": {}, "reserved": {}}
    if _trace is None and os.environ.get("BOROUGH_OPENING_TRACE"):
        _trace = csv.writer(open(os.environ["BOROUGH_OPENING_TRACE"], "w", newline="", encoding="utf-8"))
        _trace.writerow(("building", "wall", "feature", "left", "right", "bottom", "top"))
    return _stats


@lru_cache(maxsize=4096)
def axis(a, b):
    length = math.dist(a, b)
    dx, dz = (b[0]-a[0])/length, (b[1]-a[1])/length
    sign = -1 if dx < -.000001 or (abs(dx) <= .000001 and dz < 0) else 1
    dx, dz = dx*sign, dz*sign
    key = (round(dx, 5), round(dz, 5), round(a[0]*dz-a[1]*dx, 2))
    return key, a[0]*dx+a[1]*dz, sign


def retain(key, rect, feature):
    _walls[key].append((*rect, feature))
    if _trace is not None:
        _trace.writerow((_building, repr(key), feature, *rect))


def rectangle(edge, left, right, bottom, top):
    key, offset, sign = axis(tuple(edge[0]), tuple(edge[1]))
    lo, hi = sorted((offset+sign*left, offset+sign*right))
    return key, (lo, hi, bottom, top)


def aperture_head(edge,left,right):
    """Highest registered opening across this portion of the current building wall."""
    key,(lo,hi,_,_)=rectangle(edge,left,right,0.,0.)
    return max((head for a,b,_,head,kind in _walls.get(key,())
                if a<hi+GAP and b>lo-GAP and any(word in kind for word in
                    ("window","door","entry","entrance","transom","display","glazing","sash"))),default=0.)


def reserve(edge, feature, left, right, bottom, top):
    if right <= left or top <= bottom:
        return
    key, rect = rectangle(edge, left, right, bottom, top)
    retain(key, rect, feature)
    counts = _stats.setdefault("reserved", {})
    counts[feature] = counts.get(feature, 0)+1


def _adjacent_spans(edge):
    # Test the outside of the oriented facade, leaving a small registration
    # tolerance at the wall. The projected spans can cover only part of a bay.
    if _solids is None:
        return ()
    edge = tuple(map(tuple,edge))
    if edge not in _blocked:
        a, b = edge
        length = math.dist(a, b)
        dx, dz = (b[0]-a[0])/length, (b[1]-a[1])/length
        strip = Polygon([(p[0]+dz*d, p[1]-dx*d) for p, d in
                         ((a,.025), (b,.025), (b,.58), (a,.58))])
        blocked = []
        for i in _solids.query(strip, predicate="intersects"):
            neighbor = _solids.geometries[i]
            # Covered arcades and recessed storefronts have a deliberately
            # inset facade inside the host footprint.
            if neighbor is _owner and neighbor.covers(strip):
                continue
            for part in get_parts(strip.intersection(neighbor)):
                if part.area < .0001:
                    continue
                positions = (get_coordinates(part)-(a[0],a[1])) @ (dx,dz)
                blocked.append((max(0., float(min(positions))-.015),
                                min(length, float(max(positions))+.015),neighbor))
        _blocked[edge] = tuple(blocked)
    return _blocked[edge]


def _subtract(intervals, lo, hi):
    return [(l, r) for start, end in intervals
            for l, r in ((start,min(end,lo)),(max(start,hi),end)) if r>l]


def exposed_spans(edge):
    """Wall spans with breathing room outside, independent of mapped joinery."""
    intervals = [(0., math.dist(*edge))]
    for lo,hi,_ in _adjacent_spans(edge):
        intervals = _subtract(intervals, lo, hi)
    return intervals


def attached(edge):
    return bool(_adjacent_spans(edge))


def fit_entry(edge, axis, half_width, left=0., right=None):
    """Move an inferred entry only within its facade or established shop unit."""
    if axis is None or not attached(edge):
        return axis
    right = math.dist(*edge) if right is None else right
    pad = half_width + GAP
    choices = [max(start+pad,min(end-pad,axis))
               for l,r in exposed_spans(edge)
               for start,end in [(max(l,left),min(r,right))]
               if end-start >= 2*pad]
    return min(choices,key=lambda u:abs(u-axis),default=None)


def upper_photo_start(edge):
    """A ground-obstructed wall needs a bounded roof before upper photography."""
    blocks = _adjacent_spans(edge)
    if not blocks or _roof_top is None:
        return None
    tops = [_roof_top(neighbor) for _,_,neighbor in blocks]
    if any(h is None for h in tops):
        return None
    return max(2.65, max(tops)-_base+ROOF_MARGIN)


def _window_blocks(edge, left, right, bottom, upper_clearance):
    for lo,hi,neighbor in _adjacent_spans(edge):
        if left >= hi+GAP or right <= lo-GAP:
            continue
        if upper_clearance is not None:
            world_base, roof_bound = upper_clearance
            roof = roof_bound(neighbor)
            if roof is not None and world_base+bottom >= roof+ROOF_MARGIN:
                continue
        yield lo,hi


def opening_conflict(edge, left, right, bottom, top, *, observed=False, upper_clearance=None):
    """Read current conflicts without registering or counting an opening."""
    key, rect = rectangle(edge, left, right, bottom, top)
    l, r, b, t = rect
    conflict = "wall boundary" if left < -.001 or right > math.dist(*edge)+.001 or right <= left or top <= bottom else None
    if not conflict:
        conflict = next((feature for x,y,z,h,feature in _walls.get(key,())
                         if l < y+GAP and r > x-GAP and b < h+GAP and t > z-GAP), None)
    if not conflict and _blank and not observed:
        conflict = "mapped blank wall"
    if not conflict and not observed:
        if next(_window_blocks(edge,left,right,bottom,upper_clearance),None) is not None:
            conflict = "adjacent building"
    elif not conflict and _roof_top is not None:
        for lo,hi,neighbor in _adjacent_spans(edge):
            if left >= hi+GAP or right <= lo-GAP:
                continue
            roof = _roof_top(neighbor)
            if roof is not None and _base+bottom < roof+ROOF_MARGIN:
                conflict = "adjacent building"
                break
    return conflict


def window(edge, left, right, bottom, top, *, observed=False, upper_clearance=None):
    """Test and register a window including its complete frame."""
    conflict=opening_conflict(edge,left,right,bottom,top,observed=observed,upper_clearance=upper_clearance)
    if conflict:
        counts = _stats.setdefault("withheld", {})
        counts[conflict] = counts.get(conflict, 0)+1
        return False
    key,rect=rectangle(edge,left,right,bottom,top)
    retain(key, rect, "window")
    _stats["windows"] = _stats.get("windows", 0)+1
    return True


def free_span(edge, left, right, bottom, top, *, minimum_width=.42, upper_clearance=None):
    """Fit an opening into the widest uninterrupted horizontal part of its own bay."""
    if _blank:return None
    key, off, sign = axis(tuple(edge[0]), tuple(edge[1]))
    intervals = [(max(0.,left), min(math.dist(*edge),right))]
    for lo,hi in _window_blocks(edge,left,right,bottom,upper_clearance):
        intervals = _subtract(intervals, lo-GAP-.001, hi+GAP+.001)
    for x,y,b,t,_ in _walls[key]:
        if top <= b-GAP or bottom >= t+GAP:
            continue
        lo, hi = sorted(((x-off)*sign,(y-off)*sign))
        lo -= GAP+.001
        hi += GAP+.001
        intervals = _subtract(intervals, lo, hi)
    if intervals:
        l,r=max(intervals,key=lambda v:v[1]-v[0])
        if r-l >= minimum_width and window(edge,l,r,bottom,top,upper_clearance=upper_clearance):return l,r
    return None


def cut_portals(rect, portals):
    """Cut an opaque frame, glazing pane or mullion around a doorway."""
    pieces=[rect]
    for dl,dr,db,dt in portals:
        result=[]
        for l,r,b,t in pieces:
            x,y=max(l,dl),min(r,dr)
            low,high=max(b,db),min(t,dt)
            if x>=y or low>=high:
                result.append((l,r,b,t))
                continue
            result.extend(q for q in ((l,x,b,t),(y,r,b,t),(x,y,b,low),(x,y,high,t))
                          if q[1]-q[0]>.005 and q[3]-q[2]>.005)
        pieces=result
    return pieces

def features(edge):
    key,offset,sign=axis(tuple(edge[0]),tuple(edge[1]))
    for lo,hi,b,t,kind in _walls.get(key,()):
        left,right=sorted(((lo-offset)*sign,(hi-offset)*sign))
        if right>0 and left<math.dist(*edge):yield left,right,b,t,kind

def openings(edge):
    return [(l,r,b,t) for l,r,b,t,k in features(edge)
            if k=="window" or any(word in k for word in ("entrance","door","projecting bay","portal"))]
