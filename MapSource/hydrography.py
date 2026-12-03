"""Resolve OSM water polygons, open waterways and oriented coastline."""
from shapely.geometry import LineString, Point, Polygon
import math
from collections import defaultdict
from shapely.ops import polygonize, substring, unary_union
from shapely.strtree import STRtree


FLOW_WIDTHS = {"river": 8, "canal": 6, "stream": 2.2}


def open_waterway(tags):
    return (
        tags.get("tunnel", "no") == "no" and tags.get("covered", "no") == "no"
        and tags.get("intermittent") != "yes" and tags.get("indoor") != "yes"
        and tags.get("location") != "underground"
    )


def surface_water(tags):
    return (
        (tags.get("natural") == "water" or tags.get("waterway") == "riverbank"
         or tags.get("landuse") == "reservoir" or tags.get("leisure") == "swimming_pool"
         or tags.get("landuse") == "basin" and tags.get("basin") == "retention")
        and tags.get("amenity") != "fountain"
        and tags.get("location") != "underground" and tags.get("indoor") != "yes"
        and tags.get("covered", "no") == "no"
    )


def unpaved_stream_bank(floor,water,ocean,polygons,ways,nodes,protected):
    """Select dry ground where a modeled stream meets the unclassified base mesh."""
    if water.is_empty or floor.is_empty:
        return Polygon()
    still=unary_union([polygon for _,tags,polygon in polygons if surface_water(tags)
                       and (tags.get("water") in ("lake","pond","reservoir","basin","pool","lagoon")
                            or tags.get("landuse") in ("reservoir","basin")
                            or tags.get("leisure")=="swimming_pool")])
    inland=water.difference(ocean.union(still))
    if inland.is_empty:
        return Polygon()
    reaches=[]
    for tags,refs in ways.values():
        if tags.get("waterway") not in FLOW_WIDTHS or not open_waterway(tags):
            continue
        coords=[nodes[ref] for ref in refs if ref in nodes]
        if len(coords)>1:
            reaches.append(LineString(coords))
    if not reaches:
        return Polygon()
    streams=STRtree(reaches)
    # A waterbody touching the end of a centerline alone is not a stream bank.
    channels=[p for p in getattr(inland,"geoms",(inland,)) if p.geom_type=="Polygon"
              and any(p.intersection(reaches[i]).length>.25
                      for i in streams.query(p,predicate="intersects"))]
    if not channels:
        return Polygon()
    band=unary_union(channels).buffer(.65).intersection(floor)
    return band.difference(protected.union(still))


def water_areas(polygons, ways, nodes, view, roads, walks, *, separate_decks=False):
    areas=[p for _,t,p in polygons if surface_water(t)]
    mapped=unary_union(areas)
    mapped_holes = unary_union([Polygon(ring) for area in areas for ring in area.interiors]).difference(mapped)
    endpoints = defaultdict(list)
    coasts=[]
    bridges=[]
    for t,refs in ways.values():
        coast=t.get("natural")=="coastline"
        kind=t.get("waterway")
        bridge=t.get("bridge") not in (None,"no") and t.get("highway") in ("footway","path","pedestrian","cycleway","steps")
        if not (coast or bridge or kind in FLOW_WIDTHS):continue
        pts=[nodes[r] for r in refs if r in nodes]
        if len(pts)<2:continue
        line=LineString(pts)
        if not view.intersects(line):continue
        if coast:coasts.append(line)
        elif bridge:
            if not separate_decks:bridges.append(line.buffer(1.3))
        elif open_waterway(t):
            try:
                width = float(t.get("width", ""))
            except ValueError:
                width = FLOW_WIDTHS[kind]
            if not math.isfinite(width) or not .25 <= width <= 500:
                width = FLOW_WIDTHS[kind]
            radius = width / 2
            missing = line.difference(mapped)
            for span in getattr(missing, "geoms", (missing,)):
                if span.geom_type != "LineString" or span.length < .01:
                    continue
                # Extend inside the polygon just enough to join it. A gap here
                # formerly left a strip of dry land between mapped sources.
                a, b = sorted(line.project(Point(p)) for p in (span.coords[0], span.coords[-1]))
                connected = substring(line, max(0, a - .35), min(line.length, b + .35))
                areas.append(connected.buffer(radius, cap_style=2).difference(mapped_holes))
            for end in (pts[0], pts[-1]):
                if not mapped.covers(Point(end)):
                    endpoints[end].append(radius)
    for point, radii in endpoints.items():
        if len(radii) > 1:
            areas.append(Point(point).buffer(min(radii)).difference(mapped_holes))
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
