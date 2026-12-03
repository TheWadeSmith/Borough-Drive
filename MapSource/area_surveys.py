"""Optional municipal enrichment for generated districts. Every match stays georeferenced."""
from concurrent.futures import ThreadPoolExecutor
import gzip
import json
from pathlib import Path
import shutil
from urllib.parse import urlencode
from urllib.request import Request, urlopen

HERE = Path(__file__).parent
MD_FIELDS = dict(lon="mdp_longitude_mdp_field_digxcord_converted_to_wgs84", lat="mdp_latitude_mdp_field_digycord_converted_to_wgs84",
    num="premise_address_number_mdp_field_premsnum_sdat_field_20", street="premise_address_name_mdp_field_premsnam_sdat_field_23",
    direc="premise_address_direction_mdp_field_premsdir_sdat_field_22", kind="premise_address_type_mdp_field_premstyp_sdat_field_24",
    wall="additional_c_a_m_a_data_dwelling_construction_code_mdp_field_strucnst_sdat_field_263",
    style="additional_c_a_m_a_data_building_style_code_and_description_mdp_field_strustyl_descstyl_sdat_field_264",
    use="land_use_code_mdp_field_lu_desclu_sdat_field_50")
DRAINAGE_BASE = "https://spires.cityoffrederick.com/ArcGIS/rest/services/UtilitiesID/MapServer"
DRAINAGE_TERMS = "https://www.cityoffrederickmd.gov/1306/Geographic-Information-Systems-GIS-Data"
DRAINAGE_LAYERS = (
    (1, "inlet", "Enabled"),
    (2, "storm cover", "Enabled,BURIED"),
    (8, "sewer cover", "COVERTYPE,SurfCover"),
)


def street_drainage_rows(kind, rows):
    for feature in rows:
        a = feature["attributes"]
        geo = feature.get("geometry")
        if not geo or a.get("Enabled") in (0,False,"0") or str(a.get("BURIED","")).lower() in ("1","true","yes","y"):
            continue
        if "buried" in str(a.get("SurfCover","")).lower() or "buried" in str(a.get("COVERTYPE","")).lower():
            continue
        # No layer unit is declared. Use the physical fallback instead of
        # treating an ambiguous field as an inch or metre measurement.
        yield [str(a["OBJECTID"]), kind, round(float(geo["x"]),8), round(float(geo["y"]),8)]


def drainage_points(directory, slug, origin, scale):
    file = directory/(slug+"-street-drainage.json.gz")
    if not file.is_file():
        return [], []
    try:
        with gzip.open(file,"rb") as stream:
            payload=stream.read(2_000_001)
        if len(payload)>2_000_000:
            return [], []
        data=json.loads(payload)
        contacts = []
        reports = []
        for layer in data["layers"]:
            rows = layer["records"]
            url = layer["url"]
            layer_id = layer["id"]
            reports.append(dict(provider="City of Frederick SpiresGIS", layer=layer_id, url=url,
                                terms=DRAINAGE_TERMS, records=len(rows), complete=layer["complete"]))
            for identity,kind,x,z in rows:
                xy = (x-origin[0])*scale[0],(z-origin[1])*scale[1]
                contacts.append((f"frederick/{layer_id}/{identity}",kind,xy,None,url))
        return contacts,reports
    except (OSError,EOFError,ValueError,KeyError,TypeError):
        return [], []


def region(lon,lat):
    if -74.26 < lon < -73.70 and 40.49 < lat < 40.92:return "manhattan"
    if -77.72 < lon < -77.08 and 39.22 < lat < 39.73:return "frederick"
    if -76.86 < lon < -76.39 and 38.71 < lat < 39.24:return "annapolis"
    return ""

def enrich(source,slug,bounds,osm):
    west,south,east,north=map(float,bounds.split(","))
    area=region((west+east)/2,(south+north)/2)
    if not area:return
    def read(url,params,*,timeout=18):
        full=url+"?"+urlencode(params)
        from area_downloads import cache_entry,cached,save_cache
        entry=cache_entry(full);saved=cached(entry,7)
        if saved:return json.loads(saved[0])
        with urlopen(Request(full,headers={"User-Agent":"Borough Drive map authoring/1.8"}),timeout=timeout) as reply:data=reply.read(16_000_001)
        if len(data)>16_000_000:raise ValueError("Municipal survey response exceeds district budget")
        result=json.loads(data)
        if not isinstance(result,dict) or "error" not in result:save_cache(entry,data,{"name":area,"url":full})
        return result
    def save(suffix,data):
        (source/(slug+"-"+suffix)).write_bytes(gzip.compress(json.dumps(data,separators=(",",":")).encode(),mtime=0))
    def facades():
        if area=="manhattan":
            url="https://data.cityofnewyork.us/resource/gpmc-yuvp.json"
            bins=sorted({t.get("v") for t in osm.iter("tag") if t.get("k")=="nycdoitt:bin" and t.get("v","").isdigit()})
            rows=[]
            for i in range(0,len(bins),120):
                rows.extend(read(url,{"$where":"bin in ("+",".join(bins[i:i+120])+")","$select":"bin,des_addres,mat_prim,mat_sec,mat_third,style_prim,build_nme","$limit":2000}))
        else:
            url="https://opendata.maryland.gov/resource/"+("gx8c-a963" if area=="frederick" else "3w75-7rie")+".json"
            rows=read(url,{"$select":",".join(f"{v} as {k}" for k,v in MD_FIELDS.items()),
                "$where":f"{MD_FIELDS['lon']} between {west} and {east} AND {MD_FIELDS['lat']} between {south} and {north}","$limit":20000})
        save("facades.json.gz",dict(source=url,records=rows))
        if area=="annapolis":
            addresses=[[i,r["num"].lstrip("0")," ".join(r[k] for k in ("direc","street","kind") if r.get(k)).title(),float(r["lon"]),float(r["lat"])] for i,r in enumerate(rows) if r.get("num") and r.get("street")]
            save("addresses.json.gz",dict(source=url,records=addresses))
    def arc(url,params,limit=500):
        result=[]
        for page in range(32):
            d=read(url,dict(params,geometry=bounds,inSR=4326,outSR=4326,geometryType="esriGeometryEnvelope",spatialRel="esriSpatialRelIntersects",
                where="1=1",returnGeometry="true",orderByFields="OBJECTID",resultOffset=page*limit,resultRecordCount=limit))
            rows=d["features"];result.extend(rows)
            if len(rows)<limit:break
        return result
    def roofs():
        if area=="annapolis":return
        if area=="manhattan":
            url="https://data.cityofnewyork.us/resource/5zhs-2jue.geojson"
            ring=f"{west} {south},{east} {south},{east} {north},{west} {north},{west} {south}"
            rows=read(url,{"$where":f"intersects(the_geom, 'POLYGON (({ring}))')","$select":"the_geom,bin,height_roof","$limit":30000})["features"]
        else:
            url="https://fcgis.frederickcountymd.gov/server_pub/rest/services/Basemap/BuildingFootprints/MapServer/1/query"
            rows=arc(url,dict(f="geojson",outFields="Bldg_ID,Height,NumberOfStories"))
        save("roofs.geojson.gz",dict(source=url,features=rows))
    def addresses():
        if area=="annapolis":return
        ny=area=="manhattan"
        url=("https://services6.arcgis.com/yG5s3afENB5iO9fj/arcgis/rest/services/AddressPoint_view/FeatureServer/0" if ny else
             "https://fcgis.frederickcountymd.gov/server_pub/rest/services/Basemap/Addresses/MapServer/0")+"/query"
        fields="HOUSE_NUMBER,HOUSE_NUMBER_SUFFIX,FULL_STREET_NAME,ADDRESS_STATUS" if ny else "NUM_FULL,ST_FULL"
        rows=[]
        for f in arc(url,dict(f="json",outFields="OBJECTID,"+fields)):
            a=f["attributes"];g=f.get("geometry")
            if not g or str(a.get("ADDRESS_STATUS","")).lower() in ("retired","deleted","inactive"):continue
            num=str(a.get("HOUSE_NUMBER") or "")+str(a.get("HOUSE_NUMBER_SUFFIX") or "") if ny else a.get("NUM_FULL")
            street=a.get("FULL_STREET_NAME") if ny else a.get("ST_FULL")
            if street and num:rows.append([a["OBJECTID"],str(num),street.title(),g["x"],g["y"]])
        save("addresses.json.gz",dict(source=url,records=rows))
    def drainage():
        if area!="frederick" or east< -77.50 or west> -77.34 or north<39.34 or south>39.49:
            return
        def layer(entry):
            layer_id,kind,fields = entry
            endpoint = f"{DRAINAGE_BASE}/{layer_id}"
            records = []
            for page in range(5):
                try:
                    d=read(endpoint+"/query",dict(f="json",where="1=1",geometry=bounds,
                        geometryType="esriGeometryEnvelope",spatialRel="esriSpatialRelIntersects",
                        inSR=4326,outSR=4326,returnGeometry="true",outFields="OBJECTID,"+fields,
                        orderByFields="OBJECTID",resultOffset=page*1000,resultRecordCount=1000),timeout=12)
                    records.extend(street_drainage_rows(kind,d["features"]))
                    if not d.get("exceededTransferLimit",False):
                        return dict(id=layer_id,url=endpoint,records=records,complete=True)
                except (OSError,ValueError,KeyError,TypeError):
                    break
            return dict(id=layer_id,url=endpoint,records=records,complete=False)
        with ThreadPoolExecutor(3) as pool:
            layers=list(pool.map(layer,DRAINAGE_LAYERS))
        save("street-drainage.json.gz",dict(bounds=bounds,terms=DRAINAGE_TERMS,layers=layers))

    def storage_parcels():
        if area!="frederick":return
        from large_site_buildings import STORAGE_PARCEL_SOURCE, registered_storage_parcels
        points=[]
        for node in osm.iter("node"):
            if any(t.get("k")=="shop" and t.get("v") in ("storage_rental","self_storage") for t in node.findall("tag")):
                points.append((node.get("id"),float(node.get("lon")),float(node.get("lat"))))
        points=sorted(points)[:8]
        if points:
            geometry=json.dumps({"points":[[x,z] for _,x,z in points],"spatialReference":{"wkid":4326}},separators=(",",":"))
            row=read(STORAGE_PARCEL_SOURCE,dict(where="1=1",outFields="OBJECTID",geometry=geometry,
                     geometryType="esriGeometryMultipoint",inSR=4326,spatialRel="esriSpatialRelIntersects",
                     returnGeometry="true",outSR=4326,f="geojson",resultRecordCount=24),timeout=6)
            save("storage-parcels.json.gz",dict(source=STORAGE_PARCEL_SOURCE,records=registered_storage_parcels(row,points)))

    def fetch(task,suffix):
        try:task()
        except Exception as exc:
            cached=HERE/(area+"-"+suffix)
            if cached.exists():shutil.copyfile(cached,source/(slug+"-"+suffix))
            print(f"Optional {area} {suffix} survey unavailable ({type(exc).__name__}). Using mapped tags and available records.",flush=True)
    with ThreadPoolExecutor(5) as pool:
        list(pool.map(fetch,(facades,roofs,addresses,drainage,storage_parcels),
            ("facades.json.gz","roofs.geojson.gz","addresses.json.gz","street-drainage.json.gz","storage-parcels.json.gz")))

