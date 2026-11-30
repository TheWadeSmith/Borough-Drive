using System;
using System.Collections;
using System.IO;
using System.Net;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

// A single opt-in standalone journey uses ordinary input, socket framing and pack loading.
public partial class SeatPairCheck : MonoBehaviour
{
    string folder,role;bool host;DistrictSession s;Keyboard keyboard;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Optional(){
        var args=Environment.GetCommandLineArgs();int i=Array.IndexOf(args,"-seatPair");
        if(i<0||i+2>=args.Length)return;
        var check=new GameObject("Shared ride check").AddComponent<SeatPairCheck>();check.role=args[i+1];check.folder=args[i+2];Application.runInBackground=true;
    }
    void Photo(string name){
        var cam=s.lens;var previous=cam.targetTexture;var active=RenderTexture.active;
        var target=RenderTexture.GetTemporary(1200,675,24,RenderTextureFormat.ARGB32);
        var image=new Texture2D(target.width,target.height,TextureFormat.RGB24,false);
        try{cam.targetTexture=target;cam.Render();RenderTexture.active=target;
            image.ReadPixels(new Rect(0,0,target.width,target.height),0,0);image.Apply();
            File.WriteAllBytes(Path.Combine(folder,name+".png"),ImageConversion.EncodeToPNG(image));}
        finally{cam.targetTexture=previous;RenderTexture.active=active;RenderTexture.ReleaseTemporary(target);Destroy(image);}
    }
    void Mark(string key)=>File.WriteAllText(Path.Combine(folder,role+"-"+key),"ok");
    void TrafficPhoto(int model){
        var cam=s.lens;var oldPosition=cam.transform.position;var oldRotation=cam.transform.rotation;
        float oldFov=cam.fieldOfView,best=-1;Vector3 eye=default;Quaternion facing=default;
        try{
            cam.fieldOfView=51;
            for(int i=0;i<s.Traffic.Count;i++){
                var car=s.Traffic.VehicleTransform(i);
                if(!car||s.Traffic.Parked(i)||TrafficBody.Model(i,s.Location.key)!=model)continue;
                var center=car.position+Vector3.up*.95f;
                foreach(int side in new[]{-1,1})foreach(int end in new[]{-1,1}){
                    Vector3 at=car.TransformPoint(new Vector3(side*4.8f,2.2f,end*7.8f));
                    if(Physics.Linecast(at,center,1,QueryTriggerInteraction.Ignore)||Physics.CheckSphere(at,.28f,1))continue;
                    var orientation=Quaternion.LookRotation(center-at+car.forward*(end*.75f));
                    cam.transform.SetPositionAndRotation(at,orientation);
                    float score=end>0?.15f:0;
                    for(int j=0;j<s.Traffic.Count;j++){
                        if(i==j)continue;
                        var other=s.Traffic.VehicleTransform(j);if(!other)continue;
                        var point=other.position+Vector3.up;
                        var view=cam.WorldToViewportPoint(point);
                        if(view.z<4||view.z>70||view.x<.07f||view.x>.93f||view.y<.10f||view.y>.9f)continue;
                        if(!Physics.Linecast(at,point,1,QueryTriggerInteraction.Ignore))score+=18/(view.z+2);
                    }
                    if(score>best){eye=at;facing=orientation;best=score;}
                }
            }
            if(best>=0){cam.transform.SetPositionAndRotation(eye,facing);Photo("Traffic-"+model);}
        }finally{cam.transform.SetPositionAndRotation(oldPosition,oldRotation);cam.fieldOfView=oldFov;}
    }
    bool Other(string key)=>File.Exists(Path.Combine(folder,(host?"guest":"host")+"-"+key));
    IEnumerator Until(Func<bool> done,string stage,float seconds=35){
        float end=Time.realtimeSinceStartup+seconds;
        while(!done()&&Time.realtimeSinceStartup<end)yield return null;
        if(!done()){
            string why=stage+" | "+s.Link.Status+" | "+s.Foot?.Mode+" | "+s.Foot?.Notice+" | position "+s.Car.Body.position+" grounded "+s.Car.Grounded+" speed "+s.Car.Speed+" away "+s.Car.Away+" paused "+s.Car.Paused+" condition "+s.Car.Condition+" torque "+s.Car.GetComponentsInChildren<WheelCollider>()[2].motorTorque+" key "+keyboard.wKey.isPressed;
            File.WriteAllText(Path.Combine(folder,role+"-failed.txt"),why);Debug.LogError(why);Application.Quit(2);
        }
    }
    void Press(params Key[] keys){InputSystem.QueueStateEvent(keyboard,new KeyboardState(keys));}
    IEnumerator Tap(Key key){
        Press(key);yield return null;yield return null;
        Press();yield return null;yield return null;
    }
    IEnumerator TuningCheck(){
        var car=s.Car;int previousModel=car.ModelType,model=host?0:1;
        car.SetModel(model,false);
        int n=CarTuning.Names.Length;var saved=new int[n];
        for(int i=0;i<n;i++)saved[i]=car.Tuning.Level((CarTuning.Setting)i);
        var pad=host?null:InputSystem.AddDevice<Gamepad>();
        IEnumerator Button(Key key,GamepadButton button){
            if(host){yield return Tap(key);yield break;}
            InputSystem.QueueStateEvent(pad,new GamepadState().WithButton(button));yield return null;yield return null;
            InputSystem.QueueStateEvent(pad,new GamepadState());yield return null;yield return null;
        }
        void Check(bool ok,string message){
            if(ok)return;
            File.WriteAllText(Path.Combine(folder,role+"-failed.txt"),message);
            Application.Quit(8);throw new InvalidOperationException(message);
        }
        try{
            car.ResetTuning();Mark("tune-stock");yield return Until(()=>Other("tune-stock"),"both setups stock");
            yield return Tap(Key.Escape);yield return Tap(Key.Tab);
            yield return Button(Key.DownArrow,GamepadButton.DpadDown);yield return Button(Key.DownArrow,GamepadButton.DpadDown);
            yield return Button(Key.Enter,GamepadButton.South);
            if(host){
                yield return Until(()=>Other("tune-edited"),"guest edits tune first");
                for(int i=0;i<n;i++)Check(car.Tuning.Level((CarTuning.Setting)i)==CarTuning.Stock,"guest edit changed host");
            }
            int delta=host?1:-1;
            for(int i=0;i<n;i++){
                if(i>0)yield return Button(Key.DownArrow,GamepadButton.DpadDown);
                yield return Button(Key.RightArrow,GamepadButton.DpadLeft);
            }
            Mark("tune-edited");yield return Until(()=>Other("tune-edited"),"both tuned");
            car.SetModel(2,false);car.SetModel(model,false);
            for(int i=0;i<n;i++)Check(car.Tuning.Level((CarTuning.Setting)i)==CarTuning.Stock+delta,"personal setting lost after model switch: "+i);
            var wheels=car.GetComponentsInChildren<WheelCollider>();
            float factor=1f+delta*.1f;
            Check(Mathf.Abs(wheels[0].suspensionSpring.spring-37000f*factor)<2,"suspension did not change");
            if(host){ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Tuning.png"));yield return new WaitForSecondsRealtime(.3f);}
            yield return Tap(Key.Escape);Press(Key.W);
            yield return Until(()=>wheels[2].motorTorque>0,"rear axle drives",5);
            float expected=1260f*(host?1f:.91f)*factor*Mathf.Clamp01(1-Mathf.Abs(car.SignedSpeed)/58);
            Check(wheels[0].motorTorque==0&&Mathf.Abs(wheels[2].motorTorque-expected)<15,"rear drive torque does not match tune");
            Press(Key.S);yield return Until(()=>wheels[0].brakeTorque>900,"service brakes engage",4);
            Check(Mathf.Abs(wheels[0].brakeTorque-2150f*factor)<2&&Mathf.Abs(wheels[2].brakeTorque-1420f*factor)<2,"brake force does not match tune");
            Press(Key.D);yield return Until(()=>wheels[0].steerAngle>=35f*(host?1f:1.09f)*factor-.3f,"custom steering lock",4);
            Check(Mathf.Abs(wheels[2].sidewaysFriction.stiffness-1.3f*factor)<.025f,"rear lateral grip does not match tune");
            Press();yield return null;yield return null;yield return Tap(Key.Escape);
            yield return Button(Key.UpArrow,GamepadButton.DpadUp);yield return Button(Key.UpArrow,GamepadButton.DpadUp);
            yield return Button(Key.Enter,GamepadButton.South);
            for(int i=0;i<n;i++)Check(car.Tuning.Level((CarTuning.Setting)i)==CarTuning.Stock,"restore stock missed "+i);
            Check(Mathf.Abs(wheels[0].suspensionSpring.spring-37000)<2,"stock springs not restored");
            for(int i=0;i<5;i++)yield return Tap(Key.Tab);
            yield return Tap(Key.Escape);
            if(!host){
                car.AdjustTuning(CarTuning.Setting.SteeringLock,2);bool previousAssist=car.SuperHandling;
                car.SuperHandling=true;Press(Key.D);
                yield return Until(()=>car.SteerAngle>DriveCar.SteeringStop-.05f,"hatch maximum steering",4);
                Check(car.SteerAngle<=DriveCar.SteeringStop,"tuned steering exceeds network range");
                yield return new WaitForSecondsRealtime(.35f);Press();car.SuperHandling=previousAssist;
                car.ResetTuning();
            }
            Mark("tune-done");yield return Until(()=>Other("tune-done")&&s.Link.Together,"both drivers stay connected");
            File.WriteAllText(Path.Combine(folder,role+"-tuning.txt"),"PASS "+(host?"keyboard 110%":"controller 90%")+" · model reload, independent tuning, five physics outputs and stock reset");
        }finally{
            for(int i=0;i<n;i++){var setting=(CarTuning.Setting)i;car.AdjustTuning(setting,saved[i]-car.Tuning.Level(setting));}
            car.SetModel(previousModel,false);if(pad!=null)InputSystem.RemoveDevice(pad);
        }
    }
    IEnumerator PopulationCheck(){
        int savedFeet=PopulationScale.Pedestrians,savedCars=PopulationScale.Traffic;
        if(host){s.Crowd.SetDensity(PopulationScale.Normal,false);s.Traffic.SetDensity(PopulationScale.Normal,false);}
        yield return Until(()=>s.Crowd.Density==2&&s.Traffic.Density==2,"baseline population");
        Mark("baseline");yield return Until(()=>Other("baseline"),"guest baseline");
        if(host){
            yield return Tap(Key.Escape);yield return Tap(Key.Tab);yield return Tap(Key.Tab);
            yield return Tap(Key.LeftArrow);yield return Tap(Key.LeftArrow);
            yield return Tap(Key.DownArrow);yield return Tap(Key.LeftArrow);yield return Tap(Key.LeftArrow);
        }
        yield return Until(()=>s.Crowd.Density==0&&s.Traffic.Density==0&&s.Crowd.ActiveCount==0&&s.Traffic.ActiveCount==0,"both multipliers off");
        if(!host){
            s.Crowd.SetDensity(4,false);s.Traffic.SetDensity(6,false);
            if(s.Crowd.Density!=0||s.Traffic.Density!=0){Debug.LogError("Guest changed population");Application.Quit(6);yield break;}
        }
        Mark("empty");yield return Until(()=>Other("empty"),"empty population confirmed");
        if(host){
            for(int i=0;i<6;i++)yield return Tap(Key.RightArrow);
            yield return Tap(Key.UpArrow);for(int i=0;i<4;i++)yield return Tap(Key.RightArrow);
        }
        yield return Until(()=>s.Crowd.Density==4&&s.Traffic.Density==6&&s.Crowd.ActiveCount>=390&&s.Traffic.ActiveCount>=18,"expanded population");
        var models=new System.Collections.Generic.HashSet<Mesh>();
        for(int i=0;i<s.Traffic.Count;i++){var t=s.Traffic.VehicleTransform(i);if(t)models.Add(t.GetComponent<MeshFilter>().sharedMesh);}
        if(models.Count!=DriveCar.Models.Length){Debug.LogError("Missing distinct fleet meshes");Application.Quit(7);yield break;}
        File.WriteAllText(Path.Combine(folder,role+"-population.txt"),"PASS "+s.Crowd.ActiveCount+" pedestrians, "+s.Traffic.ActiveCount+" cars, "+models.Count+" vehicle meshes");
        if(host){
            ScreenCapture.CaptureScreenshot(Path.Combine(folder,"World-menu.png"));
            yield return new WaitForSecondsRealtime(.5f);
            for(int model=0;model<DriveCar.Models.Length;model++){TrafficPhoto(model);yield return null;}
        }
        Mark("scaled");yield return Until(()=>Other("scaled"),"both expanded");
        if(host){
            s.Crowd.SetDensity(savedFeet,true);s.Traffic.SetDensity(savedCars,true);
            yield return Tap(Key.Escape);
        }
        yield return null;
    }
    IEnumerator CheckHeadroom(){
        int original=s.Car.ModelType;
        var vehicle=host?s.Car.transform:s.Link.Peer.transform;
        var rows=new System.Collections.Generic.List<string>();var mesh=new Mesh();
        var vertices=new System.Collections.Generic.List<Vector3>();
        try{
            for(int model=0;model<DriveCar.Models.Length;model++){
                if(host)s.Car.SetModel(model,false);
                string label=host?"Friend on foot":"Local driver on foot";
                yield return Until(()=>vehicle.Find(label)&&(host||s.Link.Peer.ModelType==model),"rider attached in "+DriveCar.Models[model]);
                yield return new WaitForSecondsRealtime(.22f);
                var rider=vehicle.Find(label);float top=float.NegativeInfinity,bottom=float.PositiveInfinity,side=0;
                foreach(var skin in rider.GetComponentsInChildren<SkinnedMeshRenderer>()){
                    skin.BakeMesh(mesh);mesh.GetVertices(vertices);var space=vehicle.worldToLocalMatrix*skin.localToWorldMatrix;
                    foreach(var v in vertices){var p=space.MultiplyPoint3x4(v);top=Mathf.Max(top,p.y);bottom=Mathf.Min(bottom,p.y);side=Mathf.Max(side,Mathf.Abs(p.x));}
                }
                float clear=CoupeBody.RoofHeight(model)-top;
                rows.Add(DriveCar.Models[model]+" clearance="+clear.ToString("F3")+" m, sole="+bottom.ToString("F3")+" m, side="+side.ToString("F3")+" m");
                File.WriteAllLines(Path.Combine(folder,role+"-headroom.txt"),rows);
                if(!float.IsFinite(clear)||clear<.035f||bottom<.12f||side>.82f){
                    File.WriteAllText(Path.Combine(folder,role+"-failed.txt"),"Seat fit: "+rows[rows.Count-1]);Application.Quit(9);yield break;
                }
                Mark("fit"+model);yield return Until(()=>Other("fit"+model),"other rider view "+model);
            }
            if(host)s.Car.SetModel(original,false);
        }finally{Destroy(mesh);}
    }
    void AtDoor(Transform vehicle,int side){
        var actor=s.Foot.GetComponentInChildren<CharacterController>(true);actor.enabled=false;
        Vector3 p=vehicle.TransformPoint(new Vector3(side*1.58f,.05f,-.18f));
        if(Physics.Raycast(p+Vector3.up,Vector3.down,out var hit,3,1,QueryTriggerInteraction.Ignore))p=hit.point+Vector3.up*.04f;
        actor.transform.position=p;actor.enabled=true;Physics.SyncTransforms();
    }
    string lastMode;float nextPose;
    void Update(){
        var session=s?s:FindAnyObjectByType<DistrictSession>();
        if(!session||!session.Car)return;
        var c=session.Car;if(!c.GetComponent<SeatCollisionWitness>())c.gameObject.AddComponent<SeatCollisionWitness>();
        if(Time.unscaledTime<nextPose)return;nextPose=Time.unscaledTime+.5f;
        string mode=(session.Foot?session.Foot.Mode.ToString():"loading")+" hp="+c.Condition;
        if(mode!=lastMode){Debug.Log("SEAT_CHECK "+mode+" pos="+c.Body.position+" velocity="+c.Body.linearVelocity);lastMode=mode;}
    }
    IEnumerator Start(){
        Directory.CreateDirectory(folder);host=role=="host";
        if(host&&(File.Exists(Path.Combine(folder,"population-check"))||File.Exists(Path.Combine(folder,"tuning-check")))){
            yield return new WaitUntil(()=>FindAnyObjectByType<DriveTitle>());
            yield return new WaitForSecondsRealtime(.75f);
            ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Title-menu.png"));
            yield return new WaitForSecondsRealtime(.2f);
        }
        yield return DriveSmoke.LoadForCheck();
        s=FindAnyObjectByType<DistrictSession>();keyboard=InputSystem.AddDevice<Keyboard>();yield return new WaitForSecondsRealtime(.7f);
        if(host){s.Link.Host(IPAddress.Loopback,0);File.WriteAllText(Path.Combine(folder,"port"),s.Link.BoundPort.ToString());}
        else{s.Link.Join("127.0.0.1",int.Parse(File.ReadAllText(Path.Combine(folder,"port"))));}
        yield return Until(()=>s.Link.Together,"connect");
        yield return Until(()=>host||s.Link.CrowdFrames>2,"first world frames");
        string destination=Path.Combine(folder,"district-only.txt");
        if(File.Exists(destination)){
            string id=File.ReadAllText(destination).Trim();
            int target=-1;
            for(int i=0;i<LocationCatalog.All.Count;i++)if(LocationCatalog.All[i].id==id)target=i;
            RequireStreet(target>=0,"Missing requested area "+id);
            Mark("ready-to-travel");yield return Until(()=>Other("ready-to-travel"),"both clients ready");
            if(host)yield return new WaitForSecondsRealtime(.3f);
            bool picker=File.Exists(Path.Combine(folder,"travel-picker.txt"));
            yield return SharedArrival((byte)target,picker);
            if(picker&&target!=1)yield return SharedArrival(1,true);
            int frames=s.Link.FramesReceived;
            yield return Until(()=>s.Link.Together&&s.Link.FramesReceived>frames+5&&
                (host?s.Traffic.Travelled>1:s.Traffic.Received>1),"shared district traffic");
            File.WriteAllText(Path.Combine(folder,role+"-result.txt"),"PASS "+id+" | traffic "+s.Traffic.ActiveCount+
                " | pedestrians "+s.Crowd.ActiveCount+" | peer frames "+s.Link.FramesReceived);
            Mark("finished");yield return Until(()=>Other("finished"),"both arrivals recorded");
            yield return new WaitForSecondsRealtime(.5f);Application.Quit();yield break;
        }
        if(File.Exists(Path.Combine(folder,"street-check"))){yield return StreetJourney();yield break;}
        if(File.Exists(Path.Combine(folder,"tuning-check")))yield return TuningCheck();
        if(File.Exists(Path.Combine(folder,"population-check")))yield return PopulationCheck();
        if(host){
            Photo("Manhattan");
            yield return Until(()=>s.Link.Friend.mode==DriverMode.Passenger&&s.Link.Friend.ride==1,"guest boards");
            if(File.Exists(Path.Combine(folder,"tuning-check")))yield return CheckHeadroom();
            Vector3 start=s.Car.Body.position;
            Press(Key.W,Key.B);
            yield return Until(()=>{
                Press(Key.W,Key.B);
                return Vector3.Distance(start,s.Car.Body.position)>4;
            },"host drives");
            Press(Key.Space);yield return Until(()=>s.Car.Speed<.45f,"host stops");Press();
            Mark("stopped");yield return Until(()=>Other("exited"),"guest exits");
        }else{
            Press(Key.F);yield return null;yield return null;Press();
            yield return Until(()=>s.Foot.Mode==DriverMode.Walking,"guest driver exit");
            AtDoor(s.Link.Peer.transform,1);yield return new WaitForSecondsRealtime(.2f);
            var pad=InputSystem.AddDevice<Gamepad>();
            InputSystem.QueueStateEvent(pad,new GamepadState().WithButton(GamepadButton.DpadUp));
            yield return null;yield return null;InputSystem.QueueStateEvent(pad,new GamepadState());
            yield return Until(()=>s.Foot.Mode==DriverMode.Passenger,"passenger entry via controller");
            if(File.Exists(Path.Combine(folder,"tuning-check")))yield return CheckHeadroom();
            Vector3 parked=s.Car.Body.position;
            Press(Key.W,Key.M);yield return null;yield return null;Press(Key.W);
            yield return Until(()=>Other("stopped")&&s.Link.Peer.Velocity.magnitude<.6f,"ride to a stop");
            if(!s.Car.MapOpen||!s.Car.Away||(s.Car.Body.position-parked).magnitude>.7f||
                (s.PlayerPosition-FootDriver.PassengerSeat(s.Link.Peer.transform,s.Link.Peer.ModelType)).magnitude>.02f){Debug.LogError("Rider detached from car or drove parked vehicle");Application.Quit(3);yield break;}
            Press(Key.M);yield return null;yield return null;Press();yield return null;Press(Key.G);yield return null;yield return null;Press();
            yield return Until(()=>s.Foot.Mode==DriverMode.Walking,"passenger exit");Mark("exited");
            Transform target=null;float stopBy=Time.realtimeSinceStartup+12;
            while(Time.realtimeSinceStartup<stopBy){
                for(int i=0;i<s.Traffic.Count;i++){
                    var t=s.Traffic.VehicleTransform(i);if(!t||s.Traffic.Parked(i))continue;
                    if(s.Traffic.SpeedAt(i)<.65f){target=t;break;}
                }
                if(!target&&s.Traffic.Count>0)target=s.Traffic.VehicleTransform(0);
                if(target){
                    AtDoor(target,-1);
                    if(s.Traffic.ClosestDoor(s.Foot.Position,-1,2.1f)>=0&&s.Traffic.SpeedAt(s.Traffic.ClosestDoor(s.Foot.Position,-1,2.1f))<1.1f)break;
                }
                yield return null;
            }
            yield return new WaitForSecondsRealtime(.15f);Press(Key.F);yield return null;yield return null;Press();
            yield return Until(()=>s.Foot.Mode==DriverMode.Driving,"guest takes traffic car");
            Mark("takeover");
        }
        if(host){yield return Until(()=>Other("takeover")&&s.Traffic.Ejections>0,"host confirms traffic takeover");s.ChangeMap(1,s.Visit+1);}
        yield return Until(()=>s.MapId==1&&s.Ready&&s.Link.Together,"Frederick travel",70);
        if(host){yield return new WaitForSecondsRealtime(.9f);Photo("Frederick");}
        Mark("frederick");yield return Until(()=>Other("frederick"),"Frederick guest ready");
        if(host){yield return new WaitForSecondsRealtime(.55f);s.ChangeMap(2,s.Visit+1);}
        yield return Until(()=>s.MapId==2&&s.Ready&&s.Link.Together,"external pack travel",70);
        yield return Until(()=>s.Crowd.Spawned>0&&s.Traffic.Count>0&&(host?s.Traffic.Travelled>2:s.Traffic.Received>2),"pack traffic and crowd");
        if(s.Location.id!="annapolis"||s.Location.columns*s.Location.rows!=9||!s.Crowd.District.nav){Application.Quit(4);yield break;}
        if(host)Photo("Annapolis");
        string selected=Path.Combine(folder,"travel-area.txt");
        if(File.Exists(selected)){
            string id=File.ReadAllText(selected).Trim();
            int next=-1;for(int i=0;i<LocationCatalog.All.Count;i++)if(LocationCatalog.All[i].id==id)next=i;
            if(next<0){Debug.LogError("Saved area missing after restart");Application.Quit(5);yield break;}
            Mark("annapolis");yield return Until(()=>Other("annapolis"),"both players in Annapolis");
            if(host)s.ChangeMap((byte)next,s.Visit+1);
            yield return Until(()=>s.MapId==next&&s.Ready&&s.Link.Together,"saved area travel",90);
            yield return Until(()=>s.Crowd.Spawned>0&&s.Traffic.Count>0&&(host?s.Traffic.Travelled>2:s.Traffic.Received>2),"shared generated traffic");
            if(host)Photo("SharedArea");
        }
        File.WriteAllText(Path.Combine(folder,role+"-result.txt"),"PASS "+s.Location.id+" | residents "+s.Crowd.Spawned+" | traffic "+s.Traffic.Count+" | frames "+s.Link.FramesReceived);
        yield return new WaitForSecondsRealtime(host?1.25f:.9f);s.Link.Leave();Application.Quit();
    }
}


public class SeatCollisionWitness : MonoBehaviour {
    void OnCollisionEnter(Collision hit){
        if(hit.relativeVelocity.magnitude>4||hit.impulse.magnitude>5500)
            Debug.Log("SEAT_CONTACT "+hit.collider.name+" at "+transform.position+" relative "+hit.relativeVelocity+" impulse "+hit.impulse.magnitude);
    }
}
