
"""Inventory a Borough Drive saved area. Run with the AreaBuilder Python (numpy and shapely).

The report describes saved evidence, opening ledgers and a sparse mesh witness.
It is offline and does not infer that a door is usable from a plaque, address,
mapped entrance or visible mesh. Whole City pages have no building-level key.

The optional entry witness JSON names archiveSha256 and a buildings array.
Each row has a unique featureId and either emission (kind and reference),
thresholdReached (a controller receipt reference), or both.
"""
import argparse
from collections import Counter, defaultdict
import gzip
import hashlib
import json
import math
from pathlib import Path
import re
import struct
import xml.etree.ElementTree as ET
from zipfile import ZipFile

import numpy as np
from shapely import make_valid
from shapely.geometry import LineString, Point, Polygon, box
from shapely.ops import polygonize, unary_union
from shapely.strtree import STRtree


SCOPE_TAGS = ("building", "building:use", "building:part", "building:levels", "building:material",
              "building:windows", "windows", "height", "min_height", "roof:shape", "roof:height", "entrance",
              "doors", "building:doors", "location", "level", "addr:housenumber", "addr:street")
SERVICE_USES = {"garage", "garages", "shed", "outbuilding", "hut", "service", "kiosk", "greenhouse",
                "carport", "roof", "transformer_tower", "barn", "silo", "farm_auxiliary"}
SHELL_LAYERS = ("Buildings", "Shaped roofs", "Surveyed roof planes", "Tower setbacks",
                "Raised building parts", "Arcade shops", "District finish ")
VERTEX = np.dtype([("xyz", "<f4", 3), ("other", "V12")])
EXPLICITLY_NO_WINDOWS = ("building:windows", "windows")
EXPLICITLY_NO_DOORS = ("entrance", "building:doors", "doors")
ENTRY_RESERVATIONS = {
    "entrance", "shop entrance", "fitted porch doorway", "lobby entrance", "civic entrance",
    "measured entrance", "photo entrance", "mapped door", "door and hood", "authored Church entrance",
    "restaurant entry", "restaurant door", "sourced stoop entrance", "sourced raised entrance",
    "inferred low threshold", "reviewed entry",
}


def decode(archive, path):
    raw = archive.read(path)
    return json.loads(gzip.decompress(raw) if path.endswith(".gz") else raw)


def feature_id(value):
    if value is None or value == "":
        return None
    value = str(value)
    if value.isdecimal():
        return "way/"+value
    return value if "/" in value and not value.startswith("/") else None


def polygons(geom):
    if geom.geom_type == "Polygon":
        yield geom
    else:
        for part in getattr(geom, "geoms", ()):
            yield from polygons(part)


def osm_footprints(archive, config, play, view):
    name = f"Sources/{config['id']}.osm.gz"
    if name not in archive.namelist():
        names = [n for n in archive.namelist() if n.startswith("Sources/") and n.endswith(".osm.gz")]
        if not names:
            return [], None, []
        if len(names) != 1:
            raise ValueError("Several OSM captures exist, but no exact saved district input")
        name = names[0]
    root = ET.fromstring(gzip.decompress(archive.read(name)))
    lon, lat = config["longitude"], config["latitude"]
    sx, sz = 111320*math.cos(math.radians(lat)), 111070
    nodes = {n.attrib["id"]: ((float(n.attrib["lon"])-lon)*sx, (float(n.attrib["lat"])-lat)*sz)
             for n in root.findall("node")}
    tags = lambda e: {t.attrib["k"]: t.attrib["v"] for t in e.findall("tag")}
    ways = {w.attrib["id"]: [nodes[n.attrib["ref"]] for n in w.findall("nd") if n.attrib["ref"] in nodes]
            for w in root.findall("way")}
    output, excluded, used = [], [], set()

    def keep(owner, metadata, geom):
        source_type = metadata.get("building")
        role = "building" if source_type and source_type not in ("no", "roof") else "part" if "building:part" in metadata else "accessory"
        if source_type in ("roof", "bridge") or metadata.get("location") == "underground":
            role = "accessory"
        minimum = metadata.get("min_height","")
        if role=="building" and (match:=re.match(r"\s*(\d+(?:\.\d+)?)",minimum)):
            feet = bool(re.search(r"(?:ft|feet|foot)\b|'",minimum,re.I))
            inches = re.search(r"'\s*(\d+(?:\.\d+)?)",minimum)
            height = float(match[1])*(.3048 if feet else 1.)+(float(inches[1])*.0254 if inches else 0.)
            if height>=2:
                role = "accessory"
        clipped = geom.intersection(view)
        selection = [p for p in polygons(clipped) if not p.is_empty and p.area>1]
        if not selection:
            reason = "outside retained extent" if clipped.is_empty else "below polygon area minimum"
            excluded.append({"featureId":owner,"kind":role,"reason":reason})
            return
        for footprint in selection:
            point = footprint.representative_point()
            scope = "playable" if play.covers(point) else "backdrop"
            output.append((owner, role, scope, footprint, {k: metadata[k] for k in SCOPE_TAGS if k in metadata}))

    for relation in root.findall("relation"):
        metadata = tags(relation)
        if metadata.get("type") != "multipolygon" or not (metadata.get("building") or metadata.get("building:part")):
            continue
        members = defaultdict(list)
        outer_ids = []
        for member in relation.findall("member"):
            ref = member.attrib["ref"]
            role = member.get("role") or "outer"
            if member.get("type") != "way" or role not in ("outer","inner") or len(ways.get(ref,())) < 2:
                continue
            members[role].append(LineString(ways[ref]))
            if role=="outer":
                outer_ids.append(ref)
        outer = unary_union(list(polygonize(members["outer"])))
        owner = "relation/"+relation.attrib["id"]
        if outer.is_empty:
            excluded.append({"featureId":owner,"reason":"multipolygon outer rings did not close"})
        else:
            used.update(outer_ids)
            holes = unary_union(list(polygonize(members["inner"])))
            keep(owner, metadata, outer.difference(holes))
    for way in root.findall("way"):
        key = way.attrib["id"]
        metadata = tags(way)
        points = ways[key]
        if not (metadata.get("building:part") or metadata.get("building") not in (None,"","no")):
            continue
        owner = "way/"+key
        if key in used:
            excluded.append({"featureId":owner,"reason":"outer member of a building relation"})
        elif len(points)<4 or points[0]!=points[-1]:
            excluded.append({"featureId":owner,"reason":"missing closed source geometry"})
        else:
            keep(owner, metadata, make_valid(Polygon(points)))
    return output, name, excluded


def metric(value):
    return type(value) in (int,float) and math.isfinite(value)


def positive(value):
    return metric(value) and value>0


def evidence(status, reason, **details):
    return {"status":status, "reason":reason, **details}


def recorded_source(value):
    s = (value or "").casefold()
    if not s:
        return "unknown"
    if "lidar" in s or "surface" in s:
        return "measured_fit"
    if any(word in s for word in ("inferred","estimate","heuristic","regional","overture","microsoft")):
        return "inferred"
    return "recorded"


def assess(row, raw_tags, cited, witness=None):
    a = row.get("architecture") or {}
    use = a.get("resolvedUse") or row.get("use")
    plan = a.get("elevationPlan") or {}
    street = [w for w in plan.get("streetWalls", ()) if w.get("role") == "street"]
    exclusions = list(dict.fromkeys([v.get("role") for v in plan.get("streetWalls", ())
                                    if v.get("role") not in (None,"street")]))
    docs = a.get("documentedStreetOpenings") or {}
    row_entrance = a.get("documentedStreetEntrance")
    existing = row_entrance or docs.get("entrance") or (a.get("observedWalkup") or {}).get("entrance")
    recovery = (a.get("frontageRecovery") if a else row.get("frontageRecovery")) or []
    fitted = [entry for item in recovery if isinstance(item,dict) and isinstance(entry:=item.get("entry"),dict)
              and entry.get("status") in ("documented","inferred","emitted","fitted")
              and metric(entry.get("axisM")) and metric(entry.get("sillY"))]
    fitted_grade = any(metric(entry.get("thresholdRunM")) and entry["thresholdRunM"]>=0
                       and positive(entry.get("clearApproachM")) for entry in fitted)
    new_windows = sum(w["count"] for item in recovery if isinstance(item,dict) and isinstance(w:=item.get("windows"),dict)
                      and w.get("status") not in ("withheld","not_applicable","unknown")
                      and positive(w.get("count")))
    authored = (a.get("authoredFrontage") or {}).get("faces", ())
    counted_authored = sum(bool(f.get("doorwayM")) for f in authored)
    clearance = a.get("openingClearance") or {}
    all_count = clearance.get("windows")
    reservations = {name: count for name, count in (clearance.get("reserved") or {}).items()
                    if name in ENTRY_RESERVATIONS and type(count) is int and count > 0}
    observed = (len(docs.get("windows", ())) + sum(len(f.get("windowBoxesM", ())) for f in authored)
                + ((a.get("observedWalkup") or {}).get("windowCount") or 0))
    lower = a.get("inferredAddressedFrontage")
    if not isinstance(lower, dict):
        lower = {}
    legacy_entry = lower.get("entry")
    legacy_edge = lower.get("edge")
    if (isinstance(legacy_edge,(tuple,list)) and len(legacy_edge)==2
            and all(isinstance(pt,(tuple,list)) and len(pt)==2 and all(map(metric,pt)) for pt in legacy_edge)):
        legacy_span = math.dist(*legacy_edge)
    else:
        legacy_span = 0.
    if (not isinstance(legacy_entry,dict) or legacy_entry.get("status")!="emitted" or not positive(legacy_span)
            or not metric(legacy_entry.get("axisM")) or not -.001<=legacy_entry["axisM"]<=legacy_span+.001
            or not metric(legacy_entry.get("sillY")) or not positive(legacy_entry.get("widthM"))
            or legacy_entry["widthM"]>legacy_span+.001):
        legacy_entry = None
    fallback = a.get("inferredFrontDoors") or 0
    stock_entry = (a.get("streetCarpentry") or {}).get("doorM") is not None
    elevations = a.get("streetElevations", ())
    tenant_doors = sum(unit.get("doorM") is not None for face in elevations for unit in face.get("units", ()))
    niche = use in SERVICE_USES or a.get("streetAssembly") in ("domestic outbuilding","public toilets")
    explicitly_blank = any(raw_tags.get(k)=="no" for k in EXPLICITLY_NO_WINDOWS)
    explicitly_no_door = any(raw_tags.get(k)=="no" for k in EXPLICITLY_NO_DOORS)
    source_requires_door = bool(cited and any(cited.get(k) for k in ("door","stoopEntry","raisedEntry")))
    public = bool(street)
    flags = []
    witness = witness or {}
    documented_entry = bool(existing or counted_authored)
    emitted_receipt = documented_entry or bool(fitted or legacy_entry or stock_entry or tenant_doors or a.get("entranceRendered"))
    planned_entry = bool(fallback or a.get("assembledEntranceWalls"))
    mapped_entry = bool(a.get("mappedEntrances") or raw_tags.get("entrance") not in (None,"","no"))
    if observed_entry := witness.get("emission"):
        emission = evidence("observed_emitted","door geometry verified against this archive",
                            kind=observed_entry["kind"], reference=observed_entry["reference"])
    elif legacy_entry and not (documented_entry or fitted or stock_entry or tenant_doors or a.get("entranceRendered")):
        emission = evidence("saved_emission_receipt","legacy addressed frontage emitted a doorway",
                            edge=lower["edge"],entry=legacy_entry)
    elif emitted_receipt:
        emission = evidence("saved_emission_receipt","an owner recorded an emitted entry")
    elif explicitly_no_door:
        emission = evidence("not_applicable","explicit no-door tag")
    elif reservations:
        emission = evidence("reserved_only","entry space reserved before or independently of door emission")
    elif planned_entry:
        emission = evidence("planned_only","an entrance or frontage owner was assigned without an emission receipt")
    else:
        emission = evidence("unknown","no emission evidence")

    frontage = (evidence("recorded","exposed street wall in elevation plan",faceCount=len(street),edges=[w["edge"] for w in street])
                if public else evidence("not_applicable" if niche else "unknown",
                "service/accessory shell" if niche else "no public face recorded; exposure unverified", exclusions=exclusions))
    if documented_entry:
        entrance = evidence("documented","an authored entrance receipt exists", entry=existing, authoredCount=counted_authored)
    elif source_requires_door:
        entrance = evidence("missing_documented_receipt","documented entrance schedule has no saved authored entry",
                            source=cited.get("source"), otherEntryEvidence=bool(emitted_receipt or observed_entry))
        flags.append("documented_entrance_receipt_missing")
    elif observed_entry:
        entrance = evidence("observed_emitted","door visible in a same-archive evidence check")
    elif explicitly_no_door:
        entrance = evidence("not_applicable","explicit no-door tag")
    elif fitted:
        entrance = evidence("inferred","face-specific emitted entry receipt from frontage recovery",count=len(fitted))
    elif legacy_entry:
        entrance = evidence("inferred","legacy addressed frontage doorway",edge=lower["edge"],entry=legacy_entry)
    elif emitted_receipt:
        entrance = evidence("inferred","emitted joinery or tenant unit ledger",
                            tenantUnitCount=tenant_doors, rowDoorAxisM=(a.get("streetCarpentry") or {}).get("doorM"))
    elif reservations or planned_entry:
        entrance = evidence(emission["status"],emission["reason"])
    elif mapped_entry:
        entrance = evidence("unknown","mapped entrance evidence without emitted doorway receipt", mappedCount=a.get("mappedEntrances"))
    elif public and not niche:
        entrance = evidence("unknown","no entrance is recorded on the exposed building; check ownership and evidence")
        flags.append("public_entry_unrecorded")
    else:
        entrance = evidence("not_applicable" if niche else "unknown",
                            "service/accessory shell; infer no public entrance requirement" if niche else "public entrance applicability unknown")

    if entrance["status"] != "not_applicable" and emission["status"] in ("reserved_only","planned_only","unknown"):
        if mapped_entry:
            flags.append("mapped_entry_emission_unverified")
        if emission["status"] in ("reserved_only","planned_only"):
            flags.append("entry_emission_unverified")
    threshold_access = (evidence("controller_threshold_reached","same-archive controller traversal to the threshold",
                                 reference=witness["thresholdReached"]) if witness.get("thresholdReached")
                        else evidence("not_applicable" if entrance["status"]=="not_applicable" else "unverified",
                                      "no controller result to this threshold"))

    grounded = a.get("groundedShopFrontages") or []
    sourced_sill = (docs.get("entrance") or {}).get("sillY")
    if metric(sourced_sill) or (existing and (existing.get("treads") or existing.get("landingM")
                                            or metric(existing.get("thresholdY")))):
        grade = evidence("fit_recorded","entry ledger contains fitted threshold or treads; actual traversability unverified")
    elif counted_authored and any(positive(f.get("tiers")) and f.get("thresholdY") is not None for f in authored):
        grade = evidence("fit_recorded","authored treads and threshold recorded; actual traversability unverified")
    elif grounded or fitted_grade:
        grade = evidence("fit_recorded","face-specific approach fit; actual traversability unverified")
    elif emitted_receipt or observed_entry or public and a.get("mappedEntrances"):
        grade = evidence("unknown","door or entry evidence without world-space walking fit")
        if not niche:
            flags.append("entry_grade_unverified")
    else:
        grade = evidence("not_applicable" if entrance["status"]=="not_applicable" else "unknown",
                         "no applicable entry" if entrance["status"]=="not_applicable" else "no entry grade evidence")
    if observed:
        windows = evidence("documented","saved authored openings", documentedCount=observed, buildingWideCount=all_count)
    elif explicitly_blank:
        windows = evidence("not_applicable","blank walls supported by an explicit no-windows tag")
    elif new_windows:
        windows = evidence("inferred","face-specific emitted windows from frontage recovery",
                           count=new_windows,buildingWideCount=all_count)
    elif public and not niche and (all_count == 0 and not a.get("modeledUpperWindows") and not a.get("displayBays")
                                   and not a.get("reconstructedFacades") and not lower.get("upperWindows")):
        windows = evidence("review","zero tracked openings, no saved frontage schedule; confirm blank visually",
                           buildingWideCount=0)
        flags.append("potential_blank_public_front")
    elif positive(all_count) or a.get("modeledUpperWindows") or lower.get("upperWindows"):
        windows = evidence("inferred","opening counts are building-wide and do not validate individual street faces",
                           buildingWideCount=all_count, modeledUpperCount=a.get("modeledUpperWindows"))
    else:
        windows = evidence("not_applicable" if niche else "unknown",
                           "service/accessory shell" if niche else "no window ledger")

    hs = a.get("heightSource")
    h = a.get("heightMetres")
    ht = evidence(recorded_source(hs), "height receipt" if hs else "height source not recorded", metres=h, source=hs)
    if h is not None and (not positive(h) or h>500):
        ht["status"]="review"
        flags.append("implausible_height_record")
    roof_source = a.get("roofSource")
    roof = evidence(recorded_source(roof_source), "roof receipt" if roof_source else "roof source not recorded",
                    source=roof_source, form=a.get("roof"), sections=a.get("roofSections"))
    material = raw_tags.get("building:material")
    assessment = row.get("facadeSurvey") or {}
    assessment_wall = assessment.get("wall")
    finish = a.get("finishTile")
    if material:
        mat = evidence("recorded","mapped material tag; visual match unverified", sourceValue=material,
                       selectedValue=a.get("material") or row.get("material"),tile=finish)
    elif assessment_wall:
        mat = evidence("recorded_source_available","assessment wall field exists; application to the visible face is unverified",
                       sourceValue=assessment_wall,source=assessment.get("source"),tile=finish,
                       selectedValue=a.get("material") or row.get("material"))
    elif a.get("faceFinishes") or a.get("faceMaterialLearning") or finish or a.get("material"):
        mat = evidence("inferred","selected game finish or limited façade evidence; substrate unverified",
                       selectedValue=a.get("material") or row.get("material"),tile=finish)
    else:
        mat = evidence("unknown","no material identification receipt")
    for detail in opening_reviews(docs, authored):
        flags.append(detail)
    if cited and len(docs.get("windows", ())) < len(cited.get("windows", ())):
        flags.append("documented_sash_count_short" if docs.get("windows")
                     else "documented_sash_receipt_missing")
    return {
        "use":use, "scopeClass":"service_or_accessory" if niche else "grouped" if a.get("parentFootprint") else "ordinary_or_public",
        "frontage":frontage,"entrance":entrance,"entryEmission":emission,"entryReservations":reservations,
        "grade":grade,"thresholdAccess":threshold_access,"windows":windows,"height":ht,"roof":roof,"material":mat,
        "frontageRecovery":recovery,"flags":flags,
        "priority":"confirmed" if any(flag in flags for flag in ("documented_entrance_receipt_missing","documented_windows_overlap",
                         "authored_openings_overlap","documented_window_out_of_bounds","documented_sash_receipt_missing"))
                   else "public_review" if public and (("public_entry_unrecorded" in flags and "potential_blank_public_front" in flags)
                                      or "mapped_entry_emission_unverified" in flags)
                   else "review" if flags else "no_flag",
    }


def opening_reviews(docs, authored):
    """Check only opening boxes registered on the same face and shared datum."""
    def show_overlap(boxes, door=None):
        rows = [b for b in boxes if len(b)==4]
        for i,(l,b,r,t) in enumerate(rows):
            if any(min(r,rr)-max(l,ll)>.01 and min(t,tt)-max(b,bb)>.01
                   for ll,bb,rr,tt in rows[:i]+([door] if door else [])):
                return True
        return False

    windows = docs.get("windows") or []
    edge = docs.get("edge")
    if windows and edge:
        span = math.dist(*edge)
        boxes = [(w["axisM"]-w["widthM"]/2,w["sillM"],w["axisM"]+w["widthM"]/2,w["headM"])
                 for w in windows]
        if any(l<-.015 or b<-.015 or r>span+.015 or r-l<.15 or t-b<.21 for l,b,r,t in boxes):
            yield "documented_window_out_of_bounds"
        if show_overlap(boxes):
            yield "documented_windows_overlap"
    for face in authored:
        if show_overlap(face.get("windowBoxesM",()),face.get("doorwayM")):
            yield "authored_openings_overlap"
            break


def ground_heights(grid, points):
    if not grid or not points:
        return [None]*len(points)
    values=np.asarray(grid["values"]).reshape(grid["rows"],grid["cols"])
    x,z=np.asarray(points).T
    u=np.clip((x-grid["x"])/grid["step"],0,values.shape[1]-1.000001)
    v=np.clip((z-grid["z"])/grid["step"],0,values.shape[0]-1.000001)
    i,j=u.astype(int),v.astype(int)
    u,v=u-i,v-j
    a,b,c,d=values[j,i],values[j,i+1],values[j+1,i],values[j+1,i+1]
    return np.where(u>=v,a+u*(b-a)+v*(d-b),a+v*(c-a)+u*(d-c))


def roof_witness(archive, targets):
    """Highest roof/shell triangle intersected at the stored or raw label point."""
    if "District.borough" not in archive.namelist() or not targets:
        return {}
    index = STRtree([Point(x,z) for x,z in targets])
    tops = {}
    with archive.open("District.borough") as mesh:
        if mesh.read(4)!=b"BD01":
            raise ValueError("Unrecognized District.borough mesh")
        groups, = struct.unpack("<i",mesh.read(4))
        for _ in range(groups):
            size, = struct.unpack("<H",mesh.read(2))
            name = mesh.read(size).decode("utf8")
            _, nv, ni = struct.unpack("<?ii",mesh.read(9))
            label = name.rsplit(" [",1)[0]
            if nv<0 or ni<0 or ni%3:
                raise ValueError("Invalid district mesh section")
            if not ni or not label.startswith(SHELL_LAYERS):
                mesh.seek(nv*24+ni*4,1)
                continue
            xyz=np.frombuffer(mesh.read(nv*24),VERTEX)["xyz"]
            faces=np.frombuffer(mesh.read(ni*4),"<i4").reshape(-1,3)
            tri=xyz[faces]
            u,v=tri[:,1]-tri[:,0],tri[:,2]-tri[:,0]
            det=u[:,0]*v[:,2]-u[:,2]*v[:,0]
            valid=np.abs(det)>.005
            if not valid.any():
                continue
            tri,u,v,det=tri[valid],u[valid],v[valid],det[valid]
            lo,hi=tri.min(axis=(0,1)),tri.max(axis=(0,1))
            a=tri[:,0]
            for k in index.query(box(lo[0],lo[2],hi[0],hi[2])):
                x,z=targets[k]
                dx,dz=x-a[:,0],z-a[:,2]
                alpha=(dx*v[:,2]-dz*v[:,0])/det
                beta=(dz*u[:,0]-dx*u[:,2])/det
                fits=(alpha>=-1e-5)&(beta>=-1e-5)&(alpha+beta<=1.00001)
                if fits.any():
                    top=float(np.max(a[fits,1]+alpha[fits]*u[fits,1]+beta[fits]*v[fits,1]))
                    if k not in tops or top>tops[k][0]:
                        tops[k]=(top,label)
    return tops


def catalog(path):
    if path is None:
        return {}
    return {feature_id(row.get("feature") or row.get("way")):row
            for row in json.loads(path.read_text(encoding="utf8"))}


def load_entry_witnesses(path, archive_sha):
    if path is None:
        return {}, None
    payload = path.read_bytes()
    manifest = json.loads(payload)
    if manifest.get("archiveSha256") != archive_sha:
        raise ValueError("Entry witnesses are for a different saved archive")
    witnesses = {}
    for row in manifest["buildings"]:
        key = row["featureId"]
        emission = row.get("emission")
        threshold = row.get("thresholdReached")
        if not isinstance(key,str) or key in witnesses or feature_id(key) != key:
            raise ValueError(f"Duplicate or invalid entry witness ID: {key}")
        if emission is not None and (not isinstance(emission,dict)
                                     or emission.get("kind") not in ("native_frame","mesh_ray")
                                     or not isinstance(emission.get("reference"),str)
                                     or not emission["reference"].strip()):
            raise ValueError(f"Entry witness requires a frame or mesh-ray reference: {key}")
        if threshold is not None and (not isinstance(threshold,str) or not threshold.strip()):
            raise ValueError(f"Entry witness requires a controller threshold result: {key}")
        if not emission and not threshold:
            raise ValueError(f"Empty entry witness: {key}")
        witnesses[key] = row
    return witnesses, {"path":str(path.resolve()),"sha256":hashlib.sha256(payload).hexdigest()}


def provider_inputs(archive):
    """Index candidate inputs, using only known provider IDs and stable key formulas."""
    records, stats, lookup = [], {}, defaultdict(set)
    for suffix in ("-roofs.geojson.gz","overture-buildings.json.gz","us-residential-footprints.geojson.gz","world-surveys.json.gz"):
        path=next((n for n in archive.namelist() if n.startswith("Sources/") and n.endswith(suffix)),None)
        if not path:
            continue
        doc=decode(archive,path)
        rows=doc.get("features",doc.get("records",doc.get("buildings",())))
        stats[path]={"candidateRecords":len(rows),"identifiedProviderRows":0,"linkedProviderRows":0}
        for row in rows:
            worker=None
            props=row.get("properties") or row.get("props") or row
            if suffix.startswith("-roofs"):
                ident=str(props.get("Bldg_ID") or "")
                if not ident.isdecimal() or "fcgis.frederickcountymd.gov" not in doc.get("source",""):
                    continue
                feature=f"frederick-county/building/{ident}"
                worker=str(-int(ident))
            elif suffix.startswith("overture"):
                ident=props.get("id")
                if not isinstance(ident,str) or not ident:
                    continue
                feature=f"overture/{ident}"
                code=int.from_bytes(hashlib.blake2b(ident.encode(),digest_size=6).digest(),"big")
                worker=str(-2*10**17-code)
            elif suffix.startswith("us-residential"):
                ident=str(props.get("BUILD_ID") or "")
                if not ident.isdecimal():
                    continue
                feature=f"usa-structures/{ident}"
                worker=str(-10**13-int(ident))
            else:
                ident=props.get("id")
                if not isinstance(ident,str) or not ident:
                    continue
                feature=f"world-survey/{ident}"
            records.append({"featureId":feature,"inputMember":path,"sourceKind":row.get("kind","candidate")})
            stats[path]["identifiedProviderRows"]+=1
            if worker is not None:
                lookup[worker].add(feature)
    return records,stats,lookup


def audit(archive_path, out, opening_catalog, catalog_reference=None, witness_path=None):
    with archive_path.open("rb") as stream:
        digest=hashlib.file_digest(stream,"sha256").hexdigest()
    witnesses, witness_reference = load_entry_witnesses(witness_path, digest)
    with ZipFile(archive_path) as archive:
        config=decode(archive,"Sources/location.json")
        streets=decode(archive,"Streets.json")
        hx,hz=config["width"]/2,config["depth"]/2
        play=box(-hx,-hz,hx,hz)
        view=box(-hx-67,-hz-63,hx+67,hz+63)
        inputs, osm_name, rejected=osm_footprints(archive,config,play,view)
        raw=defaultdict(list)
        for i,item in enumerate(inputs):
            raw[item[0]].append(i)
        provider_rows,provider_stats,job_ids=provider_inputs(archive)
        records=streets.get("buildings",[])
        rows_by_id=defaultdict(list)
        children=defaultdict(list)
        part_owners=defaultdict(list)
        landmarks={key:v for v in streets.get("landmarks",[]) if (key:=feature_id(v.get("osm")))}
        provider_links=defaultdict(list)
        points=[]
        assessed=[]
        for i,row in enumerate(records):
            arch=row.get("architecture") or {}
            worker_key=row.get("osm")
            key=feature_id(arch.get("feature") or worker_key)
            id_basis="saved record" if key else None
            if not key and len(job_ids.get(worker_key,()))==1:
                key=next(iter(job_ids[worker_key]))
                id_basis="retained provider record and exact worker-key scheme"
            if key:
                rows_by_id[key].append(i)
            refs={key} if key else set()
            if arch.get("overtureId"):
                refs.add("overture/"+arch["overtureId"])
            if match:=re.fullmatch(r"Frederick County building (\d+)",arch.get("footprintSource") or ""):
                refs.add("frederick-county/building/"+match[1])
            for ref in sorted(refs):
                provider_links[ref].append(i)
            parent=feature_id(arch.get("parentFootprint"))
            if parent:
                children[parent].append(key)
            normalized_parts=[]
            for p in row.get("parts", ()):
                pid=feature_id(p.get("osm"))
                if pid is None and len(job_ids.get(p.get("osm"),()))==1:
                    pid=next(iter(job_ids[p["osm"]]))
                if pid:
                    part_owners[pid].append(key)
                    normalized_parts.append(pid)
            candidates=raw.get(key,())
            raw_tags=inputs[candidates[0]][4] if len(candidates)==1 else {}
            assessment=assess(row,raw_tags,opening_catalog.get(key),witnesses.get(key))
            points.append((row["x"],row["z"]))
            assessed.append({"recordIndex":i,"featureId":key,"idBasis":id_basis,"savedWorkerKey":worker_key,
                "centerXZ":[row["x"],row["z"]],
                "name":row.get("name"),"addresses":row.get("addresses",[]),"parentFeatureId":parent,
                "parts":row.get("parts",[]),"partFeatureIds":normalized_parts,"architecturePresent":bool(arch),**assessment})
        if unresolved := sorted(key for key in witnesses if len(rows_by_id[key]) != 1):
            raise ValueError(f"Entry witnesses must resolve to unique saved IDs: {', '.join(unresolved)}")
        for _,_,_,polygon,_ in inputs:
            center=polygon.representative_point()
            points.append((center.x,center.y))
        hits=roof_witness(archive,points)
        floors=ground_heights(streets.get("ground"),points)
        hits={i:hit for i,hit in hits.items() if floors[i] is None or hit[0]>floors[i]+1.35}
        source_rows=[]
        for i,(key,role,scope,polygon,tags) in enumerate(inputs):
            saved=rows_by_id.get(key,[])
            if saved: state="saved_id"
            elif children.get(key): state="grouped_into_saved_children"
            elif key in landmarks: state="specialist_landmark"
            elif part_owners.get(key): state="part_of_saved_shell"
            elif role!="building": state="accessory_or_part_unlinked"
            elif scope=="backdrop": state="backdrop_without_expected_ledger"
            else: state="playable_source_unlinked"
            j=len(assessed)+i
            hit=hits.get(j)
            source_rows.append({"inputIndex":i,"featureId":key,"kind":role,"scope":scope,"sourceTags":tags,
                "areaM2":round(polygon.area,2),"centerXZ":points[j],"coverage":state,
                "savedRecordIndices":saved,"savedChildFeatureIds":children.get(key,[]),"savedPartOwners":part_owners.get(key,[]),
                "meshWitness":mesh_receipt(hit)})
        for i,row in enumerate(assessed):
            row["meshWitness"]=mesh_receipt(hits.get(i))

        for provider in provider_rows:
            key=provider["featureId"]
            provider["savedRecordIndices"]=provider_links.get(key,[])
            provider["savedPartOwners"]=part_owners.get(key,[])
            provider["coverage"]="selected_or_referenced" if provider["savedRecordIndices"] or provider["savedPartOwners"] else "candidate_without_saved_link"
            if provider["coverage"]=="selected_or_referenced":
                stats=provider_stats[provider["inputMember"]]
                stats["linkedProviderRows"]+=1
        town=streets.get("town") or {}
        scope=district_scope(config, streets)
    counts={field:dict(Counter(row[field]["status"] for row in assessed))
            for field in ("frontage","entrance","entryEmission","grade","thresholdAccess","windows","height","roof","material")}
    flags=Counter(flag for row in assessed for flag in row["flags"])
    summary={"archive":str(archive_path),"sha256":digest,"scope":scope,
        "inputOSMMember":osm_name,"sourceProviders":provider_stats,"openingCatalog":catalog_reference,
        "entryWitnesses":witness_reference,
        "savedBuildingsWithEntryReservations":sum(bool(row["entryReservations"]) for row in assessed),
        "savedBuildings":len(assessed),"withArchitecture":sum(r["architecturePresent"] for r in assessed),
        "uniqueStableSavedIds":len(rows_by_id),"unkeyedSavedRows":sum(not r["featureId"] for r in assessed),
        "ambiguousSavedIds":{key:ids for key,ids in rows_by_id.items() if len(ids)>1},
        "recoveredProviderIdentities":sum(row["idBasis"]=="retained provider record and exact worker-key scheme" for row in assessed),
        "savedPartRecords":sum(len(row["parts"]) for row in assessed),
        "stableSavedPartIds":len(part_owners),"specialistLandmarkIds":len(landmarks),
        "specialistLandmarks":[{"featureId":key,"name":v.get("name"),"source":v.get("source")}
                               for key,v in landmarks.items()],
        "schemaVersion":2,"sourceFootprints":len(source_rows),"uniqueSourceIds":len(raw),
        "excludedOsmInputs":len(rejected),"excludedOsmReasons":dict(Counter(r["reason"] for r in rejected)),
        "sourceCoverage":dict(Counter(row["coverage"] for row in source_rows)),
        "sourceScopeKindCounts":dict(Counter(row["scope"]+"/"+row["kind"] for row in source_rows)),
        "savedPublicFronts":sum(row["frontage"].get("faceCount",0) for row in assessed),
        "savedShellWitnesses":sum(row["meshWitness"] is not None for row in assessed),
        "backdropSourceRows":sum(row["scope"]=="backdrop" for row in source_rows),
        "backdropSourceWithRoofWitness":sum(row["scope"]=="backdrop" and row["meshWitness"] is not None for row in source_rows),
        "unlinkedPlayableInputWithRoofWitness":sum(row["coverage"]=="playable_source_unlinked" and row["meshWitness"] is not None for row in source_rows),
        "streamedPageCountWithoutPerBuildingIds":len(town.get("pages",())),
        "savedAuditCounts":counts,"flags":dict(flags),
        "frontageRecoveryFaceStatuses":{
            key:dict(Counter(face.get(key,{}).get("status") or "unknown" for row in assessed
                             for face in row["frontageRecovery"] if isinstance(face,dict)))
            for key in ("entry","windows")},
        "priorities":dict(Counter(row["priority"] for row in assessed)),
        "limitations":[
            "An unreconciled source footprint can be subsumed, clipped, excluded or retained in mesh without a saved record.",
            "A coincident roof/shell triangle at one point does not identify a mesh owner or certify the building.",
            "Street wall ledgers and opening counts do not prove an individual elevation is rendered, clear, or walkable.",
            "Entry reservations are clearance constraints. A recorded fit or visible leaf does not verify controller access.",
            "Outer streamed pages carry no per-building ledger. No stable IDs are assigned here.",
            "Whole City stream geometry and source-provider candidates require their own owner ledger to claim per-building mesh reconciliation."
        ]}
    out.mkdir(parents=True, exist_ok=True)
    dump_rows(out/"saved-buildings.jsonl",assessed)
    dump_rows(out/"source-footprints.jsonl",source_rows)
    dump_rows(out/"excluded-osm-inputs.jsonl",rejected)
    dump_rows(out/"provider-inputs.jsonl",provider_rows)
    (out/"summary.json").write_text(json.dumps(summary,ensure_ascii=False,indent=2)+"\n",encoding="utf8")
    return summary


def district_scope(config, streets):
    return {"name": config.get("name"), "centerLonLat":[config["longitude"],config["latitude"]],
            "sizeMetres":[config["width"],config["depth"]],"municipal":bool(config.get("municipal") or streets.get("town"))}


def mesh_receipt(hit):
    return {"layer":hit[1],"topY":round(hit[0],3),"confidence":"coincident_surface_only"} if hit else None


def dump_rows(path,rows):
    with path.open("w",encoding="utf8",newline="\n") as f:
        for row in rows:
            f.write(json.dumps(row,ensure_ascii=False,separators=(",",":"))+"\n")


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive",type=Path,help="Existing .borougharea archive, read-only")
    parser.add_argument("--output",type=Path,required=True,help="Folder for summary and per-feature JSONL")
    parser.add_argument("--opening-catalog",type=Path,help="Optional vetted documented-opening schedule")
    parser.add_argument("--entry-witnesses",type=Path,help="Optional same-archive door and threshold evidence manifest")
    args=parser.parse_args()
    path=args.opening_catalog
    selected=catalog(path)
    reference={"path":str(path.resolve()),"sha256":hashlib.sha256(path.read_bytes()).hexdigest()} if path else None
    result=audit(args.archive.resolve(),args.output,selected,reference,args.entry_witnesses)
    print(f"{result['savedBuildings']} saved buildings, {result['sourceFootprints']} source footprints; {args.output/'summary.json'}")


if __name__=="__main__":
    main()
