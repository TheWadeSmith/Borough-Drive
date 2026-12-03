using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

// The same catalogue is built from the loaded street survey in every district.
public sealed class CareerStreets
{
    [Serializable] public class Building { public string osm,name,use; public float x,z; public Address[] addresses; }
    [Serializable] public class Address { public string address; }
    [Serializable] public class Stop {
        public string name,street; public Vector3 door,curb; public int node;
    }
    public readonly List<Stop> food=new(),packages=new(),homes=new(),curbs=new();
    readonly StreetGraph graph,navigation;
    readonly DistrictBoundary.RoadClipper routeBounds;
    readonly Dictionary<Stop,StreetGraph.Snap> curbRoads=new();
    readonly DistrictData map;
    readonly List<Stop> parcelShops=new();
    public CareerStreets(DistrictData data,bool generated=false){
        map=data;graph=new StreetGraph(map.roads);
        if(generated&&map.Boundary)routeBounds=map.Boundary.MakeRoadClipper();
        navigation=routeBounds!=null?new StreetGraph(map.roads,routeBounds):graph;
        foreach(var shop in map.shopSigns??Array.Empty<ShopSign>()){
            if(string.IsNullOrWhiteSpace(shop.tenant))continue;
            var point=new Vector2(shop.x,shop.z)+new Vector2(shop.nx,shop.nz)*.9f;
            if(shop.kind=="restaurant")
            {
                if(food.Count<64&&!food.Exists(s=>s.name==shop.tenant))
                {
                    var stop=Place(point,shop.tenant,5);
                    if(stop!=null)food.Add(stop);
                }
            }
            else if(shop.kind=="post_office"||shop.kind=="parcel_locker"||shop.kind=="courier")
                AddParcelStop(packages,point,shop.tenant);
            else if(shop.kind is "shop" or "yes" or "general" or "convenience" or "books" or "hardware" or "gift" or "furniture")
                AddParcelStop(parcelShops,point,shop.tenant);
        }
        foreach(var h in map.buildings??Array.Empty<Building>()){
            if(homes.Count>=120)break;
            if(!(h.use=="house"||h.use=="apartments"||h.use=="residential"||h.use=="detached"||h.use=="semidetached_house"||h.use=="terrace"))continue;
            string address=h.addresses?.Length>0?h.addresses[0].address:h.name;
            if(string.IsNullOrWhiteSpace(address))continue;
            var door=BuildingDoor(h);
            if(!door.HasValue)continue;
            var stop=Place(door.Value,address,4,clearDoor:true);
            if(stop!=null)homes.Add(stop);
        }
        packages.AddRange(parcelShops);
        curbs.AddRange(food);curbs.AddRange(homes);
        foreach(var p in map.places??Array.Empty<DistrictPlace>()){
            if(curbs.Count>=220)break;
            if(string.IsNullOrWhiteSpace(p.name))continue;
            if(p.icon is "post_office" or "parcel_locker")
                AddParcelStop(packages,new Vector2(p.x,p.z),p.name);
            var stop=Place(new Vector2(p.x,p.z),p.name,12);if(stop!=null)curbs.Add(stop);
        }
        if(packages.Count==0)
        {
            foreach(var building in map.buildings??Array.Empty<Building>())
            {
                if(building.use is not ("commercial" or "retail" or "warehouse" or "industrial" or "supermarket"))continue;
                var door=BuildingDoor(building);
                if(!door.HasValue)continue;
                AddParcelStop(packages,door.Value,"Neighborhood Parcel Depot");
                if(packages.Count>0)break;
            }
        }
    }
    Vector2? BuildingDoor(Building building)
    {
        var centre=new Vector2(building.x,building.z);
        var road=Road(centre);
        if(road.node<0)return null;
        // Find the street-facing wall, then stand outside its collision surface.
        Vector3 origin=Ground(road.pos)+Vector3.up*1.25f;
        var ray=Ground(centre)+Vector3.up*1.25f-origin;
        if(!Physics.Raycast(origin,ray.normalized,out var hit,ray.magnitude+4,~0,QueryTriggerInteraction.Ignore)||
            Mathf.Abs(hit.normal.y)>.35f||hit.rigidbody||hit.collider.GetComponentInParent<CityWalker>())return null;
        return Flat(hit.point+hit.normal*.8f);
    }
    void AddParcelStop(List<Stop> stops,Vector2 entrance,string label)
    {
        if(stops.Count>=24||stops.Exists(stop=>stop.name==label))return;
        var candidate=Place(entrance,label,5,clearDoor:true);
        if(candidate!=null)stops.Add(candidate);
    }
    static string ShortName(string value)
    {
        const int limit=120;
        if(value==null||value.Length<=limit)return value;
        return value.Substring(0,char.IsHighSurrogate(value[limit-1])?limit-1:limit)+"…";
    }
    public Vector3 Ground(Vector2 p)=>new(p.x,map.ground.Height(p.x,p.y),p.y);
    public (int node,Vector2 pos,string street,float width,int first,int last) Road(Vector2 p)=>Describe(graph,graph.Nearest(p));
    static (int node,Vector2 pos,string street,float width,int first,int last) Describe(StreetGraph roads,StreetGraph.Snap snap){
        if(snap.segment<0)return(-1,default,"",7,-1,-1);
        var seg=roads.Segments[snap.segment];
        return(snap.t<.5f?seg.a:seg.b,snap.pos,seg.road.name,seg.road.widthMetres,seg.a,seg.b);
    }
    public static Vector2 Flat(Vector3 p)=>new(p.x,p.z);
    internal bool WalkingRouteInside(Vector3 start,Vector3 finish,Vector3[] corners){
        if(routeBounds==null)return true;
        var previous=Flat(start);
        foreach(var corner in corners){
            var next=Flat(corner);
            if(!routeBounds.Covers(previous,next))return false;
            previous=next;
        }
        return routeBounds.Covers(previous,Flat(finish));
    }
    Stop Place(Vector2 p,string label,float reach,bool clearDoor=false){
        // Stops sit on streets a driver can both reach and leave without breaking a one-way rule.
        // A cut-off lane nearby does not rule out a connected street within the same reach.
        var r=Describe(navigation,navigation.Nearest(p,connectedOnly:true));if(r.node<0||Vector2.Distance(r.pos,p)>48)return null;
        var normal=(p-r.pos).normalized;var curb=r.pos+normal*Mathf.Clamp(r.width*.5f-1.15f,1.4f,6.5f);
        // The GPS snaps to the road nearest the curb, so that one has to be connected too.
        if(!navigation.Connected(navigation.Nearest(curb).segment))return null;
        var walkStart=Ground(curb+normal*2.5f);
        if(!NavMesh.SamplePosition(walkStart,out var walk,5,1))return null;
        var path=new NavMeshPath();
        // A baked walkway can run against a façade or over a step. Require space for a
        // standing driver and search outward from the surveyed door before rejecting it.
        for(int i=0;i<(clearDoor?5:1);i++)
        {
            var point=p-normal*(i*.8f);
            if(!NavMesh.SamplePosition(Ground(point),out var door,i==0?reach:1,1)||
                Vector2.Distance(p,Flat(door.position))>reach)continue;
            var at=door.position;
            if(clearDoor)
            {
                if(!Physics.Raycast(at+Vector3.up*1.12f,Vector3.down,out var floor,2.6f,1,QueryTriggerInteraction.Ignore)||
                    floor.normal.y<=.73f)continue;
                at=floor.point+Vector3.up*.035f;
                if(Physics.CheckCapsule(at+Vector3.up*.32f,at+Vector3.up*1.40f,.278f,1|(1<<2)|(1<<11)|(1<<12),QueryTriggerInteraction.Ignore))continue;
            }
            if(!NavMesh.CalculatePath(walk.position,door.position,1,path)||path.status!=NavMeshPathStatus.PathComplete)continue;
            return new Stop{name=ShortName(label),street=ShortName(r.street),door=at,curb=Ground(curb),node=r.node};
        }
        return null;
    }
    // Road distance in either direction. Patrol pursuit uses this.
    public List<Vector3> Route(Vector3 start,Vector3 end)=>Drive(start,end,false,out _,out _);
    // Player GPS, fares and exit stops use the playable legal graph in generated areas.
    // heading, when given, picks the starting road a moving car is already following.
    public List<Vector3> LegalRoute(Vector3 start,Vector3 end,out float wrongWay,Vector3 heading=default)=>
        LegalRoute(start,end,out wrongWay,out _,heading);
    public List<Vector3> LegalRoute(Vector3 start,Vector3 end,out float wrongWay,out bool noLegalPath,Vector3 heading)=>
        Drive(start,end,true,out wrongWay,out noLegalPath,Flat(heading));
    public List<Vector3> LegalRoute(Vector3 start,Vector3 end)=>Drive(start,end,true,out _,out _);
    List<Vector3> Drive(Vector3 start,Vector3 end,bool obeyDirection,out float wrongWay,out bool noLegalPath,Vector2 heading=default){
        var routes=obeyDirection?navigation:graph;
        var from=routes.Nearest(Flat(start),heading);
        var to=routes.Nearest(Flat(end));
        var path=routes.Path(from,to,obeyDirection,out wrongWay);
        noLegalPath=path==null&&routes!=graph&&from.segment>=0&&to.segment>=0;
        if(path==null)return null;
        var route=new List<Vector3>(path.Count+2){start};
        foreach(var p in path)route.Add(Ground(p));
        route.Add(end);return route;
    }
    readonly Collider[] curbOccupants=new Collider[24];
    public Quaternion StreetHeading(Vector3 at){
        var snap=graph.Nearest(Flat(at));if(snap.segment<0)return Quaternion.identity;
        var seg=graph.Segments[snap.segment];
        var along=(graph.Nodes[seg.b]-graph.Nodes[seg.a])*(seg.flow<0?-1:1);
        return Quaternion.LookRotation(new Vector3(along.x,0,along.y));
    }
    public bool OpenExit(Stop stop,Transform vehicle){
        if(stop==null||!SafeExit(stop.curb))return false;
        int count=Physics.OverlapBoxNonAlloc(stop.curb+Vector3.up*.95f,new Vector3(1,.35f,2.3f),
            curbOccupants,StreetHeading(stop.curb),~0,QueryTriggerInteraction.Ignore);
        if(count==curbOccupants.Length)return false;
        for(int i=0;i<count;i++){
            var tr=curbOccupants[i].transform;
            if(!vehicle||!tr.IsChildOf(vehicle))return false;
        }
        return true;
    }
    public Stop FindExitStop(Vector3 car,Transform vehicle){
        var nearby=new List<Stop>(curbs);
        nearby.Sort((a,b)=>(a.curb-car).sqrMagnitude.CompareTo((b.curb-car).sqrMagnitude));
        Stop best=null;
        // One search prices every candidate. A legal approach beats a shorter one against traffic.
        var search=new StreetGraph.Search(navigation,navigation.Nearest(Flat(car)),true);
        float join=Vector2.Distance(Flat(car),search.Start.pos);
        var shortest=(wrong:float.PositiveInfinity,length:float.PositiveInfinity);
        foreach(var stop in nearby){
            if(shortest.wrong==0&&(stop.curb-car).sqrMagnitude>=shortest.length*shortest.length)break;
            if(!curbRoads.TryGetValue(stop,out var snap))curbRoads[stop]=snap=navigation.Nearest(Flat(stop.curb));
            if(!search.To(snap,out float wrong,out float length,out _))continue;
            var found=(wrong,length:join+length+Vector2.Distance(snap.pos,Flat(stop.curb)));
            if(found.CompareTo(shortest)<0&&OpenExit(stop,vehicle)){shortest=found;best=stop;}
        }
        return best;
    }
    public bool SafeExit(Vector3 car){
        var r=Road(Flat(car));if(r.node<0)return false;
        var delta=Flat(car)-r.pos;float half=Mathf.Clamp(r.width*.5f,2.8f,8);
        if(delta.magnitude<1.2f||delta.magnitude>half+3)return false;
        var sidewalk=Ground(r.pos+delta.normalized*(half+1));
        return NavMesh.SamplePosition(sidewalk,out var hit,3.5f,1)&&Mathf.Abs(hit.position.y-car.y)<2;
    }
    public static float Length(List<Vector3> route){
        if(route==null)return float.PositiveInfinity;float sum=0;
        for(int i=1;i<route.Count;i++)sum+=Vector3.Distance(route[i-1],route[i]);return sum;
    }
}
