using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Net;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

public sealed partial class CollectionPlayCheck:MonoBehaviour {
    string folder,role;DistrictSession s;Keyboard keys;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void StartCheck(){
        string path=DriverCareer.Arg("-collectionCheck");if(path==null)return;
        var check=new GameObject("Collection standalone checks").AddComponent<CollectionPlayCheck>();
        check.folder=path;check.role=DriverCareer.Arg("-collectionRole")??"handling";Directory.CreateDirectory(path);
        if(check.role.StartsWith("engine",StringComparison.Ordinal)){
            var listener=FindAnyObjectByType<AudioListener>();
            if(!listener||!EngineListeningCheck.ProfileReady){AudioListener.pause=true;Application.Quit(3);return;}
            listener.gameObject.AddComponent<EngineListeningCheck>();
        }
        if(DriverCareer.Arg("-collectionAreaFolder") is string userAreas)LocationCatalog.CheckUserFolder=userAreas;
        Application.runInBackground=true;
    }
    string FileAt(string key)=>Path.Combine(folder,role+"-"+key);
    void Note(string msg){Debug.Log("COLLECTION_TEST "+role+" "+msg);File.AppendAllText(FileAt("log.txt"),msg+"\n");}
    void Require(bool ok,string msg){if(ok)return;Note("FAIL "+msg);Application.Quit(2);throw new InvalidOperationException(msg);}
    IEnumerator WaitFor(Func<bool> yes,string stage,float timeout=50){
        float end=Time.realtimeSinceStartup+timeout;
        while(!yes()&&Time.realtimeSinceStartup<end)yield return null;
        Require(yes(),stage+" | "+s?.Foot?.Mode+" | "+s?.Foot?.Notice+" | "+s?.Link?.Status);
    }
    void Press(params Key[] k)=>InputSystem.QueueStateEvent(keys,new KeyboardState(k));
    IEnumerator Tap(Key k){Press(k);yield return null;yield return null;Press();yield return null;yield return null;}
    IEnumerator Start(){
        yield return null;s=FindAnyObjectByType<DistrictSession>();Require(s,"session");
        InputSystem.settings.backgroundBehavior=InputSettings.BackgroundBehavior.IgnoreFocus;
        keys=DriveSmoke.AddCareerKeyboard();
        if(role=="art"||role=="menu"||role=="title"||role=="road"){
            yield return AlphaMenuCheck();
            Note("PASS");File.WriteAllText(FileAt("pass"),"PASS");Application.Quit(0);yield break;
        }
        if(role=="save"||role=="wreck")s.OpenCareer=true;
        int selected=role=="save"?1:0;
        bool wreckPair=DriverCareer.Arg("-wreckPair")!=null;
        if(role=="area"||role=="wreck"||wreckPair){
            selected=LocationCatalog.ByKey(LocationCatalog.All.First(a=>a.area!=null).key);
        }
        s.Begin(false,(byte)selected);
        yield return WaitFor(()=>s.Ready,"enter area",160);
        yield return new WaitForSecondsRealtime(1);
        Note("Area "+s.Location.id+" model "+s.Car.ModelType+" "+DriveCar.Models[s.Car.ModelType]);
        if(role=="area"){
            Require(s.Location.area!=null,"generated map");
            int fixedCars=0;
            foreach(var group in FindObjectsByType<ParkedFleetResources>(FindObjectsSortMode.None)){
                foreach(var mesh in group.GetComponentsInChildren<MeshFilter>()){
                    if(!mesh.name.StartsWith("Parked "))continue;
                    Require(CityFleet.Current.vehicles.Any(v=>v.combined==mesh.sharedMesh),"parked prefab "+mesh.name);
                    fixedCars++;
                }
            }
            for(int i=0;i<s.Traffic.Count;i++){
                var car=s.Traffic.VehicleTransform(i);
                if(car)Require(car.GetComponent<MeshFilter>().sharedMesh==CityFleet.Road(s.Traffic.ModelAt(i)).combined,"generated traffic mesh");
            }
            Identity(s.Foot.Avatar,false);Note(s.Location.id+" parked collection cars "+fixedCars+" traffic "+s.Traffic.Count);
        }else if(role=="engineRoad"||role=="engineAir"||role=="enginePatrol"||role=="engineWorld")yield return Engines();
        else if(role=="panels")yield return PanelCourse();
        else if(DriverCareer.Arg("-panelPair")!=null)yield return PanelPair();
        else if(wreckPair)yield return WreckPair();
        else if(role=="wreck")yield return Wrecks();
        else if(role=="handling")yield return Handling();
        else if(role=="flight")yield return Flights(false);
        else if(role=="save"){
            var career=s.GetComponent<DriverCareer>();Require(career.Active&&career.shift.day>=2&&career.Mine.parkedDistrict==s.Location.id,"legacy career reload");
            Require((s.Car.Body.position-career.Mine.parkedAt).magnitude<4,"saved parking restore");
            Note("Cold-loaded day "+career.shift.day+" for "+career.Mine.key+" at "+career.Mine.parkedAt+"; "+career.Mine.balance+" cents");
            Identity(s.Foot.Avatar,false);
        }else yield return Pair();
        Note("PASS");File.WriteAllText(FileAt("pass"),"PASS");Application.Quit(0);
    }
    void Identity(Transform actor,bool guest){
        var source=guest?CityFleet.Current.guest:CityFleet.Current.host;
        var expected=source.GetComponentsInChildren<SkinnedMeshRenderer>(true).Select(r=>r.sharedMesh).ToArray();
        Require(actor&&actor.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(r=>expected.Contains(r.sharedMesh)),source.name+" rig on "+actor);
    }
    IEnumerator WreckPair(){
        if(Host){s.Link.Host(IPAddress.Loopback,0);File.WriteAllText(Path.Combine(folder,"port"),s.Link.BoundPort.ToString());}
        else{
            yield return WaitFor(()=>File.Exists(Path.Combine(folder,"port")),"host port",90);
            s.Link.Join("127.0.0.1",int.Parse(File.ReadAllText(Path.Combine(folder,"port"))));
        }
        yield return WaitFor(()=>s.Link.Together&&s.Link.FramesReceived>8,"connected",100);
        yield return Tap(Key.F);yield return WaitFor(()=>s.Foot.Mode==DriverMode.Walking,"walk");
        if(!Host){
            float end=Time.realtimeSinceStartup+45;
            while(s.Foot.Mode==DriverMode.Walking&&Time.realtimeSinceStartup<end){
                for(int i=0;i<s.Traffic.Count;i++){
                    var tr=s.Traffic.VehicleTransform(i);if(!tr||s.Traffic.Parked(i)||s.Traffic.SpeedAt(i)>.55f)continue;
                    Stand(tr.TransformPoint(CityFleet.Road(s.Traffic.ModelAt(i)).passengerEntry),tr.rotation);
                    if(s.Traffic.ClosestDoor(s.Foot.Position,1,2.1f)==i){s.Foot.PassengerInteract();break;}
                }
                yield return new WaitForSeconds(.35f);
            }
            yield return WaitFor(()=>s.Foot.Mode==DriverMode.Passenger,"guest boards occupied traffic");
        }else yield return WaitFor(()=>s.Link.Friend.mode==DriverMode.Passenger&&s.Link.Friend.ride>=2,"host sees human rider",100);
        int slot=(Host?s.Link.Friend.ride:s.Foot.Ride)-2;
        var target=s.Traffic.VehicleTransform(slot);int previous=s.Traffic.Ejections;
        yield return Sync("aboard");
        if(Host)target.GetComponent<VehicleWear>().Impact(target.position,target.forward,100,0);
        yield return WaitFor(()=>s.Traffic.Parked(slot)&&s.Traffic.Ejections>previous,"replicated driver evacuation");
        Require(Host?s.Link.Friend.mode==DriverMode.Passenger:s.Foot.Mode==DriverMode.Passenger,"human stays in passenger seat");
        Note("NPC driver evacuated a disabled car while the guest remained in the passenger seat.");
        var fleet=s.ParkedFleet;Require(fleet,"generated parking");
        Transform parked=null;foreach(Transform tr in fleet.transform)if(tr.name.StartsWith("Parked ")){parked=tr;break;}
        Require(parked,"parked car");
        if(Host)fleet.Hit(parked).Ignite();
        yield return WaitFor(()=>parked.TryGetComponent<VehicleWear>(out var wear)&&wear.Burning,"replicated parked wreck");
        Note("Same parked car burning on both peers.");
        if(!Host){s.Foot.PassengerInteract();yield return WaitFor(()=>s.Foot.Mode==DriverMode.Walking,"human exits wreck");}
        yield return Sync("left-wreck");
        var pad=GameObject.CreatePrimitive(PrimitiveType.Cube);var stage=new Vector3(0,160+s.Map.ground.Height(0,0),0);
        pad.transform.position=stage-Vector3.up*.5f;pad.transform.localScale=new Vector3(70,1,60);
        s.Car.SetImmunity(false);s.Car.Unstuck(stage+Vector3.right*(Host?-9:9)+Vector3.up*.15f,Quaternion.identity);
        Stand(stage+new Vector3(Host?-9:9,.2f,-15),Quaternion.identity);
        var controls=InputSystem.AddDevice<Gamepad>();
        yield return WeaponWheelCheck.SelectWeapon(controls,FootDriver.Weapon.Launcher);
        Require(s.Foot.Equipped==FootDriver.Weapon.Launcher,"equipped launcher");
        yield return Sync("stage");yield return new WaitForSeconds(.5f);
        if(!Host){
            var aim=s.Link.Peer.transform.TransformPoint(new Vector3(0,.7f,0))-s.Foot.Position-Vector3.up*1.44f;
            Require(s.Foot.Fire(aim.normalized),"guest launcher fired");
        }
        yield return WaitFor(()=>Host?s.Car.Wear.Burning:s.Link.Peer.Wear.Burning,"host car wreck replicated");
        if(Host){
            var aim=s.Link.Peer.transform.TransformPoint(new Vector3(0,.7f,0))-s.Foot.Position-Vector3.up*1.44f;
            Require(s.Foot.Fire(aim.normalized),"host launcher fired");
        }
        yield return WaitFor(()=>Host?s.Link.Peer.Wear.Burning:s.Car.Wear.Burning,"guest car wreck replicated");
        Require(s.Car.Condition==0,"owned car disabled");
        Note("Both players saw both player-owned cars explode and become disabled after direct launcher hits.");
        yield return Sync("end");
    }
    IEnumerator Wrecks(){
        var career=s.GetComponent<DriverCareer>();career.Act("board");
        Require(career.streets.curbs.Count>1,"generated district fare stops");
        var fare=new CareerJob{id=++career.shift.serial,ride=true,aboard=true,vehicle=0,
            driver=career.owner,district=s.Location.id,pickup=career.streets.curbs[0],drop=career.streets.curbs[1],metres=200,estimate=300};
        career.Mine.jobs.Add(fare);yield return null;yield return null;
        var passenger=s.Car.transform.Find("Fare passenger");
        Require(passenger,"fare seated before hit");
        s.Car.SetImmunity(false);s.Car.Ignite();
        yield return WaitFor(()=>!career.Mine.jobs.Contains(fare)&&passenger&&passenger.parent!=s.Car.transform,"fare leaves seat");
        yield return new WaitForSeconds(.9f);
        Require(passenger&&Vector3.Distance(passenger.position,s.Car.transform.position)>1,"fare visibly outside");
        Require(career.Mine.entries.Count(e=>e.job==fare.id&&e.wreckExit&&e.stars==0)==1,"fare settled once without a driver rating penalty");
        var midpoint=(passenger.position+s.Car.transform.position)*.5f+Vector3.up*.8f;
        DriveSmoke.Capture(s.lens,midpoint+s.Car.transform.right*6+s.Car.transform.forward*5+Vector3.up*2,midpoint,FileAt("fare-exit.jpg"),55);
        Press(Key.W);yield return new WaitForSeconds(.25f);
        Require(s.Car.GetComponentsInChildren<WheelCollider>().All(w=>w.motorTorque==0),"wreck cannot drive under throttle");Press();
        Note("Fare left disabled player car and settled once; engine torque zero.");
        var c=s.Traffic.VehicleTransform(0);Require(c,"occupied traffic");
        var wear=c.GetComponent<VehicleWear>();int before=s.Traffic.Ejections;
        wear.Impact(c.position,c.forward,100,0);yield return new WaitForFixedUpdate();yield return null;
        Require(s.Traffic.Parked(0)&&s.Traffic.Ejections==before+1,"collision disable evacuates traffic without a rocket");
        Note("Non-burning disabled traffic converted to abandoned car with one NPC exit.");
        var fleet=s.ParkedFleet;Require(fleet,"parked fleet in generated district");
        Transform parked=null;
        foreach(Transform child in fleet.transform)if(child.name.StartsWith("Parked ")){parked=child;break;}
        Require(parked,"parked target");var parkedWear=fleet.Hit(parked);parkedWear.Ignite();
        Require(parkedWear.Burning&&parkedWear.Condition==0,"parked wreck");
        using(var stream=new MemoryStream()){
            var writer=new BinaryWriter(stream);ParkedFleetResources.Write(fleet,writer);stream.Position=0;
            var reader=new BinaryReader(stream);Require(reader.ReadInt32()>=0&&reader.ReadUInt32()!=0,"parked wreck in network snapshot");
        }
        var patrol=career.transform.Find("Borough Police patrol");Require(patrol,"patrol spawned");
        var police=patrol.Find("Vehicle bodywork/PoliceCar");
        Require(police&&police.GetComponent<MeshFilter>().sharedMesh==CityFleet.Road(8).shell,"patrol collection mesh");
        DriveSmoke.Capture(s.lens,patrol.TransformPoint(new Vector3(-4,2,5.6f)),patrol.TransformPoint(Vector3.up*.8f),FileAt("PoliceCar.jpg"),52);
        Note("Patrol renderer "+CityFleet.Road(8).shell.name);
        patrol.GetComponent<VehicleWear>().Ignite();yield return new WaitForSeconds(.2f);var at=patrol.position;
        yield return new WaitForSeconds(.6f);
        Require(career.shift.Case(career.owner).cruiserWreck&&Vector3.Distance(at,patrol.position)<.05f,"patrol stays disabled");
        Note("Parked fleet and career cruiser both burned, patrol stopped.");
    }
    IEnumerator Handling(){
        var c=s.Car;int original=c.ModelType;
        var pad=GameObject.CreatePrimitive(PrimitiveType.Cube);
        var start=c.Body.position+Vector3.up*190;pad.name="Closed handling course";
        pad.transform.position=start-Vector3.up*.51f;pad.transform.localScale=new Vector3(330,1,650);
        Physics.SyncTransforms();
        foreach(int id in new[]{1,7,3,0,2,4,5,6}){
            c.SetModel(id,false);Press();c.Unstuck(start+Vector3.up*.15f,Quaternion.identity);yield return new WaitForSeconds(.75f);
            Require(c.Grounded==4,"four tires on pad "+id);
            var t=Time.fixedTime;Press(Key.W);
            yield return WaitFor(()=>c.Speed>=8.3333f,"reach 30 km/h "+id,30);
            float acceleration=Time.fixedTime-t;
            // Equalize the entry velocity to precisely 30 km/h on the straight.
            Press(Key.S);yield return WaitFor(()=>c.Braking,"apply service brake "+id);
            c.Body.linearVelocity=c.transform.forward*8.333333f;Vector3 braking=c.Body.position;
            yield return WaitFor(()=>c.Speed<.22f,"brake "+id,20);
            float distance=Vector3.Distance(braking,c.Body.position);
            Press();c.Unstuck(start+Vector3.up*.15f,Quaternion.identity);yield return new WaitForSeconds(.6f);
            Vector3 min=c.Body.position,max=min;float swept=0,last=c.transform.eulerAngles.y;
            float end=Time.realtimeSinceStartup+85;
            while(swept<368&&Time.realtimeSinceStartup<end){
                Press(c.Speed<3.5f?new[]{Key.D,Key.W}:new[]{Key.D});yield return new WaitForFixedUpdate();
                var at=c.Body.position;min=Vector3.Min(min,at);max=Vector3.Max(max,at);
                float angle=c.transform.eulerAngles.y;swept+=Mathf.DeltaAngle(last,angle);last=angle;
            }
            Require(swept>=360,"complete turning circle "+id);Press();
            Note($"{id} {DriveCar.Models[id]} | 0-30 km/h {acceleration:F2} s | 30-0 {distance:F2} m | centerline circle {(max.x-min.x+max.z-min.z)*.5f:F2} m");
        }
        c.SetModel(original,false);Destroy(pad);
    }
    IEnumerator Flights(bool pair,int first=0,int count=4){
        for(int type=first;type<first+count;type++){
            string result=s.Foot.SpawnAircraft(type);Require(s.Foot.Aircraft?.Type==type,result);
            if(CityAircraft.StreetPlane(type)){
                if(s.Foot.Mode==DriverMode.Driving){yield return Tap(Key.F);yield return WaitFor(()=>s.Foot.Mode==DriverMode.Walking,"leave car");}
                Stand(s.Foot.Aircraft.Door,s.Foot.Aircraft.hull.rotation);
            }
            yield return new WaitForSeconds(.18f);yield return Tap(Key.F);
            yield return WaitFor(()=>s.Foot.Mode==DriverMode.Flying,"board "+type);
            var plane=s.Foot.Aircraft;var start=plane.hull.position;float yaw=plane.hull.eulerAngles.y,peak=start.y;
            Press(Key.W,Key.Space);
            yield return WaitFor(()=>!plane.Grounded&&plane.hull.position.y>start.y+2.5f,"takeoff "+type,45);
            Press(Key.A,Key.Space);
            yield return WaitFor(()=>Mathf.Abs(Mathf.DeltaAngle(yaw,plane.hull.eulerAngles.y))>14,"banked turn "+type,28);
            peak=Mathf.Max(peak,plane.hull.position.y);
            Identity(s.Foot.Avatar,role=="guest");
            var cam=plane.hull.TransformPoint(new Vector3(-12,5,-12));
            DriveSmoke.Capture(s.lens,cam,plane.hull.position+Vector3.up,FileAt(CityFleet.AircraftNames[type]+".jpg"));
            if(pair){string stage="air-"+role+type;File.WriteAllText(FileAt(stage),"ok");yield return Other(stage);}
            Press(Key.LeftCtrl,Key.S,Key.LeftShift);
            float nextLog=0;
            yield return WaitFor(()=>{
                if(Time.unscaledTime>=nextLog){nextLog=Time.unscaledTime+5;Note("Approach "+type+" "+plane.hull.position+" "+plane.Speed.ToString("F1")+" m/s");}
                return plane.Grounded&&plane.Speed<.5f;
            },"land "+type,180);
            Press();yield return Tap(Key.F);yield return WaitFor(()=>s.Foot.Mode==DriverMode.Walking,"exit "+type);
            var here=s.Foot.Position;Press(Key.W);yield return new WaitForSeconds(.4f);Press();
            Require((s.Foot.Position-here).magnitude>.07f,"resume walking "+type);
            Note(CityFleet.AircraftNames[type]+" land and exit; climbed "+(peak-start.y).ToString("F1")+" m, displacement "+Vector3.Distance(start,plane.hull.position).ToString("F1")+" m");
        }
    }
    bool Host=>role=="host";
    IEnumerator Other(string stage)=>WaitFor(()=>File.Exists(Path.Combine(folder,(Host?"guest":"host")+"-"+stage)),stage,200);
    IEnumerator Sync(string stage){File.WriteAllText(FileAt(stage),"ok");yield return Other(stage);}
    void Stand(Vector3 p,Quaternion facing){
        var cc=s.Foot.Avatar.GetComponent<CharacterController>();cc.enabled=false;
        if(Physics.Raycast(p+Vector3.up*2,Vector3.down,out var h,5,1,QueryTriggerInteraction.Ignore))p=h.point;
        s.Foot.Avatar.SetPositionAndRotation(p+Vector3.up*.05f,facing);cc.enabled=true;Physics.SyncTransforms();
    }
    IEnumerator Pair(){
        if(Host){s.Link.Host(IPAddress.Loopback,0);File.WriteAllText(Path.Combine(folder,"port"),s.Link.BoundPort.ToString());}
        else{yield return WaitFor(()=>File.Exists(Path.Combine(folder,"port")),"port",130);s.Link.Join("127.0.0.1",int.Parse(File.ReadAllText(Path.Combine(folder,"port"))));}
        yield return WaitFor(()=>s.Link.Together&&s.Link.FramesReceived>10,"connected",100);
        Identity(s.Foot.Avatar,!Host);Identity(s.Link.Peer.Avatar,Host);
        yield return Tap(Key.F);yield return WaitFor(()=>s.Foot.Mode==DriverMode.Walking,"exit local car");
        yield return Sync("walking");yield return WaitFor(()=>s.Link.Friend.mode==DriverMode.Walking,"peer walking");
        string staging=Path.Combine(folder,"group.json");
        if(Host){
            var walkers=FindObjectsByType<CityWalker>(FindObjectsSortMode.None).Where(w=>w.State==CityWalker.Motion.Walking&&w.VisibleRig).ToArray();
            Require(walkers.Length>0,"animated pedestrians");
            float best=float.MaxValue;Transform chosen=null;CityWalker resident=null;
            foreach(var w in walkers)for(int i=0;i<s.Traffic.Count;i++){
                var tr=s.Traffic.VehicleTransform(i);if(!tr||s.Traffic.Parked(i))continue;
                float score=Vector3.Distance(w.transform.position,tr.position)+Vector3.Distance(w.transform.position,s.Foot.Position)*.025f;
                if(score<best){best=score;chosen=tr;resident=w;}
            }
            Require(chosen&&resident,"group site");
            var p=resident.transform.position;Vector3 toward=chosen.position-p;toward.y=0;
            var scene=new Group{center=p,face=Quaternion.LookRotation(-toward.normalized).eulerAngles.y};
            File.WriteAllText(staging,JsonUtility.ToJson(scene));
        }
        yield return WaitFor(()=>File.Exists(staging),"group placement");
        var group=JsonUtility.FromJson<Group>(File.ReadAllText(staging));var q=Quaternion.Euler(0,group.face,0);
        Stand(group.center+q*new Vector3(Host?-.9f:.9f,0,1),q);
        yield return Sync("beside-traffic");yield return new WaitForSeconds(.65f);
        foreach(var w in FindObjectsByType<CityWalker>(FindObjectsSortMode.None))
            Require(s.Crowd.Outfits.Any(o=>o.name==w.OutfitName),"resident outfit "+w.OutfitName);
        var occupant=s.Traffic.GetComponentsInChildren<SkinnedMeshRenderer>().FirstOrDefault(r=>r.transform.GetComponentInParent<CityWalker>()==null);
        Require(occupant,"occupied traffic rendered");
        var focus=(s.Foot.Position+s.Link.Peer.Avatar.position)*.5f+Vector3.up*.9f;
        DriveSmoke.Capture(s.lens,focus+q*new Vector3(Host?-.9f:.9f,1.25f,6.3f),focus,FileAt("street.jpg"),55);
        Note("Both player meshes, original crowd outfits and occupied traffic. "+s.Traffic.Count+" cars, "+s.Crowd.ActiveCount+" pedestrians");
        yield return Sync("portrait");
        if(Host){Require(s.Foot.Hurt(false,100,Vector3.forward),"host down");yield return new WaitForSeconds(.4f);s.Foot.Revive();}
        yield return Sync("revived");Identity(s.Foot.Avatar,!Host);Identity(s.Link.Peer.Avatar,Host);
        if(Host)Require(s.Foot.Hurt(true,100,Vector3.right),"guest down");
        else{yield return WaitFor(()=>s.Foot.Health==0,"replicate guest down");yield return new WaitForSeconds(.4f);s.Foot.Revive();
            yield return WaitFor(()=>s.Foot.Health==100,"revive guest");}
        yield return Sync("guest-revived");Identity(s.Foot.Avatar,!Host);Identity(s.Link.Peer.Avatar,Host);
        Note("Both roles retained their appearance after revive");
        if(Host){Stand(s.Car.transform.TransformPoint(CityFleet.Road(s.Car.ModelType).entry),s.Car.transform.rotation);yield return Tap(Key.F);
            yield return WaitFor(()=>s.Foot.Mode==DriverMode.Driving,"host boards car");}
        yield return Sync("driver");
        if(!Host){Stand(s.Link.Peer.transform.TransformPoint(CityFleet.Road(s.Link.Peer.ModelType).passengerEntry),s.Link.Peer.transform.rotation);yield return Tap(Key.G);
            yield return WaitFor(()=>s.Foot.Mode==DriverMode.Passenger,"guest rides");}
        yield return Sync("rider");yield return new WaitForSeconds(.5f);
        Identity(s.Foot.Avatar,!Host);Identity(s.Link.Peer.Avatar,Host);
        var vehicle=Host?s.Car.transform:s.Link.Peer.transform;
        Vector3 vehicleStart=vehicle.position;
        DriveSmoke.Capture(s.lens,vehicle.TransformPoint(new Vector3(3.8f,2.2f,4.6f)),vehicle.TransformPoint(Vector3.up*.93f),FileAt("shared-car.jpg"),52);
        yield return Sync("seat-photo");
        if(Host){Press(Key.W);yield return WaitFor(()=>Vector3.Distance(vehicle.position,vehicleStart)>2,"shared car moves");Press(Key.Space);yield return WaitFor(()=>s.Car.Speed<.45f,"stop host");Press();}
        yield return Sync("drive-stop");
        Require(Vector3.Distance(vehicle.position,vehicleStart)>1,"replicated road movement");
        Note("Two pack avatars shared "+DriveCar.Models[Host?s.Car.ModelType:s.Link.Peer.ModelType]+" for "+Vector3.Distance(vehicle.position,vehicleStart).ToString("F1")+" m");
        if(!Host){yield return Tap(Key.G);yield return WaitFor(()=>s.Foot.Mode==DriverMode.Walking,"guest exits");}
        yield return Sync("left-car");
        if(!Host){
            int selected=-1;float deadline=Time.realtimeSinceStartup+25;
            while(selected<0&&Time.realtimeSinceStartup<deadline){
                for(int i=0;i<s.Traffic.Count;i++){
                    var tr=s.Traffic.VehicleTransform(i);
                    if(!tr||s.Traffic.Parked(i)||s.Traffic.SpeedAt(i)>.5f)continue;
                    var at=tr.TransformPoint(CityFleet.Road(s.Traffic.ModelAt(i)).entry);
                    Stand(at,tr.rotation);
                    if(s.Traffic.ClosestDoor(s.Foot.Position,-1,2.1f)==i){selected=i;break;}
                }
                yield return null;
            }
            Require(selected>=0,"stopped traffic car");int before=s.Traffic.ModelAt(selected);
            yield return new WaitForSeconds(.3f);yield return Tap(Key.F);
            yield return WaitFor(()=>s.Foot.Mode==DriverMode.Driving,"take over traffic");
            Require(s.Car.ModelType==before,"retained acquired model");Identity(s.Foot.Avatar,true);
            Note("Guest took over "+DriveCar.Models[before]);
        }else{
            yield return WaitFor(()=>s.Traffic.Ejections>0,"original AI driver exits");
            var ejected=s.Traffic.transform.Find("Exiting traffic driver");Require(ejected,"visible original ejection");
            var skin=ejected.GetComponentInChildren<SkinnedMeshRenderer>(true);
            Require(skin&&s.Crowd.Outfits.Any(o=>o.GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(r=>r.sharedMesh==skin.sharedMesh)),"ejected original rig");
            Note("Displaced NPC retained "+skin.sharedMesh.name);
        }
        yield return Sync("takeover");
        var generated=LocationCatalog.All.FirstOrDefault(x=>x.area!=null);Require(generated!=null,"installed generated location");
        if(Host)s.ChangeMap((byte)LocationCatalog.ByKey(generated.key),s.Visit+1);
        yield return WaitFor(()=>s.Ready&&s.Location.id==generated.id&&s.Link.Together&&s.Link.Peer&&s.Link.FramesReceived>3,"generated area",180);
        yield return new WaitForSeconds(1);
        Identity(s.Foot.Avatar,!Host);Identity(s.Link.Peer.Avatar,Host);
        Require(s.Traffic.Count>0&&s.Crowd.ActiveCount>0,"generated population");
        Note("Travel together "+s.Location.id+" with "+s.Traffic.Count+" pack cars");
        yield return Sync("arrived");
        if(Host)yield return Flights(true);
        else for(int i=0;i<4;i++){
            yield return Other("air-host"+i);yield return WaitFor(()=>s.Link.Peer.Plane?.Type==i&&s.Link.Friend.mode==DriverMode.Flying,"peer flying "+i);
            Identity(s.Link.Peer.Avatar,false);Require(s.Link.Peer.Avatar.parent==s.Link.Peer.Plane.hull,"pilot attached");
            Note("Observed "+CityFleet.AircraftNames[i]+" pilot and aircraft at "+s.Link.Peer.Plane.hull.position);Vector3 before=s.Link.Peer.Plane.hull.position;yield return WaitFor(()=>(s.Link.Peer.Plane.hull.position-before).magnitude>1,"moving remote aircraft");File.WriteAllText(FileAt("air-host"+i),"ok");
        }
        yield return Sync("host-flights");
        if(!Host)yield return Flights(true,1,1);
        else{yield return Other("air-guest1");yield return WaitFor(()=>s.Link.Friend.mode==DriverMode.Flying&&s.Link.Peer.Plane?.Type==1,"guest pilot");Identity(s.Link.Peer.Avatar,true);
            Require(s.Link.Peer.Avatar.parent==s.Link.Peer.Plane.hull,"guest pilot attached");
            File.WriteAllText(FileAt("air-guest1"),"ok");Note("Host observed Megan piloting the gyrocopter");}
        yield return Sync("end");
    }
    [Serializable] class Group{public Vector3 center;public float face;}
}

