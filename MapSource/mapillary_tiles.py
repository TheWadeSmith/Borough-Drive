"""Supplement Mapillary bbox searches with image IDs from the public coverage tiles."""
import math
from collections import defaultdict
from urllib.parse import urlencode

import mapbox_vector_tile
from google.protobuf.message import DecodeError

def image_ids(bounds,token,read,limit=1000):
    west,south,east,north=map(float,bounds.split(","))
    n=2**14
    def tile(lon,lat):
        return int((lon+180)/360*n),int((1-math.asinh(math.tan(math.radians(lat)))/math.pi)*.5*n)
    x0,y0=tile(west,north);x1,y1=tile(east,south)
    if (x1-x0+1)*(y1-y0+1)>16:return []
    groups=defaultdict(list)
    seen=set()
    for x in range(x0,x1+1):
        for y in range(y0,y1+1):
            url=f"https://tiles.mapillary.com/maps/vtp/mly1_public/2/14/{x}/{y}?"+urlencode({"access_token":token})
            # An empty header map deliberately uses the same-origin redirect policy.
            try:layers=mapbox_vector_tile.decode(read(url,12_000_000,{"Accept":"application/x-protobuf"}))
            except DecodeError as exc:raise ValueError("Invalid coverage tile") from exc
            layer=layers.get("image",{});extent=layer.get("extent",4096)
            for feature in layer.get("features",[]):
                props=feature["properties"];geometry=feature["geometry"]
                if geometry["type"]!="Point":continue
                a,b=geometry["coordinates"]
                lon=(x+a/extent)*360/n-180
                lat=math.degrees(math.atan(math.sinh(math.pi*(1-2*(y+1-b/extent)/n))))
                key=str(props.get("id",""))
                if not key.isdigit() or key in seen or not (west<=lon<=east and south<=lat<=north):continue
                seen.add(key)
                cell=(int((lon-west)*111320*math.cos(math.radians(lat))/25),
                      int((lat-south)*111070/25),int(props.get("compass_angle") or 0)//45)
                groups[cell].append((not props.get("is_pano"),-float(props.get("quality_score") or 0),key))
    # Keep photographic baselines in dense blocks and geographic coverage in large districts.
    ordered=sorted((rank,cell,row[2]) for cell,items in groups.items() for rank,row in enumerate(sorted(items)))
    return [key for _,_,key in ordered[:limit]]