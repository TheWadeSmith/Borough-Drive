"""Bounded visible-light reference from the Maryland iMAP airborne imagery mosaic."""
import io
import hashlib
import json
import math
from urllib.parse import urlencode

import numpy as np
from PIL import Image

from aerial_cover import Cover
from area_downloads import ServiceError, cache_entry, cached, fetch, save_cache

SERVICE = "https://mdgeodata.md.gov/imagery/rest/services/ThreeInch/MD_ThreeInchImagery/ImageServer"
CREDIT = "Maryland iMAP, Maryland Department of Information Technology, Three Inch Imagery (regional mosaic)."
LIMIT = 9 * 1024 * 1024
MANIFEST = "maryland-aerial.json"


def _detail_windows(osm, origin, scale, width, depth, outline=None):
    """Pick small mapped surface lots and ordinary roofs inside the playable area."""
    from shapely.geometry import Point
    nodes = {n.get("id"): (float(n.get("lon")), float(n.get("lat"))) for n in osm.iter("node")}
    choices = {"parking": [], "roof": []}
    for way in osm.iter("way"):
        if not (way.get("id","").isascii() and way.get("id","").isdecimal()):
            continue
        tags = {t.get("k"): t.get("v") for t in way.findall("tag")}
        if (tags.get("amenity") == "parking" and tags.get("parking", "surface") == "surface"
                and not tags.get("building") and tags.get("access") != "no"):
            kind = "parking"
        elif (tags.get("building") in ("house", "detached", "residential")
              and tags.get("building:use","residential") in ("house","residential")
              and not any(tags.get(k) for k in ("roof:colour","name","amenity","shop","tourism","historic"))):
            kind = "roof"
        else:
            continue
        refs = [n.get("ref") for n in way.findall("nd")]
        if len(refs) < 4 or refs[0] != refs[-1] or any(ref not in nodes for ref in refs):
            continue
        xx, yy = zip(*(nodes[ref] for ref in refs))
        bounds = (min(xx), min(yy), max(xx), max(yy))
        x = ((bounds[0] + bounds[2]) / 2 - origin[0]) * scale[0]
        z = ((bounds[1] + bounds[3]) / 2 - origin[1]) * scale[1]
        if abs(x) >= width/2 or abs(z) >= depth/2 or (outline is not None and not outline.covers(Point(x,z))):
            continue
        w, h = (bounds[2]-bounds[0])*scale[0], (bounds[3]-bounds[1])*scale[1]
        if min(w,h) < (12 if kind == "parking" else 5) or max(w,h) > 83:
            continue
        padded = (bounds[0]-2/scale[0], bounds[1]-2/scale[1], bounds[2]+2/scale[0], bounds[3]+2/scale[1])
        choices[kind].append((x*x+z*z, way.get("id"), padded))
    for kind, limit in (("parking", 2), ("roof", 1)):
        for _, key, bounds in sorted(choices[kind])[:limit]:
            yield kind + "-" + key, bounds, "way/" + key


def _valid(raw, size, bounds):
    with Image.open(io.BytesIO(raw)) as im:
        if im.format != "TIFF" or im.size != size or im.mode != "RGB":
            raise ValueError("unexpected RGB GeoTIFF")
        tie, pixel = im.tag_v2.get(33922), im.tag_v2.get(33550)
        if not tie or not pixel or len(tie) < 6 or len(pixel) < 2 or min(pixel[:2]) <= 0:
            raise ValueError("missing geographic transform")
        keys = im.tag_v2.get(34735,())
        if (2048,0,1,4326) not in zip(keys[4::4],keys[5::4],keys[6::4],keys[7::4]) or any(tie[:3]):
            raise ValueError("unexpected aerial coordinate system")
        edges = (tie[3], tie[4]-im.height*pixel[1], tie[3]+im.width*pixel[0], tie[4])
        if any(abs(a-b) > max(pixel[:2])*.02 for a,b in zip(edges,bounds)):
            raise ValueError("imagery footprint differs from request")
        rgb = np.asarray(im)
        if np.any(np.max(rgb, axis=2) == 0) or int(rgb.max())-int(rgb.min()) < 12:
            raise ValueError("imagery incomplete or uninformative")


def acquire(source, c, osm, bounds, activity, outline=None):
    """One map overview and up to three Survey crops, fetched once and URL-cached."""
    path = source/MANIFEST
    path.unlink(missing_ok=True)  # A failed refresh must not admit an earlier location.
    lon,lat = c["longitude"],c["latitude"]
    west,south,east,north = map(float,bounds.split(","))
    if c.get("countryCode") != "US" or east < -79.51 or west > -75.04 or north < 37.88 or south > 39.73:
        return
    scale = (111320*math.cos(math.radians(lat)),111070)
    windows = [("overview",tuple(map(float,bounds.split(","))),None)]
    if not c.get("quickBuild"):
        windows.extend(_detail_windows(osm,(lon,lat),scale,c["width"],c["depth"],outline))
    records = []
    for index,(name,box,feature) in enumerate(windows):
        w,h = (box[2]-box[0])*scale[0],(box[3]-box[1])*scale[1]
        if name == "overview":
            step = max(.65, max(w,h)/(820 if c.get("quickBuild") else 1536))
        else:
            step = max(.0762, max(w,h)/768)
        size = tuple(max(2,round(s/step)) for s in (w,h))
        params = dict(bbox=",".join(f"{v:.9f}" for v in box),bboxSR=4326,imageSR=4326,
                      size=f"{size[0]},{size[1]}",format="tiff",bandIds="0,1,2",
                      interpolation="RSP_BilinearInterpolation",adjustAspectRatio="false",f="image")
        url = SERVICE+"/exportImage?"+urlencode(params)
        entry = cache_entry(url)
        try:
            saved = cached(entry,30,max_bytes=LIMIT)
            if saved:
                try:
                    _valid(saved[0],size,box)
                except (ValueError,OSError,Image.DecompressionBombError):
                    saved = None
            if saved:
                raw = saved[0]
            else:
                raw = fetch(url,LIMIT,8,activity)
                _valid(raw,size,box)
                save_cache(entry,raw,{"name":CREDIT})
            filename = "md-ortho-"+str(index)+".tif"
            (source/filename).write_bytes(raw)
            records.append(dict(name=name,file=filename,feature=feature,bounds=box,size=size,
                                metresPerSample=[w/size[0],h/size[1]],url=url,sha256=hashlib.sha256(raw).hexdigest()))
        except (ServiceError,OSError,ValueError,Image.DecompressionBombError) as exc:
            activity(f"Maryland aerial {name} unavailable ({exc})")
            if name == "overview" and isinstance(exc,ServiceError) and exc.status not in (400,404):
                break
    if records:
        path.write_text(json.dumps(dict(provider=CREDIT,service=SERVICE,bands="RGB (indices 0,1,2)",
                                        images=records)),encoding="utf8")
        overview = any(r["name"] == "overview" for r in records)
        activity(f"Maryland aerial reference · overview {'available' if overview else 'unavailable'}, "
                 f"{len(records)-int(overview)} detailed crops")


class References:
    def __init__(self,source,origin,scale):
        self.images = []
        self.manifest = {}
        manifest = source/MANIFEST
        if manifest.is_file():
            self.manifest = json.loads(manifest.read_text(encoding="utf8"))
            for record in reversed(self.manifest["images"]):
                image = Cover(source/record["file"],origin,scale,visible_only=True)
                if image.rgb is None:
                    continue
                record["uses"] = {}
                self.images.append((record,image))

    def measure(self, poly, purpose, fn):
        """Try the finest complete RGB view; an inconclusive result leaves fallback available."""
        if self.images and not poly.is_empty:
            x0,z0,x1,z1 = poly.bounds
            for record,image in self.images:
                rows,cols = image.rgb.shape[:2]
                if x0 < image.x or x1 > image.x+cols*image.dx or z1 > image.z or z0 < image.z-rows*image.dz:
                    continue
                value = fn(image)
                if value is not None and (not hasattr(value,"is_empty") or not value.is_empty):
                    uses = record["uses"]
                    uses[purpose] = uses.get(purpose,0)+1
                    return value,image
        return None,None
