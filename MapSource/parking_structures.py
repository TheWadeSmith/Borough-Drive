"""Ownership and placement of above-ground parking structures."""
import math

from shapely import STRtree
from shapely.geometry import LineString, Point, Polygon
from shapely.ops import unary_union
from mapped_landmark_parts import metres


def at_ground(tags):
    return (tags.get("location") not in ("underground", "underwater", "roof", "rooftop")
            and tags.get("tunnel", "no") == "no"
            and str(tags.get("level", "0")) in ("", "0")
            and str(tags.get("layer", "0")) in ("", "0"))


def is_garage(tags):
    building = tags.get("building", "")
    parking = tags.get("parking", "")
    if (not at_ground(tags) or tags.get("building:part") not in (None,"","no",False)
            or tags.get("indoor") == "yes" or (metres(tags.get("min_height")) or 0) > .3
            or (metres(tags.get("building:min_level")) or 0) > 0
            or tags.get("roof:shape") not in (None, "", "flat")
            or parking not in ("", "multi-storey", "garage")
            or tags.get("building:use") not in (None, "", "parking", "garage")
            or tags.get("amenity") not in (None, "", "parking")
            or any(tags.get(k) for k in ("shop", "office", "tourism"))):
        return False
    return building == "parking" or (parking == "multi-storey" and building in ("", "yes", "garage"))


def attach_garage_sites(buildings, polygons):
    """An amenity outline may describe the same structure as a separate building."""
    sites = [(k, t, p) for k, t, p in polygons if not t.get("building") and is_garage(t)]
    if not sites:
        return buildings
    result = list(buildings)
    index = STRtree([p for _, _, p in result])
    claimed = []
    for key, tags, site in sites:
        overlaps = []
        for i in index.query(site, predicate="intersects"):
            shape = index.geometries[i]
            area = shape.intersection(site).area
            if area > 1:
                overlaps.append((i, area))
        if len(overlaps) == 1:
            i, area = overlaps[0]
            identity, existing, footprint = result[i]
            if (existing.get("building") == "yes" and area >= .9 * max(site.area, footprint.area)
                    and is_garage({**tags, **existing})):
                result[i] = (identity, {**tags, **existing, "_parkingSite": tags.get("_osm", "way/" + key)}, footprint)
        elif not overlaps and not any(site.intersection(s).area > 1 for s in claimed):
            # An isolated, explicitly multi-storey parking polygon owns its outline.
            result.append((key, {**tags, "building": "parking"}, site))
            claimed.append(site)
    return result


class GarageEntrances:
    """A parking entrance node or shared surface service-way node locates a portal."""
    def __init__(self, ways, nodes, node_tags):
        self.by_node = {}
        for tags, refs in ways.values():
            if (tags.get("highway") != "service" or not at_ground(tags)
                    or tags.get("motor_vehicle") == "no" or tags.get("vehicle") == "no"
                    or tags.get("access") == "no"):
                continue
            for a, b in zip(refs, refs[1:]):
                if a in nodes and b in nodes:
                    self.by_node.setdefault(a, []).append(nodes[b])
                    self.by_node.setdefault(b, []).append(nodes[a])
        tagged = []
        self.ineligible = set()
        for key, tags in node_tags.items():
            if key not in nodes:
                continue
            if (not at_ground(tags) or tags.get("parking") == "underground"
                    or tags.get("parking_entrance") in ("pedestrian", "walk_in")
                    or tags.get("motor_vehicle") == "no" or tags.get("vehicle") == "no"):
                self.ineligible.add(key)
                continue
            if (tags.get("amenity") == "parking_entrance" or tags.get("entrance") == "garage") and key in self.by_node:
                tagged.append(key)
        self.ids = tagged
        self.tagged = STRtree([Point(nodes[key]) for key in tagged])

    def on(self, footprint, refs, nodes):
        points = set()
        nearby = (self.ids[i] for i in self.tagged.query(footprint.boundary, predicate="dwithin", distance=.65))
        for ref in set(refs).union(nearby):
            if ref not in self.ineligible and ref in nodes and ref in self.by_node:
                xy = nodes[ref]
                # On a shared boundary node, require a service segment approaching
                # from outside. A service lane following the wall is not an entrance.
                if (footprint.boundary.distance(Point(xy)) < .45 and any(
                        footprint.distance(Point(q)) > max(.5, .28 * math.dist(xy, q))
                        for q in self.by_node[ref])):
                    points.add(tuple(xy))
        return sorted(points)


class StreamedGarageSources:
    def __init__(self, ways, nodes, osm=None):
        self.rows = []
        self.refs = []
        shapes = []
        for tags, refs in ways.values():
            if (not is_garage(tags) or len(refs) < 4 or refs[0] != refs[-1]
                    or not all(n in nodes for n in refs)):
                continue
            polygon = Polygon([nodes[n] for n in refs])
            if polygon.is_valid and polygon.area >= 70:
                shapes.append(polygon)
                self.rows.append(tags)
                self.refs.append(refs)
        self.index = STRtree(shapes)
        node_tags = {}
        if shapes and osm is not None:
            refs = {n for row in self.refs for n in row}
            node_tags = {n.get("id"): {t.get("k"):t.get("v") for t in n.findall("tag")}
                         for n in osm.iter("node") if n.get("id") in refs and n.find("tag") is not None}
        self.entries = GarageEntrances(ways,nodes,node_tags) if shapes else None
        self.nodes = nodes
        self.access = {}

    def resolve(self, props, footprint):
        # OpenMapTiles providers vary in which building properties they retain.
        # A typed vector feature or a unique aligned OSM footprint is sufficient.
        if (props.get("building:part") not in (None,"","no",False) or not at_ground(props)
                or props.get("roof:shape") not in (None,"","flat")
                or props.get("building") not in (None,"","yes","parking","garage")
                or props.get("class") not in (None,"","building","yes","parking","parking_garage")
                or props.get("parking") not in (None,"","multi-storey","garage")
                or props.get("building:use") not in (None,"","garage","parking")
                or props.get("amenity") not in (None,"","parking")
                or any(props.get(k) for k in ("shop","office","tourism"))):
            return None
        matches = []
        for i in self.index.query(footprint, predicate="intersects"):
            raw = self.index.geometries[i]
            if footprint.intersection(raw).area >= .9 * max(raw.area,footprint.area):
                if i not in self.access:
                    self.access[i] = self.entries.on(raw,self.refs[i],self.nodes)
                matches.append((self.rows[i], raw, self.access[i]))
        if len(matches) == 1:
            return matches[0]
        tags = props
        if not tags.get("building") and tags.get("class") in ("parking", "parking_garage"):
            tags = {**tags, "building": "parking"}
        if is_garage(tags):
            return tags, footprint, []
        return None


def outer_garage_height(tags, props):
    for value in (tags.get("height"), props.get("render_height")):
        measured = metres(value)
        if measured is not None and 2.7 <= measured <= 130:
            return measured
    levels = metres(tags.get("building:levels"))
    return levels*3.2 if levels is not None and 1 <= levels <= 40 else 9.6


def polygon_parts(geometry):
    if not geometry.is_empty:
        if geometry.geom_type == "Polygon":
            yield geometry
        elif hasattr(geometry, "geoms"):
            for item in geometry.geoms:
                yield from polygon_parts(item)


def garage_components(footprint, tags, height, contained, spans):
    """Assign each horizontal footprint once, retaining the mapped stepped wings."""
    rows = []
    for (part, shape), (bottom, top, source) in zip(contained, spans):
        if (bottom > .05 or top < 2.6 or part.get("building:part") not in ("yes", "parking")
                or part.get("building:use") not in (None, "", "parking")
                or any(part.get(k) for k in ("shop", "office", "amenity"))
                or part.get("roof:shape", "flat") != "flat"):
            return None
        rows.append((top, part, shape, source))
    if not rows:
        return [(footprint, tags, height, "shell", "garage")]
    output = []
    remaining = footprint
    for top, part, shape, source in sorted(rows, key=lambda item: -item[0]):
        for piece in polygon_parts(remaining.intersection(shape)):
            if piece.area >= 1:
                kind = "core" if part["building:part"] == "yes" else "garage"
                output.append((piece, {**tags, **part}, top, source, kind))
        remaining = remaining.difference(shape)
    for piece in polygon_parts(remaining):
        if piece.area >= 1:
            output.append((piece, tags, height, "shell", "garage"))
    return output


def clear_portal(shape, xy, obstructions):
    if not obstructions:
        return True
    coords = shape.exterior.coords
    edges = [LineString((a,b)) for a,b in zip(coords, list(coords)[1:]) if a!=b]
    point = Point(xy)
    edge = min(edges, key=point.distance)
    a,b = edge.coords
    x,z = edge.interpolate(edge.project(point)).coords[0]
    dx,dz = (b[0]-a[0])/edge.length,(b[1]-a[1])/edge.length
    sweep = Polygon([(x+dx*w-dz*d,z+dz*w+dx*d) for w,d in
                     ((-1.83,-2.8),(1.83,-2.8),(1.83,2.8),(-1.83,2.8))])
    return not any(sweep.intersection(other).area > .01 for other in obstructions)


def ground_models(footprint, tags, height, height_source, contained, spans, base, entries,
                  neighbors, neighbor_top, ground, emit, core, model):
    components = garage_components(footprint, tags, height, contained, spans)
    if not components or not any(kind == "garage" for *_, kind in components):
        return None
    external = []
    for i in neighbors.query(footprint.boundary, predicate="dwithin", distance=3.5):
        shape = neighbors.geometries[i]
        if shape.intersection(footprint).area > .5 * min(shape.area, footprint.area):
            continue
        external.append((shape, neighbor_top(shape)))
    records = []
    for i, (part, finish, top, source, kind) in enumerate(components):
        if kind == "core":
            core(part, finish, top)
            records.append(dict(kind="mapped core", heightMetres=round(top, 2), heightSource=source))
            continue
        blockers = [q for q, y in external if y is not None and y >= base+top-.2]
        blockers.extend(q for j, (q, _, y, _, _) in enumerate(components) if i != j and y >= top-.2)
        exposed = part.boundary.difference(unary_union(blockers).buffer(.15)) if blockers else part.boundary
        # Only the original exterior can own an approach to the street.
        obstructions = [q for q, _ in external]
        obstructions.extend(q for j, (q, *_) in enumerate(components) if i != j)
        portals = [xy for xy in entries if exposed.distance(Point(xy)) <= .65 and clear_portal(part,xy,obstructions)]
        info = model(part, finish, base, top, emit, entrance=portals, ground=ground, exposed_boundary=exposed)
        if info is None:
            if len(components) == 1:
                return None
            core(part, finish, top)
            info = dict(kind="mapped infill")
        records.append(dict(info, heightMetres=round(top, 2), heightSource=height_source if source == "shell" else source))
    tallest = max(records, key=lambda c: c["heightMetres"])
    return dict(streetAssembly="parking garage", heightMetres=tallest["heightMetres"],
                heightSource=tallest["heightSource"], material=tags.get("building:material", "concrete"),
                parkingStructure=dict(components=records, parentHeightMetres=round(height,2),
                                      parentHeightSource=height_source,
                                      mappedVehicleApproaches=[list(xy) for xy in entries]))
