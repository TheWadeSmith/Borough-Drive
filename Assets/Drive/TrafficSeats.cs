using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.AI;

internal static class TrafficSeatCode
{
    const int Passenger=1<<8;
    internal static ushort Encode(int slot,bool ride)=>(ushort)((slot+1)|(ride?Passenger:0));
    internal static int Slot(ushort code)=>(code&~Passenger)-1;
    internal static bool IsRide(ushort code)=>(code&Passenger)!=0;
    internal static bool IsTheft(ushort code)=>code!=0&&!IsRide(code);
    internal static bool Valid(ushort code)=>code==0||(uint)Slot(code)<StreetTraffic.Slots;
}

public struct ParkedCar
{
    public bool valid,abandoned;
    public Vector3 position;
    public float yaw,condition;
    public byte model,paint;
    public ulong spatter;
    public uint wear;

    public void Write(BinaryWriter w){
        w.Write(position.x);w.Write(position.y);w.Write(position.z);w.Write(yaw);
        w.Write(condition);w.Write(model);w.Write(paint);w.Write(spatter);w.Write(wear);w.Write(abandoned);
    }
    public static bool Read(BinaryReader r,int end,out ParkedCar car,DistrictData map=null){
        car=default;if(end-r.BaseStream.Position<35)return false;
        car=new ParkedCar{valid=true,position=new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle()),
            yaw=r.ReadSingle(),condition=r.ReadSingle(),model=r.ReadByte(),paint=r.ReadByte(),spatter=r.ReadUInt64(),wear=r.ReadUInt32(),abandoned=r.ReadBoolean()};
        return Mathf.Abs(car.position.x)<(map!=null?Mathf.Max(900,map.WorldX+100):900)&&Mathf.Abs(car.position.z)<(map!=null?Mathf.Max(800,map.WorldZ+100):800)&&Mathf.Abs(car.position.y)<(map?.HasTown==true?12000:800)&&
            Mathf.Abs(car.yaw)<=361&&car.condition>=0&&car.condition<=100&&car.model<DriveCar.Models.Length&&car.paint<CoupeBody.PaintNames.Length&&VehicleWear.Valid(car.wear);
    }
}

public sealed partial class StreetTraffic
{
    ushort ack;
    ushort granted;
    ParkedCar grantedCar;
    int reserved=-1;
    float reservationEnds;
    public int Ejections {get;private set;}
    const byte SuperImpactAxisFlag=128,ParkedProxyAxisFlag=64;
    readonly Queue<(byte slot,byte revision,Vector3 point,byte axis,byte loss)> impacts=new();
    public bool HasCollision=>impacts.Count>0;
    public void CollisionAt(byte slot,Vector3 point,Vector3 normal,float loss,Vector3 launchDirection=default){
        var c=cars[slot];var wear=c.wear;
        if(!Watching){
            if(launchDirection!=Vector3.zero)LaunchTraffic(slot,launchDirection,loss,point);
            wear.Impact(point,normal,loss,Mathf.Max(0,wear.Condition-loss));return;
        }
        if(!session.Link.Together||impacts.Count>=Capacity)return;
        QueueCollision(slot,c.revision,c.body.transform,point,normal,loss,launchDirection!=Vector3.zero?SuperImpactAxisFlag:(byte)0);
    }
    void QueueCollision(byte slot,byte revision,Transform target,Vector3 point,Vector3 normal,float loss,byte flags){
        var n=target.InverseTransformDirection(normal);
        byte axis=(byte)(Mathf.Abs(n.y)>.8f?2:Mathf.Abs(n.x)>Mathf.Abs(n.z)?1:0);
        impacts.Enqueue((slot,revision,target.InverseTransformPoint(point),(byte)(axis|flags),(byte)Mathf.Clamp(Mathf.RoundToInt(loss),1,100)));
    }
    internal void HitParkedProxy(Transform target,Vector3 point,Vector3 normal,float loss,Vector3 away){
        var fleet=session.ParkedFleet;
        if(!fleet||!fleet.TryImpactProxy(target,out int record))return;
        if(Watching){
            if(session.Link.Together&&impacts.Count<Capacity&&record<=ushort.MaxValue)
                QueueCollision((byte)(record&255),(byte)(record>>8),target,point,normal,loss,SuperImpactAxisFlag|ParkedProxyAxisFlag);
            return;
        }
        int id=PromoteImpactLot(fleet,record,point);
        if(id>=0)CollisionAt((byte)id,point,normal,loss,away);
    }
    public void WriteCollision(BinaryWriter w){
        if(!HasCollision)return;
        var h=impacts.Dequeue();w.Write(h.slot);w.Write(h.revision);
        w.Write(h.point.x);w.Write(h.point.y);w.Write(h.point.z);w.Write(h.axis);w.Write(h.loss);
    }
    public void ReadCollision(BinaryReader r,Vector3 guest){
        byte slot=r.ReadByte(),revision=r.ReadByte();
        var local=new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());byte axis=r.ReadByte(),loss=r.ReadByte();
        bool launch=(axis&SuperImpactAxisFlag)!=0,proxy=(axis&ParkedProxyAxisFlag)!=0;
        axis&=unchecked((byte)~(SuperImpactAxisFlag|ParkedProxyAxisFlag));
        if(axis>2||loss>100||!(local.sqrMagnitude<16))return;
        Transform tr;
        int record=slot|(revision<<8);
        var fleet=session.ParkedFleet;
        if(proxy){
            // For a static proxy, the two identity bytes instead carry the fleet record ID.
            if(!launch||!fleet||!(tr=fleet.ImpactProxy(record)))return;
        }else{
            if(slot>=Count||!cars[slot].Active||cars[slot].revision!=revision)return;
            tr=cars[slot].body.transform;
        }
        Vector3 point=tr.TransformPoint(local);
        if((guest-point).sqrMagnitude>64)return;
        Vector3 normal=axis==0?tr.forward:axis==1?tr.right:tr.up;
        Vector3 away=Vector3.zero;
        if(launch&&axis!=2&&loss>=6&&session.SuperImpactAllowed){
            float face=axis==0?local.z:local.x;
            var outward=Vector3.ProjectOnPlane(face>0?-normal:normal,Vector3.up).normalized;
            if(Mathf.Abs(face)>.55f&&Vector3.Dot(guest-point,outward)<.6f&&session.Link.PeerSuperImpactApproach(outward))
                away=outward;
        }
        if(proxy){
            if(away==Vector3.zero)return;
            int id=fleet.LiveSlot(record);
            if(id>=0&&(cars[id].body.position-tr.position).sqrMagnitude>16)return;
            id=PromoteImpactLot(fleet,record,point);
            if(id<0)return;
            slot=(byte)id;
        }
        CollisionAt(slot,point,normal,loss,away);
        // This host-validated guest damage report carries the player's absorbed impact energy.
        if(axis!=2&&loss>=12)ObserveCabinImpact(slot);
    }
    public void ResetGuestRequests(){ack=0;granted=0;reserved=-1;impacts.Clear();}
    public void ResumeSolo(){ResetGuestRequests();SetDensity(PopulationScale.Traffic,false);}
    public Transform VehicleTransform(int id)=>id>=0&&id<Count&&cars[id].Active?cars[id].body.transform:null;
    public bool OwnsBody(Rigidbody body){
        for(int i=0;i<Count;i++)if(body && cars[i].body==body)return true;
        return false;
    }
    public void SetPassengerDoor(int id,float amount){
        if(id>=0&&id<Count&&cars[id].parkedVisual!=null)cars[id].parkedVisual.passengerDoor.localRotation=Quaternion.Euler(0,-65*amount,0);
    }
    public int PaintAt(int id)=>Parked(id)?cars[id].parked.paint:TrafficBody.Paint(id,session.Location.key);
    public int ModelAt(int id)=>Parked(id)?cars[id].parked.model:TrafficBody.Model(id,session.Location.key);
    public float SpeedAt(int id)=>id>=0&&id<Count&&cars[id].Active?Mathf.Max(cars[id].speed,cars[id].body.isKinematic?0:cars[id].body.linearVelocity.magnitude):0;
    public bool Parked(int id)=>id>=0&&id<Count&&cars[id].parked.valid;
    public byte Revision(int id)=>cars[id].revision;

    bool IsRidden(int id)=>session.Foot.Ride==id+2||
        (session.Link.Together&&session.Link.Friend.ride==id+2)||
        (id==reserved&&Time.time<reservationEnds);
    bool ShouldWaitAtDoor(int id){
        var car=cars[id];
        bool Waiting(DriverMode mode,byte ride,bool stop,Vector3 pos){
            if(ride==id+2)return mode!=DriverMode.Passenger||stop;
            if(mode!=DriverMode.Walking)return false;
            Vector3 local=car.body.transform.InverseTransformPoint(pos);
            return Mathf.Abs(local.y)<1.7f&&Mathf.Abs(local.x)<2.75f&&Mathf.Abs(local.z)<2.1f;
        }
        var f=session.Foot;
        if(Waiting(f.Mode,f.Ride,f.StopRequested,f.Position))return true;
        if(id==reserved&&Time.time<reservationEnds)return true;
        var peer=session.Link.Friend;
        return session.Link.Together&&Waiting(peer.mode,peer.ride,peer.requestStop,peer.position);
    }
    public int ClosestDoor(Vector3 feet,int side,float maxDistance){
        float best=maxDistance*maxDistance;int result=-1;
        for(int i=0;i<Count;i++){
            if(!cars[i].Active)continue;
            var tr=cars[i].body.transform;
            Vector3 door=tr.TransformPoint(CityFleet.Road(ModelAt(i)).Entry(side));
            float delta=(feet-door).sqrMagnitude;
            if(delta>=best||tr.InverseTransformPoint(feet).x*side<.45f||
               Physics.Linecast(feet+Vector3.up,door+Vector3.up,1|(1<<11),QueryTriggerInteraction.Ignore))continue;
            result=i;best=delta;
        }
        return result;
    }
    public void ProcessGuest(DriveLink.Snapshot peer){
        var d=peer.driver;
        if(d.ticket==ack||d.request==0)return;
        ack=d.ticket;granted=0;
        if(d.mode!=DriverMode.Walking||session.Foot.PeerHealth<=0)return;
        var old=new ParkedCar{valid=!d.carStored,position=peer.position,yaw=peer.rotation.eulerAngles.y,condition=peer.health,
            model=d.model,paint=(byte)peer.paint,spatter=peer.spatter,wear=peer.wear};
        granted=Resolve(d.request,d.vehicleRevision,d.position,old,false,out grantedCar);
    }
    public ushort LocalRequest(ushort code,byte revision,Vector3 feet,out ParkedCar acquired){
        var c=session.Car;
        var old=new ParkedCar{valid=!c.Stored,position=c.transform.position,yaw=c.transform.eulerAngles.y,condition=c.Condition,
            model=(byte)c.ModelType,paint=(byte)c.PaintIndex,spatter=c.Spatter.Packed,wear=c.Wear.State};
        return Resolve(code,revision,feet,old,true,out acquired);
    }
    ushort Resolve(ushort code,byte revision,Vector3 feet,ParkedCar old,bool local,out ParkedCar acquired){
        acquired=default;
        int id=TrafficSeatCode.Slot(code);bool ride=TrafficSeatCode.IsRide(code);
        if(id<0||id>=Count||!cars[id].Active||cars[id].revision!=revision||SpeedAt(id)>1.4f||IsRidden(id)||cars[id].wantsOut)return 0;
        if(ClosestDoor(feet,ride?1:-1,2.65f)!=id)return 0;
        if(ride){
            reserved=id;reservationEnds=Time.time+1.6f;cars[id].speed=0;return code;
        }
        if(local?(session.Link.Together&&session.Link.Friend.ride==1):session.Foot.Ride==1)return 0;
        var c=cars[id];var tr=c.body.transform;bool npc=!c.parked.valid;
        acquired=npc?new ParkedCar{valid=true,position=tr.position,yaw=tr.eulerAngles.y,condition=c.wear.Condition,wear=c.wear.State,
            model=(byte)TrafficBody.Model(id,session.Location.key),paint=(byte)(TrafficBody.Paint(id,session.Location.key))}:CurrentParked(c);
        if(npc&&!c.officerOutside)BeginEjection(id,tr.position,tr.rotation,true);
        byte next=(byte)(c.revision==255?1:c.revision+1);
        // Revision 1 signals a visible NPC exit. A peer may still be awaiting the career snapshot.
        if(npc&&c.officerOutside)next=2;
        if(id>=Capacity)LotTaken(id,old.valid);
        if(old.valid)Park(id,old,next);else Retire(id);
        return code;
    }
    static ParkedCar CurrentParked(Vehicle c){
        var state=c.parked;state.wear=c.wear.State;
        if((state.wear>>20)!=(c.parked.wear>>20))state.condition=c.wear.Condition;
        return state;
    }
    void Retire(int id){
        var c=cars[id];c.responding=false;
        ReleaseLot(id);
        if(c.parked.valid)Unpark(id);
        c.revision=0;c.wear.SetState(0);c.netPose=false;
        Enable(c,false);
        if(id<Capacity){populatePending=true;nextPopulate=Time.unscaledTime+.5f;}
    }
    void Unpark(int id){
        var c=cars[id];c.responding=false;c.parkedVisual?.Dispose();c.parkedVisual=null;c.parked=default;c.render.enabled=true;
        TrafficBody.FitCollider(c.hull,TrafficBody.Model(id,session.Location.key));c.body.mass=DriveCar.TrafficMass(TrafficBody.Model(id,session.Location.key));
        c.wear.Bind(TrafficBody.Model(id,session.Location.key),null,c.render);
    }
    void Park(int id,ParkedCar car,byte revision){
        var c=cars[id];
        bool sawDriverExit=Watching&&Received>0&&c.Active&&!c.parked.valid&&revision==1;
        if(sawDriverExit)
            BeginEjection(id,c.body.position,c.body.rotation,false,car.abandoned);
        if(c.occupant)c.occupant.gameObject.SetActive(false);
        c.officerOutside=false;c.responding=false;c.speed=c.target=0;c.revision=revision;c.parked=car;c.render.enabled=false;
        ResetRoadLamps(c);
        TrafficBody.FitCollider(c.hull,car.model);c.body.mass=DriveCar.TrafficMass(car.model);
        c.parkedVisual?.Dispose();c.parkedVisual=new CoupeBody(c.body.transform,car.model);
        c.parkedVisual.SetPaint(car.paint);c.parkedVisual.Spatter.Apply(car.spatter);
        c.wear.Bind(car.model,c.parkedVisual);c.wear.SetState(car.wear,sawDriverExit&&car.abandoned);
        for(int wheel=0;wheel<4;wheel++)c.parkedVisual.wheels[wheel].localPosition=
            CityFleet.Road(car.model).wheelCenters[wheel];
        Place(c,car.position,ParkedRotation(id,car));
    }
    void Abandon(int id,Vehicle c){
        var tr=c.body.transform;
        if(!c.officerOutside)BeginEjection(id,tr.position,tr.rotation,true,true);
        Park(id,AbandonedHere(id,c),(byte)(c.officerOutside?2:1));
    }
    // A cruiser whose officer went down on foot stays where it stopped, empty. Revision 2 means
    // nobody climbs out, so the guest skips the driver-exit animation.
    internal void LeaveCruiser(int id){
        if(Watching||!PatrolAvailable(id))return;
        Park(id,AbandonedHere(id,cars[id]),2);
    }
    ParkedCar AbandonedHere(int id,Vehicle c){
        var tr=c.body.transform;
        return new ParkedCar{valid=true,abandoned=true,position=tr.position,yaw=tr.eulerAngles.y,model=(byte)ModelAt(id),
            paint=(byte)PaintAt(id),condition=c.wear.Condition,wear=c.wear.State};
    }
    void BeginEjection(int id,Vector3 pos,Quaternion rotation,bool authority,bool fleeing=false){
        Ejections++;
        if((session.PlayerPosition-pos).sqrMagnitude<120*120||authority)
            StartCoroutine(Dismount(id,pos,rotation,authority,fleeing));
    }
    IEnumerator Dismount(int id,Vector3 pos,Quaternion rot,bool authority,bool fleeing){
        Vector3 seat=pos+rot*CoupeBody.SeatAnchor(TrafficBody.Model(id,session.Location.key),-1);
        Vector3 target=pos+rot*CityFleet.Road(TrafficBody.Model(id,session.Location.key)).entry-rot*Vector3.forward*.45f;
        bool onNav=NavMesh.SamplePosition(target,out var ground,2,PedestrianCrowd.ReturnMask);
        if(onNav)target=ground.position;
        else if(!fleeing)yield break;
        else target.y=session.Map.ground.Height(target.x,target.z);
        var actor=new GameObject("Exiting traffic driver").transform;actor.SetParent(transform,false);
        actor.SetPositionAndRotation(seat,rot);
        int outfit=DriverOutfit(id);
        bool officer=TrafficBody.PatrolDriver(id);
        var rig=new WalkerRig(actor,session.Crowd.Outfits[outfit]);
        if(officer)rig.SetOfficerUniform(true);
        for(float t=0;t<1;t+=Time.deltaTime/.76f){
            float blend=Mathf.SmoothStep(0,1,t);actor.position=Vector3.Lerp(seat,target,blend);
            actor.rotation=rot*Quaternion.Euler(0,-95*blend,0);rig.Boarding(1-blend,Mathf.Sin(t*Mathf.PI));yield return null;
        }
        if(fleeing){
            // Show the driver sprinting away even in districts with the crowd turned off.
            Vector3 away=(target-pos).normalized;
            var end=target+away*8;
            if(onNav&&NavMesh.Raycast(target,end,out var obstacle,PedestrianCrowd.ReturnMask))end=obstacle.position;
            if(Physics.SphereCast(target+Vector3.up,.25f,away,out var solid,Vector3.Distance(target,end),1|(1<<2)|(1<<11),QueryTriggerInteraction.Ignore))
                end=target+away*Mathf.Max(0,solid.distance-.3f);
            float length=Vector3.Distance(target,end);
            if(length>.1f){
                actor.rotation=Quaternion.LookRotation(away);
                for(float d=0;d<length;d+=Time.deltaTime*4.1f){
                    var at=Vector3.Lerp(target,end,d/length);
                    if(Physics.Raycast(at+Vector3.up,Vector3.down,out var floor,3,1,QueryTriggerInteraction.Ignore))at.y=floor.point.y;
                    actor.position=at;rig.Walk(d*2*Mathf.PI/WalkerRig.Stride(4.1f),4.1f,0);yield return null;
                }
                target=actor.position;
            }
        }
        if(authority)session.Crowd.ReleaseDriver(target,actor.eulerAngles.y,outfit,pos,fleeing,officer);
        Destroy(actor.gameObject);
    }
}

