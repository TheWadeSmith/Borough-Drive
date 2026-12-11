"""Register Environment Agency last-return roof samples to each building footprint."""
import json
import math
from urllib.parse import urlencode
from urllib.request import Request,urlopen

import numpy as np
from PIL import Image
from shapely import contains_xy, dwithin, get_coordinates, intersects_xy, points
from shapely.geometry import LineString, MultiPoint
from shapely.ops import triangulate
from lidar_steps import MAX_UNSUPPORTED_SHARE, supported_cells
from residential_roofs import HouseRoof
from wall_surfaces import BRICK_LAYERS, wall_uv

SERVICE="https://environment.data.gov.uk/spatialdata/lidar-composite-digital-surface-model-last-return-dsm-1m/wcs"
COVERAGE="9ba4d5ac-d596-445a-9056-dae3ddec0178:Lidar_Composite_Elevation_LZ_DSM_1m"


def acquire(source,bounds,width,depth):
    url=SERVICE+"?"+urlencode(dict(service="WCS",version="1.0.0",request="GetCoverage",coverage=COVERAGE,
        crs="EPSG:4326",response_crs="EPSG:4326",bbox=bounds,width=math.ceil((width+230)/2),height=math.ceil((depth+230)/2),format="GeoTIFF"))
    data=source/"roof-surface.tif";meta=source/"roof-surface.json"
    if data.exists() and meta.exists() and json.loads(meta.read_text())["url"]==url:return
    try:
        with urlopen(Request(url,headers={"User-Agent":"Borough Drive area builder"}),timeout=22) as reply:
            content=reply.read(12_000_000)
        if content[:2] not in (b"II",b"MM"):raise ValueError("service returned no surface")
        data.write_bytes(content)
        with Image.open(data) as im:
            if im.mode!="F" or 34264 not in im.tag_v2:raise ValueError("unexpected surface raster")
        meta.write_text(json.dumps(dict(url=url,source="Environment Agency LiDAR Composite DSM, Open Government Licence v3.0")))
    except (OSError,ValueError) as exc:
        data.unlink(missing_ok=True);meta.unlink(missing_ok=True)
        print("LiDAR roof surface unavailable; using building records:",exc,flush=True)


class RoofSurface:
    def __init__(self,path,origin,scale):
        self.data=None
        self.require_height=False
        self.classified_buildings=False
        meta=path.with_suffix(".json")
        if meta.is_file():
            metadata=json.loads(meta.read_text())
            self.require_height=metadata.get("classified") is False
            self.classified_buildings=(metadata.get("classified") is True
                                       and str(metadata.get("source","")).startswith("USGS 3DEP "))
        if not path.exists():return
        with Image.open(path) as im:
            m=im.tag_v2[34264]
            if m[1] or m[4] or m[0]<=0 or m[5]>=0:return
            self.data=np.asarray(im,dtype=float)
        self.x=(m[3]-origin[0])*scale[0];self.z=(m[7]-origin[1])*scale[1]
        self.dx=m[0]*scale[0];self.dz=-m[5]*scale[1]

    def samples(self,poly,datum,known_height=None,house=False,ortho=None):
        if self.data is None:return None
        # Erode the roof mask to exclude neighbouring walls, gutters and street trees.
        inside=poly.buffer(-.55 if house and max(self.dx,self.dz)<1.1 else -1.1)
        if inside.is_empty:return None
        x0,z0,x1,z1=inside.bounds
        c=max(0,math.floor((x0-self.x)/self.dx));r=max(0,math.floor((self.z-z1)/self.dz))
        cols=np.arange(c,min(self.data.shape[1],math.ceil((x1-self.x)/self.dx)))
        rows=np.arange(r,min(self.data.shape[0],math.ceil((self.z-z0)/self.dz)))
        if not rows.size or not cols.size:return None
        mask=contains_xy(inside,self.x+(cols+.5)*self.dx,self.z-(rows[:,None]+.5)*self.dz)
        rr,cc=np.nonzero(mask)
        values=self.data[rows[rr],cols[cc]]-datum
        good=np.isfinite(values)&(values>1.5)&(values<400)
        if house:
            # Keep lower garage and porch roofs. A threshold tied to the highest
            # roof used to remove precisely the samples that distinguish wings.
            ceiling=known_height+1.6 if known_height else 21.
            good &= (values>=2.1)&(values<=ceiling)
            if good.sum()<24 or good.sum()<len(values)*.26:return None
            if self.require_height and not known_height:
                if ortho is None:return None
                x=self.x+(cols[cc]+.5)*self.dx;z=self.z-(rows[rr]+.5)*self.dz
                good &= ortho.clear_roof_pixels(x,z)
                if good.sum()<24 or good.sum()<len(values)*.52:return None
                # A single clear patch beneath an overhanging crown cannot
                # establish the shape on the far side of the house.
                quadrant=(x>x.mean()).astype(int)+2*(z>z.mean()).astype(int)
                for k in range(4):
                    region=quadrant==k
                    if region.sum()>=6 and (good&region).sum()<region.sum()*.34:return None
            h=values[good]
            if known_height and abs(np.percentile(h,94)-known_height)>max(2.7,known_height*.24):return None
            if np.percentile(h,93)-np.percentile(h,7)>11:return None
            return np.column_stack((self.x+(cols[cc[good]]+.5)*self.dx,self.z-(rows[rr[good]]+.5)*self.dz,h))
        if self.require_height and known_height is None:
            if ortho is None or ortho.rgb is None:return None
            x=self.x+(cols[cc]+.5)*self.dx;z=self.z-(rows[rr]+.5)*self.dz
            good &= ortho.clear_roof_pixels(x,z)
        elif self.require_height:
            # Filter trees and ground using the independently surveyed roof height.
            good &= (values>=known_height-min(5.,known_height*.47)-.6)&(values<=known_height+1.25)
            if good.any() and abs(np.percentile(values[good],90)-known_height)>2.1:return None
        # Cells the survey never hit say nothing about the roof; trees and ground do.
        observed=np.isfinite(values)&(self.data[rows[rr],cols[cc]]>-9998)
        if good.sum()<4 or good.sum()<observed.sum()*.75 or observed.sum()<len(values)*.45:return None
        if good.sum()<len(values)*.75:
            # The relaxed count is for scattered holes, not a missing half of the building.
            hits=np.zeros(mask.shape,dtype=bool)
            hits[rr[good],cc[good]]=True
            near=supported_cells(hits,math.ceil(2.25/self.dz),math.ceil(2.25/self.dx))
            if np.count_nonzero(mask & ~near) > MAX_UNSUPPORTED_SHARE * len(values):return None
        x=self.x+(cols[cc[good]]+.5)*self.dx
        z=self.z-(rows[rr[good]]+.5)*self.dz
        return np.column_stack((x,z,values[good]))


def part_height(tags,poly,number,surface,datum,ortho,parent_top):
    """Resolve one mapped part, with all vertical dimensions on the parent's datum."""
    from roof_forms import SHAPES,documented_rise,level_based_top
    min_level=number(tags.get("building:min_level"),0)
    roof_only=tags.get("building:part")=="roof"
    minimum=tags.get("min_height") or (tags.get("roof:min_height") if roof_only else None)
    bottom=number(minimum,min_level*3.45)
    mapped=number(tags.get("height"),0)
    if mapped>bottom:return bottom,mapped,"mapped height"
    rise=documented_rise(tags,number)
    if roof_only and bottom>0 and rise>0:
        return bottom,bottom+rise,"mapped eave and roof rise"
    levels=number(tags.get("building:levels"),0)
    if surface is not None and levels>min_level and poly.area>=20:
        # Use only returns inside this part. A parent envelope or a generic floor
        # pitch cannot distinguish the sibling roof steps.
        samples=surface.samples(poly,datum,ortho=ortho)
        if samples is not None and len(samples)>=12:
            low,high,peak=np.percentile(samples[:,2],[15,85,95])
            pitched=tags.get("roof:shape") in SHAPES
            top=float(peak if pitched else high)
            wall_rise=rise or min(3.2,top*.23) if pitched else 0.
            storey=(top-wall_rise-bottom)/(levels-min_level)
            if (2.05<=storey<=(7. if levels-min_level<=1 else 5.5)
                    and (pitched or high-low<=1.7)
                    and (not parent_top or top<=parent_top+.6)):
                return bottom,top,"LiDAR inside mapped building part"
    return bottom,level_based_top(tags,number),"mapped storeys; height inferred"


def fitted_survey_roof(poly,samples,top,low,high,estimate_peak):
    """Recover coherent planes only where the measured returns support every facet."""
    if poly.area>=430 or poly.interiors or not 45<=len(samples)<=800:return None
    # The stock drape clips at the central height band. Do not let a handful
    # of ground or chimney returns determine the slope of a complete section.
    usable=samples[(samples[:,2]>=low-1.) & (samples[:,2]<=high+1.25)]
    if len(usable)<max(45,.90*len(samples)):return None
    # A clear aerial patch at one end cannot establish a ridge through the
    # other end. Check interior coverage on a metre lattice before fitting.
    interior=poly.buffer(-1.)
    if interior.is_empty:return None
    x0,y0,x1,y1=interior.bounds
    if max(x1-x0,y1-y0)>75:return None
    xs,ys=np.meshgrid(np.arange(x0+.5,x1,1.),np.arange(y0+.5,y1,1.))
    inside=contains_xy(interior,xs,ys)
    if not inside.any():return None
    probes=points(xs[inside],ys[inside])
    if np.count_nonzero(~dwithin(probes,MultiPoint(usable[:,:2]),2.75))>len(probes)*.02:return None
    model=HouseRoof(poly,usable,conservative=True)
    if not model.parts or model.error>.65:return None
    dx=samples[:,0]-model.cx;dz=samples[:,1]-model.cz
    x=dx*model.u+dz*model.v;y=-dx*model.v+dz*model.u
    pitched=0.
    for section in model.parts:
        for facet in section.facets():
            inside=intersects_xy(facet,x,y)
            if inside.sum()<6:return None
            xy=np.column_stack((x[inside],y[inside]))
            observed=samples[inside,2]
            heights=(xy @ section.planes[:,:2].T+section.planes[:,2]).min(axis=1)
            agreement=abs(heights-observed)<1.2
            if (agreement.sum()<max(6,len(xy)*.65) or
                    MultiPoint(xy[agreement]).convex_hull.area<.22*facet.area):return None
            if np.ptp(heights)>.8:pitched+=facet.area
    if pitched<poly.area*.35:return None
    model.fitted_plateaus(samples)
    ridge=model.ridge()
    if ridge is None or abs(ridge-high)>1.25:return None
    floor=min(s.height(x,y) for s in model.parts for x,y in s.polygon.exterior.coords)
    # P85 is a fallback estimate, not an observed crest. Keep the fitted
    # elevation when the high returns corroborate it. Explicit heights, known
    # municipal envelopes and accepted stepped parts retain their exact top.
    peak=top
    if estimate_peak:
        if abs(np.percentile(usable[:,2],98)-ridge)>.65 or np.count_nonzero(abs(usable[:,2]-ridge)<.4)<3:return None
        peak=ridge
    offset=peak-ridge
    # The roof skin and opaque shell cap must both use the level building
    # datum (the face writer blends to terrain below 2.82 metres).
    shell_top=floor+offset-.05
    if shell_top<2.82 or abs(offset)>1.25:return None
    for section in model.parts:section.planes[:,2]+=offset
    # Report the surfaces that will actually be emitted, including inserted
    # plateaus and any translation to a recorded peak, against the returns.
    errors=np.array([abs(model.local_height(a,b)-h) for a,b,h in zip(x,y,samples[:,2])])
    model.error=float(np.mean(errors))
    return model,shell_top,peak


class SurveyRoof:
    """A footprint-clipped, low-pass surface. Boundary vertices use in-footprint returns only."""
    def __init__(self,poly,samples,top,*,estimate_peak=False):
        self.poly=poly
        low,high=np.percentile(samples[:,2],[12,88])
        self.valid=(high-low>=1.4 and high-low<min(16,top*.48) and
                    abs(high-top)<max(3.5,top*.16) and len(samples)>=16)
        if not self.valid:return
        fitted=fitted_survey_roof(poly,samples,top,low,high,estimate_peak)
        self.fitted=None
        self.cache={}
        if fitted:
            self.fitted,self.eave,self.peak=fitted
            return
        # Aggregate on a metric lattice. Median bins reject isolated chimneys,
        # birds, and single pixels from an adjoining higher facade.
        bins={}
        pitch=2.0 if poly.area<430 else max(3.8,math.sqrt(poly.area/230))
        for x,z,h in samples:
            bins.setdefault((math.floor(x/pitch),math.floor(z/pitch)),[]).append((x,z,h))
        centers=[]
        for points in bins.values():
            if len(points)>=2 or poly.area<430:
                x,z,h=np.median(points,axis=0)
                centers.append((x,z,np.clip(h,low,high)-high+top))
        self.valid=len(centers)>=5
        if not self.valid:return
        self.cloud=np.array(centers)
        self.eave=float(top-(high-low))
        self.compact=poly.area<430
        self.range=(float(np.percentile(samples[:,2],4)-high+top)-.35,float(top))

    def height_at(self,p):
        p=tuple(p)
        if p not in self.cache:
            if self.fitted:
                m=self.fitted
                x,z=p[0]-m.cx,p[1]-m.cz
                self.cache[p]=m.local_height(x*m.u+z*m.v,-x*m.v+z*m.u)
                return self.cache[p]
            d=np.sum((self.cloud[:,:2]-p)**2,axis=1)
            k=min(3,len(d))
            near=np.argpartition(d,k-1)[:k]
            w=1/np.maximum(.035,d[near])
            height=float(np.dot(self.cloud[near,2],w)/w.sum())
            if self.compact and len(d)>=6 and d.min()>.28:
                # Continue the nearest measured plane to the eave. A weighted
                # average outside the sample hull would flatten each roof edge.
                nearby=np.argsort(d)[:7];offset=self.cloud[nearby,:2]-p
                design=np.column_stack((offset,np.ones(len(nearby))))
                weights=1/np.sqrt(.4+d[nearby])
                plane,_,rank,_=np.linalg.lstsq(design*weights[:,None],self.cloud[nearby,2]*weights,rcond=None)
                if rank==3 and np.linalg.norm(plane[:2])<1.45:
                    height=float(np.clip(plane[2],height-1.45,height+1.15))
            self.cache[p]=float(np.clip(height,*self.range))
        return self.cache[p]

    def frontage_height(self,edge):
        if self.fitted:
            m=self.fitted
            line=LineString([((x-m.cx)*m.u+(z-m.cz)*m.v,-(x-m.cx)*m.v+(z-m.cz)*m.u) for x,z in edge])
            # Each section is a minimum of planes, so its lowest wall height
            # falls at a segment endpoint, including either side of a step.
            heights=[s.height(x,y) for s in m.parts
                     for x,y in get_coordinates(line.intersection(s.polygon.buffer(1e-7)))]
            if heights:return min(heights)
        # Match the boundary vertices used to build the roof skirt below.
        a,b=edge
        n=max(1,math.ceil(math.dist(a,b)/4.5))
        heights=(self.height_at((a[0]+(b[0]-a[0])*i/n,a[1]+(b[1]-a[1])*i/n)) for i in range(n+1))
        return max(self.eave,min(heights))

    def build(self,wall,roof,group,face,wall_mode=0,roof_mode=0,*,wall_layer=None,metric_wall=False):
        if self.fitted:
            self.fitted.build(wall,roof,wall_mode,group,face,roof_mode=roof_mode,wall_layer=wall_layer,
                              shell_top=self.eave,metric_wall=metric_wall)
            return
        import shapely
        poly=self.poly
        ring_points=[p for ring in (poly.exterior,*poly.interiors) for p in ring.segmentize(4.5).coords]
        points=MultiPoint(ring_points+[tuple(row[:2]) for row in self.cloud])
        g=group("Surveyed roof planes",poly.centroid.coords[0],True)
        boundary=poly.boundary
        on_boundary={}
        skirt_edges=set()
        def boundary_point(p):
            if p not in on_boundary:
                on_boundary[p]=boundary.distance(shapely.Point(p))<=1e-7
            return on_boundary[p]

        def emit(coords):
            if len(coords)!=3:return
            a,b,c=coords
            cross=(b[0]-a[0])*(c[1]-a[1])-(c[0]-a[0])*(b[1]-a[1])
            if abs(cross)<1e-7:return
            seq=[a,c,b] if cross>0 else coords
            face(g,[(x,self.height_at((x,z)),z) for x,z in seq],seq,roof,roof_mode,[0,1,2])
            for a,b in zip(seq,seq[1:]+seq[:1]):
                # Clipping can create intermediate eave vertices. Their roof
                # heights can differ from an independent 4.5 m wall segment.
                if (boundary_point(a) and boundary_point(b)
                        and boundary_point(((a[0]+b[0])/2,(a[1]+b[1])/2))):
                    skirt_edges.add((b,a))
        for tri in triangulate(points):
            if poly.covers(tri):
                emit(list(tri.exterior.coords)[:3])
            elif poly.intersects(tri):
                cut=poly.intersection(tri)
                for piece in shapely.get_parts(cut):
                    if piece.geom_type!="Polygon" or piece.area<1e-6:continue
                    for patch in shapely.constrained_delaunay_triangles(piece).geoms:
                        emit(list(patch.exterior.coords)[:3])
        shell=group(wall_layer,poly.centroid.coords[0],True) if wall_layer else g
        lo=self.eave
        color=(255,255,255) if wall_layer in BRICK_LAYERS else wall
        for a,b in sorted(skirt_edges):
            h1,h2=self.height_at(a),self.height_at(b)
            if max(h1,h2)<=lo+.001:continue
            if min(h1,h2)<=lo:
                t=(lo-h1)/(h2-h1)
                joint=(a[0]+(b[0]-a[0])*t,a[1]+(b[1]-a[1])*t)
                if h1<=lo:a,h1=joint,lo
                else:b,h2=joint,lo
            length=math.dist(a,b)
            if length<.001:continue
            vertices=[(a[0],lo,a[1])]
            if h1>lo:vertices.append((a[0],h1,a[1]))
            if h2>lo:vertices.append((b[0],h2,b[1]))
            vertices.append((b[0],lo,b[1]))
            if metric_wall or wall_layer in BRICK_LAYERS:
                uv=wall_uv(vertices,(a,b))
            else:
                uv=[(math.dist(a,(x,z)),y) for x,y,z in vertices]
            indices=[0,1,2,0,2,3] if len(vertices)==4 else [0,1,2]
            face(shell,vertices,uv,color,0 if wall_layer else wall_mode,indices)
