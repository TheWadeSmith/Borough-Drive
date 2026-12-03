"""Resolve local address links to exact mapped owners before measuring any pixels."""
from collections import defaultdict
from itertools import combinations
import gzip
import json
import math
import os
from pathlib import Path
import re
import unicodedata

import cv2
import numpy as np
from PIL import Image, ImageOps
from shapely.geometry import LineString, Point, shape
from shapely.strtree import STRtree

MANIFEST = "building-photo-links.json"
MAX_LINKS = 256
MAX_FILE = 24 * 1024 * 1024
MAX_ATTEMPTS = 24
MAX_BYTES = 96 * 1024 * 1024
MAX_PER_FACE = 6
SIDE = {"north": (0, 1), "east": (1, 0), "south": (0, -1), "west": (-1, 0)}
ACCESSORY = {"roof", "shed", "garage", "garages", "carport", "hut", "kiosk", "service"}
ABBREVIATIONS = dict(zip(
    "north south east west northeast northwest southeast southwest street avenue place circle court road lane drive boulevard".split(),
    "n s e w ne nw se sw st ave pl cir ct rd ln dr blvd".split()))


def street_key(street):
    return tuple(ABBREVIATIONS.get(term, term) for term in
                 re.findall(r"[^\W_]+", unicodedata.normalize("NFC", str(street)).lower()))


def address_key(number, street):
    return str(number).strip().lower().lstrip("0") or "0", street_key(street)


def safe_file(root, name):
    if not isinstance(name, str) or not 0 < len(name) <= 240:
        return None
    parts = name.split("/")
    if (len(parts) > 2 or any(part in ("", ".", "..") or re.search(r'[<>:"\\|?*\x00-\x1f]', part) for part in parts)
            or Path(parts[-1]).suffix.lower() not in (".jpg", ".jpeg", ".png")):
        return None
    result = root
    try:
        for part in parts:
            result = result / part
            # On Windows a junction is a reparse point even when it isn't a symlink.
            if getattr(result.lstat(), "st_file_attributes", 0) & 1024 or result.is_symlink():
                return None
        return result if result.is_file() else None
    except OSError:
        return None


def fingerprint(image):
    thumb = image.resize((64, 64), Image.Resampling.BOX)
    rgb = np.asarray(thumb)
    gray = cv2.cvtColor(rgb, cv2.COLOR_RGB2GRAY)
    return image.width / image.height, rgb.astype(np.float32), gray


def same_exposure(a, b):
    if abs(math.log(a[0] / b[0])) > .13:
        return False
    delta = np.abs(a[1] - b[1])
    if delta.mean() <= 2.7 and (delta > 9).mean() <= .025:
        return True
    if delta.mean() > 44:
        return False
    try:
        similarity, warp = cv2.findTransformECC(a[2], b[2], np.eye(2, 3, dtype=np.float32), cv2.MOTION_AFFINE,
            (cv2.TERM_CRITERIA_COUNT | cv2.TERM_CRITERIA_EPS, 25, .0005))
    except cv2.error:
        return False
    # Registration here detects copies with small crops or translations. It
    # supplies no camera pose or wall geometry to the photo measurement.
    if (similarity < .985 or np.max(np.abs(warp[:, 2])) > 7 or
            np.max(np.abs(warp[:, :2] - np.eye(2))) > .12 or max(abs(warp[0, 1]), abs(warp[1, 0])) > .02):
        return False
    aligned = cv2.warpAffine(b[1], warp, (64, 64), flags=cv2.INTER_LINEAR | cv2.WARP_INVERSE_MAP)
    # Compare low-frequency appearance after resampling both images similarly.
    delta = cv2.GaussianBlur(a[1], (5, 5), 1.) - cv2.GaussianBlur(aligned, (5, 5), 1.)
    delta = np.abs(delta[8:-8, 8:-8])
    return delta.mean() <= 4.2 and (delta > 12).mean() <= .05


def agreement(a, b, span):
    if a["bounds"].shape != b["bounds"].shape or abs(a["fit"]["courseM"] - b["fit"]["courseM"]) > .024:
        return False
    delta = np.abs(a["bounds"] - b["bounds"])
    return (delta[:, ::2].max() <= min(.42, max(.22, span*.03)) and
            delta[:, 1::2].max() <= .38)


def consensus(views, span):
    """A strict majority of compatible fits with a straight-on anchor."""
    for size in range(len(views), len(views)//2, -1):
        groups = [group for group in combinations(views, size)
                  if any(not item["corner"] for item in group) and
                  all(agreement(a, b, span) for a, b in combinations(group, 2))]
        if groups:
            return groups[0] if len(groups) == 1 else ()
    return ()


class BuildingPhotos:
    def __init__(self, source, city, origin, scale, buildings, play, address_nodes=()):
        self.rows = []
        self.by_owner = defaultdict(list)
        self.attempts = self.bytes = 0
        self.folder = Path(os.environ["BOROUGH_SURVEY_PHOTOS"]) if os.environ.get("BOROUGH_SURVEY_PHOTOS") else None
        self.problem = ""
        job = os.environ.get("BOROUGH_AREA_JOB")
        if self.folder is None:
            return
        manifest = Path(job) / MANIFEST if job else self.folder / MANIFEST
        if not manifest.is_file():
            return
        try:
            with manifest.open("rb") as stream:
                raw = stream.read(256 * 1024 + 1)
            if len(raw) > 256 * 1024:
                raise ValueError()
            data = json.loads(raw.decode("utf-8-sig"))
            links = data["links"]
            if data["version"] != 1 or not isinstance(links, list) or len(links) > MAX_LINKS:
                raise ValueError()
        except (OSError, ValueError, TypeError, KeyError):
            self.problem = "The building photo links could not be read."
            return

        def point(lon, lat):
            return Point((lon - origin[0]) * scale[0], (lat - origin[1]) * scale[1])

        outline = source / "playable-boundary.json"
        boundary = shape(json.loads(outline.read_text(encoding="utf8"))) if outline.is_file() else play
        valid = []
        ids = set()
        for link in links:
            try:
                ident, number, street, side = (link[k] for k in ("id", "number", "street", "side"))
                lon, lat = float(link["longitude"]), float(link["latitude"])
                if (not re.fullmatch(r"[a-fA-F0-9]{32}", ident) or ident in ids or
                        not isinstance(number, str) or not number.strip() or not isinstance(street, str) or
                        not street_key(street) or side not in ("front", *SIDE) or
                        not -180 <= lon <= 180 or not -80 <= lat <= 80):
                    continue
                ids.add(ident)
                at = point(lon, lat)
                if boundary.covers(at) and play.covers(at):
                    valid.append((link, at, address_key(number, street)))
                elif boundary.covers(at):
                    self.rows.append(dict(id=ident, status="outside-detailed-core"))
            except (TypeError, ValueError, KeyError):
                continue
        if not valid:
            return
        shells = [(key, tags, shape) for key, tags, shape in buildings
                  if tags.get("building") not in ACCESSORY and tags.get("building:part") in (None, "", "no") and shape.area >= 12]
        lookup = STRtree([shape for _, _, shape in shells])
        wanted = {address for _, _, address in valid}
        owners = defaultdict(set)
        for i, (_, tags, _) in enumerate(shells):
            if tags.get("addr:housenumber") and tags.get("addr:street"):
                address = address_key(tags["addr:housenumber"], tags["addr:street"])
                if address in wanted:
                    owners[address].add(i)

        def locate(address, at):
            # All covering owners are retained so overlapping address assignments
            # cannot turn into a best guess.
            owners[address].update(map(int, lookup.query(at, predicate="covered_by")))

        for number, street, at in address_nodes:
            address = address_key(number, street)
            if address in wanted:
                locate(address, Point(at))
        address_file = source / (city + "-addresses.json.gz")
        if address_file.is_file():
            try:
                with gzip.open(address_file, "rb") as stream:
                    raw = stream.read(24 * 1024 * 1024 + 1)
                if len(raw) > 24 * 1024 * 1024:
                    raise ValueError()
                for _, number, street, lon, lat in json.loads(raw)["records"]:
                    address = address_key(number, street)
                    if address not in wanted:
                        continue
                    locate(address, point(lon, lat))
            except (OSError, ValueError, TypeError, KeyError):
                # An unavailable county supplement should not invalidate mapped addresses.
                pass
        for link, at, address in valid:
            receipt = dict(id=link["id"], status="address-unresolved")
            self.rows.append(receipt)
            candidates = owners.get(address, ())
            if len(candidates) != 1:
                continue
            owner = next(iter(candidates))
            key, _, footprint = shells[owner]
            # A roadside address pin may sit just outside the shell. Never step
            # over another mapped building or use nearest-building substitution.
            overlaps = set(map(int, lookup.query(at, predicate="covered_by")))
            if overlaps - {owner} or footprint.distance(at) > 5 or not boundary.covers(footprint.representative_point()):
                continue
            receipt["status"] = "front-unresolved"
            self.by_owner[key].append((link, receipt))

    def image(self, link, receipt):
        path = safe_file(self.folder, link.get("file"))
        if path is None:
            receipt["status"] = "image-unreadable"
            return None
        try:
            size = path.stat().st_size
            if size <= 0 or size > MAX_FILE:
                receipt["status"] = "image-unreadable"
                return None
            if self.attempts >= MAX_ATTEMPTS or self.bytes + size > MAX_BYTES:
                receipt["status"] = "budget"
                return None
            self.attempts += 1
            self.bytes += size
            with Image.open(path, formats=("JPEG", "PNG")) as image:
                if (not 300 <= min(image.size) <= max(image.size) <= 8192 or
                        image.width * image.height > 24_000_000):
                    receipt["status"] = "image-unreadable"
                    return None
                image = ImageOps.exif_transpose(image)
                image.thumbnail((1600, 1600), Image.Resampling.LANCZOS)
                return image.convert("RGB")
        except (OSError, ValueError, Image.DecompressionBombError):
            receipt["status"] = "image-unreadable"
            return None

    def frontages(self, owner, edges, roads, solids, attached):
        result = defaultdict(list)
        for link, receipt in self.by_owner.get(owner, ()):
            matching = []
            for edge, (front, party) in edges.items():
                span = math.dist(*edge)
                if party or not 3.1 <= span <= 30 or attached(edge):
                    continue
                a, b = edge
                nx, nz = (b[1] - a[1]) / span, (a[0] - b[0]) / span
                side = link["side"]
                if side == "front":
                    if not front:
                        continue
                    wall = LineString(edge)
                    mid = wall.centroid
                    outside = Point(mid.x+.38*nx, mid.y+.38*nz)
                    street = street_key(link["street"])
                    for name, road in roads:
                        if street_key(name) != street:
                            continue
                        near = road.interpolate(road.project(mid))
                        if (1.8 <= near.distance(mid) <= 24 and
                                (near.x-mid.x)*nx+(near.y-mid.y)*nz >= .82*near.distance(mid) and
                                not len(solids.query(LineString([outside, near]), predicate="intersects"))):
                            break
                    else:
                        continue
                else:
                    dx, dz = SIDE[side]
                    if nx*dx+nz*dz < .88:
                        continue
                matching.append((span, edge))
            matching.sort(reverse=True)
            if matching and (len(matching) == 1 or matching[1][0] < .45 * matching[0][0]):
                receipt["status"] = "front-withheld"
                result[matching[0][1]].append((link, receipt))
        return result

    def apply(self, walls, wall_record, group, face):
        from captioned_fronts import emit_front, measure_local, supports_wall, window_bounds

        exposures = []
        measured = defaultdict(list)
        for edge, (candidates, upper) in walls.items():
            if not supports_wall(wall_record, upper):
                for _, receipt in candidates:
                    receipt["status"] = "evidence-withheld"
                continue
            span = math.dist(*edge)
            ordered = sorted(candidates, key=lambda row: (row[0].get("cornerView") is True, str(row[0].get("file","")).casefold()))
            for link, receipt in ordered:
                if len(measured[edge]) >= MAX_PER_FACE:
                    receipt["status"] = "budget"
                    continue
                receipt["status"] = "evidence-withheld"
                image = self.image(link, receipt)
                if image is None:
                    continue
                signature = fingerprint(image)
                prior = next(((wall, rows) for stamp, wall, rows in exposures if same_exposure(signature, stamp)), None)
                if prior:
                    original_edge, copies = prior
                    receipt.update(status="duplicate", duplicate=True)
                    copies.append(receipt)
                    if original_edge != edge or copies[0]["status"] == "duplicate-conflict":
                        for copy in copies:
                            copy["status"] = "duplicate-conflict"
                    continue
                exposures.append((signature, edge, [receipt]))
                fit = measure_local(image, span)
                bounds = window_bounds(fit, span, upper) if fit else None
                if bounds:
                    measured[edge].append(dict(link=link, receipt=receipt, fit=fit, bounds=np.asarray(bounds),
                                                corner=link.get("cornerView") is True))

        for edge, views in measured.items():
            views = [view for view in views if view["receipt"]["status"] != "duplicate-conflict"]
            if not views:
                continue
            if all(view["corner"] for view in views):
                for view in views:
                    view["receipt"]["status"] = "needs-straight-view"
                continue
            matched = consensus(views, math.dist(*edge))
            for view in views:
                view["receipt"]["status"] = "conflicting-views"
            if not matched:
                continue
            anchor = next(view for view in matched if not view["corner"])
            fit = dict(anchor["fit"], courseM=round(float(np.median([v["fit"]["courseM"] for v in matched])), 3),
                       confidence=("inferred from agreeing player-confirmed views and an independent masonry record"
                                   if len(matched)>1 else "inferred from a player-confirmed frontage and independent masonry record"))
            bounds = np.median([v["bounds"] for v in matched], axis=0)
            link = anchor["link"]
            obs = dict(address=link["number"]+" "+link["street"], date="", page="Local building photo",
                       distinctViews=len(matched), cornerViews=sum(v["corner"] for v in matched))
            for view in matched:
                view["receipt"]["status"] = "inferred" if view is anchor else "corroborated"
            yield edge, emit_front(obs, fit, edge, wall_record, walls[edge][1], bounds, group, face)

    def save(self, source):
        faces = sum(row["status"] == "inferred" for row in self.rows)
        supporting = sum(row["status"] == "corroborated" for row in self.rows)
        duplicates = sum(row.get("duplicate", False) for row in self.rows)
        used = faces+supporting
        report = dict(photos=self.rows, used=used, inferred=used, inferredWalls=faces, corroborated=supporting,
                      duplicates=duplicates, unresolved=len(self.rows)-used-duplicates,
                      imagesOpened=self.attempts, bytesRead=self.bytes, problem=self.problem)
        (source / "building-photo-report.json").write_text(json.dumps(report), encoding="utf-8")
        return report

