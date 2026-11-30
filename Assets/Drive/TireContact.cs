using UnityEngine;
using UnityEngine.Rendering;

static class TireContact
{
    static Mesh volumes;
    static Material material;

    public static void Attach(Transform vehicle,float wheelbaseScale)
    {
        if(!volumes){
            var cube=Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            var boxes=new CombineInstance[4];
            for(int i=0;i<boxes.Length;i++){
                var center=new Vector3(i%2==0?-.798f:.798f,0,i<2?1.29f:-1.29f);
                boxes[i]=new CombineInstance{mesh=cube,transform=Matrix4x4.TRS(center,Quaternion.identity,new Vector3(.62f,.80f,.94f))};
            }
            volumes=new Mesh{name="Four tire contact volumes"};
            volumes.CombineMeshes(boxes);
            material=new Material(Resources.Load<Shader>("TireContact")){enableInstancing=true};
        }
        var go=new GameObject("Tire contact shadows");
        go.transform.SetParent(vehicle,false);
        go.transform.localScale=new Vector3(1,1,wheelbaseScale);
        go.AddComponent<MeshFilter>().sharedMesh=volumes;
        var renderer=go.AddComponent<MeshRenderer>();
        renderer.sharedMaterial=material;
        renderer.shadowCastingMode=ShadowCastingMode.Off;
        renderer.receiveShadows=false;
    }
}
