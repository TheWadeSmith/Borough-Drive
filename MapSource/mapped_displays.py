"""Bake a wall-mounted display along its mapped face. Artwork is an original game creative."""
import math
import numpy as np
from PIL import Image, ImageDraw, ImageFont
from shapely.geometry import Point
from shapely.geometry.polygon import orient


def bake(polygons, play, root, group, ground, number):
    records=[]
    for key,t,p in polygons:
        if t.get("advertising")!="screen" or t.get("support")!="wall_mounted" or not play.covers(p.centroid):
            continue
        try:
            bearings=[float(v) for v in t["direction"].split("-")]
            bearing=math.radians(bearings[0]+((bearings[-1]-bearings[0]+180)%360-180)*.5)
        except (KeyError,ValueError):continue
        forward=np.array([math.sin(bearing),math.cos(bearing)])
        ring=list(orient(p,1).exterior.coords)
        runs=[];current=[]
        for a,b in zip(ring,ring[1:]):
            v=np.subtract(b,a);span=np.linalg.norm(v)
            if span>.025 and np.dot([v[1],-v[0]],forward)>span*.23:
                current.append((np.array(a),v/span,span))
            elif current:runs.append(current);current=[]
        if current:
            if runs and np.linalg.norm(current[-1][0]+current[-1][1]*current[-1][2]-runs[0][0][0])<.02:
                runs[0]=current+runs[0]
            else:runs.append(current)
        if not runs:continue
        run=max(runs,key=lambda seq:sum(s for _,_,s in seq))
        length=sum(s for _,_,s in run)
        if length<3:continue
        lights=key=="289643428" and not t.get("_osm","").startswith("relation/")
        height=number(t.get("height"),17.5 if lights else min(5,length*.35))
        low=number(t.get("min_height"),5.8 if lights else 3.4)
        # Use one continuous UV interval across every bend in the surveyed frame.
        width=round(min(320,max(40,length*6)));rows=round(width*height/length)
        rows=max(20,min(110,rows))
        x,y=np.meshgrid(np.linspace(0,1,width),np.linspace(0,1,rows))
        sky=np.array([29,48,100])+(np.array([224,113,103])-np.array([29,48,100]))*y[:,:,None]
        sun=((x-.78)*length/height)**2+(y-.48)**2<.21**2
        sky[sun]=(253,197,127)
        for k,col in enumerate(((145,91,131),(78,70,111),(36,51,81))):
            hills=.56+.1*k+.07*np.sin(10*x+k)+.05*np.sin(19*x-2*k)
            sky[y>hills]=col
        art=Image.fromarray(sky.astype("uint8"));draw=ImageDraw.Draw(art)
        font=ImageFont.truetype(str(root/"Assets/Resources/Interface.ttf"),max(12,rows//3))
        draw.text((width*.055,rows*.20),"AFTER",font=font,fill="#fff4da",stroke_width=0)
        draw.text((width*.055,rows*.48),"HOURS",font=font,fill="#fff4da",stroke_width=0)
        rgb=np.asarray(art)
        level=ground.height(p.centroid.x,p.centroid.y)
        vv,ii=group("Mapped LED displays",p.centroid.coords[0],False)
        distance=0.
        # Share offset endpoints at bends so daylight cannot show through seams.
        normals=[np.array([axis[1],-axis[0]]) for _,axis,_ in run]
        def joint(i):
            if i==0:return normals[0]*.16
            if i==len(normals):return normals[-1]*.16
            a,b=normals[i-1:i+1]
            return (a+b)*(.16/max(.5,1+np.dot(a,b)))
        for k,(start,axis,span) in enumerate(run):
            left,right=joint(k),joint(k+1)
            base=len(vv);cols=max(1,round(width*span/length))
            for j in range(rows):
                for i in range(cols+1):
                    u=(distance+span*i/cols)/length;v=j/(rows-1)
                    loc=start+axis*(span*i/cols)+left*(1-i/cols)+right*(i/cols)
                    col=rgb[j,min(width-1,round(u*(width-1)))]
                    vv.append((loc[0],level+low+height*(1-v),loc[1],u,1-v,*col,25))
            for j in range(rows-1):
                for i in range(cols):
                    a=base+j*(cols+1)+i;b=a+cols+1
                    ii.extend([b,a,a+1,b,a+1,b+1])
            distance+=span
        records.append(dict(osm=t.get("_osm","way/"+key),name=t.get("name",""),lengthMetres=round(length,2),
            artwork="Original in-game creative",source=t.get("website","")))
    return records

