"""Outdoor play and court layouts inside the mapped activity footprints."""
import math
from shapely.geometry import LineString, Point
from shapely import union_all
from shapely.strtree import STRtree

def build(polygons, tags, nodes, play, paths, solids, water, roads, flat, solid, pieces, group, face):
    facilities=[]
    occupied=None
    mapped=STRtree([Point(nodes[n]) for n,t in tags.items() if t.get("playground")])
    for key,t,p in polygons:
        what=t.get("leisure")
        if what not in ("pitch","playground","track") or t.get("access") in ("private","no") or t.get("indoor")=="yes" or t.get("layer","0")!="0":continue
        if not play.intersects(p):continue
        if occupied is None:occupied=union_all([solids,water,roads,paths])
        available=p.intersection(play).difference(occupied)
        if available.area<8:continue
        sport=t.get("sport","")
        surface=t.get("surface","")
        tone=(97,125,83) if surface=="grass" or sport in ("soccer","rugby","bowls","baseball") else (117,143,125) if sport=="tennis" else (142,128,113) if what=="playground" else (138,138,130)
        for part in pieces(available,"Polygon"):
            flat("Park activity surfaces",part,.145,tone,6 if surface=="grass" else 0,True)
        rect=list(p.minimum_rotated_rectangle.exterior.coords)
        a,b=max(zip(rect,rect[1:]),key=lambda e:math.dist(*e))
        length=math.dist(a,b); width=p.minimum_rotated_rectangle.area/length
        dx,dz=(b[0]-a[0])/length,(b[1]-a[1])/length
        q=p.centroid
        def pt(u,v):return (q.x+dx*u-dz*v,q.y+dz*u+dx*v)
        def stripe(a,b):
            for part in pieces(LineString([pt(*a),pt(*b)]).buffer(.045,cap_style="flat").intersection(available),"Polygon"):
                flat("Park court lines",part,.157,(217,214,194),0,False)
        model="mapped surface"
        if sport=="tennis" and 20<=length<=48 and 8<=width<=29:
            u=min(11.885,length*.46);v=min(5.485,width*.46)
            for k in (-v,-v*.75,v*.75,v):stripe((-u,k),(u,k))
            for k in (-u,-u*.54,u*.54,u):stripe((k,-v if abs(k)==u else -v*.75),(k,v if abs(k)==u else v*.75))
            stripe((-u*.54,0),(u*.54,0))
            net=LineString([pt(0,-v),pt(0,v)]).buffer(.035,cap_style="square")
            if available.covers(net):
                solid("Tennis net",net,.20,1.07,(99,105,96),0,(215,214,201))
                for side in (-v,v):solid("Tennis posts",Point(pt(0,side)).buffer(.065,quad_segs=2),.12,1.18,(73,86,74))
            model="tennis court measured to pitch"
        elif sport in ("skateboard","skateboarding") and length>=9 and width>=5 and not len(mapped.query(p,predicate="intersects")):
            # A low concrete bank across one end of the mapped deck. Keep the
            # runout and pedestrian approaches clear; equipment dimensions are inferred.
            u=min(length*.26,6);v=min(width*.32,3.0)
            bank=LineString([pt(u,-v),pt(u,v)]).buffer(.95,cap_style="flat")
            if available.covers(bank):
                rise=min(.82,width*.095)
                # Wind the top upward, and close the two flanks and high back.
                corners=[pt(u-.95,-v),pt(u-.95,v),pt(u+.95,v),pt(u+.95,-v)]
                top=[(x,.16+(rise if i>=2 else 0),z) for i,(x,z) in enumerate(corners)]
                bottom=[(x,.145,z) for x,z in corners]
                mesh=group("Skate bank",pt(u,0),True)
                face(mesh,top,corners,(156,155,145),0,[0,1,2,0,2,3])
                for i in range(4):
                    j=(i+1)%4
                    face(mesh,[bottom[i],bottom[j],top[j],top[i]],[(0,0),(1,0),(1,1),(0,1)],(133,133,127),0,[0,1,2,0,2,3])
                rail=LineString([pt(-u,-v*.43),pt(-u,v*.43)]).buffer(.038,cap_style="flat")
                if available.covers(rail):
                    solid("Skate rail",rail,.47,.54,(89,97,99),collision=True)
                    for off in (-v*.38,v*.38):
                        solid("Skate rail legs",Point(pt(-u,off)).buffer(.04,quad_segs=2),.14,.47,(98,105,105))
                model="inferred bank and runout in mapped skate area"
        elif what=="playground" and available.area>=40 and not len(mapped.query(p,predicate="intersects")):
            center=available.representative_point()
            def local(u,v):return Point(center.x+dx*u-dz*v,center.y+dz*u+dx*v)
            if available.covers(center.buffer(2.2)):
                for side in (-.7,.7):
                    for end in (-.9,.9):solid("Play tower posts",local(end,side).buffer(.08,quad_segs=2),.12,2.35,(143,107,73))
                platform=LineString([local(-.93,0),local(.93,0)]).buffer(.77,cap_style="flat")
                solid("Play tower deck",platform,1.02,1.16,(152,111,71))
                for side in (-.7,.7):
                    rail=LineString([local(-.9,side),local(.9,side)]).buffer(.06)
                    solid("Play rails",rail,1.85,1.96,(143,99,68),collision=False)
                for rung in range(4):
                    bar=LineString([local(-1.02,-.37),local(-1.02,.37)]).buffer(.035)
                    solid("Play ladder",bar,.31+rung*.22,.36+rung*.22,(84,97,91),collision=False)
                model="inferred play tower in mapped playground"
        facilities.append(dict(osm=key,kind=what,sport=sport,model=model,x=round(q.x,2),z=round(q.y,2)))
    return facilities
