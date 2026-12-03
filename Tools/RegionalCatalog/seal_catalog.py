"""Seal the reviewed installed sources for the regional catalog."""
import hashlib
import json
from pathlib import Path
import sys

source = Path(__file__).resolve().parents[2] / "MapSource"
sys.path.insert(0, str(source))
from regional_catalog import MANIFEST, SEAL, MATERIALS, OBJECTS, PROP_ASSETS, PROP_KIT, PROP_SOURCE_FILES, digest, identity, reviewed_mesh

assets = {}
files = {}
license_record = dict(license="LicenseRef-Borough-Drive-Project", attribution="Borough Drive",
                      redistribution="Borough Drive game worker and baked area exports",
                      sourceType="project-authored")


def add(key, kind, engine_id, paths, **metadata):
    for path in paths:
        files[path] = hashlib.sha256((source / path).read_bytes()).hexdigest()
    assets[key] = dict(kind=kind, engineId=engine_id, files=paths, provenance=license_record, **metadata)


for part, (pixels, paths, role) in {
    "commonbrick": (512, ["regional_commonbrick.py", "finish_tiles.py"], "shared common-bond field"),
    "brick": (512, ["finish_tiles.py"], "generic running-bond field, optional for uninventoried red masonry"),
    "boardwalk": (512, ["finish_tiles.py"], "weathered exterior planks"),
    "castconcrete": (512, ["finish_tiles.py"], "matte cast cement for site furnishings and pavement details"),
    "broomconcrete": (512, ["finish_tiles.py"], "directionally finished pedestrian concrete"),
    "worniron": (512, ["finish_tiles.py"], "worn cast iron for fittings and street hardware"),
    "bevelsiding": (512, [], "painted wood wall"),
    "cutstone": (512, [], "sills, steps and plinths"),
    "weathertrim": (512, [], "painted joinery"),
    "paintedporch": (512, ["finish_tiles.py"], "painted residential porch and bay joinery"),
    "shopframe": (512, [], "metal frames and fittings"),
    "seamroof": (512, [], "seamed metal cladding"),
}.items():
    if not paths:
        paths = [f"StreetFinishes/{part}-{channel}.png" for channel in ("color", "normal", "surface")]
    add("material." + part, "material", part, paths, role=role, pixels=[pixels, pixels],
        repeatMetres=[1.92, 1.92], texelsPerMetre=round(pixels / 1.92, 2))

mesh = "RegionalKits/SiteStructures/meshes.json"
kit = json.loads((source / mesh).read_bytes())
assert set(OBJECTS) == kit["parts"].keys() == kit["spec"].keys()
for part in OBJECTS:
    add(identity(part), "object", part, [mesh, "lot_structures.py"], units="m", dimensionsWdh=kit["spec"][part]["dimensions"],
        triangles=len(kit["parts"][part]), surfaceIds=sorted({surface for surface, _ in kit["parts"][part]}),
        approximation="authored representative geometry; site evidence controls occurrence and placement")
revision = 1
if (source / PROP_KIT).is_file():
    revision = 2
    sha = digest((source / PROP_KIT).read_bytes())
    for slot, asset_id in PROP_ASSETS.items():
        engine_id = asset_id.removeprefix("prop.").replace(".", "_").replace("-", "_")
        spec, triangles = reviewed_mesh(source, sha, engine_id)
        for path in PROP_SOURCE_FILES:
            files[path] = digest((source / path).read_bytes())
        assets[asset_id] = dict(kind="external-prop", slot=slot, engineId=engine_id, files=list(PROP_SOURCE_FILES),
            provenance=spec["provenance"], units="m", dimensionsWdh=spec["dimensions"],
            triangles=len(triangles), surfaceIds=[],
            renderMaterial="Existing Street furniture painted-wood vertex-color path")
from reviewed_art import KIT as DECORATION_KIT, entries as reviewed_entries
if (source / DECORATION_KIT).is_file():
    revision = 3
    files[DECORATION_KIT] = digest((source / DECORATION_KIT).read_bytes())
    assets.update(reviewed_entries(source, files))
from commercial_donors import KIT as COMMERCIAL_KIT, entries as commercial_entries
if (source / COMMERCIAL_KIT).is_file():
    revision = 4
    for path in (COMMERCIAL_KIT, "commercial_donors.py"):
        files[path] = digest((source / path).read_bytes())
    assets.update(commercial_entries(source, files))
from town_object_donors import KIT as TOWN_KIT, LOADER as TOWN_LOADER, entries as town_entries
if (source / TOWN_KIT).is_file():
    revision = 5
    for path in (TOWN_KIT, TOWN_LOADER):
        files[path] = digest((source / path).read_bytes())
    assets.update(town_entries(source, files))

document = dict(schema=1, revision=revision, assets=assets, files=files,
                bindings={slot: allowed[0] for slot, allowed in MATERIALS.items()})
raw = (json.dumps(document, indent=2, sort_keys=True) + "\n").encode("utf-8")
(source / MANIFEST).write_bytes(raw)
(source / SEAL).write_text(hashlib.sha256(raw).hexdigest() + "\n", encoding="ascii", newline="\n")
print(len(assets), "installed assets;", len(files), "pinned dependencies")
