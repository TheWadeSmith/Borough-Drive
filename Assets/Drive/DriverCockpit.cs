using UnityEngine;
using System.Collections.Generic;

public class DriverCockpit
{
    public readonly Transform root;
    Transform roadNeedle,engineNeedle;
    Renderer shell;
    int model;
    readonly MaterialPropertyBlock steering=new();
    // Centers of the steering wheels in the nine collection meshes, in vehicle space.
    public static readonly Vector3[] WheelCenters={
        new(-.415f,.857f,.515f),new(-.339f,.755f,.422f),new(-.360f,.857f,.213f),
        new(-.520f,1.455f,1.389f),new(-.429f,1.167f,1.199f),new(-.387f,1.100f,.258f),
        new(-.426f,1.196f,.384f),new(-.408f,.857f,-.119f),new(-.387f,1.100f,.366f)};
    public static Vector3 Eye(int type)=>WheelCenters[type]+new Vector3(0,.29f,-.52f);
    public void FitModel(int type,Renderer vehicleShell=null){
        model=type;root.localPosition=WheelCenters[type]-new Vector3(-.35f,.985f,.105f);
        if(vehicleShell){shell=vehicleShell;return;}
        var body=root.parent.Find("Vehicle bodywork/"+(type<DriveCar.Models.Length?DriveCar.Models[type]:"PoliceCar"));
        shell=body?body.GetComponent<Renderer>():root.parent.GetComponent<Renderer>();
    }
    Material dash,needle;
    public DriverCockpit(Transform parent){
        root=new GameObject("Driver cockpit").transform;root.SetParent(parent,false);
        Material Mat(string hex,float glow=0){
            ColorUtility.TryParseHtmlString("#"+hex,out var c);var m=new Material(Resources.Load<Shader>("Enamel")){color=c};m.SetFloat("_Emit",glow);return m;
        }
        dash=Mat("394446",.045f);needle=Mat("F4A253",.5f);
        Block("Instrument binnacle",root,new Vector3(-.35f,1.033f,.421f),new Vector3(.615f,.243f,.164f),dash);
        // Bare front face at z- faces the driver sitting at negative z.
        var face=new GameObject("Instrument glass").transform;face.SetParent(root,false);face.localPosition=new Vector3(-.35f,1.034f,.330f);
        float w=.586f,h=.216f;
        var mesh=new Mesh{vertices=new[]{new Vector3(-w/2,-h/2,0),new Vector3(-w/2,h/2,0),new Vector3(w/2,h/2,0),new Vector3(w/2,-h/2,0)},uv=new[]{Vector2.zero,Vector2.up,Vector2.one,Vector2.right},triangles=new[]{0,1,2,0,2,3}};
        mesh.RecalculateNormals();face.gameObject.AddComponent<MeshFilter>().sharedMesh=mesh;
        face.gameObject.AddComponent<MeshRenderer>().sharedMaterial=new Material(Resources.Load<Shader>("PrintedSign")){mainTexture=Resources.Load<Texture2D>("Instruments")};
        Transform Pointer(float x){
            var pivot=new GameObject("Instrument pointer").transform;pivot.SetParent(face,false);pivot.localPosition=new Vector3(x*w,(.5f-160/304f)*h,-.003f);
            Block("Amber needle",pivot,new Vector3(0,.033f,0),new Vector3(.006f,.070f,.003f),needle);return pivot;
        }
        roadNeedle=Pointer(205/768f-.5f);engineNeedle=Pointer(563/768f-.5f);
        foreach(Transform t in root.GetComponentsInChildren<Transform>())t.gameObject.layer=2;
        root.gameObject.SetActive(false);
    }
    static Transform Block(string name,Transform parent,Vector3 pos,Vector3 size,Material mat){
        var go=GameObject.CreatePrimitive(PrimitiveType.Cube);var collider=go.GetComponent<Collider>();collider.enabled=false;Object.Destroy(collider);go.name=name;
        var t=go.transform;t.SetParent(parent,false);t.localPosition=pos;t.localScale=size;go.GetComponent<Renderer>().sharedMaterial=mat;return t;
    }
    public void Dispose(){
        if(!root)return;
        var materials=new HashSet<Material>();var meshes=new HashSet<Mesh>();
        foreach(var renderer in root.GetComponentsInChildren<MeshRenderer>(true))materials.Add(renderer.sharedMaterial);
        foreach(var mf in root.GetComponentsInChildren<MeshFilter>(true)){
            if(mf.gameObject.name=="Instrument glass")meshes.Add(mf.sharedMesh);
        }
        root.gameObject.SetActive(false);Object.Destroy(root.gameObject);
        foreach(var m in materials)if(m)Object.Destroy(m);
        foreach(var m in meshes)if(m)Object.Destroy(m);
    }
    public void Tick(float steer,float mph,float rpm){
        if(shell){
            var p=WheelCenters[model];
            shell.GetPropertyBlock(steering);
            steering.SetVector("_BDSteering",new Vector4(p.x,p.y,p.z,-steer*4.2f*Mathf.Deg2Rad));
            shell.SetPropertyBlock(steering);
        }
        roadNeedle.localRotation=Quaternion.Euler(0,0,135-270*Mathf.Clamp01(mph/180));
        engineNeedle.localRotation=Quaternion.Euler(0,0,135-270*Mathf.Clamp01(rpm/8000));
    }
}



