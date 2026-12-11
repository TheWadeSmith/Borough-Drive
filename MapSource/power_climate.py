"""Regional monthly climatology accompanying a saved area."""
import json
import math
from queue import Empty, Queue
from threading import Thread
from urllib.parse import urlencode
from zlib import error as CompressionError

from area_downloads import ServiceError, cache_entry, cached, fetch, save_cache


ENDPOINT = "https://power.larc.nasa.gov/api/temporal/climatology/point"
MONTHS = "JAN FEB MAR APR MAY JUN JUL AUG SEP OCT NOV DEC ANN".split()
UNITS = {"T2M": "C", "PRECTOTCORR": "mm/day"}
LIMIT = 48 * 1024


def _decode(raw, lon, lat):
    data = json.loads(raw)
    header = data["header"]
    if "January 1991 - December 2020" not in header["range"]:
        raise ValueError("unexpected climatology period")
    point = data["geometry"]["coordinates"]
    if data["geometry"]["type"] != "Point" or not (
            abs(point[0] - lon) < .0011 and abs(point[1] - lat) < .0011):
        raise ValueError("unexpected climatology point")
    fill = header["fill_value"]
    if type(fill) not in (int, float) or not math.isfinite(fill):
        raise ValueError("missing fill value")
    parameters = {}
    for code, unit in UNITS.items():
        meta = data["parameters"][code]
        if meta["units"] != unit:
            raise ValueError("unexpected units for " + code)
        source = data["properties"]["parameter"][code]
        values = {}
        for month in MONTHS:
            value = source.get(month)
            valid = type(value) in (int, float) and math.isfinite(value) and value != fill
            values[month] = value if valid else None
        parameters[code] = {"name": meta["longname"], "units": unit, "values": values}
    if not any(value is not None for param in parameters.values() for value in param["values"].values()):
        raise ValueError("no climatology values")
    return dict(period=header["range"], sources=header["sources"], apiVersion=header["api"]["version"],
                timeStandard=header["time_standard"], returnedCoordinates=point, fillValue=fill, parameters=parameters)


def _request(url):
    # A DNS lookup or a trickling HTTP response can outlive a socket timeout.
    # A late reply has no access to the save, cache, or worker progress.
    replies = Queue(maxsize=1)
    def read():
        try:
            replies.put(fetch(url, LIMIT, 4, lambda _: None))
        except ServiceError as error:
            replies.put(error)
    Thread(target=read, daemon=True).start()
    try:
        reply = replies.get(timeout=5)
    except Empty:
        raise ServiceError("NASA POWER exceeded the five-second deadline") from None
    if isinstance(reply, ServiceError):
        raise reply
    return reply


def acquire(lon, lat):
    query = dict(parameters=",".join(UNITS), community="AG", longitude=f"{lon:.6f}", latitude=f"{lat:.6f}",
                 start=1991, end=2020, format="JSON")
    url = ENDPOINT + "?" + urlencode(query)
    record = dict(provider="NASA POWER", product="Regional monthly and annual climatology",
                  requestUrl=url, requestedLongitude=lon, requestedLatitude=lat)
    key = cache_entry(url)
    # This is a fixed historical period. Share the worker's bounded, clearable download cache.
    try:
        saved = cached(key, 365, max_bytes=LIMIT)
    except (RuntimeError, EOFError, CompressionError):
        saved = None
    decode_errors = (ValueError, TypeError, KeyError, IndexError, AttributeError, RecursionError, OverflowError)
    if saved:
        try:
            return dict(record, status="available", acquisition="cache", **_decode(saved[0], lon, lat))
        except decode_errors:
            pass  # Replace an obsolete or damaged payload only after validating a fresh response.
    try:
        raw = _request(url)
        result = _decode(raw, lon, lat)
    except ServiceError as error:
        return dict(record, status="unavailable", reason=str(error))
    except decode_errors:
        return dict(record, status="unavailable", reason="No usable climatology for this point and period")
    save_cache(key, raw, {"url": url})
    return dict(record, status="available", acquisition="network", **result)


def summary(record):
    if record["status"] != "available":
        return ""
    parameters = record["parameters"]
    temperature = parameters["T2M"]["values"]["ANN"]
    precipitation = parameters["PRECTOTCORR"]["values"]["ANN"]
    means = []
    if temperature is not None:
        means.append(f"{temperature:.1f} °C air")
    if precipitation is not None:
        means.append(f"{precipitation:.2f} mm/day precipitation")
    return "NASA POWER · 1991–2020 means · " + " · ".join(means) if means else ""
