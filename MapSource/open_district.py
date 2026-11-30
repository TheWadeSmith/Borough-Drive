"""Find two separated player starts on a real lane when the selected rectangle cuts off traffic circuits."""
import math
from shapely.geometry import LineString,Point,Polygon
from shapely.ops import unary_union

def public(tags):
    return (tags.get("highway") in ("trunk","primary","secondary","tertiary","residential","unclassified","living_street") and tags.get("area")!="yes" and not any(tags.get(k) in ("private","no","customers","delivery","agricultural","permit","destination") for k in ("access","vehicle","motor_vehicle","motorcar")) and tags.get("bridge","no")=="no" and tags.get("tunnel","no")=="no" and tags.get("layer","0")=="0")
def find_starts(query,roads,view,buildings,walks,water,parking,decks,left,ground):
    exclusions=[buildings,walks,water,*[d.footprint for d in decks.values()]]
    for car in parking.get("cars",[]):exclusions.append(Point(car['x'],car['z']).buffer(3.5))
    used=unary_union(exclusions);safe=view.buffer(-1).intersection(roads).difference(used)
    best=None
    for key,t,line,width,lanes in query:
        if not public(t) or line.length<22:continue
        travel=-1 if t.get("oneway")=="-1" else 1
        one=t.get("oneway") in ("yes","1","true","-1")
        inset=0 if one and lanes<2 else min(2.45,width*.23)*(-1 if left else 1)
        points=[]
        for i in range(4,math.floor(line.length)-3,3):
            a=line.interpolate(i-travel);b=line.interpolate(i+travel);span=a.distance(b)
            if span<1.5:continue
            dx,dz=(b.x-a.x)/span,(b.y-a.y)/span;mid=line.interpolate(i)
            x,z=mid.x+inset*dz,mid.y-inset*dx
            hull=Polygon([(x+d*dx+s*dz,z+d*dz-s*dx) for d,s in ((-2.75,-1.12),(2.75,-1.12),(2.75,1.12),(-2.75,1.12))])
            if safe.covers(hull):points.append((i,[x,z,math.degrees(math.atan2(dx,dz))]))
        for j,(i,host) in enumerate(points):
            for k,guest in points[j+1:]:
                if k-i>25:break
                if math.dist(host[:2],guest[:2])<10:continue
                # Both cars need a stable starting grade and a clear stretch ahead.
                def severity(pose):
                    x,z,heading=pose;theta=math.radians(heading)
                    dx,dz=math.sin(theta),math.cos(theta)
                    travel=abs(ground.height(x+dx*4,z+dz*4)-ground.height(x-dx*4,z-dz*4))/8
                    cross=abs(ground.height(x+dz*2,z-dx*2)-ground.height(x-dz*2,z+dx*2))/4
                    return max(travel/.12,cross/.09)
                slope=max(severity(host),severity(guest))
                score=(slope>1.0,round(slope,2) if slope>1 else 0,math.hypot(*host[:2]))

                if best is None or score<best[0]:best=(score,host,guest)
                break
    return best

