"""Recover compact roof projections which are lost in the main roof's percentile fit."""
import numpy as np
import cv2
from shapely.geometry import MultiPoint
from shapely import minimum_rotated_rectangle

def projections(samples,roof,footprint):
    if len(samples)<80:return
    # Find contiguous high cells, retaining a cluster only if it has a solid
    # interior at two elevations. Isolated points and narrow antennas drop out.
    x,z,h=samples.T
    base=np.percentile(h,88)
    if np.max(h)-base<3.4:return
    step=.85
    ix=np.floor((x-x.min())/step).astype(int);iz=np.floor((z-z.min())/step).astype(int)
    grid=np.full((iz.max()+1,ix.max()+1),-1000,dtype=np.float32)
    np.maximum.at(grid,(iz,ix),h)
    count,ids=cv2.connectedComponents((grid>base+2).astype(np.uint8),connectivity=8)
    for label in range(1,count):
        use=(ids[iz,ix]==label)&(h>base+2)
        if use.sum()<10:continue
        xy=samples[use,:2]
        shell=minimum_rotated_rectangle(MultiPoint(xy).convex_hull).buffer(.25,join_style=2)
        if not 5<shell.area<min(100,footprint.area*.13) or not footprint.covers(shell):continue
        lo=roof.height_at(shell.centroid.coords[0]);hi=float(np.percentile(h[use],90))
        upper=use&(h>hi-1.3)
        if upper.sum()<4 or hi-lo<3:continue
        cap=MultiPoint(samples[upper,:2]).convex_hull.buffer(.22,join_style=2).intersection(shell)
        if cap.area<1:continue
        yield shell,cap,float(lo),float(hi)
