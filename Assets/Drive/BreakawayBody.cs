using UnityEngine;

// The replicated front/rear dent values drive the three panel stages. Only loose panels need a frame update.
public sealed class BreakawayBody : MonoBehaviour {
    static readonly string[] Names={"Hood","Front bumper","Rear bumper"};
    readonly Transform[] hinges=new Transform[3];
    readonly Renderer[] surfaces=new Renderer[3];
    readonly GameObject[] debris=new GameObject[3];
    readonly int[] stage=new int[3];
    Renderer baseline;
    MaterialPropertyBlock lampProperties;
    MeshFilter shell;
    Mesh original;
    CityFleet.Vehicle spec;
    Transform assembly;
    Rigidbody vehicle;
    Vector3 previous,velocity;
    float age;
    static Material metal,rubber;
    public bool HasSplit=>assembly;
    public int Stage(int index)=>stage[index];

    public void Bind(Renderer source,CityFleet.Vehicle model){
        ResetSurface();baseline=source;spec=model;
        shell=source?source.GetComponent<MeshFilter>():null;
        original=shell?shell.sharedMesh:null;
        vehicle=GetComponent<Rigidbody>();previous=transform.position;velocity=Vector3.zero;
    }
    static Material Hardware(ref Material cached,Color color){
        if(!cached)cached=new Material(Resources.Load<Shader>("Enamel")){color=color,hideFlags=HideFlags.HideAndDontSave};
        return cached;
    }
    void Block(string label,Vector3 at,Vector3 size,Material mat){
        var block=GameObject.CreatePrimitive(PrimitiveType.Cube);block.name=label;
        var collider=block.GetComponent<Collider>();collider.enabled=false;Destroy(collider);
        block.transform.SetParent(assembly,false);block.transform.localPosition=at;block.transform.localScale=size;
        block.GetComponent<Renderer>().sharedMaterial=mat;block.layer=2;
    }
    void Build(){
        assembly=new GameObject("Breakaway body panels").transform;assembly.SetParent(baseline.transform,false);
        shell.sharedMesh=original==spec.combined?spec.openTraffic:spec.openShell;
        var mats=baseline.sharedMaterials;
        var props=new MaterialPropertyBlock();baseline.GetPropertyBlock(props);
        for(int i=0;i<3;i++){
            var mesh=spec.breakaway[i];var b=mesh.bounds;
            var pivot=i==0?spec.hoodHinge:new Vector3(i==1?b.min.x+.09f:b.max.x-.09f,b.max.y-.04f,b.center.z);
            var hinge=new GameObject(Names[i]+" mount").transform;hinge.SetParent(assembly,false);hinge.localPosition=pivot;
            var piece=new GameObject(Names[i]);piece.layer=2;piece.transform.SetParent(hinge,false);piece.transform.localPosition=-pivot;
            piece.AddComponent<MeshFilter>().sharedMesh=mesh;
            var render=piece.AddComponent<MeshRenderer>();render.sharedMaterials=mats;render.SetPropertyBlock(props);
            hinges[i]=hinge;surfaces[i]=render;
        }
        var dark=Hardware(ref rubber,new Color(.055f,.063f,.065f));var alloy=Hardware(ref metal,new Color(.26f,.28f,.29f));
        var hood=spec.breakaway[0].bounds;var h=hood.size;var c=hood.center;
        float floor=hood.min.y-.24f;
        Block("Engine compartment",new Vector3(c.x,floor,c.z),new Vector3(h.x*.99f,.09f,h.z*.99f),dark);
        Block("Engine cover",new Vector3(c.x-.08f,floor+.10f,c.z),new Vector3(h.x*.48f,.13f,h.z*.58f),dark);
        Block("Battery",new Vector3(c.x+h.x*.33f,floor+.105f,c.z-h.z*.20f),new Vector3(h.x*.20f,.15f,h.z*.28f),rubber);
        Block("Radiator",new Vector3(c.x,floor+.07f,c.z+h.z*.37f),new Vector3(h.x*.78f,.14f,.09f),alloy);
        for(int i=0;i<4;i++)Block("Cover rib",new Vector3(c.x-.08f,floor+.17f,c.z+(i-1.5f)*h.z*.10f),new Vector3(h.x*.40f,.025f,.023f),alloy);
        for(int i=1;i<=2;i++){
            var bumper=spec.breakaway[i].bounds;
            Block("Bumper reinforcement",bumper.center+Vector3.forward*(i==1?-1:1)*(bumper.extents.z+.21f),
                new Vector3(bumper.size.x*.85f,Mathf.Min(.13f,bumper.size.y*.55f),.11f),alloy);
        }
    }
    internal void SyncRoadLamps(VehicleLampState lamps){
        // Local and peer panels share the live material instances. Traffic uses per-renderer state.
        if(!assembly||original!=spec.combined)return;
        var props=lampProperties??=new MaterialPropertyBlock();
        for(int i=0;i<surfaces.Length;i++){
            if(stage[i]==2)continue;
            var surface=surfaces[i];
            surface.GetPropertyBlock(props);
            VehicleLampGeometry.SetState(props,lamps);
            surface.SetPropertyBlock(props);
        }
    }
    public void SetDamage(uint wear,bool canShed){
        if(!baseline||spec.breakaway==null||spec.breakaway.Length!=3||!spec.openShell||!spec.openTraffic)return;
        int front=(int)(wear&15),rear=(int)((wear>>4)&15);
        if(front<4&&rear<4){if(assembly)ResetSurface();enabled=false;return;}
        if(!assembly)Build();
        // Combined traffic uses per-renderer paint, damage and lights.
        if(original==spec.combined){
            var props=new MaterialPropertyBlock();baseline.GetPropertyBlock(props);
            foreach(var surface in surfaces)surface.SetPropertyBlock(props);
        }
        bool loose=false;
        for(int i=0;i<3;i++){
            int depth=i==2?rear:front,loosen=i==0?6:4,detach=i==0?14:i==1?10:11;
            int next=depth>=detach?2:depth>=loosen?1:0;
            if(next==2&&stage[i]<2&&canShed&&gameObject.activeInHierarchy)Shed(i);
            if(next==1&&stage[i]!=1)age=0;
            stage[i]=next;hinges[i].gameObject.SetActive(next!=2);
            if(next==0)hinges[i].localRotation=Quaternion.identity;
            loose|=next==1;
        }
        if(!enabled&&loose)previous=transform.position;
        enabled=loose;Pose(0);
    }
    void LateUpdate(){
        float dt=Time.deltaTime;if(dt<=0||!assembly)return;
        velocity=vehicle&&!vehicle.isKinematic?vehicle.linearVelocity:Vector3.ClampMagnitude((transform.position-previous)/dt,70);
        previous=transform.position;age+=dt;Pose(dt);
    }
    void Pose(float dt){
        float speed=velocity.magnitude,wind=Mathf.InverseLerp(1,24,speed);
        float oscillation=Mathf.Sin(age*(6+wind*5));
        for(int i=0;i<3;i++){
            if(stage[i]!=1)continue;
            float kick=Mathf.Exp(-age*3)*15;
            float angle=i==0?-(11+wind*40+kick+(3+wind*12)*oscillation):
                (i==1?-1:1)*(12+kick*.4f+(2+wind*5)*oscillation);
            var desired=Quaternion.AngleAxis(angle,i==0?Vector3.right:Vector3.forward);
            hinges[i].localRotation=dt==0?desired:Quaternion.Slerp(hinges[i].localRotation,desired,1-Mathf.Exp(-11*dt));
        }
    }
    void Shed(int i){
        var camera=Camera.main;
        if(camera&&(camera.transform.position-transform.position).sqrMagnitude>120*120)return;
        if(debris[i])Destroy(debris[i]);
        var src=surfaces[i];var mesh=spec.breakaway[i];var bounds=mesh.bounds;
        var part=new GameObject("Detached "+Names[i]);debris[i]=part;part.layer=17;
        part.transform.SetParent(transform.parent,true);
        part.transform.SetPositionAndRotation(src.transform.TransformPoint(bounds.center),src.transform.rotation);
        var visual=new GameObject("Panel surface");visual.layer=17;visual.transform.SetParent(part.transform,false);
        visual.transform.localPosition=-bounds.center;visual.AddComponent<MeshFilter>().sharedMesh=mesh;
        var render=visual.AddComponent<MeshRenderer>();render.sharedMaterials=spec.materials;
        var props=new MaterialPropertyBlock();src.GetPropertyBlock(props);
        VehicleLampGeometry.SetState(props,VehicleLampState.Off);
        // Use fleet-owned materials so a vehicle swap cannot destroy a piece already on the street.
        var sourceMats=src.sharedMaterials;
        if(original!=spec.combined){
            foreach(var mat in sourceMats){
                if(!mat||!mat.HasProperty("_BodyTint"))continue;
                props.SetColor("_BodyTint",mat.GetColor("_BodyTint"));
                break;
            }
        }
        var wear=GetComponent<VehicleWear>();
        wear.Spatter?.CopyTo(props);
        props.SetVector("_Dents",wear.Dents);props.SetFloat("_BDWrecked",wear.Burning?1:0);render.SetPropertyBlock(props);
        var box=part.AddComponent<BoxCollider>();
        box.size=new Vector3(bounds.size.x,Mathf.Max(.055f,bounds.size.y*.65f),Mathf.Max(.09f,bounds.size.z));
        box.excludeLayers=~1;
        foreach(var owner in GetComponentsInChildren<Collider>())Physics.IgnoreCollision(box,owner);
        var rb=part.AddComponent<Rigidbody>();rb.mass=i==0?12:5;rb.interpolation=RigidbodyInterpolation.Interpolate;
        rb.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;
        var inherited=vehicle&&!vehicle.isKinematic?vehicle.GetPointVelocity(part.transform.position):velocity;
        rb.linearVelocity=inherited+transform.up*(i==0?4f:1.6f)+transform.forward*(i==2?-2.5f:2.5f);
        rb.angularVelocity=transform.right*(i==0?-3.5f:2)+transform.forward*(i==1?-1.7f:1.7f);
        Destroy(part,12);
    }
    void ResetSurface(){
        if(shell&&original&&spec!=null&&(shell.sharedMesh==spec.openTraffic||shell.sharedMesh==spec.openShell))shell.sharedMesh=original;
        if(assembly){assembly.gameObject.SetActive(false);Destroy(assembly.gameObject);assembly=null;}
        for(int i=0;i<3;i++)stage[i]=0;
        enabled=false;
    }
    public void RepairDebris(){
        foreach(var part in debris)if(part)Destroy(part);
    }
}
