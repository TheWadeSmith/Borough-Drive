using System;
using System.Collections;
using System.Globalization;
using System.IO;
using System.Net;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

// Optional standalone acceptance run. All pilot and menu actions are virtual pad events.
public sealed class FlightPadCheck : MonoBehaviour {
    string folder;
    bool helicopter,observer,paired,keyboardMode;
    Keyboard keyboard;
    Gamepad pad;
    DistrictSession session;
    CityAircraft craft;
    CareerCheckAudio sound;
    float start;
    bool recording;
    static readonly CultureInfo Invariant=CultureInfo.InvariantCulture;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install(){
        string path=DriverCareer.Arg("-flightPadCheck");
        if(path==null)return;
        var run=new GameObject("Aircraft gamepad check").AddComponent<FlightPadCheck>();
        run.keyboardMode=DriverCareer.Arg("-flightDevice")=="keyboard";
        run.folder=path;run.helicopter=DriverCareer.Arg("-flightCraft")=="helicopter";
        string role=DriverCareer.Arg("-flightPeer");
        run.observer=role=="observer";run.paired=role!=null;Directory.CreateDirectory(path);
        Application.runInBackground=true;
    }
    int Kind=>helicopter?CityAircraft.Helicopter:0;
    void Note(string message){
        File.AppendAllText(Path.Combine(folder,observer?"observer.txt":"pilot.txt"),(Time.realtimeSinceStartup-start).ToString("F3",Invariant)+" "+message+"\n");
    }
    void Require(bool ok,string message){
        if(ok)return;
        Note("FAIL "+message+"  mode="+session?.Foot?.Mode+"  pos="+craft?.hull.position+"  speed="+craft?.Speed+"  grounded="+craft?.Grounded+"  notice="+session?.Foot?.Notice);
        sound?.Finish();Application.Quit(2);throw new InvalidOperationException(message);
    }
    IEnumerator Until(Func<bool> done,string label,float time=30){
        float stop=Time.realtimeSinceStartup+time;
        while(!done()&&Time.realtimeSinceStartup<stop)yield return null;
        Require(done(),label);Note(label);
    }
    void Input(GamepadState state,params Key[] keys){
        if(keyboardMode)InputSystem.QueueStateEvent(keyboard,new KeyboardState(keys));
        else InputSystem.QueueStateEvent(pad,state);
    }
    IEnumerator Tap(GamepadButton button){
        Key key=button switch{
            GamepadButton.DpadDown=>Key.DownArrow,GamepadButton.DpadUp=>Key.UpArrow,
            GamepadButton.DpadRight=>Key.RightArrow,GamepadButton.RightShoulder=>Key.Tab,
            GamepadButton.Start=>Key.Escape,GamepadButton.South=>Key.Enter,GamepadButton.East=>Key.B,
            GamepadButton.West=>Key.F,_=>throw new ArgumentOutOfRangeException(nameof(button))
        };
        Input(new GamepadState().WithButton(button),key);yield return null;yield return null;
        Input(default);yield return null;yield return null;
    }
    IEnumerator Frames(){
        var end=new WaitForEndOfFrame();int index=0;float next=0;
        string dir=Directory.CreateDirectory(Path.Combine(folder,"frames")).FullName;
        using var log=new StreamWriter(Path.Combine(folder,"frames.tsv"));
        while(recording){
            yield return end;
            float at=Time.realtimeSinceStartup-start;
            if(at<next)continue;
            var frame=ScreenCapture.CaptureScreenshotAsTexture();
            File.WriteAllBytes(Path.Combine(dir,index.ToString("D5")+".jpg"),frame.EncodeToJPG(82));Destroy(frame);
            log.WriteLine(index+" "+at.ToString("F4",Invariant));log.Flush();index++;next=at+1/15f;
        }
    }
    IEnumerator Start(){
        yield return null;session=FindAnyObjectByType<DistrictSession>();
        InputSystem.settings.backgroundBehavior=InputSettings.BackgroundBehavior.IgnoreFocus;
        if(keyboardMode)keyboard=DriveSmoke.AddCareerKeyboard();else pad=DriveSmoke.CareerPad();
        start=Time.realtimeSinceStartup;
        if(!observer && DriverCareer.Arg("-flightVideo")=="yes"){recording=true;StartCoroutine(Frames());}
        yield return new WaitForSecondsRealtime(.7f);
        yield return Tap(GamepadButton.DpadDown);yield return Tap(GamepadButton.DpadDown);
        yield return Tap(GamepadButton.DpadRight);yield return Tap(GamepadButton.DpadUp);yield return Tap(GamepadButton.DpadUp);
        yield return Tap(GamepadButton.South);
        yield return Until(()=>session.Ready,"Controller title entry",150);
        yield return new WaitForSecondsRealtime(.8f);
        if(DriverCareer.Arg("-trafficPassCheck")=="yes"){
            yield return session.Traffic.CheckStoppedQueue(session.Foot,(ok,line)=>{Require(ok,line);Note(line);},true);
            Note("PASS");Application.Quit();yield break;
        }
        if(paired){
            string port=Path.Combine(folder,"port");
            if(!observer){session.Link.Host(IPAddress.Loopback,0);File.WriteAllText(port,session.Link.BoundPort.ToString());}
            else{yield return Until(()=>File.Exists(port),"Pilot ready",90);session.Link.Join("127.0.0.1",int.Parse(File.ReadAllText(port)));}
            yield return Until(()=>session.Link.Together&&session.Link.FramesReceived>5,"Connected",90);
        }
        if(DriverCareer.Arg("-flightBoundaryCheck")=="yes"){
            if(observer)yield return ObserveBoundaries();
            else yield return CheckBoundaries();
            Note("PASS");Application.Quit();yield break;
        }
        if(observer){yield return Observe();Application.Quit();yield break;}
        yield return Tap(GamepadButton.Start);yield return Until(()=>session.Car.Paused,"Pause menu");
        yield return Tap(GamepadButton.RightShoulder);yield return Tap(GamepadButton.DpadUp);yield return Tap(GamepadButton.South);
        var hud=session.GetComponent<DriveHud>();
        int slot=DriveCar.Models.Length+Kind;
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var cursor=typeof(DriveHud).GetField("selected",flags);
        var menu=typeof(DriveHud).GetField("spawnMenu",flags);
        Require((bool)menu.GetValue(hud),"Spawn grid opened at Vehicle tab");
        for(int i=0;i<20;i++){
            int row=(int)cursor.GetValue(hud);
            if(row==slot)break;
            if(row/2==slot/2)yield return Tap(GamepadButton.DpadRight);
            else yield return Tap(row<slot?GamepadButton.DpadDown:GamepadButton.DpadUp);
        }
        Require((int)cursor.GetValue(hud)==slot,"Selected aircraft grid cell");
        var requestPosition=session.Foot.Position;var requestMode=session.Foot.Mode;
        yield return new WaitForSecondsRealtime(.45f);yield return Tap(GamepadButton.South);
        yield return Until(()=>session.Foot.Aircraft?.Type==Kind&&!session.Car.Paused,"Aircraft spawned");
        craft=session.Foot.Aircraft;
        {
            Require(session.Foot.Mode==requestMode&&Vector3.Distance(session.Foot.Position,requestPosition)<1,"Aircraft request kept player in place");
            RoadProof(craft,"Spawn");
            if(session.Foot.Mode==DriverMode.Driving){yield return Tap(GamepadButton.West);yield return Until(()=>session.Foot.Mode==DriverMode.Walking,"Leave car");}
            float end=Time.realtimeSinceStartup+65;
            var yaw=typeof(FootDriver).GetField("yaw",flags);
            while(Vector3.Distance(session.Foot.Position,craft.Door)>2.8f&&Time.realtimeSinceStartup<end){
                var dir=Quaternion.Euler(0,-(float)yaw.GetValue(session.Foot),0)*(craft.Door-session.Foot.Position).normalized;
                if(keyboardMode){
                    var keys=new System.Collections.Generic.List<Key>();
                    if(Mathf.Abs(dir.x)>.35f)keys.Add(dir.x>0?Key.D:Key.A);
                    if(Mathf.Abs(dir.z)>.35f)keys.Add(dir.z>0?Key.W:Key.S);
                    Input(default,keys.ToArray());
                }else Input(new GamepadState{leftStick=new Vector2(dir.x,dir.z)}.WithButton(GamepadButton.LeftStick));
                yield return null;
            }
            Input(default);
            Require(Vector3.Distance(session.Foot.Position,craft.Door)<3.3f,"Reached street aircraft");
        }
        yield return new WaitForSecondsRealtime(.35f);
        yield return Tap(GamepadButton.West);yield return Until(()=>session.Foot.Mode==DriverMode.Flying,"Board");
        var at=craft.hull.position;float heading=craft.hull.eulerAngles.y;
        if(recording){
            sound=session.lens.gameObject.AddComponent<CareerCheckAudio>();sound.Open(Path.Combine(folder,"flight.wav"));Note("AUDIO_START");
        }
        if(helicopter){
            Input(new GamepadState{rightTrigger=.70f},Key.Space);
            yield return Until(()=>!craft.Grounded&&craft.hull.position.y>at.y+6,"Vertical lift");
            Input(default);yield return new WaitForSeconds(.9f);var hover=craft.hull.position;
            yield return new WaitForSeconds(1.0f);Require(Vector3.Distance(hover,craft.hull.position)<.16f,"Neutral hover drift");Note("Hover "+hover);ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Hover.png"));
            Input(new GamepadState{leftStick=new Vector2(.45f,.5f),rightStick=new Vector2(.48f,.12f)}.WithButton(GamepadButton.RightShoulder),Key.W,Key.D);
            yield return Until(()=>Mathf.Abs(Mathf.DeltaAngle(heading,craft.hull.eulerAngles.y))>28&&craft.Speed>2.8f,"Cyclic translation and pedal turn");
            Input(new GamepadState().WithButton(GamepadButton.South),Key.LeftShift);yield return Until(()=>craft.Speed<.1f,"Hover recovery");
            Input(new GamepadState{leftTrigger=.55f},Key.LeftCtrl);
        }else{
            Input(new GamepadState{rightTrigger=1},Key.W);
            yield return Until(()=>craft.Throttle>=.46f,"Set takeoff power");
            Input(new GamepadState{leftStick=new Vector2(0,-.68f)},Key.Space);
            yield return Until(()=>craft.HeightAboveGround>1.7f&&!craft.Grounded,"Street takeoff",50);
            Note("Takeoff traveled "+Vector3.Distance(at,craft.hull.position)+" m, height "+craft.HeightAboveGround+" m");
            Input(new GamepadState{leftTrigger=1,leftStick=new Vector2(0,.65f)}.WithButton(GamepadButton.South),Key.LeftCtrl,Key.S,Key.LeftShift);
        }
        yield return Until(()=>craft.Grounded,"Touchdown",65);
        var landing=Quaternion.Euler(0,-craft.State.launchYaw,0)*(craft.hull.position-craft.State.launch);
        Note("Touchdown offset "+landing+" speed="+craft.Speed);
        RoadProof(craft,"Landing");
        if(!helicopter)Require(craft.Speed>5,"Plane rolled on street");
        Input(new GamepadState{leftTrigger=1}.WithButton(GamepadButton.South),Key.S,Key.LeftShift);
        yield return Until(()=>craft.Speed<.5f,"Ground stop",45);
        Input(default);yield return new WaitForSeconds(.75f);
        Require(Vector2.Distance(new Vector2(craft.hull.position.x,craft.hull.position.z),new Vector2(at.x,at.z))>(helicopter?.6f:25),"Travel distance");
        Note("Landing start="+at+" end="+craft.hull.position+" power="+craft.Throttle.ToString("F2"));
        yield return Tap(GamepadButton.West);yield return Until(()=>session.Foot.Mode==DriverMode.Walking,"Exit");
        if(paired)yield return Until(()=>File.Exists(Path.Combine(folder,"peer-pass")),"Observer confirmed",60);
        yield return new WaitForSecondsRealtime(.6f);
        var doorPosition=session.Foot.Position;yield return Tap(GamepadButton.East);
        Require(Vector3.Distance(doorPosition,session.Foot.Position)<1,"Street exit remained beside aircraft");
        yield return new WaitForSecondsRealtime(.4f);recording=false;sound?.Finish();
        if(DriverCareer.Arg("-flightControls")=="yes"){
            yield return Tap(GamepadButton.Start);
            var tab=typeof(DriveHud).GetField("tab",flags);
            for(int i=0;i<8&&(int)tab.GetValue(hud)!=5;i++)yield return Tap(GamepadButton.RightShoulder);
            Require((int)tab.GetValue(hud)==5,"Controls tab");
            yield return Tap(GamepadButton.DpadRight);yield return Tap(GamepadButton.DpadRight);
            Require((int)typeof(DriveHud).GetField("bindingsPage",flags).GetValue(hud)==2,"Flight controls page");
            ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Flight controls.png"));
            yield return new WaitForSecondsRealtime(.5f);
        }
        Note("PASS");yield return null;Application.Quit();
    }
    IEnumerator CheckBoundaries(){
        Require(session.Location.id=="frederick","Downtown Frederick");
        foreach(int kind in new[]{1,2,3,0,CityAircraft.Helicopter}){
            Vector3 at=session.Foot.Position;var mode=session.Foot.Mode;
            string result=session.Foot.SpawnAircraft(kind);
            craft=session.Foot.Aircraft;
            Require(craft?.Type==kind&&craft.Grounded,result);
            Require(session.Foot.Mode==mode&&Vector3.Distance(at,session.Foot.Position)<.1f,"Aircraft request leaves player in place");
            RoadProof(craft,CityFleet.AircraftNames[kind]);
            yield return Until(()=>File.Exists(Path.Combine(folder,"road-"+kind)),"Peer road spawn "+kind);
        }
        yield return Tap(GamepadButton.West);
        yield return Until(()=>session.Foot.Mode==DriverMode.Walking,"Leave car");
        foreach(int kind in new[]{CityAircraft.Helicopter,0}){
            if(craft.Type!=kind){
                string result=session.Foot.SpawnAircraft(kind);craft=session.Foot.Aircraft;
                Require(craft.Type==kind,result);
            }
            // Start next to the selected aircraft for this focused boundary case.
            PutAtDoor();
            yield return Tap(GamepadButton.West);
            yield return Until(()=>session.Foot.Mode==DriverMode.Flying,"Board "+kind);
            bool heli=kind==CityAircraft.Helicopter;
            Input(heli?new GamepadState{rightTrigger=1}:new GamepadState{rightTrigger=1,leftStick=new Vector2(0,-.7f)});
            yield return Until(()=>!craft.Grounded&&craft.HeightAboveGround>2,"Road takeoff "+kind);
            Input(default);
            var map=session.Map;
            float air=map.ground.Height(map.WorldX-15,0)+80;
            var headingField=typeof(CityAircraft).GetField("heading",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
            headingField.SetValue(craft,90f);
            craft.hull.SetPositionAndRotation(new Vector3(map.WorldX-18,air,0),Quaternion.Euler(0,90,0));
            Input(heli?new GamepadState{leftStick=new Vector2(0,1)}:default);
            yield return Until(()=>craft.hull.position.x>map.WorldX+110,"Cleared invisible wall "+kind,20);
            Require(Mathf.Abs(Mathf.DeltaAngle(craft.hull.eulerAngles.y,90))<2,"Heading remains under pilot control");
            float far=Mathf.Max(915,map.WorldX+140);
            yield return Until(()=>craft.hull.position.x>far,"Beyond previous peer validation limit "+kind,55);
            Require(!craft.Grounded&&!craft.HasGroundBelow,"No landing surface in open air");
            yield return Until(()=>File.Exists(Path.Combine(folder,"outside-"+kind)),"Peer saw outside flight "+kind,8);
            Input(new GamepadState{leftStick=heli?Vector2.zero:new Vector2(1,0)}.WithButton(GamepadButton.RightShoulder));
            yield return Until(()=>Mathf.Abs(Mathf.DeltaAngle(craft.hull.eulerAngles.y,270))<4,"Pilot U-turn "+kind,12);
            Input(heli?new GamepadState{leftStick=new Vector2(0,1)}:default);
            yield return Until(()=>map.Boundary.Contains(new Vector2(craft.hull.position.x,craft.hull.position.z)),"Re-entered district "+kind,55);
            yield return new WaitForSecondsRealtime(.35f);
            File.WriteAllText(Path.Combine(folder,"inside-"+kind),"ok");
            Input(default);
            if(!heli)break;
            // After the boundary checks, restore the helicopter above its real
            // launch road to check normal touchdown and exit before the plane run.
            yield return Until(()=>craft.Speed<.1f,"Helicopter hover before approach");
            var pose=craft.State;
            craft.hull.SetPositionAndRotation(pose.launch+Vector3.up*7,Quaternion.Euler(0,pose.launchYaw,0));
            yield return new WaitForSecondsRealtime(.5f);
            Input(new GamepadState{leftTrigger=.7f});
            yield return Until(()=>craft.Grounded,"Helicopter returned to road surface");
            Input(default);RoadProof(craft,"Helicopter landing");
            yield return Tap(GamepadButton.West);yield return Until(()=>session.Foot.Mode==DriverMode.Walking,"Helicopter exit");
        }
    }
    void PutAtDoor(){
        var actor=session.Foot.Avatar;
        var controller=actor.GetComponent<CharacterController>();controller.enabled=false;
        actor.position=craft.Door+Vector3.up*.07f;controller.enabled=true;Physics.SyncTransforms();
    }
    IEnumerator ObserveBoundaries(){
        foreach(int kind in new[]{1,2,3,0,CityAircraft.Helicopter}){
            yield return Until(()=>session.Link.Peer?.Plane?.Type==kind,"Peer aircraft "+kind,45);
            RoadProof(session.Link.Peer.Plane,"Peer spawn "+kind);
            File.WriteAllText(Path.Combine(folder,"road-"+kind),"ok");
        }
        foreach(int kind in new[]{CityAircraft.Helicopter,0}){
            float far=Mathf.Max(910,session.Map.WorldX+135);
            yield return Until(()=>session.Link.Peer?.Plane?.Type==kind&&session.Link.Peer.Plane.hull.position.x>far&&
                session.Link.Friend.mode==DriverMode.Flying&&session.Link.Peer.Avatar.parent==session.Link.Peer.Plane.hull,"Peer cockpit outside "+kind,75);
            File.WriteAllText(Path.Combine(folder,"outside-"+kind),"ok");
            yield return Until(()=>File.Exists(Path.Combine(folder,"inside-"+kind))&&session.Link.Together&&
                session.Link.Peer.Plane.hull.position.x<session.Map.WorldX,"Peer re-entry "+kind,75);
        }
    }
    void RoadProof(CityAircraft plane,string stage){
        Require(!GameObject.Find(CityFleet.AircraftNames[plane.Type]+" airstrip"),stage+" no platform");
        var at=plane.hull.position;
        Require(CityAircraft.RoadContact(session.Map,new Vector2(at.x,at.z),out var contact)&&Mathf.Abs(at.y-contact.point.y)<.15f,stage+" on mapped road surface");
        if(stage!="Landing"&&stage!="Helicopter landing")Require(CityAircraft.RoadSupports(session.Map,contact.point,Quaternion.Euler(0,plane.hull.eulerAngles.y,0),plane.Type),stage+" all gear on mapped road");
        Note(stage+" "+contact.collider.name+" wheel datum offset="+(at.y-contact.point.y).ToString("F3")+" m");
    }
    IEnumerator Observe(){
        CityAircraft other=null;
        yield return Until(()=>{other=session.Link.Peer?.Plane;return other!=null&&other.Type==Kind&&session.Link.Friend.mode==DriverMode.Flying;},"Remote aircraft and seated pilot",75);
        RoadProof(other,"Peer spawn");
        yield return Until(()=>!other.Grounded&&other.Throttle>.3f,"Remote lift and power",60);
        Note("Remote airborne "+other.hull.position+" power="+other.Throttle+" speed="+other.Speed);
        yield return Until(()=>other.Grounded&&other.Speed<1&&session.Link.Friend.mode==DriverMode.Walking,"Remote landing and pilot exit",90);
        yield return Until(()=>other.Throttle<.01f,"Remote parked power",4);File.WriteAllText(Path.Combine(folder,"peer-pass"),"ok");Note("PASS");
        yield return new WaitForSecondsRealtime(2);
    }
}
