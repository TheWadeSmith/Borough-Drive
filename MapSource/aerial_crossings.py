"""Crosswalk markings and paving read by AI from 3-inch aerial photographs.

OpenStreetMap often records a crossing without saying how it is marked ("yes",
a bare "surface", or nothing). Where the player has set an AI key and Maryland's
three-inch imagery covers the area, each such crossing's aerial crop is shown to
the vision model, which names the marking: zebra bars, a ladder, two edge lines,
a brick or concrete band, or nothing. Sure answers become ordinary crossing tags,
so the same crosswalk rules draw them. Mapped markings always win.
"""
from concurrent.futures import ThreadPoolExecutor
import io
import math
from urllib.parse import urlencode

import numpy as np

TASK = "aerial-crossing"
VERSION = 1
KERB_MARGIN = 1.8      # us_crosswalks reaches this far past the kerb; the check stays on the road.
BAND = 1.3             # Half the width of a paved crosswalk band.
BESIDE = 4.5           # The road surface this far either side stands for plain road.
PAINT_BAND = 3.        # Painted edge lines stand up to this far either side of the mapped crossing.
PAINT_BESIDE = (5.5, 8.5)
ROW = .12              # Half-width of one row scanned for paint along the crossing.
BRICK_REDNESS = 14     # Red minus the mean of green and blue, above the road beside it.
CONCRETE_LIFT = 22     # Brightness above the road beside it.
PAINT_SHARE = .25      # A painted row is this much whiter than any row of the road beside it.
SERVICE = "https://mdgeodata.md.gov/imagery/rest/services/ThreeInch/MD_ThreeInchImagery/ImageServer"
COVERAGE = (-79.51, 37.88, -75.04, 39.73)     # Maryland, west south east north.
METRES_PER_PIXEL = .0762
MAX_PIXELS = 640
LIMIT = 4 * 1024 * 1024
MAX_CROSSINGS = 400
TAGS = {"zebra": {"crossing:markings": "zebra"}, "ladder": {"crossing:markings": "ladder"},
        "lines": {"crossing:markings": "lines"}, "none": {"crossing:markings": "no"},
        "brick": {"crossing:markings": "surface", "surface": "brick"},
        "concrete": {"crossing:markings": "surface", "surface": "concrete", "_aerial": "yes"}}

PROMPT = """This is a top-down aerial photograph with north at the top, {width:.0f} m across.
A pedestrian crossing runs across a road through the centre of the image, from about
[{ax:.2f}, {ay:.2f}] to [{bx:.2f}, {by:.2f}] (fractions of the image width and height,
measured from the top-left corner). Say how that one crossing is marked on the road:
- "zebra": wide white bars side by side across the road, each bar parallel to the traffic
- "ladder": the same bars between two white lines along the crossing's edges
- "lines": only two white lines along the crossing's edges, nothing between them
- "brick": a band of brick or paver blocks across the road, with or without edge lines
- "concrete": a band of pale concrete across an asphalt road
- "none": no marking and no special paving there
Set "sure" to false if trees, shadows, vehicles or blur hide it, or if you cannot tell
which crossing is meant. Answer in json only, like:
{{"crossing": "ladder", "sure": true}}"""


def covered(origin, scale, sites):
    west, south, east, north = COVERAGE
    lon, lat = origin
    return west < lon < east and south < lat < north and any(True for _ in sites)


def window(site):
    """(x0, z0, x1, z1) district metres and pixel size of a crossing's crop."""
    x, z = site.location
    half = min(14., max(4., site.reach)) + 2.
    side = min(MAX_PIXELS, round(2 * half / METRES_PER_PIXEL))
    return (x - half, z - half, x + half, z + half), side


def _ends(site, box, trim=0.):
    """The crossing's two ends as fractions of the crop, trimmed by metres."""
    x0, z0, x1, z1 = box
    ax, az = site.axis
    x, z = site.location
    reach = max(.5, min(site.reach, (x1 - x0) / 2 - .5) - trim)
    frac = lambda px, pz: ((px - x0) / (x1 - x0), (z1 - pz) / (z1 - z0))
    return frac(x - ax * reach, z - az * reach), frac(x + ax * reach, z + az * reach)


def prompt(site, box):
    a, b = _ends(site, box)
    return PROMPT.format(width=box[2] - box[0], ax=a[0], ay=a[1], bx=b[0], by=b[1])


def _strip(shape, a, b, shift, half):
    """Mask of a band of half-width `half` (pixels) along a-b, moved `shift` pixels sideways."""
    from PIL import Image, ImageDraw
    h, w = shape
    (ax, ay), (bx, by) = (a[0] * w, a[1] * h), (b[0] * w, b[1] * h)
    length = math.hypot(bx - ax, by - ay) or 1.
    nx, ny = -(by - ay) / length, (bx - ax) / length
    corners = [(ax + nx * (shift - half), ay + ny * (shift - half)), (bx + nx * (shift - half), by + ny * (shift - half)),
               (bx + nx * (shift + half), by + ny * (shift + half)), (ax + nx * (shift + half), ay + ny * (shift + half))]
    mask = Image.new("L", (w, h), 0)
    ImageDraw.Draw(mask).polygon(corners, fill=1)
    return np.asarray(mask, bool)


def measure(image, site, box):
    """How the crosswalk band differs from the plain road either side of it, or None."""
    a, b = _ends(site, box, KERB_MARGIN)
    per_metre = image.shape[1] / (box[2] - box[0])
    rgb = image.astype(float)
    light = rgb.mean(axis=2)
    lit = light > 55  # Building shadows hide paving and paint alike.
    white = (light > 175) & (rgb.max(axis=2) - rgb.min(axis=2) < 45)
    def stats(mask, least=40):
        mask = mask & lit
        if mask.sum() < least:
            return None
        pixels = rgb[mask]
        return pixels[:, 0].mean() - pixels[:, 1:].mean(), light[mask].mean(), white[mask].mean()
    strip = lambda shift, half: _strip(image.shape[:2], a, b, shift * per_metre, half * per_metre)
    band = stats(strip(0, BAND))
    sides = [v for v in (stats(strip(s * BESIDE, BAND)) for s in (-1, 1)) if v]
    def whitest(offsets):
        rows = [stats(strip(o, ROW), 8) for o in offsets]
        rows = [r[2] for r in rows if r]
        return max(rows) if rows else None
    inside = whitest(np.arange(-PAINT_BAND, PAINT_BAND + .01, ROW * 1.25))
    outside = whitest([s * o for s in (-1, 1) for o in np.arange(*PAINT_BESIDE, ROW * 1.25)])
    if band is None or not sides or inside is None or outside is None:
        return None
    road = np.mean(sides, axis=0)
    return dict(redness=band[0] - road[0], bandRedness=band[0], lift=band[1] - road[1], paint=inside - outside)


def decide(answer, measured):
    """Crossing tags when the photo's pixels agree with a sure answer, or None.

    Pixels settle the paving material: a reddish band is brick, a bright grey band
    concrete. Paint needs more white in the band than on the road beside it."""
    found = answer_tags(answer)
    if found is None or measured is None:
        return None
    style = answer["crossing"]
    brick = measured["redness"] > BRICK_REDNESS and measured["bandRedness"] > BRICK_REDNESS
    concrete = not brick and measured["lift"] > CONCRETE_LIFT and measured["redness"] < BRICK_REDNESS / 2
    if style in ("brick", "concrete"):
        return TAGS["brick"] if brick else TAGS["concrete"] if concrete else None
    if brick:
        return TAGS["brick"]  # A brick band with painted edges reads as lines; the bricks show more.
    if style == "none":
        return found if measured["paint"] < PAINT_SHARE / 2 and not concrete else None
    return found if measured["paint"] > PAINT_SHARE else None


def crop_url(box, side, origin, scale):
    x0, z0, x1, z1 = box
    lon = lambda x: origin[0] + x / scale[0]
    lat = lambda z: origin[1] + z / scale[1]
    bbox = ",".join(f"{v:.9f}" for v in (lon(x0), lat(z0), lon(x1), lat(z1)))
    return SERVICE + "/exportImage?" + urlencode(dict(
        bbox=bbox, bboxSR=4326, imageSR=4326, size=f"{side},{side}", format="jpg", bandIds="0,1,2",
        interpolation="RSP_BilinearInterpolation", adjustAspectRatio="false", f="image"))


def _photo(raw, side):
    """The crop as an RGB array, or None when it is empty, blank or the wrong size."""
    from PIL import Image
    with Image.open(io.BytesIO(raw)) as im:
        if im.size != (side, side):
            return None
        rgb = np.asarray(im.convert("RGB"))
    return rgb if rgb.std() > 6 else None   # Outside the imagery the service returns a flat fill.


def fetch_crop(url, side, activity):
    from area_downloads import ServiceError, cache_entry, cached, fetch, save_cache
    entry = cache_entry(url)
    saved = cached(entry, 30, max_bytes=LIMIT)
    try:
        raw = saved[0] if saved else fetch(url, LIMIT, 12, activity)
        image = _photo(raw, side)
    except (ServiceError, OSError, ValueError):
        return None
    if image is not None and not saved:
        save_cache(entry, raw, {"name": "Maryland iMAP Three Inch Imagery"})
    return image


def answer_tags(answer):
    """Crossing tags for a sure answer, or None."""
    if not isinstance(answer, dict) or answer.get("sure") is not True:
        return None
    return TAGS.get(answer.get("crossing"))


def read(sites, origin, scale, activity=print, *, ai=None, fetch=None):
    """Tags {node: {...}} for unsettled crossings the AI is sure about, and a report."""
    from ai_vision import shared
    ai = ai or shared()
    report = dict(asked=0, sure=0, noImage=0, answers={})
    wanted = [s for s in sites if not s.settled][:MAX_CROSSINGS]
    if not ai.enabled or not wanted or not covered(origin, scale, wanted):
        return {}, report
    fetch = fetch or (lambda url, side: fetch_crop(url, side, activity))
    crops = []
    for site in wanted:
        box, side = window(site)
        crops.append((site, box, side, crop_url(box, side, origin, scale)))
    with ThreadPoolExecutor(8) as pool:
        images = list(pool.map(lambda c: fetch(c[3], c[2]), crops))
    jobs = []
    for (site, box, _, _), image in zip(crops, images):
        if image is None:
            report["noImage"] += 1
            continue
        jobs.append((site, box, image, ai.submit(TASK, VERSION, prompt(site, box), image, max_tokens=200)))
    tags = {}
    report["checked"] = {}
    for site, box, image, job in jobs:
        try:
            answer = job.result()
        except Exception:  # One failed request must not stop the build.
            answer = None
        report["asked"] += 1
        style = answer.get("crossing") if answer_tags(answer) else "unsure"
        report["answers"][style] = report["answers"].get(style, 0) + 1
        found = decide(answer, measure(image, site, box)) if style != "unsure" else None
        if found:
            kept = next(k for k, v in TAGS.items() if v == found)
            report["checked"][kept] = report["checked"].get(kept, 0) + 1
            tags[site.node] = found
            report["sure"] += 1
    return tags, report


def apply(node_tags, readings):
    """A new tag table with the AI readings folded into each crossing node's tags."""
    return {**node_tags, **{n: {**node_tags.get(n, {}), **t} for n, t in readings.items()}}
