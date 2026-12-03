using UnityEngine;

public static class TrafficBody
{
    static readonly int[] mix={7,3,1,4,5,2,6,0};
    // The ambient roster reserves these NPC drivers for routine and dispatched patrols.
    internal static bool PatrolDriver(int slot)=>slot%13==0;
    public static int Model(int slot,ulong district)=>(PatrolDriver(slot)?8:mix[(slot+(int)(district%8))%mix.Length]);
    public static int Paint(int slot,ulong district){
        int model=Model(slot,district);
        if(model==8)return 2;
        if(model==5)return 7;
        if(model==4)return slot%3==0?6:5;
        return (slot*5+slot/8*2+(int)(district%9)+2)%CoupeBody.PaintNames.Length;
    }
    public static float Height(int model)=>Mathf.Max(.9f,CoupeBody.RoofHeight(model)-.24f);
    public static void FitCollider(BoxCollider box,int model){
        var b=CityFleet.Road(model).bounds;
        box.center=b.center+Vector3.up*.09f;box.size=new Vector3(b.size.x*.94f,b.size.y-.18f,b.size.z*.98f);
    }
    public static Mesh MeshFor(int model)=>CityFleet.Road(model).combined;
}
