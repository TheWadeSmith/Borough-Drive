using UnityEngine;
using UnityEngine.AI;

// A mount that shears above its threshold. The vehicle keeps the speed the mount does not absorb.
public interface IShearingMount
{
    float Threshold {get;}
    float ResidualSpeed(float closing,float carMass);
}

public sealed class BreakawayPole : MonoBehaviour, IShearingMount
{
    [HideInInspector] public int index;
    [HideInInspector] public bool lamp;
    public bool Fallen { get; private set; }
    public float Threshold => lamp ? 10.5f : 6.2f;
    public float ResidualSpeed(float closing,float carMass)=>Residual(closing,Threshold,carMass,Body.mass);
    internal static float Residual(float closing,float threshold,float carMass,float mountMass)=>
        Mathf.Sqrt(Mathf.Max(0,closing*closing-threshold*threshold))*carMass/(carMass+mountMass);
    // Fastest horizontal approach along any contact, with the normal pointing the way the car was going.
    internal static float Closing(Collision hit,DriveCar car,out Vector3 normal){
        var incoming=Vector3.ProjectOnPlane(car.ApproachVelocity,Vector3.up);
        normal=Vector3.zero;float closing=0;
        for(int i=0;i<hit.contactCount;i++){
            var n=Vector3.ProjectOnPlane(hit.GetContact(i).normal,Vector3.up).normalized;
            if(Vector3.Dot(incoming,n)<0)n=-n;
            float speed=Vector3.Dot(incoming,n);if(speed>closing){normal=n;closing=speed;}
        }
        return closing;
    }
    // The solver has already resisted the anchored shaft. Return the momentum left after fracture.
    internal static void Release(Rigidbody vehicle,Vector3 normal,float remaining)=>
        vehicle.AddForce(normal*(remaining-Vector3.Dot(vehicle.linearVelocity,normal)),ForceMode.VelocityChange);
    public Rigidbody Body { get; private set; }
    public Vector3 Base { get; internal set; }
    DistrictSession session;
    NavMeshObstacle obstacle;
    MaterialPropertyBlock lighting;
    MeshRenderer housing;
    Vector3 target; Quaternion orientation;
    bool following, predicted;
    float predictedAt;

    public void Initialize(DistrictSession owner)
    {
        session=owner; Base=transform.position;housing=GetComponent<MeshRenderer>();
        lighting=new MaterialPropertyBlock();
        float height=lamp?6.13f:3.91f;
        var shaft=gameObject.AddComponent<CapsuleCollider>();
        shaft.center=Vector3.up*(height*.5f);shaft.height=height;shaft.radius=lamp?.115f:.078f;
        if(lamp){
            Vector2 lens=owner.Map.lamps[index];
            Vector3 arm=new Vector3(lens.x-Base.x,0,lens.y-Base.z);
            var top=new GameObject("Lamp arm").transform;top.SetParent(transform,false);
            top.localPosition=Vector3.up*6.04f+arm*.5f;top.localRotation=Quaternion.LookRotation(arm);
            top.gameObject.AddComponent<BoxCollider>().size=new Vector3(.13f,.14f,arm.magnitude);
            var head=gameObject.AddComponent<BoxCollider>();
            head.center=Vector3.up*5.98f+arm;head.size=new Vector3(.52f,.26f,.52f);
        }
        Body=gameObject.AddComponent<Rigidbody>();Body.isKinematic=true;Body.mass=lamp?155:42;
        Body.centerOfMass=Vector3.up*(lamp?2.75f:1.82f);
        Body.interpolation=RigidbodyInterpolation.Interpolate;
        Body.collisionDetectionMode=CollisionDetectionMode.ContinuousSpeculative;
        Body.angularDamping=.31f;Body.maxAngularVelocity=6;
        obstacle=gameObject.AddComponent<NavMeshObstacle>();obstacle.enabled=false;
        obstacle.shape=NavMeshObstacleShape.Box;obstacle.center=shaft.center;obstacle.size=new Vector3(.33f,height,.33f);
        obstacle.carving=true;obstacle.carveOnlyStationary=true;
        enabled=false;
    }

    // Unity delivers physics messages to disabled behaviours. Only loose fixtures
    // need a FixedUpdate for prediction or remote interpolation.
    void OnCollisionEnter(Collision hit)
    {
        var vehicle=hit.rigidbody;
        if(Fallen||!Body||!vehicle||session==null||!session.Ready||hit.contactCount==0)return;
        if(vehicle.TryGetComponent<DriveCar>(out var car)){
            float closing=Closing(hit,car,out var normal);
            var impact=normal*closing;
            if(!Tip(impact))return;
            Release(vehicle,normal,ResidualSpeed(closing,vehicle.mass));
            if(session.Link.IsGuest){predicted=true;predictedAt=Time.unscaledTime;session.Fixtures.Request(index,impact);}
        }
    }

    public bool Tip(Vector3 velocity)
    {
        Vector3 horizontal=Vector3.ProjectOnPlane(velocity,Vector3.up);
        if(Fallen||horizontal.sqrMagnitude<Threshold*Threshold)return false;
        SetFallen(true);Body.isKinematic=false;
        Body.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;
        float spin=Mathf.Clamp(horizontal.magnitude*(lamp?.12f:.18f),1.30f,3.65f);
        Body.angularVelocity=Vector3.Cross(Vector3.up,horizontal.normalized)*spin;
        Body.linearVelocity=horizontal.normalized*spin*(lamp?2.2f:1.3f)+Vector3.up*.14f;
        Body.WakeUp();return true;
    }

    void SetFallen(bool value)
    {
        Fallen=value;obstacle.enabled=value&&!session.Crowd.Guest;enabled=value;
        if(lamp){lighting.SetFloat("_BDBrokenLamp",value?1:0);housing.SetPropertyBlock(lighting);}
    }

    public void ResetFixture()
    {
        if(!Fallen)return;
        following=predicted=false;Body.collisionDetectionMode=CollisionDetectionMode.ContinuousSpeculative;Body.isKinematic=true;
        Body.position=Base;Body.rotation=Quaternion.identity;transform.SetPositionAndRotation(Base,Quaternion.identity);SetFallen(false);
    }
    public void ApplyRemote(Vector3 position,Quaternion rotation)
    {
        bool first=!Fallen;
        if(first)SetFallen(true);
        predicted=false;following=true;obstacle.enabled=false;
        Body.collisionDetectionMode=CollisionDetectionMode.ContinuousSpeculative;Body.isKinematic=true;
        target=position;orientation=rotation;
        if(first){Body.position=target;Body.rotation=orientation;}
    }
    public void TakeAuthority()
    {
        if(!Fallen)return;
        predicted=following=false;obstacle.enabled=true;
        Body.isKinematic=false;Body.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;Body.WakeUp();
    }
    void FixedUpdate()
    {
        if(predicted&&Time.unscaledTime-predictedAt>2){ResetFixture();return;}
        if(!following)return;
        float t=1-Mathf.Exp(-23*Time.fixedDeltaTime);
        Body.MovePosition(Vector3.Lerp(Body.position,target,t));Body.MoveRotation(Quaternion.Slerp(Body.rotation,orientation,t));
    }
}
