"""Turn Frederick County's planimetric driveway, sidewalk and parking polygons into district metres."""
import gzip
import json
from urllib.parse import urlencode
from urllib.request import Request, urlopen

from shapely import affinity, make_valid
from shapely.geometry import LineString, Polygon, box, shape
from shapely.ops import unary_union
from shapely.strtree import STRtree


SERVICE = "https://fcgis.frederickcountymd.gov/server_pub/rest/services/Basemap/EdgeOfPavement/MapServer/0"
NAME = "county-pavement.geojson.gz"
MATERIALS = {"CONCR": (5, "b6b3aa"), "BRICK": (11, "a87861"), "ASPH": (4, "555b60"),
             "GRAVL": (0, "a49b88"), "DIRT": (0, "988368"), "UNPVD": (0, "a09179")}

# The west end of the north East Third Street walk is red brick in the
# Maryland iMAP mosaic and KartaView photos 1733404825 and 1733404841.
# Stay inside county sidewalk 146806 and the visible portion of the block.
EAST_THIRD_BRICK = (-77.407175, 39.417620, -77.406854, 39.417710)


def acquire(source, bounds):
    """Request only the bounded footprint and public surface attributes."""
    path = source / NAME
    west, south, east, north = map(float, bounds.split(","))
    if not (-77.72 < (west + east) / 2 < -77.08 and 39.22 < (south + north) / 2 < 39.73):
        path.unlink(missing_ok=True)
        return
    try:
        if path.exists() and json.loads(gzip.decompress(path.read_bytes())).get("bounds") == bounds:
            return
        features = []
        for page in range(40):
            params = dict(f="geojson", where="Feature_Type IN ('DRIVE','SIDE','PARK')", geometry=bounds,
                          inSR=4326, outSR=4326, geometryType="esriGeometryEnvelope", spatialRel="esriSpatialRelIntersects",
                          outFields="OBJECTID,Feature_Type,Surface_Type", orderByFields="OBJECTID", returnGeometry="true",
                          maxAllowableOffset=0.000001, resultOffset=page*500, resultRecordCount=500)
            req = Request(SERVICE + "/query?" + urlencode(params), headers={"User-Agent": "BoroughDrive area generator"})
            with urlopen(req, timeout=20) as res:
                data = json.load(res)
            rows = data["features"]
            features.extend(rows)
            if len(rows) < 500:
                break
        else:
            raise ValueError("Pavement record limit exceeded")
        package = dict(type="FeatureCollection", source=SERVICE, bounds=bounds, features=features)
        path.write_bytes(gzip.compress(json.dumps(package,separators=(",", ":")).encode(), mtime=0))
    except (ValueError, OSError, KeyError) as error:
        path.unlink(missing_ok=True)
        print("County pavement survey unavailable:",type(error).__name__,flush=True)


class Pavement:
    def __init__(self, source, origin, scale, view, enabled):
        self.driveways = []
        self.records = []
        self.unspecified_parking = {}
        self.sidewalks = []
        self.sidewalk_finishes = []
        self.ids = []
        self.groups = {}
        self.counts = {}
        path = source / NAME
        if enabled and path.exists():
            for row in json.loads(gzip.decompress(path.read_bytes()))["features"]:
                if not row.get("geometry"):
                    continue
                attr = row["properties"]
                kind = attr["Feature_Type"]
                geom = affinity.translate(shape(row["geometry"]), -origin[0], -origin[1])
                geom = affinity.scale(geom, *scale, origin=(0, 0))
                geom = make_valid(geom).intersection(view)
                if geom.is_empty or geom.area < 1:
                    continue
                self.counts[kind] = 1 + self.counts.get(kind, 0)
                use={"DRIVE":"Driveway","SIDE":"Sidewalk","PARK":"Parking Lot"}.get(kind)
                material_name={"CONCR":"Concrete","BRICK":"Brickpaver","ASPH":"Asphalt","GRAVL":"Gravel","DIRT":"Dirt"}.get(attr["Surface_Type"],"Unknown")
                if kind=="SIDE" and attr["Surface_Type"]=="PAVED":
                    material_name="Paved"
                    if attr["OBJECTID"]==146806:
                        bounds=box(*EAST_THIRD_BRICK)
                        bounds=affinity.scale(affinity.translate(bounds,-origin[0],-origin[1]),*scale,origin=(0,0))
                        brick=geom.intersection(bounds)
                        if brick.area:
                            self.sidewalk_finishes.append(("Brickpaver",brick,MATERIALS["BRICK"][1]))
                if use:self.records.append((use,material_name,geom))
                if kind=="PARK" and attr["Surface_Type"]=="PAVED":
                    self.unspecified_parking[str(attr["OBJECTID"])]=geom
                material = MATERIALS.get(attr["Surface_Type"], (5,"b4b0a6") if kind == "SIDE" else (4,"646767"))
                self.groups.setdefault(material, []).append(geom)
                if kind == "DRIVE":
                    self.driveways.append(geom)
                    self.ids.append(attr["OBJECTID"])
                if kind == "SIDE":
                    self.sidewalks.append(geom)
        self.groups = {key: unary_union(group) for key, group in self.groups.items()}
        self.surface = unary_union(list(self.groups.values())) if self.groups else Polygon()
        self.index = STRtree(self.driveways)

    def garage(self, edges):
        """Infer an opening only where a driveway meets a useful width of exterior wall."""
        if not self.driveways:
            return None
        best = None
        for edge in edges:
            a, b = edge
            wall = LineString(edge)
            span = wall.length
            if span < 3.1:
                continue
            nx, nz = (b[1]-a[1])/span, (a[0]-b[0])/span
            for index in self.index.query(wall, predicate="dwithin", distance=1.8):
                drive = self.driveways[index]
                # Look for a car-width approach across two sections outside the wall.
                near = affinity.translate(wall, nx*1.75, nz*1.75).intersection(drive)
                approach = affinity.translate(wall, nx*3.4, nz*3.4).intersection(drive)
                if near.is_empty or approach.is_empty:
                    continue
                along = affinity.translate(near, -nx*1.75, -nz*1.75)
                ahead = affinity.translate(approach, -nx*3.4, -nz*3.4)
                # Project the second sample to the same 1-D axis, avoiding floating-point line overlap.
                near_lines = [along] if along.geom_type == "LineString" else getattr(along, "geoms", ())
                far_lines = [ahead] if ahead.geom_type == "LineString" else getattr(ahead, "geoms", ())
                for n in near_lines:
                    for f in far_lines:
                        if n.geom_type != "LineString" or f.geom_type != "LineString":
                            continue
                        n0,n1=sorted((wall.project(n.interpolate(0)),wall.project(n.interpolate(1,normalized=True))))
                        f0,f1=sorted((wall.project(f.interpolate(0)),wall.project(f.interpolate(1,normalized=True))))
                        lo=max(.15,n0,f0)
                        hi=min(span-.15,n1,f1)
                        if hi-lo < 2.5:
                            continue
                        score = min(hi-lo, 5.1)-drive.distance(wall)*1.5
                        if best is None or score > best[0]:
                            best = score, edge, (lo+hi)/2, min(2.35,(hi-lo)*.45), self.ids[index]
        return best[1:] if best else None
