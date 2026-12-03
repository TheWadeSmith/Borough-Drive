"""Triangulate pavement and crossing decks after cutting out solid obstacles."""
import struct
import math
import random
import numpy as np
import mapbox_earcut as earcut
from shapely import constrained_delaunay_triangles
from shapely.geometry import box,LineString,Point,Polygon
from shapely.ops import unary_union
from shapely.geometry.polygon import orient

def polys(geometry):
    if geometry.is_empty:return
    if geometry.geom_type=="Polygon":yield geometry
    else:
        for part in getattr(geometry,"geoms",[]):yield from polys(part)

def clipped_deck_faces(vertices,indices,bounds):
    """Clip each face in plan while keeping its original elevation plane and winding."""
    for offset in range(0,len(indices),3):
        face=[vertices[indices[offset+i]] for i in range(3)]
        (x,y,z),(bx,by,bz),(cx,cy,cz)=face
        ux,uz=bx-x,bz-z
        vx,vz=cx-x,cz-z
        determinant=ux*vz-uz*vx
        if abs(determinant)<1e-8:
            continue
        footprint=Polygon([(a,c) for a,_,c in face])
        if bounds.covers(footprint):
            yield face
            continue
        for part in polys(footprint.intersection(bounds)):
            for triangle in constrained_delaunay_triangles(part).geoms:
                clipped=[]
                for a,c in list(orient(triangle,1 if determinant>0 else -1).exterior.coords)[:3]:
                    u=((a-x)*vz-(c-z)*vx)/determinant
                    v=(ux*(c-z)-uz*(a-x))/determinant
                    clipped.append((a,y+u*(by-y)+v*(cy-y),c))
                yield clipped

def complete_sparse_anchors(anchors, walks, verts, indices, walkway_end):
    """Sample existing walk triangles when a spaced grid misses a narrow path."""
    from shapely.prepared import prep

    # DistrictNavigation bakes a 0.30 m agent with a 32 degree slope limit.
    # Leave room for voxelization and keep candidates off crossing-only faces.
    interior = prep(walks.buffer(-.36))
    slope_limit = math.tan(math.radians(30))
    for offset in range(0, walkway_end, 3):
        points = [verts[indices[offset+i]] for i in range(3)]
        (x,y,z), (bx,by,bz), (cx,cy,cz) = points
        ux,uy,uz = bx-x, by-y, bz-z
        vx,vy,vz = cx-x, cy-y, cz-z
        nx,ny,nz = uy*vz-uz*vy, uz*vx-ux*vz, ux*vy-uy*vx
        if abs(ny) < .001 or math.hypot(nx,nz) > abs(ny)*slope_limit:
            continue
        # The centroid and inside edge samples cover a path that cuts across a
        # terrain cell at an oblique angle. Heights follow the actual walk mesh.
        for u,v in ((1/3,1/3),(.45,.1),(.45,.45),(.1,.45)):
            px,pz = x+u*ux+v*vx, z+u*uz+v*vz
            if not interior.covers(Point(px,pz)):
                continue
            if any((px-ax)**2+(pz-az)**2 < 2.4**2 for ax,_,az in anchors):
                continue
            anchors.append((px,y+u*uy+v*vy,pz))
            if len(anchors) >= 64:
                return


def bake(root,play,sidewalk,roads,green,solid,crossings,ways,nodes,ground,frederick=False,output=None,documented=False,bridge_walks=()):
    for tags,refs in ways.values():
        if tags.get("footway")!="crossing" or tags.get("level","0")!="0" or tags.get("layer","0")!="0":continue
        coords=[nodes[n] for n in refs if n in nodes]
        if len(coords)>1:crossings.append(LineString(coords).buffer(1.25,cap_style=1))
    if documented:
        from mapped_ground import measured_width
        aisle_nodes={n for tags,refs in ways.values() if tags.get("highway") in ("service","living_street") and
                    tags.get("layer","0")=="0" and tags.get("bridge","no")=="no" and tags.get("tunnel","no")=="no" for n in refs}
        for tags,refs in ways.values():
            if tags.get("highway") not in ("footway","path","pedestrian") or tags.get("access") in ("no","private") or tags.get("foot") in ("no","private"):continue
            if tags.get("layer","0")!="0" or tags.get("bridge","no")!="no" or tags.get("tunnel","no")!="no" or tags.get("level","0")!="0":continue
            for i in range(1,len(refs)-1):
                n=refs[i]
                if n not in aisle_nodes or any(k not in nodes for k in refs[i-1:i+2]):continue
                line=LineString([nodes[k] for k in refs if k in nodes])
                center=Point(nodes[n])
                width=measured_width(tags.get("width")) or 1.9
                corridor=line.buffer(width*.5).intersection(center.buffer(7.5))
                if not corridor.is_empty:crossings.append(corridor)
    walk_cache_path=None
    if documented and output is not None:
        import walk_cache
        walk_cache_path=walk_cache.path_for(play,sidewalk,roads,green,solid,crossings,ground,bridge_walks)
        if walk_cache_path is not None:
            summary=walk_cache.restore(walk_cache_path,output)
            if summary is not None:
                from area_progress import activity
                activity("Reused pedestrian navigation geometry")
                print(f"Walk surface {summary[0]} m2, crosswalks {summary[1]} m2, {summary[2]} route anchors")
                return
    bounds=play.buffer(-1.35,join_style=2)
    obstacles=unary_union(solid).buffer(.10,quad_segs=2)
    walks=sidewalk.intersection(bounds).difference(obstacles)
    cross=unary_union(crossings).intersection(roads).intersection(bounds).difference(obstacles)
    verts=[];tri=[];split=0
    recovery=roads.intersection(bounds).difference(obstacles).difference(cross)
    x0,z0,x1,z1=map(int,play.bounds)
    for geom,y in [(walks,.123),(cross,-.020),(recovery,-.020)]:
        if geom is recovery:
            for quad,indices in bridge_walks:
                if documented:
                    for face in clipped_deck_faces(quad,indices,bounds):
                        tri.extend(range(len(verts),len(verts)+3));verts.extend(face)
                else:
                    tri.extend(len(verts)+i for i in indices);verts.extend(quad)
            split=len(tri)
        # Overlay polygon interiors only. GEOS otherwise clips every terrain tile
        # against every dangling boundary fragment in a mixed geometry collection.
        surfaces = polys(geom) if documented and geom.geom_type == "GeometryCollection" else (geom,)
        for surface in surfaces:
            for cell in ground.patches(surface):
                for p in polys(cell):
                    if p.area<.05:continue
                    p=orient(p,1);rings=[list(r.coords)[:-1] for r in (p.exterior,*p.interiors)]
                    xy=np.asarray([v for ring in rings for v in ring],dtype=np.float64)
                    inds=earcut.triangulate_float64(xy,np.cumsum([len(ring) for ring in rings],dtype=np.uint32))
                    tri.extend((inds.reshape(-1,3)[:,::-1].flatten()+len(verts)).tolist())
                    verts.extend((a,y+ground.height(a,b),b) for a,b in xy)
    anchors=[];rng=random.Random(1936)
    safe=walks.buffer(-.52);greens=green.buffer(-.35)
    from shapely.prepared import prep
    eligible=prep(safe) if documented else prep(safe.intersection(roads.buffer(4.1).difference(roads.buffer(.45)).union(greens)))
    for x in np.arange(x0+5,x1-5,3.0):
        for z in np.arange(z0+5,z1-5,3.0):
            q=Point(x+rng.uniform(-.9,.9),z+rng.uniform(-.9,.9))
            if eligible.covers(q) and rng.random()<.36:anchors.append((q.x,.13+ground.height(q.x,q.y),q.y))
    if documented and len(anchors)<4:
        previous=len(anchors)
        complete_sparse_anchors(anchors,walks,verts,tri,split)
        print(f"Sampled the existing walk mesh: {previous} grid anchors, {len(anchors)} total")
        if len(anchors)<4:
            raise ValueError("The selected boundary has too little navigable pedestrian surface. Include a longer public path or street.")
    path=output or root/"Assets/Drive/Editor"/("FrederickWalks.bytes" if frederick else "PedestrianWalks.bytes")
    with open(path,"wb") as f:
        f.write(b"BDW2"+struct.pack("<iiii",len(verts),len(tri),len(anchors),split))
        f.write(np.asarray(verts,dtype="<f4").tobytes()+np.asarray(tri,dtype="<i4").tobytes()+np.asarray(anchors,dtype="<f4").tobytes())
    if walk_cache_path is not None and math.isfinite(walks.area) and math.isfinite(cross.area):
        walk_cache.store(walk_cache_path,path,[round(walks.area),round(cross.area),len(anchors)])
    print(f"Walk surface {walks.area:.0f} m2, crosswalks {cross.area:.0f} m2, {len(anchors)} route anchors")


