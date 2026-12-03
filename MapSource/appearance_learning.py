"""Learn local roof and wall categories from source-labelled buildings on completed jobs."""

from collections import Counter, defaultdict
from contextlib import closing
from pathlib import Path
import re
import sqlite3
from zlib import crc32

from height_learning import _FEATURE, _RADIUS_BLOCKS, _block, _validation_block


_DATABASE = "building-appearance-v1.sqlite3"
_LIMIT = 32768
_TASKS = {"roof", "facade"}
_CODE = re.compile(r"[a-z0-9_:/|. -]{1,96}")
_TRUST = {"lidar": 1, "mapped": 2, "survey": 3}
_COLUMNS = "task, feature, country, region, north, east, context, baseline, label, source"


def _valid(row):
    if not isinstance(row, (list, tuple)) or len(row) != 10:
        return False
    task, feature, country, region, north, east, context, baseline, label, source = row
    return (isinstance(task, str) and task in _TASKS
            and isinstance(feature, str) and _FEATURE.fullmatch(feature)
            and isinstance(country, str) and re.fullmatch("[A-Z]{2}", country)
            and isinstance(region, str) and len(region) <= 80
            and type(north) is int and -45000 <= north <= 45000
            and type(east) is int and -90000 <= east <= 90000
            and all(isinstance(code, str) and _CODE.fullmatch(code) for code in (context, baseline, label))
            and isinstance(source, str) and source in _TRUST)


def commit_observations(cache_dir, rows):
    if not cache_dir or not isinstance(rows, (list, tuple)) or not 0 < len(rows) <= _LIMIT:
        return 0
    accepted = [(*r, _TRUST[r[-1]], crc32(r[1].encode("ascii"))) for r in rows if _valid(r)]
    if not accepted:
        return 0
    try:
        path = Path(cache_dir) / _DATABASE
        path.parent.mkdir(parents=True, exist_ok=True)
        with closing(sqlite3.connect(path, timeout=1)) as db, db:
            db.execute("BEGIN IMMEDIATE")
            db.execute("""CREATE TABLE IF NOT EXISTS labels (
                task TEXT, feature TEXT, country TEXT, region TEXT, north INTEGER, east INTEGER,
                context TEXT, baseline TEXT, label TEXT, source TEXT, trust INTEGER, priority INTEGER,
                PRIMARY KEY(task, feature)) WITHOUT ROWID""")
            db.executemany("""INSERT INTO labels VALUES (?,?,?,?,?,?,?,?,?,?,?,?)
                ON CONFLICT(task,feature) DO UPDATE SET
                  (country,region,north,east,context,baseline,label,source,trust)=
                  (excluded.country,excluded.region,excluded.north,excluded.east,excluded.context,
                   excluded.baseline,excluded.label,excluded.source,excluded.trust)
                WHERE excluded.trust >= trust AND (country,region,north,east,context,baseline,label,source) !=
                  (excluded.country,excluded.region,excluded.north,excluded.east,excluded.context,
                   excluded.baseline,excluded.label,excluded.source)""", accepted)
            changed = db.total_changes
            if changed:
                excess = db.execute("SELECT COUNT(*) FROM labels").fetchone()[0] - _LIMIT
                if excess > 0:
                    db.execute("""DELETE FROM labels WHERE (task,feature) IN
                        (SELECT task,feature FROM labels ORDER BY priority DESC, feature DESC, task LIMIT ?)""",
                               (excess,))
            return changed
    except (sqlite3.Error, OSError, ValueError):
        return 0


def _mode(counts):
    return min(counts, key=lambda k: (-counts[k], k))


class AppearanceLearner:
    """A context majority must outperform both the native rule and the area's common class."""

    def __init__(self, cache_dir, country, region, latitude, longitude):
        self.cache_dir = cache_dir
        self.country = str(country or "").upper()
        self.region = str(region or "")
        self.center = _block(latitude, longitude)
        self._pending = {}
        self._seen = set()
        self._rules = {}
        self.metrics = []
        if not cache_dir or self.center is None:
            return
        try:
            path = Path(cache_dir) / _DATABASE
            if not path.is_file():
                return
            n, e = self.center
            with closing(sqlite3.connect(path.resolve().as_uri() + "?mode=ro", uri=True, timeout=1)) as db:
                rows = db.execute(f"""SELECT {_COLUMNS} FROM labels WHERE country=? AND region=?
                    AND north BETWEEN ? AND ? AND east BETWEEN ? AND ? LIMIT ?""",
                                  (self.country, self.region, n-_RADIUS_BLOCKS, n+_RADIUS_BLOCKS,
                                   e-_RADIUS_BLOCKS, e+_RADIUS_BLOCKS, _LIMIT))
                self._fit(rows)
        except (sqlite3.Error, OSError, ValueError):
            self._rules.clear()

    def _fit(self, rows):
        groups = defaultdict(list)
        totals = defaultdict(Counter)
        for row in rows:
            if not _valid(row):
                continue
            task, feature, _, _, n, e, group, baseline, label, _ = row
            block = (n, e)
            validation = _validation_block(block)
            self._seen.add((task, feature))
            groups[task, group].append((validation, block, baseline, label))
            if not validation:
                totals[task][label] += 1
        for (task, group), records in groups.items():
            train = [r for r in records if not r[0]]
            test = [r for r in records if r[0]]
            if (len(train) < 24 or len(test) < 12 or len({r[1] for r in train}) < 3
                    or len({r[1] for r in test}) < 2):
                continue
            chosen = _mode(Counter(r[3] for r in train))
            majority = _mode(totals[task])
            hits = sum(r[3] == chosen for r in test)
            majority_hits = sum(r[3] == majority for r in test)
            baseline_hits = sum(r[2] == r[3] for r in test)
            accepted = (hits >= .80*len(test) and hits-max(majority_hits, baseline_hits) >= max(2, .1*len(test)))
            self.metrics.append(dict(task=task, group=group, train=len(train), validation=len(test),
                                     category=chosen, hits=hits, baselineHits=baseline_hits,
                                     majorityHits=majority_hits, accepted=accepted))
            if accepted:
                self._rules[task, group] = chosen

    def observe(self, task, feature_id, latitude, longitude, group, baseline, label, source):
        block = _block(latitude, longitude)
        if block is None:
            return
        row = (task, feature_id, self.country, self.region, *block, group, baseline, label, source)
        if not _valid(row):
            return
        key = (task, feature_id)
        old = self._pending.get(key)
        if old and _TRUST[old[-1]] > _TRUST[source]:
            return
        if old or len(self._pending) < _LIMIT:
            self._pending[key] = row

    def predict(self, task, feature_id, latitude, longitude, group):
        block = _block(latitude, longitude)
        if (self.center is None or block is None or not isinstance(feature_id, str)
                or not _FEATURE.fullmatch(feature_id) or (task, feature_id) in self._seen
                or any(abs(a-b) > _RADIUS_BLOCKS for a,b in zip(self.center, block))):
            return None
        return self._rules.get((task, group))

    def observations(self):
        return list(self._pending.values())

    def commit(self):
        return commit_observations(self.cache_dir, self.observations())
