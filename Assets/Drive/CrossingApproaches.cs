using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Fit the existing pavement and its collider to the dropped kerb. Older districts
// supply their crossing axes through the painted ladder bars.
public sealed class CrossingApproaches : MonoBehaviour
{
    [Serializable] public class Crossing { public float x,z,dx,dz,reach; }
    struct Ramp
    {
        public Vector2 entry,into,along;
        public Bounds bounds;
        public Vector2 Local(Vector3 v){
            Vector2 d=new Vector2(v.x,v.z)-entry;
            return new Vector2(Vector2.Dot(d,along),Vector2.Dot(d,into));
        }
    }
    struct Vertex
    {
        public Vector3 p,n; public Vector2 uv; public Color32 color;
        public static Vertex Mix(Vertex a,Vertex b,float t)=>new Vertex{p=Vector3.Lerp(a.p,b.p,t),n=Vector3.Lerp(a.n,b.n,t).normalized,uv=Vector2.Lerp(a.uv,b.uv,t),color=Color32.Lerp(a.color,b.color,t)};
    }
    readonly List<Mesh> owned=new();
    readonly List<Ramp> ramps=new();
    DistrictGround ground;
    public int Count=>ramps.Count;
    static bool Paving(string s)=>s.StartsWith("Sidewalks",StringComparison.Ordinal)||s.StartsWith("Mapped paving",StringComparison.Ordinal)||s.StartsWith("Walkways",StringComparison.Ordinal)||s.StartsWith("Surveyed paths",StringComparison.Ordinal);
    public static bool OnWalk(DistrictGround ground,Vector2 p,out RaycastHit hit){
        return Physics.Raycast(new Vector3(p.x,ground.Height(p.x,p.y)+1.1f,p.y),Vector3.down,out hit,1.55f,1,QueryTriggerInteraction.Ignore)&&Paving(hit.collider.name);
    }
    public void Build(DistrictData map,GameObject geometry){
        ground=map.ground;
        var tiles=geometry.GetComponentsInChildren<MeshFilter>();
        Physics.SyncTransforms();
        if(map.curbCrossings!=null){
            foreach(var c in map.curbCrossings){
                if(c==null||!float.IsFinite(c.x+c.z+c.dx+c.dz+c.reach))continue;
                var axis=new Vector2(c.dx,c.dz).normalized;
                float reach=Mathf.Clamp(c.reach,2,22);
                Probe(new Vector2(c.x,c.z),axis,reach);
                Probe(new Vector2(c.x,c.z),-axis,reach);
            }
        }else foreach(var tile in tiles){
            if(!tile.name.StartsWith("Crosswalks")||!tile.sharedMesh||!tile.sharedMesh.isReadable)continue;
            var points=tile.sharedMesh.vertices;var indices=tile.sharedMesh.triangles;
            var visited=new HashSet<Vector2Int>();
            for(int i=0;i<indices.Length;i+=3){
                Vector2 A(int k){var p=points[indices[i+k]];return new Vector2(p.x,p.z);}
                var a=A(0);var b=A(1);var c=A(2);
                // The long side of a stripe is parallel to traffic. Its diagonal bisects the bar.
                if((b-c).sqrMagnitude>(a-b).sqrMagnitude)(a,b,c)=(b,c,a);
                if((c-a).sqrMagnitude>(a-b).sqrMagnitude)(a,b,c)=(c,a,b);
                var edge=(a-c).sqrMagnitude>(b-c).sqrMagnitude?a-c:b-c;
                if(edge.sqrMagnitude<2.25f||edge.sqrMagnitude>9)continue;
                var bar=(a+b)*.5f;var key=Vector2Int.RoundToInt(bar*2);
                if(!visited.Add(key))continue;
                var axis=new Vector2(-edge.y,edge.x).normalized;
                Probe(bar,axis,2.25f);Probe(bar,-axis,2.25f);
            }
        }
        if(ramps.Count==0)return;
        foreach(var tile in tiles)
            if(ShouldShapeTile(tile.name,out bool tactile))Shape(tile,tactile);
    }
    static bool ShouldShapeTile(string title,out bool tactile){
        tactile=title.StartsWith("Kerb weathering tactile panels [",StringComparison.Ordinal);
        return tactile||Paving(title)||title.StartsWith("Granite curbs",StringComparison.Ordinal);
    }
    static float RampDrop(float slabHeight,Vector2 local){
        float depth=Mathf.Clamp01((1.65f-local.y)/1.65f);
        float flare=Mathf.Clamp01((1.55f-Mathf.Abs(local.x))/.65f);
        return Mathf.Clamp(slabHeight+.025f,0,.24f)*.93f*Mathf.Min(depth,flare);
    }
    void Probe(Vector2 start,Vector2 axis,float reach){
        if(axis.sqrMagnitude<.95f||OnWalk(ground,start,out _))return;
        for(float d=.4f;d<=reach+.4f;d+=.4f){
            var p=start+axis*d;
            if(!OnWalk(ground,p,out _))continue;
            float lo=d-.4f,hi=d;
            for(int j=0;j<6;j++){
                float mid=(lo+hi)*.5f;
                if(OnWalk(ground,start+axis*mid,out _))hi=mid;else lo=mid;
            }
            var lip=start+axis*hi;
            if(!OnWalk(ground,lip+axis*1.65f,out _))return;
            foreach(var r in ramps)if((r.entry-lip).sqrMagnitude<5.5f)return;
            var center=lip+axis*.7f;
            var bounds=new Bounds(new Vector3(center.x,ground.Height(center.x,center.y),center.y),new Vector3(5,3,5));
            ramps.Add(new Ramp{entry=lip,into=axis,along=new Vector2(axis.y,-axis.x),bounds=bounds});return;
        }
    }
    void Shape(MeshFilter tile,bool tactile){
        var mesh=tile.sharedMesh;if(!mesh||!mesh.isReadable||mesh.subMeshCount!=1)return;
        var sites=ramps.FindAll(r=>r.bounds.Intersects(mesh.bounds));
        if(sites.Count==0)return;
        var pos=mesh.vertices;var normals=mesh.normals;var uv=mesh.uv;var colors=mesh.colors32;
        if(uv.Length!=pos.Length||colors.Length!=pos.Length||normals.Length!=pos.Length)return;
        var vertices=new List<Vector3>(pos);var ns=new List<Vector3>(normals);var tex=new List<Vector2>(uv);var col=new List<Color32>(colors);
        var indices=mesh.triangles;var faces=new List<int>(indices.Length);bool changed=false;
        bool hasTangents=mesh.HasVertexAttribute(VertexAttribute.Tangent);
        bool preserveNormals=hasTangents&&DistrictGeometry.GroundPavementOffset(tile.name,out _);
        var reshaped=preserveNormals?new List<(int first,int count)>():null;
        Vertex V(int i)=>new Vertex{p=pos[i],n=normals[i],uv=uv[i],color=colors[i]};
        void Emit(List<Vertex> polygon,Ramp site,bool lower){
            if(polygon.Count<3)return;
            int first=vertices.Count;bool moved=false;
            foreach(var v in polygon){
                var p=v.p;
                if(lower){
                    // Both warning surfaces follow the .12 m slab, preserving their relief.
                    float slabHeight=tactile ? .12f : p.y-ground.Height(p.x,p.z);
                    p.y-=RampDrop(slabHeight,site.Local(p));
                    moved|=p.y!=v.p.y;
                }
                vertices.Add(p);tex.Add(v.uv);ns.Add(v.n);col.Add(v.color);
            }
            if(moved)reshaped?.Add((first,polygon.Count));
            for(int k=1;k+1<polygon.Count;k++){faces.Add(first);faces.Add(first+k);faces.Add(first+k+1);}
        }
        for(int i=0;i<indices.Length;i+=3){
            var a=V(indices[i]);var b=V(indices[i+1]);var c=V(indices[i+2]);
            var bounds=new Bounds(a.p,Vector3.zero);bounds.Encapsulate(b.p);bounds.Encapsulate(c.p);
            List<List<Vertex>> pending=null;bool cutTriangle=false;
            foreach(var site in sites){
                if(!bounds.Intersects(site.bounds))continue;
                pending??=new List<List<Vertex>>{new List<Vertex>{a,b,c}};
                var rest=new List<List<Vertex>>();
                foreach(var poly in pending){
                    var inside=poly;var outside=new List<List<Vertex>>();
                    foreach(var plane in Outline){
                        Split(inside,site,plane,out inside,out var off);
                        if(off.Count>=3)outside.Add(off);
                        if(inside.Count<3)break;
                    }
                    if(inside.Count<3){rest.Add(poly);continue;}
                    changed=cutTriangle=true;rest.AddRange(outside);
                    var patches=new List<List<Vertex>>{inside};
                    foreach(var plane in Folds){
                        var next=new List<List<Vertex>>();
                        foreach(var patch in patches){
                            Split(patch,site,plane,out var yes,out var no);
                            if(yes.Count>=3)next.Add(yes);if(no.Count>=3)next.Add(no);
                        }
                        patches=next;
                    }
                    foreach(var patch in patches)Emit(patch,site,true);
                }
                pending=rest;
            }
            if(!cutTriangle){faces.Add(indices[i]);faces.Add(indices[i+1]);faces.Add(indices[i+2]);}
            else foreach(var poly in pending)Emit(poly,default,false);
        }
        if(!changed)return;
        var result=new Mesh{name=mesh.name+" · dropped kerbs",indexFormat=vertices.Count>65535?IndexFormat.UInt32:IndexFormat.UInt16};
        result.SetVertices(vertices);result.SetUVs(0,tex);result.SetColors(col);result.SetTriangles(faces,0);
        if(reshaped!=null&&reshaped.Count>0){
            result.RecalculateNormals();
            var rampNormals=result.normals;
            // Cut polygons own their vertices. Keep the loaded or interpolated normals on pavement that did not move.
            foreach(var (first,count) in reshaped)
                for(int i=first;i<first+count;i++)ns[i]=rampNormals[i];
        }
        result.SetNormals(ns);
        if(hasTangents){
            if(!preserveNormals)result.RecalculateNormals();
            result.RecalculateTangents();
        }
        tile.sharedMesh=result;var collider=tile.GetComponent<MeshCollider>();if(collider)collider.sharedMesh=result;
        owned.Add(result);
    }
    // Signed half planes in local kerb coordinates. The last two folds form the flared sides.
    static readonly Vector3[] Outline={new(1,0,1.55f),new(-1,0,1.55f),new(0,1,.10f),new(0,-1,1.65f)};
    static readonly Vector3[] Folds={new(0,1,0),new(1,0,.90f),new(-1,0,.90f),new(1,.65f/1.65f,.90f),new(-1,.65f/1.65f,.90f)};
    static void Split(List<Vertex> poly,Ramp ramp,Vector3 plane,out List<Vertex> yes,out List<Vertex> no){
        yes=new List<Vertex>();no=new List<Vertex>();if(poly.Count==0)return;
        float Side(Vertex v){var q=ramp.Local(v.p);return q.x*plane.x+q.y*plane.y+plane.z;}
        if(poly.TrueForAll(v=>Mathf.Abs(Side(v))<.00001f)){yes.AddRange(poly);return;}
        var last=poly[poly.Count-1];var d0=Side(last);
        foreach(var v in poly){
            var d=Side(v);
            if((d<0&&d0>0)||(d>0&&d0<0)){
                var edge=Vertex.Mix(last,v,d0/(d0-d));yes.Add(edge);no.Add(edge);
            }
            if(d>=0)yes.Add(v);
            if(d<=0)no.Add(v);
            last=v;d0=d;
        }
    }
    void OnDestroy(){foreach(var m in owned)Destroy(m);}
}