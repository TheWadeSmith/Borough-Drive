using System;
using System.IO;
using System.Collections.Generic;
using UnityEngine;

// Shared by baked object batches and fitted curb prefabs. Runs before controls are enabled.
public sealed partial class StreetFurnitureClearance
{
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DistrictFurniture,StreetFurnitureClearance> active=new System.Runtime.CompilerServices.ConditionalWeakTable<DistrictFurniture,StreetFurnitureClearance>();
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<StreetFixtures,StreetFurnitureClearance> fixtureGuards=new System.Runtime.CompilerServices.ConditionalWeakTable<StreetFixtures,StreetFurnitureClearance>();
    readonly HashSet<int> withheld=new HashSet<int>();
    readonly Dictionary<Vector2Int,List<Triangle>> grid=new Dictionary<Vector2Int,List<Triangle>>();
    GameObject geometry;
    long indexedCells;
    static readonly HashSet<string> fittings=new HashSet<string>{
        "telephone booth","telephone kiosk","mailbox","bench","litter bin","recycling bin","news box",
        "notice column","planter","street cabinet","fire hydrant","drinking fountain","bicycle rack",
        "bus stop","newsstand","ticket kiosk","flagpole","picnic table","trail sign","shelter","picnic shelter"};
    static readonly HashSet<string> labelled=new HashSet<string>{"telephone booth","telephone kiosk","ticket kiosk","bus stop"};
    DistrictGround ground;
    CrossingApproaches.Crossing[] crossings;
    bool addingPedestrian;
    struct Triangle { public Vector2 a,b,c; public bool pedestrian; }
    static float Cross(Vector2 a,Vector2 b){return a.x*b.y-a.y*b.x;}
    static Vector2 XY(Vector3 p){return new Vector2(p.x,p.z);}
    static int Cell(float x){return Mathf.FloorToInt(x/24f);}
    static Rect BoundsOf(List<Vector2> points){
        var min=points[0];var max=min;
        foreach(var p in points){min=Vector2.Min(min,p);max=Vector2.Max(max,p);}
        return Rect.MinMaxRect(min.x,min.y,max.x,max.y);
    }
    void Add(Vector2 a,Vector2 b,Vector2 c){
        if(Mathf.Abs(Cross(b-a,c-a))<.00001f)return;
        var t=new Triangle{a=a,b=b,c=c,pedestrian=addingPedestrian};
        var lo=Vector2.Min(a,Vector2.Min(b,c));var hi=Vector2.Max(a,Vector2.Max(b,c));
        if(!(lo.x>=-50000&&lo.y>=-50000&&hi.x<=50000&&hi.y<=50000))
            throw new InvalidDataException("Invalid furniture clearance coordinates");
        indexedCells+=(long)(Cell(hi.x)-Cell(lo.x)+1)*(Cell(hi.y)-Cell(lo.y)+1);
        if(indexedCells>2000000)throw new InvalidDataException("Furniture clearance index exceeds its size limit");
        for(int x=Cell(lo.x);x<=Cell(hi.x);x++)for(int z=Cell(lo.y);z<=Cell(hi.y);z++){
            var cell=new Vector2Int(x,z);
            if(!grid.TryGetValue(cell,out var list))grid[cell]=list=new List<Triangle>();
            list.Add(t);
        }
    }
    void Quad(Vector2 a,Vector2 b,Vector2 c,Vector2 d){Add(a,b,c);Add(c,d,a);}
    void Corridor(Vector2 a,Vector2 b,float halfWidth){
        if((b-a).sqrMagnitude<.0001f)return;
        var tangent=(b-a).normalized;var side=new Vector2(-tangent.y,tangent.x)*halfWidth;
        Quad(a-side,a+side,b+side,b-side);
        foreach(var p in new[]{a,b})for(int i=0;i<12;i++){
            float u=i*Mathf.PI/6,v=(i+1)*Mathf.PI/6;
            Add(p,p+new Vector2(Mathf.Cos(u),Mathf.Sin(u))*halfWidth,p+new Vector2(Mathf.Cos(v),Mathf.Sin(v))*halfWidth);
        }
    }
    void Legacy(DistrictData m){
        // Generated packs without polygon data carry a conservative road raster.
        // Extend its cell interiors to the edge allowance used at bake time.
        byte[] bits=null;
        if(m.roadCols>0&&m.roadCols<=1536&&m.roadRows>0&&m.roadRows<=1536&&!string.IsNullOrEmpty(m.roadCells)){
            try{bits=Convert.FromBase64String(m.roadCells);}catch(FormatException){bits=null;}
        }
        if(bits!=null&&bits.Length==(m.roadCols*m.roadRows+7)/8){
            float dx=2*m.halfX/m.roadCols,dz=2*m.halfZ/m.roadRows;
            float pad=.5f*Mathf.Sqrt(dx*dx+dz*dz);
            for(int z=0;z<m.roadRows;z++){
                int start=-1;
                for(int x=0;x<=m.roadCols;x++){
                    int i=z*m.roadCols+x;
                    bool active=x<m.roadCols&&(bits[i/8]&(1<<(i%8)))!=0;
                    if(active&&start<0)start=x;
                    if(active||start<0)continue;
                    float l=start*dx-m.halfX-pad,r=x*dx-m.halfX+pad,s=z*dz-m.halfZ-pad,n=s+dz+2*pad;
                    Quad(new Vector2(l,s),new Vector2(r,s),new Vector2(r,n),new Vector2(l,n));start=-1;
                }
            }
        }else foreach(var road in m.roads){
            float w=road.widthMetres>0?road.widthMetres:6f;
            for(int i=1;i<road.points.Length;i++)Corridor(road.points[i-1],road.points[i],w*.5f);
        }
        foreach(var f in geometry.GetComponentsInChildren<MeshFilter>()){
            if(!(f.name.StartsWith("Parking curb cuts")||f.name.StartsWith("Forecourt curb cuts")||f.name.StartsWith("Fuel forecourt paving")||f.name.StartsWith("Parking circulation")))continue;
            if(!f.sharedMesh||!f.sharedMesh.isReadable)continue;
            var v=f.sharedMesh.vertices;var t=f.sharedMesh.triangles;
            for(int i=0;i<t.Length;i+=3)Add(XY(f.transform.TransformPoint(v[t[i]])),XY(f.transform.TransformPoint(v[t[i+1]])),XY(f.transform.TransformPoint(v[t[i+2]])));
        }
    }
    static List<Vector2> Hull(List<Vector2> points){
        points.Sort((a,b)=>{int c=a.x.CompareTo(b.x);return c==0?a.y.CompareTo(b.y):c;});
        var h=new List<Vector2>();
        for(int pass=0;pass<2;pass++){
            int first=h.Count;
            for(int i=0;i<points.Count;i++){
                var p=points[pass==0?i:points.Count-1-i];
                if(h.Count>first&&h[h.Count-1]==p)continue;
                while(h.Count>=first+2&&Cross(h[h.Count-1]-h[h.Count-2],p-h[h.Count-1])<=0)h.RemoveAt(h.Count-1);
                h.Add(p);
            }
            if(h.Count>first)h.RemoveAt(h.Count-1);
        }
        return h;
    }
    static bool Apart(Vector2 edge,Triangle t,List<Vector2> hull){
        var n=new Vector2(-edge.y,edge.x);
        float a=Vector2.Dot(n,t.a),b=Vector2.Dot(n,t.b),c=Vector2.Dot(n,t.c);
        float low=Mathf.Min(a,Mathf.Min(b,c)),high=Mathf.Max(a,Mathf.Max(b,c));
        float l=float.PositiveInfinity,h=float.NegativeInfinity;
        foreach(var p in hull){float v=Vector2.Dot(n,p);l=Mathf.Min(l,v);h=Mathf.Max(h,v);}
        return h<low||l>high;
    }
    bool Intersects(List<Vector2> hull,bool trafficOnly=false){
        if(hull.Count<3)return false;
        var box=BoundsOf(hull);
        for(int x=Cell(box.xMin);x<=Cell(box.xMax);x++)for(int z=Cell(box.yMin);z<=Cell(box.yMax);z++){
            if(!grid.TryGetValue(new Vector2Int(x,z),out var list))continue;
            foreach(var t in list){
                if(trafficOnly&&t.pedestrian)continue;
                if(Apart(t.b-t.a,t,hull)||Apart(t.c-t.b,t,hull)||Apart(t.a-t.c,t,hull))continue;
                bool apart=false;
                for(int j=0;j<hull.Count&&!apart;j++)apart=Apart(hull[(j+1)%hull.Count]-hull[j],t,hull);
                if(!apart)return true;
            }
        }
        return false;
    }
    void ReadTriangles(byte[] bytes){
        if(bytes.Length%24!=0)throw new InvalidDataException("Incomplete furniture clearance triangle");
        using(var read=new BinaryReader(new MemoryStream(bytes)))while(read.BaseStream.Position<bytes.Length)
            Add(new Vector2(read.ReadSingle(),read.ReadSingle()),new Vector2(read.ReadSingle(),read.ReadSingle()),new Vector2(read.ReadSingle(),read.ReadSingle()));
    }
    public static void Prepare(DistrictFurniture f,DistrictSession session,GameObject geo,string packed){
        var guard=new StreetFurnitureClearance();active.Remove(f);active.Add(f,guard);guard.geometry=geo;
        fixtureGuards.Add(session.Fixtures,guard);
        var m=f.Map;guard.ground=m.ground;guard.crossings=m.curbCrossings;
        // Older saves supply a combined mask. Treat that mask conservatively.
        if(!string.IsNullOrEmpty(packed)&&packed.StartsWith("v2:",StringComparison.Ordinal)){
            var layers=packed.Split(':');
            if(layers.Length!=3)throw new InvalidDataException("Invalid furniture clearance layers");
            guard.ReadTriangles(Convert.FromBase64String(layers[1]));
            guard.addingPedestrian=true;
            guard.ReadTriangles(Convert.FromBase64String(layers[2]));
        }else{
            byte[] bytes=null;
            if(!string.IsNullOrEmpty(packed)){
                try{bytes=Convert.FromBase64String(packed);}catch(FormatException){bytes=null;}
            }else if(session.MapId<=1){
                string path=Path.Combine(Application.streamingAssetsPath,"StreetClearance",session.MapId==1?"frederick.bytes":"manhattan.bytes");
                if(File.Exists(path))bytes=File.ReadAllBytes(path);
            }
            if(bytes!=null&&bytes.Length>0&&bytes.Length%24==0)guard.ReadTriangles(bytes);
            else guard.Legacy(m);
            guard.addingPedestrian=true;
        }
        if(m.curbCrossings!=null)foreach(var c in m.curbCrossings){
            if(c==null||!float.IsFinite(c.x+c.z+c.dx+c.dz+c.reach))continue;
            var p=new Vector2(c.x,c.z);var side=new Vector2(c.dx,c.dz).normalized*Mathf.Clamp(c.reach,2,22);
            guard.Corridor(p-side,p+side,1.3f);
        }
        // Frontage planting is built before furniture. Each tub owns its plant,
        // solid collider and avoidance obstacle under the same transform.
        var planting=f.GetComponent<FrontagePlanting>();
        if(planting)for(int i=planting.transform.childCount-1;i>=0;i--){
            var child=planting.transform.GetChild(i);
            if(child.name=="Street planter")Fits(f,child.gameObject,false);
        }
        var tiles=geo.GetComponentsInChildren<FurnitureTile>();
        var points=new Dictionary<int,List<Vector2>>();
        foreach(var tile in tiles){
            bool sign=tile.name.StartsWith("CivicSigns");
            tile.Index();var mesh=tile.GetComponent<MeshFilter>().sharedMesh;
            var verts=mesh.vertices;var faces=tile.triangles;
            for(int i=0;i<tile.owner.Length;i++){
                int id=tile.owner[i];
                if(id<0||m.streetObjects==null||id>=m.streetObjects.Length||!fittings.Contains(m.streetObjects[id].kind))continue;
                if(sign&&!labelled.Contains(m.streetObjects[id].kind))continue;
                if(!points.TryGetValue(id,out var list))points[id]=list=new List<Vector2>();
                for(int k=0;k<3;k++)list.Add(XY(tile.transform.TransformPoint(verts[faces[i*3+k]])));
            }
        }
        foreach(var entry in points){
            var hull=Hull(entry.Value);bool overlaps=guard.Intersects(hull);
            if(overlaps)guard.withheld.Add(entry.Key);
            guard.Trace("mapped",m.streetObjects[entry.Key].kind,m.streetObjects[entry.Key].x,m.streetObjects[entry.Key].z,overlaps,hull);
        }
        if(guard.withheld.Count>0){
            var omittedSigns=new HashSet<int>(guard.withheld);
            omittedSigns.RemoveWhere(i=>!labelled.Contains(m.streetObjects[i].kind));
            foreach(var tile in tiles)tile.HideReplaced(tile.name.StartsWith("CivicSigns")?omittedSigns:guard.withheld);
        }
#if FURNITURE_AUDIT
        foreach(var tile in tiles){
            if(tile.name.StartsWith("CivicSigns"))continue;
            var mesh=tile.GetComponent<MeshFilter>().sharedMesh;
            var collider=tile.GetComponent<MeshCollider>();
            if(Array.Exists(tile.owner,guard.withheld.Contains)||mesh.triangles.Length!=tile.owner.Length*3||
                (collider&&collider.sharedMesh!=null&&collider.sharedMesh!=mesh))
                throw new InvalidDataException("Withheld furniture remains in "+tile.name);
        }
#endif
    }
    public static bool Withheld(DistrictFurniture f,int id){return active.TryGetValue(f,out var guard)&&guard.withheld.Contains(id);}
    static void Corners(List<Vector2> list,Bounds b,Transform tr){
        for(int i=0;i<8;i++){
            var p=b.center+Vector3.Scale(b.extents,new Vector3((i&1)==0?-1:1,(i&2)==0?-1:1,(i&4)==0?-1:1));
            list.Add(XY(tr?tr.TransformPoint(p):p));
        }
    }
    public static void CheckPoles(StreetFixtures fixtures){
        if(!fixtureGuards.TryGetValue(fixtures,out var guard))return;
        Physics.SyncTransforms();
        bool report=Environment.GetEnvironmentVariable("BOROUGH_SIGN_AUDIT")=="1";
        var origins=report?new Dictionary<int,Vector3>():null;
#if FURNITURE_AUDIT
        var signHulls=new Dictionary<int,List<Vector2>>();
#endif
        foreach(var pole in fixtures.poles){
            if(report&&!pole.lamp)origins.Add(pole.index,pole.Base);
            var points=new List<Vector2>();
            // The lamp head and its arm clear road vehicles by design. Test every
            // mast and both sign blades, including their assembled collision.
            float ceiling=pole.Base.y+4.8f;
            foreach(var mesh in pole.GetComponentsInChildren<MeshFilter>()){
                if(!mesh.sharedMesh||!mesh.sharedMesh.isReadable)continue;
                foreach(var vertex in mesh.sharedMesh.vertices){
                    var p=mesh.transform.TransformPoint(vertex);
                    if(p.y<=ceiling)points.Add(XY(p));
                }
            }
            foreach(var collider in pole.GetComponentsInChildren<Collider>()){
                if(collider.isTrigger||collider.bounds.min.y>ceiling)continue;
                if(collider is BoxCollider box)Corners(points,new Bounds(box.center,box.size),box.transform);
                else Corners(points,collider.bounds,null);
            }
            var hull=Hull(points);
            bool blocked=guard.Intersects(hull);
            if(!pole.lamp&&blocked){
                var previous=pole.Base;
                blocked=!guard.RecoverSign(pole);
                if(!blocked)hull=Shift(hull,XY(pole.Base-previous));
            }
            if(pole.lamp)guard.Trace("fixture","lamp",pole.Base.x,pole.Base.z,blocked,hull);
#if FURNITURE_AUDIT
            else signHulls[pole.index]=hull;
#endif
            if(blocked)pole.gameObject.SetActive(false);
        }
        // Check the completed layout against analytic round ends. The index uses
        // triangles for the fast search. Complete this pass before physics starts.
        foreach(var pole in fixtures.poles){
            if(pole.lamp||!pole.gameObject.activeSelf||guard.crossings==null)continue;
            float radius=MastRadius(pole);
            foreach(var crossing in guard.crossings){
                if(crossing==null||!float.IsFinite(crossing.dx+crossing.dz+crossing.x+crossing.z+crossing.reach))continue;
                if(CrossingClear(pole.Base.x,pole.Base.z,radius,crossing.x,crossing.z,crossing.dx,crossing.dz,crossing.reach))continue;
                pole.gameObject.SetActive(false);
                break;
            }
        }
#if FURNITURE_AUDIT
        foreach(var pole in fixtures.poles)if(!pole.lamp)
            guard.Trace("fixture","street sign",pole.Base.x,pole.Base.z,!pole.gameObject.activeSelf,signHulls[pole.index]);
#endif
        if(report)foreach(var pole in fixtures.poles){
            if(pole.lamp)continue;
            var initial=origins[pole.index];
            Debug.Log(string.Format(System.Globalization.CultureInfo.InvariantCulture,"BD_POST|{0}|{1:R}|{2:R}|{3:R}|{4:R}|{5}",
                pole.index,initial.x,initial.z,pole.transform.position.x,pole.transform.position.z,pole.gameObject.activeSelf?"keep":"omit"));
        }
    }
    bool Sidewalk(Vector3 p){
        return Physics.Raycast(p+Vector3.up*.38f,Vector3.down,out var hit,.7f,1,QueryTriggerInteraction.Ignore)&&hit.collider.transform.IsChildOf(geometry.transform)&&hit.collider.name.StartsWith("Sidewalks");
    }
    public static bool Fits(DistrictFurniture f,GameObject prop,bool needWalk){
        if(!active.TryGetValue(f,out var guard))return false;var points=new List<Vector2>();
        foreach(var r in prop.GetComponentsInChildren<Renderer>())Corners(points,r.localBounds,r.transform);
        foreach(var c in prop.GetComponentsInChildren<Collider>()){
            if(c.isTrigger)continue;
            if(c is BoxCollider box)Corners(points,new Bounds(box.center,box.size),box.transform);
            else if(c is MeshCollider mesh&&mesh.sharedMesh)Corners(points,mesh.sharedMesh.bounds,mesh.transform);
            else Corners(points,c.bounds,null);
        }
        var hull=Hull(points);
        bool blocked=hull.Count<3||guard.Intersects(hull);
        if(!blocked&&needWalk){
            // Prop forward faces the road. Keep a continuous walk behind it.
            Vector2 right=XY(prop.transform.right),outward=-XY(prop.transform.forward);
            var bounds=new List<Vector2>();foreach(var p in hull)bounds.Add(new Vector2(Vector2.Dot(p,right),Vector2.Dot(p,outward)));
            var b=BoundsOf(bounds);var route=new List<Vector2>();
            foreach(float s in new[]{b.xMin-.15f,b.xMax+.15f})foreach(float d in new[]{b.yMax+.1f,b.yMax+1.3f})route.Add(s*right+d*outward);
            blocked=guard.Intersects(Hull(route));
            var middle=(b.min+b.max)*.5f;
            var back=right*middle.x+outward*(b.yMax+.7f);
            var routeCenter=new Vector3(back.x,prop.transform.position.y+.98f,back.y);
            blocked|=!guard.Sidewalk(new Vector3(back.x,prop.transform.position.y,back.y));
            blocked|=Physics.CheckBox(routeCenter,new Vector3(b.width*.5f+.15f,.78f,.58f),prop.transform.rotation,1,QueryTriggerInteraction.Ignore);
            foreach(var p in route)if(!guard.Sidewalk(new Vector3(p.x,prop.transform.position.y,p.y)))blocked=true;
            foreach(var p in hull)if(!guard.Sidewalk(new Vector3(p.x,prop.transform.position.y,p.y)))blocked=true;
        }
        var at=prop.transform.position;guard.Trace(needWalk?"curb":prop.name=="Street planter"?"frontage":"replacement",prop.name,at.x,at.z,blocked,hull);
        if(blocked){prop.SetActive(false);UnityEngine.Object.Destroy(prop);}
        return !blocked;
    }
    void Trace(string source,string kind,float x,float z,bool blocked,List<Vector2> hull){
#if FURNITURE_AUDIT
        string path=Environment.GetEnvironmentVariable("BOROUGH_FURNITURE_AUDIT");
        if(!blocked&&!string.IsNullOrEmpty(path)){
            var pts=hull.ConvertAll(p=>p.x.ToString("R",System.Globalization.CultureInfo.InvariantCulture)+","+p.y.ToString("R",System.Globalization.CultureInfo.InvariantCulture));
            File.AppendAllText(path+".hulls",source+"\t"+kind+"\t"+string.Join(" ",pts)+"\n");
        }
        if(!string.IsNullOrEmpty(path))File.AppendAllText(path,string.Join("\t",source,kind,x.ToString("F2"),z.ToString("F2"),blocked?"omit":"keep")+"\n");
#endif
    }
}
