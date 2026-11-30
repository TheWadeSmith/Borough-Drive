using System.IO;
using UnityEngine;

// The launch anchor is a road position for fixed-wing planes and a pad center for the other craft.
public struct FlightPose {
    public byte kind; // 0 empty, otherwise one-based pack index
    public Vector3 position,angles,strip;
    public float stripYaw,speed;
    public byte power,ground;
    public const int Bytes=47;
    public void Write(BinaryWriter w){
        w.Write(kind);Point(w,position);Point(w,angles);Point(w,strip);w.Write(stripYaw);w.Write(speed);w.Write(power);w.Write(ground);
    }
    static void Point(BinaryWriter w,Vector3 v){w.Write(v.x);w.Write(v.y);w.Write(v.z);}
    static Vector3 Point(BinaryReader r)=>new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
    public static FlightPose Read(BinaryReader r)=>new FlightPose{kind=r.ReadByte(),position=Point(r),angles=Point(r),strip=Point(r),stripYaw=r.ReadSingle(),speed=r.ReadSingle(),power=r.ReadByte(),ground=r.ReadByte()};
    public bool Valid=>kind<=CityFleet.AircraftNames.Length && ground<=1 && position.sqrMagnitude<1e10f && strip.sqrMagnitude<1e10f && angles.sqrMagnitude<1e6f
        && Mathf.Abs(stripYaw)<=361 && speed>=0 && speed<75;
}

public sealed class CityAircraft {
    public readonly Transform hull;
    readonly GameObject deck;
    readonly Transform prop,rotor,tailRotor;
    public const int Helicopter=4;
    readonly Animator canopy;
    readonly int type;
    readonly Vector3 strip;readonly float stripYaw;
    readonly DistrictData map;
    static readonly float[] MaxSpeed={55,37,31,18},LiftSpeed={16,10,10,5},Power={6.8f,5.3f,4.4f,2.7f};
    static readonly float[] BankLimit={46,35,39,24},Width={6.4f,4.4f,5.7f,5.8f,5.6f};
    static readonly Vector3[] Seats={new(-.34f,.30f,-.44f),new(0,.29f,.55f),new(0,.26f,.56f),new(0,.24f,.34f),new(-.38f,.75f,.98f)};
    public static bool StreetPlane(int type)=>type==0||type==2;
    public int Type=>type;
    public Vector3 PilotSeat=>Seats[type];
    public float Speed {get;private set;}
    public float HeightAboveGround {get;private set;}
    public bool Grounded {get;private set;}=true;
    float heading,pitch,roll,throttle,vertical;
    Vector3 drift;
    public float Throttle=>throttle;
    public FlightPose State=>new FlightPose{kind=(byte)(type+1),position=hull.position,angles=hull.eulerAngles,strip=strip,stripYaw=stripYaw,speed=Speed,power=(byte)Mathf.RoundToInt(throttle*255),ground=(byte)(Grounded?1:0)};
    public CityAircraft(Transform parent,DistrictData district,int index,Vector3 center,float direction){
        type=index;map=district;strip=center;stripYaw=heading=direction;
        var rotation=Quaternion.Euler(0,direction,0);
        Vector3 start=center;
        if(!StreetPlane(type)){
            deck=CreatePlatform(parent,district,center,direction);
            if(type!=Helicopter)start-=rotation*Vector3.forward*(Length(type)*.36f);
        }
        hull=Object.Instantiate(CityFleet.Current.aircraft[type],parent).transform;
        hull.SetPositionAndRotation(start+Vector3.up*GroundOffset,rotation);
        var body=hull.gameObject.AddComponent<Rigidbody>();body.isKinematic=true;body.useGravity=false;
        hull.gameObject.layer=2;
        var cabin=hull.gameObject.AddComponent<BoxCollider>();
        cabin.center=PilotSeat+new Vector3(0,.55f,-.32f);
        cabin.size=new Vector3(type==0?1.26f:.86f,type==0?1.2f:.83f,type==0?3.7f:1.55f);
        if(StreetPlane(type)){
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
    float GroundOffset=>StreetPlane(type)?.012f:.06f;
    GameObject CreatePlatform(Transform parent,DistrictData district,Vector3 center,float direction){
        var platform=new GameObject(CityFleet.AircraftNames[type]+" airstrip");platform.transform.SetParent(parent,false);
        platform.transform.SetPositionAndRotation(center,Quaternion.Euler(0,direction,0));
        Surface(platform.transform,"Landing strip",new Vector3(0,-.25f,0),new Vector3(Width[type]*2+4,.5f,Length(type)),new Color(.23f,.26f,.28f),true);
        for(int i=0;i<4;i++){
            var corner=new Vector3((i%2==0?-1:1)*(Width[type]+.8f),0,(i<2?-1:1)*(Length(type)*.42f));
            var world=platform.transform.TransformPoint(corner);
            float height=center.y-district.ground.Height(world.x,world.z);
            if(height>1.3f)Surface(platform.transform,"Strip pier",corner-Vector3.up*height*.5f,new Vector3(1.35f,height,1.35f),new Color(.34f,.34f,.33f),true);
        }
        if(type==Helicopter){
            var white=new Color(.92f,.9f,.72f);
            Surface(platform.transform,"Helipad left bar",new Vector3(-1.35f,.012f,0),new Vector3(.45f,.02f,4.7f),white,false);
            Surface(platform.transform,"Helipad right bar",new Vector3(1.35f,.012f,0),new Vector3(.45f,.02f,4.7f),white,false);
            Surface(platform.transform,"Helipad crossbar",new Vector3(0,.012f,0),new Vector3(2.7f,.02f,.5f),white,false);
        }else for(float z=-Length(type)*.45f;z<Length(type)*.45f;z+=12)
            Surface(platform.transform,"Center marking",new Vector3(0,.012f,z),new Vector3(.23f,.015f,5),new Color(.88f,.87f,.76f),false);
        return platform;
    }
    static void Surface(Transform platform,string name,Vector3 at,Vector3 size,Color color,bool solid){
        var tile=GameObject.CreatePrimitive(PrimitiveType.Cube);tile.name=name;
        tile.transform.SetParent(platform,false);tile.transform.localPosition=at;tile.transform.localScale=size;
        var propBlock=new MaterialPropertyBlock();propBlock.SetColor("_Color",color);tile.GetComponent<Renderer>().SetPropertyBlock(propBlock);
        if(!solid){var c=tile.GetComponent<Collider>();c.enabled=false;Object.Destroy(c);}
    }
    static float Length(int type)=>type==Helicopter?17:type==0?176:type==3?48:78;
    public static bool Locate(DistrictData map,Vector3 origin,int type,bool guest,out Vector3 center,out float direction,float preferredYaw=0){
        if(StreetPlane(type))return LocateStreet(map,origin,type,preferredYaw,out center,out direction);
        float half=Length(type)*.50f;
        center=default;direction=0;float best=float.PositiveInfinity;
        Vector3 bestAt=default;float bestYaw=0;
        // Check the collider triangles at candidate sites. Municipal meshes may cover an entire district.
        void Try(Vector3 at,float yaw){
            var q=Quaternion.Euler(0,yaw,0);var along=q*Vector3.forward;var across=q*Vector3.right;
            float halfWidth=Width[type]+2.5f,run=type==Helicopter?half:half+27;
            Vector3 reach=new Vector3(Mathf.Abs(along.x)*run+Mathf.Abs(across.x)*halfWidth,0,Mathf.Abs(along.z)*run+Mathf.Abs(across.z)*halfWidth);
            if(Mathf.Abs(at.x)+reach.x>map.WorldX-2||Mathf.Abs(at.z)+reach.z>map.WorldZ-2)return;
            if(map.Boundary){
                if(!map.Boundary.Contains(new Vector2(at.x,at.z)))return;
                for(int end=-1;end<=1;end+=2)for(int side=-1;side<=1;side+=2){
                    var corner=at+along*end*run+across*side*halfWidth;
                    if(!map.Boundary.Contains(new Vector2(corner.x,corner.z),2))return;
                }
            }
            float baseY=map.ground.Height(at.x,at.z),high=baseY;
            for(int end=-1;end<=1;end++)for(int side=-1;side<=1;side++){
                Vector3 point=at+along*end*half+across*side*halfWidth;
                high=Mathf.Max(high,map.ground.Height(point.x,point.z));
            }
            float distance=Vector2.Distance(new Vector2(at.x,at.z),new Vector2(origin.x,origin.z));
            foreach(float raise in PadLevels){
                at.y=high+raise;float cost=distance*.065f+(at.y-baseY)*3;
                if(cost>=best)break;
                if(Physics.CheckBox(at+Vector3.up*3.4f,new Vector3(halfWidth,3.42f,run),q,~0,QueryTriggerInteraction.Ignore))continue;
                if(type==Helicopter && Physics.CheckBox(at+Vector3.up*10,new Vector3(halfWidth,9,half),q,~0,QueryTriggerInteraction.Ignore))continue;
                if(type!=Helicopter && Physics.CheckBox(at+along*(half+15)+Vector3.up*8,new Vector3(halfWidth,6,16),q,~0,QueryTriggerInteraction.Ignore))continue;
                best=cost;bestAt=at;bestYaw=yaw;break;
            }
        }
        // Align with the longest streets as well as the map axes. Manhattan's avenues run diagonally.
        var candidates=new System.Collections.Generic.List<(Vector3 at,float yaw,float score)>();
        foreach(var road in map.roads)for(int k=1;k<road.points.Length;k++){
            var first=road.points[k-1];var step=road.points[k]-first;if(step.sqrMagnitude<64)continue;
            var midpoint=first+step*.5f;var at=new Vector3(midpoint.x,0,midpoint.y);
            var delta=midpoint-new Vector2(origin.x,origin.z);
            candidates.Add((at,Mathf.Atan2(step.x,step.y)*Mathf.Rad2Deg,delta.magnitude-.15f*Mathf.Min(step.magnitude,150)));
        }
        candidates.Sort((a,b)=>a.score.CompareTo(b.score));
        for(int i=0;i<Mathf.Min(90,candidates.Count);i++){var site=candidates[i];Try(site.at,site.yaw);}
        foreach(float radius in SearchRadii)for(int i=0;i<12;i++){
            var offset=Quaternion.Euler(0,i*30+(guest?15:0),0)*Vector3.forward*radius;
            var at=origin+offset;Try(at,0);Try(at,90);
        }
        if(float.IsPositiveInfinity(best)){
            // Last resort for high-rise districts: find the lowest unobstructed approach over the whole map.
            for(int x=-2;x<=2;x++)for(int z=-2;z<=2;z++){
                var at=new Vector3(map.WorldX*x*.31f,0,map.WorldZ*z*.31f);Try(at,0);Try(at,90);
            }
        }
        if(float.IsPositiveInfinity(best))return false;
        center=bestAt;direction=bestYaw;return true;
    }
    // Check actual collision geometry at a mapped road centerline. A rooftop, sidewalk
    // or bridge below a different street must not qualify as the placement surface.
    internal static bool RoadContact(DistrictData map,Vector2 point,out RaycastHit hit){
        if(map.Boundary&&!map.Boundary.Contains(point,2)){hit=default;return false;}
        float height=map.ground.Height(point.x,point.y);
        return Physics.Raycast(new Vector3(point.x,height+2.5f,point.y),Vector3.down,out hit,5,1,QueryTriggerInteraction.Ignore)
            && hit.normal.y>.95f && hit.collider.name.StartsWith("Road bed",System.StringComparison.Ordinal);
    }
    static bool ClearStreet(DistrictData map,Vector3 at,Quaternion rotation,int type,float run){
        Vector3 forward=rotation*Vector3.forward,right=rotation*Vector3.right;
        for(float z=-4;z<run;z+=6){
            var middle=at+forward*(z+3);
            if(!RoadContact(map,new Vector2(middle.x,middle.z),out var surface))return false;
            foreach(int side in WheelSides){
                var wheel=middle+right*(side*1.5f);
                if(!RoadContact(map,new Vector2(wheel.x,wheel.z),out var contact)||Mathf.Abs(contact.point.y-surface.point.y)>.30f)return false;
            }
            int count=Physics.OverlapBoxNonAlloc(surface.point+Vector3.up*1.72f,new Vector3(Width[type]+.25f,1.37f,3.1f),spawnContacts,rotation,Physics.AllLayers,QueryTriggerInteraction.Collide);
            if(count==spawnContacts.Length)return false;
            for(int i=0;i<count;i++){
                var col=spawnContacts[i];
                if(!col.isTrigger||TrafficEnvelope(col)||col.gameObject.layer==10||col.gameObject.layer==12)return false;
            }
        }
        return true;
    }
    static readonly int[] WheelSides={-1,1};
    static readonly float[] StreetSteps={0,8,-8,16,-16,28,-28,44,-44,68,-68,96,-96};
    static bool LocateStreet(DistrictData map,Vector3 origin,int type,float yaw,out Vector3 center,out float direction){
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
                if(!ClearStreet(map,hit.point,rotation,type,type==0?34:22))continue;
                center=hit.point;direction=rotation.eulerAngles.y;return true;
            }
        }
        return false;
    }
    static readonly float[] PadLevels={.28f,1.2f,3.2f,7,13,24,40,65,85,110,140,180,235,310};
    static readonly float[] SearchRadii={28,58,95,155,225};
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
        var ahead=hull.position+planar*(Speed*1.65f+4);
        var aheadPoint=new Vector2(ahead.x,ahead.z);
        var boundary=map.Boundary;
        bool outside=boundary?!boundary.Contains(aheadPoint,6):Mathf.Abs(ahead.x)>map.WorldX-6||Mathf.Abs(ahead.z)>map.WorldZ-6;
        if(!Grounded&&outside){
            Vector2 towardInterior=boundary?boundary.ClosestEdge(aheadPoint)-aheadPoint:new Vector2(-hull.position.x,-hull.position.z);
            if(boundary&&boundary.Contains(aheadPoint))towardInterior=-towardInterior;
            float inward=Mathf.Atan2(towardInterior.x,towardInterior.y)*Mathf.Rad2Deg;
            heading=Mathf.MoveTowardsAngle(heading,inward,dt*48);
            planar=Quaternion.Euler(0,heading,0)*Vector3.forward;
        }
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
    void Move(float dt,Vector3 planarVelocity){
        var p=hull.position+dt*(planarVelocity+Vector3.up*vertical);
        if(map.Boundary){
            var inside=map.Boundary.KeepInside(new Vector2(hull.position.x,hull.position.z),new Vector2(p.x,p.z),5);
            p.x=inside.x;p.z=inside.y;
        }else{
            p.x=Mathf.Clamp(p.x,-map.WorldX+5,map.WorldX-5);p.z=Mathf.Clamp(p.z,-map.WorldZ+5,map.WorldZ-5);
        }
        var floor=map.ground.Height(p.x,p.z);
        if(Physics.Raycast(new Vector3(p.x,hull.position.y+1.2f,p.z),Vector3.down,out var hit,2000,1,QueryTriggerInteraction.Ignore))floor=Mathf.Max(floor,hit.point.y);
        bool contact=p.y<=floor+GroundOffset+(vertical>0?0:.015f);
        if(contact){p.y=floor+GroundOffset;vertical=Mathf.Max(0,vertical);roll=0;if(type==Helicopter){drift=Vector3.zero;Speed=0;}}
        Grounded=contact;
        var travel=p-hull.position;
        if(travel.sqrMagnitude>.000001f&&Physics.BoxCast(hull.position+Vector3.up*1.4f,new Vector3(Width[type]*.78f,.40f,1.1f),travel.normalized,out _,Quaternion.Euler(0,heading,0),travel.magnitude,1,QueryTriggerInteraction.Ignore)){
            p.x=hull.position.x;p.z=hull.position.z;Speed=0;drift=Vector3.zero;
            if(vertical>0){p.y=hull.position.y;vertical=0;}
            if(type!=Helicopter)throttle=0;
        }
        p.y=Mathf.Min(p.y,map.ground.Height(p.x,p.z)+480);
        HeightAboveGround=Mathf.Max(0,p.y-floor-GroundOffset);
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
    public void Dispose(){if(hull)Object.Destroy(hull.gameObject);if(deck)Object.Destroy(deck);}
}

