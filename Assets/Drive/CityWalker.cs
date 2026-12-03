using System.IO;
using UnityEngine;
using UnityEngine.AI;

public partial class CityWalker : MonoBehaviour
{
    public enum Motion:byte {Walking,Fallen,GettingUp,Returning,Dead}
    public Motion State {get;private set;}
    public const byte MaxHealth=85, HeadCut=16, AllCuts=31;
    public byte Health {get;private set;}=MaxHealth;
    public bool Down=>IsDown(State);
    static bool IsDown(Motion state)=>state==Motion.Fallen||state==Motion.GettingUp||state==Motion.Dead;
    bool PhysicalFall=>State==Motion.Fallen||State==Motion.Dead;
    public Vector3 SnapshotPosition=>State==Motion.Dead&&rig!=null&&!isRemote?rig.Hip:transform.position;
    public bool Resting=>PhysicalFall&&rig!=null&&rig.Sleeping;
    public int PhysicalLimbs=>rig==null?0:rig.PhysicalLimbs;
    public float SoleHeight=>rig==null?transform.position.y:rig.LowestSole();
    public bool VisibleRig=>rig!=null&&visible;
    public bool AgentEnabled=>agent.enabled;
    public int Id {get;private set;}
    internal string OutfitName => outfit.name;
    public float GaitDistance {get;private set;}
    public int Recoveries {get;private set;}
    public Vector3 FloorPosition=>transform.position;
    GameObject outfit;bool visible,haveNetPose;
    PedestrianCrowd crowd;WalkerRig rig;NavMeshAgent agent;NavMeshPath path;
    SphereCollider headSensor;
    const float HeadRadius=.135f;
    static readonly Vector3 standingHead=new Vector3(0,1.64f,.015f);
    CapsuleCollider sensor;System.Random random;
    float phase,walkSpeed,speed,nextDecision,fallAt,riseAt,groundOffset,nextGround,nextPose;
    float nextWalk,lastWalk,stalledFor;
    int bypassLeg;
    Vector3 originalGoal,passPoint;
    float latestTime,netYaw,netPhase,netSpeed;Vector3 netPos,netVelocity;
    bool isRemote,afterRoad;
    byte guestCarMark,hitNumber;
    int impactCue = -1;
    bool receivedState,deadPoseAtRest;
    readonly float[] lastVehicleContact={-100,-100};
    byte[] deadPose;
    BinaryReader deadReader;
    Vector3 deadOrigin;
    static readonly int WorldMask=(1<<0)|(1<<2);
    const int WalkingSolids=(1<<0)|(1<<2)|(1<<11)|(1<<12);
    public void Initialize(PedestrianCrowd director,int id,GameObject outfit,bool guest=false){
        crowd=director;Id=id;random=new System.Random(9013+id*109);gameObject.layer=10;
        var body=gameObject.AddComponent<Rigidbody>();body.isKinematic=true;body.useGravity=false;
        sensor=gameObject.AddComponent<CapsuleCollider>();sensor.isTrigger=true;sensor.radius=.29f;sensor.height=1.72f;sensor.center=Vector3.up*.88f;
        headSensor=gameObject.AddComponent<SphereCollider>();
        headSensor.isTrigger=true;headSensor.radius=HeadRadius;headSensor.center=standingHead;
        this.outfit=outfit;
        agent=gameObject.AddComponent<NavMeshAgent>();path=new NavMeshPath();
        agent.radius=.30f;agent.height=1.83f;agent.baseOffset=0;agent.updateRotation=false;agent.updatePosition=false;
        walkSpeed=1.05f+(float)random.NextDouble()*.56f;agent.speed=walkSpeed;agent.acceleration=2.9f;agent.stoppingDistance=.28f;
        agent.angularSpeed=180;agent.autoRepath=true;agent.areaMask=PedestrianCrowd.WalkOnly;agent.SetAreaCost(3,5);
        agent.obstacleAvoidanceType=ObstacleAvoidanceType.MedQualityObstacleAvoidance;agent.avoidancePriority=22+(id*31)%58;
        if(guest)agent.enabled=false;else agent.Warp(transform.position);
        nextDecision=Time.time+.12f+(director.Session.MapId!=0?(id%80)*.026f:id*.075f);
    }
    internal bool IsOfficer {get;private set;}
    internal void SetOfficerRole(bool officer){
        if(IsOfficer==officer)return;
        IsOfficer=officer;rig?.SetOfficerUniform(officer);
    }
    void EnsureRig(){
        if(rig==null){
            rig=new WalkerRig(transform,outfit);
            if(IsOfficer)rig.SetOfficerUniform(true);
        }
        if(CutMask!=0)rig.SeparateSkin(CutMask);
        rig.HeadDetached=(CutMask&HeadCut)!=0;
    }
    public bool RefreshVisibility(Vector3 viewer){
        Vector3 position=PhysicalFall&&rig!=null&&(!isRemote||haveNetPose)?rig.RenderPosition:transform.position;
        float d=(position-viewer).sqrMagnitude;
        float radius=crowd.Session.GraphicsOptions.CrowdDistance+(visible?12:0);bool near=d<radius*radius;
        if(near==visible)return false;visible=near;bool fresh=rig==null;
        if(near){EnsureRig();rig.Visible(true);if(State==Motion.Walking||State==Motion.Returning)rig.Walk(phase,speed,groundOffset,d<40*40);else if(isRemote&&State==Motion.Dead)ApplyDeadPose();else if(!isRemote&&PhysicalFall)rig.ShowFall();}
        else if(rig!=null)rig.Visible(false);
        return near&&fresh;
    }
    public bool NeedsRoute=>Response==Reaction.None&&!isRemote&&agent.enabled&&agent.isOnNavMesh&&(State==Motion.Walking||State==Motion.Returning)&&!agent.hasPath&&Time.time>=nextDecision;
    public int ChooseRoute(){
        if(seatedUntil>0){parkGoal=null;seatedUntil=0;}
        else if(parkGoal!=null && Vector3.Distance(parkApproach,transform.position)<.68f && ArriveAtPark())return 0;
        if(State==Motion.Walking && TryParkVisit())return 1;
        var points=crowd.Destinations(Id);Vector3 origin=transform.position;
        if(points==null||points.Count<2){nextDecision=Time.time+.4f;return 0;}
        var chosen=origin;float best=float.NegativeInfinity;
        if(State==Motion.Returning){
            // Nearest safe pavement first. The path test rules out walls between it and the walker.
            float nearest=float.MaxValue;
            for(int i=0;i<points.Count;i++){
                float d=(points[i]-origin).sqrMagnitude;if(d<nearest&&d>1){nearest=d;chosen=points[i];}
            }
            if((chosen-origin).sqrMagnitude<.1f){nextDecision=Time.time+.3f;return 0;}
            if(agent.CalculatePath(chosen,path)&&path.status==NavMeshPathStatus.PathComplete){agent.SetPath(path);return 1;}
        }
        for(int i=0;i<70;i++){
            Vector3 p=points[random.Next(points.Count)];var direction=p-origin;float distance=direction.magnitude;
            if(distance<11||distance>90)continue;
            float score=Vector3.Dot(transform.forward,direction/distance)*2+(float)random.NextDouble()*2.8f-distance*.012f;
            if(score>best){best=score;chosen=p;}
        }
        nextDecision=Time.time+.32f+(float)random.NextDouble()*.35f;
        if(best==float.NegativeInfinity)return 0;
        if(agent.CalculatePath(chosen,path)&&path.status==NavMeshPathStatus.PathComplete)agent.SetPath(path);
        return 1;
    }
    void GiveRoom(Vector3 player,float elapsed){
        var offset=player-transform.position;
        if(offset.sqrMagnitude>3.6f || Mathf.Abs(offset.y)>.8f)return;
        offset.y=0;
        var heading=Vector3.ProjectOnPlane(agent.steeringTarget-transform.position,Vector3.up).normalized;
        if(Vector3.Dot(offset,heading)<.15f)return;
        var right=Vector3.Cross(Vector3.up,heading);
        float across=Vector3.Dot(offset,right);
        if(Mathf.Abs(across)>=.82f)return;
        var side=across>.04f?-right:right;
        var origin=agent.nextPosition;
        // Commit to a side only if there is room for the walker's whole body.
        if(!CanStep(side)){side=-side;if(!CanStep(side))return;}
        agent.Move(side*Mathf.Min(.82f-Mathf.Abs(across),elapsed*.85f));
        bool CanStep(Vector3 direction){
            var step=direction*.50f;
            return !NavMesh.Raycast(origin,origin+step,out _,PedestrianCrowd.WalkOnly) && !Blocked(origin,step);
        }
    }
    bool Floor(Vector3 at,out RaycastHit ground){
        return Physics.Raycast(at+Vector3.up*.75f,Vector3.down,out ground,2f,1<<0,QueryTriggerInteraction.Ignore);
    }
    bool IsRoad(Vector3 point)=>Floor(point,out var hit)&&hit.collider.name.StartsWith("Road bed");
    bool Blocked(Vector3 at,Vector3 delta){
        if(delta.sqrMagnitude<.000001f)return false;
        Vector3 feet=at+Vector3.up*.38f,head=at+Vector3.up*1.43f;
        return Physics.CapsuleCast(feet,head,.235f,delta.normalized,out var h,delta.magnitude+.025f,WalkingSolids,QueryTriggerInteraction.Ignore);
    }
    bool WalkTo(Vector3 point){
        return agent.CalculatePath(point,path)&&path.status==NavMeshPathStatus.PathComplete&&agent.SetPath(path);
    }
    bool TryWalkAround(Vector3 origin){
        Vector3 heading=Vector3.ProjectOnPlane(agent.steeringTarget-origin,Vector3.up).normalized;
        if(heading.sqrMagnitude<.5f)heading=transform.forward;
        Vector3 right=Vector3.Cross(Vector3.up,heading)*(Id%2==0?1:-1);
        int mask=agent.areaMask;
        for(int span=1;span<=3;span++){
            for(int side=-1;side<=1;side+=2){
                Vector3 offset=right*(side*span*1.3f);
                if(!NavMesh.SamplePosition(origin+offset,out var edge,.55f,mask)||
                   !NavMesh.SamplePosition(edge.position+heading*(2+span),out var exit,.65f,mask))continue;
                if(NavMesh.Raycast(origin,edge.position,out _,mask)||Blocked(origin,edge.position-origin)||
                   NavMesh.Raycast(edge.position,exit.position,out _,mask)||Blocked(edge.position,exit.position-edge.position))continue;
                if(!NavMesh.CalculatePath(exit.position,agent.destination,mask,path)||path.status!=NavMeshPathStatus.PathComplete)continue;
                Vector3 destination=agent.destination;
                if(!WalkTo(edge.position))continue;
                originalGoal=destination;passPoint=exit.position;bypassLeg=1;return true;
            }
        }
        return false;
    }
    void Update(){
        if(crowd==null)return;
        if(isRemote){RemoteUpdate();return;}
        if(State==Motion.Dead)return;
        if(State==Motion.Fallen){
            if(Time.time-fallAt>2.35f&&Time.time>=nextDecision){nextDecision=Time.time+.27f;TryStand();}return;
        }
        if(State==Motion.GettingUp){
            float p=(Time.time-riseAt)/.93f;rig.Rise(Mathf.Clamp01(p),groundOffset);
            if(p>=1){State=afterRoad?Motion.Returning:Motion.Walking;EnableAgent(transform.position,afterRoad);headSensor.enabled=sensor.enabled=true;nextDecision=Time.time;}
            return;
        }
        if(!agent.enabled||!agent.isOnNavMesh)return;
        TickReaction();
        if(Time.time<nextWalk)return;
        var old=transform.position;
        float elapsed=Mathf.Clamp(Time.time-lastWalk,.001f,.25f);lastWalk=Time.time;
        if(crowd.Session.MapId!=0){
            var peer=crowd.Session.Link.Peer;
            bool distant=(old-crowd.Session.PlayerPosition).sqrMagnitude>10000&&(!peer||(old-peer.DriverPosition).sqrMagnitude>10000);
            nextWalk=Time.time+(distant?.10f:0);
        }
        if(State==Motion.Walking && Response==Reaction.None && agent.hasPath && !agent.isStopped){
            RestAlongPath();
            var session=crowd.Session;
            if(session.Foot.Mode==DriverMode.Walking)GiveRoom(session.Foot.Position,elapsed);
            if(session.Link.Peer && session.Link.Friend.mode==DriverMode.Walking)GiveRoom(session.Link.Peer.DriverPosition,elapsed);
        }
        var goal=agent.nextPosition;Vector3 delta=goal-old;
        if(Blocked(old,delta)){
            agent.nextPosition=old;delta=Vector3.zero;
        }else transform.position=goal;
        Vector3 horizontal=new Vector3(delta.x,0,delta.z);float distance=horizontal.magnitude;
        if(Response==Reaction.None&&agent.hasPath&&!agent.pathPending&&!agent.isStopped&&agent.remainingDistance>.45f){
            stalledFor=distance<elapsed*.13f?stalledFor+elapsed:0;
            if(stalledFor>1.55f+(Id%5)*.13f){
                stalledFor=0;
                if(bypassLeg!=0||!TryWalkAround(old)){
                    bypassLeg=0;agent.ResetPath();nextDecision=Time.time+.35f;
                }
            }
        }else stalledFor=0;
        speed=Mathf.MoveTowards(speed,Mathf.Min(4.9f,distance/elapsed),elapsed*(Response==Reaction.None?3.4f:12));
        GaitDistance+=distance;phase=Mathf.Repeat(phase+distance*Mathf.PI*2/WalkerRig.Stride(speed),Mathf.PI*2);
        if(distance>.0015f)transform.rotation=Quaternion.RotateTowards(transform.rotation,Quaternion.LookRotation(horizontal),elapsed*185);
        if(agent.hasPath&&!agent.pathPending&&agent.remainingDistance<.42f){
            if(bypassLeg!=0&&Response==Reaction.None){
                Vector3 waypoint=bypassLeg==1?passPoint:originalGoal;
                bypassLeg=bypassLeg==1?2:0;
                if(WalkTo(waypoint))return;
                bypassLeg=0;
            }
            if(ArriveAtPark())return;
            agent.ResetPath();nextDecision=Time.time+.3f+(float)random.NextDouble()*1.75f;
            if(State==Motion.Returning&&!IsRoad(transform.position)){State=Motion.Walking;agent.areaMask=PedestrianCrowd.WalkOnly;Recoveries++;}
        }
        if(Time.time>=nextGround){nextGround=Time.time+.12f;if(Floor(transform.position,out var h))groundOffset=Mathf.Clamp(h.point.y-transform.position.y,-.24f,.12f);}
        Animate();
    }
    void Animate(){
        if(!visible||rig==null)return;
        if(SittingInPark && Response==Reaction.None){
            var seat=new Vector3(parkGoal.x,crowd.Session.Map.ground.Height(parkGoal.x,parkGoal.z),parkGoal.z);
            float blend=Mathf.Clamp01(Mathf.Min(Time.time-seatedAt,seatedUntil-Time.time)/.65f);
            rig.ParkSeat(seat,Mathf.SmoothStep(0,1,blend));
            return;
        }
        float d=(transform.position-crowd.Session.PlayerPosition).sqrMagnitude;
        if(Time.time<nextPose)return;
        nextPose=Time.time+(d>110*110?.16f:d>48*48?.065f:0);
        float crouch=Response==Reaction.Cower?.27f:Response==Reaction.Dodge?.09f:0;
        rig.Walk(phase,speed,groundOffset,d<40*40,crouch*Mathf.SmoothStep(0,1,(Time.time-reactionAt)/.2f));
        if(Response==Reaction.FightBack)rig.Sidearm(true,true,false,transform.forward,0);
        else if(Response!=Reaction.None)rig.StreetReaction(Response,(reaction&8)!=0,Time.time-reactionAt);
    }
    void FixedUpdate(){if(!isRemote&&PhysicalFall&&(State!=Motion.Dead||!rig.Sleeping))rig.ProtectGround();}
    public Vector3 HeadCenter=>rig!=null && (visible||PhysicalFall)?rig.HeadCenter:transform.TransformPoint(standingHead);
    public bool IsHead(Collider collider)=>collider==headSensor || (rig!=null && rig.IsHead(collider));
    public bool RefineBulletContact(Ray ray,ref RaycastHit hit){
        // Keep the broad walking/vehicle trigger. For bullets its crown ends at the neck.
        if(hit.collider!=sensor)return true;
        float neck=transform.TransformPoint(headSensor.center).y-HeadRadius*.75f;
        if(hit.point.y<=neck)return true;
        if(ray.direction.y>=-.0001f)return false;
        float distance=(neck-ray.origin.y)/ray.direction.y;
        Vector3 cap=ray.GetPoint(distance);
        if((sensor.ClosestPoint(cap)-cap).sqrMagnitude>.000001f)return false;
        hit.point=cap;hit.distance=distance;hit.normal=Vector3.up;return true;
    }
    void LateUpdate(){
        // Guests render the host's fall without local ragdoll colliders. Keep the
        // visible head aimable so their crosshair can converge on a fallen NPC.
        if(isRemote && PhysicalFall)headSensor.enabled=visible && haveNetPose;
        if(headSensor && headSensor.enabled){
            Vector3 center=visible && rig!=null?transform.InverseTransformPoint(rig.HeadCenter):standingHead;
            if((headSensor.center-center).sqrMagnitude>.000001f)headSensor.center=center;
        }
        if(isRemote||!PhysicalFall)return;
        bool sleeping=State==Motion.Dead&&rig.Sleeping;
        if(!sleeping||!deadPoseAtRest)rig.ShowFall();
        deadPoseAtRest=sleeping;
    }
    void OnTriggerEnter(Collider other)=>VehicleContact(other);
    void OnTriggerStay(Collider other)=>VehicleContact(other);
    void VehicleContact(Collider other){
        if(crowd==null||PhysicalFall)return;
        var car=other.GetComponentInParent<DriveCar>();
        if(car!=null){
            var velocity=car.Body.linearVelocity;
            if(velocity.sqrMagnitude>1.45f){if(isRemote)crowd.RequestHit(Id);else Impact(velocity,car.transform);}
            return;
        }
        if(!isRemote&&other.GetComponentInParent<RemoteCoupe>() is RemoteCoupe peer&&peer.Velocity.sqrMagnitude>1.45f)Impact(peer.Velocity,peer.transform);
    }
    public void Impact(Vector3 velocity,Transform vehicle=null){
        ApplyImpact(velocity,vehicle,-1);
    }
    public Vector3 MeleeTarget=>PhysicalFall&&rig!=null?rig.Hip:transform.position+Vector3.up*.95f;
    public byte CutMask {get;private set;}
    public float CutDistance(int bit)=>rig==null?0:rig.LimbDistance(bit);
    public void SlashImpact(Vector3 direction,Vector3 strike,bool low,bool head=false){
        if(isRemote||CutMask==AllCuts)return;
        bool alreadyDead=State==Motion.Dead;
        if(!alreadyDead)ApplyImpact(direction*2.2f,null,100);
        int bit=(CutMask&HeadCut)==0 && (head || CutMask==15)?4:rig.ClosestAttachedLimb(CutMask,strike,low);
        CutMask|=(byte)(1<<bit);
        rig.ReleaseLimb(bit,direction);
        if(alreadyDead)hitNumber++;
        deadPoseAtRest=false;
        crowd.LimbChanged(Id);
    }
    public void BlastImpact(Vector3 offset,float strength){
        if(isRemote || (CutMask&15)==15)return;
        var radial=Vector3.ProjectOnPlane(offset,Vector3.up);
        var outward=radial.sqrMagnitude>.001f?radial.normalized:transform.forward;
        var kick=outward*Mathf.Lerp(3,7,strength)+Vector3.up*Mathf.Lerp(2,5,strength);
        if(State!=Motion.Dead)ApplyImpact(kick,null,StreetArsenal.Power(FootDriver.Weapon.Launcher));
        else hitNumber++;
        rig.BlastKick(kick);
        for(int bit=0;bit<4;bit++){
            if((CutMask&(1<<bit))==0)rig.ReleaseLimb(bit,outward*(1+strength));
        }
        CutMask|=15;
        deadPoseAtRest=false;
        crowd.LimbChanged(Id);
    }
    public void PulseImpact(Vector3 direction){FirearmImpact(direction,34);}
    public void FirearmImpact(Vector3 direction,int damage){ApplyImpact(direction.normalized*4.2f,null,damage);}
    void ApplyImpact(Vector3 velocity,Transform vehicle,int pulseDamage){
        if(isRemote||State==Motion.Dead)return;
        bool alreadyFallen=State==Motion.Fallen;
        Vector3 contact=alreadyFallen?rig.Hip:transform.position+Vector3.up*.76f;
        if(vehicle!=null){
            int index=vehicle==crowd.Session.Car.transform?0:1;
            float elapsed=Time.fixedTime-lastVehicleContact[index];
            lastVehicleContact[index]=Time.fixedTime;
            if(elapsed<.35f)return;
        }
        if(vehicle!=null&&velocity.sqrMagnitude<=1.45f)return;
        if(alreadyFallen&&vehicle==null&&pulseDamage<0)return;
        bool rising=State==Motion.GettingUp;
        // A gameplay curve based on impact speed. Damage accumulates across separate hits.
        int damage=pulseDamage>=0?pulseDamage:Mathf.RoundToInt(Mathf.Max(0,velocity.sqrMagnitude-1.45f)*.28f);
        Health=(byte)Mathf.Max(0,Health-Mathf.Min(100,damage));
        agent.enabled=false;headSensor.enabled=sensor.enabled=false;State=Health==0?Motion.Dead:Motion.Fallen;fallAt=Time.time;nextDecision=fallAt+2.4f;
        hitNumber++;ClearReaction(false);
        interest=vehicle?vehicle.position:contact-velocity.normalized*2;
        afterRecovery=Health==0?Reaction.None:Health<70||Id%3==0?Reaction.Flee:Reaction.Protest;
        if(vehicle&&velocity.sqrMagnitude>15)crowd.Feedback.Incident(contact,StreetEvent.PersonHit,this,vehicle);
        impactCue = crowd.Feedback.Impacts.Choose(velocity, vehicle, contact);
        crowd.Feedback.Impacts.Play(impactCue, contact);
        crowd.Feedback.Sound(PedestrianVoiceBank.Cue.Contact,this,contact);
        guestCarMark=0;
        if(vehicle!=null){
            byte mark=CarSpatter.Encode(vehicle.InverseTransformPoint(contact));
            if(vehicle==crowd.Session.Car.transform)crowd.Session.Car.PedestrianContact(mark);
            else guestCarMark=mark;
        }
        EnsureRig();
        if((transform.position-crowd.Session.PlayerPosition).sqrMagnitude<150*150){visible=true;rig.Visible(true);}
        if(!alreadyFallen){
            if(!rising)rig.Walk(phase,speed,groundOffset);
            rig.Fall(velocity);
        }
        if((contact-crowd.Session.PlayerPosition).sqrMagnitude<130*130)crowd.Drops.Emit(contact,velocity);
    }
    void TryStand(){
        var pelvis=rig.Hip;
        if(!Floor(pelvis,out var landing))return;
        bool road=landing.collider.name.StartsWith("Road bed");
        int mask=road?PedestrianCrowd.ReturnMask:PedestrianCrowd.WalkOnly;
        NavMeshHit point=default;Vector3 at=landing.point;bool clear=false;
        for(int i=0;i<9;i++){
            Vector3 offset=i==0?Vector3.zero:Quaternion.Euler(0,(i-1)*45,0)*Vector3.forward*.54f;
            if(!NavMesh.SamplePosition(landing.point+offset,out point,.46f,mask)||!Floor(point.position,out var footing))continue;
            at=footing.point;
            if((at-landing.point).sqrMagnitude>.80f*.80f)continue;
            if(Physics.Linecast(landing.point+Vector3.up*.58f,at+Vector3.up*.58f,WorldMask,QueryTriggerInteraction.Ignore))continue;
            if(Physics.CheckCapsule(at+Vector3.up*.38f,at+Vector3.up*1.43f,.23f,WorldMask,QueryTriggerInteraction.Ignore))continue;
            clear=true;break;
        }
        if(!clear)return;
        if((at-crowd.Session.PlayerPosition).sqrMagnitude<150*150)crowd.Drops.Landing(at,Id);
        crowd.Feedback.Recover(this,at);
        rig.StartRise();afterRoad=road;transform.position=point.position;groundOffset=at.y-point.position.y;
        State=Motion.GettingUp;headSensor.enabled=sensor.enabled=true;riseAt=Time.time;if(!road)Recoveries++;
    }
    public bool ReturnFromCar(Vector3 pos,float yaw,Vector3 carPosition,bool fleeing=false){
        if(isRemote||!NavMesh.SamplePosition(pos,out var sample,2,PedestrianCrowd.ReturnMask))return false;
        ClearReaction(false);interest=carPosition;afterRecovery=fleeing||Id%4==0?Reaction.Flee:Reaction.Protest;
        transform.SetPositionAndRotation(sample.position,Quaternion.Euler(0,yaw,0));
        bool road=IsRoad(sample.position);State=road?Motion.Returning:Motion.Walking;
        EnableAgent(sample.position,road);nextDecision=Time.time;
        RefreshVisibility(crowd.Session.PlayerPosition);
        return true;
    }
    // Earlier injuries carried in from a body this walker takes over, such as a wounded officer.
    public void CarryWounds(int damage){if(!isRemote&&State!=Motion.Dead)Health=(byte)Mathf.Clamp(MaxHealth-damage,1,Health);}
    void EnableAgent(Vector3 pos,bool road){
        bypassLeg=0;stalledFor=0;
        agent.areaMask=road?PedestrianCrowd.ReturnMask:PedestrianCrowd.WalkOnly;
        agent.enabled=true;agent.Warp(pos);agent.isStopped=false;agent.ResetPath();
    }
    public void BeginGuest(){
        if(isRemote)return;
        if(CutMask!=0){rig?.RemoveDriver();rig=null;CutMask=0;visible=false;}
        ClearReaction(false);afterRecovery=Reaction.None;isRemote=true;haveNetPose=false;receivedState=false;Health=MaxHealth;
        if(agent.enabled)agent.enabled=false;rig?.Stop();State=Motion.Walking;headSensor.enabled=sensor.enabled=true;
        netPos=transform.position;netYaw=transform.eulerAngles.y;netPhase=phase;netSpeed=0;netVelocity=Vector3.zero;
    }
    public void RestoreAuthority(){
        if(!isRemote)return;
        if(State==Motion.Dead){
            EnsureRig();ApplyDeadPose();rig.Fall(Vector3.zero);for(int bit=0;bit<5;bit++)if((CutMask&(1<<bit))!=0)rig.ReleaseLimb(bit,Vector3.zero);rig.Visible(visible);
            isRemote=false;return;
        }
        isRemote=false;ClearReaction(false);rig?.Stop();headSensor.enabled=sensor.enabled=true;
        if(NavMesh.SamplePosition(transform.position,out var sample,5,PedestrianCrowd.ReturnMask)){
            transform.position=sample.position;bool road=IsRoad(sample.position);State=road?Motion.Returning:Motion.Walking;EnableAgent(sample.position,road);
        }else{var p=crowd.District.destinations[Id%crowd.District.destinations.Length];transform.position=p;State=Motion.Walking;EnableAgent(p,false);}
        nextDecision=Time.time+.08f*Id;
    }
    public void Write(BinaryWriter w,bool nearGuest){
        bool pose=nearGuest&&Down;
        byte gesture=Down?(byte)0:reaction;
        Vector3 p=SnapshotPosition;w.Write((byte)((int)State|(gesture<<3)|(pose?128:0)));w.Write(p.x);w.Write(p.y);w.Write(p.z);
        w.Write((ushort)Mathf.RoundToInt(Mathf.Repeat(transform.eulerAngles.y,360)*65535/360));
        w.Write((ushort)Mathf.RoundToInt(Mathf.Repeat(phase,Mathf.PI*2)*65535/(Mathf.PI*2)));
        byte gaitSpeed = (byte)Mathf.Clamp(Mathf.RoundToInt(speed*48),0,235);
        w.Write(Down && impactCue >= 0 ? (byte)(PedestrianImpacts.FirstPackedCue + impactCue) : Response==Reaction.FightBack?(byte)(236+(returnShots&1)):gaitSpeed);
        w.Write((sbyte)Mathf.Clamp(Mathf.RoundToInt(groundOffset*100),-60,60));
        w.Write(Health);
        if(Down){w.Write(guestCarMark);w.Write(hitNumber);w.Write(CutMask);}
        if(pose)rig.WritePose(w,p,State==Motion.GettingUp);
    }
    internal static bool ValidNetworkPosition(Vector3 p,DistrictData map){
        if(!float.IsFinite(p.x)||!float.IsFinite(p.y)||!float.IsFinite(p.z)||
            Mathf.Abs(p.x)>=map.WorldX+80||Mathf.Abs(p.z)>=map.WorldZ+80)return false;
        // Legacy town saves may lack regional grade. A remote page need not
        // be loaded while its host snapshot is decoded.
        if(map.HasTown&&map.ground.regional?.values?.Length is not >0&&
            (Mathf.Abs(p.x)>=map.halfX-3||Mathf.Abs(p.z)>=map.halfZ-3))
            return Mathf.Abs(p.y)<12000;
        float ground=map.ground.Height(p.x,p.z);
        return p.y>ground-8&&p.y<ground+180;
    }

    public bool Read(BinaryReader r,int end){
        if(end-r.BaseStream.Position<20)return false;
        byte bits=r.ReadByte();bool hasPose=(bits&128)!=0;var state=(Motion)(bits&7);
        byte gesture=(byte)((bits>>3)&15);
        if(gesture!=0&&IsDown(state))return false;
        var p=new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
        var yaw=r.ReadUInt16()*360f/65535;var gait=r.ReadUInt16()*(Mathf.PI*2)/65535;
        byte speedOrCue=r.ReadByte();
        int receivedCue=IsDown(state) && speedOrCue>=PedestrianImpacts.FirstPackedCue ? speedOrCue-PedestrianImpacts.FirstPackedCue : -1;
        float v=receivedCue>=0 || gesture==8 ? 0f : speedOrCue/48f;
        groundOffset=r.ReadSByte()*.01f;
        byte health=r.ReadByte();
        if((byte)state>(byte)Motion.Dead||health>MaxHealth||(state==Motion.Dead)!=(health==0)||
            !ValidNetworkPosition(p,crowd.Session.Map))return false;
        bool snap=!isRemote||(netPos-p).sqrMagnitude>36||State!=state;
        if(!isRemote)BeginGuest();
        if(reaction==8&&gesture!=8)rig?.StowImmediately();
        if(gesture==8){
            if(speedOrCue!=236&&speedOrCue!=237)return false;
            byte parity=(byte)(speedOrCue-236);
            if(receivedState&&((reaction==8?returnShots:0)!=parity)){
                var facing=Quaternion.Euler(0,yaw,0)*Vector3.forward;
                var origin=p+Vector3.up*1.4f+facing*.48f;
                crowd.Session.Foot.NpcReport(origin,origin+facing*12);
            }
            returnShots=parity;
        }
        if(gesture!=0&&gesture!=reaction)StartReaction(gesture,p,receivedState);
        reaction=gesture;
        bool down=IsDown(state);
        bool wasDown=Down;
        if(receivedState && state==Motion.GettingUp && State==Motion.Fallen){
            if(visible)crowd.Drops.Landing(p,Id);
            crowd.Feedback.Recover(this,p);
        }
        if(down){
            if(end-r.BaseStream.Position<3)return false;
            byte mark=r.ReadByte(),sequence=r.ReadByte(),cuts=r.ReadByte();
            if(cuts>AllCuts || (cuts!=0&&state!=Motion.Dead))return false;
            CutMask=cuts;
            if(rig!=null){
                if(cuts!=0)rig.SeparateSkin(CutMask);
                rig.HeadDetached=(cuts&HeadCut)!=0;
            }
            if(receivedState&&(!wasDown||sequence!=hitNumber)){
                crowd.Feedback.Impacts.Play(receivedCue,p+Vector3.up*.8f);
                if(Health>0)crowd.Feedback.Sound(PedestrianVoiceBank.Cue.Contact,this,p+Vector3.up*.8f);
                if(mark!=0)crowd.Session.Car.PedestrianContact(mark);
                if(visible)crowd.Drops.Emit(p+Vector3.up*.78f,transform.forward*3.5f);
            }
            hitNumber=sequence;
            impactCue=receivedCue;
        }else if(wasDown)rig?.Stop();
        var prev=netPos;float dt=Time.unscaledTime-latestTime;
        netVelocity=!snap&&dt>.025f?Vector3.ClampMagnitude((p-prev)/dt,5):Vector3.zero;
        netPos=p;netYaw=yaw;netSpeed=v;netPhase=gait;latestTime=Time.unscaledTime;
        if(snap){transform.SetPositionAndRotation(p,Quaternion.Euler(0,yaw,0));phase=gait;}
        Health=health;receivedState=true;State=state;headSensor.enabled=sensor.enabled=state==Motion.Walking||state==Motion.Returning||state==Motion.GettingUp;
        if(hasPose)haveNetPose=true;else if(sensor.enabled)haveNetPose=false;
        if(hasPose){
            if(end-r.BaseStream.Position<11*14)return false;
            if(!visible&&(p-crowd.Session.PlayerPosition).sqrMagnitude<150*150){visible=true;EnsureRig();rig.Visible(true);}
            if(state==Motion.Dead){
                if(deadPose==null){deadPose=new byte[11*14];deadReader=new BinaryReader(new MemoryStream(deadPose,false));}
                if(r.Read(deadPose,0,deadPose.Length)!=deadPose.Length)return false;
                deadOrigin=p;
                if(visible){EnsureRig();ApplyDeadPose();}else haveNetPose=false;
            }else if(!visible){r.BaseStream.Position+=11*14;haveNetPose=false;}else{EnsureRig();rig.ReadPose(r,p);rig.ShowFall();}
        }
        return true;
    }
    void ApplyDeadPose(){
        if(deadReader==null)return;
        deadReader.BaseStream.Position=0;
        rig.ReadPose(deadReader,deadOrigin);rig.ShowFall();haveNetPose=true;
    }
    void RemoteUpdate(){
        if(Down){if(visible&&haveNetPose&&rig!=null)rig.ShowFall();return;}
        float elapsed=Mathf.Clamp(Time.unscaledTime-latestTime,0,.14f);
        float f=1-Mathf.Exp(-16*Time.unscaledDeltaTime);
        transform.position=Vector3.Lerp(transform.position,netPos+netVelocity*elapsed,f);transform.rotation=Quaternion.Slerp(transform.rotation,Quaternion.Euler(0,netYaw,0),f);
        phase=netPhase+netSpeed*elapsed*Mathf.PI*2/WalkerRig.Stride(netSpeed);speed=netSpeed;Animate();
    }
}



