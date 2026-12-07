"""Building fronts read by AI from the straightened wall photograph.

survey_parts measures openings and paint where two photographs agree. Trees, parked
vans and poor light often hide some of them, and a photo measurement cannot tell
brick from render. When the player has set an AI key, each accepted wall photo is
also shown to the vision model in the same single request, which reports:

- windows, doors and shop windows it is sure of: added where the measurement found
  nothing, after the measurer's own size rules; measured openings always win;
- shutters beside windows;
- the wall material (sets the wall's texture) and colour (used only where the
  photo gave no usable paint sample);
- cornices and string courses (added as bands), and other features such as
  balconies, porches or bay windows, which are recorded for later use.
"""
import numpy as np

from survey_parts import swatch

TASK = "facade-openings"
VERSION = 3
MAX_ADDED = 40
MAX_FEATURES = 30
OVERLAP = .24           # Same rule survey_parts uses for conflicting openings.
EDGE_METRES = .05
GLASS = [62, 68, 74]
FRAME = [122, 116, 104]
# (min width, max width, min height, max height, highest sill) in metres.
LIMITS = {"window": (.36, 5.1, .44, 5.0, None),
          "door": (.60, 2.6, 1.70, 3.9, 1.05),
          "shop_glazing": (1.0, 20.0, .90, 5.5, 1.60)}
# Wall material the AI may name -> district finish texture. Painted brick takes its paint colour.
MATERIALS = {"red brick": "pressedbrick", "buff brick": "buffbrick", "painted brick": "paintedbrick",
             "stone": "cutstone", "rough stone": "coursedstone", "brownstone": "brownstoneashlar",
             "stucco": "limestucco", "wood siding": "bevelsiding", "vinyl siding": "bevelsiding",
             "concrete": "castconcrete", "metal": "metal", "glass": None}
BANDS = {"cornice": 1.2, "string course": .63}          # Tallest believable band, metres.
# Built as geometry (measured_elevation.build); the rest are recorded for later use.
DRAWN = {"awning", "canopy", "balcony", "pilasters", "columns"}
RECORDED = {"awning", "balcony", "bay window", "porch", "fire escape", "columns", "pilasters", "sign",
            "mural", "dormer", "chimney", "gable", "cupola", "quoins", "ornament", "canopy", "stoop",
            "window box", "lintels", "keystones", "transom", "railing", "downpipe", "lamp", "date stone"}
HEADS = {"flat": 0., "segmental": .15, "round": .5}       # Arch rise as a share of the opening width.
MAX_PANES = 6

_COMMON = """The image is {width:.1f} m wide and {height:.1f} m tall; {level}
Leave out anything hidden, reflected, painted on, part of another building, or a guess
behind trees or vehicles. Give every box as fractions of the image: [left, top, right, bottom],
from 0 to 1, measured from the image's top-left corner. Set "sure" to false for anything
you are not certain of.
1. openings: {openings}
   Box the glass or door leaf with its frame. For each opening also give:
   "head": the shape of its top, "flat", "segmental" (shallow curve) or "round" (half circle);
   "panes": [columns, rows] of glass panes across the whole window or door glass
   (a 6-over-6 sash window is [3, 4], a plain 1-over-1 sash is [1, 2]);
   "shutters": true when open shutters stand beside it; "closed_shutters": true when
   shutters cover it; for doors, "double": true for a pair of leaves.
2. wall: the main wall material, one of: {materials}; its main colour and its trim
   colour as "#rrggbb"; "storeys": the number of floors you can see; "style": the
   architectural style in a few words; "ground_floor": the ground floor's material when it
   differs from the wall (same list), otherwise null.
3. features: cornices and string courses (horizontal bands of stone, brick or trim
   across the wall), and any of: {recorded}.
Answer in json only, like:
{{"wall": {{"material": "red brick", "colour": "#9a5a48", "trim": "#e8e2d0", "storeys": 3,
           "style": "Italianate commercial", "ground_floor": null, "sure": true}},
 "openings": [{{"kind": "window", "box": [0.12, 0.20, 0.19, 0.42], "head": "segmental", "panes": [1, 2],
               "shutters": false, "closed_shutters": false, "sure": true}},
              {{"kind": "door", "box": [0.40, 0.70, 0.47, 0.99], "head": "flat", "panes": [1, 1],
               "double": false, "sure": true}}],
 "features": [{{"kind": "cornice", "box": [0.0, 0.02, 1.0, 0.07], "sure": true}}]}}"""

GROUND = dict(view="one building wall", level="its bottom edge is near ground level.",
              openings='every window, door and shop display window you can clearly see. kind is "window", '
                       '"door" or "shop_glazing" (ground-floor display glass of a shop). '
                       'Garage doors and vents are not openings.')
UPPER = dict(view="the upper floors of one building wall", level="it does not reach the ground.",
             openings='every window you can clearly see. kind is always "window". Vents and signs are not windows.')


def prompt(ground, width, height):
    """The question for one wall photo."""
    words = GROUND if ground else UPPER
    return (f"This is a straightened photograph of {words['view']}, seen square-on.\n"
            + _COMMON.format(width=width, height=height, level=words["level"], openings=words["openings"],
                             materials=", ".join(MATERIALS), recorded=", ".join(sorted(RECORDED))))


def submit(image, parts, ground):
    """Start reading one wall photo; returns a Future or None when AI is off.

    ground is True when the photo reaches down to street level; otherwise it shows
    upper floors only, and only windows are read from it."""
    from ai_vision import shared
    ai = shared()
    if not ai.enabled or not parts.get("width") or not parts.get("height"):
        return None
    return ai.submit(TASK, VERSION, prompt(ground, parts["width"], parts["height"]), image, max_tokens=3000)


def _overlap(a, b):
    """Overlapping area as a share of the smaller box."""
    area = max(0., min(a[2], b[2]) - max(a[0], b[0])) * max(0., min(a[3], b[3]) - max(a[1], b[1]))
    return area / max(1e-9, min((a[2] - a[0]) * (a[3] - a[1]), (b[2] - b[0]) * (b[3] - b[1])))


def _metres(item, width, height):
    """A sure item's box in wall metres [left, bottom, right, top], or None."""
    if not isinstance(item, dict) or item.get("sure") is not True:
        return None
    box = item.get("box")
    if not isinstance(box, list) or len(box) != 4:
        return None
    if not all(isinstance(v, (int, float)) and not isinstance(v, bool) and 0 <= v <= 1 for v in box):
        return None
    left, top, right, bottom = box
    if right <= left or bottom <= top:
        return None
    return [left * width, (1 - bottom) * height, right * width, (1 - top) * height]


def _kind(item, kinds):
    kind = item.get("kind") if isinstance(item, dict) else None
    return kind if isinstance(kind, str) and kind in kinds else None


def _box(item, width, height, kinds):
    """A checked opening box in wall metres, or None."""
    kind = _kind(item, kinds)
    box = _metres(item, width, height) if kind else None
    if box is None:
        return None
    low_w, high_w, low_h, high_h, sill = LIMITS[kind]
    w, h = box[2] - box[0], box[3] - box[1]
    if not (low_w < w < high_w and low_h < h < high_h):
        return None
    if kind == "window" and not .16 < w / h < 3.3:
        return None
    if sill is not None and box[1] > sill:
        return None
    if min(box[0], width - box[2]) < EDGE_METRES:
        return None  # Cut off by the photo edge: its true size is unknown.
    return box


def _covered(box, cover):
    """Share of box lying inside cover."""
    area = max(0., min(box[2], cover[2]) - max(box[0], cover[0])) * max(0., min(box[3], cover[3]) - max(box[1], cover[1]))
    return area / max(1e-9, (box[2] - box[0]) * (box[3] - box[1]))


def _not_windows(measured, answer, read, width, height):
    """Measured windows that are really part of a sign or awning the AI is sure of.

    The photo measurement sometimes reads lettering or a dark sign panel as a row
    of small windows. Such a window is dropped only if it lies mostly inside the
    sign and the AI saw no window there."""
    items = answer.get("features")
    covers = [_metres(f, width, height) for f in (items[:100] if isinstance(items, list) else [])
              if _kind(f, {"sign", "awning"})]
    covers = [c for c in covers if c]
    seen = [box for item, box, _ in read if item["kind"] == "window"]
    return [p for p in measured if p["kind"] == "window" and any(_covered(p["box"], c) > .6 for c in covers)
            and not any(_overlap(p["box"], s) > OVERLAP for s in seen)]


def _in_row(box, openings, share=.5):
    """The openings at much the same height as box."""
    return [p for p in openings if min(p["box"][3], box[3]) - max(p["box"][1], box[1])
            > share * min(p["box"][3] - p["box"][1], box[3] - box[1])]


def _row_twin(box, windows):
    """A copy of the measured window design for a new window in the same row, or None.

    The AI's box is loose, so only its position is kept: the row's sill, head,
    width, arch, glazing and colours come from the windows the photo measured."""
    # Only a row that spans much the same height: a short false detection, such as
    # a sign read as windows, must not shrink a real window that crosses it.
    row = [p for p in windows if min(p["box"][3], box[3]) - max(p["box"][1], box[1])
           > .7 * max(p["box"][3] - p["box"][1], box[3] - box[1])]  # Stricter than _in_row.
    if not row:
        return None
    centre = (box[0] + box[2]) / 2
    half = float(np.median([p["box"][2] - p["box"][0] for p in row])) / 2
    sill = float(np.median([p["box"][1] for p in row]))
    head = float(np.median([p["box"][3] for p in row]))
    model = min(row, key=lambda p: abs((p["box"][0] + p["box"][2]) / 2 - centre))
    return dict(model, box=[round(centre - half, 3), round(sill, 3), round(centre + half, 3), round(head, 3)],
                clipped=False)


def _shared_colours(added, measured):
    """One glass and frame colour for each kind of AI shop window or door on the wall."""
    for kind in ("door", "shop_glazing"):
        same = [p for p in added if p["kind"] == kind]
        source = [p for p in measured if p["kind"] == kind] or same
        if not same:
            continue
        tone = np.median([p["tone"] for p in source], axis=0).round().astype(int).tolist()
        trim = np.median([p["trim"] for p in source], axis=0).round().astype(int).tolist()
        for p in same:
            p.update(tone=list(tone), trim=list(trim))


def _pixels(image, box, scale):
    h, w = image.shape[:2]
    l, r = max(0, int(box[0] * scale)), min(w, int(np.ceil(box[2] * scale)))
    t, b = max(0, int(h - box[3] * scale)), min(h, int(np.ceil(h - box[1] * scale)))
    return l, r, t, b


def _colours(image, box, scale):
    h, w = image.shape[:2]
    l, r, t, b = _pixels(image, box, scale)
    if r - l < 2 or b - t < 2:
        return list(GLASS), list(FRAME)
    inner = image[t:b, l:r]
    rim = max(2, round(.16 * scale))
    frame = np.zeros((h, w), bool)
    frame[max(0, t - rim):min(h, b + rim), max(0, l - rim):min(w, r + rim)] = True
    frame[t:b, l:r] = False
    return (swatch(inner, np.ones(inner.shape[:2], bool), 45) or list(GLASS),
            swatch(image, frame, 73) or list(FRAME))


def _details(item, box):
    """Opening details the renderer can draw: arch rise, glazing bars, paired leaves, closed shutters."""
    out = {}
    head = item.get("head")
    if isinstance(head, str) and head in HEADS and head != "flat":
        out["rise"] = round(min((box[2] - box[0]) * HEADS[head], (box[3] - box[1]) * .5), 3)
    panes = item.get("panes")
    if (isinstance(panes, list) and len(panes) == 2 and all(isinstance(v, int) and not isinstance(v, bool)
                                                            and 1 <= v <= MAX_PANES for v in panes)):
        columns, rows = panes
        out["barsX"] = [round(i / columns, 3) for i in range(1, columns)]
        out["barsY"] = [round(j / rows, 3) for j in range(1, rows)]
    if item.get("double") is True and item.get("kind") == "door":
        out["pairedLeaves"] = True
    if item.get("closed_shutters") is True and item.get("kind") == "window":
        out["shutterCover"] = True
    return out


def _enrich(part, details):
    """Fill details the photo measurement left empty; measured values always win."""
    extra = {}
    if "rise" in details and part.get("rise", 0) < .05:
        extra["rise"] = details["rise"]
    if "barsX" in details and not part.get("barsX") and not part.get("barsY"):
        extra.update(barsX=details["barsX"], barsY=details["barsY"])
    for key in ("pairedLeaves", "shutterCover"):
        if details.get(key) and not part.get(key) and part["kind"] == ("door" if key == "pairedLeaves" else "window"):
            extra[key] = True
    return dict(part, **extra) if extra else part


def _hex(value):
    if not isinstance(value, str) or len(value) != 7 or value[0] != "#":
        return None
    try:
        return list(bytes.fromhex(value[1:]))
    except ValueError:
        return None


def _wall(parts, answer):
    """Record the wall material; use its colour only where the photo gave no paint."""
    wall = answer.get("wall")
    if not isinstance(wall, dict) or wall.get("sure") is not True:
        return
    material = wall.get("material")
    if not isinstance(material, str) or material not in MATERIALS:
        return
    colour = _hex(wall.get("colour"))
    record = dict(material=material)
    if colour:
        record["colour"] = colour
    trim = _hex(wall.get("trim"))
    if trim:
        record["trim"] = trim
    storeys = wall.get("storeys")
    if isinstance(storeys, int) and not isinstance(storeys, bool) and 1 <= storeys <= 60:
        record["storeys"] = storeys
    style = wall.get("style")
    if isinstance(style, str) and 0 < len(style.strip()) <= 60:
        record["style"] = style.strip()
    ground_floor = wall.get("ground_floor")
    if isinstance(ground_floor, str) and ground_floor in MATERIALS and ground_floor != material:
        record["groundFloor"] = ground_floor
    parts["aiWall"] = record
    if colour and not parts.get("paint"):
        parts["paint"] = [[round(u + .21, 3), colour] for u in np.arange(0, parts["width"], .42)]


def _region_colour(image, box, scale):
    """The typical colour inside a box of the wall photo, or None for a sliver."""
    l, r, t, b = _pixels(image, box, scale)
    if r - l < 2 or b - t < 1:
        return None
    region = image[t:b, l:r]
    return swatch(region, np.ones(region.shape[:2], bool), 65)


def _features(parts, answer, image, scale):
    items = answer.get("features")
    if not isinstance(items, list):
        return
    width, height = parts["width"], parts["height"]
    bands = parts.get("bands", [])
    taken = [b[:4] for b in bands]
    added, recorded = [], []
    for item in items[:100]:
        kind = _kind(item, BANDS.keys() | RECORDED)
        box = _metres(item, width, height) if kind else None
        if box is None:
            continue
        w, h = box[2] - box[0], box[3] - box[1]
        if kind in BANDS or kind == "lintels":
            # A lintel is a short band over one window; the elevation builds it as a
            # lintel only where the same detail repeats over several bays of a row.
            if kind == "lintels":
                if not (.4 < w < 3.0 and .05 < h < .45 and w > 1.5 * h):
                    continue
            elif w < .56 or not .055 < h < BANDS[kind] or w < 3 * h:
                continue
            if any(_overlap(box, t) > .5 for t in taken):
                continue
            colour = _region_colour(image, box, scale)
            if colour:
                added.append([*(round(v, 3) for v in box), colour])
                taken.append(box)
        elif len(recorded) < MAX_FEATURES:
            feature = dict(kind=kind, box=[round(v, 3) for v in box])
            if kind in DRAWN:
                colour = _region_colour(image, box, scale)
                if not colour:
                    continue
                feature["colour"] = colour
            recorded.append(feature)
    if added:
        parts["bands"] = [*bands, *added]
    if recorded:
        parts["aiFeatures"] = recorded


def merge(parts, answer, image, ground=True):
    """Fold one wall's AI reading into its survey parts. Returns how many openings were added."""
    if not isinstance(answer, dict):
        return 0
    width, height = parts.get("width"), parts.get("height")
    if not width or not height:
        return 0
    scale = image.shape[1] / width
    _wall(parts, answer)
    _features(parts, answer, image, scale)
    items = answer.get("openings")
    if not isinstance(items, list):
        return 0
    measured = parts.get("openings", [])
    kinds = set(LIMITS) if ground else {"window"}
    if parts.get("shopField") or parts.get("shopFields"):
        kinds.discard("shop_glazing")  # The measured shop front already covers it.
    read = []
    for item in items[:200]:
        box = _box(item, width, height, kinds)
        if box is not None:
            read.append((item, box, _details(item, box)))
    # The AI also sees shutters, arches, glazing bars and leaves on openings the
    # photo measurement found. Apply them first, so new windows copy the result.
    shuttered = [box for item, box, _ in read if item.get("shutters") is True and item["kind"] == "window"]
    measured = [dict(p, shutters=True) if p["kind"] == "window" and not p.get("shutters")
                and any(_overlap(p["box"], s) > .5 for s in shuttered) else p for p in measured]
    enriched = []
    for p in measured:
        match = next((d for item, b, d in read if d and item["kind"] == p["kind"] and _overlap(p["box"], b) > .5), None)
        enriched.append(_enrich(p, match) if match else p)
    false = _not_windows(enriched, answer, read, width, height)
    measured = [p for p in enriched if not any(p is f for f in false)]
    taken = [p["box"] for p in measured]
    windows = [p for p in measured if p["kind"] == "window"]
    added = []
    for item, box, details in read:
        shutters = item.get("shutters") is True and item["kind"] == "window"
        twin = _row_twin(box, windows) if item["kind"] == "window" else None
        if twin:
            box = twin["box"]
        # A door or shop window goes only where the measurement found nothing at
        # that height: inside a measured row, the row fitter would drop the
        # windows it touches and break a regular front.
        if item["kind"] != "window" and _in_row(box, measured):
            continue
        if any(_overlap(box, t) > OVERLAP for t in taken) or len(added) >= MAX_ADDED:
            continue
        if twin:
            added.append(dict(twin, evidence="AI reading of the straightened photo"))
            taken.append(box)
            continue
        tone, trim = _colours(image, box, scale)
        bars = dict(barsX=[], barsY=[.76] if item["kind"] == "door" else [])
        if "barsX" in details:
            bars = dict(barsX=details["barsX"], barsY=details["barsY"])
        added.append(dict(kind=item["kind"], box=[round(v, 3) for v in box], rise=details.get("rise", 0.),
                          tone=tone, trim=trim, shutters=shutters, **bars, clipped=False,
                          **{k: True for k in ("pairedLeaves", "shutterCover") if details.get(k)},
                          evidence="AI reading of the straightened photo"))
        taken.append(box)
    _shared_colours(added, measured)
    parts["openings"] = [*measured, *added]
    parts["aiOpenings"] = len(added)
    if false:
        parts["aiRemoved"] = len(false)
    return len(added)


def wall_finish(items):
    """The material most photos of one wall agree on, or None."""
    votes = [m.get("parts", {}).get("aiWall", {}).get("material") for m in items]
    votes = [v for v in votes if v]
    if not votes:
        return None
    best = max(set(votes), key=votes.count)
    return best if votes.count(best) * 2 > len(votes) else None


def finish_tile(material, colour):
    """District finish texture for an AI wall material at this paint colour, or None."""
    tile = MATERIALS.get(material)
    if tile == "paintedbrick" and colour is not None:
        tile += "%02x%02x%02x" % tuple(int(min(255, max(0, c))) for c in colour[:3])
    return tile
