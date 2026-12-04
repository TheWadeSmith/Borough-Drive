"""Optional roadside chunks for municipal sections. TWN meshes are independent."""
import math
import struct
from functools import lru_cache
from dataclasses import dataclass
from types import SimpleNamespace
from zlib import crc32

from shapely import make_valid
from shapely.geometry import LineString, Point, Polygon
from shapely.ops import nearest_points, substring, unary_union
from shapely.strtree import STRtree

from carriageways import measured_width, road_strip
from mapped_barriers import Barrier, lines, motorway_material
from street_carpentry import Elevation
from motorway_roadside import MOTORWAYS, MotorwayRoadside, guardrail, jersey, requested_barrier, spans, tangent

PAGE_LIMIT = 2048
AREA_LIMIT = 120000
CLEARANCE = .10
TREE_TRUNK_RADIUS = .17


def geometries(shape, kind):
    if shape.geom_type == kind:
        if not shape.is_empty:
            yield shape
    else:
        for item in getattr(shape, "geoms", ()):
            yield from geometries(item, kind)


@dataclass(frozen=True)
class PageRoads:
    """Final, shoulder-inclusive road surfaces and resolved structure/portal data."""
    axes: list
    pavement: object
    links: dict
    nodes: dict
    entrances: dict
    decks: tuple
    height: object

    @classmethod
    def from_solved(cls, roads, height, *, extra_paved=(), grade_clearance=(), entrance_nodes=None):
        """Adapter for finalized road_grades.Road records from the highway worker.

        The caller can pass additional paved shoulder or taper polygons and
        cut/fill or portal envelopes emitted separately by the grade worker.
        """
        axes, paved, links, nodes, structures = [], list(extra_paved), {}, {}, []
        for road in roads:
            key = str(road.key)
            axes.append((key, road.tags, road.line, road.width, 0))
            paved.append(road.footprint)
            if road.kind != "ground":
                structures.append(SimpleNamespace(footprint=road.footprint))
            if road.tags.get("highway","").endswith("_link"):
                refs = []
                for i, point in enumerate(road.line.coords):
                    ref = f"{key}/{i}"
                    nodes[ref] = point
                    refs.append(ref)
                links[key] = (road.tags, refs)
        tags = {}
        for i, (point, item) in enumerate(entrance_nodes or ()):
            ref = f"entrance/{i}"
            nodes[ref], tags[ref] = point, item
        structures.extend(SimpleNamespace(footprint=p) for p in grade_clearance)
        return cls(axes, unary_union(paved), links, nodes, tags, tuple(structures), height)


class Slab:
    def __init__(self, height):
        self.height = height
        self.vertices = []
        self.indices = []

    def face(self, points, color, mode, indices, *, height=None):
        height = self.height if height is None else height
        offset = len(self.vertices)
        for x, y, z in points:
            self.vertices.append((x, y + float(height(x, z)), z, *color, mode))
        self.indices.extend(offset + index for index in indices)

    def write(self, output):
        output.write(struct.pack("<II", len(self.vertices), len(self.indices)))
        for vertex in self.vertices:
            output.write(struct.pack("<3f4B", *vertex))
        if self.indices:
            output.write(struct.pack(f"<{len(self.indices)}I", *self.indices))


DECK_GUARD_WIDTH = .60


def concrete_deck_index(ways, nodes, district):
    """Gather separately mapped, elevated concrete vehicle rails."""
    by_layer = {}
    for key, (tags, refs) in sorted(ways.items()):
        layer = tags.get("layer", "")
        if (tags.get("barrier") not in ("guard_rail", "jersey_barrier") or tags.get("material") != "concrete"
                or not layer.isdecimal() or int(layer) < 1 or len(refs) < 2
                or tags.get("tunnel") not in (None, "", "no") or any(ref not in nodes for ref in refs)):
            continue
        line = LineString([nodes[ref] for ref in refs])
        if not line.is_ring and line.intersects(district):
            by_layer.setdefault(layer, []).append((key, line))
    return {layer:(rows, STRtree([line for _,line in rows])) for layer,rows in by_layer.items()}


def fitted_deck_guards(road, side, shoulder, rim, ownership, neighbors, concrete):
    """Upgrade verified same-layer parapet runs, with the full base seated on the deck."""
    layer = road.tags.get("layer", "1")
    policy=requested_barrier(road.tags,"left" if side==1 else "right",explicit_material_only=True)
    if policy is False or policy and policy[0]!="jersey_barrier":
        return [], LineString()
    if (road.kind != "bridge" or road.tags.get("highway") not in MOTORWAYS or layer not in concrete
            or road.line.length < 12 or shoulder < .82):
        return [], LineString()
    rows, lookup = concrete[layer]
    matches = lookup.query(rim, predicate="dwithin", distance=.25)
    if len(matches) == 0:
        return [], LineString()
    half = DECK_GUARD_WIDTH / 2
    # Leave the running lanes, approaches, page edges and competing decks clear.
    supported = ownership.buffer(-half-CLEARANCE).intersection(road.footprint.buffer(-half-.02))
    lanes = road_strip(road.line, road.width/2, road.width/2)
    other = unary_union([r.footprint for r in neighbors if r.key!=road.key and r.kind=="bridge"
                           and r.tags.get("layer","1")==layer and r.footprint.intersects(road.footprint)])
    safe = supported.difference(unary_union([lanes,other]).buffer(half+.12))
    alignment = substring(road.line, 2, road.line.length-2).offset_curve(side*(road.width/2+shoulder-half-.04))
    replace = []
    result = []
    for i in sorted(matches):
        key, survey = rows[i]
        evidence = rim.intersection(survey.buffer(.25,cap_style="flat"))
        for edge in lines(evidence):
            if edge.length < 8:
                continue
            # A coincident length at the rim establishes alignment. The short
            # inward offset seats the concrete base on the existing deck.
            seat = alignment.intersection(edge.buffer(half+.10,cap_style="flat")).intersection(safe)
            bodies = tuple(line for line in lines(seat) if line.length >= 8)
            if not bodies:
                continue
            result.append(Barrier(f"municipal/{key}/bridge/{road.key}", "jersey_barrier", survey,
                                  bodies, (), DECK_GUARD_WIDTH, .88, "concrete", True))
            replace.extend(edge.intersection(line.buffer(half+.10,cap_style="flat")) for line in bodies)
            safe=safe.difference(unary_union([line.buffer(DECK_GUARD_WIDTH+.05) for line in bodies]))
    return result, unary_union(replace) if replace else LineString()


def deck_guard_returns(guards, replaced):
    """Close the two lateral offsets from the old rim into a fitted guard."""
    body=unary_union([line for guard in guards for line in guard.lines])
    for edge in lines(replaced):
        for a in (edge.coords[0],edge.coords[-1]):
            rim=Point(a)
            b=nearest_points(body,rim)[0]
            if .05<rim.distance(b)<.65:
                yield LineString([rim,b])


def _motorway_wall(source, axes):
    for _, tags, line, width, _ in axes:
        if tags.get("highway") not in MOTORWAYS or tags.get("bridge") not in (None,"","no"):
            continue
        near = source.intersection(line.buffer(width/2+4,cap_style="flat"))
        for piece in lines(near):
            if piece.length < 12:
                continue
            point = piece.interpolate(.5,normalized=True)
            wall = tangent(piece,piece.length/2)
            axis = tangent(line,line.project(point))
            if not wall or not axis or abs(wall[0]*axis[0]+wall[1]*axis[1])<.94:
                continue
            origin=line.interpolate(line.project(point))
            cross=axis[0]*(point.y-origin.y)-axis[1]*(point.x-origin.x)
            policy=requested_barrier(tags,"left" if cross>=0 else "right",explicit_material_only=True)
            if policy is None or policy and policy[0] in ("wall","jersey_barrier"):
                yield piece


def _planting_area(geometry):
    if geometry.is_empty:
        return Polygon()
    if not geometry.is_valid:
        geometry = make_valid(geometry)
    if geometry.geom_type in ("Polygon", "MultiPolygon"):
        return geometry
    # Section clips can leave touching lines or points next to real area.
    # Keep the complete polygons, including their interior rings.
    polygons = list(geometries(geometry, "Polygon"))
    return unary_union(polygons) if polygons else Polygon()


def _sheltered_shapes(page, scope, hardscape, land, cover, scrub, plan):
    # Stable metres-grid phase per class. Adjacent pages never produce the same
    # tree or shrub and a crown must fit inside its owner's section.
    shapes = []
    hardscape = _planting_area(hardscape)
    for cls, evidence, spacing, radius in (("tree", cover, 12, 2.45), ("shrub", scrub, 7, .88)):
        sites = _planting_area(evidence.intersection(land).intersection(scope.difference(plan.woody_clearance)))
        if sites.is_empty:
            continue
        if not hardscape.is_empty:
            sites = sites.difference(hardscape)
        for poly in geometries(sites, "Polygon"):
            if poly.area < radius * radius * 3:
                continue
            west,south,east,north = poly.bounds
            for gx in range(math.floor(west / spacing), math.ceil(east / spacing)):
                for gz in range(math.floor(south / spacing), math.ceil(north / spacing)):
                    seed = crc32(f"{cls}/{gx}/{gz}".encode())
                    x = spacing*(gx + .23 + .54*(seed & 255)/255)
                    z = spacing*(gz + .23 + .54*((seed >> 8) & 255)/255)
                    disk = Point(x,z).buffer(radius,quad_segs=3)
                    if not poly.covers(disk) or not page.covers(disk):
                        continue
                    if plan.crown_clearance.intersects(disk):
                        continue
                    shapes.append((cls,x,z,radius,seed))
    return shapes


def _plant(batch, shape):
    kind,x,z,radius,seed = shape
    if kind=="tree":
        trunk=TREE_TRUNK_RADIUS
        for side in range(6):
            a,b=map(lambda i:i*math.tau/6,(side,side+1))
            l=(x+trunk*math.cos(a),z+trunk*math.sin(a))
            r=(x+trunk*math.cos(b),z+trunk*math.sin(b))
            batch.face([(l[0],.02,l[1]),(l[0],3.2,l[1]),(r[0],3.2,r[1]),(r[0],.02,r[1])],
                (102,84,63),0,[0,1,2,0,2,3])
    base=2.35 if kind=="tree" else .10
    scale=(5.8+(seed%19)*.07) if kind=="tree" else (.85+(seed%11)*.035)
    rings=[]
    for level, size in ((0,.38),(.29,1),(.68,.78),(1,.21)):
        rings.append([(x+radius*size*math.cos(seed+side*math.tau/7),base+scale*level,
                       z+radius*size*math.sin(seed+side*math.tau/7)) for side in range(7)])
    for low, high in zip(rings,rings[1:]):
        for a in range(7):
            b=(a+1)%7
            batch.face([low[a],high[a],high[b],low[b]],(77,108,58),0,[0,1,2,0,2,3])
    batch.face(rings[-1],(98,126,64),0,[index for j in range(1,6) for index in (0,j+1,j)])


class RoadsideArchive:
    def __init__(self,directory):
        self.directory=directory/"Roadside"
        self.entries=[]
        self.total=0
        self.pages=set()

    def page(self, index, mask, outer, road: PageRoads, walks, water, buildings, cover, scrub, mapped=(), *, deck_guards=(), tree_road_surface=None):
        # Inference is constrained to this section's paved coverage. Clip each
        # complete physical footprint at the disjoint outer/core and tile edges.
        plan=MotorwayRoadside(road.axes,road.links,road.nodes,road.entrances,mask.buffer(12),
                              road.pavement,walks,water,buildings,road.decks,SimpleNamespace(height=road.height))
        if plan.near.is_empty and plan.structure_mask.is_empty and not deck_guards:
            return
        verge = plan.near.buffer(25) if not plan.near.is_empty else Polygon()
        owned = mask.intersection(outer)
        hard = unary_union([road.pavement,walks,water,buildings])
        conflicts = unary_union([road.pavement,walks,water,buildings,plan.structure_mask])

        def fit(barrier, *, concrete_wall=False):
            if not plan.near.intersects(barrier.source):
                return None
            width = barrier.width
            # Use a round inset, so curved alignments and side slopes also fit.
            legal = owned.buffer(-(width/2+CLEARANCE))
            mask_conflicts = conflicts.buffer(width/2+CLEARANCE)
            candidates = barrier.lines
            if concrete_wall:
                candidates = lines(unary_union(list(_motorway_wall(barrier.source,road.axes))))
                surveyed_rail = unary_union([line.buffer(row.width/2+width/2+.10) for row in mapped
                                            if row.kind=="guard_rail" for line in row.lines])
                mask_conflicts = mask_conflicts.union(surveyed_rail)
            segments = tuple(line for candidate in candidates for line in
                             lines(candidate.intersection(legal).difference(mask_conflicts)) if line.length>=.8)
            if not segments:
                return None
            return Barrier(barrier.key,barrier.kind,barrier.source,segments,(),width,barrier.height,barrier.style,True)

        rows = []
        reserved = []
        for barrier in mapped:
            concrete_wall = barrier.kind == "wall" and barrier.style == "concrete"
            fitted = fit(barrier, concrete_wall=concrete_wall)
            if fitted is not None:
                rows.append(fitted)
            # A raw wall can be rejected or clipped. Only its emitted segments
            # supersede inferred rails; other surveyed barriers keep their policy.
            if not concrete_wall:
                reserved.append(barrier)
            elif fitted is not None:
                reserved.append(fitted)
        if not plan.near.is_empty:
            for barrier in plan.infer(reserved):
                fitted = fit(barrier)
                if fitted is not None:
                    rows.append(fitted)
        grade=lru_cache(maxsize=8192)(road.height)
        solids, rails, plants=Slab(grade),Slab(grade),Slab(grade)
        owners=[]
        def group(layer, _point, _collision):
            slab=rails if layer=="Street furniture bodies" else solids
            return slab, slab.indices
        def face(batch,points,_uv,color,mode,indices):
            batch[0].face(points,color,mode,indices)
        for barrier in sorted(rows,key=lambda row:(row.key,row.kind,row.source.bounds)):
            if barrier.kind=="jersey_barrier":
                jersey(barrier,group,face,[])
            elif barrier.kind=="guard_rail":
                owners.extend(guardrail(barrier,group,face,[]))
            elif barrier.kind=="wall":
                gray=(156,151,135) if barrier.style!="brick" else (144,106,86)
                for line in barrier.lines:
                    for start,end in spans(line,3.2):
                        kit=Elevation((start,end),group,face)
                        kit.closed_blocks=True
                        kit.block(0,kit.span,.03,barrier.height,-barrier.width/2,barrier.width/2,(gray,0))
        for barrier, deck_height in deck_guards:
            def bridge_face(batch,points,_uv,color,mode,indices):
                # The road top is 25 mm below road_at. The profile starts
                # 30 mm above this callback, so the base sits on that top.
                batch[0].face(points,color,mode,indices,height=lambda x,z:deck_height(x,z)-.055)
            jersey(barrier,group,bridge_face,[])
        tree_roads=road.pavement if tree_road_surface is None else tree_road_surface
        for shape in _sheltered_shapes(mask,verge,hard,outer,cover,scrub,plan):
            if shape[0]=="tree" and tree_roads.intersects(Point(shape[1],shape[2]).buffer(TREE_TRUNK_RADIUS,quad_segs=3)):
                continue
            _plant(plants,shape)
        if not any(value.indices for value in (solids,rails,plants)):
            return
        if len(owners)>PAGE_LIMIT or self.total+len(owners)>AREA_LIMIT:
            raise ValueError("Too many municipal roadside spans. Reduce the mapped area.")
        for mesh in (solids,rails,plants):
            if len(mesh.vertices)>750000 or len(mesh.indices)>1800000:
                raise ValueError("A municipal roadside section exceeds the geometry limit.")
        size=8+8*len(owners)+sum(8+16*len(mesh.vertices)+4*len(mesh.indices) for mesh in (solids,rails,plants))
        if size>32*1024*1024:
            raise ValueError("A municipal roadside section exceeds the archive limit.")
        if index in self.pages:
            raise ValueError("A municipal roadside section was written twice.")
        self.pages.add(index)
        self.directory.mkdir(exist_ok=True)
        with (self.directory/f"{index}.bin").open("wb") as stream:
            stream.write(struct.pack("<4sI",b"RSP1",len(owners)))
            for row in owners:
                stream.write(struct.pack("<II",*row["body"]))
            for mesh in (solids,rails,plants):
                mesh.write(stream)
        centers=[(row["x"],float(road.height(row["x"],row["z"])),row["z"]) for row in owners]
        self.entries.append((index,centers))
        self.total+=len(owners)

    def merge(self, section):
        """Take one section's archive, rendered alone, in page order."""
        for index,centers in section.entries:
            if index in self.pages:
                raise ValueError("A municipal roadside section was written twice.")
            if self.total+len(centers)>AREA_LIMIT:
                raise ValueError("Too many municipal roadside spans. Reduce the mapped area.")
            self.pages.add(index)
            self.entries.append((index,centers))
            self.total+=len(centers)

    def finish(self):
        if not self.entries:
            return
        with (self.directory/"Index.bin").open("wb") as stream:
            stream.write(struct.pack("<4sI",b"RSI1",len(self.entries)))
            for index,centers in sorted(self.entries):
                stream.write(struct.pack("<II",index,len(centers)))
                for point in centers:
                    stream.write(struct.pack("<3f",*point))


def mapped_barrier(key, tags, shape):
    kind=tags.get("barrier")
    concrete_wall = kind=="wall" and tags.get("material")=="concrete" and not tags.get("wall")
    if kind not in ("jersey_barrier", "guard_rail") and not concrete_wall:
        return []
    material_kind,style=("wall","concrete") if concrete_wall else motorway_material(kind,tags)
    width,height={"jersey_barrier":(.60,.88),"guard_rail":(.32,.76),"wall":(.38,.85)}[material_kind]
    width=max(.15,min(1.5,measured_width(tags.get("width")) or width))
    height=max(.35,min(2.0,measured_width(tags.get("height")) or height))
    return [Barrier(f"municipal/{key}/{i}",material_kind,line,(line,),(),width,height,style,True)
            for i,line in enumerate(lines(shape))]

def mapped_rows(ways, nodes, district):
    """Use mapped barrier lines where the authority supplies source geometry."""
    result=[]
    for key, (tags, refs) in sorted(ways.items()):
        concrete_wall = tags.get("barrier")=="wall" and tags.get("material")=="concrete" and not tags.get("wall")
        if (tags.get("barrier") not in ("jersey_barrier","guard_rail") and not concrete_wall
                or len(refs)<2
                or tags.get("layer","0") not in ("","0") or tags.get("location")=="underground"
                or tags.get("bridge") not in (None,"","no")
                or tags.get("tunnel") not in (None,"","no")
                or any(ref not in nodes for ref in refs)):
            continue
        shape=LineString([nodes[ref] for ref in refs])
        if shape.intersects(district):
            result.extend(mapped_barrier(key,tags,shape))
    return result
