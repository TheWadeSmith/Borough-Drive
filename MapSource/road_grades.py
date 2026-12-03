"""Couple road levels and approaches at mapped grade-separated crossings."""
from collections import defaultdict
from dataclasses import dataclass
from heapq import heappop, heappush
import math

import numpy as np
from shapely import get_coordinates, union_all
from shapely.geometry import LineString, Point, Polygon
from shapely.ops import split, substring
from shapely.strtree import STRtree

from carriageways import MOTORWAYS, ROAD_TYPES
from grade_separation import BRIDGE_SOFFIT_DEPTH

# Allow 4.8 m from lower running surface to underside, including the upper slab.
ROAD_HEADROOM = 4.8
APPROACH_REACH = 230
STATION_SPACING = 5.


def grade_kind(tags):
    if tags.get("bridge") not in (None,"","no","low_water_crossing"):
        return "bridge"
    if tags.get("tunnel") in ("yes","building_passage","avalanche_protector"):
        return "underpass"
    return "ground"


def road_admitted(tags, separated=True):
    if (tags.get("highway") not in ROAD_TYPES or tags.get("area")=="yes"
            or tags.get("indoor")=="yes" or tags.get("location")=="underground"
            and grade_kind(tags)!="underpass"):
        return False
    kind=grade_kind(tags)
    if kind!="ground":
        return separated or kind=="bridge"
    return (tags.get("layer","0") in ("0","") and tags.get("level","0") in ("0","")
            and tags.get("covered")!="yes" and tags.get("tunnel") in (None,"","no"))


@dataclass
class Road:
    key: str
    tags: dict
    refs: tuple
    line: object
    width: float
    footprint: object

    @property
    def kind(self):
        return grade_kind(self.tags)

    @property
    def slope(self):
        return .058 if self.tags.get("highway")=="motorway" else .075 if self.tags.get("highway") in MOTORWAYS else .10


def _range(line, overlap):
    points=get_coordinates(overlap)
    if len(points)<2:
        return None
    locations=[line.project(Point(p)) for p in points]
    return max(0,min(locations)),min(line.length,max(locations))


def _height_at(road, ground, at):
    return ground(*road.line.interpolate(at).coords[0])


def _lower_controls(road, span, ground):
    """Continue the lower road's approach through an embankment shadow."""
    left,right=span
    a=max(0,left-8);b=min(road.line.length,right+8)
    p=_height_at(road,ground,a);q=_height_at(road,ground,b)
    if min(left-a,b-right)<2 or b<=a:
        return None
    return lambda d:p+(q-p)*(d-a)/(b-a)


class Profile:
    def __init__(self, road, positions, heights):
        self.line=road.line
        self.footprint=road.footprint
        self.kind=road.kind
        self.width=road.width
        self.length=road.line.length
        self.anchors=dict(zip(positions,heights))
        self.positions=np.asarray(positions)
        self.values=np.asarray(heights)
        self.controlled=True

    def height(self,x,z):
        return float(np.interp(self.line.project(Point(x,z)),self.positions,self.values))

    def packed(self):
        return [[round(x,5),round(z,5),round(h,4)]
                for d,h in self.anchors.items() for x,z in self.line.interpolate(d).coords]


class StationCuts:
    """Embed solved vertical breaks in both faces of a straight road slab."""
    def __init__(self, line, footprint, profile=None, core=()):
        self.tree = None
        coords = np.asarray(line.coords)
        axis = coords[-1] - coords[0]
        length = np.linalg.norm(axis)
        if length < .01:
            return
        along = axis / length
        normal = np.array((-along[1], along[0]))
        # Perpendicular stations describe the height field only on a straight
        # axis. On bends the nearest-axis projection can switch within a lane.
        local = coords - coords[0]
        if np.max(np.abs(local @ normal)) > .01 or np.any(np.diff(local @ along) <= 0):
            return

        def breaks(stations, heights):
            if len(stations) < 2:
                return []
            # Packed core XY stations may round together. Such a point adds no
            # representable face and must not be used as a divisor.
            runs = np.diff(stations)
            grade = np.divide(np.diff(heights), runs, out=np.zeros(len(runs)), where=runs>1e-5)
            # The profile clamps outside its first and last station. Include
            # those grade changes where the actual pavement overhangs the axis.
            return stations[np.abs(np.diff(np.r_[0.,grade,0.]))>1e-4]

        stations = []
        if profile is not None:
            stations.extend(breaks(profile.positions, profile.values))
        if core:
            recorded = np.asarray(core)
            distances = (recorded[:,:2] - coords[0]) @ along
            order = np.argsort(distances)
            stations.extend(breaks(distances[order], recorded[order,2]))
        paved = get_coordinates(footprint) - coords[0]
        if not len(paved):
            return
        transverse = paved @ normal
        start, end = np.min(transverse)-1., np.max(transverse)+1.
        longitudinal = paved @ along
        low, high = np.min(longitudinal), np.max(longitudinal)
        cuts = []
        for d in sorted({round(d, 4) for d in stations if low+.0001 < d < high-.0001}):
            point = np.asarray(line.interpolate(max(0.,d)).coords[0])
            cuts.append(LineString((point+normal*start, point+normal*end)))
        if cuts:
            self.tree = STRtree(cuts)

    def surface(self, polygon):
        if self.tree is None:
            return (polygon,)
        pieces = [polygon]
        for i in sorted(self.tree.query(polygon, predicate="crosses")):
            blade = self.tree.geometries[i]
            divided = []
            for piece in pieces:
                if not blade.crosses(piece):
                    divided.append(piece)
                    continue
                divided.extend(split(piece, blade).geoms)
            pieces = divided
        return pieces

    def edge(self, line):
        if self.tree is None:
            return (line,)
        stations = {0., line.length}
        for i in self.tree.query(line, predicate="crosses"):
            hit = line.intersection(self.tree.geometries[i])
            for p in getattr(hit, "geoms", (hit,)):
                if p.geom_type == "Point":
                    station = round(line.project(p),7)
                    if .0001 < station < line.length-.0001:
                        stations.add(station)
        d = sorted(stations)
        # Substring by station avoids exact point-on-line predicates on a
        # floating-point intersection, which can leave the edge unsplit.
        return tuple(substring(line,a,b) for a,b in zip(d,d[1:]))


def _stations(road, knots):
    cumulative=[0.]
    for a,b in zip(road.line.coords,list(road.line.coords)[1:]):
        cumulative.append(cumulative[-1]+math.dist(a,b))
    size=max(1,math.ceil(road.line.length/STATION_SPACING))
    stations={round(d,5):ref for d,ref in zip(cumulative,road.refs)}
    for d in (*knots,*(i*road.line.length/size for i in range(size+1))):
        stations.setdefault(round(d,5),None)
    return sorted(stations.items())


def _propagate(graph, limits):
    """Spread each crossing constraint only until an original approach can meet it."""
    queue=[(-h,n) for n,h in limits.items()]
    from heapq import heapify
    heapify(queue)
    out=limits.copy()
    while queue:
        neg,n=heappop(queue)
        current=-neg
        if current < out[n]-1e-6:
            continue
        for next_node,drop in graph[n]:
            value=current-drop
            if value>out.get(next_node,-math.inf)+1e-6:
                out[next_node]=value
                heappush(queue,(-value,next_node))
    return out


def solve(roads, ground, ground_patches=None):
    """Return road profiles, separating only mapped bridges and passages."""
    roads=list(roads)
    elevated=[i for i,r in enumerate(roads) if r.kind!="ground" and not r.footprint.is_empty]
    if not elevated:
        return {},[]
    index=STRtree([r.line for r in roads])
    active=set(elevated)
    for i in elevated:
        active.update(index.query(roads[i].line,predicate="dwithin",distance=APPROACH_REACH))
    crossings=[]
    bounds=defaultdict(list)
    checked=set()
    for i in elevated:
        r=roads[i]
        for j in index.query(r.footprint,predicate="intersects"):
            if i==j or tuple(sorted((i,j))) in checked:
                continue
            checked.add(tuple(sorted((i,j))))
            s=roads[j]
            if set(r.refs).intersection(s.refs) or not r.line.crosses(s.line):
                continue
            if r.kind==s.kind:
                try:
                    ordering=int(r.tags.get("layer","0"))-int(s.tags.get("layer","0"))
                except ValueError:
                    ordering=0
                if not ordering:
                    continue
                up,down=(i,j) if ordering>0 else (j,i)
            else:
                order={"underpass":0,"ground":1,"bridge":2}
                up,down=(i,j) if order[r.kind]>order[s.kind] else (j,i)
            upper,lower=roads[up],roads[down]
            overlap=upper.footprint.intersection(lower.footprint)
            if overlap.area<.1:
                continue
            above=_range(upper.line,overlap)
            below=_range(lower.line,overlap)
            if not above or not below:
                continue
            crossings.append((up,down,above,below,overlap))
            bounds[up].extend(above)
            bounds[down].extend(below)
            active.update((up,down))

    ids={}
    paths={}
    base={}
    graph=defaultdict(list)
    for i in sorted(active):
        road=roads[i]
        path=[]
        a=_height_at(road,ground,0)
        b=_height_at(road,ground,road.line.length)
        for d,ref in _stations(road,bounds[i]):
            token=("osm",ref) if ref is not None else (i,d)
            node=ids.setdefault(token,len(ids))
            path.append((d,node))
            # A bridge follows its approaches. Ground under the middle of the
            # span is evidence about the crossing surface, not the deck.
            h=_height_at(road,ground,d) if road.kind=="ground" or ref is not None and d in (path[0][0],round(road.line.length,5)) else a+(b-a)*d/road.line.length
            base.setdefault(node,h)
        for (a,n),(b,m) in zip(path,path[1:]):
            if n==m:
                continue
            drop=(b-a)*road.slope
            graph[n].append((m,drop));graph[m].append((n,drop))
        paths[i]=path

    cuts={}
    profiles=[]
    for up,down,above,below,overlap in crossings:
        upper,lower=roads[up],roads[down]
        controls=_lower_controls(lower,below,ground) if upper.kind=="bridge" and lower.kind=="ground" else None
        low=[(d,n) for d,n in paths[down] if below[0]-1e-5<=d<=below[1]+1e-5]
        if controls:
            for d,n in low:
                if base[n]-controls(d)>.22:
                    cuts[n]=min(cuts.get(n,base[n]),controls(d))
        if lower.kind=="underpass":
            clear=min(base[n] for d,n in paths[up] if above[0]-1e-5<=d<=above[1]+1e-5)-ROAD_HEADROOM-BRIDGE_SOFFIT_DEPTH
            for d,n in low:
                cuts[n]=min(cuts.get(n,base[n]),clear)
        profiles.append((up,down,above,below,low,overlap))

    cut_limits=_propagate(graph,{n:-h for n,h in cuts.items()})
    carved={n:min(h,-cut_limits.get(n,-math.inf)) for n,h in base.items()}
    fills={}
    receipt=[]
    for up,down,above,below,low,overlap in profiles:
        if roads[up].kind=="bridge":
            lower_top=max(carved[n] for _,n in low)
            if roads[down].kind=="ground" and all(abs(carved[n]-base[n])<=.015 for _,n in low):
                patches=ground_patches(overlap) if ground_patches else overlap.segmentize(3)
                lower_top=max(lower_top,*(ground(x,z) for x,z in get_coordinates(patches)))
            high=lower_top+ROAD_HEADROOM+BRIDGE_SOFFIT_DEPTH
            for d,n in paths[up]:
                if above[0]-1e-5<=d<=above[1]+1e-5:
                    fills[n]=max(fills.get(n,carved[n]),high)
        receipt.append(dict(upper=roads[up].key,lower=roads[down].key,
                            upperSpanM=[round(x,2) for x in above],
                            lowerSpanM=[round(x,2) for x in below],clearanceTargetM=ROAD_HEADROOM))
    fill_limits=_propagate(graph,fills)
    result={}
    for i,path in paths.items():
        road=roads[i]
        heights=[max(carved[n],fill_limits.get(n,-math.inf)) for _,n in path]
        if road.kind!="ground" or any(abs(h-base[n])>.015 for h,(_,n) in zip(heights,path)):
            result[road.key]=Profile(road,[d for d,_ in path],heights)
    return result,receipt


def tunnel_portals(profile, ground, road_height=None):
    """Find open approaches from the two ends of a mapped tunnel."""
    line=profile.line
    road_height=road_height or profile.height
    cover_needed=ROAD_HEADROOM+BRIDGE_SOFFIT_DEPTH
    clearances={}
    def clearance(d):
        if d not in clearances:
            p=line.interpolate(d)
            a=line.interpolate(max(0.,d-.25));b=line.interpolate(min(line.length,d+.25))
            length=a.distance(b)
            x,z=p.x,p.y
            scale=profile.width*.5/max(.001,length)
            dx,dz=(a.y-b.y)*scale,(b.x-a.x)*scale
            clearances[d]=min(ground(x,z),ground(x+dx,z+dz),ground(x-dx,z-dz))-road_height(x,z)
        return clearances[d]
    def open_end(stations):
        first=stations[0]
        prior=clearance(first)
        if prior>=cover_needed:
            return first
        for second in stations[1:]:
            depth=clearance(second)
            if depth>=cover_needed:
                f=(cover_needed-prior)/(depth-prior)
                return first+(second-first)*f
            first,prior=second,depth
        return first
    stations=np.clip(profile.positions,0,line.length)
    start,end=open_end(stations),open_end(stations[::-1])
    if start>=end:
        return profile.footprint
    if start<=.001 and end>=line.length-.001:
        return Polygon()
    # Intersect an overwide strip with the actual carriageway and shoulders.
    radius=max((line.distance(Point(x,z)) for x,z in get_coordinates(profile.footprint)),
               default=profile.width*.5)+.1
    mouths=(substring(line,a,b).buffer(radius,cap_style="flat")
            for a,b in ((0.,start),(end,line.length)) if b-a>.001)
    return profile.footprint.intersection(union_all(list(mouths)))


def terrain_cut(profiles, on_ground, ground):
    """Expose adjusted approaches and tunnel mouths, keeping covered road spans buried."""
    return union_all([p.footprint if p.kind=="ground" else tunnel_portals(p,ground).difference(on_ground)
                      for p in profiles.values() if p.kind!="bridge"])
