"""Bake metre-wide OBJ modules from the carpentry profiles for the Windows area worker."""
import json
from pathlib import Path
from shapely.geometry import Polygon
from shapely.ops import triangulate

root=Path(__file__).parent
def export():
    dest=root/"StreetSections";dest.mkdir(exist_ok=True)
    for name,part in json.loads((root/"StreetSections.json").read_text()).items():
        profile=part["section"]
        shape=Polygon(profile)
        if not shape.exterior.is_ccw:profile.reverse()
        vertices=[(x,h,d) for x in (0,1) for d,h in profile]
        count=len(profile);faces=[]
        for i in range(count):
            j=(i+1)%count;faces.append([i,j,count+j,count+i])
        for tri in triangulate(shape):
            if not shape.covers(tri):continue
            ix=[profile.index(list(v)) for v in list(tri.exterior.coords)[:3]]
            # Local depth points towards the street. Local-to-world basis reflects Z.
            faces.extend([ix,[j+count for j in reversed(ix)]])
        lines=["# Width, elevation, outward projection in metres","o "+name,"usemtl "+part["material"]]
        lines.extend("v %.6f %.6f %.6f"%v for v in vertices)
        lines.extend("f "+" ".join(str(i+1) for i in f) for f in faces)
        (dest/(name+".obj")).write_text("\n".join(lines)+"\n",encoding="ascii")
if __name__=="__main__":export()

