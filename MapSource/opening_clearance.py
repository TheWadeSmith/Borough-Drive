"""Wall-space reservations for independent joinery, structural and storefront passes."""
from collections import defaultdict
from functools import lru_cache
import math
import os
import csv

# Coordinates are in metres along the wall datum and above the base of the shell.
GAP = .025
_walls = defaultdict(list)
_building = None
_stats = {}
_trace = None


def begin(building):
    global _building, _stats, _trace
    _walls.clear()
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


def reserve(edge, feature, left, right, bottom, top):
    if right <= left or top <= bottom:
        return
    key, rect = rectangle(edge, left, right, bottom, top)
    retain(key, rect, feature)
    counts = _stats.setdefault("reserved", {})
    counts[feature] = counts.get(feature, 0)+1


def window(edge, left, right, bottom, top):
    """Test the entire frame, including extended sills, heads and shutters."""
    key, rect = rectangle(edge, left, right, bottom, top)
    l, r, b, t = rect
    conflict = "wall boundary" if left < -.001 or right > math.dist(*edge)+.001 or right <= left or top <= bottom else None
    if not conflict:
        conflict = next((feature for x,y,z,h,feature in _walls[key]
                         if l < y+GAP and r > x-GAP and b < h+GAP and t > z-GAP), None)
    if conflict:
        counts = _stats.setdefault("withheld", {})
        counts[conflict] = counts.get(conflict, 0)+1
        return False
    retain(key, rect, "window")
    _stats["windows"] = _stats.get("windows", 0)+1
    return True


def free_span(edge, left, right, bottom, top, *, minimum_width=.42):
    """Fit an opening into the widest uninterrupted horizontal part of its own bay."""
    key, off, sign = axis(tuple(edge[0]), tuple(edge[1]))
    intervals = [(max(0.,left), min(math.dist(*edge),right))]
    for x,y,b,t,_ in _walls[key]:
        if top <= b-GAP or bottom >= t+GAP:
            continue
        lo, hi = sorted(((x-off)*sign,(y-off)*sign))
        lo -= GAP+.001
        hi += GAP+.001
        pieces = []
        for l,r in intervals:
            if l < lo: pieces.append((l,min(r,lo)))
            if r > hi: pieces.append((max(l,hi),r))
        intervals = pieces
    if intervals:
        l,r=max(intervals,key=lambda v:v[1]-v[0])
        if r-l >= minimum_width and window(edge,l,r,bottom,top):return l,r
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
