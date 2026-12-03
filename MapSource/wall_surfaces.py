"""Shared district wall finish and metre-space masonry coordinates."""
import math
import re


BRICK_FIELDS = frozenset(("brick", "commonbrick"))
BRICK_LAYERS = frozenset("District finish "+key for key in BRICK_FIELDS)
PLAIN_BRICK = frozenset(("brick", "com brick", "common brick", "red brick"))


def plain_brick(surface, tags, record, historic, *, inferred=False):
    """Admit ordinary masonry supported by compatible finish evidence."""
    if record.get("masonryOpeningAgreement") or any(tags.get(key) for key in (
        "building:colour", "building:color", "building:facade:colour", "building:facade:color",
        "facade:colour", "facade:color"
    )):
        return False
    labels = (tags.get("building:material"), tags.get("building:facade:material"),
              record.get("wall"), historic.get("mat_prim"))
    labels = [re.sub(r"\s+\(\d+\)$","",label.strip().lower()) for label in labels if label]
    # Tenant matches can inform openings but cannot corroborate exterior finish.
    return ((surface == "brick" or not surface and inferred)
            and all(label in PLAIN_BRICK for label in labels))


def wall_uv(points, edge):
    """Project onto one directed wall axis, retaining vertical brick courses."""
    a,b=edge
    length=math.dist(a,b)
    dx,dz=(b[0]-a[0])/length,(b[1]-a[1])/length
    return [(x*dx+z*dz,y) for x,y,z in points]


def wall_local_uv(points, edge, front=None, *, unfold=None):
    """Unfold a reveal while keeping the UVs shared with its field.

    A known face can supply its signed texture direction as (du, dv).
    Existing callers can still use the inferred reveal axis.
    """
    a,b=edge
    length=math.dist(a,b)
    phase=(a[0]*(b[0]-a[0])+a[1]*(b[1]-a[1]))/length
    u0,y0=points[0][:2]
    depth=max(d for _,_,d in points) if front is None else front
    if unfold is not None:
        du,dv=unfold
        return [(phase+u+du*(depth-d),y+dv*(depth-d)) for u,y,d in points]
    if all(abs(y-y0)<.001 for _,y,_ in points):
        return [(phase+u,y+d-depth) for u,y,d in points]
    if all(abs(u-u0)<.001 for u,_,_ in points):
        return [(phase+u+d-depth,y) for u,y,d in points]
    return [(phase+u,y) for u,y,_ in points]
