"""Index mapped addresses and place open-air business signs on street-facing walls."""
import json
import math
import zlib
import unicodedata
from collections import defaultdict
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont, ImageStat
from urllib.parse import urlparse
from shapely.geometry import LineString, Point
from shapely.geometry.polygon import orient
from shapely.strtree import STRtree
from map_icons import category as map_category
from retail_exteriors import documented_direction, identity as retail_identity


# Typeset interpretations of the venue names, with provenance alongside the OSM data.
FEATURED={
    "Citizens National Bank":("CITIZENS NATIONAL BANK","#a8a496","#676457","https://www.businessinfrederickblog.com/businessinfrederick/2018/1/25/opportunities-on-the-horizon"),
    "ACNB Bank":("ACNB BANK","#e4e1d5","#293d52","https://downtownfrederick.org/item/frederick-county-bank"),
    "Colonial Jewelers":("Colonial Jewelers","#3b403e","#ebe5d6","https://www.colonialjewelers.com/"),
    "Curious Iguana":("curious iguana","#eadb8e","#604078","https://curiousiguana.com/about/"),
    "Dancing Bear Toys":("Dancing Bear Toys and Games","#254d6c","#ffe5a0","https://curiousiguana.com/about/"),
    "Cafe Nola":("Café Nola","#283534","#ede7d3","https://downtownfrederick.org/item/cafe-nola/"),
    "The Trail House":("THE TRAIL HOUSE","#33493b","#f4eace","https://downtownfrederick.org/open/"),
    "Delmonico's":("DELMONICO’S","#343741","#e3d8be","https://www.theoriginaldelmonicos.com/location/the-original-delmonicos/"),
    "Leo's Bagels":("Leo’s Bagels","#6c3129","#fff1d8","https://www.leosbagels.com/"),
}

def name_key(name):
    return "".join(c for c in unicodedata.normalize("NFKC",name).casefold() if c.isalnum())

def matched_mark(item,t,by_name,by_wikidata,marks):
    exact={by_wikidata[q] for q in t.get("brand:wikidata","").split(";") if q in by_wikidata}
    if len(exact)==1:return exact.pop()
    names=(item["name"],t.get("brand",""),t.get("official_name",""),t.get("short_name",""))
    choices={key for name in names for key in by_name.get(name_key(name),())}
    osm=[key for key in choices if item["osm"] in marks[key].get("osm",[])]
    if len(osm)==1:return osm[0]
    host=urlparse(t.get("website") or t.get("contact:website","")).hostname
    if not host:return ""
    host=host.removeprefix("www.")
    if host in ("facebook.com","instagram.com","linktr.ee"):return ""
    verified=[key for key in choices if (urlparse(marks[key]["source"]).hostname or "").removeprefix("www.")==host]
    return verified[0] if len(verified)==1 else ""

def collect(root,res,play,buildings,roads,node_tags,nodes,ways,all_polys,ground,source,ground_plans):
    places=[]; sites=[]; used=set()
    marks_dir=Path(__file__).parent/"BrandMarks"
    marks=json.loads((marks_dir/"sources.json").read_text(encoding="utf8"))
    mark_files={key:marks_dir/(key+".png") for key in marks}
    extra=source/"BrandMarks"
    if extra!=marks_dir and (extra/"sources.json").is_file():
        for key,record in json.loads((extra/"sources.json").read_text(encoding="utf8")).items():
            if key not in marks and key.startswith("Q") and key[1:].isdigit() and (extra/(key+".png")).is_file():
                marks[key]=record;mark_files[key]=extra/(key+".png")
    studies=json.loads((marks_dir.parent/"FacadeEvidence/signs.json").read_text(encoding="utf8"))
    by_name=defaultdict(list)
    for key,v in marks.items():by_name[name_key(v["name"])].append(key)
    by_wikidata={v.get("wikidata",k):k for k,v in marks.items() if v.get("wikidata") or k.startswith("Q")}
    def record(osm,t,p):
        if osm in used:return
        business=bool(t.get("shop") not in (None,"vacant","no") or t.get("craft") or t.get("amenity") in
                      ("restaurant","bar","cafe","bank","pub","pharmacy","fast_food","ice_cream","post_office") or t.get("tourism")=="hotel")
        name=t.get("brand") or t.get("name","") if business else ""
        number=t.get("addr:housenumber","")
        icon=map_category(t)
        title=name or t.get("name","")
        if not name and not number and not icon:return
        if not play.covers(p):return
        used.add(osm)
        address=t.get("addr:full") or " ".join(v for v in (number,t.get("addr:street","")) if v)
        if t.get("addr:unit"):address+=" #"+t["addr:unit"]
        item=dict(osm=osm,name=name,address=address,x=round(p.x,2),z=round(p.y,2))
        if icon:
            item["icon"]=icon
            item["name"]=title
        if t.get("amenity")=="food_court" and "level" in t:item["name"]=t.get("name","")
        if osm=="node/5838729386":
            item.update(name="Amy’s Hallmark Shop",address="7 Hanover Square, Front B",
                        reference="https://ny.allpages.com/new-york/shopping-shopping-services/cards-stationery-giftwrap/card-shops/",
                        occupancy="Documented former-era listing; current suite signage unverified")
        places.append(item)
        if name and t.get("level","0") in ("0","") and t.get("location")!="underground":
            sites.append((item,t,p))
    for key,t in node_tags.items():record("node/"+key,t,Point(nodes[key]))
    for key,(t,refs) in ways.items():
        if not (t.get("addr:housenumber") or t.get("shop") or t.get("amenity") or t.get("tourism")=="hotel" or t.get("craft") or map_category(t)):continue
        points=[nodes[n] for n in refs if n in nodes]
        if len(points)<2:continue
        from shapely.geometry import Polygon
        poly=Polygon(points) if len(points)>3 and points[0]==points[-1] else LineString(points)
        record("way/"+key,t,poly.representative_point())
    for key,t,p in all_polys:
        if t.get("_osm","").startswith("relation/"):record(t["_osm"],t,p.representative_point())
    tree=STRtree([p for _,_,p in buildings])
    walls=STRtree([ground_plans.get(key,p) for key,_,p in buildings]) if ground_plans else tree
    roadsByName=defaultdict(list)
    for _,t,line,_,_ in roads:roadsByName[t.get("name","")].append(line)
    streetTree=STRtree([r[2] for r in roads])
    occupied=[]; labels=[]; layer=[]
    for item,t,poi in sorted(sites,key=lambda s:(s[0]["name"] not in FEATURED,not s[0]["address"],s[0]["osm"])):
        name=item["name"]
        if any(old["name"]==name and Point(old["x"],old["z"]).distance(poi)<32 for old in labels):continue
        ids=tree.query(poi.buffer(3.5))
        if not len(ids):continue
        building=min((buildings[k] for k in ids),key=lambda b:(b[2].distance(poi),b[2].area))
        if building[2].distance(poi)>3.5:continue
        # The parent tower's mailing address need not face this tenant's entrance.
        addr=t.get("addr:street")
        if not item["address"] and addr and building[1].get("addr:housenumber"):
            item["address"]=building[1]["addr:housenumber"]+" "+addr
        lines=[roads[k][2] for k in streetTree.query(building[2].buffer(32))]
        addressed=set(roadsByName.get(addr,[]))
        if not lines:continue
        options=[]
        direction=documented_direction(item["osm"],t)
        ring=list(orient(ground_plans.get(building[0],building[2]),1).exterior.coords)
        for a,b in zip(ring,ring[1:]):
            length=math.dist(a,b)
            if length<2:continue
            dx,dz=(b[0]-a[0])/length,(b[1]-a[1])/length
            nx,nz=dz,-dx
            if direction and nx*direction[0]+nz*direction[1]<.88:continue
            width=min(5.9,length-.36,max(2.1,.18*len(name)+1.15))
            pos=(poi.x-a[0])*dx+(poi.y-a[1])*dz
            if item["osm"]=="way/157797266" and direction and "1700510718" in nodes and "1700510729" in nodes:
                site=LineString([nodes["1700510718"],nodes["1700510729"]])
                if max(LineString([a,b]).distance(Point(pt)) for pt in site.coords)>.45:continue
                pos=LineString([a,b]).project(site.interpolate(20.))
            for off in (0,-width,width,-2*width,2*width):
                along=min(length-width/2-.1,max(width/2+.1,pos+off))
                x,z=a[0]+along*dx,a[1]+along*dz
                face=Point(x,z)
                center=Point(x+nx*.23,z+nz*.23)
                if any(center.distance(p)<(w+width)/2+.18 for p,w in occupied):continue
                # At a corner the postal address may be on the other side of the block.
                # A mapped shop point is stronger evidence than the mailing street alone.
                for road in sorted(lines,key=lambda line:line.distance(face)):
                    dest=road.interpolate(road.project(face));distance=face.distance(dest)
                    if distance>=32:break
                    if distance<=1 or (dest.x-x)*nx+(dest.y-z)*nz<distance*.45:continue
                    ray=LineString([(x+nx*.22,z+nz*.22),dest.coords[0]])
                    if len(walls.query(ray,predicate="intersects")):continue
                    bonus=2 if item["osm"].startswith("node/") else 8
                    score=poi.distance(face)+distance*.35-(bonus if road in addressed else 0)
                    if item["osm"]=="way/157797266" and direction:score+=abs(off)*5
                    options.append((score,center,width,nx,nz,(a,b)))
        if not options:continue
        _,p,width,nx,nz,edge=min(options,key=lambda o:o[0])
        occupied.append((p,width))
        labels.append(item)
        mark=matched_mark(item,t,by_name,by_wikidata,marks)
        if item["osm"]=="node/5838729386":mark="hallmark"
        if building[0]=="278076359" and mark=="Q5880423":mark="express-water"
        if building[0]=="1050341484" and mark=="Q5911596":mark="indigo-water"
        sign=dict(x=round(p.x,3),z=round(p.y,3),y=round(ground.height(building[2].centroid.x,building[2].centroid.y)+(3.34 if name=="ACNB Bank" else 3.15),3),
                  nx=round(nx,6),nz=round(nz,6),w=round(width,3),building=building[0],edge=edge,
                  tenant=name,tenantAddress=item.get("address",""),sourceOsm=item["osm"],
                  mark=mark,kind=t.get("tourism") or t.get("amenity") or t.get("shop","shop"))
        chain=retail_identity(t)
        if chain:sign["retailBrand"]=chain
        if building[0] in ("1050341484","278076359"):
            a,b=edge;span=math.dist(a,b);indigo=building[0]=="1050341484"
            along=.70 if indigo else .30;depth=1.30 if indigo else .19
            sign.update(x=a[0]+(b[0]-a[0])*along+nx*depth,z=a[1]+(b[1]-a[1])*along+nz*depth,
                        w=span*(.51 if indigo else .50),h=.53 if indigo else .80,
                        y=ground.height(building[2].centroid.x,building[2].centroid.y)+(4.62 if indigo else 3.15))
        study=studies.get(item["osm"])
        if (study and study["building"]==building[0] and study["name"].casefold()==name.casefold()
                and nx*study["outward"][0]+nz*study["outward"][1]>.90):
            sign.update(observedArt=study["art"],signReference=study["source"],signDate=study["date"],
                        mount=study["mount"],signBasis=study["observed"])
            if study.get("address"):sign["tenantAddress"]=study["address"]
            item["reference"]=study["source"]
        layer.append(sign)
        if item["osm"]=="node/5838729386":
            sign.update(w=min(5.5,math.dist(*edge)*.55),h=1.04,
                        y=ground.height(building[2].centroid.x,building[2].centroid.y)+3.42)
        if mark:item["logoSource"]=marks[mark]["source"]
    for key,t,poly in buildings:
        if key!="278053480":continue
        from street_fronts import porch_axis
        cx,cz,nx,nz=porch_axis(poly)
        for label,sign in zip(labels,layer):
            if label["name"]!="Delmonico's":continue
            sign.update(x=cx+nx*3.19,z=cz+nz*3.19,nx=nx,nz=nz,w=2.38,h=.36,y=ground.height(poly.centroid.x,poly.centroid.y)+4.46)
    # The carved inscription belongs to the diagonal entry of the former Citizens bank.
    for key,t,poly in buildings:
        if key!="177920959" or t.get("name")!="Citizens Ballroom":continue
        ring=list(orient(poly.simplify(.17,preserve_topology=True),1).exterior.coords)
        for a,b in zip(ring,ring[1:]):
            span=math.dist(a,b)
            if span<4:continue
            nx,nz=(b[1]-a[1])/span,(a[0]-b[0])/span
            if nx>=-.35 or nz<=.32:continue
            x,z=(a[0]+b[0])/2+nx*.12,(a[1]+b[1])/2+nz*.12
            layer.append(dict(x=x,z=z,y=ground.height(poly.centroid.x,poly.centroid.y)+9.62,nx=nx,nz=nz,w=span*.81,h=.63))
            labels.append(dict(name="Citizens National Bank",osm="way/"+key,address=""))
            break
    return places,layer,(labels,mark_files)

def paint_atlas(root,res,layer,context,blades):
    labels,mark_files=context
    labels=labels+[{"name":s["signStudy"]} for s in blades]
    layer=layer+blades
    # Pack dense city blocks inside the runtime's 8192-edge/24 MP image budget.
    count=max(1,len(layer))
    scale=min(1.,math.sqrt(20_000_000/(count*720*110)))
    tw,th=max(1,int(720*scale)),max(1,int(110*scale))
    columns=max(1,min(count,math.ceil(math.sqrt(count*th/tw))))
    rows=math.ceil(count/columns)
    atlas=Image.new("RGBA",(tw*columns,th*max(1,rows)),(0,0,0,0))
    fontpath=root/"Assets/Resources/Interface.ttf"
    fonts={n:ImageFont.truetype(str(fontpath),n) for n in range(12,55,2)}
    marks_dir=Path(__file__).parent/"BrandMarks"
    font_cache={}
    def face_font(path,px):
        key=(path,px)
        if key not in font_cache:font_cache[key]=ImageFont.truetype(str(path),px)
        return font_cache[key]
    for index,(item,sign) in enumerate(zip(labels,layer)):
        name=item["name"]
        bg,ink="#303538","#eeeae0"
        title,bg,ink,source=FEATURED.get(name,(name,bg,ink,""))
        if sign.get("referencePalette") and sign.get("signReference"):
            bg,ink=sign["referencePalette"]
            source=sign["signReference"]
        if source:item.setdefault("reference",source)
        x,y=index%columns*tw,index//columns*th
        # Size text for its physical sign aspect, then pack into identical atlas cells.
        physical=max(180,int(sign["w"]/sign.get("h",.75)*th))
        design=Image.new("RGB",(physical,th),bg);d=ImageDraw.Draw(design)
        # Small sign lettering is typeset on a fascia; the address stays on the map and entrance plaque.
        mark=sign.get("mark")
        art=sign.get("signStudy")
        if art:
            design=Image.open(marks_dir/(art+".png")).convert("RGBA")
            if sign.get("turnPrint"):design=design.transpose(Image.Transpose.ROTATE_90)
        elif mark:
            sign["signBasis"]="matched brand artwork"
            logo=Image.open(mark_files[mark]).convert("RGBA")
            if mark in ("hallmark","indigo-water","express-water","Q487907","Q5310380"):
                design=Image.new("RGBA",(physical,th))
            elif mark!="delmonicos":
                alpha=logo.getchannel("A")
                if alpha.getextrema()[0]==255:back=logo.getpixel((0,0))[:3]
                else:back="#283638" if ImageStat.Stat(logo.convert("L"),alpha).mean[0]>148 else "#f2f0eb"
                design.paste(back,(0,0,physical,th))
            if mark=="hallmark":
                cast=Image.new("RGBA",logo.size,(225,199,145));cast.putalpha(logo.getchannel("A"));logo=cast
            logo.thumbnail((physical-16,th-8),Image.Resampling.LANCZOS)
            target=((physical-logo.width)//2,(th-logo.height)//2)
            if design.mode=="RGBA":design.alpha_composite(logo,target)
            else:design.paste(logo,target,logo)
        elif source:
            font=next((f for n,f in reversed(fonts.items()) if f.getlength(title)<physical-22),fonts[12])
            d.text((physical/2,th/2),title,font=font,fill=ink,anchor="mm")
            sign["signBasis"]="reference palette, typeset name"
        else:
            # Match related paint on a shopfront; reserve reproduced marks for an identity match.
            hue=sign.get("shopPaint")
            seed=zlib.crc32(name.casefold().encode("utf8"))
            if hue not in ("iron","ivory","umber","original"):hue=("iron","ivory","umber","original")[seed%4]
            bg,ink={"ivory":("#d3c7aa","#353730"),"umber":("#594237","#f0dfba"),
                    "iron":("#343736","#ece5ce"),"original":("#394e47","#f0e7cc")}[hue]
            design=Image.new("RGB",(physical,th),bg);d=ImageDraw.Draw(design)
            service=sign.get("kind") in ("convenience","hardware","supermarket","pharmacy","fast_food")
            fontfile=marks_dir/("BarlowCondensed-SemiBold.ttf" if service else "LibreCaslonDisplay-Regular.ttf") if service or seed%3 else fontpath
            if seed%3==1:d.rectangle((4,4,physical-5,th-5),outline=ink,width=max(1,th//72))
            # Fit long names along both axes, including on narrow storefronts.
            font=face_font(fontfile,max(12,int(th*.79)))
            run=font.getlength(title)
            font=face_font(fontfile,max(5,int(font.size*min(1,(physical-22)/max(1,run)))))
            d.text((physical/2,th/2),title,font=font,fill=ink,anchor="mm")
            sign["signBasis"]="mapped name; inferred storefront paint and lettering"
        atlas.paste(design.resize((tw,th),Image.Resampling.LANCZOS),(x,y))
        sign.update(u=(x+1)/atlas.width,v=1-(y+th-1)/atlas.height,uw=(tw-2)/atlas.width,vh=(th-2)/atlas.height)
    atlas.save(res/"Storefronts.png")
    print(f"{len(layer)} printed storefront faces, {sum(bool(s.get('signStudy')) for s in layer)} surveyed sign faces")
