"""Register licensed street photography and extract evidence for facade meshes."""
import io
import json
import math
import os
import hashlib
from pathlib import Path
from functools import lru_cache
from urllib.parse import urlencode,urlparse
from urllib.request import Request,urlopen,HTTPRedirectHandler,build_opener
import ipaddress
import socket
import numpy as np
from PIL import Image
from shapely import get_coordinates
from shapely.geometry import Point,LineString
from opening_clearance import ROOF_MARGIN
from shapely.strtree import STRtree

PAN="https://api.panoramax.xyz/api/search"
MAP="https://graph.mapillary.com/images"
LICENSES={"ETALAB-2.0":"https://www.etalab.gouv.fr/licence-ouverte-open-licence/",
          "CC0-1.0":"https://creativecommons.org/publicdomain/zero/1.0/",
          "CC-BY-4.0":"https://creativecommons.org/licenses/by/4.0/",
          "CC-BY-SA-4.0":"https://creativecommons.org/licenses/by-sa/4.0/"}

def minimum_ray_target(solids, ray, eye_y, roof_top):
    """Lowest target height whose sightline clears all known roof bounds."""
    minimum = -math.inf
    for i in solids.query(ray, predicate="intersects"):
        footprint = solids.geometries[i]
        roof = roof_top(footprint)
        if roof is None:
            return math.inf
        delta = roof + ROOF_MARGIN - eye_y
        for pt in get_coordinates(ray.intersection(footprint)):
            distance = ray.project(Point(pt))
            if distance < .01:
                if delta >= 0:
                    return math.inf
                continue
            minimum = max(minimum, eye_y + delta * ray.length / distance)
    return minimum


def public_image_url(url):
    dest=urlparse(url)
    if dest.scheme!="https" or not dest.hostname or dest.username or dest.password or dest.port not in (443,None):
        raise ValueError("Invalid photo origin")
    endpoints=socket.getaddrinfo(dest.hostname,443,type=socket.SOCK_STREAM)
    if not endpoints or any(not ipaddress.ip_address(e[4][0]).is_global for e in endpoints):
        raise ValueError("Non-public photo origin")

class ImageRedirect(HTTPRedirectHandler):
    def redirect_request(self,req,fp,code,msg,headers,newurl):
        public_image_url(newurl)
        return super().redirect_request(req,fp,code,msg,headers,newurl)

class AuthRedirect(HTTPRedirectHandler):
    def redirect_request(self,req,fp,code,msg,headers,newurl):
        if urlparse(newurl).netloc!=urlparse(req.full_url).netloc or urlparse(newurl).scheme!="https":
            raise ValueError("Unexpected provider redirect")
        return super().redirect_request(req,fp,code,msg,headers,newurl)

def get(url,limit,headers=None,photo=False):
    req=Request(url,headers={"User-Agent":"BoroughDrive/1.16 (district builder)",**(headers or {})})
    if photo:public_image_url(url)
    open_url=build_opener(ImageRedirect()).open if photo else build_opener(AuthRedirect()).open if headers else urlopen
    with open_url(req,timeout=12) as reply:raw=reply.read(limit+1)
    if len(raw)>limit:raise ValueError("Oversized photo response")
    return raw

def panorama(item):
    p=item["properties"];intr=p.get("pers:interior_orientation") or {}
    lic=p.get("license","").upper()
    fov=float(intr.get("field_of_view") or 0)
    if lic not in LICENSES or (fov!=360 and not 40<=fov<=115) or p.get("view:azimuth") is None:return
    if abs(p.get("pers:pitch") or 0)>3 or abs(p.get("pers:roll") or 0)>3 or (p.get("quality:horizontal_accuracy") or 4)>8:return
    author=p.get("geovisio:producer") or next((x["name"] for x in item.get("providers",[]) if "producer" in x.get("roles",[])),"")
    if not author and lic!="CC0-1.0":return
    page=next((x["href"] for x in item["links"] if x["rel"]=="self"),"")
    url=item.get("assets",{}).get("sd",{}).get("href","")
    if not page or not url.startswith("https://"):return
    return dict(fov=fov,lonlat=item["geometry"]["coordinates"][:2],heading=p["view:azimuth"],url=url,page=page,creator=author,license=lic,date=p.get("datetime",""),provider="Panoramax",sequence=item.get("collection",""))

def mapillary(item):
    fov=360.
    if item.get("camera_type") not in ("spherical","equirectangular"):
        parameters=item.get("camera_parameters") or []
        if item.get("camera_type")!="perspective" or not parameters or float(parameters[0])<=0:return
        fov=math.degrees(2*math.atan(.5/float(parameters[0])))
        if not 40<=fov<=110:return
    g=item.get("computed_geometry") or item.get("geometry");angle=item.get("computed_compass_angle")
    if angle is None:angle=item.get("compass_angle")
    user=(item.get("creator") or {}).get("username");url=item.get("thumb_2048_url")
    if not user or angle is None or not g or not url:return
    pose={}
    if fov==360 and item.get("thumb_original_url"):pose["original"]=item["thumb_original_url"]
    if fov!=360 and len(parameters)>=3:pose["radial"]=[float(x) for x in parameters[1:3]]
    rotation=item.get("computed_rotation")
    if rotation and len(rotation)==3:
        import cv2
        matrix=cv2.Rodrigues(np.asarray(rotation,dtype=float))[0]
        angle=math.degrees(math.atan2(matrix[2,0],matrix[2,1]))%360
        pose.update(pitch=math.degrees(math.asin(np.clip(matrix[2,2],-1,1))),
                  roll=math.degrees(math.atan2(matrix[0,2],-matrix[1,2])))
    return dict(fov=fov,lonlat=g["coordinates"][:2],heading=angle,url=url,page="https://www.mapillary.com/app/?pKey="+item["id"],creator=user,license="CC-BY-SA-4.0",date=str(item.get("captured_at","")),provider="Mapillary",sequence=item.get("sequence",""),**pose)

@lru_cache(maxsize=128)
def sequence_info(sequence):
    return json.loads(get("https://api.kartaview.org/2.0/sequence/"+sequence,300000))["result"]["data"]

def kartaview(bounds):
    west,south,east,north=bounds.split(",")
    found=[]
    for page in range(1,9):
        args=dict(nwLat=north,nwLng=west,seLat=south,seLng=east,itemsPerPage=80,page=page)
        data=json.loads(get("https://api.kartaview.org/2.0/photo/?"+urlencode(args),5_000_000))["result"]
        for row in data["data"]:
            try:
                if row.get("visibility")!="public" or row.get("heading") is None:continue
                if not 0<float(row.get("gpsAccuracy") or 0)<=8:continue
                seq=str(row["sequenceId"]);ident=str(row["id"])
                if not seq.isdigit() or not ident.isdigit():continue
                fov=float(row.get("fieldOfView") or 0)
                projection=row.get("projection")
                if projection not in ("PLANE","SPHERE","SPHERICAL","EQUIRECTANGULAR"):continue
                if fov==0:
                    fov=float((sequence_info(seq).get("cameraParameters") or {}).get("hFoV") or 0)
                if (projection=="PLANE" and not 40<=fov<=110) or (projection!="PLANE" and fov!=360):continue
                author=sequence_info(seq).get("userId")
                url=row.get("imageLthUrl") or row.get("imageProcUrl")
                if not author or not url:continue
                found.append(dict(lonlat=(float(row["lng"]),float(row["lat"])),heading=float(row["heading"]),fov=fov,
                    url=url,page="https://api.kartaview.org/2.0/photo/"+ident,creator="KartaView contributor "+str(author),
                    license="CC-BY-SA-4.0",date=row.get("shotDate",""),provider="KartaView"))
            except (TypeError,ValueError,KeyError):continue
        if not data.get("hasMoreData") or not data["data"]:break
    return found

def discover(bounds):
    cameras=[];status={}
    sources=[("Panoramax",PAN,{"bbox":bounds,"limit":100},None,"features",panorama)]
    token=os.environ.get("MAPILLARY_ACCESS_TOKEN")
    if token:
        fields="id,geometry,computed_geometry,camera_type,camera_parameters,computed_rotation,computed_compass_angle,compass_angle,thumb_2048_url,thumb_original_url,creator,captured_at,sequence"
        for flag in ("true","false"):
            sources.append(("Mapillary "+("panoramas" if flag=="true" else "perspective"),MAP,{"bbox":bounds,"limit":250,"fields":fields,"is_pano":flag},{"Authorization":"OAuth "+token},"data",mapillary))
    else:
        status["Mapillary"]={"state":"not configured"}
    for name,endpoint,params,headers,field,parse in sources:
        count=0
        try:
            url=endpoint+"?"+urlencode(params);seen=set()
            for _ in range(12):
                if url in seen:break
                seen.add(url);response=json.loads(get(url,12_000_000,headers))
                for item in response[field]:
                    try:cam=parse(item)
                    except (TypeError,ValueError,KeyError):continue
                    if cam:cameras.append(cam);count+=1
                if endpoint==MAP:
                    cursor=(response.get("paging",{}).get("cursors") or {}).get("after")
                    if not cursor or not response["paging"].get("next"):break
                    url=endpoint+"?"+urlencode({**params,"after":cursor})
                else:
                    url=next((link["href"] for link in response["links"] if link["rel"]=="next"),"")
                    if not url.startswith(PAN+"?"):break
            status[name]={"eligibleViews":count}
        except (OSError,ValueError,KeyError) as exc:
            status[name]={"eligibleViews":count,"state":"unavailable","reason":type(exc).__name__}
    if token:
        from mapillary_tiles import image_ids
        new=0
        try:
            existing={c["page"].split("pKey=")[-1] for c in cameras if c["provider"]=="Mapillary"}
            ids=[i for i in image_ids(bounds,token,get) if i not in existing]
            for offset in range(0,len(ids),40):
                args={"image_ids":",".join(ids[offset:offset+40]),"fields":fields}
                batch=json.loads(get(MAP+"?"+urlencode(args),4_000_000,{"Authorization":"OAuth "+token}))
                for item in batch["data"]:
                    try:camera=mapillary(item)
                    except (TypeError,ValueError,KeyError):continue
                    if camera:cameras.append(camera);new+=1
            status["Mapillary coverage tiles"]={"additionalViews":new}
        except (OSError,ValueError,KeyError) as exc:
            status["Mapillary coverage tiles"]={"additionalViews":new,"state":"unavailable","reason":type(exc).__name__}
    try:
        other=kartaview(bounds);cameras.extend(other);status["KartaView"]={"eligibleViews":len(other)}
    except (OSError,ValueError,KeyError) as exc:
        status["KartaView"]={"state":"unavailable","reason":type(exc).__name__}
    return cameras,status

def quick_panoramas(bounds,origin,scale):
    """Keep nearby, spaced camera positions from coherent survey runs on the first catalog page."""
    from area_downloads import cache_entry,cached,save_cache
    url=PAN+"?"+urlencode({"bbox":bounds,"limit":100})
    path=cache_entry(url)
    try:
        hit=cached(path,7)
        raw=hit[0] if hit else get(url,12_000_000)
        features=json.loads(raw)["features"]
        series={}
        for item in features:
            try:
                cam=panorama(item)
                if not cam or not cam["sequence"]:continue
                x,z=[(float(v)-o)*s for v,o,s in zip(cam["lonlat"],origin,scale)]
                if not all(map(math.isfinite,(x,z))):continue
                series.setdefault(cam["sequence"],[]).append((math.hypot(x,z),x,z,cam))
            except (TypeError,ValueError,KeyError):continue
        if not hit:save_cache(path,raw,{"source":PAN})
    except (OSError,ValueError,KeyError) as exc:
        return [],{"Panoramax":{"state":"unavailable","reason":type(exc).__name__}}
    selected=[]
    # Repeated surveys of the same street often share GPS positions. Keep multi-view
    # baselines within a survey, giving the nearest surveyed street first choice.
    groups=sorted(series.values(),key=lambda seq:(round(min(p[0] for p in seq)/12),
        -int(seq[0][3]["date"][:4]) if seq[0][3]["date"][:4].isdigit() else 0,-len(seq),seq[0][3]["sequence"]))
    for seq in groups:
        positions=[]
        for _,x,z,cam in sorted(seq,key=lambda p:(p[0],p[3]["page"])):
            if all(math.hypot(x-a,z-b)>=1.25 for a,b,_ in positions):
                positions.append((x,z,cam))
            if len(positions)>=10:break
        if len(positions)>=2 and len(selected)<=28:
            selected.extend(cam for _,_,cam in positions[:30-len(selected)])
    return selected,{"Panoramax":{"state":"cached catalog" if hit else "live catalog",
                     "catalogURL":url,"catalogRecords":len(features),"eligibleViews":sum(map(len,series.values())),
                     "selectedViews":len(selected),"scope":"bounded Quick Build survey"}}


class FacadePhotos:
    def __init__(self,buildings,origin,scale,ground,bounds,quick=False):
        self.quick=quick
        self.photos=[];self.status={};self.ground=ground;self.rows=[]
        self.solids=STRtree([b[2] for b in buildings])
        self.cache=None;self.attempts=0
        self.blocks={}
        if bounds:
            if os.environ.get("BOROUGH_PHOTO_SOURCES")!="local":
                self.photos,self.status=quick_panoramas(bounds,origin,scale) if quick else discover(bounds)
            photo_dir=os.environ.get("BOROUGH_SURVEY_PHOTOS")
            if photo_dir:
                from survey_camera import local_photos
                imported,self.status["Local import"]=local_photos(photo_dir,bounds)
                self.photos=imported+self.photos
            unique={}
            for photo in self.photos:
                key=photo["page"] if photo.get("provider")!="Local survey" else str(photo.get("local") or photo["page"])
                unique.setdefault(key,photo)
            self.photos=list(unique.values())
            if self.photos:
                import cv2
                cv2.setNumThreads(min(4,cv2.getNumThreads()))
            job=os.environ.get("BOROUGH_AREA_JOB")
            if job:
                self.cache=Path(job)/"PhotoCache";self.cache.mkdir(exist_ok=True)
        self.points=STRtree([Point((p["lonlat"][0]-origin[0])*scale[0],(p["lonlat"][1]-origin[1])*scale[1]) for p in self.photos])

    @lru_cache(maxsize=14)
    def pixels(self,index):
        try:
            cam=self.photos[index]
            if "local" in cam:
                from survey_camera import pixels
                return pixels(cam["local"])
            url=cam["url"];parsed=urlparse(url)
            if parsed.scheme!="https" or not parsed.hostname or parsed.username or parsed.password:return
            path=self.cache/(hashlib.sha256(cam["page"].encode()).hexdigest()+".jpg") if self.cache else None
            def decode(data):
                with Image.open(io.BytesIO(data)) as im:
                    if im.width<800 or im.width*im.height>100_000_000:return None
                    if cam["fov"]==360 and abs(im.width/im.height-2)>.03:return None
                    if cam["fov"]!=360 and im.width<im.height:return None
                    im.draft("RGB",(4096,2048));im.thumbnail((4096,4096),Image.Resampling.LANCZOS)
                    return np.asarray(im.convert("RGB"))
            if path and path.is_file():
                try:
                    rgb=decode(path.read_bytes())
                    if rgb is not None:return rgb
                except (OSError,ValueError,Image.DecompressionBombError):pass
            for remote,limit in ((cam.get("original"),20_000_000),(url,6_000_000)):
                if not remote:continue
                try:
                    if self.quick:
                        from area_downloads import cache_entry,cached,save_cache
                        entry=cache_entry(remote)
                        hit=cached(entry,30)
                        raw=hit[0] if hit else get(remote,limit,photo=True)
                        rgb=decode(raw)
                        if rgb is not None and not hit:save_cache(entry,raw,{"source":cam["page"],"license":cam["license"]})
                    else:rgb=decode(get(remote,limit,photo=True))
                except (OSError,ValueError,Image.DecompressionBombError):continue
                if rgb is None:continue
                if path and index<900:Image.fromarray(rgb).save(path,quality=93)
                return rgb
        except (OSError,ValueError):return

    @lru_cache(maxsize=12)
    def blocked(self,index):
        from photo_filter import obstacles
        return obstacles(self.pixels(index))

    def house_walls(self,building,edges,height,base):
        pages=[]
        # A camera on another street can see a return wall or the rear of a corner
        # house. Check each exposed elevation against the actual camera sightlines.
        for street_facing in (True,False):
            remaining={edge:(True,False) for edge,(front,party) in edges.items()
                       if not party and front==street_facing}
            while remaining:
                match=self.wall(building,remaining,height,base)
                if not match:break
                edge,page=match
                remaining.pop(edge);pages.append(page)
        return pages

    def sections(self,building,edges,height,base,protected):
        """Divide street elevations into panels that a perspective camera can cover."""
        if not self.photos:return []
        pages=[]
        for (a,b),(front,party) in edges.items():
            if party:continue
            count=max(1,math.ceil(math.dist(a,b)/7.0))
            for i in range(count):
                def at(k):return tuple(x+(y-x)*k/count for x,y in zip(a,b))
                edge=(at(i),at(i+1))
                for low,high in ((3.65,7.6),(.24,3.65)):
                    if height-low<2.15:continue
                    result=self.wall(building,{edge:(True,False)},min(height,high),base,partial=True,low=low,
                                     whole_wall=((a,b),height))
                    if result:
                        part=self.rows[-1][0]
                        def overlaps(sign):
                            if tuple(sign["edge"])!=(a,b):return False
                            along=(sign["x"]-part["x"])*(-part["nz"])+(sign["z"]-part["z"])*part["nx"]
                            return (abs(along)<(sign["w"]+part["w"])*.5+.12 and
                                    abs(sign["y"]-part["y"])<(sign.get("h",.8)+part["h"])*.5+.12)
                        if any(overlaps(sign) for sign in protected):self.rows.pop()
                        else:pages.append(result[1])
        return pages

    def block_sections(self,building,edges,parent,frontages,height,base):
        """Use a wide registration baseline, then allocate measurements to the surveyed shells."""
        from shapely.geometry.polygon import orient
        from survey_parts import on_edge
        ring=list(orient(parent,1).exterior.coords)
        for a,b in zip(ring,ring[1:]):
            if math.dist(a,b)<7 or not frontages.frontage(a,b)[0]:continue
            axis=np.subtract(b,a)/math.dist(a,b)
            matching=[]
            for edge,(_,party) in edges.items():
                p,q=edge;extent=math.dist(p,q)
                if party or extent<2.9 or np.dot(np.subtract(q,p),axis)<.992*extent:continue
                line=LineString((a,b))
                if max(line.distance(Point(p)),line.distance(Point(q)))<1.15:matching.append(edge)
            if not matching:continue
            if (a,b) not in self.blocks:
                observations=[]
                n=max(1,math.ceil(math.dist(a,b)/35))
                for j in range(n):
                    def at(t):return tuple(np.array(a)+np.subtract(b,a)*t)
                    edge=(at(j/n),at((j+1)/n))
                    primaries=[]
                    for _ in range(2):
                        for high in (min(8.5,height),min(6.4,height)):
                            found=self.wall(building,{edge:(True,False)},high,base,whole_wall=(edge,height),
                                            blockers=frontages.solids,excluded_eyes=primaries)
                            if found:
                                _,_,info=self.rows.pop()
                                if info.get("parts",{}).get("openings"):
                                    observations.append(info)
                                    index=next(i for i,c in enumerate(self.photos) if c["page"]==info["page"])
                                    primaries.append(self.points.geometries[index]);break
                        else:break
                self.blocks[a,b]=observations
            for edge in matching:
                for survey in self.blocks[a,b]:
                    clipped=on_edge(survey,edge,axis)
                    if clipped:self.rows.append(({},building,clipped))

    def wall(self,building,edges,top,base,partial=False,low=.24,whole_wall=None,blockers=None,excluded_eyes=(),*,roof_top=None):
        limit=96 if self.quick else 2400
        if not self.photos or len(self.rows)>=(24 if self.quick else 550) or self.attempts>=limit:return
        candidates=[]
        for (a,b),(front,party) in edges.items():
            length=math.dist(a,b)
            if not front or party or length<3.8:continue
            a=np.asarray(a);b=np.asarray(b);mid=(a+b)/2;nx,nz=(b[1]-a[1])/length,(a[0]-b[0])/length
            for idx in self.points.query(Point(mid),predicate="dwithin",distance=42):
                camera=self.points.geometries[idx];delta=np.array((camera.x,camera.y))-mid;distance=np.linalg.norm(delta)
                offset=delta[0]*nx+delta[1]*nz
                close_panorama=self.quick and self.photos[idx]["fov"]==360
                if close_panorama:
                    if offset<1.65 or offset/distance<.28 or distance/length>2.7:continue
                elif distance<4 or offset/distance<(.40 if partial else .64) or distance/length>(6.5 if partial else 4.):continue
                solids=self.solids if blockers is None else blockers
                rays=[LineString([(camera.x,camera.y),tuple(a+(b-a)*t+np.array((nx,nz))*.35)]) for t in (.12,.5,.88)]
                cam=self.photos[idx]
                crop_low=low
                if roof_top is None:
                    if any(len(solids.query(ray,predicate="intersects")) for ray in rays):continue
                else:
                    eye_y=self.ground.measured_height(camera.x,camera.y)+cam.get("eyeHeight",1.9)
                    crop_low=max(low,max(minimum_ray_target(solids,ray,eye_y,roof_top) for ray in rays)-base)
                    edge_top=top(a,b) if callable(top) else top
                    if edge_top-crop_low<2.15:continue
                if cam["fov"]!=360:
                    angles=[(math.degrees(math.atan2(pt[0]-camera.x,pt[1]-camera.y))-cam["heading"]+180)%360-180 for pt in (a,b)]
                    if max(map(abs,angles))>cam["fov"]*.46:continue
                candidates.append((distance/length+distance*.016,int(idx),a,b,nx,nz,crop_low))
        from survey_camera import WallView
        from facade_stereo import recover,W,H
        ranked=sorted(candidates,key=lambda item:(0 if "local" in self.photos[item[1]] else 1,item[0]))
        import cv2
        from photo_filter import obstacles,clear_rectangle
        primary=[item for item in ranked if all(self.points.geometries[item[1]].distance(previous)>2.8 for previous in excluded_eyes)]
        for _,idx,a,b,nx,nz,lo in primary[:12]:
            if self.attempts>=limit:return
            pix=self.pixels(idx)
            if pix is None:continue
            camera=self.points.geometries[idx];cam=self.photos[idx];length=math.dist(a,b)
            edge_top=top(a,b) if callable(top) else top
            h=edge_top-lo
            if h<2.15:continue
            def make_view(index,image):
                c=self.points.geometries[index];meta=self.photos[index]
                eye=np.array((c.x,self.ground.measured_height(c.x,c.y)+meta.get("eyeHeight",1.9),c.y))
                return WallView(image,meta,eye,a,b,base+lo,h)
            angle=np.unwrap([math.atan2(t[0]-camera.x,t[1]-camera.y) for t in (a,b)])
            if abs(angle[1]-angle[0])*pix.shape[1]/math.radians(cam["fov"])<60:continue
            view=make_view(idx,pix);crop=view.sample(W,H)
            if crop is None:continue
            self.attempts+=1
            red,green,blue=crop.astype(float).transpose(2,0,1)
            occlusion=((green>red*1.16)&(green>blue*1.12))|((blue>red*1.28)&(blue>green*1.08)&(blue>160))
            if occlusion.mean()>.28 or crop.std(axis=(0,1)).mean()<14:continue
            mid=(a+b)/2
            def supporting_views():
                other=[j for _,j,aa,bb,_,_,peer_low in ranked if j!=idx and peer_low<=lo+.001 and 1.<=self.points.geometries[j].distance(camera)<=min(18.,length*1.7) and np.array_equal(a,aa) and np.array_equal(b,bb)]
                if self.quick and cam.get("sequence"):
                    other=[j for j in other if self.photos[j].get("sequence")==cam["sequence"]]
                other.sort(key=lambda j:(self.photos[j].get("sequence")!=cam.get("sequence"),abs(self.points.geometries[j].distance(camera)-4.5)))
                for j in other[:8]:
                    if self.photos[j]["page"]==cam["page"] or self.points.geometries[j].distance(camera)<1.:continue
                    image=self.pixels(j)
                    if image is not None:
                        v=make_view(j,image);sample=v.sample(W,H)
                        if sample is not None:yield v,sample
            model=recover(view,crop,supporting_views(),projected_registration=self.quick)
            if model is None or partial and len(model["sources"])<2:continue
            view,crop=model["view"],model["photo"]
            # Mask foreground objects in the original frame, before perspective
            # cropping cuts off the shape a detector needs for recognition.
            if cam["fov"]!=360:
                blocked=WallView(self.blocked(idx),cam,view.eye,view.a,view.a+view.span,base+lo,h).sample(W,H)
            else:blocked=obstacles(crop)
            from reference_fronts import appearance
            palette=appearance(crop,model["support"],blocked)
            def credit(photo):
                return {k:photo[k] for k in ("provider","page","creator","date","license","lonlat","heading","sequence") if k in photo}
            if self.quick:
                # The geometry renderer consumes individual openings. A tree or an awning
                # between them need not leave a large continuous rectangle of visible wall.
                from survey_parts import survey
                parts=survey(view,model["peer"],(a,b),base+lo,edge_top+base,mask_rectified=True,extra_peers=model["peers"][1:3],verified_plane=bool(model["planeFit"]),peer_transform=model["peerTransform"])
                measured=parts.get("openings",[])
                paint=parts.get("paint",[])
                full_field=bool(model["planeFit"] and parts.get("fieldSurface") and len(paint)>=4
                                and paint[-1][0]-paint[0][0]>=parts["width"]*.70)
                minimum_parts=(1 if roof_top else 2) if model["planeFit"] else 3
                if len(measured)<minimum_parts and not full_field and not parts.get("shopField"):continue
                info=dict(credit(cam),supportingViews=[credit(c) for c in model["sources"]],
                    registeredViews=1+len(model["sources"]),openingCandidates=len(measured),
                    palette=palette,candidateRects=model["openings"],openingProfiles=model["shaped"],
                    sourceWall=[list(a),list(b),base+lo,h],parts=parts,
                    confidence="multi-view image agreement on the mapped wall; dimensions and colour estimated")
                if model["planeFit"]:
                    info["cameraPlaneOffsetMetres"],info["triangulatedTracks"]=model["planeFit"]
                self.rows.append(({},building,info))
                return (tuple(a),tuple(b)),cam["page"]
            rect=clear_rectangle(crop,model["support"],blocked)
            if rect is None:continue
            l,t,r,bottom=rect
            u0,u1=l/W,r/W
            v0,v1=1-bottom/H,1-t/H
            # Low slivers commonly triangulate to bollards and barrier rails.
            if lo+v1*h<1.55 or h*(v1-v0)<1.12 or length*(u1-u0)<1.25:continue
            center=a+(b-a)*((u0+u1)*.5)
            sign=dict(x=center[0]+nx*.17,y=base+lo+h*(v0+v1)*.5,z=center[1]+nz*.17,
                      nx=nx,nz=nz,w=length*(u1-u0),h=h*(v1-v0))
            offsets=model["depth"]
            dense=cv2.resize(offsets,(W,H),interpolation=cv2.INTER_LINEAR)
            # Save only measurements and provenance. Photographs never form the wall material.
            patch_depth=dense[t:bottom,l:r]
            info=dict(credit(cam),supportingViews=[credit(c) for c in model["sources"]],
                      registeredViews=1+len(model["sources"]),openingCandidates=len(model["openings"]),
                      projectionMaxMetres=float(np.max(patch_depth)),cropPixels=list(rect),
                      palette=palette,candidateRects=model["openings"],openingProfiles=model["shaped"],sourceWall=[list(a),list(b),base+lo,h])
            if model["planeFit"]:
                info["cameraPlaneOffsetMetres"],info["triangulatedTracks"]=model["planeFit"]
            from survey_parts import survey
            full_edge,full_height=whole_wall or ((a,b),edge_top)
            mask_view=None
            if cam["fov"]!=360:
                mask_view=WallView(self.blocked(idx),cam,view.eye,view.a,view.a+view.span,view.base,h)
            info["parts"]=survey(view,model["peer"],full_edge,base+(lo if roof_top else .16),base+full_height,mask_view)
            self.rows.append((sign,building,info))
            return (tuple(a),tuple(b)),cam["page"]

    def save(self,source,facades):
        report=dict(providers=self.status,referenceSections=len(self.rows),reconstructedFacades=facades,
                    adaptation="Camera references for modeled elevations. The renderer uses game materials.",
                    photos=[dict(building=b,licenseURL=LICENSES.get(c["license"],""),**c) for _,b,c in self.rows])
        (source/"facade-photos.json").write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding="utf8")
