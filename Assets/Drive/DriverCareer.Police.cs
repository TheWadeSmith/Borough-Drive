using System;
using System.Collections.Generic;
using UnityEngine;

public sealed partial class DriverCareer
{
    sealed class Patrol {
        public Transform root;public GameObject red,blue;public int slot;public int shotSerial;
        public List<Vector3> path;public int next,patrolIndex;
        // Recovery: seconds spent trying to move without getting anywhere, and what has been tried.
        // noCloser: seconds without getting 2 m closer to the current goal, across recovery attempts.
        public float repath,stalled,reverseUntil,noCloser,bestGap=float.MaxValue;public Vector3 lastMoved,lastGoal;public int recoveries;
        public bool detouring,reenter,roadEnd,recoveringImpact;public Vector3 detour;
    }
    readonly Dictionary<string,Patrol> patrols=new();
    AudioSource voice,effects;int audioPriority;
    readonly Dictionary<string,int> heard=new();
    readonly Dictionary<string,AudioClip[]> audioBank=new();
    static readonly string[] cues={"signal","final","release","flight","call","investigate","thanks","exit","pickup","delivered","ack","clear","siren"};
    internal bool CareerVoicePlaying=>voice&&voice.isPlaying;
    void InitAudio(){
        voice=DriveSound.Source(gameObject,DriveSound.Bus.Voices);effects=DriveSound.Source(gameObject,DriveSound.Bus.Effects);
        voice.priority=64;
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
        patrols.Clear();ReleaseOfficers();
    }
    void Release(Patrol p){
        if(session&&session.Traffic&&session.Traffic.VehicleTransform(p.slot)==p.root){session.Traffic.OfficerOutside(p.slot,false);if(!Guest)session.Traffic.ReleasePatrol(p.slot);}
        if(p.red)Destroy(p.red);if(p.blue)Destroy(p.blue);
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
        p=new Patrol{root=root,slot=slot,lastMoved=root.position};
        GameObject Piece(string name,Vector3 at,Vector3 scale,Color color){
            var o=GameObject.CreatePrimitive(PrimitiveType.Cube);o.name=name;o.transform.SetParent(p.root,false);
            var shape=o.GetComponent<Collider>();shape.enabled=false;Destroy(shape);o.transform.localPosition=at;o.transform.localScale=scale;
            var m=o.GetComponent<Renderer>().material;m.color=color;m.EnableKeyword("_EMISSION");m.SetColor("_EmissionColor",color*2);return o;
        }
        p.red=Piece("Red beacon",new Vector3(-.414f,1.740f,-.399f),new Vector3(.478f,.143f,.300f),Color.red);
        p.blue=Piece("Blue beacon",new Vector3(.414f,1.740f,-.399f),new Vector3(.478f,.143f,.300f),new Color(.1f,.36f,1));

        patrols[key]=p;return p;
    }
    void ApplyCargoImpacts(string driver,float responsible,float innocent)
    {
        if(responsible<=0&&innocent<=0)return;
        bool changed=false;
        foreach(var account in shift.accounts)foreach(var job in account.jobs)
        {
            if(job.ride||!job.aboard||job.district!=session.Location.id||VehicleOwner(job,account)!=driver||job.cargoLoss>=100)continue;
            float factor=CareerEconomy.CargoFactor(job.cargoType);
            job.cargoLoss=Mathf.Min(100,job.cargoLoss+factor*(responsible+innocent*.5f));
            job.blamedCargoLoss=Mathf.Min(100,job.blamedCargoLoss+factor*responsible);
            changed=true;
        }
        if(changed)Save();
    }
    internal void ReportImpact(string driver,Vector3 at,float severity,bool responsible,bool reportCargo=true)
    {
        if(!Active||shift.closed||Guest||severity<CareerEconomy.CargoForgiveDv)return;
        if(reportCargo)
        {
            float basis=CareerEconomy.CargoImpactBasis(severity);
            ApplyCargoImpacts(driver,responsible?basis:0,responsible?0:basis);
        }
        if(!responsible||!Driving(driver))return;
        var c=shift.Case(driver);
        bool rider=false;
        foreach(var a in shift.accounts)foreach(var j in a.jobs)if(j.ride&&j.aboard&&j.district==session.Location.id&&VehicleOwner(j,a)==driver){j.rough|=severity>=5;rider|=WillReport(j.customer,session.Location.key);}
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
        c.reason=PersonShotReason;c.state=CareerHeat.Pursuit;c.phase=c.stationary=0;c.nextShot=Time.time;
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
        bool recovering=session.Traffic.RecoveringPatrol(p.slot);
        if(recovering!=p.recoveringImpact){
            // Plan from the displaced body. A pursuit street need not have a civilian circuit.
            p.path=null;p.recoveringImpact=recovering;
        }
        if(recovering){p.reverseUntil=0;p.stalled=p.noCloser=0;p.lastMoved=pos;}
        float gap=CareerStreets.Flat(dest-pos).magnitude;
        if((pos-p.lastMoved).sqrMagnitude>4||gap<14||speed<=0){p.lastMoved=pos;p.stalled=0;}else p.stalled+=dt;
        if((dest-p.lastGoal).sqrMagnitude>100){p.lastGoal=dest;p.bestGap=gap;p.noCloser=0;}
        if(gap<p.bestGap-2||gap<14){p.bestGap=Mathf.Min(p.bestGap,gap);p.noCloser=0;}else p.noCloser+=dt;
        if(Time.time<p.reverseUntil){
            // Back straight out of whatever holds the nose before trying again.
            session.Traffic.GuidePatrol(p.slot,pos-p.root.forward*3,yaw,-4);return;
        }
        if(p.stalled>3)Recover(p,pos,dest);
        if(p.detouring&&CareerStreets.Flat(p.detour-pos).sqrMagnitude<18*18){p.detouring=false;p.repath=0;}
        if(p.path==null||p.repath<=0){
            p.path=p.detouring?Join(streets.Route(pos,p.detour),streets.Route(p.detour,dest)):streets.Route(pos,dest);p.next=1;p.repath=2;
            // Stop at the kerb when the goal is off the carriageway; the officer continues on foot.
            if(p.path!=null&&p.path.Count>2&&CareerStreets.Flat(p.path[p.path.Count-1]-p.path[p.path.Count-2]).sqrMagnitude>25)p.path.RemoveAt(p.path.Count-1);
        }
        if(p.path==null)p.stalled+=dt*2;
        Vector3 next=pos;
        if(p.path!=null){
            while(p.next<p.path.Count&&CareerStreets.Flat(p.path[p.next]-pos).sqrMagnitude<5)p.next++;
            if(p.next<p.path.Count){
                next=p.path[p.next];
                // Brake on approach and aim into the outgoing road as we reach the junction.
                var approach=CareerStreets.Flat(next-pos);
                if(p.next+1==p.path.Count)
                    speed=Mathf.Min(speed,Mathf.Sqrt(8f*Mathf.Max(0,approach.magnitude-.5f)));
                else if(approach.sqrMagnitude>.01f){
                    var exit=CareerStreets.Flat(p.path[p.next+1]-next);
                    if(exit.sqrMagnitude>.01f){
                        float gapToTurn=approach.magnitude;
                        float turnLimit=Mathf.Lerp(3.2f,speed,Mathf.Clamp01(Vector2.Dot(approach.normalized,exit.normalized)));
                        speed=Mathf.Min(speed,Mathf.Sqrt(turnLimit*turnLimit+2*4f*Mathf.Max(0,gapToTurn-4f)));
                        next=Vector3.MoveTowards(next,p.path[p.next+1],Mathf.Max(0,4f-gapToTurn));
                    }
                }
            }
        }
        p.roadEnd=p.path!=null&&p.next>=p.path.Count&&gap>=14;
        if(p.roadEnd){p.stalled=0;p.lastMoved=pos;}
        var delta=Vector3.ProjectOnPlane(next-pos,Vector3.up);
        if(delta.sqrMagnitude>.2f)yaw=Mathf.Atan2(delta.x,delta.z)*Mathf.Rad2Deg;
        if(EntersVehicleSpace(pos,pos+delta.normalized,session.Car.transform.position)||
            session.Link.Together&&EntersVehicleSpace(pos,pos+delta.normalized,session.Link.LastVehicle.position))speed=0;
        session.Traffic.GuidePatrol(p.slot,next,yaw,delta.sqrMagnitude>.2f?speed:0,p.path!=null);
    }
    static List<Vector3> Join(List<Vector3> a,List<Vector3> b){if(a==null||b==null)return a??b;a.AddRange(b);return a;}
    // A unit that cannot progress reverses, then approaches from beyond the goal, then hands over to a fresh unit.
    void Recover(Patrol p,Vector3 pos,Vector3 dest){
        p.stalled=0;p.lastMoved=pos;p.recoveries++;p.repath=0;
        if(p.recoveries%2==1){p.reverseUntil=Time.time+1.6f;return;}
        var beyond=CareerStreets.Flat(dest)+(CareerStreets.Flat(dest-pos).normalized*45);
        var road=streets.Road(beyond);p.detouring=road.node>=0;p.detour=streets.Ground(road.pos);
        if((p.recoveries>=4||p.noCloser>20)&&CareerStreets.Flat(dest-pos).sqrMagnitude>45*45&&!Sight(session.PlayerPosition+Vector3.up*1.6f,pos+Vector3.up))p.reenter=true;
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
    bool peerCargoStarted;
    uint peerCargoEpoch,peerImpactBasis,peerBumpBasis;
    void SyncPeerCargo(string key,DriverPresence presence)
    {
        if(!peerCargoStarted||peerCargoEpoch!=presence.cargoEpoch)
        {
            peerCargoStarted=true;
            peerCargoEpoch=presence.cargoEpoch;
            peerImpactBasis=presence.cargoImpactBasis;
            peerBumpBasis=presence.cargoBumpBasis;
            peerCollision=presence.collision;
            return;
        }
        uint impact=unchecked(presence.cargoImpactBasis-peerImpactBasis);
        uint bump=unchecked(presence.cargoBumpBasis-peerBumpBasis);
        peerImpactBasis=presence.cargoImpactBasis;
        peerBumpBasis=presence.cargoBumpBasis;
        // The counters wrap naturally. The cap also bounds a bad or discontinuous snapshot.
        ApplyCargoImpacts(key,Math.Min(impact,1000000u)*.01f,Math.Min(bump,1000000u)*.01f);
    }
    void TickPolice(string key,float dt){
        var c=shift.Case(key);var pos=Position(key);float speed=Speed(key);
        if(key!=owner){
            var peer=session.Link.Friend;
            SyncPeerCargo(key,peer);
            if(peer.collision!=peerCollision){peerCollision=peer.collision;ReportImpact(key,pos,peer.impact,true,reportCargo:false);}
        }
        c.sinceIncident+=dt;c.phase+=dt;
        if(c.state==CareerHeat.Clear){
            if(c.officerOut){OfficerAfterOutcome(key,c,dt);return;}
            int routine=session.Traffic.FindPatrol(pos);
            var tr=session.Traffic.VehicleTransform(routine);
            c.cruiser=tr?tr.position:default;c.heading=tr?tr.eulerAngles.y:0;
            return;
        }
        if(patrols.TryGetValue(key,out var stuck)&&stuck.reenter){
            // Hand over to a fresh unit entering along a reachable road out of view.
            int old=stuck.slot;DropUnit(key);c.patrolSlot=session.Traffic.DispatchPatrol(pos,old);
        }
        if(!session.Traffic.PatrolAvailable(c.patrolSlot)||!patrols.ContainsKey(key)){
            if(c.officerOut&&c.patrolSlot>=0&&!session.Traffic.PatrolAvailable(c.patrolSlot))c.cruiserWreck=true;
            DropUnit(key);c.patrolSlot=session.Traffic.DispatchPatrol(pos);
        }
        // Where police believe the suspect is: never the true position once contact is lost.
        var known=c.state==CareerHeat.Investigate?c.incident:c.state>=CareerHeat.Pursuit?c.lastSeen:pos;
        if(c.officerOut&&Vector3.Distance(c.officerAt,known)>150&&!Sight(pos+Vector3.up*1.6f,c.officerAt+Vector3.up)){
            // An officer left far behind and out of view boards off-screen; a distant cruiser hands over to a nearer unit.
            c.officerOut=false;c.officerTask=0;c.cruiserWreck=false;DropOfficer(key);
            if(c.patrolSlot>=0&&Vector3.Distance(c.cruiser,known)>150){int old=c.patrolSlot;DropUnit(key);c.patrolSlot=session.Traffic.DispatchPatrol(known,old);}
        }
        Patrol u=c.patrolSlot>=0?Unit(key,c.patrolSlot):null;
        if(u==null&&!c.officerOut){if(c.phase>40)Resolve(key,false,"No patrol available");return;}
        if(u!=null){
            c.cruiser=u.root.position;c.heading=u.root.eulerAngles.y;
            session.Traffic.GuidePatrol(u.slot,c.cruiser,c.heading,0);
        }
        if(c.state==CareerHeat.Investigate){
            if(c.officerOut){OfficerToCruiser(key,c,u,OfficerWalk,dt);return;}
            Move(u,ref c.cruiser,ref c.heading,c.incident,10,dt);
            if(c.identified&&c.phase>=2&&Vector3.Distance(c.cruiser,pos)<75){
                c.state=CareerHeat.Signal;c.phase=0;c.finalPosition=pos;c.previousSpeed=speed;
                c.Announce("Your vehicle · "+c.reason+" · Pull over when safe","signal");
            }else if(c.phase>40)Resolve(key,false,"Investigation closed");
        }else if(c.state==CareerHeat.Signal||c.state==CareerHeat.Roadside){
            if(!c.officerOut&&u!=null){
                if(Vector3.Distance(c.cruiser,pos)>9)Move(u,ref c.cruiser,ref c.heading,pos,11,dt);
                // The officer walks up to the driver's window once the car has stopped, even when the cruiser is held back by traffic.
                float gap=Vector3.Distance(c.cruiser,pos);
                if(c.state==CareerHeat.Roadside&&(gap<14||gap<45&&(u.noCloser>3||u.roadEnd||c.phase>5)))
                    OfficerOut(c,u,pos,"Officer walking up · Hold here · "+c.reason);
            }else if(c.officerOut)OfficerAtStop(key,c,u,pos,speed,dt);
            bool blocked=Blocked(key);bool brake=key==owner?session.Car.Braking:session.Link.LastVehicle.brake;
            ObserveStop(key,c,pos,speed,brake,blocked,dt);
            if(c.state==CareerHeat.Roadside&&c.officerOut&&c.officerTask!=OfficerWindow)c.phase=Mathf.Min(c.phase,8);
        }else Chase(key,c,u,pos,speed,dt);
        c.previousSpeed=speed;
    }
    void Chase(string key,CareerCase c,Patrol u,Vector3 pos,float speed,float dt){
        bool sight=Sees(c.cruiser,pos,u!=null)||c.officerOut&&Sees(c.officerAt,pos,true);
        if(sight){c.lastSeen=pos;c.lost=0;if(u!=null&&!c.officerOut)session.Traffic.CareerYield(c.cruiser,c.heading);}else c.lost+=dt;
        if(u!=null&&!c.officerOut)Move(u,ref c.cruiser,ref c.heading,sight?pos:c.lastSeen,c.state==CareerHeat.Search?8:19,dt);
        // A replacement for a wrecked cruiser drives to the officer on foot.
        else if(u!=null&&c.cruiserWreck&&Vector3.Distance(c.cruiser,c.officerAt)>10)Move(u,ref c.cruiser,ref c.heading,c.officerAt,10,dt);
        var eyes=c.officerOut?c.officerAt:c.cruiser;
        if(c.state==CareerHeat.Search){
            if(sight){c.state=CareerHeat.Pursuit;c.phase=0;c.Announce("Pursuit · "+(OnFoot(key)?"Suspect":"Vehicle")+" sighted","flight");}
            else if(c.phase>=18){Resolve(key,false,"All clear · Search ended");return;}
        }else if(c.lost>=6&&(Vector3.Distance(eyes,c.lastSeen)<30||c.lost>35)){
            c.state=CareerHeat.Search;DropUnit(key+"-backup");c.backupSlot=-1;c.phase=0;c.stationary=0;c.Announce("Search · Police lost contact","investigate");
        }else if(c.state==CareerHeat.Pursuit&&session.Traffic.FindPatrol(pos)>=0&&c.phase>=18&&c.severity>=2&&!shift.cases.Exists(other=>other!=c&&other.state>=CareerHeat.Signal)){
            c.state=CareerHeat.Backup;c.backupSlot=session.Traffic.FindPatrol(pos);
            c.Announce(c.reason==OfficerDownReason?"Officer down · Backup responding · Stop to surrender":"Pursuit · Backup responding","flight");
        }
        if(c.state==CareerHeat.Backup){
            if(session.Traffic.PatrolAvailable(c.backupSlot)){
                var spare=Unit(key+"-backup",c.backupSlot);
                Move(spare,ref c.backup,ref c.backupHeading,c.lastSeen,17,dt);
            }else{DropUnit(key+"-backup");c.backupSlot=-1;c.state=CareerHeat.Pursuit;}
        }
        OfficerInPursuit(key,c,u,pos,speed,sight,dt);
        if(c.state==CareerHeat.Clear)return;
        // Fire only at confirmed flight or an armed suspect; a suspect who stops is approached instead.
        bool flight=speed>1.2f;
        c.officerArmed=c.state!=CareerHeat.Search&&(flight||Armed(c));
        float range=Vector3.Distance(eyes,pos);
        if(sight&&c.officerArmed&&range<(c.officerOut?40:52)&&Time.time>=c.nextShot&&(u!=null||c.officerOut)){
            c.nextShot=Time.time+1.8f;
            var start=c.officerOut?c.officerAt+Vector3.up*1.4f:c.cruiser+Vector3.up*1.85f;
            if(session.Foot.PatrolShot(key!=owner,start,pos+Vector3.up,u!=null?u.root.GetComponent<Collider>():null)){
                c.shotSerial++;c.shotStart=start;c.shotEnd=pos+Vector3.up;
            }
        }
    }
    static bool Sees(Vector3 from,Vector3 to,bool present)=>present&&Vector3.Distance(from,to)<72&&Sight(from+Vector3.up*1.4f,to+Vector3.up);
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
        if(c.state==CareerHeat.Roadside&&speed<1&&c.phase>=12&&(!c.officerOut||c.officerTask==OfficerWindow)){Resolve(key,true,c.warnings==0&&c.severity==1?"Warning · Drive safely":"Citation · "+c.reason);return;}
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
            int fine=label.StartsWith("Warning")?0:(c.severity>=2?CareerEconomy.FinePursuit:CareerEconomy.FineMinor);c.warnings++;
            var account=shift.Account(key);
            Post(account,new CareerEntry{label="Police outcome",reason=label,fine=fine},arrest?"Arrest":fine>0?"Citation":"Police");
            if(arrest||fine>0)account.AddReputation(arrest?CareerEconomy.RepArrest:CareerEconomy.RepCitation,shift.day);
            if(arrest){label="Arrest · Active jobs ended";shift.Account(key).jobs.Clear();}
        }
        // An officer on foot walks back to the cruiser before it rejoins traffic.
        DropUnit(key+"-backup");c.backupSlot=-1;c.officerArmed=false;
        if(c.officerOut)c.officerTask=OfficerReturn;else{DropUnit(key);c.patrolSlot=-1;}
        c.pressure=0;c.state=CareerHeat.Clear;c.cooperating=c.final=false;c.settled=true;c.phase=c.stationary=0;
        c.Announce(label+" · Route restored",enforcement?"release":"clear");
        Offers(shift.Account(key));
        foreach(var a in shift.accounts)foreach(var j in a.jobs)
            if(j.ride&&j.aboard&&!j.scared&&VehicleOwner(j,a)==key)a.Note("Passenger · Thanks for stopping safely.");
        Save();
    }
    void PresentUnit(CareerCase c,string key,int slot,bool backup){
        bool walkingBack=!backup&&c.state==CareerHeat.Clear&&c.officerOut;
        if(shift.closed||slot<0||c.state==CareerHeat.Clear&&!walkingBack||backup&&c.state!=CareerHeat.Backup||!session.Traffic.PatrolAvailable(slot)){
            DropUnit(key);return;
        }
        var p=Unit(key,slot);
        bool flash=c.state>=CareerHeat.Signal&&c.state!=CareerHeat.Search;
        bool red=Time.unscaledTime%.48f<.24f;p.red.SetActive(flash&&red);p.blue.SetActive(flash&&!red);
        if(backup)return;
        if(Guest&&c.state>=CareerHeat.Pursuit&&c.state!=CareerHeat.Search&&p.shotSerial!=c.shotSerial&&c.shotSerial!=0)session.Foot.NpcReport(c.shotStart,c.shotEnd);
        p.shotSerial=c.shotSerial;
        session.Traffic.OfficerOutside(slot,c.officerOut&&!c.cruiserWreck);
    }
    void PresentPolice(){
        foreach(var c in shift.cases){
            if(c.target!=LocalKey&&!session.Link.Together)continue;
            PresentUnit(c,c.target,c.patrolSlot,false);PresentOfficer(c);
            PresentUnit(c,c.target+"-backup",c.backupSlot,true);
            if(heard.TryGetValue(c.target,out int serial)&&serial==c.serial)continue;heard[c.target]=c.serial;
            if(c.serial==0||c.target!=LocalKey&&!InFriendCar(owner)&&Vector3.Distance(c.cruiser,session.PlayerPosition)>45)continue;
            Play(c.cue,c.cue=="signal"||c.cue=="final"||c.cue=="flight"?5:3);if(c.cue=="signal"||c.cue=="flight")Play("siren",3);
        }
    }
}
