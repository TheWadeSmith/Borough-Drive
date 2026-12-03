
"""Source evidence for the shared local roof-form learner."""
import math

import numpy as np
from shapely import intersects_xy

from roof_forms import SHAPES

NATIVE_FORM = "gabled"
ORDINARY_HOMES = {"house", "detached", "semidetached_house"}
ORDINARY_REGIONAL_FAMILIES = {"new england vernacular house", "atlantic southern vernacular house"}
FITTED_FORMS = {"flat": "flat", "gable": "gabled", "hip": "hipped", "shed": "skillion"}
DIMENSIONS = {"roof:height", "roof:levels", "roof:min_height", "roof:orientation", "roof:direction", "roof:angle"}


def registered_footprint(study, tags, use, rendered):
    """Retain a stable original context only for the same intact building."""
    if not study or study[0] != use or tags.get("building") != use or tags.get("_parentOsm"):
        return None
    original = study[1]
    if original is not rendered:
        overlap = original.intersection(rendered).area
        if overlap < .90*(original.area+rendered.area-overlap) or original.hausdorff_distance(rendered) > .75:
            return None
    return original


def group_for(use, footprint):
    """Group comparable ordinary homes using features also known on unsurveyed lots."""
    if use not in ORDINARY_HOMES or not 48 <= footprint.area < 330:
        return None
    ring = list(footprint.minimum_rotated_rectangle.exterior.coords)
    if len(ring) != 5:
        return None
    short, long = sorted(math.dist(a, b) for a, b in zip(ring, ring[1:]))[::2]
    if short < 3.2 or footprint.area < .63*short*long:
        return None
    form = "compact" if long/short <= 1.6 else "elongated"
    family = "duplex" if use == "semidetached_house" else "house"
    return f"{family}:{form}"


def has_dimensions(tags):
    return any(tags.get(key) not in (None, "", "no", "unknown") for key in DIMENSIONS)


def mapped_form(tags, identity, original_form):
    """Accept OSM roof tags, excluding cross-source infill or generated roof tags."""
    namespace, _, key = identity.partition("/")
    if namespace not in ("way", "relation") or not key.isdecimal():
        return None
    if "roof:shape" in tags.get("_ovFields", ()):
        return None
    return original_form if original_form == "flat" or original_form in SHAPES else None


def fitted_label(model, points, footprint_area, *, ortho, original):
    """Require a spatially supported dominant form and an independent vegetation check."""
    if points is None or len(points) < 45 or not model.parts or model.error > .30:
        return None
    if not intersects_xy(original, points[:, 0], points[:, 1]).all():
        return None
    part = max(model.parts, key=lambda section: section.polygon.area)
    if part.polygon.area < .88*footprint_area or part.form not in FITTED_FORMS:
        return None
    if ortho is None or ortho.rgb is None:
        return None
    clear = ortho.clear_roof_pixels(points[:, 0], points[:, 1])
    if clear.mean() < .78:
        return None
    dx, dz = points[clear, 0]-model.cx, points[clear, 1]-model.cz
    local = np.column_stack((dx*model.u+dz*model.v, -dx*model.v+dz*model.u))
    x0, y0, x1, y1 = part.polygon.bounds
    low, high = np.percentile(local, [10, 90], axis=0)
    if np.any(high-low < .55*np.array([x1-x0, y1-y0])):
        return None
    if part.form == "shed":
        # A plane tilted by roof drainage or raster bias does not establish a
        # street-visible shed silhouette. Require both pitch and total rise.
        pitch = math.hypot(*part.planes[0, :2])
        heights = [part.height(x, y) for x, y in part.polygon.exterior.coords]
        if pitch < .12 or max(heights)-min(heights) < .75:
            return None
    return FITTED_FORMS[part.form]
