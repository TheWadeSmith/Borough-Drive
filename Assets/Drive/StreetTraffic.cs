using System;
using System.IO;
using UnityEngine;

[Serializable] public class TrafficCircuit {
    public Vector2[] points;
    public float[] elevations;
    public LaneStop[] stops;
    public TrafficRoadSpan[] roadSpans;
    public CivilianTrip trip;
    public bool destinationRoute;
    public bool IsTrip=>destinationRoute;
    public bool IsPortal=>open&&!IsTrip;
    public bool Usable=>!IsTrip||open&&trip!=null&&trip.Valid&&points?.Length>=2&&
        step>0&&float.IsFinite(step)&&stops!=null&&elevations?.Length==points.Length&&
        Array.TrueForAll(elevations,float.IsFinite);
    bool hasSpanStations;
    public float step;
    public bool open;
    public string entryWay,exitWay;
    public int entryDirection,exitDirection;
    public int Segments=>open?points.Length-1:points.Length;
    public float Length=>Segments*step;
    public float Station(float distance)=>open?Mathf.Clamp(distance,0,Length):Mathf.Repeat(distance,Length);
    public void PreparePostedSpeeds(){
        hasSpanStations=false;
        if(roadSpans==null||roadSpans.Length==0)return;
        float previous=0;
        foreach(var span in roadSpans){
            if(span==null||!(span.endMeters>previous)||float.IsInfinity(span.endMeters))return;
            previous=span.endMeters;
        }
        // Older spans have no stations. A partial sequence cannot safely identify the current road.
        hasSpanStations=Mathf.Abs(previous-Length)<.01f;
    }
    internal int SpanAt(float distance){
        if(!hasSpanStations)return -1;
        float station=Station(distance);
        int first=0,last=roadSpans.Length-1;
        while(first<last){
            int middle=first+(last-first)/2;
            if(station<roadSpans[middle].endMeters)last=middle;
            else first=middle+1;
        }
        return first;
    }
    public float CruiseSpeed(float distance,int driver,float fallback){
        int span=SpanAt(distance);
        if(span<0)return fallback;
        var limit=roadSpans[span].postedSpeed;
        if(limit==null||!(limit.value>0)||float.IsInfinity(limit.value))return fallback;
        float metersPerSecond;
        switch(limit.unit){
            case "mph":metersPerSecond=limit.value*.44704f;break;
            case "km/h":metersPerSecond=limit.value/3.6f;break;
            default:return fallback;
        }
        float preference=.90f+(driver*17%39)*(.10f/38);
        // Junction decisions still use the existing 32 m lookahead.
        return Mathf.Min(metersPerSecond,16f)*preference;
    }
    public float Ahead(float from,float to)=>open?(to>=from?to-from:float.PositiveInfinity):Mathf.Repeat(to-from,Length);
    public void Sample(float distance,out int first,out int next,out float blend){
        float sample=Station(distance)/step;
        first=Mathf.Min((int)sample,Segments-1);next=(first+1)%points.Length;blend=sample-first;
    }
    public Vector2 At(float distance){
        Sample(distance,out int a,out int b,out float blend);
        return Vector2.Lerp(points[a],points[b],blend);
    }
}
[Serializable] public class CivilianTrip {
    public string placeId,name,arrivalId,arrivalWay,arrivalKind,access;
    public float distanceToPlace,arrivalForwardX,arrivalForwardZ;
    public bool Valid=>!string.IsNullOrWhiteSpace(placeId)&&!string.IsNullOrWhiteSpace(name)&&
        !string.IsNullOrWhiteSpace(arrivalId)&&!string.IsNullOrWhiteSpace(arrivalWay)&&
        arrivalKind=="mapped curb near place"&&!string.IsNullOrWhiteSpace(access)&&
        distanceToPlace>=0&&distanceToPlace<=32;
}
[Serializable] public class TrafficRoadSpan {
    public string osmWay,fromNode,toNode;
    public int direction;
    public float endMeters;
    public TrafficPostedSpeed postedSpeed;
}
[Serializable] public class TrafficPostedSpeed {
    public float value;
    public string unit;
}
[Serializable] public class LaneStop {public float at;public int control;}
[Serializable] public class RoadControl {
    public float x,z,poleX,poleZ,yaw,mastX,mastZ,mastSpan,mastHeight;
    public float paintSpan,paintOffset,paintRoom;
    public bool unpaintedApproach;
    public bool HasPaintSpan=>paintSpan>=1&&paintSpan<=60&&paintOffset>=0&&paintOffset<=30;
    public int group,phase,kind;
    public bool Overhead=>kind==0&&mastSpan>=1.5f&&mastSpan<=11&&mastHeight>=5&&mastHeight<=8
        &&(new Vector2(mastX-poleX,mastZ-poleZ)).sqrMagnitude<45*45;
    public Vector2 VisualPole=>Overhead?new Vector2(mastX,mastZ):new Vector2(poleX,poleZ);
}
[Serializable] public class SpeedLimitSign {public float x,z,yaw;public int mph;}
[Serializable] public class CircuitSet {public TrafficCircuit[] routes; public RoadControl[] controls; public SpeedLimitSign[] speedSigns;}

public sealed partial class StreetTraffic : MonoBehaviour
{
    public const int Capacity=192;
    int allocated;
    float nextPopulate;
    bool populatePending;
    int laneCapacity=Capacity;
    int BaseTarget=>Mathf.Min(laneCapacity,PopulationScale.Target(session.MapId==0?24:28,Density));
    public int Target=>!PopulationScale.Regional(session)?BaseTarget:
        Watching?Mathf.Max(BaseTarget,ActiveCount):regionalTarget;
    public int ActiveCount {get{int n=0;for(int i=0;i<Count;i++)if(cars[i].Active&&!cars[i].parked.valid)n++;return n;}}
    float nextTrim;
    int requestedSlots;
    public int Density {get;private set;}=1;
    public int Count {get;private set;}
    public int Received {get;private set;}
    public float Travelled {get;private set;}
    sealed class Vehicle {
        public Rigidbody body;
        public bool Active=>body is not null && body.gameObject.activeSelf;
        public BoxCollider hull;
        public Renderer render;
        public Transform occupant;public int outfit=-1;
        public int route;
        public float tripParkedUntil;
        public float distance,speed,target,freeSpeed,nextSense,received,stoppedAt=-1;
        public int cleared=-1,served=-1;public bool fresh;
        public VehicleLampState lampState;
        public float nextLamps,lastLampSpeed,brakeUntil;
        public float blockedSince=-1,nextBypass,recoverUntil,netYaw,bypassStart,bypassSide,bypassTravel;
        public float stuckSince=-1,heldSince=-1,reverseUntil;public int attempts,ahead=-1;public bool signalHold,gliding;
        public Collider blocker;
        public Vector3 obstructionStart;
        public float nextRouteChoice,shoulderWait=-1;
        public string lastTurnNode,recentTripPlace;
        public uint dispatchCount;
        public bool shoulderBypass,shoulderReturn,junctionYield;
        public float panicUntil,panicOffset,panicSide,panicLaneOffset,nextPanicLaneCheck,yieldDistance,yieldUntil;
        public float nextCabinImpact;
        public float bypassLength=BypassLength;
        public Vector2 roadStart,roadAxis;
        public float roadHalfWidth;
        public StreetLine passStreet;
        public int firstSegment,lastSegment;
        public bool wantsOut,forwardPass;
        public bool rejoining,officerOutside,responding,responseBacking,responseHasPath,netPose;
        public Vector3 responseGoal;
        public Quaternion responseHeading;
        public float responseSpeed,responseClearSpeed;
        public Vector3 netPosition;
        public bool impactRecovery,netImpact,followingImpact,netSuperImpact,followingSuperImpact,superImpactRighting;
        public Quaternion netSuperImpactRotation;
        public float superImpactStarted,superImpactPoseUntil,superImpactContactUntil;
        public bool InSuperImpact=>body.useGravity||superImpactRighting;
        public float nextImpactSearch,impactPoseUntil,impactSupportUntil,impactSupportY;
        public Collider impactSupport;
        public ImpactPath impactPath;
        public byte revision;public ParkedCar parked;public CoupeBody parkedVisual;public VehicleWear wear;
    }
    readonly Vehicle[] cars=CreateSlots();
    static Vehicle[] CreateSlots(){
        var slots=new Vehicle[Slots];
        for(int i=0;i<slots.Length;i++)slots[i]=new Vehicle();
        return slots;
    }
    readonly RaycastHit[] hits=new RaycastHit[20];
    TrafficCircuit[] routes;
    RoadControl[] controls;
    float[] clearance;
    TrafficSignals signals;
    float signalTime;
    public float Clock=>signalTime;
    public int ControlCount=>controls.Length;
    public int StopsObserved {get;private set;}
    DistrictSession session;
    Material paint;
    MaterialPropertyBlock lampBlock;
    System.Random random;
    bool Watching=>session.Link&&session.Link.IsGuest;
    public void Initialize(DistrictSession owner){
        lampBlock=new MaterialPropertyBlock();
        session=owner;random=new System.Random(543+owner.MapId);
        var data=JsonUtility.FromJson<CircuitSet>(owner.Location.Load<TextAsset>("TrafficRoutes").text);
        controls=data.controls??Array.Empty<RoadControl>();
        routes=Array.FindAll(data.routes??Array.Empty<TrafficCircuit>(),route=>route!=null&&route.Usable);
        var boundary=owner.Map.Boundary;
        if(boundary&&boundary.UsesMappedOutline)
            routes=Array.FindAll(routes,route=>RouteInside(route,boundary));
        foreach(var route in routes)route.PreparePostedSpeeds();
        if(owner.Location.area!=null&&routes.Length>0){
            // Every circuit is equally likely at spawn. Limit the queue on lane
            // sections shared by many circuits, especially in very small maps.
            var probability=new System.Collections.Generic.Dictionary<Vector3Int,float>();
            foreach(var route in routes){
                if(route.open)continue;
                for(int i=0;i<route.points.Length;i++){
                    var p=route.points[i];var dir=route.points[(i+1)%route.points.Length]-p;
                    int heading=Mathf.RoundToInt(Mathf.Atan2(dir.x,dir.y)*2/Mathf.PI)&3;
                    var cell=new Vector3Int(Mathf.FloorToInt(p.x/16),Mathf.FloorToInt(p.y/16),heading);
                    probability.TryGetValue(cell,out var previous);
                    probability[cell]=previous+1f/(routes.Length*route.points.Length);
                }
            }
            var weights=new System.Collections.Generic.List<float>(probability.Values);weights.Sort();
            if(weights.Count>0)laneCapacity=Mathf.Clamp(Mathf.FloorToInt(.48f/weights[(int)((weights.Count-1)*.98f)]),3,Capacity);
        }
        clearance=TrafficSignals.PlaceStopLines(controls,routes,owner.Map);
        signals=new TrafficSignals(transform,controls,owner.Map.ground,owner.Furniture,data.speedSigns);


        if(StreamsTraffic)IndexTrafficSites();
        SetDensity(PopulationScale.Traffic,false);
    }
    static bool RouteInside(TrafficCircuit route,DistrictBoundary boundary){
        var points=route.points;
        foreach(var point in points)if(!boundary.Contains(point,4))return false;
        for(int i=route.open?1:0,j=route.open?0:points.Length-1;i<points.Length;j=i++){
            // Saved routes normally sample every 1.75 m. Check longer legacy
            // links too, so a chord across a notch cannot cross the barrier.
            int checks=Mathf.CeilToInt(Vector2.Distance(points[j],points[i])/4);
            for(int k=1;k<checks;k++)
                if(!boundary.Contains(Vector2.Lerp(points[j],points[i],(float)k/checks),4))return false;
        }
        return true;
    }

    void EnsureSlots(int count){
        for(int i=allocated;i<count;i++)EnsureVehicle(i);
        allocated=Mathf.Max(allocated,count);
    }
    // A distant slot ID (especially a promoted lot car) does not need Unity
    // bodies, renderers and colliders for every inactive ID before it.
    const RigidbodyConstraints TrafficBodyConstraints=RigidbodyConstraints.FreezeRotationX|RigidbodyConstraints.FreezeRotationZ;
    void EnsureVehicle(int i){
        if(cars[i].body is not null)return;
        var go=new GameObject("Local traffic "+(i+1));go.transform.SetParent(transform,false);go.layer=11;
        int model=TrafficBody.Model(i,session.Location.key);
        TireContact.Attach(go.transform,DriveCar.LengthScale(model));
        go.AddComponent<MeshFilter>().sharedMesh=TrafficBody.MeshFor(model);
        var renderer=go.AddComponent<MeshRenderer>();renderer.sharedMaterials=CityFleet.Road(model).materials;
        var body=go.AddComponent<Rigidbody>();body.isKinematic=true;body.interpolation=RigidbodyInterpolation.None;
        body.collisionDetectionMode=CollisionDetectionMode.Discrete;
        body.useGravity=false;body.mass=DriveCar.TrafficMass(model);
        body.constraints=TrafficBodyConstraints;
        var box=go.AddComponent<BoxCollider>();TrafficBody.FitCollider(box,model);
        DriveCar.AddAvoidanceShape(go);
        var car=cars[i];
        car.body=body;car.hull=box;car.render=renderer;car.freeSpeed=6.8f+(i*17%39)*.10f;
        cars[i].wear=go.AddComponent<VehicleWear>();cars[i].wear.Authoritative=!Watching;cars[i].wear.Bind(model,null,renderer);
        cars[i].wear.Traffic=this;cars[i].wear.Slot=(byte)i;
        ApplyFinish(i);go.SetActive(false);
    }
    public void SetDensity(int level,bool save){
        if(Watching)return;
        int previous=Density;
        Density=Mathf.Clamp(level,0,PopulationScale.TrafficMax);
        if(save){PlayerPrefs.SetInt("Borough.TrafficScale",Density);PlayerPrefs.Save();}
        bool regional=PopulationScale.Regional(session);
        requestedSlots=routes.Length==0||Density==0?0:regional?Capacity:BaseTarget;
        if(regional)
        {
            regionalTarget=0;
            if(requestedSlots>0)PopulateNearby(8,Density<previous);
        }
        else Populate(8);
        if(!regional||requestedSlots==0)Trim();
    }
    void Populate(int batch){
        if(StreamsTraffic){PopulateNearby(batch);return;}
        int limit=Mathf.Min(requestedSlots,RoadCount+batch);
        EnsureSlots(limit);
        for(int i=0;i<limit;i++){
            if(cars[i].Active)continue;
            var car=cars[i];bool found=false;
            for(int search=0;search<64&&!found;search++){
                car.route=random.Next(routes.Length);
                car.distance=(float)random.NextDouble()*routes[car.route].Length;
                Vector3 pos=Position(car,0);
                if(session.Car.NearStartingPad(pos)||(pos-session.Car.Body.position).sqrMagnitude<28*28 || (session.Link&&session.Link.Peer&&(pos-session.Link.Peer.transform.position).sqrMagnitude<22*22))continue;
                if(i%3==0 && search<32 && (pos-session.PlayerPosition).sqrMagnitude>150*150)continue;
                var rotation=Rotation(car);
                if(Physics.CheckBox(pos+rotation*car.hull.center,car.hull.size*.5f,rotation,Physics.AllLayers,QueryTriggerInteraction.Ignore))continue;
                found=true;
                // Leave room to brake in this lane while allowing cars abreast in other lanes.
                for(int j=0;j<Count;j++){
                    if(j==i||!cars[j].Active)continue;
                    var gap=cars[j].body.position-pos;
                    if(gap.sqrMagnitude<9*9 && Mathf.Abs(Vector3.Dot(gap,rotation*Vector3.right))<2.4f && Mathf.Abs(gap.y)<2.5f){found=false;break;}
                }
            }
            if(!found){populatePending=true;nextPopulate=Time.unscaledTime+.65f;return;}
            Count=Mathf.Max(Count,i+1);
            car.speed=0;car.target=0;car.cleared=car.served=-1;car.stoppedAt=-1;car.nextSense=Time.fixedTime+i*.012f;
            if(!car.parked.valid)car.wear.SetState(0);
            if(!car.parked.valid)SetOccupant(car,session.Crowd.EjectedOutfit(i,Position(car,0)));
            Enable(car,true);
        }
        populatePending=limit<requestedSlots;
        nextPopulate=Time.unscaledTime+.12f;
    }
    void Trim(){
        for(int i=requestedSlots;i<Count;i++){
            if(cars[i].Active&&!cars[i].responding&&!cars[i].parked.valid&&!cars[i].InSuperImpact&&!IsRidden(i))Enable(cars[i],false);
        }
        while(Count>0&&!cars[Count-1].Active)Count--;
    }
    void ApplyFinish(int id){
        var c=cars[id];c.render.GetPropertyBlock(lampBlock);
        lampBlock.SetColor("_BodyTint",CoupeBody.PaintColor(PaintAt(id)));
        int type=TrafficBody.Model(id,session.Location.key);
        lampBlock.SetFloat("_RestLength",DriveCar.LengthScale(type));
        VehicleLampGeometry.Bind(type,lampBlock);
        c.lampState=VehicleLampState.Off;
        c.render.SetPropertyBlock(lampBlock);
    }
    void Enable(Vehicle c,bool active){
        if(c.body is null)return;
        ResetRoadLamps(c);
        if(!active){c.officerOutside=false;c.shoulderBypass=false;c.body.useGravity=false;c.superImpactRighting=false;c.body.constraints=TrafficBodyConstraints;c.body.gameObject.SetActive(false);return;}
        if(!Watching&&!c.parked.valid&&!c.Active){
            c.dispatchCount++;
            if(routes[c.route].IsTrip)c.recentTripPlace=routes[c.route].trip.placeId;
        }
        Vector3 p=c.parked.valid?c.parked.position:Position(c,0);
        Quaternion q=c.parked.valid?Quaternion.Euler(0,c.parked.yaw,0):Rotation(c);
        Place(c,p,q);
    }
    static void Place(Vehicle c,Vector3 p,Quaternion q){
        // Insert the collider directly at its destination. MovePosition from a pooled or
        // inactive Rigidbody's previous pose would sweep across several city blocks.
        if(!c.body.isKinematic){c.body.linearVelocity=Vector3.zero;c.body.angularVelocity=Vector3.zero;c.body.isKinematic=true;}
        c.body.useGravity=false;c.body.constraints=TrafficBodyConstraints;
        c.netSuperImpact=c.followingSuperImpact=c.superImpactRighting=false;c.superImpactPoseUntil=0;
        c.rejoining=c.impactRecovery=c.netImpact=c.followingImpact=false;c.impactPath=null;c.impactPoseUntil=0;
        c.blocker=c.impactSupport=null;c.blockedSince=-1;c.recoverUntil=0;c.bypassSide=0;
        c.shoulderBypass=c.shoulderReturn=c.junctionYield=false;c.shoulderWait=-1;
        c.nextRouteChoice=0;c.lastTurnNode=null;
        c.stuckSince=c.heldSince=-1;c.reverseUntil=0;c.attempts=0;c.ahead=-1;c.signalHold=c.gliding=false;
        c.panicUntil=c.panicOffset=c.panicLaneOffset=c.nextPanicLaneCheck=c.yieldDistance=c.yieldUntil=0;c.wantsOut=false;c.forwardPass=false;
        var obj=c.body.gameObject;obj.SetActive(false);
        c.tripParkedUntil=0;
        obj.transform.SetPositionAndRotation(p,q);obj.SetActive(true);
        c.body.position=p;c.body.rotation=q;c.fresh=true;
    }
    Vector3 Position(Vehicle c,float ahead)=>RoutePoint(routes[c.route],c.distance+ahead);
    Vector3 RoutePoint(TrafficCircuit route,float station){
        var p=route.At(station);float y;
        if(route.elevations!=null&&route.elevations.Length==route.points.Length){
            route.Sample(station,out int a,out int b,out float blend);
            y=Mathf.Lerp(route.elevations[a],route.elevations[b],blend);
        }else y=session.Map.ground.Height(p.x,p.y);
        return new Vector3(p.x,y-.025f,p.y);
    }
    Quaternion Rotation(Vehicle c)=>Quaternion.LookRotation(Position(c,1.7f)-Position(c,-1.7f),Vector3.up);
    static float TurnSpeedFactor(float alignment)=>Mathf.Lerp(.48f,1,Mathf.InverseLerp(.55f,.98f,alignment));
    static float ApproachTrafficSpeed(float speed,float target,bool urgent)=>
        Mathf.MoveTowards(speed,target,(speed>target?6.8f:urgent?4.8f:1.9f)*Time.fixedDeltaTime);
    float ClearSpeedAhead(int id,Vehicle car,Vector3 pos,Vector3 forward,bool onRoute){
        float watch=11+car.speed*1.6f;
        // A pursuit waypoint can turn away before the end of the straight sensing corridor.
        if(!onRoute)watch=Mathf.Min(watch,Mathf.Max(2f,Planar(car.responseGoal-pos).magnitude));
        var half=car.hull.size*.5f;
        var nose=pos+car.body.rotation*(car.hull.center+Vector3.forward*(half.z-.25f));
        int count=Physics.BoxCastNonAlloc(nose,new Vector3(half.x+.08f,half.y*.72f,.18f),forward,hits,car.body.rotation,watch,Physics.AllLayers,QueryTriggerInteraction.Collide);
        Collider obstructing=null;float nearest=float.PositiveInfinity;
        bool inLane=onRoute&&(Position(car,0)-pos).sqrMagnitude<1.5f*1.5f;
        for(int h=0;h<count;h++){
            var hit=hits[h];
            if(hit.rigidbody==car.body||hit.normal.y>.65f||!TrafficContact(hit.collider))continue;
            if(inLane&&hit.distance>0&&!OnPath(car,hit.point,hit.distance))continue;
            // Two cars meeting at a merge can each see the other ahead. The lower slot goes first.
            int other=TrafficSlot(hit.collider);
            if(other>id&&cars[other].ahead==id&&cars[other].speed<.5f)continue;
            if(hit.distance<nearest){nearest=hit.distance;obstructing=hit.collider;}
        }
        car.ahead=obstructing?TrafficSlot(obstructing):-1;
        bool canPass=obstructing&&IsBypassObstacle(obstructing);
        float standOff=canPass?7f:1.3f;
        float target=count==hits.Length?0:float.PositiveInfinity;
        if(obstructing)target=Mathf.Min(target,Mathf.Sqrt(8*Mathf.Max(0,nearest-standOff)));
        float moving=car.body.isKinematic?car.speed:Planar(car.body.linearVelocity).magnitude;
        if(moving<.6f&&car.speed<.6f&&nearest<standOff+.8f&&canPass){
            if(car.blocker!=obstructing||car.blockedSince<0||(car.obstructionStart-pos).sqrMagnitude>.7f*.7f){
                car.blocker=obstructing;car.blockedSince=Time.time;car.obstructionStart=pos;
            }
        }else{car.blocker=null;car.blockedSince=-1;}
        return target;
    }
    float Desired(int id){
        var car=cars[id];
        car.junctionYield=false;
        if(car.wantsOut||ShouldWaitAtDoor(id)){car.blocker=null;car.blockedSince=-1;return 0;}
        Vector3 pos=car.body.position,forward=car.body.rotation*Vector3.forward;
        if(car.wear.Condition<=0)return 0;
        var lane=routes[car.route];
        float target=lane.CruiseSpeed(car.distance,id,car.freeSpeed)*Mathf.Lerp(.38f,1,car.wear.Condition/100);
        if(lane.IsPortal&&IsRidden(id))
            target=Mathf.Min(target,Mathf.Sqrt(7*Mathf.Max(0,lane.Length-car.distance-.5f)));
        bool panicking=Time.time<car.panicUntil;
        target=GunfireCruiseTarget(target,panicking);
        if(lane.IsTrip)target=TripSpeed(car,lane,target);
        if(car.wear.FlatMask!=0)target=Mathf.Min(target,panicking?4.6f:2.2f);
        var future=Position(car,8)-pos;
        target*=TurnSpeedFactor(Vector3.Dot(forward,future.normalized));
        target=Mathf.Min(target,ClearSpeedAhead(id,car,pos,forward,true));
        // Look across intersecting routes before their bodies enter our lane. Stable priority prevents mutual yielding.
        for(int j=0;j<id;j++){
            var other=cars[j];if(other.parked.valid||!other.Active)continue;if((other.body.position-pos).sqrMagnitude>24*24)continue;
            if(Mathf.Abs(Vector3.Dot(forward,other.body.rotation*Vector3.forward))>.9f||other.speed<.4f)continue;
            for(float t=.5f;t<=2;t+=.5f){
                if((Position(car,Mathf.Max(2,car.speed)*t)-Position(other,Mathf.Max(1,other.speed)*t)).sqrMagnitude>4.8f*4.8f)continue;
                car.junctionYield=true;
                target=Mathf.Min(target,Mathf.Max(0,car.speed-4));break;
            }
        }
        LaneStop upcoming=null;float gap=32;
        foreach(var stop in routes[car.route].stops){
            float d=routes[car.route].Ahead(car.distance,stop.at);
            if(d<gap){gap=d;upcoming=stop;}
        }
        car.signalHold=false;
        if(upcoming==null){car.cleared=car.served=-1;car.stoppedAt=-1;return target;}
        // Past the line: finish clearing the junction whatever the light does.
        if(car.cleared==upcoming.control)return target;
        var control=controls[upcoming.control];
        float room=gap-StopOffset;
        bool canStop=room>.2f+car.speed*car.speed/10;
        bool stopSign=control.kind==1 || signals.Dark(upcoming.control);
        bool hold=false;
        if(stopSign)hold=car.served!=upcoming.control;
        else if(control.kind==0)hold=TrafficSignals.Aspect(control,signalTime)!=2&&(canStop||car.speed<1.5f);
        // Don't block the box: wait at the line until the far side has room for this car.
        if(!hold&&canStop&&ExitBlocked(car,upcoming))hold=true;
        car.signalHold=hold;
        if(!hold){
            if(room<.6f)car.cleared=upcoming.control;
            car.stoppedAt=-1;return target;
        }
        if(gap<25){car.blockedSince=-1;car.blocker=null;}
        target=Mathf.Min(target,Mathf.Sqrt(2*3.4f*Mathf.Max(0,room)));
        if(room<.32f&&car.speed<.55f){
            if(car.stoppedAt<0){car.stoppedAt=Time.time;StopsObserved++;}
            if(stopSign&&car.served!=upcoming.control&&Time.time-car.stoppedAt>1.05f)car.served=upcoming.control;
        }
        return target;
    }
    // The forward sweep is straight, so in a corner it reaches across the curb to signal masts, sign
    // posts and building corners. Only what lies on the lane ahead is in the car's way.
    bool OnPath(Vehicle car,Vector3 point,float reach){
        var route=routes[car.route];var p=new Vector2(point.x,point.z);float lane=car.hull.size.x*.5f+.4f;
        var a=route.At(car.distance);
        for(float d=1.5f;d<=reach+car.hull.size.z+3;d+=1.5f){
            var b=route.At(car.distance+d);
            if(TrafficSignals.SegmentDistance(p,a,b)<lane)return true;
            a=b;
        }
        return false;
    }
    int TrafficSlot(Collider part){
        var body=part.attachedRigidbody;
        return body&&body.TryGetComponent<VehicleWear>(out var wear)&&wear.Traffic==this?wear.Slot:-1;
    }
    // Lane distance from a car's centre to the stop line when its nose is at the line.
    const float StopOffset=2.3f;
    // A stationary or crawling vehicle where this car would come to rest after crossing the junction.
    bool ExitBlocked(Vehicle car,LaneStop stop){
        var route=routes[car.route];
        float from=stop.at+clearance[stop.control]-1,to=from+car.hull.size.z+2.5f;
        var player=session.Car.Body;var peer=session.Link.Peer;
        for(float d=from;d<=to;d+=1.5f){
            var p=route.At(d);
            for(int j=0;j<Count;j++){
                var other=cars[j];if(other==car||!other.Active||SpeedAt(j)>2.5f)continue;
                var q=other.body.position;if((new Vector2(q.x,q.z)-p).sqrMagnitude<1.7f*1.7f)return true;
            }
            if(player&&player.gameObject.activeInHierarchy&&player.linearVelocity.sqrMagnitude<6.25f&&
               (new Vector2(player.position.x,player.position.z)-p).sqrMagnitude<1.9f*1.9f)return true;
            if(peer&&peer.Velocity.sqrMagnitude<6.25f&&(new Vector2(peer.transform.position.x,peer.transform.position.z)-p).sqrMagnitude<1.9f*1.9f)return true;
        }
        return false;
    }
    internal int DriverOutfit(int slot){
        // Guest snapshot processing can read outfits before it updates Count.
        if(slot<0||slot>=cars.Length)return 0;
        var car=cars[slot];
        if(car.body is null||!car.body||!car.Active)return 0;
        return car.outfit>=0?car.outfit:session.Crowd.EjectedOutfit(slot,car.body.position);
    }
    static void SetOccupant(Vehicle car,int outfit){
        if(car.outfit==outfit)return;
        if(car.occupant){car.occupant.gameObject.SetActive(false);Destroy(car.occupant.gameObject);car.occupant=null;}
        car.outfit=outfit;
    }
    void ShowOccupant(int slot,Vehicle car){
        bool visible=!car.officerOutside&&!car.parked.valid&&(car.body.position-session.PlayerPosition).sqrMagnitude<38*38;
        if(!visible){if(car.occupant&&car.occupant.gameObject.activeSelf)car.occupant.gameObject.SetActive(false);return;}
        if(!car.occupant){
            car.occupant=new GameObject("Traffic driver").transform;car.occupant.SetParent(car.body.transform,false);
            int model=ModelAt(slot);car.occupant.localPosition=CoupeBody.SeatAnchor(model,-1);
            if(car.outfit<0)car.outfit=session.Crowd.EjectedOutfit(slot,car.body.position);
            var rig=new WalkerRig(car.occupant,session.Crowd.Outfits[car.outfit]);
            if(TrafficBody.PatrolDriver(slot))rig.SetOfficerUniform(true);
            rig.Boarding(1,0,model);
        }
        if(!car.occupant.gameObject.activeSelf)car.occupant.gameObject.SetActive(true);
    }
    internal bool RoadEngineRunning(int id)=>id>=0&&id<Count&&RoadEngineRunning(cars[id]);
    static bool RoadEngineRunning(Vehicle c)=>c.Active&&!c.parked.valid&&
        c.wear.Condition>0&&!c.wear.Burning;

    void ResetRoadLamps(Vehicle c){
        c.nextLamps=c.brakeUntil=c.lastLampSpeed=0;
        SetRoadLamps(c,VehicleLampState.Off);
    }

    // The two closest running cars contribute measured beams to the surface lighting.
    internal int FillTrafficHeadBeams(Vector3 eye,Vector4[] positions,Vector4[] directions){
        int first=-1,second=-1;
        float near=65*65,next=65*65;
        for(int i=0;i<Count;i++){
            if(!RoadEngineRunning(i)||(cars[i].lampState&VehicleLampState.Head)==0)continue;
            float distance=(cars[i].body.position-eye).sqrMagnitude;
            if(distance<near){second=first;next=near;first=i;near=distance;}
            else if(distance<next){second=i;next=distance;}
        }
        int count=0;
        for(int pair=0;pair<2;pair++){
            int id=pair==0?first:second;
            if(id<0)break;
            for(int side=0;side<2;side++){
                VehicleLampGeometry.HeadBeam(ModelAt(id),cars[id].body.transform,side,out var p,out var d);
                positions[count]=new Vector4(p.x,p.y,p.z,.62f);
                directions[count++]=d;
            }
        }
        return count;
    }

    void UpdateLamps(Vehicle c){
        if(Watching)return;
        if(!RoadEngineRunning(c)){
            if(c.lampState!=VehicleLampState.Off)ResetRoadLamps(c);
            return;
        }
        // Publish host brake, turn and reversing intent with the existing pose record.
        float now=Time.fixedTime;
        if(now<c.nextLamps)return;
        c.nextLamps=now+.1f;
        if(c.speed+.09f<c.lastLampSpeed)c.brakeUntil=now+.36f;
        c.lastLampSpeed=c.speed;
        bool braking=c.speed<.35f||now<c.brakeUntil;
        var route=routes[c.route];
        Vector2 at=route.At(c.distance),before=at-route.At(c.distance-2);
        Vector2 after=route.At(c.distance+Mathf.Clamp(5+c.speed*1.25f,7,16))-at;
        float turn=c.responding?-Mathf.DeltaAngle(c.body.rotation.eulerAngles.y,c.responseHeading.eulerAngles.y):Vector2.SignedAngle(before,after);
        bool pulse=Mathf.Repeat(signalTime,.84f)<.42f;
        bool left=turn>18,right=turn< -18;
        bool headlights=session.Extras&&session.Extras.Night;
        bool reverse=(!c.body.isKinematic&&Vector3.Dot(c.body.linearVelocity,c.body.rotation*Vector3.forward)<-.28f)||
            now<c.reverseUntil||c.responding&&c.responseBacking&&c.speed>.28f||c.impactRecovery&&c.impactPath!=null&&c.impactPath.reversing;
        var lamps=headlights?VehicleLampState.Head:VehicleLampState.Off;
        if(braking)lamps|=VehicleLampState.Brake;
        if(reverse)lamps|=VehicleLampState.Reverse;
        if(left)lamps|=VehicleLampState.Left;
        if(right)lamps|=VehicleLampState.Right;
        if(pulse&&(left||right))lamps|=VehicleLampState.Flash;
        SetRoadLamps(c,lamps);
    }
    void SetRoadLamps(Vehicle c,VehicleLampState state){
        if(state==c.lampState)return;
        c.lampState=state;
        c.render.GetPropertyBlock(lampBlock);
        VehicleLampGeometry.SetState(lampBlock,state);
        c.render.SetPropertyBlock(lampBlock);
        c.wear.SyncRoadLamps(state);
    }
    void FixedUpdate(){
        if(!session||!session.Ready)return;
        if(!Watching&&Count>requestedSlots&&Time.unscaledTime>=nextTrim){nextTrim=Time.unscaledTime+.4f;Trim();}
        if(!Watching){
            if(StreamsTraffic)StreamTrafficActivity();
            else if(populatePending&&Time.unscaledTime>=nextPopulate)Populate(4);
        }
        UpdateLots();
        signalTime+=Time.fixedDeltaTime;signals.Update(signalTime);
        for(int i=0;i<Count;i++){
            var c=cars[i];
            if(!c.Active)continue;
            c.wear.Authoritative=!Watching;
            if(!Watching&&c.followingSuperImpact){
                c.followingSuperImpact=c.netSuperImpact=false;
                c.body.isKinematic=false;c.body.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;
                c.body.constraints=RigidbodyConstraints.None;c.body.useGravity=true;c.superImpactStarted=Time.fixedTime;
            }
            if(!Watching&&c.body.useGravity){
                float elapsed=Time.fixedTime-c.superImpactStarted;
                if(elapsed>4f&&c.body.position.y<session.Map.ground.Height(c.body.position.x,c.body.position.z)-4f){
                    Retire(i);continue;
                }
                // A body can settle between obstacles without touching an upward-facing surface.
                if(elapsed>3f&&(c.body.IsSleeping()||c.body.linearVelocity.sqrMagnitude<.12f))LandSuperImpact(i,c);
                if(c.body.useGravity&&(!c.superImpactRighting||RightSuperImpact(i,c))){UpdateLamps(c);continue;}
            }
            if(Watching&&c.followingSuperImpact&&FollowSuperImpactPose(c)){UpdateLamps(c);continue;}
            // Evacuate even when a human is still riding or the car was on a bypass.
            if(!Watching&&!c.parked.valid&&c.wear.Condition<=0){
                Abandon(i,c);
                continue;
            }
            ShowOccupant(i,c);
            if(c.fresh){c.fresh=false;continue;}
            if(!Watching&&!c.responding&&(c.wear.State!=0||c.parked.valid&&(c.parked.condition<100||c.parked.abandoned))&&!IsRidden(i)&&session.Crowd.SceneVacant(c.body.position)){
                Retire(i);continue;
            }
            if(!Watching&&!c.responding&&Stranded(c)&&!IsRidden(i)&&session.Crowd.SceneVacant(c.body.position)){
                Respawns++;Retire(i);continue;
            }
            if(!Watching&&c.followingImpact){
                c.followingImpact=c.netImpact=false;
                if(TrafficImpact(i,c))BeginImpactRecovery(c);
            }
            UpdateBodyMode(c);
            if(Watching&&c.followingImpact&&FollowImpactPose(c)){UpdateLamps(c);continue;}
            if(!Watching&&c.impactRecovery){
                if(c.wantsOut&&SpeedAt(i)<.85f&&!IsRidden(i)){Abandon(i,c);continue;}
                // The body owns motion through impact and re-entry. Route intent resumes after alignment.
                if(RecoverImpact(i,c)){UpdateLamps(c);continue;}
            }
            if(!Watching&&Recovering(c)){UpdateLamps(c);continue;}
            if(!Watching&&c.rejoining&&!c.parked.valid){
                var lane=Position(c,0);var gap=lane-c.body.position;
                if(gap.sqrMagnitude>1){
                    var step=Vector3.MoveTowards(c.body.position,lane,3*Time.fixedDeltaTime);
                    var joinHeading=gap.sqrMagnitude>4?Quaternion.LookRotation(gap):Rotation(c);
                    c.speed=3;MoveTraffic(c,step,joinHeading);UpdateLamps(c);continue;
                }
                c.rejoining=false;
            }
            if(!Watching&&c.responding&&!c.parked.valid){
                DrivePatrol(i,c);UpdateLamps(c);continue;
            }
            if(!Watching&&c.wantsOut&&SpeedAt(i)<.85f&&!IsRidden(i)){Abandon(i,c);continue;}
            if(c.parked.valid){ParkedMotion(c);continue;}
            if(!Watching&&c.yieldUntil>Time.time&&!c.wear.Burning&&!c.wantsOut){
                GivePassingRoom(i,c);UpdateLamps(c);continue;
            }
            if(!Watching&&c.bypassSide!=0){DriveBypass(i,c);UpdateLamps(c);continue;}
            if(c.wear.Burning||c.wear.Condition<=0){
                c.speed=c.target=0;MoveTraffic(c,c.body.position,c.body.rotation,true);UpdateLamps(c);continue;
            }
            if(!Watching){
                if(Time.fixedTime>=c.nextSense){
                    c.target=Desired(i);c.nextSense=Time.fixedTime+.12f;
                    if(CivilianRouteReady(i,c)){
                        if(ChooseRoadTurn(c,false))c.target=Desired(i);
                        if(CanBypassAtTripStation(c))TryBypass(c);
                    }
                    else if(!c.signalHold&&!c.junctionYield&&Mathf.Abs(c.panicOffset)<.3f&&CanBypassAtTripStation(c))
                        TryBypass(c);
                }
                c.speed=ApproachTrafficSpeed(c.speed,c.target,Time.time<c.panicUntil);
            }
            if(!Watching||Time.unscaledTime-c.received<.22f){
                float step=c.speed*Time.fixedDeltaTime;
                if(!Watching&&!c.body.isKinematic&&(TrafficTrackingPoint(c)-c.body.position).sqrMagnitude>4)step=0;
                var route=routes[c.route];
                c.distance=route.Station(c.distance+step);
                if(!Watching&&c.distance>=route.Length-.025f&&!IsRidden(i)){
                    if(route.IsTrip&&TryParkArrivedTrip(i,c,route))continue;
                    if(route.IsPortal){BoundaryExits++;Retire(i);continue;}
                }
                if(!Watching)Travelled+=step;
            }
            UpdateLamps(c);
            var center=Position(c,0);var heading=Rotation(c);
            if(routes[c.route].IsTrip)heading=TripParkingHeading(c,routes[c.route],heading);
            if(!Watching&&(Time.time<c.panicUntil||c.panicOffset!=0))
                ApplyPanicSteering(i,c,ref center,ref heading);
            MoveTraffic(c,center,heading);
        }
    }
    public void Write(BinaryWriter w){
        w.Write(signalTime);w.Write((byte)Density);w.Write((byte)Count);
        for(int i=0;i<Count;i++){
            var c=cars[i];
            if(!c.Active){w.Write(byte.MaxValue);continue;}
            bool launch=c.InSuperImpact||Time.fixedTime<c.superImpactPoseUntil;
            var rotation=launch?c.body.rotation.eulerAngles:Vector3.zero;
            // Negative speed marks the two extra tilt angles. Ordinary records keep their existing layout.
            w.Write((byte)c.route);w.Write(c.distance);w.Write(launch?-1f-c.speed:c.speed);w.Write(c.revision);w.Write((byte)DriverOutfit(i));
            if(c.revision!=0){
                var parked=CurrentParked(c);
                if(launch){parked.position=c.body.position;parked.yaw=rotation.y;}
                parked.Write(w);
            }else{
                w.Write(c.wear.State);
                bool pose=launch||c.rejoining||c.gliding||c.responding||!c.body.isKinematic||c.panicOffset!=0||c.bypassSide!=0||c.wear.Condition<=0;
                // Keep the body pose authoritative through the route change and the next few snapshots.
                bool impact=c.impactRecovery||c.shoulderBypass||Time.fixedTime<c.impactPoseUntil;
                int poseKind=impact?ImpactPose:pose?1:0;
                var lamps=RoadEngineRunning(c)?c.lampState:VehicleLampState.Off;
                w.Write(PackTrafficLamps(poseKind,lamps));
                if(pose||impact){var p=c.body.position;w.Write(p.x);w.Write(p.y);w.Write(p.z);w.Write(launch?rotation.y:c.body.rotation.eulerAngles.y);}
            }
            if(launch){w.Write(PackImpactAngle(rotation.x));w.Write(PackImpactAngle(rotation.z));}
        }
        w.Write(ack);w.Write(granted);if(TrafficSeatCode.IsTheft(granted))grantedCar.Write(w);
    }
    const float ImpactAngleStep=360f/256f;
    static byte PackImpactAngle(float degrees)=>(byte)(Mathf.RoundToInt(degrees/ImpactAngleStep)&255);
    static bool ReadSuperImpactRotation(BinaryReader r,int end,Vehicle c,bool launch){
        if(!launch)return true;
        if(end-r.BaseStream.Position<2)return false;
        float pitch=r.ReadByte()*ImpactAngleStep,roll=r.ReadByte()*ImpactAngleStep;
        c.netSuperImpactRotation=Quaternion.Euler(pitch,c.netYaw,roll);
        return true;
    }
    static byte PackTrafficLamps(int pose,VehicleLampState lamps)=>(byte)(pose|((int)lamps<<2));
    static bool ReadTrafficLamps(byte value,out int pose,out VehicleLampState lamps){
        pose=value&3;lamps=(VehicleLampState)(value>>2);
        return pose<=ImpactPose;
    }
    public bool Read(BinaryReader r,int end){
        if(end-r.BaseStream.Position<6)return false;
        float clock=r.ReadSingle();if(!(clock>=0&&clock<100000000))return false;
        signalTime=clock;
        int level=r.ReadByte(),count=r.ReadByte();
        if(level>PopulationScale.TrafficMax||count>Slots||end-r.BaseStream.Position<count+4)return false;
        for(int i=0;i<count;i++){
            if(end-r.BaseStream.Position<1)return false;
            int route=r.ReadByte();
            if(route==byte.MaxValue){Enable(cars[i],false);continue;}
            if(end-r.BaseStream.Position<10)return false;
            float distance=r.ReadSingle(),speed=r.ReadSingle();
            bool launch=speed<0;
            if(launch)speed=-1f-speed;
            // Lot slots only ever hold parked cars, so they carry no route and work on maps without traffic circuits.
            if(i>=Capacity?!(distance==0&&speed==0):route>=routes.Length||!(distance>=0&&distance<=routes[route].Length&&speed>=0&&speed<30))return false;
            byte revision=r.ReadByte();int outfit=r.ReadByte();
            if(outfit>=session.Crowd.Outfits.Length||i>=Capacity&&revision==0)return false;
            EnsureVehicle(i);var c=cars[i];SetOccupant(c,outfit);
            if(revision!=0){
                if(!ParkedCar.Read(r,end,out var parked,session.Map))return false;
                if(c.revision!=revision||!c.parked.valid)Park(i,parked,revision);
                else{c.parked=parked;c.wear.SetState(parked.wear);}
                c.netPosition=parked.position;c.netYaw=parked.yaw;
                if(!ReadSuperImpactRotation(r,end,c,launch))return false;
                c.netSuperImpact=launch;c.followingSuperImpact|=launch;
                c.body.gameObject.SetActive(true);continue;
            }
            if(c.parked.valid){Unpark(i);c.revision=0;}
            if(end-r.BaseStream.Position<5)return false;
            uint wear=r.ReadUInt32();if(!VehicleWear.Valid(wear))return false;c.wear.SetState(wear,Received>0&&c.Active&&i<Count);
            if(!ReadTrafficLamps(r.ReadByte(),out int pose,out var lamps)||launch&&pose==0)return false;
            bool impact=pose==ImpactPose;
            var lastPose=c.netPosition;
            c.netPose=pose!=0;
            if(c.netPose){
                if(end-r.BaseStream.Position<16)return false;
                c.netPosition=new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());c.netYaw=r.ReadSingle();
                if(!(Mathf.Abs(c.netPosition.x)<session.Map.WorldX+100&&Mathf.Abs(c.netPosition.z)<session.Map.WorldZ+100&&Mathf.Abs(c.netPosition.y)<12000&&c.netYaw>=0&&c.netYaw<=360))return false;
            }
            if(!ReadSuperImpactRotation(r,end,c,launch))return false;
            bool fresh=!c.Active||i>=Count;
            bool following=impact||launch||c.followingSuperImpact;
            if(!impact&&c.followingImpact){
                if(!c.netPose)c.netPosition=RoutePoint(routes[route],distance);
                // A far-away ordinary pose can belong to a recycled slot.
                following=(c.netPosition-lastPose).sqrMagnitude<12*12;
            }
            bool newStation=route!=c.route||Mathf.Abs(distance-c.distance)>3;
            c.route=route;c.distance=fresh||newStation?distance:Mathf.Lerp(c.distance,distance,.68f);
            c.speed=speed;c.received=Time.unscaledTime;
            if(fresh||newStation&&!following){
                if(c.netPose)Place(c,c.netPosition,launch?c.netSuperImpactRotation:Quaternion.Euler(0,c.netYaw,0));else Enable(c,true);
            }
            if(following!=c.followingImpact)c.impactSupport=null;
            c.netImpact=impact;c.followingImpact=following;
            c.netSuperImpact=launch;c.followingSuperImpact|=launch;
            SetRoadLamps(c,RoadEngineRunning(c)?lamps:VehicleLampState.Off);
        }
        for(int i=count;i<Count;i++)Enable(cars[i],false);
        Count=count;Density=level;
        if(end-r.BaseStream.Position<4)return false;
        ushort answer=r.ReadUInt16(),result=r.ReadUInt16();ParkedCar collected=default;
        if(!TrafficSeatCode.Valid(result) || (TrafficSeatCode.IsTheft(result)&&!ParkedCar.Read(r,end,out collected,session.Map)))return false;
        session.Foot.Answer(answer,result,collected);Received++;return true;
    }
    void OnDestroy(){foreach(var c in cars)c?.parkedVisual?.Dispose();signals?.Dispose();if(paint)Destroy(paint);}
}
