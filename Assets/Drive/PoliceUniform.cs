using System.Collections.Generic;
using UnityEngine;

// Garments share the actor's original skinned meshes and bones at every LOD.
internal sealed class PoliceUniform
{
    static readonly Dictionary<string,Material> materials=new();
    readonly List<(SkinnedMeshRenderer skin,Material[] before,Material[] uniform)> changes=new();

    internal static string Garment(string material,bool frontal){
        if(material.Contains("csl_tshirt_00f"))return frontal?"BaseLayer":"ShirtF";
        if(material.Contains("csl_tshirt_00m"))return frontal?"BaseLayer":"ShirtM";
        if(material.Contains("csl_shirtopenrolled_00f"))return "OvershirtF";
        if(material.Contains("csl_shirtopenrolled_00m"))return "OvershirtM";
        if(material.Contains("csl_pants_00f"))return "TrousersF";
        if(material.Contains("csl_pants_00m"))return "TrousersM";
        if(material.Contains("csl_shoe_01"))return "Shoes";
        return null;
    }
    internal PoliceUniform(SkinnedMeshRenderer[] skins){
        foreach(var skin in skins){
            bool frontal=skin.name.Contains("_frontal")||(skin.sharedMesh&&skin.sharedMesh.name.Contains("_frontal"));
            var before=skin.sharedMaterials;
            Material[] dressed=null;
            for(int i=0;i<before.Length;i++){
                if(!before[i])continue;
                string key=Garment(before[i].name,frontal);
                if(key==null)continue;
                if(!materials.TryGetValue(key,out var garment)){
                    garment=Resources.Load<Material>("PoliceUniforms/"+key);
                    materials[key]=garment;
                    if(!garment)Debug.LogWarning("Missing police uniform material "+key+"; using the original garment.");
                }
                if(!garment)continue;
                dressed??=(Material[])before.Clone();
                dressed[i]=garment;
            }
            if(dressed==null)continue;
            skin.sharedMaterials=dressed;
            changes.Add((skin,before,dressed));
        }
    }
    internal void Restore(){
        foreach(var entry in changes){
            if(!entry.skin)continue;
            // A ragdoll can acquire a seam submesh after skinning. Leave its current slots intact.
            var current=entry.skin.sharedMaterials;
            int count=Mathf.Min(current.Length,entry.before.Length);
            for(int i=0;i<count;i++){
                if(entry.before[i]!=entry.uniform[i]&&current[i]==entry.uniform[i])current[i]=entry.before[i];
            }
            entry.skin.sharedMaterials=current;
        }
    }
}
