"""Resolve home plate from the relation between the mapped pitch, the dirt fan and the outfield."""
import math
import numpy as np
from shapely.geometry import Point,LineString,Polygon,box
from shapely.ops import unary_union,nearest_points
from shapely import contains_xy

def soil_patch(cover,field):
    if cover is None or cover.rgb is None:return None
    xmin,zmin,xmax,zmax=field.bounds
    cols=cover.rgb.shape[1];rows=cover.rgb.shape[0]
    l=max(0,math.floor((xmin-cover.x)/cover.dx));r=min(cols,math.ceil((xmax-cover.x)/cover.dx))
    t=max(0,math.floor((cover.z-zmax)/cover.dz));b=min(rows,math.ceil((cover.z-zmin)/cover.dz))
    if r<=l or b<=t:return None
    rgb=cover.rgb[t:b,l:r];red,green,blue=rgb.transpose(2,0,1)
    mask=(~cover.green[t:b,l:r])&(red>98)&(red>blue*1.10)&(green>blue*1.025)&(red>=green*.98)
    yy,xx=np.mgrid[t:b,l:r];mask&=contains_xy(field,cover.x+(xx+.5)*cover.dx,cover.z-(yy+.5)*cover.dz)
    runs=[]
    for j,row in enumerate(mask):
        ends=np.flatnonzero(np.diff(np.r_[False,row,False]))
        for v,w in zip(ends[::2],ends[1::2]):
            runs.append(box(cover.x+(l+v)*cover.dx,cover.z-(t+j+1)*cover.dz,cover.x+(l+w)*cover.dx,cover.z-(t+j)*cover.dz))
    if not runs:return None
    geom=unary_union(runs).buffer(.7).buffer(-.7).simplify(.48).intersection(field)
    candidates=[geom] if geom.geom_type=="Polygon" else [p for p in getattr(geom,"geoms",()) if p.geom_type=="Polygon"]
    p=max(candidates,key=lambda p:p.area,default=None)
    return p if p is not None and 105<p.area<3200 else None

def build(fixtures,polygons,play,water,roads,solids,paths,cover,flat,nav,park_features):
    pitches=[(key,t,p) for key,t,p in polygons if t.get("leisure")=="pitch" and t.get("sport") in ("baseball","softball") and t.get("access") not in ("private","no") and play.covers(p.centroid)]
    if not pitches:return
    tagged=[p for _,t,p in polygons if t.get("baseball")=="infield" or t.get("softball")=="infield"]
    facilities={str(f["osm"]):f for f in park_features}
    obstacles=unary_union([water,roads,solids,paths])
    from shapely.geometry.polygon import orient
    for key,t,p in pitches:
        infield=max((v for v in tagged if p.covers(v.representative_point()) and v.area<.8*p.area),key=lambda g:g.area,default=None)
        source="mapped infield and pitch"
        if infield is None:
            infield=soil_patch(cover,p);source="four-band orthoimage dirt boundary and mapped pitch"
        if infield is None:continue
        c=infield.centroid;out=p.centroid;direction=np.array([out.x-c.x,out.y-c.y])
        if np.linalg.norm(direction)<5 or infield.area>p.area*.62:
            # Some maps contain only the dirt fan. Infer the narrow end when it has a clear apex.
            points=np.array(infield.convex_hull.exterior.coords[:-1]);best=None
            for ang in range(0,360,10):
                axis=np.array([math.sin(math.radians(ang)),math.cos(math.radians(ang))]);v=points@axis
                side=points@np.array([-axis[1],axis[0]]);spread=v.max()-v.min()
                near=side[v<v.min()+spread*.26];far=side[v>v.min()+spread*.40]
                if len(near)<2 or len(far)<3:continue
                score=(np.ptp(far)-np.ptp(near))/max(spread,1)
                if best is None or score>best[0]:best=(score,axis)
            if best is None or best[0]<.31:continue
            direction=best[1];source+="; orientation inferred from tapered dirt fan"
        direction=direction/np.linalg.norm(direction);ux,uz=map(float,direction);across=(uz,-ux)
        pts=np.array(infield.exterior.coords[:-1]);long=pts@direction;tip=pts[long<long.min()+max(1.8,np.ptp(long)*.075)].mean(axis=0)
        home=Point(float(tip[0]+ux*2.8),float(tip[1]+uz*2.8))
        def position(v,h):return (home.x+across[0]*v+ux*h,home.y+across[1]*v+uz*h)
        def central_track():
            for length in (27.43,22.86,18.29,16.76,15.24,12.19):
                a=length/math.sqrt(2)
                if all(infield.buffer(.9).covers(Point(position(v,h))) for v,h in [(0,0),(a,a),(-a,a),(0,2*a)]):return a
            return None
        a=central_track()
        dirt=infield.intersection(play).difference(obstacles)
        for part in ([dirt] if dirt.geom_type=="Polygon" else getattr(dirt,"geoms",())):
            if part.geom_type=="Polygon":flat("District finish earth",part,.175,(255,245,223),0,True)
        if a is None:continue
        for v,h in ((0,0),(a,a),(0,2*a),(-a,a)):
            foot=Polygon([position(v+x,h+y) for x,y in ((-.29,0),(0,.29),(.29,0),(0,-.29))])
            if play.covers(foot):flat("Ballfield chalk",foot,.20,(237,228,201),0,False)
        for side in (-1,1):
            end=position(side*a*1.32,a*1.32)
            chalk=LineString([position(0,0),end]).buffer(.062,cap_style="flat").intersection(dirt)
            if chalk.geom_type=="Polygon":flat("Ballfield chalk",chalk,.189,(233,222,197),0,False)
        fac=facilities.get(str(key))
        if fac is not None:
            fac.update(model="dirt fan, four bases and foul lines",plate=list(home.coords[0]),centerField=[ux,uz],layoutSource=source,basePathM=round(a*math.sqrt(2),2))
        # Keep the backstop outside the foul lines, with its concave face toward home.
        anchor=[position(-4.4,-2.9),position(-2.25,-5),position(2.25,-5),position(4.4,-2.9)]
        fence=LineString(anchor)
        if not play.covers(fence) or obstacles.intersects(fence.buffer(.18)):continue
        for l,r in zip(anchor,anchor[1:]):
            length=math.dist(l,r);n=max(1,round(length/2.4));dx=(r[0]-l[0])/length;dz=(r[1]-l[1])/length
            for i in range(n):fixtures.put("backstop",(l[0]+dx*length*i/n,l[1]+dz*length*i/n),(dx,dz),(length/n/2.4,1,1),key,source+"; backstop alignment inferred",list(home.coords[0]),walkable=True)
        nav.append(fence.buffer(.075))
        team=[]
        for sign in (-1,1):
            seat=position(sign*(a*.62+5),a*.48+1)
            toward=(home.x-seat[0],home.y-seat[1]);norm=math.hypot(*toward);along=(-toward[1]/norm,toward[0]/norm)
            footprint=LineString([(seat[0]-along[0]*1.75,seat[1]-along[1]*1.75),(seat[0]+along[0]*1.75,seat[1]+along[1]*1.75)]).buffer(.35)
            if not play.covers(footprint) or obstacles.intersects(footprint) or infield.intersects(footprint):continue
            fixtures.put("team_bench",seat,along,(1,1,1),key,"open team seating inferred in foul territory",list(home.coords[0]),walkable=True)
            team.append(seat);nav.append(footprint)
        if fac is not None:fac.update(model="baseball diamond with backstop",teamBenches=len(team))


def spectator_walks(facilities, polygons, paths, play, water, roads, buildings, barriers):
    """Short pedestrian connections across public park grass behind each backstop."""
    from shapely.ops import nearest_points
    walks=[]
    parks=unary_union([p for _,t,p in polygons if t.get("leisure")=="park" and
                       t.get("access") not in ("private","no") and p.intersects(play)])
    pitches=unary_union([p for _,t,p in polygons if t.get("leisure")=="pitch"])
    blocked=unary_union([water,roads,buildings])
    if paths.is_empty:return walks
    for f in facilities:
        if f["model"]!="baseball diamond with backstop":continue
        hx,hz=f["plate"];dx,dz=f["centerField"]
        for flank in (0,-1,1):
            seat=Point(hx-8*dx+flank*6*dz,hz-8*dz-flank*6*dx)
            path=nearest_points(seat,paths)[1]
            if not 1<seat.distance(path)<60:continue
            lane=LineString([seat,path]).buffer(1.55)
            if not play.covers(lane) or not parks.covers(lane) or blocked.intersects(lane) or len(barriers.query(lane,predicate="intersects")):continue
            if pitches.difference(seat.buffer(2)).intersection(lane).area>3:continue
            f["spectator"]=list(seat.coords[0]);f["fromPath"]=list(path.coords[0]);walks.append(lane);break
    return walks
