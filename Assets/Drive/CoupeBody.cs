using UnityEngine;

public sealed class CoupeBody
{
    public readonly Transform[] wheels=new Transform[4];
    public readonly Transform door,passengerDoor;
    public readonly CarSpatter Spatter=new();
    readonly Transform root;
    public Renderer Shell=>panels[0];
    public void ShowVehicle(bool show){if(root.gameObject.activeSelf!=show)root.gameObject.SetActive(show);}
    readonly Material[] finishes;
    readonly Renderer[] panels=new Renderer[3];
    public static readonly string[] PaintNames={"Tangerine","Harbor teal","Midnight blue","Racing green","Carmine","Pearl","Graphite","Buttercup","Lilac"};
    static readonly string[] Finishes={"E88642","5AAEAE","426891","44826F","BD514E","E5E3D7","454B56","E2BB53","B39BC8"};
    public static Color PaintColor(int index){ColorUtility.TryParseHtmlString("#"+Finishes[index],out var value);return value;}
    public static float RoofHeight(int type)=>CityFleet.Current.vehicles[type].roof;
    public static Vector3 SeatAnchor(int type,int side){
        var spec=CityFleet.Road(type);var entry=spec.Entry(side);
        float floor=type==3?.49f:type==4?.35f:type==6?.28f:.14f;
        return new Vector3(side*spec.bounds.extents.x*.44f,floor,entry.z+.09f);
    }
    public CoupeBody(Transform parent,int type=0){
        var vehicle=CityFleet.Road(type);
        root=new GameObject("Vehicle bodywork").transform;root.SetParent(parent,false);
        TireContact.Attach(root,DriveCar.LengthScale(type));
        finishes=System.Array.ConvertAll(vehicle.materials,m=>new Material(m));
        foreach(var material in finishes)VehicleLampGeometry.Bind(type,material);
        SetPaint(0);
        panels[0]=Part(type<DriveCar.Models.Length?DriveCar.Models[type]:"PoliceCar",vehicle.shell,Vector3.zero);
        panels[1]=Part("Driver door",vehicle.leftDoor,vehicle.leftHinge);
        panels[2]=Part("Passenger door",vehicle.rightDoor,vehicle.rightHinge);
        door=panels[1].transform;passengerDoor=panels[2].transform;
        for(int i=0;i<4;i++)wheels[i]=Part("Wheel "+i,vehicle.wheels[i],vehicle.wheelCenters[i]).transform;
        foreach(var panel in panels)Spatter.Register(root,panel);
    }
    Renderer Part(string label,Mesh mesh,Vector3 pivot){
        var obj=new GameObject(label);obj.transform.SetParent(root,false);obj.transform.localPosition=pivot;
        obj.AddComponent<MeshFilter>().sharedMesh=mesh;var renderer=obj.AddComponent<MeshRenderer>();
        renderer.sharedMaterials=finishes;return renderer;
    }
    public void SetPaint(int index){foreach(var m in finishes)if(m.HasProperty("_BodyTint"))m.SetColor("_BodyTint",PaintColor(index));}
    internal void SetLamps(VehicleLampState lamps){
        foreach(var m in finishes)VehicleLampGeometry.SetState(m,lamps);
    }
    public void SetWear(Vector4 dents,Vector4 flats,bool burning){foreach(var m in finishes){m.SetFloat("_BDWrecked",burning?1:0);m.SetVector("_Dents",dents);m.SetVector("_Flats",flats);}}
    public void Dispose(){root.gameObject.SetActive(false);Object.Destroy(root.gameObject);foreach(var m in finishes)Object.Destroy(m);}
}
