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
    bool board,loadedSave,wasGuest,restoreParking,explicitExplore;
    CareerShift localShiftBeforeJoin;
    bool ReportOpen=>Active&&shift.closed;
    bool ShortcutCanStart=>!explicitExplore&&!Guest&&!session.Link.IsHost;
    float nextSave,nextLight,nextGuestArchive,nextOffers;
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
        shift.campaign=campaign;
        foreach(var account in shift.accounts)
        {
            account.BackfillLedger(shift.day);account.offers.Clear();
            if(shift.closed)shift.RecordDay(account);
        }
        loadedSave=true;restoreParking=shift.active;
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
        previousPositions.Clear();peerCargoStarted=false;routeJob=-1;manualPoint=null;guidance=null;
        if(restoreParking&&!Guest){restoreParking=false;var a=shift.Account(owner);
            if(a.parkedDistrict==session.Location.id&&a.parkedAt!=default)session.Car.Unstuck(a.parkedAt,Quaternion.Euler(0,a.parkedHeading,0));}
        if(!Guest)foreach(var a in shift.accounts)a.offers.Clear();
        Debug.Log($"Career map {session.DistrictName}: {streets.food.Count} restaurants, {streets.packages.Count} parcel shops, {streets.homes.Count} houses, {streets.curbs.Count} curbs.");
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
        ClosePhone();glanceUntil=0;MenuVisible=false;menuStamp="";
        ReleaseUnits();ReleasePeople();voice.Stop();effects.Stop();
        guidance=null;maneuver="";routeJob=-1;nextGps=nextLight=0;
        previousPositions.Clear();
        if(heldAtClose){heldAtClose=false;Time.timeScale=1;AudioListener.pause=false;}
    }
    internal void OpenBoard()
    {
        if(Guest||shift.closed)return;
        explicitExplore=false;
        OpenPhone(force:true);
    }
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
        if(action=="bank"&&key==guest){requestedBank=id;sentBank=-1;return;}
        if(action=="morning"){if(key==owner&&shift.closed){shift.Morning();board=false;Save();}return;}
        if(shift.closed)return;
        var heat=shift.Case(key);
        if(action=="accept"){
            var j=a.offers.Find(x=>x.id==id);
            float now=Time.unscaledTime;
            if(j==null||j.expiresAt>0&&(now>=j.expiresAt||now<j.selectAfter)||heat.state>=CareerHeat.Pursuit||!CanTake(a,j))return;
            if(LocalJobs(a)>0)j.baseCents=Mathf.RoundToInt(j.baseCents*(1+CareerEconomy.StackExtraPay));
            a.jobs.Add(j);a.offers.Clear();a.Note("Accepted · "+j.pickup.name);Offers(a);Save();
            if(key==owner)FocusLocalJob(j.id);
        }else if(action=="handoff"){Interact(key,id);}else if(action=="surrender"&&heat.state>=CareerHeat.Pursuit&&Speed(key)<1){Resolve(key,true,"Surrender · Failed to stop");}
    }
    int LocalJobs(CareerAccount a)=>a.jobs.FindAll(j=>j.district==session.Location.id).Count;
    int StackLimit(CareerAccount a,CareerJob job)=>job.ride?1:job.package?(a.Tier>=3?3:1):2;
    bool CanTake(CareerAccount a,CareerJob offer)
    {
        foreach(var job in a.jobs)
        {
            if(job.district!=session.Location.id)continue;
            if(job.ride||offer.ride||job.package!=offer.package||Vector3.Distance(job.pickup.curb,offer.pickup.curb)>=200)
                return false;
        }
        return LocalJobs(a)<StackLimit(a,offer);
    }
    internal bool AllowsPackages(CareerAccount a)=>!shift.campaign||a.Tier>=1;
    internal bool AllowsRides(CareerAccount a)=>!shift.campaign||a.Tier>=2;
    internal Vector3 Position(string key)=>key==owner?session.PlayerPosition:session.Link.Friend.position;
    internal float Speed(string key)=>Driving(key)?(key==owner?session.Car.Speed:session.Link.LastVehicle.velocity.magnitude):
        (key==owner?session.Foot.Speed:session.Link.Friend.speed);
    internal bool Driving(string key)=>key==owner?session.Foot.Mode==DriverMode.Driving:session.Link.Friend.mode==DriverMode.Driving;
    internal bool InFriendCar(string key)=>key==owner?session.Foot.Snapshot().ride==1:session.Link.Friend.ride==1;
    internal string Other(string key)=>key==owner?guest:owner;
    string VehicleOwner(CareerJob j,CareerAccount a)=>!string.IsNullOrEmpty(j.driver)?j.driver:j.vehicle==1?Other(a.key):a.key;
    internal void Offers(CareerAccount a)
    {
        if(shift.Case(a.key).state>=CareerHeat.Pursuit){a.offers.Clear();return;}
        var district=session.Location.id;
        var active=a.jobs.Find(j=>j.district==district);
        if(active!=null&&LocalJobs(a)>=StackLimit(a,active)){a.offers.Clear();return;}
        float now=Time.unscaledTime;
        bool fresh=a.offers.Count==0;
        var rng=new System.Random(unchecked((shift.serial+1)*3571+shift.day+(int)now));
        for(int slot=0;slot<3;slot++)
        {
            var old=a.offers.Find(j=>j.offerSlot==slot);
            if(old!=null&&now<old.expiresAt)continue;
            if(old!=null)a.offers.Remove(old);
            bool parcels=AllowsPackages(a)&&streets.packages.Count>0&&streets.homes.Count>0;
            bool rides=AllowsRides(a)&&streets.curbs.Count>1;
            bool food=streets.food.Count>0&&streets.homes.Count>0;
            var kind=active!=null?(active.package?2:0):OfferKind(a,slot,food,parcels,rides,fresh,rng);
            var offer=RollOffer(a,active,kind,slot,rng);
            if(offer==null&&active==null)
            {
                if(kind!=0&&food)offer=RollOffer(a,null,0,slot,rng);
                if(offer==null&&kind!=2&&parcels)offer=RollOffer(a,null,2,slot,rng);
                if(offer==null&&kind!=1&&rides)offer=RollOffer(a,null,1,slot,rng);
            }
            if(offer==null)continue;
            offer.expiresAt=now+CareerEconomy.OfferLifetime;
            offer.selectAfter=old==null?now:now+.5f;
            a.offers.Add(offer);
        }
        a.offers.Sort((left,right)=>left.offerSlot.CompareTo(right.offerSlot));
    }
    int OfferKind(CareerAccount a,int slot,bool food,bool parcels,bool rides,bool fresh,System.Random rng)
    {
        if(shift.campaign&&a.unlockDay==shift.day)
        {
            if(slot==0&&food)return 0;
            if(a.Tier==1&&parcels)return 2;
            if(a.Tier==2&&rides)return 1;
        }
        // Show all available work on a fresh board, then use the configured mix on refresh.
        if(fresh)
        {
            if(slot==0&&food)return 0;
            if(food&&parcels&&rides)return slot==1?2:1;
            if(slot==1&&parcels)return 2;
            if(slot==1&&rides)return 1;
        }
        int mix=rng.Next((food?10:0)+(parcels?10:0)+(rides?12:0));
        if(food&&mix<10)return 0;
        if(parcels&&mix<(food?20:10))return 2;
        return rides?1:parcels?2:0;
    }
    CareerJob RollOffer(CareerAccount a,CareerJob active,int kind,int slot,System.Random rng)
    {
        bool ride=kind==1,package=kind==2;
        var starts=ride?streets.curbs:package?streets.packages:streets.food;
        var ends=ride?streets.curbs:streets.homes;
        if(starts.Count==0||ends.Count==0)return null;
        for(int attempt=0;attempt<25;attempt++)
        {
            var pick=starts[package&&attempt<5?0:rng.Next(starts.Count)];
            var drop=ends[rng.Next(ends.Count)];
            if(active!=null&&(!package&&active.pickup.name==pick.name||Vector3.Distance(active.pickup.curb,pick.curb)>=200))continue;
            if(a.offers.Exists(other=>other.pickup==pick&&other.drop==drop)||a.jobs.Exists(other=>other.drop.name==drop.name&&other.district==session.Location.id))continue;
            float metres=CareerStreets.Length(streets.LegalRoute(pick.curb,drop.curb,out float outbound));
            if(!float.IsFinite(metres)||metres<CareerEconomy.RouteMinMetres||metres>CareerEconomy.RouteMaxMetres||outbound>NoticeableWrongWay)continue;
            float approach=CareerStreets.Length(streets.LegalRoute(Position(a.key),pick.curb,out float inbound));
            if(!float.IsFinite(approach)||inbound>NoticeableWrongWay)continue;
            int customer=rng.NextDouble()<CareerEconomy.PremiumChance(a.Rating)?2:0;
            bool premiumRide=ride&&a.Tier>=3&&a.Rating>=CareerEconomy.TierRatingGate[3]&&customer==2;
            bool vipRide=premiumRide&&a.Tier>=4&&a.Rating>=CareerEconomy.TierRatingGate[4]&&rng.Next(3)==0;
            CargoType cargo=package?(a.Tier>=2&&slot==1?CargoType.Fragile:rng.Next(3)==0?CargoType.Sturdy:CargoType.Standard):CargoType.Standard;
            int pay=ride?Mathf.RoundToInt(CareerEconomy.RidePay(metres)*(vipRide?CareerEconomy.VipMult:premiumRide?CareerEconomy.PremiumRideMult:1)):
                package?CareerEconomy.PackagePay(metres,cargo):CareerEconomy.FoodPay(metres);
            return new CareerJob{id=++shift.serial,district=session.Location.id,ride=ride,package=package,premiumRide=premiumRide,vipRide=vipRide,
                cargoType=cargo,pickup=pick,drop=drop,metres=metres,offerSlot=slot,
                baseCents=pay,estimate=CareerEconomy.Estimate(metres,approach),customer=customer,preference=vipRide?1:rng.Next(3)};
        }
        return null;
    }
    internal void Interact(string actor,int id){
        var a=shift.accounts.Find(x=>x.jobs.Exists(j=>j.id==id));if(a==null)return;
        var j=a.jobs.Find(x=>x.id==id);
        bool assist=a.key!=actor;
        if(j.district!=session.Location.id||(actor==owner?session.Foot.Health:session.Foot.PeerHealth)<=0||
            assist&&(j.ride||!session.Link.Together||!SharedBag(a,actor,j)))return;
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
            if(session.Link.Together&&guest!=null)SyncPeerCargo(guest,session.Link.Friend);
            j.aboard=true;
            j.driver=lastCar.TryGetValue(actor,out var last)?last:actor;
            j.vehicle=j.driver==a.key?0:1;
            a.Note((j.ride?"Passenger aboard · ":j.package?"Package collected · ":"Food collected · ")+j.drop.name);
            previousPositions[j.id]=at;
        }else{
            if(j.ride){var road=streets.Road(CareerStreets.Flat(stop.curb));var side=CareerStreets.Flat(stop.curb)-road.pos;
                j.wrongSide=Vector2.Dot(CareerStreets.Flat(at)-road.pos,side)<0;}
            Settle(a,j,false,helper:assist?actor:null);
            return;
        }
        Save();
    }
    bool SharedBag(CareerAccount a,string actor,CareerJob j){
        string driver=VehicleOwner(j,a);if(string.IsNullOrEmpty(driver)||j.helper!=actor)return false;
        Vector3 car=driver==owner?session.Car.transform.position:session.Link.LastVehicle.position;
        return Vector3.Distance(Position(actor),car)<48&&Vector3.Distance(Position(a.key),car)<50;
    }
    internal void Settle(CareerAccount a,CareerJob j,bool early,bool wreckExit=false,string helper=null){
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
        if(!j.ride&&j.blamedCargoLoss>100-CareerEconomy.CargoFullPay)
        {
            float blamedCondition=100-j.blamedCargoLoss;
            stars=Mathf.Min(stars,blamedCondition<=CareerEconomy.CargoZeroPay?0:blamedCondition<CareerEconomy.CargoNoTip?2:4);
            why=stars==0?"Cargo was destroyed.":blamedCondition<CareerEconomy.CargoNoTip?
                (j.package?"Items arrived damaged.":"Food was spilled."):(j.package?"Box was dented.":"Order was shaken.");
        }
        if(!j.ride&&j.cargoLoss>j.blamedCargoLoss&&j.Condition<CareerEconomy.CargoFullPay)
            why+=" Other-vehicle impact reduced cargo pay.";
        float cargoScale=j.ride?1:CareerEconomy.CargoPay(j.Condition);
        int pay=Mathf.RoundToInt(j.baseCents*fraction*cargoScale);
        var e=new CareerEntry{wreckExit=wreckExit,reviewed=true,job=j.id,label=destination,basePay=pay,
            bonus=early?0:Mathf.RoundToInt(j.Bonus*cargoScale),
            tip=early||!j.ride&&j.Condition<CareerEconomy.CargoNoTip?0:Mathf.RoundToInt(pay*(j.customer==2?CareerEconomy.TipPremium:CareerEconomy.TipBudget)*stars/5),
            stars=stars,reason=why};
        Post(a,e,j.ride?"Ride":j.package?"Package":"Food");
        a.AddReputation(CareerEconomy.RepStars[stars],shift.day);
        if(helper!=null&&helper!=a.key&&pay>0)
            Post(shift.Account(helper),new CareerEntry{job=j.id,label=destination,basePay=Mathf.RoundToInt(pay*CareerEconomy.AssistShare),
                reason="Helped with a shared delivery."},"Assist");
        a.Note($"{stars}★ {why}  Base {CareerAccount.Cash(pay)} · Speed {CareerAccount.Cash(e.bonus)} · Tip {CareerAccount.Cash(e.tip)}");
        a.offers.Clear();Save();
    }
    void Post(CareerAccount account,CareerEntry receipt,string category)
    {
        receipt.day=shift.day;receipt.minutes=shift.minutes;receipt.category=category;
        account.Post(receipt);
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
        if(Time.unscaledTime>=nextOffers)
        {
            nextOffers=Time.unscaledTime+1;
            if(board)Offers(Mine);
            if(session.Link.Together&&guest!=null)Offers(shift.Account(guest));
        }
        if(shift.minutes>=1739.9999f){shift.Close();ReleaseUnits();Save();}
    }
    [Serializable] internal class Packet
    {
        public CareerShift state;
        public string recipient;
        public float offerClock;
        public bool hasBank;
        public BankPageData bank;
    }
    float receivedOfferClock,receivedOfferAt;
    float OfferClock=>Guest?receivedOfferClock+Time.unscaledTime-receivedOfferAt:Time.unscaledTime;
    internal string Wire(string key)
    {
        string recipient=key==owner?key+"-guest":key;
        var account=shift.Account(recipient);
        var host=shift.Account(owner);
        var view=new CareerShift{active=shift.active,campaign=shift.campaign,closed=shift.closed,day=shift.day,
            minutes=shift.minutes,serial=shift.serial,cases=shift.cases.FindAll(c=>c.target==owner||c.target==recipient)};
        view.accounts.Add(PrivateView(account));
        view.accounts.Add(PublicView(host,recipient));
        var bank=BankUpdate(account);
        return JsonUtility.ToJson(new Packet{state=view,recipient=recipient,offerClock=Time.unscaledTime,hasBank=bank!=null,bank=bank});
    }
    internal void Receive(string json)
    {
        if(!Guest)return;
        var packet=JsonUtility.FromJson<Packet>(json);
        if(packet?.state?.accounts==null)return;
        localShiftBeforeJoin??=shift;
        bool wasActive=Active;
        if(shift.campaign!=packet.state.campaign)ClearGuestBank();
        guestAlias=packet.recipient==owner?null:packet.recipient;
        shift=packet.state;
        receivedOfferClock=packet.offerClock;receivedOfferAt=Time.unscaledTime;
        if(packet.hasBank&&board&&bankApp&&packet.bank.accountKey==LocalKey)receivedBank=packet.bank;
        if(!Active&&(wasActive||board||heldAtClose))HideMissionPresentation();
        if(pendingAccept!=0&&Mine.jobs.Exists(j=>j.id==pendingAccept))
        {
            FocusLocalJob(pendingAccept);
            pendingAccept=0;
            ClosePhone();
        }
        ArchiveGuest(packet.recipient);
    }
    void ArchiveGuest(string recipient)
    {
        if(!shift.active)return;
        var account=Mine;
        string host=shift.accounts.Find(a=>a.key!=recipient)?.key;
        if(string.IsNullOrWhiteSpace(host))return;
        string mode=shift.campaign?"campaign":"freeplay";
        if(host!=guestArchiveHost||mode!=guestArchiveMode||account.key!=guestArchiveKey)
        {
            ResetGuestArchive();guestArchiveHost=host;guestArchiveMode=mode;guestArchiveKey=account.key;
            string safe=string.Concat(Array.FindAll(host.ToCharArray(),ch=>char.IsLetterOrDigit(ch)||ch=='-'));
            using var sha=System.Security.Cryptography.SHA256.Create();
            string seed=host+"\n"+account.key;
            string tag=BitConverter.ToString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(seed)),0,8).Replace("-","");
            guestArchivePath=Path.Combine(saveFolder,$"Joined-{safe}-{tag}-{mode}.json");
            try
            {
                if(File.Exists(guestArchivePath))
                {
                    var disk=JsonUtility.FromJson<CareerAccount>(File.ReadAllText(guestArchivePath));
                    if(disk?.key==account.key)
                    {
                        guestArchiveLines.AddRange(disk.ledger??disk.entries??new List<CareerEntry>());
                        if(disk.dayHistory!=null)guestArchiveDays.AddRange(disk.dayHistory);
                    }
                }
            }
            catch(Exception e){Debug.LogWarning("Guest receipt archive read: "+e.Message);}
        }
        int latestReceipt=account.messageSerial;
        bool bankChanged=receivedBank!=null&&receivedBank!=archivedBank;
        if(!bankChanged&&Time.unscaledTime<nextGuestArchive&&archiveCount==latestReceipt&&archiveDay==shift.day&&archiveClosed==shift.closed)return;
        archiveCount=latestReceipt;archiveDay=shift.day;archiveClosed=shift.closed;
        foreach(var entry in account.entries)ArchiveLine(entry);
        if(bankChanged)
        {
            foreach(var entry in receivedBank.lines)ArchiveLine(entry);
            foreach(var day in receivedBank.totals)
            {
                guestArchiveDays.RemoveAll(value=>value.day==day.day);
                guestArchiveDays.Add(day);
            }
            guestArchiveDays.Sort((a,b)=>a.day.CompareTo(b.day));
            archivedBank=receivedBank;
        }
        guestArchiveLines.RemoveAll(entry=>entry.day<=shift.day-7);
        guestArchiveLines.Sort((a,b)=>a.day!=b.day?a.day.CompareTo(b.day):a.minutes.CompareTo(b.minutes));
        var archive=PrivateView(account);
        archive.ledger=guestArchiveLines;archive.dayHistory=guestArchiveDays;
        string payload=JsonUtility.ToJson(archive);if(payload==previousArchive)return;
        nextGuestArchive=Time.unscaledTime+3;
        try
        {
            string tmp=guestArchivePath+".tmp";
            File.WriteAllText(tmp,payload);
            if(File.Exists(guestArchivePath))File.Replace(tmp,guestArchivePath,null);else File.Move(tmp,guestArchivePath);
            previousArchive=payload;
        }
        catch(IOException e){Debug.LogWarning("Guest receipt archive: "+e.Message);}
    }
    readonly List<CareerEntry> guestArchiveLines=new();
    readonly List<CareerDay> guestArchiveDays=new();
    void ArchiveLine(CareerEntry entry)
    {
        if(!guestArchiveLines.Exists(line=>line.day==entry.day&&line.minutes==entry.minutes&&line.job==entry.job&&line.category==entry.category&&line.label==entry.label))
            guestArchiveLines.Add(entry);
    }
    void ResetGuestArchive()
    {
        guestArchiveLines.Clear();guestArchiveDays.Clear();
        guestArchivePath=guestArchiveHost=guestArchiveMode=guestArchiveKey=previousArchive=null;archiveCount=-1;
        archivedBank=null;nextGuestArchive=0;
    }
    string previousArchive,guestArchivePath,guestArchiveHost,guestArchiveMode,guestArchiveKey;
    BankPageData archivedBank;
    int archiveCount=-1,archiveDay;
    bool archiveClosed;
    bool heldAtClose;
    float dispatchHeldSince=-1;
    void Update(){
        if(!session.Ready)return;
        bool remote=Guest;if(!session.Link.Together&&guest!=null){
            DropUnit(guest);DropUnit(guest+"-backup");DropOfficer(guest);shift.cases.RemoveAll(c=>c.target==guest);guest=null;peerCargoStarted=false;ResetBankSync();
        }if(wasGuest&&!remote){
            guest=null;guestAlias=null;HideMissionPresentation();ResetBankSync();ResetGuestArchive();
            if(localShiftBeforeJoin!=null){shift=localShiftBeforeJoin;localShiftBeforeJoin=null;}
        }wasGuest=remote;
        ApplyCheatLock();
        if(remote&&session.Link.Together)session.Link.CareerHello(owner);
        UpdatePhoneInterruptions();
        var pad=BoroughPad.Device;
        bool padStreet=!BoroughPad.Blocked&&!PadTextEntry.Open&&!board&&!ReportOpen&&!session.Car.Paused&&!session.Car.MapOpen;
        bool dispatchPress=board&&!BoroughPad.Blocked&&pad?.dpad.left.wasPressedThisFrame==true;
        bool hudShortcut=false;
        if(!padStreet||pad==null)dispatchHeldSince=-1;
        else{
            if(pad.dpad.left.wasPressedThisFrame)dispatchHeldSince=Time.unscaledTime;
            if(dispatchHeldSince>=0){
                if(pad.dpad.left.isPressed&&Time.unscaledTime-dispatchHeldSince>=.55f&&(Active||HasDirections)){
                    hudShortcut=true;dispatchHeldSince=-1;
                }else if(pad.dpad.left.wasReleasedThisFrame){dispatchPress=true;dispatchHeldSince=-1;}
            }
        }
        var k=Keyboard.current;
        bool wasPhone=board;
        bool phoneShortcut=k?.jKey.wasPressedThisFrame==true||dispatchPress&&!hudShortcut;
        if(!phoneShortcut)MenuClick();
        if((k?.f2Key.wasPressedThisFrame==true||hudShortcut)&&(Active||HasDirections)&&!shift.closed&&!session.Car.Paused&&!session.Car.MapOpen)
            ToggleHud();
        if(phoneShortcut&&(Active||ShortcutCanStart)&&!ReportOpen&&!session.Car.Paused&&!session.Car.MapOpen&&!session.Foot.WheelOpen)
        {
            if(wasPhone)ClosePhone();else OpenPhone();
            if(dispatchPress&&!GlanceOpen)BoroughPad.Consume();
        }
        if(!shift.active){if(heldAtClose){heldAtClose=false;Time.timeScale=1;AudioListener.pause=false;}MenuVisible=board;if(manualPoint.HasValue){EnsureMap();Navigate();}return;}
        
        EnsureMap();
        if(!remote&&!shift.closed&&(!session.Car.Paused||session.Link.Together))Step(Time.deltaTime);
        if(heldAtClose!=shift.closed){heldAtClose=shift.closed;if(heldAtClose){session.Car.CloseMap();if(session.Car.Paused)session.Car.Pause(false);}
            Time.timeScale=heldAtClose?0:1;AudioListener.pause=heldAtClose;}
        MenuVisible=board||shift.closed;
        if(!shift.closed&&!session.Car.Paused){
            if(!board&&!wasPhone&&(k?.yKey.wasPressedThisFrame==true||
                padStreet&&!hudShortcut&&!dispatchPress&&pad?.rightShoulder.wasPressedThisFrame==true))DoNearest();
            if(k?.kKey.wasPressedThisFrame==true)Act("surrender");
            if(!board&&k?.nKey.wasPressedThisFrame==true)CycleLocalJobs();
            if(board&&!bankApp&&k!=null){if(k.digit1Key.wasPressedThisFrame)AcceptAt(0);if(k.digit2Key.wasPressedThisFrame)AcceptAt(1);if(k.digit3Key.wasPressedThisFrame)AcceptAt(2);}
        }
        if(Time.unscaledTime>=nextLight){nextLight=Time.unscaledTime+.35f;session.Extras.SetCareerLight(shift.minutes%1440);}
        PresentPolice();Navigate();
        PresentPeople();
        if(lastReceipt!=Mine.messageSerial){lastReceipt=Mine.messageSerial;receiptUntil=Time.unscaledTime+8;if(Mine.message.StartsWith("Passenger aboard")||Mine.message.StartsWith("Food collected")||Mine.message.StartsWith("Package collected"))Play("pickup",1);else if(Mine.message.Contains("★"))Play("delivered",1);else if(Mine.message.StartsWith("Passenger ·"))StartCoroutine(RiderLine(Mine.message.Contains("safe curb")?"exit":"thanks"));}
        if(remote&&!session.Link.Together)ClearGuestBank();
        if(!remote&&Time.unscaledTime>=nextSave){nextSave=Time.unscaledTime+12;Save();}
    }
    bool cheatLockApplied;int sandboxModel=-1;
    // Entering Campaign or Free play drops every assist, leaves any aircraft and puts the player back in the career car on stock
    // tuning. Sandbox restores the car model and the saved setup.
    void ApplyCheatLock(){
        bool locked=CheatsLocked;if(locked==cheatLockApplied)return;cheatLockApplied=locked;
        var car=session.Car;
        if(locked){
            car.SuperSpeed=car.SuperHandling=car.SuperImpact=false;car.SetImmunity(false);session.Foot.DismissAircraft();
            if(car.ModelType!=CareerEconomy.CareerCarModel){sandboxModel=car.ModelType;car.SetModel(CareerEconomy.CareerCarModel,false);}
        }else if(sandboxModel>=0){car.SetModel(sandboxModel,false);sandboxModel=-1;}
        car.SetStockTuning(locked);
    }
    internal string CampaignTravelNote=>Guest?"The host's Campaign stays in Downtown Frederick.":
        "Campaign stays in Downtown Frederick. Switch to Free play in Esc → World → Session mode to explore other areas.";
    void AcceptAt(int i){if(i<Mine.offers.Count)AcceptMenuOffer(Mine.offers[i].id);}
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
