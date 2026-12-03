using System;
using System.Collections.Generic;
using UnityEngine;

public sealed partial class StreetTraffic
{
    readonly Collider[] corridorContacts=new Collider[24];
    byte[] roadBits;
    bool loadedRoadBits;
    const float BypassLength=25;

    internal Vector2 EscapeMotion(int id){
        var c=cars[id];
        if(Time.time>=c.panicUntil||c.wantsOut)return Vector2.zero;
        float cruise=routes[c.route].CruiseSpeed(c.distance,id,c.freeSpeed);
        cruise*=Mathf.Lerp(.38f,1,c.wear.Condition/100);
        return new Vector2(c.panicOffset,c.speed-cruise);
    }
    internal void OfficerOutside(int slot,bool outside){if(slot>=0&&slot<Count)cars[slot].officerOutside=outside;}
    internal bool PatrolAvailable(int slot){
        return slot>=0&&slot<Count&&VehicleTransform(slot)&&!Parked(slot)&&ModelAt(slot)==8&&
            !cars[slot].wear.Burning&&cars[slot].wear.Condition>0&&!cars[slot].wantsOut;
    }
    internal int FindPatrol(Vector3 near,int exclude=-1){
        int best=-1;float distance=float.MaxValue;
        for(int i=0;i<Count;i++){
            if(i==exclude||!PatrolAvailable(i)||cars[i].responding||IsRidden(i))continue;
            float d=(cars[i].body.position-near).sqrMagnitude;
            if(d<distance){distance=d;best=i;}
        }
        return best;
    }
    // A routine cruiser this close answers the call; a farther one would take too long, so a unit
    // enters on a reachable lane just outside the scene instead.
    const float NearbyPatrol=150,EntryDistance=70;
    internal int DispatchPatrol(Vector3 near,int exclude=-1){
        int existing=FindPatrol(near,exclude);
        if(Watching||routes.Length==0)return existing;
        if(existing>=0&&(cars[existing].body.position-near).sqrMagnitude<NearbyPatrol*NearbyPatrol)return existing;
        int entered=EnterPatrol(near);
        return entered>=0?entered:existing;
    }
    int EnterPatrol(Vector3 near){
        // Reserve one real traffic slot for an emergency even with ambient traffic switched off.
        int slot=0;while(slot<Capacity&&(TrafficBody.Model(slot,session.Location.key)!=8||
            slot<Count&&VehicleTransform(slot)))slot++;
        if(slot==Capacity)return -1;
        EnsureSlots(slot+1);var car=cars[slot];float best=float.MaxValue;int route=-1;float distance=0;
        var eye=near+Vector3.up*1.6f;
        for(int i=0;i<routes.Length;i++){
            var r=routes[i];if(r.IsTrip)continue;car.route=i;
            for(int j=0;j<r.points.Length;j+=3){
                car.distance=j*r.step;var p=Position(car,0);float gap=Vector3.Distance(p,near);
                float cost=Mathf.Abs(gap-EntryDistance);if(gap<40||cost>=best)continue;
                // Enter out of the player's line of sight rather than appearing in view.
                if(!Physics.Linecast(eye,p+Vector3.up*1.2f,1,QueryTriggerInteraction.Ignore))cost+=60;
                if(cost>=best)continue;
                var q=Rotation(car);
                if(Physics.CheckBox(p+q*car.hull.center,car.hull.size*.53f,q,Physics.AllLayers,QueryTriggerInteraction.Ignore))continue;
                best=cost;route=i;distance=car.distance;
            }
        }
        if(route<0)return -1;
        Count=Mathf.Max(Count,slot+1);car.route=route;car.distance=distance;car.speed=car.target=0;
        car.wear.SetState(0);SetOccupant(car,session.Crowd.EjectedOutfit(slot,Position(car,0)));Enable(car,true);
        return slot;
    }
    internal bool RecoveringPatrol(int slot)=>slot>=0&&slot<Count&&(cars[slot].impactRecovery||cars[slot].body&&cars[slot].InSuperImpact);
    internal void GuidePatrol(int slot,Vector3 goal,float yaw,float speed,bool hasPath=false){
        if(!PatrolAvailable(slot))return;
        var c=cars[slot];
        if(!c.responding){c.responseBacking=false;c.nextSense=0;c.responseClearSpeed=0;}
        c.responding=true;c.rejoining=false;
        c.responseGoal=goal;c.responseHeading=Quaternion.Euler(0,yaw,0);
        c.responseSpeed=speed;c.responseHasPath=hasPath;
    }
    void DrivePatrol(int id,Vehicle c){
        var body=c.body;var at=body.position;
        var forward=Planar(body.rotation*Vector3.forward).normalized;
        if(Time.fixedTime>=c.nextSense){
            c.responseClearSpeed=ClearSpeedAhead(id,c,at,forward,false);
            c.nextSense=Time.fixedTime+.12f;
        }
        float travel=Planar(c.responseGoal-at).magnitude;
        bool back=c.responseSpeed<0;
        float target=Mathf.Abs(c.responseSpeed)*Mathf.Lerp(.38f,1,c.wear.Condition/100);
        if(c.wear.FlatMask!=0)target=Mathf.Min(target,2.2f);
        if(back){if(!RoomBehind(c))target=0;}
        else{
            float alignment=Vector3.Dot(forward,c.responseHeading*Vector3.forward);
            target=Mathf.Min(target*TurnSpeedFactor(alignment),c.responseClearSpeed);
        }
        if(c.responseBacking!=back){
            if(c.speed<.15f)c.responseBacking=back;
            else target=0;
        }
        c.target=target;c.speed=ApproachTrafficSpeed(c.speed,target,true);
        float dt=Time.fixedDeltaTime;
        var aim=target>0?c.responseHeading:body.rotation;
        // Limit curvature in distant kinematic simulation just as the local body limits angular velocity.
        float turnRate=Mathf.Min(1.7f,c.speed/3.2f);
        var nextHeading=Quaternion.RotateTowards(body.rotation,aim,turnRate*Mathf.Rad2Deg*dt);
        var roll=Planar(nextHeading*Vector3.forward).normalized*(c.responseBacking?-1f:1f);
        var step=at+roll*(c.speed*dt);
        if(target>0&&travel<c.speed*dt)step=at+roll*travel;
        if(body.isKinematic){
            step.y=ImpactFloor(step,out var deck)?deck.point.y-.025f:session.Map.ground.Height(step.x,step.z)-.025f;
        }
        MoveTraffic(c,step,body.isKinematic?nextHeading:aim,c.speed<.05f);
    }
    internal void ReleasePatrol(int slot){
        if(slot<0||slot>=Count||!cars[slot].responding)return;
        var c=cars[slot];c.responding=false;c.speed=c.target=0;
        float best=float.MaxValue;var pos=c.body.position;var forward=c.body.rotation*Vector3.forward;
        for(int i=0;i<routes.Length;i++){
            var r=routes[i];if(r.IsTrip)continue;
            for(int j=0;j<r.Segments;j++){
                var start=r.points[j];var step=r.points[(j+1)%r.points.Length]-start;
                float t=Mathf.Clamp01(Vector2.Dot(new Vector2(pos.x,pos.z)-start,step)/Mathf.Max(.001f,step.sqrMagnitude));
                var delta=start+step*t-new Vector2(pos.x,pos.z);
                float y=r.elevations!=null&&r.elevations.Length==r.points.Length?r.elevations[j]:pos.y;
                float cost=delta.sqrMagnitude+(y-pos.y)*(y-pos.y)+2*(1-Vector2.Dot(step.normalized,new Vector2(forward.x,forward.z)));
                if(cost<best){best=cost;c.route=i;c.distance=(j+t)*r.step;}
            }
        }
        c.rejoining=!c.impactRecovery;c.cleared=c.served=-1;c.nextSense=0;c.stoppedAt=c.blockedSince=-1;c.bypassSide=0;
    }
    internal void CareerYield(Vector3 patrol,float heading){
        Vector3 forward=Quaternion.Euler(0,heading,0)*Vector3.forward;
        for(int i=0;i<Count;i++){var car=cars[i];if(!car.Active||car.parked.valid)continue;
            var d=car.body.position-patrol;float ahead=Vector3.Dot(d,forward);
            if(ahead<=0||ahead>16||Mathf.Abs(Vector3.Dot(d,Vector3.Cross(Vector3.up,forward)))>3)continue;
            car.target=Mathf.Min(car.target,2);car.brakeUntil=Time.time+.8f;
        }
    }
    public void Contact(int id,float speed){
        if(id<0||id>=Count)return;
        var c=cars[id];
        if(c.InSuperImpact)return;
        bool recover=TrafficImpact(id,c);
        if(Watching&&recover)return; // The host owns the displaced body and the route handoff.
        float until=Time.fixedTime+Mathf.Clamp(speed*.095f,.32f,1.6f);
        c.recoverUntil=recover?Mathf.Max(c.recoverUntil,until):until;
        c.bypassSide=0;c.shoulderBypass=c.shoulderReturn=false;c.blocker=null;c.blockedSince=-1;
        if(recover)BeginImpactRecovery(c);
    }
    void LaunchTraffic(int id,Vector3 away,float loss,Vector3 contact){
        var c=cars[id];var body=c.body;
        if(!c.Active||c.InSuperImpact||Time.fixedTime<c.superImpactPoseUntil||IsRidden(id))return;
        c.superImpactStarted=Time.fixedTime;c.superImpactContactUntil=0;
        c.speed=c.parked.valid?0:Mathf.Min(c.speed,29.5f);
        c.recoverUntil=0;
        c.bypassSide=0;c.shoulderBypass=c.shoulderReturn=false;
        c.gliding=c.rejoining=false;
        body.isKinematic=false;body.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;
        body.useGravity=true;
        int strength=DriveCar.SuperImpactStrength(loss);
        var launch=DriveCar.SuperImpactVelocity(away,strength);
        if(strength>0){
            body.constraints=RigidbodyConstraints.None;
            body.angularVelocity=DriveCar.SuperImpactSpin(body,contact,launch);
        }
        body.linearVelocity=launch;
    }

    bool FollowSuperImpactPose(Vehicle c){
        var body=c.body;
        var goal=c.parked.valid||c.netPose?c.netPosition:Position(c,0);
        var rotation=c.netSuperImpact?c.netSuperImpactRotation:
            c.parked.valid||c.netPose?Quaternion.Euler(0,c.netYaw,0):Rotation(c);
        if(!c.netSuperImpact&&(goal-body.position).sqrMagnitude<.36f&&Quaternion.Angle(body.rotation,rotation)<3f){
            body.rotation=rotation;body.constraints=TrafficBodyConstraints;
            c.followingSuperImpact=false;return false;
        }
        if(!body.isKinematic){
            body.collisionDetectionMode=CollisionDetectionMode.ContinuousSpeculative;
            body.isKinematic=true;
        }
        body.constraints=RigidbodyConstraints.None;
        float dt=Time.fixedDeltaTime;
        body.MovePosition(Vector3.MoveTowards(body.position,goal,36f*dt));
        body.MoveRotation(Quaternion.RotateTowards(body.rotation,rotation,360f*dt));
        return true;
    }

    const float ImpactSearchRadius=15f,ImpactRetry=.55f,ImpactSpeed=3.6f,ImpactBrake=6f;
    const byte ImpactPose=2;
    const float GuestImpactBrake=14f;
    const float GuestImpactResponse=22f,GuestImpactCatchup=40f;
    static readonly float[] ImpactReverseAngles={60f,90f,120f,135f};
    readonly System.Collections.Generic.List<ImpactMerge> impactMerges=new();
    readonly System.Collections.Generic.HashSet<Vector3Int> checkedMerges=new();

    readonly struct ImpactMerge {
        public readonly int route;
        public readonly float station,cost;
        public ImpactMerge(int route,float station,float cost){this.route=route;this.station=station;this.cost=cost;}
    }
    sealed class ImpactPath {
        public int route;
        public float station,progress,length;
        public bool reversing;
        public Vector3 start,first,last,end;
        public Collider releaseWall;
        public Vector3 releaseNormal;
        public bool Separating=>releaseNormal!=Vector3.zero;
        public Vector3 At(float t){
            var a=Vector3.Lerp(start,first,t);var b=Vector3.Lerp(first,last,t);var c=Vector3.Lerp(last,end,t);
            return Vector3.Lerp(Vector3.Lerp(a,b,t),Vector3.Lerp(b,c,t),t);
        }
    }

    bool TrafficImpact(int id,Vehicle c)=>!c.parked.valid&&!c.officerOutside&&
        !c.wear.Burning&&c.wear.Condition>0&&!IsRidden(id);

    void BeginImpactRecovery(Vehicle c){
        c.impactRecovery=true;c.impactPath=null;c.nextImpactSearch=c.recoverUntil;
        c.impactSupport=null;
        c.rejoining=c.gliding=false;
        c.reverseUntil=c.yieldUntil=0;c.stuckSince=c.heldSince=-1;c.attempts=0;
        c.signalHold=false;c.ahead=-1;
        // MovePosition has no physical impulse to preserve if a car was already kinematic.
        if(c.body.isKinematic){
            c.body.isKinematic=false;c.body.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;
        }
    }

    void LandSuperImpact(int id,Vehicle c){
        if(c.body.constraints==RigidbodyConstraints.None){
            c.superImpactRighting=true;
            c.superImpactContactUntil=Time.fixedTime+.08f;
            return;
        }
        CompleteSuperImpactLanding(id,c);
    }

    bool RightSuperImpact(int id,Vehicle c){
        var body=c.body;
        var upright=Quaternion.Euler(0,body.rotation.eulerAngles.y,0);
        body.angularVelocity=Vector3.zero;
        float angle=Quaternion.Angle(body.rotation,upright);
        float step=240f*Time.fixedDeltaTime;
        if(angle>step||Time.fixedTime>c.superImpactContactUntil){
            body.MoveRotation(Quaternion.RotateTowards(body.rotation,upright,step));
            return true;
        }
        body.rotation=upright;
        body.constraints=TrafficBodyConstraints;
        c.superImpactRighting=false;
        CompleteSuperImpactLanding(id,c);
        return false;
    }

    void CompleteSuperImpactLanding(int id,Vehicle c){
        c.body.useGravity=false;
        c.superImpactPoseUntil=Time.fixedTime+.36f;
        if(c.parked.valid){
            c.parked.position=c.body.position;c.parked.yaw=c.body.rotation.eulerAngles.y;
        }else if(TrafficImpact(id,c)){
            c.recoverUntil=Time.fixedTime;BeginImpactRecovery(c);
        }
    }

    internal void RecordImpactSupport(int id,Collision hit){
        if(id<0||id>=Count)return;
        var c=cars[id];
        if(c.body.useGravity){
            if(Time.fixedTime<c.superImpactStarted+.24f||c.body.linearVelocity.y>.7f)return;
            for(int i=0;i<hit.contactCount;i++){
                var contact=hit.GetContact(i);
                if(contact.thisCollider!=c.hull||contact.normal.y<.6f||contact.separation>.01f)continue;
                LandSuperImpact(id,c);
                break;
            }
        }
        if(hit.rigidbody||!c.impactRecovery&&!c.followingImpact)return;
        var surface=hit.collider;
        if(!surface||surface.isTrigger)return;

        float now=Time.fixedTime;
        bool stillSupported=c.impactSupport==surface&&now<c.impactSupportUntil;
        if(!stillSupported&&Mathf.Abs(hit.impulse.y)<.01f)return;
        float bottom=c.hull.bounds.min.y;
        for(int i=0;i<hit.contactCount;i++){
            var contact=hit.GetContact(i);
            if(contact.thisCollider!=c.hull||contact.normal.y<.85f||contact.separation>.005f||
                Mathf.Abs(contact.point.y-bottom)>.05f)continue;
            c.impactSupport=surface;c.impactSupportUntil=now+.08f;c.impactSupportY=contact.point.y;
            return;
        }
    }

    static Vector3 Planar(Vector3 v)=>new Vector3(v.x,0,v.z);
    static float ImpactGroundSpeed(Vehicle c)=>Planar(c.body.linearVelocity).magnitude;
    static bool ImpactFloor(Vector3 at,out RaycastHit floor)=>
        Physics.Raycast(at+Vector3.up*.65f,Vector3.down,out floor,1.5f,1,QueryTriggerInteraction.Ignore)&&floor.normal.y>.7f;

    static float SegmentFraction(Vector2 at,Vector2 a,Vector2 b){
        var d=b-a;return Mathf.Clamp01(Vector2.Dot(at-a,d)/Mathf.Max(.001f,d.sqrMagnitude));
    }
    ImpactPath FindForwardImpactPath(Vehicle c,Vector3 start,Vector3 forward){
        var at=GroundPoint(start);
        impactMerges.Clear();checkedMerges.Clear();
        for(int i=0;i<routes.Length;i++){
            var lane=routes[i];if(lane.IsTrip&&i!=c.route)continue;
            for(int j=0;j<lane.Segments;j++){
                var a=lane.points[j];var b=lane.points[(j+1)%lane.points.Length];
                if(Mathf.Abs(a.x-at.x)>ImpactSearchRadius+Mathf.Abs(b.x-a.x)||
                   Mathf.Abs(a.y-at.y)>ImpactSearchRadius+Mathf.Abs(b.y-a.y))continue;
                float t=SegmentFraction(at,a,b);
                float gap=(Vector2.Lerp(a,b,t)-at).sqrMagnitude;
                if(gap>ImpactSearchRadius*ImpactSearchRadius)continue;
                float alignment=Vector2.Dot((b-a).normalized,GroundPoint(forward));
                if(alignment<.22f)continue;
                float station=(j+t)*lane.step;
                float lead=Mathf.Clamp(7+Mathf.Sqrt(gap)*.85f,7,16);
                float cost=gap+9*(1-alignment)+(i==c.route?0:1);
                if(gap<.18f&&alignment>.98f)impactMerges.Add(new ImpactMerge(i,station,cost-10));
                if(!lane.open||station+lead+3<lane.Length)impactMerges.Add(new ImpactMerge(i,lane.Station(station+lead),cost));
            }
        }
        impactMerges.Sort((a,b)=>a.cost.CompareTo(b.cost));
        foreach(var merge in impactMerges){
            var lane=routes[merge.route];var end=RoutePoint(lane,merge.station);
            var tangent=Planar(RoutePoint(lane,merge.station+1)-RoutePoint(lane,merge.station-1)).normalized;
            if(Vector3.Dot(tangent,forward)<.22f||Mathf.Abs(end.y-start.y)>1.35f||
               lane.open&&merge.station>lane.Length-3)continue;
            if(!RoadSurface(end,out var road)||Mathf.Abs(road.point.y-.025f-end.y)>.48f)continue;
            end.y=road.point.y-.025f;
            Vector3 delta=Planar(end-start);
            if(delta.sqrMagnitude<.18f&&Vector3.Dot(forward,tangent)>.98f)
                return new ImpactPath{route=merge.route,station=merge.station};
            float span=delta.magnitude;
            if(span<3.5f||span>22||Vector3.Dot(delta,forward)<2.5f)continue;
            var key=new Vector3Int(Mathf.RoundToInt(end.x),Mathf.RoundToInt(end.z),
                Mathf.RoundToInt(Mathf.Atan2(tangent.x,tangent.z)*4/Mathf.PI));
            if(!checkedMerges.Add(key))continue;
            float handle=span*.4f;
            var path=new ImpactPath{route=merge.route,station=merge.station,start=start,end=end,length=span,
                first=start+forward*handle,last=end-tangent*handle};
            if(ImpactPathClear(c,path,forward))return path;
        }
        return null;
    }
    ImpactPath FindReverseImpactPath(Vehicle c,Vector3 start,Vector3 forward){
        var oldLane=Planar(Rotation(c)*Vector3.forward).normalized;
        // A car facing along its lane can wait for the obstruction to clear.
        if(Vector3.Dot(forward,oldLane)>.55f)return null;
        float side=Mathf.Sign(Vector3.SignedAngle(forward,oldLane,Vector3.up));
        const float radius=4.4f;
        var back=-forward;
        for(int turn=0;turn<ImpactReverseAngles.Length*2;turn++){
            float angle=ImpactReverseAngles[turn/2];
            var exit=Quaternion.Euler(0,angle*(turn%2==0?side:-side),0)*back;
            float radians=angle*Mathf.Deg2Rad;
            float chord=2*radius*Mathf.Sin(radians*.5f);
            var end=start+(back+exit).normalized*chord;
            if(!ImpactFloor(end,out var floor)||Mathf.Abs(floor.point.y-.025f-start.y)>.58f)continue;
            end.y=floor.point.y-.025f;
            float handle=4f/3f*radius*Mathf.Tan(radians*.25f);
            var path=new ImpactPath{reversing=true,start=start,end=end,length=radius*radians,
                first=start+back*handle,last=end-exit*handle};
            // Do not back into a dead end. The exit must support the usual forward lane checks.
            if(ImpactPathClear(c,path,back)&&FindForwardImpactPath(c,end,-exit)!=null)return path;
        }
        return null;
    }
    bool ImpactPathClear(Vehicle c,ImpactPath path,Vector3 forward){
        int steps=Mathf.CeilToInt(path.length/.8f);
        Vector3 previous=path.start;
        for(int i=1;i<=steps;i++){
            var point=path.At((float)i/steps);
            if(!ImpactFloor(point,out var floor)||Mathf.Abs(floor.point.y-.025f-point.y)>.58f)return false;
            point.y=floor.point.y-.025f;
            var travel=point-previous;var direction=Planar(travel).normalized;
            if(Vector3.Angle(forward,direction)>4+Planar(travel).magnitude*16||
               !ImpactClear(c,previous,travel,Quaternion.LookRotation(path.reversing?-direction:direction)))return false;
            forward=direction;previous=point;
        }
        return true;
    }
    bool ImpactClear(Vehicle c,Vector3 at,Vector3 travel,Quaternion heading,Collider separatingFrom=null){
        var half=c.hull.size*.5f;
        half.x+=.06f;half.y=Mathf.Max(.2f,half.y-.14f);
        var center=heading*(c.hull.center+Vector3.up*.14f);
        float length=travel.magnitude;
        if(length>.001f){
            int count=Physics.BoxCastNonAlloc(at+center,half,travel/length,hits,heading,length,
                Physics.AllLayers,QueryTriggerInteraction.Collide);
            if(count==hits.Length)return false;
            for(int i=0;i<count;i++){
                var hit=hits[i];
                if(hit.collider==separatingFrom&&hit.distance<=.001f)continue;
                if(hit.rigidbody!=c.body&&hit.normal.y<.68f&&TrafficContact(hit.collider))return false;
            }
        }
        int overlaps=Physics.OverlapBoxNonAlloc(at+travel+center,half,corridorContacts,heading,
            Physics.AllLayers,QueryTriggerInteraction.Collide);
        if(overlaps==corridorContacts.Length)return false;
        for(int i=0;i<overlaps;i++)
            if(corridorContacts[i]!=separatingFrom&&corridorContacts[i].attachedRigidbody!=c.body&&
                TrafficContact(corridorContacts[i]))return false;
        return true;
    }
    static bool ImpactPenetration(Vehicle c,Vector3 at,Quaternion heading,Collider wall,out Vector3 normal,out float depth)=>
        Physics.ComputePenetration(c.hull,at,heading,wall,wall.transform.position,wall.transform.rotation,out normal,out depth);

    // Confirm each short sweep takes the hull out of its existing contact. Positive-distance hits
    // and new contacts still block, including another face of the same mesh.
    bool ImpactReleaseStep(Vehicle c,Vector3 at,Vector3 travel,Quaternion heading,Collider wall,Vector3 outward,out Vector3 end){
        end=at+travel;
        if(!wall||Vector3.Dot(travel.normalized,outward)<.55f||!ImpactFloor(end,out var floor)||
            Mathf.Abs(floor.point.y-.025f-at.y)>.22f)return false;
        end.y=floor.point.y-.025f;
        bool penetrating=ImpactPenetration(c,at,heading,wall,out var fromNormal,out var fromDepth);
        if(penetrating&&Vector3.Dot(fromNormal,outward)<.96f)return false;
        if(ImpactPenetration(c,end,heading,wall,out var endNormal,out var endDepth)&&
            (!penetrating||endDepth>=fromDepth||Vector3.Dot(endNormal,outward)<.96f))return false;
        return ImpactClear(c,at,end-at,heading,wall);
    }
    ImpactPath FindImpactRelease(Vehicle c,Vector3 start,Vector3 forward){
        var heading=c.body.rotation;
        int count=Physics.OverlapBoxNonAlloc(start+heading*c.hull.center,c.hull.size*.5f,corridorContacts,
            heading,Physics.AllLayers,QueryTriggerInteraction.Collide);
        if(count==corridorContacts.Length)return null;
        Collider wall=null;
        for(int i=0;i<count;i++){
            var part=corridorContacts[i];
            if(part.attachedRigidbody==c.body||!TrafficContact(part))continue;
            if(wall||part is not MeshCollider||part.isTrigger||part.attachedRigidbody)return null;
            wall=part;
        }
        if(!wall||!ImpactPenetration(c,start,heading,wall,out var outward,out _))return null;
        bool reversing=Vector3.Dot(forward,outward)<0;
        var direction=reversing?-forward:forward;
        const float step=.15f;
        var at=start;
        for(int i=1;i<=16;i++){
            if(!ImpactReleaseStep(c,at,direction*step,heading,wall,outward,out var end)||Mathf.Abs(end.y-start.y)>.58f)return null;
            at=end;
            // Leave a little room at the end and prove a usable lane approach from the clear pose.
            if(i<2||!ImpactClear(c,at,Vector3.zero,heading))continue;
            if(FindForwardImpactPath(c,at,forward)!=null||FindReverseImpactPath(c,at,forward)!=null)
                return new ImpactPath{reversing=reversing,start=start,end=at,releaseWall=wall,releaseNormal=outward};
        }
        return null;
    }
    void CompleteImpact(Vehicle c,int route,float station){
        c.route=route;c.distance=station;
        c.cleared=c.served=-1;c.stoppedAt=c.stuckSince=-1;c.nextSense=0;
        c.impactRecovery=false;c.impactPath=null;
        c.impactPoseUntil=Time.fixedTime+.5f;
    }
    bool PatrolRoadClear(Vehicle c,Vector3 at){
        // Only hand steering back on physically supported pavement. Check the first two metres of
        // the pursuit turn with the same minimum radius as DrivePatrol and sweep the full hull.
        var heading=c.body.rotation;
        if(!CorridorClear(c,at,heading,checkRoadCells:false))return false;
        if(!c.responseHasPath)return c.responseSpeed==0; // A stopped officer has no commanded path.
        for(int i=0;i<4;i++){
            heading=Quaternion.RotateTowards(heading,c.responseHeading,.5f/3.2f*Mathf.Rad2Deg);
            var next=at+Planar(heading*Vector3.forward).normalized*.5f;
            if(!RoadSurface(next,out var floor))return false;
            next.y=floor.point.y-.025f;
            if(Mathf.Abs(next.y-at.y)>.4f||!ImpactClear(c,at,next-at,heading)||
                !CorridorClear(c,next,heading,checkRoadCells:false))return false;
            at=next;
        }
        return true;
    }
    bool RecoverImpact(int id,Vehicle c){
        float speed=ImpactGroundSpeed(c);
        // The replicated route speed has a 30 m/s ceiling. The body keeps its real velocity.
        c.speed=Mathf.Min(speed,29.5f);
        if(Time.fixedTime<c.recoverUntil)return true;
        var body=c.body;var at=body.position;
        var forward=Planar(body.rotation*Vector3.forward).normalized;
        var wanted=Vector3.zero;float steer=0;
        if(!c.wantsOut&&!ShouldWaitAtDoor(id)&&ImpactFloor(at,out _)){
            if(c.impactPath==null&&Time.fixedTime>=c.nextImpactSearch){
                c.nextImpactSearch=Time.fixedTime+ImpactRetry;
                if(c.responding&&speed<.45f&&PatrolRoadClear(c,at)){
                    // Subsequent movement follows the actual career graph from this body pose.
                    CompleteImpact(c,c.route,c.distance);return false;
                }
                var approach=FindForwardImpactPath(c,at,forward);
                if(approach!=null&&approach.length==0){CompleteImpact(c,approach.route,approach.station);return false;}
                c.impactPath=approach;
                if(approach==null&&speed<.4f)c.impactPath=FindReverseImpactPath(c,at,forward)??FindImpactRelease(c,at,forward);
            }
            var path=c.impactPath;
            if(path!=null&&path.Separating){
                var direction=path.reversing?-forward:forward;
                float room=Vector3.Dot(path.end-at,direction);
                var step=direction*Mathf.Min(room,.15f);
                if(room>.08f&&Vector3.Dot(direction,Planar(path.end-path.start).normalized)>.97f&&
                    ImpactReleaseStep(c,at,step,body.rotation,path.releaseWall,path.releaseNormal,out _)){
                    wanted=direction*.85f;
                }else{c.impactPath=null;c.nextImpactSearch=Time.fixedTime+ImpactRetry;}
            }else if(path!=null){
                var offset=at-path.end;
                var tangent=Planar(path.end-path.last).normalized;
                var facing=path.reversing?-forward:forward;
                bool arrived=offset.sqrMagnitude<.65f*.65f&&Vector3.Dot(facing,tangent)>.978f;
                if(arrived){
                    if(path.reversing){c.impactPath=null;c.nextImpactSearch=Time.fixedTime;}
                    else{
                        var lane=routes[path.route];float station=lane.Station(path.station+Vector3.Dot(offset,tangent));
                        if((RoutePoint(lane,station)-at).sqrMagnitude<.48f*.48f){CompleteImpact(c,path.route,station);return false;}
                    }
                }
                // Follow a look-ahead point on the checked curve. The body rolls along its own axis.
                float remaining=Planar(path.At(path.progress)-at).sqrMagnitude;
                for(float t=path.progress+.05f;t<=1.001f;t+=.05f){
                    float gap=Planar(path.At(t)-at).sqrMagnitude;
                    if(gap>remaining)break;
                    remaining=gap;path.progress=t;
                }
                float aim=Mathf.Min(1,path.progress+Mathf.Max(1.8f,speed*.55f)/path.length);
                var direction=Planar(path.At(aim)-at);
                float angle=Vector3.SignedAngle(facing,direction,Vector3.up);
                float reach=Mathf.Max(.6f,speed*speed/(2*ImpactBrake)+.42f);
                bool clear=Mathf.Abs(angle)<65&&remaining<2.5f*2.5f&&
                    ImpactClear(c,at,facing*reach,body.rotation);
                if(clear&&c.impactPath!=null){
                    steer=Mathf.Clamp(angle*Mathf.Deg2Rad*2.5f,-.95f,.95f);
                    wanted=facing*(path.reversing?1.9f:ImpactSpeed);
                }else if(c.impactPath!=null){c.impactPath=null;c.nextImpactSearch=Time.fixedTime+ImpactRetry;}
            }
        }
        if(wanted==Vector3.zero&&speed<.3f){if(c.stuckSince<0)c.stuckSince=Time.fixedTime;}
        else c.stuckSince=-1;
        var velocity=body.linearVelocity;float dt=Time.fixedDeltaTime;
        var next=Vector3.MoveTowards(Planar(velocity),wanted,(wanted==Vector3.zero?ImpactBrake:3.8f)*dt);
        body.linearVelocity=new Vector3(next.x,ImpactVertical(c,at,velocity.y,dt),next.z);
        body.angularVelocity=new Vector3(0,Mathf.MoveTowards(body.angularVelocity.y,steer,3.5f*dt),0);
        return true;
    }
    static float ImpactVertical(Vehicle c,Vector3 at,float vertical,float dt){
        if(!ImpactFloor(at,out var floor))return vertical+Physics.gravity.y*dt;
        float target=Mathf.Clamp((floor.point.y-.025f-at.y)*9,-5,5);
        // The hull can rest on a curb above the floor sampled beneath its center.
        if(target<0&&c.impactSupport&&Time.fixedTime<c.impactSupportUntil&&c.impactSupportY>floor.point.y+.08f)
            return Mathf.Max(target,vertical);
        return target;
    }

    bool FollowImpactPose(Vehicle c){
        var body=c.body;var at=body.position;
        var goal=c.netPose?c.netPosition:Position(c,0);
        var heading=c.netPose?Quaternion.Euler(0,c.netYaw,0):Rotation(c);
        var gap=goal-at;
        if(!c.netImpact&&gap.sqrMagnitude<.75f*.75f&&Quaternion.Angle(body.rotation,heading)<16){
            c.followingImpact=false;c.impactSupport=null;return false;
        }
        var velocity=body.linearVelocity;float dt=Time.fixedDeltaTime;
        var delta=Planar(gap);var horizontal=Planar(velocity);
        float distance=delta.magnitude;
        // Brake early enough to reach the last decoded position without coasting past it.
        float arrivalSpeed=Mathf.Sqrt(2*GuestImpactResponse*distance);
        var desired=Vector3.ClampMagnitude(delta*8,Mathf.Min(17,arrivalSpeed));
        float rate=GuestImpactResponse;
        if(desired.sqrMagnitude>horizontal.sqrMagnitude&&Vector3.Dot(horizontal,delta)>=0)
            rate=Mathf.Lerp(GuestImpactResponse,GuestImpactCatchup,Mathf.InverseLerp(2,6,distance));
        var next=Vector3.MoveTowards(horizontal,desired,rate*dt);
        // Check stopping room for the faster of the current and proposed steps.
        float speedSquared=Mathf.Max(horizontal.sqrMagnitude,next.sqrMagnitude);
        float reach=Mathf.Max(.6f,speedSquared/(2*GuestImpactBrake)+.42f);
        if(!ImpactClear(c,at,Vector3.ClampMagnitude(delta,reach),body.rotation))
            next=Vector3.MoveTowards(horizontal,Vector3.zero,GuestImpactBrake*dt);
        body.linearVelocity=new Vector3(next.x,ImpactVertical(c,at,velocity.y,dt),next.z);
        float yaw=Mathf.DeltaAngle(body.rotation.eulerAngles.y,heading.eulerAngles.y)*Mathf.Deg2Rad;
        body.angularVelocity=new Vector3(0,Mathf.MoveTowards(body.angularVelocity.y,Mathf.Clamp(yaw*8,-3,3),9*dt),0);
        return true;
    }

    void UpdateBodyMode(Vehicle c){
        if(c.impactRecovery||c.followingImpact){
            if(c.body.isKinematic){
                c.body.isKinematic=false;c.body.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;
            }
            return;
        }
        if(c.gliding)return;
        var p=c.body.position;
        float range=c.body.isKinematic?38:48;
        bool near=(session.Car.Body.position-p).sqrMagnitude<range*range;
        var peer=session.Link.Peer;
        near|=peer&&(peer.transform.position-p).sqrMagnitude<range*range;
        if(!near&&!c.body.isKinematic){
            if(Time.fixedTime<c.recoverUntil)return;
            if(!c.parked.valid&&c.wear.Condition>0&&c.bypassSide==0&&(TrafficTrackingPoint(c)-p).sqrMagnitude>1)return;
            c.body.isKinematic=true;c.body.collisionDetectionMode=CollisionDetectionMode.Discrete;
        }else if(near&&c.body.isKinematic){
            c.body.isKinematic=false;c.body.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;
            bool backing=c.responding?c.responseBacking:Watching&&c.netPose&&(c.lampState&VehicleLampState.Reverse)!=0;
            c.body.linearVelocity=c.body.rotation*Vector3.forward*(backing?-c.speed:c.speed);
        }
    }
    void MoveTraffic(Vehicle c,Vector3 target,Quaternion heading,bool stopped=false){
        var body=c.body;
        bool snapshot=Watching&&c.netPose&&!c.parked.valid;
        if(snapshot){target=c.netPosition;heading=Quaternion.Euler(0,c.netYaw,0);}
        if(body.isKinematic){
            body.MovePosition(target);body.MoveRotation(heading);return;
        }
        float dt=Time.fixedDeltaTime;
        var at=body.position;
        var velocity=body.linearVelocity;
        float height=session.Map.ground.Height(at.x,at.z)+Lift(c);
        if(c.shoulderBypass&&ShoulderSupport(at,out var shoulder,out _))height=shoulder;
        else if(c.bypassSide!=0&&RoadSurface(at,out var surface))height=surface.point.y-.025f;
        else if(!c.parked.valid&&c.wear.Condition>0&&
            (c.responding||routes[c.route].elevations?.Length==routes[c.route].points.Length)&&ImpactFloor(at,out var deck))
            height=deck.point.y-.025f;
        velocity.y=Mathf.Clamp((height-at.y)*9,-5,5);
        body.linearVelocity=velocity;
        if(Time.fixedTime<c.recoverUntil)return;
        var delta=Vector3.ProjectOnPlane(target-at,Vector3.up);
        Vector3 desired=Vector3.ClampMagnitude(delta*(snapshot?7:2),snapshot?18:6);
        if(!snapshot&&!stopped&&delta.sqrMagnitude<=4){
            var rolling=c.responding?body.rotation*Vector3.forward*(c.responseBacking?-1f:1f):heading*Vector3.forward;
            desired+=rolling*c.speed;
        }
        Vector3 horizontal=Vector3.ProjectOnPlane(velocity,Vector3.up);
        Vector3 next=Vector3.MoveTowards(horizontal,desired,(stopped?2.6f:6.8f)*dt);
        body.linearVelocity=new Vector3(next.x,velocity.y,next.z);
        float yaw=Mathf.DeltaAngle(body.rotation.eulerAngles.y,heading.eulerAngles.y)*Mathf.Deg2Rad;
        float spin=Mathf.MoveTowards(body.angularVelocity.y,Mathf.Clamp(yaw*4,-1.7f,1.7f),dt*2.6f);
        body.angularVelocity=new Vector3(0,spin,0);
    }
    // Visible recoveries (backing up to retry a turn) and hidden respawns of stranded cars.
    public int Recoveries {get;private set;}
    public int Respawns {get;private set;}
    const float StuckBeforeReverse=2.5f,ReverseTime=1.3f,ReverseSpeed=1.8f,GlideSpeed=2.2f;const int ReverseAttempts=3;
    bool Stranded(Vehicle c){
        float now=Time.time;
        if(c.shoulderBypass&&c.shoulderReturn&&c.shoulderWait>=0&&Time.fixedTime-c.shoulderWait>30)return true;
        return c.blockedSince>=0&&now-c.blockedSince>24||c.stuckSince>=0&&now-c.stuckSince>20||c.heldSince>=0&&now-c.heldSince>90;
    }
    // A car simulated as a physical body can catch a curb, a pole or another car in a tight turn.
    // When it wants to move but cannot, it backs up briefly and then steers back onto its lane.
    // If backing up fails repeatedly (wedged against a curb or another car), it glides back to the
    // lane as a kinematic body, which pushes past what holds it instead of being stopped by it.
    bool Recovering(Vehicle c){
        if(c.parked.valid||c.responding||c.wantsOut||c.wear.Burning||c.wear.Condition<=0||c.bypassSide!=0||c.yieldUntil>Time.time){
            c.stuckSince=c.heldSince=-1;c.reverseUntil=0;c.gliding=false;return false;
        }
        if(c.gliding)return Glide(c);
        var p=c.body.position;
        float moving=c.body.isKinematic?c.speed:new Vector2(c.body.linearVelocity.x,c.body.linearVelocity.z).magnitude;
        bool wants=(c.rejoining||c.target>1)&&Time.fixedTime>=c.recoverUntil;
        bool stuck=!c.body.isKinematic&&wants&&(moving<.3f||!c.rejoining&&(TrafficTrackingPoint(c)-p).sqrMagnitude>2.2f*2.2f);
        if(stuck){if(c.stuckSince<0)c.stuckSince=Time.time;}
        else if(moving>.8f&&Time.time>=c.reverseUntil){c.stuckSince=-1;c.attempts=0;}
        if(!wants&&moving<.3f&&!c.signalHold){if(c.heldSince<0)c.heldSince=Time.time;}else c.heldSince=-1;
        if(Time.time<c.reverseUntil){
            if(c.body.isKinematic||!RoomBehind(c)){c.reverseUntil=0;c.rejoining=true;return false;}
            c.speed=c.target=0;
            MoveTraffic(c,p-c.body.rotation*Vector3.forward*(ReverseSpeed*.5f),Rotation(c),true);
            if(Time.time+Time.fixedDeltaTime>=c.reverseUntil){c.reverseUntil=0;c.rejoining=true;c.nextSense=0;}
            return true;
        }
        if(c.stuckSince<0||c.body.isKinematic||Time.time-c.stuckSince<StuckBeforeReverse+c.attempts*1.5f)return false;
        if(c.attempts<ReverseAttempts&&RoomBehind(c)){c.attempts++;Recoveries++;c.reverseUntil=Time.time+ReverseTime;return true;}
        // Nothing more to try on the lane itself; the hidden respawn takes over out of sight.
        if((Position(c,0)-p).sqrMagnitude<.6f*.6f)return false;
        Recoveries++;c.gliding=true;c.body.isKinematic=true;c.body.collisionDetectionMode=CollisionDetectionMode.Discrete;
        return Glide(c);
    }
    bool Glide(Vehicle c){
        var lane=Position(c,0);var at=c.body.position;
        c.speed=c.target=0;
        if((lane-at).sqrMagnitude<.09f){
            c.gliding=c.rejoining=false;c.stuckSince=-1;c.attempts=0;c.nextSense=0;
            MoveTraffic(c,lane,Rotation(c));return false;
        }
        MoveTraffic(c,Vector3.MoveTowards(at,lane,GlideSpeed*Time.fixedDeltaTime),Quaternion.RotateTowards(c.body.rotation,Rotation(c),90*Time.fixedDeltaTime));
        return true;
    }
    // Clear space for the body behind the car, above curb height.
    bool RoomBehind(Vehicle c){
        var q=c.body.rotation;var size=c.hull.size;
        var half=new Vector3(size.x*.5f,Mathf.Max(.2f,size.y*.5f-.15f),size.z*.5f);
        var centre=c.body.position+q*(c.hull.center+new Vector3(0,.15f,-1.1f));
        int count=Physics.OverlapBoxNonAlloc(centre,half,corridorContacts,q,Physics.AllLayers,QueryTriggerInteraction.Ignore);
        if(count==corridorContacts.Length)return false;
        for(int i=0;i<count;i++)if(corridorContacts[i].attachedRigidbody!=c.body)return false;
        return true;
    }
    void ParkedMotion(Vehicle c){
        if(Watching){MoveTraffic(c,c.parked.position,ParkedRotation(c.wear.Slot,c.parked),true);return;}
        MoveTraffic(c,c.body.position,c.body.rotation,true);
        c.parked.position=c.body.position;c.parked.yaw=c.body.rotation.eulerAngles.y;
    }
    static bool TrafficContact(Collider obstacle)=>!obstacle.isTrigger||obstacle.gameObject.layer==10||
        obstacle.gameObject.layer==12||CityAircraft.TrafficEnvelope(obstacle);
    bool IsBypassObstacle(Collider obstacle){
        var layer=obstacle.gameObject.layer;
        if(layer==10||layer==12)return false;
        var body=obstacle.attachedRigidbody;
        if(!body)return !obstacle.isTrigger;
        if(body.TryGetComponent<VehicleWear>(out var wear)&&wear.Traffic==this){
            var other=cars[wear.Slot];
            return other.parked.valid||wear.Condition<=0||other.speed<.5f&&ShouldWaitAtDoor(wear.Slot);
        }
        if(body==session.Car.Body)return session.Car.Away||session.Car.Condition<=0;
        if(session.Link.Peer&&body.transform==session.Link.Peer.transform)return session.Link.Friend.mode!=DriverMode.Driving&&session.Link.Peer.Velocity.sqrMagnitude<.16f;
        return body.isKinematic||body.linearVelocity.sqrMagnitude<.04f;
    }
    bool RoadSurface(Vector3 point,out RaycastHit ground){
        return Physics.Raycast(point+Vector3.up*.65f,Vector3.down,out ground,1.4f,1,QueryTriggerInteraction.Ignore)&&
            ground.normal.y>.85f&&ground.collider.name.StartsWith("Road bed",StringComparison.Ordinal);
    }
    bool OnCarriageway(Vector3 p){
        var map=session.Map;
        if(!loadedRoadBits){
            loadedRoadBits=true;
            if(map.roadCols>0&&map.roadRows>0&&map.roadCols<=1536&&map.roadRows<=1536&&
               map.roadCells?.Length==4*(((map.roadCols*map.roadRows+7)/8+2)/3)){
                try{roadBits=Convert.FromBase64String(map.roadCells);}catch(FormatException){roadBits=null;}
            }
        }
        if(roadBits!=null){
            int x=Mathf.FloorToInt((p.x+map.halfX)*map.roadCols/(2*map.halfX));
            int z=Mathf.FloorToInt((p.z+map.halfZ)*map.roadRows/(2*map.halfZ));
            if(x<0||z<0||x>=map.roadCols||z>=map.roadRows)return false;
            int cell=z*map.roadCols+x;return (roadBits[cell>>3]&(1<<(cell&7)))!=0;
        }
        return Physics.Raycast(p+Vector3.up*.6f,Vector3.down,out var h,1.3f,1,QueryTriggerInteraction.Ignore)&&h.collider.name.StartsWith("Road bed");
    }
    Vector3 BypassPoint(Vehicle c,float travel,float side){
        float along=c.forwardPass?travel:travel<4?-travel:travel-8;
        float lateral=Mathf.SmoothStep(0,side,Mathf.InverseLerp(c.forwardPass?0:4,c.forwardPass?8:12,travel))*
            (1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(c.bypassLength-7,c.bypassLength,travel)));
        var route=routes[c.route];float distance=c.bypassStart+along;
        var p=route.At(distance);var v=(route.At(distance+1)-route.At(distance-1)).normalized;
        p+=new Vector2(v.y,-v.x)*lateral;
        var goal=Position(c,distance-c.distance);goal.x=p.x;goal.z=p.y;
        return goal;
    }
    Quaternion BypassHeading(Vehicle c,float travel,float side){
        if(!c.forwardPass&&travel<=4)return Rotation(c);
        Vector3 d=BypassPoint(c,travel+.12f,side)-BypassPoint(c,travel,side);
        return d.sqrMagnitude>.0001f?Quaternion.LookRotation(d):c.body.rotation;
    }
    bool BypassClear(Vehicle c,float travel,float side){
        Vector3 p=BypassPoint(c,travel,side);
        Quaternion q=BypassHeading(c,travel,side);
        return CorridorClear(c,p,q,true);
    }
    bool CorridorClear(Vehicle c,Vector3 p,Quaternion q,bool passing=false,bool wholeOneWay=false,bool checkRoadCells=true){
        Vector3 half=c.hull.size*.5f+new Vector3(.15f,0,.32f);
        for(int z=-1;z<=1;z++){
            for(int x=-1;x<=1;x+=2){
                var wheel=p+q*new Vector3(x*half.x,0,z*half.z);
                if(checkRoadCells&&!OnCarriageway(wheel)||!RoadSurface(wheel,out _))return false;
                if(passing&&!InTravelLane(c,wheel,wholeOneWay))return false;
            }
        }
        int count=Physics.OverlapBoxNonAlloc(p+q*c.hull.center,half,corridorContacts,q,Physics.AllLayers,QueryTriggerInteraction.Collide);
        if(count==corridorContacts.Length)return false;
        for(int i=0;i<count;i++){
            var col=corridorContacts[i];
            if(col.attachedRigidbody==c.body)continue;
            if(TrafficContact(col))return false;
        }
        return true;
    }
    // The road export supplies centerlines, widths and driving side. Stay on the
    // driver's half, even on streets whose one-way designation is unavailable.
    bool FindTravelLane(Vehicle c){
        var at=new Vector2(c.body.position.x,c.body.position.z);
        var facing=c.body.rotation*Vector3.forward;
        float best=float.PositiveInfinity;c.passStreet=null;int segment=0;
        foreach(var road in session.Map.roads){
            float halfWidth=road.widthMetres>0?road.widthMetres*.5f:10;
            for(int i=1;i<road.points.Length;i++){
                var a=road.points[i-1];var b=road.points[i];var axis=b-a;
                float length=axis.magnitude;if(length<1)continue;axis/=length;
                float heading=Vector2.Dot(axis,new Vector2(facing.x,facing.z));
                if(Mathf.Abs(heading)<.92f)continue;
                float dist=(a+axis*Mathf.Clamp(Vector2.Dot(at-a,axis),0,length)-at).sqrMagnitude;
                if(dist>=best||dist>halfWidth*halfWidth)continue;
                best=dist;c.roadStart=heading>0?a:b;c.roadAxis=heading>0?axis:-axis;
                c.roadHalfWidth=halfWidth;c.passStreet=road;segment=i;
            }
        }
        if(c.passStreet==null)return false;
        var points=c.passStreet.points;
        c.firstSegment=c.lastSegment=segment;
        for(float range=0;c.firstSegment>1&&range<60;c.firstSegment--)
            range+=Vector2.Distance(points[c.firstSegment-1],points[c.firstSegment-2]);
        for(float range=0;c.lastSegment+1<points.Length&&range<60;c.lastSegment++)
            range+=Vector2.Distance(points[c.lastSegment],points[c.lastSegment+1]);
        return true;
    }
    bool InTravelLane(Vehicle c,Vector3 point,bool wholeOneWay=false,float curbApron=0){
        var at=new Vector2(point.x,point.z);
        var points=c.passStreet.points;float best=float.PositiveInfinity,side=0;bool withWay=false;
        for(int i=c.firstSegment;i<=c.lastSegment;i++){
            var step=points[i]-points[i-1];float length=step.magnitude;
            if(length<.01f)continue;
            var axis=step/length;var delta=at-points[i-1];
            float along=Vector2.Dot(delta,axis);
            if(i==c.firstSegment&&along<0||i==c.lastSegment&&along>length)continue;
            float distance=(delta-axis*Mathf.Clamp(along,0,length)).sqrMagnitude;
            if(distance>=best)continue;
            best=distance;withWay=Vector2.Dot(axis,c.roadAxis)>=0;if(!withWay)axis=-axis;
            side=(delta.x*axis.y-delta.y*axis.x)*(session.Map.drivingSide=="left"?-1:1);
        }
        bool inDirection=wholeOneWay&&c.passStreet.oneway!=0?withWay==(c.passStreet.oneway==1):side>=0;
        float width=c.roadHalfWidth+curbApron;
        return inDirection&&best<=width*width;
    }
    bool ApproachingTraffic(Vehicle c,float side,float travel,float horizon,bool returning=false){
        var player=session.Car.Body;var peer=session.Link.Peer;
        for(float t=.5f;t<=horizon;t+=.5f){
            var us=BypassPoint(c,Mathf.Clamp(travel+(returning?-1:1)*t*2.3f,0,c.bypassLength),side);
            if(!player.isKinematic&&player.linearVelocity.sqrMagnitude>.25f&&(us-player.position-player.linearVelocity*t).sqrMagnitude<25)return true;
            if(peer&&peer.Velocity.sqrMagnitude>.25f&&(us-peer.transform.position-peer.Velocity*t).sqrMagnitude<25)return true;
        }
        for(int i=0;i<Count;i++){
            var other=cars[i];
            if(other==c||other.parked.valid||!other.Active||other.speed<.5f)continue;
            if((other.body.position-c.body.position).sqrMagnitude>Mathf.Pow(9+other.speed*horizon+c.bypassLength,2))continue;
            for(float t=.5f;t<=horizon;t+=.5f){
                var us=BypassPoint(c,Mathf.Clamp(travel+(returning?-1:1)*t*2.3f,0,c.bypassLength),side);
                var them=other.impactRecovery?other.body.position+other.body.linearVelocity*t:
                    other.responding||other.bypassSide!=0?other.body.position+other.body.transform.forward*(other.speed*t):Position(other,other.speed*t);
                if(Mathf.Abs(us.y-them.y)<2&&(us-them).sqrMagnitude<25)return true;
            }
        }
        return false;
    }
    bool CrossesControl(Vehicle c,float start,float length){
        var route=routes[c.route];
        foreach(var stop in route.stops)if(route.Ahead(start,stop.at)<=length)return true;
        return false;
    }
    void TryBypass(Vehicle c){
        if(!c.blocker||c.signalHold||c.junctionYield||c.blockedSince<0||Time.time<c.blockedSince+2||Time.time<c.nextBypass)return;
        c.nextBypass=Time.time+2+c.wear.Slot%5*.16f;c.bypassStart=c.distance;
        bool independent=CivilianRouteReady(c.wear.Slot,c)&&PersistentObstruction(c.blocker);
        if(independent&&Time.time-c.blockedSince>=6&&ChooseRoadTurn(c,true))return;
        if(!FindTravelLane(c))return;
        var bounds=c.blocker.bounds;var ahead=c.body.transform.forward;
        float end=Vector3.Dot(bounds.center-c.body.position,ahead)+Vector3.Dot(bounds.extents,new Vector3(Mathf.Abs(ahead.x),Mathf.Abs(ahead.y),Mathf.Abs(ahead.z)));
        if(end>45)return;
        for(int path=0;path<2;path++){
            c.forwardPass=path==0;
            c.bypassLength=Mathf.Max(BypassLength,end+c.hull.size.z*.5f+9+(c.forwardPass?0:8));
            if(CrossesControl(c,c.distance-(c.forwardPass?0:4)-2,c.bypassLength+4))continue;
            foreach(float side in BypassSides){
                bool clear=true;
                for(float t=0;t<c.bypassLength;t+=.5f){
                    if(!BypassClear(c,t,side)){clear=false;break;}
                }
                if(!clear||!BypassClear(c,c.bypassLength,side)||ApproachingTraffic(c,side,0,c.bypassLength/2.3f))continue;
                c.bypassSide=side;c.nextBypass=0;c.bypassTravel=0;c.speed=c.target=0;c.blockedSince=-1;return;
            }
        }
        if(independent&&Time.time-c.blockedSince>=7){
            bool forward=c.forwardPass;float length=c.bypassLength;
            if(TryShoulderBypass(c,end))return;
            c.forwardPass=forward;c.bypassLength=length;
        }
        // Request room to reverse only when a same-direction passing position exists.
        if(Time.time-c.blockedSince>5){
            foreach(float side in BypassSides){
                if(!BypassClear(c,14,side))continue;
                AskQueueToBackUp(c);break;
            }
        }
    }
    void AskQueueToBackUp(Vehicle first){
        var front=first;
        for(int n=0;n<6;n++){
            Vehicle closest=null;float nearest=10;
            for(int i=0;i<Count;i++){
                var other=cars[i];
                if(other==front||other==first||!other.Active||other.parked.valid||other.speed>1.5f||
                    other.bypassSide!=0||other.wantsOut||other.wear.Condition<=0||IsRidden(i))continue;
                Vector3 local=front.body.transform.InverseTransformPoint(other.body.position);
                if(local.z>=0||-local.z>=nearest||Mathf.Abs(local.x)>1.65f||Mathf.Abs(local.y)>1.5f||
                    Vector3.Dot(front.body.transform.forward,other.body.transform.forward)<.75f)continue;
                nearest=-local.z;closest=other;
            }
            if(closest==null)return;
            if(closest.yieldUntil<=Time.time)closest.yieldDistance=5.5f;
            closest.yieldUntil=Time.time+14;front=closest;
        }
    }
    void GivePassingRoom(int id,Vehicle c){
        c.speed=c.target=0;
        float step=Mathf.Min(c.yieldDistance,Time.fixedDeltaTime*1.65f);
        var next=Position(c,-step);
        if(step>0&&!CrossesControl(c,c.distance-step-2,step+4)&&!ShouldWaitAtDoor(id)&&(Position(c,0)-c.body.position).sqrMagnitude<.7f&&CorridorClear(c,next,Rotation(c))){
            c.yieldDistance-=step;c.distance=routes[c.route].Station(c.distance-step);
        }
        MoveTraffic(c,Position(c,0),Rotation(c),true);
    }
    static readonly float[] BypassSides={2.8f,-2.8f,3.6f,-3.6f,4.6f,-4.6f,6f,-6f,7.6f,-7.6f,9f,-9f};
    void DriveBypass(int id,Vehicle c){
        if(c.shoulderBypass){DriveShoulderBypass(id,c);return;}
        float pace=c.bypassTravel<4?1.3f:2.3f;
        float next=Mathf.Min(c.bypassLength,c.bypassTravel+pace*Time.fixedDeltaTime);
        bool clear=!ShouldWaitAtDoor(id)&&BypassClear(c,next,c.bypassSide)&&
            BypassClear(c,Mathf.Min(c.bypassLength,next+1.1f),c.bypassSide);
        Vector3 goal=BypassPoint(c,c.bypassTravel,c.bypassSide);
        if(clear&&Time.fixedTime>=c.nextSense){
            c.nextSense=Time.fixedTime+.25f;
            c.nextBypass=ApproachingTraffic(c,c.bypassSide,c.bypassTravel,2)?Time.fixedTime+.3f:0;
        }
        clear&=Time.fixedTime>=c.nextBypass;
        if(clear&&(goal-c.body.position).sqrMagnitude<.75f){
            c.bypassTravel=next;goal=BypassPoint(c,next,c.bypassSide);
        }
        c.speed=clear?pace:0;
        MoveTraffic(c,goal,BypassHeading(c,c.bypassTravel,c.bypassSide),true);
        if(c.bypassTravel<c.bypassLength||(goal-c.body.position).sqrMagnitude>.4f)return;
        c.distance=routes[c.route].Station(c.bypassStart+c.bypassLength-(c.forwardPass?0:8));
        c.bypassSide=0;c.blocker=null;c.nextSense=0;
    }

    const float ShoulderCut=.16f,CurbApronAllowance=.55f;
    static readonly float[] ShoulderOffsets={2.8f,3.6f,4.6f,5.8f,7.2f};
    WaterProximity shoulderWater;
    bool PersistentObstruction(Collider obstacle){
        if(!obstacle||!IsBypassObstacle(obstacle))return false;
        var body=obstacle.attachedRigidbody;
        if(!body)return !obstacle.isTrigger;
        int slot=TrafficSlot(obstacle);
        return slot<0||cars[slot].parked.valid||cars[slot].wear.Condition<=0;
    }

    bool ShoulderSupport(Vector3 at,out float height,out bool road){
        height=0;road=false;
        if(!Physics.Raycast(at+Vector3.up*.52f,Vector3.down,out var hit,1.04f,1,QueryTriggerInteraction.Ignore)||
            hit.normal.y<.96f)return false;
        string name=hit.collider.name;
        road=name.StartsWith("Road bed [",StringComparison.Ordinal);
        if(!road&&!name.StartsWith("Sidewalks [",StringComparison.Ordinal)&&
           !name.StartsWith("Sidewalks (survey)",StringComparison.Ordinal)&&
           !name.StartsWith("Gardens [",StringComparison.Ordinal)&&
           !name.StartsWith("Mapped grass [",StringComparison.Ordinal)&&
           !name.StartsWith("Unclassified ground [",StringComparison.Ordinal))return false;
        height=hit.point.y-.025f;
        return Mathf.Abs(height-at.y)<=.34f;
    }

    void IndexShoulderWater(){
        shoulderWater=new WaterProximity();
        foreach(var filter in GetComponentsInChildren<MeshFilter>()){
            if(!filter.name.StartsWith("Mapped water [",StringComparison.Ordinal)&&
               !filter.name.StartsWith("East River [",StringComparison.Ordinal))continue;
            var mesh=filter.sharedMesh;
            if(mesh&&mesh.isReadable)shoulderWater.SurfaceMesh(mesh.vertices,mesh.triangles,mesh.bounds);
        }
    }

    bool ShoulderPose(Vehicle car,float travel,float side,out Vector3 at,out Quaternion heading,out bool road,out bool onShoulder){
        at=BypassPoint(car,travel,side);heading=BypassHeading(car,travel,side);road=false;onShoulder=false;
        if(!ShoulderSupport(at,out var height,out road))return false;
        at.y=height;onShoulder=!road;
        if(session.Map.Boundary&&!session.Map.Boundary.Contains(GroundPoint(at),car.hull.size.z*.5f+.3f))return false;
        var half=car.hull.size*.5f+new Vector3(.14f,0,.24f);
        for(int z=-1;z<=1;z++){
            for(int x=-1;x<=1;x+=2){
                var wheel=at+heading*new Vector3(x*half.x,0,z*half.z);
                if(!ShoulderSupport(wheel,out var y,out var wheelOnRoad)||Mathf.Abs(y-at.y)>ShoulderCut||
                   wheelOnRoad&&!InTravelLane(car,wheel,true,CurbApronAllowance))return false;
                // Cooked curb seams and aprons can extend just beyond the nominal width.
                // The signed lane-side check still applies to a road-supported wheel.
                onShoulder|=!wheelOnRoad;
                WaterProximity.Hit wet=default;
                shoulderWater.Sample(wheel,ref wet);
                if(wet.range>0&&Planar(wet.point-wheel).sqrMagnitude<.55f*.55f)return false;
            }
        }
        return true;
    }

    bool TryShoulderBypass(Vehicle car,float obstacleEnd){
        var route=routes[car.route];
        if(session.Location.area==null||session.Town||obstacleEnd>21f)return false;
        car.forwardPass=true;
        car.bypassLength=Mathf.Max(23f,obstacleEnd+car.hull.size.z*.5f+10f);
        if(car.bypassLength>34f||CrossesControl(car,car.distance-4,car.bypassLength+10)||
           route.open&&car.distance+car.bypassLength+4>=route.Length)return false;
        if(shoulderWater==null)IndexShoulderWater();
        float sideSign=session.Map.drivingSide=="left"?-1:1;
        foreach(float offset in ShoulderOffsets){
            float side=offset*sideSign;
            if(!ShoulderPose(car,0,side,out var first,out var heading,out var startRoad,out _)||!startRoad||
               (first-car.body.position).sqrMagnitude>.8f*.8f)continue;
            Vector3 previous=car.body.position;
            bool offRoad=false,clear=true;
            int steps=Mathf.CeilToInt(car.bypassLength/.24f);
            for(int i=1;i<=steps;i++){
                float d=car.bypassLength*i/steps;
                if(!ShoulderPose(car,d,side,out var point,out var aim,out var road,out var touchesShoulder)||
                   Mathf.Abs(point.y-previous.y)>ShoulderCut||
                   Quaternion.Angle(heading,aim)>12f||!ImpactClear(car,previous,point-previous,aim)||
                   i==steps&&!road){
                    clear=false;break;
                }
                offRoad|=touchesShoulder;heading=aim;previous=point;
            }
            if(!clear||!offRoad||ApproachingTraffic(car,side,0,Mathf.Min(10,car.bypassLength/2f)))continue;
            car.bypassSide=side;car.bypassTravel=0;car.speed=car.target=0;car.blockedSince=-1;
            car.shoulderBypass=true;car.shoulderReturn=false;car.shoulderWait=-1;car.nextSense=0;car.nextBypass=0;
            return true;
        }
        return false;
    }

    void DriveShoulderBypass(int id,Vehicle car){
        const float crawl=1.9f;
        float known=car.bypassTravel;
        float terminal=car.shoulderReturn?0:car.bypassLength;
        float next=Mathf.MoveTowards(known,terminal,Time.fixedDeltaTime*crawl);
        var actual=car.body.position;
        float side=car.bypassSide;
        bool current=ShoulderPose(car,known,side,out var goal,out var heading,out _,out _);
        var to=goal;
        bool clear=current&&!ShouldWaitAtDoor(id)&&
            ShoulderPose(car,next,side,out to,out var aim,out _,out _)&&
            ShoulderPose(car,Mathf.MoveTowards(next,terminal,.9f),side,out var look,out var lookHeading,out _,out _)&&
            Mathf.Abs(to.y-actual.y)<.23f&&ImpactClear(car,actual,to-actual,aim)&&
            ImpactClear(car,to,look-to,lookHeading);
        if(Time.fixedTime>=car.nextSense){
            car.nextSense=Time.fixedTime+.25f;
            car.nextBypass=ApproachingTraffic(car,side,known,1.8f,car.shoulderReturn)?Time.fixedTime+.3f:0;
        }
        clear&=Time.fixedTime>=car.nextBypass;
        if(clear){
            if((goal-actual).sqrMagnitude<.58f){
                car.bypassTravel=next;
                goal=to;heading=BypassHeading(car,next,side);
            }
            car.speed=crawl;
            MoveTraffic(car,goal,heading,true);
            car.shoulderWait=-1;
        }else{
            car.speed=0;
            MoveTraffic(car,actual,car.body.rotation,true);
            if(car.shoulderWait<0)car.shoulderWait=Time.fixedTime;
            if(!car.shoulderReturn&&Time.fixedTime-car.shoulderWait>4f)car.shoulderReturn=true;
        }
        if(car.bypassTravel!=terminal||!current||(goal-actual).sqrMagnitude>.32f)return;
        car.distance=routes[car.route].Station(car.bypassStart+(car.shoulderReturn?0:car.bypassLength));
        car.shoulderBypass=car.shoulderReturn=false;car.bypassSide=0;car.blocker=null;car.blockedSince=-1;
        car.nextSense=0;car.nextBypass=Time.time+3f;
        car.impactPoseUntil=Mathf.Max(car.impactPoseUntil,Time.fixedTime+.24f);
    }

}
