"""Create a Borough Drive RegionalKits mesh from an explicitly reviewed CC0 asset."""
import hashlib
import json
import math
from pathlib import Path
import struct
import sys

ASSET="painted_wooden_bench"
PART="polyhaven_painted_wooden_bench"
URL="https://polyhaven.com/a/"+ASSET
LICENSE="https://creativecommons.org/publicdomain/zero/1.0/"
ROSTER={
    ASSET+"_1k.gltf":"2289ab82f3fe3045bf18f7b9541743d2c65b9f071cb34bbe424d2bc998f3e507",
    ASSET+".bin":"5799bcb20924105cccd6424de8cdb8e67eb57fddc19c395befeac634a7b2e013",
}
MAX_TRIANGLES=640
def require(test,message):
    if not test:
        raise ValueError(message)

def normalize(source):
    raw={name:(source/name).read_bytes() for name in ROSTER}
    require(all(hashlib.sha256(data).hexdigest()==ROSTER[name] for name,data in raw.items()),
            "Upstream geometry differs from the reviewed source")
    model=json.loads(raw[ASSET+"_1k.gltf"])
    blob=raw[ASSET+".bin"]
    primitive,=model["meshes"][0]["primitives"]
    require(model["scenes"][0]["nodes"]==[0] and model["nodes"]==[{"mesh":0,"name":ASSET}]
            and primitive.get("mode",4)==4 and "extensions" not in primitive
            and model["buffers"]==[{"byteLength":len(blob),"uri":ASSET+".bin"}],
            "Only the reviewed static triangle-bank layout is supported")

    def read(id,ctype,kind,fmt):
        item=model["accessors"][id]
        view=model["bufferViews"][item["bufferView"]]
        require(item["componentType"]==ctype and item["type"]==kind and "sparse" not in item
                and view["buffer"]==0 and "byteStride" not in view,
                "Unsupported geometry accessor")
        start=view.get("byteOffset",0)+item.get("byteOffset",0)
        size=struct.calcsize(fmt)*item["count"]
        limit=view.get("byteOffset",0)+view["byteLength"]
        require(0<=start<=start+size<=limit<=len(blob),"Invalid geometry range")
        return list(struct.iter_unpack(fmt,blob[start:start+size]))

    verts=read(primitive["attributes"]["POSITION"],5126,"VEC3","<fff")
    require(all(math.isfinite(a) for v in verts for a in v),"Non-finite source position")
    indices=[i for i, in read(primitive["indices"],5123,"SCALAR","<H")]
    require(len(indices)%3==0 and max(indices)<len(verts) and 0<len(indices)//3<=MAX_TRIANGLES,
            "Outside the triangle or index budget")
    low=list(map(min,zip(*verts)))
    high=list(map(max,zip(*verts)))
    dims=[high[0]-low[0],high[2]-low[2],high[1]-low[1]]
    require(all(abs(measured-recorded)<.001 for measured,recorded in
                zip(dims,(1.164944,.496543,.889291))),"Author dimensions no longer match source mesh")
    origin=[(low[0]+high[0])/2,low[1],(low[2]+high[2])/2]
    verts=[tuple(round(value-center,5) for value,center in zip(v,origin)) for v in verts]
    triangles=[]
    for i in range(0,len(indices),3):
        points=[verts[j] for j in indices[i:i+3]]
        ab=[b-a for a,b in zip(points[0],points[1])]
        ac=[c-a for a,c in zip(points[0],points[2])]
        normal=[ab[(i+1)%3]*ac[(i+2)%3]-ab[(i+2)%3]*ac[(i+1)%3] for i in range(3)]
        if sum(n*n for n in normal)<1e-15:
            continue
        axis=max(range(3),key=lambda n:abs(normal[n]))
        uv=[(2,1),(0,2),(0,1)][axis]
        triangles.append(["weathertrim",[[*xyz,*[round(xyz[k]/1.92,5) for k in uv]] for xyz in points]])
    rights=dict(sourceType="third-party-reviewed",license="CC0-1.0",licenseUrl=LICENSE,
                attribution="Kirill Sannikov / Poly Haven",title="Painted Wooden Bench",sourceUrl=URL,
                upstreamSHA256=ROSTER,
                modifications="Centered horizontally and grounded in metres; geometry only, project painted-wood finish substituted.")
    return dict(region="Reviewed third-party props",units="metres",parts={PART:triangles},
                spec={PART:dict(dimensions= [round(d,5) for d in dims],groundContactM=0,
                                sourceTriangles=len(indices)//3,triangleLimit=MAX_TRIANGLES,provenance=rights)})

if __name__=="__main__":
    result=normalize(Path(sys.argv[1]))
    dest=Path(sys.argv[2])
    dest.write_bytes((json.dumps(result,sort_keys=True,separators=(",",":"))+"\n").encode())
