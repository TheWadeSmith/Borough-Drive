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
    public readonly List<Stop> food=new(),homes=new(),curbs=new();
    readonly List<Vector2> nodes=new();
    readonly List<List<int>> edges=new();
    readonly List<(int a,int b,StreetLine road)> segments=new();
    readonly Dictionary<Vector2Int,int> keys=new();
    readonly DistrictData map;
    int Node(Vector2 p){
        var key=Vector2Int.RoundToInt(p*2);
        if(keys.TryGetValue(key,out int n))return n;
        n=nodes.Count;keys[key]=n;nodes.Add(p);edges.Add(new List<int>());return n;
    }
    public CareerStreets(DistrictData data){
        map=data;
        foreach(var road in map.roads){
            if(road.points==null||road.points.Length<2)continue;
            int a=Node(road.points[0]);
            for(int j=1;j<road.points.Length;j++){
                int b=Node(road.points[j]);if(a!=b){edges[a].Add(b);edges[b].Add(a);segments.Add((a,b,road));} a=b;
            }
        }
        foreach(var shop in map.shopSigns??Array.Empty<ShopSign>()){
            if(food.Count>=64)break;
            if(shop.kind!="restaurant"||string.IsNullOrWhiteSpace(shop.tenant)||food.Exists(s=>s.name==shop.tenant))continue;
            var point=new Vector2(shop.x,shop.z)+new Vector2(shop.nx,shop.nz)*.9f;
            var stop=Place(point,shop.tenant,5);if(stop!=null)food.Add(stop);
        }
        foreach(var h in map.buildings??Array.Empty<Building>()){
            if(homes.Count>=120)break;
            if(!(h.use=="house"||h.use=="apartments"||h.use=="residential"||h.use=="detached"||h.use=="semidetached_house"||h.use=="terrace"))continue;
            string address=h.addresses?.Length>0?h.addresses[0].address:h.name;
            if(string.IsNullOrWhiteSpace(address))continue;
            var centre=new Vector2(h.x,h.z);var road=Road(centre);
            if(road.node<0)continue;
            // Walk from the road towards the building and find the actual street-facing wall.
            Vector3 origin=Ground(road.pos)+Vector3.up*1.25f, target=Ground(centre)+Vector3.up*1.25f;
            var ray=target-origin;
            if(!Physics.Raycast(origin,ray.normalized,out var hit,ray.magnitude+4,~0,QueryTriggerInteraction.Ignore)||Mathf.Abs(hit.normal.y)>.35f)continue;
            if(hit.rigidbody||hit.collider.GetComponentInParent<CityWalker>())continue;
            Vector3 entry=hit.point+hit.normal*.8f;
            var stop=Place(new Vector2(entry.x,entry.z),address,4);if(stop!=null)homes.Add(stop);
        }
        curbs.AddRange(food);curbs.AddRange(homes);
        foreach(var p in map.places??Array.Empty<DistrictPlace>()){
            if(curbs.Count>=220)break;
            if(string.IsNullOrWhiteSpace(p.name))continue;
            var stop=Place(new Vector2(p.x,p.z),p.name,12);if(stop!=null)curbs.Add(stop);
        }
    }
    public Vector3 Ground(Vector2 p)=>new(p.x,map.ground.Height(p.x,p.y),p.y);
    public (int node,Vector2 pos,string street,float width,int first,int last) Road(Vector2 p){
        float best=float.PositiveInfinity;int node=-1,first=-1,last=-1;Vector2 pos=default;string street="";float width=7;
        foreach(var seg in segments){
            var a=nodes[seg.a];var d=nodes[seg.b]-a;float t=Mathf.Clamp01(Vector2.Dot(p-a,d)/d.sqrMagnitude);
            var q=a+t*d;float dist=(q-p).sqrMagnitude;if(dist>=best)continue;
            best=dist;first=seg.a;last=seg.b;node=t<.5f?seg.a:seg.b;pos=q;street=seg.road.name;width=seg.road.widthMetres;
        }
        return(node,pos,street,width,first,last);
    }
    public static Vector2 Flat(Vector3 p)=>new(p.x,p.z);
    Stop Place(Vector2 p,string label,float reach){
        var r=Road(p);if(r.node<0||Vector2.Distance(r.pos,p)>48)return null;
        var normal=(p-r.pos).normalized;var curb=r.pos+normal*Mathf.Clamp(r.width*.5f-1.15f,1.4f,6.5f);
        if(!NavMesh.SamplePosition(Ground(p),out var door,reach,1))return null;
        var walkStart=Ground(curb+normal*2.5f);
        if(!NavMesh.SamplePosition(walkStart,out var walk,5,1))return null;
        var path=new NavMeshPath();
        if(!NavMesh.CalculatePath(walk.position,door.position,1,path)||path.status!=NavMeshPathStatus.PathComplete)return null;
        return new Stop{name=label,street=r.street,door=door.position,curb=Ground(curb),node=r.node};
    }
    public List<Vector3> Route(Vector3 start,Vector3 end){
        var a=Road(Flat(start));var b=Road(Flat(end));if(a.node<0||b.node<0)return null;
        if(a.first==b.first&&a.last==b.last||a.first==b.last&&a.last==b.first)
            return new List<Vector3>{start,Ground(a.pos),Ground(b.pos),end};
        var costs=new Dictionary<int,float>();var parent=new Dictionary<int,int>();
        var queue=new SortedSet<(float cost,int id)>();
        foreach(int id in new[]{a.first,a.last}){float d=Vector2.Distance(a.pos,nodes[id]);queue.Add((d,id));costs[id]=d;parent[id]=-1;}
        int finish=-1;float shortest=float.PositiveInfinity;
        while(queue.Count>0){
            var next=queue.Min;queue.Remove(next);if(next.cost>=shortest)break;
            if(next.id==b.first||next.id==b.last){float total=next.cost+Vector2.Distance(nodes[next.id],b.pos);
                if(total<shortest){finish=next.id;shortest=total;}}

            foreach(int id in edges[next.id]){
                float cost=next.cost+Vector2.Distance(nodes[next.id],nodes[id]);
                if(costs.TryGetValue(id,out float old)){if(cost>=old)continue;queue.Remove((old,id));}
                costs[id]=cost;parent[id]=next.id;queue.Add((cost,id));
            }
        }
        if(finish<0)return null;
        var route=new List<Vector3>{end,Ground(b.pos)};
        for(int n=finish;n>=0;n=parent[n])route.Add(Ground(nodes[n]));
        route.Add(Ground(a.pos));route.Add(start);route.Reverse();return route;
    }
    readonly Collider[] curbOccupants=new Collider[24];
    public Quaternion StreetHeading(Vector3 at){
        var road=Road(Flat(at));if(road.first<0)return Quaternion.identity;
        var along=nodes[road.last]-nodes[road.first];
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
        float shortest=float.PositiveInfinity;
        foreach(var stop in nearby){
            if((stop.curb-car).sqrMagnitude>=shortest*shortest)break;
            if(!OpenExit(stop,vehicle))continue;
            float length=Length(Route(car,stop.curb));
            if(length<shortest){shortest=length;best=stop;}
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
