using System.Collections.Generic;
using UnityEngine;

// Keep one real source position of each type per 18 m cell. Queries stay local even on town maps.
internal sealed class AmbienceSites
{
    internal enum Kind { People, Green, Basketball }
    public readonly WaterProximity water=new();
    internal struct Site {
        public Vector2 at;
        public float strength;
    }
    internal struct Nearby {
        public Site people,green,court;
        public WaterProximity.Hit water;
    }
    readonly Dictionary<Vector2Int,Site[]> cells=new();
    const float Cell=18;
    static Vector2Int Key(Vector2 p)=>Vector2Int.FloorToInt(p/Cell);

    public void Add(Kind kind,Vector2 at,float strength=1){
        if(!float.IsFinite(at.x)||!float.IsFinite(at.y))return;
        var key=Key(at);
        if(!cells.TryGetValue(key,out var sites))cells[key]=sites=new Site[3];
        ref var slot=ref sites[(int)kind];
        var center=((Vector2)key+Vector2.one*.5f)*Cell;
        if(slot.strength>strength || (slot.strength==strength&&(slot.at-center).sqrMagnitude<=(at-center).sqrMagnitude))return;
        slot=new Site{at=at,strength=strength};
    }

    public void AddVertices(Kind kind,Vector3[] xyz){
        foreach(var v in xyz)Add(kind,new Vector2(v.x,v.z));
    }

    public static AmbienceSites Core(DistrictData map,GameObject geometry){
        var sites=new AmbienceSites();
        foreach(var facility in map.parkFacilities??System.Array.Empty<ParkFacility>()){
            var at=new Vector2(facility.x,facility.z);
            if(facility.kind=="playground")sites.Add(Kind.People,at,.8f);
            if(facility.sport=="basketball")sites.Add(Kind.Basketball,at);
        }
        if(map.shopSigns!=null)foreach(var s in map.shopSigns)sites.Add(Kind.People,new Vector2(s.x,s.z),.62f);
        if(map.streetObjects!=null)foreach(var s in map.streetObjects){
            var at=new Vector2(s.x,s.z);
            switch(s.kind){
                case "subway entrance":case "newsstand":sites.Add(Kind.People,at);break;
                case "bus stop":sites.Add(Kind.People,at,.72f);break;
                case "fountain":sites.water.Fountain(new Vector3(s.x,map.ground.Height(s.x,s.z)+.5f,s.z));break;
            }
        }
        if(map.treeLocations!=null)foreach(var t in map.treeLocations)sites.Add(Kind.Green,new Vector2(t.x,t.z),.68f);
        if(map.parks!=null)foreach(var p in map.parks)sites.Add(Kind.Green,new Vector2(p.x,p.z));
        foreach(var filter in geometry.GetComponentsInChildren<MeshFilter>(true)){
            bool water=filter.name.StartsWith("Mapped water [");
            if(!water&&!filter.name.StartsWith("Gardens [")&&!filter.name.StartsWith("Mapped grass ["))continue;
            var mesh=filter.sharedMesh;
            if(!mesh||!mesh.isReadable)continue;
            if(water)sites.water.SurfaceMesh(mesh.vertices,mesh.triangles,mesh.bounds);
            else sites.AddVertices(Kind.Green,mesh.vertices);
        }
        return sites;
    }

    public void Sample(Vector3 position,ref Nearby found){
        water.Sample(position,ref found.water);
        var at=new Vector2(position.x,position.z);
        var key=Key(at);
        for(int dx=-3;dx<=3;dx++)for(int dz=-3;dz<=3;dz++){
            if(!cells.TryGetValue(key+new Vector2Int(dx,dz),out var group))continue;
            Consider(at,group[0],34,ref found.people);
            Consider(at,group[1],45,ref found.green);
            Consider(at,group[2],36,ref found.court);
        }
    }

    static void Consider(Vector2 at,Site site,float range,ref Site best){
        if(site.strength==0)return;
        float strength=site.strength*Mathf.SmoothStep(1,0,Vector2.Distance(site.at,at)/range);
        if(strength>best.strength){best=site;best.strength=strength;}
    }
}
