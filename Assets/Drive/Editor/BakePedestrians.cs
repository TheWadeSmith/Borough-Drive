using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.AI;

public static class BakePedestrians
{
    [MenuItem("Borough Drive/Bake pedestrian navigation")]
    public static void Bake()
    {
        Bake(false);
    }
    [MenuItem("Borough Drive/Bake Frederick navigation")]
    public static void Frederick(){Bake(true);}
    static void Bake(bool frederick)
    {
        BakeAt(frederick?"Assets/Drive/Editor/FrederickWalks.bytes":"Assets/Drive/Editor/PedestrianWalks.bytes",
            frederick?"Assets/Resources/Frederick/WalkingDistrict.asset":"Assets/Resources/WalkingDistrict.asset",
            frederick?"Frederick":"Financial District",true);
    }
    public static void BakeAt(string input,string path,string name,bool includeOutfits)
    {
        using var r=new BinaryReader(File.OpenRead(input));
        var nav=DistrictNavigation.Build(r,out var destinations);
        var asset=AssetDatabase.LoadAssetAtPath<PedestrianDistrict>(path);
        if(!asset){asset=ScriptableObject.CreateInstance<PedestrianDistrict>();AssetDatabase.CreateAsset(asset,path);}
        if(asset.nav)UnityEngine.Object.DestroyImmediate(asset.nav,true);
        nav.name=name+" pedestrian NavMesh";AssetDatabase.AddObjectToAsset(nav,asset);
        asset.nav=nav;asset.destinations=destinations;
        string[] outfits={"01f_01","01m_01","02f_01","02m_01","01f_02","01m_02","02f_02","02m_02","01f_03","01m_03","02f_03","02m_03"};
        asset.outfits=new GameObject[includeOutfits?outfits.Length:0];
        for(int i=0;i<asset.outfits.Length;i++){
            var person=AssetDatabase.LoadAssetAtPath<GameObject>("Assets/npc_casual_set_00/Prefabs/npc_csl_00_character_"+outfits[i]+".prefab");
            if(!person||person.GetComponentInChildren<Animator>()==null)throw new Exception("Missing supplied character "+outfits[i]);
            asset.outfits[i]=person;
        }
        EditorUtility.SetDirty(asset);AssetDatabase.SaveAssets();
        Debug.Log("Pedestrian NavMesh baked, "+destinations.Length+" reachable anchor samples and "+outfits.Length+" outfits.");
    }
}

