using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;

public sealed partial class FootDriver : MonoBehaviour
{
    public DriverMode Mode {get;private set;}
    public int Health {get;private set;}=100;
    public int PeerHealth {get;private set;}=100;
    internal WalkerRig PlayerRig=>rig;
    public float HurtFlash=>Mathf.Clamp01((hurtUntil-Time.unscaledTime)/.58f);
    float hurtUntil;
    AudioClip[] hurtSounds;
    int hurtTake;
    Vector3 fallImpulse,peerImpulse;
    internal Vector3 PeerImpulse=>peerImpulse;
    void LocalHealth(int value){
        if(value<Health){
            hurtUntil=Time.unscaledTime+.58f;
            session.Feel.Play(CityFeel.Cue.Injury,Mathf.Clamp((Health-value)/45f,.4f,1));
            hurtSounds??=Resources.LoadAll<AudioClip>("Pedestrians/Voices/Roger/Contact");
            if(hurtSounds.Length>0)footsteps.PlayOneShot(hurtSounds[hurtTake++%hurtSounds.Length],.85f);
        }
        if(value>Health)hurtUntil=0;
        Health=value;
    }
    internal bool Hurt(bool peer,int damage,Vector3 impulse){
        if(session.Link.IsGuest||damage<=0)return false;
        if(peer){
            if(!session.Link.Together||session.Link.Friend.mode!=DriverMode.Walking||PeerHealth<=0||PeerShield>0)return false;
            peerImpulse=impulse;PeerHealth=Mathf.Max(0,PeerHealth-damage);
        }else{
            if(Mode!=DriverMode.Walking||Health<=0||Shield>0)return false;
            fallImpulse=impulse+planarVelocity*.4f;LocalHealth(Mathf.Max(0,Health-damage));
        }
        return true;
    }
    public float Shield=>Mathf.Max(0,shieldEnd-Time.time);
    public float PeerShield=>Mathf.Max(0,peerShieldEnd-Time.time);
    public bool FastSprint {get;private set;}
    public float Speed {get;private set;}
    public float Door {get;private set;}
    public float Seated {get;private set;}=1;
    public ushort Shots {get;private set;}
    public ushort Revives {get;private set;}
    public bool Out=>Mode!=DriverMode.Driving;
    public Vector3 Position=>Out?actor.position:session.Car.transform.position;
    public float Heading=>Mode==DriverMode.Passenger&&RideVehicle?RideVehicle.eulerAngles.y:Out?actor.eulerAngles.y:session.Car.transform.eulerAngles.y;
    public string Notice=>Time.unscaledTime<noticeEnd?notice:null;
    public Vector3 Aim=>Quaternion.Euler(pitch,yaw,0)*Vector3.forward;
    DistrictSession session;
    Transform actor;
    internal Transform Avatar=>actor;
    NavMeshObstacle personalSpace;
    WalkerRig rig;
    CharacterController controller;
    Vector3 exitSite,entryStart,planarVelocity;
    float yaw,pitch,phase,vertical,transition,shieldEnd,peerShieldEnd,nextFire,nextPeerFire,noticeEnd;
    readonly ParkFootsteps pathSteps=new ParkFootsteps();
    AudioSource footsteps;
    float stepDistance;
    int stepClip;
    string notice;
    LineRenderer localTrace,remoteTrace;
    float hideLocal,hideRemote;
    Material trail;
    const float JumpSpeed=5.6f;
    float jumpPose;
    const int Solid=(1<<0)|(1<<2)|(1<<11)|(1<<12);
    public void Initialize(DistrictSession owner){
        session=owner;
        actor=new GameObject("Local driver on foot").transform;actor.SetParent(transform,false);actor.gameObject.layer=12;
        personalSpace=PersonalSpace(actor.gameObject);
        controller=actor.gameObject.AddComponent<CharacterController>();controller.enabled=false;
        controller.height=1.74f;controller.radius=.29f;controller.center=Vector3.up*.87f;controller.stepOffset=.27f;controller.slopeLimit=43;controller.skinWidth=.035f;controller.minMoveDistance=0;
        footsteps=DriveSound.Source(actor.gameObject,DriveSound.Bus.Effects);
        footsteps.playOnAwake=false;
        FastSprint=PlayerPrefs.GetInt("Borough.FastSprint",0)!=0;
        trail=new Material(Resources.Load<Shader>("PulseTrail"));
        localTrace=MuzzleFlash("Driver muzzle flash");remoteTrace=MuzzleFlash("Friend muzzle flash");
        CreateSidearmEffects();
        ResetToCar();
    }
    LineRenderer Trace(string label,Color color){
        var go=new GameObject(label);go.transform.SetParent(transform,false);
        var line=go.AddComponent<LineRenderer>();line.sharedMaterial=trail;line.startColor=line.endColor=color;
        line.startWidth=.045f;line.endWidth=.013f;line.positionCount=2;line.useWorldSpace=true;line.enabled=false;return line;
    }
    void Show(string message){notice=message;noticeEnd=Time.unscaledTime+2.4f;}
    bool guestOutfit;
    int fittedDriverModel=-1;
    void EnsureRig(){
        bool guest=session.Link&&session.Link.IsGuest;
        if(rig!=null&&guestOutfit==guest)return;
        rig?.RemoveDriver();
        guestOutfit=guest;
        rig=WalkerRig.Driver(actor,guest);
        fittedDriverModel=-1;
    }
    void SeatDriver(){
        EnsureRig();
        var car=session.Car;
        if(actor.parent!=car.transform||fittedDriverModel!=car.ModelType){
            actor.SetParent(car.transform,false);
            actor.localPosition=CoupeBody.SeatAnchor(car.ModelType,-1);
            actor.localRotation=Quaternion.identity;
            rig.Boarding(1,0,car.ModelType);
            fittedDriverModel=car.ModelType;
        }
        rig.Visible(car.View!=1);
    }
    public void ResetToCar(){
        rig?.Upright();session.Car.RetrieveStored();Holster();stepDistance=0;
        actor.SetParent(transform,true);
        Cabin(false);request=0;Ride=0;StopRequested=false;cabinView=false;
        controller.enabled=false;Mode=DriverMode.Driving;Seated=1;Door=0;Speed=0;vertical=0;planarVelocity=Vector3.zero;
        SeatDriver();
        session.Car.SetAway(false);session.Car.SetDoor(0);
    }
    public void CycleSprint(){FastSprint=!FastSprint;PlayerPrefs.SetInt("Borough.FastSprint",FastSprint?1:0);PlayerPrefs.Save();}
    void OnApplicationFocus(bool active){if(!active){WheelOpen=false;}}
    void OnDisable(){WheelOpen=false;if(personalSpace)personalSpace.enabled=false;}
    static bool Floor(Vector3 p,out Vector3 ground){
        if(Physics.Raycast(p+Vector3.up*1.12f,Vector3.down,out var hit,2.6f,1,QueryTriggerInteraction.Ignore)&&hit.normal.y>.73f){
            ground=hit.point+Vector3.up*.035f;return true;
        }
        ground=default;return false;
    }
    bool Free(Vector3 foot)=>!Physics.CheckCapsule(foot+Vector3.up*.32f,foot+Vector3.up*1.40f,.278f,Solid,QueryTriggerInteraction.Ignore);
    Vector3 Seat=>session.Car.transform.TransformPoint(CoupeBody.SeatAnchor(session.Car.ModelType,-1));
    public bool Interact(){
        if(Health<=0||session.Car.Paused||session.Car.MapOpen)return false;
        var car=session.Car;var tr=car.transform;
        if(Mode==DriverMode.Flying)return ExitAircraft();
        if(BoardAircraft())return true;
        if(Mode==DriverMode.Driving||Mode==DriverMode.Passenger)return GetOut();
        if(Mode!=DriverMode.Walking||request!=0)return false;
        if(!car.Stored&&DoorClose(tr,-1)&&car.Speed<1){StartBoard(0);return true;}
        return RequestTraffic(false);
    }
    void Board(float dt){
        var tr=CurrentVehicle;if(!tr){ConnectionEnding();return;}
        transition=Mathf.Clamp01(transition+dt/1.12f);
        bool leaving=Mode==DriverMode.Exiting;
        float t=leaving?transition:1-transition;
        float travel=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.17f,.83f,t));
        Door=Mathf.SmoothStep(0,1,Mathf.Clamp01(t/.24f))*Mathf.SmoothStep(0,1,Mathf.Clamp01((1-t)/.22f));
        Seated=1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(.45f,1,travel));SetOpen(Door);
        actor.position=Vector3.Lerp(CurrentSeat,leaving?exitSite:tr.TransformPoint(entryStart),travel);
        actor.rotation=Quaternion.Slerp(tr.rotation,Quaternion.Euler(0,tr.eulerAngles.y,0),travel)*
            Quaternion.Euler(0,(Ride==0?-55:55)*Mathf.Sin(Mathf.PI*travel),0);
        rig.Boarding(Seated,Door,CurrentModel);
        if(transition<1)return;
        if(!leaving){session.Feel.Play(CityFeel.Cue.Door);if(Ride==0)ResetToCar();else SettlePassenger();return;}
        if(!Free(exitSite)||(Ride!=0&&RideSpeed>1.6f)){if(Ride==0)ResetToCar();else SettlePassenger();Show("Wait for a clear, stationary exit");return;}
        session.Feel.Play(CityFeel.Cue.Door);
        Ride=0;StopRequested=false;cabinView=false;Mode=DriverMode.Walking;actor.position=exitSite;controller.enabled=true;vertical=-1.8f;planarVelocity=Vector3.zero;
    }
    void Update(){
        if(!session||!session.Ready||DriverCareer.MenuVisible)return;
        foreach(var round in rounds)round.Step();
        if(spark&&Time.unscaledTime>=sparkEnd)spark.enabled=false;
        if(Time.unscaledTime>=hideLocal)localTrace.enabled=false;if(Time.unscaledTime>=hideRemote)remoteTrace.enabled=false;
        var car=session.Car;var k=Keyboard.current;var pad=Gamepad.current;
        if(Mode!=DriverMode.Walking)jumpPose=0;
        if(session.Ready&&!car.Stored&&(car.Wear.State!=0||car.Condition<100)&&
           (Mode==DriverMode.Walking||Mode==DriverMode.Passenger)&&request==0&&
           !(session.Link.Together&&session.Link.Friend.ride==1)&&session.Crowd.SceneVacant(car.transform.position))
            car.StoreAbandoned();
        personalSpace.enabled=Mode==DriverMode.Walking&&Health>0;
        if(Mode==DriverMode.Walking){
            if(Health==0){
                controller.enabled=false;Holster();rig.DriverFall(fallImpulse,!session.Link.IsGuest);
                Speed=0;vertical=0;jumpPose=0;planarVelocity=Vector3.zero;
                if(!car.Paused&&!car.MapOpen&&(k?.rKey.wasPressedThisFrame==true||pad?.buttonNorth.wasPressedThisFrame==true))Revive();
                return;
            }
            rig.Upright();controller.enabled=true;
        }
        if(car.Paused||DriverCareer.MenuVisible||PadTextEntry.Open||BoroughPad.Blocked){WheelOpen=false;return;}
        if(car.MapOpen){
            WheelOpen=false;
            if(Mode==DriverMode.Entering||Mode==DriverMode.Exiting)Board(Time.deltaTime);
            return;
        }
        if(k?.uKey.wasPressedThisFrame==true)Unstuck();
        if(k?.fKey.wasPressedThisFrame==true||pad?.buttonWest.wasPressedThisFrame==true)Interact();
        if(Mode==DriverMode.Flying){Fly(Application.isFocused?k:DriveSmoke.CheckKeyboard);return;}
        if(k?.gKey.wasPressedThisFrame==true||pad?.dpad.up.wasPressedThisFrame==true)PassengerInteract();
        if(!Out){SeatDriver();return;}
        if(Mode==DriverMode.Passenger){PassengerLook();return;}
        if(request!=0)return;
        if(Mode!=DriverMode.Walking){Board(Time.deltaTime);return;}
        var mouse=Mouse.current;float dt=Time.deltaTime;
        var delta=mouse?.delta.ReadValue()??Vector2.zero;var look=pad?.rightStick.ReadValue()??Vector2.zero;
        bool choosing=ChooseWeapon(k,pad,delta,look);
        if(choosing){delta=look=Vector2.zero;}
        yaw=Mathf.Repeat(yaw+delta.x*.12f+look.x*140*dt,360);pitch=Mathf.Clamp(pitch-delta.y*.10f-look.y*85*dt,-58,62);
        var input=pad?.leftStick.ReadValue()??Vector2.zero;
        input+=new Vector2((k?.dKey.isPressed==true?1:0)-(k?.aKey.isPressed==true?1:0),(k?.wKey.isPressed==true?1:0)-(k?.sKey.isPressed==true?1:0));
        input=Vector2.ClampMagnitude(input,1);
        UpdateCell();
        if(!choosing && (k?.hKey.wasPressedThisFrame==true||pad?.dpad.down.wasPressedThisFrame==true))Equip(Equipped==Weapon.Unarmed?Weapon.Sidearm:Weapon.Unarmed);
        Focusing=!choosing&&WeaponReady&&(mouse?.rightButton.isPressed==true||pad?.leftTrigger.isPressed==true);
        if(!choosing && (k?.rKey.wasPressedThisFrame==true||pad?.buttonNorth.wasPressedThisFrame==true))StartRecharge();
        bool sprint=k?.leftShiftKey.isPressed==true||k?.rightShiftKey.isPressed==true||pad?.leftStickButton.isPressed==true;
        sprint&=!Focusing;
        float max=Focusing?1.36f:sprint?(FastSprint?10.6f:5.35f):1.86f;
        var wish=Quaternion.Euler(0,yaw,0)*new Vector3(input.x,0,input.y)*max;
        bool fire=!choosing&&WeaponReady&&(mouse?.leftButton.isPressed==true||pad?.rightTrigger.ReadValue()>.55f);
        if(Focusing||fire||input.sqrMagnitude>.0001f){
            Quaternion face=Focusing||fire?Quaternion.Euler(0,yaw,0):Quaternion.LookRotation(wish);
            actor.rotation=Quaternion.RotateTowards(actor.rotation,face,dt*(Speed<2?720:540));
            if(!Focusing&&!fire){
                float aligned=Vector3.Dot(actor.forward,wish.normalized);
                wish*=Mathf.SmoothStep(.12f,1,Mathf.InverseLerp(-.5f,.85f,aligned));
            }
        }
        bool braking=Vector3.Dot(planarVelocity,wish)<=0||wish.sqrMagnitude<planarVelocity.sqrMagnitude;
        planarVelocity=Vector3.MoveTowards(planarVelocity,wish,dt*(braking?26:sprint?21:14));
        if(controller.isGrounded&&vertical<=0){
            var jumpKeys=Application.isFocused?k:DriveSmoke.CheckKeyboard;
            bool jump=dt>0&&!choosing&&!car.AreaFormOpen&&
                (jumpKeys?.spaceKey.wasPressedThisFrame==true||BoroughPad.Device?.rightStickButton.wasPressedThisFrame==true);
            vertical=jump?JumpSpeed:-2;
            jumpPose=jump?1:0;
        }
        vertical=Mathf.Max(-24,vertical-18*dt);Vector3 before=actor.position;
        var contact=controller.Move((planarVelocity+Vector3.up*vertical)*dt);
        if(vertical>0&&(contact&CollisionFlags.Above)!=0)vertical=0;
        if(jumpPose>0)jumpPose=controller.isGrounded&&vertical<=0?0:
            Mathf.Lerp(.15f,1,1-Mathf.Clamp01(Mathf.Abs(vertical)/JumpSpeed));
        Vector3 stride=Vector3.ProjectOnPlane(actor.position-before,Vector3.up);Speed=dt>.0001f?stride.magnitude/dt:0;
        if(controller.isGrounded){
            stepDistance+=stride.magnitude;
            float stepLength=WalkerRig.Stride(Speed)*.5f;
            if(stepDistance>=stepLength){
                stepDistance%=stepLength;
                session.Feel.Play(CityFeel.Cue.Step,sprint?1:.52f);
                var clips=CityAssetSet.Current.pavement;
                var pathStep=pathSteps.At(actor.position);
                footsteps.pitch=1+Mathf.Sin(stepClip*2.4f)*.055f;
                var ordinary=clips[stepClip++ % clips.Length];
                footsteps.PlayOneShot(pathStep?pathStep:ordinary,sprint?.31f:.22f);
            }
        }
        if(jumpPose>0)rig.Airborne(jumpPose);
        else{
            phase=Mathf.Repeat(phase+stride.magnitude*(Mathf.PI*2/WalkerRig.Stride(Speed)),Mathf.PI*2);
            rig.Walk(phase,Speed,-.035f,true,0,actor.InverseTransformDirection(stride.normalized));
        }
        bool attack=!choosing && (mouse?.leftButton.wasPressedThisFrame==true||pad?.rightTrigger.wasPressedThisFrame==true);
        if(Equipped==Weapon.Unarmed && session.Link.Together){
            if(attack)BeginSwing();
            TickSwing();
            rig.Sidearm(false,false,false,Aim,0);
            rig.Punch(Mathf.Clamp01((Time.time-swingAt)/SwingDuration),swingSequence);
        }else if(bladeDrawn){
            if(!choosing&&Time.time-guardAt>.85f&&Time.time-swingAt>.45f&&
               (mouse?.rightButton.wasPressedThisFrame==true||pad?.leftTrigger.wasPressedThisFrame==true)){
                guardAt=Time.time;Show("Guard");
            }
            if(attack)BeginSwing();
            TickSwing();
            if(Time.time-swingAt<SwingDuration)actor.rotation=swingFacing;
            rig.Blade(Mathf.Clamp01(1-(bladeReady-Time.time)/.26f),Mathf.Clamp01((Time.time-swingAt)/SwingDuration),swingSequence,Guarding);
        }else{
            rig.Sidearm(Drawn,Focusing||fire,Recharging,Aim,Kick,activeGun);
            if((attack||fire&&StreetArsenal.Automatic(activeGun))&&WeaponReady&&Time.time>=nextFire)Fire(SightDirection());
        }
        if(actor.position.y<session.Map.ground.Height(actor.position.x,actor.position.z)-3)Unstuck();
    }
    public void CameraPose(Camera cam){
        if(Mode==DriverMode.Flying){FlightCamera(cam);return;}
        if(Mode==DriverMode.Passenger){RideCamera(cam);return;}
        var pivot=Health==0 && rig.DriverFallen?rig.RenderPosition+Vector3.up*.45f:actor.position+Vector3.up*1.48f;
        cam.nearClipPlane=.10f;
        cam.fieldOfView=Mathf.Lerp(cam.fieldOfView,Focusing?(activeGun==Weapon.Sniper?27:50):66,1-Mathf.Exp(-16*Time.deltaTime));
        float shoulder=Mathf.InverseLerp(66,50,cam.fieldOfView);
        var rotation=Quaternion.Euler(pitch,yaw,0);
        var offset=rotation*Vector3.Lerp(new Vector3(.52f,.28f,-3.35f),new Vector3(.46f,.13f,-1.85f),shoulder);
        if(Physics.SphereCast(pivot,.13f,offset.normalized,out var wall,offset.magnitude,1|(1<<2)|(1<<11),QueryTriggerInteraction.Ignore))offset=offset.normalized*Mathf.Max(.12f,wall.distance-.09f);
        cam.transform.SetPositionAndRotation(pivot+offset,Quaternion.LookRotation(pivot+Aim*30-(pivot+offset)));
    }
    public bool Unstuck(){
        var car=session.Car;var map=session.Map;
        if(Health<=0){Show("Revive here first");return false;}
        if(Out){
            if(Mode!=DriverMode.Walking)return false;
            Vector3 origin=actor.position;controller.enabled=false;
            for(int ring=0;ring<8;ring++)for(int i=0;i<8;i++){
                var guess=origin+Quaternion.Euler(0,i*45,0)*Vector3.forward*(ring*1.6f);
                guess.y=map.ground.Height(guess.x,guess.z);
                if(!NavMesh.SamplePosition(guess,out var hit,2,PedestrianCrowd.WalkOnly)||!Floor(hit.position,out var floor)||!Free(floor))continue;
                if((floor-origin).sqrMagnitude<.65f)continue;
                actor.position=floor;controller.enabled=true;vertical=-2;jumpPose=0;planarVelocity=Vector3.zero;Show("Moved to clear pavement");return true;
            }
            controller.enabled=true;Show("No clear pavement nearby");return false;
        }
        if(!FindRoad(new Vector2(car.transform.position.x,car.transform.position.z),car.ModelType,float.PositiveInfinity,out var dest,out var facing)){
            Show("No clear road position available");return false;
        }
        car.Unstuck(dest,facing);Show("Car returned upright to the road");return true;
    }
    internal string SpawnPlayerCar(int model){
        if(Health<=0||!(Mode==DriverMode.Walking||Mode==DriverMode.Driving)||request!=0)return "Finish your current action first.";
        if(session.Link.Together&&session.Link.Friend.ride==1)return "Your passenger needs to get out first.";
        var forward=Quaternion.Euler(0,Heading,0)*Vector3.forward;
        var ahead=Position+forward*7;
        if(!FindRoad(new Vector2(ahead.x,ahead.z),model,40,out var at,out var facing))return "No clear road nearby to spawn your car.";
        var car=session.Car;
        car.RetrieveStored();car.SetModel(model);car.Unstuck(at,facing);car.Repair();
        if(!Out)SeatDriver();
        return "Spawned your "+DriveCar.Models[model]+".";
    }
    internal bool MapTeleport(Vector2 target,out string message){
        message="Finish your current action first.";
        if(Health<=0||request!=0)return false;
        var boundary=session.Map.Boundary;
        if(boundary&&!boundary.Contains(target)){
            message="Choose a point inside the map boundary.";return false;
        }
        if(Mode==DriverMode.Walking){
            var guess=new Vector3(target.x,session.Map.ground.Height(target.x,target.y),target.y);
            bool walkable=NavMesh.SamplePosition(guess,out var hit,12,PedestrianCrowd.ReturnMask);
            if(walkable)guess=hit.position;
            else if(session.Town)walkable=session.Town.WalkableAt(guess);
            if(!walkable||!Floor(guess,out var floor)||!Free(floor)||boundary&&!boundary.Contains(new Vector2(floor.x,floor.z),1)){
                message="Choose a clear walking surface.";return false;
            }
            controller.enabled=false;actor.position=floor;controller.enabled=true;
            vertical=-2;jumpPose=0;Speed=0;planarVelocity=Vector3.zero;
        }else if(Mode==DriverMode.Driving){
            if(!FindRoad(target,session.Car.ModelType,35,out var at,out var facing)){message="Choose a clear road.";return false;}
            session.Car.Unstuck(at,facing);
        }else return false;
        message="Teleported";return true;
    }
    bool FindRoad(Vector2 here,int model,float radius,out Vector3 dest,out Quaternion facing){
        var car=session.Car;var map=session.Map;bool found=false;
        float best=radius*radius;dest=default;facing=default;
        float halfLength=2.35f*DriveCar.LengthScale(model);
        var steps=new[]{0f,5f,-5f,10f,-10f};
        var body=car.transform;
        foreach(var road in map.roads)for(int i=1;i<road.points.Length;i++){
            var a=road.points[i-1];var d=road.points[i]-a;if(d.sqrMagnitude<1)continue;

            var basePoint=a+d*Mathf.Clamp01(Vector2.Dot(here-a,d)/d.sqrMagnitude);
            foreach(float step in steps){
                var q=a+d*Mathf.Clamp01(Vector2.Dot(basePoint+d.normalized*step-a,d)/d.sqrMagnitude);float score=(q-here).sqrMagnitude;
                if(score>=best||Mathf.Abs(q.x)>map.WorldX-4||Mathf.Abs(q.y)>map.WorldZ-4||
                    map.Boundary&&!map.Boundary.Contains(q,4))continue;
                var at=new Vector3(q.x,map.ground.Height(q.x,q.y)+.22f,q.y);
                var dir=new Vector3(d.x,0,d.y).normalized;if(Vector3.Dot(dir,body.forward)<0)dir=-dir;
                Quaternion angle=Quaternion.LookRotation(dir);
                if(!Physics.Raycast(at+Vector3.up,Vector3.down,out var hit,2,1,QueryTriggerInteraction.Ignore)||!hit.collider.name.StartsWith("Road bed"))continue;
                if(!car.ClearRoadFootprint(at,angle,halfLength))continue;
                best=score;dest=at;facing=angle;found=true;
            }
        }
        return found;
    }
    public DriverPresence Snapshot()=>new DriverPresence{mode=Mode,carStored=session.Car.Stored,ride=Ride,request=request,ticket=ticket,vehicleRevision=requestedRevision,requestStop=StopRequested,position=Position,yaw=Heading,speed=Speed,seated=Seated,jumpPose=jumpPose,door=Door,shotEnd=lastShotEnd,aim=Time.time-swingAt<SwingDuration?swingAim:Time.time<flashUntil?lastDirection:Aim,parries=parries,aiming=Guarding||Focusing||Time.time<flashUntil,charging=Recharging,holstered=!Drawn,guestCarBlasts=GuestCarBlasts,collision=session.Car.collision,impact=session.Car.lastImpact,cargoEpoch=session.Car.cargoEpoch,cargoImpactBasis=session.Car.cargoImpactBasis,cargoBumpBasis=session.Car.cargoBumpBasis,damageEpoch=session.Car.damageEpoch,hitEpoch=hitEpoch,hitTotal=hitTotal,katana=bladeDrawn,weapon=Equipped,swings=swingSequence,shots=Shots,revives=Revives,model=(byte)session.Car.ModelType,horn=session.Car.Honking,hp=(byte)Health,peerHp=(byte)PeerHealth,shield=Shield,peerShield=PeerShield};
    public void NewPeer(){peerSwingAt=peerGuardAt=-10;PeerHealth=100;peerShieldEnd=0;nextPeerFire=0;peerCharge=CellCapacity;peerLastShot=-10;}
    public void Revive(){
        if(Mode!=DriverMode.Walking||Health!=0)return;
        Revives++;if(!session.Link.IsGuest){Health=100;shieldEnd=Time.time+3;rig.Upright();}
    }
    public void GuestVitals(DriverPresence host){
        LocalHealth(host.peerHp);shieldEnd=Time.time+host.peerShield;PeerHealth=host.hp;peerShieldEnd=Time.time+host.shield;
    }
    public void PeerRevive(DriverPresence guest){
        if(PeerHealth==0&&guest.mode==DriverMode.Walking){PeerHealth=100;peerShieldEnd=Time.time+3;}
    }
    public bool Fire(Vector3 direction){
        if(!WeaponReady||Mode!=DriverMode.Walking||Health==0||session.Car.Paused||session.Car.MapOpen||Recharging||Time.time<nextFire||direction.sqrMagnitude<.01f)return false;
        if(Charge==0){StartRecharge();return false;}
        session.Feel.Play(CityFeel.Cue.Shot,StreetArsenal.Automatic(activeGun)?.52f:1);
        Charge--;lastDirection=direction.normalized;flashUntil=Time.time+.16f;
        nextFire=Time.time+StreetArsenal.Delay(activeGun);Shots++;Pulse(Position,direction.normalized,false,!session.Link.IsGuest,activeGun);return true;
    }
    public void PeerShot(DriverPresence p){
        if(p.mode!=DriverMode.Walking||(!session.Link.IsGuest&&PeerHealth==0)||Time.time<nextPeerFire)return;
        if(!StreetArsenal.Imported(p.weapon)&&p.weapon!=Weapon.Sidearm)return;
        if(peerGun!=p.weapon||Time.time-peerLastShot>=RechargeDuration)peerCharge=StreetArsenal.Capacity(p.weapon);
        peerGun=p.weapon;
        if(peerCharge<=0)return;
        peerCharge--;peerLastShot=Time.time;nextPeerFire=Time.time+StreetArsenal.Delay(p.weapon)*.74f;
        session.Link.Peer?.ShowDischarge();Pulse(p.position,p.aim,true,!session.Link.IsGuest,p.weapon,p.shotEnd);
    }
    ushort hitEpoch,hitTotal;
    void HitCar(VehicleWear car,int loss,Vector3 point,Vector3 normal){
        if(!car||car.Burning||car.Protected)return;
        if(car==session.Car.Wear)session.Car.BulletDamage(loss,point,normal);
        else if(session.Link.Peer&&car==session.Link.Peer.Wear){
            ushort epoch=session.Link.Friend.damageEpoch;
            if(epoch!=hitEpoch){hitEpoch=epoch;hitTotal=0;}
            hitTotal=unchecked((ushort)(hitTotal+loss));
        }else car.Ballistic(point,normal,loss,car.Condition-loss);
    }
    internal bool PatrolShot(bool peer,Vector3 start,Vector3 end,Collider cruiser){
        if(session.Link.IsGuest)return false;
        Vector3 direction=(end-start).normalized;
        if(!TraceBullet(new Ray(start,direction),cruiser,out var hit))return false;
        bool walking=peer?session.Link.Friend.mode==DriverMode.Walking:Mode==DriverMode.Walking;
        if(walking&&hit.collider==(peer?session.Link.Peer.FootCollider:controller))Hurt(peer,9,direction*2);
        else{
            var car=hit.collider.GetComponentInParent<VehicleWear>();
            if(!car||car!=(peer?session.Link.Peer.Wear:session.Car.Wear))return false;
            HitCar(car,8,hit.point,hit.normal);
        }
        NpcReport(start,hit.point);return true;
    }
    void ConfirmPerson(bool peer){session.GetComponent<DriverCareer>()?.PersonShot(peer);}
    internal void NpcReport(Vector3 origin,Vector3 end){
        remotePulse.transform.position=origin;remotePulse.PlayOneShot(reports[0],.72f);
        LaunchTrail(origin,end,true);
    }
    internal bool NpcShot(CityWalker npc,bool peer,Vector3 target){
        Vector3 origin=npc.transform.position+Vector3.up*1.4f+npc.transform.forward*.48f;
        var direction=(target-origin).normalized;
        if(!TraceBullet(new Ray(origin,direction),null,out var hit,npc))return false;
        if(hit.collider!=(peer&&session.Link.Peer?session.Link.Peer.FootCollider:controller))return false;
        NpcReport(origin,hit.point);Hurt(peer,15,direction*3);return true;
    }
    internal void PeerParry(){
        Show("Parried");impacts.Clash((Position+session.Link.Friend.position)*.5f+Vector3.up);
    }
    RaycastHit[] pulseHits=new RaycastHit[48];
    bool TraceBullet(Ray ray,Collider shooter,out RaycastHit contact,CityWalker ignoreWalker=null){
        int count;
        while((count=Physics.RaycastNonAlloc(ray,pulseHits,Mathf.Infinity,Physics.AllLayers,QueryTriggerInteraction.Collide))==pulseHits.Length)
            System.Array.Resize(ref pulseHits,pulseHits.Length*2);
        contact=default;
        RaycastHit glass=default;
        float best=Mathf.Infinity;
        for(int i=0;i<count;i++){
            var h=pulseHits[i];
            if(h.collider==shooter)continue;
            if(h.collider.name.StartsWith("Storefront glazing") && (!glass.collider||h.distance<glass.distance))glass=h;
            if(h.distance>=best||IgnoreTrigger(h.collider))continue;
            var walker=h.collider.GetComponentInParent<CityWalker>();
            if(ignoreWalker&&walker==ignoreWalker)continue;
            if(walker && !walker.RefineBulletContact(ray,ref h))continue;
            if(h.distance>=best)continue;
            best=h.distance;contact=h;
        }
        // Legacy buildings have a structural wall immediately behind recessed windows.
        if(contact.collider && contact.collider.name.StartsWith("Buildings") && glass.collider && glass.distance<=best+.18f)contact=glass;
        return contact.collider;
    }
    Vector3 lastShotEnd;
    void Pulse(Vector3 feet,Vector3 direction,bool fromPeer,bool authoritative,Weapon weapon,Vector3 peerEnd=default){
        Vector3 origin=feet+Vector3.up*1.44f;
        if(weapon==Weapon.Launcher){
            // The shot endpoint is latched. A later camera frame can already face somewhere else.
            var recorded=peerEnd-origin;
            if(fromPeer&&recorded.sqrMagnitude>1&&recorded.sqrMagnitude<10000)direction=recorded.normalized;
            FireRocket(origin+direction*.18f,direction,fromPeer,authoritative);return;
        }
        var shooter=fromPeer && session.Link.Peer?session.Link.Peer.FootCollider:controller;
        var ray=new Ray(origin,direction);
        bool hit=TraceBullet(ray,shooter,out var contact);
        float best=hit?contact.distance:Mathf.Infinity;
        Collider target=contact.collider;
        var line=fromPeer?remoteTrace:localTrace;
        Vector3 muzzle=fromPeer&&session.Link.Peer?session.Link.Peer.Muzzle:rig.Muzzle;
        line.SetPosition(0,muzzle);line.SetPosition(1,muzzle+direction*.082f);line.enabled=true;
        if(fromPeer)hideRemote=Time.unscaledTime+.041f;else hideLocal=Time.unscaledTime+.041f;
        var voice=fromPeer?remotePulse:localPulse;
        voice.transform.position=muzzle;
        int take=(fromPeer?session.Link.Friend.shots:Shots)&1;
        var report=StreetArsenal.Imported(weapon)?StreetArsenal.Current.reports[StreetArsenal.Index(weapon)]:reports[take];
        voice.PlayOneShot(report,StreetArsenal.ReportGain(weapon));
        if(VehicleWear.RaycastTire(new Ray(origin,direction),ref best,out var vehicle,out int wheel)){
            target=null;
            if(!vehicle.Flat(wheel)&&!vehicle.Protected){
                impacts.TirePop(origin+direction*best);
                if(!(session.Course&&session.Course.Running)&&(authoritative||vehicle==session.Car.Wear))
                    vehicle.Puncture(wheel);
            }
        }else if(target){
            if(impacts.Play(session,target,contact.point,contact.normal))
                ContactFlash(contact.point+contact.normal*.018f,contact.normal);
            if(!fromPeer&&(target.GetComponentInParent<CityWalker>()||target.GetComponent<OfficerTarget>()||(session.Link.Peer&&target==session.Link.Peer.FootCollider)))hitUntil=Time.time+.16f;
        }
        // An empty ray has no impact. Its visible tracer only needs to reach the camera horizon.
        Vector3 end=ray.GetPoint(float.IsInfinity(best)?session.lens.farClipPlane:best);
        if(!fromPeer)lastShotEnd=end;
        else if(!authoritative && float.IsFinite((peerEnd-origin).sqrMagnitude) && peerEnd!=default)end=peerEnd;
        LaunchTrail(muzzle,end,fromPeer);
        if(session.Course&&session.Course.Running){
            if(!fromPeer&&session.Course.Score(target))hitUntil=Time.time+.16f;
            return;
        }
        if(authoritative)session.Crowd.Feedback.Incident(feet,StreetEvent.Gunfire,null,fromPeer?session.Link.Peer.Avatar:actor);
        if(weapon==Weapon.Shotgun && authoritative)ShotgunSpread(origin,direction,target,shooter,fromPeer);
        if(!authoritative)return;
        var struckCar=vehicle?vehicle:target?target.GetComponentInParent<VehicleWear>():null;
        if(session.ParkedFleet&&(target||struckCar))struckCar=session.ParkedFleet.BulletTarget(target?target.transform:struckCar.transform)??struckCar;
        if(struckCar)HitCar(struckCar,Mathf.Clamp(StreetArsenal.Power(weapon)/3,7,24),end,-direction);
        session.Traffic?.ObserveGunfire(origin,direction,best,struckCar);
        if(!target)return;
        if(session.Furniture.Shoot(target,contact.point,direction,contact.triangleIndex))return;
        bool person=false;
        if(fromPeer&&target==controller){person=Health>0;Hurt(false,StreetArsenal.Power(weapon),direction*4);}
        else if(!fromPeer&&session.Link.Peer&&target==session.Link.Peer.FootCollider){person=PeerHealth>0;Hurt(true,StreetArsenal.Power(weapon),direction*4);}
        else if(target.GetComponentInParent<CityWalker>() is CityWalker npc){
            int health=npc.Health;npc.FirearmImpact(direction,npc.IsHead(target)?CityWalker.MaxHealth:StreetArsenal.Power(weapon));
            person=npc.Health<health;
        }
        else if(target.TryGetComponent<OfficerTarget>(out var officer))person=officer.Shot(direction,contact.point,StreetArsenal.Power(weapon),fromPeer);
        if(person)ConfirmPerson(fromPeer);
    }
    void OnDestroy(){pathSteps.Dispose();if(rocketSurface)Destroy(rocketSurface);if(actor)Destroy(actor.gameObject);sharedCabin?.Dispose();if(trail)Destroy(trail);}
}
