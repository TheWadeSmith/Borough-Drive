using System;
using UnityEngine;

public sealed partial class StreetTraffic
{
    readonly Collider[] corridorContacts=new Collider[24];
    byte[] roadBits;
    bool loadedRoadBits;
    const float BypassLength=25;

    internal Vector2 EscapeMotion(int id){
        var c=cars[id];
        return Time.time<c.panicUntil&&!c.wantsOut?new Vector2(c.panicOffset,c.speed-c.freeSpeed):Vector2.zero;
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
            var r=routes[i];car.route=i;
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
    internal void GuidePatrol(int slot,Vector3 goal,float yaw,float speed){
        if(!PatrolAvailable(slot))return;
        var c=cars[slot];c.responding=true;c.rejoining=false;
        c.responseGoal=goal;c.responseHeading=Quaternion.Euler(0,yaw,0);
        c.speed=c.target=speed;
    }
    internal void ReleasePatrol(int slot){
        if(slot<0||slot>=Count||!cars[slot].responding)return;
        var c=cars[slot];c.responding=false;c.speed=c.target=0;
        float best=float.MaxValue;var pos=c.body.position;var forward=c.body.rotation*Vector3.forward;
        for(int i=0;i<routes.Length;i++){
            var r=routes[i];
            for(int j=0;j<r.points.Length;j++){
                var start=r.points[j];var step=r.points[(j+1)%r.points.Length]-start;
                float t=Mathf.Clamp01(Vector2.Dot(new Vector2(pos.x,pos.z)-start,step)/Mathf.Max(.001f,step.sqrMagnitude));
                var delta=start+step*t-new Vector2(pos.x,pos.z);
                float y=r.elevations!=null&&r.elevations.Length==r.points.Length?r.elevations[j]:pos.y;
                float cost=delta.sqrMagnitude+(y-pos.y)*(y-pos.y)+2*(1-Vector2.Dot(step.normalized,new Vector2(forward.x,forward.z)));
                if(cost<best){best=cost;c.route=i;c.distance=(j+t)*r.step;}
            }
        }
        c.rejoining=true;c.cleared=c.served=-1;c.nextSense=0;c.stoppedAt=c.blockedSince=-1;c.bypassSide=0;
    }
    internal void CareerYield(Vector3 patrol,float heading){
        Vector3 forward=Quaternion.Euler(0,heading,0)*Vector3.forward;
        for(int i=0;i<Count;i++){var car=cars[i];if(!car.body.gameObject.activeSelf||car.parked.valid)continue;
            var d=car.body.position-patrol;float ahead=Vector3.Dot(d,forward);
            if(ahead<=0||ahead>16||Mathf.Abs(Vector3.Dot(d,Vector3.Cross(Vector3.up,forward)))>3)continue;
            car.target=Mathf.Min(car.target,2);car.brakeUntil=Time.time+.8f;
        }
    }
    public void Contact(int id,float speed){
        var c=cars[id];
        c.recoverUntil=Time.fixedTime+Mathf.Clamp(speed*.095f,.32f,1.6f);
        c.bypassSide=0;c.blocker=null;c.blockedSince=-1;
    }
    void UpdateBodyMode(Vehicle c){
        if(c.gliding)return;
        var p=c.body.position;
        float range=c.body.isKinematic?38:48;
        bool near=(session.Car.Body.position-p).sqrMagnitude<range*range;
        var peer=session.Link.Peer;
        near|=peer&&(peer.transform.position-p).sqrMagnitude<range*range;
        if(!near&&!c.body.isKinematic){
            if(Time.fixedTime<c.recoverUntil)return;
            if(!c.parked.valid&&c.wear.Condition>0&&c.bypassSide==0&&(Position(c,0)-p).sqrMagnitude>1)return;
            c.body.isKinematic=true;c.body.collisionDetectionMode=CollisionDetectionMode.Discrete;
        }else if(near&&c.body.isKinematic){
            c.body.isKinematic=false;c.body.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;
            c.body.linearVelocity=c.body.rotation*Vector3.forward*c.speed;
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
        if(c.bypassSide!=0&&RoadSurface(at,out var surface))height=surface.point.y-.025f;
        velocity.y=Mathf.Clamp((height-at.y)*9,-5,5);
        body.linearVelocity=velocity;
        if(Time.fixedTime<c.recoverUntil)return;
        var delta=Vector3.ProjectOnPlane(target-at,Vector3.up);
        Vector3 desired=Vector3.ClampMagnitude(delta*(snapshot?7:2),snapshot?18:6);
        if(!snapshot&&!stopped&&delta.sqrMagnitude<=4)desired+=heading*Vector3.forward*c.speed;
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
        bool stuck=!c.body.isKinematic&&wants&&(moving<.3f||!c.rejoining&&(Position(c,0)-p).sqrMagnitude>2.2f*2.2f);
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
    bool CorridorClear(Vehicle c,Vector3 p,Quaternion q,bool passing=false){
        Vector3 half=c.hull.size*.5f+new Vector3(.15f,0,.32f);
        for(int z=-1;z<=1;z++){
            for(int x=-1;x<=1;x+=2){
                var wheel=p+q*new Vector3(x*half.x,0,z*half.z);
                if(!OnCarriageway(wheel)||!RoadSurface(wheel,out _))return false;
                if(passing&&!InTravelLane(c,wheel))return false;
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
    bool InTravelLane(Vehicle c,Vector3 point){
        var at=new Vector2(point.x,point.z);
        var points=c.passStreet.points;float best=float.PositiveInfinity,side=0;
        for(int i=c.firstSegment;i<=c.lastSegment;i++){
            var step=points[i]-points[i-1];float length=step.magnitude;
            if(length<.01f)continue;
            var axis=step/length;var delta=at-points[i-1];
            float along=Vector2.Dot(delta,axis);
            if(i==c.firstSegment&&along<0||i==c.lastSegment&&along>length)continue;
            float distance=(delta-axis*Mathf.Clamp(along,0,length)).sqrMagnitude;
            if(distance>=best)continue;
            best=distance;if(Vector2.Dot(axis,c.roadAxis)<0)axis=-axis;
            side=(delta.x*axis.y-delta.y*axis.x)*(session.Map.drivingSide=="left"?-1:1);
        }
        return side>=0&&best<=c.roadHalfWidth*c.roadHalfWidth;
    }
    bool ApproachingTraffic(Vehicle c,float side,float travel,float horizon){
        var player=session.Car.Body;var peer=session.Link.Peer;
        for(float t=.5f;t<=horizon;t+=.5f){
            var us=BypassPoint(c,Mathf.Min(c.bypassLength,travel+t*2.3f),side);
            if(!player.isKinematic&&player.linearVelocity.sqrMagnitude>.25f&&(us-player.position-player.linearVelocity*t).sqrMagnitude<25)return true;
            if(peer&&peer.Velocity.sqrMagnitude>.25f&&(us-peer.transform.position-peer.Velocity*t).sqrMagnitude<25)return true;
        }
        for(int i=0;i<Count;i++){
            var other=cars[i];
            if(other==c||other.parked.valid||!other.body.gameObject.activeSelf||other.speed<.5f)continue;
            if((other.body.position-c.body.position).sqrMagnitude>Mathf.Pow(9+other.speed*horizon+c.bypassLength,2))continue;
            for(float t=.5f;t<=horizon;t+=.5f){
                var us=BypassPoint(c,Mathf.Min(c.bypassLength,travel+t*2.3f),side);
                var them=other.responding||other.bypassSide!=0?other.body.position+other.body.transform.forward*(other.speed*t):Position(other,other.speed*t);
                if(Mathf.Abs(us.y-them.y)<2&&(us-them).sqrMagnitude<25)return true;
            }
        }
        return false;
    }
    bool CrossesControl(Vehicle c,float start,float length){
        var route=routes[c.route];
        foreach(var stop in route.stops)if(Mathf.Repeat(stop.at-start,route.Length)<=length)return true;
        return false;
    }
    void TryBypass(Vehicle c){
        if(!c.blocker||c.blockedSince<0||Time.time<c.blockedSince+2||Time.time<c.nextBypass)return;
        c.nextBypass=Time.time+2+c.wear.Slot%5*.16f;c.bypassStart=c.distance;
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
                if(other==front||other==first||!other.body.gameObject.activeSelf||other.parked.valid||other.speed>1.5f||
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
            c.yieldDistance-=step;c.distance=Mathf.Repeat(c.distance-step,routes[c.route].Length);
        }
        MoveTraffic(c,Position(c,0),Rotation(c),true);
    }
    static readonly float[] BypassSides={2.8f,-2.8f,3.6f,-3.6f,4.6f,-4.6f,6f,-6f,7.6f,-7.6f,9f,-9f};
    void DriveBypass(int id,Vehicle c){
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
        c.distance=Mathf.Repeat(c.bypassStart+c.bypassLength-(c.forwardPass?0:8),routes[c.route].Length);
        c.bypassSide=0;c.blocker=null;c.nextSense=0;
    }
}
