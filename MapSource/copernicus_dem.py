"""Read native Copernicus GLO-30 surface heights over the district from public COG blocks."""
import io
import math
import struct
import time
import zlib
from urllib.request import Request, urlopen

import numpy as np
from PIL import Image
from PIL.TiffImagePlugin import ImageFileDirectory_v2

ROOT = "https://copernicus-dem-30m.s3.eu-central-1.amazonaws.com"
NAME = "Copernicus DEM GLO-30 digital surface model"
GRID_KEYS = (1, 1, 0, 4, 1024, 0, 1, 2, 1025, 0, 1, 2,
             2048, 0, 1, 4326, 4096, 0, 1, 3855)  # WGS84 posts; EGM2008 metres
TERMS = ("https://dataspace.copernicus.eu/sites/default/files/media/files/2025-06/"
         "copernicus_contributing_mission_data_access_v2_cop_dem_licenses.pdf")
CREDIT = ("produced using Copernicus WorldDEM-30 © DLR e.V. 2010-2014 and © Airbus Defence "
          "and Space GmbH 2014-2018 provided under COPERNICUS by the European Union and ESA; "
          "all rights reserved")


def _tile_url(south, west):
    name = (f"Copernicus_DSM_COG_10_{'N' if south >= 0 else 'S'}{abs(south):02d}_00_"
            f"{'E' if west >= 0 else 'W'}{abs(west):03d}_00_DEM")
    return f"{ROOT}/{name}/{name}.tif"


def _block(data, width, height):
    # TIFF floating-point predictor 3 stores byte planes with horizontal differences.
    decoder = zlib.decompressobj()
    expected = width * height * 4
    try:
        raw = decoder.decompress(data, expected + 1)
    except zlib.error as exc:
        raise ValueError("Invalid Copernicus tile compression") from exc
    if len(raw) != expected or not decoder.eof:
        raise ValueError("Invalid Copernicus float tile")
    encoded = np.frombuffer(raw, dtype=np.uint8).reshape(height, width * 4)
    planes = np.cumsum(encoded, axis=1, dtype=np.uint8).reshape(height, 4, width)
    return np.ascontiguousarray(planes.transpose(0, 2, 1)).view(">f4").reshape(height, width)


def valid_cached_crop(raw, bounds):
    """Check that a saved DSM still covers precisely the registered source posts."""
    west, south, east, north = map(float, bounds.split(","))
    try:
        with Image.open(io.BytesIO(raw)) as image:
            if image.format != "TIFF" or image.mode != "F" or image.width*image.height > 2_000_000:
                return False
            dx, dy, _ = image.tag_v2[33550]
            columns = round(1/dx)
            if columns not in (3600,2400,1800,1200,720,360) or dx != 1/columns or dy != 1/3600:
                return False
            left, top = math.floor(west*columns), math.floor(-north*3600)
            if (image.size != (math.ceil(east*columns)-left+1, math.ceil(-south*3600)-top+1)
                    or image.tag_v2[33922] != (0.,0.,0.,left/columns,-top/3600,0.)
                    or image.tag_v2[34735] != GRID_KEYS):
                return False
            heights = np.asarray(image)
            return bool(np.all(np.isfinite(heights) & (heights >= -500) & (heights <= 9000)))
    except (OSError, ValueError, TypeError, KeyError, ArithmeticError, Image.DecompressionBombError):
        return False


def acquire(bounds):
    west, south, east, north = map(float, bounds.split(","))
    if not (-180 <= west < east < 180 and -90 < south < north < 90
            and east - west <= 1 and north - south <= 1):
        raise ValueError("District is outside the bounded Copernicus reader")
    deadline = time.monotonic() + 30
    transferred = 0
    tiles = {}

    def read(url, offset, size):
        nonlocal transferred
        remaining = deadline - time.monotonic()
        if not (0 < size <= 5 * 1024 ** 2 and transferred + size <= 40 * 1024 ** 2 and remaining > 0):
            raise ValueError("Copernicus district request exceeded its budget")
        request = Request(url, headers={"Range": f"bytes={offset}-{offset+size-1}",
                                       "User-Agent": "Borough Drive area generator"})
        with urlopen(request, timeout=min(8, remaining)) as reply:
            if reply.status != 206 or not reply.headers.get("Content-Range", "").startswith(
                    f"bytes {offset}-{offset+size-1}/"):
                raise ValueError("Copernicus source did not serve the requested range")
            payload = bytearray()
            while len(payload) < size:
                chunk = reply.read1(min(128 * 1024, size - len(payload)))
                if time.monotonic() > deadline:
                    raise ValueError("Copernicus district read timed out")
                if not chunk:
                    break
                payload.extend(chunk)
        if len(payload) != size:
            raise ValueError("Incomplete Copernicus source range")
        transferred += size
        return payload

    def header(lat, lon):
        url = _tile_url(lat, lon)
        if url not in tiles:
            stream = io.BytesIO(read(url, 0, 16384))
            try:
                d = ImageFileDirectory_v2(stream.read(8))
                stream.seek(d.next)
                d.load(stream)
            except (SyntaxError, struct.error) as exc:
                raise ValueError("Invalid Copernicus TIFF directory") from exc
            keys = d[34735]
            geo = dict((keys[i], keys[i + 1:i + 4]) for i in range(4, len(keys), 4))
            if ((d[257], d[258], d[259], d[277], d[317], d[339]) != (3600, (32,), 8, 1, 3, (3,))
                    or geo.get(1025) != (0, 1, 2) or geo.get(2048) != (0, 1, 4326)
                    or d[256] not in (3600, 2400, 1800, 1200, 720, 360)
                    or d[322] != 1024 or d[323] != 1024
                    or d[33922][:5] != (0., 0., 0., lon, lat + 1)
                    or not np.allclose(d[33550][:2], (1 / d[256], 1 / 3600), atol=1e-12, rtol=0)):
                raise ValueError("Unexpected Copernicus grid or encoding")
            tiles[url] = d
        return url, tiles[url]

    # The COG's top-left sample is a grid point. Include the bracketing source
    # samples so the existing terrain sampler can interpolate to the requested edges.
    row = np.arange(math.floor(-north * 3600), math.ceil(-south * 3600) + 1)
    bands = -(row // 3600) - 1
    west_tile = math.floor(west)
    per_degree = max(header(int(b), west_tile)[1][256] for b in np.unique(bands))
    col = np.arange(math.floor(west * per_degree), math.ceil(east * per_degree) + 1, dtype=np.int64)
    if len(row) * len(col) > 2_000_000 or col[-1] >= 180 * per_degree or row[-1] >= 90 * 3600:
        raise ValueError("Copernicus district exceeds the source grid budget")
    levels = np.empty((len(row), len(col)), dtype=np.float32)
    for lat in np.unique(bands):
        rows = np.flatnonzero(bands == lat)
        y = row[rows] % 3600
        width = header(int(lat), west_tile)[1][256]
        # A latitude-band boundary may change the native longitudinal spacing.
        # Keep the finer lattice and interpolate the coarser band at its true
        # source coordinates, including the first post of the next longitude tile.
        native, remainder = np.divmod(col * width, per_degree)
        right = native + (remainder != 0)
        stations = np.unique(np.concatenate((native, right)))
        samples = np.empty((len(rows), len(stations)), dtype=np.float32)
        for lon in np.unique(stations // width):
            cols = np.flatnonzero(stations // width == lon)
            url, d = header(int(lat), (int(lon)+180)%360-180)
            if d[256] != width:
                raise ValueError("Copernicus source grid mismatch")
            x = stations[cols] % width
            for by in np.unique(y // d[323]):
                iy = np.flatnonzero(y // d[323] == by)
                for bx in np.unique(x // d[322]):
                    ix = np.flatnonzero(x // d[322] == bx)
                    block = int(by * math.ceil(d[256] / d[322]) + bx)
                    data = _block(read(url, d[324][block], d[325][block]), d[322], d[323])
                    samples[np.ix_(iy, cols[ix])] = data[np.ix_(y[iy] % d[323], x[ix] % d[322])]
        if not np.all(np.isfinite(samples) & (samples >= -500) & (samples <= 9000)):
            raise ValueError("Incomplete Copernicus elevation coverage")
        left_values = samples[:, np.searchsorted(stations, native)]
        right_values = samples[:, np.searchsorted(stations, right)]
        levels[rows] = left_values + (right_values-left_values)*(remainder/per_degree)
    tags = ImageFileDirectory_v2()
    tags.tagtype[33550] = tags.tagtype[33922] = 12
    tags.tagtype[34735] = 3
    tags[33550] = (1 / per_degree, 1 / 3600, 0.)
    tags[33922] = (0., 0., 0., float(col[0]) / per_degree, -float(row[0]) / 3600, 0.)
    tags[34735] = GRID_KEYS
    output = io.BytesIO()
    Image.fromarray(levels).save(output, format="TIFF", tiffinfo=tags)
    return output.getvalue(), dict(name=NAME, tiles=list(tiles), bounds=bounds, license=TERMS,
                                   attribution=CREDIT, verticalDatum="EGM2008", gridVersion=2, bytesRead=transferred,
                                   use="Regional surface elevation fallback; may include trees and buildings.")
