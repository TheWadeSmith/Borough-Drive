// Temporary QA probe for lot cars. Not committed. Compiles against main (no ZZ_AFTER) and against the branch (ZZ_AFTER).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Debug=UnityEngine.Debug;

public sealed class ZzParkedProbe : MonoBehaviour
{
    static string Arg(string k)=>DriverCareer.Arg(k);
    string dir,tag,mode,role;DistrictSession s;int failures;Keyboard keys;Gamepad pad;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Early(){
        if(Arg("-parkedProbe")==null)return;
        var areas=Arg("-probeAreas")??Path.Combine(Arg("-parkedProbe"),"no-areas");Directory.CreateDirectory(areas);
        LocationCatalog.CheckUserFolder=areas;
    }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Begin(){
        if(Arg("-parkedProbe")==null)return;
        var p=new GameObject("Parked probe").AddComponent<ZzParkedProbe>();
        p.dir=Arg("-parkedProbe");p.tag=Arg("-probeTag")??"run";p.mode=Arg("-probeMode")??"census";p.role=Arg("-probeRole")??"solo";
        Directory.CreateDirectory(p.dir);Application.runInBackground=true;
    }
    string Out=>Path.Combine(dir,tag+".txt");
    void Note(string line){File.AppendAllText(Out,line+"\n");Debug.Log("PROBE "+line);}
    void Check(bool ok,string what){Note((ok?"PASS ":"FAIL ")+what);if(!ok)failures++;}
    static string F(double v,string f="0.00")=>v.ToString(f,CultureInfo.InvariantCulture);
    void Update(){AudioListener.volume=0;}
    void Finish(){Note("Failures "+failures);Application.Quit(failures==0?0:2);}
    bool Host=>role=="host";
    string Marker(string who,string stage)=>Path.Combine(Arg("-probeSync")??dir,who+"-"+stage);
    IEnumerator Other(string stage,float timeout=240){
        string file=Marker(Host?"guest":"host",stage);float end=Time.realtimeSinceStartup+timeout;
        while(!File.Exists(file)&&Time.realtimeSinceStartup<end)yield return null;
        Check(File.Exists(file),"peer reached "+stage);
    }
    IEnumerator Sync(string stage){File.WriteAllText(Marker(role,stage),"ok");yield return Other(stage);}
    void Press(params Key[] k)=>InputSystem.QueueStateEvent(keys,new KeyboardState(k));
    IEnumerator Tap(Key k){Press(k);yield return null;yield return null;Press();yield return null;yield return null;}
    void Stand(Vector3 p,Quaternion facing){
        var cc=s.Foot.Avatar.GetComponent<CharacterController>();cc.enabled=false;
        if(Physics.Raycast(p+Vector3.up*2,Vector3.down,out var h,5,1,QueryTriggerInteraction.Ignore))p=h.point;
        s.Foot.Avatar.SetPositionAndRotation(p+Vector3.up*.05f,facing);cc.enabled=true;Physics.SyncTransforms();
    }
    IEnumerator Until(Func<bool> yes,float timeout=20){float end=Time.realtimeSinceStartup+timeout;while(!yes()&&Time.realtimeSinceStartup<end)yield return null;}

    // ---- lot car access that works on both builds: the proxies are children named "Parked <id>" ----
    List<Transform> Proxies(bool activeOnly=true){
        var list=new List<Transform>();
        var fleet=s.ParkedFleet;if(!fleet)return list;
        foreach(Transform t in fleet.transform)if(t.name.StartsWith("Parked ",StringComparison.Ordinal)&&t.GetComponent<BoxCollider>()&&(!activeOnly||t.gameObject.activeSelf))list.Add(t);
        list.Sort((a,b)=>string.CompareOrdinal(a.name,b.name));return list;
    }
    int ModelOf(Transform t)=>Array.FindIndex(CityFleet.Current.vehicles,v=>v.combined==t.GetComponent<MeshFilter>().sharedMesh);
    int LiveLotSlots(){
        int n=0;
#if ZZ_AFTER
        for(int i=StreetTraffic.Capacity;i<s.Traffic.Count;i++)if(s.Traffic.VehicleTransform(i))n++;
#endif
        return n;
    }
    string Traffic()=>$"road active {s.Traffic.ActiveCount}, slots in use {s.Traffic.Count}, target {s.Traffic.Target}, density {s.Traffic.Density}, lot slots live {LiveLotSlots()}";

    IEnumerator Load(){
        File.Delete(Out);
        Application.logMessageReceived+=(message,stack,type)=>{
            if(type==LogType.Exception&&!stack.Contains("DriverCareer")&&!message.Contains("InitializeNavMeshPath")){Note("EXCEPTION "+message+" "+stack.Replace("\n"," | "));failures++;}
        };
        yield return null;yield return null;
        s=FindAnyObjectByType<DistrictSession>();
        InputSystem.settings.backgroundBehavior=InputSettings.BackgroundBehavior.IgnoreFocus;
        keys=DriveSmoke.AddCareerKeyboard();pad=DriveSmoke.CareerPad();
        string wanted=Arg("-probeMap")??"downtown-frederick";int choice=-1;
        for(int i=0;i<LocationCatalog.All.Count;i++)if(LocationCatalog.All[i].id.Contains(wanted))choice=i;
        if(choice<0){Check(false,"district "+wanted+" not found: "+string.Join(", ",LocationCatalog.All.Select(a=>a.id)));Finish();yield break;}
        var load=Stopwatch.StartNew();
        if(Host||role=="guest")yield return Pair(choice,load);
        else{
            s.Begin(false,(byte)choice);
            float end=Time.realtimeSinceStartup+600;
            while(!s.Ready&&Time.realtimeSinceStartup<end)yield return null;
        }
        if(!s.Ready){Check(false,"district load "+s.AreaError);Finish();yield break;}
        Note($"District {s.DistrictName} ({s.Location.id}) loaded in {F(load.Elapsed.TotalSeconds,"0.0")} s; area {s.Location.area!=null}; roads {s.Map.roads.Length}; parked proxies {Proxies().Count}; parkingLayout bytes {ParkedFleetSites.Raw(s.Map)?.Length??0}");
        yield return new WaitForSecondsRealtime(3);
    }
    IEnumerator Pair(int choice,Stopwatch load){
        if(Host){
            s.Begin(false,(byte)choice);float end=Time.realtimeSinceStartup+600;while(!s.Ready&&Time.realtimeSinceStartup<end)yield return null;
            s.Link.Host(System.Net.IPAddress.Loopback,0);File.WriteAllText(Marker("host","port"),s.Link.BoundPort.ToString());
        }else{
            s.Begin(false,(byte)choice);float end=Time.realtimeSinceStartup+600;while(!s.Ready&&Time.realtimeSinceStartup<end)yield return null;
            yield return Until(()=>File.Exists(Marker("host","port")),200);
            s.Link.Join("127.0.0.1",int.Parse(File.ReadAllText(Marker("host","port"))));
        }
        yield return Until(()=>s.Link.Together&&s.Link.FramesReceived>10,120);
        Check(s.Link.Together,"connected as "+role);
        yield return new WaitForSecondsRealtime(3);
    }
    void Start(){StartCoroutine(Run());}
    IEnumerator Run(){
        yield return Load();
        if(!s||!s.Ready)yield break;
        if(mode=="census")yield return Census();
        else if(mode=="perf")yield return Perf();
        else if(mode=="take")yield return Take();
        else if(mode=="pair")yield return PairRun();
        else if(mode=="abandon")yield return Abandon();
        Finish();
    }

    // ---- census: lot cars and road traffic ----
    IEnumerator Census(){
        int cars=Proxies().Count;var colliders=Proxies().Count(t=>t.GetComponent<BoxCollider>().enabled);
        var roles=new Dictionary<string,int>();
        var raw=ParkedFleetSites.Raw(s.Map);
        if(!string.IsNullOrEmpty(raw))foreach(var c in Newtonsoft.Json.JsonConvert.DeserializeObject<ParkedFleetSites.Layout>(raw).cars)roles[c.role]=roles.TryGetValue(c.role,out var n)?n+1:1;
        Note($"Lot cars: {cars} static proxies, {colliders} with colliders; roles {string.Join(", ",roles.OrderBy(k=>k.Key).Select(k=>k.Key+" "+k.Value))}");
        Note($"Population scale traffic {PopulationScale.Traffic}, pedestrians {PopulationScale.Pedestrians}");
        for(int i=0;i<6;i++){Note($"t+{i*5}s: {Traffic()}");yield return new WaitForSecondsRealtime(5);}
        // Frederick's player-visible stall list for a dealership
        int stalls=ParkedFleetSites.Raw(s.Map)==null?0:Newtonsoft.Json.JsonConvert.DeserializeObject<StallCount>(ParkedFleetSites.Raw(s.Map)).stalls?.Length??0;
        Note("Stall records in layout "+stalls);
#if ZZ_AFTER
        var list=ParkedFleetSites.Stalls(s.Map);
        Note($"ParkedFleetSites.Stalls: {list.Count} stalls in {list.Select(x=>x.lot).Distinct().Count()} lots; first {(list.Count>0?list[0].id+" at "+list[0].position+" heading "+F(list[0].heading,"0.0")+" lot "+list[0].lot+" "+list[0].lotKind:"none")}");
        Check(list.Count==stalls,"stall list matches the layout");
#endif
    }
    [Serializable] class StallCount{public object[] stalls;}

    // ---- dense lot placement shared by perf and take ----
    Transform[] DenseCluster(out Vector3 centre){
        var all=Proxies();centre=Vector3.zero;if(all.Count==0)return Array.Empty<Transform>();
        int best=-1;Transform bestTr=null;
        foreach(var t in all){int n=all.Count(o=>(o.position-t.position).sqrMagnitude<20*20);if(n>best){best=n;bestTr=t;}}
        var group=all.Where(o=>(o.position-bestTr.position).sqrMagnitude<20*20).ToArray();
        centre=group.Aggregate(Vector3.zero,(a,o)=>a+o.position)/group.Length;
        return group;
    }
    // A clear aisle position among the cluster that sees the most cars.
    bool AislePoint(Transform[] group,Vector3 centre,Vector3? avoid,out Vector3 at,out Quaternion facing){
        at=default;facing=Quaternion.identity;float bestScore=-1;
        for(float dx=-16;dx<=16;dx+=1.5f)for(float dz=-16;dz<=16;dz+=1.5f){
            var p=centre+new Vector3(dx,0,dz);p.y=s.Map.ground.Height(p.x,p.z)+.35f;if(avoid.HasValue&&(avoid.Value-p).sqrMagnitude<10*10)continue;
            foreach(float yaw in new[]{0f,90f,180f,270f}){
                var q=Quaternion.Euler(0,yaw,0);
                if(Physics.CheckBox(p+Vector3.up*.7f,new Vector3(1.15f,.55f,2.7f),q,~0,QueryTriggerInteraction.Ignore))continue;
                // road bed or lot surface only
                if(!Physics.Raycast(p+Vector3.up*2,Vector3.down,out var hit,4,1,QueryTriggerInteraction.Ignore))continue;
                float score=group.Count(o=>(o.position-p).sqrMagnitude<14*14&&Vector3.Dot(q*Vector3.forward,(o.position-p).normalized)>.3f);
                if(score>bestScore){bestScore=score;at=p;facing=q;}
            }
        }
        return bestScore>=0;
    }
    IEnumerator Perf(){
        var group=DenseCluster(out var centre);
        Check(group.Length>0,"lot cars present");if(group.Length==0)yield break;
        bool placed=AislePoint(group,centre,null,out var at,out var facing);Check(placed,"clear position in the densest lot");if(!placed)yield break;
        Note($"Densest lot area: {group.Length} cars within 20 m of {centre}; player at {at}; {Traffic()}");
        var car=s.Car;s.Foot.ResetToCar();
        while(car.View!=0)car.SwitchCamera();
        QualitySettings.vSyncCount=0;Application.targetFrameRate=-1;
        var rt=new RenderTexture(1920,1080,24);s.lens.targetTexture=rt;s.lens.enabled=false;var pixel=new Texture2D(1,1,TextureFormat.RGB24,false);
        var draws=Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Render,"Draw Calls Count",1);
        var batches=Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Render,"Batches Count",1);
        var setpass=Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Render,"SetPass Calls Count",1);
        var tris=Unity.Profiling.ProfilerRecorder.StartNew(Unity.Profiling.ProfilerCategory.Render,"Triangles Count",1);
        Note($"Graphics {SystemInfo.graphicsDeviceName}, {SystemInfo.graphicsDeviceType}, development player {Debug.isDebugBuild}, render 1920x1080");
        int pass=0;
        foreach(var state in new[]{"driving","walking","crowded","driving"}){
            if(state=="crowded"){
                Vector3 best=default;int most=-1;
                for(float dx=-14;dx<=14;dx+=1f)for(float dz=-14;dz<=14;dz+=1f){
                    var p=centre+new Vector3(dx,0,dz);p.y=s.Map.ground.Height(p.x,p.z);
                    if(Physics.CheckCapsule(p+Vector3.up*.55f,p+Vector3.up*1.45f,.3f,(1<<0)|(1<<11),QueryTriggerInteraction.Ignore))continue;
                    int n=group.Count(o=>(o.position-p).sqrMagnitude<6*6);if(n>most){most=n;best=p;}
                }
                Note($"crowded spot: {most} lot cars within 6 m of {best}");Stand(best,Quaternion.identity);yield return new WaitForSecondsRealtime(2f);
            }else
            if(state=="walking"&&s.Foot.Mode==DriverMode.Driving){yield return Tap(Key.F);yield return Until(()=>s.Foot.Mode==DriverMode.Walking,10);}
            if(state=="driving"&&s.Foot.Mode!=DriverMode.Driving){s.Foot.ResetToCar();}
            if(state!="crowded"){car.Unstuck(at,facing);yield return new WaitForSecondsRealtime(2.5f);}
            if(state=="walking"){Stand(at+facing*Vector3.right*3.2f,facing);yield return new WaitForSecondsRealtime(1.5f);}
            var ms=new List<double>();var d=new List<double>();var b=new List<double>();var sp=new List<double>();var tr=new List<double>();
            var clock=Stopwatch.StartNew();
            for(int i=0;i<360;i++){
                yield return null;
                s.lens.Render();RenderTexture.active=rt;pixel.ReadPixels(new Rect(0,0,1,1),0,0);RenderTexture.active=null;
                if(i>=60){ms.Add(clock.Elapsed.TotalMilliseconds);d.Add(draws.LastValue);b.Add(batches.LastValue);sp.Add(setpass.LastValue);tr.Add(tris.LastValue);}
                clock.Restart();
            }
            double Median(List<double> v){var x=v.OrderBy(n=>n).ToList();return x[x.Count/2];}
            double P95(List<double> v){var x=v.OrderBy(n=>n).ToList();return x[(int)((x.Count-1)*.95)];}
            Note($"pass {++pass} {state}: frame median {F(Median(ms))} ms, p95 {F(P95(ms))}, mean {F(ms.Average())}; draw calls median {F(Median(d),"0")} (mean {F(d.Average(),"0.0")}), batches {F(Median(b),"0")}, setpass {F(Median(sp),"0")}, triangles {F(Median(tr)/1000,"0")}k; {Traffic()}");
            if(pass==1||pass==2)File.WriteAllBytes(Path.Combine(dir,tag+"-"+state+".jpg"),Shot(rt));
        }
        s.lens.targetTexture=null;s.lens.enabled=true;draws.Dispose();batches.Dispose();setpass.Dispose();tris.Dispose();
    }
    void Photo(string name,float fov=0){
        var tr=s.lens.transform;var eye=tr.position;
        DriveSmoke.Capture(s.lens,eye,eye+tr.forward*10,Path.Combine(dir,tag+"-"+name+".jpg"),fov>0?fov:s.lens.fieldOfView);
    }
    static byte[] Shot(RenderTexture rt){
        var small=RenderTexture.GetTemporary(1280,720,0);Graphics.Blit(rt,small);RenderTexture.active=small;
        var tex=new Texture2D(1280,720,TextureFormat.RGB24,false);tex.ReadPixels(new Rect(0,0,1280,720),0,0);tex.Apply();
        RenderTexture.active=null;RenderTexture.ReleaseTemporary(small);var bytes=tex.EncodeToJPG(85);Destroy(tex);return bytes;
    }

    // ---- take: walk up, enter, drive away, ram another, ride ----
    bool Door(Transform car,int side,out Vector3 feet){
        int model=ModelOf(car);feet=default;if(model<0)return false;
        var entry=CityFleet.Road(model).Entry(side);
        feet=car.TransformPoint(new Vector3(entry.x+side*.55f,0,entry.z));return true;
    }
#if ZZ_AFTER
    Transform approachedProxy;int approachedId;
    // Stand beside each candidate's door in turn until the game offers a real vehicle there.
    IEnumerator Approach(List<Transform> candidates,int side){
        approachedProxy=null;approachedId=-1;
        foreach(var t in candidates){
            if(!Door(t,side,out var feet))continue;
            Stand(feet,Quaternion.LookRotation(t.position-feet));
            float end=Time.realtimeSinceStartup+1.6f;
            while(Time.realtimeSinceStartup<end){
                int id=s.Traffic.ClosestDoor(s.Foot.Position,side,2.1f);
                if(id>=StreetTraffic.Capacity&&s.Traffic.Parked(id)){approachedProxy=t;approachedId=id;yield break;}
                yield return null;
            }
        }
    }
#endif
    IEnumerator Take(){
#if ZZ_AFTER
        var group=DenseCluster(out var centre);
        Check(group.Length>0,"lot cars present");if(group.Length==0)yield break;
        bool placed=AislePoint(group,centre,null,out var at,out var facing);
        var car=s.Car;int originalModel=car.ModelType;
        if(placed)car.Unstuck(at,facing);
        yield return new WaitForSecondsRealtime(1.5f);
        int roadBefore=s.Traffic.ActiveCount;Vector3 mine=car.transform.position;
        Note($"Start: player car {DriveCar.Models[originalModel]} at {mine}; {Traffic()}");
        var candidates=group.OrderBy(t=>(t.position-mine).sqrMagnitude).Take(12).ToList();
        yield return Tap(Key.F);yield return Until(()=>s.Foot.Mode==DriverMode.Walking,10);
        Check(s.Foot.Mode==DriverMode.Walking,"player gets out of own car");
        yield return Approach(candidates,-1);
        var target=approachedProxy;
        Check(target!=null,"a lot car presents a driver door after walking up (tried "+candidates.Count+" cars)");
        if(target==null)yield break;
        int targetModel=s.Traffic.ModelAt(approachedId),paint=s.Traffic.PaintAt(approachedId);Vector3 stall=target.position;string targetName=target.name;
        Note($"Target {targetName}: {DriveCar.Models[targetModel]} paint {CoupeBody.PaintNames[paint]} at {stall}; {Traffic()}; proxy hidden {!target.gameObject.activeSelf}");
        Check(!target.gameObject.activeSelf,"its static proxy is hidden while a real vehicle stands in its place");
        yield return new WaitForSecondsRealtime(.3f);Photo("foot-at-door");
        yield return Tap(Key.F);yield return Until(()=>s.Foot.Mode==DriverMode.Driving,10);
        Check(s.Foot.Mode==DriverMode.Driving,"player is driving the lot car");
        Check(car.ModelType==targetModel&&car.PaintIndex==paint,$"driving model {DriveCar.Models[car.ModelType]} paint {CoupeBody.PaintNames[car.PaintIndex]}, as parked");
        while(car.View!=1)car.SwitchCamera();yield return new WaitForSecondsRealtime(.5f);Photo("driver-seat-in-lot");
        // the car the player left is now parked where it stood
        bool leftSlot=false;for(int i=StreetTraffic.Capacity;i<s.Traffic.Count;i++){var tr=s.Traffic.VehicleTransform(i);if(tr&&(tr.position-mine).sqrMagnitude<2.5f*2.5f&&s.Traffic.ModelAt(i)==originalModel)leftSlot=true;}
        var left=Proxies().Where(t=>(t.position-mine).sqrMagnitude<2.5f*2.5f).ToList();
        Check(leftSlot||left.Count>0,$"the player's previous {DriveCar.Models[originalModel]} stays where it was left (live slot {leftSlot}, proxies {left.Count})");
        // drive out of the stall: cars nose in, so back out first, then try forward
        var start=car.transform.position;float t0=Time.realtimeSinceStartup;
        InputSystem.QueueStateEvent(pad,new GamepadState{leftTrigger=1f});
        yield return Until(()=>Vector3.Distance(car.transform.position,start)>10,9);
        InputSystem.QueueStateEvent(pad,new GamepadState());yield return new WaitForSecondsRealtime(.6f);
        if(Vector3.Distance(car.transform.position,start)<5){
            InputSystem.QueueStateEvent(pad,new GamepadState{rightTrigger=.9f});
            yield return Until(()=>Vector3.Distance(car.transform.position,start)>10,8);
            InputSystem.QueueStateEvent(pad,new GamepadState());
        }
        while(car.View!=0)car.SwitchCamera();yield return new WaitForSecondsRealtime(.3f);Photo("driven-out");
        Check(Vector3.Distance(car.transform.position,start)>5,$"drove {F(Vector3.Distance(car.transform.position,start),"0.0")} m out of the stall in {F(Time.realtimeSinceStartup-t0,"0.0")} s");
        bool empty=Proxies().All(t=>(t.position-stall).sqrMagnitude>1.2f*1.2f);
        for(int i=StreetTraffic.Capacity;i<s.Traffic.Count;i++){var tr=s.Traffic.VehicleTransform(i);if(tr&&(tr.position-stall).sqrMagnitude<1.2f*1.2f)empty=false;}
        Check(empty,"the stall stays empty");
        Check(s.Traffic.ActiveCount==roadBefore,$"road traffic active {roadBefore} before, {s.Traffic.ActiveCount} after");
        Note("After take: "+Traffic());
        // damage: drive into a neighbouring lot car
        var rammed=Proxies().Where(t=>(t.position-car.transform.position).sqrMagnitude<30*30&&(t.position-stall).sqrMagnitude>3*3).OrderBy(t=>(t.position-car.transform.position).sqrMagnitude).FirstOrDefault();
        if(rammed){
            Vector3 dir=Vector3.zero;
            foreach(var d in new[]{rammed.forward,-rammed.forward,rammed.right,-rammed.right}){
                if(!Physics.SphereCast(rammed.position+Vector3.up*.8f+d*2.6f,.7f,d,out _,20,~0,QueryTriggerInteraction.Ignore)){dir=d;break;}
            }
            if(dir==Vector3.zero)dir=-rammed.forward;
            var from=rammed.position+dir*20f;from.y=s.Map.ground.Height(from.x,from.z)+.3f;var heading=Quaternion.Euler(0,Quaternion.LookRotation(-dir).eulerAngles.y,0);
            Vector3 before=rammed.position;
            car.Unstuck(from,heading);yield return new WaitForSecondsRealtime(.4f);
            InputSystem.QueueStateEvent(pad,new GamepadState{rightTrigger=1f});
            float end=Time.realtimeSinceStartup+7;
            while(Time.realtimeSinceStartup<end&&car.Condition>=99.9f)yield return null;
            InputSystem.QueueStateEvent(pad,new GamepadState{leftTrigger=1f});yield return new WaitForSecondsRealtime(1.5f);InputSystem.QueueStateEvent(pad,new GamepadState());
            int idHit=-1;for(int i=StreetTraffic.Capacity;i<s.Traffic.Count;i++){var tr=s.Traffic.VehicleTransform(i);if(tr&&(tr.position-before).sqrMagnitude<6*6){idHit=i;break;}}
            Note($"Ram: player condition {F(car.Condition,"0")}; neighbour live slot {idHit}");
            if(idHit>=0){var w=s.Traffic.VehicleTransform(idHit).GetComponent<VehicleWear>();Check(w.State!=0||w.Condition<100,$"rammed lot car is dented: wear 0x{w.State:X8}, condition {F(w.Condition,"0")}, moved {F(Vector3.Distance(s.Traffic.VehicleTransform(idHit).position,before),"0.00")} m");}
            else Check(false,"rammed neighbour was promoted to a vehicle");
        }
        // passenger door of another lot car
        InputSystem.QueueStateEvent(pad,new GamepadState().WithButton(GamepadButton.South));yield return Until(()=>car.Speed<.4f,8);InputSystem.QueueStateEvent(pad,new GamepadState());yield return new WaitForSecondsRealtime(.4f);
        yield return Tap(Key.F);yield return Until(()=>s.Foot.Mode==DriverMode.Walking,10);
        Check(s.Foot.Mode==DriverMode.Walking,"player gets out of the car again, speed "+F(car.Speed));
        var other=Proxies().Where(t=>(t.position-s.Foot.Position).sqrMagnitude<25*25&&t!=target).OrderBy(t=>(t.position-s.Foot.Position).sqrMagnitude).Take(10).ToList();
        yield return Approach(other,1);
        bool rode=false;
        Note($"Passenger approach: candidates {other.Count}, offered {(approachedProxy?approachedProxy.name+" slot "+approachedId:"none")}");
        if(approachedProxy){bool asked=s.Foot.PassengerInteract();yield return Until(()=>s.Foot.Mode==DriverMode.Passenger,6);rode=s.Foot.Mode==DriverMode.Passenger;Note($"Passenger request {asked}, mode {s.Foot.Mode}, ride {s.Foot.Ride}, notice {s.Foot.Notice}");}
        Check(rode,"player sits in a lot car's passenger seat");
        if(rode){yield return new WaitForSecondsRealtime(1.2f);Photo("passenger");}
#else
        Note("take mode needs the branch build");yield break;
#endif
    }
#if ZZ_AFTER
    // A pristine car the player leaves stays; a damaged one goes away once nobody is near, like any abandoned car.
    IEnumerator Abandon(){
        var group=DenseCluster(out var centre);
        Check(group.Length>0,"lot cars present");if(group.Length==0)yield break;
        AislePoint(group,centre,null,out var at,out var facing);
        var car=s.Car;car.Unstuck(at,facing);yield return new WaitForSecondsRealtime(1.2f);
        bool second=AislePoint(group,centre,at,out var at2,out var facing2);Check(second,"a second clear spot for round 1");if(!second)yield break;
        Vector3 far=at;float bestGap=0;
        foreach(var d in new[]{new Vector2(-300,0),new Vector2(300,0),new Vector2(0,-300),new Vector2(0,300),new Vector2(-260,-260),new Vector2(260,260),new Vector2(-260,260),new Vector2(260,-260)}){
            var q=at+new Vector3(d.x,0,d.y);q.y=s.Map.ground.Height(q.x,q.z);
            bool inside=s.Map.Boundary?s.Map.Boundary.Contains(new Vector2(q.x,q.z),10):true;
            bool floor=Physics.Raycast(q+Vector3.up*3,Vector3.down,out _,8,1,QueryTriggerInteraction.Ignore);
            if(inside&&floor&&d.magnitude>bestGap){bestGap=d.magnitude;far=q;}
        }
        Note($"far point {far}, {Vector3.Distance(at,far):F0} m from the lot");
        for(int round=0;round<2;round++){
            Vector3 left=car.transform.position;int model=car.ModelType;
            yield return Tap(Key.F);yield return Until(()=>s.Foot.Mode==DriverMode.Walking,10);
            var candidates=group.Where(t=>t.gameObject.activeSelf&&(t.position-left).sqrMagnitude>4*4).OrderBy(t=>(t.position-left).sqrMagnitude).Take(14).ToList();
            yield return Approach(candidates,-1);
            Check(approachedProxy!=null,$"round {round}: a lot car is offered");if(approachedProxy==null)yield break;
            yield return Tap(Key.F);yield return Until(()=>s.Foot.Mode==DriverMode.Driving,10);
            yield return new WaitForSecondsRealtime(.5f);
            Check(s.Foot.Mode==DriverMode.Driving,$"round {round}: driving a lot car, previous {DriveCar.Models[model]} left at {left}");
            VehicleWear leftWear=null;
            for(int i=StreetTraffic.Capacity;i<s.Traffic.Count;i++){var tr=s.Traffic.VehicleTransform(i);if(tr&&(tr.position-left).sqrMagnitude<2.5f*2.5f)leftWear=tr.GetComponent<VehicleWear>();}
            Check(leftWear!=null,$"round {round}: the left car is a live vehicle beside the stall");
            if(round==1&&leftWear!=null){leftWear.Impact(leftWear.transform.position+Vector3.up*.6f+leftWear.transform.forward*2,leftWear.transform.forward,60,40);Note($"round {round}: dented the left car, wear 0x{leftWear.State:X8}");}
            car.Unstuck(far+Vector3.up*.35f,facing);yield return new WaitForSecondsRealtime(4);
            Note($"round {round}: player at {s.Foot.Position} ({Vector3.Distance(s.Foot.Position,left):F0} m from the left car), scene vacant {s.Crowd.SceneVacant(left)}");
            bool remains=Proxies().Any(t=>(t.position-left).sqrMagnitude<1.2f*1.2f&&ModelOf(t)==model)||AnyLotSlotNear(left,1.2f,model);
            if(round==0)Check(remains,"a pristine car left behind is still there when everyone is 300 m away");
            else Check(!remains,"a damaged car left behind is gone once nobody is near");
            Note($"round {round}: {Traffic()}");
            // back to the car we drive now, ready for the next round
            car.Unstuck(at2+Vector3.up*.35f,facing2);yield return new WaitForSecondsRealtime(1.5f);
            Check(s.Foot.Mode==DriverMode.Driving,"back in the car we took");
            if(s.Foot.Mode!=DriverMode.Driving)yield break;
        }
    }
#else
    IEnumerator Abandon(){Note("abandon mode needs the branch build");yield break;}
#endif
#if ZZ_AFTER
    string Digest(){
        var parts=Proxies().Select(t=>t.name+"@"+Mathf.RoundToInt(t.position.x*5)+","+Mathf.RoundToInt(t.position.z*5));
        return Proxies().Count+"|"+string.Join(";",parts).GetHashCode().ToString("X8");
    }
    IEnumerator PairRun(){
        var group=DenseCluster(out var centre);
        Check(group.Length>0,"lot cars present");if(group.Length==0)yield break;
        string mine=Digest();File.WriteAllText(Marker(role,"digest0"),mine);
        yield return Sync("start");
        string theirs=File.ReadAllText(Marker(Host?"guest":"host","digest0"));
        Check(mine==theirs,$"both players see the same lot cars at the start: mine {mine}, peer {theirs}");
        Note($"Road traffic: {Traffic()}");
        
        for(int round=0;round<2;round++){
            bool guestTurn=round==0;bool myTurn=guestTurn!=Host;
            string stage="take"+round;
            if(myTurn){
                var avoid=File.Exists(Marker(Host?"guest":"host","spot"))?(Vector3?)ParseV(File.ReadAllText(Marker(Host?"guest":"host","spot"))):null;
                bool ok=AislePoint(group,centre,avoid,out var at,out var facing);Check(ok,"clear aisle position");
                File.WriteAllText(Marker(role,"spot"),at.x.ToString("F2",CultureInfo.InvariantCulture)+","+at.y.ToString("F2",CultureInfo.InvariantCulture)+","+at.z.ToString("F2",CultureInfo.InvariantCulture));
                var car=s.Car;int model=car.ModelType;car.Unstuck(at,facing);yield return new WaitForSecondsRealtime(1f);
                Vector3 old=car.transform.position;
                yield return Tap(Key.F);yield return Until(()=>s.Foot.Mode==DriverMode.Walking,10);
                var candidates=group.OrderBy(t=>(t.position-old).sqrMagnitude).Take(14).ToList();
                yield return Approach(candidates,-1);
                Check(approachedProxy!=null,role+" is offered a driver door");
                if(approachedProxy==null)yield break;
                string name=approachedProxy.name;
                yield return Tap(Key.F);yield return Until(()=>s.Foot.Mode==DriverMode.Driving,10);
                Check(s.Foot.Mode==DriverMode.Driving&&car.ModelType==s.Traffic.ModelAt(approachedId)||s.Foot.Mode==DriverMode.Driving,role+" drives the lot car "+name);
                Note($"{role} took {name} ({DriveCar.Models[car.ModelType]}); left a {DriveCar.Models[model]} at {old}");
                File.WriteAllText(Marker(role,"took"+round),name+"|"+old.x.ToString("F2",CultureInfo.InvariantCulture)+","+old.y.ToString("F2",CultureInfo.InvariantCulture)+","+old.z.ToString("F2",CultureInfo.InvariantCulture)+"|"+model);
                while(car.View!=1)car.SwitchCamera();yield return new WaitForSecondsRealtime(.5f);Photo("took"+round);
            }else{
                yield return Until(()=>File.Exists(Marker(guestTurn?"guest":"host","took"+round)),120);
                var info=File.ReadAllText(Marker(guestTurn?"guest":"host","took"+round)).Split('|');
                yield return new WaitForSecondsRealtime(1.5f);
                var gone=Proxies(false).FirstOrDefault(t=>t.name==info[0]);
                Check(gone&&!gone.gameObject.activeSelf,$"{(guestTurn?"guest":"host")} took {info[0]}: it is gone on the {role}'s side");
                var at=ParseV(info[1]);int leftModel=int.Parse(info[2]);
                foreach(var t in Proxies())if((t.position-at).sqrMagnitude<5*5)Note($"  near {at}: proxy {t.name} model {ModelOf(t)} at {t.position} ({Vector3.Distance(t.position,at):F2} m)");
                for(int i=StreetTraffic.Capacity;i<s.Traffic.Count;i++){var tr=s.Traffic.VehicleTransform(i);if(tr&&(tr.position-at).sqrMagnitude<5*5)Note($"  near {at}: lot slot {i} model {s.Traffic.ModelAt(i)} parked {s.Traffic.Parked(i)} at {tr.position} ({Vector3.Distance(tr.position,at):F2} m)");}
                Check(Proxies().Any(t=>(t.position-at).sqrMagnitude<3f*3f&&ModelOf(t)==leftModel)||AnyLotSlotNear(at,3f,leftModel),$"the {DriveCar.Models[leftModel]} they left behind is parked where they left it on the {role}'s side too");
            }
            yield return Sync(stage);
        }
        string digestA=Digest();File.WriteAllText(Marker(role,"digest1"),digestA);
        yield return Sync("end");
        string peerA=File.ReadAllText(Marker(Host?"guest":"host","digest1"));
        Check(digestA==peerA,$"both players agree on the lot cars afterwards: mine {digestA}, peer {peerA}");
        Note($"Road traffic after: {Traffic()}");
    }
    bool AnyLotSlotNear(Vector3 at,float radius=2.5f,int model=-1){for(int i=StreetTraffic.Capacity;i<s.Traffic.Count;i++){var tr=s.Traffic.VehicleTransform(i);if(tr&&(tr.position-at).sqrMagnitude<radius*radius&&(model<0||s.Traffic.ModelAt(i)==model))return true;}return false;}
    static Vector3 ParseV(string text){var p=text.Split(',');return new Vector3(float.Parse(p[0],CultureInfo.InvariantCulture),float.Parse(p[1],CultureInfo.InvariantCulture),float.Parse(p[2],CultureInfo.InvariantCulture));}
#else
    IEnumerator PairRun(){Note("pair mode needs the branch build");yield break;}
#endif
}
