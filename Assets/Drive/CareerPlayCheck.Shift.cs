using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

public sealed partial class CareerPlayCheck
{
    IEnumerator AtFront(CareerJob j){
        var target=j.Target;
        if(s.Foot.Mode==DriverMode.Walking)s.Foot.MapTeleport(CareerStreets.Flat(target.door),out _);
        else{
            s.Car.Unstuck(target.curb+Vector3.up*.1f,Quaternion.identity);yield return Wait(1.55f);
            if(!j.ride){s.Foot.Interact();yield return Wait(1.5f);s.Foot.MapTeleport(CareerStreets.Flat(target.door),out _);}
        }
        Press(Key.Y);yield return null;yield return null;Press();yield return Wait(.4f);
    }
    IEnumerator RealContacts(){
        var a=c.Mine;var homes=Nearest(c.streets.homes,s.PlayerPosition);var foods=Nearest(c.streets.food,s.PlayerPosition);
        ChooseBlock(homes);yield return Wait(1);var car=s.Car;var origin=car.transform.position;var heading=car.transform.rotation;
        var rider=Seed(a,foods[0],homes[0],true);var police=c.shift.Case(c.owner);
        GameObject Obstacle(float along,bool moving){
            var g=GameObject.CreatePrimitive(PrimitiveType.Cube);g.name="Collision fixture";g.transform.SetPositionAndRotation(origin+heading*Vector3.forward*along+Vector3.up*.8f,heading);
            g.transform.localScale=new Vector3(1.7f,1.1f,3.6f);
            if(moving){var body=g.AddComponent<Rigidbody>();body.mass=1500;body.useGravity=false;body.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;body.linearVelocity=heading*Vector3.forward*12;}
            return g;
        }
        float condition=car.Condition;var rear=Obstacle(-6,true);yield return Wait(.7f);
        bool rearOk=car.Condition<condition&&!rider.rough&&police.state==CareerHeat.Clear;
        Record($"Rear-end at standstill: condition {condition:0.0} → {car.Condition:0.0}, rough {rider.rough}, heat {police.state}");Destroy(rear);
        car.Unstuck(origin,heading);yield return Wait(.7f);var front=Obstacle(16,false);condition=car.Condition;Press(Key.W);
        yield return Until(()=>car.Condition<condition,8);Press();yield return Wait(.4f);Destroy(front);
        bool driverOk=rider.rough&&police.identified&&police.id>0;
        Record($"Driver hit parked obstruction: condition {condition:0.0} → {car.Condition:0.0}, rough {rider.rough}, identified {police.identified}, witnesses {police.witnesses}, caller {police.caller}");
        Snap("witness");End(rearOk&&driverOk,"physics collision blame and eyewitness dispatch");
    }
    IEnumerator WorkingShift(){
        var a=c.Mine;
        yield return ScreenPhoto(Path.Combine(dir,role+"-idle.jpg"));
        IEnumerator Toggle(){
            Press(Key.F2);yield return null;yield return null;Press();yield return Wait(.15f);
        }
        yield return Toggle();
        if(!c.CompactHud){End(false,"minimize idle HUD");yield break;}
        yield return ScreenPhoto(Path.Combine(dir,role+"-compact-idle.jpg"));
        yield return Toggle();
        var graphics=s.GraphicsOptions;int hud=graphics.HudMode;
        graphics.Set(9,2,false);yield return null;yield return ScreenPhoto(Path.Combine(dir,role+"-hud-off.jpg"));graphics.Set(9,hud,false);
        Press(Key.J);yield return null;yield return null;Press();yield return Wait(.2f);Snap("dispatch-board");
        yield return Wait(.15f);
        var food=a.offers.Find(j=>!j.ride);
        if(food==null){End(false,"food dispatch");yield break;}
        int offer=a.offers.IndexOf(food);
        Press(offer==0?Key.Digit1:offer==1?Key.Digit2:Key.Digit3);yield return null;yield return null;Press();yield return Wait(.6f);
        if(!a.jobs.Contains(food)||DriverCareer.MenuVisible){End(false,"dispatch selection");yield break;}
        yield return Toggle();
        if(!c.CompactHud||c.Mine.jobs[0].id!=food.id||!c.GpsGoal.HasValue){End(false,"compact route and job");yield break;}
        yield return ScreenPhoto(Path.Combine(dir,role+"-compact-route.jpg"));
        Press(Key.M);yield return null;yield return null;Press();yield return Wait(.6f);
        if(!s.Car.MapOpen||c.guidance==null){End(false,"atlas career route");yield break;}
        yield return ScreenPhoto(Path.Combine(dir,role+"-atlas.jpg"));
        Press(Key.M);yield return null;yield return null;Press();yield return Wait(.5f);yield return Toggle();
        if(c.CompactHud||s.Car.MapOpen||c.Mine.jobs[0].id!=food.id){End(false,"restore extended HUD");yield break;}
        Record("F2 compact and extended; both retained job "+food.id+" and atlas route");
        Record("GPS to pickup: "+c.GpsInstruction);yield return ScreenPhoto(Path.Combine(dir,role+"-gps-pickup.jpg"));
        yield return AtFront(food);
        bool pickup=food.aboard;
        yield return ScreenPhoto(Path.Combine(dir,role+"-on-foot.jpg"));Record("Normal dispatch restaurant pickup "+food.pickup.name+" · "+pickup);
        var second=a.offers.Find(j=>!j.ride&&j.id!=food.id);Record("Add-on preview "+(second==null?"none":second.pickup.name+" / "+CareerAccount.Cash(second.baseCents)+" / "+second.estimate.ToString("F0")+" s"));
        yield return AtFront(food);bool delivered=a.entries.Exists(e=>e.job==food.id&&e.bonus>0);
        s.Foot.ResetToCar();c.Act("board");var rider=a.offers.Find(j=>j.ride);
        if(rider==null){End(false,"passenger dispatch after restaurant job");yield break;}
        c.Act("accept",rider.id);yield return AtFront(rider);bool seated=rider.aboard;yield return AtFront(rider);
        Record("Same-day ledger "+JsonUtility.ToJson(a));
        c.shift.minutes=1090;c.session.Extras.SetCareerLight(1090);Snap("dusk");c.shift.minutes=1441;c.session.Extras.SetCareerLight(1);Snap("night");
        c.shift.minutes=1739.9f;yield return Until(()=>c.shift.closed,3);yield return ScreenPhoto(Path.Combine(dir,role+"-end-of-day.jpg"));Record(a.priorReport);
        End(pickup&&delivered&&seated&&a.entries.Exists(e=>e.job==rider.id&&e.stars>=4)&&c.shift.closed,"both job types on one shift and closed-day save");
    }
    IEnumerator SharedHandoff(){
        bool guest=role=="guest";var a=c.Mine;
        if(guest){
            yield return Until(()=>File.Exists(Flag("car-ready")),25);
            if(!s.Link.Peer){End(false,"host car");yield break;}
            s.Foot.Interact();yield return Wait(1.5f);
            var peer=s.Link.Peer.transform;var right=peer.TransformPoint(new Vector3(1.55f,0,-.18f));
            s.Foot.MapTeleport(CareerStreets.Flat(right),out _);
            Record("Guest entered passenger seat: "+s.Foot.PassengerInteract());
            yield return Until(()=>s.Foot.Snapshot().ride==1&&s.Foot.Mode==DriverMode.Passenger,7);
            bool aboard=s.Foot.Snapshot().ride==1;File.WriteAllText(Flag("seated"),aboard.ToString());
            yield return Until(()=>File.Exists(Flag("unload")),8);s.Foot.Interact();yield return Wait(1.7f);
            CareerJob bag=null;foreach(var account in c.shift.accounts)if(account.key!=c.LocalKey&&account.jobs.Count>0)bag=account.jobs[0];
            if(bag==null){End(false,"shared bag snapshot");yield break;}
            s.Foot.MapTeleport(CareerStreets.Flat(bag.drop.door),out _);yield return Wait(.45f);c.Act("handoff",bag.id);
            yield return Until(()=>c.shift.accounts.Exists(account=>account.entries.Exists(e=>e.job==bag.id)),8);
            bool posted=c.shift.accounts.Exists(account=>account.key!=c.LocalKey&&account.entries.Exists(e=>e.job==bag.id));
            Record("Shared order "+bag.id+" receiver "+(posted?"owner":"unsettled")+" guest net "+c.Mine.balance);
            File.WriteAllText(Flag("served"),"done");End(aboard&&posted&&c.Mine.balance==0,"guest carried host bag");yield break;
        }
        var homes=Nearest(c.streets.homes,s.PlayerPosition);var foods=Nearest(c.streets.food,s.PlayerPosition);
        if(!ChooseBlock(homes)){End(false,"shared curb");yield break;}
        var j=Seed(a,foods[0],homes[0],false);var tr=s.Car.transform;var q=tr.rotation;
        s.Car.Unstuck(j.drop.curb+Vector3.up*.12f,q);yield return Wait(1.5f);
        File.WriteAllText(Flag("car-ready"),"ready");yield return Until(()=>File.Exists(Flag("seated")),25);
        Record("Shared vehicle association "+j.helper);File.WriteAllText(Flag("unload"),"ready");
        yield return Until(()=>File.Exists(Flag("served")),20);
        Record("Owner ledger "+JsonUtility.ToJson(a));End(a.entries.FindAll(e=>e.job==j.id).Count==1&&c.shift.Account(c.guest).balance==0,"one owner payout after shared-car handoff");
    }
}

