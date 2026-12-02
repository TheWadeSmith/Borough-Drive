using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

// Economy baseline (plan scenario A1): a bot works a whole Free play shift on legal one-way routes and logs every job.
// Profiles differ only in how they drive: cruise speed, corner speed, following gap and whether they stop for police.
public sealed partial class CareerPlayCheck
{
    sealed class Style { public string name;public float cruise,corner,gap,board;public bool yields; }
    static readonly Style[] Styles={
        new Style{name="careful",cruise=9,corner=4,gap=2.2f,board=6,yields=true},
        new Style{name="average",cruise=12.5f,corner=5.5f,gap=1.3f,board=4,yields=true},
        new Style{name="reckless",cruise=18,corner=8.5f,gap=0,board=2,yields=false},
    };
    Style style;int assists;
    readonly List<string> jobLog=new();

    IEnumerator Baseline(){
        string wanted=scenario.Substring("baseline-".Length);
        style=System.Array.Find(Styles,x=>x.name==wanted);if(style==null){End(false,"unknown style "+wanted);yield break;}
        float limit=float.TryParse(DriverCareer.Arg("-baselineSeconds"),out float l)?l:3000,began=Time.unscaledTime;
        var a=c.Mine;int opening=a.balance;
        jobLog.Add("style,job,kind,premium,metres,approach,estimate,cycle_s,eligible_s,base,bonus,tip,stars,fines,rough,assists");
        Record($"Baseline {style.name} on {s.DistrictName}, mode {c.Mode}, cruise {style.cruise} m/s, shift minute {c.shift.minutes:0}");
        while(!c.shift.closed&&Time.unscaledTime-began<limit){
            if(a.jobs.Count==0){
                c.Act("board");yield return Until(()=>a.offers.Count>0||c.shift.closed,6);
                if(c.shift.closed)break;
                if(a.offers.Count==0){yield return Wait(2);continue;}
                yield return Wait(style.board);
                if(a.offers.Count==0)continue;
                // A driver picks the best pay for the time the estimate asks for.
                var pick=a.offers[0];foreach(var o in a.offers)if(o.baseCents/o.estimate>pick.baseCents/pick.estimate)pick=o;
                c.Act("accept",pick.id);yield return null;
                if(!a.jobs.Contains(pick)){yield return Wait(1);continue;}
            }
            var j=a.jobs[0];float accepted=Time.unscaledTime;int entries=a.entries.Count;assists=0;
            float approach=(j.estimate-CareerEconomy.EstimatePad)*CareerEconomy.EstimateSpeed-j.metres;
            yield return Leg(j,false);
            if(a.jobs.Contains(j)&&j.aboard)yield return Leg(j,true);
            if(a.jobs.Contains(j)&&!c.shift.closed){
                // Last resort so one stuck job cannot stall the shift: settle in place and count it.
                assists++;Record($"Job {j.id} unfinished after legs; forcing handoff");
                if(j.ride){s.Car.Unstuck(j.Target.curb+Vector3.up*.2f,c.streets.StreetHeading(j.Target.curb));yield return Wait(1.4f);}
                else{s.Foot.MapTeleport(CareerStreets.Flat(j.Target.door),out _);yield return Wait(.4f);}
                c.Interact(c.owner,j.id);if(j.aboard&&a.jobs.Contains(j)){yield return Wait(.3f);c.Interact(c.owner,j.id);}
                a.jobs.Remove(j);
            }
            var receipt=a.entries.FindLast(e=>e.job==j.id);int fines=0;
            for(int i=entries;i<a.entries.Count;i++)fines+=a.entries[i].fine;
            float cycle=Time.unscaledTime-accepted;
            jobLog.Add(string.Join(",",style.name,j.id,j.ride?"ride":"food",j.customer==2?1:0,j.metres.ToString("0"),approach.ToString("0"),j.estimate.ToString("0"),
                cycle.ToString("0"),j.Eligible.ToString("0"),receipt?.basePay??0,receipt?.bonus??0,receipt?.tip??0,receipt?.stars??0,fines,j.rough?1:0,assists));
            File.WriteAllLines(Path.Combine(dir,role+"-jobs.csv"),jobLog);
            Record($"Job {j.id} {(j.ride?"ride":"food")} {j.metres:0} m: {cycle:0} s, {receipt?.stars}★, {CareerAccount.Cash(receipt?.Net??0)}, fines {CareerAccount.Cash(fines)}, assists {assists}, balance {CareerAccount.Cash(a.balance)}");
            if(style.yields)yield return Comply();
        }
        float played=Time.unscaledTime-began;int net=a.balance-opening;
        Record($"Shift end: closed {c.shift.closed}, played {played:0} s, jobs {jobLog.Count-1}, net {CareerAccount.Cash(net)}, rating {a.Rating:0.0}");
        if(c.shift.closed)Record(a.priorReport);
        File.WriteAllText(Path.Combine(dir,role+"-numbers.txt"),$"style {style.name}\nplayed_s {played:0}\nclosed {c.shift.closed}\njobs {jobLog.Count-1}\nnet_cents {net}\nrating {a.Rating:0.00}\n");
        End(jobLog.Count>1,"baseline "+style.name+" shift");
    }
    // One leg: to the pickup (aboard=false) or the drop. Food is carried on foot between curb and door.
    IEnumerator Leg(CareerJob j,bool toDrop){
        var stop=toDrop?j.drop:j.pickup;
        if(DriverCareer.Arg("-baselineTrace")!=null)Record($"Leg {j.id} to {(toDrop?"drop":"pickup")} {stop.name}, mode {s.Foot.Mode}, heat {c.shift.Case(c.owner).state}");
        if(s.Foot.Mode!=DriverMode.Driving){yield return BackToCar();}
        yield return DriveTo(stop.curb);
        if(!s.Car||s.Foot.Mode!=DriverMode.Driving)yield break;
        if(j.ride){
            yield return Hand(j);
            yield break;
        }
        s.Foot.Interact();yield return Wait(1.55f);
        if(s.Foot.Mode!=DriverMode.Walking){assists++;yield break;}
        yield return Walk(stop.door,1.7f);
        yield return Hand(j);
        if(!toDrop)yield return BackToCar();
    }
    IEnumerator Hand(CareerJob j){
        bool was=j.aboard;int count=c.Mine.entries.Count;
        Press(Key.Y);yield return null;yield return null;Press();yield return Wait(.3f);
        if(j.aboard!=was||c.Mine.entries.Count!=count)yield break;
        // The bot missed the stop: step onto it, as a player would after a second try.
        assists++;
        if(j.ride){s.Car.Unstuck(j.Target.curb+Vector3.up*.2f,c.streets.StreetHeading(j.Target.curb));yield return Wait(1.4f);}
        else{s.Foot.MapTeleport(CareerStreets.Flat(j.Target.door),out _);yield return Wait(.4f);}
        c.Interact(c.owner,j.id);yield return Wait(.2f);
    }
    IEnumerator BackToCar(){
        if(s.Foot.Mode==DriverMode.Driving)yield break;
        var door=s.Car.transform.TransformPoint(new Vector3(-1.53f,0,-.18f));yield return Walk(door,.8f);
        s.Foot.Interact();yield return Wait(1.55f);
        if(s.Foot.Mode!=DriverMode.Driving){assists++;s.Foot.ResetToCar();yield return Wait(.5f);}
    }
    // Careful and average drivers pull over for a police signal and wait for release.
    IEnumerator Comply(){
        var heat=c.shift.Case(c.owner);float until=Time.unscaledTime+90;
        while((heat.state==CareerHeat.Signal||heat.state==CareerHeat.Roadside)&&Time.unscaledTime<until){
            InputPad(new GamepadState{leftTrigger=s.Car.Speed>.2f?.6f:0});yield return null;
        }
        InputPad(default);
    }
    IEnumerator DriveTo(Vector3 curb){
        var car=s.Car;var plan=c.streets.LegalRoute(car.transform.position,curb,out _,car.transform.forward);
        if(plan==null||plan.Count==0)plan=new List<Vector3>{curb};else plan.Add(curb);
        float length=CareerStreets.Length(plan);if(!float.IsFinite(length))length=400;
        float until=Time.unscaledTime+20+length/4,stuck=0,waypoint=Time.unscaledTime+15;int i=0;
        while(i<plan.Count&&Time.unscaledTime<until&&!c.shift.closed){
            var heat=c.shift.Case(c.owner);
            if(style.yields&&(heat.state==CareerHeat.Signal||heat.state==CareerHeat.Roadside)){yield return Comply();continue;}
            var d=plan[i]-car.transform.position;d.y=0;bool last=i==plan.Count-1;
            // Circling a corner node without touching it counts as passing it after 15 s.
            if(d.magnitude<(last?2.8f:6)||!last&&Time.unscaledTime>waypoint){i++;waypoint=Time.unscaledTime+15;continue;}
            float turn=Vector3.SignedAngle(car.transform.forward,d,Vector3.up);
            float desired=Mathf.Lerp(style.cruise,style.corner*.6f,Mathf.Clamp01(Mathf.Abs(turn)/60));
            if(i+1<plan.Count){
                var next=plan[i+1]-plan[i];next.y=0;float bend=Vector3.Angle(d,next);
                float corner=Mathf.Lerp(style.cruise,style.corner,Mathf.Clamp01(bend/70));
                // Brake into the corner from a distance that grows with the speed carried.
                float room=Mathf.Max(0,d.magnitude-4);desired=Mathf.Min(desired,Mathf.Sqrt(corner*corner+2*4.5f*room));
            }
            if(last)desired=Mathf.Min(desired,Mathf.Max(1.45f,d.magnitude*.32f));
            if(style.gap>0&&Physics.SphereCast(car.transform.position+Vector3.up*.9f,.9f,car.transform.forward,out var hit,car.Speed*style.gap+6,~0,QueryTriggerInteraction.Ignore)&&hit.rigidbody&&hit.rigidbody!=car.Body)
                desired=Mathf.Min(desired,Mathf.Max(0,(hit.distance-4)*.5f));
            stuck=car.Speed<.5f&&desired>1?stuck+Time.unscaledDeltaTime:0;
            if(stuck>7){
                // Wedged against traffic or a wall: put the car back on the route, as a player's reset would.
                assists++;stuck=0;var at=plan[Mathf.Min(i,plan.Count-1)];var ahead=i+1<plan.Count?plan[i+1]-at:d;ahead.y=0;
                car.Unstuck(at+Vector3.up*.2f,Quaternion.LookRotation(ahead.sqrMagnitude>.01f?ahead:car.transform.forward));yield return Wait(1.2f);continue;
            }
            InputPad(new GamepadState{leftStick=new Vector2(Mathf.Clamp(turn/29,-1,1),0),rightTrigger=car.Speed<desired?(car.Speed<desired-3?1:.6f):0,leftTrigger=car.Speed>desired+1?Mathf.Clamp01((car.Speed-desired)/4):0});
            yield return null;
        }
        if(DriverCareer.Arg("-baselineTrace")!=null)Record($"Drive {length:0} m: reached {i}/{plan.Count}, {Vector3.Distance(car.transform.position,curb):0} m from curb, fps {1/Mathf.Max(.001f,Time.smoothDeltaTime):0}");
        if(i<plan.Count&&!c.shift.closed){assists++;car.Unstuck(curb+Vector3.up*.2f,c.streets.StreetHeading(curb));yield return Wait(1.4f);}
        float end=Time.unscaledTime+4;
        while(car.Speed>.18f&&Time.unscaledTime<end){InputPad(new GamepadState().WithButton(GamepadButton.South));yield return null;}
        InputPad(default);yield return null;
    }
}
