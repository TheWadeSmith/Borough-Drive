using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

// An officer who has left the cruiser. The host moves the officer along the pedestrian
// navmesh and stores the result in the CareerCase, which the guest receives and renders.
public sealed partial class DriverCareer
{
    internal const byte OfficerChase=1,OfficerArrest=2,OfficerCover=3,OfficerWindow=4,OfficerReturn=5,OfficerSearch=6,OfficerStand=7;
    const float OfficerRun=4.9f,OfficerBrisk=3.2f,OfficerWalk=2.1f,FootChaseRange=80;
    sealed class Officer {
        public Transform body;public WalkerRig rig;public int outfit;public float gait,speed;public Vector3 shown;
        public readonly List<Vector3> path=new();public int next;public float repath,approach;public Vector3 pathGoal;
    }
    readonly Dictionary<string,Officer> officers=new();
    readonly NavMeshPath officerPath=new();
    Officer OfficerFor(string key){if(!officers.TryGetValue(key,out var o))officers[key]=o=new Officer();return o;}
    void DropOfficer(string key){
        if(!officers.TryGetValue(key,out var o))return;
        // Leave physics now, not at the end of the frame, so later rays in the same shot pass through.
        if(o.body){o.body.gameObject.SetActive(false);Destroy(o.body.gameObject);}officers.Remove(key);
    }
    void ReleaseOfficers(){foreach(var key in new List<string>(officers.Keys))DropOfficer(key);}
    internal bool OnFoot(string key)=>key==owner?session.Foot.Mode==DriverMode.Walking:session.Link.Friend.mode==DriverMode.Walking;
    Quaternion VehicleRotation(string key)=>key==owner?session.Car.transform.rotation:session.Link.LastVehicle.rotation;
    Vector3 OnGround(Vector3 p){p.y=session.Map.ground.Height(p.x,p.z);return p;}
    void OfficerOut(CareerCase c,Patrol u,Vector3 toward,string caption){
        if(c.officerOut||u==null)return;
        session.Traffic.GuidePatrol(u.slot,u.root.position,u.root.eulerAngles.y,0);
        if(session.Traffic.SpeedAt(u.slot)>.8f||session.Traffic.RecoveringPatrol(u.slot))return;
        float side=Vector3.Dot(u.root.right,toward-u.root.position)>0?1.5f:-1.5f;
        c.officerOutfitPlusOne=session.Traffic.DriverOutfit(u.slot)+1;
        c.officerOut=true;c.cruiserWreck=false;c.officerWounds=0;c.officerAt=OnGround(u.root.TransformPoint(new Vector3(side,0,.2f)));c.stationary=0;OfficerFor(c.target).approach=0;
        if(caption!=null)c.Announce(caption,"final");
    }
    Vector3 CruiserDoor(Patrol u)=>OnGround(u.root.TransformPoint(new Vector3(-1.5f,0,.2f)));
    // Advance along the pedestrian navmesh. Without a path, take a direct step only if nothing solid is in the way.
    float OfficerStep(string key,CareerCase c,Vector3 goal,float speed,float dt){
        var o=OfficerFor(key);o.repath-=dt;
        if(o.repath<=0||(goal-o.pathGoal).sqrMagnitude>4){
            o.repath=.5f;o.pathGoal=goal;o.path.Clear();o.next=0;
            if(NavMesh.SamplePosition(c.officerAt,out var from,3,PedestrianCrowd.ReturnMask)&&NavMesh.SamplePosition(goal,out var to,4,PedestrianCrowd.ReturnMask)&&
                NavMesh.CalculatePath(from.position,to.position,PedestrianCrowd.ReturnMask,officerPath)&&officerPath.status!=NavMeshPathStatus.PathInvalid){
                o.path.AddRange(officerPath.corners);o.path.Add(goal);o.next=1;
            }
        }
        var aim=goal;
        while(o.next<o.path.Count-1&&CareerStreets.Flat(o.path[o.next]-c.officerAt).sqrMagnitude<.2f)o.next++;
        if(o.next<o.path.Count)aim=o.path[o.next];
        var step=OnGround(Vector3.MoveTowards(c.officerAt,aim,speed*dt));
        if(o.path.Count==0&&Physics.Linecast(c.officerAt+Vector3.up,step+Vector3.up,1,QueryTriggerInteraction.Ignore))return Vector3.Distance(c.officerAt,goal);
        c.officerAt=step;return Vector3.Distance(step,goal);
    }
    // Walk back and get in. Returns true once the officer is inside.
    bool OfficerToCruiser(string key,CareerCase c,Patrol u,float speed,float dt){
        c.officerTask=OfficerReturn;c.officerArmed=false;
        if(u==null)return false;
        session.Traffic.GuidePatrol(u.slot,u.root.position,u.root.eulerAngles.y,0);
        var door=CruiserDoor(u);if(Vector3.Distance(c.officerAt,door)>12)speed=Mathf.Max(speed,OfficerBrisk);
        if(OfficerStep(key,c,door,speed,dt)>1.3f)return false;
        c.officerOut=false;c.cruiserWreck=false;c.officerTask=0;OfficerFor(key).path.Clear();return true;
    }
    void OfficerAtStop(string key,CareerCase c,Patrol u,Vector3 pos,float speed,float dt){
        if(speed>3||Vector3.Distance(c.officerAt,pos)>FootChaseRange){OfficerToCruiser(key,c,u,OfficerRun,dt);return;}
        var window=OnGround(pos+VehicleRotation(key)*new Vector3(-1.75f,0,.3f));
        // If the window cannot be reached, speak from where the officer stands rather than holding the driver indefinitely.
        var o=OfficerFor(key);o.approach+=dt;
        float pace=Vector3.Distance(c.officerAt,window)>12?OfficerBrisk:OfficerWalk;
        c.officerTask=OfficerStep(key,c,window,pace,dt)<1.2f||o.approach>20?OfficerWindow:OfficerArrest;
    }
    void OfficerInPursuit(string key,CareerCase c,Patrol u,Vector3 pos,float speed,bool sight,float dt){
        bool onFoot=OnFoot(key),held=!onFoot&&speed<1;
        if(!c.officerOut){
            if(u==null)return;
            var known=sight?pos:c.lastSeen;float carRange=Vector3.Distance(c.cruiser,known);
            if(c.state!=CareerHeat.Search&&sight&&carRange<30&&(onFoot||held))
                OfficerOut(c,u,pos,onFoot?"Officer on foot · Stop · Surrender to end the chase":"Officer approaching · Stay in the car · Surrender to end the chase");
            else if(carRange<70&&(u.noCloser>6||u.roadEnd))
                // The cruiser can get no closer: continue on foot, toward the last sighting when contact is lost.
                OfficerOut(c,u,known,c.state==CareerHeat.Search?"Search · Officer searching on foot":"Officer on foot · Stop · Surrender to end the chase");
            if(!c.officerOut)return;
        }
        float range=Vector3.Distance(c.officerAt,pos),believed=Vector3.Distance(c.officerAt,sight?pos:c.lastSeen);
        // A suspect who drives off, or one too far to chase on foot, is followed by car.
        if(u!=null&&!c.cruiserWreck&&(!onFoot&&speed>4&&range>15||believed>FootChaseRange)){OfficerToCruiser(key,c,u,OfficerRun,dt);return;}
        if(c.state==CareerHeat.Search){
            c.officerTask=OfficerSearch;OfficerStep(key,c,c.lastSeen,OfficerWalk,dt);c.stationary=0;return;
        }
        if(Armed(c)&&range>12&&u!=null&&Vector3.Distance(u.root.position,c.officerAt)<20){
            // Use the cruiser as cover while an armed suspect is at range.
            c.officerTask=OfficerCover;
            var away=CareerStreets.Flat(u.root.position-pos).normalized;
            OfficerStep(key,c,OnGround(u.root.position+new Vector3(away.x,0,away.y)*2.3f),OfficerRun,dt);
        }else{
            // Without sight, head for the last confirmed sighting, not the suspect's true position.
            var seen=sight?pos:c.lastSeen;var toward=seen-c.officerAt;toward.y=0;
            var goal=onFoot||!sight?seen:seen-toward.normalized*2.1f;
            c.officerTask=range<6&&speed<1?OfficerArrest:OfficerChase;
            OfficerStep(key,c,goal,range>5||speed>1?OfficerRun:OfficerWalk,dt);
        }
        // Caught: hold the suspect within reach briefly.
        float reach=onFoot?1.7f:3.2f;range=Vector3.Distance(c.officerAt,pos);
        if(range<reach&&speed<(onFoot?2.4f:1)){c.stationary+=dt;if(c.stationary>=(onFoot?1:2))Resolve(key,true,"Captured · "+c.reason);}
        else c.stationary=0;
    }
    void OfficerAfterOutcome(string key,CareerCase c,float dt){
        Patrol u=null;
        if(session.Traffic.PatrolAvailable(c.patrolSlot))u=Unit(key,c.patrolSlot);
        if(u!=null){
            c.cruiser=u.root.position;c.heading=u.root.eulerAngles.y;
            if(c.cruiserWreck&&Vector3.Distance(c.cruiser,c.officerAt)>10){Move(u,ref c.cruiser,ref c.heading,c.officerAt,8,dt);c.officerTask=OfficerStand;return;}
            if(OfficerToCruiser(key,c,u,OfficerWalk,dt)){DropUnit(key);c.patrolSlot=-1;}
            return;
        }
        // Without a car, stay at the scene until the player has moved on.
        c.officerTask=OfficerStand;c.officerArmed=false;
        bool Away(Vector3 player)=>Vector3.Distance(player,c.officerAt)>70&&!Sight(player+Vector3.up*1.6f,c.officerAt+Vector3.up);
        if(Away(session.PlayerPosition)&&(!session.Link.Together||Away(session.Link.Friend.position))){
            c.officerOut=false;c.officerTask=0;DropUnit(key);c.patrolSlot=-1;
        }
    }
    internal const string PersonShotReason="Person shot",OfficerDownReason="Officer down";
    static bool Armed(CareerCase c)=>c.reason==PersonShotReason||c.reason==OfficerDownReason||Time.time<c.returnFireUntil;
    // Host only. Bullets wound the officer on foot; a lethal wound, a vehicle strike or a blast brings them down.
    internal bool OfficerShot(string key,Vector3 direction,int damage,bool peer){
        if(!OfficerExposed(key,out var c))return false;
        c.officerWounds+=Mathf.Max(0,damage);
        if(c.officerWounds>=CityWalker.MaxHealth)OfficerDown(key,c,peer,body=>body.FirearmImpact(direction,CityWalker.MaxHealth));
        return true;
    }
    // Faster than a pedestrian's 1.2 m/s, so an officer brushing a car that creeps away from a stop stays up.
    const float OfficerStrike=3;
    internal void OfficerStruck(string key,Vector3 velocity,Transform vehicle,bool peer){
        if(velocity.sqrMagnitude>OfficerStrike*OfficerStrike&&OfficerExposed(key,out var c))OfficerDown(key,c,peer,body=>body.Impact(velocity,vehicle));
    }
    internal void BlastOfficers(Vector3 center,float radius,bool peer){
        for(int i=0;i<shift.cases.Count;i++){
            string key=shift.cases[i].target;
            if(!OfficerExposed(key,out var c))continue;
            var offset=officers[key].body.position+Vector3.up*.95f-center;
            if(offset.sqrMagnitude>=radius*radius||Physics.Linecast(center,center+offset,(1<<0)|(1<<2),QueryTriggerInteraction.Ignore))continue;
            float strength=1-Mathf.Clamp01(offset.magnitude/radius);
            OfficerDown(key,c,peer,body=>body.BlastImpact(offset,strength));
        }
    }
    bool OfficerExposed(string key,out CareerCase c){
        c=null;if(!Active||Guest||shift.closed||!officers.TryGetValue(key,out var o)||!o.body)return false;
        c=shift.cases.Find(x=>x.target==key);return c!=null&&c.officerOut;
    }
    // The officer's body becomes an ordinary pedestrian body, so the crowd's ragdoll, death, guest snapshots
    // and clean-up apply. The cruiser stays parked and empty; the case escalates instead of ending in an arrest.
    void OfficerDown(string key,CareerCase c,bool peer,System.Action<CityWalker> fall){
        var o=officers[key];var at=o.body.position;
        var body=session.Crowd.ReleaseDriver(at,o.body.eulerAngles.y,o.outfit,at,officer:true);
        if(body){body.CarryWounds(c.officerWounds);fall(body);}
        // A replacement unit already driving to an officer whose cruiser was wrecked carries on.
        if(!c.cruiserWreck&&c.patrolSlot>=0){session.Traffic.LeaveCruiser(c.patrolSlot);DropUnit(key);c.patrolSlot=-1;}
        c.officerOut=c.officerArmed=c.cruiserWreck=false;c.officerTask=0;c.officerWounds=0;c.stationary=0;
        DropOfficer(key);
        OfficerAttacked(peer?guest:owner,at);
    }
    void OfficerAttacked(string key,Vector3 at){
        if(string.IsNullOrEmpty(key))return;
        var c=shift.Case(key);
        if(c.state==CareerHeat.Clear){c.id=++shift.serial;c.shotSerial=0;c.incident=at;}
        c.lastSeen=Position(key);c.lost=0;c.severity=3;c.identified=true;c.reason=OfficerDownReason;
        // Chase calls backup on the next tick once a pursuit has run this long.
        if(c.state!=CareerHeat.Backup){c.state=CareerHeat.Pursuit;c.phase=Mathf.Max(c.phase,18);}
        c.stationary=0;c.nextShot=Time.time;c.settled=c.cooperating=c.final=false;
        c.Announce("Officer down · Armed pursuit · Stop to surrender","flight");
        shift.Account(key).offers.Clear();RequestEarlyExit(key);Save();
    }
    void PresentOfficer(CareerCase c){
        string key=c.target;
        if(!c.officerOut||shift.closed){DropOfficer(key);return;}
        var o=OfficerFor(key);
        int count=session.Crowd.Outfits.Length;
        bool recorded=c.officerOutfitPlusOne>0&&c.officerOutfitPlusOne<=count;
        if(!o.body){
            o.body=new GameObject("Arresting officer").transform;o.body.SetParent(transform,false);
            o.outfit=c.patrolSlot>=0&&c.patrolSlot<session.Traffic.Count?session.Traffic.DriverOutfit(c.patrolSlot):0;
            o.shown=c.officerAt;o.body.position=o.shown;
            OfficerTarget.Attach(o.body.gameObject,this,key);
        }
        // A guest can receive consecutive on-foot records without seeing the intervening boarding.
        if(recorded&&o.outfit!=c.officerOutfitPlusOne-1){
            o.rig?.RemoveDriver();o.rig=null;o.outfit=c.officerOutfitPlusOne-1;
        }
        if(o.rig==null){
            o.rig=new WalkerRig(o.body,session.Crowd.Outfits[o.outfit]);
            o.rig.SetOfficerUniform(true);
        }
        float dt=Time.deltaTime;var before=o.shown;float gap=Vector3.Distance(o.shown,c.officerAt);
        // The guest receives positions a few times a second; ease toward them.
        o.shown=gap>12?c.officerAt:Vector3.MoveTowards(o.shown,c.officerAt,Mathf.Max(OfficerRun*1.3f,gap*5)*dt);
        o.body.position=o.shown;
        var moved=Vector3.ProjectOnPlane(o.shown-before,Vector3.up);
        o.speed=Mathf.MoveTowards(o.speed,dt>0?moved.magnitude/dt:0,dt*20);
        var target=key==LocalKey?session.PlayerPosition:session.Link.Friend.position;var look=Vector3.ProjectOnPlane(target-o.shown,Vector3.up);
        bool facesSuspect=c.officerArmed||c.officerTask==OfficerArrest||c.officerTask==OfficerWindow||c.officerTask==OfficerCover||o.speed<.3f;
        var face=facesSuspect&&c.officerTask!=OfficerReturn&&c.officerTask!=OfficerStand?look:moved;
        if(face.sqrMagnitude>.0004f)o.body.rotation=Quaternion.Slerp(o.body.rotation,Quaternion.LookRotation(face),Mathf.Clamp01(dt*10));
        o.gait+=o.speed*dt*(2*Mathf.PI/WalkerRig.Stride(Mathf.Max(o.speed,.5f)));
        o.rig.Walk(o.gait,o.speed,0,true,0,o.body.InverseTransformDirection(moved.sqrMagnitude>0?moved.normalized:Vector3.zero));
        o.rig.Sidearm(c.officerArmed,c.officerArmed,false,(target+Vector3.up-(o.shown+Vector3.up*1.4f)).normalized,0);
    }
}
