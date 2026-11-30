"""Prepare the distant Lower Manhattan roof survey and waterfront on a geographic grid."""
import gzip,json,sys
from pathlib import Path
from urllib.parse import urlencode
from urllib.request import Request,urlopen
from shapely.geometry import Point,box,mapping,shape


def prepare(assets,source=None):
    bounds=(-74.022,40.698,-73.994,40.724)
    west,south,east,north=bounds
    query=f"intersects(the_geom, 'POLYGON (({west} {south},{east} {south},{east} {north},{west} {north},{west} {south}))')"
    url="https://data.cityofnewyork.us/resource/5zhs-2jue.geojson?"+urlencode({"$where":query,"$select":"the_geom,bin,height_roof","$limit":5000})
    raw=gzip.open(source,"rb").read() if source else urlopen(Request(url,headers={"User-Agent":"Borough Drive map builder"}),timeout=60).read()
    water=json.loads((assets/"harbor-water.json").read_text("utf8"))
    land=box(*bounds).difference(shape(water["geometry"]))
    mainland=next(p for p in land.geoms if p.contains(Point(-74.0133,40.7127)))
    roofs=[]
    for feature in json.loads(raw)["features"]:
        props=feature["properties"]
        height=float(props.get("height_roof") or 0)*.3048
        if height<12:continue
        geom=shape(feature["geometry"])
        if not geom.is_valid:geom=geom.buffer(0)
        for poly in getattr(geom,"geoms",(geom,)):
            if poly.geom_type!="Polygon" or not mainland.covers(poly.representative_point()):continue
            ring=poly.simplify(.000012,preserve_topology=True).exterior.coords
            roofs.append([str(props.get("bin","")),round(height,2),[[round(x,7),round(y,7)] for x,y in ring]])
    data=dict(source=url,roofUnits="height_roof in feet converted to metres",attribution="NYC Building Footprints, City of New York. Waterfront from OpenStreetMap contributors via OpenFreeMap.",waterSource=water["source"],land=mapping(mainland.simplify(.000008)),roofs=roofs)
    (assets/"lower-manhattan-skyline.json.gz").write_bytes(gzip.compress(json.dumps(data,separators=(",",":")).encode(),mtime=0))
    print(len(roofs),"surveyed distant roof outlines")

if __name__=="__main__":
    prepare(Path(__file__).resolve().parents[1]/"Landmarks",sys.argv[1] if len(sys.argv)>1 else None)
