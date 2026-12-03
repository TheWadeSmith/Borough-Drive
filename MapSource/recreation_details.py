"""Mapped cover structures and restrained cemetery scenery."""
from math import cos, floor, hypot, sin, tau
from random import Random
from zlib import crc32

from shapely import union_all
from shapely.affinity import affine_transform
from shapely.geometry import MultiPoint, Point, Polygon, box
from shapely.ops import nearest_points
from shapely.strtree import STRtree

from site_replacements import is_untyped_roof_shell


def cover_kind(tags):
    if tags.get("shelter_type") == "gazebo" or tags.get("leisure") == "bandstand" or tags.get("building") == "gazebo":
        return "gazebo"
    if tags.get("shelter_type") in ("picnic_shelter", "pavilion") or (
        tags.get("building") == "pavilion" and tags.get("amenity") == "shelter"):
        return "picnic shelter"
    return None


def at_grade_shelter(tags):
    return (tags.get("indoor") != "yes" and tags.get("location") != "underground"
            and tags.get("level", "0") in ("0", ""))


def without_duplicate_shells(buildings, outlines, active):
    """Treat untyped supplemental roof copies as the mapped open shelter."""
    # Open-use evidence selects the fallback geometry too. A supplemental
    # volume with no independent use cannot become walls around a park path.
    index = STRtree([p for _, tags, p in outlines if cover_kind(tags) and
                     active.covers(p.representative_point()) and
                     at_grade_shelter(tags)])
    result = []
    for row in buildings:
        key, tags, shell = row
        duplicate = False
        if is_untyped_roof_shell(key, tags):
            for i in index.query(shell, predicate="intersects"):
                roof = index.geometries[i]
                area = roof.intersection(shell).area
                if (area >= .60 * shell.area and area >= .75 * roof.area
                        and roof.covers(shell.centroid) and shell.covers(roof.centroid)):
                    duplicate = True
                    break
        if not duplicate:
            result.append(row)
    return result


def shelter_ring(kind, width, depth):
    if kind == "gazebo":
        return [(width * .5 * cos(tau * (i + .5) / 8),
                 depth * .5 * sin(tau * (i + .5) / 8)) for i in range(8)]
    return [(x * width * .5, z * depth * .5) for x, z in ((-1, -1),(1, -1),(1, 1),(-1, 1))]


def shelter_overhead_clear(roof, area, street, solids):
    return (area.covers(roof) and roof.intersection(street).area < .01
            and not any(roof.intersection(solids.geometries[i]).area >= .01
                        for i in solids.query(roof, predicate="intersects")))


def shelter_foot(point, width, heading):
    x, z = point
    nx, nz = heading
    half = width/2 + .04
    return affine_transform(box(-half,-half,half,half),(nz,nx,-nx,nz,x,z))


def fallback_shelter_supports(roof, hints, width, heading, protected):
    """Keep a mapped roof open, moving only supports that conflict with a path."""
    radius = (width/2 + .05)*2**.5
    available = roof.buffer(-radius).difference(protected.buffer(radius))
    if available.is_empty:
        return ()
    supports = []
    for hint in hints:
        point = Point(hint)
        if not available.covers(point):
            point = nearest_points(point,available)[1]
        foot = shelter_foot(point.coords[0],width,heading)
        if (point.distance(Point(hint)) > 1.25 or not roof.covers(foot)
                or protected.intersects(foot)
                or any(point.distance(Point(other)) < .65 for other in supports)):
            return ()
        supports.append(point.coords[0])
    if MultiPoint(supports).convex_hull.area < roof.area*.25:
        return ()
    return supports


def grave_markers(key, site, lawn, paths, hard, obstacles, tags, nodes, solid, group, face,*,catalog=None,assets=None):
    """Fit discrete rows to vegetated plots inside a mapped cemetery boundary."""
    if lawn.is_empty:
        return 0, 0
    boundary = site.buffer(-2.5)
    reserved = [paths.buffer(1.6), *obstacles]
    if hard is not None:
        reserved.append(hard.buffer(.65))
    available = lawn.intersection(boundary).difference(union_all(reserved))
    if available.area < 12:
        return 0, 0
    corners = tuple(site.minimum_rotated_rectangle.exterior.coords)
    a, b = max(zip(corners, corners[1:]), key=lambda edge: hypot(edge[1][0]-edge[0][0], edge[1][1]-edge[0][1]))
    if b < a:
        a, b = b, a
    dx, dz = b[0]-a[0], b[1]-a[1]
    length = hypot(dx, dz)
    dx, dz = dx/length, dz/length
    center = site.centroid

    def world(u, v):
        return center.x+dx*u-dz*v, center.y+dz*u+dx*v

    def local(x, z):
        x, z = x-center.x, z-center.y
        return x*dx+z*dz, -x*dz+z*dx

    def foot(u, v, w, d):
        return Polygon([world(u+x*w/2, v+z*d/2) for x, z in ((-1,-1),(1,-1),(1,1),(-1,1))])

    from east_coast_park_assets import Fixture, emit_donor
    markers = []

    def emit(u, v, seed,allow_reviewed=True):
        random = Random(seed)
        w, d = random.uniform(.52,.78), random.uniform(.20,.32)
        base = foot(u,v,w+.16,d+.17)
        if not available.covers(base) or any(p.distance(base) < 1.7 for p in markers):
            return False
        c = random.choice(((153,151,143),(170,165,149),(119,122,123)))
        top = random.uniform(.61,.98)
        solid("Cemetery marker bases",base,.105,.25,c,collision=True)
        if allow_reviewed and seed%7==0 and w>=.617:
            marker=Fixture(world(u,v),(dx,dz),"Cemetery marker bodies",solid,group,face)
            donor=emit_donor(marker,catalog,"arched-headstone",.145,
                             match=(-w/2,w/2,top+.11,-d/2,d/2))
            if donor:
                obstacles.append(foot(u,v,w,d))
                markers.append(base)
                if assets is not None:
                    assets.add(donor)
                return True
        solid("Cemetery marker bodies",foot(u,v,w,d),.24,top-.15,c,collision=True)
        # Offset shoulders leave a softly arched silhouette above the stone body.
        outline = ((-.50,top-.16),(-.50,top-.13),(-.29,top-.045),(0,top),
                   (.29,top-.045),(.50,top-.13),(.50,top-.16))
        def section(side):
            return [(x,y,z) for fraction,y in outline
                    for x,z in [world(u+fraction*w,v+side*d/2)]]
        front, back = section(-1), section(1)
        span = [i for j in range(1,len(front)-1) for i in (0,j,j+1)]
        g = group("Cemetery marker carved tops",world(u,v),False)
        def side(vertices, order):
            face(g,vertices,[(x,z) for x,_,z in vertices],c,0,order)
        reverse = [i for j in range(1,len(front)-1) for i in (0,j+1,j)]
        side(front,span)
        side(back,reverse)
        for i in range(len(front)-1):
            side([front[i],back[i],back[i+1],front[i+1]],[0,1,2,0,2,3])
        markers.append(base)
        return True

    observed = 0
    for node, t in sorted(tags.items()):
        if t.get("cemetery") != "grave" and t.get("historic") not in ("grave","tomb"):
            continue
        if node not in nodes or not site.covers(Point(nodes[node])):
            continue
        eligible=t.get("cemetery")=="grave" and not (t.get("name") or t.get("inscription") or t.get("religion"))
        observed += emit(*local(*nodes[node]),crc32(node.encode()),eligible)

    # Use a bounded sample of plots, with aisles and empty pockets between rows.
    left,bottom,right,top = available.bounds
    limits = [local(x,z) for x,z in box(left,bottom,right,top).exterior.coords]
    nearby = []
    for row in range(floor(min(v for _,v in limits)/4.8), floor(max(v for _,v in limits)/4.8)+1):
        for column in range(floor(min(u for u,_ in limits)/3.0), floor(max(u for u,_ in limits)/3.0)+1):
            seed = crc32(f"{key}/{row}/{column}".encode())
            u, v = column*3.0, row*4.8
            if seed%11 >= 4 and available.covers(Point(world(u,v))):
                nearby.append((seed,u,v))
    inferred = 0
    for seed,u,v in sorted(nearby)[:144]:
        inferred += emit(u,v,seed)
    return observed,inferred
