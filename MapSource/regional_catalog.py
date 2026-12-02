"""Versioned, byte-pinned selections from the installed Create Area asset set."""
import hashlib
import json
import os
import re
import time
import zlib
from http.client import HTTPException
from pathlib import Path
from urllib.error import HTTPError
from urllib.parse import urlsplit
from urllib.request import HTTPRedirectHandler, Request, build_opener
from zipfile import BadZipFile, ZipFile

ROOT = Path(__file__).resolve().parent
MANIFEST = "regional-assets.v1.json"
SEAL = "regional-assets.v1.sha256"
SELECTION = "regional-catalog-selection.json"
SNAPSHOT = "regional-catalog-selected.json"
IDENTITY = "regional-catalog-identity.txt"
ERROR = "regional-catalog-error.txt"
LIMIT = 96 * 1024
REFRESH_TIMEOUT = 8
MATERIALS = {
    "mid-atlantic.brick-wall": ("material.commonbrick", "material.brick"),
    "mid-atlantic.wood-wall": ("material.bevelsiding",),
}
OBJECTS = (
    "garage_overhead", "carriage_doors", "cellar_hatch", "side_gate", "dock",
    "bike_rack", "backstop", "team_bench", "dugout", "bleachers", "trail_kiosk",
    "handrail", "refuse_screen", "boarding_shelter",
)


def digest(raw):
    return hashlib.sha256(raw).hexdigest()


def identity(kind):
    return "object." + kind.replace("_", "-")


def read_limited(path):
    with path.open("rb") as stream:
        raw = stream.read(LIMIT + 1)
    if len(raw) > LIMIT:
        raise ValueError("Regional catalog exceeds size limit")
    return raw


def decode(raw, pin=None):
    if pin is not None and digest(raw) != pin:
        raise ValueError("Regional catalog SHA-256 mismatch")
    document = json.loads(raw)
    if (not isinstance(document, dict) or type(document.get("schema")) is not int
            or document["schema"] != 1 or type(document.get("revision")) is not int
            or not 1 <= document["revision"] <= 9_999_999_999):
        raise ValueError("Unsupported regional catalog")
    return document


def verify_bundle(document, root):
    files = document["files"]
    for asset in document["assets"].values():
        if not asset["files"] or not set(asset["files"]) <= files.keys():
            raise ValueError("Missing installed asset receipt")
    for name, sha in files.items():
        path = (root / name).resolve()
        if not path.is_relative_to(root.resolve()) or digest(path.read_bytes()) != sha:
            raise ValueError(f"Installed regional catalog payload mismatch for {name}")
    for slot, allowed in MATERIALS.items():
        if document["bindings"].get(slot) not in allowed:
            raise ValueError(f"Invalid default regional binding for {slot}")
        for key in allowed:
            asset = document["assets"][key]
            if asset["kind"] != "material" or asset["engineId"] != key.split(".", 1)[1]:
                raise ValueError(f"Incompatible material entry for {slot}")
    for part in OBJECTS:
        key = identity(part)
        asset = document["assets"][key]
        if asset["kind"] != "object" or asset["engineId"] != part:
            raise ValueError(f"Incompatible site object entry for {key}")


def load_bundle(root):
    """A sealed installation must supply the reviewed manifest and matching payloads."""
    try:
        seal = read_limited(root / SEAL).decode("ascii").strip()
    except FileNotFoundError:
        try:
            (root / MANIFEST).lstat()
        except FileNotFoundError:
            return Catalog()
        except OSError:
            raise ValueError("The installed regional catalog cannot be inspected. Repair AreaBuilder.") from None
        raise ValueError("The installed regional catalog is missing its integrity seal. Repair AreaBuilder.") from None
    except (OSError, ValueError):
        raise ValueError("The installed regional catalog integrity seal cannot be read. Repair AreaBuilder.") from None

    try:
        if not re.fullmatch(r"[0-9a-f]{64}", seal):
            raise ValueError("invalid integrity seal")
        raw = read_limited(root / MANIFEST)
        document = decode(raw, seal)
        verify_bundle(document, root)
    except (OSError, ValueError, KeyError, AttributeError, TypeError, RecursionError) as error:
        if isinstance(error, FileNotFoundError):
            detail = "a required manifest or installed source is missing"
        elif isinstance(error, ValueError) and not isinstance(error, (json.JSONDecodeError, UnicodeError)):
            detail = str(error)
        else:
            detail = "invalid manifest or installed source"
        raise ValueError(f"The installed regional catalog failed integrity verification ({detail}). Repair AreaBuilder.") from None
    return Catalog(document, "bundled", raw)


def validate_update(raw, pin, base):
    document = decode(raw, pin)
    if document == base:
        return document
    if (document["revision"] <= base["revision"] or document.keys() != base.keys()
            or any(document[k] != base[k] for k in base if k not in ("revision", "bindings"))):
        raise ValueError("Regional update does not match the shipped asset registry")
    if document["bindings"].keys() != MATERIALS.keys():
        raise ValueError("Regional update has incompatible bindings")
    for slot, selected in document["bindings"].items():
        if selected not in MATERIALS[slot]:
            raise ValueError(f"Incompatible regional binding for {slot}")
    return document


def target(location, pin):
    if not re.fullmatch(r"[0-9a-f]{64}", pin):
        raise ValueError("Regional catalog update requires a lowercase SHA-256 pin")
    local = Path(location)
    if local.is_absolute():
        if location.startswith(("//", "\\\\")) or local.drive.startswith(("//", "\\\\")):
            raise ValueError("Regional catalog local path must be on a local volume")
        return "local"
    if any(char.isspace() or ord(char) < 32 or char == "\\" for char in location):
        raise ValueError("Invalid regional catalog HTTPS URL")
    parsed = urlsplit(location)
    if (parsed.scheme != "https" or not parsed.hostname or parsed.username is not None
            or parsed.password is not None or parsed.query or parsed.fragment
            or parsed.port == 0):
        raise ValueError("Use an absolute local path or an HTTPS URL without credentials or query")
    return "https"


def update_path(location, pin):
    from area_downloads import cache_entry
    return cache_entry("borough-regional-v1 " + location + " " + pin)


def from_cache(location, pin):
    path = update_path(location, pin)
    if path:
        try:
            with ZipFile(path) as archive:
                if archive.getinfo("data").file_size > LIMIT:
                    raise ValueError("Cached regional catalog exceeds size limit")
                return archive.read("data")
        except (OSError, KeyError, BadZipFile, zlib.error):
            pass
    raise ValueError("Regional catalog is not in the local area cache")


class Catalog:
    def __init__(self, document=None, origin="compatibility fallback", raw=None):
        self.document = document
        self.origin = origin
        self.raw = raw
        self.revision = document["revision"] if document else 0
        fallback = json.dumps({slot: ids[0] for slot, ids in MATERIALS.items()}, sort_keys=True)
        self.sha256 = digest(raw if raw is not None else fallback.encode())
        self.identity = f"{self.revision}:{self.sha256}"
        self.used = set()

    def material(self, slot):
        key = self.document["bindings"][slot] if self.document else MATERIALS[slot][0]
        return key.split(".", 1)[1]

    def record_material(self, engine_id):
        key = "material." + engine_id
        registered = key in self.document["assets"] if self.document else any(
            key in ids for ids in MATERIALS.values())
        if registered:
            self.used.add(key)
            return key

    def object(self, logical_part):
        key = identity(logical_part)
        if logical_part not in OBJECTS:
            return logical_part, None
        if self.document:
            return self.document["assets"][key]["engineId"], key
        return logical_part, key

    def include_object(self, key):
        self.used.add(key)
        if self.document:
            for surface in self.document["assets"][key]["surfaceIds"]:
                material = "material." + surface
                if material in self.document["assets"]:
                    self.used.add(material)

    def receipt(self):
        if not self.document:
            return dict(schema=1, revision=self.revision, sha256=self.sha256, source=self.origin, assetIds=sorted(self.used))
        return dict(schema=1, revision=self.revision, sha256=self.sha256, source=self.origin,
                    assets={key: self.document["assets"][key] for key in sorted(self.used)})


def select(root=ROOT, environ=None):
    env = os.environ if environ is None else environ
    bundle = load_bundle(root)
    if not bundle.document:
        return bundle
    location = env.get("BOROUGH_REGIONAL_CATALOG")
    if not location:
        return bundle
    pin = env.get("BOROUGH_REGIONAL_CATALOG_SHA256", "")
    try:
        mode = target(location, pin)
        raw = read_limited(Path(location)) if mode == "local" else from_cache(location, pin)
        return Catalog(validate_update(raw, pin, bundle.document), "verified " + mode + " update", raw)
    except (OSError, ValueError, KeyError, AttributeError, TypeError, RuntimeError, RecursionError):
        bundle.origin = "bundled (update unavailable or rejected)"
        return bundle


def write_snapshot(folder, root=ROOT):
    selected = select(root)
    if selected.raw is not None:
        (folder / SNAPSHOT).write_bytes(selected.raw)
    (folder / SELECTION).write_text(json.dumps({"origin": selected.origin}), encoding="utf-8")
    (folder / IDENTITY).write_text(selected.identity, encoding="ascii")
    return selected


def for_bake(job, expected, root=ROOT):
    if expected is None:
        return select(root)
    if not job:
        raise ValueError("The selected regional catalog requires its job snapshot.")
    folder = Path(job)
    bundle = load_bundle(root)
    try:
        if not isinstance(expected, str) or not re.fullmatch(r"[0-9]{1,10}:[0-9a-f]{64}", expected):
            raise ValueError("Invalid regional catalog identity")
        if read_limited(folder / IDENTITY).decode("ascii") != expected:
            raise ValueError("Mismatched regional catalog identity")
        if not bundle.document and expected == bundle.identity and not (folder / SNAPSHOT).is_file():
            return bundle
        if not bundle.document:
            raise ValueError("Missing installed registry")
        origin = json.loads(read_limited(folder / SELECTION))["origin"]
        raw = read_limited(folder / SNAPSHOT)
        pin = expected.split(":", 1)[1]
        if origin in ("bundled", "bundled (update unavailable or rejected)"):
            if pin != bundle.sha256:
                raise ValueError("The bundled catalog must match its seal")
        else:
            location = os.getenv("BOROUGH_REGIONAL_CATALOG", "")
            approved = os.getenv("BOROUGH_REGIONAL_CATALOG_SHA256", "")
            if pin != approved or origin != "verified " + target(location, approved) + " update":
                raise ValueError("The selected catalog must match the configured review pin")
        selected = Catalog(validate_update(raw, pin, bundle.document), origin, raw)
        if selected.identity != expected:
            raise ValueError("Mismatched regional catalog revision")
        return selected
    except (OSError, ValueError, KeyError, TypeError, RecursionError):
        raise ValueError("The selected regional catalog changed during area setup. Retry the area.") from None


class RejectRedirects(HTTPRedirectHandler):
    def redirect_request(self, request, response, status, reason, headers, destination):
        return None


def download_manifest(location, pin):
    """Read one bounded same-URL HTTPS response. The operator supplies the pin."""
    if target(location, pin) != "https":
        raise ValueError("Refresh requires an HTTPS manifest URL")
    deadline = time.monotonic() + REFRESH_TIMEOUT
    request = Request(location, headers={"Accept": "application/json", "User-Agent": "Borough Drive regional catalog"})
    try:
        with build_opener(RejectRedirects()).open(request, timeout=REFRESH_TIMEOUT) as response:
            raw = bytearray()
            while True:
                if time.monotonic() >= deadline:
                    raise ValueError("Regional catalog refresh timed out")
                chunk = response.read1(min(16384, LIMIT + 1 - len(raw)))
                if not chunk:
                    return bytes(raw)
                raw.extend(chunk)
                if len(raw) > LIMIT:
                    raise ValueError("Regional catalog response exceeds size limit")
    except HTTPError as error:
        error.close()
        if 300 <= error.code < 400:
            raise ValueError("Regional catalog redirects are disabled. Use the final reviewed HTTPS URL.") from None
        raise ValueError(f"Regional catalog server returned HTTP {error.code}") from None
    except (OSError, HTTPException):
        raise ValueError("Regional catalog HTTPS request did not complete") from None


def refresh(location, pin, root=ROOT):
    """Explicit operator action. The Create Area bake itself makes no catalog HTTP requests."""
    from area_downloads import save_cache
    if target(location, pin) != "https":
        raise ValueError("Refresh requires an HTTPS manifest URL")
    bundle = load_bundle(root)
    if not bundle.document:
        raise ValueError("Regional catalog refresh requires a sealed AreaBuilder installation")
    path = update_path(location, pin)
    if not path:
        raise ValueError("Area download cache is disabled or unavailable")
    raw = download_manifest(location, pin)
    document = validate_update(raw, pin, bundle.document)
    save_cache(path, raw, {"kind": "regional-catalog", "sha256": pin})
    if from_cache(location, pin) != raw:
        raise ValueError("Could not write regional catalog to the area cache")
    return document["revision"]


if __name__ == "__main__":
    import argparse
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("command", choices=("verify", "refresh", "snapshot"))
    parser.add_argument("location", nargs="?")
    parser.add_argument("sha256", nargs="?")
    args = parser.parse_args()
    try:
        if args.command == "verify":
            if args.location or args.sha256:
                parser.error("verify takes no additional arguments")
            bundle = load_bundle(ROOT)
            if not bundle.document:
                raise ValueError("This AreaBuilder has no installed regional catalog to verify.")
            print(f"Verified regional catalog revision {bundle.revision} with {len(bundle.document['assets'])} installed assets")
        elif args.command == "snapshot":
            if not args.location or args.sha256:
                parser.error("snapshot requires a job folder")
            folder = Path(args.location)
            try:
                write_snapshot(folder)
            except ValueError as error:
                (folder / ERROR).write_text(str(error)[:500], encoding="utf-8")
                raise
        else:
            if not (args.location and args.sha256):
                parser.error("refresh requires an HTTPS URL and an independently approved SHA-256")
            print(f"Cached regional catalog revision {refresh(args.location, args.sha256)}")
    except (OSError, ValueError, KeyError) as error:
        parser.exit(1, str(error) + "\n")
