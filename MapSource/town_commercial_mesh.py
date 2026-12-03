"""Compact metre-scale furniture primitives for the district mesh writer."""

import math

import numpy as np


class Mesh:
    def __init__(self, name, point, forward, ground, group, face, collision):
        self.name = name
        self.point = point
        self.forward = forward
        self.datum = ground
        self.group = group
        self.face = face
        self.collision = collision
        self.layer = None

    def polygon(self, local, material):
        x, z = self.point
        fx, fz = self.forward
        points = [(x+u*fz+d*fx, self.datum+h, z-u*fx+d*fz) for u,h,d in local]
        a,b,c = map(np.asarray,points[:3])
        along = b-a
        run = np.linalg.norm(along)
        normal = np.cross(along,c-a)
        size = np.linalg.norm(normal)
        if run<1e-7 or size<1e-7:
            return
        axis = along/run
        vertical = np.cross(normal/size,axis)
        uv = [(float((p-a)@axis),float((p-a)@vertical)) for p in np.asarray(points)]
        layer = self.layer or ("District finish "+material if isinstance(material,str) else "Commercial "+self.name)
        tint,mode = ((255,255,255),0) if isinstance(material,str) else material
        idx = [v for i in range(1,len(points)-1) for v in (0,i,i+1)]
        self.face(self.group(layer,self.point,self.collision),points,uv,tint,mode,idx,world_space=True)

    def block(self, x,y,z, width,height,depth, material):
        a,b = x-width/2,x+width/2
        c,d = z-depth/2,z+depth/2
        top = y+height
        v = [(a,y,c),(b,y,c),(b,y,d),(a,y,d),(a,top,c),(b,top,c),(b,top,d),(a,top,d)]
        self.shell(v,material)

    def shell(self, v, material):
        for indices in ((0,1,2,3),(4,7,6,5),(0,4,5,1),(1,5,6,2),(2,6,7,3),(3,7,4,0)):
            self.polygon([v[i] for i in indices],material)

    def beam(self, start, end, width, material):
        a,b = np.asarray(start),np.asarray(end)
        axis = b-a
        across = np.cross(axis,(0.,1.,0.))
        if np.linalg.norm(across)<1e-7:
            across = np.cross(axis,(0.,0.,1.))
        across *= width/(2*np.linalg.norm(across))
        face = np.cross(axis,across)
        face *= width/(2*np.linalg.norm(face))
        ring = [(-across-face),(across-face),(across+face),(-across+face)]
        for k in range(4):
            n = (k+1)%4
            self.polygon([a+ring[k],a+ring[n],b+ring[n],b+ring[k]],material)
        self.polygon([a+r for r in ring[::-1]],material)
        self.polygon([b+r for r in ring],material)

    def ring(self, x,y,z, inner,outer,height,material, count=10):
        rings=[[(x+r*math.cos(t),y+dy,z+r*math.sin(t)) for t in
                (i*math.tau/count for i in range(count))]
               for dy,r in ((0,outer),(height,outer),(0,inner),(height,inner))]
        lo,hi,hole_lo,hole_hi=rings
        for i in range(count):
            j=(i+1)%count
            self.polygon([lo[i],hi[i],hi[j],lo[j]],material)
            self.polygon([hi[i],hole_hi[i],hole_hi[j],hi[j]],material)
            self.polygon([hole_lo[i],hole_lo[j],hole_hi[j],hole_hi[i]],material)
            self.polygon([lo[i],lo[j],hole_lo[j],hole_lo[i]],material)

    def round(self, x,y,z, bottom,top,height,material, count=8):
        def ring(r, py):
            return [(x+r*math.cos(t),py,z+r*math.sin(t))
                    for t in (i*math.tau/count for i in range(count))]
        lower,upper = ring(bottom,y),ring(top,y+height)
        for k in range(count):
            n = (k+1)%count
            self.polygon([lower[k],upper[k],upper[n],lower[n]],material)
        self.polygon(lower,material)
        self.polygon(upper[::-1],material)
