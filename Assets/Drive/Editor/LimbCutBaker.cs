using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

public static class LimbCutBaker
{
    const string Path="Assets/Resources/LimbCutMeshes.asset";
    public static void Bake(){
        var lib=AssetDatabase.LoadAssetAtPath<LimbCutMeshes>(Path);
        if(lib && lib.includesHead && lib.headOnly?.Length>0)return;
        if(!lib){
            lib=ScriptableObject.CreateInstance<LimbCutMeshes>();
            AssetDatabase.CreateAsset(lib,Path);
        }
        var originals=new List<Mesh>();var outputs=new List<Mesh>();var headCuts=new List<Mesh>();
        var outfits=Resources.Load<PedestrianDistrict>("WalkingDistrict").outfits;
        if(!lib.seam){
            lib.seam=new Material(Resources.Load<Shader>("Enamel")){name="Cut surface",color=new Color(.31f,.063f,.072f)};
            AssetDatabase.AddObjectToAsset(lib.seam,lib);
        }
        foreach(var outfit in outfits){
            var instance=UnityEngine.Object.Instantiate(outfit);
            try{
                var anim=instance.GetComponentInChildren<Animator>();
                var roots=new[]{anim.GetBoneTransform(HumanBodyBones.Hips),anim.GetBoneTransform(HumanBodyBones.LeftUpperArm),
                    anim.GetBoneTransform(HumanBodyBones.RightUpperArm),anim.GetBoneTransform(HumanBodyBones.LeftUpperLeg),anim.GetBoneTransform(HumanBodyBones.RightUpperLeg),anim.GetBoneTransform(HumanBodyBones.Head)};
                var neck=anim.GetBoneTransform(HumanBodyBones.Neck);
                var neckRoots=new[]{roots[0],roots[roots.Length-1]};
                foreach(var skin in instance.GetComponentsInChildren<SkinnedMeshRenderer>(true)){
                    if(!skin.sharedMesh||originals.Contains(skin.sharedMesh))continue;
                    var mesh=Split(skin,roots,neck);
                    int old=lib.original==null?-1:Array.IndexOf(lib.original,skin.sharedMesh);
                    if(old>=0){
                        var existing=lib.separated[old];
                        EditorUtility.CopySerialized(mesh,existing);
                        UnityEngine.Object.DestroyImmediate(mesh);
                        mesh=existing;EditorUtility.SetDirty(existing);
                    }else AssetDatabase.AddObjectToAsset(mesh,lib);
                    var headMesh=Split(skin,neckRoots,neck);
                    headMesh.name=skin.sharedMesh.name+" neck sections";
                    AssetDatabase.AddObjectToAsset(headMesh,lib);
                    originals.Add(skin.sharedMesh);outputs.Add(mesh);headCuts.Add(headMesh);
                }
            }finally{UnityEngine.Object.DestroyImmediate(instance);}
        }
        lib.headOnly=headCuts.ToArray();
        lib.includesHead=true;
        lib.original=originals.ToArray();lib.separated=outputs.ToArray();
        EditorUtility.SetDirty(lib);AssetDatabase.SaveAssets();
        Debug.Log("LIMB_MESHES_BAKED "+outputs.Count);
    }

    static Mesh Split(SkinnedMeshRenderer skin,Transform[] roots,Transform neck){
        var src=skin.sharedMesh;var bones=skin.bones;
        var group=new int[bones.Length];var rootIndex=new int[roots.Length];
        for(int g=0;g<roots.Length;g++)rootIndex[g]=Mathf.Max(0,Array.IndexOf(bones,roots[g]));
        for(int b=0;b<bones.Length;b++)for(int g=1;g<roots.Length;g++)
            if(bones[b]&&bones[b].IsChildOf(roots[g])){group[b]=g;break;}
        int neckIndex=Array.IndexOf(bones,neck);
        if(neckIndex<0)neckIndex=rootIndex[0];
        int headGroup=roots.Length-1;
        var p=src.vertices;var n=src.normals;var uv=src.uv;var weights=src.boneWeights;
        var pos=new List<Vector3>();var normals=new List<Vector3>();var tex=new List<Vector2>();var bw=new List<BoneWeight>();
        var faces=new List<int>[src.subMeshCount+1];
        for(int i=0;i<faces.Length;i++)faces[i]=new List<int>();
        var index=new Dictionary<(int,int),int>();
        var edges=new Dictionary<(int,int),(int Group,int A,int B)>();
        var borders=new List<(int Group,int A,int B)>();
        int[] owner=new int[p.Length];var sum=new float[roots.Length];
        for(int i=0;i<p.Length;i++){
            var w=weights[i];Array.Clear(sum,0,sum.Length);
            sum[group[w.boneIndex0]]+=w.weight0;sum[group[w.boneIndex1]]+=w.weight1;
            sum[group[w.boneIndex2]]+=w.weight2;sum[group[w.boneIndex3]]+=w.weight3;
            for(int g=1;g<roots.Length;g++)if(sum[g]>sum[owner[i]])owner[i]=g;
        }
        int Copy(int i,int g){
            if(index.TryGetValue((i,g),out int v))return v;
            v=pos.Count;index[(i,g)]=v;pos.Add(p[i]);normals.Add(n.Length>i?n[i]:Vector3.up);tex.Add(uv.Length>i?uv[i]:Vector2.zero);
            var w=weights[i];var edited=w;
            int Keep(int b)=>group[b]==g?b:g==0 && group[b]==headGroup?neckIndex:rootIndex[g];
            edited.boneIndex0=Keep(w.boneIndex0);edited.boneIndex1=Keep(w.boneIndex1);
            edited.boneIndex2=Keep(w.boneIndex2);edited.boneIndex3=Keep(w.boneIndex3);bw.Add(edited);
            return v;
        }
        void Edge(int a,int b,int g){
            var key=(Mathf.Min(a,b),Mathf.Max(a,b));
            if(edges.TryGetValue(key,out var other)){
                if(other.Group!=g){borders.Add(other);borders.Add((g,a,b));}
                edges.Remove(key);
            }else edges.Add(key,(g,a,b));
        }
        for(int sub=0;sub<src.subMeshCount;sub++){
            var tris=src.GetTriangles(sub);
            for(int t=0;t<tris.Length;t+=3){
                int a=tris[t],b=tris[t+1],c=tris[t+2];
                int g=owner[b]==owner[c]?owner[b]:owner[a];
                faces[sub].Add(Copy(a,g));faces[sub].Add(Copy(b,g));faces[sub].Add(Copy(c,g));
                Edge(a,b,g);Edge(b,c,g);Edge(c,a,g);
            }
        }
        foreach(var e in borders){
            int limb=e.Group==0?(owner[e.A]!=0?owner[e.A]:owner[e.B]):e.Group;
            if(limb==0)continue;
            int v=pos.Count;
            pos.Add(skin.transform.InverseTransformPoint(roots[limb].position));normals.Add(Vector3.up);tex.Add(Vector2.zero);
            bw.Add(new BoneWeight{boneIndex0=e.Group==0 && limb==headGroup?neckIndex:rootIndex[e.Group],weight0=1});
            var cap=faces[faces.Length-1];cap.Add(Copy(e.B,e.Group));cap.Add(Copy(e.A,e.Group));cap.Add(v);
        }
        var mesh=new Mesh{name=src.name+" sections",indexFormat=UnityEngine.Rendering.IndexFormat.UInt32};
        mesh.SetVertices(pos);mesh.SetNormals(normals);mesh.SetUVs(0,tex);mesh.bindposes=src.bindposes;mesh.boneWeights=bw.ToArray();
        mesh.subMeshCount=faces.Length;
        for(int i=0;i<faces.Length;i++)mesh.SetTriangles(faces[i],i);
        mesh.bounds=src.bounds;
        return mesh;
    }
}
