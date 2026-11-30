using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

// Opt-in Windows player check using the normal on-foot input path.
public sealed class WeaponWheelCheck : MonoBehaviour
{
    string folder;
    int failures;
    string peerRole;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Launch(){
        string[] args=Environment.GetCommandLineArgs();
        int index=Array.IndexOf(args,"-weaponWheelCheck");
        string role=null;
        if(index<0){index=Array.IndexOf(args,"-weaponPairCheck");if(index<0||index+2>=args.Length)return;role=args[index+2];}
        if(index+1>=args.Length)return;
        var check=new GameObject("Weapon wheel check").AddComponent<WeaponWheelCheck>();
        check.peerRole=role;check.folder=args[index+1];Application.runInBackground=true;
    }
    static Vector2 Direction(FootDriver.Weapon w){float a=(int)w*2*Mathf.PI/StreetArsenal.Names.Length;return new Vector2(Mathf.Sin(a),Mathf.Cos(a));}
    void Check(bool ok,string message){
        if(!ok)failures++;
        Debug.Log("WEAPON CHECK "+(ok?"PASS ":"FAIL ")+message);
    }
    IEnumerator CheckPair(DistrictSession session){
        var link=session.Link;
        string port=Path.Combine(folder,"port");
        bool host=peerRole=="host";
        float deadline=Time.realtimeSinceStartup+75;
        if(host){
            link.Host(System.Net.IPAddress.Loopback,0);
            File.WriteAllText(port,link.BoundPort.ToString());
        }else{
            while(!File.Exists(port)&&Time.realtimeSinceStartup<deadline)yield return null;
            if(File.Exists(port))link.Join("127.0.0.1",int.Parse(File.ReadAllText(port)));
        }
        while(!link.Together&&Time.realtimeSinceStartup<deadline)yield return null;
        Check(link.Together,"loopback connected");
        if(!link.Together){Application.Quit(2);yield break;}
        if(File.Exists(Path.Combine(folder,"street-pair"))){
            yield return CheckStreetPair(session,host);
            File.WriteAllText(Path.Combine(folder,peerRole+".txt"),failures+" failures");
            yield return new WaitForSecondsRealtime(host?1f:.6f);
            Application.Quit(failures==0?0:2);yield break;
        }
        if(File.Exists(Path.Combine(folder,"duel"))){
            yield return CheckDuel(session,host);
            File.WriteAllText(Path.Combine(folder,peerRole+".txt"),failures+" failures");
            yield return new WaitForSecondsRealtime(.45f);
            Application.Quit(failures==0?0:2);yield break;
        }
        string ready=Path.Combine(folder,"ready");
        if(!host){
            var foot=session.Foot;
            foot.Interact();yield return new WaitForSeconds(1.6f);
            var pad=InputSystem.AddDevice<Gamepad>();
            var select=new GamepadState().WithButton(GamepadButton.LeftShoulder);
            select.rightStick=Direction(FootDriver.Weapon.Katana);InputSystem.QueueStateEvent(pad,select);
            yield return new WaitForSeconds(.25f);
            InputSystem.QueueStateEvent(pad,new GamepadState());yield return new WaitForSeconds(.65f);
            while(!File.Exists(ready)&&Time.realtimeSinceStartup<deadline)yield return null;
            var swing=new GamepadState{rightTrigger=1};
            InputSystem.QueueStateEvent(pad,swing);yield return new WaitForSeconds(.32f);
            InputSystem.QueueStateEvent(pad,new GamepadState());
            while(Time.realtimeSinceStartup<deadline && (!session.Crowd.people[0]||session.Crowd.people[0].Health==CityWalker.MaxHealth))yield return null;
            Check(session.Crowd.people[0]&&session.Crowd.people[0].Health==0&&session.Crowd.people[0].CutMask!=0,"guest receives authoritative slash damage");
            var cutDeadline=Time.realtimeSinceStartup+4;
            var remoteWalker=session.Crowd.people[0];
            while(Time.realtimeSinceStartup<cutDeadline && ((remoteWalker.CutMask&CityWalker.HeadCut)==0||remoteWalker.CutDistance(4)<.85f))yield return null;
            Check((remoteWalker.CutMask&CityWalker.HeadCut)!=0 && remoteWalker.CutDistance(4)>=.85f,"guest renders host's detached head away from the torso");
            var rifle=new GamepadState().WithButton(GamepadButton.LeftShoulder);
            rifle.rightStick=Direction(FootDriver.Weapon.Rifle);
            InputSystem.QueueStateEvent(pad,rifle);yield return new WaitForSeconds(.18f);
            InputSystem.QueueStateEvent(pad,new GamepadState());yield return new WaitForSeconds(.6f);
            Check(foot.Fire(Vector3.up),"guest fired imported rifle");
            yield return new WaitForSeconds(.4f);
            File.WriteAllText(Path.Combine(folder,"guest.done"),"done");
            while(!File.Exists(Path.Combine(folder,"fire.ready"))&&Time.realtimeSinceStartup<deadline)yield return null;
            session.Car.SetImmunity(false);
            var launcher=new GamepadState().WithButton(GamepadButton.LeftShoulder);
            launcher.rightStick=Direction(FootDriver.Weapon.Launcher);
            InputSystem.QueueStateEvent(pad,launcher);yield return new WaitForSeconds(.18f);
            InputSystem.QueueStateEvent(pad,new GamepadState());yield return new WaitForSeconds(.65f);
            StandByVehicle(foot,session.Car.transform);yield return new WaitForSeconds(.25f);
            Check(LaunchAt(foot,session.Car.transform),"guest launched at guest-owned car");
            float timeout=Time.realtimeSinceStartup+5;
            while(!session.Car.Wear.Burning&&Time.realtimeSinceStartup<timeout)yield return null;
            Check(session.Car.Wear.Burning&&session.Car.Condition==0,"owner received host ignition");
            yield return ReloadLauncher(foot);
            StandByVehicle(foot,link.Peer.transform);yield return new WaitForSeconds(.25f);
            Check(LaunchAt(foot,link.Peer.transform),"guest launched at host-owned car");
            timeout=Time.realtimeSinceStartup+5;
            while(!link.Peer.Wear.Burning&&Time.realtimeSinceStartup<timeout)yield return null;
            Check(link.Peer.Wear.Burning,"guest sees host wreck burning");
            var signal=Array.Find(session.Traffic.GetComponentsInChildren<FurnitureTile>(),t=>t.name=="Traffic light");
            if(signal){
                session.Car.Unstuck(signal.transform.position+Vector3.right*2,Quaternion.identity);
                yield return new WaitForSeconds(.25f);
                session.Furniture.Crash(signal.standalone,Vector3.forward*14);
                float signalTimeout=Time.realtimeSinceStartup+4;
                while(!session.Furniture.Broken(signal.standalone)&&Time.realtimeSinceStartup<signalTimeout)yield return null;
                Check(!signal.gameObject.activeSelf,"guest receives destroyed traffic light from host");
            }else Check(false,"guest traffic signal fixture");
            File.WriteAllText(Path.Combine(folder,"fire.done"),signal?signal.standalone.ToString():"-1");
            yield return new WaitForSeconds(.50f);
        }else{
            while(!link.Friend.katana&&Time.realtimeSinceStartup<deadline)yield return null;
            yield return new WaitForSeconds(.18f);
            bool visible=Array.Exists(link.Peer.FootCollider.GetComponentsInChildren<Transform>(),t=>t.name=="Katana");
            Check(link.Friend.katana&&visible,"host sees guest draw katana");
            var walker=session.Crowd.people[0];var nav=walker.GetComponent<NavMeshAgent>();
            var pos=link.Friend.position+Quaternion.Euler(0,link.Friend.yaw,0)*Vector3.forward*1.1f;
            nav.Warp(pos);nav.isStopped=true;walker.transform.position=pos;Physics.SyncTransforms();
            File.WriteAllText(ready,"go");
            while(walker.Health==CityWalker.MaxHealth&&Time.realtimeSinceStartup<deadline)yield return null;
            Check(walker.Health==0&&walker.CutMask!=0,"one guest swing damages host NPC once");
            if((walker.CutMask&CityWalker.HeadCut)==0)
                walker.SlashImpact(Vector3.forward,walker.HeadCenter,false,true);
            while(!File.Exists(Path.Combine(folder,"guest.done"))&&Time.realtimeSinceStartup<deadline)yield return null;
            bool sawRifle=Array.Exists(link.Peer.FootCollider.GetComponentsInChildren<Transform>(),t=>t.name=="Assault Rifle equipped");
            Check(sawRifle&&link.Friend.weapon==FootDriver.Weapon.Rifle&&link.Friend.shots>0,"host saw guest rifle model and shot");
            session.Car.SetImmunity(false);
            File.WriteAllText(Path.Combine(folder,"fire.ready"),"go");
            while(!File.Exists(Path.Combine(folder,"fire.done"))&&Time.realtimeSinceStartup<deadline)yield return null;
            string done=Path.Combine(folder,"fire.done");
            Check(File.Exists(done) && int.TryParse(File.ReadAllText(done),out int signalId) && session.Furniture.Broken(signalId),"host accepts guest vehicle impact on traffic light");
            Check(link.Peer.Wear.Burning,"host sees guest-owned burning wreck");
            Check(session.Car.Wear.Burning&&session.Car.Condition==0,"host car disabled by guest launcher");
        }
        File.WriteAllText(Path.Combine(folder,peerRole+".txt"),failures+" failures");
        Application.Quit(failures==0?0:2);
    }
    IEnumerator CheckDuel(DistrictSession s,bool host){
        var foot=s.Foot;var link=s.Link;
        var pad=InputSystem.AddDevice<Gamepad>();
        var center=new Vector3(s.Map.spawn[0],s.Map.ground.Height(s.Map.spawn[0],s.Map.spawn[1])+14,s.Map.spawn[1]);
        var stage=GameObject.CreatePrimitive(PrimitiveType.Cube);
        stage.transform.position=center-Vector3.up*.5f;stage.transform.localScale=new Vector3(30,1,30);
        s.Car.Unstuck(center+Vector3.right*(host?-8:8)+Vector3.up*.08f,Quaternion.identity);
        Physics.SyncTransforms();yield return new WaitForSeconds(.6f);
        float exitDeadline=Time.time+6;
        while(foot.Mode!=DriverMode.Walking&&Time.time<exitDeadline){
            if(foot.Mode==DriverMode.Driving)foot.Interact();
            yield return new WaitForSeconds(.15f);
        }
        Check(foot.Mode==DriverMode.Walking,"both duelists on foot");
        if(foot.Mode!=DriverMode.Walking)yield break;
        var controller=foot.GetComponentInChildren<CharacterController>(true);
        void Place(Vector3 at){
            controller.enabled=false;controller.transform.position=at+Vector3.up*.04f;controller.enabled=true;Physics.SyncTransforms();
        }
        IEnumerator WaitFor(Func<bool> predicate,string label){
            float end=Time.realtimeSinceStartup+9;
            while(!predicate()&&Time.realtimeSinceStartup<end)yield return null;
            Check(predicate(),label);
        }
        void Mark(string key)=>File.WriteAllText(Path.Combine(folder,key),"ok");
        bool Marked(string key)=>File.Exists(Path.Combine(folder,key));
        if(!host){
            Place(center);Mark("unarmed");
            yield return WaitFor(()=>Marked("jab-range"),"opponent in punching range");
            InputSystem.QueueStateEvent(pad,new GamepadState{rightTrigger=1});
            yield return new WaitForSeconds(.28f);InputSystem.QueueStateEvent(pad,new GamepadState());
            yield return WaitFor(()=>foot.PeerHealth==84,"unarmed hit confirmed by host");
            yield return SelectWeapon(pad,FootDriver.Weapon.Katana);
            Mark("katana");yield return WaitFor(()=>Marked("guard-ready"),"opponent ready to parry");
            InputSystem.QueueStateEvent(pad,new GamepadState{rightTrigger=1});
            yield return new WaitForSeconds(.28f);InputSystem.QueueStateEvent(pad,new GamepadState());
            yield return WaitFor(()=>foot.Notice=="Parried","guest receives parry cue");
            yield return new WaitForSeconds(.7f);
            yield return WaitFor(()=>Marked("in-range"),"host in reach");
            InputSystem.QueueStateEvent(pad,new GamepadState{rightTrigger=1});
            yield return new WaitForSeconds(.32f);InputSystem.QueueStateEvent(pad,new GamepadState());
            yield return WaitFor(()=>foot.PeerHealth==36,"guest swing changes host HP on both peers");
            yield return WaitFor(()=>foot.Health==0,"guest receives fatal rocket hit");
            Check(foot.HurtFlash>0,"guest injury flash");
            yield return WaitFor(()=>foot.PlayerRig.DriverFallen,"guest displays replicated ragdoll");
            yield return new WaitForSeconds(.55f);
            var hip=foot.PlayerRig.RenderPosition;
            Check(hip.y<center.y+.9f&&hip.y>center.y-.4f,"guest pelvis landed on platform");
            Mark("fallen");
            yield return WaitFor(()=>Marked("revive"),"host witnessed fall");
            foot.Revive();
            yield return WaitFor(()=>foot.Health==100&&foot.Shield>0&&!foot.PlayerRig.DriverFallen,"guest revives with protection and upright rig");
            Mark("done");
        }else{
            yield return WaitFor(()=>Marked("unarmed")&&link.Friend.mode==DriverMode.Walking,"guest unarmed");
            var jabDirection=Vector3.ProjectOnPlane(link.Friend.aim,Vector3.up).normalized;
            Place(center+jabDirection*1.18f);yield return new WaitForSeconds(.35f);Mark("jab-range");
            yield return WaitFor(()=>foot.Health==84,"guest jab deals 16 on host");
            yield return WaitFor(()=>Marked("katana")&&link.Friend.katana,"guest ready");
            var forward=Vector3.ProjectOnPlane(link.Friend.aim,Vector3.up).normalized;
            Place(center+forward*1.3f);controller.transform.rotation=Quaternion.LookRotation(-forward);
            yield return SelectWeapon(pad,FootDriver.Weapon.Katana);
            byte lastSwing=link.Friend.swings;
            Mark("guard-ready");yield return WaitFor(()=>link.Friend.swings!=lastSwing,"incoming swing windup");
            InputSystem.QueueStateEvent(pad,new GamepadState{leftTrigger=1});
            yield return new WaitForSeconds(.32f);InputSystem.QueueStateEvent(pad,new GamepadState());
            Check(foot.Notice=="Parried"&&foot.Health==84,"timed parry prevents melee damage");
            Mark("in-range");
            yield return WaitFor(()=>foot.Health==36,"katana deals 48 on host");
            Check(foot.HurtFlash>0,"host injury flash");
            Place(center+forward*11);
            yield return SelectWeapon(pad,FootDriver.Weapon.Launcher);
            Check(foot.Fire((link.Friend.position+Vector3.up-foot.Position-Vector3.up*1.44f).normalized),"host fires physical rocket");
            yield return WaitFor(()=>foot.PeerHealth==0&&link.Peer.DriverRig.PhysicalLimbs==11,"direct hit starts 11-body player ragdoll");
            yield return WaitFor(()=>Marked("fallen"),"guest sees ragdoll");
            Check(foot.Health==36,"shooter outside blast radius");
            Mark("revive");
            yield return WaitFor(()=>Marked("done")&&foot.PeerHealth==100,"host observes guest revive");
        }
    }
    IEnumerator CheckStreetPair(DistrictSession s,bool host){
        var f=s.Foot;var link=s.Link;var traffic=s.Traffic;
        string exits=Path.Combine(folder,"guest-exit"),site=Path.Combine(folder,"witness-site");
        string armed=Path.Combine(folder,"witness-ready"),done=Path.Combine(folder,"return-fire");
        if(!host){
            float exitBy=Time.time+8;
            while(f.Mode!=DriverMode.Walking&&Time.time<exitBy){
                if(f.Mode==DriverMode.Driving)f.Interact();yield return new WaitForSeconds(.15f);
            }
            if(f.Mode!=DriverMode.Walking){Check(false,"guest can walk");yield break;}
            var pad=InputSystem.AddDevice<Gamepad>();yield return SelectWeapon(pad,FootDriver.Weapon.Rifle);
            int slot=-1;
            for(int i=0;i<traffic.Count&&i<35&&slot<0;i++){
                if(!traffic.VehicleTransform(i)||traffic.Parked(i))continue;
                var car=traffic.VehicleTransform(i);
                StandByVehicle(f,car);yield return new WaitForSeconds(.2f);
                if(f.Charge==0){f.StartRecharge();yield return new WaitForSeconds(1.4f);}
                f.Fire((car.TransformPoint(new Vector3(0,.85f,0))-f.Position-Vector3.up*1.44f).normalized);
                float end=Time.time+2.4f;
                while(!traffic.Parked(i)&&Time.time<end)yield return null;
                if(traffic.Parked(i))slot=i;
            }
            Check(slot>=0,"guest shot makes a traffic driver abandon the car");
            File.WriteAllText(exits,slot.ToString());
            float timeout=Time.time+15;
            while(!File.Exists(site)&&Time.time<timeout)yield return null;
            if(!File.Exists(site)){Check(false,"host selected witness");yield break;}
            var at=JsonUtility.FromJson<Vector3>(File.ReadAllText(site));
            var cc=f.GetComponentInChildren<CharacterController>();cc.enabled=false;cc.transform.position=at;cc.enabled=true;Physics.SyncTransforms();
            yield return new WaitForSeconds(.5f);int hp=f.Health;File.WriteAllText(armed,"ready");
            timeout=Time.time+8;while(f.Health==hp&&Time.time<timeout)yield return null;
            Check(f.Health<hp&&f.HurtFlash>0,"guest receives NPC injury and feedback");
            File.WriteAllText(done,"done");
        }else{
            float timeout=Time.time+110;while(!File.Exists(exits)&&Time.time<timeout)yield return null;
            int id=File.Exists(exits)?int.Parse(File.ReadAllText(exits)):-1;
            Check(id>=0&&traffic.Parked(id)&&traffic.Ejections>0,"host confirms the same abandoned car");
            foreach(var walker in s.Crowd.people){
                if(!walker||!walker.CanReact||walker.Reactions>0)continue;
                var at=walker.transform.position+walker.transform.forward*3.5f;
                if(!Physics.Raycast(at+Vector3.up,Vector3.down,out var floor,2,1)||floor.normal.y<.85f||
                    Physics.Linecast(walker.transform.position+Vector3.up,floor.point+Vector3.up,1|(1<<11)))continue;
                File.WriteAllText(site,JsonUtility.ToJson(floor.point+Vector3.up*.04f));
                timeout=Time.time+7;while(!File.Exists(armed)&&Time.time<timeout)yield return null;
                ForceRareRoll(walker);
                walker.Notice(StreetEvent.Gunfire,link.Friend.position,walker.transform.position-link.Friend.position,link.Peer.Avatar);
                Check(walker.Response==CityWalker.Reaction.FightBack,"host chose armed reaction to guest");
                break;
            }
            timeout=Time.time+10;while(!File.Exists(done)&&Time.time<timeout)yield return null;
            Check(f.PeerHealth<100&&File.Exists(done),"host and guest agree on NPC return fire");
        }
    }
    static void ForceRareRoll(CityWalker witness){
        int seed=0;while(new System.Random(seed).NextDouble()>=.01)seed++;
        typeof(CityWalker).GetField("random",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)
            .SetValue(witness,new System.Random(seed));
    }
    IEnumerator StreetReactions(DistrictSession s){
        var foot=s.Foot;
        foot.Interact();yield return new WaitForSeconds(1.6f);
        var pad=InputSystem.AddDevice<Gamepad>();
        yield return SelectWeapon(pad,FootDriver.Weapon.Rifle);
        var controller=foot.GetComponentInChildren<CharacterController>();
        var traffic=s.Traffic;
        bool sped=false,swerved=false,bailed=false,ran=false;
        for(int id=0;id<traffic.Count && !(sped&&swerved&&bailed&&ran);id++){
            var car=traffic.VehicleTransform(id);
            if(!car||traffic.Parked(id))continue;
            StandByVehicle(foot,car);
            int exits=traffic.Ejections;
            if(foot.Charge==0){foot.StartRecharge();yield return new WaitForSeconds(1.4f);}
            if(!foot.Fire((car.TransformPoint(new Vector3(0,.85f,0))-foot.Position-Vector3.up*1.44f).normalized))continue;
            float end=Time.time+5;
            Vector3? exitStart=null;
            while(Time.time<end){
                yield return null;
                if(!traffic.Parked(id)){
                    var response=traffic.EscapeMotion(id);
                    swerved|=Mathf.Abs(response.x)>.18f;
                    sped|=response.y>1;
                }else if(traffic.Ejections>exits){
                    bailed=true;
                    var runner=GameObject.Find("Exiting traffic driver");
                    if(runner){
                        if(!exitStart.HasValue)exitStart=runner.transform.position;
                        ran|=Vector3.Distance(exitStart.Value,runner.transform.position)>3;
                    }
                }
                if(sped&&swerved&&bailed&&ran)break;
            }
        }
        Check(sped&&swerved,"shooting traffic produces faster driving and lateral movement");
        Check(bailed&&ran,"shot driver stops, exits and runs over three metres");
        CityWalker witness=null;
        foreach(var w in s.Crowd.people){
            if(!w||!w.CanNotice(StreetEvent.Gunfire)||w.Response!=CityWalker.Reaction.None)continue;
            var at=w.transform.position+w.transform.forward*4;
            if(!Physics.Raycast(at+Vector3.up*1.2f,Vector3.down,out var floor,2,1)||floor.normal.y<.8f)continue;
            if(Physics.Linecast(w.transform.position+Vector3.up,floor.point+Vector3.up,1|(1<<11)))continue;
            controller.enabled=false;controller.transform.position=floor.point+Vector3.up*.035f;controller.enabled=true;
            witness=w;break;
        }
        Check(witness,"available pedestrian with clear sight");
        if(witness){
            // Exercise the rare branch without depending on a lucky test run.
            ForceRareRoll(witness);
            int before=foot.Health;Physics.SyncTransforms();
            witness.Notice(StreetEvent.Gunfire,foot.Position,witness.transform.position-foot.Position,controller.transform);
            Check(witness.Response==CityWalker.Reaction.FightBack,"rare fear decision draws a sidearm");
            float end=Time.time+3;
            while(foot.Health==before&&Time.time<end)yield return null;
            Check(foot.Health<before&&foot.HurtFlash>0,"NPC shot injures solo player and triggers injury feedback");
        }
    }
    IEnumerator CheckFeel(DistrictSession s,Keyboard keys){
        var feel=s.Feel;int oldLevel=feel.Level;feel.SetLevel(2,false);
        int steps=feel.Count(CityFeel.Cue.Step);
        var initial=s.Foot.Position;
        InputSystem.QueueStateEvent(keys,new KeyboardState(Key.W,Key.LeftShift));
        float peak=0,until=Time.unscaledTime+1.25f;
        while(Time.unscaledTime<until){yield return null;peak=Mathf.Max(peak,feel.MotionAmount);}
        InputSystem.QueueStateEvent(keys,new KeyboardState());yield return new WaitForSeconds(.60f);
        Check(feel.Count(CityFeel.Cue.Step)>steps&&Vector3.Distance(initial,s.Foot.Position)>.65f&&peak>.0001f,"sprinting drove FEEL camera spring, peak "+peak.ToString("F4")+" m");
        s.Car.Pause(true);yield return null;yield return null;
        int nav=feel.Count(CityFeel.Cue.Navigate);
        InputSystem.QueueStateEvent(keys,new KeyboardState(Key.DownArrow));float ui=0;until=Time.unscaledTime+.24f;
        while(Time.unscaledTime<until){yield return null;ui=Mathf.Max(ui,feel.UiPulse);}
        InputSystem.QueueStateEvent(keys,new KeyboardState());
        Check(feel.Count(CityFeel.Cue.Navigate)>nav&&ui>.001f,"pause-menu selection animated with unscaled FEEL spring, peak "+ui.ToString("F3"));
        s.Car.Pause(false);
        int repairs=feel.Count(CityFeel.Cue.Repair);
        s.Car.Repair();yield return new WaitForSeconds(.05f);
        Check(feel.Count(CityFeel.Cue.Repair)>repairs,"vehicle repair plays FEEL feedback");
        feel.SetLevel(0,false);repairs=feel.Count(CityFeel.Cue.Repair);s.Car.Repair();
        Check(feel.Count(CityFeel.Cue.Repair)==repairs&&feel.UiPulse==0,"Off suppresses feedback while repair still works");
        feel.SetLevel(oldLevel,false);yield return new WaitForSeconds(.50f);
    }
    void StandByVehicle(FootDriver foot,Transform vehicle){
        var controller=foot.GetComponentInChildren<CharacterController>();
        // Keep the observer outside the game blast effect during consecutive fixture shots.
        var target=vehicle.TransformPoint(new Vector3(0,.6f,.15f));
        for(int i=0;i<24;i++){
            var candidate=vehicle.position+Quaternion.Euler(0,i*15,0)*vehicle.right*12;
            if(!Physics.Raycast(candidate+Vector3.up*4,Vector3.down,out var floor,9,1,QueryTriggerInteraction.Ignore))continue;
            var pos=floor.point+Vector3.up*.04f;
            if(Physics.CheckCapsule(pos+Vector3.up*.35f,pos+Vector3.up*1.5f,.30f,1|(1<<11),QueryTriggerInteraction.Ignore))continue;
            if(Physics.Linecast(pos+Vector3.up*1.44f,target,out var hit,1|(1<<2)|(1<<11),QueryTriggerInteraction.Ignore)&&
                !hit.transform.IsChildOf(vehicle))continue;
            controller.enabled=false;controller.transform.position=pos;controller.enabled=true;Physics.SyncTransforms();return;
        }
    }
    bool LaunchAt(FootDriver foot,Transform vehicle){
        Vector3 target=vehicle.TransformPoint(new Vector3(0,.60f,.15f));
        return foot.Fire((target-foot.Position-Vector3.up*1.44f).normalized);
    }
    IEnumerator ReloadLauncher(FootDriver foot){
        if(foot.Charge==0)foot.StartRecharge();
        yield return new WaitForSeconds(FootDriver.RechargeDuration+.20f);
    }
    IEnumerator CheckCarFire(DistrictSession s){
        var car=s.Car;var foot=s.Foot;
        var wasImmune=car.Immune;
        StandByVehicle(foot,car.transform);car.SetImmunity(true);
        Check(LaunchAt(foot,car.transform),"rocket fired at protected vehicle");yield return new WaitForSeconds(.50f);
        Check(!car.Wear.Burning&&car.Condition==100,"vehicle immunity respected");
        yield return ReloadLauncher(foot);
        car.SetImmunity(false);
        var wall=GameObject.CreatePrimitive(PrimitiveType.Cube);
        wall.transform.SetPositionAndRotation((foot.Position+car.transform.position)*.5f+Vector3.up,car.transform.rotation);
        wall.transform.localScale=new Vector3(.25f,2.7f,3.5f);Physics.SyncTransforms();
        Check(LaunchAt(foot,car.transform),"rocket fired at cover");yield return new WaitForSeconds(.40f);
        Check(!car.Wear.Burning,"solid cover shields vehicle from rocket splash");Destroy(wall);
        yield return ReloadLauncher(foot);StandByVehicle(foot,car.transform);
        Check(LaunchAt(foot,car.transform),"direct rocket fired");
        yield return new WaitForSeconds(.65f);
        Check(car.Wear.Burning&&car.Condition==0&&car.Wear.FlatMask==15,"rocket wrecked player car");
        var vfx=car.GetComponent<VehicleFire>();
        var flame=car.transform.Find("Engine flames");
        Check(vfx&&vfx.enabled&&flame&&flame.GetComponent<ParticleSystem>().isPlaying,"sustained engine flames");
        Check(s.Feel.Count(CityFeel.Cue.Blast)>0||s.Feel.Level==0,"nearby rocket blast plays FEEL world feedback");
        var explosion=GameObject.Find("Launcher explosion");
        Check(explosion,"imported explosion played");
        if(explosion){
            var embedded=explosion.GetComponentInChildren<AudioSource>(true);
            Check(!embedded || (!embedded.playOnAwake && !embedded.isPlaying),"explosion prefab adds no second report");
            int blastVoices=0;
            foreach(var voice in FindObjectsByType<AudioSource>(FindObjectsSortMode.None))
                if(voice.clip==StreetArsenal.Current.burst && voice.volume<=.19f && voice.spatialBlend==1)blastVoices++;
            Check(blastVoices==1,"one spatial blast voice at the balanced gain");
        }
        yield return new WaitForSeconds(.75f);
        DriveSmoke.Capture(s.lens,car.transform.TransformPoint(new Vector3(4.2f,2.3f,4.5f)),car.transform.position+Vector3.up*.85f,Path.Combine(folder,"vehicle-fire.jpg"));
        car.Repair();
        Check(!car.Wear.Burning&&car.Condition==100&&flame&&!flame.GetComponent<ParticleSystem>().isPlaying,"repair extinguishes fire and restores the car");
        car.SetImmunity(wasImmune);
        yield return ReloadLauncher(foot);
        Transform traffic=null;
        for(int i=0;i<s.Traffic.Count;i++){var t=s.Traffic.VehicleTransform(i);if(t&&!s.Traffic.Parked(i)){traffic=t;break;}}
        Check(traffic,"traffic target exists");
        if(traffic){
            StandByVehicle(foot,traffic);
            Check(LaunchAt(foot,traffic),"rocket fired at traffic");
            yield return new WaitForSeconds(.6f);
            var wear=traffic.GetComponent<VehicleWear>();var at=traffic.position;
            Check(s.Traffic.Parked(wear.Slot)&&s.Traffic.transform.Find("Exiting traffic driver"),"original NPC exited the rocket-disabled traffic car");
            DriveSmoke.Capture(s.lens,traffic.TransformPoint(new Vector3(-5,2.7f,5)),at+Vector3.up*.9f,Path.Combine(folder,"driver-evacuating.jpg"));
            yield return new WaitForSeconds(.6f);
            Check(wear.Burning&&wear.Condition==0&&(traffic.position-at).magnitude<.12f,"burning traffic wreck stopped on its route");
        }
    }
    internal static IEnumerator SelectWeapon(Gamepad pad,FootDriver.Weapon weapon){
        var choose=new GamepadState().WithButton(GamepadButton.LeftShoulder);
        choose.rightStick=Direction(weapon);InputSystem.QueueStateEvent(pad,choose);
        yield return new WaitForSeconds(.16f);
        InputSystem.QueueStateEvent(pad,new GamepadState());
        yield return new WaitForSeconds(.65f);
    }
    IEnumerator CheckCrowdWeapons(DistrictSession s,Gamepad pad,CharacterController driver){
        yield return SelectWeapon(pad,FootDriver.Weapon.Katana);
        var blade=Array.Find(driver.GetComponentsInChildren<Transform>(),t=>t.name=="Blade sweep");
        var paths=new Vector3[4];
        for(int cut=0;cut<4;cut++){
            InputSystem.QueueStateEvent(pad,new GamepadState{rightTrigger=1});
            Vector3 start=blade.position;
            float reach=0,time=Time.time;
            bool captured=false;
            while(Time.time-time<.56f){
                yield return null;
                var offset=blade.position-start;
                if(offset.magnitude>reach){reach=offset.magnitude;paths[cut]=offset;}
                if(!captured && Time.time-time>=.20f){
                    captured=true;
                    var pivot=driver.transform.position+Vector3.up*1.1f;
                    DriveSmoke.Capture(s.lens,pivot+driver.transform.right*2.8f+driver.transform.forward*2,pivot,Path.Combine(folder,"cut-"+cut+".jpg"));
                }
            }
            Check(reach>.48f,"cut "+(cut+1)+" blade tip swept "+reach.ToString("F2")+" m");
            InputSystem.QueueStateEvent(pad,new GamepadState());yield return new WaitForSeconds(.10f);
        }
        int distinct=0;
        for(int i=0;i<paths.Length;i++)for(int j=0;j<i;j++)if((paths[i]-paths[j]).magnitude>.35f)distinct++;
        Check(distinct>=3,"consecutive attacks took different blade paths ("+distinct+" distinct pairs)");

        // Stage an open floor with known distances and one solid wall.
        yield return SelectWeapon(pad,FootDriver.Weapon.Launcher);
        yield return ReloadLauncher(s.Foot);
        var center=driver.transform.position+Vector3.up*110;
        var floor=GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.transform.position=center-Vector3.up*.5f;floor.transform.localScale=new Vector3(32,1,32);
        var wall=GameObject.CreatePrimitive(PrimitiveType.Cube);
        wall.transform.position=center+new Vector3(-3,1.5f,0);wall.transform.localScale=new Vector3(.35f,3,2);
        driver.enabled=false;driver.transform.position=center+new Vector3(0,.04f,-8);driver.enabled=true;
        var positions=new[]{new Vector3(1,0,0),new Vector3(2,0,1),new Vector3(-1,0,2),
            new Vector3(4,0,1),new Vector3(1,0,6),new Vector3(8.5f,0,0),new Vector3(-5,0,0),new Vector3(11,0,0)};
        var group=Array.FindAll(s.Crowd.people,p=>p && p.isActiveAndEnabled && p.Health==CityWalker.MaxHealth);
        for(int i=0;i<positions.Length;i++){
            group[i].GetComponent<NavMeshAgent>().enabled=false;
            group[i].transform.position=center+positions[i];
            group[i].RefreshVisibility(driver.transform.position);
        }
        group[1].FirearmImpact(Vector3.forward,10);
        Physics.SyncTransforms();
        var direction=(center-driver.transform.position-Vector3.up*1.44f).normalized;
        Check(s.Foot.Fire(direction),"fired live rocket into group");
        yield return new WaitForSeconds(.75f);
        for(int i=0;i<6;i++)
            Check(group[i].Health==0 && group[i].CutMask==15,"blast eliminated and separated crowd NPC "+i);
        Check(group[0].CutDistance(0)>1,"blast physically scattered detached limbs");
        Check(group[6].Health==CityWalker.MaxHealth && group[7].Health==CityWalker.MaxHealth,"wall and radius protected control NPCs");
        Destroy(wall);
        yield return CheckPrecisionHits(s,pad,driver,floor,group);
        Destroy(floor);
    }
    IEnumerator CheckPrecisionHits(DistrictSession s,Gamepad pad,CharacterController driver,GameObject floor,CityWalker[] group){
        yield return SelectWeapon(pad,FootDriver.Weapon.Pistol);
        var origin=driver.transform.position+Vector3.up*260;
        floor.transform.position=origin+new Vector3(0,-.5f,60);
        floor.transform.localScale=new Vector3(30,1,160);
        driver.enabled=false;driver.transform.position=origin+Vector3.up*.02f;driver.enabled=true;
        void Place(CityWalker p,Vector3 at){
            p.GetComponent<NavMeshAgent>().enabled=false;
            p.transform.position=at;p.RefreshVisibility(driver.transform.position);
        }
        var target=group[6];var behind=group[7];var body=group[8];
        Place(target,origin+Vector3.forward*112);
        Place(behind,origin+Vector3.forward*119);
        Place(body,origin+Vector3.forward*100+Vector3.right*5);
        var cover=GameObject.CreatePrimitive(PrimitiveType.Cube);
        cover.transform.position=origin+Vector3.forward*80+Vector3.up;
        cover.transform.localScale=new Vector3(1,3,.25f);
        yield return new WaitForSeconds(.12f);Physics.SyncTransforms();
        bool Shoot(Vector3 at)=>s.Foot.Fire((at-s.Foot.Position-Vector3.up*1.44f).normalized);
        Check(Shoot(target.HeadCenter),"fired at distant cover");
        Check(target.Health==CityWalker.MaxHealth && Vector3.Distance(s.Foot.Position,s.Foot.Snapshot().shotEnd)<82,"first solid surface stops bullet beyond 44 m");
        Destroy(cover);yield return new WaitForSeconds(.45f);
        Check(Shoot(target.HeadCenter) && target.Health==0 && behind.Health==CityWalker.MaxHealth,"112 m pistol headshot is fatal and stops at first pedestrian");
        yield return new WaitForSeconds(.45f);
        Check(Shoot(body.MeleeTarget) && body.Health==CityWalker.MaxHealth-StreetArsenal.Power(FootDriver.Weapon.Pistol),"100 m body shot deals ordinary damage to an 85 HP pedestrian");
        yield return new WaitForSeconds(.45f);
        Check(Shoot(body.HeadCenter) && body.Health==0,"ragdoll headshot is fatal");

        yield return SelectWeapon(pad,FootDriver.Weapon.Shotgun);
        var pellet=group[10];
        var pelletDir=new Vector3(.105f,0,1).normalized;
        Place(pellet,s.Foot.Position+pelletDir*83);
        yield return null;Physics.SyncTransforms();
        var muzzle=s.Foot.Position+Vector3.up*1.44f;
        var spreadAim=(pellet.HeadCenter-muzzle).normalized;
        spreadAim=Quaternion.AngleAxis(-Mathf.Atan(.105f)*Mathf.Rad2Deg,Vector3.up)*spreadAim;
        Check(s.Foot.Fire(spreadAim) && pellet.Health==0,"off-center shotgun pellet scores a distant headshot");

        yield return SelectWeapon(pad,FootDriver.Weapon.Katana);
        var aim=s.lens.ViewportPointToRay(new Vector3(.5f,.5f,0));
        var forward=Vector3.ProjectOnPlane(s.Foot.Aim,Vector3.up).normalized;
        var near=group[9];
        // Stand the target in melee range with the crosshair on its actual head.
        Place(near,driver.transform.position+forward*1.2f);
        yield return null;
        float depth=Vector3.Dot(near.HeadCenter-aim.origin,aim.direction);
        Place(near,near.transform.position+aim.GetPoint(depth)-near.HeadCenter);
        yield return null;Physics.SyncTransforms();
        InputSystem.QueueStateEvent(pad,new GamepadState{rightTrigger=1});
        yield return new WaitForSeconds(.35f);
        Check(near.Health==0 && near.CutMask==CityWalker.HeadCut,"aimed katana swing severs only the head");
        yield return new WaitForSeconds(.35f);
        Check(near.CutDistance(4)>.85f,"severed head travels independently of torso");
        var midpoint=Vector3.Lerp(near.HeadCenter,near.MeleeTarget,.5f);
        DriveSmoke.Capture(s.lens,midpoint+driver.transform.right*4+Vector3.up*.6f,midpoint,Path.Combine(folder,"head-cut.jpg"));
        InputSystem.QueueStateEvent(pad,new GamepadState());
    }
    void CaptureWheel(DistrictSession s){
        var canvas=Array.Find(FindObjectsByType<Canvas>(FindObjectsSortMode.None),c=>c.name=="Weapon wheel");
        if(!canvas)return;
        var overlay=new GameObject("Wheel preview camera").AddComponent<Camera>();
        var render=RenderTexture.GetTemporary(1440,810,24);
        var original=s.lens.targetTexture;var active=RenderTexture.active;Texture2D image=null;
        try{
            s.lens.targetTexture=render;s.lens.Render();s.lens.targetTexture=original;
            overlay.CopyFrom(s.lens);overlay.transform.SetPositionAndRotation(s.lens.transform.position,s.lens.transform.rotation);
            overlay.clearFlags=CameraClearFlags.Depth;overlay.cullingMask=1<<5;overlay.targetTexture=render;
            canvas.renderMode=RenderMode.ScreenSpaceCamera;canvas.worldCamera=overlay;canvas.planeDistance=.3f;
            Canvas.ForceUpdateCanvases();overlay.Render();RenderTexture.active=render;
            image=new Texture2D(render.width,render.height,TextureFormat.RGB24,false);
            image.ReadPixels(new Rect(0,0,render.width,render.height),0,0);image.Apply();
            File.WriteAllBytes(Path.Combine(folder,"wheel.jpg"),image.EncodeToJPG(94));
        }finally{
            canvas.renderMode=RenderMode.ScreenSpaceOverlay;canvas.worldCamera=null;
            overlay.targetTexture=null;s.lens.targetTexture=original;RenderTexture.active=active;
            RenderTexture.ReleaseTemporary(render);Destroy(overlay.gameObject);if(image)Destroy(image);
        }
    }
    IEnumerator Start(){
        yield return DriveSmoke.LoadForCheck();
        var s=FindAnyObjectByType<DistrictSession>();var foot=s.Foot;
        Directory.CreateDirectory(folder);
        if(peerRole!=null){yield return CheckPair(s);yield break;}
        if(File.Exists(Path.Combine(folder,"wreck-only"))){
            foot.Interact();yield return new WaitForSeconds(1.6f);
            var controls=InputSystem.AddDevice<Gamepad>();
            yield return SelectWeapon(controls,FootDriver.Weapon.Launcher);
            yield return CheckCarFire(s);
            File.WriteAllText(Path.Combine(folder,"solo.txt"),failures+" failures");
            Application.Quit(failures==0?0:2);yield break;
        }
        if(File.Exists(Path.Combine(folder,"queue-only"))){
            Time.timeScale=3;
            foot.Interact();yield return new WaitForSeconds(1.6f);
            yield return s.Traffic.CheckStoppedQueue(foot,Check);
            File.WriteAllText(Path.Combine(folder,"solo.txt"),failures+" failures");
            Application.Quit(failures==0?0:2);yield break;
        }
        if(File.Exists(Path.Combine(folder,"street-reactions"))){
            yield return StreetReactions(s);
            File.WriteAllText(Path.Combine(folder,"solo.txt"),failures+" failures");
            Application.Quit(failures==0?0:2);yield break;
        }
        yield return new WaitForSeconds(.7f);
        var brakeKeys=InputSystem.AddDevice<Keyboard>();
        var at=s.Car.Body.position;var facing=s.Car.Body.rotation;
        int brakes=s.Feel.Count(CityFeel.Cue.Brake);
        s.Car.Body.linearVelocity=s.Car.transform.forward*9;
        InputSystem.QueueStateEvent(brakeKeys,new KeyboardState(Key.S));
        yield return new WaitForSeconds(.24f);
        Check(s.Feel.Level==0||s.Feel.Count(CityFeel.Cue.Brake)==brakes+1,"hard braking triggered one FEEL cue while held");
        InputSystem.QueueStateEvent(brakeKeys,new KeyboardState());
        s.Car.Unstuck(at,facing);yield return new WaitForSeconds(.26f);
        foot.Interact();yield return new WaitForSeconds(1.5f);
        Check(foot.Mode==DriverMode.Walking,"on foot");
        Check(s.Feel.Count(CityFeel.Cue.Door)>0||s.Feel.Level==0,"FEEL vehicle exit cue");
        var pad=InputSystem.AddDevice<Gamepad>();var keys=InputSystem.AddDevice<Keyboard>();
        var mouse=InputSystem.AddDevice<Mouse>();
        yield return CheckFeel(s,keys);
        var bladeInput=new GamepadState().WithButton(GamepadButton.LeftShoulder);
        bladeInput.rightStick=Direction(FootDriver.Weapon.Katana);
        InputSystem.QueueStateEvent(pad,bladeInput);
        yield return new WaitForSeconds(.18f);
        Check(foot.WheelOpen&&foot.Highlighted==FootDriver.Weapon.Katana,"controller wheel points at katana");
        Canvas.ForceUpdateCanvases();
        Check(Array.Exists(FindObjectsByType<UnityEngine.UI.Text>(FindObjectsSortMode.None),label=>label.text=="Katana"&&label.isActiveAndEnabled),"rendered wheel labels");
        CaptureWheel(s);
        yield return new WaitForSeconds(.15f);
        InputSystem.QueueStateEvent(pad,new GamepadState());
        yield return new WaitForSeconds(.35f);
        Check(!foot.WheelOpen&&foot.Equipped==FootDriver.Weapon.Katana&&!foot.WeaponReady,"release draws only the katana");
        var controller=foot.GetComponentInChildren<CharacterController>();
        var obstacle=controller.GetComponent<NavMeshObstacle>();
        Check(obstacle.enabled&&!obstacle.carving,"walking player participates in pedestrian avoidance");
        var forward=Vector3.ProjectOnPlane(foot.Aim,Vector3.up).normalized;
        var side=Vector3.Cross(Vector3.up,forward);
        Vector3 center=default;bool found=false;
        foreach(var point in s.Crowd.District.destinations){
            if((point-s.Car.transform.position).sqrMagnitude<60)continue;
            if(NavMesh.Raycast(point,point+forward*2.1f,out _,1)||NavMesh.Raycast(point,point-forward*2.1f,out _,1))continue;
            if(Physics.CheckCapsule(point-forward*1.65f+Vector3.up*.95f,point+forward*1.65f+Vector3.up*.95f,.44f,1|(1<<11),QueryTriggerInteraction.Ignore))continue;
            center=point;found=true;break;
        }
        Check(found,"clear sidewalk fixture");
        if(!found){Application.Quit(2);yield break;}
        controller.enabled=false;controller.transform.position=center+Vector3.up*.035f;controller.enabled=true;
        CityWalker front=s.Crowd.people[0],behind=s.Crowd.people[1];
        void Place(CityWalker walker,Vector3 position){
            var agent=walker.GetComponent<NavMeshAgent>();
            agent.Warp(position);agent.ResetPath();agent.isStopped=true;
            walker.transform.position=position;
        }
        Place(front,center+forward*1.15f);Place(behind,center-forward*1.3f);
        var witness=s.Crowd.people[3];
        Place(witness,center-forward*2.05f);witness.transform.rotation=Quaternion.LookRotation(forward);
        int reactions=witness.Reactions;
        Physics.SyncTransforms();
        var blade=Array.Find(controller.GetComponentsInChildren<Transform>(),t=>t.name=="Katana");
        Check(blade&&blade.GetComponent<MeshFilter>().sharedMesh.vertexCount>100,"visible curved blade attached to driver");
        DriveSmoke.Capture(s.lens,center+side*3.6f+forward*.9f+Vector3.up*1.8f,center+Vector3.up*.97f,Path.Combine(folder,"drawn.jpg"));
        var wall=GameObject.CreatePrimitive(PrimitiveType.Cube);
        wall.transform.SetPositionAndRotation(center+forward*.72f+Vector3.up,Quaternion.LookRotation(forward));
        wall.transform.localScale=new Vector3(2,2,.12f);Physics.SyncTransforms();
        InputSystem.QueueStateEvent(mouse,new MouseState().WithButton(MouseButton.Left));
        yield return new WaitForSeconds(.26f);
        Check(witness.Reactions>reactions,"nearby witness reacted to a visible swing");
        Check(front.Health==CityWalker.MaxHealth&&behind.Health==CityWalker.MaxHealth,"wall blocks swing and rear pedestrian is safe");
        InputSystem.QueueStateEvent(mouse,new MouseState());Destroy(wall);
        yield return new WaitForSeconds(.42f);
        InputSystem.QueueStateEvent(mouse,new MouseState().WithButton(MouseButton.Left));
        yield return new WaitForSeconds(.23f);
        byte firstMask=front.CutMask;
        int firstBit=firstMask==CityWalker.HeadCut?4:firstMask==2?1:firstMask==4?2:firstMask==8?3:0;
        Check(front.Health==0&&firstMask==(1<<firstBit)&&front.Down&&behind.Health==CityWalker.MaxHealth,"visible forward target hit once, rear target unharmed");
        var snapshot=foot.Snapshot();
        using(var stream=new MemoryStream()){
            using(var writer=new BinaryWriter(stream,System.Text.Encoding.UTF8,true))snapshot.Write(writer);
            stream.Position=0;var copy=DriverPresence.Read(new BinaryReader(stream));
            Check(copy.katana&&copy.swings==snapshot.swings&&copy.swings==2&&stream.Length==DriverPresence.Size,"peer snapshot carries equipment and swing counter");
        }
        yield return new WaitForSeconds(.45f);
        Check(front.CutMask==firstMask,"holding attack does not repeat");
        Check(front.CutDistance(firstBit)>.85f,"detached limb travelled away from torso, distance "+front.CutDistance(firstBit).ToString("F2"));
        var skins=front.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        Check(Array.Exists(skins,skin=>skin.sharedMesh&&skin.sharedMesh.name.EndsWith(" sections")),"rendered outfit uses separate limb geometry");
        DriveSmoke.Capture(s.lens,front.MeleeTarget+side*3.8f+Vector3.up*2.8f,front.MeleeTarget+Vector3.up*.15f,Path.Combine(folder,"severed.jpg"));
        InputSystem.QueueStateEvent(mouse,new MouseState());yield return new WaitForSeconds(.12f);
        var follow=front.MeleeTarget-forward*.88f;
        if(Physics.Raycast(follow+Vector3.up*2,Vector3.down,out var ground,5,1,QueryTriggerInteraction.Ignore)){
            controller.enabled=false;controller.transform.position=ground.point+Vector3.up*.04f;controller.enabled=true;
        }
        InputSystem.QueueStateEvent(mouse,new MouseState().WithButton(MouseButton.Left));yield return new WaitForSeconds(.28f);
        Check(front.CutMask!=firstMask&&(front.CutMask&firstMask)!=0,"a follow-up slash detaches a second limb");
        InputSystem.QueueStateEvent(mouse,new MouseState());InputSystem.QueueStateEvent(keys,new KeyboardState(Key.Tab));
        yield return new WaitForSeconds(.1f);
        InputSystem.QueueStateEvent(mouse,new MouseState { delta=Direction(FootDriver.Weapon.Sidearm)*120 });
        yield return new WaitForSeconds(.11f);
        Check(foot.WheelOpen&&foot.Highlighted==FootDriver.Weapon.Sidearm,"mouse selects sidearm");
        InputSystem.QueueStateEvent(keys,new KeyboardState());
        yield return new WaitForSeconds(.4f);
        Check(foot.WeaponReady&&!blade.gameObject.activeInHierarchy,"switch restores pistol and hides blade");
        for(int index=0;index<StreetArsenal.AssetNames.Length;index++){
            var weapon=(FootDriver.Weapon)(index+(int)FootDriver.Weapon.Pistol);
            var choice=new GamepadState().WithButton(GamepadButton.LeftShoulder);
            choice.rightStick=Direction(weapon);
            InputSystem.QueueStateEvent(pad,choice);yield return new WaitForSeconds(.13f);
            InputSystem.QueueStateEvent(pad,new GamepadState());yield return new WaitForSeconds(.38f);
            var view=Array.Find(controller.GetComponentsInChildren<Transform>(),t=>t.name==StreetArsenal.AssetNames[index]+" equipped");
            Check(view&&foot.Equipped==weapon&&foot.WeaponReady,"wheel equipped "+weapon);
            int shots=foot.Shots,ammo=foot.Charge;
            yield return new WaitForSeconds(.72f);
            InputSystem.QueueStateEvent(pad,new GamepadState{rightTrigger=1});yield return new WaitForSeconds(.08f);
            InputSystem.QueueStateEvent(pad,new GamepadState());yield return new WaitForSeconds(.10f);
            Check(foot.Shots>shots&&foot.Charge<ammo,weapon+" fired its own magazine");
            Check(foot.StartRecharge(),weapon+" started reload");
            yield return new WaitForSeconds(FootDriver.RechargeDuration+.06f);
            Check(foot.Charge==foot.Capacity,weapon+" reload complete");
            DriveSmoke.Capture(s.lens,controller.transform.position+controller.transform.right*2+controller.transform.forward*.50f+Vector3.up*1.3f,controller.transform.position+Vector3.up*1.1f,Path.Combine(folder,weapon+".jpg"));
        }
        yield return CheckCarFire(s);
        InputSystem.QueueStateEvent(keys,new KeyboardState(Key.H));
        yield return new WaitForSeconds(.4f);
        Check(foot.Equipped==FootDriver.Weapon.Unarmed,"quick holster");
        controller.enabled=false;controller.transform.position=center+Vector3.up*.035f;controller.enabled=true;
        if(behind.AgentEnabled)Place(behind,center-forward*1.9f+side*3f);
        // Repeat a straight walk while the player stands in its path.
        var passer=Array.Find(s.Crowd.people,p=>p && p!=behind && p.isActiveAndEnabled && p.AgentEnabled &&
            p.State==CityWalker.Motion.Walking && p.Response==CityWalker.Reaction.None);
        Place(passer,center-forward*2f);
        var nav=passer.GetComponent<NavMeshAgent>();
        nav.isStopped=false;
        nav.SetDestination(center+forward*2f);
        float closest=5f,progress=-2f;
        float deadline=Time.time+8;
        while(Time.time<deadline && progress<1.1f){
            yield return null;
            Vector3 separation=Vector3.ProjectOnPlane(passer.transform.position-controller.transform.position,Vector3.up);
            progress=Vector3.Dot(separation,forward);
            closest=Mathf.Min(closest,separation.magnitude);
        }
        Check(closest>.47f && closest<1.6f,"approaching pedestrian kept space, clearance "+closest.ToString("F2")+" m");
        if(progress<1){
            controller.enabled=false;controller.transform.position=center+side*3f+Vector3.up*.035f;controller.enabled=true;
            deadline=Time.time+7;
            while(Time.time<deadline && progress<1.1f){
                yield return null;
                progress=Vector3.Dot(passer.transform.position-center,forward);
            }
        }
        Check(progress>1,"pedestrian continued along original route");
        yield return CheckCrowdWeapons(s,pad,controller);
        File.WriteAllText(Path.Combine(folder,"result.txt"),failures+" failures");
        Application.Quit(failures==0?0:2);
    }
}

// Exercise avoidance against an occupied car waiting for its passenger on a real route.
public sealed partial class StreetTraffic
{
    internal IEnumerator CheckStoppedQueue(FootDriver foot,Action<bool,string> check,bool parkedFixture=false){
        int id=-1,leadID=-1;
        for(int i=0;i<Count;i++){
            if(!cars[i].body.gameObject.activeSelf||Parked(i))continue;
            if(id<0)id=i;else{leadID=i;break;}
        }
        check(leadID>=0,"Two ordinary traffic cars");if(leadID<0)yield break;
        populatePending=false;requestedSlots=Count;
        for(int i=0;i<Count;i++)cars[i].body.gameObject.SetActive(false);
        session.Crowd.SetDensity(0,false);
        var car=cars[id];var lead=cars[leadID];bool found=false;
        for(int circuit=0;circuit<routes.Length&&!found;circuit++){
            var route=routes[circuit];
            for(float at=4;at<route.Length-32;at+=5){
                car.route=lead.route=circuit;car.distance=at;lead.distance=at+12;
                if(CrossesControl(car,at-3,38)||(route.At(at+30)-route.At(at)).magnitude<29.6f)continue;
                Enable(car,true);Enable(lead,true);Physics.SyncTransforms();
                if(!FindTravelLane(car)||car.roadHalfWidth<4.9f)continue;
                car.bypassStart=at;car.forwardPass=true;car.bypassLength=27;
                foreach(float side in BypassSides){
                    bool clear=true;
                    for(float t=0;t<=27;t+=.5f)if(!BypassClear(car,t,side)){clear=false;break;}
                    if(clear){found=true;break;}
                }
                if(found)break;
            }
        }
        check(found,"Mapped street with clear same-direction passing room");if(!found)yield break;
        car.speed=car.target=lead.speed=lead.target=0;
        // Both vehicles are occupied and at rest. The follower may brake but must never
        // treat the lead car in a normal traffic queue as a passing target.
        Desired(id);check(car.blocker==null&&!IsBypassObstacle(lead.hull),"Ordinary queued lead is ineligible");
        var pos=lead.body.position;var yaw=lead.body.rotation.eulerAngles.y;
        if(parkedFixture){
            // Reuse this real street to measure a plane across the available travel lane.
            // Place the test obstruction at its centerline and run the normal sensor and planner.
            lead.body.gameObject.SetActive(false);
            var center=car.roadStart+car.roadAxis*Vector2.Dot(new Vector2(pos.x,pos.z)-car.roadStart,car.roadAxis);
            check(CityAircraft.RoadContact(session.Map,center,out var ground),"Aircraft blockage on existing road bed");
            var plane=new CityAircraft(session.transform,session.Map,2,ground.point,yaw);
            Physics.SyncTransforms();
            var envelope=Array.Find(plane.hull.GetComponentsInChildren<BoxCollider>(),CityAircraft.TrafficEnvelope);
            check(envelope!=null&&envelope.size.x*plane.hull.lossyScale.x>7,"Ultralight wing envelope spans the lane");
            var brake=Desired(id);
            check(brake<car.freeSpeed&&car.blocker,"Driver detected grounded plane at a standstill");
            car.blockedSince=Time.time-3;car.nextBypass=0;TryBypass(car);
            check(car.bypassSide==0,"Driver waits when wings leave insufficient passing room");
            plane.hull.gameObject.SetActive(false);plane.Dispose();
            car.blocker=null;car.blockedSince=-1;car.nextBypass=0;
        }
        if(!parkedFixture){
            var controller=foot.Avatar.GetComponent<CharacterController>();controller.enabled=false;
            controller.transform.position=lead.body.transform.TransformPoint(new Vector3(-1.66f,.07f,0));
            controller.enabled=true;
        }else Park(leadID,new ParkedCar{valid=true,position=pos,yaw=yaw,condition=100,model=(byte)ModelAt(leadID),paint=(byte)PaintAt(leadID)},1);
        Physics.SyncTransforms();
        var start=car.body.position;var forward=car.body.transform.forward;float maxOffset=0,minGap=float.PositiveInfinity;
        bool began=false,contained=true;float end=Time.time+40;
        while(Time.time<end){
            if(car.bypassSide!=0){
                began=true;maxOffset=Mathf.Max(maxOffset,Mathf.Abs(Vector3.Dot(car.body.position-start,Vector3.Cross(Vector3.up,forward))));
                contained&=InTravelLane(car,car.body.position);
                minGap=Mathf.Min(minGap,Vector3.Distance(car.hull.ClosestPoint(lead.body.position),lead.hull.ClosestPoint(car.body.position)));
            }
            if(began&&car.bypassSide==0&&Vector3.Dot(car.body.position-start,forward)>16)break;
            yield return null;
        }
        check(began&&contained&&car.bypassSide==0&&Vector3.Dot(car.body.position-start,forward)>16&&minGap>.01f,
            "Passed "+(parkedFixture?"parked vehicle":"stopped passenger pickup")+" on mapped carriageway and rejoined; lateral "+maxOffset.ToString("F2")+" m, sampled clearance "+minGap.ToString("F2")+" m");
    }
}
