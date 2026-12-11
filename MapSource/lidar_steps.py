"""Split a footprint into blocks at their own LiDAR-measured roof heights.

Downtown buildings often have a tall street block and a lower rear wing, a low
shopfront before a taller block, a gabled front over a flat rear, or a tower over one
corner. Built as one box at the survey's peak, the lower parts stand several metres too
tall. Here the returns are traced in the building's own axes, so each step runs parallel
to the walls, and divided where the roof jumps: a slope is continuous, a step is not.
Each block keeps its measured height; a block whose returns slope is pitched, and the
caller drapes it with the survey. Small blocks and ambiguous surveys are left whole.
"""
import math

import numpy as np
from shapely import affinity, contains_xy, snap
from shapely.geometry import LineString, box
from shapely.ops import unary_union

CELL = .75           # The survey raster's spacing.
MIN_AREA = 120.      # Smaller footprints keep one height.
MIN_STEP = 2.        # Blocks closer than this in height are one roof.
JUMP = 1.2           # Largest rise between neighbouring cells on one roof; diagonals allow sqrt(2) times this.
FLAT = .8            # Largest spread (interquartile) of returns on one flat block.
PLANE = .45          # Largest RMS misfit of a sloping block's returns to one plane or a pair (a gable).
MIN_WING = 25.       # Smallest block, square metres.
MIN_SHARE = .06      # Each block holds at least this share of the returns.


def _axis(poly):
    """Angle (degrees) of the footprint's longest rectangle side."""
    ring = list(poly.minimum_rotated_rectangle.exterior.coords)
    a, b = max(zip(ring, ring[1:]), key=lambda e: math.dist(*e))
    return math.degrees(math.atan2(b[1] - a[1], b[0] - a[0]))


def _spread(v):
    return float(np.subtract(*np.percentile(v, [75, 25])))


def _shifted(grid, dj, di, fill):
    out = np.full(grid.shape, fill, dtype=grid.dtype)
    rows, cols = grid.shape
    out[max(0, -dj):rows - max(0, dj), max(0, -di):cols - max(0, di)] = grid[max(0, dj):rows - max(0, -dj), max(0, di):cols - max(0, -di)]
    return out


NEIGHBOURS = [(dj, di) for dj in (-1, 0, 1) for di in (-1, 0, 1) if dj or di]


def _surface(heights):
    """Median of each observed cell's 3x3 neighbourhood, so a stray return links or splits nothing."""
    stack = np.stack([heights] + [_shifted(heights, dj, di, np.nan) for dj, di in NEIGHBOURS])
    out = np.full(heights.shape, np.nan)
    seen = np.isfinite(heights)
    out[seen] = np.nanmedian(stack[:, seen], axis=0)
    return out


MAX_UNSUPPORTED_SHARE = .08  # Allow small unobserved corners after the 2.25 m neighborhood.


def supported_cells(observed, row_radius, col_radius):
    """Centers within a rectangular neighborhood of an observed raster cell."""
    rows, cols = observed.shape
    horizontal = observed.copy()
    for shift in range(1, min(cols, col_radius + 1)):
        horizontal[:, shift:] |= observed[:, :-shift]
        horizontal[:, :-shift] |= observed[:, shift:]
    supported = horizontal.copy()
    for shift in range(1, min(rows, row_radius + 1)):
        supported[shift:, :] |= horizontal[:-shift, :]
        supported[:-shift, :] |= horizontal[shift:, :]
    return supported


def _components(surface):
    """Label cells joined by neighbours within JUMP of each other; -1 where nothing was observed."""
    seen = np.isfinite(surface)
    labels = np.where(seen, np.arange(surface.size).reshape(surface.shape), -1)
    big = surface.size
    while True:
        best = np.where(seen, labels, big)
        for dj, di in NEIGHBOURS:
            limit = JUMP * (math.sqrt(2) if dj and di else 1)
            near = _shifted(surface, dj, di, np.nan)
            linked = seen & (np.abs(near - surface) <= limit)
            best = np.where(linked, np.minimum(best, _shifted(labels, dj, di, big)), best)
        # Labels are grid indices in the same connected component. Follow one more
        # link per pass to avoid rescanning large, smooth roofs once per cell of span.
        best[seen] = best.ravel()[best[seen]]
        if (best[seen] == labels[seen]).all():
            return labels
        labels = np.where(seen, best, -1)


def _blocks(surface, labels, total):
    """Rank-labelled blocks, lowest first, after merging neighbours less than MIN_STEP apart."""
    while True:
        ids = [k for k in np.unique(labels) if k >= 0]
        medians = {k: float(np.median(surface[labels == k])) for k in ids}
        merged = False
        for k in sorted(ids, key=lambda k: (labels == k).sum()):
            mask = labels == k
            touching = set()
            for dj, di in NEIGHBOURS:
                touching |= set(np.unique(_shifted(labels, dj, di, -1)[mask]))
            touching -= {k, -1}
            close = [m for m in touching if abs(medians[m] - medians[k]) < MIN_STEP]
            if close:
                labels = np.where(mask, max(close, key=lambda m: (labels == m).sum()), labels)
                merged = True
                break
        if not merged:
            break
    # Too small to be a block: the neighbours absorb it.
    for k in [k for k in np.unique(labels) if k >= 0]:
        if (labels == k).sum() < max(10, MIN_SHARE * total):
            labels = np.where(labels == k, -1, labels)
    ids = sorted((k for k in np.unique(labels) if k >= 0), key=lambda k: np.median(surface[labels == k]))
    ranked = np.full(labels.shape, -1)
    for rank, k in enumerate(ids):
        ranked[labels == k] = rank
    return ranked, len(ids)


def _measured_steps(raw, labels, levels):
    """Every proposed level needs a jump at a measured edge, not just a missing band."""
    witnessed = set()
    for dj, di in ((0, 1), (1, 0), (1, 1), (1, -1)):
        neighbor = _shifted(labels, dj, di, -1)
        distinct = (labels >= 0) & (neighbor >= 0) & (labels != neighbor)
        jump = np.abs(raw - _shifted(raw, dj, di, np.nan)) > JUMP * math.hypot(dj, di)
        contact = distinct & jump
        witnessed.update(np.unique(labels[contact]))
        witnessed.update(np.unique(neighbor[contact]))
    return len(witnessed) == levels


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


def _plane_misfit(xy, h):
    design = np.column_stack((xy, np.ones(len(h))))
    fit = np.linalg.lstsq(design, h, rcond=None)[0]
    return float(np.sqrt(np.mean((design @ fit - h) ** 2)))


def _smooth_slope(xy, h):
    """True when one plane, or two meeting along either axis (a gable), fits the returns closely."""
    best = _plane_misfit(xy, h)
    for axis in (0, 1):
        cut = np.median(xy[:, axis])
        halves = [xy[:, axis] < cut, xy[:, axis] >= cut]
        if min(m.sum() for m in halves) >= 8:
            best = min(best, math.sqrt(sum(_plane_misfit(xy[m], h[m]) ** 2 * m.sum() for m in halves) / len(h)))
    return best <= PLANE


def _parts(shape):
    return [q for q in getattr(shape, "geoms", [shape]) if q.geom_type == "Polygon" and not q.is_empty]


def _square(piece, local):
    """A block that nearly fills its rectangle in the building's axes becomes a rectangle,
    so a step left ragged by returns straddling it is one straight wall. A single step
    inside the footprint is placed where the block keeps its traced area."""
    bounds = list(piece.bounds)
    rect = box(*bounds).intersection(local)
    if rect.geom_type != "Polygon" or piece.symmetric_difference(rect).area > .12 * piece.area:
        return piece
    inner = [k for k in range(4) if abs(bounds[k] - local.bounds[k]) > CELL]
    if len(inner) == 1:
        k = inner[0]
        lo, hi = sorted((bounds[k], bounds[(k + 2) % 4]))
        for _ in range(30):
            bounds[k] = (lo + hi) / 2
            area = box(*bounds).intersection(local).area
            if (area > piece.area) == (k < 2):
                lo = bounds[k]
            else:
                hi = bounds[k]
        rect = box(*bounds).intersection(local)
    return rect if rect.geom_type == "Polygon" else piece


def split(poly, samples):
    """[(Polygon, height, sloped)] blocks that tile the footprint, or None to keep one block.

    A block whose returns fit a plane or a gable is sloped: it carries the 85th percentile
    of its returns, as a single survey-measured roof does, and the caller drapes it. Any
    other block is built flat at the median of its returns."""
    if poly.area < MIN_AREA or samples is None or len(samples) < 40:
        return None
    h = samples[:, 2]
    if np.ptp(h) < MIN_STEP:
        return None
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
    sums, counts = np.zeros((depth, width)), np.zeros((depth, width))
    np.add.at(sums, (j, i), h)
    np.add.at(counts, (j, i), 1)
    raw = np.where(counts > 0, sums / np.maximum(counts, 1), np.nan)
    # Join cells on a smoothed surface, so a stray return links nothing, but judge each cell by its own returns.
    labels, levels = _blocks(raw, _components(_surface(raw)), int((counts > 0).sum()))
    if levels < 2:
        return None
    if not _measured_steps(raw, labels, levels):
        return None
    observed_levels = labels
    level_of = observed_levels[j, i]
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
        found = [(_square(q, local), level) for q in _parts(low) if q.area >= MIN_WING]
        pieces += found
        if found:
            taken = unary_union([q for q, _ in pieces])
    if not pieces:
        return None
    rest = sorted(_parts(local.difference(taken).buffer(-.05, join_style=2).buffer(.05, join_style=2)), key=lambda q: -q.area)
    kept = [q for q in rest if q.area >= MIN_WING]
    if not kept or sum(q.area for q in rest) - sum(q.area for q in kept) > 2:
        return None
    pieces += [(q, levels - 1) for q in kept]
    blocks = []
    cx = x0 + (np.arange(width) + .5) * CELL
    cz = z0 + (np.arange(depth) + .5) * CELL
    for piece, level in pieces:
        core = piece.buffer(-CELL * .5)
        # Erosion and raster rotation leave small gaps even on a fully surveyed
        # roof. A broad unsampled region cannot establish the height of this block.
        in_core = contains_xy(core, cx[None, :], cz[:, None])
        supported = supported_cells(observed_levels == level, 3, 3)
        if np.count_nonzero(in_core & ~supported) > MAX_UNSUPPORTED_SHARE * np.count_nonzero(in_core):
            return None
        inside = contains_xy(core, pts[:, 0], pts[:, 1])
        mine = inside & (level_of == level)
        own = h[mine]
        if len(own) < 10 or len(own) < inside.sum() * .5:
            return None
        sloped = _spread(own) > FLAT and _smooth_slope(pts[mine], own)
        # Outer walls land exactly on the footprint's own vertices.
        block = snap(affinity.rotate(piece, angle, origin=pivot), poly, .05)
        blocks.append((block, float(np.percentile(own, 85) if sloped else np.median(own)), sloped))
    heights = sorted(height for _, height, _ in blocks)
    if heights[-1] - heights[0] < MIN_STEP:
        return None
    return blocks


def facade_split(poly, blocks, frontage, *, tenant_edges=(), mapped_doors=()):
    """(facade polygon, height, sloped, wings) or None. `frontage(a, b)` -> (front, party).

    Facade evidence (photos, storefronts, addresses) is keyed by the footprint's street
    edges, and only one block gets a facade. So every street edge must stay whole, with
    its original coordinates, on one block: the footprint less the other blocks."""
    ring = list(poly.exterior.coords)
    fronts = {tuple(map(tuple, edge)) for edge in tenant_edges}
    for edge in zip(ring, ring[1:]):
        if frontage(*edge)[0] or any(LineString(edge).distance(door) <= .55 for door in mapped_doors):
            fronts.add(edge)
    if not fronts:
        return None
    for k, (block, height, sloped) in enumerate(blocks):
        others = [b for j, b in enumerate(blocks) if j != k]
        wings = unary_union([b[0] for b in others])
        # Rotation can put a wing corner a few ulps off its original perimeter
        # segment. Node that segment before clipping: a hairline remnant otherwise
        # becomes a long full-height wall when the facade ring is extruded.
        facade = snap(poly, wings, 1e-7).difference(wings)
        if facade.geom_type != "Polygon":
            continue
        if facade.boundary.hausdorff_distance(block.boundary) > .05:
            continue
        edges = set(zip(facade.exterior.coords, list(facade.exterior.coords)[1:]))
        edges |= {(b, a) for a, b in edges}
        if all(e in edges for e in fronts):
            return facade, height, sloped, others
    return None
