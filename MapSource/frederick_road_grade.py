"""Fit the reviewed East All Saints cross-section to USGS 3DEP terrain."""
import math

import numpy as np
from shapely.geometry import Point, Polygon, box

from elevation import source_heights


WAY = "11561123"
SECTION = (-77.409703592, 39.411848098)
SOUTH_EDGE = 16.
SOUTH_WALK = 7.


def ease(weight):
    t = np.clip(weight, 0., 1.)
    return t*t*(3.-2.*t)


def fit(ground, path, origin, scale, play, roads, profiles, polygons, water, transit):
    road = next((r for r in roads if r.key == WAY), None)
    if (road is None or road.kind != "ground" or WAY in profiles or ground.step != 10
            or road.tags.get("surface") != "asphalt" or not 9. <= road.width <= 11.):
        return
    pin = Point(*((np.asarray(SECTION)-origin)*scale))
    station = road.line.project(pin)
    if road.line.distance(pin) > .6 or not 38. < station < road.line.length-28.:
        return
    center = np.asarray(road.line.interpolate(station).coords[0])
    a, b = (np.asarray(road.line.interpolate(station+s).coords[0]) for s in (-2.,2.))
    axis = (b-a)/np.linalg.norm(b-a)
    if axis[0] > -.99:
        return
    normal = np.array((-axis[1],axis[0]))

    def at(s, n):
        return center + np.asarray(s)[...,None]*axis + np.asarray(n)[...,None]*normal

    # The tapered ends are internal to this paved way. The southern margin
    # carries the curb and sidewalk together and meets the existing bank.
    def band(s0, n0, s1, n1):
        return Polygon((at(s0,n0),at(s1,n0),at(s1,n1),at(s0,n1)))

    if not road.footprint.covers(band(-36.,-4.5,26.,3.4)):
        return
    support = band(-36.,-5.3,26.,SOUTH_EDGE).buffer(math.sqrt(2))
    if (support.intersects(water) or support.intersects(transit)
            or any(support.intersects(p.footprint) for p in profiles.values())
            or any(support.intersects(p) for _,tags,p in polygons
                   if tags.get("building") or tags.get("building:part"))):
        return

    # Align the metre grid to the existing triangle diagonals. At its outer
    # boundary the old surface can therefore be represented exactly.
    left, bottom, right, top = support.bounds
    step = ground.step
    left, bottom = math.floor(left/step)*step, math.floor(bottom/step)*step
    right, top = math.ceil(right/step)*step, math.ceil(top/step)*step
    if not play.covers(box(left,bottom,right,top)):
        return

    source = source_heights(path, origin, scale)

    def measured(p):
        return (source(p)-ground.datum)*ground.relief_scale

    # Reject changed source evidence, incomplete coverage or an already
    # gradual pavement. Compare three parallel wheel paths in the inner fit.
    probes = at(np.arange(-13.,13.1,.5)[:,None], np.array((1.5,2.3,3.1)))
    original = ground.heights(probes.reshape(-1,2)).reshape(probes.shape[:2])
    finer = measured(probes)
    if (not np.isfinite(finer).all() or np.max(np.abs(np.diff(finer,axis=0))) > .04
            or np.max(np.abs(np.diff(original,axis=0))) < .065):
        return

    xs,zs = np.meshgrid(np.arange(left,right+1),np.arange(bottom,top+1))
    points = np.stack((xs,zs),axis=-1).astype(float)
    values = ground.heights(points.reshape(-1,2)).reshape(xs.shape)
    s, n = (points-center) @ axis, (points-center) @ normal
    blend = ease((s+36.)/20.) * ease((26.-s)/14.) * ease((n+5.3)/2.) * (n<SOUTH_EDGE)
    active = blend > 0
    s, n = s[active], n[active]
    st = s[:,None] + np.array((-3.,-1.5,0.,1.5,3.))
    # Recover the cross-section from the asphalt, before averaging in the
    # rise beyond the south sidewalk. Keep the measured longitudinal fall.
    center_y = measured(at(st[...,None],np.array((-2.,0.,2.)))).mean(axis=(1,2))
    sides = measured(at(st[...,None],np.array((-3.,3.))))
    crossfall = np.clip((sides[:,:,1]-sides[:,:,0]).mean(axis=1)/6.,-.035,.035)
    # The 0.16 m tie to the north access keeps its driveway grade gradual.
    road_y = center_y + .16 + crossfall*np.clip(n,-5.5,5.5)
    # Carry the walk through the same low cross-section. Rejoin the existing
    # bank behind it with a monotone Hermite section and its outer slope.
    width = SOUTH_EDGE-SOUTH_WALK
    end = ground.heights(at(s,SOUTH_EDGE))
    rise = end-road_y
    edge_slope = (ground.heights(at(s,SOUTH_EDGE+.5))-ground.heights(at(s,SOUTH_EDGE-.5)))*width
    tangent = np.clip(edge_slope,np.minimum(0.,3.*rise),np.maximum(0.,3.*rise))
    t = np.clip((n-SOUTH_WALK)/width,0.,1.)
    target = road_y + ease(t)*rise + t*t*(t-1.)*tangent
    delta = target-values[active]
    if not np.isfinite(delta).all():
        return
    # Ease the deepest cuts back toward the old bank while keeping the
    # smaller changes through the carriageway and north threshold intact.
    limit, taper = 2.5, .6
    start = limit-taper
    excess = np.maximum(0.,np.abs(delta)-start)
    bounded = np.sign(delta)*(np.minimum(np.abs(delta),start)-taper*np.expm1(-excess/taper))
    change = bounded*blend[active]
    values[active] += change
    ground.refine(left,bottom,values)
