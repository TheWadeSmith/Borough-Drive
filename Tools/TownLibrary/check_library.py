"""Run inside a fresh Blender process to verify a generated library and an asset round trip."""
import argparse
from collections import Counter, defaultdict
import gzip
import json
from pathlib import Path
import sys

import bpy
import numpy as np

sys.path.insert(0,str(Path(__file__).resolve().parent))
from export_specimen import export


def faces(item):
    # Vertices may split at UV seams after authoring. Compare triangle corners
    # (including order) instead of storage indices or the number of shared vertices.
    result=defaultdict(list)
    for p in item["parts"]:
        indices=np.asarray(p["indices"],np.int32)
        corners=np.column_stack((p["positions"],p["uv"],p["rgba"]))[indices]
        result[p["layer"]].append(corners)
    return {k:np.vstack(v) for k,v in result.items()}


def main():
    p=argparse.ArgumentParser()
    p.add_argument("--fixture",type=Path,required=True)
    p.add_argument("--out",type=Path,required=True)
    args=p.parse_args(sys.argv[sys.argv.index("--")+1:])
    inventory=json.loads((Path(bpy.data.filepath).parent/"Library inventory.json").read_bytes())
    marked=[o for o in [*bpy.data.objects,*bpy.data.collections] if o.asset_data]
    missing=[x.name for x in marked if not x.preview or tuple(x.preview.image_size)!=(128,128)
             or not np.any(np.asarray(x.preview.image_pixels_float)[3::4] > .5)
             or not x.asset_data.catalog_id or not x.get("provenance")]
    textures=[i for i in bpy.data.images if i.source=="FILE"]
    external=[i.name for i in textures if not i.packed_file]
    if len(marked)!=len(inventory["items"]) or missing or external:
        raise ValueError((len(marked),len(inventory["items"]),missing,external))
    fixture=json.loads(gzip.decompress(args.fixture.read_bytes()))
    item=next(i for i in fixture["items"] if i["parts"])
    revised=export(bpy.data.collections[item["name"]])["items"][0]
    a,b=faces(item),faces(revised)
    if a.keys()!=b.keys():
        raise ValueError((a.keys(),b.keys()))
    worst=np.max(np.vstack([np.abs(a[k]-b[k]).max(axis=0) for k in a]),axis=0)
    if worst[:5].max()>1e-4 or worst[5:].max()>0:
        raise ValueError(("Triangle-corner mismatch",worst))
    report={"blender":bpy.app.version_string,"opened":Path(bpy.data.filepath).name,
            "packedFileImages":len(textures),"missingImages":external,
            "assetCount":len(marked),"itemsByFamily":dict(Counter(x["family"] for x in marked)),
            "nativeScenes":list(inventory["scenes"]),"embeddedGeometryPreviews":len(marked)-len(missing),
            "roundTrip":{"name":item["name"],"inputFixture":args.fixture.name,
                         "triangleCount":sum(len(v)//3 for v in a.values()),
                         "maxWorldCornerErrorM":float(worst[:3].max()),
                         "maxUVError":float(worst[3:5].max()),"maxRGBAByteError":float(worst[5:].max())}}
    args.out.write_text(json.dumps(report,indent=2),encoding="utf-8")
    print(json.dumps(report))


if __name__=="__main__":
    main()
