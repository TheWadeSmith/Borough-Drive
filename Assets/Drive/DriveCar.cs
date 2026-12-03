using UnityEngine;
using UnityEngine.InputSystem;
using TuneSetting=CarTuning.Setting;

[RequireComponent(typeof(Rigidbody))]
public class DriveCar : MonoBehaviour
{
    public Rigidbody Body {get;private set;}
    public CityFeel Feel {get;set;}
    public float Condition {get;private set;}=100;
    public VehicleWear Wear {get;private set;}
    public float DamageTime {get;private set;}=-100;
    public float LastDamage {get;private set;}
    public float Speed=>Body.linearVelocity.magnitude;
    public float SignedSpeed=>Vector3.Dot(Body.linearVelocity,transform.forward);
    public bool Reverse {get;private set;}
    public bool PadActive=>BoroughPad.Active;
    public bool Paused {get;private set;}
    public bool MapOpen {get;private set;}
    public int View {get;private set;}
    public int Grounded {get;private set;}
    public int Repairs {get;private set;}
    public bool SuperSpeed,SuperHandling,SuperImpact;
    internal DistrictSession Session {get;set;}
    internal bool SuperImpactEnabled=>SuperImpact&&Session&&Session.SuperImpactAllowed;
    const float SuperImpactApproachSpeed=12f,SuperImpactContactSpeed=10f,SuperImpactDeltaV=6f;
    float nextSuperImpact;
    internal static bool SuperImpactApproach(Vector3 velocity,Vector3 away)=>
        Vector3.Dot(velocity,away)>=SuperImpactApproachSpeed;
    internal static int SuperImpactStrength(float loss){
        int energy=Mathf.RoundToInt(loss);
        return energy>=28?3:energy>=18?2:energy>=11?1:0;
    }
    internal static Vector3 SuperImpactVelocity(Vector3 away,int strength){
        float lift=strength switch {1=>5f,2=>11f,3=>16f,_=>0f};
        return away*(22f+strength*3f)+Vector3.up*lift;
    }
    internal static Vector3 SuperImpactSpin(Rigidbody body,Vector3 contact,Vector3 launch){
        var lever=contact-body.worldCenterOfMass;
        var spin=Vector3.Cross(lever,launch-body.linearVelocity)*.055f;
        return Vector3.ClampMagnitude(body.angularVelocity+spin,1.65f);
    }
    public const float SteeringStop=55f;
    public const int SportModel=0;
    public static readonly string[] Models={"Sedan","Minari","LuxSport","Stepvan","Van","Phantom","SUV","Roadster","PoliceCar"};
    public static readonly string[] ModelNotes={"City sedan","Short-wheelbase coupe","Sport touring coupe","Parcel delivery truck","Cargo van","Full-size luxury car","Utility crossover","Light sports car","Patrol cruiser"};
    // Values follow the legacy save order. SI units except steering, tire and brake multipliers.
    static readonly float[] Masses={1450,1080,1620,3450,2370,2050,1960,1050,1920};
    static readonly float[] Steering={1.02f,1.19f,.99f,.81f,.89f,.91f,.99f,1.10f,1.04f};
    static readonly float[] Torque={1,.78f,1.55f,1.12f,1.02f,1.26f,1.15f,1.46f,1.24f};
    static readonly float[] Limits={53,46,70,31,39,54,46,66,58};
    static readonly float[] Brakes={.72f,.55f,1.05f,.66f,.65f,.80f,.78f,.80f,.87f};
    static readonly float[] Grip={1,1.04f,1.19f,.86f,.92f,.96f,.96f,1.23f,1.04f};
    static readonly float[] Springs={1,1.07f,1.30f,.88f,.90f,.88f,.98f,1.38f,1.08f};
    static readonly float[] RollHeight={.46f,.38f,.34f,.76f,.67f,.51f,.59f,.29f,.48f};
    public static float TrafficMass(int model)=>Masses[model]*.78f;
    public static float LengthScale(int type)=>CityFleet.Road(type).bounds.size.z/4.45f;
    public int ModelType {get;private set;}
    public CarTuning Tuning {get;}=new CarTuning();
    public bool Stored {get;private set;}
    public void StoreAbandoned(){
        damageEpoch++;
        if(Stored)return;
        Condition=100;Wear.SetState(0);Spatter.Apply(0);
        Body.linearVelocity=Vector3.zero;Body.angularVelocity=Vector3.zero;
        SetStored(true);
    }
    public void RetrieveStored(){
        if(!Stored)return;
        SetStored(false);Place(false);
    }
    void SetStored(bool value){
        Stored=value;if(value)IgnitionOn=false;
        model.ShowVehicle(!value);Body.detectCollisions=!value;
        UpdateLamps(headlightRequest);
        foreach(var wheel in wheels)wheel.enabled=!value;
        Body.isKinematic=value;
        GetComponent<UnityEngine.AI.NavMeshObstacle>().enabled=!value;
    }
    public bool Away {get;private set;}
    public bool IgnitionOn {get;private set;}=true;
    public bool RoadEngineRunning=>IgnitionOn&&!Stored&&Condition>0&&Wear&&Wear.Condition>0&&!Wear.Burning;
    bool headlightRequest;
    public bool HeadlightsEmitting=>RoadEngineRunning&&headlightRequest;
    internal VehicleLampState LampState {
        get {
            if(!RoadEngineRunning)return VehicleLampState.Off;
            var lamps=headlightRequest?VehicleLampState.Head:VehicleLampState.Off;
            if(Braking)lamps|=VehicleLampState.Brake;
            if(Reverse)lamps|=VehicleLampState.Reverse;
            if(Mathf.Abs(SignedSpeed)>.8f){
                if(SteerAngle< -18f)lamps|=VehicleLampState.Left;
                if(SteerAngle>18f)lamps|=VehicleLampState.Right;
                if((lamps&(VehicleLampState.Left|VehicleLampState.Right))!=0&&Mathf.Repeat(Time.time,.84f)<.42f)
                    lamps|=VehicleLampState.Flash;
            }
            return lamps;
        }
    }
    public bool Honking {get;private set;}
    readonly MoreMountains.Feedbacks.MMSpringFloat impactSpring=new(){Damping=.64f,Frequency=5};
    public float ImpactPitch(float dt){
        impactSpring.UpdateSpringValue(Mathf.Min(dt,.05f));
        return Mathf.Clamp(impactSpring.CurrentValue,-1.5f,1.5f);
    }
    float crashTime=-10;
    public bool CrashRecent=>Time.time-crashTime<.60f;
    CarHorn horn;
    BoxCollider chassis,cabin;
    public void SetAway(bool value){
        Away=value;IgnitionOn=!value;gas=brake=steering=0;handbrake=value;EndMouseLook();
        UpdateLamps(headlightRequest);
        cockpit.root.gameObject.SetActive(!value&&View==1);
        if(value){Honking=false;horn.Set(false);}
    }
    public void SetDoor(float open){model.door.localRotation=Quaternion.Euler(0,Mathf.Clamp01(open)*65,0);}
    public void PassengerDoor(float open){model.passengerDoor.localRotation=Quaternion.Euler(0,-65*Mathf.Clamp01(open),0);}
    public void SetModel(int type,bool save=true){
        type=Mathf.Clamp(type,0,Models.Length-1);
        if(ModelType!=type){
            ulong previous=Spatter.Packed;model.Dispose();damageEpoch++;ModelType=type;model=new CoupeBody(transform,type);
            foreach(Transform t in model.door.parent.GetComponentsInChildren<Transform>())t.gameObject.layer=2;
            Spatter.Apply(previous);model.SetPaint(PaintIndex);
            Wear.Bind(type,model);
        }
        var vehicle=CityFleet.Road(type);var bounds=vehicle.bounds;Body.mass=Masses[type];
        Body.centerOfMass=new Vector3(0,RollHeight[type],bounds.center.z);
        chassis.center=new Vector3(bounds.center.x,.55f,bounds.center.z);chassis.size=new Vector3(bounds.size.x*.94f,.48f,bounds.size.z*.98f);
        cabin.center=new Vector3(bounds.center.x,(vehicle.roof+.77f)*.5f,bounds.center.z);
        cabin.size=new Vector3(bounds.size.x*.80f,Mathf.Max(.2f,vehicle.roof-.77f),bounds.size.z*(type==3||type==4?.78f:.52f));
        var obstacle=GetComponent<UnityEngine.AI.NavMeshObstacle>();obstacle.center=bounds.center;obstacle.size=bounds.size;
        for(int i=0;i<4;i++){
            var w=wheels[i];w.transform.localPosition=vehicle.wheelCenters[i]+Vector3.up*.13f;
            tireRadii[i]=vehicle.wheels[i].bounds.extents.y;w.radius=tireRadii[i];w.forceAppPointDistance=.22f;
            var longitudinal=w.forwardFriction;
            longitudinal.asymptoteValue=type==7?.94f:type==2?.85f:.58f;
            w.forwardFriction=longitudinal;
        }
        cockpit.FitModel(type,model.Shell);Tuning.Load(type);ApplyTunedSprings();
        if(save){PlayerPrefs.SetInt("Borough.Car.Type",type);PlayerPrefs.Save();}
    }
    public void AdjustTuning(TuneSetting setting,int direction){
        Tuning.Adjust(setting,direction);
        if(setting==TuneSetting.Suspension)ApplyTunedSprings();
    }
    public void ResetTuning(){Tuning.Reset();ApplyTunedSprings();}
    public void SetStockTuning(bool stock){Tuning.StockOnly=stock;ApplyTunedSprings();}
    void ApplyTunedSprings(){
        float rate=Tuning.Factor(TuneSetting.Suspension)*Springs[ModelType]*(Masses[ModelType]/1450f);
        var spring=new JointSpring{spring=37000f*rate,damper=4750f*Mathf.Sqrt(rate),targetPosition=.52f};
        foreach(var wheel in wheels)wheel.suspensionSpring=spring;
    }
    public void Unstuck(Vector3 at,Quaternion direction){
        Body.position=at;Body.rotation=direction;transform.SetPositionAndRotation(at,direction);
        Body.linearVelocity=Body.angularVelocity=Vector3.zero;ApproachVelocity=Vector3.zero;Body.WakeUp();
    }
    public bool Immune {get;private set;}
    public bool Braking=>braking||handbrake;
    public bool Online {get;private set;}
    public string ViewName=>View==0?"Chase":View==1?"Cockpit":"Hood";
    public float LookYaw {get;private set;}
    public float LookPitch {get;private set;}
    public Vector3 ApproachVelocity {get;private set;}
    float rearGrip=1.30f;
    bool mouseLooking;
    DriverCockpit cockpit;
    Vector3 hostPad,guestPad;
    Quaternion hostHeading,guestHeading;
    public bool NearStartingPad(Vector3 at)=>(at-hostPad).sqrMagnitude<100||(at-guestPad).sqrMagnitude<100;
    public int PaintIndex {get;private set;}
    const string PaintPreference="Borough.Coupe.Paint";
    public void SetPaint(int index,bool persist=true){
        PaintIndex=Mathf.Clamp(index,0,CoupeBody.PaintNames.Length-1);
        model.SetPaint(PaintIndex);
        if(persist){PlayerPrefs.SetInt(PaintPreference,PaintIndex);PlayerPrefs.Save();}
    }
    public void PedestrianContact(byte mark){
        Spatter.Add(mark);
        Vector3 horizontal=Vector3.ProjectOnPlane(Body.linearVelocity,Vector3.up);
        float loss=Mathf.Min(horizontal.magnitude*72f/(Body.mass+72f),1.25f);
        Body.AddForce(-horizontal.normalized*loss,ForceMode.VelocityChange);
    }
    DistrictGround terrain;
    public void GuestPaintAndSpawn(bool guest){
        SetPaint(PlayerPrefs.GetInt(PaintPreference,guest?6:2),false);
        spawn=guest?guestPad:hostPad;facing=guest?guestHeading:hostHeading;
        if(guest)Place(false);
    }
    public void SetImmunity(bool enabled){if(Immune!=enabled)damageEpoch++;Immune=enabled;Wear.Protected=enabled;if(enabled){Condition=100;LastDamage=0;DamageTime=-100;Wear.SetState(0);}}
    public void UpdateLamps(bool on){
        headlightRequest=on;
        model.SetLamps(LampState);
    }
    public void SetOnline(bool enabled){Online=enabled;Pause(Paused);}
    public float SteerAngle=>Mathf.Clamp(wheels[0].steerAngle,-SteeringStop,SteeringStop);
    float gas,brake,steering,steerAngle,reverseDelay,slip;
    bool handbrake,braking,brakeFeedbackHeld;
    Vector3 spawn;
    Quaternion facing;
    readonly WheelCollider[] wheels=new WheelCollider[4];
    readonly float[] tireRadii=new float[4];
    CoupeBody model;
    public CarSpatter Spatter=>model.Spatter;
    DriveAudio sound;

    void Awake()
    {
        AddAvoidanceShape(gameObject);
        Body=GetComponent<Rigidbody>();Body.mass=1360;Body.centerOfMass=new Vector3(0,.48f,-.04f);
        Body.interpolation=RigidbodyInterpolation.Interpolate;Body.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;
        Body.linearDamping=.015f;Body.angularDamping=.30f;Body.maxAngularVelocity=8;
        Body.solverIterations=10;Body.solverVelocityIterations=4;
        var lower=gameObject.AddComponent<BoxCollider>();lower.center=new Vector3(0,.63f,-.005f);lower.size=new Vector3(1.82f,.48f,4.45f);
        var upper=gameObject.AddComponent<BoxCollider>();upper.center=new Vector3(0,1.10f,-.28f);upper.size=new Vector3(1.43f,.52f,1.68f);
        var bodyFriction=new PhysicsMaterial("Paint on masonry"){dynamicFriction=.26f,staticFriction=.32f,bounciness=.045f,frictionCombine=PhysicsMaterialCombine.Minimum,bounceCombine=PhysicsMaterialCombine.Minimum};
        lower.sharedMaterial=bodyFriction;upper.sharedMaterial=bodyFriction;
        chassis=lower;cabin=upper;
        for(int i=0;i<4;i++){
            var go=new GameObject(i<2?"Front suspension":"Rear suspension");go.transform.SetParent(transform,false);
            go.transform.localPosition=new Vector3(i%2==0?-.798f:.798f,.52f,i<2?1.29f:-1.29f);
            var wheel=go.AddComponent<WheelCollider>();wheels[i]=wheel;
            wheel.radius=.335f;wheel.mass=19;wheel.suspensionDistance=.24f;wheel.wheelDampingRate=.48f;
            wheel.forceAppPointDistance=.27f;
            var lateral=wheel.sidewaysFriction;lateral.extremumSlip=.24f;lateral.asymptoteSlip=.57f;lateral.asymptoteValue=.84f;lateral.stiffness=1.30f;wheel.sidewaysFriction=lateral;
            var longitudinal=wheel.forwardFriction;longitudinal.stiffness=1.25f;wheel.forwardFriction=longitudinal;
        }
        wheels[0].ConfigureVehicleSubsteps(8,5,3);
        model=new CoupeBody(transform);sound=gameObject.AddComponent<DriveAudio>();horn=gameObject.AddComponent<CarHorn>();cockpit=new DriverCockpit(transform);
        Wear=gameObject.AddComponent<VehicleWear>();Wear.Authoritative=true;Wear.Bind(ModelType,model);
        SetPaint(PlayerPrefs.GetInt(PaintPreference,2),false);
        SetModel(PlayerPrefs.GetInt("Borough.Car.Type",SportModel),false);
        foreach(Transform tr in GetComponentsInChildren<Transform>()) tr.gameObject.layer=2;
    }
    bool RoadFootprint(Vector3 center,Quaternion heading){
        for(int i=0;i<5;i++){
            var corner=i==4?Vector3.zero:new Vector3((i%2==0?-1:1)*1.04f,0,(i<2?-1:1)*2.6f);
            var point=center+heading*corner;
            if(!Physics.Raycast(point+Vector3.up*2,Vector3.down,out var hit,4,1,QueryTriggerInteraction.Ignore)
                ||!hit.collider.name.StartsWith("Road bed",System.StringComparison.Ordinal))return false;
        }
        return !Physics.CheckBox(center+Vector3.up*.85f,new Vector3(1.02f,.48f,2.58f),heading,1,QueryTriggerInteraction.Ignore);
    }
    internal bool ClearRoadFootprint(Vector3 at,Quaternion facing,float length){
        for(int i=0;i<4;i++){
            var corner=at+facing*new Vector3(i%2==0?-1f:1f,0,i<2?-length:length);
            if(!Physics.Raycast(corner+Vector3.up*2,Vector3.down,out var hit,4,1,QueryTriggerInteraction.Ignore)||
                hit.normal.y<.8f||!hit.collider.name.StartsWith("Road bed",System.StringComparison.Ordinal))return false;
        }
        var overlaps=Physics.OverlapBox(at+Vector3.up*1.12f,new Vector3(1.05f,.83f,length),facing,
            Physics.AllLayers,QueryTriggerInteraction.Ignore);
        foreach(var c in overlaps)if(c.attachedRigidbody!=Body&&!c.transform.IsChildOf(transform))return false;
        return true;
    }
    Vector3 Pad(float x,float z)=>new Vector3(x,terrain.Height(x,z)+.22f,z);
    public bool SetSpawn(Vector3 p,Quaternion rot,DistrictData map,bool guest){
        terrain=map.ground;hostPad=p;hostHeading=rot;guestHeading=rot;
        bool found=false;float nearest=float.PositiveInfinity;
        void Consider(Vector3 candidate,Quaternion direction){
            float distance=(candidate-p).sqrMagnitude;
            if(distance<8.5f*8.5f||distance>=nearest||!RoadFootprint(candidate,direction))return;
            guestPad=candidate;guestHeading=direction;nearest=distance;found=true;
        }
        if(map.guestSpawn is {Length:3} g)Consider(Pad(g[0],g[1]),Quaternion.Euler(0,g[2],0));
        for(int i=0;!found&&i<8;i++){
            var candidate=p+rot*Vector3.forward*((i%2==0?-1:1)*(9+i/2*3));
            Consider(Pad(candidate.x,candidate.z),rot);
        }
        if(!found){
            foreach(var road in map.roads)for(int i=1;i<road.points.Length;i++){
                Vector2 a=road.points[i-1],edge=road.points[i]-a;
                float length=edge.magnitude;if(length<1)continue;
                var forward=new Vector3(edge.x,0,edge.y)/length;
                var right=Vector3.Cross(Vector3.up,forward);
                for(float t=0;t<length;t+=4){
                    var candidate=new Vector3(a.x,0,a.y)+forward*t+right*1.8f;
                    Consider(Pad(candidate.x,candidate.z),Quaternion.LookRotation(forward));
                }
            }
        }
        if(!found)return false;
        spawn=guest?guestPad:hostPad;facing=guest?guestHeading:hostHeading;Place(false);return true;
    }
    void Place(bool repaired){
        damageEpoch++;
        Spatter.Apply(0);
        Body.position=spawn;Body.rotation=facing;transform.SetPositionAndRotation(spawn,facing);
        Body.linearVelocity=Vector3.zero;Body.angularVelocity=Vector3.zero;
        ApproachVelocity=Vector3.zero;rearGrip=1.30f;LookYaw=LookPitch=0;
        Condition=100;LastDamage=0;DamageTime=-100;Reverse=false;reverseDelay=0;steerAngle=0;
        foreach(var w in wheels){w.motorTorque=0;w.brakeTorque=2000;w.steerAngle=0;}
        Wear.SetState(0);
        if(repaired) Repairs++;
        Body.WakeUp();
    }
    public void CollectVehicle(ParkedCar car){
        damageEpoch++;
        RetrieveStored();
        SetModel(car.model,false);SetPaint(car.paint,false);
        Unstuck(car.position+Vector3.up*.06f,Quaternion.Euler(0,car.yaw,0));
        Condition=car.condition;Spatter.Apply(car.spatter);DamageTime=-100;LastDamage=0;Reverse=false;
        Wear.SetState(car.wear,false);
    }
    internal ushort damageEpoch,collision;
    internal byte lastImpact;
    internal readonly uint cargoEpoch=System.BitConverter.ToUInt32(System.Guid.NewGuid().ToByteArray(),0);
    internal uint cargoImpactBasis,cargoBumpBasis;
    internal void BulletDamage(int damage,Vector3 point,Vector3 normal){
        if(Immune||Stored||Wear.Burning||damage<=0)return;
        LastDamage=Mathf.Min(Condition,damage);DamageTime=Time.time;
        Condition=Mathf.Max(0,Condition-damage);
        Wear.Ballistic(point,normal,damage,Condition);
    }
    public void Ignite(){
        if(Immune||Wear.Burning)return;
        LastDamage=Condition;Condition=0;DamageTime=Time.time;
        Wear.Ignite();
        Body.AddForce(Vector3.up*1.65f,ForceMode.VelocityChange);Body.WakeUp();
    }
    public void Repair(){
        damageEpoch++;
        Condition=100;LastDamage=0;DamageTime=-100;Spatter.Apply(0);
        Wear.SetState(0);Repairs++;Feel?.Play(CityFeel.Cue.Repair);
    }
    // The one player-requested repair: R / North and the pause menu's "Repair in place". Free for now.
    // Phase 3 charges roadside repair here in Campaign and Free play (CareerEconomy.RepairPerPoint, RoadsideMult).
    public void RoadsideRepair()=>Repair();
    public void CloseMap(){MapOpen=false;}
    public void Pause(bool pause){Paused=pause;Time.timeScale=pause&&!Online?0:1;AudioListener.pause=pause;if(pause){EndMouseLook();gas=0;brake=0;steering=0;handbrake=Online;}}
    public void SwitchCamera(){View=(View+1)%3;LookYaw=LookPitch=0;cockpit.root.gameObject.SetActive(!Away&&View==1);}
    void EndMouseLook(){
        mouseLooking=false;
    }
    void OnApplicationFocus(bool focused){if(!focused)EndMouseLook();}
    void UpdateLook(Keyboard keyboard,Gamepad pad){
        var mouse=Mouse.current;
        if(mouse?.rightButton.wasPressedThisFrame==true){
            mouseLooking=true;
        }
        if(mouseLooking&&mouse?.rightButton.isPressed!=true)EndMouseLook();
        float yawLimit=View==0?180:View==1?105:120;
        if(mouseLooking){
            Vector2 delta=mouse.delta.ReadValue()*.16f;
            float yaw=LookYaw+delta.x;
            LookYaw=View==0?Mathf.DeltaAngle(0,yaw):Mathf.Clamp(yaw,-yawLimit,yawLimit);
            LookPitch=Mathf.Clamp(LookPitch-delta.y,View==0?-15:-55,View==0?55:45);
            return;
        }
        Vector2 analog=pad?.rightStick.ReadValue()??Vector2.zero;
        analog.x+=(keyboard?.eKey.isPressed==true?1:0)-(keyboard?.qKey.isPressed==true?1:0);
        float ease=1-Mathf.Exp(-7*Time.deltaTime);
        LookYaw=Mathf.LerpAngle(LookYaw,Mathf.Clamp(analog.x,-1,1)*(View==0?150:75),ease);
        LookPitch=Mathf.Lerp(LookPitch,-analog.y*(View==0?15:35),ease);
    }
    internal bool AreaFormOpen {get;set;}
    void Update()
    {
        if(DriverCareer.MenuVisible||PadTextEntry.Open||BoroughPad.Blocked){gas=brake=steering=0;handbrake=true;Honking=false;horn.Set(false);return;}
        var kb=Application.isFocused?Keyboard.current:DriveSmoke.CheckKeyboard;
        var pad=DriveSmoke.CheckPad??(Application.isFocused?Gamepad.current:null);
        var mouse=Application.isFocused?Mouse.current:null;
        float padTurn=pad?.leftStick.x.ReadValue()??0,padGas=pad?.rightTrigger.ReadValue()??0,padBrake=pad?.leftTrigger.ReadValue()??0;
        bool toggleMap=kb?.mKey.wasPressedThisFrame==true||pad?.selectButton.wasPressedThisFrame==true;
        bool togglePause=!AreaFormOpen&&(kb?.escapeKey.wasPressedThisFrame==true||pad?.startButton.wasPressedThisFrame==true);
        if(MapOpen&&(toggleMap||togglePause||BoroughPad.Back)){CloseMap();BoroughPad.Consume();return;}
        if(toggleMap&&!Paused){MapOpen=true;EndMouseLook();}
        else if(togglePause)Pause(!Paused);
        if(Paused || Away || MapOpen){Honking=false;horn.Set(false);if(Away)sound.Mix(0,0,0,false,true);return;}
        Honking=kb?.bKey.isPressed==true||pad?.leftStickButton.isPressed==true;horn.Set(Honking);
        if((kb?.rKey.wasPressedThisFrame??false)||(pad?.buttonNorth.wasPressedThisFrame??false))RoadsideRepair();
        if((kb?.cKey.wasPressedThisFrame??false)||(pad?.buttonEast.wasPressedThisFrame??false))SwitchCamera();
        float keys=(kb?.dKey.isPressed==true?1:0)-(kb?.aKey.isPressed==true?1:0);
        steering=keys!=0?keys:padTurn;
        gas=Mathf.Max(kb?.wKey.isPressed==true?1:0,padGas);
        brake=Mathf.Max(kb?.sKey.isPressed==true?1:0,padBrake);
        handbrake=(kb?.spaceKey.isPressed??false)||(pad?.buttonSouth.isPressed??false);
        sound.Mix(Speed,Reverse?brake:gas,slip,handbrake,Condition<=0);
        if(!MapOpen&&Application.isFocused)UpdateLook(kb,pad);
        if(View==1){
            cockpit.Tick(steerAngle,Speed*2.23694f,sound.Rpm);
        }
        if(terrain!=null&&transform.position.y < terrain.Height(transform.position.x,transform.position.z)-5) Place(true);
    }
    float careerEntrySpeed;
    void FixedUpdate()
    {
        careerEntrySpeed=Body.linearVelocity.magnitude;
        if(Stored)return;
        float f=SignedSpeed,dt=Time.fixedDeltaTime;
        ApproachVelocity=Body.linearVelocity;
        if(!Reverse && brake>.1f && gas<.05f && Mathf.Abs(f)<.55f)reverseDelay+=dt;
        else reverseDelay=0;
        if(reverseDelay>.32f) Reverse=true;
        if(Reverse && gas>.08f && f>-.6f) Reverse=false;
        float throttle=Reverse?brake:gas;
        float service=Reverse?gas:brake;
        if(Reverse && f>.8f) {service=Mathf.Max(service,brake);throttle=0;}
        if(!Reverse && f<-.8f) {service=Mathf.Max(service,gas);throttle=0;}
        braking=service>.065f;
        if(service<.25f||Away)brakeFeedbackHeld=false;
        if(!Away&&!brakeFeedbackHeld&&service>.64f&&Mathf.Abs(f)>5&&Grounded>=2){
            brakeFeedbackHeld=true;Feel?.Play(CityFeel.Cue.Brake,Mathf.Clamp01(Mathf.Abs(f)/13));
        }
        float steerLimit=Mathf.Lerp(SuperHandling?43:35,SuperHandling?15:9,Mathf.InverseLerp(2,32,Mathf.Abs(f)));
        steerLimit=Mathf.Min(SteeringStop,steerLimit*Steering[ModelType]*Tuning.Factor(TuneSetting.SteeringLock));
        steerAngle=Mathf.MoveTowards(steerAngle,steering*steerLimit,(steering==0?105:78)*Steering[ModelType]*(SuperHandling?2.15f:1)*dt);
        float power=Mathf.Lerp(.38f,1,Condition/100);
        float driveLimit=Reverse?9:SuperSpeed?90:Limits[ModelType];
        float driveTorque=Reverse?-790f:SuperSpeed?3400f:1260f;
        float torque=Condition<=0?0:throttle*power*driveTorque*Mathf.Clamp01(1-Mathf.Abs(f)/driveLimit);
        torque*=Torque[ModelType]*Tuning.Factor(TuneSetting.EngineTorque);
        // Ease rear cornering grip off under power. Lifting the throttle or
        // unwinding steering restores grip progressively during countersteer.
        float cornerLoad=Mathf.InverseLerp(3,12,f)*Mathf.InverseLerp(2,13,Mathf.Abs(steerAngle));
        float rearTarget=1.30f-.19f*cornerLoad*throttle*power;
        if(handbrake)rearTarget=Mathf.Lerp(rearTarget,.87f,Mathf.InverseLerp(2,8,Mathf.Abs(f)));
        rearGrip=Mathf.MoveTowards(rearGrip,rearTarget,dt);
        float rearTraction=Tuning.Factor(TuneSetting.RearGrip);
        float serviceForce=service*Brakes[ModelType]*Tuning.Factor(TuneSetting.BrakeForce);
        Grounded=0;slip=0;
        for(int i=0;i<4;i++){
            var w=wheels[i];bool rear=i>=2;
            var lateral=w.sidewaysFriction;float grip=SuperHandling?2.35f:rear?rearGrip:1.30f;
            grip*=Grip[ModelType];if(rear)grip*=rearTraction;
            bool flat=Wear.Flat(i);
            float radius=tireRadii[i]*(flat?.69f:1f);
            if(w.radius!=radius)w.radius=radius;
            if(flat)grip*=.46f;
            if(Mathf.Abs(lateral.stiffness-grip)>.01f){lateral.stiffness=grip;w.sidewaysFriction=lateral;}
            var longitudinal=w.forwardFriction;float traction=SuperSpeed||SuperHandling?2.2f:1.25f;
            traction*=Grip[ModelType];if(flat)traction*=.60f;
            if(Mathf.Abs(longitudinal.stiffness-traction)>.01f){longitudinal.stiffness=traction;w.forwardFriction=longitudinal;}
            w.steerAngle=rear?0:steerAngle;w.motorTorque=rear?torque:0;
            float hold=(throttle<.03f&&Mathf.Abs(f)<.3f)?150:0;
            w.brakeTorque=Away?3200:Mathf.Max(hold,Mathf.Max(serviceForce*(rear?1420:2150),rear && handbrake?2600:0));
            if(!flat&&braking&&!handbrake&&Mathf.Abs(f)>3&&w.GetGroundHit(out var tireContact)&&Mathf.Abs(tireContact.forwardSlip)>.29f)
                w.brakeTorque=Mathf.Min(w.brakeTorque,tireContact.force*w.radius*.84f);
            if(flat&&!Away)w.brakeTorque+=55;
            if(w.GetGroundHit(out var ground)){Grounded++;slip=Mathf.Max(slip,Mathf.Abs(ground.sidewaysSlip));}
        }
        if(SuperHandling&&Grounded>=2)Body.AddForce(-transform.up*Mathf.Min(9500,Speed*Speed*2.3f));
        if(Grounded>0 && Speed>.18f) {
            var velocity=Body.linearVelocity;
            Body.AddForce(-velocity.normalized*(155+.43f*Speed*Speed));
        }
    }
    void LateUpdate()
    {
        if(Stored)return;
        for(int i=0;i<4;i++){
            wheels[i].GetWorldPose(out var p,out var q);
            model.wheels[i].SetPositionAndRotation(p,q);
        }
    }
    public static void AddAvoidanceShape(GameObject vehicle){
        var obstacle=vehicle.AddComponent<UnityEngine.AI.NavMeshObstacle>();obstacle.shape=UnityEngine.AI.NavMeshObstacleShape.Box;
        obstacle.center=new Vector3(0,.72f,0);obstacle.size=new Vector3(1.90f,1.35f,4.53f);obstacle.carving=false;
    }
    void OnCollisionEnter(Collision hit)
    {
        if(hit.contactCount==0 || hit.collider.GetComponentInParent<CityWalker>()!=null)return;
        float normalSpeed=0;var strongest=hit.GetContact(0);
        for(int i=0;i<hit.contactCount;i++){
            var contact=hit.GetContact(i);
            float v=Mathf.Abs(Vector3.Dot(hit.relativeVelocity,contact.normal));
            if(v>normalSpeed){normalSpeed=v;strongest=contact;}
        }
        float deltaV=Mathf.Min(normalSpeed,hit.impulse.magnitude/Body.mass);
        // Damage follows the speed lost to a mount that shears during this contact.
        // A post that shears may already be hidden by the time this contact arrives.
        var mount=hit.collider.GetComponentInParent<IShearingMount>(true);
        if(mount!=null&&normalSpeed>=mount.Threshold)deltaV=Mathf.Min(deltaV,normalSpeed-mount.ResidualSpeed(normalSpeed,Body.mass));
        if(deltaV>3.5f||mount!=null&&normalSpeed>mount.Threshold)crashTime=Time.time;
        if(deltaV>=CareerEconomy.CargoForgiveDv&&!Away)
        {
            bool responsible=careerEntrySpeed>2.5f;
            uint basis=(uint)Mathf.Clamp(Mathf.RoundToInt(CareerEconomy.CargoImpactBasis(deltaV)*100),0,1000000);
            if(responsible)
            {
                collision++;
                lastImpact=(byte)Mathf.Clamp(Mathf.RoundToInt(deltaV),0,100);
                cargoImpactBasis=unchecked(cargoImpactBasis+basis);
            }
            else cargoBumpBasis=unchecked(cargoBumpBasis+basis);
            var career=FindAnyObjectByType<DriverCareer>();
            if(career&&career.Active)career.ReportImpact(career.owner,strongest.point,deltaV,responsible);
        }
        if(deltaV<1.25f)return;
        float impact=Mathf.InverseLerp(1.25f,18,deltaV);
        sound.Impact(impact);
        impactSpring.Bump(-48*impact);if(!Away)Feel?.Play(CityFeel.Cue.Crash,impact);
        if(deltaV<=2.5f)return;
        // Energy absorbed per unit mass scales with the square of normal delta-v.
        float energy=.205f*(deltaV*deltaV-6.25f);
        var other=hit.rigidbody?hit.rigidbody.GetComponent<VehicleWear>():null;
        Vector3 away=Vector3.zero;
        if(SuperImpactEnabled&&!Away&&!Stored&&Condition>0&&Session.Foot.Mode==DriverMode.Driving&&
           normalSpeed>=SuperImpactContactSpeed&&deltaV>=SuperImpactDeltaV&&Mathf.Abs(strongest.normal.y)<.6f){
            var outward=Vector3.ProjectOnPlane(-strongest.normal,Vector3.up).normalized;
            if(SuperImpactApproach(ApproachVelocity,outward))away=outward;
        }
        if(other&&other.Traffic)
            other.Traffic.CollisionAt(other.Slot,strongest.point,strongest.normal,energy,away);
        else if(away!=Vector3.zero){
            if(other&&Session.Link.Peer&&other==Session.Link.Peer.Wear)Session.Link.ReportPeerSuperImpact(energy);
            else if(!hit.rigidbody)Session.Traffic.HitParkedProxy(hit.collider.transform,strongest.point,strongest.normal,energy,away);
        }
        if(Immune||Condition<=0)return;
        float loss=Mathf.Min(energy,Condition);
        Condition-=loss;LastDamage=loss;DamageTime=Time.time;
        Wear.Impact(strongest.point,strongest.normal,loss,Condition);
        if(deltaV>=8f&&!Away&&Condition>0){
            var career=FindAnyObjectByType<DriverCareer>();
            if(career)career.FareImpact(this);
        }
    }
    internal bool ReceiveSuperImpact(Vector3 away,int strength,Vector3 attackerPosition){
        if(Away||Stored||Body.isKinematic||Time.fixedTime<nextSuperImpact||
           Session.Foot.Mode!=DriverMode.Driving)return false;
        nextSuperImpact=Time.fixedTime+1.5f;
        var launch=SuperImpactVelocity(away,strength);
        if(strength>0){
            var contact=chassis.ClosestPoint(attackerPosition+Vector3.up*.65f);
            Body.angularVelocity=SuperImpactSpin(Body,contact,launch);
        }
        Body.linearVelocity=launch;
        return true;
    }
    void OnDestroy(){EndMouseLook();model?.Dispose();Time.timeScale=1;AudioListener.pause=false;}
}
