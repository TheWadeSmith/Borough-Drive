"""Reviewed decorative parts routed into existing shop and tree emitters."""
import hashlib
import json
import math
from functools import lru_cache

from reviewed_rights import attribution

KIT = "RegionalKits/ReviewedDecorations/meshes.json"
RULES = {
    # frontage x is a span fraction; y and outward z are metres.
    "shop-fascia": ("chesapeaketrim", 96, ((0, 1), (0, .14), (0, .16))),
    # near crown x/z are diameter fractions; y is a fraction above crown base.
    "near-broadleaf-branches": ("bark", 64, ((-.4, .4), (0, .8), (-.4, .4))),
}


@lru_cache(maxsize=12)
def installed(root, sha):
    with (root / KIT).open("rb") as stream:
        raw = stream.read(96 * 1024 + 1)
    if len(raw) > 96 * 1024 or hashlib.sha256(raw).hexdigest() != sha:
        raise ValueError("Reviewed decoration kit does not match its sealed receipt")
    kit = json.loads(raw)
    if kit["units"] != "metres" or kit["parts"].keys() != kit["spec"].keys() or len(kit["parts"]) > 16:
        raise ValueError("Invalid reviewed decoration kit roster")
    for part, triangles in kit["parts"].items():
        spec = kit["spec"][part]
        material, budget, limits = RULES[spec["role"]]
        if not 0 < len(triangles) <= budget:
            raise ValueError("Reviewed decoration exceeds its triangle budget")
        for tag, triangle in triangles:
            if tag != material or len(triangle) != 3 or any(
                    len(v) != 5 or any(not math.isfinite(x) or abs(x) > 16 for x in v)
                    or any(not lo <= v[i] <= hi for i, (lo, hi) in enumerate(limits))
                    for v in triangle):
                raise ValueError("Reviewed decoration is outside its safe mesh bounds")
            if spec["role"] == "near-broadleaf-branches" and any(math.hypot(v[0],v[2]) > .50 for v in triangle):
                raise ValueError("Reviewed branch leaves the existing crown envelope")
        receipt = spec["provenance"]
        if attribution(receipt,"source") != receipt:
            raise ValueError("Unexpected fields in reviewed decoration attribution")
        if spec["role"] == "shop-fascia":
            if "site" in spec:
                site = spec["site"]
                if ("profile" in spec or not site["osmWay"].isdigit() or not site["tenantNode"].isdigit()
                        or not site["tenantName"] or len(site["edge"]) != 2 or any(
                        len(pair) != 2 or any(not math.isfinite(v) for v in pair) for pair in site["edge"])):
                    raise ValueError("Reviewed site frontage needs an exact footprint, tenant and edge")
            elif spec.get("profile") != "mid-atlantic-masonry-shop":
                raise ValueError("Unknown reviewed regional frontage profile")
        elif not spec["speciesGenus"].isalpha() or not spec["speciesGenus"].islower():
            raise ValueError("Reviewed tree detail needs a compatible mapped genus")
    return kit


def entries(root, files):
    if KIT not in files:
        return {}
    kit = installed(root, files[KIT])
    return {"detail." + part.replace("_", "-"): {
        "kind": "reviewed-decoration", "engineId": part, "role": spec["role"],
        "provenance": spec["provenance"], "triangles": len(kit["parts"][part]),
        "files": [KIT], "surfaceIds": [RULES[spec["role"]][0]],
    } for part, spec in kit["spec"].items()}


def select(catalog, role):
    if catalog is None or not catalog.document or KIT not in catalog.document["files"]:
        return ()
    kit = installed(catalog.root, catalog.document["files"][KIT])
    return [(asset_id, kit["spec"][entry["engineId"]], kit["parts"][entry["engineId"]])
            for asset_id, entry in sorted(catalog.document["assets"].items())
            if entry["kind"] == "reviewed-decoration" and entry["role"] == role]


FOOD_USES = frozenset(("restaurant", "cafe", "fast_food"))
FASCIA_HEIGHT = .055
FASCIA_TOP_LIMIT = 3.65
SHOP_FASCIA_BACKING_DEPTH = .48
SURVEYED_FASCIA_BACKING_DEPTH = .22
FASCIA_INSET = .001
FASCIA_DEPTH = .04
FASCIA_TRAFFIC_MARGIN = .12


def fascia_datum(edge_top, ground, signs):
    # Keep the trim above the portal and sign tops, below the upper window
    # band and outside the roof/eave clearance. Use the sign renderer's height.
    if not math.isfinite(edge_top) or not math.isfinite(ground):
        return None
    if any(sign.get("mark") or sign.get("observedArt") or sign.get("signStudy") for sign in signs):
        return None
    sign_top = max((s["y"] - ground + s.get("h", .75) / 2 for s in signs), default=0)
    if not math.isfinite(sign_top):
        return None
    low = max(3.58, sign_top + .035)
    if low + FASCIA_HEIGHT <= min(FASCIA_TOP_LIMIT, edge_top - .35):
        return low
    return None


def frontage(catalog, key, edge, outline, doors, node_tags, nodes, origin, scale, traffic, observed,
             *, edge_top, ground, signs=(), regional_masonry_shop=False, emitted_shop_door=None,
             backing_depth=SHOP_FASCIA_BACKING_DEPTH):
    from shapely.geometry import LineString, Point
    # The existing shop emitter owns the entrance, glazing, signs and collision.
    span = math.dist(*edge)
    if observed or len(doors) > 1 or not 4.3 <= span <= 12:
        return None
    for sign in signs:
        sign_edge = tuple(map(tuple, sign.get("edge", ())))
        if str(sign.get("building")) != str(key) or sign_edge not in (tuple(edge), tuple(reversed(edge))):
            return None
    datum = fascia_datum(edge_top, ground, signs)
    if datum is None:
        return None
    choices = select(catalog, "shop-fascia")
    clearance = backing_depth - FASCIA_INSET + FASCIA_DEPTH + FASCIA_TRAFFIC_MARGIN
    if not choices or traffic.intersects(LineString(edge).buffer(clearance, cap_style="flat")):
        return None

    def mapped_tenant(tenant, name):
        tags = node_tags.get(tenant, {})
        return (tenant in nodes and (tags.get("brand") or tags.get("name")) == name
                and tags.get("amenity") in FOOD_USES
                and tags.get("level", "0") in ("0", "")
                and tags.get("location") != "underground"
                and outline.covers(Point(nodes[tenant])))

    # A reviewed address that no longer fits should keep normal geometry.
    # Avoid silently replacing a stale exact review with the generic trim.
    exact = [(identity, spec["site"], mesh) for identity, spec, mesh in choices
             if "site" in spec and spec["site"]["osmWay"] == str(key)]
    if exact:
        # A single surveyed shop can have a reserved portal without a mapped door.
        if not doors and (emitted_shop_door is None or not 0 < emitted_shop_door < span):
            return None
        for asset_id, site, triangles in exact:
            anchor = [tuple((p[i] - origin[i]) * scale[i] for i in range(2)) for p in site["edge"]]
            matches = (all(math.dist(a, b) <= .30 for a, b in zip(anchor, edge)) or
                       all(math.dist(a, b) <= .30 for a, b in zip(anchor[::-1], edge)))
            if matches and mapped_tenant(site["tenantNode"], site["tenantName"]):
                return asset_id, triangles, datum, "exact site review"
        return None

    if len(doors) != 1 or not regional_masonry_shop or len(signs) != 1:
        return None
    sign = signs[0]
    identity = sign.get("sourceOsm", "")
    if (not identity.startswith("node/") or not sign.get("tenantAddress")
            or not mapped_tenant(identity[5:], sign.get("tenant"))):
        return None
    for asset_id, spec, triangles in choices:
        if spec.get("profile") == "mid-atlantic-masonry-shop":
            return asset_id, triangles, datum, "regional morphology and mapped tenant"
    return None


def tree_detail(catalog, genus, eligible):
    if eligible and genus:
        for asset_id, spec, triangles in select(catalog, "near-broadleaf-branches"):
            if genus == spec["speciesGenus"]:
                return asset_id, triangles
    return None


def emit_fascia(wall, datum, triangles, backing_depth):
    mount_depth = backing_depth - FASCIA_INSET
    for material, triangle in triangles:
        # Wall coordinates reflect glTF +Z along the outward normal, so
        # reverse the reviewed CCW mesh order to preserve the exterior normal.
        ordered = triangle[::-1]
        wall.surface([(u * wall.span, datum + y * (FASCIA_HEIGHT / .14), mount_depth + d * (FASCIA_DEPTH / .16))
                      for u, y, d, _, _ in ordered],
                     material, [(u * wall.span, v * 1.92) for u, _, _, _, v in ordered])


def emit_branches(group, face, x, z, base, height, diameter, triangles):
    batch = group("Tree branches", (x, z), False)
    for _, triangle in triangles:
        points = [(x + u * diameter, base + y * (height - base), z + d * diameter)
                  for u, y, d, _, _ in triangle]
        face(batch, points, [(u, v) for _, _, _, u, v in triangle], (87, 77, 60), 22, [0, 1, 2])
