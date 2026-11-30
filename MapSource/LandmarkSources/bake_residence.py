"""Add visible stone trim and glazing to the public exterior of the Executive Residence.
Rebuilds the FlightGear asset from its bundled source. Dimensions of small details
are estimates from the north and south reference photographs in the catalog.
"""
from pathlib import Path
import sys
import tempfile
from zipfile import ZipFile
import numpy as np

def build(root):
    assets=root/"Landmarks"
    with ZipFile(assets/"FlightGear-model-sources.zip") as archive, tempfile.TemporaryDirectory() as tmp:
        archive.extract("prepare.py",tmp)
        source=archive.extract("dc/White_House.ac",tmp)
        sys.path.insert(0,tmp)
        from prepare import read_ac
        corners=read_ac(Path(source))["stone"]
    corners[:,2]*=-1
    corners[:,1]*=21.34/20.7
    surfaces=[corners]
    glass=(.19,.26,.29)
    trim=(.93,.92,.86)
    shadow=(.61,.62,.59)
    def quad(center,along,width,bottom,top,color):
        cx,cz=center
        ax,az=along
        xyz=np.array([(cx+t*ax,h,cz+t*az) for t,h in
            [(-width/2,bottom),(-width/2,top),(width/2,top),(width/2,bottom)]])
        vertices=np.column_stack((xyz,np.zeros((4,2)),np.tile(color,(4,1))))
        surfaces.append(vertices[[0,1,2,0,2,3]])
    def bay(x,z,side,floor,height):
        along=(1,0)
        quad((x,z+.025*side),along,1.70,floor-.11,floor+height+.12,trim)
        quad((x,z+.05*side),along,1.39,floor,floor+height,glass)
        quad((x,z+.075*side),along,.065,floor,floor+height,trim)
        for y in (floor+height*.34,floor+height*.67):
            quad((x,z+.075*side),along,1.39,y-.035,y+.035,trim)
        quad((x,z+.09*side),along,1.88,floor-.18,floor-.09,shadow)
        quad((x,z+.09*side),along,1.93,floor+height+.10,floor+height+.27,trim)
    for side,z in [(1,11.00),(-1,-13.58)]:
        for x in np.linspace(-22,22,11):
            for floor,height in [(5.15,3.65),(11.35,2.7)]:
                bay(x,z,side,floor,height)
        # Horizontal belt courses continue behind each projecting portico.
        for h in (4.25,10.0,15.75):
            quad((0,z+.10*side),(1,0),49.85,h,h+.16,shadow)
    merged=np.concatenate(surfaces)
    vertices,indices=np.unique(merged.astype(np.float32).round(5),axis=0,return_inverse=True)
    np.savez_compressed(assets/"white-house.npz",stone_v=vertices,stone_i=indices.astype(np.int32).ravel())

if __name__=="__main__":
    build(Path(__file__).resolve().parents[1])
