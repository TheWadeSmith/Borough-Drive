"""Place sourced street openings in the existing façade plane and shell envelope."""
import math

from shapely.geometry import Polygon

import opening_clearance as clearance
from street_carpentry import Elevation

GLASS = ((59, 77, 81), 23)
SASH = ((184, 178, 156), 0)
TIMBER = ((89, 65, 50), 0)


def grounded_part(edge, parts, heights):
    if len(parts)!=len(heights):
        return None
    a,b=edge
    span=math.dist(a,b)
    if span<=.20:
        return None
    dx,dz=(b[0]-a[0])/span,(b[1]-a[1])/span
    # Sample just inside the registered wall, with room for corner tolerances.
    # A single grounded part must back the face; stacked or overlapping claims abstain.
    strip=Polygon([(a[0]+dx*u-dz*d,a[1]+dz*u+dx*d)
                   for u,d in ((.10,.04),(span-.10,.04),(span-.10,.18),(.10,.18))])
    owners=[(tags,part,bottom,top) for (tags,part),(bottom,top,_) in zip(parts,heights)
            if part.intersection(strip).area>.0001]
    if len(owners)!=1:
        return None
    tags,part,bottom,top=owners[0]
    if tags.get("building:part")=="yes" and bottom<=.10 and part.covers(strip):
        return tags,part,top
    return None


def grounded_part_eave(edge, shell_eave, parts, heights):
    owner = grounded_part(edge,parts,heights)
    return min(shell_eave,owner[2]) if owner else None


def same_wall(first, second):
    """Recognize a complete forward-facing edge, including after polygon clipping."""
    return all(math.dist(a,b) <= .02 for a,b in zip(first,second))


def build(edge, eave, evidence, wall_datum, group, face, absolute_face, entry_grade, allow_door):
    span = math.dist(*edge)
    kit = Elevation(edge, group, face)
    kit.detail_layer = "Sourced street openings"
    windows = []
    for axis, width, sill, head, kind in evidence["windows"]:
        u = axis * span
        left, right = u - width / 2, u + width / 2
        if head + .22 > eave or not clearance.window(edge, left - .11, right + .11, sill - .08, head + .08):
            continue
        # Keep the masonry field and fit glazing behind the face of the frame.
        kit.block(left, right, sill, head, .040, .102, GLASS)
        for x in (left, right - .055):
            kit.block(x, x + .055, sill, head, .095, .148, SASH)
        for y in (sill, head - .055):
            kit.block(left, right, y, y + .055, .095, .148, SASH)
        if kind == "sash":
            rail = sill + (head - sill) * .51
            kit.block(left, right, rail - .029, rail + .029, .096, .135, SASH)
        kit.block(left - .06, right + .06, sill - .062, sill, .026, .173, "weathertrim")
        windows.append(dict(axisM=round(u, 3), widthM=width, sillM=sill, headM=head, kind=kind))

    door = None
    if allow_door and (opening := evidence.get("door")):
        axis, width = opening
        u = axis * span
        left, right = u - width / 2, u + width / 2
        sill = entry_grade(edge, u, continuous=True)
        if sill is not None:
            level = sill - wall_datum
            if level + 2.37 <= eave and not clearance.opening_conflict(
                    edge, left - .11, right + .11, level - .06, level + 2.22):
                clearance.reserve(edge, "entrance", left - .11, right + .11, level - .06, level + 2.22)
                entry = Elevation(edge, group, absolute_face)
                entry.detail_layer = "Sourced entrance threshold"
                entry.collision = True
                entry.closed_blocks = True
                entry.block(left, right, sill - .16, sill, -.035, .23, ((145, 136, 116), 0))
                entry.detail_layer = kit.detail_layer
                entry.collision = False
                entry.block(left, right, sill, sill + 2.10, .04, .110, TIMBER)
                entry.block(left + .13, right - .13, sill + 1.47, sill + 1.92, .108, .120, GLASS)
                for x in (left - .065, right):
                    entry.block(x, x + .065, sill, sill + 2.14, .034, .139, "weathertrim")
                entry.block(left - .065, right + .065, sill + 2.10, sill + 2.17, .034, .153, "weathertrim")
                door = dict(axisM=round(u, 3), widthM=width, sillY=round(sill, 3))

    if windows or door:
        return dict(edge=edge, source=evidence["source"], evidence=evidence["basis"],
                    windows=windows, entrance=door)
    return None
