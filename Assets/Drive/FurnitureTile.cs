using System;
using System.Collections.Generic;
using UnityEngine;

// District meshes have identity transforms and store their vertices in map coordinates.
public sealed class FurnitureTile : MonoBehaviour
{
    internal DistrictFurniture district;
    internal int standalone=-1;
    internal int paneStart=-1;
    MeshFilter filter;
    MeshCollider solid;
    Mesh source,live,replacementBase;
    internal int[] triangles,owner;
    readonly List<int> kept=new();
    public Bounds Bounds=>GetComponent<Renderer>().bounds;

    internal void Index(){
        if(owner!=null)return;
        filter=GetComponent<MeshFilter>();solid=GetComponent<MeshCollider>();source=filter.sharedMesh;
        triangles=source.triangles;
        owner=new int[triangles.Length/3];Array.Fill(owner,-1);
        if(paneStart>=0){
            for(int i=0;i<owner.Length;i++)owner[i]=paneStart+i/2;
            return;
        }
        var vertices=source.vertices;
        var map= district.Map.streetObjects;
        bool signs=name.StartsWith("CivicSigns"),body=name.StartsWith("Street furniture bodies");
        string tile=name.Substring(name.IndexOf('[')>=0?name.IndexOf('['):name.Length);
        if(!signs&&map!=null&&map.Length>0&&!string.IsNullOrEmpty(map[0].tile)){
            for(int id=0;id<map.Length;id++){
                var item=map[id];if(item.tile!=tile)continue;
                var span=body?item.body:item.detail;
                if(span!=null&&span.Length==2&&span[0]>=0&&span[1]>=0&&(long)span[0]+span[1]<=triangles.Length)
                    Array.Fill(owner,id,span[0]/3,span[1]/3);
            }
            return;
        }
        // Legacy map packs predate ownership ranges. Their furniture is batched by the
        // centre of the feature, including objects whose geometry crosses a tile edge.
        var candidates=district.Nearby(Bounds,tile,signs);
        for(int i=0;i<owner.Length;i++){
            int k=i*3;
            Vector3 centre=(vertices[triangles[k]]+vertices[triangles[k+1]]+vertices[triangles[k+2]])/3;
            if(signs&&i%2==1){owner[i]=owner[i-1];continue;}
            if(signs&&k+5<triangles.Length)centre=(vertices[triangles[k]]+vertices[triangles[k+2]])*.5f;
            owner[i]=district.Nearest(centre,candidates);
        }
    }
    internal void HideReplaced(HashSet<int> selected){
        Index();
        if(!Array.Exists(owner,selected.Contains))return;
        var indices=new List<int>(triangles.Length);
        var owners=new List<int>(owner.Length);
        for(int i=0;i<owner.Length;i++){
            if(selected.Contains(owner[i]))continue;
            indices.Add(triangles[i*3]);indices.Add(triangles[i*3+1]);indices.Add(triangles[i*3+2]);
            owners.Add(owner[i]);
        }
        triangles=indices.ToArray();owner=owners.ToArray();
        replacementBase=Instantiate(source);replacementBase.SetTriangles(triangles,0,false);
        source=replacementBase;filter.sharedMesh=source;
        if(solid)solid.sharedMesh=triangles.Length==0?null:source;
    }
    internal int Identify(Vector3 point,int triangle){
        if(standalone>=0)return standalone;
        Index();
        if(triangle>=0){
            if(live&&triangle<kept.Count/3)return owner[originalFaces[triangle]];
            if(!live&&triangle<owner.Length)return owner[triangle];
        }
        if(paneStart>=0)return -1;
        return district.Nearest(point,district.Nearby(Bounds,name.Substring(Math.Max(0,name.IndexOf('['))),false));
    }
    readonly List<int> originalFaces=new();
    internal void Remove(int id,FractureFragments fragments){
        Index();
        if(Array.IndexOf(owner,id)<0)return;
        if(!live){live=Instantiate(source);filter.sharedMesh=live;}
        kept.Clear();originalFaces.Clear();
        List<int> removed=fragments!=null?new List<int>():null;
        for(int i=0;i<owner.Length;i++){
            var pick=owner[i]==id&&removed!=null?removed:district.Hidden(owner[i])?null:kept;
            if(pick==null)continue;
            if(pick==kept)originalFaces.Add(i);
            int k=i*3;pick.Add(triangles[k]);pick.Add(triangles[k+1]);pick.Add(triangles[k+2]);
        }
        if(removed!=null)fragments.Add(source,removed,GetComponent<MeshRenderer>());
        live.SetTriangles(kept,0,false);
        if(solid){solid.sharedMesh=null;if(kept.Count>0)solid.sharedMesh=live;}
    }
    internal void Restore(){
        if(!live)return;
        filter.sharedMesh=source;if(solid)solid.sharedMesh=source;
        Destroy(live);live=null;
    }
    void OnCollisionEnter(Collision collision){
        if(!district||!collision.rigidbody||collision.contactCount==0)return;
        var rb=collision.rigidbody;
        var car=rb.GetComponent<DriveCar>();
        if(!car&&!(rb.gameObject.layer==11&&rb.GetComponent<VehicleWear>()))return;
        Vector3 impact=car?car.ApproachVelocity:collision.relativeVelocity;
        var hit=collision.GetContact(0);
        int face=-1;
        if(standalone<0&&hit.thisCollider is MeshCollider tileCollider){
            Vector3 start=hit.point-hit.normal*.25f;
            if(tileCollider.Raycast(new Ray(start,hit.normal),out var surface,.5f))face=surface.triangleIndex;
        }
        var id=Identify(hit.point,face);
        if(district.IsFence(id)){district.HitFence(id,collision,car);return;}
        var mount=car?GetComponent<SignMount>():null;
        if(!mount){district.Crash(id,impact);return;}
        float closing=BreakawayPole.Closing(collision,car,out var normal);
        if(closing<mount.Threshold)return;
        district.Shear(id,normal*closing);
        BreakawayPole.Release(rb,normal,mount.ResidualSpeed(closing,rb.mass));
    }
    void OnDestroy(){if(live)Destroy(live);if(replacementBase)Destroy(replacementBase);}
}
