using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

// Split the original textured geometry at authored panel seams. The intact mesh stays in use until first damage.
public static class FleetPanelBaker {
    const string Folder="Assets/Resources/Fleet/";
    struct Fit {
        public float hoodRear,hoodFront,halfWidth,rearHeight,frontHeight,frontDepth,frontTop,rearDepth,rearTop;
        public Fit(float rear,float front,float width,float high,float low,float fd,float ft,float rd,float rt){
            hoodRear=rear;hoodFront=front;halfWidth=width;rearHeight=high;frontHeight=low;
            frontDepth=fd;frontTop=ft;rearDepth=rd;rearTop=rt;
        }
    }
    // Model-space metres, measured on the collection meshes. Hood distances run back from the nose.
    static readonly Fit[] Fits={
        new(1.42f,.23f,.77f,1.07f,.80f,.37f,.57f,.36f,.64f),
        new(1.30f,.25f,.68f,.88f,.62f,.33f,.47f,.31f,.53f),
        new(1.46f,.14f,.76f,1.07f,.78f,.32f,.52f,.35f,.58f),
        new(.53f,.13f,.79f,1.51f,1.16f,.27f,.70f,.24f,.62f),
        new(.65f,.13f,.79f,1.28f,1.06f,.31f,.64f,.33f,.63f),
        new(1.71f,.22f,.85f,1.22f,1.13f,.37f,.48f,.39f,.57f),
        new(1.42f,.15f,.80f,1.35f,1.12f,.34f,.65f,.38f,.69f),
        new(1.38f,.12f,.74f,.99f,.85f,.32f,.51f,.32f,.54f),
        new(1.91f,.36f,.80f,1.16f,.94f,.55f,.68f,.36f,.63f)
    };
    struct Vertex {
        public Vector3 pos,normal,rest;public Vector2 uv;public Color color;
        public static Vertex Blend(Vertex a,Vertex b,float t)=>new(){
            pos=Vector3.LerpUnclamped(a.pos,b.pos,t),normal=Vector3.LerpUnclamped(a.normal,b.normal,t).normalized,
            rest=Vector3.LerpUnclamped(a.rest,b.rest,t),uv=Vector2.LerpUnclamped(a.uv,b.uv,t),color=Color.LerpUnclamped(a.color,b.color,t)
        };
    }
    sealed class Geometry {
        readonly List<Vector3> positions=new(),normals=new(),rest=new();
        readonly List<Vector2> uv=new();readonly List<Color> colors=new();
        readonly List<int>[] indices;
        public Geometry(int slots){indices=new List<int>[slots];for(int i=0;i<slots;i++)indices[i]=new();}
        public void Add(List<Vertex> polygon,int slot){
            if(polygon.Count<3)return;
            int start=positions.Count;
            foreach(var v in polygon){positions.Add(v.pos);normals.Add(v.normal);rest.Add(v.rest);uv.Add(v.uv);colors.Add(v.color);}
            for(int i=1;i<polygon.Count-1;i++){
                if(Vector3.Cross(polygon[i].pos-polygon[0].pos,polygon[i+1].pos-polygon[0].pos).sqrMagnitude<1e-15f)continue;
                indices[slot].Add(start);indices[slot].Add(start+i);indices[slot].Add(start+i+1);
            }
        }
        // Give the lifted sheet a pressed inner face and a closed edge. Weld by position
        // for edge counting because atlas seams often have separate vertex indices.
        public void Back(int part){
            Vector3 inset=part==0?Vector3.down*.038f:Vector3.forward*(part==1?-.055f:.055f);
            int count=positions.Count;
            var weldIds=new Dictionary<Vector3Int,int>();var weld=new int[count];
            for(int i=0;i<count;i++){
                var key=Vector3Int.RoundToInt(positions[i]*10000);
                if(!weldIds.TryGetValue(key,out var id)){id=weldIds.Count;weldIds.Add(key,id);}
                weld[i]=id;
                positions.Add(positions[i]+inset);normals.Add(-normals[i]);rest.Add(rest[i]);
                uv.Add(uv[i]);colors.Add(new Color(0,1,1,1));
            }
            var edges=new Dictionary<(int,int),(int count,int a,int b,int slot)>();
            for(int slot=0;slot<indices.Length;slot++){
                int original=indices[slot].Count;
                for(int k=0;k<original;k+=3){
                    int a=indices[slot][k],b=indices[slot][k+1],c=indices[slot][k+2];
                    indices[slot].Add(c+count);indices[slot].Add(b+count);indices[slot].Add(a+count);
                    void Edge(int x,int y){
                        var key=weld[x]<weld[y]?(weld[x],weld[y]):(weld[y],weld[x]);
                        edges.TryGetValue(key,out var previous);edges[key]=(previous.count+1,x,y,slot);
                    }
                    Edge(a,b);Edge(b,c);Edge(c,a);
                }
            }
            foreach(var edge in edges.Values){
                if(edge.count!=1)continue;
                var target=indices[edge.slot];int a=edge.a,b=edge.b;
                target.Add(a);target.Add(b+count);target.Add(b);
                target.Add(a);target.Add(a+count);target.Add(b+count);
            }
        }
        public Mesh Save(string path){
            var mesh=AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if(!mesh){mesh=new Mesh();AssetDatabase.CreateAsset(mesh,path);}else mesh.Clear();
            mesh.indexFormat=IndexFormat.UInt32;mesh.SetVertices(positions);mesh.SetNormals(normals);mesh.SetUVs(0,uv);
            mesh.SetUVs(1,rest);mesh.SetColors(colors);mesh.subMeshCount=indices.Length;
            for(int i=0;i<indices.Length;i++)mesh.SetTriangles(indices[i],i,false);
            mesh.RecalculateBounds();EditorUtility.SetDirty(mesh);return mesh;
        }
    }
    // Positive half spaces form each detachable panel. Send every exterior fragment to the next panel or remaining shell.
    static void Cut(List<Vertex> polygon,Plane plane,out List<Vertex> inside,out List<Vertex> outside){
        inside=new();outside=new();var prev=polygon[polygon.Count-1];float a=plane.GetDistanceToPoint(prev.pos);
        foreach(var next in polygon){
            float b=plane.GetDistanceToPoint(next.pos);
            if((a>=0)!=(b>=0)){var v=Vertex.Blend(prev,next,a/(a-b));inside.Add(v);outside.Add(v);}
            (b>=0?inside:outside).Add(next);prev=next;a=b;
        }
    }
    static void Divide(List<Vertex> poly,int part,int slot,Plane[][] seams,Geometry[] outputs){
        if(poly.Count<3)return;
        if(part==seams.Length){outputs[3].Add(poly,slot);return;}
        foreach(var plane in seams[part]){
            // The common case is a triangle wholly outside one clipping plane.
            if(poly.TrueForAll(v=>plane.GetDistanceToPoint(v.pos)<0)){Divide(poly,part+1,slot,seams,outputs);return;}
        }
        foreach(var plane in seams[part]){
            if(poly.TrueForAll(v=>plane.GetDistanceToPoint(v.pos)>=0))continue;
            Cut(poly,plane,out var inside,out var outside);
            Divide(outside,part+1,slot,seams,outputs);poly=inside;if(poly.Count<3)return;
        }
        outputs[part].Add(poly,slot);
    }
    static Geometry[] Split(Mesh source,Plane[][] seams){
        var pos=source.vertices;var normals=source.normals;var uv=source.uv;var colors=source.colors;var rest=new List<Vector3>();source.GetUVs(1,rest);
        var vertices=new Vertex[pos.Length];
        for(int i=0;i<pos.Length;i++)vertices[i]=new Vertex{pos=pos[i],normal=normals[i],uv=uv[i],rest=rest[i],color=colors[i]};
        var outputs=new Geometry[4];for(int i=0;i<4;i++)outputs[i]=new Geometry(source.subMeshCount);
        for(int slot=0;slot<source.subMeshCount;slot++){
            var indices=source.GetTriangles(slot);
            for(int i=0;i<indices.Length;i+=3){
                var a=vertices[indices[i]];var triangle=new List<Vertex>{a,vertices[indices[i+1]],vertices[indices[i+2]]};
                if(a.color.b<.5f){outputs[3].Add(triangle,slot);continue;}
                var face=Vector3.Cross(triangle[1].pos-a.pos,triangle[2].pos-a.pos).normalized;
                if(Vector3.Dot(face,a.normal+triangle[1].normal+triangle[2].normal)<0)face=-face;
                // Keep the upright headlamp and grille faces with the fascia.
                Divide(triangle,face.y>.43f?0:1,slot,seams,outputs);
            }
        }
        return outputs;
    }
    [MenuItem("Borough Drive/Bake detachable body panels")]
    public static void Bake(){
        var fleet=AssetDatabase.LoadAssetAtPath<CityFleet>(Folder+"CityFleet.asset");
        for(int i=0;i<fleet.vehicles.Length;i++){
            var v=fleet.vehicles[i];var f=Fits[i];float nose=v.shell.bounds.max.z,tail=v.shell.bounds.min.z;
            float back=nose-f.hoodRear,front=nose-f.hoodFront;
            var up=new Vector3(0,1,(f.rearHeight-f.frontHeight)/(front-back)).normalized;
            Plane At(Vector3 n,float x,float y,float z)=>new Plane(n,new Vector3(x,y,z));
            var seams=new Plane[][]{
                new[]{At(Vector3.forward,0,0,back),At(Vector3.back,0,0,front),At(Vector3.right,-f.halfWidth,0,0),
                      At(Vector3.left,f.halfWidth,0,0),At(up,0,f.rearHeight-.12f,back)},
                new[]{At(Vector3.forward,0,0,nose-f.frontDepth),At(Vector3.down,0,f.frontTop,0)},
                new[]{At(Vector3.back,0,0,tail+f.rearDepth),At(Vector3.down,0,f.rearTop,0)}
            };
            var pieces=Split(v.shell,seams);string prefix=Folder+"Breakaway-"+FleetMeshBaker.Sources[i]+"-";
            v.breakaway=new Mesh[3];
            for(int k=0;k<3;k++){
                pieces[k].Back(k);
                var mesh=pieces[k].Save(prefix+new[]{"Hood","Front","Rear"}[k]+".asset");
                if(mesh.bounds.size.x<.85f||mesh.bounds.size.z<.08f)throw new InvalidOperationException(prefix+"empty panel "+k);
                v.breakaway[k]=mesh;
            }
            v.openShell=pieces[3].Save(prefix+"Shell.asset");v.openTraffic=Split(v.combined,seams)[3].Save(prefix+"Traffic.asset");
            v.hoodHinge=new Vector3(0,f.rearHeight,back);
        }
        EditorUtility.SetDirty(fleet);AssetDatabase.SaveAssets();
    }
}
