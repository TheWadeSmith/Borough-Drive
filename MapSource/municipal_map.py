"""Build offline, metre-scale municipal mesh pages from OpenMapTiles and measured elevations."""
import gzip
import io
import json
import math
import struct
import time
from types import SimpleNamespace
from modern_city import place as modern_city_sites
from street_markings import dividers
from urllib.parse import urlencode

import mapbox_earcut
import mapbox_vector_tile
import numpy as np
import shapely
from PIL import Image, ImageDraw
from google.protobuf.message import DecodeError
from shapely.geometry import Point, Polygon, box, mapping, shape

from area_downloads import ServiceError, TERRAIN_ATTRIBUTION, cache_entry, cached, fetch, save_cache, tiled_terrain
from area_progress import activity, stage

TILES = "https://tiles.openfreemap.org/planet"
ZOOM = 14
WORLD = 2**ZOOM
# The mesh and street records in one page are loaded together by TownPages.
GROUND, GRASS, WATER, WALL, ROOF, ROAD, PAVING, WOODY, PALE_PAINT, YELLOW_PAINT = range(10)
DRIVE = {"motorway":12, "trunk":10, "primary":8, "secondary":7, "tertiary":6,
         "minor":6, "service":4, "residential":6, "unclassified":6, "living_street":5}


def download(url, limit):
    key = cache_entry(url)
    saved = cached(key, 7)
    if saved:
        return saved[0]
    raw = fetch(url, limit, 35, activity)
    save_cache(key, raw, {"url":url})
    return raw


def municipal_data(url, byte_limit, decode):
    """Keep only decoded sources. Recover temporary service failures from a valid older response."""
    key = cache_entry(url)
    fresh = cached(key, 7)
    stale = fresh or cached(key, 45)
    older = None
    if stale:
        try:
            older = decode(stale[0])
        except (ValueError, TypeError, OSError, DecodeError):
            pass
        if older is not None and fresh:
            return older
    for attempt in range(3):
        try:
            raw = fetch(url, byte_limit, 35, activity)
            result = decode(raw)
            save_cache(key, raw, {"url": url})
            return result
        except (ValueError, TypeError, OSError, DecodeError, ServiceError) as error:
            retryable = not isinstance(error, ServiceError) or error.status in (None, 408, 429, 500, 502, 503, 504)
            if older is not None:
                activity("Reusing a previously downloaded municipal source after " + str(error))
                return older
            if not retryable or attempt == 2:
                raise ServiceError("Could not read a municipal source: " + str(error)) from error
            time.sleep(1.5 * (attempt + 1))


def json_shape(raw, expected):
    payload = json.loads(raw)
    if not isinstance(payload, expected):
        raise ValueError("Unexpected municipal source response")
    return payload


def boundary(config):
    lon, lat = config["longitude"], config["latitude"]
    point = Point(lon, lat)
    requested = (config.get("municipality") or "").strip()
    kinds = {"city", "town", "village", "municipality", "borough"}
    if requested:
        kinds.add("administrative")

    def matching(item, name):
        if (not isinstance(item, dict) or item.get("addresstype") not in kinds or
                not item.get("name") or "osm_id" not in item or
                (name and item["name"].casefold() != name.casefold())):
            return None
        try:
            geom = shapely.make_valid(shape(item["geojson"]))
            polygons = list(parts(geom, "Polygon"))
            geom = shapely.union_all(polygons)
            return geom if not geom.is_empty and geom.covers(point) else None
        except (ValueError, TypeError, KeyError, shapely.errors.GEOSException):
            return None

    url = "https://nominatim.openstreetmap.org/reverse?" + urlencode(dict(
        format="jsonv2", lon=lon, lat=lat, zoom=10, polygon_geojson=1, polygon_threshold=.00002))
    reverse = None
    try:
        reverse = municipal_data(url, 16 << 20, lambda raw: json_shape(raw, dict))
    except ServiceError:
        if not requested:
            raise
    geom = matching(reverse, requested)
    if geom is not None:
        return reverse["name"], geom, url, reverse["osm_id"]

    if not requested and reverse:
        address = reverse.get("address", {})
        requested = next((address[key] for key in ("city", "town", "village", "municipality") if address.get(key)), "")
    if requested:
        time.sleep(1.1)
        region = config["region"].strip()
        query = region if region.split(",")[0].strip().casefold() == requested.casefold() else requested + ", " + region
        lookup = "https://nominatim.openstreetmap.org/search?" + urlencode(dict(
            format="jsonv2", q=query, limit=8, polygon_geojson=1, polygon_threshold=.00002, dedupe=0))
        matches = municipal_data(lookup, 16 << 20, lambda raw: json_shape(raw, list))
        for item in matches:
            geom = matching(item, requested)
            if geom is not None:
                return item["name"], geom, lookup, item["osm_id"]
        raise ValueError("Could not verify the mapped boundary for " + requested + ". Choose its municipal search result.")

    raise ValueError("No mapped town or city boundary contains this location. Choose a municipal place or a district size.")


def vector_tile(raw):
    data = gzip.decompress(raw) if raw[:2] == b"\x1f\x8b" else raw
    return mapbox_vector_tile.decode(data, default_options={"y_coord_down": True}) if data else {}


def apply_user_boundary(source, config, outline):
    if outline is None:
        return source
    name, official, url, relation = source
    lon, lat = config["longitude"], config["latitude"]
    scale = 111320*math.cos(math.radians(lat))
    edited = shapely.transform(outline, lambda xy: xy / [scale,111070] + [lon,lat])
    if not box(*official.bounds).buffer(.000001).covers(edited):
        raise ValueError("Keep edited points within the displayed municipal extent.")
    center = Point(lon,lat)
    selected = []
    for polygon in parts(official,"Polygon"):
        if polygon.covers(center):
            holes = shapely.union_all([Polygon(ring) for ring in polygon.interiors])
            selected.append(edited.difference(holes))
        else:
            selected.append(polygon)
    return name, shapely.union_all(selected), url, relation


def parts(geom, kind):
    if geom.is_empty:
        return
    if geom.geom_type == kind:
        yield geom
    else:
        for g in getattr(geom, "geoms", ()):
            yield from parts(g, kind)


def tile_xy(lon, lat):
    return ((lon+180)/360*WORLD, (1-math.asinh(math.tan(math.radians(lat)))/math.pi)*WORLD/2)


def lonlat(x, y):
    return x/WORLD*360-180, np.degrees(np.arctan(np.sinh(math.pi*(1-2*y/WORLD))))


def sample(grid, x, z):
    step=grid["step"]; values=grid["array"]
    u=np.clip((x-grid["x"])/step,0,values.shape[1]-1.000001)
    v=np.clip((z-grid["z"])/step,0,values.shape[0]-1.000001)
    i,j=u.astype(int),v.astype(int);u,v=u-i,v-j
    a,b,c,d=values[j,i],values[j,i+1],values[j+1,i],values[j+1,i+1]
    return np.where(u>=v,a+u*(b-a)+v*(d-b),a+v*(c-a)+u*(d-c))


class Mesh:
    def __init__(self):
        self.positions=[];self.indices=[];self.count=0

    def add(self, xyz, idx):
        self.positions.append(np.asarray(xyz,dtype="<f4"));self.indices.append(np.asarray(idx,dtype="<u4")+self.count)
        self.count+=len(xyz)

    def surface(self, poly, height, offset=0):
        rings=[np.asarray(r.coords[:-1]) for r in [poly.exterior,*poly.interiors]]
        xy=np.concatenate(rings);idx=mapbox_earcut.triangulate_float64(xy,np.cumsum([len(r) for r in rings],dtype=np.uint32))
        if not len(idx):return
        self.add(np.column_stack((xy[:,0],height(xy[:,0],xy[:,1])+offset,xy[:,1])),idx.reshape(-1,3)[:,::-1].ravel())

    def walls(self,poly,height,roof):
        for ring in [poly.exterior,*poly.interiors]:
            xy=np.asarray(ring.coords);x,z=xy.T
            lo=np.column_stack((x,height(x,z)-.15,z));hi=lo.copy();hi[:,1]=roof
            both=np.empty((len(x)*2,3));both[::2],both[1::2]=lo,hi
            a=np.arange(len(x)-1)[:,None]*2
            # Emit both windings for clipped rings and interior courtyards.
            self.add(both,(a+np.array([0,1,2,2,1,3,2,1,0,3,1,2])).ravel())

    def write(self,f):
        f.write(struct.pack("<ii",self.count,sum(i.size for i in self.indices)))
        if self.positions:
            f.write(np.concatenate(self.positions).tobytes());f.write(np.concatenate(self.indices).astype("<u4").tobytes())


def town_cover(bounds, lon, lat, sx, sz):
    from aerial_cover import Cover, SERVICE, validate_image
    from area_downloads import ServiceError
    west,south,east,north=bounds
    if not (-170<lon<-52 and 18<lat<72):return None,None
    spacing=max(1.4,(east-west)/1800,(north-south)/1800)
    width,height=max(2,round((east-west)/spacing)),max(2,round((north-south)/spacing))
    params=urlencode(dict(bbox=",".join(map(str,(lon+west/sx,lat+south/sz,lon+east/sx,lat+north/sz))),
        bboxSR=4326,imageSR=4326,size=f"{width},{height}",format="tiff",pixelType="U8",bandIds="0,1,2,3",
        interpolation="RSP_BilinearInterpolation",adjustAspectRatio="false",f="image"))
    for service in ["https://imagery.geoplatform.gov/iipp/rest/services/NAIP/NAIP2023_CONUS/ImageServer/exportImage",SERVICE]:
        source=service+"?"+params
        try:
            raw=download(source,16<<20)
            with Image.open(io.BytesIO(raw)) as im:
                validate_image(im)
            return Cover(io.BytesIO(raw),(lon,lat),(sx,sz)),source
        except (ServiceError,OSError,ValueError,KeyError) as exc:
            activity("Municipal aerial coverage unavailable from this source: "+str(exc))
    return None,None


def trace_town_grass(reference):
    import cv2
    if reference.rgb is None:return Polygon()
    # Trace a local majority of green samples so isolated leaves and shadows do not become square lawns.
    scale=min(reference.dx,reference.dz)
    smooth=cv2.GaussianBlur(reference.green.astype(np.float32),(0,0),max(.6,2.2/reference.dx),
                            sigmaY=max(.6,2.2/reference.dz),borderType=cv2.BORDER_REPLICATE)
    # Interpolate across sample centres before tracing the 50-percent boundary.
    detail=cv2.resize(smooth,None,fx=2,fy=2,interpolation=cv2.INTER_LINEAR)
    contours,tree=cv2.findContours((detail>=.5).astype(np.uint8),cv2.RETR_CCOMP,cv2.CHAIN_APPROX_SIMPLE)
    if tree is None:return Polygon()
    rows,cols=detail.shape
    def ring(contour):
        xy=cv2.approxPolyDP(contour,max(.7,1.25/scale),True).reshape(-1,2).astype(float)
        if len(xy)<3:return []
        # Outer sample centres at the page edge represent the full half-cell.
        xy+=.5
        xy[:,0]=np.where(xy[:,0]==.5,0,np.where(xy[:,0]==cols-.5,cols,xy[:,0]))
        xy[:,1]=np.where(xy[:,1]==.5,0,np.where(xy[:,1]==rows-.5,rows,xy[:,1]))
        return np.column_stack((reference.x+xy[:,0]*reference.dx/2,reference.z-xy[:,1]*reference.dz/2))
    patches=[]
    for i,(_,_,child,parent) in enumerate(tree[0]):
        if parent>=0:continue
        outline=ring(contours[i])
        if len(outline)<3:continue
        holes=[]
        while child>=0:
            hole=ring(contours[child])
            if len(hole)>=3:holes.append(hole)
            child=tree[0,child,0]
        patch=Polygon(outline,holes)
        patches.extend(parts(patch if patch.is_valid else shapely.make_valid(patch),"Polygon"))
    return shapely.union_all(patches,grid_size=.025) if patches else Polygon()


def build(c, streets, output, directory, source_boundary, discovered=None):
    name,geo,url,osm_id=source_boundary
    stage(65,"Rendering the full municipality of "+name)
    directory.mkdir(exist_ok=True)
    lon,lat=c["longitude"],c["latitude"];sx=111320*math.cos(math.radians(lat));sz=111070
    def local(xy):return (xy-np.array([lon,lat]))*np.array([sx,sz])
    perimeter=shapely.make_valid(shapely.transform(geo,local))
    west,south,east,north=perimeter.bounds
    hx=math.ceil(max(-west,east,c["width"]/2+80));hz=math.ceil(max(-south,north,c["depth"]/2+80))
    core=box(-c["width"]/2-67,-c["depth"]/2-63,c["width"]/2+67,c["depth"]/2+63)
    outer=perimeter.difference(core)
    from real_landmarks import LandmarkDistrict, append_municipal_exteriors, district_mesh_budget
    landmarks=LandmarkDistrict((lon,lat),(sx,sz),perimeter,perimeter,discovered)
    local_grid=streets["ground"].copy();local_grid["array"]=np.asarray(local_grid["values"]).reshape(local_grid["rows"],local_grid["cols"])
    step=max(40,math.ceil(max(east-west,north-south)/768/10)*10)
    x0=math.floor(west/step)*step;z0=math.floor(south/step)*step
    cols=math.ceil((east-x0)/step)+1;rows=math.ceil((north-z0)/step)+1
    bounds=",".join(map(str,[lon+(x0-step/2)/sx,lat+(z0-step/2)/sz,lon+(x0+(cols-.5)*step)/sx,lat+(z0+(rows-.5)*step)/sz]))
    # Reuse the terrain service's tiled source, sampling a bounded city-wide grid.
    raw,dem=tiled_terrain(bounds,cols,rows,activity,spacing=step)
    from elevation import playable_grid
    with Image.open(io.BytesIO(raw)) as im: measured=np.asarray(im)[::-1].astype(float)-local_grid["datum"]
    heights=playable_grid(measured)*local_grid.get("reliefScale",1)
    reg=dict(x=x0,z=z0,step=step,cols=cols,rows=rows,datum=local_grid["datum"],values=np.round(heights,2).ravel().tolist())
    regional={**reg,"array":heights}
    def height(x,z):
        d=np.maximum.reduce([local_grid["x"]-x,x-(local_grid["x"]+(local_grid["cols"]-1)*local_grid["step"]),
                             local_grid["z"]-z,z-(local_grid["z"]+(local_grid["rows"]-1)*local_grid["step"])])
        t=np.clip(d/60,0,1)
        return sample(local_grid,x,z)*(1-t)+sample(regional,x,z)*t

    def tile_index(raw):
        catalog = json_shape(raw, dict)
        tiles = catalog.get("tiles")
        if not isinstance(tiles, list) or not tiles or not isinstance(tiles[0], str):
            raise ValueError("Municipal tile catalog is missing its URL")
        return catalog
    meta=municipal_data(TILES,2<<20,tile_index);template=meta["tiles"][0]
    if not template.startswith("https://tiles.openfreemap.org/"):raise ValueError("Unexpected municipal tile source")
    w,s,e,n=geo.bounds;minx,miny=tile_xy(w,n);maxx,maxy=tile_xy(e,s)
    pages=[]
    for ty in range(math.floor(miny),math.floor(maxy)+1):
        for tx in range(math.floor(minx),math.floor(maxx)+1):
            left,top=lonlat(tx,ty);right,bottom=lonlat(tx+1,ty+1)
            rect=box((left-lon)*sx,(bottom-lat)*sz,(right-lon)*sx,(top-lat)*sz)
            mask=outer.intersection(rect)
            if mask.area>1:
                pages.append((tx,ty,mask))
                if len(pages)>16384:
                    raise ValueError("This municipality needs too many sections. Edit the outline or choose a smaller area.")
    size=(max(8,round(2304*hx/max(hx,hz))),max(8,round(2304*hz/max(hx,hz))))
    atlas=Image.new("RGB",size,"#172b31");draw=ImageDraw.Draw(atlas)
    def pixel(x,z):return ((x/hx+1)*size[0]*.5,(1-z/hz)*size[1]*.5)
    def draw_poly(poly,color):
        draw.polygon([pixel(x,z) for x,z in poly.exterior.coords],fill=color)
        for ring in poly.interiors:draw.polygon([pixel(x,z) for x,z in ring.coords],fill="#172b31")
    for p in parts(perimeter,"Polygon"):draw_poly(p,"#525c55")
    reference_urls=[]
    index=[]
    from map_icons import tile_category
    municipal_places={}
    municipal_candidates={}
    trace_grass_area=trace_path_area=0.0
    for idx,(tx,ty,mask) in enumerate(pages):
        stage(65+int(29*idx/max(1,len(pages))),f"{name} \u00b7 rendering section {idx+1} of {len(pages)}")
        try:
            tile=municipal_data(template.format(z=ZOOM,x=tx,y=ty),12<<20,vector_tile)
        except ServiceError as error:
            raise ValueError(f"{name} section {idx+1} of {len(pages)} could not be downloaded. Retry Whole City to reuse the completed downloads. {error}") from error
        groups=[Mesh() for _ in range(10)];roads=[]
        paint_roads=[];road_ends={};nominal_walks=[];roadside_walks=[];walk_axes=[]
        shells=[];architecture={};road_query=[];road_surfaces=[];protected=[];land_use=[]

        mapped_grass=[];mapped_paving=[];walk_corridors=[];hard_land=[];woody_cover=[]

        def features(layer,with_id=False):
            layer=tile.get(layer,{})
            for f in layer.get("features",()):
                def coords(xy):
                    a,b=lonlat(tx+xy[:,0]/layer["extent"],ty+xy[:,1]/layer["extent"])
                    return local(np.column_stack((a,b)))
                g=shapely.transform(shape(f["geometry"]),coords)
                if not g.is_valid:g=shapely.make_valid(g)
                if g.intersects(mask):
                    clipped=g.intersection(mask)
                    if with_id:yield f["properties"],clipped,f.get("id")
                    else:yield f["properties"],clipped
        # The outer pages come from OpenMapTiles. A vector feature ID is not an OSM way ID.
        for layer in ("poi","transportation_name"):
            for props,shape_part,feature_id in features(layer,with_id=True):
                kind={props.get("class"),props.get("subclass")}
                interest=kind & {"attraction","monument","memorial","museum","theatre","artwork",
                                 "castle","ruins","place_of_worship","town_hall","tower","viewpoint"}
                named_bridge=layer=="transportation_name" and props.get("brunnel")=="bridge"
                title=props.get("name")
                icon=tile_category(props) if layer=="poi" else ""
                if not (icon or (title and (interest or named_bridge))):continue
                center=shape_part.representative_point()
                token=str(feature_id) if feature_id else f"{center.x:.0f},{center.y:.0f}"
                identity=f"OpenMapTiles/{layer}/{token}/{title}"
                if icon:
                    municipal_places.setdefault(identity,dict(osm=identity,name=title or "",icon=icon,x=round(center.x,2),z=round(center.y,2)))
                if not title or not (interest or named_bridge):continue
                municipal_candidates.setdefault(identity,dict(osm="",sourceId=identity,name=title,
                    status="needs model or visual verification",x=round(center.x,2),z=round(center.y,2)))
        # Subdivide terrain and wide surface polygons at grid triangles so roads follow grade.
        l,b,r,t=mask.bounds
        grids=[]
        for zz in range(z0+math.floor((b-z0)/step)*step,math.ceil(t),step):
            for xx in range(x0+math.floor((l-x0)/step)*step,math.ceil(r),step):
                grids.extend([Polygon([(xx,zz),(xx+step,zz),(xx+step,zz+step)]),Polygon([(xx,zz),(xx+step,zz+step),(xx,zz+step)])])
        tree=shapely.STRtree(grids)
        def graded(kind,g,offset,surface_height=height):
            ids=tree.query(g,predicate="intersects")
            for cut in shapely.intersection(g,tree.geometries[ids]):
                for p in parts(cut,"Polygon"):
                    if p.area>.002:groups[kind].surface(p,surface_height,offset)
        water=[g for _,g in features("water") if g.area>0]
        land=mask.difference(shapely.union_all(water)) if water else mask
        graded(GROUND,land,0)
        for props,g in features("landuse"):
            usage=props.get("class")
            if usage in ("parking","railway"):hard_land.append(g)
            if usage in ("forest","scrub","shrubbery"):woody_cover.append(g)
            if usage in ("grass","meadow") or props.get("surface")=="grass":mapped_grass.append(g)
            if usage:land_use.append((0,{"landuse":usage},g))
        for props,g in features("park"):protected.append(g)
        for props,g in features("landcover"):
            protected.append(g)
            if props.get("class") in ("wood","forest","scrub") or props.get("subclass") in ("wood","forest","scrub","shrubbery"):
                woody_cover.append(g)
            if props.get("class")=="grass" or props.get("subclass") in ("grass","grassland","meadow"):
                mapped_grass.append(g)
        for props,g in features("water"):
            protected.append(g)
            is_sea=props.get("class") in ("ocean","sea")
            def water_y(x,z):
                return np.full_like(x,-local_grid["datum"]*local_grid.get("reliefScale",1)) if is_sea else height(x,z)-.14
            graded(WATER,g,0,water_y)
            shore=g.boundary.difference(mask.boundary.buffer(.02))
            bank=g.intersection(shore.buffer(3))
            def shelf(x,z):
                depth=np.minimum(1,shapely.distance(shapely.points(x,z),shore)/3)
                return (height(x,z)-.025)*(1-depth)+(water_y(x,z)-1.05)*depth
            if not bank.is_empty:graded(GROUND,bank,0,shelf)
            graded(GROUND,g.difference(bank),-1.05,water_y)
            for p in parts(g,"Polygon"):draw_poly(p,"#51818a")
        labels=[(p.get("name",""),g) for p,g in features("transportation_name") if p.get("name") and g.geom_type in ("LineString","MultiLineString")]
        names=shapely.STRtree([g for _,g in labels])
        for props,g in features("transportation"):
            kind=props.get("class")
            if props.get("brunnel")=="tunnel":continue
            if kind not in DRIVE:
                if (props.get("brunnel")!="bridge" and props.get("subclass",kind) in ("footway","pedestrian","sidewalk")
                    and props.get("surface") not in ("unpaved","grass","dirt","ground","earth","sand","gravel","fine_gravel","compacted","woodchips")):
                    mapped_paving.extend(parts(g,"Polygon"))
                    for line in parts(g,"LineString"):
                        walk_corridors.append(line.buffer(2.2,cap_style=2))
                        # Unknown footways through open land need photographic or mapped
                        # paving evidence. Accept the unmeasured roadside part as a sidewalk.
                        marked=props.get("subclass",kind) in ("sidewalk","pedestrian") or props.get("surface") in ("paved","asphalt","concrete","paving_stones","cobblestone","sett","brick")
                        (nominal_walks if marked else roadside_walks).append(line.buffer(.825,cap_style=2))
                        walk_axes.append(line)
                else:
                    protected.append(g.buffer(3))
                continue
            for line in parts(g,"LineString"):
                if line.length<1:continue
                width=DRIVE[kind];roadname=props.get("name","")
                if labels and not roadname:
                    mid=line.interpolate(.5,normalized=True);near=names.query(mid.buffer(3))
                    if len(near):
                        match=max(near,key=lambda j:line.intersection(labels[j][1].buffer(2)).length)
                        if line.intersection(labels[match][1].buffer(2)).length>=min(6,line.length*.65):roadname=labels[match][0]
                surface=line.buffer(width/2,quad_segs=2).intersection(mask)
                road_surfaces.append(surface)
                for end in (line.coords[0],line.coords[-1]):
                    point=tuple(round(v,1) for v in end)
                    road_ends[point]=road_ends.get(point,0)+1
                raw_lanes=str(props.get("lanes",""))
                # OpenMapTiles omits lane counts on many minor roads. Reserve a two-lane
                # divider for broad arterial roads, and leave ambiguous streets unpainted.
                lanes=int(raw_lanes) if raw_lanes.isdigit() else 2 if kind in ("primary","secondary") and width>=7 else 0
                one=props.get("oneway")
                tags={**props,"oneway":"yes" if one in (True,1,"1","yes") else "-1" if one in (-1,"-1") else "no"}
                if not raw_lanes.isdigit() and (tags["oneway"]!="no" or props.get("ramp") or props.get("brunnel")):lanes=0
                if lanes>=2:paint_roads.append((line,width,lanes,tags,surface))
                key=f"{tx}/{ty}/{len(roads)}"
                road_query.append((key,{"highway":"residential" if kind=="minor" else kind},line,width,0))
                graded(ROAD,surface,.105)
                xy=list(line.coords);roads.append((roadname or "Unnamed road",width,xy))
                draw.line([pixel(x,z) for x,z in xy],fill="#d2cbb9",width=max(1,round(width*size[0]/(2*hx))))
        junctions=shapely.union_all([Point(xz).buffer(8.8,quad_segs=4) for xz,count in road_ends.items() if count>=3])
        left_hand=streets.get("drivingSide")=="left"
        lines=[rec[2] for rec in road_query]
        road_index=shapely.STRtree(lines)
        for line,width,lanes,tags,surface in paint_roads:
            # Tiles can keep an arterial continuous at a side-street junction.
            # Leave shared endpoints of a continuous, two-segment road painted.
            cuts=[junctions]
            for other_idx in road_index.query(line,predicate="intersects"):
                other=lines[other_idx]
                if other is line:continue
                for hit in parts(line.intersection(other),"Point"):
                    d1=line.project(hit);d2=other.project(hit)
                    if min(d1,line.length-d1)>.25 or min(d2,other.length-d2)>.25:
                        cuts.append(hit.buffer(8.8,quad_segs=4))
            for marks,dashed in dividers(line,width,lanes,tags,left_hand,shapely.union_all(cuts),surface):
                graded(PALE_PAINT if dashed or left_hand else YELLOW_PAINT,marks,.124)
        for props,g in features("building"):
            for poly in parts(g,"Polygon"):
                if poly.area<2 or landmarks.owns(poly):continue
                point=poly.representative_point();roof=float(height(np.array(point.x),np.array(point.y)))+max(2,float(props.get("render_height") or 5))
                key=len(shells);shells.append((key,props,poly))
                architecture[key]={"heightMetres":max(2,float(props.get("render_height") or 5))}
                groups[WALL].walls(poly,height,roof);groups[ROOF].surface(poly,lambda x,z:np.full_like(x,roof))
                draw_poly(poly,"#405052")
        # A photograph supplies boundaries only. Render traced ground with the same materials as mapped land.
        def area_union(geometries):
            polygons=[p for geom in geometries for p in parts(geom,"Polygon")]
            return shapely.union_all(polygons,grid_size=.025) if polygons else Polygon()
        def clip_area(geom,boundary):
            return area_union([shapely.intersection(geom,boundary,grid_size=.025)])
        def exclude_area(geom,obstacles):
            return area_union([shapely.difference(geom,obstacles,grid_size=.025)])
        hard=area_union([landmarks.mask.intersection(mask),*road_surfaces,*hard_land,*[p for _,_,p in shells]])
        available=exclude_area(area_union([land]),hard)
        road_area=area_union(road_surfaces)
        roadside=clip_area(area_union(roadside_walks),road_area.buffer(4.5)) if roadside_walks else Polygon()
        paths=clip_area(area_union([*mapped_paving,*nominal_walks,roadside]),available)
        reference,reference_url=town_cover(mask.bounds,lon,lat,sx,sz)
        if reference is not None:
            reference_urls.append(reference_url)
            corridor=clip_area(area_union(walk_corridors),available)
            traced_paths=area_union([reference.path_surface(corridor)])
            paths=area_union([paths,traced_paths])
            trace_path_area+=traced_paths.area
        plantable=exclude_area(available,paths)
        grass=clip_area(area_union(mapped_grass),plantable)
        if reference is not None:
            traced_grass=clip_area(trace_town_grass(reference),exclude_area(plantable,area_union(woody_cover)))
            trace_grass_area+=traced_grass.area
            grass=area_union([grass,traced_grass])
        def grade_cover(kind,geom,offset,surface_height=height):
            # Clip complex traces into small windows before intersecting individual terrain triangles.
            if geom.is_empty:return
            x1,z1,x2,z2=geom.bounds
            span=step*4
            for x in range(math.floor(x1/span)*span,math.ceil(x2),span):
                for z in range(math.floor(z1/span)*span,math.ceil(z2),span):
                    window=shapely.clip_by_rect(geom,x,z,x+span,z+span)
                    if window.is_empty:continue
                    if not window.is_valid:window=shapely.make_valid(window)
                    graded(kind,window,offset,surface_height)
        woody=exclude_area(clip_area(area_union(woody_cover),plantable),grass)
        grade_cover(WOODY,woody,.025)
        grade_cover(GRASS,grass,.025)
        # Lower the walk only where its mapped axis actually enters a road.
        road_boundary=road_area.boundary
        tile_boundary=mask.boundary
        shapely.prepare(paths)
        lips=[]
        for axis in walk_axes:
            if not axis.intersects(road_area):continue
            for hit in parts(axis.intersection(road_boundary),"Point"):
                if tile_boundary.distance(hit)<=.1 or not paths.intersects(hit.buffer(.15)):continue
                station=axis.project(hit)
                ends=[axis.interpolate(max(0,station-1)),axis.interpolate(min(axis.length,station+1))]
                if min(point.distance(road_area) for point in ends)<.02 and max(point.distance(road_area) for point in ends)>.35:
                    lips.append(hit)
        anchors=shapely.union_all(lips)
        shoulders=anchors.buffer(1.8,quad_segs=5)
        ramps=clip_area(paths,shoulders) if lips else Polygon()
        grade_cover(PAVING,exclude_area(paths,ramps) if lips else paths,.225)
        if not ramps.is_empty:
            toe=clip_area(ramps,anchors.buffer(.80,quad_segs=5))
            grade_cover(PAVING,toe,.122)
            def sloped_walk(x,z):
                fraction=np.clip((shapely.distance(shapely.points(x,z),anchors)-.8),0,1)
                return height(x,z)+.122+.103*fraction
            grade_cover(PAVING,exclude_area(ramps,toe),0,sloped_walk)
            protected.append(ramps)
        # Passing paths as paving below reserves them for pedestrians while allowing street furniture on wide stretches.
        for geometry,tint in ((woody,"#3c5748"),(grass,"#778864"),(paths,"#b2ac9e")):
            if geometry.is_empty:continue
            overlay=Image.new("1",size);brush=ImageDraw.Draw(overlay)
            for patch in sorted(parts(geometry,"Polygon"),key=lambda p:-p.area):
                brush.polygon([pixel(x,z) for x,z in patch.exterior.coords],fill=1)
                for ring in patch.interiors:brush.polygon([pixel(x,z) for x,z in ring.coords],fill=0)
            atlas.paste(tint,(0,0,*size),overlay)
        plots,_,extra_buildings=modern_city_sites(
            mask,SimpleNamespace(height=lambda x,z:height(np.array(x),np.array(z))),{},{},{},
            land_use,shapely.union_all(road_surfaces),road_query,shells,architecture,
            [landmarks.mask,*protected,*[p for _,_,p in shells]],grass,paths,paths,
            {"signs":[],"streetObjects":[],"lamps":[],"shopSigns":[]},[],page=True)
        for site in plots:
            if site["model"] in ("Bench","Trash Bin","Umbrella Table","News Box 02") and paths.covers(Point(site["x"],site["z"])):
                site["y"]=round(site["y"]+.105,3)
        for p in extra_buildings:draw_poly(p,"#405052")
        with (directory/f"{idx}.bin").open("wb") as f:
            f.write(b"TWN4")
            for group in groups:group.write(f)
            f.write(struct.pack("<i",len(roads)))
            for title,width,xy in roads:
                title=title.encode("utf8")[:1024];f.write(struct.pack("<H",len(title))+title+struct.pack("<fi",width,len(xy)))
                f.write(np.asarray(xy,dtype="<f4").tobytes())
            if plots:
                # Optional trailer keeps legacy pages readable and page-owned assets stream together.
                raw=json.dumps({"sites":plots},separators=(",",":")).encode("utf8")
                f.write(struct.pack("<I",len(raw))+raw)
        index.append(dict(west=l,south=b,east=r,north=t,crossingApproaches=len(lips),rampAreaM2=round(ramps.area,2)))
    with Image.open(output/"DistrictMap.png") as coremap:
        left,top=pixel(-c["width"]/2,c["depth"]/2);right,bottom=pixel(c["width"]/2,-c["depth"]/2)
        atlas.paste(coremap.resize((max(1,round(right)-round(left)),max(1,round(bottom)-round(top))),Image.Resampling.LANCZOS),(round(left),round(top)))
    atlas.save(output/"DistrictMap.png")
    streets["landmarks"]=append_municipal_exteriors(output/"District.borough",landmarks,height,local_grid["datum"],
        district_mesh_budget(c["width"],c["depth"]))
    modeled={r["osm"]:r["status"] for r in streets["landmarks"]}
    for row in streets.get("landmarkInventory",[]):
        if row["osm"] in modeled:row["status"]=modeled[row["osm"]]
    streets.setdefault("landmarkInventory",[]).extend(municipal_candidates.values())
    streets["places"].extend(municipal_places.values())
    streets["ground"]["regional"]=reg
    streets["town"]=dict(name=name,halfX=hx,halfZ=hz,pages=index)
    (output/"Streets.json").write_text(json.dumps(streets,separators=(",",":")),encoding="utf8")
    (directory/"sources.json").write_text(json.dumps(dict(municipality=name,boundaryURL=url,osmRelation=osm_id,
        boundary=mapping(geo),boundaryAdjusted=bool(c.get("boundary")),groundReferences=reference_urls,tracedGrassM2=round(trace_grass_area),tracedPathM2=round(trace_path_area),tiles=template,zoom=ZOOM,credit=meta["attribution"],terrain=dem,terrainCredit=TERRAIN_ATTRIBUTION)),encoding="utf8")
    return name
