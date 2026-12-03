using System;
using System.IO;
using UnityEngine;
using UnityEngine.AI;
using System.Collections.Generic;
using System.Collections;

public partial class PedestrianCrowd : MonoBehaviour
{
    public const int ManhattanCount=200,MaxRecords=200,WalkOnly=1,ReturnMask=1|(1<<3);
    int Count=>people.Length;
    public int LoadingTarget {get;private set;}
    StreetObject[] parkAmenities;
    public StreetObject[] ParkAmenities{
        get{
            if(parkAmenities!=null)return parkAmenities;
            var places=new List<StreetObject>();
            foreach(var p in Session.Map.streetObjects??Array.Empty<StreetObject>())
                if(p.park && (p.kind=="bench" || p.kind=="picnic table" || p.kind=="play frame" || p.kind=="fountain" || p.kind=="monument" || p.kind=="gazebo"))places.Add(p);
            if(Session.Map.parkStops!=null)places.AddRange(Session.Map.parkStops);
            return parkAmenities=places.ToArray();
        }
    }
    public CityWalker[] people {get;private set;}
    public DistrictSession Session {get;private set;}
    public PedestrianFeedback Feedback {get;private set;}
    public PedestrianDistrict District {get;private set;}
    public GameObject[] Outfits {get; private set;}
    static readonly string[] Residents = { "Meera Shah", "Arjun Nair", "Riya Verma", "Kabir Sethi" };

    public bool Guest=>Session.Link!=null&&Session.Link.IsGuest&&Session.Link.Together;
    public int PathQueries {get;private set;}
    NavMeshDataInstance surface;
    int next,pendingHit=-1,viewIndex,networkTick;float nextRoute;public ImpactDrops Drops {get;private set;}
    bool[] sentDeath,sentRestingPose;
    public int Spawned {get;private set;}
    public bool Ready {get;private set;}
    int Columns=>Session.Location.columns;
    int Rows=>Session.Location.rows;
    int ZoneCount=>Columns*Rows;
    int BasePerZone=>Session.MapId==0?ManhattanCount:Session.Location.perZone;
    int PerZone=>2*BasePerZone;
    public int Density {get;private set;}
    public int PerZoneTarget=>PopulationScale.Target(BasePerZone,Density);
    int slotLimit;
    public int ActiveCount {get{int total=0;foreach(var p in people)if(p&&p.isActiveAndEnabled)total++;return total;}}
    public void SetDensity(int level,bool save){
        if(Session.Link.IsGuest)return;
        ApplyDensity(Mathf.Clamp(level,0,PopulationScale.PedestrianMax));
        if(save){PlayerPrefs.SetInt("Borough.PedestrianScale",Density);PlayerPrefs.Save();}
    }
    void ApplyDensity(int level){
        if(Density==level)return;
        Density=level;slotLimit=PerZoneTarget;
        ApplyZones(ActiveZones,true);
    }
    float ZoneWidth=>Session.Map.halfX*2f/Columns;
    float ZoneDepth=>Session.Map.halfZ*2f/Rows;
    bool HasSite(int id)=>zoneStarts==null||!float.IsNaN(zoneStarts[id].x);
    List<Vector3>[] neighborhoods;
    Vector3[] zoneStarts;
    public uint ActiveZones {get;private set;}
    float nextZones;
    int allocations;
    public IList<Vector3> Destinations(int person)=>person>=CoreCount?streamPaths[person-CoreCount]:
        neighborhoods==null?(IList<Vector3>)District.destinations:neighborhoods[person/PerZone];
    bool Wanted(int id)=>id>=CoreCount?(streamMask&(1UL<<(id-CoreCount)))!=0:id%PerZone<slotLimit&&HasSite(id)&&(ActiveZones&(1u<<(id/PerZone)))!=0;
    public bool SceneVacant(Vector3 p){
        // Match the district streaming distance on maps with one large population zone, too.
        const float range=255;
        bool Near(Vector3 driver){
            float x=driver.x-p.x,z=driver.z-p.z;return x*x+z*z<range*range;
        }
        if(Near(Session.PlayerPosition))return false;
        var peer=Session.Link.Peer;return !peer||!Near(peer.DriverPosition);
    }
    void RemoveWalker(int id){
        var p=people[id];people[id]=null;sentDeath[id]=sentRestingPose[id]=false;
        if(p){p.gameObject.SetActive(false);Destroy(p.gameObject);}
    }
    void ComputeZones(){
        var me=Session.PlayerPosition;
        var peer=Session.Link.Peer;
        uint mask=0;
        for(int z=0;z<ZoneCount;z++){
            var center=new Vector3((z%Columns+.5f)*ZoneWidth-Session.Map.halfX,0,(z/Columns+.5f)*ZoneDepth-Session.Map.halfZ);
            float range=(ActiveZones&(1u<<z))!=0?255:220;
            bool Near(Vector3 p){
                float dx=Mathf.Max(Mathf.Abs(p.x-center.x)-ZoneWidth*.5f,0),dz=Mathf.Max(Mathf.Abs(p.z-center.z)-ZoneDepth*.5f,0);
                return dx*dx+dz*dz<range*range;
            }
            if(Near(me)||(peer&&Near(peer.DriverPosition)))mask|=1u<<z;
        }
        ApplyZones(mask);
    }
    void ApplyZones(uint mask,bool force=false){
        if(mask==ActiveZones&&!force)return;
        uint changed=mask^ActiveZones;ActiveZones=mask;
        for(int id=0;id<CoreCount;id++){
            if(!force&&(changed&(1u<<(id/PerZone)))==0)continue;
            sentDeath[id]=sentRestingPose[id]=false;
            if(people[id]){
                if(!Wanted(id)){
                    if(people[id].State==CityWalker.Motion.Dead&&SceneVacant(people[id].SnapshotPosition))RemoveWalker(id);
                    else people[id].gameObject.SetActive(false);
                }
                else if(!Session.Link.IsGuest){people[id].gameObject.SetActive(true);people[id].RestoreAuthority();}
            }
        }
    }
    CityWalker Spawn(int id,Vector3 pos,float yaw){
        var root=new GameObject("Walker "+(id+1));root.transform.SetParent(transform,false);
        root.transform.SetPositionAndRotation(pos,Quaternion.Euler(0,yaw,0));
        bool guest=Guest;
        if(guest)root.SetActive(false);
        var person=root.AddComponent<CityWalker>();people[id]=person;
        person.Initialize(this,id,Outfits[id%Outfits.Length],guest);
        if(guest){person.BeginGuest();root.SetActive(true);}
        Spawned++;return person;
    }
    CityWalker SpawnInZone(int id){
        return Spawn(id,zoneStarts[id],(id*137)%360);
    }
    void AssignZoneResidents(){
        zoneStarts=new Vector3[Count];var random=new System.Random(3361);
        for(int zone=0;zone<ZoneCount;zone++){
            var choices=new List<Vector3>(neighborhoods[zone]);

            for(int slot=0;slot<PerZone;slot++){
                if(choices.Count==0){zoneStarts[zone*PerZone+slot]=new Vector3(float.NaN,0,0);continue;}
                int at=random.Next(choices.Count);
                if(Session.MapId==1&&(zone==7||zone==12)&&slot<6){
                    int side=slot%2==0?-1:1;
                    Vector3 target=new Vector3(side*(8+slot),0,(zone==12?1:-1)*(5+slot*9));
                    for(int n=0;n<choices.Count;n++)if((choices[n]-target).sqrMagnitude<(choices[at]-target).sqrMagnitude)at=n;
                }
                zoneStarts[zone*PerZone+slot]=choices[at];
                int last=choices.Count-1;choices[at]=choices[last];choices.RemoveAt(last);
            }
        }
    }
    static bool NearAny(List<Vector3> used,Vector3 point,float minSquared){
        for(int i=0;i<used.Count;i++)if((used[i]-point).sqrMagnitude<minSquared)return true;
        return false;
    }
    public IEnumerator Initialize(DistrictSession s){
        Session=s;Feedback=new PedestrianFeedback(this);
        Density=PopulationScale.Pedestrians;slotLimit=PerZoneTarget;
        people=new CityWalker[CoreCount+(StreamWalks?StreamSlots:0)];
        sentDeath=new bool[Count];sentRestingPose=new bool[Count];LoadingTarget=Count;
        yield return null;
        District=s.Location.Load<PedestrianDistrict>("WalkingDistrict");
        if(District&&s.Location.pack)District.outfits=Resources.Load<PedestrianDistrict>("WalkingDistrict").outfits;
        if(!District||!District.nav)throw new InvalidOperationException("The baked pedestrian district is missing");
        var outfits = new List<GameObject>(District.outfits);
        foreach (var name in Residents) {
            var resident = Resources.Load<GameObject>("Pedestrians/Residents/" + name);
            if (!resident) throw new InvalidOperationException("Missing pedestrian prefab " + name);
            outfits.Add(resident);
        }
        Outfits = outfits.ToArray();
        surface=NavMesh.AddNavMeshData(District.nav);Drops=gameObject.AddComponent<ImpactDrops>();
        var rng=new System.Random(3361);var near=new List<Vector3>();
        Vector3 spawn=s.Car.transform.position,forward=s.Car.transform.forward;
        if(s.MapId!=0){
            neighborhoods=new List<Vector3>[ZoneCount];
            for(int z=0;z<ZoneCount;z++)neighborhoods[z]=new List<Vector3>();
            foreach(var p in District.destinations){
                int x=Mathf.Clamp((int)((p.x+s.Map.halfX)/ZoneWidth),0,Columns-1);
                int z=Mathf.Clamp((int)((p.z+s.Map.halfZ)/ZoneDepth),0,Rows-1);
                neighborhoods[z*Columns+x].Add(p);
            }
            AssignZoneResidents();
            if(!s.Link.IsGuest)ComputeZones();
            LoadingTarget=0;for(int i=0;i<Count;i++)if(Wanted(i))LoadingTarget++;
        }
        if(neighborhoods==null){
            ActiveZones=1;zoneStarts=new Vector3[Count];
            for(int i=0;i<Count;i++){
                Vector3 pos=District.destinations[rng.Next(District.destinations.Length)];
                if(i<24){
                    Vector3 wanted=spawn+forward*(8+6*(i%14))+s.Car.transform.right*(i%2==0?8+i/10*7:-8-i/10*7);
                    float best=float.MaxValue;
                    foreach(var p in District.destinations){
                        if(NearAny(near,p,22))continue;
                        float d=(p-wanted).sqrMagnitude;if(d<best){best=d;pos=p;}
                    }
                }
                for(int k=0;k<40&&NearAny(near,pos,2.1f);k++)pos=District.destinations[rng.Next(District.destinations.Length)];
                near.Add(pos);zoneStarts[i]=pos;
            }
            LoadingTarget=slotLimit;
        }
        if(!s.Link.IsGuest)for(int i=0;i<Count;i++){
            if(!Wanted(i))continue;
            SpawnInZone(i);if(Spawned%10==0)yield return null;
        }
        s.LoadStage="Dressing nearby pedestrians";
        if(StreamWalks)IndexCoreWalks();
        yield return DressArrival(spawn);
        Ready=true;
    }
    public IEnumerator DressArrival(Vector3 spawn){
        int added=0;
        foreach(var walker in people){
            if(walker&&walker.isActiveAndEnabled&&walker.RefreshVisibility(spawn)&&++added%2==0)yield return null;
        }
    }
    void Update(){
        if(!Ready)return;
        Feedback.Update();
        if(!Session.Link.IsGuest){
            if(neighborhoods!=null&&Time.unscaledTime>=nextZones){nextZones=Time.unscaledTime+.25f;ComputeZones();}
            if(StreamWalks)StreamWalkers();
            int admitted=0;for(int k=0;k<48;k++){
                int id=allocations++%CoreCount;if(!people[id]&&Wanted(id)){SpawnInZone(id);if(++admitted>=8)break;}
            }
        }
        int admissions=0;
        for(int k=0;k<(neighborhoods==null?10:64);k++){
            int id=viewIndex++%Count;var walker=people[id];
            if(id<CoreCount&&walker&&walker.State==CityWalker.Motion.Dead&&SceneVacant(walker.SnapshotPosition)){RemoveWalker(id);continue;}
            if(walker&&walker.isActiveAndEnabled&&walker.RefreshVisibility(Session.PlayerPosition))admissions++;
            if(admissions>=2)break;
        }
        if(Session.Link.IsGuest||Time.time<nextRoute)return;
        // Spread route choices over time. Guests never enter this scheduler.
        nextRoute=Time.time+(neighborhoods==null?.065f:.035f);
        int budget=neighborhoods==null?1:3;
        for(int k=0;k<Count;k++){
            var person=people[next++%Count];
            if(!person||!person.isActiveAndEnabled||!person.NeedsRoute)continue;
            PathQueries+=person.ChooseRoute();if(--budget==0)break;
        }
    }
    int ZoneAt(Vector3 pos)=>Mathf.Clamp((int)((pos.z+Session.Map.halfZ)/ZoneDepth),0,Rows-1)*Columns+
        Mathf.Clamp((int)((pos.x+Session.Map.halfX)/ZoneWidth),0,Columns-1);
    public int EjectedOutfit(int slot,Vector3 position)=>((neighborhoods==null?0:ZoneAt(position)*PerZone)+slot)%Outfits.Length;
    public CityWalker ReleaseDriver(Vector3 position,float yaw,int outfit,Vector3 carPosition,bool fleeing=false,bool officer=false){
        if(Guest)return null;
        int start=neighborhoods==null?0:ZoneAt(position)*PerZone;
        int end=neighborhoods==null?CoreCount:start+PerZone;
        CityWalker best=null;float furthest=-1;
        for(int id=start;id<end;id++){
            var p=people[id];if(!p||!p.isActiveAndEnabled||p.State!=CityWalker.Motion.Walking||id%Outfits.Length!=outfit)continue;
            float d=(p.transform.position-Session.PlayerPosition).sqrMagnitude;
            if(Session.Link.Peer)d=Mathf.Min(d,(p.transform.position-Session.Link.Peer.DriverPosition).sqrMagnitude);
            if(d>furthest){best=p;furthest=d;}
        }
        if(best&&!best.ReturnFromCar(position,yaw,carPosition,fleeing))best=null;
        if(best)best.SetOfficerRole(officer);
        return best;
    }
    public void RequestHit(int id){if(Guest)pendingHit=id;}
    public ushort ConsumeHit(){ushort b=(ushort)(pendingHit+1);pendingHit=-1;return b;}
    public void AcceptHit(ushort request,Vector3 position,Vector3 velocity){
        if(request==0||request>Count||velocity.sqrMagnitude<1.5f)return;
        var ped=people[request-1];if(!ped||!ped.isActiveAndEnabled)return;Vector3 diff=ped.transform.position-position;
        if(Mathf.Abs(diff.y)<3.4f&&diff.sqrMagnitude<Mathf.Pow(4+Mathf.Min(velocity.magnitude*.15f,9),2))ped.Impact(velocity,Session.Link.Peer.transform);
    }
    public void LimbChanged(int id){sentRestingPose[id]=false;sentDeath[id]=false;}
    public void GuestBegins(){foreach(var p in people)if(p){p.BeginGuest();p.gameObject.SetActive(false);}}
    public void Write(BinaryWriter writer,Vector3 guestPosition,bool full){
        writer.Write((byte)Density);
        if(neighborhoods!=null)writer.Write(ActiveZones);
        if(StreamWalks)writer.Write(streamMask);
        int updated=0;long slot=writer.BaseStream.Position;writer.Write((byte)0);networkTick++;
        if(full){Array.Clear(sentDeath,0,Count);Array.Clear(sentRestingPose,0,Count);}
        int poseBudget=8,farBudget=52;
        for(int n=0;n<Count&&updated<MaxRecords;n++){
            var p=people[(n+networkTick*(neighborhoods==null?13:151))%Count];
            if(!p||!p.isActiveAndEnabled)continue;
            float distance=(p.SnapshotPosition-guestPosition).sqrMagnitude;
            if(p.Id>=CoreCount&&distance>255*255)continue;
            if(neighborhoods!=null&&distance>150*150&&farBudget==0)continue;
            if(!full&&distance>100*100&&(networkTick+p.Id)%(distance<180*180?3:9)!=0)continue;
            bool dead=p.State==CityWalker.Motion.Dead;
            bool firstDeath=dead&&!sentDeath[p.Id],rest=dead&&p.Resting;
            if(dead&&!rest)sentRestingPose[p.Id]=false;
            bool needsFinal=rest&&!sentRestingPose[p.Id];
            bool pose=p.Down&&(firstDeath||needsFinal||(distance<188*188&&(!dead||!rest)));
            if(pose&&!full&&poseBudget==0){
                if(firstDeath)continue;
                pose=false;
            }
            if(pose){
                poseBudget--;
                if(dead){sentDeath[p.Id]=true;if(rest)sentRestingPose[p.Id]=true;}
            }
            writer.Write(ActorRecord(p.Id,p.IsOfficer,Session.Link.PeerOfficerRoles));p.Write(writer,pose);updated++;
            if(neighborhoods!=null&&distance>150*150)farBudget--;
        }
        long end=writer.BaseStream.Position;writer.BaseStream.Position=slot;writer.Write((byte)updated);writer.BaseStream.Position=end;
    }
    // District walker IDs occupy fewer than 15 bits. An older guest receives its original IDs.
    const int OfficerRecordFlag=0x8000;
    internal static ushort ActorRecord(int id,bool officer,bool supported)=>(ushort)(id|(officer&&supported?OfficerRecordFlag:0));
    internal static int ActorId(ushort record,out bool officer){
        officer=(record&OfficerRecordFlag)!=0;
        return record&~OfficerRecordFlag;
    }
    public bool Read(BinaryReader reader,int end){
        if(end-reader.BaseStream.Position<2)return false;
        int level=reader.ReadByte();if(level>PopulationScale.PedestrianMax)return false;
        ApplyDensity(level);
        if(neighborhoods!=null){
            if(end-reader.BaseStream.Position<5)return false;
            uint mask=reader.ReadUInt32();if(mask>=(1u<<ZoneCount))return false;ApplyZones(mask);
        }
        if(StreamWalks){
            if(end-reader.BaseStream.Position<9)return false;
            ApplyStreamMask(reader.ReadUInt64());
        }
        int count=reader.ReadByte();if(count>MaxRecords)return false;
        for(int i=0;i<count;i++){
            if(end-reader.BaseStream.Position<2)return false;int id=ActorId(reader.ReadUInt16(),out bool officer);
            if(id>=Count||!Wanted(id))return false;
            var walker=people[id];
            if(walker&&walker.State==CityWalker.Motion.Dead){
                if(reader.BaseStream.Position>=end)return false;
                byte motion=(byte)(reader.ReadByte()&7);reader.BaseStream.Position--;
                if(motion!=(byte)CityWalker.Motion.Dead){RemoveWalker(id);walker=null;}
            }
            if(!walker)walker=id>=CoreCount?Spawn(id,Vector3.zero,0):SpawnInZone(id);else if(!walker.gameObject.activeSelf)walker.gameObject.SetActive(true);
            if(!walker.Read(reader,end))return false;
            walker.SetOfficerRole(officer);
        }
        return reader.BaseStream.Position==end;
    }
    public void SoloAgain(){if(!Ready)return;if(StreamWalks)ApplyStreamMask(0);ApplyDensity(PopulationScale.Pedestrians);if(neighborhoods!=null)ComputeZones();ApplyZones(ActiveZones,true);}
    void OnDestroy(){if(surface.valid)surface.Remove();}
}


