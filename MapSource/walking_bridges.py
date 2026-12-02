"""Grade-separated pedestrian decks shared by rendering, collision and navigation."""
import math
from shapely.geometry import LineString
from shapely.strtree import STRtree
from mapped_ground import measured_width

def build(ways,nodes,view,ground,roads,group,face,*,water=None,water_height=None):
    walks=[]
    for tags,refs in ways.values():
        if tags.get("highway") not in ("footway","cycleway","path","steps","pedestrian") or tags.get("bridge","no")!="no" or tags.get("tunnel","no")!="no":continue
        pts=[nodes[n] for n in refs if n in nodes]
        if len(pts)>1:walks.append(LineString(pts))
    tree=STRtree(walks);road_tree=STRtree([ls for _,t,ls,_,_ in roads if t.get("layer","0")=="0"])
    decks=[]
    for key,(tags,refs) in ways.items():
        if tags.get("bridge") in (None,"no") or tags.get("highway") not in ("footway","cycleway","path","steps","pedestrian"):continue
        if tags.get("access") in ("private","no") or tags.get("foot") in ("no","private") or any(n not in nodes for n in refs) or len(refs)<2:continue
        line=LineString([nodes[n] for n in refs])
        if not view.intersects(line) or not 1.5<line.length<300:continue
        start,end=ground.height(*line.coords[0]),ground.height(*line.coords[-1])
        clear=[]
        for index,height in ((road_tree,4.65),(tree,2.55)):
            for i in index.query(line,predicate="crosses"):
                hit=line.intersection(index.geometries[i])
                for p in getattr(hit,"geoms",[hit]):
                    if p.geom_type!="Point":continue
                    at=line.project(p)
                    if min(at,line.length-at)>1.2:clear.append((at,ground.height(p.x,p.y)+height))
        if water_height is not None and water is not None and not water.is_empty:
            # Keep the walkway clear of water on short stretches between dry landings.
            # Ramp through the existing approach span instead of moving either portal.
            wet = line.intersection(water)
            for span in getattr(wet, "geoms", (wet,)):
                if span.geom_type != "LineString" or span.is_empty or span.length < .4:
                    continue
                for sample in (span.interpolate(0), span.interpolate(.5, normalized=True), span.interpolate(span.length)):
                    at = line.project(sample)
                    if min(at, line.length - at) > .8:
                        clear.append((at, water_height(sample.x, sample.y) + .32))
        anchors = {0: start, line.length: end}
        for at, height in clear:
            baseline = start + (end - start) * at / line.length
            anchors[at] = max(anchors.get(at, baseline), height)
        knots = sorted(anchors.items())
        def elevation(d):
            for (a,lo),(b,hi) in zip(knots,knots[1:]):
                if d<=b:return lo+(hi-lo)*((d-a)/max(.001,b-a))+.12
            return end+.12
        width=measured_width(tags.get("width")) or (2.4 if tags.get("highway")=="cycleway" else 1.8)
        samples=sorted(set([line.project(line.interpolate(i*line.length/math.ceil(line.length/1.5))) for i in range(math.ceil(line.length/1.5)+1)]+[a for a,_ in knots]))
        prev=None
        for d in samples:
            p=line.interpolate(d);a=line.interpolate(max(0,d-.22));b=line.interpolate(min(line.length,d+.22))
            length=a.distance(b)
            if length<.001:continue
            nx,nz=(b.y-a.y)/length,-(b.x-a.x)/length
            h=elevation(d)
            pair=[(p.x+side*nx*width*.5,h,p.y+side*nz*width*.5) for side in (-1,1)]
            if prev is not None:
                quad=[prev[0],pair[0],pair[1],prev[1]]
                indices=[0,1,2,0,2,3]
                if (quad[1][2]-quad[0][2])*(quad[2][0]-quad[0][0])-(quad[1][0]-quad[0][0])*(quad[2][2]-quad[0][2])<0:indices=[0,2,1,0,3,2]
                label="District finish boardwalk" if tags.get("surface")=="wood" else "Walking bridge"
                face(group(label,(p.x,p.y),True),quad,[(v[0],v[2]) for v in quad],(143,140,128),0,indices,world_space=True)
                if view.covers(p):decks.append((quad,indices))
            prev=pair
    return decks
