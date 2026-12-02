"""Match exterior survey attributes to mapped buildings at bake time."""
import gzip
import json
import re
from collections import defaultdict
from shapely.geometry import Point
from shapely.strtree import STRtree


def address_key(number, street):
    words = re.findall(r"[a-z0-9]+", str(street).lower())
    abbreviations = {"north":"n","south":"s","east":"e","west":"w","street":"st","avenue":"ave","place":"pl","circle":"cir","court":"ct","road":"rd","lane":"ln"}
    return " ".join([str(number).lower().lstrip("0")] + [abbreviations.get(w,w) for w in words])


PUNCHED_MASONRY_SURFACES = frozenset(("brick", "stone", "limestone", "sandstone", "brownstone"))


def surface(label):
    term = label.lower()
    if "brick" in term: return "brick"
    if "shingle" in term or "siding" in term or "hardboard" in term: return "siding"
    if term.startswith("wood"): return "wood"
    if "stucco" in term: return "stucco"
    if "block" in term or "concrete" in term: return "concrete"
    for rock in ("brownstone","limestone","granite","sandstone","marble","stone"):
        if rock in term: return rock
    return ""


class FacadeSurvey:
    def __init__(self, directory, city, origin, scale, buildings):
        self.by_bin = {}
        self.by_address = defaultdict(list)
        path = directory/(city+"-facades.json.gz")
        package = json.loads(gzip.decompress(path.read_bytes())) if path.exists() else {}
        self.source = package.get("source","")
        self.rows = package.get("records",[])
        points = []
        if self.rows and "bin" in self.rows[0]:
            self.by_bin = {row["bin"]:row for row in self.rows}
        else:
            for i,row in enumerate(self.rows):
                points.append(Point((float(row["lon"])-origin[0])*scale[0],(float(row["lat"])-origin[1])*scale[1]))
                self.by_address[address_key(row.get("num","")," ".join(row.get(k,"") for k in ("direc","street","kind")))].append(i)
        self.points = STRtree(points)
        self.entrances = defaultdict(set)
        address_path = directory/(city+"-addresses.json.gz")
        if self.by_address and address_path.exists():
            main=[(key,poly) for key,t,poly in buildings if t.get("building") not in ("garage","garages","shed","service","roof","hut")]
            outlines=STRtree([poly for key,poly in main])
            for _,num,street,lon,lat in json.loads(gzip.decompress(address_path.read_bytes()))["records"]:
                addr=address_key(num,street)
                if addr not in self.by_address:continue
                point=Point((lon-origin[0])*scale[0],(lat-origin[1])*scale[1])
                near=list(outlines.query(point,predicate="within"))
                if not near:near=list(outlines.query(point,predicate="dwithin",distance=1.75))
                if len(near)==1:self.entrances[main[near[0]][0]].add(addr)
        self.matched = {}

    def read(self, key, tags, poly, tenant_addresses=()):
        row = self.by_bin.get(tags.get("nycdoitt:bin"))
        if row:
            finishes = [row.get(k,"") for k in ("mat_prim","mat_sec","mat_third")]
            label = next((m for m in finishes if surface(m)), "")
            info = dict(wall=label, style=row.get("style_prim",""), source=self.source, match="BIN "+row["bin"])
        else:
            addr=address_key(tags.get("addr:housenumber",""),tags.get("addr:street",""))
            candidates=[i for i in self.by_address.get(addr,[]) if self.points.geometries[i].distance(poly)<18]
            match="street address"
            if not candidates:
                for entrance in self.entrances.get(key,()):
                    candidates.extend(i for i in self.by_address[entrance] if self.points.geometries[i].distance(poly)<30)
                match="municipal entrance address"
            if not candidates:
                candidates=list(self.points.query(poly,predicate="contains"))
                match="parcel point inside footprint"
            if not candidates and not tenant_addresses:return {}
            rows=[self.rows[i] for i in candidates]
            wall_labels={label for r in rows if (label := (r.get("wall") or "").strip())}
            walls={label for label in wall_labels if surface(label)}
            uses={r.get("use","") for r in rows}
            styles={r["style"] for r in rows if r.get("style")}
            info=dict(wall=next(iter(walls)) if len(wall_labels)==1 and walls else "",use=next(iter(uses)) if len(uses)==1 else "",style=next(iter(styles)) if len(styles)==1 else "",source=self.source)
            if candidates:info["match"]=match
            if len(walls)>1 and all(surface(label) in PUNCHED_MASONRY_SURFACES for label in wall_labels):
                info["masonryOpeningAgreement"]=sorted(walls)
            if not wall_labels and len(tenant_addresses)==1:
                tenant_rows=[self.rows[i] for i in self.by_address.get(next(iter(tenant_addresses)),())
                             if self.points.geometries[i].distance(poly)<=6]
                tenant_walls={r["wall"] for r in tenant_rows if surface(r.get("wall",""))}
                if len(tenant_walls)==1:
                    info.update(tenantWall=tenant_walls.pop(),tenantWallMatch="verified mapped tenant address")
        if info.get("wall") or info.get("use") or info.get("tenantWall") or info.get("masonryOpeningAgreement"):
            self.matched[key]=info
        return info


# OSM way/relation namespaces are independent. A building identity travels
# with the geographic feature when the player changes map name or bounds.
LANDMARKS = {
    "way/177920959":("citizens","limestone","c5c1af"),
    "way/177966973":("square","limestone","c2b49b"),
    "way/177929218":("acnb","brick","985c48"),
    "way/177966968":("jeweler","",""),
    "way/278053480":("delmonico","brick","ad6746"),
    "way/278076379":("exchange","brick","b78462"),
    "way/155429480":("tower","limestone","b8b4a7"),
    "way/89384965":("treasury","brick","955e4b"),
    "way/50319294":("statehouse","brick","9c6551"),
    "way/356344622":("inn","brick","96624e"),
    "way/1050341484":("indigo","concrete","9ca1a2"),
    "way/278076359":("express","brick","b09780"),
    "way/278053553":("hanover","glass","8a9699"),
    "way/278053612":("hanover","brick","976853"),
    "way/149173459":("criterion","stone","c6bdad"),
    "way/369245408":("pavilion","limestone","ccc3af"),
}
BUILDING_IDS = {"Q212831":"way/155429480","Q113557236":"way/278053480",
                "Q284013":"way/278076379","Q1858066":"way/50319294",
                "Q3002925":"way/149173459","Q2908778":"way/369245408"}
def landmark_for(osm,tags):
    return LANDMARKS.get(BUILDING_IDS.get(tags.get("wikidata"),osm),("","",""))
