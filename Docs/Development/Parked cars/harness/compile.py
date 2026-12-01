"""Compile the player assembly with Unity's Roslyn for main ('before') and the working tree ('after'), each with the QA probe.

usage: python compile.py <repo> <outdir> <probe.cs>
Writes <outdir>/before/Assembly-CSharp.dll (main sources, no ZZ_AFTER) and <outdir>/after/Assembly-CSharp.dll (working tree, ZZ_AFTER),
and reports compiler errors and the warning delta of the working tree against main for the game's own files.
"""
import re,subprocess,sys,shutil
from pathlib import Path
repo=Path(sys.argv[1]);out=Path(sys.argv[2]);probe=Path(sys.argv[3])
shutil.rmtree(out,ignore_errors=True);out.mkdir(parents=True)
data=Path(r"C:/Program Files/Unity/Hub/Editor/6000.6.7f1/Editor/Data")
csc=[str(data/"DotNetSdk/dotnet.exe"),str(data/"DotNetSdk/sdk/8.0.318/Roslyn/bincore/csc.dll")]
def git(*a):return subprocess.run(["git","-C",str(repo),*a],capture_output=True,check=True).stdout
status=git("status","--porcelain","--","*.cs").decode().splitlines()
untracked=[l[3:].strip() for l in status if l.startswith("??")]
changed=[l.split("\t") for l in git("diff","--name-status","--no-renames","main","--","*.cs").decode().splitlines()]
mainfiles={}
for st,path in changed:
    if st=="A":mainfiles[path]=None;continue
    t=out/"main-src"/path;t.parent.mkdir(parents=True,exist_ok=True);t.write_bytes(git("show","main:"+path));mainfiles[path]=str(t)
for st,p in changed:
    if st=="A":untracked.append(p)
for p in untracked:mainfiles[p]=None
print("changed against main:",", ".join(f"{s} {p}" for s,p in changed),"| untracked:",untracked)
rsp=repo/"Library/Bee/artifacts/1900b0aPDev.dag/Assembly-CSharp.rsp"
def build(label,main):
    lines=[]
    for raw in rsp.read_text(encoding="utf-8-sig").splitlines():
        line=raw.strip()
        if line.startswith(("-out:","/out:","-refout:","/refout:")):continue
        name=line.strip('"').replace("\\","/")
        if name.endswith(".cs") and not line.startswith(("-","/")):
            if main and name in mainfiles:
                if mainfiles[name] is None:continue
                line='"'+mainfiles[name]+'"'
        lines.append(line)
    # new files the response file predates
    if not main:
        listed={l.strip().strip('"').replace("\\","/") for l in lines}
        for p in untracked:
            if p.startswith("Assets/") and "/Editor/" not in p and p not in listed:lines.append('"'+p+'"')
    lines.append('"'+str(probe)+'"')
    if not main:lines.append("-define:ZZ_AFTER")
    dll=out/label/"Assembly-CSharp.dll";dll.parent.mkdir(parents=True,exist_ok=True)
    lines.append(f'-out:"{dll}"')
    r=out/label/"Assembly-CSharp.rsp";r.write_text("\n".join(lines),encoding="utf-8")
    p=subprocess.run([*csc,"@"+str(r)],cwd=repo,capture_output=True,text=True,errors="replace")
    errors=sorted(set(l for l in p.stdout.splitlines() if ": error " in l))
    warns=set(l for l in p.stdout.splitlines() if ": warning " in l)
    print(f"{label}: exit {p.returncode}, errors {len(errors)}, warnings {len(warns)}")
    for e in errors[:25]:print("   ",e)
    (out/label/"compile.log").write_text(p.stdout)
    return warns
def key(w):
    m=re.match(r"(.*?)\(\d+,\d+\): warning (\w+): (.*?)( \[.*\])?$",w)
    return (Path(m[1].replace("\\","/")).name,m[2],m[3]) if m else (w,)
before=build("before",True);after=build("after",False)
kb={key(w) for w in before};new=[w for w in after if key(w) not in kb]
print("warnings new on the working tree:",len(new))
for w in sorted(new):print("  NEW",w)
