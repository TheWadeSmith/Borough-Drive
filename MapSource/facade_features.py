"""Awnings, canopies, balconies and pilasters the AI saw on a building front.

measured_elevation.build calls draw() with the front's Front, the features in
wall metres ([left, bottom, right, top]) and the openings already carved. Depth d
grows away from the wall: the wall face is at about WALL, glass sits behind it.
"""
import numpy as np

WALL = .195           # Same plane the elevation's bands and lintels stand on.
HEADROOM = 2.3        # Nothing hangs lower over the sidewalk.
AWNING_DEPTH = 1.0
BALCONY_DEPTH = .85
RAIL_HEIGHT = 1.0


def _pigment(colour):
    # Same daylight estimate measured_elevation uses for photo samples.
    return np.uint8(np.clip(np.array(colour[:3]) * 1.26 + 9, 0, 246)).tolist()


def _both(front, points, colour):
    """A thin surface seen from either side."""
    front.face(points, colour, 0, _fan(len(points)))
    front.face(points[::-1], colour, 0, _fan(len(points)))


def _fan(n):
    return [i for k in range(1, n - 1) for i in (0, k, k + 1)]


def _covers_opening(box, openings, share):
    l, lo, r, hi = box
    area = max(1e-9, (r - l) * (hi - lo))
    for a, b, c, d in openings:
        if max(0., min(r, c) - max(l, a)) * max(0., min(hi, d) - max(lo, b)) > share * area:
            return True
    return False


def awning(front, box, colour, height, openings=()):
    """A sloped cover from the top of its box, with a hanging valance.

    An awning hangs above the openings it shelters. If its box would cross a
    window or door, it moves up to just above that opening's head, or is left
    out when that would run into the openings of the floor above."""
    l, lo, r, top = box
    crossed = [hi for a, b, c, hi in openings if min(r, c) - max(l, a) > .05 and b < top < hi]
    if crossed:
        top = max(crossed) + .12
        if any(min(r, c) - max(l, a) > .05 and b < top + .05 and hi > top for a, b, c, hi in openings):
            return False
    top = min(top, height - .1)
    drop = min(.7, top - HEADROOM - .25)
    if drop < .15 or r - l < .6:
        return False
    outer, d0, d1 = top - drop, WALL + .02, WALL + AWNING_DEPTH
    _both(front, [(l, outer, d1), (l, top, d0), (r, top, d0), (r, outer, d1)], colour)
    _both(front, [(l, outer - .25, d1), (l, outer, d1), (r, outer, d1), (r, outer - .25, d1)], colour)
    for u in (l, r):
        _both(front, [(u, top, d0), (u, outer, d1), (u, outer - .25, d1)], colour)
    return True


def balcony(front, box, colour, height):
    """A slab at the bottom of its box with a railing of thin balusters."""
    l, floor, r, _ = box
    if floor < HEADROOM + .1 or floor + RAIL_HEIGHT > height or r - l < .8:
        return False
    d0, d1, slab = WALL, WALL + BALCONY_DEPTH, .14
    front.shelf(l, r, floor - slab, floor, d1, d0, colour)
    front.face([(l, floor - slab, d0), (l, floor - slab, d1), (r, floor - slab, d1), (r, floor - slab, d0)], colour, 0)
    rail = [max(0, c - 40) for c in colour]
    front.shelf(l, r, floor + RAIL_HEIGHT - .05, floor + RAIL_HEIGHT, d1, d1 - .06, rail)
    for u in np.arange(l + .06, r - .03, .13):
        _both(front, [(u - .012, floor, d1 - .03), (u - .012, floor + RAIL_HEIGHT - .05, d1 - .03),
                      (u + .012, floor + RAIL_HEIGHT - .05, d1 - .03), (u + .012, floor, d1 - .03)], rail)
    for u in (l, r):
        _both(front, [(u, floor + RAIL_HEIGHT - .05, d0), (u, floor + RAIL_HEIGHT, d0),
                      (u, floor + RAIL_HEIGHT, d1), (u, floor + RAIL_HEIGHT - .05, d1)], rail)
    return True


def pilaster(front, box, colour, openings):
    """A shallow upright strip between openings."""
    l, lo, r, hi = box
    if not (.12 < r - l < 1.2 and hi - lo > 1.5 and hi - lo > 2.5 * (r - l)):
        return False
    if _covers_opening(box, openings, .15):
        return False
    front.shelf(l, r, lo, hi, WALL + .1, WALL, colour)
    return True


def draw(front, features, openings, height, span):
    """Build what can be built; returns how many features were drawn."""
    drawn = 0
    for feature in features:
        colour = _pigment(feature["colour"])
        kind, (l, lo, r, hi) = feature["kind"], feature["box"]
        box = [max(.02, l), lo, min(span - .02, r), hi]  # Never past the ends of the wall.
        if box[2] - box[0] < .1:
            continue
        if kind in ("awning", "canopy"):
            drawn += awning(front, box, colour, height, openings)
        elif kind == "balcony":
            drawn += balcony(front, box, colour, height)
        elif kind in ("pilasters", "columns"):
            drawn += pilaster(front, box, colour, openings)
    return drawn
