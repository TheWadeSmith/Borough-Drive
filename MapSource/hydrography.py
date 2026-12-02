"""Resolve OSM water polygons, open waterways and oriented coastline."""
from shapely.geometry import LineString, Point
import math
from shapely.ops import polygonize, unary_union


def water_areas(polygons, ways, nodes, view, roads, walks, *, separate_decks=False):
    areas=[p for _,t,p in polygons if (t.get("natural")=="water" or t.get("waterway")=="riverbank") and t.get("amenity")!="fountain" and t.get("location")!="underground" and t.get("indoor")!="yes"]
    mapped=unary_union(areas)
    coasts=[]
    bridges=[]
    for t,refs in ways.values():
        coast=t.get("natural")=="coastline"
        kind=t.get("waterway")
        bridge=t.get("bridge") not in (None,"no") and t.get("highway") in ("footway","path","pedestrian","cycleway","steps")
        if not (coast or bridge or kind in ("river","canal","stream")):continue
        pts=[nodes[r] for r in refs if r in nodes]
        if len(pts)<2:continue
        line=LineString(pts)
        if not view.intersects(line):continue
        if coast:coasts.append(line)
        elif bridge:
            if not separate_decks:bridges.append(line.buffer(1.3))
        elif t.get("tunnel","no")=="no" and t.get("covered","no")=="no" and not t.get("intermittent")=="yes":
            try:width=float(t.get("width",""))
            except ValueError:width={"river":8,"canal":6,"stream":2.2}[kind]
            areas.append(line.difference(mapped.buffer(.5)).buffer(width/2,cap_style=2))
    sea=[]
    if coasts:
        parts=polygonize(unary_union([view.boundary]+[line.intersection(view) for line in coasts]))
        for part in parts:
            # A dangling extract fragment cannot identify a water polygon. Require a
            # shared boundary with water on the right and land outside that face.
            classified=False
            for line in coasts:
                if part.boundary.intersection(line).length<.02:continue
                for a,b in zip(line.coords,list(line.coords)[1:]):
                    dx,dz=b[0]-a[0],b[1]-a[1];length=math.hypot(dx,dz)
                    if length<.02:continue
                    clipped=LineString((a,b)).intersection(view)
                    if clipped.length<.02:continue
                    mid=clipped.interpolate(.5,normalized=True)
                    ox,oz=.009*dz/length,-.009*dx/length
                    right=Point(mid.x+ox,mid.y+oz);left=Point(mid.x-ox,mid.y-oz)
                    if part.contains(right) and not part.covers(left):
                        sea.append(part);classified=True;break
                if classified:break
    sea=unary_union(sea)
    areas.append(sea)
    result=unary_union(areas).intersection(view).difference(roads).difference(unary_union(bridges+walks))
    print(f"Mapped open water: {result.area:,.0f} square metres in rendered bounds")
    return result,sea.intersection(result)
