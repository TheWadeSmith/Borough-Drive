"""Find Commons photo references by address without assuming a camera pose."""
from datetime import date
from html import unescape
from io import BytesIO
import json
import math
import re
from urllib.parse import urlencode, urlsplit

from PIL import Image

from facade_records import address_key


def clean(value):
    if not isinstance(value, str):
        return ''
    value = re.sub(r'<div\b[^>]*display:\s*none[^>]*>.*?</div>', '', value, flags=re.I | re.S)
    return ' '.join(unescape(re.sub('<[^>]+>', ' ', value)).split())


def known_url(url, hosts):
    if not isinstance(url, str):
        return False
    try:
        parts = urlsplit(url)
        return (parts.scheme == 'https' and parts.hostname in hosts and not parts.username
                and not parts.password and parts.port in (443, None))
    except ValueError:
        return False


def camera_location(page):
    """Only Commons camera-position templates establish the camera location."""
    revisions = page.get('revisions')
    if not isinstance(revisions, list) or not revisions or not isinstance(revisions[0], dict):
        return None
    slots = revisions[0].get('slots')
    main = slots.get('main') if isinstance(slots, dict) else None
    text = main.get('*', '') if isinstance(main, dict) else ''
    if not isinstance(text, str):
        return None
    text = re.sub(r'<!--.*?-->', '', text, flags=re.S)
    matches = re.findall(r'\{\{\s*location(?:[ _]dec)?\s*\|([^{}]*)\}\}', text, flags=re.I)
    if len(matches) != 1:
        return None
    fields = [v.strip() for v in matches[0].split('|')]
    try:
        if len(fields) >= 8 and fields[3].upper() in ('N','S') and fields[7].upper() in ('E','W'):
            def dms(parts):
                degree,minute,second = map(float,parts[:3])
                if degree < 0 or not (0 <= minute < 60 and 0 <= second < 60):
                    raise ValueError()
                return (degree + minute/60 + second/3600) * (-1 if parts[3].upper() in ('S','W') else 1)
            lat,lon = dms(fields),dms(fields[4:])
        else:
            lat,lon = map(float,fields[:2])
        return (lon,lat) if -180 <= lon <= 180 and -90 <= lat <= 90 else None
    except ValueError:
        return None


def reference(page, town, owners):
    if not isinstance(page, dict):
        return None
    infos = page.get('imageinfo')
    if not isinstance(infos, list) or not infos or not isinstance(infos[0], dict):
        return None
    info = infos[0]
    meta = info.get('extmetadata')
    if not isinstance(meta, dict) or info.get('mime') != 'image/jpeg':
        return None
    def field(key):
        item = meta.get(key)
        return clean(item.get('value')) if isinstance(item, dict) else ''
    license_name = field('LicenseShortName')
    author = field('Artist')
    if license_name not in ('Public domain', 'CC0', 'CC BY 4.0', 'CC BY-SA 4.0') or (license_name.startswith('CC BY') and not author):
        return None
    title = clean(page.get('title')).removeprefix('File:')
    caption = field('ObjectName')
    description = field('ImageDescription')
    content = ' '.join((title, caption, description))
    if re.search(r'\b(interior|rear|floor\s+plan|drawing|blueprint|engraving|lithograph|lobby|room|fixture|detail|backyard)\b', content, re.I):
        return None
    # Anchor the entire address clause: never split a house-number range.
    address_pattern = re.compile(r'(?:^|,\s*)(\d+[a-z]?)\s+([^,;()]{1,90}?)(?:\s*\([^)]*\))?,\s*'
                                 + re.escape(town) + r'(?=\s+\d|,|\.|$)', re.I)
    addresses = {address_key(match[1], match[2]) for text in (title, caption, description)
                 for match in address_pattern.finditer(text)}
    if len(addresses) != 1:
        return None
    address = addresses.pop()
    keys = owners.get(address, ())
    if len(keys) != 1:
        return None
    page_url = info.get('descriptionurl')
    preview = info.get('thumburl')
    if not known_url(page_url, {'commons.wikimedia.org'}) or not known_url(preview, {'thumb.wikimedia.org','upload.wikimedia.org'}):
        return None
    original_date = field('DateTimeOriginal')
    year = re.search(r'\b(1[89]\d{2}|20\d{2})\b', original_date)
    historical = int(year[1]) < date.today().year - 25 if year else None
    exterior = bool(re.search(r'\b(exterior|street view|front elevation|front view|façade|facade)\b|\(front\).*elevations?', content, re.I))
    return dict(building=str(next(iter(keys))), address=address, page=page_url, preview=preview,
                revision=info.get('sha1',''), caption=(caption or description or title)[:750], author=author[:500],
                license=license_name, licenseURL=field('LicenseUrl'), catalogueDate=original_date[:120] or None,
                captureDate=None,
                historical=historical, view='captioned exterior' if exterior else 'unclassified',
                registration='address only', geometryApplied=False)


def discover_references(request, origin, town, owners, download):
    radius = max(100, min(10000, math.ceil(math.hypot(request.get('width',1500),request.get('depth',1500)) / 2)))
    params = dict(action='query',generator='geosearch',ggsnamespace=6,
                  ggscoord=f'{origin[1]:.6f}|{origin[0]:.6f}',ggsradius=radius,ggslimit=50,
                  prop='imageinfo',iiprop='url|sha1|mime|extmetadata',iiurlwidth=512,format='json')
    raw = download('https://commons.wikimedia.org/w/api.php?'+urlencode(params), 1_500_000)
    result = dict(provider='Wikimedia Commons',status='provider unavailable',pagesChecked=0,
                  references=[],previewsDecoded=0)
    try:
        query = json.loads(raw) if raw else {}
        pages = (query.get('query') or {}).get('pages', {})
        if not raw or not isinstance(pages, dict) or 'error' in query or not ('query' in query or 'batchcomplete' in query):
            return result
    except (AttributeError, TypeError, ValueError):
        return result
    result.update(status='complete',pagesChecked=len(pages))
    matches = [item for page in pages.values() if (item := reference(page, town, owners))]
    # Spread the preview budget across subjects; archive series often contain
    # dozens of detail images filed at a single location.
    matches.sort(key=lambda item:(item['view']!='captioned exterior',item['historical'] is not False,item['page']))
    seen = set()
    for item in matches:
        if item['building'] in seen:
            continue
        seen.add(item['building'])
        result['references'].append(item)
        if len(result['references']) <= 2:
            raw_image = download(item['preview'], 700_000, item['revision'])
            if raw_image:
                try:
                    with Image.open(BytesIO(raw_image)) as image:
                        if image.format == 'JPEG' and max(image.size) <= 1600:
                            image.load()
                            item['previewPixels'] = list(image.size)
                            result['previewsDecoded'] += 1
                except (OSError, ValueError, Image.DecompressionBombError):
                    pass
        if len(result['references']) == 16:
            break
    return result
