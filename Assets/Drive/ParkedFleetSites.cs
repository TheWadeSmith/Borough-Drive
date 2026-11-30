using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

public static class ParkedFleetSites {
    [Serializable] public class Car { public string id,role,site; public float x,y,z,yaw,pitch,roll; public int model,paint; }
    [Serializable] public class Station { public string id,name,layout; public float[] pylon,point;public float pylonYaw; }
    [Serializable] public class Layout { public Car[] cars;public Station[] stations; }
    public static string Raw(DistrictData map) => (string)typeof(DistrictData).GetField("parkingLayout")?.GetValue(map);
    static void Fit(GameObject car,int index,int paint){
        var spec=CityFleet.Road(index);
        car.transform.localScale=Vector3.one;
        car.GetComponent<MeshFilter>().sharedMesh=spec.combined;
        var r=car.GetComponent<MeshRenderer>();r.sharedMaterials=spec.materials;
        var props=new MaterialPropertyBlock();props.SetColor("_BodyTint",CoupeBody.PaintColor(Mathf.Clamp(paint,0,CoupeBody.PaintNames.Length-1)));r.SetPropertyBlock(props);
        TrafficBody.FitCollider(car.GetComponent<BoxCollider>(),index);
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
public sealed class ParkedFleetResources:MonoBehaviour {
    public readonly List<UnityEngine.Object> created=new List<UnityEngine.Object>();
    readonly Dictionary<Transform,int> siteIds=new();
    readonly List<Transform> sites=new();
    uint[] masks=Array.Empty<uint>();
    int nextWord,changedWord=-1;
    internal void IndexCars(){
        siteIds.Clear();sites.Clear();
        foreach(Transform child in transform)
            if(child.name.StartsWith("Parked ",StringComparison.Ordinal)&&child.GetComponent<BoxCollider>())sites.Add(child);
        sites.Sort((a,b)=>string.CompareOrdinal(a.name,b.name));
        for(int i=0;i<sites.Count;i++)siteIds[sites[i]]=i;
        masks=new uint[(sites.Count+31)/32];nextWord=0;changedWord=-1;
    }
    VehicleWear Wear(int id){
        var tr=sites[id];
        if(tr.TryGetComponent<VehicleWear>(out var wear))return wear;
        var mesh=tr.GetComponent<MeshFilter>().sharedMesh;
        int model=Array.FindIndex(CityFleet.Current.vehicles,v=>v.combined==mesh);
        if(model<0)return null;
        wear=tr.gameObject.AddComponent<VehicleWear>();
        wear.Bind(model,null,tr.GetComponent<Renderer>());return wear;
    }
    internal VehicleWear Hit(Transform target){
        if(!siteIds.TryGetValue(target,out int id))return null;
        var wear=Wear(id);if(!wear)return null;
        wear.Authoritative=true;masks[id/32]|=1u<<(id%32);changedWord=id/32;return wear;
    }
    readonly List<int> damagedSites=new();
    int siteCursor,prioritySite=-1;
    internal VehicleWear BulletTarget(Transform target){
        if(!siteIds.TryGetValue(target,out int id))return null;
        var wear=Wear(id);if(!wear)return null;
        wear.Authoritative=true;if(!damagedSites.Contains(id))damagedSites.Add(id);
        prioritySite=id;return wear;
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
    }
    internal static bool Read(ParkedFleetResources fleet,System.IO.BinaryReader reader,int end){
        if(end-reader.BaseStream.Position<8)return false;
        int word=reader.ReadInt32();uint mask=reader.ReadUInt32();
        if(end-reader.BaseStream.Position<4)return false;
        int site=reader.ReadInt32();
        if(site>=0){
            if(!fleet||site>=fleet.sites.Count||end-reader.BaseStream.Position<4)return false;
            uint state=reader.ReadUInt32();if(!VehicleWear.Valid(state))return false;
            var item=fleet.Wear(site);if(item){item.Authoritative=false;item.SetState(state);}
        }else if(site!= -1)return false;
        if(word==-1)return mask==0;
        if(!fleet||word<0||word>=fleet.masks.Length)return false;
        uint changed=mask^fleet.masks[word];fleet.masks[word]=mask;
        for(int bit=0;bit<32;bit++){
            uint flag=1u<<bit;if((changed&flag)==0)continue;
            int id=word*32+bit;if(id>=fleet.sites.Count)return false;
            var wear=fleet.Wear(id);if(wear){wear.Authoritative=false;wear.SetState((mask&flag)!=0?VehicleWear.WreckState:0);}
        }
        return true;
    }
    void OnDestroy(){foreach(var item in created)if(item)Destroy(item);}
}


