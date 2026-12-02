"""Review exact Sketchfab models into local quarantine, outside the Create Area worker."""
import argparse
import hashlib
import io
import json
import os
import re
import tempfile
from http.client import HTTPException
from pathlib import Path, PurePosixPath
from urllib.error import HTTPError, URLError
from urllib.parse import urlsplit
from urllib.request import HTTPRedirectHandler, Request, build_opener
from zipfile import BadZipFile, ZipFile

API = "https://api.sketchfab.com/v3/models/"
ARCHIVE_HOSTS = {"sketchfab-prod-media.s3.amazonaws.com", "media.sketchfab.com"}
LICENSES = {
    "CC0-1.0": "/publicdomain/zero/1.0",
    "CC-BY-4.0": "/licenses/by/4.0",
}
GAPS = {
    "measured-granite-entry": "A worn granite sill or stair-nosing model with real-world scale.",
    "painted-bevel-siding": "Measured painted cedar or pine bevel siding with neutral material maps.",
    "limewashed-common-brick": "Weathered limewashed common-bond brick with neutral material maps.",
    "restaurant-frontage": "An identified restaurant prototype or a corroborated equivalent frontage with metric door and wall geometry.",
    "fuel-forecourt": "An identified station prototype or equivalent unbranded shop or canopy with metric geometry and clear drive aisles.",
}
MAX_METADATA = 256 * 1024
MAX_ARCHIVE = 12 * 1024 * 1024
MAX_UNPACKED = 36 * 1024 * 1024


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def validate_oauth(oauth):
    # RFC 6750 bearer credentials are ASCII and cannot span header lines.
    if not isinstance(oauth, str) or len(oauth) > 8192 or not re.fullmatch(r"[-A-Za-z0-9._~+/]+=*", oauth):
        raise ValueError("Invalid Sketchfab OAuth token format. Paste the access token alone.")


def request(url, limit, oauth=None):
    headers = {"User-Agent": "Borough Drive regional asset review",
               "Accept": "application/json" if limit == MAX_METADATA else "application/zip"}
    if oauth is not None:
        validate_oauth(oauth)
        headers["Authorization"] = "Bearer " + oauth
    try:
        with build_opener(NoRedirect()).open(Request(url, headers=headers), timeout=12) as reply:
            raw = reply.read(limit + 1)
    except HTTPError as error:
        error.close()
        raise ValueError(f"Sketchfab request returned HTTP {error.code}") from None
    except ValueError:
        raise ValueError("Sketchfab request headers or URL were rejected") from None
    except (OSError, URLError, HTTPException):
        raise ValueError("Sketchfab request did not complete") from None
    if len(raw) > limit:
        raise ValueError("Sketchfab response exceeds byte limit")
    return raw


def model(uid):
    if not re.fullmatch("[0-9a-f]{32}", uid):
        raise ValueError("Expected a 32-character lowercase Sketchfab model UID")
    data = json.loads(request(API + uid, MAX_METADATA))
    if data.get("uid") != uid:
        raise ValueError("Sketchfab model UID did not match request")
    author = data.get("user") or {}
    license_url = (data.get("license") or {}).get("url") or ""
    parsed = urlsplit(license_url)
    license_id = None
    if parsed.scheme in ("https", "http") and parsed.hostname == "creativecommons.org":
        license_id = next((key for key, path in LICENSES.items() if parsed.path.rstrip("/") == path), None)
    return dict(uid=uid, name=data.get("name"), author=author.get("username"),
                source="https://sketchfab.com/models/" + uid,
                license=license_id, licenseUrl=license_url,
                downloadable=data.get("isDownloadable") is True)


def verify_review(receipt, review):
    if (review.get("gap") not in GAPS or not receipt["downloadable"] or not receipt["license"]
            or not receipt["author"]
            or any(review.get(key) != receipt[key] for key in ("uid", "license", "author"))
            or review.get("originalRightsReviewed") is not True
            or not isinstance(review.get("notes"), str) or not review["notes"].strip()):
        raise ValueError("Exact downloadable model, compatible license and documented rights review are required")


def archive_url(descriptor):
    url = descriptor["gltf"]["url"]
    parsed = urlsplit(url)
    if (parsed.scheme != "https" or parsed.hostname not in ARCHIVE_HOSTS
            or parsed.username is not None or parsed.password is not None
            or parsed.port not in (None, 443) or parsed.fragment):
        raise ValueError("Unexpected Sketchfab archive host")
    return url


def verify_archive(raw):
    with ZipFile(io.BytesIO(raw)) as archive:
        entries = archive.infolist()
        if len(entries) > 250 or sum(i.file_size for i in entries) > MAX_UNPACKED:
            raise ValueError("Sketchfab archive exceeds unpacked inspection limit")
        names = set()
        for entry in entries:
            name = PurePosixPath(entry.filename)
            if (name.is_absolute() or ".." in name.parts or "\\" in entry.filename
                    or ":" in entry.filename or entry.flag_bits & 1
                    or entry.filename.casefold() in names or (entry.external_attr >> 16) & 0o170000 == 0o120000):
                raise ValueError("Unexpected Sketchfab archive entry")
            names.add(entry.filename.casefold())
        if "scene.gltf" not in names or archive.testzip():
            raise ValueError("Invalid Sketchfab glTF archive")


def quarantine(uid, review, destination, oauth):
    if not oauth:
        raise ValueError("Set SKETCHFAB_OAUTH_TOKEN locally to download")
    validate_oauth(oauth)
    receipt = model(uid)
    verify_review(receipt, review)
    descriptor = json.loads(request(API + uid + "/download", MAX_METADATA, oauth))
    raw = request(archive_url(descriptor), MAX_ARCHIVE)
    verify_archive(raw)
    destination.mkdir(parents=True, exist_ok=True)
    receipt.update(gap=review["gap"], sha256=hashlib.sha256(raw).hexdigest(),
                   bytes=len(raw), state="quarantined", reviewNotes=review["notes"])
    folder = destination / uid
    try:
        with tempfile.TemporaryDirectory(dir=destination) as scratch:
            staged = Path(scratch) / uid
            staged.mkdir()
            (staged / "review.gltf.zip").write_bytes(raw)
            (staged / "receipt.json").write_text(json.dumps(receipt, indent=2)+"\n", encoding="utf-8")
            if folder.exists():
                raise ValueError("A local review receipt already exists for this UID")
            staged.rename(folder)
    except OSError:
        raise ValueError("Could not finish the local quarantine receipt") from None
    return receipt


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    sub.add_parser("gaps")
    inspect = sub.add_parser("inspect")
    inspect.add_argument("uid")
    download = sub.add_parser("download-reviewed")
    download.add_argument("uid")
    download.add_argument("--review", type=Path, required=True)
    download.add_argument("--quarantine", type=Path, required=True)
    args = parser.parse_args()
    try:
        if args.command == "gaps":
            result = GAPS
        elif args.command == "inspect":
            result = model(args.uid)
        else:
            with args.review.open("rb") as review:
                raw = review.read(MAX_METADATA + 1)
            if len(raw) > MAX_METADATA:
                raise ValueError("Review file exceeds byte limit")
            result = quarantine(args.uid, json.loads(raw), args.quarantine,
                                os.getenv("SKETCHFAB_OAUTH_TOKEN"))
        print(json.dumps(result, indent=2))
    except (OSError, ValueError, TypeError, AttributeError, KeyError, BadZipFile) as error:
        parser.exit(1, str(error) + "\n")


if __name__ == "__main__":
    main()
