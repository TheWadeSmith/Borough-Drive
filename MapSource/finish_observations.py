"""Resolve geolocated survey observations to visible wall faces and keep measured scope."""
import json
import math
from pathlib import Path
from shapely.geometry import Point
from shapely.strtree import STRtree
from street_carpentry import Elevation
import opening_clearance as clearance

class FinishObservations:
    def __init__(self,origin,scale):
        file=Path(__file__).with_name("face-finish-observations.json")
        self.entries=json.loads(file.read_text(encoding="utf-8-sig"))
        self.index=STRtree([Point((r["anchor"][0]-origin[0])*scale[0],(r["anchor"][1]-origin[1])*scale[1]) for r in self.entries])
    def match(self,polygon,edges,historic,tags,primary):
        hits=[self.entries[i] for i in self.index.query(polygon,predicate="contains")
              if self.entries[i].get("inventoryId") in {historic.get("bin"),tags.get("_conservationId")} and self.entries[i].get("inventoryId") is not None]
        found={}
        for rec in hits:
            for survey in rec["faces"]:
                angle=math.radians(survey["bearing"]);nx,nz=math.sin(angle),math.cos(angle)
                for edge,(front,party) in edges.items():
                    a,b=edge;length=math.dist(a,b)
                    if party or not front or length<1:continue
                    dx,dz=(b[0]-a[0])/length,(b[1]-a[1])/length
                    if dz*nx-dx*nz<.96:continue
                    # A plane in a rear lightwell can be parallel to the observed street face.
                    center=((a[0]+b[0])/2,(a[1]+b[1])/2)
                    outer=max(x*nx+z*nz for x,z in polygon.exterior.coords)
                    if outer-center[0]*nx-center[1]*nz>2.6:continue
                    found[edge]={**survey,"source":rec["source"],"date":rec["date"],"confidence":"visible in dated photograph; dimensions estimated"}
        if primary and primary not in found:
            finish=(tags.get("building:facade:material") or "").lower()
            source="OpenStreetMap building:facade:material"
            if not finish:
                finish=(historic.get("mat_prim") or "").lower()
                source=historic.get("source")
            field={"limestone":"pale ashlar","brownstone":"brown ashlar","sandstone":"sandstone","marble":"pale ashlar"}.get(finish)
            if field:
                found[primary]=dict(field=field,source=source,date=None,retrieved=historic.get("retrieved"),confidence="documented material; coursing and colour inferred")
        return found

FIELD_MATERIALS = {"pale ashlar":"cutstone","brown ashlar":"brownstoneashlar","sandstone":"brownstoneashlar","red brick":"pressedbrick"}

def dress(edge,top,survey,other,group,face,field_in_wall=False):
    kit=Elevation(edge,group,face);span=kit.span
    # Cut cladding away from sash, door and projecting entry assemblies. A measured
    # field does not grant permission to seal a recessed portal or cover glazing.
    holes=clearance.openings(edge)
    count=0
    def skin(left,right,bottom,head,depth,material):
        nonlocal count
        if head<=bottom or right<=left:return
        pieces=clearance.cut_portals((left,right,bottom,head),holes)
        for a,b,c,d in pieces:
            kit.block(a,b,c,d,depth-.015,depth,material)
            count+=1
    material = FIELD_MATERIALS.get(survey.get("field"))
    if material and not field_in_wall:
        skin(0,span,.13,top-.08,.055,material)
    if survey.get("base"):
        high=top*survey["base"]
        skin(0,span,.13,high,.342,"cutstone")
        for y in [high*i/6 for i in range(1,7)]:skin(0,span,y-.025,y+.018,.355,((148,141,128),0))
    for pos in survey.get("bands",[]):
        y=top*pos
        skin(0,span,y-.11,y+.16,.405,"cutstone")
        skin(0,span,y+.16,y+.235,.46,"cutstone")
    if survey.get("quoins"):
        for end,p in enumerate(edge):
            paired=any(e!=edge and p in e and f.get("quoins") and abs((e[1][0]-e[0][0])*kit.dx+(e[1][1]-e[0][1])*kit.dz)<.40*math.dist(*e) for e,f in other.items())
            if not paired:continue
            y=top*survey.get("base",0)+.02
            for i in range(max(0,math.floor((top-y)/.44))):
                width=.78 if i%2==end else .50
                l,r=(0,width) if end==0 else (span-width,span)
                skin(l,r,y+i*.44,y+(i+1)*.44-.023,.43,"cutstone")
    trim=survey.get("windowTrim")
    if trim:
        for l,r,b,t,k in clearance.features(edge):
            if k!="window" or r-l<.7 or b<.7:continue
            skin(max(0,l-.09),l,b-.045,t+.07,.37,trim)
            skin(r,min(span,r+.09),b-.045,t+.07,.37,trim)
            skin(l,r,t+.009,t+.11,.37,trim)
            skin(l,r,b-.11,b-.008,.38,trim)
    return count


