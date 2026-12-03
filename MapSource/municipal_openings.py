"""Infer closed exterior joinery on complete occupied street-front shells in streamed town pages."""
import math
import struct

import numpy as np
import shapely
from shapely.geometry import LineString, Point, Polygon

from frontage_evidence import street_key
from frontage_recovery import inactive_building

# TWN6 stores one closed aperture at its measured wall axis. TownPages expands
# its frame, leaf or sash into one shared visual mesh, backed by the solid shell.
OPENING = struct.Struct("<7fB")
MAX_OPENINGS = 4096
PUBLIC_ROADS = {"residential", "living_street", "unclassified", "tertiary", "secondary", "primary", "minor"}
HOUSES = {"house", "detached", "semidetached_house", "terrace", "residential", "apartments"}
OCCUPIED = HOUSES | {"commercial", "office", "retail", "hotel", "public", "civic"}
SHOPS = {"shop", "restaurant", "cafe", "fast_food", "bakery", "bar", "pub", "bank", "pharmacy",
         "grocery", "supermarket", "clothing", "hairdresser", "convenience", "office", "lodging"}
SPECIAL = {"parking", "garage", "fuel", "worship", "place_of_worship", "monument", "museum", "tower"}


def frontage_barriers(ways, nodes, opening_nodes):
    lines = []
    for tags, refs in ways.values():
        if (tags.get("barrier") not in ("fence", "wall", "hedge", "guard_rail", "jersey_barrier")
                or tags.get("layer", "0") not in ("", "0") or tags.get("bridge") == "yes"):
            continue
        # A gap in source nodes must not create a straight fence across a street.
        for a, b in zip(refs, refs[1:]):
            if a in nodes and b in nodes:
                lines.append(LineString([nodes[a], nodes[b]]))
    for x, z, tags in opening_nodes:
        if tags.get("barrier") not in (None, "", "no", "entrance") and tags.get("layer", "0") in ("", "0"):
            lines.append(Point(x, z))
    return shapely.STRtree(lines)


def page_openings(candidates, shells, architecture, road_rows, land_use, addresses, pois, mask, paths, ramps, height,
                  fixtures=(), barriers=None):
    if not candidates or not road_rows:
        return [], {}
    roads = [(line, street_key(tags.get('name') or '')) for _, tags, line, _, _ in road_rows
             if tags.get("highway") in PUBLIC_ROADS and tags.get("access") not in ("no", "private")
             and tags.get("brunnel") not in ("bridge", "tunnel")
             and all(tags.get(k) in (None, "", "no", "0", 0) for k in ("bridge", "tunnel", "layer", "ramp"))]
    if not roads:
        return [], {}
    road_index = shapely.STRtree([line for line, _ in roads])
    furniture = shapely.STRtree(fixtures)
    walls = shapely.STRtree([poly for _, _, poly in shells])
    zones = shapely.STRtree([poly for _, _, poly in land_use])
    address_index = shapely.STRtree([geom for _, geom in addresses])
    poi_index = shapely.STRtree([geom for _, geom in pois])
    shapely.prepare(paths)
    shapely.prepare(mask)
    records = []
    totals = {"buildings": 0, "doors": 0, "windows": 0}

    for key, footprint, roof in candidates:
        _, props, poly = shells[key]
        # The shell key belongs to this page. A clipped vector part has no
        # reliable full-wall datum or axis: avoid assigning either cut edge.
        if (architecture[key].keys() != {"heightMetres"} or props.get("hide_3d") in (True, 1, "true", "yes")
                or props.get("building:part") not in (None, "", "no")
                or any(props.get(k) in ("private", "no") for k in ("access", "foot"))
                or inactive_building(props)
                or not 52 <= footprint.area <= 1600 or not mask.covers(footprint.buffer(1.6))):
            continue
        use = props.get("building", props.get("class", "yes"))
        if use not in OCCUPIED | {"yes", "building"}:
            continue
        named = set()
        for i in poi_index.query(poly, predicate="contains"):
            poi = pois[i][0]
            if not inactive_building(poi) and poi.get("access") not in ("private", "no"):
                named.update((poi.get("class"), poi.get("subclass")))
        if named & SPECIAL:
            continue
        address_ids = address_index.query(poly, predicate="covers")
        address_streets = {street_key(value) for i in address_ids if (value := addresses[i][0].get("addr:street"))}
        if props.get("addr:street"):
            address_streets.add(street_key(props["addr:street"]))
        if len(address_streets)>1:
            continue
        if use not in OCCUPIED and not named & SHOPS:
            # Only infer ordinary occupied use with an address on the shell or a
            # house-sized frontage in residential land use. Never infer from a
            # regional retail/industrial land polygon alone.
            zone = {land_use[i][1]["landuse"] for i in zones.query(poly.representative_point(), predicate="within")}
            if zone & {"industrial", "railway", "parking", "military", "cemetery", "pitch", "school"}:
                continue
            addressed = len(address_ids) > 0 or bool(props.get("addr:housenumber"))
            if not addressed and not ("residential" in zone and 82 <= poly.area <= 320):
                continue
        nearby = [j for j in walls.query(poly, predicate="intersects") if j != key]
        if any(poly.intersection(walls.geometries[j]).area > .12 for j in nearby):
            continue
        front = street_face(poly, key, road_index, walls, roads, address_streets)
        if front is None:
            continue
        a, tangent, normal, length = front
        doors = []
        # A door needs a whole level approach on the emitted walking surface.
        # Search actual stations on this selected wall; the lowest unbacked
        # building wall or a path on the rear cannot authorize the front door.
        stations = np.arange(1.0, length - .9, .65)
        door_permitted = all(props.get(k) != "no" for k in ("entrance","door","doors","building:doors"))
        for station in sorted(stations, key=lambda s: (abs(s - length * .5), s)) if door_permitted else ():
            p = a + tangent * station
            pad = Polygon([p + tangent * u + normal * v for u, v in
                           ((-.52, .04), (.52, .04), (.52, 1.31), (-.52, 1.31))])
            if (not paths.covers(pad) or ramps.intersects(pad) or len(furniture.query(pad, predicate='intersects'))
                    or (barriers is not None and len(barriers.query(pad, predicate='dwithin', distance=.13)))):
                continue
            xy = np.asarray([*list(pad.exterior.coords)[:-1], p + normal * .65])
            ground = np.asarray(height(xy[:, 0], xy[:, 1]))
            sill = float(max(ground)) + .24
            if np.ptp(ground) > .085 or sill + 2.25 > roof:
                continue
            doors.append((station, (*p, sill)))
            break
        house = use in HOUSES or (not named & SHOPS and poly.area < 320)
        batch = []
        style = 0 if house else 2
        spans = [(0., length)]
        if doors:
            axis, (x, z, sill) = doors[0]
            batch.append((x, sill, z, *normal, .94, 2.07, style + 1))
            spans = [(0., axis - .47), (axis + .47, length)]
        if all(props.get(k) != "no" for k in ("window","windows","building:windows")):
            for floor in range(4):
                for lo, hi in (spans if floor == 0 else [(0., length)]):
                    # Keep masonry beside the door and both corner jambs. Fit each
                    # remaining interval rather than losing a whole centered bay.
                    if hi-lo < 1.45:
                        continue
                    bays = min(8, max(1, int((hi-lo) / (3.0 if house else 3.6))))
                    pitch = (hi-lo) / bays
                    width = min(1.16 if house else 1.62, pitch - .72)
                    for bay in range(bays):
                        p = a + tangent * (lo + (bay + .5) * pitch)
                        bottom = float(height(np.asarray(p[0]), np.asarray(p[1]))) + 1.02 + 3.02*floor
                        if bottom + 1.27 <= roof - .28:
                            batch.append((p[0], bottom, p[1], *normal, width, 1.27, style))
        if batch and len(records) + len(batch) <= MAX_OPENINGS:
            records.extend(batch)
            totals["doors"] += len(doors)
            totals["windows"] += len(batch) - len(doors)
            totals["buildings"] += 1
    return records, totals


def street_face(poly, key, roads, walls, road_rows, address_streets):
    """Choose an original exterior edge with an unobstructed ray to a public street."""
    best = None
    coords = np.asarray(shapely.orient_polygons(poly).exterior.coords)
    for a, b in zip(coords, coords[1:]):
        edge = b - a
        length = math.hypot(*edge)
        if not 2.8 <= length <= 76:
            continue
        tangent = edge / length
        normal = np.array([tangent[1], -tangent[0]])
        mid = (a + b) / 2
        point = Point(mid)
        # A party wall at either jamb cannot be independently assigned a bay.
        frontage = LineString([a + tangent * .12 + normal * .2, b - tangent * .12 + normal * .2])
        if any(j != key for j in walls.query(frontage, predicate="intersects")):
            continue
        for j in roads.query(point, predicate="dwithin", distance=28):
            if address_streets and road_rows[j][1] not in address_streets:
                continue
            line = roads.geometries[j]
            closest = line.interpolate(line.project(point))
            v = np.array(closest.coords[0]) - mid
            distance = math.hypot(*v)
            if distance < 2.0 or np.dot(v, normal) < distance * .78:
                continue
            sight = LineString([mid + normal * .18, closest.coords[0]])
            if len(walls.query(sight, predicate="intersects")):
                continue
            score = (distance + 3 * (1 - np.dot(v, normal) / distance), *mid)
            if best is None or score < best[0]:
                best = score, (a, tangent, normal, length)
    return best[1] if best else None


def append_openings(stream, records):
    """Upgrade a completed TWN5 section only if the optional payload fits."""
    if not records or stream.tell() + 4 + OPENING.size * len(records) > 96 * 1024 ** 2:
        return False
    stream.write(struct.pack("<i", len(records)))
    stream.write(b"".join(OPENING.pack(*row) for row in records))
    stream.seek(0)
    stream.write(b"TWN6")
    stream.seek(0, 2)
    return True
