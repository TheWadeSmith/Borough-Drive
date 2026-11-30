"""Build the embedded Windows interpreter archive from CPython's official embeddable ZIP and matching x64 wheels."""
from pathlib import Path
import argparse
from zipfile import ZipFile,ZIP_DEFLATED
def build(embedded,packages,target):
    target.parent.mkdir(parents=True,exist_ok=True)
    with ZipFile(embedded) as src, ZipFile(target,"w",ZIP_DEFLATED,compresslevel=5) as out:
        for name in src.namelist():
            if name.endswith("._pth"):
                out.writestr(name,"python312.zip\n.\npackages\n../MapSource\n")
            else:out.writestr(name,src.read(name))
        for p in sorted(packages.rglob("*")):
            if p.is_file() and not any(v in ("tests","__pycache__","bin") for v in p.relative_to(packages).parts) and p.suffix!=".pyc":
                out.write(p,"packages/"+p.relative_to(packages).as_posix())
if __name__=="__main__":
    parser=argparse.ArgumentParser()
    for arg in ("embed","packages","target"):parser.add_argument(arg,type=Path)
    a=parser.parse_args();build(a.embed,a.packages,a.target)

