using System.IO;
using UnityEditor;
using UnityEngine;

public static class StreetArsenalBaker
{
    public static void BakeAndBuild(){
        const string root="Assets/Animated FPS Weapons Part 1/";
        const string path="Assets/Resources/StreetArsenal.asset";
        var bank=AssetDatabase.LoadAssetAtPath<StreetArsenal>(path);
        if(!bank){bank=ScriptableObject.CreateInstance<StreetArsenal>();AssetDatabase.CreateAsset(bank,path);}
        var names=StreetArsenal.AssetNames;
        bank.models=new GameObject[names.Length];bank.reports=new AudioClip[names.Length];bank.reloads=new AudioClip[names.Length];
        for(int i=0;i<names.Length;i++){
            string name=names[i],audio=root+"Audio/"+name+"/";
            bank.models[i]=AssetDatabase.LoadAssetAtPath<GameObject>(root+"Pickable Items/Weapons/Prefabs/"+name+".prefab");
            bank.reports[i]=AssetDatabase.LoadAssetAtPath<AudioClip>(audio+"fire.wav");
            if(!bank.models[i]||!bank.reports[i])throw new FileNotFoundException(name);
            foreach(var f in Directory.GetFiles(audio,"reload*.wav")){
                bank.reloads[i]=AssetDatabase.LoadAssetAtPath<AudioClip>(f.Replace('\\','/'));break;
            }
            var model=Object.Instantiate(bank.models[i]);
            var mf=model.GetComponentInChildren<MeshFilter>();
            var bounds=mf.GetComponent<Renderer>().bounds;
            var points=mf.sharedMesh.vertices;
            // Report the height of either end to verify the imported orientation.
            var plus=Vector3.zero;var minus=Vector3.zero;int np=0,nm=0;
            int axis=bounds.size.x>bounds.size.z?0:2;
            foreach(var vert in points){
                var p=mf.transform.TransformPoint(vert);
                if(p[axis]>bounds.max[axis]-bounds.size[axis]*.08f){plus+=p;np++;}
                if(p[axis]<bounds.min[axis]+bounds.size[axis]*.08f){minus+=p;nm++;}
            }
            Debug.Log("ARSENAL_MODEL "+name+" bounds "+bounds+" axis "+axis+" positive "+plus/Mathf.Max(1,np)+" negative "+minus/Mathf.Max(1,nm));
            Object.DestroyImmediate(model);
        }
        bank.explosion=AssetDatabase.LoadAssetAtPath<GameObject>(root+"Particles/ProjectileExplosion.prefab");
        bank.flame=AssetDatabase.LoadAssetAtPath<Material>(root+"Particles/Materials/Flame.mat");
        if(!bank.explosion||!bank.flame)throw new FileNotFoundException("Launcher fire effects");
        bank.burst=AssetDatabase.LoadAssetAtPath<AudioClip>(root+"Audio/explosion_01.wav");
        EditorUtility.SetDirty(bank);AssetDatabase.SaveAssets();
        LimbCutBaker.Bake();
        BuildDrive.WindowsBuild();
    }
}
