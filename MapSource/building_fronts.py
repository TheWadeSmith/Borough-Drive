"""Join civic and OSM addresses to footprints and typeset entrance plaques."""
import collections
import gzip
import json
import math
from PIL import Image,ImageDraw,ImageFont
from shapely.geometry import Point,LineString
from shapely.geometry.polygon import orient
from shapely.strtree import STRtree

def stock_plaque_mount(portal, point, normal, y, width, height):
    """Move an overlapping number plate to the same door's opaque brick header."""
    if "backing" not in portal:
        return None
    a,b=portal["edge"]
    span=math.dist(a,b)
    dx,dz=(b[0]-a[0])/span,(b[1]-a[1])/span
    nx,nz=dz,-dx
    if nx*normal[0]+nz*normal[1]<.998:
        return None
    offset=(point.x-a[0])*nx+(point.y-a[1])*nz
    axis=(point.x-a[0])*dx+(point.y-a[1])*dz
    left,right=portal["openingM"]
    bottom,head=portal["openingY"]
    if (abs(offset-.095)>.015 or not 0<=axis<=span
            or axis+width*.5+.06<=left or axis-width*.5-.06>=right
            or y+height*.5+.06<=bottom or y-height*.5-.06>=head):
        return None
    low,high,depth=portal["backing"]
    if right-left<width+.16 or high-low<height+.16:
        return None
    u=(left+right)*.5
    return dict(alongM=u,depthM=depth+.012,worldY=low+.08+height*.5)


def bake(root,res,city,origin,scale,buildings,roads,places,play,ground,occupied,source_dir=None,*,
         frontage_plaques=None,stock_portals=None,unmounted_plaques=()):
    polys=[p for _,_,p in buildings]; tree=STRtree(polys)
    entries=[{} for _ in polys]
    address_file=(source_dir or root/"MapSource")/(city+"-addresses.json.gz")
    public=json.loads(gzip.decompress(address_file.read_bytes())) if address_file.exists() else {"records":[]}
    def match(x,z,address,source):
        pt=Point(x,z); ids=tree.query(pt.buffer(4))
        nearby=[i for i in ids if polys[i].distance(pt)<4 and (polys[i].covers(pt) or
                buildings[i][1].get("building") not in ("garage","garages","shed","roof","service"))]
        if not nearby:return
        index=min(nearby,key=lambda i:(polys[i].distance(pt),polys[i].area))
        entries[index].setdefault(address.casefold(),(address,source,pt))
    for ident,num,street,lon,lat in public["records"]:
        match((lon-origin[0])*scale[0],(lat-origin[1])*scale[1],num+" "+street,city+"/address/"+str(ident))
    for p in places:
        if p["address"]:match(p["x"],p["z"],p["address"],p["osm"])
    streetTree=STRtree([r[2] for r in roads])
    records=[]; labels=[]; signs=[]; addresses=0; named=0
    for index,(osm,t,poly) in enumerate(buildings):
        center=poly.representative_point()
        if not play.covers(center):continue
        address=" ".join(v for v in (t.get("addr:housenumber"),t.get("addr:street")) if v)
        if t.get("addr:housenumber"): entries[index][address.casefold()]=(address,"OSM building "+osm,center)
        values=list(entries[index].values())
        # Prefer complete municipal addresses over an isolated OSM street number.
        values.sort(key=lambda a:(" " not in a[0],center.distance(a[2]),a[0]))
        name=t.get("name","")
        rec=dict(osm=osm,x=round(center.x,2),z=round(center.y,2),name=name,
                 use=t.get("building:use") or t["building"],material=t.get("building:material",""),
                 addresses=[{"address":a,"source":s} for a,s,_ in values])
        records.append(rec)
        if not values and not name:continue
        addresses+=bool(values);named+=bool(name)
        if osm in unmounted_plaques:continue
        addr,src,at=values[0] if values else ("","OSM building "+osm,center)
        # Commercial names are displayed on their own entrance fascias. Keep the full
        # register, but give those buildings only a small street-number plate.
        commercial=[s for s in occupied if s.get("building")==osm]
        road=roads[streetTree.nearest(at)][2]
        options=[]
        ring=list(orient(poly,1).exterior.coords)
        for a,b in zip(ring,ring[1:]):
            length=math.dist(a,b)
            if length<1:continue
            dx,dz=(b[0]-a[0])/length,(b[1]-a[1])/length
            nx,nz=dz,-dx
            along=max(.48,min(length-.48,(at.x-a[0])*dx+(at.y-a[1])*dz))
            p=Point(a[0]+along*dx+nx*.095,a[1]+along*dz+nz*.095)
            dest=road.interpolate(road.project(p))
            if (dest.x-p.x)*nx+(dest.y-p.y)*nz<=0:continue
            if len(tree.query(LineString([p,dest]),predicate="intersects")):continue
            options.append((at.distance(p)*.33+p.distance(dest),p,nx,nz,length,(a,b)))
        if options:
            _,p,nx,nz,length,selected_edge=min(options,key=lambda o:o[0])
            plaque_name=name
            plate_height=2.12 if name else 1.7
            mount=None
            with_bad_backing=False
            if commercial:
                plaque_name=""
                # Put the number on the storefront jamb, clear of its glazing and wordmark.
                entry=min(commercial,key=lambda s:p.distance(Point(s["x"],s["z"])))
                if entry.get("tenantAddress"):addr=entry["tenantAddress"]
                if entry.get("mark")=="hallmark":addr="7 Hanover Square"
                a,b=entry["edge"];span=math.dist(a,b)
                nx,nz=(b[1]-a[1])/span,(a[0]-b[0])/span
                u=entry.get("frontageDoorM",(entry["x"]-a[0])*(-nz)+(entry["z"]-a[1])*nx)
                u=min(span-.28,max(.28,u-.92));depth=.095;plate_height=1.62
                if "frontagePlaque" in entry:
                    mount=entry["frontagePlaque"]
                    if mount:
                        u,depth=mount["alongM"],mount["depthM"]
                    else:
                        with_bad_backing=True
                elif osm in ("1050341484","278076359"):
                    u=span*(.70 if osm=="1050341484" else .73);depth=-.07;plate_height=2.61
                p=Point(a[0]-nz*u+nx*depth,a[1]+nx*u+nz*depth)
            elif frontage_plaques and osm in frontage_plaques:
                mount=frontage_plaques[osm]
                a,b=mount["edge"]
                length=math.dist(a,b)
                nx,nz=(b[1]-a[1])/length,(a[0]-b[0])/length
                u,depth=mount["alongM"],mount["depthM"]
                p=Point(a[0]-nz*u+nx*depth,a[1]+nx*u+nz*depth)
            width=min(length-.12, min(4.5,max(1.4,len(plaque_name)*.13)) if plaque_name else .48)
            # Number plaques sit at eye level, separate from commercial fascias.
            h=.66 if plaque_name else .26
            y=ground.height(p.x,p.y)+plate_height
            if mount:
                width,y=mount["widthM"],mount["worldY"]
                h=mount.get("heightM",h)
            elif addr and not (name or commercial) and stock_portals and osm in stock_portals:
                portal=stock_portals[osm]
                if (portal["edge"]==selected_edge
                        and (moved:=stock_plaque_mount(portal,p,(nx,nz),y,width,h)) is not None):
                    a,b=portal["edge"]
                    span=math.dist(a,b)
                    nx,nz=(b[1]-a[1])/span,(a[0]-b[0])/span
                    u,depth=moved["alongM"],moved["depthM"]
                    p=Point(a[0]-nz*u+nx*depth,a[1]+nx*u+nz*depth)
                    y=moved["worldY"]
            sign=dict(x=p.x,y=y,z=p.y,nx=nx,nz=nz,w=width,h=h)
            if not with_bad_backing and (plaque_name or addr):
                signs.append(sign);labels.append((plaque_name,addr,width,h))
                if mount and (extra:=mount.get("extra")):
                    a,b=mount["edge"]
                    u,depth=extra["alongM"],extra["depthM"]
                    w,h=extra["widthM"],extra["heightM"]
                    signs.append(dict(x=a[0]-nz*u+nx*depth,y=extra["worldY"],z=a[1]+nx*u+nz*depth,
                                      nx=nx,nz=nz,w=w,h=h,light=True))
                    labels.append((extra["text"],"",w,h))
        places.append(dict(osm="building/"+osm,x=rec["x"],z=rec["z"],name=name,address=addr))
    columns=16
    tw,board_height=176,56
    th=board_height
    rows=max(1,math.ceil(len(signs)/columns))
    if rows*th>8192 or columns*tw*rows*th>24_000_000:
        columns=max(columns,math.ceil(math.sqrt(len(signs)*th/tw)))
        rows=math.ceil(len(signs)/columns)
        scale=min(1,8192/max(columns*tw,rows*th),math.sqrt(24_000_000/(columns*tw*rows*th)))
        tw=max(4,int(tw*scale));th=max(4,int(th*scale))
    atlas=Image.new("RGB",(columns*tw,rows*th),"#263031")
    fontpath=root/"Assets/Resources/Interface.ttf"
    fonts={s:ImageFont.truetype(str(fontpath),s) for s in range(8,43,2)}
    for i,(sign,(name,address,width,h)) in enumerate(zip(signs,labels)):
        x,y=i%columns*tw,i//columns*th
        light=sign.pop("light",False)
        board=Image.new("RGB",(max(80,round(board_height*width/h)),board_height),"#e2dfd3" if light else "#303736")
        d=ImageDraw.Draw(board); w=board.width; ink="#313631" if light else "#eee1c1"
        d.rectangle((2,2,w-3,board_height-3),outline="#9c998c" if light else "#a59673",width=2)
        title=name if name else address.split(" ")[0]
        font=next((f for s,f in reversed(fonts.items()) if f.getlength(title)<w-9),fonts[8])
        d.text((w/2,19 if name and address else board_height/2),title,font=font,fill=ink,anchor="mm")
        if name and address:
            small=next((fonts[s] for s in (14,12,10,8) if fonts[s].getlength(address)<w-8),fonts[8])
            d.text((w/2,42),address,font=small,fill=ink,anchor="mm")
        atlas.paste(board.resize((tw,th),Image.Resampling.LANCZOS),(x,y))
        sign.update(u=(x+1)/atlas.width,v=1-(y+th-1)/atlas.height,uw=(tw-2)/atlas.width,vh=(th-2)/atlas.height)
    atlas.save(res/"BuildingPlaques.png")
    print(f"{city}: {len(records)} playable buildings, {addresses} addressed, {named} named, {len(signs)} visible entrance plaques")
    return records,signs
