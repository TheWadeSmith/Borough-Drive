"""Fit intersecting roof sections to measured returns in the footprint's own axes."""
import math
from dataclasses import dataclass

import numpy as np
import shapely
from shapely import affinity
from shapely.geometry import LineString, Point, Polygon, box
from shapely.geometry.polygon import orient
from wall_surfaces import BRICK_LAYERS, wall_uv


def polygon_parts(geom):
    if geom.geom_type=="Polygon" and geom.area>.001:
        yield geom
    elif hasattr(geom,"geoms"):
        for part in geom.geoms:yield from polygon_parts(part)


def clip_plane(bounds,coefficients):
    """Polygon for ax+by+c <= 0, clipped to the local bounding rectangle."""
    a,b,c=coefficients
    x0,y0,x1,y1=bounds
    ring=[(x0-1,y0-1),(x1+1,y0-1),(x1+1,y1+1),(x0-1,y1+1)]
    clipped=[]
    for p,q in zip(ring,ring[1:]+ring[:1]):
        left=a*p[0]+b*p[1]+c;right=a*q[0]+b*q[1]+c
        if left<=0:clipped.append(p)
        if (left<=0)!=(right<=0):
            t=left/(left-right)
            clipped.append((p[0]+t*(q[0]-p[0]),p[1]+t*(q[1]-p[1])))
    return Polygon(clipped) if len(clipped)>=3 else Polygon()


@dataclass
class Section:
    polygon: Polygon
    form: str
    planes: np.ndarray
    error: float
    count: int

    def height(self,x,y):
        return float(np.min(self.planes @ (x,y,1.)))

    def facets(self):
        for i,plane in enumerate(self.planes):
            patch=self.polygon
            for j,other in enumerate(self.planes):
                if j!=i:patch=patch.intersection(clip_plane(self.polygon.bounds,plane-other))
            yield from polygon_parts(patch)

def cross_gables(section,points):
    """Fit a secondary ridge on an eave only where returns rise above a main gable."""
    if section.form!="gable" or len(points)<40:return [section]
    slopes=section.planes
    cross=int(np.argmax(abs(slopes[0,:2])))
    along=1-cross
    coords=np.column_stack((points[:,:2],np.ones(len(points))))
    heights=points[:,2]
    roof=(coords@slopes.T).min(axis=1)
    ridge=(slopes[1,2]-slopes[0,2])/(slopes[0,cross]-slopes[1,cross])
    outline=section.polygon
    result=[]
    for side in (-1,1):
        mask=(points[:,cross]-ridge)*side>0
        raised=mask & (heights-roof>.34)
        if raised.sum()<5:continue
        pos=points[mask,along];obs=heights[mask];main=roof[mask]
        # A higher ridge should disappear into the main roof before its summit.
        peak_max=slopes[0,cross]*ridge+slopes[0,2]-.12
        guess=points[raised,along]
        lo,hi=np.percentile(guess,[5,95])
        centers=np.arange(lo-.4,hi+.41,.3)
        best=None
        for center in centers:
            offset=pos-center
            for pitch in (.38,.5,.64,.8,1.):
                limit=obs+pitch*abs(offset)
                for peak in np.minimum(peak_max,np.percentile(limit[(obs-main)>.34],[35,60,80])):
                    surface=peak-pitch*abs(offset)
                    affected=surface-main>.18
                    if (affected & (offset<0)).sum()<2 or (affected & (offset>0)).sum()<2:continue
                    delta=np.abs(main-obs)-np.abs(np.maximum(main,surface)-obs)
                    gain=np.clip(delta,-1,1).sum()
                    if gain<2.25 or gain/max(1,affected.sum())<.16:continue
                    if best is None or gain>best[0]:best=gain,center,pitch,peak
        if best is None:continue
        _,center,pitch,peak=best
        planes=np.array([[0.,0.,peak-pitch*center],[0.,0.,peak+pitch*center]])
        planes[:,along]=[pitch,-pitch]
        side_plane=slopes[1 if side>0 else 0]
        boundary=np.zeros(3);boundary[cross]=-side;boundary[2]=side*ridge
        patch=outline.intersection(clip_plane(outline.bounds,boundary))
        for plane in planes:
            patch=patch.intersection(clip_plane(outline.bounds,side_plane-plane))
        for piece in polygon_parts(patch):
            if piece.area<3:continue
            inside=shapely.intersects_xy(piece,points[:,0],points[:,1])
            if inside.sum()<5:continue
            result.append(Section(piece,"cross gable",planes,section.error,int(inside.sum())))
    if not result:return [section]
    remainder=outline.difference(shapely.unary_union([s.polygon for s in result]))
    return [Section(piece,section.form,slopes,section.error,section.count) for piece in polygon_parts(remainder)]+result


def fit(polygon,points):
    """Bounded robust linear fits for shed, gable and hip hypotheses."""
    if len(points)<12 or polygon.area<9:return None
    x0,y0,x1,y1=polygon.bounds
    if min(x1-x0,y1-y0)<1.5:return None
    coords=np.column_stack((points[:,:2],np.ones(len(points))))
    obs=points[:,2]
    median=np.median(obs)
    best=Section(polygon,"flat",np.array([[0.,0.,median]]),np.minimum(np.abs(obs-median),4.).mean(),len(obs))
    # Evaluate all sixteen roof hypotheses over the same returns in one batch.
    # Preserve evaluation order for the original minimum-improvement tie rule.
    shapes=[]; bases=[]; limits=[]
    def candidate(form,planes,limit):
        shapes.append((form,planes))
        bases.append((coords@np.asarray(planes).T).min(axis=1))
        limits.append(limit)
    for axis,(lo,hi,along0,along1) in enumerate(((x0,x1,y0,y1),(y0,y1,x0,x1))):
        span=hi-lo
        def plane(slope,delta,across=True):
            coeff=np.array([0.,0.,delta])
            coeff[axis if across else 1-axis]=slope
            return coeff
        for direct in (True,False):
            direction=(1 if direct else -1)/span
            slope=plane(direction,-direction*(lo if direct else hi))
            candidate("shed",[slope],span*.95)
        end=min((along1-along0)*.48,span*.48)
        ends=[plane(1/end,-along0/end,False),plane(-1/end,along1/end,False)]
        for ratio in (.4,.5,.6):
            mid=lo+ratio*span
            pair=[plane(1/(mid-lo),-lo/(mid-lo)),plane(-1/(hi-mid),hi/(hi-mid))]
            candidate("gable",pair,span*.63)
            candidate("hip",[*pair,*ends],span*.63)
    basis=np.stack(bases)
    centered=basis-basis.mean(axis=1,keepdims=True)
    observed_delta=obs-obs.mean()
    denominator=np.array([row@row for row in centered])
    covariance=np.array([row@observed_delta for row in centered])
    rise=np.clip(covariance/np.maximum(denominator,1e-6),0,limits)
    valid=np.flatnonzero((denominator>=1e-6)&(rise>=.24))
    slope_heights=rise[valid,None]*basis[valid]
    floors=np.median(obs-slope_heights,axis=1) if len(valid) else ()
    for index,floor,heights in zip(valid,floors,slope_heights):
        if floor<1.9:continue
        error=np.minimum(np.abs(obs-(floor+heights)),4.).mean()
        if error+.018>=best.error:continue
        form,planes=shapes[index]
        fitted=np.array(planes)*rise[index]
        fitted[:,2]+=floor
        best=Section(polygon,form,fitted,error,len(obs))
    return best


class HouseRoof:
    def __init__(self,poly,samples,conservative=False):
        self.cx,self.cz=poly.centroid.coords[0]
        # Fourth-angle averaging is invariant to the starting corner and gives
        # perpendicular frontage and side edges a common horizontal orientation.
        ring=list(poly.simplify(.2).exterior.coords)
        xx=yy=0.
        for a,b in zip(ring,ring[1:]):
            length=math.dist(a,b);angle=4*math.atan2(b[1]-a[1],b[0]-a[0])
            xx+=length*math.cos(angle);yy+=length*math.sin(angle)
        ang=math.atan2(yy,xx)/4
        self.u,self.v=math.cos(ang),math.sin(ang)
        self.local=affinity.affine_transform(poly,[self.u,self.v,-self.v,self.u,
                    -self.cx*self.u-self.cz*self.v,self.cx*self.v-self.cz*self.u])
        points=samples.copy()
        dx=samples[:,0]-self.cx;dz=samples[:,1]-self.cz
        points[:,0]=dx*self.u+dz*self.v;points[:,1]=-dx*self.v+dz*self.u
        self.parts=[]
        # Reserve a spatially distributed sample for an out-of-fit accuracy check.
        order=np.lexsort((points[:,1],points[:,0]))
        holdout=order[::5] if len(points)>=45 else np.array([],dtype=int)
        training=np.delete(points,holdout,axis=0)
        first=fit(self.local,training)
        if first is None:return
        self.partition(first,training,0)
        sections=[]
        for part in self.parts:
            in_training=shapely.intersects_xy(part.polygon,training[:,0],training[:,1])
            sections.extend(cross_gables(part,training[in_training]))
        self.parts=sections
        residuals=np.array([abs(self.local_height(x,y)-z) for x,y,z in points])
        if conservative and len(self.parts)>1:
            # Extra roofs must improve independent returns, including the small
            # portion they cover. Sparse or equivocal evidence gets one roof.
            probe=points[holdout]
            if len(probe):
                simple=np.array([abs(first.height(x,y)-z) for x,y,z in probe])
                gain=np.clip(simple,0,4)-np.clip(residuals[holdout],0,4)
                supports_detail=(gain>.15).sum()>=3 and gain.mean()>.045
            else:
                supports_detail=False
            if not supports_detail:
                self.parts=[first]
                residuals=np.array([abs(first.height(x,y)-z) for x,y,z in points])
        self.error=float(np.mean(np.minimum(residuals,4.)))
        if len(holdout):
            self.error=max(self.error,float(np.mean(np.minimum(residuals[holdout],4.))))
        if self.error>.85:self.parts=[]

    def partition(self,parent,points,depth):
        if depth>=3 or len(points)<34 or parent.error<.24:
            self.parts.append(parent);return
        poly=parent.polygon;x0,y0,x1,y1=poly.bounds;bounds=(x0,y0,x1,y1)
        best=None
        corners=np.array(poly.simplify(.32).exterior.coords)
        for axis in (0,1):
            lo,hi=bounds[axis],bounds[axis+2]
            # Survey outline setbacks and evenly spaced probes locate changes in ridge or storey height.
            cuts=set(round(float(q),1) for q in corners[:,axis])
            cuts.update(round(lo+(hi-lo)*f,1) for f in (.25,.38,.5,.62,.75))
            if parent.error>.32:
                cuts.update(round(q,2) for q in np.arange(lo+2.3,hi-2.2,.75))
            for cut in sorted(cuts):
                if min(cut-lo,hi-cut)<2.15:continue
                a=points[:,axis]<cut
                if min(a.sum(),(~a).sum())<14:continue
                boxes=(box(x0-1,y0-1,cut,y1+1),box(cut,y0-1,x1+1,y1+1)) if axis==0 else (
                       box(x0-1,y0-1,x1+1,cut),box(x0-1,cut,x1+1,y1+1))
                halves=[poly.intersection(b) for b in boxes]
                if any(p.geom_type!="Polygon" or p.area<12 for p in halves):continue
                models=[fit(halves[0],points[a]),fit(halves[1],points[~a])]
                if None in models:continue
                cost=sum(m.count*m.error for m in models)/len(points)+.08
                if cost < parent.error*.88 and (best is None or cost<best[0]):
                    best=cost,models,a
        if best:
            _,(left,right),mask=best
            self.partition(left,points[mask],depth+1);self.partition(right,points[~mask],depth+1)
        else:self.parts.append(parent)

    def ridge(self):
        """The ridge may fall inside the footprint, on the intersection of two roof planes."""
        return max((section.height(x,y) for section in self.parts
                   for facet in section.facets() for x,y in facet.exterior.coords),default=None)

    def fitted_plateaus(self,samples):
        """Retain level roof projections with contiguous, independently supported returns."""
        # The survey reader supplies raster centres. Do not infer connectivity
        # from unordered scattered observations or coarse survey grids.
        steps=[np.diff(np.unique(samples[:,i])) for i in (0,1)]
        if not all(len(s) for s in steps):return
        pitch=np.array([s.min() for s in steps])
        if np.any(pitch<.35) or np.any(pitch>1.25):return
        cells=(samples[:,:2]-samples[:,:2].min(axis=0))/pitch
        if np.max(abs(cells-cells.round()))>.001:return
        cells=cells.round().astype(int)
        holdout=(cells[:,0]%2==0)&(cells[:,1]%2==0)
        dx=samples[:,0]-self.cx;dz=samples[:,1]-self.cz
        x=dx*self.u+dz*self.v;y=-dx*self.v+dz*self.u;obs=samples[:,2]
        result=[]
        for section in self.parts:
            if section.form not in ("gable","hip","shed") or section.polygon.area<30:
                result.append(section);continue
            surface=(x[:,None]*section.planes[:,0]+y[:,None]*section.planes[:,1]+section.planes[:,2]).min(axis=1)
            inside=shapely.intersects_xy(section.polygon,x,y)
            raised=inside & ~holdout & (obs-surface>.35) & (obs-surface<3.)
            available={tuple(cells[i]):i for i in np.flatnonzero(raised)}
            remainder=section.polygon
            while available:
                cell,i=available.popitem()
                pending=[(cell,i)];cluster=[i]
                while pending:
                    (u,v),j=pending.pop()
                    for adjacent in ((u-1,v),(u+1,v),(u,v-1),(u,v+1)):
                        k=available.get(adjacent)
                        if k is not None and abs(obs[j]-obs[k])<.28:
                            del available[adjacent]
                            cluster.append(k);pending.append((adjacent,k))
                if len(cluster)<8:continue
                h=float(np.median(obs[cluster]))
                if np.percentile(abs(obs[cluster]-h),90)>.28:continue
                pad=.5*min(pitch)
                extent=box(x[cluster].min()-pad,y[cluster].min()-pad,x[cluster].max()+pad,y[cluster].max()+pad)
                patch=remainder.intersection(extent)
                if patch.geom_type!="Polygon" or not 3.<=patch.area<=min(45.,section.polygon.area*.45):continue
                within=shapely.intersects_xy(patch,x,y)
                check=within & holdout
                if check.sum()<3 or (within.sum()*pitch.prod()<patch.area*.72):continue
                error=abs(obs[within]-h)
                if np.percentile(error,80)>.32 or np.median(abs(obs[check]-surface[check])-abs(obs[check]-h))<.35:continue
                # A projection replaces one slope. A patch spanning a ridge
                # could otherwise erase a taller crest between its corners.
                corners=np.array(patch.exterior.coords)
                heights=corners @ section.planes[:,:2].T+section.planes[:,2]
                active=heights.argmin(axis=1)
                if not np.all(active==active[0]) or heights.min(axis=1).max()>h:continue
                result.append(Section(patch,"flat inset",np.array([[0.,0.,h]]),float(error.mean()),int(within.sum())))
                remainder=remainder.difference(patch)
            result.extend(Section(piece,section.form,section.planes.copy(),section.error,section.count)
                          for piece in polygon_parts(remainder))
        self.parts=result

    def resolve_ridge(self,mapped,surveyed,corroborated):
        """Fit a roof inside an explicit envelope or retain corroborated measured planes."""
        ridge=self.ridge()
        if ridge is None:return None
        if mapped:
            if abs(ridge-mapped)>max(1.25,min(2.,mapped*.12)):return None
            for section in self.parts:
                section.planes[:,2]+=mapped-ridge
            return mapped
        if surveyed and abs(ridge-surveyed)>max(1.25,min(2.,surveyed*.14)):
            if corroborated is None or abs(ridge-corroborated)>.85:return None
        return ridge

    def world(self,x,y):
        return (self.cx+x*self.u-y*self.v,self.cz+x*self.v+y*self.u)

    def local_height(self,x,y):
        p=Point(x,y)
        part=min(self.parts,key=lambda s:s.polygon.distance(p))
        return part.height(x,y)

    def wall_height(self,a,b):
        pts=[(a[0]+(b[0]-a[0])*t-self.cx,a[1]+(b[1]-a[1])*t-self.cz) for t in (.03,.25,.5,.75,.97)]
        return min(self.local_height(x*self.u+z*self.v,-x*self.v+z*self.u) for x,z in pts)

    def edges(self,edges,entrances):
        # Split the original exterior at fitted boundaries so a low wing gets its own window row.
        result={};doors={}
        seams=shapely.unary_union([s.polygon.boundary for s in self.parts])
        seams=affinity.affine_transform(seams,[self.u,-self.v,self.v,self.u,self.cx,self.cz])
        for (a,b),info in edges.items():
            line=LineString((a,b))
            # A thin inset probes interior section boundaries without a coincident outline.
            dx=(b[0]-a[0])/line.length;dz=(b[1]-a[1])/line.length
            inset=affinity.translate(line,-dz*.035,dx*.035)
            cuts=[0.,line.length]
            for pt in shapely.get_parts(inset.intersection(seams)):
                if pt.geom_type=="Point":
                    dist=line.project(pt)
                    if .65<dist<line.length-.65:
                        heights=[]
                        for t in (dist-.12,dist+.12):
                            x,z=inset.interpolate(t).coords[0]
                            x-=self.cx;z-=self.cz
                            heights.append(self.local_height(x*self.u+z*self.v,-x*self.v+z*self.u))
                        if abs(heights[0]-heights[1])>.38:cuts.append(dist)
            cuts=sorted(set(round(v,5) for v in cuts))
            for lo,hi in zip(cuts,cuts[1:]):
                if hi-lo<.05:continue
                key=(a if lo==0 else line.interpolate(lo).coords[0],b if hi==cuts[-1] else line.interpolate(hi).coords[0])
                result[key]=info
                located=[d-lo for d in entrances.get((a,b),()) if lo<=d<hi]
                if located:doors[key]=located
        return result,doors

    def build(self,wall,roof,wall_mode,group,face,roof_image=None,roof_mode=27,wall_layer=None,
              *,shell_top=None,metric_wall=False):
        center=(self.cx,self.cz)
        roof_mesh=group("Surveyed roof planes",center,True)
        shell=(roof_mesh if shell_top is not None and not wall_layer else group(wall_layer or "Buildings",center,True))
        if wall_layer:wall_mode=0
        if wall_layer in BRICK_LAYERS:wall=(255,255,255)
        trim=group("Residential joinery",center,False) if shell_top is None else None
        metric=metric_wall or wall_layer in BRICK_LAYERS
        self.build_walls(None,shell,wall,wall_mode,face,trim,roof,roof_mode,shared_brick=metric,
                         bottom=.10 if shell_top is None else shell_top)
        for section in self.parts:
            self.build_walls(section,shell,wall,wall_mode,face,shared_brick=metric)
            for piece in section.facets():
                def roof_triangle(coords):
                    if roof_image:
                        lengths=[math.dist(coords[i],coords[(i+1)%3]) for i in range(3)]
                        i=lengths.index(max(lengths))
                        if lengths[i]>3.0:
                            a,b,c=coords[i],coords[(i+1)%3],coords[(i+2)%3]
                            mid=((a[0]+b[0])/2,(a[1]+b[1])/2)
                            roof_triangle([a,mid,c]);roof_triangle([mid,b,c]);return
                    xyz=[(*self.world(x,y),section.height(x,y)) for x,y in coords]
                    colors=[roof_image.pixel(x,z,roof) for x,z,_ in xyz] if roof_image else None
                    vertices=[(x,h,z) for x,z,h in xyz]
                    if shell_top is not None:
                        face(roof_mesh,vertices,[(x,z) for x,_,z in vertices],roof,roof_mode,[0,1,2])
                    else:
                        face(roof_mesh,vertices,coords,roof,roof_mode,[0,1,2],colors)
                for tri in shapely.constrained_delaunay_triangles(piece).geoms:
                    roof_triangle(list(orient(tri,sign=-1.).exterior.coords)[:3])

    def build_walls(self,section,shell,wall,mode,face,trim=None,roof=None,roof_mode=27,*,shared_brick=False,bottom=.10):
        # Trace each surveyed edge directly. Intersecting two separately clipped
        # copies of a nearly parallel edge can drop its wall on rotated footprints.
        exterior=section is None
        poly=orient(self.local if exterior else section.polygon,sign=1)
        neighbours=self.parts if exterior else [s for s in self.parts if s is not section and poly.distance(s.polygon)<.00001]
        for ring in (poly.exterior,*poly.interiors):
            for a,b in zip(ring.coords,list(ring.coords)[1:]):
                edge=LineString((a,b));length=edge.length
                if length<.00001:continue
                dx,dz=(b[0]-a[0])/length,(b[1]-a[1])/length
                cuts={0.,length}
                # Split T junctions where only part of this edge adjoins a wing.
                for other in neighbours:
                    for x,z in other.polygon.exterior.coords:
                        u=(x-a[0])*dx+(z-a[1])*dz
                        if 0<u<length and abs((x-a[0])*dz-(z-a[1])*dx)<.00001:cuts.add(u)
                def at(u):return a[0]+dx*u,a[1]+dz*u
                ends=sorted(cuts)
                for low,high in zip(ends,ends[1:]):
                    if high-low<.00001:continue
                    mx,mz=at((low+high)/2)
                    if exterior:
                        probe=Point(mx-dz*.0001,mz+dx*.0001)
                        owner=min(self.parts,key=lambda s:s.polygon.distance(probe))
                        neighbour=None
                    else:
                        owner=section
                        probe=Point(mx+dz*.0001,mz-dx*.0001)
                        neighbour=next((s for s in neighbours if s.polygon.covers(probe)),None)
                        if neighbour is None:continue
                    planes=list(owner.planes)
                    if neighbour:planes.extend(neighbour.planes)
                    spans={low,high}
                    # Each roof is piecewise planar. Include ridges, hips and any
                    # crossing between adjacent roofs before measuring the wall.
                    for i,first in enumerate(planes):
                        for second in planes[i+1:]:
                            x,z,c=first-second
                            slope=x*dx+z*dz
                            if abs(slope)>1e-9:
                                u=-(x*a[0]+z*a[1]+c)/slope
                                if low<u<high:spans.add(u)
                    breaks=sorted(spans)
                    for lo,hi in zip(breaks,breaks[1:]):
                        if hi-lo<.00001:continue
                        left,right=at(lo),at(hi)
                        h1,h2=owner.height(*left),owner.height(*right)
                        f1=neighbour.height(*left) if neighbour else bottom
                        f2=neighbour.height(*right) if neighbour else bottom
                        if (h1-f1)+(h2-f2)<=.00001:continue
                        ax,az=self.world(*left);bx,bz=self.world(*right)
                        vertices=[(ax,f1,az),(ax,h1,az),(bx,h2,bz),(bx,f2,bz)]
                        uv=wall_uv(vertices,(self.world(*a),self.world(*b))) if shared_brick else [(lo,f1),(lo,h1),(hi,h2),(hi,f2)]
                        face(shell,vertices,uv,wall,mode,[0,1,2,0,2,3])
                        if trim is not None:
                            # The roof edge and its fascia follow the measured
                            # slope, including the rakes around a front gable.
                            ox=(dz*self.u+dx*self.v)*.17;oz=(dz*self.v-dx*self.u)*.17
                            lip_a=(ax+ox,h1,az+oz);lip_b=(bx+ox,h2,bz+oz)
                            under_a=(ax+ox,h1-.13,az+oz);under_b=(bx+ox,h2-.13,bz+oz)
                            uv=[(lo,0),(hi,0),(hi,.17),(lo,.17)]
                            face(trim,[(ax,h1,az),(bx,h2,bz),lip_b,lip_a],uv,roof,roof_mode,[0,1,2,0,2,3])
                            face(trim,[under_a,lip_a,lip_b,under_b],uv,(198,199,187),0,[0,1,2,0,2,3])
                            face(trim,[(ax,h1-.13,az),under_a,under_b,(bx,h2-.13,bz)],uv,(170,172,163),0,[0,1,2,0,2,3])
