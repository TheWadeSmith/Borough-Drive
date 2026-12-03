"""Local building-height fallback, qualified on measured buildings from held-out blocks."""

from bisect import bisect_right
from collections import defaultdict
from contextlib import closing
import math
from pathlib import Path
import re
import sqlite3
from statistics import median
from zlib import crc32


_DATABASE = "building-heights-v2.sqlite3"
_MAX_ROWS = 32768
# A block spans about 220 m north/south. Retain block coordinates only.
_BLOCKS_PER_DEGREE = 500
_RADIUS_BLOCKS = 50
_AREA_CUTS = (75, 150, 300, 750, 2000)
_FEATURE = re.compile(r"(?:way|relation)/[1-9][0-9]{0,18}")
_BUILDING = re.compile(r"[a-z0-9_:-]{1,48}")
_SOURCES = ("lidar", "municipal")
_SURVEY_ID = re.compile(r"(?:frederick-county-md|nyc-bin)/[1-9][0-9]{0,18}")


def _bounded(value, low, high):
    return type(value) in (float, int) and low <= value <= high


def _block(latitude, longitude):
    if _bounded(latitude, -90, 90) and _bounded(longitude, -180, 180):
        return (math.floor(latitude * _BLOCKS_PER_DEGREE),
                math.floor(longitude * _BLOCKS_PER_DEGREE))
    return None


def _validation_block(block):
    return crc32(f"{block[0]},{block[1]}".encode("ascii")) % 4 == 0


def _valid_row(row):
    if not isinstance(row, (list, tuple)) or len(row) != 11:
        return False
    feature, country, region, north, east, kind, area, baseline, height, source, survey_id = row
    return (isinstance(feature, str) and _FEATURE.fullmatch(feature)
            and isinstance(country, str) and re.fullmatch("[A-Z]{2}", country)
            and isinstance(region, str) and len(region) <= 80
            and type(north) == int and -45000 <= north <= 45000
            and type(east) == int and -90000 <= east <= 90000
            and isinstance(kind, str) and _BUILDING.fullmatch(kind)
            and _bounded(area, 1, 1_000_000) and _bounded(baseline, 2, 500)
            and _bounded(height, 2, 500) and source in _SOURCES
            and (survey_id is None if source=="lidar" else (
                isinstance(survey_id,str) and _SURVEY_ID.fullmatch(survey_id))))


_TABLE = """CREATE TABLE IF NOT EXISTS observations (
    feature TEXT PRIMARY KEY, country TEXT NOT NULL, region TEXT NOT NULL,
    north INTEGER NOT NULL, east INTEGER NOT NULL, kind TEXT NOT NULL,
    area REAL NOT NULL, baseline REAL NOT NULL, height REAL NOT NULL, source TEXT NOT NULL,
    survey_id TEXT UNIQUE, priority INTEGER NOT NULL
) WITHOUT ROWID"""
_MERGE = """INSERT INTO observations VALUES (?,?,?,?,?,?,?,?,?,?,?,?)
    ON CONFLICT(feature) DO UPDATE SET
        (country,region,north,east,kind,area,baseline,height,source,survey_id) =
        (excluded.country,excluded.region,excluded.north,excluded.east,excluded.kind,
         excluded.area,excluded.baseline,excluded.height,excluded.source,excluded.survey_id)
    WHERE (observations.source != 'municipal' OR excluded.source = 'municipal')
    AND (country,region,north,east,kind,area,baseline,height,source,survey_id) IS NOT
        (excluded.country,excluded.region,excluded.north,excluded.east,excluded.kind,
         excluded.area,excluded.baseline,excluded.height,excluded.source,excluded.survey_id)"""


def _unique_surveys(db, rows):
    """Keep one municipal survey independent even across overlapping, concurrent renders."""
    db.execute("CREATE TABLE IF NOT EXISTS ambiguous_surveys (id TEXT PRIMARY KEY) WITHOUT ROWID")
    owners = dict(db.execute("SELECT survey_id,feature FROM observations WHERE survey_id IS NOT NULL"))
    conflicts = {r[0] for r in db.execute("SELECT id FROM ambiguous_surveys")}
    new_conflicts = set()
    for row in rows:
        survey_id = row[10]
        if survey_id and owners.setdefault(survey_id, row[0]) != row[0] and survey_id not in conflicts:
            new_conflicts.add(survey_id)
    if new_conflicts:
        db.executemany("INSERT INTO ambiguous_surveys VALUES (?)", ((s,) for s in new_conflicts))
        db.executemany("DELETE FROM observations WHERE survey_id=?", ((s,) for s in new_conflicts))
        # Conflicting claims are uncommon, but never let their cache grow indefinitely.
        db.execute("DELETE FROM ambiguous_surveys WHERE id IN "
                   "(SELECT id FROM ambiguous_surveys ORDER BY id LIMIT -1 OFFSET ?)", (_MAX_ROWS,))
        conflicts.update(new_conflicts)
    return [row for row in rows if row[10] not in conflicts]


def commit_observations(cache_dir, rows):
    """Merge a completed render's labels in one transaction. Duplicate rows are no-ops."""
    if not cache_dir or not isinstance(rows, (tuple, list)) or not 0 < len(rows) <= _MAX_ROWS:
        return 0
    accepted = [(*row, crc32(row[0].encode("ascii"))) for row in rows if _valid_row(row)]
    if not accepted:
        return 0
    try:
        path = Path(cache_dir) / _DATABASE
        path.parent.mkdir(parents=True, exist_ok=True)
        with closing(sqlite3.connect(path, timeout=2)) as db, db:
            db.execute("BEGIN IMMEDIATE")
            db.execute(_TABLE)
            unique_rows = _unique_surveys(db, accepted)
            before_merge = db.total_changes
            db.executemany(_MERGE, unique_rows)
            changed = db.total_changes - before_merge
            if changed:
                # A stable sample across renders bounds disk usage without favoring repeated areas.
                excess = db.execute("SELECT COUNT(*) FROM observations").fetchone()[0] - _MAX_ROWS
                if excess > 0:
                    db.execute("""DELETE FROM observations WHERE feature IN
                        (SELECT feature FROM observations ORDER BY priority DESC, feature DESC LIMIT ?)""",
                               (excess,))
            return changed
    except (OSError, sqlite3.Error, ValueError):
        return 0


class HeightLearner:
    """One frozen, local model per job. Observations never influence their collecting render."""

    def __init__(self, cache_dir, country, region, latitude, longitude):
        self.cache_dir = cache_dir
        self.country = str(country or "").upper()
        self.region = str(region or "")
        self.center = _block(latitude, longitude)
        self.status = "cold"
        self.metrics = []
        self._pending = {}
        self._models = {}
        self._seen = set()
        if not cache_dir or self.center is None or not re.fullmatch("[A-Z]{2}", self.country):
            self.status = "unavailable"
            return
        try:
            path = Path(cache_dir) / _DATABASE
            if not path.is_file():
                return
            north, east = self.center
            with closing(sqlite3.connect(path.resolve().as_uri() + "?mode=ro", uri=True, timeout=1)) as db:
                rows = db.execute("""SELECT feature,country,region,north,east,kind,area,baseline,height,source,survey_id
                    FROM observations WHERE country=? AND region=? AND north BETWEEN ? AND ?
                    AND east BETWEEN ? AND ? LIMIT ?""",
                                  (self.country, self.region, north - _RADIUS_BLOCKS, north + _RADIUS_BLOCKS,
                                   east - _RADIUS_BLOCKS, east + _RADIUS_BLOCKS, _MAX_ROWS))
                self._fit(rows)
        except (OSError, sqlite3.Error, ValueError):
            self.status = "unavailable"

    def _fit(self, rows):
        groups = defaultdict(list)
        for row in rows:
            if not _valid_row(row):
                continue
            feature, _, _, north, east, kind, area, baseline, height, _, _ = row
            block = (north, east)
            example = (block, area, baseline, height, _validation_block(block))
            groups[kind, bisect_right(_AREA_CUTS, area)].append(example)
            groups[kind, None].append(example)
            self._seen.add(feature)
        # Qualify specific size bands first. A pooled estimate must earn its
        # place on the buildings that can actually reach that fallback.
        for key in sorted(groups, key=lambda k: (k[1] is None, k[0], k[1])):
            examples = groups[key]
            training = [e for e in examples if not e[4]]
            validation = [e for e in examples if e[4]]
            if key[1] is None:
                validation = [e for e in validation
                              if (key[0], bisect_right(_AREA_CUTS, e[1])) not in self._models]
            if (len(training) < 24 or len(validation) < 8 or len({e[0] for e in training}) < 3
                    or len({e[0] for e in validation}) < 2):
                continue
            # The median minimizes absolute error and limits the effect of atypical tall buildings.
            estimate = round(median(e[3] for e in training), 2)
            area_min = min(e[1] for e in training)
            area_max = max(e[1] for e in training)
            supported = [e for e in validation if area_min <= e[1] <= area_max]
            if len(supported) < 8 or len({e[0] for e in supported}) < 2:
                continue
            baseline_mae = math.fsum(abs(e[2] - e[3]) for e in supported) / len(supported)
            model_mae = math.fsum(abs(estimate - e[3]) for e in supported) / len(supported)
            accepted = baseline_mae - model_mae >= max(.25, .1 * baseline_mae)
            self.metrics.append(dict(buildingType=key[0], areaBin=key[1], training=len(training),
                                     validation=len(supported), baselineMAE=round(baseline_mae, 3),
                                     modelMAE=round(model_mae, 3), accepted=accepted))
            # A mature group that fails its own check must keep its fallback.
            self._models[key] = (estimate if accepted else None, area_min, area_max)
            if accepted:
                self.status = "ready"

    def observe(self, feature_id, latitude, longitude, building_type, footprint_m2, baseline_m,
                measured_m, source, survey_id=None):
        block = _block(latitude, longitude)
        if block is None or self.status == "unavailable":
            return
        row = (feature_id, self.country, self.region, *block, building_type, footprint_m2,
               baseline_m, measured_m, source, survey_id)
        if not _valid_row(row):
            return
        if feature_id in self._pending:
            if self._pending[feature_id][9] == "municipal" and source != "municipal":
                return
        elif len(self._pending) >= _MAX_ROWS:
            return
        self._pending[feature_id] = row

    def predict(self, feature_id, latitude, longitude, building_type, footprint_m2):
        if (self.status != "ready" or not isinstance(feature_id, str) or not _FEATURE.fullmatch(feature_id)
                or feature_id in self._seen or not isinstance(building_type, str)
                or not _bounded(footprint_m2, 1, 1_000_000)):
            return None
        block = _block(latitude, longitude)
        if block is None or any(abs(a - b) > _RADIUS_BLOCKS for a, b in zip(block, self.center)):
            return None
        narrow = (building_type, bisect_right(_AREA_CUTS, footprint_m2))
        model = self._models.get(narrow, self._models.get((building_type, None)))
        if model and model[1] <= footprint_m2 <= model[2]:
            return model[0]
        return None

    def observations(self):
        return list(self._pending.values())

    def commit(self):
        return commit_observations(self.cache_dir, self.observations())
