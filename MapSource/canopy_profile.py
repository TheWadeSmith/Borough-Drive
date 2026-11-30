import numpy as np
from world_sites import position
def roof_strip(cover,rec):
    if cover is None or cover.rgb is None:return None
    for lateral in (0,.55,-.55,1.0,-1.0):
        row=sample_strip(cover,rec,lateral)
        if row:
            row["registrationToleranceM"]=abs(lateral)
            return row
    return None

def sample_strip(cover,rec,lateral):
    if cover is None or cover.rgb is None or max(cover.dx,cover.dz)>1.25:return None
    c,v=rec['point'],rec['axis'];w=rec['width']/2
    def sample(d,s):
        x,z=position(c,v,d,s+lateral);i=int((x-cover.x)//cover.dx);j=int((cover.z-z)//cover.dz)
        if 0<=j<cover.rgb.shape[0] and 0<=i<cover.rgb.shape[1] and not cover.green[j,i]:
            val=cover.rgb[j,i]
            if min(val)>27 and max(val)<247:return val
    def median(points):
        data=[s for p in points if (s:=sample(*p)) is not None]
        if len(data)<len(points)*.75:return None
        return np.median(data,axis=0)
    distances=np.linspace(.5,rec['totalRun']-.4,9)
    core=[sample(d,s) for d in distances for s in (-w*.46,0,w*.46)]
    core=[v for v in core if v is not None]
    if len(core)<22:return None
    tone=np.median(core,axis=0)
    variation=float(np.median(np.max(np.abs(core-tone),axis=1)))
    contrasts=[]
    for side in (-1,1):
        edge=median([(d,side*(w+s)) for d in distances for s in (.75,1.25)])
        if edge is None:return None
        contrasts.append(float(np.max(abs(edge-tone))))
    if variation>12 or min(contrasts)<15 or max(tone)-min(tone)>42:return None
    return dict(colour=[int(v) for v in tone],medianVariation=round(variation,1),sideContrasts=[round(e,1) for e in contrasts],basis="uniform neutral strip across entrance contrasting with both margins in aerial imagery; overhead cover inferred")

