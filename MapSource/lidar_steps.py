"""Split a flat-roofed footprint into a main block and lower wings from LiDAR roof returns.

Downtown buildings often have a tall street block and a lower rear wing. Built as one
box at the survey's peak, the wing stands several metres too tall. Here the returns
are divided into up to three flat levels, the cells are traced in the building's own axes so
each step runs parallel to the walls, and each lower wing keeps its measured height.
Pitched or uneven roofs, small wings and ambiguous surveys are left whole.
"""
import math

import numpy as np
from shapely import affinity, contains_xy
from shapely.geometry import LineString, box
from shapely.ops import unary_union

CELL = .75           # The survey raster's spacing.
MIN_AREA = 120.      # Smaller footprints keep one height.
MIN_STEP = 2.       # Levels closer than this are one roof.
FLAT = 1.5           # Largest spread (interquartile) of returns on one flat level.
MIN_WING = 25.       # Smallest lower wing, square metres.
MIN_SHARE = .15      # Each level covers at least this share of the returns.
FRONT_KEPT = .8      # The main block keeps this share of the street frontage.


def _axis(poly):
    """Angle (degrees) of the footprint's longest rectangle side."""
    ring = list(poly.minimum_rotated_rectangle.exterior.coords)
    a, b = max(zip(ring, ring[1:]), key=lambda e: math.dist(*e))
    return math.degrees(math.atan2(b[1] - a[1], b[0] - a[0]))


def _threshold(h):
    """Otsu split of heights with at least MIN_SHARE on each side, or None."""
    values = np.sort(h)
    n = len(values)
    lo, hi = int(n * MIN_SHARE), int(n * (1 - MIN_SHARE))
    if hi <= lo:
        return None
    total = np.cumsum(values)
    best, at = -1., None
    for i in range(lo, hi):
        w0, w1 = i, n - i
        m0, m1 = total[i - 1] / w0, (total[-1] - total[i - 1]) / w1
        score = w0 * w1 * (m1 - m0) ** 2
        if score > best:
            best, at = score, (values[i - 1] + values[i]) / 2
    return at


def _spread(v):
    return float(np.subtract(*np.percentile(v, [75, 25])))


def _levels(h):
    """Height cuts between up to three flat roof levels, or None for one roof or a pitched one."""
    values = np.sort(h)
    cuts = []
    for _ in range(2):
        groups = np.split(values, np.searchsorted(values, cuts))
        uneven = [g for g in groups if len(g) and _spread(g) > FLAT]
        if not uneven:
            break
        cut = _threshold(max(uneven, key=len))
        if cut is None:
            return None
        cuts = sorted(cuts + [cut])
    if not cuts:
        return None
    # Judge the levels together: each flat, clearly apart, with few returns in between.
    groups = np.split(values, np.searchsorted(values, cuts))
    medians = [np.median(g) for g in groups if len(g)]
    if (len(medians) != len(cuts) + 1 or any(_spread(g) > FLAT or len(g) < .08 * len(h) for g in groups)
            or min(np.diff(medians)) < MIN_STEP):
        return None
    between = sum(np.sum((h > lo + (hi - lo) * .25) & (h < hi - (hi - lo) * .25)) for lo, hi in zip(medians, medians[1:]))
    return cuts if between <= .1 * len(h) else None


def _neighbourhood(labels, levels):
    padded = np.pad(labels, 1, constant_values=-1)
    views = [padded[1 + dj:1 + dj + labels.shape[0], 1 + di:1 + di + labels.shape[1]]
             for dj in (-1, 0, 1) for di in (-1, 0, 1)]
    return np.stack([sum((v == k).astype(int) for v in views) for k in range(levels)])


def _smooth(labels, levels):
    """Most common level in each observed cell's 3x3 neighbourhood; empty cells stay empty (-1)."""
    counts = _neighbourhood(labels, levels)
    out = labels.copy()
    observed = labels >= 0
    out[observed] = counts.argmax(0)[observed]
    return out


def _fill(labels, levels):
    """Carry the nearest levels out to the walls, where eroded sampling left no returns."""
    for _ in range(12):
        empty = labels < 0
        if not empty.any():
            break
        counts = _neighbourhood(labels, levels)
        reach = empty & (counts.sum(0) > 0)
        labels = labels.copy()
        labels[reach] = (levels - 1 - counts[::-1].argmax(0))[reach]   # Ties go to the higher level.
    return labels


def split(poly, samples):
    """{"high": Polygon, "highHeight": m, "lows": [(Polygon, m)]} or None to keep one block."""
    if poly.area < MIN_AREA or samples is None or len(samples) < 40:
        return None
    h = samples[:, 2]
    cuts = _levels(h)
    if cuts is None:
        return None
    levels = len(cuts) + 1
    top = h[h > cuts[-1]]
    # Trace the levels in the footprint's own axes.
    angle, pivot = _axis(poly), poly.centroid
    local = affinity.rotate(poly, -angle, origin=pivot)
    a = math.radians(-angle)
    d = samples[:, :2] - (pivot.x, pivot.y)
    pts = np.column_stack((d[:, 0] * math.cos(a) - d[:, 1] * math.sin(a), d[:, 0] * math.sin(a) + d[:, 1] * math.cos(a))) + (pivot.x, pivot.y)
    x0, z0 = local.bounds[0], local.bounds[1]
    i = np.floor((pts[:, 0] - x0) / CELL).astype(int)
    j = np.floor((pts[:, 1] - z0) / CELL).astype(int)
    width = math.ceil((local.bounds[2] - x0) / CELL) + 1
    depth = math.ceil((local.bounds[3] - z0) / CELL) + 1
    labels = np.full((depth, width), -1)
    labels[j, i] = np.searchsorted(cuts, h)
    labels = _fill(_smooth(_smooth(labels, levels), levels), levels)
    pieces, taken = [], None
    for level in range(levels - 1):
        cells = [box(x0 + c * CELL, z0 + r * CELL, x0 + (c + 1) * CELL, z0 + (r + 1) * CELL)
                 for r, c in zip(*np.nonzero(labels == level))]
        if not cells:
            continue
        # Close gaps and open single-cell notches, so each step is one straight wall.
        low = unary_union(cells).buffer(CELL, join_style=2).buffer(-2 * CELL, join_style=2).buffer(CELL, join_style=2)
        low = low.simplify(CELL).intersection(local)
        if taken is not None:
            low = low.difference(taken)
        found = [q for q in getattr(low, "geoms", [low]) if q.geom_type == "Polygon" and q.area >= MIN_WING]
        pieces += found
        taken = unary_union(pieces) if pieces else taken
    if not pieces:
        return None
    high = local.difference(taken).buffer(-.05, join_style=2).buffer(.05, join_style=2)
    parts = sorted(getattr(high, "geoms", [high]), key=lambda q: -q.area)
    if not parts or parts[0].geom_type != "Polygon" or parts[0].area < .25 * local.area or sum(q.area for q in parts[1:]) > 2:
        return None
    lows = []
    for piece in pieces:
        mask = contains_xy(piece.buffer(-CELL * .5), pts[:, 0], pts[:, 1])
        if mask.sum() < 10:
            return None
        height = float(np.median(h[mask]))
        if np.median(top) - height < MIN_STEP:
            return None
        lows.append((affinity.rotate(piece, angle, origin=pivot), height))
    return dict(high=affinity.rotate(parts[0], angle, origin=pivot), highHeight=float(np.percentile(top, 85)), lows=lows)


def keeps_front(poly, high, frontage):
    """True when the main block keeps the street frontage. `frontage(a, b)` -> (front, party)."""
    ring = list(poly.exterior.coords)
    front = [LineString(e) for e in zip(ring, ring[1:]) if frontage(*e)[0]]
    total = sum(e.length for e in front)
    if not total:
        return False
    kept = sum(e.intersection(high.buffer(.3)).length for e in front)
    return kept >= total * FRONT_KEPT
