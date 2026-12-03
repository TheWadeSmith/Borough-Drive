"""Locally installed, measured town props backed by the regional catalog seal."""
import hashlib
import json
import math
from functools import lru_cache

from reviewed_rights import attribution


KIT = "RegionalKits/TownObjects/meshes.json"
LOADER = "town_object_donors.py"
# Budget, maximum width/height/depth in metres, and the admitted finish slots.
RULES = {
    "pillar-hydrant": (450, (.54, .95, .60), {"shopframe", "weathertrim"}),
    "arched-headstone": (240, (.65, .90, .10), {"cutstone"}),
    "two-seat-rocker": (620, (2.04, 1.20, .78), {"shopframe", "weathertrim"}),
}


@lru_cache(maxsize=4)
def installed(root, expected):
    with (root / KIT).open("rb") as stream:
        raw = stream.read(262_145)
    if len(raw) > 262_144 or hashlib.sha256(raw).hexdigest() != expected:
        raise ValueError("Town object kit does not match its sealed receipt")
    parts = json.loads(raw)
    if parts.keys() != RULES.keys():
        raise ValueError("Invalid town object kit roster")
    for role, part in parts.items():
        budget, (width, height, depth), finishes = RULES[role]
        triangles = part["triangles"]
        if not 0 < len(triangles) <= budget or attribution(part["provenance"], "source") != part["provenance"]:
            raise ValueError(f"Invalid rights or triangle count for {role}")
        for finish, vertices in triangles:
            if (finish not in finishes or len(vertices) != 3 or any(
                    len(v) != 5 or any(type(n) not in (float, int) or not math.isfinite(n) for n in v)
                    or abs(v[0]) > width / 2 or not 0 <= v[1] <= height or abs(v[2]) > depth / 2
                    for v in vertices)):
                raise ValueError(f"Invalid town object geometry for {role}")
    return parts


def entries(root, files):
    if KIT not in files:
        return {}
    return {"detail." + role: {
        "engineId": role.replace("-", "_"), "kind": "reviewed-decoration", "role": role,
        "files": [KIT, LOADER], "provenance": spec["provenance"], "triangles": len(spec["triangles"]),
        "surfaceIds": sorted({material for material, _ in spec["triangles"]}),
    } for role, spec in installed(root, files[KIT]).items()}


def town_object_mesh(catalog, role):
    """Return the selected asset ID and local Y-up metric triangles for an admitted role."""
    if role not in RULES or not catalog or not catalog.document:
        return None
    asset_id = "detail." + role
    entry = catalog.document["assets"].get(asset_id)
    if not entry or entry["files"] != [KIT, LOADER]:
        return None
    parts = installed(catalog.root, catalog.document["files"][KIT])
    return asset_id, parts[role]["triangles"]
