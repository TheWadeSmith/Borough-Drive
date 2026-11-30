using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

// The vendor model faces +Z before its traffic prefab rotation. Its tail blades share
// the body mesh, so split those triangles at bake time and retain their UVs/materials.
public static class HelicopterBaker {
    const string Folder="Assets/Resources/Fleet/";
    public static void Ensure(CityFleet fleet){
        int slot=CityAircraft.Helicopter;
        if(fleet.aircraft.Length>slot && fleet.aircraft[slot])return;
        var prefab=AssetDatabase.LoadAssetAtPath<GameObject>(Folder+"Helicopter.prefab");
        if(!prefab)prefab=Bake();
        Array.Resize(ref fleet.aircraft,CityFleet.AircraftNames.Length);
        fleet.aircraft[slot]=prefab;
        EditorUtility.SetDirty(fleet);AssetDatabase.SaveAssets();
    }
    static GameObject Bake(){
        var source=AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Pack/Traffic/Prefab/Helicopter.prefab");
        var root=new GameObject("Helicopter");
        try{
            var model=UnityEngine.Object.Instantiate(source,root.transform,false);
            model.name="Airframe";
            var filter=model.GetComponent<MeshFilter>();
            var original=filter.sharedMesh;
            var body=UnityEngine.Object.Instantiate(original);
            var tail=UnityEngine.Object.Instantiate(original);
            var vertices=original.vertices;
            bool BladeVertex(int i){
                var point=source.transform.TransformPoint(vertices[i]);
                return point.x < -2.65f && point.z < -.115f && point.z > -.15f;
            }
            int blades=0;
            for(int sub=0;sub<original.subMeshCount;sub++){
                var indices=original.GetTriangles(sub);
                var skin=new List<int>();var rotor=new List<int>();
                for(int i=0;i<indices.Length;i+=3){
                    bool isBlade=BladeVertex(indices[i])&&BladeVertex(indices[i+1])&&BladeVertex(indices[i+2]);
                    var group=isBlade?rotor:skin;
                    group.Add(indices[i]);group.Add(indices[i+1]);group.Add(indices[i+2]);
                }
                blades+=rotor.Count;
                body.SetTriangles(skin,sub);tail.SetTriangles(rotor,sub);
            }
            if(blades==0)throw new InvalidOperationException("Missing helicopter tail rotor geometry.");
            AssetDatabase.CreateAsset(body,Folder+"HelicopterBody.asset");
            AssetDatabase.CreateAsset(tail,Folder+"HelicopterTail.asset");filter.sharedMesh=body;
            model.transform.localRotation=Quaternion.identity;model.transform.localScale*=2.35f;
            var pivot=new GameObject("TailRotor").transform;pivot.SetParent(root.transform,false);
            pivot.localPosition=new Vector3(.13f,.84f,-2.76f)*2.35f;
            var blade=new GameObject("Tail blades");blade.transform.SetParent(pivot,false);
            blade.transform.localPosition=-pivot.localPosition;blade.transform.localScale=model.transform.localScale;
            blade.AddComponent<MeshFilter>().sharedMesh=tail;
            blade.AddComponent<MeshRenderer>().sharedMaterials=model.GetComponent<MeshRenderer>().sharedMaterials;
            model.transform.Find("Rotor").name="PropTop";
            return PrefabUtility.SaveAsPrefabAsset(root,Folder+"Helicopter.prefab");
        }finally{UnityEngine.Object.DestroyImmediate(root);}
    }
}
