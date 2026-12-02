using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.AI;

// Police reach and foot-pursuit measurements. Each scenario records numbers as well as a verdict.
public sealed partial class CareerPlayCheck
{
    const float ReachRange=15,TrialLimit=60;
    CareerCase HeatOf(string key)=>c.shift.Case(key);
    void ClearHeat(string key){
        var h=HeatOf(key);if(h.state!=CareerHeat.Clear)c.Resolve(key,false,"QA reset");
        s.Car.Repair();if(s.Foot.Health<=0)s.Foot.Revive();
    }
    void BeginPursuit(string key,Vector3 at){
        ClearHeat(key);var h=HeatOf(key);
        h.id=++c.shift.serial;h.state=CareerHeat.Pursuit;h.severity=2;h.identified=true;h.reason="Failed to stop";
        h.lastSeen=h.incident=at;h.lost=h.phase=h.stationary=0;h.shotSerial=0;h.final=h.cooperating=h.settled=false;
        h.Announce("Pursuit · Failed to stop","flight");
    }
    static bool ClearLine(Vector3 from,Vector3 to){
        var d=to-from;return !Physics.Raycast(from,d.normalized,Mathf.Max(0,d.magnitude-2.8f),~0,QueryTriggerInteraction.Ignore);
    }
    // The nearest point from which police can see the target: the officer on foot, otherwise the cruiser.
    float PoliceRange(CareerCase h,Vector3 target,out bool seen){
        var from=h.officerOut?h.officerAt:h.cruiser;
        float range=Vector3.Distance(from,target);seen=h.patrolSlot>=0&&ClearLine(from+Vector3.up*1.4f,target+Vector3.up);
        return h.patrolSlot>=0?range:float.PositiveInfinity;
    }
    (Vector3 at,Quaternion q) LaneSite(Vector3 near){
        var road=c.streets.Road(CareerStreets.Flat(near));var heading=c.streets.StreetHeading(c.streets.Ground(road.pos));
        var side=heading*Vector3.right*Mathf.Clamp(road.width*.25f,0,1.8f);
        return (c.streets.Ground(road.pos)+side+Vector3.up*.15f,heading);
    }
    List<(string kind,Vector3 at,Quaternion q)> PoliceSites(){
        var list=new List<(string,Vector3,Quaternion)>();var origin=s.PlayerPosition;
        var curbs=new List<CareerStreets.Stop>(c.streets.curbs);
        curbs.Sort((a,b)=>Vector3.Distance(a.curb,origin).CompareTo(Vector3.Distance(b.curb,origin)));
        foreach(float f in new[]{.15f,.5f,.85f,.35f,.65f}){
            if(curbs.Count==0)break;var site=LaneSite(curbs[Mathf.Min(curbs.Count-1,(int)(curbs.Count*f))].curb);
            list.Add(("open",site.at,site.q));
        }
        // The two narrowest named carriageways with a long enough segment to stop in.
        var narrow=new List<(float width,Vector2 at,Vector2 along)>();
        foreach(var road in s.Map.roads){
            if(road.widthMetres<=0||road.widthMetres>5.5f||string.IsNullOrEmpty(road.name)||road.name.StartsWith("Unnamed"))continue;
            for(int i=1;i<road.points.Length;i++){
                var a=road.points[i-1];var b=road.points[i];if(Vector2.Distance(a,b)<24)continue;
                var mid=(a+b)*.5f;if(c.streets.Road(mid).street!=road.name)continue;
                narrow.Add((road.widthMetres,mid,(b-a).normalized));break;
            }
        }
        narrow.Sort((a,b)=>a.width.CompareTo(b.width));
        for(int i=0;i<Mathf.Min(2,narrow.Count);i++)
            list.Add(($"narrow {narrow[i].width:0.0} m",c.streets.Ground(narrow[i].at)+Vector3.up*.15f,Quaternion.LookRotation(new Vector3(narrow[i].along.x,0,narrow[i].along.y))));
        foreach(float f in new[]{.3f,.7f}){
            if(curbs.Count==0)break;var site=LaneSite(curbs[Mathf.Min(curbs.Count-1,(int)(curbs.Count*f))].curb);
            list.Add(("gridlock",site.at,site.q));
        }
        return list;
    }
    // Box the player in: two queued cars ahead, two behind and two in the opposing lane.
    List<GameObject> Gridlock(Vector3 at,Quaternion q){
        var fixtures=new List<GameObject>();int n=0;
        foreach(var offset in new[]{new Vector3(0,0,7),new Vector3(0,0,14),new Vector3(0,0,-7),new Vector3(0,0,-14),new Vector3(-3.4f,0,3),new Vector3(-3.4f,0,-4)}){
            var car=new GameObject("Gridlock vehicle");car.transform.SetPositionAndRotation(at+q*offset,q);
            var model=new CoupeBody(car.transform,1+n%3);model.SetPaint(2+n%4);TrafficBody.FitCollider(car.AddComponent<BoxCollider>(),1+n%3);fixtures.Add(car);n++;
        }
        Physics.SyncTransforms();return fixtures;
    }
    // A 3D still of the officer on foot (screen captures are blank in background runs).
    void OfficerPhoto(CareerCase h,string name){
        if(!h.officerOut)return;var officer=GameObject.Find("Arresting officer");var at=officer?officer.transform.position:h.officerAt;
        var side=Vector3.Cross(Vector3.up,(s.PlayerPosition-at).normalized);
        DriveSmoke.Capture(s.lens,at+side*4.5f+(at-s.PlayerPosition).normalized*3+Vector3.up*2.2f,(at+s.PlayerPosition)*.5f+Vector3.up*1.1f,Path.Combine(dir,role+"-"+name+".jpg"),55);
    }
    void Note(string line){Record(line);File.AppendAllText(Path.Combine(dir,role+"-numbers.txt"),line+"\n");}
    IEnumerator PoliceScenario(){
        s.Car.SetImmunity(false);
        if(scenario=="police-reach"){yield return ReachTrials();yield break;}
        if(scenario=="police-bailout"){yield return BailOut();yield break;}
        if(scenario=="police-surrender"){yield return SurrenderTrials();yield break;}
        if(scenario=="police-search"){yield return SearchTrial();yield break;}
        if(scenario=="police-gridstop"){yield return GridlockStop();yield break;}
        if(scenario=="police-wreck"){yield return WreckedCruiser();yield break;}
        if(scenario=="police-officer-down"){yield return OfficerDownTrials();yield break;}
        if(scenario=="police-pair-down"){yield return role=="guest"?PairDownGuest():PairDownHost();yield break;}
        if(scenario=="police-pair"){yield return role=="guest"?PairPursuedGuest():PairPursuedHost();yield break;}
        End(false,"unknown police scenario "+scenario);
    }
    IEnumerator Place(Vector3 at,Quaternion q){
        if(s.Foot.Mode!=DriverMode.Driving){s.Foot.ResetToCar();yield return null;}
        s.Car.Unstuck(at,q);Physics.SyncTransforms();yield return Wait(1.2f);
    }
    // Time for the first unit to see the stationary player from within 15 m.
    IEnumerator Reach(string kind,int trial,System.Action<float> done){
        var h=HeatOf(c.owner);var target=s.PlayerPosition;BeginPursuit(c.owner,target);yield return null;
        int arrests=c.Mine.entries.FindAll(e=>e.reason!=null&&e.reason.StartsWith("Captured")).Count;
        float began=Time.time,stall=0,longest=0,lastProgress=Time.time;int dispatches=0,slot=-2;
        float bestRange=float.PositiveInfinity,firstRange=-1;var lastAt=h.cruiser;float nextTrace=Time.time+5;
        while(Time.time-began<TrialLimit){
            if(h.patrolSlot!=slot){slot=h.patrolSlot;if(slot>=0)dispatches++;}
            float range=PoliceRange(h,target,out bool seen);
            if(firstRange<0&&slot>=0)firstRange=range;
            if(range<bestRange-1){bestRange=range;lastProgress=Time.time;}
            stall=Time.time-lastProgress;longest=Mathf.Max(longest,stall);
            if(range<ReachRange&&seen)break;
            if(h.state==CareerHeat.Clear)break;
            if(Time.time>=nextTrace){nextTrace=Time.time+5;Record($"  trace {Time.time-began:0}s {h.state} slot {slot} range {range:0.0} officer {h.officerOut} moved {Vector3.Distance(lastAt,h.cruiser):0.0}");lastAt=h.cruiser;}
            yield return null;
        }
        float elapsed=Time.time-began;float final=PoliceRange(h,target,out bool sight);
        bool arrested=c.Mine.entries.FindAll(e=>e.reason!=null&&e.reason.StartsWith("Captured")).Count>arrests;
        bool reached=final<ReachRange&&sight||arrested;
        Note($"reach {trial} {kind}: {(reached?elapsed.ToString("0.0")+" s":"NOT REACHED in "+elapsed.ToString("0")+" s")} · first unit {firstRange:0} m away · closest {bestRange:0.0} m · dispatches {dispatches} · longest stall {longest:0.0} s · officer on foot {h.officerOut} · shots at the stopped car {h.shotSerial} · end {h.state} {h.caption}");
        done(reached?elapsed:-1);
    }
    IEnumerator ReachTrials(){
        var sites=PoliceSites();var times=new List<float>();int failed=0,trial=0;
        foreach(var site in sites){
            yield return Place(site.at,site.q);
            var fixtures=site.kind=="gridlock"?Gridlock(s.PlayerPosition,s.Car.transform.rotation):new List<GameObject>();
            float result=-1;yield return Reach(site.kind,++trial,t=>result=t);
            if(result>=0)times.Add(result);else failed++;
            if(site.kind=="gridlock"&&trial==sites.Count)Snap("gridlock-reach");
            foreach(var f in fixtures)Destroy(f);ClearHeat(c.owner);yield return Wait(.5f);
        }
        times.Sort();float median=times.Count>0?times[times.Count/2]:-1;
        Note($"REACH SUMMARY trials {sites.Count} · reached {times.Count} · not reached {failed} · median {median:0.0} s · worst {(times.Count>0?times[times.Count-1]:-1):0.0} s");
        End(failed==0,"police reach the player in every trial");
    }
    Vector3 RunGoal(Vector3 from,Vector3 away,float distance){
        away.y=0;if(away.sqrMagnitude<.01f)away=Vector3.forward;away.Normalize();
        for(int turn=0;turn<8;turn++){
            var dir=Quaternion.Euler(0,turn*45*(turn%2==0?1:-1)*.5f,0)*away;
            if(NavMesh.SamplePosition(from+dir*distance,out var hit,10,PedestrianCrowd.ReturnMask))return hit.position;
        }
        return from+away*distance;
    }
    IEnumerator GetOut(){
        if(s.Foot.Mode==DriverMode.Walking)yield break;
        s.Car.Unstuck(s.Car.transform.position,s.Car.transform.rotation);yield return Wait(.3f);
        s.Foot.Interact();yield return Until(()=>s.Foot.Mode==DriverMode.Walking,4);
    }
    // The player bails out near the first unit and flees: sprinting (can outrun an officer), then jogging (cannot).
    IEnumerator BailOut(){
        bool sprintOk=false;yield return BailOutTrial(PoliceSites()[0],true,ok=>sprintOk=ok);
        bool jogOk=false;yield return BailOutTrial(PoliceSites()[1],false,ok=>jogOk=ok);
        End(sprintOk&&jogOk,"officer left the cruiser, chased on foot and arrested or lost the suspect");
    }
    IEnumerator BailOutTrial((string kind,Vector3 at,Quaternion q) site,bool sprint,System.Action<bool> done){
        ClearHeat(c.owner);yield return Place(site.at,site.q);int arrests=c.Mine.entries.FindAll(e=>e.reason!=null&&e.reason.StartsWith("Captured")).Count;
        var h=HeatOf(c.owner);BeginPursuit(c.owner,s.PlayerPosition);
        // Bail out while the first unit is still approaching, before anyone has left the cruiser.
        yield return Until(()=>h.patrolSlot>=0&&Vector3.Distance(h.cruiser,s.PlayerPosition)<45,TrialLimit);
        Note($"bailout {(sprint?"sprinting":"jogging")}: unit {Vector3.Distance(h.cruiser,s.PlayerPosition):0.0} m away when the player left the car");
        yield return GetOut();if(s.Foot.Mode!=DriverMode.Walking){done(false);yield break;}
        int shots=h.shotSerial,atBail=h.shotSerial;bool photographed=false;float bailed=Time.time,officerOutAt=-1,closest=float.PositiveInfinity;int footShots=0;bool sawOfficer=false;
        var goal=RunGoal(s.PlayerPosition,s.PlayerPosition-h.cruiser,55);var runStart=s.PlayerPosition;float caught=-1;
        var run=StartCoroutine(Walk(goal,1.5f,sprint));float runUntil=Time.time+20;
        while(Time.time<runUntil&&h.state>=CareerHeat.Pursuit){
            if(h.officerOut){sawOfficer=true;if(officerOutAt<0)officerOutAt=Time.time-bailed;closest=Mathf.Min(closest,Vector3.Distance(h.officerAt,s.PlayerPosition));
                if(!photographed&&Time.time-bailed>3){photographed=true;OfficerPhoto(h,sprint?"bailout-sprint":"bailout-jog");}}
            if(h.shotSerial!=shots){if(h.officerOut)footShots+=h.shotSerial-shots;shots=h.shotSerial;}
            yield return null;
        }
        if(h.state==CareerHeat.Clear)caught=Time.time-bailed;float ran=Vector3.Distance(runStart,s.PlayerPosition);
        StopCoroutine(run);InputPad(default);
        int runShots=h.shotSerial;float stand=Time.time;
        yield return Until(()=>h.state==CareerHeat.Clear,40);
        bool captured=c.Mine.entries.FindAll(e=>e.reason!=null&&e.reason.StartsWith("Captured")).Count>arrests;
        Note($"bailout {(sprint?"sprinting":"jogging")}: officer on foot {sawOfficer} after {officerOutAt:0.0} s · closest officer {closest:0.0} m · shots at the stopped car before bailing {atBail} · shots during the run {runShots-atBail} (from foot {footShots}) · player health {s.Foot.Health} · player ran {ran:0} m · outcome {(captured?"captured "+(caught>=0?caught.ToString("0.0")+" s after bailing, mid-run":(Time.time-stand).ToString("0.0")+" s after the run stopped"):h.state.ToString())} · {h.caption}");
        // A sprinting suspect may escape into a search; a jogging one must be caught.
        done(sawOfficer&&(captured||sprint&&h.caption.StartsWith("All clear")));
    }
    IEnumerator SurrenderTrials(){
        var sites=PoliceSites();var h=HeatOf(c.owner);bool ok=true;
        // 1. Surrender in a stopped car.
        yield return Place(sites[0].at,sites[0].q);BeginPursuit(c.owner,s.PlayerPosition);
        yield return Until(()=>PoliceRange(h,s.PlayerPosition,out bool seen)<ReachRange&&seen||h.state==CareerHeat.Clear,TrialLimit);
        int before=h.shotSerial;int fines=c.Mine.entries.FindAll(e=>e.fine>0).Count;int slot=h.patrolSlot;
        var cruiser=s.Traffic.VehicleTransform(slot);
        c.Act("surrender");yield return Wait(.2f);
        bool settled=h.state==CareerHeat.Clear&&c.Mine.entries.FindAll(e=>e.fine>0).Count==fines+1;
        var parked=cruiser?cruiser.position:default;float released=Time.time;
        yield return Until(()=>!h.officerOut,20);float boarded=Time.time-released;yield return Wait(8);
        float rejoin=cruiser?Vector3.Distance(parked,cruiser.position):-1;
        Note($"surrender in car: settled {settled} · shots after surrender {h.shotSerial-before} · officer back in cruiser after {boarded:0.0} s · cruiser then moved {rejoin:0.0} m within 8 s · {h.caption}");
        ok&=settled&&h.shotSerial==before;
        // 2. Surrender on foot.
        yield return Place(sites[1].at,sites[1].q);yield return GetOut();BeginPursuit(c.owner,s.PlayerPosition);
        float began=Time.time;
        yield return Until(()=>PoliceRange(h,s.PlayerPosition,out bool seen)<ReachRange&&seen||h.state==CareerHeat.Clear,TrialLimit);
        float reach=Time.time-began;before=h.shotSerial;fines=c.Mine.entries.FindAll(e=>e.fine>0).Count;
        bool settledEarly=h.state==CareerHeat.Clear;c.Act("surrender");yield return Wait(.2f);
        settled=settledEarly||h.state==CareerHeat.Clear&&c.Mine.entries.FindAll(e=>e.fine>0).Count==fines+1;
        Note($"surrender on foot: police within {ReachRange} m after {reach:0.0} s · officer on foot {h.officerOut} · settled {settled}{(settledEarly?" (captured before the surrender)":"")} · shots after surrender {h.shotSerial-before} · {h.caption}");
        ok&=settled;
        // 3. Capture: stand still on foot without surrendering.
        yield return Place(sites[2].at,sites[2].q);yield return GetOut();BeginPursuit(c.owner,s.PlayerPosition);began=Time.time;
        int capturedBefore=c.Mine.entries.FindAll(e=>e.reason!=null&&e.reason.StartsWith("Captured")).Count;bool foot=false;
        while(Time.time-began<TrialLimit&&h.state!=CareerHeat.Clear){foot|=h.officerOut;yield return null;}
        bool captured=c.Mine.entries.FindAll(e=>e.reason!=null&&e.reason.StartsWith("Captured")).Count>capturedBefore;
        Note($"capture on foot: {(captured?"captured after "+(Time.time-began).ToString("0.0")+" s":"not captured in "+TrialLimit+" s")} · officer on foot {foot} · {h.caption}");
        ok&=captured&&foot;
        End(ok,"surrender in car and on foot, and capture");
    }
    IEnumerator SearchTrial(){
        var sites=PoliceSites();var h=HeatOf(c.owner);yield return Place(sites[0].at,sites[0].q);
        BeginPursuit(c.owner,s.PlayerPosition);
        yield return Until(()=>PoliceRange(h,s.PlayerPosition,out bool seen)<40&&seen,TrialLimit);
        var far=sites[sites.Count-1];yield return Place(far.at,far.q);float hidden=Time.time;
        yield return Until(()=>h.state==CareerHeat.Search,45);float search=Time.time-hidden;bool searched=h.state==CareerHeat.Search;
        yield return Until(()=>h.state==CareerHeat.Clear,40);
        Note($"search: entered search {(searched?search.ToString("0.0")+" s":"never")} after losing sight · all-clear {(h.state==CareerHeat.Clear?(Time.time-hidden).ToString("0.0")+" s":"never")} after losing sight · {h.caption}");
        End(searched&&h.state==CareerHeat.Clear&&h.caption.StartsWith("All clear"),"search ends in all-clear");
    }
    // A requested stop while boxed into a queue: the officer must walk up if the cruiser cannot.
    IEnumerator GridlockStop(){
        var sites=PoliceSites();var site=sites.Find(x=>x.kind=="gridlock");yield return Place(site.at,site.q);
        var fixtures=Gridlock(s.PlayerPosition,s.Car.transform.rotation);var h=HeatOf(c.owner);ClearHeat(c.owner);
        c.BeginReport(h,s.PlayerPosition,1,2,0,"Reported collision");float began=Time.time;bool foot=false;float closestCar=float.PositiveInfinity,closestOfficer=float.PositiveInfinity;
        float signal=-1,roadside=-1;bool photographed=false;
        while(Time.time-began<75&&h.state!=CareerHeat.Clear){
            if(signal<0&&h.state>=CareerHeat.Signal)signal=Time.time-began;
            if(roadside<0&&h.state==CareerHeat.Roadside)roadside=Time.time-began;
            if(h.patrolSlot>=0)closestCar=Mathf.Min(closestCar,Vector3.Distance(h.cruiser,s.PlayerPosition));
            if(h.officerOut){foot=true;closestOfficer=Mathf.Min(closestOfficer,Vector3.Distance(h.officerAt,s.PlayerPosition));}
            if(h.officerOut&&h.officerTask==DriverCareer.OfficerWindow&&!photographed){photographed=true;OfficerPhoto(h,"gridlock-window");}
            yield return null;
        }
        var outcome=c.Mine.entries.Count>0?c.Mine.entries[c.Mine.entries.Count-1].reason:"none";
        Note($"gridlock stop: signal {signal:0.0} s · roadside {roadside:0.0} s · resolved {(h.state==CareerHeat.Clear?(Time.time-began).ToString("0.0")+" s":"no")} · closest cruiser {closestCar:0.0} m · officer on foot {foot} closest {closestOfficer:0.0} m · outcome {outcome} · shots {h.shotSerial}");
        foreach(var f in fixtures)Destroy(f);
        End(h.state==CareerHeat.Clear&&foot&&h.shotSerial==0,"gridlocked stop approached on foot");
    }
    // The cruiser is wrecked while its officer is on foot: the officer carries on and is collected afterwards.
    IEnumerator WreckedCruiser(){
        var sites=PoliceSites();var h=HeatOf(c.owner);yield return Place(sites[0].at,sites[0].q);yield return GetOut();
        BeginPursuit(c.owner,s.PlayerPosition);
        yield return Until(()=>h.officerOut,TrialLimit);
        if(!h.officerOut){End(false,"officer left the cruiser");yield break;}
        int wrecked=h.patrolSlot;var car=s.Traffic.VehicleTransform(wrecked);car.GetComponent<VehicleWear>().Ignite();float burned=Time.time;
        yield return Wait(1.5f);
        bool stillOut=h.officerOut,visible=GameObject.Find("Arresting officer");
        float began=Time.time;yield return Until(()=>h.state==CareerHeat.Clear,TrialLimit);
        bool captured=c.Mine.entries.Exists(e=>e.reason!=null&&e.reason.StartsWith("Captured"));float arrest=Time.time-began;
        int replacement=h.patrolSlot;var after=Time.time;
        yield return Until(()=>!h.officerOut,45);
        Note($"wrecked cruiser: officer stayed on foot {stillOut} · rendered {visible} · captured {captured} {arrest:0.0} s after the wreck · replacement unit {(replacement>=0&&replacement!=wrecked)} · officer {(h.officerOut?"still waiting on foot":"collected "+(Time.time-after).ToString("0.0")+" s after the arrest")} · {h.caption}");
        End(stillOut&&visible&&captured&&h.state==CareerHeat.Clear,"wrecked cruiser leaves the officer on foot");
    }
    // An officer on foot is shot down, then another is run over. Each time the body falls as a crowd pedestrian,
    // the empty cruiser stays parked, and the case escalates to an armed pursuit instead of an arrest.
    IEnumerator OfficerDownTrials(){
        var sites=PoliceSites();bool shot=false,struck=false;
        yield return OfficerDownTrial(sites[0],sites[sites.Count-1],true,ok=>shot=ok);
        yield return OfficerDownTrial(sites[1],sites[sites.Count-1],false,ok=>struck=ok);
        End(shot&&struck,"officers shot and run over fall as pedestrians; cruiser left empty; case escalates");
    }
    GameObject Officer()=>GameObject.Find("Arresting officer");
    IEnumerator OfficerDownTrial((string kind,Vector3 at,Quaternion q) site,(string kind,Vector3 at,Quaternion q) spare,bool gunfire,System.Action<bool> done){
        string label=gunfire?"officer shot":"officer run over";
        ClearHeat(c.owner);yield return Place(site.at,site.q);
        if(gunfire){
            // On foot, with the player's own car moved away so it cannot shield the officer.
            yield return GetOut();s.Car.Unstuck(spare.at,spare.q);Physics.SyncTransforms();
        }
        var h=HeatOf(c.owner);BeginPursuit(c.owner,s.PlayerPosition);
        int arrests=c.Mine.entries.FindAll(e=>e.reason!=null&&e.reason.StartsWith("Captured")).Count;
        yield return Until(()=>h.officerOut&&Officer(),TrialLimit);
        if(!h.officerOut||!Officer()){Note($"{label}: no officer left the cruiser · {h.caption}");done(false);yield break;}
        int slot=h.patrolSlot;var last=Officer().transform.position;
        int wounded=-1;bool stillOut=false;float began=Time.time;int fired=0;
        if(gunfire){
            s.Foot.SetDrawn(true);yield return Until(()=>s.Foot.WeaponReady,4);
            while(h.officerOut&&Time.time-began<25){
                var body=Officer();
                if(body){last=body.transform.position;if(s.Foot.Fire(last+Vector3.up*1.1f-(s.Foot.Position+Vector3.up*1.44f)))fired++;}
                if(wounded<0&&h.officerWounds>0){wounded=h.officerWounds;stillOut=h.officerOut;}
                yield return null;
            }
        }else{
            yield return Until(()=>Officer()&&Vector3.Distance(Officer().transform.position,s.PlayerPosition)<16,20);
            var aim=Vector3.ProjectOnPlane(Officer().transform.position-s.Car.transform.position,Vector3.up);
            s.Car.Unstuck(s.Car.transform.position,Quaternion.LookRotation(aim));
            while(h.officerOut&&Time.time-began<30){
                var body=Officer();if(!body)break;last=body.transform.position;
                var toward=Vector3.ProjectOnPlane(last-s.Car.transform.position,Vector3.up).normalized;
                s.Car.Body.rotation=Quaternion.LookRotation(toward);s.Car.Body.linearVelocity=toward*12+Vector3.up*s.Car.Body.linearVelocity.y;
                yield return new WaitForFixedUpdate();
            }
            s.Car.Body.linearVelocity=Vector3.zero;
        }
        float downAt=Time.time-began;yield return null;
        bool down=!h.officerOut&&h.reason==DriverCareer.OfficerDownReason&&h.state>=CareerHeat.Pursuit;
        CityWalker fallen=null;float nearest=4;
        foreach(var w in s.Crowd.people)if(w&&w.isActiveAndEnabled&&w.Down&&Vector3.Distance(w.SnapshotPosition,last)<nearest){nearest=Vector3.Distance(w.SnapshotPosition,last);fallen=w;}
        bool left=slot>=0&&s.Traffic.Parked(slot)&&!s.Traffic.PatrolAvailable(slot),gone=!Officer();
        string caption=h.caption;
        yield return Wait(6);
        bool captured=c.Mine.entries.FindAll(e=>e.reason!=null&&e.reason.StartsWith("Captured")).Count>arrests;
        bool replaced=h.patrolSlot>=0&&h.patrolSlot!=slot;
        Note($"{label}: down {down} after {downAt:0.0} s{(gunfire?$" · shots fired {fired} · first wound {wounded} with officer still on foot {stillOut}":"")} · body {(fallen?fallen.State+" health "+fallen.Health:"none")} · puppet removed {gone} · cruiser left parked {left} · replacement unit after 6 s {replaced} · state {h.state} · captured {captured} · '{caption}'");
        bool ok=down&&fallen&&gone&&left&&!captured&&caption.StartsWith("Officer down")&&(!gunfire||(stillOut&&fallen.State==CityWalker.Motion.Dead));
        ClearHeat(c.owner);if(s.Foot.Mode!=DriverMode.Driving){s.Foot.ResetToCar();yield return null;}
        done(ok);
    }
    // Host: the guest shoots the officer chasing them; the host applies the damage and downs the officer.
    IEnumerator PairDownHost(){
        yield return Until(()=>c.guest!=null&&File.Exists(Flag("guest-placed")),40);
        if(c.guest==null){End(false,"guest registered");yield break;}
        var h=HeatOf(c.guest);BeginPursuit(c.guest,c.Position(c.guest));File.WriteAllText(Flag("pursuit"),"go");
        int slot=-1;bool foot=false;float began=Time.time;
        while(Time.time-began<90&&!File.Exists(Flag("guest-done"))){if(h.officerOut){foot=true;slot=h.patrolSlot;}yield return null;}
        bool down=h.reason==DriverCareer.OfficerDownReason&&!h.officerOut,left=slot>=0&&s.Traffic.Parked(slot),hostClear=HeatOf(c.owner).state==CareerHeat.Clear;
        Note($"pair host: officer on foot {foot} · officer down on the guest's case {down} · cruiser left parked {left} · host case untouched {hostClear} · {h.state} '{h.caption}'");
        File.WriteAllText(Flag("host-done"),"done");
        End(foot&&down&&left&&hostClear,"host downs the officer the guest shot");
    }
    CityWalker DeadNear(Vector3 at){
        foreach(var w in s.Crowd.people)if(w&&w.isActiveAndEnabled&&w.State==CityWalker.Motion.Dead&&Vector3.Distance(w.SnapshotPosition,at)<4)return w;
        return null;
    }
    IEnumerator PairDownGuest(){
        var sites=PoliceSites();yield return Place(sites[0].at,sites[0].q);File.WriteAllText(Flag("guest-placed"),"ok");
        yield return Until(()=>File.Exists(Flag("pursuit")),40);
        CareerCase H()=>HeatOf(c.LocalKey);yield return Until(()=>H().state>=CareerHeat.Pursuit,10);
        yield return GetOut();s.Car.Unstuck(sites[sites.Count-1].at,sites[sites.Count-1].q);Physics.SyncTransforms();
        yield return Until(()=>H().officerOut&&Officer(),60);
        bool sawOfficer=H().officerOut&&Officer();var last=sawOfficer?Officer().transform.position:default;
        s.Foot.SetDrawn(true);yield return Until(()=>s.Foot.WeaponReady,4);
        float began=Time.time;int fired=0;
        while(sawOfficer&&H().officerOut&&Time.time-began<25){
            var body=Officer();
            if(body){last=body.transform.position;if(s.Foot.Fire(last+Vector3.up*1.1f-(s.Foot.Position+Vector3.up*1.44f)))fired++;}
            yield return null;
        }
        float downAt=Time.time-began;CityWalker fallen=null;
        yield return Until(()=>(fallen=DeadNear(last))!=null,8);
        var h=H();bool gone=!Officer();
        Note($"pair guest: officer on foot {sawOfficer} · shots fired {fired} · officer down after {downAt:0.0} s · body on the guest {(fallen?fallen.State.ToString():"none")} · puppet removed {gone} · {h.state} '{h.caption}'");
        File.WriteAllText(Flag("guest-done"),"done");yield return Until(()=>File.Exists(Flag("host-done")),20);
        End(sawOfficer&&fallen&&gone&&h.reason==DriverCareer.OfficerDownReason,"guest's shots down the host-owned officer and the guest sees the body");
    }
    // Host: the guest is pursued; the host stays elsewhere and owns all police state.
    IEnumerator PairPursuedHost(){
        yield return Until(()=>c.guest!=null&&File.Exists(Flag("guest-placed")),40);
        if(c.guest==null){End(false,"guest registered");yield break;}
        var h=HeatOf(c.guest);int hostFines=c.Mine.entries.FindAll(e=>e.fine>0).Count;
        BeginPursuit(c.guest,c.Position(c.guest));File.WriteAllText(Flag("pursuit"),"go");
        bool foot=false;int maxShots=0;float began=Time.time;
        while(Time.time-began<90&&!File.Exists(Flag("guest-done"))){foot|=h.officerOut;maxShots=Mathf.Max(maxShots,h.shotSerial);yield return null;}
        var guestAccount=c.shift.Account(c.guest);
        bool attributed=guestAccount.entries.Exists(e=>e.fine>0)&&c.Mine.entries.FindAll(e=>e.fine>0).Count==hostFines;
        Note($"pair host: officer on foot {foot} · host shot serial {maxShots} · guest fined {guestAccount.entries.Exists(e=>e.fine>0)} · host fines unchanged {c.Mine.entries.FindAll(e=>e.fine>0).Count==hostFines} · {h.caption}");
        File.WriteAllText(Flag("host-shots"),maxShots.ToString());File.WriteAllText(Flag("host-done"),"done");
        End(foot&&attributed,"host-owned foot pursuit of the guest");
    }
    IEnumerator PairPursuedGuest(){
        var sites=PoliceSites();yield return Place(sites[0].at,sites[0].q);File.WriteAllText(Flag("guest-placed"),"ok");
        yield return Until(()=>File.Exists(Flag("pursuit")),40);
        // The guest's shift is replaced by every host update, so look the case up afresh each frame.
        CareerCase H()=>HeatOf(c.LocalKey);yield return Until(()=>H().state>=CareerHeat.Pursuit,10);yield return GetOut();
        // Watch everything the guest receives from the first frame of the pursuit.
        bool foot=false,visible=false,ran=false;int shots=0,maxShots=0;float began=Time.time,officerSeen=-1,closest=float.PositiveInfinity;
        Coroutine run=null;float runUntil=0;string footCaption="";
        while(Time.time-began<90&&H().state!=CareerHeat.Clear){
            var h=H();
            if(h.officerOut){foot=true;if(officerSeen<0){officerSeen=Time.time-began;footCaption=h.caption;}
                var officer=GameObject.Find("Arresting officer");
                if(officer&&officer.activeInHierarchy){visible=true;closest=Mathf.Min(closest,Vector3.Distance(officer.transform.position,s.PlayerPosition));}}
            maxShots=Mathf.Max(maxShots,h.shotSerial);
            float range=h.patrolSlot>=0?Vector3.Distance(h.officerOut?h.officerAt:h.cruiser,s.PlayerPosition):float.PositiveInfinity;
            if(!ran&&range<40){ran=true;run=StartCoroutine(Walk(RunGoal(s.PlayerPosition,s.PlayerPosition-h.cruiser,45),1.5f));runUntil=Time.time+12;Record($"pair guest: police {range:0.0} m away, running");}
            if(ran&&run!=null&&Time.time>runUntil){StopCoroutine(run);run=null;InputPad(default);Snap("pair-guest-chase");}
            if(ran&&run==null&&foot&&Time.time>runUntil+6&&Speed()<1){c.Act("surrender");}
            yield return null;
        }
        if(run!=null){StopCoroutine(run);InputPad(default);}
        shots=maxShots;var last=H();
        yield return Until(()=>c.Mine.entries.Exists(e=>e.fine>0),10);
        File.WriteAllText(Flag("guest-done"),"done");yield return Until(()=>File.Exists(Flag("host-done")),20);
        int.TryParse(File.Exists(Flag("host-shots"))?File.ReadAllText(Flag("host-shots")):"-1",out int hostShots);
        Note($"pair guest: saw officer on foot {foot} after {officerSeen:0.0} s ('{footCaption}') · officer rendered {visible} closest {closest:0.0} m · shots seen {shots} vs host {hostShots} · fined {c.Mine.entries.Exists(e=>e.fine>0)} · {last.caption}");
        End(foot&&visible&&c.Mine.entries.Exists(e=>e.fine>0)&&shots==hostShots,"guest sees the same foot pursuit and arrest");
    }
    float Speed()=>s.Foot.Speed;
}
