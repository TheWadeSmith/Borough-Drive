using UnityEngine;

[System.Flags]
internal enum VehicleLampState : byte
{
    Off=0, Brake=1, Left=2, Right=4, Head=8, Reverse=16, Flash=32,
}

// Lens centers and shell ranges measured from the shipped body meshes and supplier atlases.
// Positions are already in baked vehicle-local metres, including each model's length/height.
internal static class VehicleLampGeometry
{
    readonly struct Lamps
    {
        public readonly string model;
        public readonly Vector3 left,right;
        public readonly Vector4 zones;
        public Lamps(string model,Vector3 left,Vector3 right,float front,float rear,bool separateRearTurn)
        {
            this.model=model;this.left=left;this.right=right;
            zones=new Vector4(front,rear,separateRearTurn?1:0,1);
        }
    }
    static readonly Lamps[] fleet={
        new Lamps("Sedan",new Vector3(-0.6320f,0.6880f,2.2923f),new Vector3(0.6320f,0.6880f,2.2923f),2.0439f,-2.0850f,false),
        new Lamps("Minari",new Vector3(-0.5600f,0.5360f,2.0214f),new Vector3(0.5600f,0.5360f,2.0214f),1.7651f,-1.8638f,false),
        new Lamps("LuxSport",new Vector3(-0.6560f,0.6080f,2.2365f),new Vector3(0.6560f,0.6080f,2.2365f),1.9033f,-2.1046f,false),
        new Lamps("Stepvan",new Vector3(-0.8560f,0.9680f,2.3009f),new Vector3(0.8560f,0.9680f,2.3009f),2.1484f,-2.8910f,false),
        new Lamps("Van",new Vector3(-0.7200f,0.8640f,2.1228f),new Vector3(0.7200f,0.8640f,2.1228f),1.8627f,-2.2926f,false),
        new Lamps("Phantom",new Vector3(-0.5360f,0.8160f,2.3792f),new Vector3(0.5360f,0.8160f,2.3792f),2.2110f,-2.3870f,true),
        new Lamps("SUV",new Vector3(-0.7120f,0.9760f,2.2404f),new Vector3(0.7120f,0.9760f,2.2404f),2.0209f,-1.5320f,false),
        new Lamps("Roadster",new Vector3(-0.7760f,0.6720f,1.9276f),new Vector3(0.7760f,0.6720f,1.9276f),1.6727f,-2.1163f,false),
        new Lamps("PoliceCar",new Vector3(-0.8240f,0.7760f,2.5443f),new Vector3(0.8240f,0.7760f,2.5443f),2.1452f,-2.2831f,false),
    };
    static readonly Texture2D[] masks=new Texture2D[fleet.Length];
    static readonly int Mask=Shader.PropertyToID("_Lamps"),Zones=Shader.PropertyToID("_BDLampZones");
    static readonly int State=Shader.PropertyToID("_BDBrakeTurn"),Reverse=Shader.PropertyToID("_BDReverse");
    static Texture2D MaskAt(int model)=>masks[model]?masks[model]:masks[model]=Resources.Load<Texture2D>("VehicleLampMasks/"+fleet[model].model);
    public static void Bind(int model,Material material)
    {
        if(!material.HasProperty(Mask))return;
        var mask=MaskAt(model);
        material.SetTexture(Mask,mask);
        material.SetVector(Zones,mask?fleet[model].zones:Vector4.zero);
        SetState(material,VehicleLampState.Off);
    }
    public static void Bind(int model,MaterialPropertyBlock props)
    {
        var mask=MaskAt(model);
        props.SetTexture(Mask,mask?mask:Texture2D.blackTexture);
        props.SetVector(Zones,mask?fleet[model].zones:Vector4.zero);
        SetState(props,VehicleLampState.Off);
    }
    static Vector4 Pack(VehicleLampState lamps)
    {
        // A negative turn channel means the selected indicator is in its dark phase.
        int phase=(lamps&VehicleLampState.Flash)!=0?1:-1;
        return new Vector4((lamps&VehicleLampState.Brake)!=0?1:0,
            (lamps&VehicleLampState.Left)!=0?phase:0,(lamps&VehicleLampState.Right)!=0?phase:0,
            (lamps&VehicleLampState.Head)!=0?1:0);
    }
    public static void SetState(Material material,VehicleLampState lamps)
    {
        if(!material.HasProperty(State))return;
        material.SetVector(State,Pack(lamps));
        material.SetFloat(Reverse,(lamps&VehicleLampState.Reverse)!=0?1:0);
    }
    public static void SetState(MaterialPropertyBlock props,VehicleLampState lamps)
    {
        props.SetVector(State,Pack(lamps));
        props.SetFloat(Reverse,(lamps&VehicleLampState.Reverse)!=0?1:0);
    }
    public static void HeadBeam(int model,Transform root,int side,out Vector3 origin,out Vector3 direction)
    {
        var lamps=fleet[model];
        var anchor=(side==0?lamps.left:lamps.right)+Vector3.forward*.035f;
        origin=root.TransformPoint(anchor);
        direction=root.TransformDirection(Quaternion.Euler(3.5f,side==0?-1.4f:1.4f,0)*Vector3.forward);
    }
}
