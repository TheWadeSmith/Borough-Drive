using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

[Serializable] public class TownExtent {
    public string name;
    public float halfX,halfZ;
    public TownPageBounds[] pages;
}
[Serializable] public class TownPageBounds {
    public float west,south,east,north;
    public bool Near(Vector2 p,float margin)=>p.x>=west-margin&&p.x<=east+margin&&p.y>=south-margin&&p.y<=north+margin;
}

public sealed class TownPages : MonoBehaviour {
    [Serializable] sealed class Scenery { public ModernCityPlacement[] sites; }
    sealed class Page {
        public GameObject root;
        public List<Mesh> meshes=new();
        public List<StreetLine> streets=new();
        public AmbienceSites sounds=new();
        public void Release(){
            if(root){root.SetActive(false);Destroy(root);}
            foreach(var mesh in meshes)Destroy(mesh);
        }
    }
    static readonly string[] Groups={"Municipal ground","Mapped grass","Mapped water","Building walls","Building roofs","Road bed","Pedestrian paving","Mapped woody cover","Pale lane paint","Yellow lane paint"};
    static readonly Color32[] Colors={new(133,126,114,0),new(112,142,83,0),new(70,113,125,9),
        new(169,154,136,0),new(93,94,96,120),new(81,84,85,4),new(194,189,175,5),new(104,114,73,0),new(230,225,211,0),new(228,185,94,0)};
    readonly Dictionary<int,Page> loaded=new();
    readonly HashSet<int> failed=new();
    DistrictSession session;Material material;StreetLine[] core;
    Vector2 last;float refreshAt;
    public void Initialize(DistrictSession owner,Material surface){
        session=owner;material=surface;core=session.Map.roads;
        PrepareAt(new Vector2(session.Map.spawn[0],session.Map.spawn[1]));
    }
    void OnDestroy(){foreach(var page in loaded.Values)page.Release();}
    void Update(){
        if(!session||!session.Ready)return;
        var at=session.PlayerPosition;var point=new Vector2(at.x,at.z);
        if(Time.unscaledTime<refreshAt&&(point-last).sqrMagnitude<10000)return;
        refreshAt=Time.unscaledTime+.75f;last=point;
        bool changed=false;var bounds=session.Map.town.pages;
        foreach(var i in new List<int>(loaded.Keys)){
            if(bounds[i].Near(point,750))continue;
            loaded[i].Release();loaded.Remove(i);changed=true;
        }
        LoadNearby(point,changed);
    }
    public void PrepareAt(Vector2 at){LoadNearby(at,false);}
    void LoadNearby(Vector2 at,bool changed){
        var bounds=session.Map.town.pages;
        ZipArchive file=null;
        try{
            for(int i=0;i<bounds.Length;i++){
                if(!bounds[i].Near(at,520)||loaded.ContainsKey(i)||failed.Contains(i))continue;
                try{
                    file??=ZipFile.OpenRead(session.Location.area.path);
                    loaded.Add(i,ReadPage(file,i));changed=true;
                }catch(Exception ex) when(ex is IOException||ex is InvalidDataException||ex is UnauthorizedAccessException){
                    failed.Add(i);Debug.LogError("Town section "+(i+1)+" could not be loaded: "+ex.Message);
                }
            }
        }finally{file?.Dispose();}
        if(!changed)return;
        var roads=new List<StreetLine>(core);
        foreach(var page in loaded.Values)roads.AddRange(page.streets);
        session.Map.roads=roads.ToArray();Physics.SyncTransforms();
    }
    internal void SampleSounds(Vector3 at,ref AmbienceSites.Nearby nearby){
        foreach(var pair in loaded)if(session.Map.town.pages[pair.Key].Near(new Vector2(at.x,at.z),50))pair.Value.sounds.Sample(at,ref nearby);
    }
    public bool WalkableAt(Vector3 at){
        if(!Physics.Raycast(at+Vector3.up*2,Vector3.down,out var hit,4,1,QueryTriggerInteraction.Ignore)||hit.normal.y<.75f)return false;
        return hit.transform.IsChildOf(transform)&&(hit.collider.name==Groups[0]||hit.collider.name==Groups[1]||hit.collider.name==Groups[5]||hit.collider.name==Groups[6]||hit.collider.name==Groups[7]);
    }
    // Earlier municipal pages store both windings of each wall quad on shared vertices.
    // Give each side its own normals and metre-scale facade UVs without changing its footprint.
    static bool DressWalls(Mesh mesh,Vector3[] source,int[] faces,StreetscapeSetting setting){
        if(faces.Length==0||faces.Length%12!=0)return false;
        for(int i=0;i<faces.Length;i+=12){
            int a=faces[i];
            if(a+3>=source.Length || faces[i+1]!=a+1 || faces[i+2]!=a+2 || faces[i+5]!=a+3)return false;
        }
        int count=faces.Length/12*8;
        var points=new Vector3[count];var normals=new Vector3[count];var uv=new Vector2[count];var color=new Color32[count];
        int previous=-1;Color32 finish=default;
        for(int i=0;i<faces.Length;i+=12){
            int a=faces[i],outAt=i/12*8;
            Vector3 low=source[a],high=source[a+1],end=source[a+2],endHigh=source[a+3];
            float h=high.y-low.y;
            if(a!=previous+2||i==0){
                // Keep a single finish around each exterior or courtyard ring.
                uint seed=unchecked((uint)(Mathf.RoundToInt(low.x)*73856093 ^ Mathf.RoundToInt(low.z)*19349663));
                float brick=setting!=null?Mathf.Clamp(setting.brickFraction,.15f,.85f):.35f;
                bool masonry=(seed%101)<brick*100 && h<27;
                finish=masonry?new Color32(150,103,83,35):h>22?new Color32(171,174,172,33):new Color32(190,179,159,33);
            }
            previous=a;
            float width=new Vector2(end.x-low.x,end.z-low.z).magnitude;
            float u=Mathf.Max(1,Mathf.Round(width/2.85f))*2.85f;
            float v=Mathf.Max(1,Mathf.Round(h/3.45f))*3.45f;
            var normal=Vector3.Cross(high-low,end-low).normalized;
            for(int side=0;side<2;side++){
                int j=outAt+side*4;
                points[j]=low;points[j+1]=high;points[j+2]=end;points[j+3]=endHigh;
                uv[j]=Vector2.zero;uv[j+1]=new Vector2(0,v);uv[j+2]=new Vector2(u,0);uv[j+3]=new Vector2(u,v);
                for(int k=0;k<4;k++){normals[j+k]=side==0?normal:-normal;color[j+k]=finish;}
                int t=i+side*6;
                faces[t]=j;faces[t+1]=j+(side==0?1:2);faces[t+2]=j+(side==0?2:1);
                faces[t+3]=j+2;faces[t+4]=j+(side==0?1:3);faces[t+5]=j+(side==0?3:1);
            }
        }
        mesh.indexFormat=count>65535?IndexFormat.UInt32:IndexFormat.UInt16;
        mesh.vertices=points;mesh.normals=normals;mesh.uv=uv;mesh.colors32=color;mesh.triangles=faces;
        return true;
    }
    Page ReadPage(ZipArchive zip,int i){
        using var r=new BinaryReader(new MemoryStream(GeneratedArea.Read(zip,"Town/"+i+".bin",96*1024*1024)));
        int groupCount=r.ReadUInt32() switch { 0x314e5754=>6, 0x324e5754=>7, 0x334e5754=>8, 0x344e5754=>10, _=>throw new InvalidDataException("Unknown town mesh format") };
        var woodyMaterial=groupCount>=8?Resources.Load<Material>("WoodlandGround"):null;
        var page=new Page{root=new GameObject("Town section "+(i+1))};
        page.root.transform.SetParent(transform,false);
        try{
            for(int g=0;g<groupCount;g++){
                int n=r.ReadInt32(),m=r.ReadInt32();
                if(n<0||n>2000000||m<0||m>6000000||m%3!=0||12L*n+4L*m>r.BaseStream.Length-r.BaseStream.Position)throw new InvalidDataException("Invalid town mesh");
                if(n==0&&m==0)continue;
                var xyz=new Vector3[n];var uv=new Vector2[n];var colors=new Color32[n];
                for(int j=0;j<n;j++){
                    xyz[j]=new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
                    uv[j]=new Vector2(xyz[j].x,xyz[j].z);
                    colors[j]=Colors[g];
                }
                if(g==1||g==7)page.sounds.AddVertices(AmbienceSites.Kind.Green,xyz);
                var indices=new int[m];
                for(int j=0;j<m;j++){indices[j]=r.ReadInt32();if((uint)indices[j]>=(uint)n)throw new InvalidDataException("Invalid town triangle");}
                var mesh=new Mesh{name=Groups[g],indexFormat=n>65535?IndexFormat.UInt32:IndexFormat.UInt16};
                page.meshes.Add(mesh);
                if(g!=3||!DressWalls(mesh,xyz,indices,session.Map.streetscape)){
                    mesh.vertices=xyz;mesh.colors32=colors;mesh.uv=uv;mesh.triangles=indices;mesh.RecalculateNormals();
                }
                mesh.RecalculateBounds();
                if(g==2)page.sounds.water.SurfaceMesh(xyz,indices,mesh.bounds);
                var obj=new GameObject(Groups[g]);obj.transform.SetParent(page.root.transform,false);
                obj.AddComponent<MeshFilter>().sharedMesh=mesh;obj.AddComponent<MeshRenderer>().sharedMaterial=g==0 ? (CityAssetSet.Current.gaiaSoil ? CityAssetSet.Current.gaiaSoil : material) :
                    g==1 && CityAssetSet.Current.gaiaGrass ? CityAssetSet.Current.gaiaGrass : g==7&&woodyMaterial?woodyMaterial:material;
                if(g!=2&&g<8)obj.AddComponent<MeshCollider>().sharedMesh=mesh;
            }
            int roads=r.ReadInt32();if(roads<0||roads>200000)throw new InvalidDataException("Invalid town streets");
            for(int j=0;j<roads;j++){
                string name=Encoding.UTF8.GetString(r.ReadBytes(r.ReadUInt16()));
                float width=r.ReadSingle();int count=r.ReadInt32();
                if(count<2||count>200000||8L*count>r.BaseStream.Length-r.BaseStream.Position)throw new InvalidDataException("Invalid street line");
                var points=new Vector2[count];
                for(int k=0;k<count;k++)points[k]=new Vector2(r.ReadSingle(),r.ReadSingle());
                page.streets.Add(new StreetLine{name=name,widthMetres=width,points=points});
            }
            if(r.BaseStream.Position<r.BaseStream.Length){
                int bytes=r.ReadInt32();
                if(bytes<1||bytes>131072||bytes!=r.BaseStream.Length-r.BaseStream.Position)
                    throw new InvalidDataException("Invalid town scenery length");
                var scenery=JsonUtility.FromJson<Scenery>(Encoding.UTF8.GetString(r.ReadBytes(bytes)));
                var bounds=session.Map.town.pages[i];
                if(scenery?.sites!=null)foreach(var site in scenery.sites){
                    if(site?.model=="Umbrella Table"||site?.model=="News Box 02")page.sounds.Add(AmbienceSites.Kind.People,new Vector2(site.x,site.z),.45f);
                }
                ModernCityPlacement.Build(scenery?.sites,page.root.transform,
                    Rect.MinMaxRect(bounds.west,bounds.south,bounds.east,bounds.north));
            }
            return page;
        }catch{page.Release();throw;}
    }
}
