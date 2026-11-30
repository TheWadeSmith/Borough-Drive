using System.IO;
using UnityEngine;

// The launch anchor identifies the aircraft. Its fields retain their existing wire order.
public struct FlightPose {
    public byte kind; // 0 empty, otherwise one-based pack index
    public Vector3 position,angles,launch;
    public float launchYaw,speed;
    public byte power,ground;
    public const int Bytes=47;
    public void Write(BinaryWriter w){
        w.Write(kind);Point(w,position);Point(w,angles);Point(w,launch);w.Write(launchYaw);w.Write(speed);w.Write(power);w.Write(ground);
    }
    static void Point(BinaryWriter w,Vector3 v){w.Write(v.x);w.Write(v.y);w.Write(v.z);}
    static Vector3 Point(BinaryReader r)=>new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
    public static FlightPose Read(BinaryReader r)=>new FlightPose{kind=r.ReadByte(),position=Point(r),angles=Point(r),launch=Point(r),launchYaw=r.ReadSingle(),speed=r.ReadSingle(),power=r.ReadByte(),ground=r.ReadByte()};
    internal static bool AirPosition(Vector3 p)=>Mathf.Abs(p.x)<1e6f&&Mathf.Abs(p.z)<1e6f&&Mathf.Abs(p.y)<12000;
    public bool Valid=>kind<=CityFleet.AircraftNames.Length && ground<=1 && AirPosition(position) && launch.sqrMagnitude<1e10f && angles.sqrMagnitude<1e6f
        && Mathf.Abs(launchYaw)<=361 && speed>=0 && speed<75;
}

public sealed class CityAircraft {
    public readonly Transform hull;
    readonly Transform prop,rotor,tailRotor;
    public const int Helicopter=4;
    readonly Animator canopy;
    readonly int type;
    readonly Vector3 launch;readonly float launchYaw;
    readonly DistrictData map;
    static readonly float[] MaxSpeed={55,37,31,18},LiftSpeed={16,10,10,5},Power={6.8f,5.3f,4.4f,2.7f};
    static readonly float[] BankLimit={46,35,39,24},Width={6.4f,4.4f,5.7f,5.8f,5.6f};
    static readonly Vector3[] Seats={new(-.34f,.30f,-.44f),new(0,.29f,.55f),new(0,.26f,.56f),new(0,.24f,.34f),new(-.38f,.75f,.98f)};
    public int Type=>type;
    public Vector3 PilotSeat=>Seats[type];
    public float Speed {get;private set;}
    public float HeightAboveGround {get;private set;}
    public bool HasGroundBelow {get;private set;}=true;
    public bool Grounded {get;private set;}=true;
    float heading,pitch,roll,throttle,vertical;
    Vector3 drift;
    public float Throttle=>throttle;
    public FlightPose State=>new FlightPose{kind=(byte)(type+1),position=hull.position,angles=hull.eulerAngles,launch=launch,launchYaw=launchYaw,speed=Speed,power=(byte)Mathf.RoundToInt(throttle*255),ground=(byte)(Grounded?1:0)};
    public CityAircraft(Transform parent,DistrictData district,int index,Vector3 center,float direction){
        type=index;map=district;launch=center;launchYaw=heading=direction;
        var rotation=Quaternion.Euler(0,direction,0);
        hull=Object.Instantiate(CityFleet.Current.aircraft[type],parent).transform;
        hull.SetPositionAndRotation(center+Vector3.up*GroundOffset,rotation);
        var body=hull.gameObject.AddComponent<Rigidbody>();body.isKinematic=true;body.useGravity=false;
        hull.gameObject.layer=2;
        var cabin=hull.gameObject.AddComponent<BoxCollider>();
        cabin.center=PilotSeat+new Vector3(0,.55f,-.32f);
        cabin.size=new Vector3(type==0?1.26f:.86f,type==0?1.2f:.83f,type==0?3.7f:1.55f);
        var wall=map.Boundary?map.Boundary.WallCollider:null;
        if(wall)Physics.IgnoreCollision(cabin,wall);
        {
            var clearance=new GameObject(EnvelopeName);
            clearance.layer=2;clearance.transform.SetParent(hull,false);
            var box=clearance.AddComponent<BoxCollider>();
            // Use the installed model's mesh bounds in hull space, independent of its heading.
            Bounds footprint=default;bool first=true;
            foreach(var mesh in hull.GetComponentsInChildren<MeshFilter>()){
                if(!mesh.sharedMesh)continue;
                var b=mesh.sharedMesh.bounds;
                for(int bits=0;bits<8;bits++){
                    var corner=b.center+Vector3.Scale(b.extents,new Vector3((bits&1)==0?-1:1,(bits&2)==0?-1:1,(bits&4)==0?-1:1));
                    var point=hull.InverseTransformPoint(mesh.transform.TransformPoint(corner));
                    if(first){footprint=new Bounds(point,Vector3.zero);first=false;}else footprint.Encapsulate(point);
                }
            }
            box.isTrigger=true;box.center=first?Vector3.up:footprint.center;
            box.size=first?new Vector3(Width[type]*2,2,7):footprint.size;
        }
        foreach(var tr in hull.GetComponentsInChildren<Transform>(true)){
            if(tr.name=="Prop"||tr.name=="PropBack")prop=tr;
            if(tr.name=="PropTop")rotor=tr;
            if(tr.name=="TailRotor")tailRotor=tr;
        }
        if(type==3)foreach(var animator in hull.GetComponentsInChildren<Animator>(true)){
            if(!animator.runtimeAnimatorController)continue;
            foreach(var parameter in animator.parameters)if(parameter.name=="Rise"&&parameter.type==AnimatorControllerParameterType.Bool){canopy=animator;break;}
            if(canopy)break;
        }
    }
    const string EnvelopeName="Aircraft traffic clearance";
    internal static bool TrafficEnvelope(Collider col)=>col.isTrigger&&col.gameObject.layer==2&&col.name==EnvelopeName;
    static readonly Collider[] spawnContacts=new Collider[32];
    const float GroundOffset=.012f;
    const int SolidFlightLayers=1|(1<<11);
    static readonly RaycastHit[] flightHits=new RaycastHit[32];
    // Local x/z of the baked models' wheel centers and front/rear skid support.
    static readonly Vector2[][] RoadGear={
        new Vector2[]{new(-1.38f,-.90f),new(1.38f,-.90f),new(0,1.02f),new(-.05f,-5.59f)},
        new Vector2[]{new(-1.36f,-1.07f),new(1.34f,-1.07f),new(0,1.38f)},
        new Vector2[]{new(-.88f,-.38f),new(.90f,-.38f),new(.02f,.90f)},
        new Vector2[]{new(-.88f,-.38f),new(.90f,-.38f),new(.02f,.90f)},
        new Vector2[]{new(-1.20f,-1.03f),new(1.20f,-1.03f),new(-1.20f,1.23f),new(1.20f,1.23f)}
    };
    static readonly float[] TakeoffRun={34,23,22,12,0};
    static readonly float[] SpawnHalfLength={5.7f,3.5f,3.4f,2.2f,6.9f},SpawnHeight={3.1f,3.8f,3.4f,5.8f,5.5f};

    // Check actual collision geometry at a mapped road centerline. A rooftop, sidewalk
    // or bridge below a different street must not qualify as the placement surface.
    internal static bool RoadContact(DistrictData map,Vector2 point,out RaycastHit hit){
        if(map.Boundary&&!map.Boundary.Contains(point,2)){hit=default;return false;}
        float height=map.ground.Height(point.x,point.y);
        return Physics.Raycast(new Vector3(point.x,height+2.5f,point.y),Vector3.down,out hit,5,1,QueryTriggerInteraction.Ignore)
            && hit.normal.y>.95f && hit.collider.name.StartsWith("Road bed",System.StringComparison.Ordinal);
    }
    static bool ClearStreet(DistrictData map,Vector3 at,Quaternion rotation,int type){
        Vector3 forward=rotation*Vector3.forward;
        float length=SpawnHalfLength[type],run=TakeoffRun[type];
        // Cover the actual spawn footprint first, then the available straight roll.
        for(float z=0;;z=Mathf.Min(z+5,run)){
            var middle=at+forward*z;
            if(!RoadContact(map,new Vector2(middle.x,middle.z),out var surface))return false;
            if(!RoadSupports(map,surface.point,rotation,type))return false;
            float baseHeight=.38f;
            float top=SpawnHeight[type]+(type==Helicopter?5:0);
            int count=Physics.OverlapBoxNonAlloc(surface.point+Vector3.up*((baseHeight+top)*.5f),
                new Vector3(Width[type]+.25f,(top-baseHeight)*.5f,z==0?length:3),spawnContacts,rotation,Physics.AllLayers,QueryTriggerInteraction.Collide);
            if(count==spawnContacts.Length)return false;
            for(int i=0;i<count;i++){
                var col=spawnContacts[i];
                if(!col.isTrigger||TrafficEnvelope(col)||col.gameObject.layer==10||col.gameObject.layer==12)return false;
            }
            if(z>=run)return true;
        }
    }
    internal static bool RoadSupports(DistrictData map,Vector3 at,Quaternion rotation,int type){
        foreach(var gear in RoadGear[type]){
            var contact=at+rotation*new Vector3(gear.x,0,gear.y);
            if(!RoadContact(map,new Vector2(contact.x,contact.z),out var support)||Mathf.Abs(support.point.y-at.y)>.30f)return false;
        }
        return true;
    }
    static readonly float[] StreetSteps={0,8,-8,16,-16,28,-28,44,-44,68,-68,96,-96};
    internal static bool Locate(DistrictData map,Vector3 origin,int type,float yaw,out Vector3 center,out float direction){
        center=default;direction=0;
        var here=new Vector2(origin.x,origin.z);
        var heading=Quaternion.Euler(0,yaw,0)*Vector3.forward;
        var candidates=new System.Collections.Generic.List<(StreetLine road,Vector2 point,Vector3 forward,float distance)>();
        StreetLine current=null;float closest=float.PositiveInfinity;
        foreach(var road in map.roads)for(int i=1;i<road.points.Length;i++){
            Vector2 a=road.points[i-1],line=road.points[i]-a;
            float length=line.magnitude;if(length<1)continue;
            Vector2 unit=line/length;
            float projection=Mathf.Clamp(Vector2.Dot(here-a,unit),0,length);
            float distance=(a+unit*projection-here).sqrMagnitude;
            if(distance>150*150)continue;
            if(distance<closest){closest=distance;current=road;}
            var forward=new Vector3(unit.x,0,unit.y);
            if(Vector3.Dot(forward,heading)<0)forward=-forward;
            foreach(float offset in StreetSteps){
                float t=projection+offset;if(t<0||t>length)continue;
                var point=a+unit*t;float sq=(point-here).sqrMagnitude;
                if(sq<=150*150)candidates.Add((road,point,forward,sq));
            }
        }
        bool SameStreet(StreetLine r)=>r==current||!string.IsNullOrEmpty(current?.name)&&r.name==current.name;
        candidates.Sort((a,b)=>{
            int priority=SameStreet(b.road).CompareTo(SameStreet(a.road));
            return priority!=0?priority:a.distance.CompareTo(b.distance);
        });
        foreach(var site in candidates){
            if(!RoadContact(map,site.point,out var hit))continue;
            for(int sign=1;sign>=-1;sign-=2){
                var rotation=Quaternion.LookRotation(site.forward*sign);
                if(!ClearStreet(map,hit.point,rotation,type))continue;
                center=hit.point;direction=rotation.eulerAngles.y;return true;
            }
        }
        return false;
    }
    public Vector3 Door=>hull.TransformPoint(new Vector3(-1.8f,0,PilotSeat.z));
    public void Step(float dt,float power,float turn,float elevator,float rudder,bool brake){
        if(type==Helicopter){StepHelicopter(dt,power,turn,elevator,rudder,brake);return;}
        throttle=Mathf.Clamp01(throttle+power*dt*.48f);
        if(brake && Grounded)throttle=0;
        float targetSpeed=Mathf.Max(throttle*MaxSpeed[type],Grounded?0:LiftSpeed[type]*(type==1?.38f:.68f));
        Speed=Mathf.MoveTowards(Speed,targetSpeed,dt*(brake&&Grounded?12:Speed<targetSpeed?Power[type]:power<0?5.5f:3.4f));
        float lift=LiftSpeed[type];float t=Mathf.InverseLerp(lift*.55f,lift*1.12f,Speed);
        if(brake && Mathf.Abs(elevator)<.1f)pitch=Mathf.MoveTowards(pitch,0,dt*26);
        float pitchTarget=elevator*(type==3?16:24);
        if(type==3)pitchTarget+=Mathf.Lerp(-8,12,throttle);
        if(Grounded&&Speed<lift)pitchTarget=0;
        pitch=Mathf.MoveTowards(pitch,pitchTarget,dt*(type==0?28:type==1?23:18));
        roll=Mathf.MoveTowards(roll,Grounded||brake?0:-turn*BankLimit[type],dt*(type==3?27:52));
        heading=Mathf.Repeat(heading+dt*(Grounded?(turn+rudder)*Mathf.Min(32,Speed*3):
            -roll*(type==1?.85f:.63f)+rudder*Mathf.Lerp(26,12,Speed/MaxSpeed[type])),360);
        vertical=Mathf.MoveTowards(vertical,Mathf.Sin(pitch*Mathf.Deg2Rad)*Speed*t-(1-t)*(Grounded?0:4.7f),dt*5);
        var planar=Quaternion.Euler(0,heading,0)*Vector3.forward;
        Move(dt,planar*Speed);
    }
    void StepHelicopter(float dt,float collective,float cyclicX,float noseUp,float pedals,bool stabilize){
        float forward=stabilize?0:-noseUp,side=stabilize?0:cyclicX;
        heading=Mathf.Repeat(heading+pedals*76*dt,360);
        float climb=stabilize?0:collective*(collective>0?8:5);
        vertical=Mathf.MoveTowards(vertical,climb,dt*(Mathf.Abs(collective)<.05f||stabilize?12:6));
        if(Grounded && vertical<=0){forward=0;side=0;}
        var wish=Quaternion.Euler(0,heading,0)*new Vector3(side*15,0,forward*27);
        drift=Vector3.MoveTowards(drift,wish,dt*(wish.sqrMagnitude<.01f?13:8));
        Speed=drift.magnitude;
        pitch=Mathf.MoveTowards(pitch,-forward*17,dt*31);
        roll=Mathf.MoveTowards(roll,-side*20,dt*41);
        throttle=Mathf.MoveTowards(throttle,Mathf.Clamp01(.55f+collective*.35f+Speed*.004f),dt*1.2f);
        Move(dt,drift);
    }
    public void Park(){
        throttle=Speed=vertical=0;drift=Vector3.zero;
    }
    bool FlightObstacle(Collider collider)=>collider!=null&&(!map.Boundary||collider!=map.Boundary.WallCollider);
    bool GroundBelow(Vector3 at,out float floor){
        int count=Physics.RaycastNonAlloc(at+Vector3.up*1.2f,Vector3.down,flightHits,2000,1,QueryTriggerInteraction.Ignore);
        float nearest=float.PositiveInfinity;floor=0;
        for(int i=0;i<count;i++){
            var hit=flightHits[i];
            if(hit.distance>=nearest||hit.normal.y<.65f||!FlightObstacle(hit.collider))continue;
            nearest=hit.distance;floor=hit.point.y;
        }
        return !float.IsPositiveInfinity(nearest);
    }
    void Move(float dt,Vector3 planarVelocity){
        var before=hull.position;
        var p=before+dt*(planarVelocity+Vector3.up*vertical);
        HasGroundBelow=GroundBelow(new Vector3(p.x,before.y,p.z),out float floor);
        if(!HasGroundBelow){
            // Open air has no landing surface. Ease out of a dive below the
            // launch elevation so a pilot can always climb back to the district.
            float recovery=Mathf.Lerp(-40,8,Mathf.InverseLerp(launch.y-15,launch.y-45,before.y));
            vertical=Mathf.Max(vertical,recovery);
            p.y=before.y+dt*vertical;
        }
        var travel=p-before;
        if(travel.sqrMagnitude>.000001f){
            int count=Physics.BoxCastNonAlloc(before+Vector3.up*1.4f,
                new Vector3(Width[type]*.78f,.40f,1.1f),travel.normalized,flightHits,
                Quaternion.Euler(0,heading,0),travel.magnitude,SolidFlightLayers,QueryTriggerInteraction.Ignore);
            for(int i=0;i<count;i++){
                if(!FlightObstacle(flightHits[i].collider)||flightHits[i].normal.y>.65f)continue;
                p.x=before.x;p.z=before.z;Speed=0;drift=Vector3.zero;
                if(vertical>0){p.y=before.y;vertical=0;}
                if(type!=Helicopter)throttle=0;
                HasGroundBelow=GroundBelow(before,out floor);
                break;
            }
        }
        Grounded=HasGroundBelow&&p.y<=floor+GroundOffset+(vertical>0?0:.015f);
        if(Grounded){
            p.y=floor+GroundOffset;vertical=Mathf.Max(0,vertical);roll=0;
            if(type==Helicopter){drift=Vector3.zero;Speed=0;}
        }
        float ceiling=map.ground.Height(p.x,p.z)+480;
        p.y=Mathf.Min(p.y,ceiling);
        HeightAboveGround=HasGroundBelow?Mathf.Max(0,p.y-floor-GroundOffset):p.y-launch.y;
        hull.SetPositionAndRotation(p,Quaternion.Euler(-pitch,heading,roll));Animate(dt,Speed);
    }
    void Animate(float dt,float speed){
        if(prop)prop.Rotate(Vector3.forward,(speed>1?900:0)*dt,Space.Self);
        if(rotor)rotor.Rotate(Vector3.up,(type==Helicopter?throttle*1630:speed*42)*dt,Space.Self);
        if(tailRotor)tailRotor.Rotate(Vector3.right,throttle*2450*dt,Space.Self);
        if(canopy&&canopy.runtimeAnimatorController)canopy.SetBool("Rise",speed>3);
    }
    public void Remote(FlightPose pose,float dt){
        float blend=Vector3.Distance(hull.position,pose.position)>12?1:1-Mathf.Exp(-22*dt);
        hull.SetPositionAndRotation(Vector3.Lerp(hull.position,pose.position,blend),Quaternion.Slerp(hull.rotation,Quaternion.Euler(pose.angles),blend));
        throttle=pose.power/255f;Grounded=pose.ground==1;Speed=pose.speed;Animate(dt,Speed);
    }
    public void Dispose(){if(hull){hull.gameObject.SetActive(false);Object.Destroy(hull.gameObject);}}
}

