"""Render a north-up confirmation map with street context for resizing."""
import gzip
import json
import math
from pathlib import Path
import sys
from PIL import Image,ImageDraw,ImageFont
from shapely.geometry import Point,Polygon,box
from shapely import transform
from area_downloads import ServiceError,cache_entry,cached,save_cache,street_data,osm_document
from create_location import edited_boundary,street_request
from map_icons import ATLAS_KEYS,category

def streets(config):
    bounds,url=street_request(config)
    entry=cache_entry(url);saved=cached(entry,2)
    if saved:
        try:return osm_document(gzip.decompress(saved[0]))
        except (ValueError,OSError,EOFError,ServiceError):pass
    data,info=street_data(url,bounds,lambda msg:None)
    doc=osm_document(gzip.decompress(data))
    save_cache(entry,data,info)
    return doc

def render(request, view=None):
    c=json.loads(request.read_text(encoding="utf-8-sig"))
    town=c.get("wholeTown")
    sx=111320*math.cos(math.radians(c["latitude"]));sz=111070
    xy=lambda lon,lat:((lon-c["longitude"])*sx,(lat-c["latitude"])*sz)
    w,h=c["width"]/2,c["depth"]/2
    core=box(-w,-h,w,h)
    prepared=edited_boundary(c)
    extract=c
    if not town:
        # Keep world coordinates tied to the original request even when more map is loaded.
        left,bottom,right,top=view if view is not None else core.bounds
        padx,padz=max(180,(right-left)/3),max(180,(top-bottom)/3)
        window=(left-padx,bottom-padz,right+padx,top+padz)
        cx,cy=(left+right)/2,(bottom+top)/2
        lat=c["latitude"]+cy/sz
        extract=dict(c, latitude=lat, longitude=c["longitude"]+cx/sx,
                     width=(window[2]-window[0])*111320*math.cos(math.radians(lat))/sx,
                     depth=window[3]-window[1])
    try:
        doc=streets(extract)
    except (ServiceError,ValueError):
        if town or view is not None:raise
        # The ordinary bake extract includes a 115 m context margin.
        doc=streets(c)
        window=(-w-115,-h-115,w+115,h+115)
    def corners(bounds):
        left,bottom,right,top=bounds
        return [(left,bottom),(right,bottom),(right,top),(left,top)]

    rectangular=not town and (prepared is None or prepared.equals(box(*prepared.bounds)))
    editable=corners(core.bounds)
    if town:
        from municipal_map import boundary, parts
        geo=boundary(c)[1]
        official=transform(geo,lambda coords:(coords-[c["longitude"],c["latitude"]])*[sx,sz])
        primary=next((p for p in parts(official,"Polygon") if p.covers(Point(0,0))),None)
        if primary is None:raise ValueError("No mapped city outline contains the selected center.")
        simplified=primary
        tolerance=8
        while len(simplified.exterior.coords)>100:
            simplified=primary.simplify(tolerance,preserve_topology=True)
            tolerance*=1.5
        editable=list(simplified.exterior.coords)[:-1]
        polygons=list(parts(official,"Polygon"))
        limits=official.bounds
        window=limits
    else:
        polygons=[box(*window)]
        limits=core.bounds
    default_points=editable
    if prepared is not None:
        editable=corners(prepared.bounds) if rectangular else list(prepared.exterior.coords)[:-1]
    rings=[list(r.coords) for p in polygons for r in (p.exterior,*p.interiors)]
    left,bottom,right,top=window
    scale=min(690/max(1,right-left),352/max(1,top-bottom))
    cx=(right+left)/2;cy=(top+bottom)/2
    screen=lambda v:(round(390+(v[0]-cx)*scale),round(206-(v[1]-cy)*scale))
    img=Image.new("RGB",(780,412),"#253437");draw=ImageDraw.Draw(img)
    nodes={};candidates=[]
    def add_pin(tags,point):
        kind=category(tags)
        title=tags.get("name") or tags.get("brand") or ""
        if not kind or (kind in ("parking","bus") and not title):return
        candidates.append((ATLAS_KEYS.index(kind),not bool(title),title,point))
    for node in doc.iterfind("node"):
        point=screen(xy(float(node.get("lon")),float(node.get("lat"))))
        nodes[node.get("id")]=point
        if node.find("tag") is not None:add_pin({t.get("k"):t.get("v") for t in node.iterfind("tag")},point)
    labels=[];strokes=[]
    for way in doc.findall("way"):
        tags={a.get("k"):a.get("v") for a in way.findall("tag")}
        pts=[nodes[a.get("ref")] for a in way.findall("nd") if a.get("ref") in nodes]
        if len(pts)<2:continue
        if category(tags):
            if len(pts)>3 and pts[0]==pts[-1]:
                site=Polygon(pts).representative_point()
                if not site.is_empty:add_pin(tags,(round(site.x),round(site.y)))
            else:add_pin(tags,pts[len(pts)//2])
        if tags.get("highway"):strokes.append((pts,tags))
        elif len(pts)>3 and pts[0]==pts[-1]:
            tint="#467174" if tags.get("natural")=="water" else "#48624d" if tags.get("leisure")=="park" else "#4c5959" if tags.get("building") else None
            if tint:draw.polygon(pts,fill=tint)
    font=ImageFont.truetype(str(Path(__file__).resolve().parents[1]/"Assets/Resources/Interface.ttf"),15)
    for pts,t in strokes:
        local=t["highway"] in ("footway","service","path","steps","cycleway")
        draw.line(pts,fill="#738184" if local else "#d4c9ac",width=1 if local else 3)
        if t.get("name") and not local:
            a,b=max(zip(pts,pts[1:]),key=lambda pair:math.dist(*pair))
            labels.append((math.dist(a,b),t["name"],((a[0]+b[0])//2,(a[1]+b[1])//2)))
    # Map pins in the resize window stay useful as the footprint moves.
    mask=Image.new("1",img.size);mask_draw=ImageDraw.Draw(mask)
    for polygon in polygons:
        mask_draw.polygon([screen(v) for v in polygon.exterior.coords],fill=1)
        for hole in polygon.interiors:mask_draw.polygon([screen(v) for v in hole.coords],fill=0)
    pins=[];occupied=[]
    def priority(candidate):
        index,unnamed,title,(x,y)=candidate
        rank=3 if index==0 else index-1
        return (rank+len(ATLAS_KEYS)*unnamed,(x-390)**2+(y-206)**2,title,x,y)
    for index,unnamed,title,(x,y) in sorted(candidates,key=priority):
        if not 12<=x<img.width-12 or not 12<=y<img.height-12 or not mask.getpixel((x,y)):continue
        if any((x-a)**2+(y-b)**2<26**2 for _,_,a,b in pins):continue
        pins.append((index,title,x,y));occupied.append((x-11,y-11,x+11,y+11))
        if len(pins)==26:break
    def overlaps(bounds):
        x0,y0,x1,y1=bounds
        return any(x0<c and x1>a and y0<d and y1>b for a,b,c,d in occupied)
    named=0
    for index,title,x,y in pins:
        if not title or named>=2:continue
        for anchor,pos in (("lm",(x+13,y)),("rm",(x-13,y)),("mb",(x,y-12)),("mt",(x,y+12))):
            bounds=draw.textbbox(pos,title,font=font,anchor=anchor,stroke_width=2)
            if bounds[0]<8 or bounds[2]>img.width-12 or bounds[1]<8 or bounds[3]>img.height-8 or overlaps(bounds):continue
            draw.text(pos,title,font=font,anchor=anchor,fill="#fff3cb",stroke_width=2,stroke_fill="#293637")
            occupied.append(bounds);named+=1
            break
    placed=[];names=set()
    for _,name,(x,y) in sorted(labels,reverse=True):
        if name in names or not 65<x<715 or not 20<y<390:continue
        if any(abs(x-a)<140 and abs(y-b)<31 for a,b in placed):continue
        if overlaps(draw.textbbox((x,y),name,font=font,anchor="mm",stroke_width=2)):continue
        draw.text((x,y),name,font=font,anchor="mm",fill="white",stroke_width=2,stroke_fill="#293637")
        placed.append((x,y));names.add(name)
    if town:
        for g in rings:draw.line([screen(v) for v in g],fill="#46656b",width=2)
        for polygon in parts(official.intersection(core),"Polygon"):
            draw.line([screen(v) for v in polygon.exterior.coords],fill="#edd38f",width=2)
    if not rectangular:
        x,y=screen((0,0))
        if all((x-a)**2+(y-b)**2>12**2 for _,_,a,b in pins):
            draw.ellipse((x-4,y-4,x+4,y+4),fill="#ffcd69")
    if pins:
        atlas_path=Path(__file__).resolve().parents[1]/"Assets/Resources/MapPlaceIcons.png"
        with Image.open(atlas_path) as atlas:
            strip=atlas.resize((19*len(ATLAS_KEYS),19),Image.Resampling.LANCZOS)
        for index,_,a,b in pins:
            tile=strip.crop((index*19,0,(index+1)*19,19))
            img.paste(tile,(a-9,b-9),tile)
    draw.text((755,9),"N",font=font,fill="white")
    img.save(request.with_name("preview.png"))
    request.with_name("preview-boundary.json").write_text(json.dumps(dict(
        scale=scale, centerX=cx,centerZ=cy, points=[dict(x=x,y=z) for x,z in editable],
        defaults=[dict(x=x,y=z) for x,z in default_points],
        minX=limits[0],minZ=limits[1],maxX=limits[2],maxZ=limits[3],
        viewMinX=left,viewMinZ=bottom,viewMaxX=right,viewMaxZ=top,
        rectangular=rectangular)),encoding="utf8")

if __name__=="__main__":
    try:render(Path(sys.argv[1]),tuple(map(float,sys.argv[2:])) if len(sys.argv)>2 else None)
    except Exception as exc:
        Path(sys.argv[1]).with_name("preview-error.txt").write_text(str(exc)[:450],encoding="utf8")
        sys.exit(1)
