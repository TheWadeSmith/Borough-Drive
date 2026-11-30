using UnityEngine;
using UnityEngine.InputSystem;

public sealed partial class FootDriver {
    internal CityAircraft Aircraft {get;private set;}
    Vector3 returnPoint;
    float orbitYaw,orbitPitch,lastOrbit;
    internal string SpawnAircraft(int type){
        if(type<0||type>=CityFleet.AircraftNames.Length)return "Unknown aircraft.";
        if(Health==0||request!=0||Mode!=DriverMode.Driving&&Mode!=DriverMode.Walking)return "Finish your current action before requesting an aircraft.";
        bool street=CityAircraft.StreetPlane(type);
        if(session.Car.Speed>1.2f&&!Out)return street?"Stop the car before requesting a plane.":"Stop the car to transfer to the airstrip.";
        if(!street&&session.Link.Together&&session.Link.Friend.ride==1)return "Let your passenger out before transferring.";
        if(!CityAircraft.Locate(session.Map,Position,type,session.Link.IsGuest,out var center,out var direction,Heading))return street?"No clear street nearby for this plane. Try a wider, quieter road.":"There is no clear airstrip of that size in this area.";
        if(!street&&(Aircraft==null||CityAircraft.StreetPlane(Aircraft.Type)||Mode==DriverMode.Driving||Vector3.Distance(actor.position,Aircraft.Door)>10))
            returnPoint=Out?Position:session.Car.transform.TransformPoint(CityFleet.Road(session.Car.ModelType).entry);
        var old=Aircraft;Aircraft=new CityAircraft(transform,session.Map,type,center,direction);old?.Dispose();
        Physics.SyncTransforms();
        if(street){
            string note=CityFleet.AircraftNames[type]+" on street · "+Mathf.RoundToInt(Vector3.Distance(Position,center))+" m";
            session.GetComponent<DriveHud>()?.StreetPlaneNotice(note);return note;
        }
        StandAt(Aircraft.Door);
        return (session.Car.PadActive?BoroughPad.West+" to board ":"F to board ")+CityFleet.AircraftNames[type]+". "+(session.Car.PadActive?BoroughPad.East:"B")+" beside the aircraft returns you to the street.";
    }
    void StandAt(Vector3 p){
        Holster();controller.enabled=false;actor.SetParent(transform,true);actor.position=p+Vector3.up*.07f;
        rig?.Upright();EnsureRig();rig.Visible(true);Mode=DriverMode.Walking;Ride=0;Seated=0;Door=0;
        Speed=0;vertical=-1.8f;planarVelocity=Vector3.zero;session.Car.SetAway(true);
        controller.enabled=true;yaw=actor.eulerAngles.y;pitch=6;
    }
    void ReturnFromStrip(){
        for(int ring=0;ring<=3;ring++)for(int side=0;side<(ring==0?1:8);side++){
            var at=returnPoint+Quaternion.Euler(0,45*side,0)*Vector3.forward*(ring*.9f);
            if(Floor(at,out var foot)&&Free(foot)){StandAt(foot);return;}
        }
        Show("The street transfer point is blocked.");
    }
    bool BoardAircraft(){
        if(Aircraft==null||Mode!=DriverMode.Walking||(actor.position-Aircraft.Door).sqrMagnitude>11)return false;
        Holster();EnsureRig();controller.enabled=false;personalSpace.enabled=false;Mode=DriverMode.Flying;Seated=1;Speed=0;
        actor.SetParent(Aircraft.hull,false);actor.localPosition=Aircraft.PilotSeat;actor.localRotation=Quaternion.identity;
        orbitYaw=orbitPitch=0;lastOrbit=0;rig.Boarding(1,0);rig.Visible(true);return true;
    }
    static readonly float[] ExitDistances={1.8f,2.4f,3.2f,4.2f};
    static readonly float[] ExitSides={-1,1};
    bool ExitAircraft(){
        if(!Aircraft.Grounded||Aircraft.Speed>1){Show("Land and stop before exiting.");return false;}
        var hull=Aircraft.hull;
        foreach(float distance in ExitDistances)foreach(float side in ExitSides){
            var p=hull.TransformPoint(new Vector3(side*distance,0,Aircraft.PilotSeat.z));
            if(!Physics.Raycast(p+Vector3.up*2,Vector3.down,out var hit,4.5f,1,QueryTriggerInteraction.Ignore)||hit.normal.y<.72f)continue;
            Vector3 foot=hit.point+Vector3.up*.045f;
            if(!Free(foot))continue;
            Aircraft.Park();StandAt(foot);return true;
        }
        Show("No clear footing beside the aircraft. Taxi to a clear surface.");return false;
    }
    void Fly(Keyboard k){
        var pad=DriveSmoke.CheckPad??(Application.isFocused?Gamepad.current:null);
        var stick=pad?.leftStick.ReadValue()??Vector2.zero;
        float Axis(bool plus,bool minus)=>(plus?1:0)-(minus?1:0);
        bool heli=Aircraft.Type==CityAircraft.Helicopter;
        float ws=Axis(k?.wKey.isPressed==true,k?.sKey.isPressed==true);
        float ad=Axis(k?.dKey.isPressed==true,k?.aKey.isPressed==true);
        float altitude=Axis(k?.spaceKey.isPressed==true,k?.leftCtrlKey.isPressed==true);
        float trim=Axis(k?.eKey.isPressed==true,k?.qKey.isPressed==true);
        float power=(pad?.rightTrigger.ReadValue()??0)-(pad?.leftTrigger.ReadValue()??0)+(heli?altitude:ws);
        float bank=stick.x+(heli?trim:ad);
        float elevator=-stick.y+(heli?-ws:altitude);
        if(!heli)elevator+=Axis(k?.upArrowKey.isPressed==true,k?.downArrowKey.isPressed==true);
        float rudder=Axis(pad?.rightShoulder.isPressed==true,pad?.leftShoulder.isPressed==true)+(heli?ad:trim);
        if(!heli&&altitude<0&&ws==0&&Aircraft.Throttle>.37f)power=-.72f;
        bool brake=pad?.buttonSouth.isPressed==true||k?.leftShiftKey.isPressed==true||(!heli&&Aircraft.Grounded&&ws<0);
        float dt=Mathf.Min(Time.deltaTime,.08f);
        Aircraft.Step(dt,Mathf.Clamp(power,-1,1),Mathf.Clamp(bank,-1,1),Mathf.Clamp(elevator,-1,1),rudder,brake);
        var look=pad?.rightStick.ReadValue()??Vector2.zero;
        var mouse=Mouse.current;
        Vector2 drag=Application.isFocused&&mouse?.rightButton.isPressed==true?mouse.delta.ReadValue()*.12f:Vector2.zero;
        if(look.sqrMagnitude>.005f||drag.sqrMagnitude>.001f){
            orbitYaw=Mathf.DeltaAngle(0,orbitYaw+look.x*115*dt+drag.x);
            orbitPitch=Mathf.Clamp(orbitPitch-look.y*70*dt-drag.y,-18,55);
            lastOrbit=Time.time;
        }else if(Time.time-lastOrbit>1.3f){
            orbitYaw=Mathf.MoveTowardsAngle(orbitYaw,0,dt*95);
            orbitPitch=Mathf.MoveTowards(orbitPitch,0,dt*55);
        }
    }
    void FlightCamera(Camera cam){
        var hull=Aircraft.hull;var facing=Quaternion.Euler(0,hull.eulerAngles.y,0);
        var orbit=Quaternion.Euler(orbitPitch,hull.eulerAngles.y+orbitYaw,0);
        Vector3 target=hull.position+Vector3.up*1.5f;
        var position=target+orbit*new Vector3(0,3.6f,-14);
        cam.nearClipPlane=.15f;cam.fieldOfView=65;
        cam.transform.SetPositionAndRotation(position,Quaternion.LookRotation(target+facing*Vector3.forward*2-position));
    }
}
