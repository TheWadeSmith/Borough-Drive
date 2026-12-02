"""Convert reviewed static glTF geometry into one existing RegionalKits art role."""
import argparse
import hashlib
import json
import math
from pathlib import Path
import re
import struct
import sys

sys.path.insert(0,str(Path(__file__).resolve().parents[2]/"MapSource"))
from reviewed_rights import attribution

MAX_BYTES=4*1024*1024
ROLES={"shop-fascia":("chesapeaketrim",96),"near-broadleaf-branches":("bark",64),
       "covered-wood-bench":("weathertrim",640)}

def require(test, error):
    if not test:
        raise ValueError(error)


def checked_read(path, sha, cap):
    with path.open("rb") as f:
        raw=f.read(cap+1)
    require(len(raw)<=cap and hashlib.sha256(raw).hexdigest()==sha,"Unreviewed or oversized source file")
    return raw


def convert(source, review):
    role=review["role"]
    material,cap=ROLES[role]
    proof=attribution(review["provenance"], "sourceUrl" if role=="covered-wood-bench" else "source")
    require(proof["sourceType"]=="third-party-reviewed","This converter needs reviewed external rights")
    hashes=proof["upstreamSHA256"]
    doc=json.loads(checked_read(source,hashes[source.name],128*1024))

    def at(entries,index,what):
        require(type(index) is int and 0<=index<len(entries),f"Invalid glTF {what} index")
        return entries[index]

    # Material/texture metadata is intentionally ignored. Geometry-affecting
    # extensions and morph targets can't be safely reinterpreted by this tool.
    material_extensions=("KHR_materials_",)
    ignored=("KHR_texture_transform","EXT_texture_webp","KHR_texture_basisu")
    require(doc["asset"]["version"]=="2.0" and not any(doc.get(k) for k in (
        "skins","animations","extensions")),"Expected static unextended geometry in glTF 2.0")
    extensions=[*doc.get("extensionsUsed",[]),*doc.get("extensionsRequired",[])]
    require(all(isinstance(name,str) and (name.startswith(material_extensions) or name in ignored)
                for name in extensions),"Geometry-affecting glTF extensions are unsupported")
    require(len(doc["nodes"])==len(doc["scenes"])==len(doc["meshes"])==1,
            "Keep one scene with one static mesh node")
    node=doc["nodes"][0]
    scene=doc["scenes"][0]
    require(set(node)<={"name","mesh"} and type(node.get("mesh")) is int and node["mesh"]==0
            and scene.get("nodes")==[0] and type(scene["nodes"][0]) is int and not scene.get("extensions"),
            "Bake node transforms and retain one scene mesh")
    mesh=at(doc["meshes"],node["mesh"],"mesh")
    require(not any(key in mesh for key in ("weights","extensions")) and len(mesh["primitives"])==1,
            "Expected one unextended mesh primitive without morph targets")
    primitive=mesh["primitives"][0]
    require(primitive.get("mode",4)==4 and not any(key in primitive for key in ("extensions","targets")),
            "Triangle geometry with extensions or morph targets is unsupported")
    require(len(doc["buffers"])==1,"Expected one reviewed local BIN")
    buffer=doc["buffers"][0]
    name=buffer["uri"]
    require("extensions" not in buffer and re.fullmatch("[A-Za-z0-9_.-]+[.]bin",name)
            and set(hashes)=={source.name,name},"Only one explicitly reviewed local BIN is accepted")
    blob=checked_read(source.with_name(name),hashes[name],MAX_BYTES)
    require(len(blob)==buffer["byteLength"],"Buffer length mismatch")

    def accessor(index):
        a=at(doc["accessors"],index,"accessor")
        require(not any(key in a for key in ("sparse","extensions")),"Sparse or extended geometry accessors are unsupported")
        view=at(doc["bufferViews"],a["bufferView"],"buffer view")
        require(type(view["buffer"]) is int and view["buffer"]==0
                and not any(key in view for key in ("byteStride","extensions")),
                "Interleaved or extended geometry buffer views are unsupported")
        return a,view

    def scan(index,ctype,kind,fmt):
        a,v=accessor(index)
        require(a["componentType"]==ctype and a["type"]==kind,"Unsupported geometry accessor format")
        offset=v.get("byteOffset",0)
        relative=a.get("byteOffset",0)
        count=a["count"]
        length=v["byteLength"]
        require(all(type(n) is int and n>=0 for n in (offset,relative,count,length)),"Invalid glTF byte offsets or counts")
        start=offset+relative
        end=start+struct.calcsize(fmt)*count
        require(0<=offset<=start<=end<=offset+length<=len(blob),"Accessor exceeds reviewed range")
        return list(struct.iter_unpack(fmt,blob[start:end]))

    attributes=primitive["attributes"]
    require(all(re.fullmatch(r"POSITION|NORMAL|TANGENT|TEXCOORD_[0-9]+|COLOR_[0-9]+",k) for k in attributes),
            "Only static positions, normals, tangents, UVs and colors are supported")
    for index in attributes.values():
        accessor(index)
    vertices=scan(attributes["POSITION"],5126,"VEC3","<fff")
    index=primitive["indices"]
    ctype=accessor(index)[0]["componentType"]
    index_formats={5123:"<H",5125:"<I"}
    require(ctype in index_formats,"Expected unsigned 16- or 32-bit triangle indices")
    indices=[i for i, in scan(index,ctype,"SCALAR",index_formats[ctype])]
    require(vertices and all(math.isfinite(x) for v in vertices for x in v),"Non-finite or missing positions")
    require(0<len(indices)<=cap*3 and len(indices)%3==0 and max(indices)<len(vertices),"Index or triangle budget exceeded")
    low=list(map(min,zip(*vertices))); high=list(map(max,zip(*vertices)))
    width,height,depth=[b-a for a,b in zip(low,high)]
    expected=review["sourceMetresWdh"]
    require(len(expected)==3 and min(width,height,depth)>0 and all(
         abs(b-a)<=.01 for a,b in zip(expected,[width,depth,height])),"Metre dimensions differ from reviewed receipt")
    front=review.get("front","+Z")
    require(front in ("+Z","-Z"),"Set the reviewed +Z / -Z facing")
    if front=="-Z":
        vertices=[(-x,y,-z) for x,y,z in vertices]
        low=list(map(min,zip(*vertices))); high=list(map(max,zip(*vertices)))
    output=[]
    if role=="near-broadleaf-branches":
        # Preserve the plan aspect while keeping even a square corner inside
        # both the per-axis and radial envelopes after five-decimal rounding.
        horizontal=min(.79/max(width,depth), .99/math.hypot(width,depth))
    for x,y,z in vertices:
        if role=="shop-fascia":
            p=((x-low[0])/width,(y-low[1])/height*.14,(z-low[2])/depth*.16)
        elif role=="near-broadleaf-branches":
            # Uniform horizontal factor preserves the plan silhouette.
            p=((x-(low[0]+high[0])/2)*horizontal,(y-low[1])/height*.72,
               (z-(low[2]+high[2])/2)*horizontal)
        else:
            p=(x-(low[0]+high[0])/2,y-low[1],z-(low[2]+high[2])/2)
        output.append([round(i,5) for i in (*p,p[0]/1.92,p[1]/1.92)])
    if role=="near-broadleaf-branches":
        require(all(abs(v[0])<=.4 and abs(v[2])<=.4 and math.hypot(v[0],v[2])<=.5 for v in output),
                "Rounded branch vertices exceed the crown envelope")
    asset_id=review["partId"]
    require(re.fullmatch("[a-z][a-z0-9_]+",asset_id),"Invalid reviewed stable mesh ID")
    triangles=[[material,[output[i] for i in indices[j:j+3]]] for j in range(0,len(indices),3)]
    spec={"role":role,"provenance":proof}
    if role=="shop-fascia":
        exact="site" in review
        regional=review.get("profile")=="mid-atlantic-masonry-shop"
        require(exact != regional,"Choose an exact site or the supported regional profile")
        spec["site" if exact else "profile"]=review["site" if exact else "profile"]
    elif role=="near-broadleaf-branches":
        spec["speciesGenus"]=review["speciesGenus"]
    else:
        spec.update(dimensions=[round(v,5) for v in (width,depth,height)],groundContactM=0,triangleLimit=cap)
    return {"units":"metres","parts":{asset_id:triangles},"spec":{asset_id:spec}}


if __name__=="__main__":
    ap=argparse.ArgumentParser(description=__doc__)
    for name in ("gltf","review","output"):
        ap.add_argument(name,type=Path)
    args=ap.parse_args()
    try:
        data=convert(args.gltf,json.loads(args.review.read_bytes()))
        args.output.write_bytes((json.dumps(data,sort_keys=True,separators=(",",":"))+"\n").encode())
    except (OSError,ValueError,KeyError,TypeError) as error:
        ap.exit(1,str(error)+"\n")
