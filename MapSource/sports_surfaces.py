"""Resolve outdoor pitch finishes without inferring the surface of a whole sports venue."""
from shapely import STRtree, union_all
from shapely.geometry import Polygon

FIELD_SPORTS = {
    "american_football", "australian_football", "baseball", "bowls", "canadian_football",
    "cricket", "field_hockey", "football", "gaelic_games", "lacrosse", "rugby",
    "rugby_league", "rugby_union", "soccer", "softball", "ultimate",
}
TURF_SURFACES = {"grass", "artificial_grass", "artificial_turf", "synthetic_turf", "turf"}


def sport_values(tags):
    return {value.strip().lower() for value in str(tags.get("sport", "")).split(";") if value.strip()}


def pitch_finish(tags):
    """Return turf, hard, or bare only where the pitch itself supports that finish."""
    kind = tags.get("leisure") or tags.get("class")
    if kind != "pitch" or tags.get("indoor") == "yes" or str(tags.get("layer", "0")) != "0":
        return ""
    sports = sport_values(tags)
    surface = str(tags.get("surface", "")).lower().strip()
    if surface:
        surfaces = {item.strip() for item in surface.split(";") if item.strip()}
        if not surfaces:
            return ""
        if surfaces <= TURF_SURFACES or (surfaces == {"synthetic"} and sports and sports <= FIELD_SPORTS):
            return "turf"
        if surfaces <= {"asphalt", "concrete", "paved", "concrete:plates", "paving_stones", "acrylic"}:
            return "hard"
        if surfaces <= {"dirt", "clay", "sand", "earth", "ground", "gravel", "fine_gravel"}:
            return "bare"
        return ""
    if sports and sports <= FIELD_SPORTS:
        return "turf"
    return "hard" if sports == {"basketball"} else ""


class PitchSurfaces:
    def __init__(self, polygons):
        rows = [(p, pitch_finish(t)) for _, t, p in polygons
                if (t.get("leisure") or t.get("class")) == "pitch"
                and t.get("indoor") != "yes" and str(t.get("layer", "0")) == "0"
                and p.geom_type in ("Polygon", "MultiPolygon") and not p.is_empty]
        self.index = STRtree([p for p, _ in rows])
        self.finishes = [finish for _, finish in rows]

    def children(self, area):
        # Only a contained smaller pitch supersedes its parent. Crossing field layouts
        # (e.g. overlapping training pitches) have no parent-child authority.
        return [self.index.geometries[i] for i in self.index.query(area, predicate="covers")
                if self.index.geometries[i].area < area.area - 1.]

    def page(self, window, tile_pitches=()):
        surfaces = {"turf": [], "hard": [], "bare": []}
        mapped = self.index.query(window, predicate="intersects")
        for i in mapped:
            finish = self.finishes[i]
            if finish:
                shape = self.index.geometries[i]
                part = shape.intersection(window)
                children = self.children(shape)
                if children:
                    part = part.difference(union_all(children))
                if part.area > .01:
                    surfaces[finish].append(part)
        if tile_pitches:
            # A mapped pitch still owns its outline when its finish (e.g. wood)
            # is handled elsewhere. A coarser tile must respect that boundary.
            known = union_all([self.index.geometries[i].intersection(window) for i in mapped])
            tile = PitchSurfaces(tile_pitches).page(window)
            for finish, shapes in tile.items():
                for shape in shapes:
                    unclaimed = shape.difference(known)
                    if unclaimed.area > .01:
                        surfaces[finish].append(unclaimed)
        return surfaces


def closed_sport_ways(ways, nodes):
    for key, (tags, refs) in ways.items():
        if (tags.get("leisure") != "pitch" or len(refs) < 4 or refs[0] != refs[-1]
                or not all(ref in nodes for ref in refs)):
            continue
        shape = Polygon([nodes[ref] for ref in refs])
        if shape.is_valid and shape.area > 1:
            yield key, tags, shape
