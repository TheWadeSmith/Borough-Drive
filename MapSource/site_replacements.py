"""Exact physical grouping for fuel roof sources and anonymous shell aliases."""
from shapely.geometry import LineString, Point, Polygon
from shapely.ops import polygonize
from shapely import make_valid, union_all
from shapely.strtree import STRtree

from fuel_station_evidence import mapped_fuel_canopy, profile_for

SUPPLEMENTAL = ("usa-structures/", "overture/", "ms-footprint/")


def feature_id(key, tags):
    return tags.get("_osm") or "way/" + str(key)


def anonymous_shell(tags):
    """Require a second piece of evidence before using a passive footprint as a roof."""
    return (tags.get("building", "yes") in ("yes", "roof", "canopy")
            and tags.get("building:part", "yes") in ("yes", "roof", "canopy")
            and not any(tags.get(k) for k in (
                "name", "shop", "amenity", "office", "healthcare", "building:use",
                "leisure", "tourism", "historic", "man_made", "industrial", "craft", "ref",
                "building:levels", "building:min_level", "addr:housenumber", "addr:street",
                "addr:full", "addr:unit", "entrance", "power", "parking", "shelter_type")))


def is_untyped_roof_shell(key, tags):
    return feature_id(key, tags).startswith(SUPPLEMENTAL) and anonymous_shell(tags)


def same_roof(roof, shell):
    if (roof.is_empty or shell.geom_type != "Polygon" or shell.is_empty
            or not roof.covers(shell.centroid) or not shell.covers(roof.centroid)):
        return False
    shared = roof.intersection(shell).area
    return shared >= .82*shell.area and shared >= .78*roof.area


def explicitly_open(tags):
    return (mapped_fuel_canopy(tags) or tags.get("building") in ("roof","canopy")
            or tags.get("building:part") == "roof")


def outward_roof(tags):
    return (explicitly_open(tags) and tags.get("indoor") != "yes"
            and tags.get("location") not in ("underground","indoor")
            and tags.get("level","0") in ("0",""))


def public_fuel(tags):
    return (tags.get("amenity") == "fuel" and tags.get("access") not in ("private", "no")
            and not any(k in tags for k in ("disused:amenity", "demolished:amenity", "abandoned:amenity")))


def generic_shelter(tags):
    return (tags.get("amenity") == "shelter" and not any(tags.get(k) for k in
            ("name","shelter_type","highway","public_transport","leisure","power","parking","building:use","shop")))


class CanopyOwnership:
    def __init__(self):
        self.matches = {}
        self.stock = {}
        self.planned = {}
        self.emitted = {}

    def match(self, station, key, tags, roof):
        match = feature_id(key, tags), roof
        self.matches[station] = match
        if explicitly_open(tags) or profile_for(station,tags):
            self.stock[station] = match

    def plan(self, station):
        feature, roof = self.matches[station]
        if any(same_roof(roof, other) for _, other in self.planned.values()):
            return False
        self.planned[station] = feature, roof
        return True

    def commit(self, station):
        if station in self.planned:
            self.emitted[station] = self.planned[station]

    def shell_filter(self, *, candidates=None):
        # Only explicitly open evidence can override an independently mapped
        # anonymous footprint. Tentative plans keep their original stricter rule.
        active = ({**self.stock, **self.planned} if candidates is None else
                  {key:self.matches[key] for key in sorted(candidates)})
        records = tuple((identity, roof, key in self.stock) for key,(identity,roof) in active.items())
        tree = STRtree([roof for _,roof,_ in records])

        def covered(key, tags, shell):
            identity = feature_id(key, tags)
            supplemental = is_untyped_roof_shell(key, tags) or (
                identity.startswith("frederick-county/building/") and anonymous_shell(tags))
            for index in tree.query(shell, predicate="intersects"):
                source, roof, open_evidence = records[index]
                alias = supplemental or open_evidence and (
                    anonymous_shell(tags) or generic_shelter(tags) or mapped_fuel_canopy(tags))
                if (source == identity or alias) and same_roof(roof, shell):
                    return True
            return False

        return covered

    def stock_roof(self, feature, shape):
        return any(identity == feature and roof.equals(shape)
                   for identity,roof in self.stock.values())

    def took(self, feature, shape):
        return shape.geom_type == "Polygon" and any(identity == feature and roof.equals(shape)
                   for identity,roof in self.emitted.values())

    def street_roof_filter(self):
        """Choose the emitted forecourt or one mapped fallback before generic shelters."""
        records = []
        for custom, choices in ((True,self.emitted),(False,{**self.stock, **self.planned})):
            for feature,roof in choices.values():
                if not any(same_roof(other, roof) for _,other,_ in records):
                    records.append((feature,roof,custom))
        tree = STRtree([roof for _,roof,_ in records])

        def role(feature,tags,shape):
            for index in tree.query(shape, predicate="intersects"):
                owner,roof,custom = records[index]
                if shape.geom_type == "Polygon" and same_roof(roof,shape):
                    if feature == owner and roof.equals(shape):
                        return "suppress" if custom else "stock"
                    if anonymous_shell(tags) or generic_shelter(tags) or mapped_fuel_canopy(tags):
                        return "suppress"
                elif shape.geom_type == "Point" and generic_shelter(tags) and roof.contains(shape):
                    return "suppress"
            return None
        return role


def streamed_fuel_roofs(osm, ways, nodes, outer):
    """Read explicit fuel canopies and physically supported open roof ways."""
    if osm is None:
        return []
    def tags(element):
        return {t.get("k"):t.get("v") for t in element.findall("tag")}
    anchors = [Point(nodes[n.get("id")]) for n in osm.findall("node")
               if n.get("id") in nodes and public_fuel(tags(n))]
    site_areas = []
    candidates = []

    def add(key, info, geometry):
        for p in getattr(geometry,"geoms",(geometry,)):
            if p.geom_type != "Polygon" or p.is_empty:
                continue
            if public_fuel(info) and not info.get("building") and not info.get("building:part"):
                site_areas.append(p)
            if outward_roof(info) and 24 <= p.area <= 2300 and outer.intersects(p):
                candidates.append((key,info,p))

    for key,(info,refs) in ways.items():
        if not (public_fuel(info) or outward_roof(info)) or len(refs)<4 or refs[0]!=refs[-1]:
            continue
        if all(n in nodes for n in refs):
            add("way/"+key,info,make_valid(Polygon([nodes[n] for n in refs])))
    for relation in osm.findall("relation"):
        info=tags(relation)
        if info.get("type")!="multipolygon" or not (outward_roof(info) or public_fuel(info)):
            continue
        rings={"outer":[],"inner":[]}
        for m in relation.findall("member"):
            if m.get("type")!="way" or m.get("ref") not in ways:
                continue
            refs=ways[m.get("ref")][1]
            kind=m.get("role") or "outer"
            if kind in rings and len(refs)>1 and all(n in nodes for n in refs):
                rings[kind].append(LineString([nodes[n] for n in refs]))
        add("relation/"+relation.get("id"),info,union_all(list(polygonize(rings["outer"]))).difference(
            union_all(list(polygonize(rings["inner"])))))

    points, parcels = STRtree(anchors), STRtree(site_areas)
    result = []
    for key,info,roof in sorted(candidates,key=lambda row:(not mapped_fuel_canopy(row[1]),row[0])):
        if (public_fuel(info) or len(points.query(roof,predicate="covers"))
                or len(parcels.query(roof,predicate="covered_by"))):
            if not any(same_roof(other,roof) for _,_,other in result):
                result.append((key,info,roof))
    return result


def streamed_shell_alias(roof, candidate, page):
    if same_roof(roof,candidate):
        return True
    # Some provider tiles issue only a clipped piece. Compare it to the same
    # page's portion of the mapped roof, never to an unrelated small building.
    piece=roof.intersection(page)
    return piece.geom_type == "Polygon" and same_roof(piece,candidate)
