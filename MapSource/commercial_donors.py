"""Sealed commercial donor modules adapted to measured and mapped envelopes."""

import hashlib
import json
import math
from functools import lru_cache

from reviewed_rights import attribution

KIT = "RegionalKits/ReviewedCommercial/meshes.json"
RULES = {
    "corbin-fuel-glazing": ("fuel-glazing", 96, {"displayglass", "shopframe"}, (0, 1), (0, .08)),
    "neville-restaurant-cornice": ("restaurant-cornice", 720, {"cutstone"}, (0, 1), (0, .15)),
    "gluttonia-three-island-canopy": ("fuel-three-island-canopy", 250,
                                     {"weathertrim", "shopframe"}, (-.5, .5), (-.5, .5)),
    "neville-restaurant-hip": ("restaurant-hip-roof", 48, {"seamroof"}, (-.5, .5), (-.5, .5)),
}
HIP = "detail.neville-restaurant-hip"


@lru_cache(maxsize=4)
def installed(root, expected):
    with (root / KIT).open("rb") as stream:
        raw = stream.read(200_001)
    if len(raw) > 200_000 or hashlib.sha256(raw).hexdigest() != expected:
        raise ValueError("Commercial donor kit does not match its sealed receipt")
    parts = json.loads(raw)
    if set(parts) != RULES.keys():
        raise ValueError("Unexpected commercial donor roster")
    for key, spec in parts.items():
        role, budget, materials, lateral, depth = RULES[key]
        lo, hi = lateral
        near, far = depth
        triangles = spec["triangles"]
        rights = spec["provenance"]
        if (spec["role"] != role or not 0 < len(triangles) <= budget
                or attribution(rights, "source") != rights):
            raise ValueError(f"Invalid commercial donor metadata for {key}")
        for material, vertices in triangles:
            if material not in materials or len(vertices) != 3 or any(
                    len(v) != 5 or any(type(x) not in (float, int) or not math.isfinite(x) for x in v)
                    or not (lo <= v[0] <= hi and 0 <= v[1] <= 1 and near <= v[2] <= far)
                    for v in vertices):
                raise ValueError(f"Commercial donor geometry outside approved limits for {key}")
    return parts


def entries(root, files):
    if KIT not in files:
        return {}
    return {"detail." + name: {
        "kind": "reviewed-decoration", "role": spec["role"], "engineId": name.replace("-", "_"),
        "provenance": spec["provenance"], "triangles": len(spec["triangles"]),
        "files": [KIT], "surfaceIds": sorted({m for m, _ in spec["triangles"]}),
    } for name, spec in installed(root, files[KIT]).items()}


def part(catalog, asset_id):
    if not catalog or not catalog.document:
        return None
    entry = catalog.document["assets"].get(asset_id)
    if entry is None or KIT not in entry["files"]:
        return None
    spec = installed(catalog.root, catalog.document["files"][KIT])[entry["engineId"].replace("_", "-")]
    return asset_id, spec["triangles"]


def fixed_plate_light(catalog):
    """Keep the original frame perimeter and whole pane, omitting two mullions."""
    donor=part(catalog,"detail.corbin-fuel-glazing")
    if donor is None:
        return None
    def inner_mullion(triangle):
        return any(all(lo<=v[0]<=hi for v in triangle)
                   for lo,hi in ((.30,.34),(.63,.67)))
    return donor[0],[(surface,vertices) for surface,vertices in donor[1]
                     if surface=="displayglass" or not inner_mullion(vertices)]


def emit(kit, donor, left, right, bottom, top, rear_depth, *, frame=None, glass=None):
    """Fit a storefront module into its destination aperture or cornice band."""
    if donor is None or right <= left or top <= bottom:
        return 0
    for material, vertices in donor[1]:
        if frame is not None and material in ("shopframe", "cutstone"):
            material = frame
        # The wall adapter reflects +Z to the building's exterior.
        depth_override = None
        if glass is not None and material == "displayglass":
            material, depth_override = glass
        points = [(left + x*(right-left), bottom + y*(top-bottom),
                   rear_depth + z if depth_override is None else depth_override)
                  for x, y, z, _, _ in reversed(vertices)]
        kit.surface(points, material)
    return len(donor[1])


def metric_uv(points, *, downhill=False):
    """Project a triangle onto its own orthonormal plane in metres."""
    a, b, c = points
    ex, ey, ez = (bv-av for av,bv in zip(a,b))
    fx, fy, fz = (cv-av for av,cv in zip(a,c))
    nx, ny, nz = ey*fz-ez*fy, ez*fx-ex*fz, ex*fy-ey*fx
    normal_length = math.hypot(nx,ny,nz)
    nx, ny, nz = nx/normal_length, ny/normal_length, nz/normal_length

    if downhill or abs(ny) < .5:
        # U follows the contour. V follows the roof fall, or rises on a wall.
        contour = math.hypot(nx,nz)
        ux, uy, uz = -nz/contour, 0, nx/contour
        vx, vy, vz = ny*uz, nz*ux-nx*uz, -ny*ux
        if not downhill:
            vx, vy, vz = -vx, -vy, -vz
    else:
        # Project world east onto level or shallow faces. Keep V north even
        # on the underside, avoiding seams from opposite level-face winding.
        projected = math.hypot(ny,nz)
        ux, uy, uz = projected, -nx*ny/projected, -nx*nz/projected
        vx, vy, vz = 0, -nz/projected, ny/projected
        if vz < 0:
            vy, vz = -vy, -vz
    return [(x*ux+y*uy+z*uz, x*vx+y*vy+z*vz) for x,y,z in points]


def detached_hip(catalog, footprint, tags, tenants, nodes, node_tags, eave, top, group, face):
    """Fit the reviewed roof surfaces to an eligible detached restaurant."""
    from shapely.geometry import Point, Polygon
    from shapely.ops import unary_union

    if (tags.get("roof:shape") != "hipped" or tags.get("building:levels") != "1"
            or tags.get("roof:orientation") or tags.get("roof:direction")
            or tags.get("roof:material") not in (None, "", "metal")
            or footprint.interiors or not .75 <= top-eave <= 1.85 or not 2.7 <= eave <= 4.8):
        return None
    if len(tenants) != 1:
        return None
    sign = tenants[0]
    source = sign.get("sourceOsm", "")
    uid = source.removeprefix("node/")
    tenant = node_tags.get(uid, {})
    if (not source.startswith("node/") or uid not in nodes
            or tenant.get("amenity") not in ("restaurant", "cafe", "fast_food")
            or tenant.get("level", "0") not in ("0", "")
            or tenant.get("location") == "underground"
            or not footprint.covers(Point(nodes[uid]))):
        return None
    rectangle = footprint.minimum_rotated_rectangle
    if rectangle.geom_type != "Polygon" or rectangle.area <= 0:
        return None
    a, b, c, *_ = list(rectangle.exterior.coords)
    width, depth = math.dist(a, b), math.dist(b, c)
    if (not all(5.8 <= dimension <= 9.3 for dimension in (width, depth))
            or max(width,depth) / min(width,depth) > 1.22
            or footprint.hausdorff_distance(rectangle) > .06):
        return None
    donor = part(catalog, HIP)
    if donor is None:
        return None
    center = rectangle.centroid
    ux, uz = b[0]-a[0], b[1]-a[1]
    vx, vz = -uz * depth / width, ux * depth / width
    faces = []
    for material, vertices in donor[1]:
        points = [(center.x+ux*x+vx*z, eave+(top-eave)*y, center.y+uz*x+vz*z)
                  for x,y,z,_,_ in vertices]
        faces.append((material, points, Polygon([(x,z) for x,_,z in points])))
    coverage = unary_union([projected for _,_,projected in faces])
    if coverage.hausdorff_distance(footprint) > .06:
        return None
    for material, points, _ in faces:
        face(group("District finish " + material, (center.x, center.y), True),
             points, metric_uv(points, downhill=True), (255,255,255), 0, [0,1,2])
    catalog.include_object(donor[0])
    return {"id":donor[0],"shapeEvidence":"inferred","selection":"mapped detached single-storey hipped restaurant"}


def canopy_supports(donor):
    """Return normalized X/Z bounds of the nine modeled canopy columns."""
    if donor is None:
        return ()
    points = sorted({(x,z) for material, vertices in donor[1] if material == "shopframe"
                     for x,_,z,_,_ in vertices})
    # The columns form three lateral rows with three positions per row.
    support_points = {}
    for x,z in points:
        support_points.setdefault((round(x*3),round(z*3)), []).append((x,z))
    return tuple((min(x for x,_ in pts), min(z for _,z in pts),
                  max(x for x,_ in pts), max(z for _,z in pts))
                 for _, pts in sorted(support_points.items()))


def emit_canopy(donor, center, axis, dimensions, ground, group, face, *,
                post_material="shopframe", soffit_y=None):
    """Fit the sealed canopy to approved dimensions over the existing islands."""
    if donor is None:
        return 0
    width, depth, clearance, thickness = dimensions
    if min(width,depth,clearance,thickness) <= 0:
        return 0
    cx, cz = center
    ax, az = axis
    if abs(math.hypot(ax,az)-1) > .001:
        return 0
    soffit = ground(cx,cz) + clearance if soffit_y is None else soffit_y
    for material, vertices in donor[1]:
        points = []
        for x,y,z,_,_ in vertices:
            world_x = cx + x*width*ax - z*depth*az
            world_z = cz + x*width*az + z*depth*ax
            if material == "weathertrim":
                world_y = soffit + thickness*y
            else:
                floor = ground(world_x,world_z)
                world_y = floor + (soffit+.01-floor)*y
            points.append((world_x,world_y,world_z))
        uv = metric_uv(points)
        finish = post_material if material == "shopframe" else material
        face(group("District finish " + finish,(cx,cz),False),points,uv,(255,255,255),0,[0,1,2])
    return len(donor[1])
