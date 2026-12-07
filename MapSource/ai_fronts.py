"""Building fronts read by AI from the straightened wall photograph.

survey_parts measures openings where two photographs agree. Trees, parked vans and
poor light often hide some of them. When the player has set an AI key, each accepted
wall photo is also shown to the vision model, and windows, doors and shop windows it
is sure of are added where the measurement found nothing. Measured openings always
win; the AI only fills gaps, and every addition passes the measurer's own size rules.
"""
import numpy as np

from survey_parts import swatch

TASK = "facade-openings"
VERSION = 1
MAX_ADDED = 40
OVERLAP = .24           # Same rule survey_parts uses for conflicting openings.
SNAP_METRES = .25       # Align a new window with a measured row this close.
EDGE_METRES = .05
GLASS = [62, 68, 74]
FRAME = [122, 116, 104]
# (min width, max width, min height, max height, highest sill) in metres.
LIMITS = {"window": (.36, 5.1, .44, 5.0, None),
          "door": (.60, 2.6, 1.70, 3.9, 1.05),
          "shop_glazing": (1.0, 20.0, .90, 5.5, 1.60)}

PROMPT = """This is a straightened photograph of one building wall, seen square-on.
The image is {width:.1f} m wide and {height:.1f} m tall; its bottom edge is near ground level.
List every window, door and shop display window you can clearly see on this wall.
Leave out anything hidden, reflected, painted on, part of another building, or a guess
behind trees or vehicles. Garage doors and vents are not openings.
Give each box as fractions of the image: [left, top, right, bottom], from 0 to 1,
measured from the image's top-left corner, around the glass or door leaf with its frame.
kind is "window", "door" or "shop_glazing" (ground-floor display glass of a shop).
Set "sure" to false for anything you are not certain of.
Answer in json only, like:
{{"openings": [{{"kind": "window", "box": [0.12, 0.20, 0.19, 0.42], "sure": true}}]}}"""

UPPER_PROMPT = """This is a straightened photograph of the upper floors of one building wall, seen square-on.
The image is {width:.1f} m wide and {height:.1f} m tall; it does not reach the ground.
List every window you can clearly see on this wall.
Leave out anything hidden, reflected, painted on, part of another building, or a guess
behind trees. Vents and signs are not windows.
Give each box as fractions of the image: [left, top, right, bottom], from 0 to 1,
measured from the image's top-left corner, around the glass with its frame.
kind is always "window".
Set "sure" to false for anything you are not certain of.
Answer in json only, like:
{{"openings": [{{"kind": "window", "box": [0.12, 0.20, 0.19, 0.42], "sure": true}}]}}"""


def submit(image, parts, ground):
    """Start reading one wall photo; returns a Future or None when AI is off.

    ground is True when the photo reaches down to street level; otherwise it shows
    upper floors only, and only windows are read from it."""
    from ai_vision import shared
    ai = shared()
    if not ai.enabled or not parts.get("width") or not parts.get("height"):
        return None
    prompt = (PROMPT if ground else UPPER_PROMPT).format(width=parts["width"], height=parts["height"])
    return ai.submit(TASK, VERSION, prompt, image, max_tokens=1500)


def _overlaps(box, others):
    a, b, c, d = box
    for x, y, z, t in others:
        area = max(0., min(c, z) - max(a, x)) * max(0., min(d, t) - max(b, y))
        if area > OVERLAP * min((c - a) * (d - b), (z - x) * (t - y)):
            return True
    return False


def _box(item, width, height, kinds):
    """A checked opening box in wall metres [left, bottom, right, top], or None."""
    if not isinstance(item, dict) or item.get("sure") is not True:
        return None
    kind = item.get("kind")
    if not isinstance(kind, str) or kind not in kinds:
        return None
    box = item.get("box")
    if not isinstance(box, list) or len(box) != 4:
        return None
    if not all(isinstance(v, (int, float)) and not isinstance(v, bool) and 0 <= v <= 1 for v in box):
        return None
    left, top, right, bottom = box
    if right <= left or bottom <= top:
        return None
    box = [left * width, (1 - bottom) * height, right * width, (1 - top) * height]
    low_w, high_w, low_h, high_h, sill = LIMITS[item["kind"]]
    w, h = box[2] - box[0], box[3] - box[1]
    if not (low_w < w < high_w and low_h < h < high_h):
        return None
    if item["kind"] == "window" and not .16 < w / h < 3.3:
        return None
    if sill is not None and box[1] > sill:
        return None
    if min(box[0], width - box[2]) < EDGE_METRES:
        return None  # Cut off by the photo edge: its true size is unknown.
    return box


def _snap(box, rows):
    """Line a new window up with a measured window row it nearly matches."""
    for low, high in rows:
        if abs(box[1] - low) < SNAP_METRES and abs(box[3] - high) < SNAP_METRES:
            return [box[0], low, box[2], high]
    return box


def _colours(image, box, scale):
    h, w = image.shape[:2]
    l, r = int(box[0] * scale), int(np.ceil(box[2] * scale))
    t, b = int(h - box[3] * scale), int(np.ceil(h - box[1] * scale))
    l, r, t, b = max(0, l), min(w, r), max(0, t), min(h, b)
    if r - l < 2 or b - t < 2:
        return list(GLASS), list(FRAME)
    inner = image[t:b, l:r]
    rim = max(2, round(.16 * scale))
    frame = np.zeros((h, w), bool)
    frame[max(0, t - rim):min(h, b + rim), max(0, l - rim):min(w, r + rim)] = True
    frame[t:b, l:r] = False
    return (swatch(inner, np.ones(inner.shape[:2], bool), 45) or list(GLASS),
            swatch(image, frame, 73) or list(FRAME))


def merge(parts, answer, image, ground=True):
    """Add the AI's sure openings that the measurement missed. Returns how many."""
    if not isinstance(answer, dict) or not isinstance(answer.get("openings"), list):
        return 0
    width, height = parts.get("width"), parts.get("height")
    if not width or not height:
        return 0
    scale = image.shape[1] / width
    measured = parts.get("openings", [])
    taken = [p["box"] for p in measured]
    rows = {(p["box"][1], p["box"][3]) for p in measured if p["kind"] == "window"}
    kinds = set(LIMITS) if ground else {"window"}
    if parts.get("shopField") or parts.get("shopFields"):
        kinds.discard("shop_glazing")  # The measured shop front already covers it.
    added = []
    for item in answer["openings"][:200]:
        box = _box(item, width, height, kinds)
        if box is None:
            continue
        if item["kind"] == "window":
            box = _snap(box, rows)
        if _overlaps(box, taken):
            continue
        tone, trim = _colours(image, box, scale)
        added.append(dict(kind=item["kind"], box=[round(v, 3) for v in box], rise=0., tone=tone, trim=trim,
                          shutters=False, barsX=[], barsY=[.76] if item["kind"] == "door" else [],
                          clipped=False, evidence="AI reading of the straightened photo"))
        taken.append(box)
        if len(added) >= MAX_ADDED:
            break
    if added:
        parts["openings"] = [*measured, *added]
    parts["aiOpenings"] = len(added)
    return len(added)
