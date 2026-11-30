using UnityEngine;

public sealed class LimbCutMeshes : ScriptableObject
{
    public Mesh[] original, separated,headOnly;
    public Material seam;
    public bool includesHead;
    static LimbCutMeshes library;
    public static void Apply(SkinnedMeshRenderer skin,bool singleHead){
        if(!library)library=Resources.Load<LimbCutMeshes>("LimbCutMeshes");
        if(!library)return;
        int i=System.Array.IndexOf(library.original,skin.sharedMesh);
        if(i<0)i=System.Array.IndexOf(library.headOnly,skin.sharedMesh);
        if(i<0)return;
        skin.sharedMesh=singleHead?library.headOnly[i]:library.separated[i];
        var materials=skin.sharedMaterials;
        System.Array.Resize(ref materials,skin.sharedMesh.subMeshCount);
        materials[materials.Length-1]=library.seam;
        skin.sharedMaterials=materials;
        skin.localBounds=new Bounds(Vector3.zero,Vector3.one*80);
    }
}
