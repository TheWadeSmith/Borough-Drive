"""Street-level assemblies for ordinary buildings. All dimensions are in metres."""
import opening_clearance as clearance
import math
from shapely.geometry import LineString, Point
from shapely.strtree import STRtree

MASONRY = (179,174,158)
METAL = (67,76,76)
GLASS = (53,75,82)


def convenience_entrance(poly, paths, public_doors):
    from shapely.geometry.polygon import orient
    ring=list(orient(poly,1).exterior.coords)
    candidates=[]
    for a,b in zip(ring,ring[1:]):
        line=LineString([a,b])
        if line.length<2.05:continue
        middle=line.interpolate(.5,normalized=True)
        for door in public_doors:
            if line.distance(door)<.35:
                return (a,b),max(.86,min(line.length-.86,line.project(door))),"mapped entrance"
        if paths.is_empty:continue
        dx,dz=(b[0]-a[0])/line.length,(b[1]-a[1])/line.length
        probe=Point(middle.x+dz*.85,middle.y-dx*.85)
        candidates.append((probe.distance(paths),-line.length,(a,b)))
    if not candidates:return None,None,""
    _,length,edge=min(candidates)
    return edge,-length*.5,"nearest pedestrian approach (inferred)"


def program(tags, use, retail):
    if retail: return "shop"
    if use in ("warehouse","industrial","factory","distribution_centre"): return "warehouse"
    if use in ("terrace","row_house","townhouse"): return "terrace"
    if use in ("apartments","office","offices") or tags.get("office"): return "lobby"
    if use in ("church","chapel","cathedral","civic","townhall","public","government") or tags.get("amenity") in ("townhall","library","courthouse","place_of_worship"): return "civic"
    return ""


def terrace_entries(edges, entrances, use):
    if any(entrances.values()): return []
    fronts = [edge for edge,(street,party) in edges.items() if street and not party and math.dist(*edge)>3]
    if not fronts: return []
    edge = max(fronts,key=lambda e:math.dist(*e))
    length = math.dist(*edge)
    units = min(32,max(1,round(length/5.6))) if use=="terrace" else 1
    doors = [(i+.28)*length/units for i in range(units)]
    entrances[edge] = doors
    return doors


class LandUse:
    def __init__(self,polygons):
        selected=[(t["landuse"],p) for _,t,p in polygons if t.get("landuse") in ("residential","industrial","commercial","retail")]
        self.kinds=[k for k,_ in selected]
        self.index=STRtree([p for _,p in selected])
    def occupancy(self,p,t,parts,solids,country):
        if t.get("amenity")=="place_of_worship":return "civic","mapped place of worship"
        if t.get("amenity") in ("fire_station","police","library","townhall"):return "civic","mapped public service"
        if t.get("office"):return "office","mapped office"
        land=self.index.query(p.representative_point(),predicate="within")
        uses={self.kinds[i] for i in land}
        if len(uses)!=1:return "yes",""
        zone=uses.pop()
        if zone=="industrial" and p.area>=290:return "warehouse","industrial parcel and floorplate (inferred)"
        if zone!="residential" or parts or not 35<=p.area<=430:return "yes",""
        boundary=p.boundary
        shared=sum(1 for idx in solids.query(p,predicate="dwithin",distance=.16) if not solids.geometries[idx].equals(p) and boundary.intersection(solids.geometries[idx].boundary.buffer(.13)).length>3.6)
        if shared and country in ("US","GB","NL","CA","AU","NZ","IE"):return "terrace","attached residential footprint (inferred)"
        if p.area<=265:return "house","residential parcel and floorplate (inferred)"
        return "yes",""


class LoadingAccess:
    def __init__(self, roads):
        self.yards = STRtree([line for _,tags,line,_,_ in roads if tags.get("highway")=="service"])
    def wall(self, edges, solids):
        options=[]
        for edge,(_,party) in edges.items():
            if party or math.dist(*edge)<5: continue
            line=LineString(edge)
            mid=line.interpolate(.5,normalized=True)
            (x,z),(ex,ez)=edge
            nx,nz=(ez-z)/line.length,(x-ex)/line.length
            out=Point(mid.x+nx*.45,mid.y+nz*.45)
            for i in self.yards.query(mid,predicate="dwithin",distance=33):
                yard=self.yards.geometries[i]
                target=yard.interpolate(yard.project(mid))
                distance=target.distance(mid)
                if (target.x-mid.x)*nx+(target.y-mid.y)*nz<max(2,distance*.44):continue
                if len(solids.query(LineString([out,target]),predicate="intersects")):continue
                options.append((distance,edge))
        return min(options)[1] if options else None


def assembly(edge,height,kind,entrances,color,face,group,balconies=False,wall_mode=0,awnings=()):
    (x,z),(ex,ez)=edge
    span=math.dist(*edge)
    if span<3 or height<2.8: return 0
    dx,dz=(ex-x)/span,(ez-z)/span
    mesh=group("Architectural relief",((x+ex)*.5,(z+ez)*.5),False)
    def block(l,r,b,t,back,front,tint,material=0):
        if l>=r or b>=t:return
        def quad(points):
            face(mesh,[(x+dx*u+dz*d,h,z+dz*u-dx*d) for u,h,d in points],
                 [(u if u!=l or d==front else u+back-front,h) for u,h,d in points],
                 tint,material,[0,1,2,0,2,3])
        quad([(l,b,front),(l,t,front),(r,t,front),(r,b,front)])
        quad([(l,t,front),(l,t,back),(r,t,back),(r,t,front)])
        quad([(l,b,back),(l,t,back),(l,t,front),(l,b,front)])
        quad([(r,b,front),(r,t,front),(r,t,back),(r,b,back)])
        quad([(l,b,back),(l,b,front),(r,b,front),(r,b,back)])

    if kind=="warehouse":
        n=min(7,max(1,int(span/6)))
        top=min(4.45,height-.42)
        for j in range(n):
            u=(j+.5)*span/n
            half=min(1.95,span/n*.39)
            block(u-half,u+half,.24,top,.01,.05,(144,151,146))
            for i in range(1,int(top/.32)):
                y=.24+i*.32
                block(u-half,u+half,y,y+.038,.05,.074,(103,112,112))
            for lip in (u-half-.13,u+half):
                block(lip,lip+.13,.21,top+.15,0,.22,METAL)
            block(u-half-.17,u+half+.17,top,top+.19,.01,.30,METAL)
        return n
    u=entrances[0] if entrances else span*.5
    if not entrances and kind in ("civic","lobby"):
        u=clearance.fit_entry(edge,u,(2.45 if kind=="civic" else 3.05) if height>=3.2 else 1.70)
        if u is None:return 0
    half=min(2.05,span*.24,u-.05,span-u-.05)
    if half<.65:return 0
    if kind in ("civic","lobby") and height>=3.2:
        civic=kind=="civic"
        cap=min(height-.18,3.68)
        if half<.8:return 0
        # The shell already sets the ground floor back .36 m on exposed fronts.
        # Close the masonry bays and run reveals back to the inset door plane.
        u=min(span-1.35,max(1.35,u))
        portal=min(2.35 if civic else 2.95,u-.08,span-u-.08)
        glass_half=min(1.0 if civic else 1.45,portal*.68)
        h=min(cap-.35,2.88)
        sill=(142,137,125) if civic else (116,123,123)
        trim=(200,190,165) if civic else (126,139,141)
        clearance.reserve(edge,"civic entrance" if civic else "lobby entrance",u-portal-.10,u+portal+.10,.12,cap+.24)
        if balconies and height>7:
            for floor in range(2,min(9,int((height-1)/3.15))):
                y=floor*3.15+.2
                clearance.reserve(edge,"balcony deck",u-portal,u+portal,y,y+.18)
        for l,r in ((0,u-portal),(u+portal,span)):
            if r-l<.1:continue
            block(l,r,.12,cap,-.33,.015,color,wall_mode)
            block(l,r,.15,.48,.015,.12,sill)
            count=max(1,round((r-l)/(3.65 if civic else 4.7)))
            for j in range(count):
                cx=l+(j+.5)*(r-l)/count
                wide=min((r-l)/count*.32,1.10 if civic else 1.52)
                if wide<.38:continue
                bottom=.98 if civic else .63
                if not clearance.window(edge,cx-wide-.085,cx+wide+.085,bottom-.12,h+.12):
                    fit=clearance.free_span(edge,cx-wide-.085,cx+wide+.085,bottom-.12,h+.12,minimum_width=.93)
                    if not fit:continue
                    cx=(fit[0]+fit[1])*.5
                    wide=(fit[1]-fit[0])*.5-.085
                block(cx-wide,cx+wide,bottom,h,.015,.065,GLASS,23)
                block(cx-.034,cx+.034,bottom,h,.07,.12,trim)
                block(cx-wide-.085,cx+wide+.085,bottom-.12,bottom,.016,.23,sill)
                block(cx-wide-.085,cx+wide+.085,h,h+.12,.02,.18,trim)
        block(u-portal,u-glass_half,.15,h,-.32,.21,trim if civic else METAL,wall_mode if civic else 0)
        block(u+glass_half,u+portal,.15,h,-.32,.21,trim if civic else METAL,wall_mode if civic else 0)
        block(u-glass_half,u+glass_half,.19,h,-.30,-.22,GLASS,23)
        for side in (-1,1):
            grip=u+side*.13
            block(grip-.024,grip+.024,.92,1.45,-.22,-.17,trim)
        block(u-.034,u+.034,.19,h,-.22,-.16,METAL)
        block(u-glass_half,u+glass_half,h-.46,h-.39,-.22,-.15,METAL)
        block(u-portal,u+portal,h,cap,-.27,.23,color,wall_mode)
        projection=.98 if civic else 1.23
        block(u-portal-.10,u+portal+.10,h+.08,h+.29,.05,projection,sill if civic else METAL)
        if civic:
            for pos in (u-portal+.16,u+portal-.16):
                block(pos-.18,pos+.18,.24,h+.08,.18,.70,trim)
                block(pos-.25,pos+.25,.12,.47,.17,.77,sill)
                block(pos-.24,pos+.24,h-.17,h+.08,.17,.76,trim)
            block(u-portal,u+portal,.12,.25,0,.82,sill)
            block(u-portal+.05,u+portal-.05,.25,.37,0,.54,trim)
            block(.01,span-.01,cap-.14,cap+.02,.015,.22,trim)
            block(.02,span-.02,height-.38,height-.18,0,.32,trim)
            block(.02,span-.02,height-.18,height+.06,0,.20,sill)
        else:
            for u2 in (u-portal+.10,u+portal-.10):
                block(u2-.11,u2+.11,.19,cap+.12,0,.28,METAL)
            block(u-portal,u+portal,cap,min(height,cap+.24),0,.31,trim)
        if balconies and height>7:
            for floor in range(2,min(9,int((height-1)/3.15))):
                y=floor*3.15+.2
                block(u-portal,u+portal,y,y+.16,0,.85,MASONRY)
                block(u-portal,u+portal,y+.16,y+1.10,.77,.85,METAL)
        return 1
    if kind=="personnel":
        u=entrances[0] if entrances else min(span*.26,3.5)
        block(u-.56,u+.56,.14,2.38,0,.09,METAL)
        block(u-.43,u+.43,.18,2.28,.09,.12,(124,137,131))
        block(u-.24,u+.24,1.45,2.10,.12,.13,GLASS,23)
        block(u-.69,u+.69,2.38,2.49,0,.40,METAL)
    elif kind=="shop":
        h=min(height-.16,3.42)
        block(.05,span-.05,h,h+.14,.01,.42,METAL)
        for center in awnings:
            width=min(2.1,center-.10,span-center-.10)
            if width<.8 or h<2.72:continue
            lo=h-.57
            def vertex(v,y,d):return (x+dx*v+dz*d,y,z+dz*v-dx*d)
            l,r=center-width,center+width
            fabric=tuple(round(v*.58) for v in color)
            coords=[vertex(l,lo,1.02),vertex(l,h-.18,.02),vertex(r,h-.18,.02),vertex(r,lo,1.02)]
            import awning_space
            with awning_space.fabric():
                face(mesh,coords,[(0,0),(0,1),(1,1),(1,0)],fabric,0,[0,1,2,0,2,3,2,1,0,3,2,0])
                block(l,r,lo-.12,lo,.94,1.02,fabric)
        if height>6:
            # A projecting head terminates the display floor on both active streets.
            block(.05,span-.05,h+.15,h+.32,.01,.23,color)
            block(.05,span-.05,height-.22,height-.10,.01,.24,color)
    elif kind in ("civic","lobby"):
        h=min(3.35,height-.4)
        width=min(half,1.05)
        block(u-width,u+width,.22,h-.15,-.22,.06,GLASS,23)
        block(u-.034,u+.034,.22,h-.15,.06,.10,METAL)
        for j in (u-half,u+half-.17):
            block(j,j+.17,.18,h,0,.34,MASONRY if kind=="civic" else METAL)
        block(u-half-.04,u+half+.04,h,h+.22,0,.74 if kind=="civic" else .58,color)
        if kind=="civic":
            block(u-half,u+half,.18,.31,0,.48,MASONRY)
            block(u-half+.08,u+half-.08,.31,.42,0,.30,MASONRY)
            block(.03,span-.03,height-.26,height-.12,0,.30,color)
        elif height>=8:
            block(u-half,u-half+.22,h+.22,min(height-.2,h+3.15),0,.23,color)
            block(u+half-.22,u+half,h+.22,min(height-.2,h+3.15),0,.23,color)
            block(u-half,u+half,min(height-.2,h+3.15)-.15,min(height-.2,h+3.15),0,.28,color)
        if balconies and height>7:
            for floor in range(1,min(9,int((height-1)/3.15))):
                y=floor*3.15+.2
                block(u-half,u+half,y,y+.16,0,.85,MASONRY)
                block(u-half,u+half,y+.16,y+1.10,.77,.85,METAL)
    return 1
