"""Reconcile Frederick County surveyed outlines against the area's OSM buildings."""
import gzip
import json
from pathlib import Path
from shapely import affinity
from shapely.geometry import shape
from shapely.geometry.polygon import orient
from shapely.ops import unary_union
from shapely.strtree import STRtree


def apply(buildings, source, slug, origin, scale, view, roads, water):
    file = source / (slug+"-roofs.geojson.gz")
    if not file.is_file(): return buildings
    data = json.loads(gzip.decompress(file.read_bytes()))
    if "frederickcountymd.gov" not in data.get("source",""): return buildings
    tree = STRtree([p for _,_,p in buildings])
    candidates = []
    hits = {}
    for feature in data["features"]:
        ident = feature["properties"].get("Bldg_ID")
        if not ident or not feature.get("geometry"): continue
        geom = affinity.scale(affinity.translate(shape(feature["geometry"]),-origin[0],-origin[1]),*scale,origin=(0,0))
        if geom.geom_type!="Polygon" or not geom.is_valid or geom.area<14 or not view.covers(geom): continue
        found=[]
        for i in tree.query(geom):
            old=tree.geometries[i]
            overlap=geom.intersection(old).area
            if overlap>max(.75,min(geom.area,old.area)*.07):
                found.append((int(i),overlap/(geom.area+old.area-overlap)))
        candidates.append((ident,geom,found))
        for i,_ in found: hits[i]=hits.get(i,0)+1
    # Machine-imported blocks sometimes cover several properties and the alleys
    # between them. Preserve independent surveyed shells and their roof heights.
    by_parent={}
    for ident,geom,found in candidates:
        if not found or roads.intersection(geom).area>geom.area*.04 or water.intersection(geom).area>geom.area*.04:continue
        matches=sorted(((geom.intersection(tree.geometries[i]).area/geom.area,i) for i,_ in found),reverse=True)
        cover,index=matches[0]
        if cover<.77 or len(matches)>1 and matches[1][0]>.15:continue
        by_parent.setdefault(index,[]).append((ident,geom))
    split={};used=set()
    for index,members in by_parent.items():
        key,tags,old=buildings[index]
        if len(members)<2 or tags.get("building")!="yes" or "microsoft" not in tags.get("source","").lower():continue
        if set(tags)-{"building","source","source:geometry","_osm"}:continue
        surveyed=unary_union([g for _,g in members]);overlap=surveyed.intersection(old).area
        if overlap<old.area*.70 or overlap<surveyed.area*.84 or sum(g.area for _,g in members)>surveyed.area*1.015:continue
        split[index]=[(str(-int(ident)),{"building":"yes","_county":str(ident),
                      "_osm":"frederick-county/building/"+str(ident),"_parentOsm":key},orient(g.simplify(.11,preserve_topology=True),1))
                      for ident,g in sorted(members,key=lambda pair:int(pair[0]))]
        used.update(ident for ident,_ in members)
    result=list(buildings)
    for ident,geom,found in candidates:
        if ident in used:continue
        if roads.intersection(geom).area>geom.area*.04 or water.intersection(geom).area>geom.area*.04: continue
        tags={"_county":str(ident)}
        if not found:
            # Synthetic numeric keys are internal mesh seeds, distinct from OSM IDs.
            result.append((str(-int(ident)),{**tags,"_osm":f"frederick-county/building/{ident}","building":"yes"},orient(geom,1)))
        elif len(found)==1 and found[0][1]>=.58 and hits[found[0][0]]==1:
            i=found[0][0];key,osm,outline=buildings[i]
            if not (osm.get("historic") or osm.get("wikidata") or osm.get("building:parts")):
                # Keep mapped entrances and parts registered to their original shell.
                if not osm.get("entrance") and not outline.interiors and geom.hausdorff_distance(outline)<2.2:
                    result[i]=(key,{**osm,**tags},orient(geom,1))
    return [building for i,original in enumerate(result) for building in split.get(i,[original])]
