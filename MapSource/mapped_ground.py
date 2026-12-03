"""Terrain-following meshes for documented pedestrian and vehicle surfaces."""
import re
from collections import defaultdict
from shapely import union_all
from shapely.geometry import LineString,Polygon

MATERIALS={"Asphalt":("5e6060",4),"Concrete":("c0bdb3",5),"Brickpaver":("aea294",119),
           "Cobblestone":("89857c",12),"Gravel":("a49b87",0),"Shell":("cecab7",0),
           "Dirt":("99836b",0),"Chip and Seal":("74726b",4),"Decking":("9c8770",0),
           "Grass":("76994f",6),"Paving stones":("a7a29a",119)}
LAYERS_3D={"Sidewalk":"Sidewalks (survey)","Driveway":"Driveways","Walking Path":"Surveyed paths",
           "Bike Path":"Surveyed paths","Golf Cart Path":"Surveyed paths","Parking Lot":"Surveyed parking"}
OSM_MATERIAL={"asphalt":"Asphalt","concrete":"Concrete","concrete:plates":"Concrete",
              "brick":"Brickpaver","sett":"Cobblestone","cobblestone":"Cobblestone","wood":"Decking",
              "compacted":"Dirt","ground":"Dirt","unpaved":"Dirt","woodchips":"Dirt","boardwalk":"Decking","gravel":"Gravel","fine_gravel":"Gravel","dirt":"Dirt","earth":"Dirt","shells":"Shell",
              "grass":"Grass","grass_paver":"Paving stones","paving_stones":"Paving stones"}

def measured_width(value):
    m=re.fullmatch(r"\s*(\d+(?:\.\d+)?)\s*(m|ft|feet|')?\s*",value or "",re.I)
    if not m:return None
    width=float(m[1])*(.3048 if (m[2] or "m").lower()!="m" else 1)
    return width if .25<=width<=30 else None

def feature(tags):
    if tags.get("tunnel","no")!="no" or tags.get("bridge","no")!="no" or tags.get("indoor")=="yes" or tags.get("location")=="underground" or tags.get("layer","0") not in ("0","") or tags.get("level","0") not in ("0",""):return None
    h=tags.get("area:highway") or tags.get("highway")
    if h in ("construction","proposed") or tags.get("footway")=="crossing":return None
    if h=="sidewalk" or tags.get("footway")=="sidewalk":return "Sidewalk"
    if h=="service" and tags.get("service")=="driveway":return "Driveway"
    if h=="cycleway":return "Bike Path"
    if h in ("path","footway","pedestrian","steps"):return "Walking Path"
    if tags.get("amenity")=="parking" and tags.get("parking","surface")=="surface" and not tags.get("building"):return "Parking Lot"
    return None

class GroundSurfaces:
    def __init__(self,regional,county,polygons,ways,nodes,view,carriageway=None,gate_widths=None):
        self.surfaces={k:g for k,g in regional.surfaces.items() if k[0] in LAYERS_3D}
        self.sources={}
        official=union_all([regional.hard,regional.lawn,regional.streets,county.surface],grid_size=.025)
        groups=defaultdict(list)
        for kind,mat,g in county.records:groups[kind,mat].append(g)
        self.sources["countyPavement"]=len(county.records)
        osm=defaultdict(list);count=0
        for _,tags,g in polygons:
            kind=feature(tags)
            if not kind or not (tags.get("area")=="yes" or tags.get("area:highway") or tags.get("type")=="multipolygon" or kind=="Parking Lot"):continue
            osm[kind,OSM_MATERIAL.get(tags.get("surface"),"Unknown")].append(g);count+=1
        from park_trails import inferred_strips
        inferred, joins = inferred_strips(ways,nodes,view,feature,measured_width,OSM_MATERIAL,gate_widths)
        self.sources["alignedPathEnds"]=joins
        for tags,refs in ways.values():
            kind=feature(tags);width=measured_width(tags.get("width"))
            if tags.get("access") in ("private","no") or tags.get("foot") in ("private","no"):continue
            if (not width and tags.get("highway")=="pedestrian" and tags.get("area")!="yes"
                    and tags.get("surface")=="paving_stones" and len(refs)>1 and all(n in nodes for n in refs)):
                strip=LineString([nodes[n] for n in refs]).buffer(2.1,cap_style=2).intersection(view)
                if not strip.is_empty:inferred["Walking Path","Paving stones"].append(strip)
                continue
            if not kind or not width or kind=="Parking Lot" or tags.get("area")=="yes" or tags.get("area:highway"):continue
            if len(refs)<2 or any(n not in nodes for n in refs):continue
            g=LineString([nodes[n] for n in refs]).buffer(width/2,cap_style=2).intersection(view)
            if g.area>.01:osm[kind,OSM_MATERIAL.get(tags.get("surface"),"Unknown")].append(g);count+=1
        self.sources["osmFootprintsOrMeasuredWidths"]=count
        for k,parts in osm.items():
            g=union_all(parts,grid_size=.025).difference(official)
            if g.area>0:groups[k].append(g)
        if inferred:
            measured=union_all([official,*[g for parts in osm.values() for g in parts]],grid_size=.025)
            occupied=measured if carriageway is None else union_all([measured,carriageway],grid_size=.025)
            metres=0
            for (kind,material),parts in sorted(inferred.items()):
                strip=union_all(parts,grid_size=.025).difference(occupied)
                if strip.area>.01:
                    groups[kind,material].append(strip)
                    metres+=strip.area
            self.sources["mappedPathsWithEstimatedWidthM2"]=round(metres)
        for k,parts in groups.items():
            self.surfaces[k]=union_all([self.surfaces.get(k,Polygon()),*parts],grid_size=.025)
        self.hard=union_all(list(self.surfaces.values()),grid_size=.025)
        self.paths=union_all([g for (k,_),g in self.surfaces.items() if k in ("Walking Path","Sidewalk","Bike Path","Golf Cart Path")],grid_size=.025)

def merge_city_trails(survey,records,roads,water,buildings,view):
    blocked=union_all([roads,water,buildings,survey.hard],grid_size=.025)
    # Suppress parallel municipal and OSM traces of the same walking corridor.
    covered=survey.paths.buffer(2.25)
    added=[]
    for line,record in records:
        if record.get("pedestrian_access")!="Y" or record.get("trail_status")!="EXISTING":continue
        mat="Dirt" if record.get("trail_surface")=="SOFT" else "Asphalt"
        if line.length<=0 or line.intersection(covered).length>.8*line.length:continue
        strip=line.buffer(.83 if mat=="Dirt" else 1.18).intersection(view).difference(blocked)
        if strip.area<1:continue
        key=("Walking Path",mat)
        survey.surfaces[key]=union_all([survey.surfaces.get(key,Polygon()),strip],grid_size=.025)
        added.append(strip)
    if added:
        survey.paths=union_all([survey.paths,*added],grid_size=.025)
        survey.hard=union_all([survey.hard,*added],grid_size=.025)
        survey.sources["PhiladelphiaParkTrailM2"]=round(union_all(added).area)

def draw_surfaces(survey,land,roads,buildings,flat,pieces,rgb,photo=None,reviewed_parking_asphalt=None,*,concrete_aprons=None):
    drawn=Polygon();areas=defaultdict(float)
    if survey.hard.is_empty:return drawn,{}
    usable=land.difference(roads).difference(buildings)
    for kind in ("Sidewalk","Walking Path","Bike Path","Golf Cart Path","Driveway","Parking Lot"):
        for (feature,material),geom in sorted(survey.surfaces.items(),key=lambda item:(item[0][1] not in MATERIALS,item[0])):
            if feature!=kind:continue
            surface=geom.intersection(usable).difference(drawn)
            parts=list(pieces(surface,"Polygon"))
            if not parts:continue
            if concrete_aprons is not None and material=="Concrete" and kind in ("Driveway","Parking Lot"):
                concrete_aprons.append((surface,.12))
            tone,mode=MATERIALS.get(material,("9d9b92",0))
            shown=parts
            if kind=="Parking Lot" and material=="Unknown" and reviewed_parking_asphalt is not None:
                seen=surface.intersection(reviewed_parking_asphalt)
                if not seen.is_empty:
                    asphalt_tone,asphalt_mode=MATERIALS["Asphalt"]
                    for p in pieces(seen,"Polygon"):
                        flat(LAYERS_3D[kind],p,.12,rgb(asphalt_tone),asphalt_mode,True)
                    shown=pieces(surface.difference(seen),"Polygon")
            for p in shown:
                observed=photo.surface_color(p) if photo is not None and material in ("Brickpaver","Gravel","Shell","Dirt") else None
                flat(("District finish "+{"Gravel":"gravel","Dirt":"earth","Decking":"boardwalk"}[material]) if material in ("Gravel","Dirt","Decking") and kind=="Walking Path" else LAYERS_3D[kind],p,.12,observed or rgb(tone),mode,True)
            areas[kind]+=sum(p.area for p in parts)
            drawn=union_all([drawn,*parts],grid_size=.025)
    return drawn,{key:round(value) for key,value in areas.items()}
