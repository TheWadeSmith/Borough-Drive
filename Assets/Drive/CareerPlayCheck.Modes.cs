using System.Collections;
using System.IO;
using System.Reflection;
using UnityEngine;

// Save slots across restarts, cheat locks per mode and a host-governed Campaign pair. Never touches a real save:
// every run passes -careerSave, and migration fixtures are copies.
public sealed partial class CareerPlayCheck
{
    string loadedAtStart;
    const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
    DriveHud Hud=>s.GetComponent<DriveHud>();
    object HudField(string name)=>typeof(DriveHud).GetField(name,Hidden).GetValue(Hud);
    void SetHudField(string name,object value)=>typeof(DriveHud).GetField(name,Hidden).SetValue(Hud,value);
    string Notice=>(string)HudField("notice");
    // Pause menu Activate on a page (0 Drive, 1 Vehicle, 2 World) exactly as Enter or South would.
    void HudActivate(int page,int row,int step=1){
        SetHudField("tab",page);SetHudField("selected",row);SetHudField("notice","");
        typeof(DriveHud).GetMethod("Activate",Hidden).Invoke(Hud,new object[]{row,step});
    }
    void MapTeleport(Vector3 world){
        SetHudField("notice","");var map=s.Map;
        var uv=new Vector2(world.x/(2*map.WorldX)+.5f,world.z/(2*map.WorldZ)+.5f);
        typeof(DriveHud).GetMethod("TeleportFromMap",Hidden).Invoke(Hud,new object[]{uv});
    }
    // The Sandbox setup's saved torque on the swapped model, read from the prefs CarTuning writes.
    static int PhantomTorque=>PlayerPrefs.GetInt("Borough.Tuning.1.5."+CarTuning.Setting.EngineTorque,-1);
    int SavedLevel(CarTuning.Setting setting)=>((int[])typeof(CarTuning).GetField("levels",Hidden).GetValue(s.Car.Tuning))[(int)setting];
    static string Norm(CareerShift x){
        var copy=JsonUtility.FromJson<CareerShift>(JsonUtility.ToJson(x));copy.campaign=false;
        foreach(var a in copy.accounts)a.offers.Clear();
        return JsonUtility.ToJson(copy);
    }
    // The fields a player would notice losing: money, rating, day, jobs, reviews and receipts.
    static string Ledger(CareerShift x,string key){
        var a=x.accounts.Find(v=>v.key==key);if(a==null)return "no account";
        return $"day {x.day} closed {x.closed} balance {a.balance} opening {a.opening} rating {a.Rating:0.000} reviews [{string.Join(",",a.reviews)}] "+
            $"entries {a.entries.Count} jobs [{string.Join(",",a.jobs.ConvertAll(j=>j.id))}] reputation {a.reputation}";
    }
    static CareerShift Disk(string path)=>File.Exists(path)?JsonUtility.FromJson<CareerShift>(File.ReadAllText(path)):null;
    void CaptureStart(){if(scenario.StartsWith("slots"))loadedAtStart=Norm(c.shift);}

    IEnumerator Slots(){
        yield return Until(()=>s.Ready,40);
        string save=DriverCareer.Arg("-careerSave"),fixture=DriverCareer.Arg("-careerFixture");
        string freePath=Path.Combine(save,"shift.json"),campPath=Path.Combine(save,"campaign.json");
        var original=JsonUtility.FromJson<CareerShift>(File.ReadAllText(fixture));string key=c.LocalKey,expected=Ledger(original,key);
        bool ok=true;
        if(scenario=="slots-1"){
            bool identical=loadedAtStart==Norm(original),freeSlot=!c.shift.campaign&&!File.Exists(campPath);
            File.WriteAllText(Path.Combine(dir,"freeplay-loaded.json"),loadedAtStart);
            Record($"Old shift.json loaded as Free play {freeSlot}, identical to the file {identical}: {Ledger(c.shift,key)}");
            ok&=identical&&freeSlot;
            c.SetMode(CareerMode.Campaign);yield return Wait(.5f);
            var a=c.Mine;
            bool fresh=c.Mode==CareerMode.Campaign&&a.balance==15000&&a.opening==15000&&Mathf.Approximately(a.Rating,4)&&a.reputation==0&&
                CareerEconomy.TierNames[a.Tier]=="Rookie"&&c.shift.day==1&&a.jobs.Count==0&&a.entries.Count==0;
            Record($"New Campaign {fresh}: mode {c.Mode}, balance {CareerAccount.Cash(a.balance)}, rating {a.Rating:0.0}, reputation {a.reputation}, tier {CareerEconomy.TierNames[a.Tier]}, day {c.shift.day}");
            ok&=fresh;
            yield return Until(()=>a.offers.Count>0,10);
            if(a.offers.Count==0){End(false,"campaign offers");yield break;}
            c.Act("accept",a.offers[0].id);yield return Until(()=>a.jobs.Count==1,5);
            a.reputation=7;c.Save();
            var camp=Disk(campPath);
            bool written=camp!=null&&camp.campaign&&Ledger(camp,key)==Ledger(c.shift,key);
            Record($"campaign.json written {written}: {Ledger(camp??new CareerShift(),key)}");
            ok&=written&&a.jobs.Count==1;
            c.SetMode(CareerMode.FreePlay);yield return Wait(.5f);
            bool back=c.Mode==CareerMode.FreePlay&&!c.shift.campaign&&Ledger(c.shift,key)==expected;
            Record($"Back in Free play, ledger unchanged {back}: {Ledger(c.shift,key)}");
            ok&=back;
            c.SetMode(CareerMode.Sandbox);yield return Wait(.3f);
            End(ok,"old save is Free play, new Campaign at plan values, slots apart in one session");yield break;
        }
        var camp1=Disk(campPath);var free1=Disk(freePath);
        if(scenario=="slots-2"){
            var a=c.Mine;
            bool campaign=c.shift.campaign&&c.Mode==CareerMode.Campaign&&a.balance==15000&&a.reputation==7&&a.jobs.Count==1;
            bool freeKept=free1!=null&&Ledger(free1,key)==expected;
            Record($"Restart with -careerMode campaign: campaign slot {campaign} ({Ledger(c.shift,key)}); shift.json unchanged {freeKept}");
            End(campaign&&freeKept,"campaign slot survives a restart");yield break;
        }
        bool freeLoaded=!c.shift.campaign&&c.Mode!=CareerMode.Campaign&&Ledger(c.shift,key)==expected;
        bool campKept=camp1!=null&&camp1.campaign&&camp1.accounts.Exists(x=>x.key==key&&x.reputation==7&&x.jobs.Count==1&&x.balance==15000);
        Record($"Restart without a mode: Free play slot {freeLoaded} ({Ledger(c.shift,key)}); campaign.json kept {campKept} ({(camp1==null?"missing":Ledger(camp1,key))})");
        End(freeLoaded&&campKept,"free play slot survives a restart");
    }

    // Each cheat tried the way a player would, in every mode.
    IEnumerator Attempts(string mode,bool locked){
        var car=s.Car;bool ok=true;
        void Check(string what,bool worked){
            bool pass=locked?!worked&&Notice.Contains("Sandbox"):worked;ok&=pass;
            Record($"{mode}  {what}: {(worked?"worked":"refused")}{(locked?"  · \""+Notice+"\"":"")}  {(pass?"ok":"FAIL")}");
        }
        int model=car.ModelType;HudActivate(1,0);yield return Wait(.2f);Check("change model",car.ModelType!=model);
        HudActivate(1,2);yield return null;Check("open tuning",(bool)HudField("tuningOpen"));
        int torque=SavedLevel(CarTuning.Setting.EngineTorque);
        SetHudField("tuningOpen",true);HudActivate(1,0,-1);yield return null;
        Check("adjust tuning",SavedLevel(CarTuning.Setting.EngineTorque)!=torque);
        SetHudField("tuningOpen",false);
        if(!locked)car.AdjustTuning(CarTuning.Setting.EngineTorque,1);
        HudActivate(1,4);yield return null;Check("super speed",car.SuperSpeed);
        HudActivate(1,5);yield return null;Check("super handling",car.SuperHandling);
        HudActivate(1,6);yield return null;Check("no damage",car.Immune);
        if(!locked)car.SetImmunity(false);
        HudActivate(1,7);yield return null;Check("open spawn",(bool)HudField("spawnMenu"));
        SetHudField("spawnMenu",false);
        // Spawning itself is unchanged Sandbox code; locked modes must refuse it even from an already-open spawn grid.
        if(locked){
            SetHudField("spawnMenu",true);var aircraft=s.Foot.Aircraft;HudActivate(1,DriveCar.Models.Length);yield return Wait(.3f);
            Check("spawn aircraft",s.Foot.Aircraft!=aircraft||(bool)HudField("spawnMenu"));
            SetHudField("spawnMenu",true);int before=car.ModelType;HudActivate(1,(before+1)%DriveCar.Models.Length);yield return Wait(.3f);
            Check("spawn car",car.ModelType!=before||(bool)HudField("spawnMenu"));
            SetHudField("spawnMenu",false);
        }
        int paint=car.PaintIndex;HudActivate(1,1);yield return null;
        bool painted=car.PaintIndex!=paint;ok&=painted;Record($"{mode}  paint: {(painted?"worked":"refused")}  {(painted?"ok":"FAIL")}");
        var here=s.PlayerPosition;CareerStreets.Stop far=null;
        foreach(var home in c.streets.homes)if(Vector3.Distance(home.curb,here)>150){far=home;break;}
        if(far!=null){MapTeleport(far.curb);yield return Wait(.8f);Check("map teleport",Vector3.Distance(s.PlayerPosition,here)>50);}
        else{ok=false;Record(mode+"  map teleport: no target");}
        yield return ok;
    }
    IEnumerator Repair(string mode){
        var car=s.Car;car.BulletDamage(30,car.transform.position,Vector3.up);float hurt=car.Condition;
        HudActivate(0,2);yield return null;
        bool fixedUp=hurt<100&&car.Condition>=100;
        Record($"{mode}  repair in place: condition {hurt:0} → {car.Condition:0}  {(fixedUp?"ok":"FAIL")}");
        yield return fixedUp;
    }
    IEnumerator Cheats(){
        yield return Until(()=>s.Ready,40);yield return Wait(1);
        bool ok=c.Mode==CareerMode.Sandbox;var car=s.Car;
        // Tuning is saved per model, so the Sandbox setup is made on the model the loophole checks swap to.
        const int swapped=5;car.SetModel(swapped,false);
        car.ResetTuning();car.AdjustTuning(CarTuning.Setting.EngineTorque,2);car.SuperSpeed=car.SuperHandling=true;car.SetImmunity(true);
        Record($"Sandbox setup on {DriveCar.Models[car.ModelType]}: torque level {car.Tuning.Level(CarTuning.Setting.EngineTorque)}, super speed {car.SuperSpeed}, handling {car.SuperHandling}, no damage {car.Immune}");
        foreach(var mode in new[]{CareerMode.FreePlay,CareerMode.Campaign}){
            // Loopholes: enter the mode as the pilot of a spawned aircraft in a swapped model; the mode must hand back the career car.
            c.SetMode(CareerMode.Sandbox);yield return Wait(.4f);
            car.SetModel(swapped,false);string spawn=s.Foot.SpawnAircraft(0);yield return Wait(.4f);
            if(s.Foot.Aircraft!=null){
                s.Foot.Interact();yield return Wait(1.6f);s.Foot.MapTeleport(CareerStreets.Flat(s.Foot.Aircraft.Door),out _);yield return Wait(.4f);
                s.Foot.Interact();yield return Wait(.6f);
            }
            var before=$"model {DriveCar.Models[car.ModelType]}, {s.Foot.Mode}, aircraft {s.Foot.Aircraft!=null} ({spawn})";
            c.SetMode(mode);yield return Wait(.6f);
            bool handedBack=car.ModelType==CareerEconomy.CareerCarModel&&s.Foot.Mode==DriverMode.Driving&&s.Foot.Aircraft==null;
            Record($"{DriverCareer.ModeName(mode)} entered from {before}: now {DriveCar.Models[car.ModelType]}, {s.Foot.Mode}, aircraft {s.Foot.Aircraft!=null}  {(handedBack?"ok":"FAIL")}");
            ok&=handedBack;
            // Read in the same frame: unpaused, the HUD closes the travel list on its next update.
            SetHudField("travelOpen",false);HudActivate(2,4);bool travel=(bool)HudField("travelOpen");
            bool travelOk=mode==CareerMode.Campaign?!travel&&Notice.Contains("Free play"):travel;
            Record($"{DriverCareer.ModeName(mode)}  travel menu {(travel?"opens":"refused")}{(travel?"":"  · \""+Notice+"\"")}  {(travelOk?"ok":"FAIL")}");
            ok&=travelOk;SetHudField("travelOpen",false);
            bool stripped=c.Mode==mode&&c.CheatsLocked&&car.Tuning.Level(CarTuning.Setting.EngineTorque)==CarTuning.Stock&&
                PhantomTorque==4&&!car.SuperSpeed&&!car.SuperHandling&&!car.Immune;
            Record($"{DriverCareer.ModeName(mode)}: locked {c.CheatsLocked}, torque runs at {car.Tuning.Display(CarTuning.Setting.EngineTorque)} (saved {DriveCar.Models[swapped]} level {PhantomTorque}), assists off {!car.SuperSpeed&&!car.SuperHandling&&!car.Immune}  {(stripped?"ok":"FAIL")}");
            ok&=stripped;
            var tries=Attempts(DriverCareer.ModeName(mode),true);while(tries.MoveNext())if(tries.Current is bool b)ok&=b;else yield return tries.Current;
            var fix=Repair(DriverCareer.ModeName(mode));while(fix.MoveNext())if(fix.Current is bool b)ok&=b;else yield return fix.Current;
            car.SuperSpeed=true;yield return Wait(.2f);
            Record($"{DriverCareer.ModeName(mode)}: a direct super speed set {(car.SuperSpeed?"stays on (UI-only lock)":"is cleared")}");car.SuperSpeed=false;
        }
        c.SetMode(CareerMode.Sandbox);yield return Wait(.6f);
        bool restored=c.Mode==CareerMode.Sandbox&&!c.CheatsLocked&&car.Tuning.Level(CarTuning.Setting.EngineTorque)==4&&car.ModelType==swapped;
        Record($"Sandbox again: locked {c.CheatsLocked}, torque back to {car.Tuning.Display(CarTuning.Setting.EngineTorque)}, model back to {DriveCar.Models[car.ModelType]}  {(restored?"ok":"FAIL")}");
        ok&=restored;
        var open=Attempts("Sandbox",false);while(open.MoveNext())if(open.Current is bool b)ok&=b;else yield return open.Current;
        var mend=Repair("Sandbox");while(mend.MoveNext())if(mend.Current is bool b)ok&=b;else yield return mend.Current;
        car.ResetTuning();
        End(ok,"cheats refused in Campaign and Free play, all available in Sandbox, repair free everywhere");
    }

    // Host plays Campaign; the guest's cheats lock with the host's mode and its account saves in the host's campaign.json.
    IEnumerator CampaignPair(){
        string campPath=Path.Combine(DriverCareer.Arg("-careerSave"),"campaign.json"),freePath=Path.Combine(DriverCareer.Arg("-careerSave"),"shift.json");
        if(role=="guest"){
            yield return Until(()=>c.Active&&c.Mode==CareerMode.Campaign,40);
            bool ok=c.Mode==CareerMode.Campaign&&c.CheatsLocked;var car=s.Car;
            Record($"Guest sees host mode {c.Mode}, locked {c.CheatsLocked}");
            HudActivate(1,4);yield return null;bool speed=car.SuperSpeed;string note=Notice;
            Record($"Guest super speed {(speed?"worked":"refused")}: \"{note}\"");ok&=!speed&&note.Contains("host's Campaign");
            var here=s.PlayerPosition;var target=here+new Vector3(120,0,0);MapTeleport(target);yield return Wait(.5f);
            bool moved=Vector3.Distance(s.PlayerPosition,here)>50;Record($"Guest teleport {(moved?"worked":"refused")}: \"{Notice}\"");ok&=!moved&&Notice.Contains("host's Campaign");
            ok&=car.Tuning.Level(CarTuning.Setting.EngineTorque)==CarTuning.Stock;
            c.Act("board");yield return Until(()=>c.Mine.offers.Count>0,20);
            if(c.Mine.offers.Count==0){End(false,"guest campaign offers");yield break;}
            c.Act("accept",c.Mine.offers[0].id);yield return Until(()=>c.Mine.jobs.Count==1,12);
            ok&=c.Mine.jobs.Count==1;Record($"Guest accepted job {(c.Mine.jobs.Count==1?c.Mine.jobs[0].id:-1)} in the host's Campaign");
            File.WriteAllText(Flag("guest-job"),"done");
            yield return Until(()=>!c.Active,30);yield return Wait(.3f);
            HudActivate(1,4);yield return null;bool unlocked=!c.CheatsLocked&&car.SuperSpeed;car.SuperSpeed=false;
            Record($"Host switched to Sandbox: guest mode {c.Mode}, super speed works {unlocked}");ok&=unlocked;
            File.WriteAllText(Flag("guest-done"),"done");
            End(ok,"guest follows host Campaign locks and unlocks in Sandbox");yield break;
        }
        yield return Wait(1);
        yield return ModeMenu(CareerMode.FreePlay);s.Car.Pause(false);yield return Wait(.4f);
        yield return ModeMenu(CareerMode.Campaign);yield return ScreenPhoto(Path.Combine(dir,role+"-campaign.jpg"));s.Car.Pause(false);
        bool hostOk=c.Mode==CareerMode.Campaign&&c.Mine.balance==15000;
        Record($"Host chose Campaign from the World menu: {c.Mode}, balance {CareerAccount.Cash(c.Mine.balance)}");
        yield return Until(()=>File.Exists(Flag("guest-job")),60);
        c.Save();var camp=Disk(campPath);var free=Disk(freePath);
        var guestAccount=c.guest==null?null:camp?.accounts.Find(a=>a.key==c.guest);
        bool slot=guestAccount!=null&&guestAccount.jobs.Count==1&&guestAccount.balance==15000&&(free==null||!free.accounts.Exists(a=>a.key==c.guest&&a.jobs.Count>0));
        Record($"Guest account {c.guest} in host campaign.json {guestAccount!=null}, jobs {guestAccount?.jobs.Count}, balance {(guestAccount==null?"-":CareerAccount.Cash(guestAccount.balance))}; shift.json {(free==null?"absent":"has no guest job")}");
        yield return ModeMenu(CareerMode.Sandbox);s.Car.Pause(false);
        yield return Until(()=>File.Exists(Flag("guest-done")),30);
        End(hostOk&&slot&&File.Exists(Flag("guest-done")),"host Campaign governs the pair and keeps the guest's account");
    }
}
