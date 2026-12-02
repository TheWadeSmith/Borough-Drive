"""Build a shared water mesh plan before the detailed district and municipal pages clip it."""
import gzip
import json
import math

import mapbox_earcut
import numpy as np
import shapely
from shapely.geometry import Point, Polygon, box

from water_surfaces import Reach, Surface, polygons


class MunicipalWater:
    def __init__(self, surfaces, core, step, terrain, covers=()):
        self.surfaces = surfaces
        self.core = core
        self.step = step
        self.terrain = terrain
        self.water = shapely.union_all([surface.footprint for surface in surfaces])
        self.covers = tuple((geometry, height) for geometry, height in covers if geometry.intersects(self.water))
        self.cover_index = shapely.STRtree([geometry for geometry, _ in self.covers])
        self.entries = []
        for surface in surfaces:
            self.entries.extend((patch, surface, False) for patch in surface.patches(surface.footprint))
            for band in surface.bed_bands():
                for patch in surface.patches(band):
                    self.entries.extend((piece, surface, True) for piece in self.bed_patches(patch))
        self.index = shapely.STRtree([patch for patch, _, _ in self.entries])

    def bed_patches(self, patch):
        pieces=[patch]
        for index in sorted(self.cover_index.query(patch,predicate="intersects")):
            cover=self.covers[index][0]
            divided=[]
            for piece in pieces:
                if cover.covers(piece) or cover.disjoint(piece):
                    divided.append(piece)
                else:
                    divided.extend(polygons(piece.intersection(cover)))
                    divided.extend(polygons(piece.difference(cover)))
            pieces=divided
        return pieces

    def bed_height(self, surface):
        height=surface.bed_height(self.terrain)
        if not self.covers:
            return height

        def supported(x,z):
            base=height(x,z)
            for index in self.cover_index.query(Point(x,z),predicate="dwithin",distance=.00001):
                floor=self.covers[index][1](x,z)
                base=max(base,min(floor,surface.height(x,z)-.12))
            return base

        return supported

    def cover_conflicts(self):
        # Report incompatible estimated water and tunnel levels for integration QA.
        count=0
        for area, floor in self.covers:
            overlap=area.intersection(self.water)
            for surface in self.surfaces:
                portion=overlap.intersection(surface.footprint)
                if portion.area<=.002:
                    continue
                samples=shapely.get_coordinates(portion.segmentize(2.))
                if any(floor(x,z)+.12>surface.height(x,z) for x,z in samples):
                    count+=1
        return count

    def write(self, path, regional, source, road_plan=None):
        def encoded(geometry):
            return shapely.to_wkb(geometry, hex=True)

        rows = []
        for surface in self.surfaces:
            if isinstance(surface.level, Reach):
                level = [surface.level.axis, surface.level.stations, surface.level.heights]
            else:
                level = surface.level
            rows.append([encoded(surface.footprint), encoded(surface.wet_component),
                         encoded(surface.shore), level, surface.sea])
        with gzip.open(path, "wt", encoding="utf-8", compresslevel=1) as stream:
            plan=dict(water=rows,terrain=regional,terrainSource=source)
            if road_plan is not None:
                plan["roads"]=road_plan
            json.dump(plan,stream,separators=(",",":"))

    @classmethod
    def read(cls, payload, core, terrain, covers=()):
        def decode(encoded):
            return shapely.from_wkb(bytes.fromhex(encoded))

        surfaces = [
            Surface(decode(footprint), Reach(*level) if isinstance(level, list) else level,
                    sea, decode(wet_component), decode(shore))
            for footprint, wet_component, shore, level, sea in payload["water"]
        ]
        return cls(surfaces,core,payload["terrain"]["step"],terrain,covers)

    def cells(self, bounds):
        left, bottom, right, top = bounds
        step = self.step
        for ix in range(math.floor(left / step), math.ceil(right / step)):
            for iz in range(math.floor(bottom / step), math.ceil(top / step)):
                x, z = ix * step, iz * step
                cell = box(x, z, x + step, z + step)
                # Both renderers use smaller cells for every grid cell touching
                # the detailed core, whichever side of the seam they render.
                if cell.intersects(self.core) and step > 10:
                    for dx in range(0, step, 10):
                        for dz in range(0, step, 10):
                            yield box(x + dx, z + dz, x + dx + 10, z + dz + 10)
                else:
                    yield cell

    def clipped_meshes(self, mask):
        shapely.prepare(mask)
        for index in self.index.query(mask, predicate="intersects"):
            patch, surface, bed = self.entries[index]
            target = patch.intersection(mask)
            if target.area < .002:
                continue
            height = self.bed_height(surface) if bed else surface.height
            for cell in self.cells(target.bounds):
                if not cell.intersects(target):
                    continue
                # Derive the same triangles from an uncut world cell on both
                # sides. Any clip vertex inherits the original triangle plane.
                for piece in polygons(patch.intersection(cell)):
                    if piece.area < .002:
                        continue
                    yield from self._clip_piece(piece, mask, height, bed, surface.sea)

    @staticmethod
    def _triangulate(piece):
        rings = [np.asarray(ring.coords[:-1]) for ring in (piece.exterior, *piece.interiors)]
        xy = np.concatenate(rings)
        ends = np.cumsum([len(ring) for ring in rings], dtype=np.uint32)
        indices = mapbox_earcut.triangulate_float64(xy, ends).reshape(-1, 3)[:, ::-1]
        return xy, indices

    @classmethod
    def _clip_piece(cls, piece, mask, height, bed, sea):
        xy, indices = cls._triangulate(piece)
        elevations = np.asarray([height(x, z) for x, z in xy])
        if mask.covers(piece):
            if len(indices):
                yield bed, sea, np.column_stack((xy[:, 0], elevations, xy[:, 1])), indices.ravel()
            return
        for index in indices:
            vertices = xy[index]
            triangle = Polygon(vertices)
            if triangle.area < 1e-8:
                continue
            for clipped in polygons(triangle.intersection(mask)):
                if clipped.area < 1e-8:
                    continue
                dz = vertices[1:] - vertices[0]
                slope = np.linalg.solve(dz, elevations[index[1:]] - elevations[index[0]])
                clipped_xy, faces = cls._triangulate(clipped)
                values = elevations[index[0]] + (clipped_xy - vertices[0]) @ slope
                xyz = np.column_stack((clipped_xy[:, 0], values, clipped_xy[:, 1]))
                yield bed, sea, xyz, faces.ravel()
