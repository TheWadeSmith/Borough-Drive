"""OSM carriageways for municipal pages, preserving source identities at seams."""
from types import SimpleNamespace
from urllib.parse import urlencode

import numpy as np
from shapely.geometry import LineString, Point

from area_downloads import osm_document, ServiceError
from carriageways import Carriageways, MOTORWAYS, ROAD_TYPES
from road_grades import Road, road_admitted


def acquire(geo, load, activity):
    w,s,e,n=geo.bounds
    if (e-w)*(n-s)>1.2:
        activity("Municipal street identity extract is too broad; checking smaller road sources.")
        return None,None
    bbox=f"{s:.7f},{w:.7f},{n:.7f},{e:.7f}"
    classes="|".join(sorted(ROAD_TYPES))
    walk_types="footway|path|pedestrian|steps|cycleway"
    # Include real bridge portals and their immediately connected walking ways.
    # One aggregate request keeps page boundaries from becoming false abutments.
    walk_query=(f'way["bridge"]["highway"~"^({walk_types})$"]({bbox})->.walkbridges;'
                f'node(w.walkbridges)->.walknodes;way(bn.walknodes)["highway"~"^({walk_types})$"]->.walkjoins;')
    sports_query=f'way["leisure"="pitch"]({bbox});'
    site_query=(f'nwr["building"~"^(school|warehouse|mall|supermarket)$"]({bbox});'
                f'nwr["shop"~"^(mall|shopping_centre|storage_rental|self_storage)$"]({bbox});'
                f'nwr["amenity"~"^(school|college|university)$"]({bbox});'
                f'nwr["landuse"="depot"]({bbox});')
    fuel_query=(f'nwr["amenity"="fuel"]({bbox})->.fuel;'
                'nwr["building"~"^(roof|canopy)$"](around.fuel:32)->.fuelcovers;'
                'nwr["building:part"="roof"](around.fuel:32)->.fuelparts;')
    query=f'[out:xml][timeout:25];{walk_query}{fuel_query}(.walkbridges;.walkjoins;.fuel;.fuelcovers;.fuelparts;{sports_query}{site_query}way["highway"~"^({classes})$"]({bbox});rel["type"="restriction"]({bbox});way["barrier"~"^(guard_rail|jersey_barrier|barrier_block|fence|wall)$"]({bbox}););(._;>>;);out body;'
    for service in ("https://overpass-api.de/api/interpreter","https://overpass.private.coffee/api/interpreter"):
        url=service+"?"+urlencode({"data":query})
        try:
            doc=load(url,32<<20,osm_document)
            if doc.find("way") is not None:
                return doc,url
        except ServiceError:
            continue
    activity("The full municipal road source is unavailable; checking smaller road sources.")
    return None,None


def network(osm, origin, scale, perimeter, us=False, *, left_hand=False):
    def tags(element):
        return {p.get("k"):p.get("v") for p in element.findall("tag")}
    nodes={n.get("id"):((float(n.get("lon"))-origin[0])*scale[0],(float(n.get("lat"))-origin[1])*scale[1])
           for n in osm.iter("node")}
    node_tags={n.get("id"):tags(n) for n in osm.iter("node") if n.find("tag") is not None}
    ways={w.get("id"):(tags(w),tuple(n.get("ref") for n in w.findall("nd"))) for w in osm.iter("way")}
    inventory=SimpleNamespace(polygons=[],width=lambda tags,line:None)
    carriage=Carriageways(ways,nodes,node_tags,[],inventory)
    bounds=perimeter.buffer(75)
    rows=[]
    lanes={}
    for key,(t,refs) in ways.items():
        if not road_admitted(t) or len(refs)<2 or not all(n in nodes for n in refs):
            continue
        line=LineString([nodes[n] for n in refs])
        if line.length<.25 or not bounds.intersects(line):
            continue
        surface,width,count=carriage.make(key,t,line,refs,nodes,us=us,left_hand=left_hand)
        if t.get("highway") in MOTORWAYS and not t.get("oneway"):
            t["oneway"]="yes"
        shape=surface.intersection(bounds)
        if shape.area>.01:
            rows.append(Road(key,t,refs,line,width,shape))
            lanes[key]=count
    return rows,ways,nodes,lanes,carriage.shoulders


def page_height(height, tracks, core_tracks, road_index, core):
    """Use the core's sampled profile at the exact seam and blend outwards."""
    known={}
    for key,points in core_tracks.items():
        if key not in road_index or len(points)<2:
            continue
        line=road_index[key].line
        d=[line.project(Point(x,z)) for x,z,_ in points]
        order=np.argsort(d)
        known[key]=(np.asarray(d)[order],np.asarray([h for _,_,h in points])[order])
    def at(key,x,z):
        profile=tracks.get(key)
        native=profile.height(x,z) if profile else float(height(np.asarray(x),np.asarray(z)))
        if key not in known:
            return native
        point=Point(x,z)
        blend=min(1.,core.distance(point)/60)
        if blend>=1.:
            return native
        line=road_index[key].line
        s,h=known[key]
        return float(np.interp(line.project(point),s,h))*(1-blend)+native*blend
    return at


def sample_page(road_at,key):
    def sample(x,z):
        return np.asarray([road_at(key,a,b) for a,b in zip(x,z)])
    return sample


def bridge_water_limits(roads, road_at, tracks, core_tracks, wet):
    """Constrain water against the rendered road profile over its wet overlap."""
    from shapely import get_coordinates
    from grade_separation import BRIDGE_SOFFIT_DEPTH

    for road in roads:
        if road.kind != "bridge" or not road.footprint.intersects(wet):
            continue
        overlap = road.footprint.intersection(wet)
        if overlap.area < .002:
            continue
        points = get_coordinates(overlap.segmentize(1.))
        projected = [road.line.project(Point(p)) for p in points]
        track = tracks.get(road.key)
        minimum, maximum = min(projected), max(projected)
        # Include native and core control points. The blended profile can
        # have a low point inside the overlap and not on its outline.
        candidates = [road.line.project(Point(x, z)) for x, z, _ in core_tracks.get(road.key, ())]
        if track is not None:
            candidates.extend(track.anchors)
        centers = (road.line.interpolate(at) for at in candidates if minimum <= at <= maximum)
        low = min(road_at(road.key, *p) for p in points)
        for center in centers:
            section = overlap.intersection(center.buffer(road.width + 2.))
            for point in get_coordinates(section.segmentize(1.)):
                low = min(low, road_at(road.key, *point))
            if overlap.covers(center):
                low = min(low, road_at(road.key, center.x, center.y))
        yield overlap, low - BRIDGE_SOFFIT_DEPTH - .15

def tunnel_water_covers(roads, road_at, openings, outer):
    """Keep enough solid roof above deep tunnel lanes under wet land."""
    from road_grades import ROAD_HEADROOM

    for road in roads:
        if road.kind != "underpass" or road.tags.get("tunnel") != "yes":
            continue
        closed=road.footprint.difference(openings.get(road.key,road.footprint)).intersection(outer)
        if not closed.is_empty:
            yield closed, lambda x,z,key=road.key:road_at(key,x,z)+ROAD_HEADROOM+.08
