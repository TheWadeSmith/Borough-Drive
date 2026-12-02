using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

// Campaign and Free play run the economy, each in its own save slot. Sandbox has no economy and keeps every cheat.
public enum CareerMode { Sandbox,FreePlay,Campaign }

public sealed partial class DriverCareer : MonoBehaviour
{
    internal DistrictSession session;
    internal CareerStreets streets;
    internal CareerShift shift=new();
    internal string owner,guest;
    DistrictData loaded;
    string saveFolder,saveFile;
    readonly Dictionary<string,string> lastCar=new();
    bool board,history,loadedSave,wasGuest,restoreParking,explicitExplore;
    CareerShift localShiftBeforeJoin;
    bool ReportOpen=>Active&&shift.closed;
    bool ShortcutCanStart=>!explicitExplore&&!Guest&&!session.Link.IsHost;
    float nextSave,nextLight,previousGuestSpeed,nextGuestArchive;
    readonly Dictionary<int,Vector3> previousPositions=new();
    int focusedJob;
    public static bool MenuVisible {get;private set;}
    internal bool Guest=>session.Link.IsGuest;
    string guestAlias;internal string LocalKey=>Guest&&guestAlias!=null?guestAlias:owner;
    internal CareerAccount Mine=>shift.Account(LocalKey);
    internal bool Active=>shift.active;
    // A guest's shift is the host's view, so the guest's mode and cheat locks follow the host.
    internal CareerMode Mode=>!Active?CareerMode.Sandbox:shift.campaign?CareerMode.Campaign:CareerMode.FreePlay;
    internal bool CheatsLocked=>Active;
    internal string CheatLockNote=>Guest?"The host's "+ModeName(Mode)+" session locks this. It works in Sandbox.":
        ModeName(Mode)+" locks this. Switch to Sandbox in Esc → World → Session mode.";
    internal static string ModeName(CareerMode mode)=>mode==CareerMode.Campaign?"Campaign":mode==CareerMode.FreePlay?"Free play":"Sandbox";
    // The campaign is written for Downtown Frederick.
    internal static bool CampaignArea(byte mapId)=>mapId==1;
    internal int AudioCount{get{int n=0;foreach(var list in audioBank.Values)foreach(var clip in list)if(clip&&clip.length>.1f)n++;return n;}}
    internal float Hour=>shift.minutes%1440/60;
    public static string Arg(string key){
        var a=Environment.GetCommandLineArgs();int i=Array.IndexOf(a,key);return i>=0&&i+1<a.Length?a[i+1]:null;
    }
    void Awake(){
        session=GetComponent<DistrictSession>();
        compactHud=Arg("-careerCheck")==null&&PlayerPrefs.GetInt(CompactPreference,0)==1;
        string profile=Arg("-careerProfile")??PlayerPrefs.GetString("Borough.Career.Identity","");
        if(string.IsNullOrEmpty(profile)){profile=Guid.NewGuid().ToString("N");PlayerPrefs.SetString("Borough.Career.Identity",profile);PlayerPrefs.Save();}
        owner=profile;
        string dir=Arg("-careerSave")??(Arg("-careerCheck") is string test?Path.Combine(test,"CareerSave"):Path.Combine(Application.persistentDataPath,"Career"));
        Directory.CreateDirectory(dir);saveFolder=dir;LoadHost(session.OpenCampaign||Arg("-careerMode")=="campaign");
        if(!session.OpenCareer&&Arg("-careerCheck")==null){shift.active=false;restoreParking=false;}
        InitAudio();gameObject.AddComponent<CareerPlayCheck>().Init(this);
    }
    // Free play keeps the original shift.json, so saves from before the modes load there unchanged.
    string SlotFile(bool campaign)=>Path.Combine(saveFolder,campaign?"campaign.json":"shift.json");
    void LoadHost(bool campaign){
        saveFile=SlotFile(campaign);shift=new CareerShift{campaign=campaign};
        if(File.Exists(saveFile)){
            try{var disk=JsonUtility.FromJson<CareerShift>(File.ReadAllText(saveFile));if(disk!=null&&disk.accounts.Exists(a=>a.key==owner))shift=disk;}
            catch(Exception e){Debug.LogWarning("Career save read: "+e.Message);}
        }
        shift.campaign=campaign;loadedSave=true;restoreParking=shift.active;
    }
    internal void Save(){
        if(!loadedSave||Guest||!shift.active)return;
        if(session.Ready&&session.Car&&!restoreParking){
            if(Arg("-careerCheck")==null&&PlayerPrefs.GetString("Borough.Career.District","")!=session.Location.id)PlayerPrefs.SetString("Borough.Career.District",session.Location.id);
            var a=shift.Account(owner);a.parkedDistrict=session.Location.id;a.parkedAt=session.Car.Body.position;a.parkedHeading=session.Car.transform.eulerAngles.y;
            if(session.Link.Together&&guest!=null){var g=shift.Account(guest);g.parkedAt=session.Link.LastVehicle.position;g.parkedHeading=session.Link.LastVehicle.rotation.eulerAngles.y;g.parkedDistrict=session.Location.id;}
        }
        try{string tmp=saveFile+".tmp";File.WriteAllText(tmp,JsonUtility.ToJson(shift));
            if(File.Exists(saveFile))File.Replace(tmp,saveFile,null);else File.Move(tmp,saveFile);}
        catch(IOException e){Debug.LogWarning("Career save: "+e.Message);}
    }
    void OnApplicationQuit(){if(session&&session.Link)Save();}
    void OnDestroy(){MenuVisible=false;ReleasePeople();ReleaseUnits();if(heldAtClose){Time.timeScale=1;AudioListener.pause=false;}}
    void EnsureMap(){
        if(loaded==session.Map)return;
        loaded=session.Map;streets=new CareerStreets(loaded,session.Location.area!=null);ResetPoliceMap();ReleasePeople();
        previousPositions.Clear();routeJob=-1;manualPoint=null;guidance=null;
        if(restoreParking&&!Guest){restoreParking=false;var a=shift.Account(owner);
            if(a.parkedDistrict==session.Location.id&&a.parkedAt!=default)session.Car.Unstuck(a.parkedAt,Quaternion.Euler(0,a.parkedHeading,0));}
        if(!Guest)foreach(var a in shift.accounts)a.offers.Clear();
        Debug.Log($"Career map {session.DistrictName}: {streets.food.Count} restaurants, {streets.homes.Count} houses, {streets.curbs.Count} curbs.");
    }
    internal void SetMode(CareerMode next){
        if(Guest||!session.Ready||next==Mode)return;
        if(next==CareerMode.Sandbox){SetMissionMode(false);return;}
        bool campaign=next==CareerMode.Campaign;
        if(campaign&&!CampaignArea(session.MapId))return;
        if(shift.campaign!=campaign){
            if(Active)SetMissionMode(false);
            // Changing slot mid-session keeps the car where it is; the other slot's parking applies on its next cold start.
            LoadHost(campaign);restoreParking=false;focusedJob=0;
            foreach(var a in shift.accounts)a.offers.Clear();
            Debug.Log("Career slot "+Path.GetFileName(saveFile)+": day "+shift.day+", accounts "+shift.accounts.Count);
        }
        SetMissionMode(true);
    }
    internal void SetMissionMode(bool missions){
        if(Guest||!session.Ready)return;
        if(missions){
            explicitExplore=false;
            EnsureMap();StartShift();
            if(!shift.closed)Offers(Mine);
        }else{
            if(Active)Save();
            shift.active=false;explicitExplore=true;HideMissionPresentation();
        }
    }
    void HideMissionPresentation(){
        board=history=false;MenuVisible=false;menuStamp="";
        ReleaseUnits();ReleasePeople();voice.Stop();effects.Stop();
        guidance=null;maneuver="";routeJob=-1;nextGps=nextLight=0;
        previousPositions.Clear();
        if(heldAtClose){heldAtClose=false;Time.timeScale=1;AudioListener.pause=false;}
    }
    internal void OpenBoard(){if(Guest)return;explicitExplore=false;board=!shift.closed;Command(owner,"board",0);}
    internal void StartShift(){
        if(!shift.active){shift.active=true;shift.Account(owner);Save();}
    }
    internal void Act(string action,int id=0){
        if(Guest){session.Link.CareerRequest(owner,action,id);return;}Command(owner,action,id);
    }
    internal void Command(string key,string action,int id){
        if(!session.Ready||Guest)return;
        if(action=="join"){if(key!=owner){guest=key;shift.Account(key);}return;}
        if(key!=owner&&key!=guest)return;
        EnsureMap();var a=shift.Account(key);
        if(action=="board"){if(!Active&&(key!=owner||explicitExplore))return;StartShift();if(!shift.closed)Offers(a);return;}
        if(!Active)return;
        if(action=="morning"){if(key==owner&&shift.closed){shift.Morning();board=false;Save();}return;}
        if(shift.closed)return;
        var heat=shift.Case(key);
        if(action=="accept"){
            var j=a.offers.Find(x=>x.id==id);
            if(j==null||heat.state>=CareerHeat.Pursuit||!CanTake(a,j))return;
            a.jobs.Add(j);a.offers.Clear();a.Note("Accepted · "+j.pickup.name);Offers(a);Save();
        }else if(action=="handoff"){Interact(key,id);}else if(action=="surrender"&&heat.state>=CareerHeat.Pursuit&&Speed(key)<1){Resolve(key,true,"Surrender · Failed to stop");}
    }
    bool CanTake(CareerAccount a,CareerJob j)=>a.jobs.Count==0||a.jobs.Count==1&&!a.jobs[0].ride&&!j.ride&&a.jobs[0].district==session.Location.id&&Vector3.Distance(a.jobs[0].pickup.curb,j.pickup.curb)<200;
    internal Vector3 Position(string key)=>key==owner?session.PlayerPosition:session.Link.Friend.position;
    internal float Speed(string key)=>Driving(key)?(key==owner?session.Car.Speed:session.Link.LastVehicle.velocity.magnitude):
        (key==owner?session.Foot.Speed:session.Link.Friend.speed);
    internal bool Driving(string key)=>key==owner?session.Foot.Mode==DriverMode.Driving:session.Link.Friend.mode==DriverMode.Driving;
    internal bool InFriendCar(string key)=>key==owner?session.Foot.Snapshot().ride==1:session.Link.Friend.ride==1;
    internal string Other(string key)=>key==owner?guest:owner;
    string VehicleOwner(CareerJob j,CareerAccount a)=>!string.IsNullOrEmpty(j.driver)?j.driver:j.vehicle==1?Other(a.key):a.key;
    internal void Offers(CareerAccount a){
        if(a.offers.Count>0||a.jobs.Count>=2||shift.Case(a.key).state>=CareerHeat.Pursuit)return;
        var rng=new System.Random(unchecked(shift.serial*3571+shift.day));
        for(int slot=0;slot<3;slot++){
            bool ride=a.jobs.Count==0&&slot!=0;
            var starts=ride?streets.curbs:streets.food;var ends=ride?streets.curbs:streets.homes;
            if(starts.Count==0||ends.Count==0)continue;
            for(int attempt=0;attempt<25;attempt++){
                var pick=starts[rng.Next(starts.Count)];var drop=ends[rng.Next(ends.Count)];
                if(a.jobs.Count>0&&(a.jobs[0].ride||a.jobs[0].pickup.name==pick.name||Vector3.Distance(a.jobs[0].pickup.curb,pick.curb)>=200))continue;
                float metres=CareerStreets.Length(streets.LegalRoute(pick.curb,drop.curb));
                if(!float.IsFinite(metres)||metres<CareerEconomy.RouteMinMetres||metres>CareerEconomy.RouteMaxMetres)continue;
                float approach=CareerStreets.Length(streets.LegalRoute(Position(a.key),pick.curb));if(!float.IsFinite(approach))continue;
                int tier=rng.NextDouble()<CareerEconomy.PremiumChance(a.Rating)?2:0;
                a.offers.Add(new CareerJob{id=++shift.serial,district=session.Location.id,ride=ride,pickup=pick,drop=drop,metres=metres,
                    baseCents=ride?CareerEconomy.RidePay(metres):CareerEconomy.FoodPay(metres),estimate=CareerEconomy.Estimate(metres,approach),customer=tier,preference=rng.Next(3)});break;
            }
        }
    }
    internal void Interact(string actor,int id){
        var a=shift.accounts.Find(x=>x.jobs.Exists(j=>j.id==id));if(a==null)return;
        var j=a.jobs.Find(x=>x.id==id);
        bool assist=a.key!=actor;
        if(j.district!=session.Location.id||assist&&(j.ride||!session.Link.Together||!SharedBag(a,actor,j)))return;
        Vector3 at=Position(actor);bool onFoot=actor==owner?session.Foot.Mode==DriverMode.Walking:session.Link.Friend.mode==DriverMode.Walking;
        var stop=j.Target;string vehicle=j.aboard?VehicleOwner(j,a):InFriendCar(actor)?Other(actor):actor;
        if(j.ride&&(onFoot||(Driving(actor)?actor:InFriendCar(actor)?Other(actor):null)!=vehicle))return;
        if(j.ride&&j.aboard&&j.scared){
            if(Speed(vehicle)>1||!streets.SafeExit(at))return;
            Settle(a,j,true);return;
        }
        bool near=Vector3.Distance(at,j.ride?stop.curb:stop.door)<(j.ride?6:4);
        if(!near||(j.ride?Speed(vehicle)>1||onFoot:!onFoot))return;
        if(!j.aboard){
            j.aboard=true;
            j.driver=lastCar.TryGetValue(actor,out var last)?last:actor;
            j.vehicle=j.driver==a.key?0:1;
            a.Note((j.ride?"Passenger aboard · ":"Food collected · ")+j.drop.name);
            previousPositions[j.id]=at;
        }else{
            if(j.ride){var road=streets.Road(CareerStreets.Flat(stop.curb));var side=CareerStreets.Flat(stop.curb)-road.pos;
                j.wrongSide=Vector2.Dot(CareerStreets.Flat(at)-road.pos,side)<0;}
            Settle(a,j,false);
        }
        Save();
    }
    bool SharedBag(CareerAccount a,string actor,CareerJob j){
        string driver=VehicleOwner(j,a);if(string.IsNullOrEmpty(driver)||j.helper!=actor)return false;
        Vector3 car=driver==owner?session.Car.transform.position:session.Link.LastVehicle.position;
        return Vector3.Distance(Position(actor),car)<48&&Vector3.Distance(Position(a.key),car)<50;
    }
    internal void Settle(CareerAccount a,CareerJob j,bool early,bool wreckExit=false){
        if(!a.jobs.Remove(j))return;
        float fraction=1;
        string destination=j.drop.name;
        if(early){
            string driver=VehicleOwner(j,a);
            Vector3 at=wreckExit?(driver==owner?session.Car.transform.position:session.Link.LastVehicle.position):Position(driver);
            float remaining=CareerStreets.Length(streets.LegalRoute(at,j.drop.curb));
            float progress=Mathf.Clamp(j.metres-remaining,0,j.metres);
            fraction=Mathf.Clamp01(Mathf.Min(j.travelled,progress)/Mathf.Max(1,j.metres));
            destination="Early exit · "+streets.Road(CareerStreets.Flat(at)).street;
        }
        previousPositions.Remove(j.id);nextExitCheck.Remove(j.id);
        bool late=j.Eligible>j.estimate;
        bool missedCurb=j.ride&&j.wrongSide&&j.preference==2;
        int stars=wreckExit?0:early||j.rough?2:j.Eligible>j.estimate*1.25f?3:late||missedCurb?4:5;
        string why=wreckExit?"The car broke down and I had to get out.":early?"I asked to leave during the chase.":j.rough?"The driver caused a hard collision.":
            late?(j.ride?"We arrived after the estimate.":"The order arrived after the estimate."):
            missedCurb?"I asked for the other curb.":!j.ride?"The order arrived on time.":
            j.preference==2?"Right at my requested curb.":j.preference==0?"We arrived promptly.":"A comfortable ride.";
        int pay=Mathf.RoundToInt(j.baseCents*fraction);
        var e=new CareerEntry{wreckExit=wreckExit,job=j.id,label=destination,basePay=pay,bonus=early?0:j.Bonus,tip=early?0:Mathf.RoundToInt(pay*(j.customer==2?CareerEconomy.TipPremium:CareerEconomy.TipBudget)*stars/5),stars=stars,reason=why};
        a.Post(e);a.Note($"{stars}★ {why}  Base {CareerAccount.Cash(pay)} · Speed {CareerAccount.Cash(e.bonus)} · Tip {CareerAccount.Cash(e.tip)}");
        a.offers.Clear();Save();
    }
    readonly Dictionary<int,float> nextExitCheck=new();
    void TickJobs(float dt){
        foreach(var a in shift.accounts){
            if(a.key!=owner&&(!session.Link.Together||a.key!=guest))continue;
            for(int i=a.jobs.Count-1;i>=0;i--){
                var j=a.jobs[i];
                if(j.district!=session.Location.id)continue;
                string who=j.aboard?VehicleOwner(j,a):a.key;if(string.IsNullOrEmpty(who))continue;
                if(j.ride&&j.aboard&&(who==owner?session.Car.Condition<=0:
                    session.Link.Together&&session.Link.Peer&&session.Link.LastVehicle.health<=0)){
                    Settle(a,j,true,true);
                    continue;
                }
                if(j.ride&&j.scared&&(!nextExitCheck.TryGetValue(j.id,out float next)||Time.unscaledTime>=next)){
                    nextExitCheck[j.id]=Time.unscaledTime+3;
                    var vehicle=who==owner?session.Car.transform:session.Link.Peer?.transform;
                    var here=Position(who);
                    if(!j.hasExitStop||!streets.OpenExit(j.exitStop,vehicle)){
                        j.exitStop=streets.FindExitStop(here,vehicle);j.hasExitStop=j.exitStop!=null;
                    }
                }
                j.elapsed+=dt;if(shift.Case(who).cooperating)j.allowance+=dt;
                if(j.aboard){var p=Position(who);if(previousPositions.TryGetValue(j.id,out var last))j.travelled+=Mathf.Min(Vector3.Distance(p,last),60*dt);previousPositions[j.id]=p;}
            }
        }
    }
    void TrackCar(string key){
        if(Driving(key))lastCar[key]=key;
        else if(InFriendCar(key)&&Other(key)!=null){
            string other=Other(key);lastCar[key]=other;
            foreach(var j in shift.Account(other).jobs)if(!j.ride)j.helper=key;
            foreach(var j in shift.Account(key).jobs)if(!j.ride){j.helper=other;if(j.aboard){j.driver=other;j.vehicle=1;}}
        }
    }
    internal void Step(float dt){
        if(!shift.active||shift.closed)return;
        TrackCar(owner);if(session.Link.Together&&guest!=null)TrackCar(guest);
        dt=Mathf.Min(dt,(1740-shift.minutes)*2);
        TickPolice(owner,dt);if(session.Link.Together&&guest!=null)TickPolice(guest,dt);
        TickJobs(dt);shift.minutes+=dt*.5f;
        if(shift.minutes>=1739.9999f){shift.Close();ReleaseUnits();Save();}
    }
    [Serializable] internal class Packet { public CareerShift state;public string recipient; }
    internal string Wire(string key){
        string recipient=key==owner?key+"-guest":key;
        var view=new CareerShift{active=shift.active,campaign=shift.campaign,closed=shift.closed,day=shift.day,minutes=shift.minutes,serial=shift.serial,
            accounts=shift.accounts.FindAll(a=>a.key==owner||a.key==recipient),cases=shift.cases.FindAll(a=>a.target==owner||a.target==recipient)};
        return JsonUtility.ToJson(new Packet{state=view,recipient=recipient});
    }
    internal void Receive(string json){if(!Guest)return;var packet=JsonUtility.FromJson<Packet>(json);if(packet?.state?.accounts!=null){localShiftBeforeJoin??=shift;
            bool wasActive=Active;guestAlias=packet.recipient==owner?null:packet.recipient;shift=packet.state;
            if(!Active&&(wasActive||board||heldAtClose))HideMissionPresentation();
            ArchiveGuest(packet.recipient);}}
    void ArchiveGuest(string recipient){
        if(!shift.active)return;
        int latestReceipt=Mine.entries.Count;if(Time.unscaledTime<nextGuestArchive&&archiveCount==latestReceipt&&archiveDay==shift.day&&archiveClosed==shift.closed)return;
        archiveCount=latestReceipt;archiveDay=shift.day;archiveClosed=shift.closed;
        string host=shift.accounts.Find(a=>a.key!=recipient)?.key;if(string.IsNullOrWhiteSpace(host))return;
        string safe=string.Concat(Array.FindAll(host.ToCharArray(),ch=>char.IsLetterOrDigit(ch)||ch=='-'));
        string path=Path.Combine(Path.GetDirectoryName(saveFile),"Joined-"+safe+".json");
        string payload=JsonUtility.ToJson(Mine);if(payload==previousArchive)return;
        nextGuestArchive=Time.unscaledTime+3;
        try{File.WriteAllText(path+".tmp",payload);if(File.Exists(path))File.Replace(path+".tmp",path,null);else File.Move(path+".tmp",path);previousArchive=payload;}
        catch(IOException e){Debug.LogWarning("Guest receipt archive: "+e.Message);}
    }
    string previousArchive;int archiveCount=-1,archiveDay;bool archiveClosed;
    bool heldAtClose;
    float dispatchHeldSince=-1;
    void Update(){
        if(!session.Ready)return;
        bool remote=Guest;if(!session.Link.Together&&guest!=null){
            DropUnit(guest);DropUnit(guest+"-backup");DropOfficer(guest);shift.cases.RemoveAll(c=>c.target==guest);guest=null;peerCollision=0;
        }if(wasGuest&&!remote){
            guest=null;guestAlias=null;HideMissionPresentation();
            if(localShiftBeforeJoin!=null){shift=localShiftBeforeJoin;localShiftBeforeJoin=null;}
        }wasGuest=remote;
        ApplyCheatLock();
        if(remote&&session.Link.Together)session.Link.CareerHello(owner);
        var pad=BoroughPad.Device;
        bool padStreet=!BoroughPad.Blocked&&!PadTextEntry.Open&&!board&&!ReportOpen&&!session.Car.Paused&&!session.Car.MapOpen;
        bool dispatchPress=false,hudShortcut=false;
        if(!padStreet||pad==null)dispatchHeldSince=-1;
        else{
            if(pad.dpad.left.wasPressedThisFrame)dispatchHeldSince=Time.unscaledTime;
            if(dispatchHeldSince>=0){
                if(pad.dpad.left.isPressed&&Time.unscaledTime-dispatchHeldSince>=.55f&&(Active||HasDirections)){
                    hudShortcut=true;dispatchHeldSince=-1;
                }else if(pad.dpad.left.wasReleasedThisFrame){dispatchPress=true;dispatchHeldSince=-1;}
            }
        }
        MenuClick();var k=Keyboard.current;
        if((k?.f2Key.wasPressedThisFrame==true||hudShortcut)&&(Active||HasDirections)&&!shift.closed&&!session.Car.Paused&&!session.Car.MapOpen)
            ToggleHud();
        if((k?.jKey.wasPressedThisFrame==true||dispatchPress&&!hudShortcut)&&(Active||ShortcutCanStart)&&!ReportOpen&&!session.Car.Paused&&!session.Car.MapOpen){
            EnsureMap();board=!board;history=false;if(board)Act("board");
        }
        if(!shift.active){if(heldAtClose){heldAtClose=false;Time.timeScale=1;AudioListener.pause=false;}MenuVisible=board;if(manualPoint.HasValue){EnsureMap();Navigate();}return;}
        
        EnsureMap();
        if(!remote&&!shift.closed&&(!session.Car.Paused||session.Link.Together))Step(Time.deltaTime);
        if(heldAtClose!=shift.closed){heldAtClose=shift.closed;if(heldAtClose){session.Car.CloseMap();if(session.Car.Paused)session.Car.Pause(false);}
            Time.timeScale=heldAtClose?0:1;AudioListener.pause=heldAtClose;}
        MenuVisible=board||shift.closed;
        if(!shift.closed&&!session.Car.Paused){
            if(k?.yKey.wasPressedThisFrame==true||padStreet&&!hudShortcut&&!dispatchPress&&session.Foot.Mode!=DriverMode.Flying&&pad?.rightShoulder.wasPressedThisFrame==true)DoNearest();
            if(k?.kKey.wasPressedThisFrame==true)Act("surrender");
            if(k?.nKey.wasPressedThisFrame==true&&Mine.jobs.Count>1){focusedJob=1-focusedJob;routeJob=0;}
            if(board&&!history&&k!=null){if(k.digit1Key.wasPressedThisFrame)AcceptAt(0);if(k.digit2Key.wasPressedThisFrame)AcceptAt(1);if(k.digit3Key.wasPressedThisFrame)AcceptAt(2);}
        }
        if(Time.unscaledTime>=nextLight){nextLight=Time.unscaledTime+.35f;session.Extras.SetCareerLight(shift.minutes%1440);}
        PresentPolice();Navigate();
        PresentPeople();
        if(lastReceipt!=Mine.messageSerial){lastReceipt=Mine.messageSerial;receiptUntil=Time.unscaledTime+8;if(Mine.message.StartsWith("Passenger aboard")||Mine.message.StartsWith("Food collected"))Play("pickup",1);else if(Mine.message.Contains("★"))Play("delivered",1);else if(Mine.message.StartsWith("Passenger ·"))StartCoroutine(RiderLine(Mine.message.Contains("safe curb")?"exit":"thanks"));}
        if(!remote&&Time.unscaledTime>=nextSave){nextSave=Time.unscaledTime+12;Save();}
    }
    bool cheatLockApplied;int sandboxModel=-1;
    // Entering Campaign or Free play drops every assist, leaves any aircraft and puts the player back in the career car on stock
    // tuning. Sandbox restores the car model and the saved setup.
    void ApplyCheatLock(){
        bool locked=CheatsLocked;if(locked==cheatLockApplied)return;cheatLockApplied=locked;
        var car=session.Car;
        if(locked){
            car.SuperSpeed=car.SuperHandling=false;car.SetImmunity(false);session.Foot.DismissAircraft();
            if(car.ModelType!=CareerEconomy.CareerCarModel){sandboxModel=car.ModelType;car.SetModel(CareerEconomy.CareerCarModel,false);}
        }else if(sandboxModel>=0){car.SetModel(sandboxModel,false);sandboxModel=-1;}
        car.SetStockTuning(locked);
    }
    internal string CampaignTravelNote=>Guest?"The host's Campaign stays in Downtown Frederick.":
        "Campaign stays in Downtown Frederick. Switch to Free play in Esc → World → Session mode to explore other areas.";
    void AcceptAt(int i){if(i<Mine.offers.Count){Act("accept",Mine.offers[i].id);board=false;}}
    void DoNearest(){
        var selected=NearestJob();if(selected!=null)Act("handoff",selected.id);
    }
    CareerJob NearestJob(){
        CareerJob best=null;float near=float.PositiveInfinity;
        foreach(var a in shift.accounts)foreach(var j in a.jobs){
            if(j.district!=session.Location.id||a.key!=LocalKey&&(j.ride||j.helper!=LocalKey))continue;
            float d=Vector3.Distance(session.PlayerPosition,j.ride?j.Target.curb:j.Target.door);
            if(j.scared&&a.key==LocalKey)d=0;
            if(d<near){near=d;best=j;}
        }return best;
    }
}
