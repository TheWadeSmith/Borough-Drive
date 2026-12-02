using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

// Opt-in standalone replay. Normal sessions never create a test save or move the player.
public sealed partial class CareerPlayCheck : MonoBehaviour
{
    DriverCareer c;DistrictSession s;string dir,role,scenario;
    readonly List<string> evidence=new();
    float start;Keyboard keys;Gamepad pad;
    public void Init(DriverCareer career){
        c=career;s=c.session;dir=DriverCareer.Arg("-careerCheck");if(dir==null){Destroy(this);return;}
        role=DriverCareer.Arg("-careerRole")??"solo";scenario=DriverCareer.Arg("-careerScene")??"yield";
        Directory.CreateDirectory(dir);CaptureStart();StartCoroutine(Run());
    }
    void Record(string msg){evidence.Add((Time.unscaledTime-start).ToString("0.00")+"s  "+msg);File.WriteAllLines(Path.Combine(dir,role+"-events.txt"),evidence);Debug.Log("CareerCheck "+msg);}
    void Snap(string name){StartCoroutine(ScreenPhoto(Path.Combine(dir,role+"-"+name+".jpg")));}
    IEnumerator Wait(float time){float end=Time.realtimeSinceStartup+time;while(Time.realtimeSinceStartup<end)yield return null;}
    IEnumerator Until(Func<bool> ok,float timeout){float end=Time.realtimeSinceStartup+timeout;while(!ok()&&Time.realtimeSinceStartup<end)yield return null;}
    void Press(params Key[] state){InputSystem.QueueStateEvent(keys,new KeyboardState(state));}
    CareerJob Seed(CareerAccount a,CareerStreets.Stop pick,CareerStreets.Stop dest,bool ride){
        float d=CareerStreets.Length(c.streets.Route(pick.curb,dest.curb));
        var j=new CareerJob{id=++c.shift.serial,ride=ride,aboard=true,vehicle=0,pickup=pick,drop=dest,district=s.Location.id,estimate=100+d/6,metres=d,baseCents=720,customer=2};
        a.jobs.Add(j);return j;
    }
    List<CareerStreets.Stop> Nearest(List<CareerStreets.Stop> source,Vector3 at){
        var sorted=new List<CareerStreets.Stop>(source);sorted.Sort((a,b)=>Vector3.Distance(a.curb,at).CompareTo(Vector3.Distance(b.curb,at)));
        sorted.RemoveAll(x=>!float.IsFinite(CareerStreets.Length(c.streets.Route(at,x.curb))));return sorted;
    }
    IEnumerator Run(){
        start=Time.unscaledTime;yield return null;yield return null;
        InputSystem.settings.backgroundBehavior=InputSettings.BackgroundBehavior.IgnoreFocus;keys=DriveSmoke.AddCareerKeyboard();pad=DriveSmoke.CareerPad();
        if(scenario.StartsWith("slots")){yield return Slots();yield break;}
        if(scenario=="cheats"){yield return Cheats();yield break;}
        if(role=="host"){s.Link.Host(System.Net.IPAddress.Loopback,PairPort);File.WriteAllText(Path.Combine(dir,"ready"),"ready");}
        if(role=="guest")s.Link.Join("127.0.0.1",PairPort);
        if(role!="solo"){yield return Until(()=>s.Link.Together,40);if(!s.Link.Together){End(false,"peer connection");yield break;}}
        if(scenario=="modes"){yield return SessionModes();yield break;}
        if(scenario=="modes-campaign"){yield return CampaignPair();yield break;}
        if(role=="guest"){yield return Until(()=>c.Active,50);if(!c.Active){End(false,"career handshake");yield break;}}
        c.Act("board");yield return Wait(1);if(DriverCareer.Arg("-careerRecord")!=null)BeginFilm();
        if(scenario.StartsWith("police")){yield return PoliceScenario();yield break;}
        if(scenario.StartsWith("traffic")){yield return TrafficScenario();yield break;}
        if(scenario.StartsWith("baseline-")){yield return Baseline();yield break;}
        if(DriverCareer.Arg("-careerCompact")!=null&&role!="host"){
            Press(Key.F2);yield return null;yield return null;Press();yield return null;
            if(!c.CompactHud){End(false,"compact shortcut");yield break;}
            Record("F2 minimized local HUD");
        }
        if(scenario=="mode-day"){
            var closingAccount=c.Mine;var order=closingAccount.offers[0];c.Act("accept",order.id);
            c.shift.minutes=1739.94f;yield return Until(()=>c.shift.closed,3);
            bool reachedClosing=c.shift.closed&&Time.timeScale==0;var report=closingAccount.priorReport;
            c.SetMissionMode(false);yield return Wait(.3f);
            bool free=!c.Active&&Time.timeScale>0&&!DriverCareer.MenuVisible&&!c.GpsGoal.HasValue;
            yield return PressModeKey(Key.J);free&=!c.Active&&!DriverCareer.MenuVisible;
            c.SetMissionMode(true);yield return Wait(.3f);
            bool restored=c.Active&&Time.timeScale==0&&DriverCareer.MenuVisible&&closingAccount.priorReport==report;
            c.Act("morning");yield return Wait(.3f);
            Record($"Closed {reachedClosing}, free exploration {free}, restored report {restored}, day {c.shift.day}, job {order.id}");
            End(reachedClosing&&free&&restored&&c.shift.day==2&&closingAccount.jobs.Contains(order),"closed report to sandbox, resume and next morning");yield break;
        }
        if(scenario=="shared"){yield return SharedHandoff();yield break;}
        if(scenario=="contacts"){yield return RealContacts();yield break;}
        if(scenario=="working"){yield return WorkingShift();yield break;}
        if(scenario=="reload"){var a0=c.Mine;int day0=c.shift.day,b0=a0.balance;bool wasClosed=c.shift.closed&&a0.entries.Count>=2;Record(a0.priorReport);c.Act("morning");yield return Wait(.3f);End(wasClosed&&c.shift.day==day0+1&&a0.balance==b0&&a0.opening==b0&&a0.entries.Count==0,"cold reload and exactly-once morning settlement");yield break;}
        if(role!="solo"&&scenario.StartsWith("guest")){yield return PairReplay();yield break;}
        if(role=="guest"){
            yield return Until(()=>c.Mine.offers.Count>0,15);if(c.Mine.offers.Count==0){End(false,"guest offers");yield break;}
            c.Act("accept",c.Mine.offers[0].id);
            yield return Until(()=>c.Mine.jobs.Count>0,12);if(c.Mine.jobs.Count==0){End(false,"guest accept");yield break;}
            Record("Guest accepted own job "+c.Mine.jobs[0].id);
            yield return Until(()=>c.shift.Case(c.LocalKey).state==CareerHeat.Signal||c.shift.Case(c.LocalKey).state==CareerHeat.Roadside,25);
            Snap("signal");yield return Until(()=>c.Mine.entries.Exists(e=>e.fine>0),40);
            Snap("citation");Record(JsonUtility.ToJson(c.Mine));End(c.Mine.entries.Exists(e=>e.fine>0),"guest citation snapshot");yield break;
        }
        var a=c.Mine;var here=s.PlayerPosition;var foods=Nearest(c.streets.food,here);var homes=Nearest(c.streets.homes,here);
        Record($"Loaded {s.DistrictName}, restaurants {foods.Count}, homes {homes.Count}, offers {a.offers.Count}");
        if(foods.Count<2||homes.Count<2){End(false,"mapped endpoints");yield break;}
        if(role=="host"){
            yield return Until(()=>c.guest!=null&&c.shift.Account(c.guest).jobs.Count>0,35);
            if(c.guest==null||c.shift.Account(c.guest).jobs.Count==0){End(false,"host received guest job");yield break;}
            var ride=Seed(a,foods[0],homes[0],true);var gc=c.shift.Case(c.guest);gc.warnings=1;gc.cruiser=s.Link.LastVehicle.position+Vector3.back*10;
            c.BeginReport(gc,s.Link.LastVehicle.position,1,2,0,"Reported collision");
            yield return Until(()=>gc.cooperating,14);
            var stop=ride.drop.curb;s.Car.Unstuck(stop+Vector3.up*.25f,Quaternion.identity);yield return Wait(1.3f);
            c.Interact(c.owner,ride.id);Record("Host handoff: "+JsonUtility.ToJson(a));Snap("fare");
            yield return Until(()=>c.shift.Account(c.guest).entries.Exists(e=>e.fine>0),30);
            var ga=c.shift.Account(c.guest);Record("Guest account on host: "+JsonUtility.ToJson(ga));
            bool ok=a.entries.Exists(e=>e.job==ride.id&&e.stars>0)&&!a.entries.Exists(e=>e.fine>0)&&ga.entries.Exists(e=>e.fine>0)&&gc.state==CareerHeat.Clear;
            yield return Wait(2);End(ok,"host fare and guest citation");yield break;
        }
        if(scenario=="fairness"){yield return FairnessChecks(foods,homes);yield break;}
        if(scenario.StartsWith("matrix")){yield return Matrix(foods,homes);yield break;}
        bool rider=scenario.Contains("ride");bool flight=scenario.Contains("flight");
        bool narrow=scenario=="shoulderless",openStreet=scenario=="open-stop";
        bool block;
        if(narrow){
            // Mid-block on the surveyed, one-lane Gold Street way 5673581.
            var road=c.streets.Road(new Vector2(288.46f,-273.36f));
            if(road.street!="Gold Street"||road.width>4f){End(false,"mapped single-lane test site");yield break;}
            s.Car.Unstuck(c.streets.Ground(road.pos)+Vector3.up*.15f,Quaternion.LookRotation(new Vector3(-37,0,-42)));
            Record($"In-lane stop on {road.street}, mapped carriageway {road.width:F2} m, no queue fixture");
            block=true;
        }else block=ChooseBlock(homes);
        while(s.Car.View!=1)s.Car.SwitchCamera();yield return Wait(.65f);here=s.PlayerPosition;
        Record("Encounter block "+c.streets.Road(CareerStreets.Flat(here)).street+" · "+here.ToString("F1")+" · aligned "+block);
        a.jobs.Clear();var first=Seed(a,foods[0],homes[0],rider);CareerJob second=rider?null:Seed(a,foods[1],homes[1],false);
        var current=c.shift.Case(c.owner);current.cruiser=here-s.Car.transform.forward*11;
        WitnessedSeed(current,here);Record("Start "+first.pickup.name+" → "+first.drop.name+(second!=null?" | "+second.pickup.name+" → "+second.drop.name:""));
        var queue=narrow||openStreet?new List<GameObject>():QueueAt(here);
        if(openStreet){Press(Key.W);Record("Open-street approach without a queue fixture");}
        if(scenario.Contains("muted"))DriveSound.Set(DriveSound.Bus.Voices,0,false);
        yield return Until(()=>current.state==CareerHeat.Signal||current.state==CareerHeat.Roadside,12);
        Snap("signal");Record(current.caption);
        float signalGap=Vector3.Distance(current.cruiser,s.Car.transform.position);
        bool openApproach=!openStreet||s.Car.Speed>1.1f;
        if(openStreet){Record($"Driver braked at {s.Car.Speed:F1} m/s on the stop signal");Press(Key.Space);}
        if(flight){
            float began=Time.unscaledTime;foreach(var car in queue)StartCoroutine(ClearQueue(car));yield return null;
            float limit=Time.unscaledTime+16;
            while(!current.final&&current.state!=CareerHeat.Clear&&Time.unscaledTime<limit){
                InputSystem.QueueStateEvent(pad,new GamepadState{rightTrigger=s.Car.Speed<4.8f?.48f:0});yield return null;
            }
            InputSystem.QueueStateEvent(pad,new GamepadState());Press(Key.W);
            Record("Final warning: "+current.caption+" position "+s.PlayerPosition+" speed "+s.Car.Speed);Snap("final-warning");
            yield return Until(()=>current.state>=CareerHeat.Pursuit||current.state==CareerHeat.Clear,15);
            bool chased=current.state==CareerHeat.Pursuit||current.state==CareerHeat.Backup;
            Record($"Transition {current.caption}, speed {s.Car.Speed:0.0} m/s, {Vector3.Distance(current.finalPosition,s.PlayerPosition):0.0} m past warning, eligible {first.Eligible:0.00}, allowance {first.allowance:0.00}");
            Snap("pursuit");float before=first.Eligible;yield return Wait(1);Press();InputSystem.QueueStateEvent(pad,new GamepadState());
            bool ticking=first.Eligible>before;
            if(rider&&chased){
                if(!first.hasExitStop||!c.GpsGoal.HasValue||Vector3.Distance(c.GpsGoal.Value,first.Target.curb)>.2f){End(false,"solo early exit GPS");yield break;}
                Record("Passenger requests "+c.GpsDestination);Press(Key.Space);
                s.Car.Unstuck(first.Target.curb+Vector3.up*.12f,c.streets.StreetHeading(first.Target.curb));yield return Wait(1.3f);
                Record($"Exit position {s.PlayerPosition:F1}, speed {s.Car.Speed:F2}, safe {c.streets.SafeExit(s.PlayerPosition)}, driving {c.Driving(c.owner)}");
                c.Interact(c.owner,first.id);Press();}
            Record("Receipt "+JsonUtility.ToJson(a));End(chased&&ticking&&(!rider||a.entries.Exists(e=>e.job==first.id&&e.bonus==0)),"flight and timer");yield break;
        }
        yield return Until(()=>current.state==CareerHeat.Roadside,8);Record("Roadside "+current.caption);Snap("roadside");
        yield return Until(()=>current.state==CareerHeat.Clear,25);
        foreach(var car in queue)Destroy(car);
        if(openStreet)Press();
        float releaseGap=Vector3.Distance(current.cruiser,s.Car.transform.position);
        Record($"Cruiser clearance at signal {signalGap:F2} m, at release {releaseGap:F2} m");
        bool released=signalGap>=7.9f&&releaseGap>=7.9f&&openApproach&&current.settled&&current.warnings==1&&first.allowance>=10&&(second==null||Mathf.Abs(second.allowance-first.allowance)<.02f);
        Record($"Release {current.caption}. Order {first.id} elapsed {first.elapsed:0.00} allowed {first.allowance:0.00}, eligible {first.Eligible:0.00}. Second allowed {second?.allowance:0.00}.");
        Snap("release");yield return Wait(.15f);
        foreach(var j in a.jobs.ToArray()){
            if(scenario.Contains("drive")){yield return Deliver(j,j!=a.jobs[a.jobs.Count-1]);continue;}
            if(j.ride){s.Car.Unstuck(j.drop.curb+Vector3.up*.25f,Quaternion.identity);yield return Wait(1.3f);}
            else{
                s.Foot.MapTeleport(CareerStreets.Flat(j.drop.curb),out _);yield return Wait(.35f);
                if(!s.Foot.Out){s.Foot.Interact();yield return Wait(1.7f);}
                s.Foot.MapTeleport(CareerStreets.Flat(j.drop.door),out _);yield return Wait(.2f);
            }
            c.Interact(c.owner,j.id);Record("Handoff "+j.drop.name+" distance "+Vector3.Distance(s.PlayerPosition,j.ride?j.drop.curb:j.drop.door));
        }
        Record("Receipt "+JsonUtility.ToJson(a));Snap("receipt");
        int balance=a.balance;c.shift.minutes=1739.8f;yield return Until(()=>c.shift.closed,4);
        Snap("report");Record(a.priorReport);bool closed=c.shift.closed&&a.priorReport.Contains(CareerAccount.Cash(balance));
        yield return Wait(.4f);c.Act("morning");yield return Wait(.4f);
        End(released&&closed&&a.jobs.Count==0&&c.shift.day==2&&a.opening==balance&&balance>0,"yield, handoffs and day close");
    }
    void End(bool ok,string label){recording=false;if(mixed)mixed.Finish();Record((ok?"PASS ":"FAIL ")+label);File.WriteAllText(Path.Combine(dir,role+"-result.txt"),ok?"PASS":"FAIL");Application.Quit(ok?0:2);}
}

