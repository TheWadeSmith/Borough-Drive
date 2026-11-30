"""Build the Windows game soundbank from a licensed RES2 Lite .unitypackage.
Python 3.12+, NumPy and SoundFile. Only mapped engine recordings enter the player.
"""
import argparse, hashlib, io, json, struct, tarfile, wave, zipfile
from pathlib import Path
import numpy as np
import soundfile as sf

here=Path(__file__).resolve().parent
project=here.parents[2]
parser=argparse.ArgumentParser()
parser.add_argument("unitypackage",type=Path)
parser.add_argument("--receipt",type=Path)
args=parser.parse_args()
mapping=json.loads((here/"voices.json").read_text())
bank=project/"Assets/StreamingAssets/Audio/RES2.bank"
bank.parent.mkdir(parents=True,exist_ok=True)
needed=set()
rows=[]
for model,family,low,high,*tuning in mapping:
    names=["idle",low+"_off",low+"_on",high+"_off",high+"_on","intake_on"]
    for inside in (False,True):
        prefix=family+("/Interior/int_" if inside else "/")
        namespaced=[prefix+n for n in names]
        needed.update(namespaced)
        rows.append("\t".join([model, *namespaced, *(str(n) for n in tuning)]))
with tarfile.open(args.unitypackage) as package:
    inventory={package.extractfile(m).read().decode().splitlines()[0]:m.name.rsplit("/",1)[0] for m in package.getmembers() if m.name.endswith("/pathname")}
    receipt={}
    with zipfile.ZipFile(bank.with_suffix(".tmp"),"w",zipfile.ZIP_DEFLATED,compresslevel=6) as out:
        def entry(name,body):
            item=zipfile.ZipInfo(name,(2026,1,1,0,0,0));item.compress_type=zipfile.ZIP_DEFLATED
            out.writestr(item,body)
        entry("voices.tsv",("\n".join(rows)+"\n").encode())
        for key in sorted(needed):
            original="Assets/RealisticEngineSound/Assets/Sounds/"+key+".wav"
            data=package.extractfile(inventory[original]+"/asset").read()
            samples,rate=sf.read(io.BytesIO(data),dtype="float64",always_2d=True)
            x=samples.mean(axis=1)
            x-=x.mean()
            # Keep the supplied loop period. Only fold to mono, remove DC and
            # set stem headroom; Unity positions each mono layer in the world.
            x*=min(.27/max(1e-8,np.sqrt(np.mean(x*x))), .91/max(1e-8,np.max(abs(x))))
            pcm=np.round(x*32767).astype("<i2").tobytes()
            entry(key,struct.pack("<ii",rate,len(x))+pcm)
            receipt[key]=dict(vendorPath=original,sourceSHA256=hashlib.sha256(data).hexdigest(),samples=len(x),rate=rate)
    bank.with_suffix(".tmp").replace(bank)
if args.receipt:args.receipt.write_text(json.dumps(receipt,indent=2))
print(len(needed),"selected recordings;",bank.stat().st_size,"bytes")

