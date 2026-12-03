"""Bake a common triangular ground surface from a georeferenced USGS 3DEP raster."""
import math

import numpy as np
import shapely
from PIL import Image
from shapely.geometry import Point, Polygon, box
from shapely.strtree import STRtree


# Keep measured elevations for survey registration. The exported game grid uses amplified relief.
RELIEF_SCALE = 1.10

def playable_grid(values):
    """Soften small DEM steps while preserving measured grade, edges and large landforms."""
    result=values.copy()
    if min(values.shape)<3:return result
    center=values[1:-1,1:-1]
    average=(4*center+2*(values[1:-1,:-2]+values[1:-1,2:]+values[:-2,1:-1]+values[2:,1:-1])
             +values[:-2,:-2]+values[2:,:-2]+values[:-2,2:]+values[2:,2:])/16
    result[1:-1,1:-1]=center+np.clip(average-center,-.35,.35)
    return result


def read_raster(path):
    """Read a north-up GeoTIFF with the correct pixel-centre registration."""
    with Image.open(path) as image:
        if 33922 in image.tag_v2:
            tie = image.tag_v2[33922]
            pixel = image.tag_v2[33550]
            west, north = tie[3]-tie[0]*pixel[0], tie[4]+tie[1]*pixel[1]
        else:
            matrix = image.tag_v2[34264]
            if matrix[1] or matrix[4] or matrix[0]<=0 or matrix[5]>=0:
                raise ValueError("Terrain raster must be north-up.")
            west, north = matrix[3], matrix[7]
            pixel = (matrix[0],-matrix[5])
        keys = image.tag_v2.get(34735, ())
        point_samples = any(keys[i]==1025 and keys[i+1]==0 and keys[i+3]==2
                            for i in range(4,len(keys)-3,4))
        values = np.asarray(image, dtype=float)
    values[~np.isfinite(values) | (values < -500) | (values > 9000)] = np.nan
    return values, west, north, pixel, 0 if point_samples else .5


def source_heights(path, origin, scale):
    """Open USGS elevations at native resolution for a surveyed local fit."""
    values, west, north, pixel, center = read_raster(path)
    rows, cols = values.shape

    def sample(points):
        u = (origin[0]+points[...,0]/scale[0]-west)/pixel[0]-center
        v = (north-origin[1]-points[...,1]/scale[1])/pixel[1]-center
        inside = (u>=0) & (v>=0) & (u<cols-1) & (v<rows-1)
        i = np.clip(u,0,cols-2).astype(np.intp)
        j = np.clip(v,0,rows-2).astype(np.intp)
        a, b = u-i, v-j
        top = values[j,i]*(1-a) + values[j,i+1]*a
        bottom = values[j+1,i]*(1-a) + values[j+1,i+1]*a
        return np.where(inside, top*(1-b)+bottom*b, np.nan)

    return sample


class Ground:
    step = 20
    relief_scale = RELIEF_SCALE
    local = None

    def __init__(self, path, origin, scale, view, step=20):
        self.step=step
        self._play_values=None
        raster, west, north, pixel, center = read_raster(path)
        # WCS reprojection may pad the outer download margin with nodata.
        # Reject gaps in the sampled mesh, including its filter neighbourhood.
        rows, cols = raster.shape
        x0,z0,x1,z1 = view.bounds
        # Check the requested geography before permitting edge interpolation.
        if (origin[0]+x0/scale[0] < west-pixel[0] or
            origin[0]+x1/scale[0] > west+(cols+1)*pixel[0] or
            origin[1]+z1/scale[1] > north+pixel[1] or
            origin[1]+z0/scale[1] < north-(rows+1)*pixel[1]):
            raise ValueError("The terrain raster does not cover the requested map coordinates.")
        xs = np.arange(math.floor(x0/self.step), math.ceil(x1/self.step)+1)*self.step
        zs = np.arange(math.floor(z0/self.step), math.ceil(z1/self.step)+1)*self.step
        self.x, self.z = int(xs[0]), int(zs[0])
        u = np.clip((origin[0]+xs/scale[0]-west)/pixel[0]-center, 0, cols-1.00001)
        v = np.clip((north-origin[1]-zs/scale[1])/pixel[1]-center, 0, rows-1.00001)
        i,j = u.astype(int),v.astype(int)
        def row(k):
            return raster[k[:,None],i]*(1-u+i) + raster[k[:,None],i+1]*(u-i)
        self.values = row(j)*(1-v+j)[:,None] + row(j+1)*(v-j)[:,None]
        if not np.isfinite(self.values).all():
            raise ValueError("Terrain coverage is incomplete inside this district. Move the center or reduce its size.")
        self.datum = math.floor(self.values.min())
        self.values = np.round(self.values-self.datum, 4)
        tiles = []
        for z in zs[:-1]:
            for x in xs[:-1]:
                s=self.step
                tiles.extend((Polygon([(x,z),(x+s,z),(x+s,z+s)]),
                              Polygon([(x,z),(x+s,z+s),(x,z+s)])))
        self.tiles = np.asarray(tiles,dtype=object)
        self.tree = STRtree(self.tiles)

    def support_bridge(self, line, width):
        a,b = np.asarray(line.coords[0]),np.asarray(line.coords[-1])
        if np.linalg.norm(b-a)<1: return
        direction=(b-a)/np.linalg.norm(b-a)
        a=a-direction*9; b=b+direction*9
        self._play_values=None
        h0,h1=self.measured_height(*a),self.measured_height(*b)
        bounds=line.buffer(width/2+self.step).bounds
        rows,cols=self.values.shape
        for j in range(max(0,math.floor((bounds[1]-self.z)/self.step)),min(rows,math.ceil((bounds[3]-self.z)/self.step)+1)):
            for i in range(max(0,math.floor((bounds[0]-self.x)/self.step)),min(cols,math.ceil((bounds[2]-self.x)/self.step)+1)):
                p=np.array([self.x+i*self.step,self.z+j*self.step])
                blend=np.clip(1-max(0,line.distance(Point(p))-width/2)/self.step,0,1)
                t=np.clip(np.dot(p-a,b-a)/np.dot(b-a,b-a),0,1)
                deck=h0+(h1-h0)*t
                self.values[j,i]+=blend*max(0,deck-self.values[j,i])

    def height(self,x,z):
        if self._play_values is None:self._play_values=playable_grid(self.values)*self.relief_scale
        local = self.local
        if local is not None and local.x < x < local.right and local.z < z < local.top:
            return local._sample(local.values,x,z)
        return self._sample(self._play_values,x,z)

    def heights(self, coordinates):
        """Sample the same two terrain triangles for a batch of finite X/Z pairs."""
        if self._play_values is None:
            self.height(self.x, self.z)
        result = self._heights(self._play_values, coordinates)
        local = self.local
        if local is not None:
            x, z = coordinates.T
            mask = (x>local.x) & (x<local.right) & (z>local.z) & (z<local.top)
            if mask.any():
                result[mask] = local._heights(local.values, coordinates[mask])
        return result

    def _heights(self, values, coordinates):
        rows, cols = values.shape
        gx = np.clip((coordinates[:,0]-self.x)/self.step, 0, cols-1.000001)
        gz = np.clip((coordinates[:,1]-self.z)/self.step, 0, rows-1.000001)
        i, j = gx.astype(np.intp), gz.astype(np.intp)
        u, w = gx-i, gz-j
        a, b, c, d = values[j,i], values[j,i+1], values[j+1,i], values[j+1,i+1]
        return np.where(u>=w, a+u*(b-a)+w*(d-b), a+w*(c-a)+u*(d-c))

    def refine(self, x, z, values):
        """Replace whole terrain cells with aligned metre triangles."""
        local = Ground.__new__(Ground)
        local.x, local.z, local.step, local.values = x, z, 1, values
        rows, cols = values.shape
        local.right, local.top = x+cols-1, z+rows-1
        points = np.array(((0,0),(1,0),(1,1),(0,1)))
        xx, zz = np.meshgrid(np.arange(x,local.right), np.arange(z,local.top))
        origins = np.c_[xx.ravel(), zz.ravel()]
        corners = points + origins[:,None,:]
        fine = shapely.polygons(corners[:,((0,1,2),(0,2,3)),:].reshape(-1,3,2))
        # Keep the original tree and query order for every other part of the map.
        local.tree = STRtree(fine)
        local.replaces = np.zeros(len(self.tiles),dtype=bool)
        local.footprint = box(x,z,local.right,local.top)
        ids = self.tree.query(local.footprint,predicate="covers")
        local.replaces[ids] = True
        self.local = local

    def measured_height(self,x,z):
        return self._sample(self.values,x,z)

    def _sample(self,v,x,z):
        gx=max(0,min((x-self.x)/self.step,v.shape[1]-1.000001))
        gz=max(0,min((z-self.z)/self.step,v.shape[0]-1.000001))
        i,j=int(gx),int(gz); u,w=gx-i,gz-j
        a,b,c,d=v[j,i],v[j,i+1],v[j+1,i],v[j+1,i+1]
        return a+u*(b-a)+w*(d-b) if u>=w else a+w*(c-a)+u*(d-c)

    def patches(self, poly):
        ids=self.tree.query(poly,predicate="intersects")
        tiles=self.tiles[ids]
        local=self.local
        if local is not None:
            replaced=local.replaces[ids]
            if replaced.any():
                near=local.tree.query(poly,predicate="intersects")
                tiles=np.concatenate((tiles[~replaced],local.tree.geometries[near]))
        if (len(tiles)<256 or shapely.get_num_coordinates(poly)<256 or shapely.get_coordinate_dimension(poly)!=2 or
                shapely.get_precision(poly) or not poly.is_valid):
            return shapely.intersection(tiles,poly)

        # A complex surface can contain thousands of whole terrain triangles.
        # Leave every boundary contact on the original overlay, including holes.
        shapely.prepare(poly)
        interior=shapely.contains_properly(poly,tiles)
        if not interior.any():
            return shapely.intersection(tiles,poly)
        edge=~interior
        left,bottom,right,top=poly.bounds
        step=self.step
        envelope=box(left-step,bottom-step,right+step,top+step)
        result=np.empty(len(tiles),dtype=object)
        result[edge]=shapely.intersection(tiles[edge],poly)
        # Overlay against a simple enclosing box to retain the intersection's
        # ring order for triangulation, without processing the full surface.
        result[interior]=shapely.intersection(tiles[interior],envelope)
        return result

    def check_control(self,path,origin,scale,extent):
        if not path.is_file():return
        with np.load(path,allow_pickle=False) as samples:
            obs=samples["points"];source=str(samples["source"])
        x=(obs[:,0]-origin[0])*scale[0];z=(obs[:,1]-origin[1])*scale[1]
        w,s,e,n=extent.bounds
        inside=(x>=w)&(x<=e)&(z>=s)&(z<=n)&np.isfinite(obs[:,2])
        errors=np.array([self.measured_height(a,b)+self.datum-h for a,b,h in zip(x[inside],z[inside],obs[inside,2])])
        if not len(errors):return
        return dict(source=source,classification=2,points=int(errors.size),gridMetres=self.step,
                    medianBiasMetres=round(float(np.median(errors)),3),
                    medianAbsoluteErrorMetres=round(float(np.median(abs(errors))),3),
                    p95AbsoluteErrorMetres=round(float(np.percentile(abs(errors),95)),3))

    def export(self):
        if self._play_values is None:self.height(self.x,self.z)
        result = dict(x=self.x,z=self.z,step=self.step,cols=self.values.shape[1],
                    rows=self.values.shape[0],datum=self.datum,reliefScale=self.relief_scale,measuredValues=self.values.round(4).ravel().tolist(),values=self._play_values.round(4).ravel().tolist())
        if self.local is not None:
            local = self.local
            result["local"] = dict(x=local.x,z=local.z,step=local.step,cols=local.values.shape[1],
                                   rows=local.values.shape[0],values=local.values.round(6).ravel().tolist())
        return result
