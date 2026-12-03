"""Grade-separated pedestrian decks shared by rendering, collision and navigation."""
import math
from collections import defaultdict
from shapely.geometry import LineString
from east_coast_town_edges import add_row, rail_post, raised_rail
from shapely.strtree import STRtree
from mapped_ground import measured_width

def build(ways,nodes,view,ground,roads,group,face,*,water=None,water_height=None,edge_rows=None,barriers=None):
    walks=[]
    for tags,refs in ways.values():
        if tags.get("highway") not in ("footway","cycleway","path","steps","pedestrian") or tags.get("bridge","no")!="no" or tags.get("tunnel","no")!="no":continue
        pts=[nodes[n] for n in refs if n in nodes]
        if len(pts)>1:walks.append(LineString(pts))
    tree=STRtree(walks);road_tree=STRtree([ls for _,t,ls,_,_ in roads if t.get("layer","0")=="0"])
    decks=[]
    spans=[]
    ends=defaultdict(list)
    endpoint_posts=defaultdict(list)
    for key,(tags,refs) in ways.items():
        if tags.get("bridge") in (None,"no") or tags.get("highway") not in ("footway","cycleway","path","steps","pedestrian"):continue
        if tags.get("access") in ("private","no") or tags.get("foot") in ("no","private") or any(n not in nodes for n in refs) or len(refs)<2:continue
        line=LineString([nodes[n] for n in refs])
        if not view.intersects(line) or not .30<line.length<300:continue
        width=measured_width(tags.get("width")) or (2.4 if tags.get("highway")=="cycleway" else 1.8)
        spans.append((key,tags,refs,line,width))
        for ref,at,out in ((refs[0],0,min(.4,line.length)),
                           (refs[-1],line.length,max(0,line.length-.4))):
            p=line.interpolate(at);q=line.interpolate(out)
            mag=p.distance(q)
            if mag>.001:
                ends[ref].append(((q.x-p.x)/mag,(q.y-p.y)/mag,width,tags.get("layer","0")))

    for key,tags,refs,line,width in spans:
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
        samples=sorted(set([line.project(line.interpolate(i*line.length/math.ceil(line.length/1.5))) for i in range(math.ceil(line.length/1.5)+1)]+[a for a,_ in knots]))
        prev=None
        previous_distance=0.
        rail_count=0
        has_wet_span=water is not None and line.intersection(water).length>.7
        rail_tag=tags.get("bridge:parapet") or tags.get("railing")
        infer_rail=(edge_rows is not None and (has_wet_span or rail_tag=="yes")
                    and rail_tag not in ("no","none") and not tags.get("barrier"))
        wood=tags.get("bridge:material")=="wood" or tags.get("surface")=="wood"

        def add_post(point,axis,ref=None):
            if ref is not None:
                token=(ref,tags.get("layer","0"),wood,*[round(v,3) for v in point])
                headings=endpoint_posts[token]
                if any(abs(axis[0]*dx+axis[1]*dz)>.985 for dx,dz in headings):
                    return
                headings.append(axis)
            rail_post(point,axis,group,face,wood)

        for d in samples:
            p=line.interpolate(d);a=line.interpolate(max(0,d-.22));b=line.interpolate(min(line.length,d+.22))
            length=a.distance(b)
            if length<.001:continue
            nx,nz=(b.y-a.y)/length,-(b.x-a.x)/length
            if d < 1e-6 or line.length-d < 1e-6:
                # Two aligned spans sharing an OSM endpoint use the same edge
                # section. Leave genuine junctions and sharp turns independent.
                ref=refs[0] if d < 1e-6 else refs[-1]
                incident=ends[ref]
                if len(incident)==2:
                    (ax,az,wa,la),(bx,bz,wb,lb)=incident
                    if la==lb and abs(wa-wb)<.02 and ax*bx+az*bz<-.75:
                        dx,dz=ax-bx,az-bz
                        mag=math.hypot(dx,dz)
                        if nx*dz-nz*dx<0:mag=-mag
                        nx,nz=dz/mag,-dx/mag
            h=elevation(d)
            pair=[(p.x+side*nx*width*.5,h,p.y+side*nz*width*.5) for side in (-1,1)]
            if prev is not None:
                quad=[prev[0],pair[0],pair[1],prev[1]]
                indices=[0,1,2,0,2,3]
                if (quad[1][2]-quad[0][2])*(quad[2][0]-quad[0][0])-(quad[1][0]-quad[0][0])*(quad[2][2]-quad[0][2])<0:indices=[0,2,1,0,3,2]
                label="District finish boardwalk" if tags.get("surface")=="wood" else "Walking bridge"
                face(group(label,(p.x,p.y),True),quad,[(v[0],v[2]) for v in quad],(143,140,128),0,indices,world_space=True)
                if view.covers(p):decks.append((quad,indices))
                if infer_rail:
                    for rail_a,rail_b in zip(prev,pair):
                        rail_line=LineString(((rail_a[0],rail_a[2]),(rail_b[0],rail_b[2])))
                        if (rail_line.length<.12 or not view.covers(rail_line)
                                or barriers is not None and len(barriers.query(rail_line,predicate="dwithin",distance=.27))):
                            continue
                        raised_rail(rail_a,rail_b,group,face,wood)
                        axis=((rail_b[0]-rail_a[0])/rail_line.length,(rail_b[2]-rail_a[2])/rail_line.length)
                        add_post(rail_a,axis,refs[0] if previous_distance<1e-6 else None)
                        if d==samples[-1]:
                            add_post(rail_b,axis,refs[-1])
                        rail_count+=1
            prev=pair
            previous_distance=d
        if rail_count:
            center=line.interpolate(.5,normalized=True)
            a,b=line.coords[0],line.coords[-1]
            add_row(edge_rows,"way/"+key,"trail bridge rails",(center.x,center.y),(b[0]-a[0],b[1]-a[1]),
                    "mapped pedestrian deck and observed water or railing tag; rail form inferred")
            edge_rows[-1]["spans"]=rail_count
    return decks
