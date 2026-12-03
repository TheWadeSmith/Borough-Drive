using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

public sealed class DistrictFurniture : MonoBehaviour
{
    DistrictSession session;
    public DistrictData Map=>session.Map;
    readonly List<FurnitureTile> tiles=new();
    readonly List<Item> items=new();
    readonly HashSet<FurnitureTile> streamedTiles=new();
    Item[] streamed=Array.Empty<Item>();
    readonly List<int> history=new();
    readonly Queue<(int id,ushort speed)> requests=new();
    // A guest hides the impacted fence or sign until the host confirms or the prediction expires.
    readonly Dictionary<int,(float deadline,Vector3 impact)> breakPredictions=new();
    readonly List<int> expiredPredictions=new();
    int sent;
    sealed class Item
    {
        public Vector3 basePoint;
        public int hits,limit;
        public bool broken, fence;
        public GameObject prop;
        public FurnitureTile paneTile,streamedTile;
        public Action extinguish;
    }
    Item At(int id)
    {
        if((uint)id<(uint)items.Count)return items[id];
        int offset=id-TownRoadside.FirstOwner;
        return (uint)offset<(uint)streamed.Length?streamed[offset]:null;
    }

    internal void InitializeStreamed(List<Vector3> positions)
    {
        streamed=new Item[positions.Count];
        for(int i=0;i<positions.Count;i++)streamed[i]=new Item{basePoint=positions[i],limit=3,fence=true};
    }

    internal void BindStreamed(FurnitureTile tile,int[] ids)
    {
        foreach(int id in ids)At(id).streamedTile=tile;
        streamedTiles.Add(tile);
        foreach(int id in ids)
            if(Hidden(id)){tile.Remove(id,null);break;}
    }

    internal void UnbindStreamed(FurnitureTile tile,int[] ids)
    {
        streamedTiles.Remove(tile);
        foreach(int id in ids)
        {
            var item=At(id);
            if(item!=null && item.streamedTile==tile)item.streamedTile=null;
        }
    }

    public bool Broken(int id)=>At(id)?.broken==true;
    internal bool Hidden(int id)=>Broken(id)||breakPredictions.ContainsKey(id);
    static int Strength(string kind)=>kind switch{
        "litter bin" or "recycling bin" or "news box"=>2,
        "fence section" or "guardrail span"=>3,
        "bench" or "mailbox" or "notice column" or "planter" or "telephone kiosk" or "telephone booth"=>3,
        "bus stop" or "bicycle rack" or "street cabinet" or "newsstand" or "ticket kiosk" or "shelter" or "picnic shelter" or "gazebo" or "canopy" or "fire hydrant" or "drinking fountain" or "flagpole"=>5,
        _=>0
    };
    public void Build(DistrictSession owner,GameObject geometry){
        session=owner;
        if(Map.streetObjects!=null)foreach(var x in Map.streetObjects){
            items.Add(new Item{basePoint=new Vector3(x.x,Map.ground.Height(x.x,x.z),x.z),limit=Strength(x.kind),fence=x.kind is "fence section" or "guardrail span"});
        }
        foreach(var f in geometry.GetComponentsInChildren<MeshFilter>()){
            if(!f.name.StartsWith("Street furniture ")&&!f.name.StartsWith("CivicSigns "))continue;
            if(!f.sharedMesh||!f.sharedMesh.isReadable)continue;
            var part=f.gameObject.AddComponent<FurnitureTile>();part.district=this;tiles.Add(part);
        }
        StreetFurnitureClearance.Prepare(this,session,geometry,Map.furnitureTraffic);
        PlaceLondonPrefabs();
        CurbFurniture.Place(this,session,geometry);
        var meshes=Array.FindAll(geometry.GetComponentsInChildren<MeshFilter>(),f=>f.name.StartsWith("Storefront glazing")&&f.sharedMesh&&f.sharedMesh.isReadable);
        Array.Sort(meshes,(a,b)=>string.CompareOrdinal(a.name,b.name));
        // Fixed offset keeps window IDs independent of curb placement.
        while(items.Count<(Map.streetObjects?.Length??0)+32)items.Add(new Item());
        foreach(var f in meshes){
            var mesh=f.sharedMesh;var vertices=mesh.vertices;var faces=mesh.triangles;
            if(faces.Length%6!=0)continue;
            var tile=f.gameObject.AddComponent<FurnitureTile>();tile.district=this;tile.paneStart=items.Count;
            var collider=f.GetComponent<MeshCollider>();if(!collider)collider=f.gameObject.AddComponent<MeshCollider>();
            collider.sharedMesh=mesh;
            for(int i=0;i<faces.Length;i+=6){
                Vector3 centre=(vertices[faces[i]]+vertices[faces[i+2]])*.5f;
                items.Add(new Item{basePoint=centre,limit=1,paneTile=tile});
            }
        }
        if(session.Town)
        {
            foreach(var surface in geometry.GetComponentsInChildren<MeshRenderer>())
            {
                var material=surface.sharedMaterial;
                if(!material || !material.shader || material.shader.name!="Borough/Streetscape")continue;
                TownRoadside.Attach(session,this,material);
                break;
            }
        }
    }
    void PlaceLondonPrefabs(){
        if(Map.streetObjects==null || !DistrictLandscape.IsLondon(session))return;
        var selected=new HashSet<int>();
        var kit=CityAssetSet.Current;
        for(int i=0;i<Map.streetObjects.Length;i++){
            if(StreetFurnitureClearance.Withheld(this,i))continue;
            var obj=Map.streetObjects[i];
            if(obj.body==null || obj.body.Length!=2 || obj.body[1]<=0)continue;
            GameObject prefab;Vector3 size;
            switch(obj.kind){
                case "telephone booth": prefab=kit.londonPhone;size=new Vector3(.86f,2.28f,.76f);break;
                case "mailbox": prefab=kit.londonPillar;size=new Vector3(.60f,1.30f,.55f);break;
                case "litter bin": prefab=kit.londonBin;size=new Vector3(.56f,.93f,.56f);break;
                default:continue;
            }
            if(!prefab)continue;
            var pos=items[i].basePoint+Vector3.up*.14f;
            var facing=DistrictLandscape.FaceNearestRoad(Map,new Vector2(pos.x,pos.z));
            var prop=DistrictLandscape.Fit(prefab,transform,pos,facing,size,true);
            if(!prop||!StreetFurnitureClearance.Fits(this,prop,false))continue;
            items[i].prop=prop;
            var part=prop.AddComponent<FurnitureTile>();part.district=this;part.standalone=i;
            selected.Add(i);
        }
        if(selected.Count>0)foreach(var tile in tiles)tile.HideReplaced(selected);
    }
    internal void AddProp(GameObject prop,string kind,int slot){
        // Candidate slots are stable even when a particular curb is obstructed.
        int id=(Map.streetObjects?.Length??0)+slot;
        while(items.Count<=id)items.Add(new Item());
        items[id]=new Item{prop=prop,basePoint=prop.transform.position,limit=Strength(kind)};
        var tile=prop.AddComponent<FurnitureTile>();tile.district=this;tile.standalone=id;
    }
    internal int ReserveRoadFixtures(int count){
        int first=items.Count;
        for(int i=0;i<count;i++)items.Add(new Item());
        return first;
    }
    internal void AddSignal(GameObject mast,int id,Action extinguish)=>SetRoadFixture(mast,id,5,extinguish);
    internal void AddSignPost(GameObject post,int id)=>SetRoadFixture(post,id,3,null);
    void SetRoadFixture(GameObject prop,int id,int limit,Action extinguish){
        var tile=prop.AddComponent<FurnitureTile>();tile.district=this;tile.standalone=id;
        items[id]=new Item{prop=prop,basePoint=prop.transform.position,limit=limit,extinguish=extinguish};
    }
    internal List<int> Nearby(Bounds bounds,string tile,bool signs){
        bounds.Expand(new Vector3(32,100,32));var list=new List<int>();
        for(int i=0;i<(Map.streetObjects?.Length??0);i++){
            if(signs&&items[i].fence)continue;
            var p=items[i].basePoint;
            if(!bounds.Contains(p))continue;
            if(signs||tile==$"[{Mathf.FloorToInt(p.x/96)},{Mathf.FloorToInt(p.z/96)}]")list.Add(i);
        }
        return list;
    }
    internal int Nearest(Vector3 point,List<int> candidates){
        float best=float.PositiveInfinity;int id=-1;
        foreach(int i in candidates){
            var d=items[i].basePoint-point;float dist=d.x*d.x+d.z*d.z;
            if(dist<best){best=dist;id=i;}
        }
        return id;
    }
    public bool Shoot(Collider collider,Vector3 at,Vector3 direction,int triangle=-1){
        var tile=collider.GetComponentInParent<FurnitureTile>();if(!tile||tile.district!=this)return false;
        int id=tile.Identify(at,triangle);
        var item=At(id);
        if(item==null||item.limit==0||item.fence||item.extinguish!=null||item.broken)return false;
        if(++item.hits>=item.limit)Break(id,direction*3.2f,true);
        return true;
    }
    internal bool IsFence(int id)=>At(id)?.fence==true;
    internal const float FenceThreshold=2+3*.85f;
    internal void HitFences(SortedSet<int> panels,Collision collision,DriveCar car,Vector3 forward,
                           float speed,float closing,bool blocked){
        if(!session.Ready||panels.Count==0)return;
        bool guest=session.Link.IsGuest;
        if(guest&&requests.Count+panels.Count>16)return;
        var impact=forward*closing;
        if(guest){
            // Hide every span before rebuilding. The host checks each existing
            // request independently and supplies the replicated break history.
            foreach(int id in panels){
                requests.Enqueue((id+1,(ushort)Mathf.CeilToInt(Mathf.Min(90,closing)*100)));
                breakPredictions.Add(id,(Time.unscaledTime+2,impact));
            }
            ChangeTile(panels.Min,null);
            // A bumper can overlap a fence tile boundary.
            foreach(int id in panels)if(id!=panels.Min)ChangeTile(id,null);
        }else foreach(int id in panels)Break(id,impact,true);

        if(blocked)return;
        var body=car.Body;
        float residual=BreakawayPole.Residual(closing,FenceThreshold*Mathf.Sqrt(panels.Count),
                                               body.mass,42*panels.Count);
        // Return only the fence's arrested forward component. A simultaneous
        // wall, vehicle collision or tangential solver work keeps its impulse.
        float target=Mathf.Max(0,speed-(closing-residual));
        float missing=target-Vector3.Dot(body.linearVelocity,forward);
        float fenceDelta=Mathf.Abs(Vector3.Dot(collision.impulse,forward))/body.mass;
        if(missing>0&&fenceDelta>0)
            body.linearVelocity+=forward*Mathf.Min(missing,fenceDelta);
    }
    void Update(){
        if(breakPredictions.Count==0)return;
        expiredPredictions.Clear();
        foreach(var pending in breakPredictions)
            if(Time.unscaledTime>=pending.Value.deadline)expiredPredictions.Add(pending.Key);
        foreach(int id in expiredPredictions){
            breakPredictions.Remove(id);
            var item=At(id);
            if(item!=null&&item.prop)item.prop.SetActive(true);
            else ChangeTile(id,null);
        }
    }
    void ChangeTile(int id,FractureFragments debris){
        var item=At(id);
        if(item==null)return;
        if(id>=TownRoadside.FirstOwner){
            if(item.streamedTile)item.streamedTile.Remove(id,debris);
            return;
        }
        foreach(var tile in tiles){
            var bounds=tile.Bounds;
            var point=item.basePoint;
            point.y=bounds.center.y;
            if(bounds.SqrDistance(point)<20*20)tile.Remove(id,debris);
        }
    }
    public bool Crash(int id,Vector3 impact){
        var item=At(id);
        if(!session.Ready||item==null||item.broken||item.limit==0||impact.magnitude<2+item.limit*.85f)return false;
        if(session.Link.IsGuest){
            if(requests.Count>=16)return false;
            requests.Enqueue((id+1,(ushort)(Mathf.Min(90,impact.magnitude)*100)));
        }else Break(id,impact,true);
        return true;
    }
    // A guest clears a sheared post at once. The host's replicated break supplies the debris.
    internal bool Shear(int id,Vector3 impact){
        if(Hidden(id)||!Crash(id,impact))return false;
        if(session.Link.IsGuest){
            breakPredictions.Add(id,(Time.unscaledTime+2,impact));
            At(id).prop.SetActive(false);
        }
        return true;
    }
    void Break(int id,Vector3 push,bool show){
        var item=At(id);if(item==null||item.broken||item.limit==0)return;
        breakPredictions.Remove(id);
        item.broken=true;history.Add(id);
        if(show)session.Feel.Play(CityFeel.Cue.Break,Mathf.Clamp(push.magnitude*.12f,.35f,1),item.basePoint);
        var debris=show?new FractureFragments(transform,item.basePoint,push):null;
        if(item.paneTile){
            item.paneTile.Remove(id,debris);
        }else if(item.prop){
            if(item.extinguish!=null){
                item.extinguish();
                debris?.CopyMast(item.prop,"Galvanized mast");
            }else debris?.CopyProp(item.prop);
            item.prop.SetActive(false);
        }else ChangeTile(id,debris);
        bool breakaway=item.fence||item.prop&&item.prop.GetComponent<SignMount>();
        debris?.Finish(breakaway?session.Car:null);
    }
    public bool HasRequest=>requests.Count>0;
    public void WriteRequest(BinaryWriter w){
        var request=requests.Count>0?requests.Dequeue():default;
        w.Write(request.id);w.Write(request.speed);
    }
    public void Accept(BinaryReader r,Vector3 car){
        int id=r.ReadInt32()-1;float speed=r.ReadUInt16()*.01f;
        var item=At(id);
        if(item==null||speed>90)return;
        var delta=item.basePoint-car;
        if(delta.sqrMagnitude<=Mathf.Pow(6+Mathf.Min(speed*.15f,8),2))Crash(id,(delta.sqrMagnitude>.001f?delta.normalized:Vector3.forward)*speed);
    }
    public void Write(BinaryWriter w,bool full){
        if(full)sent=0;
        int n=Math.Min(32,history.Count-sent);w.Write((byte)n);
        for(int i=0;i<n;i++)w.Write(history[sent++]);
    }
    public bool Read(BinaryReader r,int end){
        if(r.BaseStream.Position>=end)return false;
        int n=r.ReadByte();if(n>32||end-r.BaseStream.Position<n*4)return false;
        for(int i=0;i<n;i++){
            int id=r.ReadInt32();var item=At(id);if(item==null)return false;
            var push=breakPredictions.TryGetValue(id,out var predicted)?predicted.impact:Vector3.forward*2;
            bool show=(id<TownRoadside.FirstOwner || item.streamedTile) && (item.basePoint-session.PlayerPosition).sqrMagnitude<45*45;
            Break(id,push,show);
        }
        return true;
    }
    public void Join(){
        requests.Clear();breakPredictions.Clear();sent=0;
        foreach(var item in items){if(item.broken&&item.paneTile)item.paneTile.Restore();item.hits=0;item.broken=false;if(item.prop)item.prop.SetActive(true);}
        foreach(var tile in tiles)tile.Restore();
        foreach(var item in streamed){item.hits=0;item.broken=false;}
        foreach(var tile in streamedTiles)if(tile)tile.Restore();
        foreach(var piece in GetComponentsInChildren<FurnitureFragment>())Destroy(piece.gameObject);
        history.Clear();
    }
}
