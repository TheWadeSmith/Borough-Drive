"""Typed attribution shared by the converter and sealed runtime registry."""
import re
from urllib.parse import urlsplit

LICENSE_PATHS = {"CC0-1.0":"/publicdomain/zero/1.0", "CC-BY-4.0":"/licenses/by/4.0"}
SHA = re.compile(r"[0-9a-f]{64}")
FILENAME = re.compile(r"[A-Za-z0-9][A-Za-z0-9_.-]{0,95}")


def model_credits(assets):
    """Human-readable credits for the external art used in a shared district."""
    lines = set()
    for asset in assets.values():
        receipt = asset.get("provenance", {})
        if receipt.get("license") in LICENSE_PATHS:
            source = receipt.get("sourceUrl") or receipt["source"]
            lines.add(f"{receipt['title']} by {receipt['attribution']}. {source}\n"
                      f"{receipt['license']} {receipt['licenseUrl']}\n{receipt['modifications']}\n")
    return "".join(sorted(lines))


def landmark_model_credits(records):
    """Format the licensed model credits carried by emitted landmarks."""
    return "".join(f"{record['name']} by {record['creator']}. {record['modelSource']}\n"
                   f"{record['license']} {record['licenseUrl']}\n{record['modifications']}\n"
                   for record in records if record.get("license")=="CC BY 4.0" and record.get("creator"))


def safe_text(value):
    return isinstance(value, str) and 0 < len(value) <= 700 and not any(ord(c) < 32 or ord(c) == 127 for c in value)


def attribution(receipt, source_field):
    license_id = receipt.get("license")
    source = receipt.get("sourceUrl") or receipt.get("source")
    author = receipt.get("attribution")
    if not all(safe_text(v) for v in (license_id, source, author)):
        raise ValueError("Missing typed source, license or author attribution")
    result = {"license":license_id, "attribution":author, source_field:source}
    if license_id == "LicenseRef-Borough-Drive-Project":
        result["sourceType"] = "project-authored"
        if "sourceSHA256" in receipt:
            value = receipt["sourceSHA256"]
            if not isinstance(value, str) or not SHA.fullmatch(value):
                raise ValueError("Invalid project source SHA-256")
            result["sourceSHA256"] = value
        return result
    if license_id not in LICENSE_PATHS:
        raise ValueError("External rights must be CC0 1.0 or CC BY 4.0")
    src = urlsplit(source)
    if src.scheme != "https" or not src.hostname or src.username is not None or src.password is not None or src.query or src.fragment:
        raise ValueError("Expected a public HTTPS attribution source without private URL parameters")
    for name in ("licenseUrl","title","modifications"):
        if not safe_text(receipt.get(name)):
            raise ValueError(f"Missing typed attribution field {name}")
        result[name] = receipt[name]
    url = urlsplit(result["licenseUrl"])
    if (url.scheme not in ("https","http") or url.netloc != "creativecommons.org" or url.query or url.fragment
            or url.path.rstrip("/") != LICENSE_PATHS[license_id]):
        raise ValueError("License URL does not match reviewed rights")
    hashes = receipt.get("upstreamSHA256")
    if (not isinstance(hashes, dict) or not 1 <= len(hashes) <= 8
            or any(not isinstance(k,str) or not FILENAME.fullmatch(k) or not isinstance(v,str) or not SHA.fullmatch(v)
                   for k,v in hashes.items())):
        raise ValueError("Expected a typed source file SHA-256 roster")
    result.update(upstreamSHA256=dict(hashes), sourceType="third-party-reviewed")
    return result
