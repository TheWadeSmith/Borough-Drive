"""Fit short, individual dwelling approaches into existing street sidewalks."""
from dataclasses import dataclass
import re

import numpy as np
from mapbox_earcut import triangulate_float64
import math

from shapely import clip_by_rect, get_parts, intersection, union_all
from shapely.geometry import LineString, MultiPolygon, Point, Polygon
from shapely.geometry.polygon import orient
from shapely.prepared import prep
from shapely.strtree import STRtree


INDIVIDUAL_HOMES = frozenset(("house", "detached", "semidetached_house", "terrace", "residential", "row_house", "townhouse", "bungalow"))
PATH_OFFSET = .132
WALK_OFFSET = .12
HALF_WIDTH = .61
LANDING_DEPTH = .86
MAX_RUN = 6.0


def setback_owner(tags, use, addresses, known_entries, nearby_doors, grouped):
    mapped_use=tags.get("building:use",tags.get("building"))
    if use not in INDIVIDUAL_HOMES or mapped_use not in (*INDIVIDUAL_HOMES,"yes",None):
        return "individual dwelling use unconfirmed"
    if grouped or len(addresses)>1 or tags.get("addr:unit") or tags.get("building:flats") not in (None,"1"):
        return "shared or multi-unit entrance owner"
    if not addresses or not all(re.fullmatch(r"[0-9]+[a-z]?",number) for number,_ in addresses):
        return "one street address required for inferred yard access"
    if any(known_entries.values()) or nearby_doors:
        return "existing, mapped or private access needs its own approach"
    return None


def _near(area, shape):
    # Overlaying a small yard with a whole-area mask cost most of the yard
    # fitting time. Clip the mask to a box 1 m beyond the yard first: the yard
    # lies well inside it, so the overlay keeps the same shared region.
    x0,y0,x1,y1=shape.bounds
    return clip_by_rect(area,x0-1,y0-1,x1+1,y1+1)


def _local(index, corridor):
    local=index.geometries[index.query(corridor, predicate="intersects")]
    return union_all(intersection(local,corridor))


@dataclass(frozen=True)
class SetbackFit:
    approach: Polygon
    paving: Polygon | MultiPolygon
    landing: Polygon | None
    bottom: float
    sill: float
    run: float
    evidence: str
    pavement_faces: tuple

    def emit_step(self, kit, axis):
        kit.block(axis-HALF_WIDTH, axis+HALF_WIDTH, self.bottom, self.sill, .015, LANDING_DEPTH, "cutstone")

    def emit_paving(self, group, face):
        tile=group("Sidewalks",self.paving.centroid.coords[0],True)
        for tri in self.pavement_faces:
            face(tile,tri,[(x,z) for x,_,z in tri],(168,160,147),0,[0,1,2])

    def record(self, entry):
        run=LANDING_DEPTH-.015 if self.landing is not None else .31
        entry.update(threshold="single cutstone step and landing" if self.landing is not None else "level low threshold",
                     thresholdRunM=run,clearApproachM=round(self.run-run,3),approachSource=self.evidence,
                     approachRunM=round(self.run,3), approachPavingM2=round(self.paving.area,3))


class SetbackApproaches:
    def __init__(self, sidewalk, lawn, natural_soil, observed_paths, structures, terrain, play, exclusions):
        self.sidewalk=STRtree(list(sidewalk))
        self.lawn=STRtree(list(lawn))
        self.soil=STRtree(list(natural_soil))
        self.observed=prep(observed_paths)
        self.structures=structures
        self.terrain=terrain
        self.play=prep(play)
        self.exclusions=tuple(prep(g) for g in exclusions if not g.is_empty)

    def fit(self, owner, edge, axis, datum, top, blocked):
        a,b=edge
        length=math.dist(a,b)
        tx,tz=(b[0]-a[0])/length,(b[1]-a[1])/length
        if min(axis,length-axis) < HALF_WIDTH+.32:
            return None,"yard link has no clearance within the owning frontage"

        def at(depth, offset=0.):
            u=axis+offset
            return a[0]+tx*u+tz*depth,a[1]+tz*u-tx*depth

        def strip(start,end,half=HALF_WIDTH):
            return Polygon([at(d,u) for d,u in ((start,-half),(end,-half),(end,half),(start,half))])

        # An exposed, address-facing axis is preselected by the façade fitter.
        # Use only sidewalk actually meshed at ordinary walking grade to receive it.
        search=strip(.015,MAX_RUN)
        walk=_local(self.sidewalk,search)
        center=LineString([at(0),at(MAX_RUN)])
        hit=center.intersection(walk)
        if hit.is_empty:
            return None,"no finished sidewalk within short frontage reach"
        mouth=Point(at(0)).distance(hit)
        raised=mouth>=1.35
        first_end=max(1.20,mouth+.36)
        end=next((d for i in range(6) if (d:=first_end+i*.10)<=MAX_RUN
                  and walk.covers(strip(d-.27,d,HALF_WIDTH-.025))),None)
        if end is None:
            return None,"receiving sidewalk lacks a full-width landing"
        approach=strip(.015,end)
        if not self.play.covers(approach) or blocked(approach):
            return None,"physical obstruction across the setback approach"

        # Give the whole inferred route to the closest dwelling within its
        # own front-wall projection. A tie/neighboring frontage needs evidence.
        neighbors=[self.structures.geometries[i] for i in self.structures.query(approach,predicate="dwithin",distance=end+.35)
                   if not self.structures.geometries[i].equals(owner)]
        for depth in (.35,end*.5,end):
            for offset in (-HALF_WIDTH,HALF_WIDTH):
                q=Point(at(depth,offset))
                if any(other.distance(q)<owner.distance(q)+.35 for other in neighbors):
                    return None,"neighbor or shared yard ownership is ambiguous"

        landing=strip(.015,LANDING_DEPTH) if raised else None
        paving=strip(LANDING_DEPTH-.025 if raised else .015,end).difference(walk)
        yard=approach.difference(walk)
        if paving.geom_type not in ("Polygon","MultiPolygon") or (landing is not None and not walk.disjoint(landing)):
            return None,"existing paving would split the new path or landing"
        # An existing sidewalk can split the exposed finish into two legitimate
        # polygons. Lose only sub-triangulation specks at its actual border.
        scraps=[piece for piece in get_parts(paving) if piece.area>=.004]
        exposed=union_all(scraps)
        if exposed.area<(.30 if raised else .06) or paving.area-exposed.area>.004:
            return None,"existing paving would split the new path or landing"
        if any(mask.intersects(yard) and _near(mask.context,yard).intersection(yard).area>.008 for mask in self.exclusions):
            return None,"driveway, reserved surface or planted ground blocks the path"
        evidence="address, clear owning frontage and rendered lawn (inferred)"
        # A closely connected observed path has priority. Otherwise require an
        # ordinary lawn almost end to end, with only minor exposed natural soil.
        observed=_near(self.observed.context,yard).intersection(yard).area if self.observed.intersects(yard) else 0.
        grass=_local(self.lawn,yard).area
        soil=_local(self.soil,yard).area
        if grass+soil<yard.area-.025:
            return None,"yard surface ownership is incomplete"
        if observed>=yard.area*.72:
            evidence="mapped walking-path trace into a finished sidewalk"
        elif grass<yard.area*.80:
            return None,"a continuous front lawn or traced walk is unconfirmed"

        # Current player terrain is piecewise affine. Validate each actual
        # terrain triangle under the proposed path, including narrow crossings.
        terrain=self.terrain
        if not ground_fits(terrain,approach,tx,tz):
            return None,"setback path exceeds walking slope or cross slope"
        triangles=pack_pavement(terrain,exposed)
        if not triangles:
            return None,"packed path has an unsupported or excessively steep seam"
        sample=lambda depth: [terrain.height(*at(depth,u)) for u in (-HALF_WIDTH,0.,HALF_WIDTH)]
        if not raised:
            backing=terrain.height(*at(-.20))
            grades=sample(.035)
            sill=max(grades)+PATH_OFFSET+.009
            if max(grades)-min(grades)>.016 or abs(backing+PATH_OFFSET-sill)>.065 or sill-datum+1.89>top:
                return None,"short front link lacks a level supported threshold"
            return SetbackFit(approach,exposed,None,min(grades),sill,end,evidence,triangles),None
        toe=sample(LANDING_DEPTH+.025)
        sill=datum+.26
        if (sill-datum+1.89>top or any(not .07<=sill-h-PATH_OFFSET<=.17 for h in toe)
                or max(h for d in (.015,LANDING_DEPTH*.5,LANDING_DEPTH) for h in sample(d))+WALK_OFFSET>sill-.025):
            return None,"single stone step cannot meet the actual toe and threshold grade"
        bottom=min(h for d in (.015,LANDING_DEPTH*.5,LANDING_DEPTH) for h in sample(d))+.08
        return SetbackFit(approach,exposed,landing,bottom,sill,end,evidence,triangles),None


def ground_fits(terrain, polygon, tx, tz):
    for i in terrain.tree.query(polygon,predicate="intersects"):
        x,z=terrain.tiles[i].exterior.coords[0]
        xx,zz=terrain.tiles[i].exterior.coords[1]
        xxx,zzz=terrain.tiles[i].exterior.coords[2]
        h=terrain.height(x,z)
        dy1,dy2=terrain.height(xx,zz)-h,terrain.height(xxx,zzz)-h
        dx1,dz1,dx2,dz2=xx-x,zz-z,xxx-x,zzz-z
        det=dx1*dz2-dx2*dz1
        gx,gz=(dy1*dz2-dy2*dz1)/det,(dx1*dy2-dx2*dy1)/det
        if abs(gx*tz-gz*tx)>.065 or abs(gx*tx+gz*tz)>.045:
            return False
    return True


def pack_pavement(terrain, surface):
    """Triangulate within the terrain's planes, then validate native float32 faces."""
    accepted=[]
    for cell in terrain.patches(surface):
        for part in get_parts(cell):
            if part.geom_type!="Polygon" or part.is_empty:
                continue
            polygon=orient(part.simplify(.0015,preserve_topology=True),1.)
            rings=[list(ring.coords)[:-1] for ring in (polygon.exterior,*polygon.interiors)]
            xy=np.asarray([point for ring in rings for point in ring],dtype=np.float64)
            order=triangulate_float64(xy,np.cumsum([len(ring) for ring in rings],dtype=np.uint32))
            xyz=np.asarray([(x,terrain.height(x,z)+PATH_OFFSET,z) for x,z in xy],dtype=np.float32)
            for a,b,c in xyz[order.reshape(-1,3)[:,::-1]]:
                normal=np.cross(b-a,c-a)
                if normal[1]>0 and math.hypot(normal[0],normal[2])<=.085*normal[1]:
                    accepted.append(tuple(tuple(map(float,p)) for p in (a,b,c)))
    packed=union_all([Polygon([(x,z) for x,_,z in tri]) for tri in accepted])
    # Float32 can fold microscopic collinear wedges at a clipped sidewalk edge.
    # Never publish a partial strip with a gap deeper than the mesh tolerance.
    missing=surface.difference(packed.buffer(.002))
    excess=packed.difference(surface.buffer(.002))
    return tuple(accepted) if missing.area<=1e-6 and excess.area<=1e-6 else ()
