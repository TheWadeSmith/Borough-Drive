"""Lane dividers for detailed streets and municipal mesh pages."""
import math
from shapely.ops import substring

def _lines(geometry):
    if geometry.geom_type=="LineString":
        yield geometry
    else:
        for part in getattr(geometry,"geoms",()):
            yield from _lines(part)

def dividers(ls,width,lanes,t,left_hand,junction_cut,surface_roads):
    one=t.get("oneway") in ("yes","1","-1")
    # Offset every divider by its actual share of the carriageway. Keep an
    # unsurveyed odd two-way layout free of invented opposing-lane assignments.
    offsets=[]
    if 2<=lanes<=10:
        if one:
            offsets=[(width*(j/lanes-.5),True) for j in range(1,lanes)]
        else:
            forward=t.get("lanes:forward","")
            backward=t.get("lanes:backward","")
            split=int(forward) if str(forward).isdigit() else lanes-int(backward) if str(backward).isdigit() else lanes//2 if lanes%2==0 else 0
            if 0<split<lanes:
                if left_hand:split=lanes-split
                offsets=[(width*(j/lanes-.5),j!=split) for j in range(1,lanes)]
    for offset,dash in offsets:
        for seg in _lines(ls.offset_curve(offset) if abs(offset)>.01 else ls):
            for j in range(0,max(1,math.ceil(seg.length)),9 if dash else 100000):
                stroke=substring(seg,j,min(seg.length,j+(3.2 if dash else 100000)))
                if stroke.length<.42:continue
                paint=stroke.buffer(.064 if dash else .078,cap_style=2).difference(junction_cut).intersection(surface_roads)
                if not paint.is_empty:yield paint,dash
