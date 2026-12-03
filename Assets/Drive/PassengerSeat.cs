using UnityEngine;
using UnityEngine.InputSystem;

public sealed partial class FootDriver
{
    public byte Ride {get;private set;}
    public bool StopRequested {get;private set;}
    public float TravelSpeed=>Mode==DriverMode.Passenger?RideSpeed:Mode==DriverMode.Driving?session.Car.Speed:Speed;
    public string RideName=>Ride==1?"Friend’s car":"Street traffic";
    public static Vector3 PassengerSeat(Transform tr,int model)=>tr.TransformPoint(CoupeBody.SeatAnchor(model,1));
    int CurrentModel=>Ride==0?session.Car.ModelType:Ride==1?session.Link.Peer.ModelType:session.Traffic.ModelAt(Ride-2);
    Transform RideVehicle=>Ride==1?(session.Link.Peer?session.Link.Peer.transform:null):
        Ride>=2?session.Traffic.VehicleTransform(Ride-2):null;
    float RideSpeed=>Ride==1?(session.Link.Peer?session.Link.Peer.Velocity.magnitude:0):session.Traffic.SpeedAt(Ride-2);
    ushort ticket;
    ushort request;byte requestedRevision;
    bool cabinView;
    public bool InsideCabin=>Mode==DriverMode.Passenger?cabinView:Mode==DriverMode.Driving&&session.Car.View==1;
    DriverCockpit sharedCabin;

    void Cabin(bool show){
        if(!show){
            if(sharedCabin!=null){sharedCabin.root.SetParent(transform,false);sharedCabin.root.gameObject.SetActive(false);}
            return;
        }
        var vehicle=RideVehicle;
        if(!vehicle)return;
        sharedCabin??=new DriverCockpit(transform);
        sharedCabin.root.SetParent(vehicle,false);sharedCabin.root.localRotation=Quaternion.identity;
        sharedCabin.FitModel(CurrentModel);
        sharedCabin.root.gameObject.SetActive(true);
        // Both the peer driver and the traffic driver's original rig are mounted to this vehicle.

    }
    float seatLook,seatPitch;
    Transform CurrentVehicle=>Ride==0?session.Car.transform:RideVehicle;
    Vector3 CurrentSeat=>Ride==0?Seat:PassengerSeat(RideVehicle,CurrentModel);

    bool DoorClose(Transform tr,int side,float range=2.1f){
        if(!tr||tr.InverseTransformPoint(actor.position).x*side<.38f)return false;
        var door=tr.TransformPoint(CityFleet.Road(tr==session.Car.transform?session.Car.ModelType:session.Link.Peer.ModelType).Entry(side));
        return (actor.position-door).sqrMagnitude<range*range&&
            !Physics.Linecast(actor.position+Vector3.up,door+Vector3.up,1|(1<<11),QueryTriggerInteraction.Ignore);
    }
    bool FindExit(Transform tr,int side,out Vector3 site){
        site=default;if(!tr||Vector3.Dot(tr.up,Vector3.up)<.65f)return false;
        var entry=CityFleet.Road(CurrentModel).Entry(side);
        Vector3 door=tr.TransformPoint(new Vector3(side*(Mathf.Abs(entry.x)-.39f),.75f,entry.z));
        foreach(float along in new[]{-.18f,-.55f,.26f,-.85f}){
            var guess=tr.TransformPoint(entry+new Vector3(side*.17f,0,along));
            if(!Floor(guess,out var foot)||!Free(foot))continue;
            var path=foot+Vector3.up*.73f-door;
            if(Physics.SphereCast(door,.14f,path.normalized,out _,path.magnitude,1|(1<<11),QueryTriggerInteraction.Ignore))continue;
            site=foot;return true;
        }
        return false;
    }
    bool GetOut(){
        if(Ride==0?session.Car.Speed>.95f:RideSpeed>1.1f){
            if(Ride>=2){StopRequested=true;Show("Stop requested · use the door when stopped");}
            else Show("Wait for the car to stop");return false;
        }
        var tr=CurrentVehicle;
        if(!FindExit(tr,Ride==0?-1:1,out exitSite)){Show("Door blocked · move to a clear spot");return false;}
        actor.SetParent(transform,true);Cabin(false);EnsureRig();actor.SetPositionAndRotation(CurrentSeat,tr.rotation);rig.Upright();rig.Visible(true);
        controller.enabled=false;transition=0;Mode=DriverMode.Exiting;yaw=tr.eulerAngles.y;pitch=6;
        session.Car.SetAway(true);return true;
    }
    public bool PassengerInteract(){
        if(Health<=0||session.Car.Paused||session.Car.MapOpen)return false;
        if(Mode==DriverMode.Passenger)return GetOut();
        if(Mode!=DriverMode.Walking||request!=0)return false;
        var peer=session.Link.Peer;
        if(peer&&!session.Link.Friend.carStored&&DoorClose(peer.transform,1)){
            if(peer.Velocity.magnitude>1.1f){Show("Wait for your friend to stop");return false;}
            if(session.Link.Friend.ride==1){Show("Your friend is riding in your car");return false;}
            StartBoard(1);return true;
        }
        return RequestTraffic(true);
    }
    bool RequestTraffic(bool ride){
        int id=session.Traffic.ClosestDoor(actor.position,ride?1:-1,2.1f);
        if(id<0){Show(ride?"Walk to a front passenger door":"Walk to a driver door");return false;}
        if(session.Traffic.SpeedAt(id)>1.4f){Show("Wait for traffic to stop");return false;}
        request=TrafficSeatCode.Encode(id,ride);requestedRevision=session.Traffic.Revision(id);
        unchecked{ticket++;if(ticket==0)ticket++;}
        if(session.Link.IsGuest){Show("Waiting for the host");return true;}
        ushort result=session.Traffic.LocalRequest(request,requestedRevision,actor.position,out var car);
        Answer(ticket,result,car);return result!=0;
    }
    public void Answer(ushort reply,ushort code,ParkedCar collected){
        if(request==0||reply!=ticket)return;
        ushort wanted=request;request=0;
        if(code!=wanted){Show("Vehicle unavailable · check the seat and try again");return;}
        if(TrafficSeatCode.IsRide(code)){StartBoard((byte)(TrafficSeatCode.Slot(code)+2));return;}
        session.Car.CollectVehicle(collected);StartBoard(0);
    }
    void StartBoard(byte ride){
        Holster();
        Ride=ride;controller.enabled=false;EnsureRig();rig.Visible(true);rig.Upright();
        entryStart=CurrentVehicle.InverseTransformPoint(actor.position);
        transition=0;Mode=DriverMode.Entering;Speed=0;planarVelocity=Vector3.zero;
        StopRequested=false;seatLook=seatPitch=0;session.Car.SetAway(true);
    }
    void SetOpen(float amount){
        if(Ride==0)session.Car.SetDoor(amount);
        else if(Ride==1&&session.Link.Peer)session.Link.Peer.PassengerDoor(amount);
        else if(Ride>=2)session.Traffic.SetPassengerDoor(Ride-2,amount);
    }
    void SettlePassenger(){
        var tr=RideVehicle;if(!tr){ConnectionEnding();return;}
        Mode=DriverMode.Passenger;Seated=1;Speed=0;Door=0;SetOpen(0);
        actor.SetParent(tr,false);FitPassenger();rig.Visible(!cabinView);Cabin(cabinView);
    }
    void PassengerLook(){
        var mouse=Mouse.current;var k=Keyboard.current;var g=Gamepad.current;
        if(k?.cKey.wasPressedThisFrame==true||g?.buttonEast.wasPressedThisFrame==true){cabinView=!cabinView;rig.Visible(!cabinView);Cabin(cabinView);}
        Vector2 move=(g?.rightStick.ReadValue()??Vector2.zero)*Time.deltaTime*105;
        if(mouse?.rightButton.isPressed==true)move+=mouse.delta.ReadValue()*.14f;
        seatLook=Mathf.Clamp(seatLook+move.x,-130,130);seatPitch=Mathf.Clamp(seatPitch-move.y,-50,55);
    }
    void RideCamera(Camera cam){
        var tr=RideVehicle;if(!tr)return;
        if(cabinView&&sharedCabin!=null){
            float speed=RideSpeed;float steer=Ride==1?session.Link.LastVehicle.steer:0;
            sharedCabin.Tick(steer,speed*2.23694f,900+speed*100);
        }
        var rotation=tr.rotation*Quaternion.Euler(seatPitch+(cabinView?2:11),seatLook,0);
        var anchor=CoupeBody.SeatAnchor(CurrentModel,1);
        var driverEye=DriverCockpit.Eye(CurrentModel);
        var eye=tr.TransformPoint(new Vector3(anchor.x,driverEye.y,driverEye.z));
        if(cabinView){cam.nearClipPlane=.035f;cam.fieldOfView=70;cam.transform.SetPositionAndRotation(eye,rotation);return;}
        var pivot=tr.position+Vector3.up*1.52f;Vector3 offset=rotation*new Vector3(.65f,.25f,-5.7f);
        if(Physics.SphereCast(pivot,.12f,offset.normalized,out var hit,offset.magnitude,1,QueryTriggerInteraction.Ignore))
            offset=offset.normalized*Mathf.Max(.15f,hit.distance-.08f);
        cam.nearClipPlane=.10f;cam.fieldOfView=65;cam.transform.SetPositionAndRotation(pivot+offset,rotation);
    }
    int seatedModel=-1;
    void FitPassenger(){
        seatedModel=CurrentModel;actor.localPosition=CoupeBody.SeatAnchor(seatedModel,1);actor.localRotation=Quaternion.identity;
        rig.Boarding(1,0,seatedModel);
    }
    void LateUpdate(){
        if(!session||Mode!=DriverMode.Passenger)return;
        var tr=RideVehicle;
        if(!tr){ConnectionEnding();return;}
        if(seatedModel!=CurrentModel){FitPassenger();Cabin(cabinView);}
    }
    public void ConnectionEnding(){
        request=0;ticket=0;
        if(Ride==0)return;
        var tr=RideVehicle;
        bool clear=tr&&FindExit(tr,1,out exitSite);
        actor.SetParent(transform,true);Cabin(false);SetOpen(0);Ride=0;Door=0;Seated=0;StopRequested=false;cabinView=false;
        if(!clear){ResetToCar();return;}
        actor.position=exitSite;EnsureRig();rig.Visible(true);rig.Upright();Mode=DriverMode.Walking;
        session.Car.SetAway(true);controller.enabled=true;vertical=-2;Speed=0;planarVelocity=Vector3.zero;
    }
}

