"""Reserve road-facing lots and street furniture footprints for the Modern City models."""
import math
import random
from zlib import crc32

from shapely import STRtree
from shapely.geometry import LineString, Point, Polygon
from shapely.ops import unary_union
from shapely.prepared import prep


# Dimensions in metres (frontage, height, depth), based on the imported models.
LOW = (("Building 01", 13.1, 5.1, 8.1), ("Building 03", 20.1, 6.2, 10.7),
       ("Building 05", 13.6, 5.2, 11.1), ("Building 11", 11.4, 6.6, 5.2),
       ("Building 12", 14.6, 5.5, 12.3), ("Building 20", 12.8, 8.4, 8.4))
MID = (("Building 22", 12.3, 12.7, 9.8), ("Building 24", 10.2, 13.7, 7.2))
TALL = (("Building 02", 10, 22.4, 7.1), ("Building 14", 9.9, 18, 10.2),
        ("Building 19", 12.8, 24.4, 12.9))
BENCH = ("Bench", 1.65, .84, .83)
BIN = ("Trash Bin", .50, .80, .50)
NEWS = ("News Box 02", .59, .88, .39)
TABLE = ("Umbrella Table", 2.65, 1.89, 2.65)
URBAN = {"commercial", "retail", "residential", "industrial"}
PUBLIC_ROADS = {"primary", "secondary", "tertiary", "residential", "unclassified", "living_street"}


def rectangle(x, z, nx, nz, width, depth):
    # (nx, nz) points towards the road. The model's local +Z follows this vector.
    return Polygon([(x + nz*u + nx*v, z - nx*u + nz*v)
                    for u, v in ((-width/2, -depth/2), (width/2, -depth/2),
                                 (width/2, depth/2), (-width/2, depth/2))])


def place(play, ground, ways, nodes, node_tags, polygons, roads, road_query, buildings,
          architecture, reserved, cultivated, known_paving, front_paving, street_data, trees, page=False):
    result, footprints, new_buildings = [], [], []
    perimeter = prep(play.buffer(-2))
    road_edge = prep(roads.buffer(1.65))
    exclusions = list(reserved)
    for _, tags, geom in polygons:
        if (any(k in tags for k in ("amenity", "leisure", "natural", "water", "waterway", "tourism",
                                    "historic", "man_made", "building", "building:part", "power")) or
                tags.get("landuse") and tags["landuse"] not in URBAN):
            exclusions.append(geom)
    for tags, refs in ways.values():
        if (tags.get("highway") in {"path", "footway", "pedestrian", "cycleway", "steps", "track",
                                    "bridleway", "service"} or "barrier" in tags or
                "railway" in tags or "waterway" in tags):
            coords = [nodes[k] for k in refs if k in nodes]
            if len(coords) > 1:
                exclusions.append(LineString(coords).buffer(1.7 if "railway" not in tags else 4))
    for key, tags in node_tags.items():
        if tags.get("natural") == "tree" or "entrance" in tags or tags.get("highway") in {"bus_stop", "crossing"}:
            exclusions.append(Point(nodes[key]).buffer(2.2))
    exclusions.extend(point.buffer(2) for point, _ in trees)
    exclusions.extend(Point(s["x"], s["z"]).buffer(1.8) for s in street_data["streetObjects"] + street_data["signs"])
    exclusions.extend(Point(s["x"], s["y"]).buffer(2.5) for s in street_data["lamps"])
    blocked = STRtree([shape for shape in exclusions if not shape.is_empty])
    paved = prep(known_paving)
    green = prep(cultivated)
    fronts = prep(front_paving)
    urban = prep(unary_union([p for _, t, p in polygons if t.get("landuse") in URBAN]))
    shells = STRtree([p for _, _, p in buildings])
    levels = [architecture.get(key, {}).get("heightMetres", 0) for key, _, _ in buildings]
    cells = {}

    def add(model, x, z, nx, nz, building=False):
        name, width, height, depth = model
        shape = rectangle(x, z, nx, nz, width, depth)
        clearance = shape.buffer(1.35 if building else .5, join_style=2)
        if (not perimeter.covers(clearance) or road_edge.intersects(clearance) or
                len(blocked.query(clearance, predicate="intersects")) or green.intersects(clearance)):
            return False
        if building and paved.intersects(clearance):
            return False
        if not building and paved.intersects(shape) and not fronts.covers(shape):
            return False
        cell_x, cell_z = math.floor(x/32), math.floor(z/32)
        if any(other.intersects(clearance) for i in range(cell_x-1, cell_x+2)
               for j in range(cell_z-1, cell_z+2) for other in cells.get((i, j), ())):
            return False
        elevations = [float(ground.height(a, b)) for a, b in shape.exterior.coords[:-1]]
        if max(elevations)-min(elevations) > (.65 if building else .14):
            return False
        cells.setdefault((cell_x, cell_z), []).append(clearance)
        result.append(dict(model=name, x=round(x, 3), z=round(z, 3), y=round(min(elevations)+.12, 3),
                           yaw=round(math.degrees(math.atan2(nx, nz)), 3), width=width, height=height, depth=depth))
        footprints.append(shape)
        if building:
            new_buildings.append(shape)
        return True

    area = play.area
    building_budget = min(48 if page else 96, max(6, round(area/4700)))
    furniture_budget = min(48 if page else 145, max(12, round(area/1700)))
    # Stable ordering spreads a capped budget over the district independently of OSM file order.
    candidates = []
    for key, tags, line, width, _ in road_query:
        if tags.get("highway") not in PUBLIC_ROADS or tags.get("access") in ("private", "no"):
            continue
        rng = random.Random(crc32(str(key).encode()))
        d = rng.uniform(5, 19)
        while d < line.length-2:
            at = line.interpolate(d)
            if perimeter.covers(at):
                tangent = line.interpolate(d+1)
                dx, dz = tangent.x-at.x, tangent.y-at.y
                length = math.hypot(dx, dz)
                if length > .01:
                    for side in (-1, 1):
                        candidates.append((rng.random(), at.x, at.y, side*dz/length, -side*dx/length, width))
            d += rng.uniform(17, 28)
    for priority, x, z, nx, nz, road_width in sorted(candidates):
        if len(new_buildings) >= building_budget:
            break
        probe = Point(x-nx*(road_width/2+10), z-nz*(road_width/2+10))
        nearby = shells.query(probe, predicate="dwithin", distance=48)
        if len(nearby) < 2 or not (urban.covers(probe) or len(nearby) >= 5):
            continue
        heights = sorted(levels[i] or 0 for i in nearby)
        typical = heights[len(heights)//2]
        rng = random.Random(priority)
        choices = TALL+MID if typical >= 17 else MID+LOW if typical >= 10 else LOW
        model = rng.choice(choices)
        for setback in (3.8, 7, 11):
            offset = road_width/2+setback+model[3]/2
            if add(model, x-nx*offset, z-nz*offset, nx, nz, True):
                break

    # Face furniture towards the street and leave the doorway axis and the kerb clear.
    signs = sorted(street_data["shopSigns"], key=lambda s: crc32(f"{s['x']:.2f}/{s['z']:.2f}".encode()))
    for index, s in enumerate(signs):
        if len(result)-len(new_buildings) >= furniture_budget:
            break
        nx, nz = s["nx"], s["nz"]
        length = math.hypot(nx, nz)
        if length < .5:
            continue
        nx, nz = nx/length, nz/length
        model = TABLE if s.get("kind") in {"cafe", "restaurant", "fast_food", "pub", "coffee_shop"} else (BENCH, NEWS, BIN)[index % 3]
        for side in (-1, 1):
            along = side*(s["w"]*.5+model[1]*.5+.8)
            out = model[3]*.5+1.0
            if add(model, s["x"]+nx*out+nz*along, s["z"]+nz*out-nx*along, nx, nz):
                break
    for priority, x, z, nx, nz, road_width in sorted(candidates):
        if len(result)-len(new_buildings) >= furniture_budget:
            break
        neighbors = shells.query(Point(x, z), predicate="dwithin", distance=28)
        if not len(neighbors):
            continue
        model = (BENCH, BIN, NEWS)[int(priority*999) % 3]
        offset = road_width/2+3+model[3]/2
        cx, cz = x-nx*offset, z-nz*offset
        # Use a continuous strip of pavement wide enough for a passing pedestrian.
        strip = rectangle(cx+nx*.8, cz+nz*.8, nx, nz, model[1]+1, model[3]+1.65)
        # In areas with incomplete pavement surveys a built-up frontage is a second
        # source of context. Require a clear passing strip right next to the furniture.
        inferred = (len(neighbors) >= 3 and urban.covers(strip) and not paved.intersects(strip)
                    and not green.intersects(strip) and not len(blocked.query(strip, predicate="intersects")))
        if fronts.covers(strip) or inferred:
            add(model, cx, cz, nx, nz)
    return result, footprints, new_buildings
