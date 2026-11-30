using System;
using System.Collections.Generic;
using UnityEngine;

public sealed partial class DriverCareer
{
    sealed class Patrol {
        public Transform root;public GameObject red,blue;public int slot;
        public Transform officer;public WalkerRig uniform;public int shotSerial;
        public List<Vector3> path;public int next,patrolIndex;
        public float repath,stalled;
    }
    readonly Dictionary<string,Patrol> patrols=new();
    AudioSource voice,effects;int audioPriority;
    readonly Dictionary<string,int> heard=new();
    readonly Dictionary<string,AudioClip[]> audioBank=new();
    static readonly string[] cues={"signal","final","release","flight","call","investigate","thanks","exit","pickup","delivered","ack","clear","siren"};
    void InitAudio(){
        voice=DriveSound.Source(gameObject,DriveSound.Bus.Voices);effects=DriveSound.Source(gameObject,DriveSound.Bus.Effects);
        foreach(string c in cues)audioBank[c]=new[]{Resources.Load<AudioClip>("CareerAudio/"+c+"0"),Resources.Load<AudioClip>("CareerAudio/"+c+"1")};
    }
    void Play(string cue,int priority){
        if(!audioBank.TryGetValue(cue,out var choices))return;
        var src=cue=="siren"?effects:voice;
        if(src==voice&&voice.isPlaying&&priority<audioPriority)return;
        var clip=choices[UnityEngine.Random.Range(0,choices.Length)];if(!clip)return;
        if(src==voice)audioPriority=priority;
        src.clip=clip;src.Play();
    }
    void SayLocal(string key,string cue,int priority){if(key==owner)Play(cue,priority);}
    void ResetPoliceMap(){ReleaseUnits();heard.Clear();}
    void ReleaseUnits(){
        foreach(var p in patrols.Values)Release(p);
        patrols.Clear();
    }
    void Release(Patrol p){
        if(session&&session.Traffic&&session.Traffic.VehicleTransform(p.slot)==p.root){session.Traffic.OfficerOutside(p.slot,false);if(!Guest)session.Traffic.ReleasePatrol(p.slot);}
        if(p.red)Destroy(p.red);if(p.blue)Destroy(p.blue);if(p.officer)Destroy(p.officer.gameObject);
    }
    void DropUnit(string key){
        if(patrols.TryGetValue(key,out var p)){Release(p);patrols.Remove(key);}
    }
    Patrol Unit(string key,int slot){
        if(patrols.TryGetValue(key,out var p)){
            if(p.slot==slot&&p.root==session.Traffic.VehicleTransform(slot))return p;
            DropUnit(key);
        }
        var root=session.Traffic.VehicleTransform(slot);if(!root)return null;
        p=new Patrol{root=root,slot=slot};
        GameObject Piece(string name,Vector3 at,Vector3 scale,Color color){
            var o=GameObject.CreatePrimitive(PrimitiveType.Cube);o.name=name;o.transform.SetParent(p.root,false);
            var shape=o.GetComponent<Collider>();shape.enabled=false;Destroy(shape);o.transform.localPosition=at;o.transform.localScale=scale;
            var m=o.GetComponent<Renderer>().material;m.color=color;m.EnableKeyword("_EMISSION");m.SetColor("_EmissionColor",color*2);return o;
        }
        p.red=Piece("Red beacon",new Vector3(-.31f,1.66f,-.05f),new Vector3(.54f,.15f,.25f),Color.red);
        p.blue=Piece("Blue beacon",new Vector3(.31f,1.66f,-.05f),new Vector3(.54f,.15f,.25f),new Color(.1f,.36f,1));

        patrols[key]=p;return p;
    }
    internal void ReportImpact(string driver,Vector3 at,float severity,bool responsible){
        if(!Active||shift.closed||Guest||!responsible||severity<3.5f||!Driving(driver))return;
        var c=shift.Case(driver);
        bool rider=false;
        foreach(var a in shift.accounts)foreach(var j in a.jobs)if(j.ride&&j.aboard&&VehicleOwner(j,a)==driver){j.rough|=severity>=5;rider|=WillReport(j.customer,session.Location.key);}
        if(severity<5)return;
        ConsiderReport(c,at,severity>=13?7:severity>=8?3.5f:2,1,severity>=13?3:1,"collision",rider);
    }
    internal static bool WillReport(int id,ulong district){
        uint hash=unchecked(((uint)id+1)*2654435761u^(uint)district);
        hash^=hash>>16;return hash%100<34;
    }
    void ConsiderReport(CareerCase c,Vector3 at,float weight,int kind,int severity,string reason,bool rider=false){
        if(c.state!=CareerHeat.Clear)return;
        float age=Time.time-c.lastIncidentAt;
        if(c.lastIncidentKind==kind&&age<.9f&&(at-c.lastIncidentPoint).sqrMagnitude<36)return;
        c.pressure=Mathf.Max(0,c.pressure-Mathf.Max(0,age)*.24f)+weight;
        c.pressure=Mathf.Min(c.pressure,12);c.lastIncidentAt=Time.time;c.lastIncidentPoint=at;c.lastIncidentKind=kind;
        int police=session.Traffic.FindPatrol(at);var unit=session.Traffic.VehicleTransform(police);
        bool observed=unit&&(unit.position-at).sqrMagnitude<38*38&&
            ((unit.position-at).sqrMagnitude<9*9||Vector3.Dot(unit.forward,(at-unit.position).normalized)>-.3f)&&Sight(unit.position+Vector3.up*1.8f,at+Vector3.up);
        if(c.pressure<(observed?4:6))return;
        CityWalker caller=null,listener=null;int witnesses=0;
        foreach(var w in session.Crowd.people){
            if(!w||!w.isActiveAndEnabled||!w.CanReact)continue;
            var delta=at+Vector3.up-w.HeadCenter;
            if(delta.sqrMagnitude>32*32)continue;
            bool visible=Vector3.Dot(w.transform.forward,delta.normalized)>=-.22f&&Sight(w.HeadCenter,at+Vector3.up);
            if(!visible){
                if(!listener&&weight>=3&&delta.sqrMagnitude<16*16&&WillReport(w.Id,session.Location.key))listener=w;
                continue;
            }
            witnesses++;
            if(!caller&&WillReport(w.Id,session.Location.key))caller=w;
        }
        bool riderCalls=rider;
        bool identified=observed||caller||riderCalls;
        if(!identified&&!listener)return;
        var reporter=caller?caller:listener;
        c.caller=!observed&&reporter?reporter.Id:-1;
        if(!observed&&reporter)reporter.CareerCall(at);
        BeginReport(c,at,severity,identified?Mathf.Max(1,witnesses):0,identified?0:1,(observed?"Officer witnessed ":"Reported ")+reason);
        if(observed)c.Announce("Dispatch · Officer witnessed "+reason,"investigate");
    }
    static bool Sight(Vector3 from,Vector3 to){
        Vector3 d=to-from;
        return !Physics.Raycast(from,d.normalized,Mathf.Max(0,d.magnitude-2.8f),~0,QueryTriggerInteraction.Ignore);
    }
    internal void BeginReport(CareerCase c,Vector3 at,int severity,int seen,int audible,string reason){
        if(seen+audible==0)return;
        if(c.state==CareerHeat.Investigate&&c.sinceIncident<5&&Vector3.Distance(at,c.incident)<9){
            c.witnesses=Mathf.Max(c.witnesses,seen+audible);
            if(seen>0&&!c.identified){c.identified=true;c.Announce("Dispatch · Vehicle identified by witness","call");}
            return;
        }
        if(c.state!=CareerHeat.Clear)return;
        c.cruiserWreck=c.backupWreck=false;c.shotSerial=0;c.returnFireUntil=0;
        c.id=++shift.serial;c.incident=at;c.severity=severity;c.identified=seen>0;c.witnesses=seen+audible;c.reason=reason;
        c.state=CareerHeat.Investigate;c.phase=c.opportunity=c.stationary=c.sinceIncident=c.lost=0;c.final=c.settled=c.cooperating=false;
        c.Announce(c.identified?"Witness calling · vehicle identified":"Witness calling · location only",c.identified?"call":"investigate");
    }
    internal void Attack(Vector3 at,Transform source,StreetEvent trigger){
        if(!Active||Guest||shift.closed||!source)return;
        string key=source==session.Link.Peer?.Avatar||source==session.Link.Peer?.transform?guest:
            source==session.Car.transform||source==session.Foot.Avatar?owner:null;
        if(string.IsNullOrEmpty(key))return;var c=shift.Case(key);
        ConsiderReport(c,at,trigger==StreetEvent.Gunfire?3:2,2+(int)trigger,2,trigger==StreetEvent.Gunfire?"gunfire":"assault");
    }
    internal void PersonShot(bool peer){
        if(!Active||shift.closed||Guest)return;
        var key=peer?guest:owner;if(string.IsNullOrEmpty(key))return;
        var c=shift.Case(key);var at=Position(key);
        c.lastSeen=at;c.lost=0;c.returnFireUntil=Time.time+2.2f;c.severity=3;c.identified=true;
        if(c.state==CareerHeat.Pursuit||c.state==CareerHeat.Backup)return;
        if(c.state==CareerHeat.Clear){c.id=++shift.serial;c.shotSerial=0;}
        c.reason="Person shot";c.state=CareerHeat.Pursuit;c.phase=c.stationary=0;c.nextShot=Time.time;
        c.settled=c.cooperating=c.final=c.cruiserWreck=false;c.incident=at;
        c.Announce("Armed pursuit · Person shot · Stop to surrender","flight");
        shift.Account(key).offers.Clear();RequestEarlyExit(key);Save();
    }
    Vector3 RoadSpawn(Vector3 near,float distance){
        CareerStreets.Stop best=null;float score=float.MaxValue;
        foreach(var stop in streets.curbs){
            float d=Mathf.Abs(Vector3.Distance(stop.curb,near)-distance);if(d<score){score=d;best=stop;}
        }
        var r=streets.Road(CareerStreets.Flat(best==null?near:best.curb));return streets.Ground(r.pos)+Vector3.up*.22f;
    }
    static bool EntersVehicleSpace(Vector3 from,Vector3 to,Vector3 vehicle){
        if(Mathf.Abs(vehicle.y-from.y)>3.5f)return false;
        var start=CareerStreets.Flat(from-vehicle);
        var step=CareerStreets.Flat(to-from);
        // Allow a unit already inside the clearance radius to move out of it.
        float approach=Vector2.Dot(start,step);
        if(approach>=0||step.sqrMagnitude<.000001f)return false;
        var closest=start+step*Mathf.Clamp01(-approach/step.sqrMagnitude);
        return closest.sqrMagnitude<8f*8f;
    }
    void Move(Patrol p,ref Vector3 pos,ref float yaw,Vector3 dest,float speed,float dt){
        pos=p.root.position;yaw=p.root.eulerAngles.y;p.repath-=dt;
        if(p.path==null||p.repath<=0){p.path=streets.Route(pos,dest);p.next=1;p.repath=2;}
        Vector3 next=pos;
        if(p.path!=null){
            while(p.next<p.path.Count&&CareerStreets.Flat(p.path[p.next]-pos).sqrMagnitude<5)p.next++;
            if(p.next<p.path.Count)next=p.path[p.next];
        }
        var delta=Vector3.ProjectOnPlane(next-pos,Vector3.up);
        if(delta.sqrMagnitude>.2f)yaw=Mathf.Atan2(delta.x,delta.z)*Mathf.Rad2Deg;
        if(EntersVehicleSpace(pos,pos+delta.normalized,session.Car.transform.position)||
            session.Link.Together&&EntersVehicleSpace(pos,pos+delta.normalized,session.Link.LastVehicle.position))speed=0;
        session.Traffic.GuidePatrol(p.slot,next,yaw,delta.sqrMagnitude>.2f?speed:0);
    }
    readonly RaycastHit[] corridorHits=new RaycastHit[20];
    bool Blocked(string key){
        Vector3 p=Position(key);Quaternion q=key==owner?session.Car.transform.rotation:session.Link.LastVehicle.rotation;
        Vector3 f=q*Vector3.forward;
        int hits=Physics.SphereCastNonAlloc(p+Vector3.up*1.06f+f*2.7f,.54f,f,corridorHits,10,~0,QueryTriggerInteraction.Ignore);
        for(int i=0;i<hits;i++){
            var hit=corridorHits[i];if(!hit.collider||hit.normal.y>.58f)continue;
            if(hit.collider.transform.IsChildOf(key==owner?session.Car.transform:session.Link.Peer.transform))continue;
            return true;
        }return false;
    }
    ushort peerCollision;
    void TickPolice(string key,float dt){
        var c=shift.Case(key);var pos=Position(key);float speed=Speed(key);
        if(key!=owner){
            var peer=session.Link.Friend;
            if(peer.collision!=peerCollision){peerCollision=peer.collision;ReportImpact(key,pos,peer.impact,true);}
        }
        c.sinceIncident+=dt;c.phase+=dt;
        if(c.state==CareerHeat.Clear){
            int routine=session.Traffic.FindPatrol(pos);
            var tr=session.Traffic.VehicleTransform(routine);
            c.cruiser=tr?tr.position:default;c.heading=tr?tr.eulerAngles.y:0;
            return;
        }
        if(!session.Traffic.PatrolAvailable(c.patrolSlot)||!patrols.ContainsKey(key)){
            DropUnit(key);c.patrolSlot=session.Traffic.DispatchPatrol(pos);
        }
        if(c.patrolSlot<0){if(c.phase>40)Resolve(key,false,"No patrol available");return;}
        var u=Unit(key,c.patrolSlot);
        c.cruiser=u.root.position;c.heading=u.root.eulerAngles.y;
        session.Traffic.GuidePatrol(u.slot,c.cruiser,c.heading,0);
        if(c.state==CareerHeat.Investigate){
            Move(u,ref c.cruiser,ref c.heading,c.incident,10,dt);
            if(c.identified&&c.phase>=2&&Vector3.Distance(c.cruiser,pos)<75){
                c.state=CareerHeat.Signal;c.phase=0;c.finalPosition=pos;c.previousSpeed=speed;
                c.Announce("Your vehicle · "+c.reason+" · Pull over when safe","signal");
            }else if(c.phase>40)Resolve(key,false,"Investigation closed");
        }else if(c.state==CareerHeat.Signal||c.state==CareerHeat.Roadside){
            if(Vector3.Distance(c.cruiser,pos)>9)Move(u,ref c.cruiser,ref c.heading,pos,11,dt);
            bool blocked=Blocked(key);bool brake=key==owner?session.Car.Braking:session.Link.LastVehicle.brake;
            ObserveStop(key,c,pos,speed,brake,blocked,dt);
        }else{
            bool sight=Vector3.Distance(c.cruiser,pos)<72&&Sight(c.cruiser+Vector3.up*1.4f,pos+Vector3.up);
            if(sight){c.lastSeen=pos;c.lost=0;session.Traffic.CareerYield(c.cruiser,c.heading);}else c.lost+=dt;
            Move(u,ref c.cruiser,ref c.heading,sight?pos:c.lastSeen,c.state==CareerHeat.Search?8:19,dt);
            if(c.state==CareerHeat.Search){
                if(sight){c.state=CareerHeat.Pursuit;c.phase=0;c.Announce("Pursuit · Vehicle sighted","flight");}
                else if(c.phase>=18)Resolve(key,false,"All clear · Search ended");
            }else if(c.lost>=6&&(Vector3.Distance(c.cruiser,c.lastSeen)<60||c.lost>35)){c.state=CareerHeat.Search;DropUnit(key+"-backup");c.backupSlot=-1;c.officerOut=false;c.phase=0;c.Announce("Search · Police lost contact","investigate");}
            else{
                if(c.state==CareerHeat.Pursuit&&session.Traffic.FindPatrol(pos)>=0&&c.phase>=18&&c.severity>=2&&!shift.cases.Exists(other=>other!=c&&other.state>=CareerHeat.Signal)){c.state=CareerHeat.Backup;c.backupSlot=session.Traffic.FindPatrol(pos);c.Announce("Pursuit · Backup responding","flight");}
                if(c.state==CareerHeat.Backup){
                    if(session.Traffic.PatrolAvailable(c.backupSlot)){
                        var spare=Unit(key+"-backup",c.backupSlot);
                        Move(spare,ref c.backup,ref c.backupHeading,c.lastSeen,17,dt);
                    }else{DropUnit(key+"-backup");c.backupSlot=-1;c.state=CareerHeat.Pursuit;}
                }
                float range=Vector3.Distance(c.cruiser,pos);
                if(sight&&range<52&&Time.time>=c.nextShot&&(speed>1||!c.officerOut||Time.time<c.returnFireUntil)){
                    c.nextShot=Time.time+1.8f;
                    var start=c.officerOut?c.officerAt+Vector3.up*1.4f:c.cruiser+Vector3.up*1.85f;
                    if(session.Foot.PatrolShot(key!=owner,start,pos+Vector3.up,u.root.GetComponent<Collider>())){
                        c.shotSerial++;c.shotStart=start;c.shotEnd=pos+Vector3.up;
                    }
                }
                if(sight&&range<16&&speed<1){
                    session.Traffic.GuidePatrol(u.slot,c.cruiser,c.heading,0);
                    if(!c.officerOut){c.officerAt=u.root.TransformPoint(new Vector3(-1.5f,0,0));c.officerOut=true;}
                    var goal=Vector3.MoveTowards(c.officerAt,pos,3.8f*dt);
                    if(!Physics.Linecast(c.officerAt+Vector3.up,goal+Vector3.up,1,QueryTriggerInteraction.Ignore)){
                        goal.y=session.Map.ground.Height(goal.x,goal.z);c.officerAt=goal;
                    }
                    c.stationary+=dt;
                    if(c.stationary>=2&&(c.officerAt-pos).sqrMagnitude<10)Resolve(key,true,"Captured · "+c.reason);
                }else{c.officerOut=false;c.stationary=0;}
            }
        }
        c.previousSpeed=speed;
    }
    void RequestEarlyExit(string driver){
        foreach(var account in shift.accounts)foreach(var job in account.jobs){
            if(!job.ride||!job.aboard||job.scared||VehicleOwner(job,account)!=driver)continue;
            job.scared=true;
            account.Note("Passenger · Please let me out at the next safe curb.");
        }
    }
    internal void ObserveStop(string key,CareerCase c,Vector3 pos,float speed,bool braking,bool blocked,float dt){
        bool yielding=speed<1.1f||((braking||blocked)&&speed<4.2f)||braking&&speed<c.previousSpeed;
        if(yielding&&!c.cooperating){c.cooperating=true;c.Announce("Stop acknowledged · Job timers paused","ack");}
        if(speed<.65f)c.stationary+=dt;else c.stationary=0;
        if(c.state==CareerHeat.Signal&&c.stationary>=2){c.state=CareerHeat.Roadside;c.phase=0;c.Announce("Roadside stop · Hold here · "+c.reason,"ack");}
        if(c.state==CareerHeat.Roadside&&speed<1&&c.phase>=12){Resolve(key,true,c.warnings==0&&c.severity==1?"Warning · Drive safely":"Citation · "+c.reason);return;}
        if(yielding||blocked&&speed<6){
            c.opportunity=0;
            if(c.final){
                c.final=false;
                c.Announce(yielding?"Stop acknowledged · Job timers paused":"Traffic ahead · Pull over when safe",yielding?"ack":"signal");
            }
            return;
        }
        if(c.cooperating){c.cooperating=false;c.state=CareerHeat.Signal;c.phase=0;c.Announce("Your vehicle · "+c.reason+" · Pull over when safe","signal");}
        c.opportunity+=dt;
        if(!c.final&&c.opportunity>=3){c.final=true;c.opportunity=0;c.finalPosition=pos;c.Announce("Final warning · Clear road · Pull over now","final");return;}
        if(c.final&&c.opportunity>=2.5f&&speed>3&&Vector3.Distance(c.finalPosition,pos)>7){
            c.state=CareerHeat.Pursuit;c.phase=c.lost=c.stationary=0;c.cooperating=false;c.lastSeen=pos;c.severity=Mathf.Max(2,c.severity);
            c.Announce("Pursuit · Failed to stop","flight");shift.Account(key).offers.Clear();
            RequestEarlyExit(key);
            Save();
        }
    }
    internal void Resolve(string key,bool enforcement,string label){
        var c=shift.Case(key);if(c.settled)return;
        bool arrest=enforcement&&c.state>=CareerHeat.Pursuit;
        if(enforcement){
            int fine=label.StartsWith("Warning")?0:(c.severity>=2?6500:2500);c.warnings++;
            shift.Account(key).Post(new CareerEntry{label="Police outcome",reason=label,fine=fine});
            if(arrest){label="Arrest · Active jobs ended";shift.Account(key).jobs.Clear();}
        }
        DropUnit(key);DropUnit(key+"-backup");c.patrolSlot=c.backupSlot=-1;c.officerOut=false;
        c.pressure=0;c.state=CareerHeat.Clear;c.cooperating=c.final=false;c.settled=true;c.phase=c.stationary=0;
        c.Announce(label+" · Route restored",enforcement?"release":"clear");
        Offers(shift.Account(key));
        foreach(var a in shift.accounts)foreach(var j in a.jobs)
            if(j.ride&&j.aboard&&!j.scared&&VehicleOwner(j,a)==key)a.Note("Passenger · Thanks for stopping safely.");
        Save();
    }
    void PresentUnit(CareerCase c,string key,int slot,bool backup){
        if(shift.closed||slot<0||c.state==CareerHeat.Clear||backup&&c.state!=CareerHeat.Backup||!session.Traffic.PatrolAvailable(slot)){
            DropUnit(key);return;
        }
        var p=Unit(key,slot);
        bool flash=c.state>=CareerHeat.Signal&&c.state!=CareerHeat.Search;
        bool red=Time.unscaledTime%.48f<.24f;p.red.SetActive(flash&&red);p.blue.SetActive(flash&&!red);
        if(backup)return;
        if(Guest&&c.state>=CareerHeat.Pursuit&&c.state!=CareerHeat.Search&&p.shotSerial!=c.shotSerial&&c.shotSerial!=0)session.Foot.NpcReport(c.shotStart,c.shotEnd);
        p.shotSerial=c.shotSerial;
        session.Traffic.OfficerOutside(slot,c.officerOut);
        if(c.officerOut){
            if(!p.officer){
                p.officer=new GameObject("Arresting officer").transform;p.officer.SetParent(transform,false);
                p.uniform=new WalkerRig(p.officer,session.Crowd.Outfits[session.Traffic.DriverOutfit(slot)]);
            }
            p.officer.gameObject.SetActive(true);p.officer.position=c.officerAt;
            Vector3 toward=Vector3.ProjectOnPlane(Position(c.target)-c.officerAt,Vector3.up);
            if(toward.sqrMagnitude>.02f)p.officer.rotation=Quaternion.LookRotation(toward);
            p.uniform.Walk(Time.time*8,2.4f,0);
        }else if(p.officer)p.officer.gameObject.SetActive(false);
    }
    void PresentPolice(){
        foreach(var c in shift.cases){
            if(c.target!=LocalKey&&!session.Link.Together)continue;
            PresentUnit(c,c.target,c.patrolSlot,false);
            PresentUnit(c,c.target+"-backup",c.backupSlot,true);
            if(heard.TryGetValue(c.target,out int serial)&&serial==c.serial)continue;heard[c.target]=c.serial;
            if(c.serial==0||c.target!=LocalKey&&!InFriendCar(owner)&&Vector3.Distance(c.cruiser,session.PlayerPosition)>45)continue;
            Play(c.cue,c.cue=="signal"||c.cue=="final"||c.cue=="flight"?5:3);if(c.cue=="signal"||c.cue=="flight")Play("siren",3);
        }
    }
}
