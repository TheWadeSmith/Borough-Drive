using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

public static class ParkedFleetSites {
    [Serializable] public class Car { public string id,role,site; public float x,y,z,yaw,pitch,roll; public int model,paint; }
    [Serializable] public class Station { public string id,name,layout; public float[] pylon,point;public float pylonYaw; }
    [Serializable] public class Layout { public Car[] cars;public Station[] stations; }
    // Read only on request, so loading a district does not parse every stall.
    [Serializable] class StallLayout { public StallRecord[] stalls;public LotRecord[] lots; }
    [Serializable] class StallRecord { public string id,site,source;public float x,z,yaw,width,length; }
    [Serializable] class LotRecord { public string id,name,kind; }
    // One marked or inferred parking stall of a generated district. Position is the stall centre on the ground and heading
    // is the direction a car parked in it faces, so a later dealership can place display cars from this list.
    public readonly struct LotStall {
        public readonly string id,lot,lotName,lotKind,source;
        public readonly Vector3 position;
        public readonly float heading,width,length;
        public LotStall(string id,string lot,string lotName,string lotKind,string source,Vector3 position,float heading,float width,float length){
            this.id=id;this.lot=lot;this.lotName=lotName;this.lotKind=lotKind;this.source=source;this.position=position;this.heading=heading;this.width=width;this.length=length;
        }
    }
    public static string Raw(DistrictData map) => (string)typeof(DistrictData).GetField("parkingLayout")?.GetValue(map);
    // Districts built before parking was generated, and the shipped districts, have no stalls.
    public static List<LotStall> Stalls(DistrictData map){
        var result=new List<LotStall>();
        var raw=map==null?null:Raw(map);
        if(string.IsNullOrEmpty(raw)||map.ground==null)return result;
        var data=Newtonsoft.Json.JsonConvert.DeserializeObject<StallLayout>(raw);
        var lots=new Dictionary<string,LotRecord>();
        foreach(var lot in data?.lots??Array.Empty<LotRecord>())if(lot?.id!=null)lots[lot.id]=lot;
        foreach(var stall in data?.stalls??Array.Empty<StallRecord>()){
            if(stall==null)continue;
            lots.TryGetValue(stall.site??"",out var lot);
            result.Add(new LotStall(stall.id,stall.site,lot?.name??"",lot?.kind??"",stall.source,
                new Vector3(stall.x,map.ground.Height(stall.x,stall.z),stall.z),stall.yaw,stall.width,stall.length));
        }
        return result;
    }
    internal static void Fit(GameObject car,int index,int paint){
        var spec=CityFleet.Road(index);
        car.transform.localScale=Vector3.one;
        car.GetComponent<MeshFilter>().sharedMesh=spec.combined;
        var r=car.GetComponent<MeshRenderer>();r.sharedMaterials=spec.materials;
        var props=new MaterialPropertyBlock();props.SetColor("_BodyTint",CoupeBody.PaintColor(Mathf.Clamp(paint,0,CoupeBody.PaintNames.Length-1)));
        VehicleLampGeometry.Bind(index,props);r.SetPropertyBlock(props);
        TrafficBody.FitCollider(car.GetComponent<BoxCollider>(),index);
    }
    // The generator tilts every baked car to the grade under it with these two slopes. A car left somewhere else is tilted the same way.
    internal static Quaternion Tilted(DistrictGround ground,Vector3 at,float yaw){
        float rad=yaw*Mathf.Deg2Rad;
        var along=new Vector2(Mathf.Sin(rad),Mathf.Cos(rad));var across=new Vector2(along.y,-along.x);
        float Height(Vector2 offset)=>ground.Height(at.x+offset.x,at.z+offset.y);
        float longitudinal=(Height(along*1.35f)-Height(-along*1.35f))/2.7f,lateral=(Height(across*.78f)-Height(-across*.78f))/1.56f;
        float pitch=Mathf.Clamp(-Mathf.Atan(longitudinal)*Mathf.Rad2Deg,-15,15),roll=Mathf.Clamp(Mathf.Atan(lateral)*Mathf.Rad2Deg,-15,15);
        return Quaternion.Euler(pitch,yaw,roll);
    }
    public static void Rebind(GameObject geometry,DistrictData map){
        var group=geometry.transform.Find("Parked fleet and fuel sites");
        var raw=Raw(map);if(string.IsNullOrEmpty(raw))return;
        if(!group){Build(geometry,map);return;}
        var layout=Newtonsoft.Json.JsonConvert.DeserializeObject<Layout>(raw);
        foreach(var entry in layout.cars??Array.Empty<Car>()){
            var tr=group.Find("Parked "+entry.id);
            if(tr)Fit(tr.gameObject,Mathf.Clamp(entry.model,0,DriveCar.Models.Length-1),entry.paint);
        }
    }
    public static void Build(GameObject root,DistrictData map){
        string raw=Raw(map);
        Debug.Log("Parking build on " + root.name + " layout bytes " + (raw?.Length ?? 0)); if(string.IsNullOrEmpty(raw))return;
        var data=Newtonsoft.Json.JsonConvert.DeserializeObject<Layout>(raw);
        var holder=new GameObject("Parked fleet and fuel sites");
        holder.transform.SetParent(root.transform,false);
        var cleanup=holder.AddComponent<ParkedFleetResources>();
        var fleet=CityFleet.Current;
        Debug.Log("Parking fleet " + (bool)fleet + " cars " + (data?.cars?.Length ?? -1)); if(!fleet || data==null)return;
        foreach(var p in data.cars??Array.Empty<Car>()){
            int index=Mathf.Clamp(p.model,0,DriveCar.Models.Length-1);
            var car=new GameObject("Parked "+p.id);car.transform.SetParent(holder.transform,false);
            car.transform.localPosition=new Vector3(p.x,p.y,p.z);car.transform.localRotation=Quaternion.Euler(p.pitch,p.yaw,p.roll);
            car.AddComponent<MeshFilter>();var renderer=car.AddComponent<MeshRenderer>();car.AddComponent<BoxCollider>();
            Fit(car,index,p.paint);
            var lod=car.AddComponent<LODGroup>();lod.localReferencePoint=new Vector3(0,.65f,0);lod.size=4.6f;
            lod.SetLODs(new[]{new LOD(.012f,new Renderer[]{renderer})});
        }
        foreach(var s in data.stations??Array.Empty<Station>()){
            if(string.IsNullOrWhiteSpace(s.name)||s.pylon==null||s.pylon.Length<2)continue;
            var x=s.pylon[0];var z=s.pylon[1];
            foreach(int side in new[]{-1,1}){
                var sign=new GameObject("Station identity");sign.transform.SetParent(holder.transform,false);
                sign.transform.localRotation=Quaternion.Euler(0,s.pylonYaw+90f*side,0);
                sign.transform.localPosition=new Vector3(x,map.ground.Height(x,z)+4.07f,z)-sign.transform.forward*.183f;
                var text=sign.AddComponent<TextMesh>();text.text=s.name;text.fontSize=64;
                text.characterSize=Mathf.Min(.085f,.45f/Mathf.Max(1,s.name.Length));
                text.anchor=TextAnchor.MiddleCenter;text.alignment=TextAlignment.Center;text.color=new Color(.30f,.075f,.04f);
            }
        }
    }
}
// Every baked car is a record. It stays a cheap static proxy until a player comes near; StreetTraffic then swaps a
// parked traffic vehicle into one of its lot slots (boardable, damageable, pushable) and the proxy hides. When the
// player moves on, or leaves one behind, the vehicle's state is written back here and the proxy shows it again.
public sealed class ParkedFleetResources:MonoBehaviour {
    public readonly List<UnityEngine.Object> created=new List<UnityEngine.Object>();
    enum Phase:byte {Original,Live,Parked,Gone}
    sealed class Record {
        public Transform body;public VehicleWear wear;
        public int model=-1,paint;
        public Phase phase;public int slot=-1;
        public bool left,touched,dirty;
        public ParkedCar car;public Vector3 livePosition;
    }
    public const int RecordBatch=8,RecordBytes=1+RecordBatch*(2+1+35);
    Record[] records=Array.Empty<Record>();
    readonly Dictionary<Transform,int> siteIds=new();
    readonly List<Transform> sites=new();
    readonly List<int> touched=new(),dirtyQueue=new(),outgoing=new();
    readonly List<(float distance,int record)> nearScratch=new();
    uint[] masks=Array.Empty<uint>();
    int nextWord,changedWord=-1,touchCursor;
    DistrictData map;
    internal int Count=>records.Length;
    internal void IndexCars(DistrictData district){
        map=district;
        siteIds.Clear();sites.Clear();touched.Clear();dirtyQueue.Clear();touchCursor=0;
        foreach(Transform child in transform)
            if(child.name.StartsWith("Parked ",StringComparison.Ordinal)&&child.GetComponent<BoxCollider>())sites.Add(child);
        sites.Sort((a,b)=>string.CompareOrdinal(a.name,b.name));
        for(int i=0;i<sites.Count;i++)siteIds[sites[i]]=i;
        masks=new uint[(sites.Count+31)/32];nextWord=0;changedWord=-1;
        var baked=new Dictionary<string,ParkedFleetSites.Car>();
        var raw=district==null?null:ParkedFleetSites.Raw(district);
        if(!string.IsNullOrEmpty(raw))
            foreach(var car in Newtonsoft.Json.JsonConvert.DeserializeObject<ParkedFleetSites.Layout>(raw)?.cars??Array.Empty<ParkedFleetSites.Car>())
                if(car?.id!=null)baked["Parked "+car.id]=car;
        records=new Record[sites.Count];
        for(int i=0;i<records.Length;i++){
            var record=records[i]=new Record{body=sites[i]};
            if(baked.TryGetValue(sites[i].name,out var entry)){
                record.model=Mathf.Clamp(entry.model,0,DriveCar.Models.Length-1);
                record.paint=Mathf.Clamp(entry.paint,0,CoupeBody.PaintNames.Length-1);
            }else if(sites[i].TryGetComponent<MeshFilter>(out var filter))
                record.model=Array.FindIndex(CityFleet.Current.vehicles,v=>v.combined==filter.sharedMesh);
        }
    }
    VehicleWear Wear(int id){
        var record=records[id];
        if(record.wear)return record.wear;
        if(record.model<0)return null;
        var wear=record.body.GetComponent<VehicleWear>();
        if(!wear){wear=record.body.gameObject.AddComponent<VehicleWear>();wear.Bind(record.model,null,record.body.GetComponent<Renderer>());}
        return record.wear=wear;
    }
    void Touch(int id){
        var record=records[id];
        if(!record.touched){record.touched=true;touched.Add(id);}
        if(!record.dirty){record.dirty=true;dirtyQueue.Add(id);}
    }
    void ClearDamage(int id){
        masks[id/32]&=~(1u<<(id%32));damagedSites.Remove(id);
        if(prioritySite==id)prioritySite=-1;
    }
    internal VehicleWear Hit(Transform target){
        if(!siteIds.TryGetValue(target,out int id))return null;
        var wear=Wear(id);if(!wear)return null;
        wear.Authoritative=true;
        if(records[id].phase!=Phase.Original){Touch(id);return wear;}
        masks[id/32]|=1u<<(id%32);changedWord=id/32;return wear;
    }
    readonly List<int> damagedSites=new();
    int siteCursor,prioritySite=-1;
    internal VehicleWear BulletTarget(Transform target){
        if(!siteIds.TryGetValue(target,out int id))return null;
        var wear=Wear(id);if(!wear)return null;
        wear.Authoritative=true;
        if(records[id].phase!=Phase.Original){Touch(id);return wear;}
        if(!damagedSites.Contains(id))damagedSites.Add(id);
        prioritySite=id;return wear;
    }
    internal bool TryImpactProxy(Transform target,out int id)=>
        siteIds.TryGetValue(target,out id)&&ImpactProxy(id);
    internal Transform ImpactProxy(int id)=>(uint)id<(uint)records.Length&&records[id].model>=0&&
        records[id].phase!=Phase.Gone?records[id].body:null;
    internal int LiveSlot(int id)=>records[id].slot<0?-1:StreetTraffic.Capacity+records[id].slot;
    // ---- lot cars: the host's side of the swap between a proxy and a live traffic slot ----
    internal bool IsLive(int id)=>records[id].phase==Phase.Live;
    internal bool Left(int id)=>records[id].left;
    internal void MarkLeft(int id)=>records[id].left=true;
    internal void Track(int id,Vector3 position)=>records[id].livePosition=position;
    internal static bool Damaged(ParkedCar car)=>car.wear!=0||car.condition<100||car.abandoned;
    // The nearest cars to a player, standing, taken or left behind, that a player could walk up to.
    internal void Nearest(Vector3 at,float reach,int take,List<int> into){
        into.Clear();nearScratch.Clear();
        float limit=reach*reach;
        for(int i=0;i<records.Length;i++){
            var record=records[i];
            if(record.phase==Phase.Gone||record.model<0)continue;
            float distance=((record.phase==Phase.Live?record.livePosition:record.body.position)-at).sqrMagnitude;
            if(distance<=limit)nearScratch.Add((distance,i));
        }
        nearScratch.Sort((a,b)=>a.distance.CompareTo(b.distance));
        for(int i=0;i<nearScratch.Count&&i<take;i++)into.Add(nearScratch[i].record);
    }
    // The car as a traffic vehicle would be parked: the baked placement, or whatever was last left here, with the proxy's wear.
    internal ParkedCar State(int id){
        var record=records[id];
        var car=record.phase==Phase.Original?new ParkedCar{valid=true,position=record.body.position,yaw=record.body.eulerAngles.y,
            condition=100,model=(byte)record.model,paint=(byte)record.paint}:record.car;
        if(record.phase!=Phase.Live&&record.wear){
            if((record.wear.State>>20)!=(car.wear>>20))car.condition=record.wear.Condition;
            car.wear=record.wear.State;
        }
        return car;
    }
    internal ParkedCar Take(int id,int slot){
        var record=records[id];var car=State(id);
        ClearDamage(id);
        record.car=car;record.phase=Phase.Live;record.slot=slot;record.livePosition=car.position;
        record.body.gameObject.SetActive(false);Touch(id);
        return car;
    }
    internal void Release(int id,ParkedCar car,bool gone){
        var record=records[id];record.slot=-1;
        if(gone){record.phase=Phase.Gone;record.body.gameObject.SetActive(false);}
        else Show(id,car);
        Touch(id);
    }
    void Show(int id,ParkedCar car){
        var record=records[id];var tr=record.body;
        record.phase=Phase.Parked;record.car=car;record.slot=-1;
        // Clear dents first so loose panels return to the body they came from before the mesh changes.
        if(record.wear)record.wear.SetState(0,false);
        tr.SetPositionAndRotation(car.position,ParkedFleetSites.Tilted(map.ground,car.position,car.yaw));
        record.model=car.model;record.paint=car.paint;
        ParkedFleetSites.Fit(tr.gameObject,car.model,car.paint);
        if(car.wear!=0||record.wear){
            var wear=Wear(id);
            wear.Bind(car.model,null,tr.GetComponent<Renderer>());wear.SetState(car.wear,false);
        }
        tr.gameObject.SetActive(true);
    }
    // A car a player left behind goes away under the rules traffic uses for any abandoned car: damaged or flagged, and out of sight.
    internal void Sweep(Func<Vector3,bool> vacant){
        for(int i=0;i<touched.Count;i++){
            int id=touched[i];var record=records[id];
            if(record.phase!=Phase.Parked||!record.left)continue;
            var car=State(id);
            if(Damaged(car)&&vacant(car.position))Release(id,car,true);
        }
    }
    // Guest side: the host decides where every touched car is.
    void ApplyLive(int id,int slot){var record=records[id];record.phase=Phase.Live;record.slot=slot;record.body.gameObject.SetActive(false);}
    void ApplyGone(int id){var record=records[id];record.phase=Phase.Gone;record.slot=-1;record.body.gameObject.SetActive(false);}
    void ApplyParked(int id,ParkedCar car){
        var record=records[id];
        bool same=record.phase==Phase.Parked&&record.model==car.model&&record.paint==car.paint&&
            (record.car.position-car.position).sqrMagnitude<.0004f&&Mathf.Abs(Mathf.DeltaAngle(record.car.yaw,car.yaw))<1;
        if(same){
            record.car=car;
            if(car.wear!=0||record.wear){var wear=Wear(id);wear.Authoritative=false;wear.SetState(car.wear);}
            return;
        }
        Show(id,car);
        if(record.wear)record.wear.Authoritative=false;
    }
    // Send changed sites promptly and cycle every word for newly joined peers.
    internal static void Write(ParkedFleetResources fleet,System.IO.BinaryWriter writer){
        int word=-1;uint mask=0;
        if(fleet&&fleet.masks.Length>0){
            word=fleet.changedWord>=0?fleet.changedWord:fleet.nextWord;
            fleet.changedWord=-1;fleet.nextWord=(fleet.nextWord+1)%fleet.masks.Length;
            mask=fleet.masks[word];
        }
        writer.Write(word);writer.Write(mask);
        int site=-1;
        if(fleet&&fleet.damagedSites.Count>0){
            site=fleet.prioritySite>=0?fleet.prioritySite:fleet.damagedSites[fleet.siteCursor++%fleet.damagedSites.Count];
            fleet.prioritySite=-1;
        }
        writer.Write(site);if(site>=0)writer.Write(fleet.Wear(site).State);
        WriteRecords(fleet,writer);
    }
    // Changed cars first, then a slow cycle through every touched car so a guest who joins late catches up.
    static void WriteRecords(ParkedFleetResources fleet,System.IO.BinaryWriter writer){
        if(!fleet){writer.Write((byte)0);return;}
        fleet.outgoing.Clear();
        while(fleet.dirtyQueue.Count>0&&fleet.outgoing.Count<RecordBatch){
            int id=fleet.dirtyQueue[0];fleet.dirtyQueue.RemoveAt(0);fleet.records[id].dirty=false;
            if(!fleet.outgoing.Contains(id))fleet.outgoing.Add(id);
        }
        for(int fill=0;fill<2&&fleet.touched.Count>0&&fleet.outgoing.Count<RecordBatch;fill++){
            int id=fleet.touched[fleet.touchCursor%fleet.touched.Count];fleet.touchCursor=(fleet.touchCursor+1)%fleet.touched.Count;
            if(!fleet.outgoing.Contains(id))fleet.outgoing.Add(id);
        }
        writer.Write((byte)fleet.outgoing.Count);
        foreach(int id in fleet.outgoing){
            var record=fleet.records[id];
            writer.Write((ushort)id);writer.Write((byte)record.phase);
            if(record.phase==Phase.Live)writer.Write((byte)record.slot);
            else if(record.phase==Phase.Parked)fleet.State(id).Write(writer);
        }
    }
    internal static bool Read(ParkedFleetResources fleet,System.IO.BinaryReader reader,int end){
        return ReadDamage(fleet,reader,end)&&ReadRecords(fleet,reader,end);
    }
    static bool ReadDamage(ParkedFleetResources fleet,System.IO.BinaryReader reader,int end){
        if(end-reader.BaseStream.Position<8)return false;
        int word=reader.ReadInt32();uint mask=reader.ReadUInt32();
        if(end-reader.BaseStream.Position<4)return false;
        int site=reader.ReadInt32();
        if(site>=0){
            if(!fleet||site>=fleet.sites.Count||end-reader.BaseStream.Position<4)return false;
            uint state=reader.ReadUInt32();if(!VehicleWear.Valid(state))return false;
            var item=fleet.records[site].phase==Phase.Original?fleet.Wear(site):null;if(item){item.Authoritative=false;item.SetState(state);}
        }else if(site!= -1)return false;
        if(word==-1)return mask==0;
        if(!fleet||word<0||word>=fleet.masks.Length)return false;
        uint changed=mask^fleet.masks[word];fleet.masks[word]=mask;
        for(int bit=0;bit<32;bit++){
            uint flag=1u<<bit;if((changed&flag)==0)continue;
            int id=word*32+bit;if(id>=fleet.sites.Count)return false;
            if(fleet.records[id].phase!=Phase.Original)continue;
            var wear=fleet.Wear(id);if(wear){wear.Authoritative=false;wear.SetState((mask&flag)!=0?VehicleWear.WreckState:0);}
        }
        return true;
    }
    static bool ReadRecords(ParkedFleetResources fleet,System.IO.BinaryReader reader,int end){
        if(end-reader.BaseStream.Position<1)return false;
        int count=reader.ReadByte();
        if(count>RecordBatch||count>0&&!fleet)return false;
        for(int i=0;i<count;i++){
            if(end-reader.BaseStream.Position<3)return false;
            int id=reader.ReadUInt16();var phase=(Phase)reader.ReadByte();
            if(id>=fleet.records.Length)return false;
            switch(phase){
                case Phase.Live:
                    if(end-reader.BaseStream.Position<1)return false;
                    int slot=reader.ReadByte();if(slot>=StreetTraffic.LotSlots)return false;
                    fleet.ApplyLive(id,slot);break;
                case Phase.Parked:
                    if(!ParkedCar.Read(reader,end,out var car,fleet.map))return false;
                    fleet.ApplyParked(id,car);break;
                case Phase.Gone:fleet.ApplyGone(id);break;
                default:return false;
            }
        }
        return true;
    }
    void OnDestroy(){foreach(var item in created)if(item)Destroy(item);}
}
