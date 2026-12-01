using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

public sealed partial class CareerPlayCheck
{
    void WitnessedSeed(CareerCase police,Vector3 at){
        CityWalker nearest=null;float distance=36;
        foreach(var w in s.Crowd.people){
            if(!w||!w.isActiveAndEnabled||!w.CanReact)continue;
            float d=Vector3.Distance(w.transform.position,at);if(d>=distance)continue;
            if(Physics.Linecast(w.HeadCenter,at+Vector3.up,1,QueryTriggerInteraction.Ignore))continue;
            nearest=w;distance=d;
        }
        if(nearest){nearest.CareerCall(at);police.caller=nearest.Id;}
        // The authored replay begins after the nearby cruiser saw the collision.
        c.BeginReport(police,at,1,nearest?2:1,0,"Reported collision");
        Record("Starting identification: patrol"+(nearest?" and caller "+nearest.Id:"")+" at "+at.ToString("F1"));
    }
    bool ChooseBlock(List<CareerStreets.Stop> homes){
        // Pick a pair of independently mapped doors on the same downtown block.
        float best=float.MaxValue;CareerStreets.Stop first=null,second=null;Vector3 origin=default,facing=default;
        foreach(var a in homes)foreach(var b in homes){
            if(a==b||a.name==b.name||a.street!=b.street||a.street.StartsWith("Unnamed"))continue;
            var along=b.curb-a.curb;along.y=0;float length=along.magnitude;if(length<13||length>65)continue;
            along.Normalize();var candidate=a.curb-along*27;
            var road=c.streets.Road(CareerStreets.Flat(candidate));
            if(road.street!=a.street||Vector2.Distance(road.pos,CareerStreets.Flat(candidate))>7)continue;
            candidate=c.streets.Ground(road.pos)+Vector3.Cross(Vector3.up,along)*1.55f;
            if(Physics.SphereCast(candidate+Vector3.up*.85f,.82f,along,out _,36,1,QueryTriggerInteraction.Ignore))continue;
            float cost=Vector3.Distance(candidate,s.PlayerPosition)+length*.3f;
            if(cost<best){best=cost;first=a;second=b;origin=candidate;facing=along;}
        }
        if(first==null)return false;homes.Remove(first);homes.Remove(second);homes.Insert(0,second);homes.Insert(0,first);
        s.Car.Unstuck(origin+Vector3.up*.12f,Quaternion.LookRotation(facing));Physics.SyncTransforms();return true;
    }
    IEnumerator ClearQueue(GameObject car){
        float until=Time.time+7,speed=0;
        while(car&&Time.time<until){speed=Mathf.MoveTowards(speed,12,Time.deltaTime*3);car.transform.position+=car.transform.forward*(speed*Time.deltaTime);
            var p=car.transform.position;p.y=s.Map.ground.Height(p.x,p.z)+.1f;car.transform.position=p;yield return null;}
        if(car)Destroy(car);
    }
    void InputPad(GamepadState state)=>InputSystem.QueueStateEvent(pad,state);
    IEnumerator Walk(Vector3 goal,float reach,bool sprint=true){
        var foot=s.Foot;
        if(!NavMesh.SamplePosition(foot.Position,out var start,10,PedestrianCrowd.ReturnMask)||!NavMesh.SamplePosition(goal,out var end,6,PedestrianCrowd.ReturnMask))yield break;
        var path=new NavMeshPath();if(!NavMesh.CalculatePath(start.position,end.position,PedestrianCrowd.ReturnMask,path))yield break;
        var corners=new List<Vector3>(path.corners){goal};int i=0;float timeout=Time.unscaledTime+26;
        while(i<corners.Count&&Time.unscaledTime<timeout){
            var diff=corners[i]-foot.Position;diff.y=0;
            if(diff.magnitude<(i==corners.Count-1?reach:.9f)){i++;continue;}
            var aim=foot.Aim;aim.y=0;var local=Quaternion.Inverse(Quaternion.LookRotation(aim))*diff.normalized;
            var state=new GamepadState{leftStick=new Vector2(local.x,local.z)};InputPad(sprint?state.WithButton(GamepadButton.LeftStick):state);yield return null;
        }
        InputPad(default);yield return null;
    }
    IEnumerator ParkAt(Vector3 curb){
        var car=s.Car;float until=Time.unscaledTime+45;
        var plan=c.streets.Route(s.PlayerPosition,curb);
        // A short unobstructed approach along the same street can stay in the current lane.
        Vector3 f=curb-car.transform.position;f.y=0;
        if(plan==null||f.magnitude<70&&Vector3.Angle(car.transform.forward,f)<35)plan=new List<Vector3>{curb};
        int i=0;
        while(i<plan.Count&&Time.unscaledTime<until){
            var d=plan[i]-car.transform.position;d.y=0;
            if(d.magnitude<(i==plan.Count-1?2.8f:6)){i++;continue;}
            float turn=Vector3.SignedAngle(car.transform.forward,d,Vector3.up);
            float desired=Mathf.Min(i==plan.Count-1?Mathf.Max(1.45f,d.magnitude*.32f):6,Mathf.Lerp(6,3,Mathf.Clamp01(Mathf.Abs(turn)/45)));
            InputPad(new GamepadState{leftStick=new Vector2(Mathf.Clamp(turn/29,-1,1),0),rightTrigger=car.Speed<desired?.6f:0,leftTrigger=car.Speed>desired+1?.42f:0});
            yield return null;
        }
        float end=Time.unscaledTime+4;
        while(car.Speed>.18f&&Time.unscaledTime<end){InputPad(new GamepadState().WithButton(GamepadButton.South));yield return null;}
        InputPad(default);yield return null;
    }
    IEnumerator Deliver(CareerJob j,bool back){
        var car=s.Car;yield return ParkAt(j.drop.curb);Record($"Parked {Vector3.Distance(car.transform.position,j.drop.curb):0.0} m from curb; speed {car.Speed:0.0}");
        if(!j.ride){
            s.Foot.Interact();yield return Wait(1.55f);if(s.Foot.Mode!=DriverMode.Walking){Record("Exit unavailable");yield break;}
            yield return Walk(j.drop.door,1.7f);
        }
        Press(Key.Y);yield return null;yield return null;Press();yield return Wait(.2f);
        Record($"Handoff {j.drop.name}, distance {Vector3.Distance(s.PlayerPosition,j.ride?j.drop.curb:j.drop.door):0.0} m, settled {!c.Mine.jobs.Contains(j)}");
        if(back&&!j.ride){
            var door=car.transform.TransformPoint(new Vector3(-1.53f,0,-.18f));yield return Walk(door,.8f);
            s.Foot.Interact();yield return Wait(1.55f);Record("Return to wheel "+s.Foot.Mode);
        }
    }
    IEnumerator FairnessChecks(List<CareerStreets.Stop> foods,List<CareerStreets.Stop> homes){
        var a=c.Mine;var at=s.PlayerPosition;
        bool passed=true;
        void Check(bool ok,string name){passed&=ok;Record((ok?"PASS ":"FAIL ")+name);}
        var test=new CareerCase{state=CareerHeat.Signal};
        c.ObserveStop(c.owner,test,at,0,false,true,1);
        Check(test.cooperating,"stationary queue recognized");
        c.ObserveStop(c.owner,test,at,2.2f,false,false,.1f);
        Check(!test.cooperating,"clear-road creep resumes the job clock");
        c.ObserveStop(c.owner,test,at,5,false,false,3.0f);
        Check(test.final&&test.opportunity==0,"final warning starts its own clock");
        c.ObserveStop(c.owner,test,at+Vector3.forward*20,8,false,false,1.6f);
        Check(test.state==CareerHeat.Signal,"crossing 20 m inside the response window does not start pursuit");
        c.ObserveStop(c.owner,test,at+Vector3.forward*20,0,true,true,.1f);
        Check(!test.final&&test.cooperating,"renewed cooperation withdraws the final warning");
        c.ObserveStop(c.owner,test,at+Vector3.forward*20,5,false,false,3.1f);
        Check(test.final&&test.opportunity==0,"new clear-road opportunity requires a fresh warning");
        var curb=c.streets.FindExitStop(at,s.Car.transform);
        Check(curb!=null,"reachable curb with vehicle clearance");
        if(curb!=null){
            var obstruction=GameObject.CreatePrimitive(PrimitiveType.Cube);
            obstruction.transform.position=curb.curb+Vector3.up;Physics.SyncTransforms();
            var alternative=c.streets.FindExitStop(at,s.Car.transform);
            Check(!c.streets.OpenExit(curb,s.Car.transform)&&alternative!=null&&alternative.curb!=curb.curb,"occupied curb replaced by a reachable alternative");
            Destroy(obstruction);
        }
        var stop=c.shift.Case(c.owner);stop.state=CareerHeat.Roadside;
        var ride=Seed(a,foods[0],homes[0],true);
        c.ReportImpact(c.owner,at,12,false);Check(!ride.rough,"innocent impact during police stop");
        c.ReportImpact(c.owner,at,12,true);Check(ride.rough&&stop.state==CareerHeat.Roadside,"rider notices a hard driver-caused impact during existing case");
        c.Settle(a,ride,false);Check(a.entries[a.entries.Count-1].stars==2,"collision review retained");
        var late=Seed(a,foods[0],homes[0],false);late.elapsed=late.estimate*1.1f;c.Settle(a,late,false);
        var receipt=a.entries[a.entries.Count-1];
        Check(receipt.stars==4&&receipt.reason.Contains("after the estimate")&&receipt.bonus==0,"late delivery has consistent receipt and time bonus");
        var loop=Seed(a,foods[0],homes[0],true);loop.travelled=loop.metres*2;
        s.Car.Unstuck(loop.pickup.curb+Vector3.up*.1f,Quaternion.identity);yield return Wait(.25f);
        c.Settle(a,loop,true);receipt=a.entries[a.entries.Count-1];
        Check(receipt.basePay<=2&&receipt.tip==0&&receipt.bonus==0&&receipt.label.StartsWith("Early exit"),"driving loops back to pickup cannot earn a full fare");
        End(passed,"shift fairness regressions");
    }
    IEnumerator Matrix(List<CareerStreets.Stop> food,List<CareerStreets.Stop> home){
        var a=c.Mine;var heat=c.shift.Case(c.owner);bool ok=true;
        void Check(bool result,string label){ok&=result;Record((result?"PASS ":"FAIL ")+label);}
        Check(c.AudioCount==26,"26 local voice and sound clips load with duration");var p=s.PlayerPosition;c.BeginReport(heat,p,1,0,0,"Impact");Check(heat.state==CareerHeat.Clear,"no-witness report");
        c.BeginReport(heat,p,1,0,3,"Impact heard");int id=heat.id;
        Check(heat.id==id&&heat.state==CareerHeat.Investigate&&!heat.identified,"location-only investigation, one event");
        c.BeginReport(heat,p,1,2,0,"Same event");Check(heat.id==id&&heat.identified,"independent identification merged into the existing investigation");
        c.Resolve(c.owner,false,"Investigation closed");
        var ride=Seed(a,food[0],home[0],true);c.ReportImpact(c.owner,p,12,false);Check(!ride.rough,"stationary driver excluded from collision blame");c.Settle(a,ride,false);
        Check(a.entries[a.entries.Count-1].stars==5,"comfortable ride review");
        for(int n=0;n<6;n++){var j=Seed(a,food[0],home[0],true);j.rough=true;c.Settle(a,j,false);}
        int CountPremium(){int premium=0;for(int i=0;i<10;i++){c.shift.serial=40+i*10;a.offers.Clear();c.Offers(a);premium+=a.offers.FindAll(j=>j.ride&&j.customer==2).Count;}return premium;}
        int low=CountPremium();c.shift.Close();c.shift.Morning();for(int n=0;n<6;n++){var j=Seed(a,food[0],home[0],true);c.Settle(a,j,false);}
        int high=CountPremium();Check(high>low,$"same-seed premium ride offers after rough/clean histories: {low}/{high}");
        var carry=Seed(a,food[0],home[0],true);heat.state=CareerHeat.Pursuit;heat.severity=2;heat.phase=20;heat.lost=0;heat.lastSeen=heat.cruiser=p+Vector3.right*8;heat.settled=false;
        yield return Wait(.3f);Check(heat.state==CareerHeat.Backup,"limited backup");c.shift.minutes=1739.94f;yield return Until(()=>c.shift.closed,3);
        float elapsed=carry.Eligible;int day=c.shift.day;yield return Wait(.5f);Check(c.shift.closed&&carry.Eligible==elapsed&&a.jobs.Contains(carry),"5 AM freezes active ride and pursuit");
        c.Act("morning");yield return Wait(.25f);Check(c.shift.day==day+1&&c.shift.minutes<541&&carry.Eligible-elapsed<1&&heat.state>=CareerHeat.Pursuit,"9 AM resumes without overnight job charge or heat clear");
        heat.cruiser=p+Vector3.right*300;heat.lastSeen=heat.cruiser;heat.lost=6;yield return Wait(.25f);
        Check(heat.state==CareerHeat.Search,"loss of contact enters search");heat.phase=18;yield return Wait(.2f);Check(heat.state==CareerHeat.Clear,"bounded search all-clear");
        heat.state=CareerHeat.Pursuit;heat.settled=false;heat.severity=2;heat.cruiser=p+Vector3.right*6;heat.stationary=3;
        yield return Wait(.3f);Check(heat.state==CareerHeat.Clear&&a.entries.Exists(e=>e.fine==6500),"surrender produces one citation");
        heat.state=CareerHeat.Pursuit;heat.severity=3;heat.settled=false;c.Resolve(c.owner,true,"Captured · Failed to stop");
        Check(!a.jobs.Contains(carry)&&a.entries.FindAll(e=>e.fine>0).Count==2,"serious capture ends active jobs once");
        c.shift.minutes=1739.94f;yield return Until(()=>c.shift.closed,3);Check(a.balance<a.opening&&a.priorReport.Contains("NET −$"),"negative day reconciles");
        Snap("loss-report");End(ok,"accounting and encounter matrix");
    }
}
