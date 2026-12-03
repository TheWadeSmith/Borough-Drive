"""Physical roof ownership shared by the building, forecourt and street-object passes."""

from shapely.strtree import STRtree

from fuel_station_evidence import mapped_fuel_canopy


SUPPLEMENTAL = ("usa-structures/", "overture/", "ms-footprint/")


def feature_id(key, tags):
    return tags.get("_osm") or "way/" + str(key)


def is_untyped_roof_shell(key, tags):
    return (feature_id(key, tags).startswith(SUPPLEMENTAL)
            and tags.get("building", "yes") in ("yes", "roof", "canopy")
            and not any(tags.get(k) for k in (
                "name", "shop", "amenity", "office", "healthcare", "building:use",
                "leisure", "tourism", "historic", "man_made", "industrial", "craft", "ref",
                "building:levels", "addr:housenumber", "addr:street", "addr:full")))


class CanopyOwnership:
    def __init__(self):
        self.matches = {}
        self.stock = {}
        self.planned = {}
        self.emitted = {}

    def match(self, station, key, tags, roof):
        match = feature_id(key, tags), roof
        self.matches[station] = match
        if (mapped_fuel_canopy(tags) or tags.get("building") in ("roof","canopy")
                or tags.get("building:part")=="roof"):
            self.stock[station] = match

    def plan(self, station):
        feature, roof = self.matches[station]
        if any(feature == identity and roof.equals(other)
               for identity, other in self.planned.values()):
            return False
        self.planned[station] = feature, roof
        return True

    def commit(self, station):
        if station in self.planned:
            self.emitted[station] = self.planned[station]

    def shell_filter(self, *, candidates=None):
        # An explicitly open stock roof owns its geometry even after a custom
        # rejection. An untyped supplemental solid cannot stand in for it.
        records = (tuple({**self.stock, **self.planned}.values()) if candidates is None
                   else tuple(self.matches[key] for key in candidates))
        tree = STRtree([roof for _, roof in records])

        def covered(key, tags, shell):
            identity = feature_id(key, tags)
            # Supplemental outlines without a distinct use can describe the
            # same roof. Two independently mapped OSM features stay separate.
            untyped = is_untyped_roof_shell(key, tags)
            for index in tree.query(shell, predicate="intersects"):
                source, roof = records[index]
                if source != identity and not untyped:
                    continue
                shared = roof.intersection(shell).area
                if (shared >= .82*shell.area and shared >= .78*roof.area
                        and roof.covers(shell.centroid) and shell.covers(roof.centroid)):
                    return True
            return False

        return covered

    def stock_roof(self, feature, shape):
        return any(identity == feature and roof.equals(shape)
                   for identity,roof in self.stock.values())

    def took(self, feature, shape):
        if shape.geom_type != "Polygon":
            return False
        return any(identity == feature and roof.equals(shape)
                   for identity,roof in self.emitted.values())
