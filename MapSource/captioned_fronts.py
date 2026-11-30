"""Discover address-captioned architectural photographs and measure upper brick fields.

No source photograph is used as a texture. Only near-frontal, repeated upper
window rows with masonry evidence in separate piers qualify for this path.
"""
from collections import Counter, defaultdict
from concurrent.futures import ThreadPoolExecutor
import gzip
import html
import json
import math
import re
from urllib.parse import urlencode, urlsplit

import cv2
import numpy as np
from shapely.geometry import Point
from shapely.strtree import STRtree

from area_downloads import cache_entry, cached, fetch, save_cache, ServiceError
from facade_records import address_key


def plain(text):
    return html.unescape(re.sub('<[^>]+>', '', text)).strip()


def download(url, cap, revision=""):
    if urlsplit(url).hostname not in ('commons.wikimedia.org', 'thumb.wikimedia.org', 'upload.wikimedia.org'):
        return None
    path = cache_entry(url+"|"+revision if revision else url)
    prior = cached(path, 14)
    if prior:
        return prior[0]
    try:
        data = fetch(url, cap, 8, lambda _: None)
    except ServiceError:
        return None
    save_cache(path, data, {'url': url})
    return data


def discover(folder, city, request, origin, scale, buildings, roads, survey, signs=()):
    town = (request.get('municipality') or request.get('region', '').split(',')[0]).strip()
    if not town or request.get('localPhotosOnly'):
        return {}
    road_names = {address_key('', t['name']).strip(): t['name'] for _, t, _, _, _ in roads if t.get('name')}
    owners = defaultdict(set)
    for key, tags, _ in buildings:
        if tags.get('addr:housenumber') and tags.get('addr:street'):
            owners[address_key(tags['addr:housenumber'], tags['addr:street'])].add(key)
    file = folder / (city + '-addresses.json.gz')
    if file.exists():
        shells = [(k,p) for k,t,p in buildings if t.get('building') not in ('roof','shed','garage','garages')]
        lookup = STRtree([p for _,p in shells])
        for _, number, street, lon, lat in json.loads(gzip.decompress(file.read_bytes()))['records']:
            point = Point((lon-origin[0])*scale[0], (lat-origin[1])*scale[1])
            ids = lookup.query(point,predicate='within')
            if len(ids) == 1:
                owners[address_key(number,street)].add(shells[ids[0]][0])
    frequency = Counter()
    for address, keys in owners.items():
        _, _, street = address.partition(' ')
        if street not in road_names or len(keys) != 1:
            continue
        commercial = any('Commercial' in survey.rows[i].get('use','') for i in survey.by_address.get(address, ()))
        frequency[street] += 4 if commercial else 1

    def search(street):
        name = road_names[street]
        params = dict(action='query',generator='search',gsrnamespace=6,gsrlimit=35,
                      gsrsearch='"'+name.rsplit(' ',1)[0]+'" '+request.get('region',town).replace(',', ' '),
                      prop='imageinfo',iiprop='extmetadata|url|sha1',iiurlwidth=1280,format='json')
        raw = download('https://commons.wikimedia.org/w/api.php?'+urlencode(params), 2_500_000)
        try:
            pages = json.loads(raw or b'{}').get('query',{}).get('pages',{}).values()
        except (ValueError, AttributeError):
            return []
        hits = []
        for page in pages:
            info = (page.get('imageinfo') or [{}])[0]
            meta = info.get('extmetadata',{})
            def field(key):
                return plain(meta.get(key,{}).get('value',''))
            desc = field('ImageDescription')
            match = re.match(r'^([0-9]+[A-Za-z]?)\s+([^,]+),\s*([^,]+),', desc)
            if not match or match[3].casefold()!=town.casefold() or address_key('',match[2]).strip()!=street:
                continue
            number = match[1]
            title = page.get('title','').removeprefix('File:')
            title_address = address_key('', re.split(r'\s+'+re.escape(town)+r'\b',title,flags=re.I)[0]).strip()
            address = address_key(number, match[2])
            if title_address != address or len(owners.get(address,()))!=1 or re.search(r'\b(interior|rear|backyard|side view)\b',desc+' '+title,re.I):
                continue
            license = field('LicenseShortName')
            if license not in ('CC BY-SA 4.0','CC BY 4.0','CC0','Public domain') or not field('DateTimeOriginal'):
                continue
            try:
                cam = [(float(field('GPSLongitude'))-origin[0])*scale[0],(float(field('GPSLatitude'))-origin[1])*scale[1]]
            except ValueError:
                continue
            if info.get('thumburl'):
                hits.append((next(iter(owners[address])),dict(address=address,street=name,page=info['descriptionurl'],
                            date=field('DateTimeOriginal'),author=field('Artist'),license=license,
                            revision=info.get('sha1',''),licenseURL=field('LicenseUrl'),image=info['thumburl'],camera=cam)))
        return hits

    out = defaultdict(list)
    with ThreadPoolExecutor(max_workers=2) as pool:
        for hits in pool.map(search, sorted(frequency,key=lambda s:(-frequency[s],s))[:4]):
            for key,obs in hits:
                out[key].append(obs)
    return resolve_lettering(out, signs, owners, road_names)


def signed_front(sign, camera):
    a,b=sign['edge'];span=math.dist(a,b)
    if span<3:return False
    dx,dz=(b[0]-a[0])/span,(b[1]-a[1])/span
    x,z=camera[0]-(a[0]+b[0])/2, camera[1]-(a[1]+b[1])/2
    normal=x*dz-z*dx
    return 4<normal<55 and abs(x*dx+z*dz)<normal*.26


def read_words(obs):
    import os
    import subprocess
    import tempfile
    from pathlib import Path
    if os.name!='nt':return []
    path=cache_entry('storefront-ocr-v1|'+obs['image']+'|'+obs['revision'])
    prior=cached(path,7)
    if prior:return json.loads(prior[0])
    raw=download(obs['image'],4_000_000,obs['revision'])
    if not raw:return []
    image=cv2.imdecode(np.frombuffer(raw,np.uint8),cv2.IMREAD_COLOR)
    if image is None:return []
    h,w=image.shape[:2]
    lower=image[int(h*.53):int(h*.91)]
    if lower.size==0:return []
    with tempfile.TemporaryDirectory() as folder:
        crop=Path(folder)/'front.png'
        if not cv2.imwrite(str(crop),cv2.resize(lower,None,fx=2,fy=2,interpolation=cv2.INTER_CUBIC)):
            return []
        script=Path(__file__).with_name('read_storefront.ps1')
        shell=Path(os.environ['SystemRoot'])/'System32/WindowsPowerShell/v1.0/powershell.exe'
        try:
            result=subprocess.run([str(shell),'-NoProfile','-NonInteractive','-File',str(script),str(crop.resolve())],
                                  capture_output=True,timeout=7,creationflags=subprocess.CREATE_NO_WINDOW)
        except (OSError,subprocess.TimeoutExpired):
            return []
    if result.returncode:return []
    words=re.findall(r'[^\W_]+',result.stdout.decode('utf8',errors='replace').casefold())
    save_cache(path,json.dumps(words).encode(),{'source':obs['page']})
    return words


def confirms_name(name,words):
    generic={'restaurant','market','kitchen','coffee','bakery','grill','store','house','street','hotel','food','salon','pizza','shop','cafe','the','and'}
    for token in re.findall(r'[^\W\d_]+',name.casefold()):
        if len(token)<5 or token in generic:continue
        if token in words:return True
        # OCR sometimes merges a suffix or clips the initial. Require two
        # different readings of the same distinctive word in that case.
        variants={w for w in words if len(w)>=4 and abs(len(w)-len(token))==1
                  and (w in (token[:-1],token[1:]) or token in (w[:-1],w[1:]))}
        if len(variants)>=2:return True
    return False


def resolve_lettering(captions, signs, owners, road_names):
    result=defaultdict(list)
    for caption_key, items in captions.items():
        for obs in items:
            candidates=[]
            for sign in signs:
                raw=sign.get('tenantAddress','').split(maxsplit=1)
                if len(raw)!=2 or not signed_front(sign,obs['camera']):continue
                address=address_key(*raw)
                if road_names.get(address.partition(' ')[2])!=obs['street'] or owners.get(address)!={sign['building']}:
                    continue
                candidates.append((sign,address))
            if candidates and all(sign['building']!=caption_key for sign,_ in candidates):
                words=read_words(obs)
                matches={(sign['building'],address,sign['tenant']) for sign,address in candidates if confirms_name(sign['tenant'],words)}
                if len(matches)==1:
                    key,address,name=matches.pop()
                    result[key].append(dict(obs,captionAddress=obs['address'],address=address,
                                       matchedBusiness=name,recognizedWords=words,registration='street-facing camera, visible business lettering and unique mapped tenant address'))
                    continue
            result[caption_key].append(obs)
    return result


def window_rows(gray):
    """Require two nearly level rows with matching jamb axes and heights."""
    height,width = gray.shape
    candidates = []
    gray=cv2.GaussianBlur(gray,(5,5),1.0)
    for level in (50,60,70,80,90,100,110):
        mask = cv2.morphologyEx(np.uint8(gray<level),cv2.MORPH_CLOSE,np.ones((9,5),np.uint8))
        for c in cv2.findContours(mask,cv2.RETR_LIST,cv2.CHAIN_APPROX_SIMPLE)[0]:
            x,y,w,h = cv2.boundingRect(c)
            if (.025*width<w<.14*width and .045*height<h<.24*height and .30<w/h<.99
                    and .08*height<y<.69*height and mask[y:y+h,x:x+w].mean()>.40):
                candidates.append((x,y,w,h))
    rows = []
    for x,y,w,h in candidates:
        peers = sorted((v for v in candidates if abs(v[1]-y)<h*.09 and .84<h/v[3]<1.17 and .8<w/v[2]<1.24),key=lambda v:v[0])
        row = []
        for v in peers:
            if not row or v[0]>row[-1][0]+w*.8:
                row.append(v)
        if len(row)<3:
            continue
        gaps=np.diff([v[0]+v[2]/2 for v in row])
        if np.ptp(gaps) < .22*np.mean(gaps) and row[-1][0]-row[0][0]>.4*width:
            rows.append(row)
    pairs=[]
    for a in rows:
        for b in rows:
            if len(a)==len(b) and a[0][3]*1.22 < b[0][1]-a[0][1] < a[0][3]*2.7 and all(abs(x[0]-y[0])<.22*x[2] for x,y in zip(a,b)):
                pairs.append((a,b))
    return max(pairs,key=lambda p:(len(p[0]),sum(v[3] for row in p for v in row)),default=None)


def measure(image, span):
    pixels=cv2.imdecode(np.frombuffer(image,np.uint8),cv2.IMREAD_COLOR)
    if pixels is None or pixels.shape[1]<800:
        return None
    h,w=pixels.shape[:2]
    pixels=cv2.resize(pixels,(1280,round(1280*h/w)),interpolation=cv2.INTER_AREA)
    gray=cv2.cvtColor(pixels,cv2.COLOR_BGR2GRAY)
    rows=window_rows(gray)
    if not rows:
        return None
    centers=[x+w/2 for x,y,w,h in rows[0]]
    pitch=float(np.median(np.diff(centers)))
    left,right=centers[0]-pitch/2,centers[-1]+pitch/2
    if left<0 or right>1280 or not .65< (right-left)/1280 <.99:
        return None
    ppm=(right-left)/span
    samples=[]
    for row in rows:
        for a,b in zip(row,row[1:]):
            x,y,w,h=a
            l=int(x+w+.16*(b[0]-x-w)); r=int(b[0]-.16*(b[0]-x-w))
            top=int(y+h*.14);bottom=int(y+h*.87)
            patch=gray[top:bottom,l:r].astype(float)
            if min(patch.shape)<18:continue
            # Bed joints line up across a pier. Head joints create narrow,
            # intermittent vertical breaks between those continuous courses.
            dy=np.diff(patch.mean(axis=1));dy-=dy.mean()
            low=max(3,round(ppm*.048));high=min(len(dy)//4,round(ppm*.115))
            if high<low:continue
            def corr(a,b):
                return float(np.vdot(a,b)/max(1.,np.linalg.norm(a)*np.linalg.norm(b)))
            period=max(range(low,high+1),key=lambda k:corr(dy[:-k],dy[k:]))
            score=corr(dy[:-period],dy[period:])
            dx=np.diff(patch,axis=1)
            same=corr(dx[:-period],dx[period:])
            if score<.19 or np.std(dy)<.9 or np.std(dx)<1.8 or same>.60:continue
            samples.append((period/ppm, np.median(pixels[top:bottom,l:r],axis=(0,1))[::-1], [l,top,r,bottom],score))
    if len(samples)<3:return None
    periods=np.array([s[0] for s in samples])
    good=[s for s in samples if abs(s[0]-np.median(periods))<.018]
    if len(good)<3:return None
    color=np.median([s[1] for s in good],axis=0)
    if np.min(color)<130 or np.ptp(color)>50:return None
    return dict(rows=rows,left=left,right=right,paint=[int(v) for v in color],
                courseM=round(float(np.median([s[0] for s in good])),3),samples=[s[2] for s in good],
                pixelWidth=1280,confidence='moderate; one address-captioned frontal view and independent masonry record',
                inferred='wall margins, absolute window heights, recess depth and painted surface response')

def apply(candidates, edge, street_lines, wall_record, upper, group, face):
    from shapely.geometry import LineString, box
    from shapely.ops import unary_union
    from measured_elevation import Front
    from facade_records import surface

    if surface(wall_record.get('wall',''))!='brick' or upper<6.7 or not candidates:
        return None
    if len({item["address"] for item in candidates})!=1:
        return None
    axis=LineString(edge)
    span=axis.length
    a,b=edge
    nx,nz=(b[1]-a[1])/span,(a[0]-b[0])/span
    mid=axis.centroid
    for obs in sorted(candidates,key=lambda item:item['date'],reverse=True):
        cx,cz=obs['camera']
        normal=(cx-mid.x)*nx+(cz-mid.y)*nz
        lateral=abs((cz-mid.y)*nx-(cx-mid.x)*nz)
        if not (2<normal<100 and lateral<normal*.48):
            continue
        if not any(name==obs['street'] and line.distance(mid)<24 and
                   (lambda p:(p.x-mid.x)*nx+(p.y-mid.y)*nz>.82*line.distance(mid))(line.interpolate(line.project(mid)))
                   for name,line in street_lines):
            continue
        # Cache resolved measurements including negative results. Physical scale
        # and image revision are part of the key. Refresh with the raw imagery.
        path=cache_entry('captioned-brick-v1|'+obs['image']+'|'+obs['revision']+'|'+format(span,'.4f'))
        prior=cached(path, 7)
        if prior:
            fit=json.loads(prior[0])
        else:
            raw=download(obs['image'],4_000_000,obs['revision'])
            if not raw:continue
            fit=measure(raw,span)
            save_cache(path,json.dumps(fit).encode(),{'source':obs['page']})
        if not fit:continue
        # Preserve the independently surveyed eave and the existing shop level.
        # Margins are inferred from the bay pitch and gaps between storeys.
        rows=fit['rows']
        gap=float(np.median([b[1]-a[1]-a[3] for a,b in zip(*rows)]))
        y0=min(v[1] for v in rows[0])-.85*gap
        y1=max(v[1]+v[3] for v in rows[1])+.29*gap
        def height(y):return upper-(upper-3.68)*(y-y0)/(y1-y0)
        openings=[]
        axes=np.array([[x+w*.5 for x,y,w,h in row] for row in rows])
        shared_axes=np.median(axes,axis=0)
        for row in rows:
            widths=np.array([v[2] for v in row])
            heights=np.array([v[3] for v in row])
            tops=np.array([v[1] for v in row])
            for i,(x,y,w,h) in enumerate(row):
                center=x+w*.5
                if np.ptp(axes[:,i])<.075*np.median(widths):center=shared_axes[i]
                if np.ptp(widths)<.09*np.median(widths):w=float(np.median(widths))
                if np.ptp(heights)<.09*np.median(heights):h=float(np.median(heights))
                if np.ptp(tops)<.06*np.median(heights):y=float(np.median(tops))
                x=center-w*.5
                l=(x-fit['left'])*span/(fit['right']-fit['left'])
                r=l+w*span/(fit['right']-fit['left'])
                openings.append((l,height(y+h),r,height(y)))
        if any(r-l<.40 or hi-lo<.65 for l,lo,r,hi in openings):continue
        front=Front(edge,group,face)
        key='paintedbrick'+bytes(fit['paint']).hex()
        brick=front.finish(key)
        # 24 courses per 1.92 metre tile.
        def scaled(g,pts,uv,*args):
            return face(g,pts,[(u*.08/fit['courseM'],v*.08/fit['courseM']) for u,v in uv],*args)
        brick.emit=scaled
        field=box(0,3.68,span,upper).difference(unary_union([box(*bounds) for bounds in openings]))
        brick.fill(field,.135,(255,255,255))
        trim=tuple(max(0,c-22) for c in fit['paint'])
        for l,lo,r,hi in openings:
            for start,end in [((l,lo),(l,hi)),((r,hi),(r,lo)),((l,hi),(r,hi))]:
                brick.face([(*start,.135),(*start,.032),(*end,.032),(*end,.135)],(255,255,255),0)
            front.pane(l,r,lo,hi,.023,(62,78,79))
            front.shelf(l-.05,r+.05,lo-.05,lo+.02,.185,.032,trim)
            for x in (l,r-.035):front.pane(x,x+.035,lo,hi,.041,trim)
            front.pane(l,r,(lo+hi)*.5-.021,(lo+hi)*.5+.021,.043,trim)
        return dict(**obs,**fit,edge=edge,assessment=wall_record.get('source'),assessmentWall=wall_record['wall'],
                    material=key,windowBoundsM=[[round(v,3) for v in bounds] for bounds in openings],renderedWindows=len(openings),scope='upper street face only',
                    measured='separate aligned dark openings and repeating bed joints across masonry piers')
    return None
