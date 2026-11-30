using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

// Bake only the presentation geometry. The city owns physics, traffic and seat authority.
public static class FleetMeshBaker
{
    const string Pack="Assets/AllStarCharacterLibrary/";
    const string Dest="Assets/Resources/Fleet/";
    public static readonly string[] Sources={"Sedan","Minari","LuxSport","Stepvan","Van","Phantom","SUV","Roadster","PoliceCar"};
    static readonly string[] Wheels={"WheelFL","WheelFR","WheelBL","WheelBR"};

    [MenuItem("Borough Drive/Bake collection vehicles and drivers")]
    public static void Bake(){
        var fleet=AssetDatabase.LoadAssetAtPath<CityFleet>(Dest+"CityFleet.asset");
        fleet.vehicles=Sources.Select(BakeRoad).ToArray();
        FleetPanelBaker.Bake();
        FleetSteeringBaker.MarkWheels();
        fleet.aircraft=new GameObject[CityAircraft.Helicopter];
        for(int i=0;i<fleet.aircraft.Length;i++){
            var src=AssetDatabase.LoadAssetAtPath<GameObject>(Pack+"Prefabs/"+CityFleet.AircraftNames[i]+".prefab");
            var clone=UnityEngine.Object.Instantiate(src);
            try{
                foreach(var c in clone.GetComponentsInChildren<Component>(true).Reverse())
                    if(c && !(c is Transform || c is Renderer || c is MeshFilter || c is Animator))UnityEngine.Object.DestroyImmediate(c);
                foreach(var tr in clone.GetComponentsInChildren<Transform>(true)){
                    if(tr.name.Contains("BodyLores")||tr.name.Contains("BodyWindowed")||tr.name=="Collision"||tr.name=="WheelRamp")tr.gameObject.SetActive(false);
                }
                if(CityFleet.AircraftNames[i]=="Paramotor"){
                    // The supplied prefab contains a dangling material reference. Its matching atlas is shipped in Models/Vehicles/Paraglider.
                    var fabric=AssetDatabase.LoadAssetAtPath<Material>(Pack+"Models/Vehicles/Paraglider/Materials/Paraglider.mat");
                    foreach(var renderer in clone.GetComponentsInChildren<Renderer>(true)){
                        var mats=renderer.sharedMaterials;
                        for(int k=0;k<mats.Length;k++)if(!mats[k])mats[k]=fabric;
                        renderer.sharedMaterials=mats;
                    }
                }
                clone.transform.SetPositionAndRotation(Vector3.zero,Quaternion.identity);
                fleet.aircraft[i]=PrefabUtility.SaveAsPrefabAsset(clone,Dest+CityFleet.AircraftNames[i]+".prefab");
            }finally{UnityEngine.Object.DestroyImmediate(clone);}
        }
        HelicopterBaker.Ensure(fleet);
        fleet.host=AssetDatabase.LoadAssetAtPath<GameObject>(Pack+"Characters/Tommy/Tommy.FBX");
        fleet.guest=AssetDatabase.LoadAssetAtPath<GameObject>(Pack+"Characters/Meagan/Megan.FBX");
        EditorUtility.SetDirty(fleet);AssetDatabase.SaveAssets();
        BakeCityAssets.BakePlayerGaits();
    }

    sealed class Part {
        public MeshFilter filter;
        public int group;
        public int[] slots;
    }
    static CityFleet.Vehicle BakeRoad(string name){
        var src=AssetDatabase.LoadAssetAtPath<GameObject>(Pack+"Prefabs/"+name+".prefab");
        var root=src.transform;
        var nodes=root.GetComponentsInChildren<Transform>(true);
        Transform Find(string key)=>nodes.First(t=>t.name==key&&t.gameObject.activeSelf);
        Vector3 Local(Transform t)=>root.InverseTransformPoint(t.position);
        var wheels=Wheels.Select(Find).ToArray();
        var left=Find("DoorL");var right=Find("DoorR");
        var v=new CityFleet.Vehicle{wheelCenters=wheels.Select(Local).ToArray(),leftHinge=Local(left),rightHinge=Local(right),
            entry=Local(Find("EnterL")),passengerEntry=Local(Find("EnterR"))};
        var materials=new List<Material>();
        var parts=new List<Part>();
        foreach(var mf in root.GetComponentsInChildren<MeshFilter>()){
            var r=mf.GetComponent<MeshRenderer>();
            if(!r||!r.enabled||!mf.sharedMesh||mf.name=="Collision"||mf.name=="WheelRamp")continue;
            int wheel=Array.FindIndex(wheels,t=>mf.transform.IsChildOf(t));
            int group=wheel>=0?4+wheel:mf.transform.IsChildOf(left)?1:mf.transform.IsChildOf(right)?2:0;
            var srcMats=r.sharedMaterials;
            var slots=new int[mf.sharedMesh.subMeshCount];
            for(int k=0;k<slots.Length;k++){
                var mat=srcMats[Math.Min(k,srcMats.Length-1)];
                if(!mat&&name=="PoliceCar")mat=AssetDatabase.LoadAssetAtPath<Material>(Pack+"Models/Vehicles/PoliceCar/Materials/PoliceCar.mat");
                if(!mat)throw new InvalidOperationException(name+" missing material on "+mf.name);
                if(!materials.Contains(mat))materials.Add(mat);
                slots[k]=materials.IndexOf(mat);
            }
            parts.Add(new Part{filter=mf,group=group,slots=slots});
        }
        Mesh Build(string label,int group,Vector3 pivot){
            string path=Dest+"Collection-"+name+"-"+label+".asset";
            var mesh=AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if(!mesh){mesh=new Mesh();AssetDatabase.CreateAsset(mesh,path);}else mesh.Clear();
            mesh.indexFormat=IndexFormat.UInt32;
            var vs=new List<Vector3>();var ns=new List<Vector3>();var uv=new List<Vector2>();var rest=new List<Vector3>();var flags=new List<Color>();
            var tris=materials.Select(_=>new List<int>()).ToArray();
            foreach(var part in parts){
                if(group>=0&&group!=part.group)continue;
                var f=part.filter;var source=f.sharedMesh;var m=root.worldToLocalMatrix*f.transform.localToWorldMatrix;
                var normal=m.inverse.transpose;int offset=vs.Count;var pos=source.vertices;var norms=source.normals;var tex=source.uv;
                for(int i=0;i<pos.Length;i++){
                    var at=m.MultiplyPoint3x4(pos[i]);vs.Add(at-pivot);rest.Add(at);ns.Add(normal.MultiplyVector(norms[i]).normalized);
                    uv.Add(i<tex.Length?tex[i]:Vector2.zero);flags.Add(new Color(0,0,part.group<4?1:0,1));
                }
                for(int k=0;k<part.slots.Length;k++)foreach(int idx in source.GetTriangles(k))tris[part.slots[k]].Add(offset+idx);
            }
            mesh.SetVertices(vs);mesh.SetNormals(ns);mesh.SetUVs(0,uv);mesh.SetUVs(1,rest);mesh.SetColors(flags);
            mesh.subMeshCount=tris.Length;for(int k=0;k<tris.Length;k++)mesh.SetTriangles(tris[k],k,false);
            mesh.RecalculateBounds();EditorUtility.SetDirty(mesh);return mesh;
        }
        v.shell=Build("Body",0,Vector3.zero);v.leftDoor=Build("DriverDoor",1,v.leftHinge);v.rightDoor=Build("PassengerDoor",2,v.rightHinge);
        for(int i=0;i<4;i++)v.wheels[i]=Build(Wheels[i],4+i,v.wheelCenters[i]);
        v.combined=Build("Traffic",-1,Vector3.zero);v.bounds=v.combined.bounds;v.roof=v.bounds.max.y;
        v.materials=materials.Select((mat,index)=>{
            if(mat.shader.name.Contains("Window")||mat.renderQueue>=3000)return mat;
            var path=Dest+"Collection-"+name+"-"+index+".mat";
            var copy=AssetDatabase.LoadAssetAtPath<Material>(path);
            var shader=Shader.Find("Borough/Collection body");
            if(!shader)throw new InvalidOperationException("Collection body shader is missing");
            if(!copy){copy=new Material(shader);AssetDatabase.CreateAsset(copy,path);}else copy.shader=shader;
            var atlas=AssetDatabase.LoadAssetAtPath<Texture2D>(Pack+"Models/Vehicles/"+name+"/"+name+".tga");
            copy.mainTexture=atlas?atlas:mat.mainTexture;
            copy.SetFloat("_Paintable",mat.shader.name.Contains("CarColor")?1:0);
            copy.SetColor("_BaseColor",mat.HasProperty("_Color")?mat.color:Color.white);
            EditorUtility.SetDirty(copy);return copy;
        }).ToArray();
        return v;
    }
}
