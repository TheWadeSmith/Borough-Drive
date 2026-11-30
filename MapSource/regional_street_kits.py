"""Select an authored street kit and bake its Blender mesh instances into district material tiles."""
import json,math,re
from pathlib import Path
from functools import lru_cache
ROOT=Path(__file__).with_name("RegionalKits")
# Small reference regions; general Mid-Atlantic frontage and other world styles remain available elsewhere.
REGIONS=(("Lancaster",-76.63,39.91,-76.08,40.20),("Baltimore",-76.85,39.12,-76.35,39.52),
         ("DelawareValley",-75.82,39.55,-74.84,40.16))
FACADE_YEARS={406:1830,408:1828,410:1830,412:1826,414:1860,415:1960,416:1825,417:1810,419:1854,423:1792,425:1795,427:1791,429:1791,431:1803,433:1960,435:1970}
@lru_cache(maxsize=3)
def load(region):
    return json.loads((ROOT/region/"meshes.json").read_text(encoding="utf8"))
def select(origin,tags,assessment,schedule,historic=None):
    lon,lat=origin
    region=next((k for k,l,b,r,t in REGIONS if l<=lon<=r and b<=lat<=t),None)
    historic=historic or {}
    compatible=False
    if not region and -82<lon<-68 and 36<lat<45 and (historic.get("build_type") or tags.get("start_date")):
        region="DelawareValley";compatible=True
    if not region:return None
    year=None;source="undated; conservative profile"
    if schedule:
        year=FACADE_YEARS.get(int(tags.get("addr:housenumber","0")))
        if year:source="Society Hill inventory, documented frontage period"
    if not year:
        for raw,src in ((historic.get("date_combo"),"preservation inventory"),(tags.get("start_date"),"mapped construction date"),(assessment.get("yearBuilt"),"local assessment")):
            match=re.search(r"(?<!\d)(1[5-9]\d\d|20[012]\d)(?!\d)",str(raw or ""))
            if match:year=int(match.group());source=src;break
    era="early" if year and year<1850 else "victorian" if year and year<1920 else "modern" if year else "undated"
    kit=StreetKit(region,era,year,source)
    if compatible:kit.record["selection"]="compatible northeastern urban construction"
    return kit
class StreetKit:
    def __init__(self,region,era,year,source):
        self.asset=load(region);self.era=era
        self.record=dict(region=self.asset["region"],era=era,year=year,eraSource=source,regionalReference=self.asset["reference"],parts={})
    def place(self,wall,name,u,h,d,scale=(1,1,1)):
        sx,sy,sd=scale
        for mat,triangle in self.asset["parts"][name]:
            points=[(u+x*sx,h+y*sy,d+z*sd) for x,y,z,_,_ in triangle]
            uv=[(tu*1.92*(sx if name.startswith(("fascia_","cornice_")) else 1),tv*1.92) for _,_,_,tu,tv in triangle]
            surface=((58,77,82),23) if mat=="windowglass" else mat
            wall.surface(points,surface,uv)
        used=self.record["parts"];used[name]=used.get(name,0)+1
    def cornice(self,wall,height,style):
        era=self.era
        if era=="undated":era="early" if style=="dentil" else "victorian" if style=="bracket" else "modern"
        # A dated Italianate house can retain its documented console cornice regardless of build year.
        if style=="bracket":era="victorian"
        repeat=max(1,round(wall.span/1.24));module=wall.span/repeat
        for i in range(repeat):self.place(wall,"cornice_"+era,i*module,height-.20,.20,(module,1,1))
    def balcony(self,wall,l,r,y):
        repeat=max(1,round((r-l)/1.8));module=(r-l)/repeat
        for i in range(repeat):self.place(wall,"balcony_"+("modern" if self.era=="modern" else "historic"),l+i*module,y,0,(module/1.8,1,1))
    def fascia(self,wall,y):
        self.place(wall,"fascia_"+("historic" if self.era in ("early","victorian") else "modern"),0,y,.12,(wall.span,1,1))

