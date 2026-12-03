using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;
using UnityEngine.AI;

public static class DistrictNavigation
{
    // Keep one recently released generated district. Exact walk bytes are the only
    // map input to Build, and this data is never written back to the saved area.
    const int ReusableWalkLimit=16*1024*1024;
    static SavedNavigation idle;
    internal sealed class SavedNavigation
    {
        internal readonly NavMeshData Mesh;
        internal readonly Vector3[] Destinations;
        internal readonly byte[] Digest;

        internal SavedNavigation(NavMeshData mesh,Vector3[] destinations,byte[] digest){
            Mesh=mesh;Destinations=destinations;Digest=digest;
        }
    }

    internal static SavedNavigation OpenSaved(byte[] bytes){
        byte[] digest=null;
        if(bytes.Length<=ReusableWalkLimit){
            using var sha=SHA256.Create();
            digest=sha.ComputeHash(bytes);
            if(idle!=null&&idle.Mesh&&digest.AsSpan().SequenceEqual(idle.Digest)){
                var previous=idle;
                idle=null;
                return previous;
            }
        }
        using var walk=new BinaryReader(new MemoryStream(bytes,false));
        var mesh=Build(walk,out var destinations);
        return new SavedNavigation(mesh,destinations,digest);
    }

    internal static void RetireSaved(SavedNavigation navigation){
        if(navigation==null)return;
        if(navigation.Digest==null){
            if(navigation.Mesh)UnityEngine.Object.Destroy(navigation.Mesh);
            return;
        }
        ClearIdle();
        idle=navigation;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ClearIdle(){
        if(idle!=null&&idle.Mesh)UnityEngine.Object.Destroy(idle.Mesh);
        idle=null;
    }

    public static NavMeshData Build(BinaryReader r,out Vector3[] destinations)
    {
        if(r.ReadUInt32()!=0x32574442)throw new InvalidDataException("Unexpected pedestrian deck format");
        int nv=r.ReadInt32(),ni=r.ReadInt32(),na=r.ReadInt32(),split=r.ReadInt32();
        if(nv<3||nv>3000000||ni<3||ni>9000000||na<4||na>1000000||split<3||split>ni||split%3!=0||ni%3!=0
            ||12L*nv+4L*ni+12L*na!=r.BaseStream.Length-r.BaseStream.Position)throw new InvalidDataException("Invalid navigation deck lengths");
        Vector3 ReadVector()=>new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
        var verts=new Vector3[nv];var ind=new int[ni];var anchors=new Vector3[na];
        for(int i=0;i<nv;i++)verts[i]=ReadVector();
        for(int i=0;i<ni;i++){int v=r.ReadInt32();if((uint)v>=(uint)nv)throw new InvalidDataException("Invalid walk vertex index");ind[i]=v;}
        for(int i=0;i<na;i++)anchors[i]=ReadVector();
        var mesh=new Mesh{name="Sidewalks, gardens and marked crossings",indexFormat=UnityEngine.Rendering.IndexFormat.UInt32};
        mesh.vertices=verts;mesh.triangles=ind;mesh.RecalculateBounds();
        var settings=NavMesh.GetSettingsByIndex(0);settings.agentRadius=.30f;settings.agentHeight=1.85f;settings.agentClimb=.25f;settings.agentSlope=32;
        settings.overrideVoxelSize=true;settings.voxelSize=.11f;settings.overrideTileSize=true;settings.tileSize=240;settings.minRegionArea=1.4f;
        var road=new Mesh{name="Road recovery only",indexFormat=UnityEngine.Rendering.IndexFormat.UInt32};
        int[] streetIndices=new int[ni-split];Array.Copy(ind,split,streetIndices,0,streetIndices.Length);
        int[] walkIndices=new int[split];Array.Copy(ind,walkIndices,split);
        mesh.triangles=walkIndices;road.vertices=verts;road.triangles=streetIndices;road.RecalculateBounds();
        var roadSource=new NavMeshBuildSource{shape=NavMeshBuildSourceShape.Mesh,sourceObject=road,transform=Matrix4x4.identity,area=3};
        var source=new NavMeshBuildSource{shape=NavMeshBuildSourceShape.Mesh,sourceObject=mesh,transform=Matrix4x4.identity,area=0};
        var bounds=mesh.bounds;bounds.Encapsulate(road.bounds);bounds.Expand(new Vector3(2,6,2));
        var nav=NavMeshBuilder.BuildNavMeshData(settings,new List<NavMeshBuildSource>{source,roadSource},bounds,Vector3.zero,Quaternion.identity);
        UnityEngine.Object.DestroyImmediate(mesh);UnityEngine.Object.DestroyImmediate(road);
        if(!nav)throw new Exception("Navigation bake failed");
        var offset=new Vector3(0,10000,0);
        var instance=NavMesh.AddNavMeshData(nav,offset,Quaternion.identity);var usable=new List<Vector3>();
        foreach(var p in anchors)if(NavMesh.SamplePosition(p+offset,out var hit,.55f,1))usable.Add(hit.position-offset);
        instance.Remove();
        if(usable.Count<4){UnityEngine.Object.DestroyImmediate(nav);throw new InvalidDataException("Too few sidewalk anchors. Try a larger area.");}
        destinations=usable.ToArray();
        return nav;
    }
}
