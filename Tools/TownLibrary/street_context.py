"""Blender representations of saved occupancy records and measured crown envelopes.

Cars are original block models for the space/scale study. They do not embed any
licensed vehicle library. The leaf cards use the shipped texture from the save.
"""
import math
import bpy
import numpy as np
from mathutils import Euler
from district_io import VERTEX


def foliage(name, source, bounds):
    if len(source) % 91:
        raise ValueError("Unexpected crown envelope: "+name)
    conifer = "conifer" in name
    shrub = name.startswith("Shrub")
    verts, uv, faces = [], [], []
    x0,z0,x1,z1=bounds
    for block in source["p"].reshape(-1,91,3):
        lo,hi=block.min(axis=0),block.max(axis=0)
        if hi[0]<x0 or hi[2]<z0 or lo[0]>x1 or lo[2]>z1:
            continue
        c=(lo+hi)*.5
        ex=(hi-lo)*.5
        rng=np.random.default_rng(round(abs(float(c[0])*151+float(c[2])*327)))
        radius=(ex[0]+ex[2])*.5
        rings=5 if conifer else 2 if shrub else 4
        for r in range(rings):
            t=r/max(1,rings-1)
            count=9 if r<rings-1 else 6
            phase=rng.random()*2*math.pi
            for i in range(count):
                angle=phase+i*2*math.pi/count
                direction=np.array([math.cos(angle),0,math.sin(angle)])
                reach=(1.10-.94*t if conifer else .78+.28*math.sin(math.pi*t)-.22*t)*radius*(.83+.32*rng.random())
                wing=np.array([direction[2],0,-direction[0]])*reach*.69
                start=c+direction*reach*.12
                start[1]+=ex[1]*(-.93+t*(1.84 if conifer else 1.27))
                tip=start+direction*reach
                tip[1]+=ex[1]*((-.14+.22*t) if conifer else (.4+.55*rng.random()))
                mid=.5*(start+tip)
                mid[1]+=reach*.15
                k=len(verts)
                u=.502 if conifer else .002
                for p,w,v in ((start,.62,0),(mid,1.,.54),(tip,.84,1.)):
                    verts.extend((p-wing*w,p+wing*w))
                    uv.extend(((u,v),(u+.496,v)))
                for j in (k,k+2):
                    faces.extend(((j,j+3,j+1),(j,j+2,j+3)))
    data=np.zeros(len(verts),dtype=VERTEX)
    if verts:
        data["p"]=verts
        data["uv"]=uv
        data["rgba"][:]=[160,179,137,0]
    return data,np.asarray(faces,dtype=np.int32).reshape(-1,3)


PAINT = [tuple(bytes.fromhex(v)) for v in ("E88642","5AAEAE","426891","44826F","BD514E",
                                          "E5E3D7","454B56","E2BB53","B39BC8")]


def parked_cars(scene, rows, bounds, make_mesh, mats):
    x0,z0,x1,z1=bounds
    count=0
    for car in rows:
        if not x0<=car["x"]<=x1 or not z0<=car["z"]<=z1:
            continue
        # Compact/van/tall SUV dimensions are for this authoring stand-in only.
        model=car["model"]
        tall=model in (3,4,6)
        width=1.02 if tall else .88
        length=2.54 if tall else 2.22
        roof=1.98 if tall else 1.43
        body=PAINT[car["paint"]%len(PAINT)]
        pos,rgba,indices,keys=[],[],[],[]
        def face(points,color,kind="Body paint"):
            k=len(pos)
            pos.extend(points)
            rgba.extend([(*color,0)]*len(points))
            for i in range(1,len(points)-1):
                indices.append((k,k+i,k+i+1))
                keys.append(kind)
        def loft(rings,colors):
            for a,b in zip(rings,rings[1:]):
                for i,color in enumerate(colors):
                    j=(i+1)%len(a)
                    face((a[i],a[j],b[j],b[i]),color)
        def ring(z,w,y0,y1):
            return [(-w,y0,z),(w,y0,z),(w,y1,z),(-w,y1,z)]
        loft([ring(-length,width*.81,.36,.76),ring(-length+.28,width,.27,.86),
              ring(length-.32,width,.28,.81),ring(length,width*.82,.36,.71)],[body,body,body,body])
        for z in (-length,length):
            face(ring(z,width*.81,.36,.71),body)
        cabin=[(-length*.80 if tall else -length*.77,.86),
               (-length*.69 if tall else -length*.45,roof),
               (length*.49 if tall else length*.20,roof),
               (length*.77 if tall else length*.59,.80)]
        glass=(59,76,86)
        for (za,ya),(zb,yb) in zip(cabin,cabin[1:]):
            wa=width*(.82 if ya==roof else .95)
            wb=width*(.82 if yb==roof else .95)
            face([(-wa,ya,za),(wa,ya,za),(wb,yb,zb),(-wb,yb,zb)],body if ya==yb else glass)
            for side in (-1,1):
                face([(side*wa,ya,za),(side*wb,yb,zb),(side*width*.95,.83,zb),(side*width*.95,.83,za)],glass)
        for side in (-1,1):
            for frac in (-.65,.64):
                center=length*frac
                for i in range(16):
                    a,b=(2*math.pi*j/16 for j in (i,i+1))
                    def p(ang,w,r=.32):
                        return (side*w,.32+r*math.sin(ang),center+r*math.cos(ang))
                    face([p(a,width-.14),p(b,width-.14),p(b,width+.014),p(a,width+.014)],(37,35,32))
                    face([p(a,width+.014),p(b,width+.014),p(b,width+.016,.19),p(a,width+.016,.19)],(38,36,34))
                    face([p(a,width+.016,.19),p(b,width+.016,.19),p(a,width+.017,0)],(130,133,134))
            # Non-emitting parked lens insets.
            for z,color in ((length+.005,(186,190,177)),(-length-.005,(119,42,34))):
                face([(side*width*.42,.62,z),(side*width*.78,.62,z),
                      (side*width*.78,.71,z),(side*width*.42,.71,z)],color)
        obj=make_mesh("Occupancy study / "+car["id"],pos,[(0,0)]*len(pos),rgba,indices,keys,scene.collection,mats)
        obj.location=(car["x"],car["z"],car["y"])
        # +Unity yaw rotates +Z (north) towards +X (east).
        obj.rotation_euler=Euler(tuple(map(math.radians,(car.get("pitch",0),car.get("roll",0),-car["yaw"]))),"ZXY")
        obj["saved_role"]=car.get("role","")
        obj["saved_model"]=model
        obj["source"]="Streets.json parkingLayout.cars; original Blender occupancy silhouette"
        count+=1
    return count
