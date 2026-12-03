using System.IO;
using UnityEngine;

public enum DriverMode:byte { Driving,Exiting,Walking,Entering,Passenger,Flying }

public struct DriverPresence
{
    public const int Size=95;
    public DriverMode mode;
    public Vector3 position,aim,shotEnd;
    public float yaw,speed,seated,door,shield,peerShield,jumpPose;
    public byte model,hp,peerHp;
    public FootDriver.Weapon weapon;
    public byte guestCarBlasts,parries;
    public bool katana;
    public byte swings;
    public bool carStored,horn,crash,requestStop,aiming,charging,holstered;
    // ride: 0 walking/driving, 1 friend's car, 2+ traffic slot. request: 1+ slot, bit 8 requests a ride.
    public byte ride,vehicleRevision;public ushort request;
    public byte impact;public ushort collision,ticket,damageEpoch,hitEpoch,hitTotal;
    public ushort shots,revives;
    public uint cargoEpoch,cargoImpactBasis,cargoBumpBasis;
    public void Write(BinaryWriter w){
        w.Write((byte)mode);w.Write(position.x);w.Write(position.y);w.Write(position.z);w.Write(yaw);w.Write(speed);
        // Walking has no seat animation. Reuse its pose byte without changing the packet layout.
        w.Write((byte)Mathf.RoundToInt(Mathf.Clamp01(mode==DriverMode.Walking?jumpPose:seated)*255));w.Write((byte)Mathf.RoundToInt(Mathf.Clamp01(door)*255));
        w.Write(aim.x);w.Write(aim.y);w.Write(aim.z);w.Write(shotEnd.x);w.Write(shotEnd.y);w.Write(shotEnd.z);w.Write(shots);w.Write(revives);
        w.Write(model);w.Write(horn);w.Write(hp);w.Write(peerHp);w.Write(shield);w.Write(peerShield);w.Write(ride);w.Write(request);w.Write(vehicleRevision);w.Write(ticket);w.Write((byte)((requestStop?1:0)|(crash?2:0)|(aiming?4:0)|(charging?8:0)|(holstered?16:0)|(katana?32:0)|((swings&3)<<6)));w.Write((byte)weapon);w.Write(guestCarBlasts);w.Write(carStored);w.Write(parries);w.Write(damageEpoch);w.Write(hitEpoch);w.Write(hitTotal);w.Write(collision);w.Write(impact);w.Write(cargoEpoch);w.Write(cargoImpactBasis);w.Write(cargoBumpBasis);
    }
    public static DriverPresence Read(BinaryReader r){
        var state=new DriverPresence{
        mode=(DriverMode)r.ReadByte(),position=new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle()),yaw=r.ReadSingle(),speed=r.ReadSingle(),
        seated=r.ReadByte()/255f,door=r.ReadByte()/255f,aim=new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle()),
        shotEnd=new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle()),shots=r.ReadUInt16(),revives=r.ReadUInt16(),model=r.ReadByte(),horn=r.ReadBoolean(),hp=r.ReadByte(),peerHp=r.ReadByte(),shield=r.ReadSingle(),peerShield=r.ReadSingle(),ride=r.ReadByte(),request=r.ReadUInt16(),vehicleRevision=r.ReadByte(),ticket=r.ReadUInt16()
        };
        if(state.mode==DriverMode.Walking){state.jumpPose=state.seated;state.seated=0;}
        byte flags=r.ReadByte();state.requestStop=(flags&1)!=0;state.crash=(flags&2)!=0;state.aiming=(flags&4)!=0;state.charging=(flags&8)!=0;state.holstered=(flags&16)!=0;state.katana=(flags&32)!=0;state.swings=(byte)(flags>>6);state.weapon=(FootDriver.Weapon)r.ReadByte();state.guestCarBlasts=r.ReadByte();state.carStored=r.ReadBoolean();state.parries=r.ReadByte();state.damageEpoch=r.ReadUInt16();state.hitEpoch=r.ReadUInt16();state.hitTotal=r.ReadUInt16();state.collision=r.ReadUInt16();state.impact=r.ReadByte();state.cargoEpoch=r.ReadUInt32();state.cargoImpactBasis=r.ReadUInt32();state.cargoBumpBasis=r.ReadUInt32();return state;
    }
    public bool Valid=>ValidIn(null);
    public bool ValidIn(DistrictData map)=>(impact<=100)&&(!carStored||mode!=DriverMode.Driving)&&weapon<=FootDriver.Weapon.Katana&&mode<=DriverMode.Flying&&ride<=StreetTraffic.Slots+1&&TrafficSeatCode.Valid(request)&&model<DriveCar.Models.Length&&hp<=100&&peerHp<=100&&shield>=0&&shield<=4.1f&&peerShield>=0&&peerShield<=4.1f&&
        (mode==DriverMode.Flying?FlightPose.AirPosition(position):Mathf.Abs(position.x)<(map!=null?Mathf.Max(900,map.WorldX+100):900)&&Mathf.Abs(position.z)<(map!=null?Mathf.Max(800,map.WorldZ+100):800)&&position.y>(map?.HasTown==true?-12000:-60)&&position.y<(map?.HasTown==true?12000:800))&&Mathf.Abs(yaw)<10000&&speed>=0&&speed<24&&aim.sqrMagnitude>.96f&&aim.sqrMagnitude<1.04f;
}
