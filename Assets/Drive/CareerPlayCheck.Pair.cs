using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

public sealed partial class CareerPlayCheck
{
    int PairPort=>int.TryParse(DriverCareer.Arg("-careerPort"),out int port)?port:47885;
    string Flag(string name)=>Path.Combine(dir,name+".flag");
    IEnumerator PressModeKey(Key key){
        Press(key);yield return null;yield return null;Press();yield return null;yield return null;
    }
    // World → Session mode: Enter steps to the next mode (Sandbox → Free play → Campaign), Left steps back.
    IEnumerator ModeMenu(CareerMode target){
        s.GetComponent<DriveHud>().OpenMultiplayer();yield return Wait(.15f);
        for(int i=0;i<6;i++)yield return PressModeKey(Key.Tab);
        for(int i=0;i<5;i++)yield return PressModeKey(Key.DownArrow);
        yield return PressModeKey(((int)c.Mode+1)%3==(int)target?Key.Enter:Key.LeftArrow);
    }
    IEnumerator SessionModes(){
        bool ok=true;
        if(role=="guest"){
            yield return Wait(.55f);
            c.Act("board");yield return PressModeKey(Key.J);
            yield return Wait(.55f);ok&=!c.Active&&!DriverCareer.MenuVisible;
            File.WriteAllText(Flag("attempt"),"done");
            yield return Until(()=>c.Active,20);c.Act("board");
            yield return Until(()=>c.Mine.offers.Count>0,8);
            if(c.Mine.offers.Count==0){End(false,"guest mission offers");yield break;}
            c.Act("accept",c.Mine.offers[0].id);yield return Until(()=>c.Mine.jobs.Count==1,8);
            if(c.Mine.jobs.Count!=1){End(false,"guest job");yield break;}
            int id=c.Mine.jobs[0].id;
            yield return Until(()=>!c.Active,20);
            // The guest asks for Free play; the host's Sandbox must stand.
            yield return ModeMenu(CareerMode.FreePlay);yield return Wait(.35f);
            yield return ScreenPhoto(Path.Combine(dir,role+"-world.jpg"));s.Car.Pause(false);
            c.Act("board");c.Act("handoff",id);yield return PressModeKey(Key.J);yield return Wait(.6f);
            ok&=!c.Active&&!DriverCareer.MenuVisible&&c.Mine.jobs.Count==1;
            Record("Guest mode control and dispatch requests left sandbox active="+(!c.Active));
            File.WriteAllText(Flag("locked"),"done");
            yield return Until(()=>c.Active,20);yield return Wait(.4f);
            ok&=c.Active&&c.Mine.jobs.Count==1&&c.Mine.jobs[0].id==id&&c.GpsGoal.HasValue;
            Record($"Guest resumed job {id}, GPS {c.GpsDestination}");
            File.WriteAllText(Flag("finished"),"done");
            yield return Until(()=>File.Exists(Flag("host-checked")),12);
            End(ok&&File.Exists(Flag("host-checked")),"guest follows host sandbox and mission toggles");yield break;
        }
        yield return Until(()=>File.Exists(Flag("attempt")),18);
        ok&=File.Exists(Flag("attempt"))&&!c.Active;
        yield return ModeMenu(CareerMode.FreePlay);yield return ScreenPhoto(Path.Combine(dir,role+"-missions.jpg"));s.Car.Pause(false);
        if(!c.Active||c.Mine.offers.Count==0){End(false,"host enabled missions via World");yield break;}
        c.Act("accept",c.Mine.offers[0].id);
        yield return Until(()=>c.guest!=null&&c.shift.Account(c.guest).jobs.Count==1,15);
        if(c.Mine.jobs.Count!=1||c.guest==null||c.shift.Account(c.guest).jobs.Count!=1){End(false,"separate accepted jobs");yield break;}
        var guestAccount=c.shift.Account(c.guest);
        var hostJob=c.Mine.jobs[0];var guestJob=guestAccount.jobs[0];
        int balance=c.Mine.balance,guestBalance=guestAccount.balance;
        yield return ModeMenu(CareerMode.Sandbox);yield return ScreenPhoto(Path.Combine(dir,role+"-sandbox.jpg"));s.Car.Pause(false);
        float minutes=c.shift.minutes,clock1=hostJob.elapsed,clock2=guestJob.elapsed;
        yield return Until(()=>File.Exists(Flag("locked")),20);
        bool frozen=minutes==c.shift.minutes&&clock1==hostJob.elapsed&&clock2==guestJob.elapsed;
        bool clear=!c.GpsGoal.HasValue&&!GameObject.Find("Borough Police patrol");
        ok&=File.Exists(Flag("locked"))&&!c.Active&&frozen&&clear;
        c.SetManualGps(hostJob.pickup.curb);yield return Wait(.6f);ok&=c.GpsGoal.HasValue;
        Record($"Sandbox clocks unchanged {frozen}: host {clock1:F2}s, guest {clock2:F2}s, shift minute {minutes:F2}. Mission GPS and patrol cleared {clear}. Manual GPS {c.GpsGoal.HasValue}.");
        yield return ModeMenu(CareerMode.FreePlay);s.Car.Pause(false);yield return Wait(.8f);
        yield return Until(()=>File.Exists(Flag("finished")),12);
        bool resumed=c.Active&&c.Mine.jobs.Contains(hostJob)&&guestAccount.jobs.Contains(guestJob)&&hostJob.elapsed>clock1&&guestJob.elapsed>clock2;
        bool balances=c.Mine.balance==balance&&guestAccount.balance==guestBalance;
        Record($"Resumed original jobs {hostJob.id}/{guestJob.id}: {resumed}, clocks {hostJob.elapsed:F2}s/{guestJob.elapsed:F2}s, balances unchanged {balances}, peers connected {s.Link.Together}.");
        ok&=resumed&&balances&&s.Link.Together;
        File.WriteAllText(Flag("host-checked"),"done");
        End(ok&&File.Exists(Flag("finished")),"World menu host control, frozen shift and resumed job IDs");
    }
    IEnumerator PairReplay(){
        bool guest=role=="guest",flee=scenario.Contains("flight"),rider=scenario.Contains("ride");
        if(guest){
            yield return Until(()=>c.Mine.offers.Count>0,20);
            if(c.Mine.offers.Count==0){End(false,"guest board");yield break;}
            c.Act("accept",c.Mine.offers[0].id);yield return Until(()=>c.Mine.jobs.Count==1,12);
            var homes=Nearest(c.streets.homes,s.PlayerPosition);bool block=ChooseBlock(homes);while(s.Car.View!=1)s.Car.SwitchCamera();yield return Wait(.8f);
            File.WriteAllText(Flag("guest-on-block"),JsonUtility.ToJson(new Destinations{a=homes[0],b=homes[1]}));
            Record("Guest accepted own job; block "+homes[0].street+" · "+block);
            yield return Until(()=>c.shift.Case(c.LocalKey).state==CareerHeat.Signal||c.shift.Case(c.LocalKey).state==CareerHeat.Roadside,30);
            Snap("signal");var here=s.PlayerPosition;var queue=QueueAt(here);
            if(flee){
                yield return Wait(.4f);foreach(var car in queue)StartCoroutine(ClearQueue(car));
                float until=Time.unscaledTime+18;
                while(!c.shift.Case(c.LocalKey).final&&Time.unscaledTime<until){InputPad(new GamepadState{rightTrigger=s.Car.Speed<4.8f?.5f:0});yield return null;}
                Record("Guest saw "+c.shift.Case(c.LocalKey).caption);Snap("final");InputPad(default);Press(Key.W);
                yield return Until(()=>c.shift.Case(c.LocalKey).state>=CareerHeat.Pursuit,12);
                var gc=c.shift.Case(c.LocalKey);bool chased=gc.state==CareerHeat.Pursuit||gc.state==CareerHeat.Backup;Record("Guest transition "+gc.caption+" · "+s.Car.Speed.ToString("F1")+" m/s");Snap("chase");
                Press();InputPad(new GamepadState().WithButton(GamepadButton.South));
                if(rider&&c.Mine.jobs.Count>0){var j=c.Mine.jobs[0];
                    bool mapped=j.hasExitStop&&j.scared&&c.GpsGoal.HasValue&&Vector3.Distance(c.GpsGoal.Value,j.Target.curb)<.2f;
                    Record("Passenger exit GPS "+c.GpsDestination+"; received mapped curb "+mapped);
                    if(!mapped){End(false,"guest early exit routing");yield break;}
                    s.Car.Unstuck(j.Target.curb+Vector3.up*.12f,c.streets.StreetHeading(j.Target.curb));yield return Wait(1.8f);
                    c.Act("handoff",j.id);yield return Until(()=>!c.Mine.jobs.Exists(x=>x.id==j.id),7);}
                yield return Until(()=>s.Car.Speed<1,8);c.Act("surrender");yield return Until(()=>c.Mine.entries.Exists(e=>e.fine>0),20);
                Record("Guest ledger "+JsonUtility.ToJson(c.Mine));bool paid=!rider||c.Mine.entries.Exists(e=>e.job!=0&&e.bonus==0&&e.stars==2);
                bool verified=chased&&paid&&c.Mine.entries.Exists(e=>e.fine>0);File.WriteAllText(Flag("guest-done"),"done");yield return Wait(.8f);End(verified,"guest pursuit, citation and ledger");yield break;
            }
            yield return Until(()=>c.Mine.entries.Exists(e=>e.label=="Police outcome"),30);
            foreach(var car in queue)Destroy(car);
            var jobs=c.Mine.jobs.ToArray();bool equal=jobs.Length==1||jobs.Length==2&&Mathf.Abs(jobs[0].allowance-jobs[1].allowance)<.03f;
            foreach(var j in jobs){Record("Guest job "+j.id+" stop allowance "+j.allowance.ToString("F2"));yield return Deliver(j,j!=jobs[jobs.Length-1]);}
            yield return Until(()=>c.Mine.jobs.Count==0,6);
            bool ok=c.Mine.jobs.Count==0&&c.Mine.entries.Exists(e=>e.stars>0)&&equal&&jobs.Length>0&&jobs[0].allowance>=10;
            Record("Guest ledger "+JsonUtility.ToJson(c.Mine));Snap("receipt");File.WriteAllText(Flag("guest-done"),"done");yield return Wait(.8f);End(ok,"guest jobs, equal clocks and warning");yield break;
        }
        yield return Until(()=>c.guest!=null&&File.Exists(Flag("guest-on-block")),45);
        if(!File.Exists(Flag("guest-on-block"))){End(false,"guest placement");yield break;}
        var locations=JsonUtility.FromJson<Destinations>(File.ReadAllText(Flag("guest-on-block")));var ga=c.shift.Account(c.guest);
        var foods=Nearest(c.streets.food,s.PlayerPosition);var homesLocal=Nearest(c.streets.homes,s.PlayerPosition);
        ga.jobs.Clear();var first=Seed(ga,foods[0],locations.a,rider);if(!rider)Seed(ga,foods[1],locations.b,false);
        var hostRide=Seed(c.Mine,foods[0],homesLocal[0],true);var police=c.shift.Case(c.guest);var pos=s.Link.LastVehicle.position;
        police.cruiser=pos-s.Link.LastVehicle.rotation*Vector3.forward*12;WitnessedSeed(police,pos);
        yield return Until(()=>police.cooperating,12);float hostAllowance=hostRide.allowance;
        s.Car.Unstuck(hostRide.drop.curb+Vector3.up*.12f,Quaternion.identity);yield return Wait(1.6f);c.Act("handoff",hostRide.id);
        Record("Host own fare "+JsonUtility.ToJson(c.Mine));Snap("independent-fare");
        yield return Until(()=>File.Exists(Flag("guest-done")),115);
        var h=c.Mine;bool correct=h.entries.Exists(e=>e.job==hostRide.id&&e.stars==5)&&!h.entries.Exists(e=>e.fine>0)&&hostAllowance==0&&c.shift.Case(c.owner).state==CareerHeat.Clear;
        bool guestCorrect=flee?ga.entries.Exists(e=>e.fine>0):ga.entries.Exists(e=>e.job==first.id&&e.stars>0);
        Record("Host authoritative guest ledger "+JsonUtility.ToJson(ga));
        End(correct&&guestCorrect,"host fare and review, separate guest police account");
    }
    [System.Serializable] class Destinations { public CareerStreets.Stop a,b; }
    List<GameObject> QueueAt(Vector3 here){
        var queue=new List<GameObject>();for(int i=0;i<2;i++){
            var car=new GameObject("Downtown queue vehicle");car.transform.SetPositionAndRotation(here+s.Car.transform.forward*(7+i*7),s.Car.transform.rotation);
            var model=new CoupeBody(car.transform,i+1);model.SetPaint(i+2);TrafficBody.FitCollider(car.AddComponent<BoxCollider>(),i+1);queue.Add(car);
        }return queue;
    }
}

