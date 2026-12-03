using System.Collections.Generic;
using UnityEngine;

// State travels with the vehicle through parking, ownership changes and network snapshots.
// Dents, flat tires, seven bits of condition loss, and a launcher-wreck flag.
public sealed class VehicleWear : MonoBehaviour
{
    static readonly List<VehicleWear> active = new();
    static readonly int DentId = Shader.PropertyToID("_Dents"), FlatId = Shader.PropertyToID("_Flats");
    public uint State { get; private set; }
    const uint FireBit=1u<<27;
    public const uint WreckState=FireBit|(100u<<20)|0xfffffu;
    public bool Burning=>(State&FireBit)!=0;
    public float Condition => 100 - ((State >> 20)&127);
    VehicleFire fire;
    public void Ignite(){
        if(!Authoritative||Protected||Burning)return;
        SetState(WreckState);
    }
    const uint BulletFire=1u<<28;
    internal void Ballistic(Vector3 point,Vector3 normal,int loss,float remaining){
        if(!Authoritative||Protected||Burning||loss<=0)return;
        Impact(point,normal,loss,remaining);
        if(remaining<=0)SetState(WreckState|BulletFire);
    }
    public int FlatMask => (int)(State >> 16) & 15;
    public Vector4 Dents=>new Vector4((State&15)/15f,((State>>4)&15)/15f,((State>>8)&15)/15f,((State>>12)&15)/15f);
    public bool Flat(int wheel) => (FlatMask & (1 << wheel)) != 0;
    public static bool Valid(uint state) => (state>>29)==0&&((state&BulletFire)==0||(state&FireBit)!=0) && ((state>>20)&127)<=100 && ((state&FireBit)==0||((state>>20)&127)==100);
    public bool Authoritative { get; set; }
    public bool Protected { get; set; }
    public StreetTraffic Traffic { get; set; }
    public byte Slot { get; set; }
    public float SmokeLevel { get; private set; }
    public int Model { get; private set; }
    BreakawayBody panels;
    public bool HasSplitPanels=>panels&&panels.HasSplit;
    CoupeBody body;
    internal CarSpatter Spatter => body?.Spatter;
    Renderer traffic;
    MaterialPropertyBlock properties;
    ParticleSystem smoke;
    Material smokeMaterial;

    void OnCollisionEnter(Collision collision){
        if(!Traffic)return;
        if(collision.rigidbody&&collision.relativeVelocity.sqrMagnitude>2.25f)
            Traffic.Contact(Slot,collision.relativeVelocity.magnitude);
        Traffic.RecordImpactSupport(Slot,collision);
        if(!Authoritative||collision.relativeVelocity.sqrMagnitude<64f||collision.impulse.sqrMagnitude<1f||
            collision.collider.GetComponentInParent<CityWalker>())return;
        for(int i=0;i<collision.contactCount;i++){
            var normal=collision.GetContact(i).normal;
            if(Mathf.Abs(normal.y)<.7f&&Mathf.Abs(Vector3.Dot(collision.relativeVelocity,normal))>=8f){
                Traffic.ObserveCabinImpact(Slot);
                break;
            }
        }
    }
    void OnCollisionStay(Collision collision){if(Traffic)Traffic.RecordImpactSupport(Slot,collision);}
    void OnEnable(){active.Add(this);if(smoke&&SmokeLevel>0)smoke.Play();}
    void OnDisable() => active.Remove(this);
    internal void SyncRoadLamps(VehicleLampState lamps){
        if(panels)panels.SyncRoadLamps(lamps);
    }
    public void Bind(int model, CoupeBody visual, Renderer combined = null){
        Model=model;body=visual;traffic=combined;
        if(panels)panels.Bind(visual!=null?visual.Shell:combined,CityFleet.Road(model));
        ApplyVisuals(false);
    }
    public void SetState(uint state,bool shed=true){
        if(state==State || !Valid(state))return;
        bool burst=shed&&!Burning&&(state&BulletFire)!=0;
        State=state;
        if(burst)VehicleFire.Burst(transform.position+Vector3.up*.8f);
        if(state==0&&panels)panels.RepairDebris();ApplyVisuals(shed);
    }
    public void Impact(Vector3 point,Vector3 normal,float loss,float remaining){
        if(!Authoritative||Protected||Burning||loss<=0)return;
        var p=transform.InverseTransformPoint(point);
        float z=p.z/DriveCar.LengthScale(Model);
        var n=transform.InverseTransformDirection(normal);
        bool end=Mathf.Abs(n.z)+Mathf.Abs(z)*.14f>Mathf.Abs(n.x)+Mathf.Abs(p.x)*.30f;
        int zone=end?(z>=0?0:1):(p.x<0?2:3);
        uint state=AddDent(State,zone,loss);
        if(end&&Mathf.Abs(p.x)>.47f&&Mathf.Abs(n.x)>.24f)state=AddDent(state,p.x<0?2:3,loss*.25f);
        if(!end&&Mathf.Abs(z)>1.15f&&Mathf.Abs(n.z)>.24f)state=AddDent(state,z>=0?0:1,loss*.25f);
        SetState((state&0xfffffu)|((uint)Mathf.Clamp(Mathf.RoundToInt(100-remaining),0,100)<<20));
    }
    static uint AddDent(uint state,int zone,float loss){
        int shift=zone*4;
        int depth=(int)(state>>shift)&15;
        depth=Mathf.Min(15,depth+Mathf.Clamp(Mathf.RoundToInt(loss*.38f),1,15));
        return (state&~(15u<<shift))|((uint)depth<<shift);
    }
    public void Puncture(int wheel){
        if(Authoritative&&!Protected)SetState(State|(1u<<(16+wheel)));
    }
    public Vector3 WheelCenter(int i){
        if(body!=null)return body.wheels[i].position;
        return transform.TransformPoint(CityFleet.Road(Model).wheelCenters[i]);
    }
    // Test only the tire volume in front of the nearest solid surface. This keeps the
    // interaction out of suspension physics and lets solid scenery occlude a shot.
    public static bool RaycastTire(Ray ray,ref float limit,out VehicleWear vehicle,out int wheel){
        vehicle=null;wheel=-1;
        foreach(var car in active){
            if((car.transform.position-ray.origin).sqrMagnitude>(limit+4)*(limit+4))continue;
            var localDirection=car.transform.InverseTransformDirection(ray.direction);
            for(int i=0;i<4;i++){
                float radius=CityFleet.Road(car.Model).wheels[i].bounds.extents.y*(car.Flat(i)?.69f:1f);
                var scale=new Vector3(1/.168f,1/radius,1/radius);
                var offset=Vector3.Scale(car.transform.InverseTransformDirection(ray.origin-car.WheelCenter(i)),scale);
                var direction=Vector3.Scale(localDirection,scale);
                float a=direction.sqrMagnitude,b=Vector3.Dot(offset,direction),c=offset.sqrMagnitude-1;
                float discriminant=b*b-a*c;
                if(discriminant<0||b>0||a<=0)continue;
                float t=Mathf.Max(0,(-b-Mathf.Sqrt(discriminant))/a);
                if(t>=limit)continue;
                limit=t;vehicle=car;wheel=i;
            }
        }
        return vehicle;
    }
    void ApplyVisuals(bool shed){
        if(Burning&&!fire)fire=gameObject.AddComponent<VehicleFire>();
        if(fire)fire.SetBurn(Burning,Model);
        var dents=Dents;
        var flats=new Vector4(Flat(0)?1:0,Flat(1)?1:0,Flat(2)?1:0,Flat(3)?1:0);
        body?.SetWear(dents,flats,Burning);
        if(traffic){
            properties??=new MaterialPropertyBlock();traffic.GetPropertyBlock(properties);
            properties.SetFloat("_BDWrecked",Burning?1:0);properties.SetVector(DentId,dents);properties.SetVector(FlatId,flats);traffic.SetPropertyBlock(properties);
        }
        if(!panels&&((State&15)>=4||((State>>4)&15)>=4)){
            panels=gameObject.AddComponent<BreakawayBody>();
            panels.Bind(body!=null?body.Shell:traffic,CityFleet.Road(Model));
        }
        if(panels)panels.SetDamage(State,shed);
        SmokeLevel=Mathf.Max(Mathf.InverseLerp(.44f,1,dents.x)*.74f,Mathf.InverseLerp(62,4,Condition));
        if(SmokeLevel<=0){
            if(smoke)smoke.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
            return;
        }
        if(!smoke)CreateSmoke();
        smoke.transform.localPosition=new Vector3(.12f,Mathf.Min(.98f,CoupeBody.RoofHeight(Model)*.62f),1.48f*DriveCar.LengthScale(Model));
        var main=smoke.main;var shade=Color.Lerp(new Color(.72f,.73f,.73f,.32f),new Color(.18f,.19f,.20f,.68f),SmokeLevel);
        main.startColor=shade;main.startLifetime=new ParticleSystem.MinMaxCurve(.8f+SmokeLevel*.6f,1.4f+SmokeLevel*.9f);
        var emission=smoke.emission;emission.rateOverTime=3+26*SmokeLevel;
        if(gameObject.activeInHierarchy&&!smoke.isPlaying)smoke.Play();
    }
    void CreateSmoke(){
        smoke=new GameObject("Engine smoke").AddComponent<ParticleSystem>();smoke.transform.SetParent(transform,false);
        smoke.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
        var main=smoke.main;main.playOnAwake=false;main.loop=true;main.maxParticles=72;main.simulationSpace=ParticleSystemSimulationSpace.World;
        main.startSpeed=0;main.startSize=new ParticleSystem.MinMaxCurve(.25f,.52f);main.startRotation=new ParticleSystem.MinMaxCurve(0,Mathf.PI*2);
        var shape=smoke.shape;shape.shapeType=ParticleSystemShapeType.Sphere;shape.radius=.13f;
        var drift=smoke.velocityOverLifetime;drift.enabled=true;drift.space=ParticleSystemSimulationSpace.World;
        drift.x=new ParticleSystem.MinMaxCurve(-.24f,.30f);drift.y=new ParticleSystem.MinMaxCurve(.85f,1.55f);drift.z=new ParticleSystem.MinMaxCurve(-.22f,.26f);
        var noise=smoke.noise;noise.enabled=true;noise.quality=ParticleSystemNoiseQuality.Low;noise.strength=.19f;noise.frequency=.75f;noise.scrollSpeed=.32f;
        var size=smoke.sizeOverLifetime;size.enabled=true;size.size=new ParticleSystem.MinMaxCurve(1,AnimationCurve.Linear(0,.45f,1,2.8f));
        var fade=smoke.colorOverLifetime;fade.enabled=true;var gradient=new Gradient();
        gradient.SetKeys(new[]{new GradientColorKey(Color.white,0),new GradientColorKey(Color.white,1)},new[]{new GradientAlphaKey(0,0),new GradientAlphaKey(1,.13f),new GradientAlphaKey(.64f,.52f),new GradientAlphaKey(0,1)});
        fade.color=gradient;smokeMaterial=new Material(Resources.Load<Shader>("Sidearm/PavementDust"));
        smoke.GetComponent<ParticleSystemRenderer>().sharedMaterial=smokeMaterial;
    }
    void OnDestroy(){if(smokeMaterial)Destroy(smokeMaterial);}
}
