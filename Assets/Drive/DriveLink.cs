using System;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading.Tasks;
using UnityEngine;

// One peer per private drive. TCP frames are fixed-size and decoded on the
// Unity thread. Nonblocking reads/writes never wait for a peer in Update.
public partial class DriveLink : MonoBehaviour
{
    public const int Port=47778;
    const int FrameSize=131+DriverPresence.Size+FlightPose.Bytes,MaxFrame=FrameSize+326+StreetTraffic.CabinVoicePacketSize+StreetTraffic.Slots*49+ParkedFleetResources.RecordBytes+48+129+255*21+PedestrianCrowd.MaxRecords*(25+11*14);
    const uint Magic=0x33445242;
    const ushort Version=43;
    const int SuperImpactTravelFlag=8,PeerImpactTravelFlag=16,PeerImpactStrengthShift=5,PeerImpactStrengthMask=3<<PeerImpactStrengthShift;
    float reportPeerImpactUntil;
    int reportPeerImpactStrength;
    bool peerImpactSeen;
    internal void ReportPeerSuperImpact(float loss){
        reportPeerImpactUntil=Time.unscaledTime+.24f;
        reportPeerImpactStrength=DriveCar.SuperImpactStrength(loss);
    }
    // Host publishes its selected pack. Guest publishes a suggestion only on
    // confirmation, and echoes whether it has the exact pack the host selected.
    internal ulong? TravelChoice {get;set;}
    internal ulong? FriendChoice {get;private set;}
    ulong? checkedChoice;
    bool friendHasPack,localHasPack;
    internal bool? FriendHasDestination(ulong key)=>checkedChoice==key?friendHasPack:(bool?)null;
    double lastPeerClock,receivedClock,launchAt,peerOffset;bool offsetKnown;
    public bool Connected=>socket!=null;
    double Clock=>Time.realtimeSinceStartupAsDouble;
    public float RemoteProgress {get;private set;}
    public float Countdown=>launchAt<=0?-1:(float)System.Math.Max(0,launchAt-(Clock+(IsHost?0:peerOffset)));
    public bool CanLaunch=>launchAt>0&&Countdown<=0;
    public int BoundPort=>listener==null?0:((IPEndPoint)listener.LocalEndpoint).Port;
    public DistrictSession Session {get;private set;}
    public bool IsHost=>Private?roomHost:listener!=null;
    public bool IsGuest=>Private?!roomHost:!IsHost&&client!=null;
    public bool Active=>Private||IsHost||client!=null;
    public bool Together {get;private set;}
    public string Address {get;private set;}
    public InternetHosting Internet {get;private set;}
    IPAddress gateway;
    public string Status {get;private set;}="Solo drive";
    public RemoteCoupe Peer {get;private set;}
    public int FramesReceived {get;private set;}
    public int FramesSent {get;private set;}
    public bool PeerLamps=>Together&&Peer&&Peer.RoadEngineRunning&&(latest.lamps&VehicleLampState.Head)!=0;
    TcpListener listener;TcpClient client;
    Task pending;
    Socket socket;
    float connectedAt,lastReceive,nextSend;
    int have,sent=FrameSize,sendLength=FrameSize,expected=FrameSize;
    bool sentFullCrowd;float nextCrowd;public int CrowdFrames {get;private set;}
    static readonly int BufferSize=Math.Max(MaxFrame,FrameSize+8+ChunkBytes);
    readonly byte[] inbound=new byte[BufferSize],outbound=new byte[BufferSize];
    BinaryReader reader;BinaryWriter writer;
    Snapshot older,latest;
    bool normalBackground;
    public DriverPresence Friend=>latest.driver;
    public Snapshot LastVehicle=>latest;
    internal bool PeerSuperImpactApproach(Vector3 away)=>
        Together&&latest.superImpact&&!latest.driver.carStored&&latest.driver.mode==DriverMode.Driving&&
        (CorroboratesImpactApproach(latest.velocity,away)||
         older.driver.mode==DriverMode.Driving&&latest.time-older.time<=.18f&&CorroboratesImpactApproach(older.velocity,away));
    static bool CorroboratesImpactApproach(Vector3 velocity,Vector3 away){
        // A sender checks the actual contact normal. The receiver only has the reported face or the gap between the bodies.
        var horizontal=Vector3.ProjectOnPlane(velocity,Vector3.up);
        return horizontal.sqrMagnitude>=144f&&Vector3.Dot(horizontal,away)>=6f;
    }

    public struct Snapshot {
        public DriverPresence driver;public FlightPose flight;
        public Vector3 position,velocity;public Quaternion rotation;
        public float steer,health,speed,time;
        public bool night,ramps,brake,ignition;
        internal bool superImpact;
        internal VehicleLampState lamps;
        public ulong spatter; public uint wear; public int paint;
    }
    public void Initialize(DistrictSession session){
        Session=session;Address=LocalAddress(out gateway).ToString();
        reader=new BinaryReader(new MemoryStream(inbound,false));
        writer=new BinaryWriter(new MemoryStream(outbound,true));
        normalBackground=Application.runInBackground;
    }
    public static IPAddress LocalAddress()=>LocalAddress(out _);
    static IPAddress LocalAddress(out IPAddress gateway){
        IPAddress lan=null,route=null;gateway=null;
        try{
            // Choosing a local UDP route does not send any traffic.
            using var probe=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
            probe.Connect(IPAddress.Parse("192.0.2.1"),9);
            route=((IPEndPoint)probe.LocalEndPoint).Address;
        }catch(SocketException){}
        int best=-1;
        try{
            foreach(var nic in NetworkInterface.GetAllNetworkInterfaces()){
                if(nic.OperationalStatus!=OperationalStatus.Up||nic.NetworkInterfaceType==NetworkInterfaceType.Loopback)continue;
                var properties=nic.GetIPProperties();IPAddress router=null;
                foreach(var g in properties.GatewayAddresses)if(g.Address.AddressFamily==AddressFamily.InterNetwork&&!g.Address.Equals(IPAddress.Any)){router=g.Address;break;}
                foreach(var addr in properties.UnicastAddresses){
                    var ip=addr.Address;if(ip.AddressFamily!=AddressFamily.InterNetwork)continue;
                    if(IPAddress.IsLoopback(ip)||ip.GetAddressBytes()[0]==169)continue;
                    int score=(router!=null?4:0)+(ip.Equals(route)?2:0)+(nic.NetworkInterfaceType==NetworkInterfaceType.Ethernet||nic.NetworkInterfaceType==NetworkInterfaceType.Wireless80211?1:0);
                    if(score>best){lan=ip;gateway=router;best=score;}
                }
            }
        }catch(NetworkInformationException){}
        return lan??IPAddress.Loopback;
    }
    public void Host(IPAddress bind=null,int port=Port,bool internet=false){
        if(Active)return;
        var ip=bind??IPAddress.Any;
        try{
            listener=new TcpListener(ip,port);listener.Start(1);
            var local=LocalAddress(out gateway);
            Address=ip.Equals(IPAddress.Any)?local.ToString():ip.ToString();
            Status="Hosting Â· waiting for your friend";
            if(internet)Internet=new InternetHosting(local,gateway,port);
            ApplyPresence();
        }catch(SocketException e){Leave("Could not host Â· "+e.SocketErrorCode);}
    }
    public void Join(string address,int port=Port){
        if(Active)return;
        if(string.IsNullOrWhiteSpace(address)||address.Trim().Split('.').Length!=4||!IPAddress.TryParse(address.Trim(),out var ip)||ip.AddressFamily!=AddressFamily.InterNetwork){
            Status="Enter the host's IPv4 address";return;
        }
        try {
            client=new TcpClient(AddressFamily.InterNetwork){NoDelay=true};
            pending=client.ConnectAsync(ip,port);
            pending.ContinueWith(t=>{var observed=t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
            connectedAt=Time.unscaledTime;Status="Connecting to host...";ApplyPresence();
        }catch(Exception e) when(e is SocketException||e is InvalidOperationException){Leave("Connection failed Â· "+e.Message);}
    }
    void ApplyPresence(){
        Session.Car.SetOnline(Active);
        Application.runInBackground=Active||normalBackground;
    }
    void Attach(TcpClient connection){
        client=connection;client.NoDelay=true;socket=client.Client;socket.Blocking=false;
        connectedAt=lastReceive=Time.unscaledTime;nextSend=0;have=0;expected=sendLength=sent=FrameSize;nextCrowd=0;sentFullCrowd=false;CrowdFrames=0;
        FramesReceived=FramesSent=0;lastPeerClock=launchAt=0;offsetKnown=false;Status="Checking game version...";
        Session.Foot?.NewPeer();Session.Traffic?.ResetGuestRequests();
        if(!IsHost){Session.Foot?.ResetToCar();Session.Car.GuestPaintAndSpawn(true);}
    }
    void Update(){
        if(Private)TickPrivate();
        if(!Active)return;
        float now=Time.unscaledTime;
        try{
            if(pending!=null){
                if(!pending.IsCompleted){if(now-connectedAt>8)Leave("Connection timed out Â· check the host IP and TCP port "+Port);return;}
                var task=pending;pending=null;task.GetAwaiter().GetResult();Attach(client);
            }
            if(listener!=null&&listener.Pending()){
                var incoming=listener.AcceptTcpClient();
                if(client==null)Attach(incoming);else incoming.Close();
            }
            if(socket==null)return;
            if(now-lastReceive>(Session.Loading?150:Together?12:45)){Drop("Peer timed out");return;}
            for(int i=0;i<12&&socket!=null&&socket.Poll(0,SelectMode.SelectRead);i++){
                int n=socket.Receive(inbound,have,expected-have,SocketFlags.None,out var error);
                if(error==SocketError.WouldBlock)break;
                if(error!=SocketError.Success||n==0){Drop("Peer disconnected");return;}
                have+=n;lastReceive=now;if(have!=expected)continue;
                if(expected==FrameSize){
                    if(BitConverter.ToUInt32(inbound,0)!=Magic){Drop("Invalid drive connection.");return;}
                    if(BitConverter.ToUInt16(inbound,4)!=Version){Drop("Game versions differ. Both players need the latest build.");return;}
                    uint size=BitConverter.ToUInt32(inbound,FrameSize-4);
                    if(!ValidPayload(inbound[6],size)){Drop("Invalid drive packet length");return;}
                    if(size>0){expected=FrameSize+(int)size;continue;}
                }
                int length=expected;have=0;expected=FrameSize;
                bool valid=inbound[6]<=2?ReadFrame(now,length):ReadTransfer(inbound[6],length);
                if(!valid){Drop("Incompatible game or invalid drive data");return;}
            }
            if(socket==null)return;
            for(int i=0;i<5&&socket.Poll(0,SelectMode.SelectWrite);i++){
                if(sent==sendLength){
                    if(now>=nextSend){Encode();nextSend=now+.05f;}
                    else if(!EncodeTransfer())break;
                    sent=0;
                }
                int n=socket.Send(outbound,sent,sendLength-sent,SocketFlags.None,out var error);
                if(error==SocketError.WouldBlock)return;
                if(error!=SocketError.Success||n==0){Drop("Connection lost");return;}
                sent+=n;if(sent==sendLength)FramesSent++;else break;
            }
        }catch(InvalidDataException e){
            Debug.LogWarning("Drive data: "+e.Message);
            Drop(SharingMap?"District download could not be verified. Rejoin to retry.":"Invalid drive data.");
        }catch(Exception e) when(e is SocketException||e is IOException||e is InvalidOperationException||e is UnauthorizedAccessException||e is ArgumentException||e is System.Security.Cryptography.CryptographicException){
            Debug.LogWarning("Drive connection: "+e.Message);
            Drop(SharingMap?"District transfer failed. Check disk space and rejoin.":"Connection ended. Try joining again.");
        }
    }
    void Encode(){
        var car=Session.Car;var extras=Session.Extras;
        var lamps=car.LampState;
        writer.BaseStream.Position=0;writer.Write(Magic);writer.Write(Version);writer.Write((byte)(IsHost?1:2));
        writer.Write((byte)((car.PaintIndex<<4)|((lamps&VehicleLampState.Head)!=0?1:0)|(extras&&extras.Night?2:0)|(extras&&extras.Ramps?4:0)|(car.Braking?8:0)));
        var p=car.Body.position;var q=car.Body.rotation;var v=car.Body.linearVelocity;
        writer.Write(p.x);writer.Write(p.y);writer.Write(p.z);
        writer.Write(q.x);writer.Write(q.y);writer.Write(q.z);writer.Write(q.w);
        writer.Write(v.x);writer.Write(v.y);writer.Write(v.z);
        writer.Write(car.SteerAngle);writer.Write(car.Condition);writer.Write(car.SignedSpeed);writer.Write(car.Spatter.Packed);
        writer.Write(Session.Location.key);writer.Write(Session.Visit);
        int phase=Session.Ready?3:Session.Primed?2:Session.Staged?1:0;
        writer.Write(PackDrivePhase(phase,Session.SharedTravel,car.RoadEngineRunning,lamps));
        double now=Clock;
        writer.Write((byte)Mathf.RoundToInt(Session.LoadProgress*255));writer.Write(now);
        writer.Write(lastPeerClock>0?lastPeerClock+now-receivedClock:0d);writer.Write(IsHost?launchAt:0d);
        var driver=Session.Foot?Session.Foot.Snapshot():new DriverPresence{aim=Vector3.forward,hp=100,peerHp=100};
        driver.crash=car.CrashRecent;driver.Write(writer);(Session.Foot?.Aircraft?.State??default).Write(writer);writer.Write(car.Wear.State);
        bool reply=!IsHost&&FriendChoice.HasValue;
        int impact=0;
        if(car.SuperImpactEnabled){
            impact=SuperImpactTravelFlag;
            if(Time.unscaledTime<reportPeerImpactUntil)impact|=PeerImpactTravelFlag|(reportPeerImpactStrength<<PeerImpactStrengthShift);
        }
        writer.Write((byte)((TravelChoice.HasValue?1:0)|(reply?2:0)|(reply&&localHasPack?4:0)|impact));
        writer.Write(TravelChoice.GetValueOrDefault());writer.Write(reply?FriendChoice.Value:0UL);
        writer.Write((uint)0);
        if(IsHost && Together && (Session.Ready||Session.Staged) && Time.unscaledTime>=nextCrowd){
            var localRig=Session.Foot.PlayerRig;
            var guestRig=Peer?Peer.DriverRig:null;
            byte falls=(byte)((driver.hp==0&&localRig?.PhysicalLimbs>0?1:0)|(driver.peerHp==0&&guestRig?.PhysicalLimbs>0?2:0));
            bool cabinVoice=Session.Traffic.HasCabinVoicePacket;
            writer.Write((byte)(falls|(cabinVoice?4:0)));
            if((falls&1)!=0)localRig.WritePose(writer,driver.position,false);
            if((falls&2)!=0)guestRig.WritePose(writer,latest.driver.position,false);
            ParkedFleetResources.Write(Session.ParkedFleet,writer);Session.Traffic.Write(writer);Session.Fixtures.Write(writer,!sentFullCrowd);Session.Furniture.Write(writer,!sentFullCrowd);
            Session.Crowd.Write(writer,latest.driver.mode==DriverMode.Driving?latest.position:latest.driver.position,!sentFullCrowd);
            if(cabinVoice)Session.Traffic.WriteCabinVoice(writer);
            sentFullCrowd=true;nextCrowd=Time.unscaledTime+.12f;
        }else if(!IsHost&&Together&&Session.Ready){
            ushort hit=Session.Crowd.ConsumeHit();
            if(hit!=0||Session.Fixtures.HasRequest||Session.Traffic.HasCollision||Session.Furniture.HasRequest){
                writer.Write(hit);Session.Furniture.WriteRequest(writer);Session.Fixtures.WriteRequest(writer);Session.Traffic.WriteCollision(writer);
            }
        }
        sendLength=(int)writer.BaseStream.Position;writer.BaseStream.Position=FrameSize-4;writer.Write((uint)(sendLength-FrameSize));
    }
    static byte PackDrivePhase(int phase,bool grouped,bool running,VehicleLampState lamps){
        return (byte)(phase|(grouped?4:0)|(running?8:0)|
            ((lamps&VehicleLampState.Reverse)!=0?16:0)|((lamps&VehicleLampState.Left)!=0?32:0)|
            ((lamps&VehicleLampState.Right)!=0?64:0)|((lamps&VehicleLampState.Flash)!=0?128:0));
    }
    static VehicleLampState ReadDriveLamps(byte flags,byte phase){
        var lamps=VehicleLampState.Off;
        if((flags&1)!=0)lamps|=VehicleLampState.Head;
        if((flags&8)!=0)lamps|=VehicleLampState.Brake;
        if((phase&16)!=0)lamps|=VehicleLampState.Reverse;
        if((phase&32)!=0)lamps|=VehicleLampState.Left;
        if((phase&64)!=0)lamps|=VehicleLampState.Right;
        if((phase&128)!=0)lamps|=VehicleLampState.Flash;
        return lamps;
    }
    bool ReadFrame(float now,int length){
        reader.BaseStream.Position=0;
        if(reader.ReadUInt32()!=Magic||reader.ReadUInt16()!=Version||reader.ReadByte()!=(IsHost?2:1))return false;
        byte flags=reader.ReadByte();var s=new Snapshot{
            position=new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle()),
            rotation=new Quaternion(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle()),
            velocity=new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle()),
            steer=reader.ReadSingle(),health=reader.ReadSingle(),speed=reader.ReadSingle(),spatter=reader.ReadUInt64(),time=now,
            paint=flags>>4,night=(flags&2)!=0,ramps=(flags&4)!=0,brake=(flags&8)!=0};
        if(s.paint>=CoupeBody.PaintNames.Length)return false;
        ulong mapKey=reader.ReadUInt64();int mapId=LocationCatalog.ByKey(mapKey);uint visit=reader.ReadUInt32();byte state=reader.ReadByte();
        bool grouped=(state&4)!=0;int phase=state&3;
        s.ignition=(state&8)!=0;s.lamps=ReadDriveLamps(s.ignition?flags:(byte)(flags&~8),state);
        if(!s.ignition&&s.lamps!=VehicleLampState.Off)return false;
        byte progress=reader.ReadByte();double stamp=reader.ReadDouble(),echo=reader.ReadDouble(),launch=reader.ReadDouble();
        if(!double.IsFinite(stamp)||!double.IsFinite(echo)||!double.IsFinite(launch))return false;
        double local=Clock,rtt=local-echo;
        if(echo>0&&rtt>=0&&rtt<1.0){
            double sample=stamp+rtt*.5-local;
            peerOffset=offsetKnown?peerOffset+(sample-peerOffset)*.15:sample;offsetKnown=true;
        }else if(!offsetKnown)peerOffset=stamp-local;
        lastPeerClock=stamp;receivedClock=local;
        s.driver=DriverPresence.Read(reader);s.flight=FlightPose.Read(reader);if(!s.flight.Valid||(s.driver.mode==DriverMode.Flying&&s.flight.kind==0))return false;
        s.wear=reader.ReadUInt32();if(!VehicleWear.Valid(s.wear))return false;
        byte travel=reader.ReadByte();ulong choice=reader.ReadUInt64(),checkedKey=reader.ReadUInt64();
        s.superImpact=(travel&SuperImpactTravelFlag)!=0;
        bool peerImpact=(travel&PeerImpactTravelFlag)!=0;
        if((travel&~127)!=0||peerImpact&&!s.superImpact||!peerImpact&&(travel&PeerImpactStrengthMask)!=0||(!IsHost&&(travel&6)!=0)||((travel&4)!=0&&(travel&2)==0))return false;
        if(mapId<0){
            if(!IsHost){
                if(Together)ResetWorld();
                WantMap(mapKey);
            }
            return true;
        }
        if(!IsHost&&wantedMap.HasValue)CancelMapTransfer();
        reader.ReadUInt32();
        lastReceive=now;
        if(mapId!=Session.MapId||visit!=Session.Visit){
            if(!IsHost&&Session.Ready)Session.ChangeMap((byte)mapId,visit,grouped);
            return true;
        }
        if(!s.driver.ValidIn(Session.Map))return false;
        if(s.driver.mode==DriverMode.Flying&&(s.driver.position-s.flight.position).sqrMagnitude>64)return false;
        ulong? offered=(travel&1)!=0?choice:(ulong?)null;
        if(FriendChoice!=offered){
            FriendChoice=offered;
            int available=offered.HasValue?LocationCatalog.ByKey(choice):-1;
            localHasPack=available>=0;
            if(IsHost&&offered.HasValue)Session.GetComponent<DriveHud>()?.TravelSuggested(available);
        }
        checkedChoice=(travel&2)!=0?checkedKey:(ulong?)null;
        friendHasPack=(travel&4)!=0;
        RemoteProgress=progress/255f;
        if(Session.SharedTravel){
            if(IsHost&&Session.Primed&&phase>=2&&launchAt==0)launchAt=local+1.6;
            if(!IsHost&&launch>0)launchAt=launch;
        }
        if(phase==0||!(Session.Ready||Session.SharedTravel&&Session.Staged))return true;
        var p=s.position;float norm=Quaternion.Dot(s.rotation,s.rotation);
        if(!(Mathf.Abs(p.x)<Session.Map.WorldX+100&&Mathf.Abs(p.z)<Session.Map.WorldZ+100&&p.y>(Session.Map.HasTown?-12000:-50)&&p.y<(Session.Map.HasTown?12000:800)&&s.velocity.sqrMagnitude<90000&&norm>.95f&&norm<1.05f&&Mathf.Abs(s.steer)<=DriveCar.SteeringStop&&s.health>=0&&s.health<=100&&Mathf.Abs(s.speed)<300)){
            Debug.LogWarning($"Rejected vehicle state: pos {p}, velocity {s.velocity}, rotation norm {norm}, steer {s.steer}, condition {s.health}, speed {s.speed}");return false;
        }
        s.rotation=s.rotation.normalized;older=Together?latest:s;latest=s;lastReceive=now;FramesReceived++;
        if(!Together){
            Together=true;Status="Two drivers connected";if(!IsHost){Session.Crowd.GuestBegins();Session.Fixtures.Join();Session.Furniture.Join();}
            Peer=new GameObject("Friend's coupe").AddComponent<RemoteCoupe>();Peer.Initialize(s,Session);
        }else{
            if(!IsHost&&s.driver.hitEpoch==Session.Car.damageEpoch){
                int previous=older.driver.hitEpoch==s.driver.hitEpoch?older.driver.hitTotal:0;
                int damage=unchecked((ushort)(s.driver.hitTotal-previous));
                if(damage>0)Session.Car.BulletDamage(damage,Session.Car.transform.position+Vector3.up,Vector3.up);
            }
            if(!IsHost&&s.driver.guestCarBlasts!=older.driver.guestCarBlasts)Session.Car.Ignite();
            if(IsHost&&s.driver.revives!=older.driver.revives)Session.Foot.PeerRevive(s.driver);
            if(IsHost&&s.driver.katana&&s.driver.aiming&&!(older.driver.katana&&older.driver.aiming))Session.Foot.PeerGuard(s.driver);
            if(!IsHost&&s.driver.parries!=older.driver.parries)Session.Foot.PeerParry();
            if(s.driver.swings!=older.driver.swings)Session.Foot.PeerSwing(s.driver);
            if(s.driver.shots!=older.driver.shots)Session.Foot.PeerShot(s.driver);
        }
        if(!peerImpact)peerImpactSeen=false;
        else if(!peerImpactSeen&&Session.SuperImpactAllowed){
            Vector3 gap=Session.Car.Body.position-s.position;
            Vector3 away=Vector3.ProjectOnPlane(gap,Vector3.up).normalized;
            if(gap.sqrMagnitude<81&&Mathf.Abs(gap.y)<2.5f&&PeerSuperImpactApproach(away))
                peerImpactSeen=Session.Car.ReceiveSuperImpact(away,(travel&PeerImpactStrengthMask)>>PeerImpactStrengthShift,s.position);
        }
        if(!IsHost)Session.Foot.GuestVitals(s.driver);
        else Session.Traffic.ProcessGuest(s);
        if(length>FrameSize){
            if(IsHost){
                Session.Crowd.AcceptHit(reader.ReadUInt16(),s.position,s.velocity);
                Session.Furniture.Accept(reader,s.position);
                int payload=length-FrameSize-6;
                if(payload==15||payload==31)Session.Fixtures.Accept(reader.ReadByte(),s.position,new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle()));
                if(payload==18||payload==31)Session.Traffic.ReadCollision(reader,s.position);
            }
            else{
                if(!ReadFalls(reader,length,s.driver,out bool cabinVoice))return false;
                int worldEnd=cabinVoice?length-StreetTraffic.CabinVoicePacketSize:length;
                if(!ParkedFleetResources.Read(Session.ParkedFleet,reader,worldEnd)||!Session.Traffic.Read(reader,worldEnd)||
                    !Session.Fixtures.Read(reader,worldEnd)||!Session.Furniture.Read(reader,worldEnd)){
                    Debug.LogWarning("Invalid shared street state");return false;
                }
                if(!Session.Crowd.Read(reader,worldEnd)){Debug.LogWarning("Invalid pedestrian state");return false;}
                if(cabinVoice&&!Session.Traffic.ReadCabinVoice(reader))return false;
                CrowdFrames++;
            }
        }
        if(!IsHost)Session.Extras.ApplyWorld(s.night,s.ramps);
        return true;
    }
    bool ReadFalls(BinaryReader stream,int end,DriverPresence host,out bool cabinVoice){
        byte flags=stream.ReadByte();
        cabinVoice=(flags&4)!=0;
        if(cabinVoice)end-=StreetTraffic.CabinVoicePacketSize;
        if(flags>7 || (flags&1)!=0&&host.hp!=0 || (flags&2)!=0&&host.peerHp!=0 || end<stream.BaseStream.Position)return false;
        for(int i=0;i<2;i++){
            if((flags&(1<<i))==0)continue;
            if(end-stream.BaseStream.Position<154)return false;
            var rig=i==0?Peer.DriverRig:Session.Foot.PlayerRig;
            if(rig==null)stream.BaseStream.Position+=154;
            else rig.ReadPose(stream,i==0?host.position:Session.Foot.Position);
        }
        return true;
    }
    void FixedUpdate(){
        if(!Together||Peer==null)return;
        float render=Time.unscaledTime-.075f;
        float t=Mathf.Clamp01((render-older.time)/Mathf.Max(.001f,latest.time-older.time));
        bool warp=(older.position-latest.position).sqrMagnitude>144;
        var p=warp?latest.position:Vector3.Lerp(older.position,latest.position,t);
        p+=latest.velocity*Mathf.Clamp(render-latest.time,0,.12f);
        Peer.Step(p,warp?latest.rotation:Quaternion.Slerp(older.rotation,latest.rotation,t),latest);
    }
    void Drop(string message){
        Debug.Log("Drive connection: "+message);
        if(Private||!IsHost){Leave(message);return;}
        ClearPeer();Status=message+" Â· waiting for a friend";
    }
    void ClearPeer(){
        socket=null;pending=null;client?.Close();client=null;
        ResetWorld();
    }
    public void ResetWorld(){
        reportPeerImpactUntil=0;peerImpactSeen=false;
        ResetCareerLink();
        CancelMapTransfer();
        TravelChoice=FriendChoice=checkedChoice=null;friendHasPack=localHasPack=false;
        launchAt=0;RemoteProgress=0;nextSend=0;
        if(Session&&Session.Foot)Session.Foot.ConnectionEnding();
        if(Session&&Session.Car)Session.Car.PassengerDoor(0);
        if(Peer!=null){Peer.gameObject.SetActive(false);Destroy(Peer.gameObject);}Peer=null;Together=false;
        sentFullCrowd=false;nextCrowd=0;CrowdFrames=0;
    }
    public void Leave(string message="Solo drive"){
        bool guest=IsGuest;ClosePrivate();ClearPeer();listener?.Stop();listener=null;Internet?.Dispose();Internet=null;
        if(guest&&Session!=null&&Session.Car!=null){Session.Traffic?.ResumeSolo();Session.Car.GuestPaintAndSpawn(false);Session.Crowd?.SoloAgain();Session.Fixtures?.Leave();}
        Status=message;Debug.Log("Drive session: "+message);
        if(Session!=null&&Session.Car!=null)ApplyPresence();
    }
    void OnDestroy(){ClosePrivate();ClearPeer();listener?.Stop();Internet?.Dispose();reader?.Dispose();writer?.Dispose();Application.runInBackground=normalBackground;}
}

public class RemoteCoupe : MonoBehaviour
{
    public Vector3 Velocity {get;private set;}
    Rigidbody body;CoupeBody model;float spin,dischargeUntil;
    public float SidearmKick=>Mathf.Clamp01((dischargeUntil-Time.time)/.16f);
    public void ShowDischarge()=>dischargeUntil=Time.time+.16f;
    public int PaintIndex {get;private set;}=-1;
    public int ModelType=>shape;
    public VehicleWear Wear {get;private set;}
    int fittedRiderModel=-1;
    public ulong Spatter=>model.Spatter.Packed;
    DistrictSession session;CarHorn horn;Transform avatar;WalkerRig driverRig;CapsuleCollider footCollider;int shape=-1;float gait;
    public void PassengerDoor(float open){if(model!=null)model.passengerDoor.localRotation=Quaternion.Euler(0,-65*open,0);}
    public bool OnFoot {get;private set;}
    public Vector3 DriverPosition=>OnFoot&&avatar?avatar.position:transform.position;
    UnityEngine.AI.NavMeshObstacle personalSpace;
    internal CityAircraft Plane {get;private set;}
    internal Transform Avatar=>avatar;
    internal WalkerRig DriverRig=>driverRig;
    public Collider FootCollider=>footCollider;
    public Vector3 Muzzle=>driverRig!=null?driverRig.Muzzle:DriverPosition+Vector3.up*1.44f;
    public bool RoadEngineRunning {get;private set;}
    public void Initialize(DriveLink.Snapshot s,DistrictSession owner){
        session=owner;
        DriveCar.AddAvoidanceShape(gameObject);transform.SetPositionAndRotation(s.position,s.rotation);body=gameObject.AddComponent<Rigidbody>();body.isKinematic=true;
        body.interpolation=RigidbodyInterpolation.Interpolate;body.collisionDetectionMode=CollisionDetectionMode.ContinuousSpeculative;
        gameObject.AddComponent<BoxCollider>();
        Wear=gameObject.AddComponent<VehicleWear>();
        horn=gameObject.AddComponent<CarHorn>();
        avatar=new GameObject("Friend on foot").transform;avatar.gameObject.layer=12;
        personalSpace=FootDriver.PersonalSpace(avatar.gameObject);
        footCollider=avatar.gameObject.AddComponent<CapsuleCollider>();footCollider.center=Vector3.up*.87f;footCollider.radius=.29f;footCollider.height=1.74f;footCollider.isTrigger=true;
        avatar.gameObject.SetActive(false);
        Step(s.position,s.rotation,s);
    }
    void OnDestroy(){Plane?.Dispose();model?.Dispose();if(avatar)Destroy(avatar.gameObject);}
    public void Step(Vector3 p,Quaternion q,DriveLink.Snapshot s){
        if(Plane!=null&&(s.flight.kind!=Plane.Type+1||(s.flight.launch-Plane.State.launch).sqrMagnitude>.01f)){
            if(avatar&&avatar.parent==Plane.hull)avatar.SetParent(null,true);
            Plane.Dispose();Plane=null;
        }
        if(s.flight.kind!=0){
            Plane??=new CityAircraft(session.transform,session.Map,s.flight.kind-1,s.flight.launch,s.flight.launchYaw);
            Plane.Remote(s.flight,Time.fixedDeltaTime);
        }
        bool pilot=s.driver.mode==DriverMode.Flying&&Plane!=null;
        bool sameBody=shape==s.driver.model;
        if(!sameBody){
            model?.Dispose();shape=s.driver.model;model=new CoupeBody(transform,shape);PaintIndex=-1;
            TrafficBody.FitCollider(GetComponent<BoxCollider>(),shape);
            Wear.Bind(shape,model);
        }
        Wear.SetState(s.driver.carStored?0:s.wear,sameBody);
        model.ShowVehicle(!s.driver.carStored);body.detectCollisions=!s.driver.carStored;
        GetComponent<UnityEngine.AI.NavMeshObstacle>().enabled=!s.driver.carStored;
        OnFoot=s.driver.mode!=DriverMode.Driving;horn.Set(s.driver.horn&&!OnFoot);model.door.localRotation=Quaternion.Euler(0,(s.driver.ride==0?s.driver.door:0)*65,0);session.Car.PassengerDoor(s.driver.ride==1?s.driver.door:0);
        var seatVehicle=s.driver.ride==1?session.Car.transform:s.driver.ride>=2?session.Traffic.VehicleTransform(s.driver.ride-2):null;
        int seatModel=s.driver.ride==1?session.Car.ModelType:s.driver.ride>=2?session.Traffic.ModelAt(s.driver.ride-2):shape;
        bool riding=s.driver.mode==DriverMode.Passenger&&seatVehicle;
        if(OnFoot&&!riding&&!pilot&&avatar.parent){avatar.SetParent(null,true);avatar.position=s.driver.position;fittedRiderModel=-1;}
        if(!avatar.gameObject.activeSelf)avatar.gameObject.SetActive(true);
        footCollider.enabled=s.driver.mode==DriverMode.Walking&&(session.Link.IsHost?session.Foot.PeerHealth:s.driver.hp)>0;
        personalSpace.enabled=footCollider.enabled;
        driverRig??=WalkerRig.Driver(avatar,session.Link.IsHost);
        if(pilot){
            if(avatar.parent!=Plane.hull){avatar.SetParent(Plane.hull,false);avatar.localPosition=Plane.PilotSeat;
                avatar.localRotation=Quaternion.identity;driverRig.Upright();driverRig.Boarding(1,0);fittedRiderModel=-1;}
        }else if(!OnFoot){
            if(avatar.parent!=transform||fittedRiderModel!=shape){
                avatar.SetParent(transform,false);
                avatar.localPosition=CoupeBody.SeatAnchor(shape,-1);
                avatar.localRotation=Quaternion.identity;
                driverRig.Boarding(1,0,shape);
                fittedRiderModel=shape;
            }
        }else{
            if(riding){
                if(avatar.parent!=seatVehicle||fittedRiderModel!=seatModel){
                    avatar.SetParent(seatVehicle,false);avatar.localPosition=CoupeBody.SeatAnchor(seatModel,1);avatar.localRotation=Quaternion.identity;
                    driverRig.Boarding(1,0,seatModel);fittedRiderModel=seatModel;
                }
            }else{
                bool walking=s.driver.mode==DriverMode.Walking;
                var previousFoot=avatar.position;
                avatar.position=walking&&(avatar.position-s.driver.position).sqrMagnitude<16?Vector3.Lerp(avatar.position,s.driver.position,1-Mathf.Exp(-20*Time.fixedDeltaTime)):s.driver.position;
                avatar.rotation=Quaternion.Euler(0,s.driver.yaw,0);
                bool down=session.Link.IsHost?session.Foot.PeerHealth<=0:s.driver.hp==0;
                if(down&&walking)driverRig.DriverFall(session.Foot.PeerImpulse,session.Link.IsHost);
                else{
                    driverRig.Upright();
                    if(walking){
                        if(s.driver.jumpPose>0)driverRig.Airborne(s.driver.jumpPose);
                        else{
                            gait+=s.driver.speed*Time.fixedDeltaTime*(2*Mathf.PI/WalkerRig.Stride(s.driver.speed));
                            driverRig.Walk(gait,s.driver.speed,-.035f,false,0,avatar.InverseTransformDirection((avatar.position-previousFoot).normalized));
                        }
                    }else driverRig.Boarding(s.driver.seated,s.driver.door,seatModel);
                }
            }
        }
        bool armed=s.driver.mode==DriverMode.Walking&&(session.Link.IsHost?session.Foot.PeerHealth:s.driver.hp)>0;
        if(armed && s.driver.katana)driverRig.Blade(1,session.Foot.PeerSwingPhase,s.driver.swings,s.driver.aiming);
        else if(armed){
            driverRig.Sidearm(!s.driver.holstered,s.driver.aiming,s.driver.charging,s.driver.aim,SidearmKick,s.driver.weapon);
            if(s.driver.weapon==FootDriver.Weapon.Unarmed)driverRig.Punch(session.Foot.PeerSwingPhase,s.driver.swings);
        }
        else driverRig.StowImmediately();
        Velocity=s.velocity;
        if((body.position-p).sqrMagnitude>64){
            // Teleports must not sweep a kinematic car through other vehicles.
            body.position=p;body.rotation=q;transform.SetPositionAndRotation(p,q);
        }else{body.MovePosition(p);body.MoveRotation(q);}
        spin+=s.speed*Time.fixedDeltaTime/.335f*Mathf.Rad2Deg;
        for(int i=0;i<4;i++){
            var tr=model.wheels[i];tr.localPosition=CityFleet.Road(shape).wheelCenters[i];
            tr.localRotation=Quaternion.Euler(0,i<2?s.steer:0,0)*Quaternion.Euler(spin,0,0);
        }
        RoadEngineRunning=s.ignition&&!s.driver.carStored&&s.health>0&&Wear.Condition>0&&!Wear.Burning;
        model.SetLamps(RoadEngineRunning?s.lamps:VehicleLampState.Off);
        model.Spatter.Apply(s.spatter);
        if(PaintIndex!=s.paint){PaintIndex=s.paint;model.SetPaint(s.paint);}
    }
}
