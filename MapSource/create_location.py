"""Fetch an OSM extract and USGS ground raster and bake the geometry for the Unity Location Builder."""
import argparse
import gzip
import hashlib
import json
import math
import os
import runpy
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time
import xml.etree.ElementTree as ET
from zipfile import ZipFile, ZIP_DEFLATED
from urllib.parse import urlencode
from area_downloads import acquire_inputs, cache_folder
from collections import defaultdict, deque
from area_progress import stage, activity, core_share

ROOT=Path(__file__).resolve().parents[1]
def check_streets(doc,c):
    """Check the requested rectangle, excluding the skyline padding in the OSM download."""
    scale=111320*math.cos(math.radians(c["latitude"]))
    from shapely.geometry import LineString,box
    from open_district import public
    nodes={n.get("id"):((float(n.get("lon"))-c["longitude"])*scale,(float(n.get("lat"))-c["latitude"])*111070) for n in doc.iter("node")}
    limits=box(-c["width"]/2+5,-c["depth"]/2+5,c["width"]/2-5,c["depth"]/2-5)
    for way in doc.iter("way"):
        tags={t.get("k"):t.get("v") for t in way.findall("tag")}
        if not public(tags):continue
        points=[nodes[e.get("ref")] for e in way.findall("nd") if e.get("ref") in nodes]
        if len(points)>1 and LineString(points).intersection(limits).length>=12:return
    raise ValueError("No usable public driving street inside the selected boundary.")

def street_request(c):
    lon,lat=c["longitude"],c["latitude"]
    hx=(c["width"]/2+115)/(111320*math.cos(math.radians(lat)));hz=(c["depth"]/2+115)/111070
    bounds=','.join(format(v,'.8f') for v in (lon-hx,lat-hz,lon+hx,lat+hz))
    return bounds,"https://api.openstreetmap.org/api/0.6/map?"+urlencode({"bbox":bounds})

def edited_boundary(config):
    points = config.get("boundary") or []
    if not points:
        return None
    if not 3 <= len(points) <= 128:
        raise ValueError("An edited boundary needs 3 to 128 control points.")
    coords = [(float(p["x"]),float(p["y"])) for p in points]
    if any(not math.isfinite(x+z) for x,z in coords):
        raise ValueError("The edited boundary contains an invalid point.")
    from shapely.geometry import Polygon,Point,box
    outline = Polygon(coords)
    if not outline.is_valid or outline.area < 12000 or not outline.covers(Point(0,0).buffer(8)):
        raise ValueError("The edited boundary must form one area around its center without crossing itself.")
    if not config.get("wholeTown"):
        w,h=config["width"]/2,config["depth"]/2
        if not box(-w-.02,-h-.02,w+.02,h+.02).covers(outline):
            raise ValueError("Keep district points inside the selected width and depth.")
    return outline


def run(c):
    core_share(.70 if c.get("wholeTown") else 1)
    stage(1,"Checking area bounds")
    slug=c["id"]
    if not re.fullmatch(r"[a-z][a-z0-9-]{1,47}",slug):raise ValueError("Use a lowercase location ID with letters, numbers or dashes.")
    max_side = 5000
    if not (240 <= c["width"] <= max_side and 240 <= c["depth"] <= max_side and
            1 <= c["perZone"] <= 100 and -80 <= c["latitude"] <= 80 and -180 <= c["longitude"] <= 180):
        raise ValueError(f"Check coordinates, size (240–{max_side} metres) and population (1–100 per zone).")
    if not c["name"].strip():raise ValueError("A display name is required.")
    job=os.environ.get("BOROUGH_AREA_JOB")
    if c.get("catalogIdentity"):
        from regional_catalog import for_bake
        selected=for_bake(job,c["catalogIdentity"])
        activity(f"Regional asset catalog revision {selected.revision} · {selected.origin}")
    source=Path(job)/"Source" if job else ROOT/"MapSource"/"Locations"/slug;source.mkdir(parents=True,exist_ok=True)
    outline=edited_boundary(c)
    municipality=None
    if c.get("wholeTown"):
        from municipal_map import apply_user_boundary,boundary
        municipality=apply_user_boundary(boundary(c),c,outline)
        activity("Municipal boundary found · "+municipality[0])
    if municipality or outline is not None:
        import shapely
        from shapely.geometry import mapping
        if municipality:
            origin=[c["longitude"],c["latitude"]]
            scale=[111320*math.cos(math.radians(c["latitude"])),111070]
            outline=shapely.transform(municipality[1],lambda xy:(xy-origin)*scale)
        (source/"playable-boundary.json").write_text(json.dumps(mapping(outline)),encoding="utf8")
    cfg=source/"location.json"
    lon,lat=c["longitude"],c["latitude"]
    bounds,osm=street_request(c)
    dem="https://elevation.nationalmap.gov/arcgis/rest/services/3DEPElevation/ImageServer/exportImage?"+urlencode(dict(bbox=bounds,bboxSR=4326,imageSR=4326,size=f"{math.ceil((c['width']+230)/4)},{math.ceil((c['depth']+230)/4)}",format="tiff",pixelType="F32",interpolation="RSP_BilinearInterpolation",adjustAspectRatio="false",f="image"))
    # Environment Agency ground elevations are available for England. Request
    # the same geographic bounds and resolution as the OSM working extract.
    from area_country import country,LEFT
    code=country(c);c["countryCode"]=code;c["drivingSide"]="left" if code in LEFT else "right"
    england = code=="GB" and -6.5 <= lon <= 2.1 and 49.8 <= lat <= 55.85
    terrain_name="USGS 3DEP"
    us_surveys = code in ("US","PR","VI","GU","AS","MP")
    if not (us_surveys or england):
        from area_downloads import TERRAIN_NAME
        terrain_name=TERRAIN_NAME
        dem="terrarium:"+bounds
    if england:
        terrain_name="Environment Agency LiDAR Composite DTM, 1 m (Open Government Licence v3.0)"
        dem="https://environment.data.gov.uk/spatialdata/lidar-composite-digital-terrain-model-dtm-1m/wcs?"+urlencode(dict(
            service="WCS",version="1.0.0",request="GetCoverage",
            coverage="13787b9a-26a4-4775-8523-806d13af58fc:Lidar_Composite_Elevation_DTM_1m",
            crs="EPSG:4326",response_crs="EPSG:4326",bbox=bounds,width=math.ceil((c["width"]+230)/4),
            height=math.ceil((c["depth"]+230)/4),format="GeoTIFF"))
    stamp,osmfile,tif,terrain_name=acquire_inputs(
        c,source,bounds,osm,dem,england,terrain_name,check_streets,stage,activity)
    cfg.write_text(json.dumps(c,indent=2))
    from area_catalog import discover
    discover(source,bounds)
    from mapillary_objects import acquire as acquire_street_objects
    acquire_street_objects(source,bounds,activity)
    from overture_buildings import acquire as acquire_overture
    acquire_overture(source,bounds)
    from shapely.geometry import box
    from world_sources import acquire as acquire_world
    view=box(-c["width"]/2-67,-c["depth"]/2-63,c["width"]/2+67,c["depth"]/2+63)
    _,_,world_sources=acquire_world(source,(lon,lat),(111320*math.cos(math.radians(lat)),111070),view)
    for survey in world_sources:
        activity(survey['provider']+' '+(survey.get('error') or str(survey['records'])+' local records'))
    if code=="JP":
        from gsi_ortho import acquire as gsi_aerial
        imagery=gsi_aerial(source,bounds)
        if imagery:activity("Tracing surfaces from dated GSI aerial photographs, "+str(imagery["year"]))
    if code=="NZ":
        from southland_imagery import acquire as acquire_southland
        acquire_southland(source,bounds,c["width"],c["depth"])
    if code=="NL":
        from dutch_buildings import acquire as dutch_survey
        dutch_survey(source,bounds)
    if us_surveys:
        stage(18,"Reading structure footprints, occupancy and heights")
        from us_housing import acquire as acquire_housing
        acquire_housing(source,bounds)
        from residential_pavement import acquire as acquire_pavement
        acquire_pavement(source,bounds)
        from us_roof_surface import acquire as acquire_us_roofs
        stage(23,"Reading classified LiDAR vegetation and roof returns")
        acquire_us_roofs(source,bounds,c["width"],c["depth"])
    national_file=source/"us-residential-footprints.geojson.gz"
    if not national_file.is_file() or not json.loads(gzip.decompress(national_file.read_bytes())).get("features"):
        from global_footprints import acquire as acquire_global
        stage(24,"Checking imagery-derived building footprints")
        acquire_global(source,bounds)
    if england and not c.get("quickBuild"):
        from lidar_roofs import acquire as acquire_roofs
        stage(23,"Reading Environment Agency roof elevations")
        acquire_roofs(source,bounds,c["width"],c["depth"])
    elif us_surveys:
        from aerial_cover import acquire
        stage(29,"Reading aerial vegetation and roof colours")
        acquire(source,bounds,c["width"],c["depth"])
        if not c.get("quickBuild"):
            acquire(source,bounds,c["width"],c["depth"],roof_detail=True)
        from local_context import acquire as acquire_context
        acquire_context(source,slug,bounds)
    from concurrent.futures import ThreadPoolExecutor
    from power_climate import acquire as acquire_climate, summary as climate_summary
    from world_cover import acquire as acquire_cover
    # Independent regional lookups can run while the main worker gathers street evidence.
    with ThreadPoolExecutor(max_workers=2) as geographic_sources:
        land_cover=geographic_sources.submit(acquire_cover,source,bounds)
        climate_lookup=geographic_sources.submit(acquire_climate,lon,lat)
        from road_surveys import fetch as fetch_roads
        stage(34,"Matching road surveys to streets")
        fetch_roads(source,slug,bounds)
        from massachusetts_landscape import acquire as acquire_state_maps
        acquire_state_maps(source,bounds)
        from cape_planimetrics import acquire as acquire_cape
        acquire_cape(source,bounds)
        from area_surveys import enrich
        stage(39,"Matching building surveys and addresses")
        with gzip.open(osmfile) as saved:
            osm_data=ET.parse(saved).getroot()
        from maryland_aerial import acquire as acquire_maryland_aerial
        acquire_maryland_aerial(source,c,osm_data,bounds,activity,outline)
        activity("Finding site-specific landmark exteriors for this area")
        from geographic_landmarks import acquire as acquire_landmarks
        discovered=acquire_landmarks(source,c,osm_data,municipality,detail_bounds=tuple(map(float,bounds.split(","))))
        enrich(source,slug,bounds,osm_data)
        from building_evidence import acquire as acquire_buildings
        stage(44,"Matching architectural records to buildings")
        acquire_buildings(source,osm_data)
        activity("Looking up storefront identities")
        from area_brands import acquire as acquire_brands
        acquire_brands(source,osm_data)
        land_cover.result()
        climate=climate_lookup.result()
    stage(50,"Constructing streets and terrain")
    script=ROOT/"MapSource/bake_district.py"
    if job:
        # Run within the worker so closing the game also stops the bake.
        learners={}
        cache=cache_folder()
        if cache and code=="US":
            from planting import regional_profile
            region=regional_profile((lon,lat),code)
            if region:
                from height_learning import HeightLearner
                from appearance_learning import AppearanceLearner
                learners["height_learner"]=HeightLearner(cache,code,region,lat,lon)
                learners["appearance_learner"]=AppearanceLearner(cache,code,region,lat,lon)
        args=sys.argv
        try:
            sys.argv=[str(script),"--location",str(cfg)]
            runpy.run_path(str(script),init_globals=learners,run_name="__main__")
        finally:sys.argv=args
    else:subprocess.run([sys.executable,str(script),"--location",str(cfg)],check=True)
    output=Path(job)/"Output" if job else ROOT/"Assets/LocationSources"/slug
    streets=json.loads((output/"Streets.json").read_text(encoding="utf8"))
    roads=json.loads((output/"TrafficRoutes.json").read_text())
    if not roads["routes"] and streets.get("trafficMode")!="open district":raise ValueError("Area has no usable public driving lane.")
    activity(f"Verified {len(roads['routes'])} driving circuits and {len(streets['buildings'])} building records")
    zonesX=max(1,min(5,math.ceil(c["width"]/240)));zonesZ=max(1,min(5,math.ceil(c["depth"]/240)))
    desc=dict(id=slug,name=c["name"].strip(),region=c["region"].strip(),columns=zonesX,rows=zonesZ,perZone=c["perZone"],schema=1)
    climate_text=climate_summary(climate)
    if climate_text:desc["regionalClimateSummary"]=climate_text
    if streets["buildings"]:
        buildings=streets["buildings"]
        desc["surveyCoverage"]=dict(buildings=len(buildings),
            lidarRoofs=sum(b.get("architecture",{}).get("roofSource")=="LiDAR surface" for b in buildings),
            photoFronts=streets.get("referenceFacades",0))
    town_dir=output/"Town"
    geographic_credit=""
    used_world_cover=(source/"world-cover.json").is_file()
    if municipality:
        core_share(1)
        from municipal_map import build
        build(c,streets,output,town_dir,municipality,source/"DiscoveredLandmarks",
              water_plan=source/"municipal-water.json.gz",core_osm=osmfile)
        desc["name"]=municipality[0][:60]
        geographic_credit+="Municipal vector tiles: OpenFreeMap (https://openfreemap.org/), © OpenMapTiles (https://openmaptiles.org/), © OpenStreetMap contributors. https://www.openstreetmap.org/copyright\n"
        town_sources=json.loads((town_dir/"sources.json").read_text(encoding="utf8"))
        geographic_credit+="Outer terrain: "+town_sources["terrainCredit"]+"\n"
        used_world_cover=used_world_cover or town_sources.get("worldCover",{}).get("appliedM2",0)>0
    if used_world_cover:
        geographic_credit+="Land cover adapted from ESA WorldCover 2021 v200, ESA WorldCover Project Consortium, CC BY 4.0. https://doi.org/10.5281/zenodo.7254221\n"
    landmarks=streets.get("landmarks",[])
    modeled={r["id"] for r in landmarks}
    catalog=ROOT/"MapSource/Landmarks"
    records=json.loads((catalog/"catalog.json").read_text(encoding="utf8")) if modeled else []
    credits=[r for r in records+discovered if r["id"] in modeled]
    from reviewed_rights import landmark_model_credits
    landmark_credit=landmark_model_credits(credits)
    desc["landmarkModels"]=sum(r["status"] in ("specific model","source-matched model") for r in landmarks)
    review={r["osm"] or r.get("sourceId") for r in streets.get("landmarkInventory",[]) if r["status"]!="specific model"}
    review.update(r["osm"] for r in landmarks if r["status"]!="specific model")
    desc["landmarkReview"]=len(review)
    if not streets.get("groundCover",{}).get("fourBandImagery"):activity("No four-band aerial coverage here. Ground uses mapped surfaces and local estimates.")
    if not streets.get("referenceFacades",0):activity("No matched facade photos. Choose Survey detail with positioned photos to refine these fronts.")
    (output/"location.json").write_text(json.dumps(desc,indent=2),encoding="utf8")
    if job:
        stage(94,"Packing the playable area")
        with ZipFile(Path(job)/"ready.borougharea","x",ZIP_DEFLATED,compresslevel=4) as archive:
            for item in ("location.json","District.borough","Streets.json","TrafficRoutes.json","DistrictMap.png","StreetBlades.png","StreetBladeLayout.json","Storefronts.png","BuildingPlaques.png","CivicSigns.png"):
                archive.write(output/item,item)
                if item=="District.borough":stage(95,"Packed district geometry")
            if municipality:
                for index in range(len(streets["town"]["pages"])):
                    archive.write(town_dir/f"{index}.bin",f"Town/{index}.bin")
                archive.write(town_dir/"sources.json","Town/sources.json")
                roadside=town_dir/"Roadside"
                if (roadside/"Index.bin").is_file():
                    for file in sorted(roadside.glob("*.bin")):
                        archive.write(file,"Town/Roadside/"+file.name)
            for file in [source/"source-catalog.json",*source.glob("phl-*.json.gz")]:archive.write(file,"Sources/"+file.name)
            archive.writestr("Sources/power-climate.json",json.dumps(climate,indent=2))
            for file in source.glob("world-cover.*"):archive.write(file,"Sources/"+file.name)
            if (source/"global-footprints.json.gz").is_file():
                archive.write(source/"global-footprints.json.gz","Sources/global-footprints.json.gz")
                archive.write(ROOT/"MapSource"/"Building footprint license.txt","Sources/Microsoft Building Footprints CDLA.txt")
            archive.write(source/"Walks.bytes","Walks.bytes")
            architecture=[b.get("architecture",{}) for b in streets["buildings"]]
            from collections import Counter
            report=dict(footprints=len(architecture),heightSources=Counter(b.get("heightSource","unknown") for b in architecture),
                        roofSources=Counter(b.get("roofSource","unknown") for b in architecture),
                        facadeSources=Counter(b.get("facadeSource","unknown") for b in architecture),
                        groundCover=streets.get("groundCover",{}),landmarkModels=desc["landmarkModels"],
                        mapIconsByCategory=Counter(p["icon"] for p in streets["places"] if p.get("icon")),
                        businessSigns=len(streets.get("shopSigns",[])),terrainSource=terrain_name,
                        photoEstimatedWallColors=sum(bool(b.get("wallColorEstimate")) for b in architecture),
                        notes=["Street-tag sidewalk widths and unsigned architectural profiles are inferred.",
                               "Architectural records, elevations and individual facade sources appear in Streets.json.",
                               "For thin coverage, choose Survey detail or add positioned street photos before rerendering."])
            elevations=[e for b in architecture for e in b.get("streetElevations",[])]
            report["streetElevationsByEvidence"]=Counter(e["basis"] for e in elevations)
            report["historicInventoryCoverage"]=streets.get("historicFacadeCoverage",[])
            from traffic_routes import route_evidence_summary
            evidence=route_evidence_summary(roads["routes"])
            if evidence:report["trafficRouteEvidence"]=evidence
            archive.writestr("Sources/Generation-report.json",json.dumps(report,indent=2,ensure_ascii=False))
            from ai_vision import used as ai_used
            if ai_used():archive.writestr("Sources/ai-vision.json",json.dumps(ai_used().report(),indent=2))
            if "freedom-tower" in modeled:
                archive.write(catalog/"lower-manhattan-skyline.json.gz","Sources/lower-manhattan-skyline.json.gz")
            if modeled:
                archive.writestr("Sources/Landmarks.json",json.dumps(credits,ensure_ascii=False))
                if any("author" in r and r["id"] in modeled for r in records):
                    archive.write(catalog/"FlightGear-model-sources.zip","Sources/FlightGear-model-sources.zip")
            discovery=source/"DiscoveredLandmarks"
            archive.write(discovery/"discovery.json","Sources/Landmark-discovery.json")
            archive.write(discovery/"references.json","Sources/Landmark-photographs.json")
            if any("author" in r for r in discovered):
                archive.write(discovery/"sources.zip","Sources/Geographic-landmark-originals.zip")
            if (source/"ground-control.npz").exists():archive.write(source/"ground-control.npz","Sources/ground-control.npz")
            if (source/"vegetation-returns.npz").exists():archive.write(source/"vegetation-returns.npz","Sources/vegetation-returns.npz")
            stage(96,"Packing source records and attribution")
            if streets.get("facadePhotos"):archive.write(output/"FacadePhotos.png","FacadePhotos.png")
            archive.write(source/"facade-photos.json","Sources/facade-photos.json")
            archive.write(source/"building-photo-report.json","Sources/building-photo-report.json")
            if not c.get("quickBuild"):
                for item in source.glob("roof-ortho*"):archive.write(item,"Sources/"+item.name)
            if (source/"us-residential-footprints.geojson.gz").exists():
                archive.write(source/"us-residential-footprints.geojson.gz","Sources/us-residential-footprints.geojson.gz")
            if (source/"county-pavement.geojson.gz").exists():
                archive.write(source/"county-pavement.geojson.gz","Sources/county-pavement.geojson.gz")
            known=json.loads((ROOT/"MapSource/BrandMarks/sources.json").read_text(encoding="utf8"))
            local=source/"BrandMarks/sources.json"
            if local.exists():known.update(json.loads(local.read_text(encoding="utf8")))
            used={s["mark"] for s in streets["shopSigns"] if s.get("mark") in known}
            if used:archive.writestr("Sources/BrandCredits.json",json.dumps({k:known[k] for k in sorted(used)},ensure_ascii=False))
            for item in (cfg,stamp,osmfile,tif,*source.glob("naip*"),*source.glob("*-canopy.*"),*source.glob("*-facades.json.gz"),*source.glob("*-addresses.json.gz"),*source.glob("*-roofs.geojson.gz"),*source.glob("*-parcels.json.gz"),*source.glob("*-parks.json.gz"),*source.glob("*-street-trees.json.gz"),*source.glob("*-road-survey.json.gz"),*source.glob("*-street-drainage.json.gz"),*source.glob("roof-surface.*")):
                archive.write(item,"Sources/"+item.name)
            if (source/"gsi-aerial.json").exists():
                credit=json.loads((source/"gsi-aerial.json").read_text())
                archive.write(source/"gsi-aerial.json","Sources/gsi-aerial.json")
                world_sources.append(credit)
            archive.write(source/"world-surveys.json.gz","Sources/world-surveys.json.gz")
            if (source/"dutch-survey.json.gz").exists():
                archive.write(source/"dutch-survey.json.gz","Sources/dutch-survey.json.gz")
            if (source/"building-evidence.json").exists():
                archive.write(source/"building-evidence.json","Sources/building-evidence.json")
            for item in source.glob("mass-*.geojson.gz"):archive.write(item,"Sources/"+item.name)
            for item in source.glob("cape-plan-*.geojson.gz"):archive.write(item,"Sources/"+item.name)
            if (source/"cape-plan-2.geojson.gz").exists():
                archive.writestr("Sources/CapePlanimetrics.txt","Cape Cod Commission, 2025 planimetric update. Each clipped survey layer includes its service URL, feature IDs and requested extent.")
            if (source/"mass-land-cover.geojson.gz").exists() or (source/"mass-street-names.geojson.gz").exists():
                archive.writestr("Sources/MassGIS.txt","MassGIS (Bureau of Geographic Information), Commonwealth of Massachusetts. Land Cover/Land Use (2016) and MassGIS Roads. The service URLs and requested extent accompany the archived geographic features.")
            from finish_tiles import pack as pack_finishes
            pack_finishes(archive,streets.get("finishTiles",[]))
            if streets.get("fineFoliage"):
                from foliage_tiles import atlas as fine_atlas
                archive.writestr("Finishes/leaf-sprays.png",fine_atlas())
            if streets.get("vegetation",{}).get("inferredLowBedClumps"):
                archive.write(output/"Finishes/groundcover-color.png","Finishes/groundcover-color.png")
            from dutch_buildings import CREDIT
            from reviewed_rights import model_credits
            extra=CREDIT+"\n" if (source/"dutch-survey.json.gz").exists() else ""
            extra+=geographic_credit
            if climate["status"]=="available":extra+="Regional climatology: NASA POWER Project. "+climate["requestUrl"]+"\n"
            if streets.get("marylandAerial"):
                reference=streets["marylandAerial"]
                archive.writestr("Sources/maryland-aerial.json",json.dumps(reference))
                extra+=reference["provider"]+" "+reference["service"]+"\n"
            extra+=model_credits(streets.get("regionalAssetCatalog",{}).get("assets",{}))
            if any(streets.get("mapillaryObjects",{}).get("built",{}).values()):
                extra+="Street light, hydrant, bench, trash can, bike rack, mailbox and utility pole positions: Mapillary map features, CC BY-SA 4.0. https://www.mapillary.com\n"
                if (source/"mapillary-objects.json").is_file():archive.write(source/"mapillary-objects.json","Sources/mapillary-objects.json")
            if streets.get("aerialCrossings",{}).get("sure"):
                extra+="Crosswalk markings read by AI from Maryland iMAP Three Inch Imagery, Maryland Department of Information Technology.\n"
            if report["historicInventoryCoverage"]:
                extra+="Historic district facts: Maryland iMAP, Maryland Department of Planning, Maryland Historical Trust, and National Park Service National Register nominations. Document URLs and pages accompany individual street elevations in Streets.json. Historical photographs are reference only.\n"
            if (source/"overture-buildings.json.gz").exists():
                from overture_buildings import CREDIT as ov_credit
                extra+=ov_credit+"\n";archive.write(source/"overture-buildings.json.gz","Sources/overture-buildings.json.gz")
            if (source/"southland-imagery.json").exists():
                from southland_imagery import CREDIT as nz_credit
                extra+=nz_credit+"\n";archive.write(source/"southland-imagery.json","Sources/southland-imagery.json")
            if (source/(slug+"-street-drainage.json.gz")).is_file():
                from area_surveys import DRAINAGE_TERMS
                extra+=f"City of Frederick SpiresGIS stormwater and sewer surface structures, clipped to this area. {DRAINAGE_TERMS}\n"
            if (source/"phl-canopy.json.gz").exists():extra+="City of Philadelphia, Parks & Recreation, 2015 LiDAR canopy and trail inventories. Projected and clipped for the game. City terms and service references in Sources/source-catalog.json.\n"
            if (source/(slug+"-street-trees.json.gz")).exists():extra+="NYC Parks 2015 Street Tree Census, https://data.cityofnewyork.us/d/uvpi-gqnh. Trunk diameters converted from inches.\n"
            extra+="".join(f"{s['provider']} — {s['terms']}. Adapted to the local game mesh. {s['url']}\n" for s in world_sources if s.get('terms'))
            archive.writestr("Attribution.txt",extra+landmark_credit+f"Map data © OpenStreetMap contributors, ODbL 1.0. https://www.openstreetmap.org/copyright\nTerrain: {terrain_name}. Aerial cover where available: USDA NAIP / USGS The National Map. Chesapeake land cover where available: UVM Spatial Analysis Laboratory, Chesapeake Conservancy and USGS. USGS 3DEP point-cloud roof measurements where available. Residential footprint and occupancy enrichment where available: FEMA and Oak Ridge National Laboratory, USA Structures. Street photographs guided the modeled facades. Their authors, URLs and source licenses are listed in Sources/facade-photos.json. Source details in Sources/.\n")
        # A failed or cancelled geometry/pack operation has no eligible observations.
        if learners:
            new_heights=learners["height_learner"].commit()
            new_finishes=learners["appearance_learner"].commit()
            if new_heights or new_finishes:
                activity(f"Local learning processed {new_heights} new or changed height records and "
                         f"{new_finishes} new or changed roof or wall records")
            else:
                activity("Local learning saved no new records for this render")
        stage(98,"Map package written")
        return
    with ZipFile(source/"map-data.zip","w",ZIP_DEFLATED,compresslevel=5) as archive:
        if municipality:archive.write(town_dir/"sources.json","Town/sources.json")
        archive.writestr("Sources/power-climate.json",json.dumps(climate,indent=2))
        for pattern in ("world-surveys.json.gz","mass-*.geojson.gz","cape-plan-*.geojson.gz","vegetation-returns.npz","naip*"):
            for item in source.glob(pattern):archive.write(item,item.name)
        for item in (cfg,stamp,osmfile,tif,output/"District.borough",output/"DistrictMap.png",output/"Streets.json",output/"TrafficRoutes.json",*source.glob("*-canopy.*"),*source.glob("*-facades.json.gz"),*source.glob("*-parcels.json.gz"),*source.glob("*-parks.json.gz"),*source.glob("*-street-trees.json.gz"),*source.glob("*-road-survey.json.gz"),*source.glob("*-street-drainage.json.gz"),*source.glob("roof-surface.*")):
            archive.write(item,item.name)
        if streets.get("facadePhotos"):archive.write(output/"FacadePhotos.png","FacadePhotos.png")
        archive.write(source/"facade-photos.json","facade-photos.json")
        archive.write(source/"building-photo-report.json","building-photo-report.json")
        if not c.get("quickBuild"):
            for item in source.glob("roof-ortho*"):archive.write(item,item.name)
        if not c.get("quickBuild") and (source/"us-residential-footprints.geojson.gz").exists():
            archive.write(source/"us-residential-footprints.geojson.gz","us-residential-footprints.geojson.gz")
        if (source/"county-pavement.geojson.gz").exists():
            archive.write(source/"county-pavement.geojson.gz","county-pavement.geojson.gz")
        if (source/"building-evidence.json").exists():
            archive.write(source/"building-evidence.json","building-evidence.json")
        if modeled:archive.writestr("Sources/Landmarks.json",json.dumps(credits,ensure_ascii=False))
        from dutch_buildings import CREDIT
        extra=CREDIT+"\n" if (source/"dutch-survey.json.gz").exists() else ""
        extra+=geographic_credit
        for file in source.glob("world-cover.*"):archive.write(file,"Sources/"+file.name)
        if climate["status"]=="available":extra+="Regional climatology: NASA POWER Project. "+climate["requestUrl"]+"\n"
        if streets.get("marylandAerial"):
            reference=streets["marylandAerial"]
            archive.writestr("Sources/maryland-aerial.json",json.dumps(reference))
            extra+=reference["provider"]+" "+reference["service"]+"\n"
        if (source/(slug+"-street-trees.json.gz")).exists():extra+="NYC Parks 2015 Street Tree Census, https://data.cityofnewyork.us/d/uvpi-gqnh. Trunk diameters converted from inches.\n"
        archive.writestr("Attribution.txt",extra+landmark_credit+f"Map data © OpenStreetMap contributors under ODbL 1.0. https://www.openstreetmap.org/copyright\nElevation from {terrain_name}. Residential footprint and occupancy enrichment where available: FEMA and Oak Ridge National Laboratory, USA Structures. See sources.json for the extract URLs.\n")
    stage(98,"Map package written")
    print(f"{desc['name']}: {zonesX} × {zonesZ} zones, up to {c['perZone']} people per zone, {len(roads['routes'])} traffic circuits, {len(streets['buildings'])} building records.",flush=True)
if __name__=="__main__":
    ap=argparse.ArgumentParser();ap.add_argument("config",type=Path)
    try:run(json.loads(ap.parse_args().config.read_text(encoding="utf-8-sig")))
    except Exception as error:
        import traceback
        trace_log=os.environ.get("BOROUGH_AREA_TRACEBACK_LOG")
        if trace_log:
            traceback.print_exc(file=sys.stderr)
            try:
                with open(trace_log,"a",encoding="utf-8") as log:
                    traceback.print_exc(file=log)
            except OSError as log_error:
                print("Could not save area traceback: "+str(log_error),file=sys.stderr)
        # Keep a short source reference in Show details even when the staging folder is cleaned.
        for frame, line in reversed(list(traceback.walk_tb(error.__traceback__))):
            module = Path(frame.f_code.co_filename)
            if module.parent == Path(__file__).parent and module.suffix == ".py":
                print(f"BD_ACTIVITY\tWorker location: {module.name}:{line}", file=sys.stderr, flush=True)
                break
        print("Area creation failed: "+str(error),file=sys.stderr,flush=True)
        sys.exit(1)

