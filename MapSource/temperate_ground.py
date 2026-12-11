"""Decorative grass on otherwise unclassified ground in humid eastern US districts."""
import base64
import io

import numpy as np
from PIL import Image, ImageFilter
import shapely
from shapely.geometry import LineString

from ground_materials import ground_dimensions


def humid_east(origin, country):
    lon, lat = origin
    return country in ("", "US") and -89 <= lon <= -66.5 and 29 <= lat <= 47.5


def keep_finish(tags):
    # Planning polygons can encompass more than one finish. A residential or
    # park boundary alone is not a hard surface; these uses have competing finishes.
    return (tags.get("surface", "") not in ("", "grass", "turf")
            or tags.get("landuse") in {"industrial", "commercial", "retail", "construction", "brownfield",
                                        "quarry", "landfill", "railway", "military", "farmyard", "farmland",
                                        "orchard", "vineyard", "allotments", "flowerbed", "plant_nursery"}
            or tags.get("natural") in {"wetland", "water", "beach", "sand", "dune", "bare_rock",
                                       "scree", "shingle", "mud", "heath", "glacier"}
            or tags.get("leisure") in {"garden", "playground", "pitch", "track", "swimming_pool"}
            or tags.get("amenity") in {"parking", "parking_space", "fountain", "fuel", "grave_yard"}
            or tags.get("highway") or tags.get("area:highway") or tags.get("footway")
            or tags.get("aeroway") or tags.get("railway") or tags.get("construction"))


def plausible_grass(rgb, nir):
    """Keep mineral/impervious signatures. Shadow and missing pixels use the regional default."""
    r, g, b = np.moveaxis(rgb, -1, 0)
    dark = np.maximum.reduce([r, g, b]) < 28
    leafy = (g > r * 1.04) & (g > b * 1.05)
    if nir is None:
        return dark | leafy
    # Near infrared picks up living vegetation on muted lawns in leaf-off photos.
    return dark | leafy | ((nir - r > .22 * (nir + r + 1)) & (g >= b * 1.04) & (g > r * .87))


def keep_tile_landuse(props):
    # OpenMapTiles folds several OSM keys into a single landuse class.
    usage = props.get("class")
    return (usage in ("pitch","track","playground","garden","cemetery","grave_yard",
                      "railway","sand","rock","wetland","parking","school","hospital")
            or keep_finish({**props, "landuse": usage}))


def tile_route_margin(props):
    if props.get("brunnel") in ("bridge","tunnel"):
        return 0
    classes = {props.get("class"), props.get("subclass")}
    if classes & {"rail", "railway", "light_rail", "narrow_gauge", "tram", "transit"}:
        return 3.
    if classes & {"path", "pedestrian", "footway", "cycleway", "sidewalk", "steps", "track", "bridleway"}:
        return 2.2
    return 0


def airfield_axis_width(tags):
    kind=tags.get("aeroway") or tags.get("class")
    if kind not in ("runway","taxiway"):return None
    from carriageways import measured_width
    # Retain the finish underneath a mapped axis. With no measured width, reserve
    # only a narrow runway/taxiway strip, leaving adjacent airport grounds available.
    return measured_width(str(tags.get("width",""))) or (18. if kind=="runway" else 7.5)


def mapped_route_corridors(ways, nodes):
    # Some paths and rail rights-of-way have an axis but no separately meshed
    # surface. Keep the existing finish beneath these routes too.
    from mapped_ground import measured_width
    for tags, refs in ways.values():
        kind = tags.get("highway")
        rail = tags.get("railway") in ("rail","light_rail","tram","narrow_gauge","preserved")
        airfield=airfield_axis_width(tags) if tags.get("aeroway") else None
        if not rail and not airfield and kind not in ("footway", "path", "pedestrian", "steps", "cycleway", "bridleway", "track"):
            continue
        if tags.get("bridge","no") != "no" or tags.get("tunnel","no") != "no":
            continue
        if len(refs) < 2 or tags.get("area") == "yes" or any(ref not in nodes for ref in refs):
            continue
        width = airfield or measured_width(tags.get("width")) or (6. if rail else 3.5 if kind in ("pedestrian","track") else 1.8)
        yield LineString([nodes[ref] for ref in refs]).buffer(width / 2, cap_style=2)


def grass_samples(xs, zs, photo, labels, bounds, exclusions):
    result = np.ones(xs.shape, dtype=bool)
    if photo is not None and photo.rgb is not None:
        i = np.floor((xs - photo.x) / photo.dx).astype(int)
        j = np.floor((photo.z - zs) / photo.dz).astype(int)
        inside = (i >= 0) & (j >= 0) & (i < photo.rgb.shape[1]) & (j < photo.rgb.shape[0])
        u, v = j[inside], i[inside]
        result[inside] = plausible_grass(photo.rgb[u, v], None if photo.nir is None else photo.nir[u, v])
    if labels is not None:
        x0, z0, x1, z1 = bounds
        h, w = labels.shape
        i = np.floor((xs - x0) * w / (x1 - x0)).astype(int)
        j = np.floor((z1 - zs) * h / (z1 - z0)).astype(int)
        inside = (i >= 0) & (j >= 0) & (i < w) & (j < h)
        code = np.zeros(result.shape, dtype=np.uint8)
        code[inside] = labels[j[inside], i[inside]]
        # Chesapeake classes 3/4/5 are tree, scrub and low vegetation. Classes
        # 10-12 are canopy over man-made surfaces and remain with the original finish.
        known = (code >= 1) & (code <= 12)
        result[known] = (code[known] >= 3) & (code[known] <= 5)
    # Pixel centres are supplied in north-to-south rows. Limit each street or
    # parcel query to its row span before checking exact polygon membership.
    southward = -zs if np.all(zs[1:] <= zs[:-1]) else None
    for geom in exclusions:
        if geom.is_empty:
            continue
        x0, z0, x1, z1 = geom.bounds
        rows = slice(None) if southward is None else slice(
            southward.searchsorted(-z1), southward.searchsorted(-z0, side="right"))
        x, z, eligible = xs[rows], zs[rows], result[rows]
        selected = eligible & (x >= x0) & (x <= x1) & (z >= z0) & (z <= z1)
        if selected.any():
            eligible[selected] &= ~shapely.intersects_xy(geom, x[selected], z[selected])
    return result


def finish_unclassified(data, hx, hz, remaining, photo, labels, bounds, exclusions):
    """Reassign only the soil share of the saved visual mask; keep physical owners exact."""
    if remaining.is_empty:
        return 0
    w, h, metres = ground_dimensions(hx, hz)
    if "groundBlend" in data:
        with Image.open(io.BytesIO(base64.b64decode(data["groundBlend"]))) as image:
            cover = np.asarray(image).copy()
    else:
        xs = -hx + (np.arange(w) + .5) * 2 * hx / w
        zs = hz - (np.arange(h) + .5) * 2 * hz / h
        cover = np.zeros((h, w, 3), dtype=np.uint8)
        cover[:, :, 0] = shapely.contains_xy(remaining, xs[None, :], zs[:, None]) * 255
    rows, cols = np.nonzero(cover[:, :, 0])
    xs = -hx + (cols + .5) * 2 * hx / w
    zs = hz - (rows + .5) * 2 * hz / h
    eligible = grass_samples(xs, zs, photo, labels, bounds, exclusions)
    # The saved raster is already feathered over its neighbours. Limit the change
    # to centres still owned by unclassified terrain, including at pavement edges.
    eligible[eligible] = shapely.contains_xy(remaining, xs[eligible], zs[eligible])
    if not eligible.any():
        return 0
    mask = np.zeros((h, w), dtype=np.uint8)
    mask[rows[eligible], cols[eligible]] = 255
    feather = np.asarray(Image.fromarray(mask).filter(ImageFilter.GaussianBlur(.45 / metres)))
    transfer = np.minimum(cover[:, :, 0], feather)
    transfer[mask == 0] = 0
    transfer = np.minimum(transfer, 255 - cover[:, :, 1])
    cover[:, :, 0] -= transfer
    cover[:, :, 1] += transfer
    encoded = io.BytesIO()
    Image.fromarray(cover).save(encoded, "PNG")
    data["groundBlend"] = base64.b64encode(encoded.getvalue()).decode("ascii")
    return round(float(transfer.sum()) * (2 * hx / w) * (2 * hz / h) / 255)
