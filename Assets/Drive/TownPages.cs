using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using UnityEngine;
using UnityEngine.AI;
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
    [Serializable] sealed class Scenery {
        public ModernCityPlacement[] sites;
        public bool matchedRoadPaving;
        public int[] concreteRoadRanges;
    }
    sealed class Page {
        public GameObject root;
        public List<Mesh> meshes=new();
        public List<StreetLine> streets=new();
        public AmbienceSites sounds=new();
        public Mesh paving;
        public readonly List<Vector3> walkSites=new();
        public NavMeshData walkData;
        public NavMeshDataInstance walkInstance;
        public AsyncOperation walkBuild;
        public void Release(){
            if(walkBuild!=null&&!walkBuild.isDone)NavMeshBuilder.Cancel(walkData);
            if(walkInstance.valid)walkInstance.Remove();
            if(walkData)Destroy(walkData);
            if(root){root.SetActive(false);Destroy(root);}
            foreach(var mesh in meshes)Destroy(mesh);
        }
    }
    static readonly string[] Groups={"Municipal ground","Mapped grass","Mapped water","Building walls","Building roofs","Road bed","Pedestrian paving","Mapped woody cover","Pale lane paint","Yellow lane paint"};
    static readonly string[] GarageFinishes={"castconcrete","commonbrick","broomconcrete"};
    readonly Material[] garageMaterials=new Material[GarageFinishes.Length];
    static readonly Color32[] Colors={new(133,126,114,0),new(112,142,83,0),new(70,113,125,9),
        new(169,154,136,0),new(93,94,96,120),new(81,84,85,4),new(194,189,175,5),new(104,114,73,0),new(230,225,211,0),new(228,185,94,0)};
    readonly Dictionary<int,Page> loaded=new();
    readonly HashSet<int> failed=new();
    DistrictSession session;Material material,grassMaterial;StreetLine[] core;
    Vector2 last;float refreshAt;
    Page bakingWalks;
    public void Initialize(DistrictSession owner,Material surface){
        session=owner;material=surface;core=session.Map.roads;
        var landscape=GetComponent<DistrictLandscape>();
        grassMaterial=landscape?landscape.Grass:CityAssetSet.Current.gaiaGrass;
        PrepareAt(new Vector2(session.Map.spawn[0],session.Map.spawn[1]));
    }
    void OnDestroy(){
        foreach(var page in loaded.Values)page.Release();
        foreach(var finish in garageMaterials)if(finish)Destroy(finish);
    }
    void Update(){
        if(!session||!session.Ready)return;
        var at=session.PlayerPosition;var point=new Vector2(at.x,at.z);
        bool paired=session.Link&&session.Link.Together;
        Vector3 friend=paired?session.Link.Friend.position:default;
        var peer=new Vector2(friend.x,friend.z);
        RefreshWalkNavigation(point,paired,peer);
        if(Time.unscaledTime<refreshAt&&(point-last).sqrMagnitude<10000)return;
        refreshAt=Time.unscaledTime+.75f;last=point;
        bool changed=false;var bounds=session.Map.town.pages;
        foreach(var i in new List<int>(loaded.Keys)){
            if(bounds[i].Near(point,750)||paired&&bounds[i].Near(peer,750)||loaded[i]==bakingWalks)continue;
            loaded[i].Release();loaded.Remove(i);changed=true;
        }
        LoadNearby(point,changed,paired,peer);
    }
    void RefreshWalkNavigation(Vector2 local,bool paired,Vector2 peer){
        if(bakingWalks!=null){
            if(!bakingWalks.walkBuild.isDone)return;
            bakingWalks.walkInstance=NavMesh.AddNavMeshData(bakingWalks.walkData);
            bakingWalks=null;
        }
        float best=float.PositiveInfinity;Page page=null;
        foreach(var pair in loaded){
            var bounds=session.Map.town.pages[pair.Key];var candidate=pair.Value;
            if(!candidate.paving||candidate.walkData||!bounds.Near(local,270)&&(!paired||!bounds.Near(peer,270)))continue;
            Vector2 center=new((bounds.west+bounds.east)*.5f,(bounds.south+bounds.north)*.5f);
            float distance=(center-local).sqrMagnitude;
            if(paired)distance=Mathf.Min(distance,(center-peer).sqrMagnitude);
            if(distance<best){best=distance;page=candidate;}
        }
        if(page==null)return;
        var settings=NavMesh.GetSettingsByIndex(0);
        settings.agentRadius=.29f;settings.agentHeight=1.85f;settings.agentClimb=.24f;settings.agentSlope=32;
        settings.overrideVoxelSize=true;settings.voxelSize=.18f;settings.overrideTileSize=true;settings.tileSize=128;
        var sources=new List<NavMeshBuildSource>{new(){shape=NavMeshBuildSourceShape.Mesh,sourceObject=page.paving,transform=Matrix4x4.identity,area=0}};
        var area=page.paving.bounds;area.Expand(new Vector3(2,5,2));
        page.walkData=new NavMeshData(settings.agentTypeID);
        page.walkBuild=NavMeshBuilder.UpdateNavMeshDataAsync(page.walkData,settings,sources,area);
        bakingWalks=page;
    }
    internal bool ActivityGroundLoaded(Vector3 at){
        var map=session.Map;var p=new Vector2(at.x,at.z);
        if(map.Boundary&&!map.Boundary.Contains(p,.5f))return false;
        if(Mathf.Abs(p.x)<=map.halfX&&Mathf.Abs(p.y)<=map.halfZ)return true;
        foreach(var i in loaded.Keys)if(map.town.pages[i].Near(p,0))return true;
        return false;
    }
    internal void CollectActivityWalks(Vector3 at,float radius,List<Vector3> sites){
        var point=new Vector2(at.x,at.z);
        foreach(var pair in loaded){
            if(!pair.Value.walkInstance.valid||!session.Map.town.pages[pair.Key].Near(point,radius))continue;
            foreach(var site in pair.Value.walkSites)
                if((site-at).sqrMagnitude<radius*radius)sites.Add(site);
        }
    }
    static void SampleWalkSites(Page page,Vector3[] xyz,int[] triangles){
        var cells=new HashSet<Vector2Int>();
        for(int i=0;i<triangles.Length;i+=3){
            Vector3 p=(xyz[triangles[i]]+xyz[triangles[i+1]]+xyz[triangles[i+2]])/3;
            if(cells.Add(new Vector2Int(Mathf.FloorToInt(p.x/9),Mathf.FloorToInt(p.z/9))))page.walkSites.Add(p);
        }
    }
    public void PrepareAt(Vector2 at){LoadNearby(at,false);}
    void LoadNearby(Vector2 at,bool changed,bool paired=false,Vector2 peer=default){
        var bounds=session.Map.town.pages;
        ZipArchive file=null;
        try{
            for(int i=0;i<bounds.Length;i++){
                if(!bounds[i].Near(at,520)&&(!paired||!bounds[i].Near(peer,520))||loaded.ContainsKey(i)||failed.Contains(i))continue;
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
                // Page rings carry no frontage schedule. Use a district finish
                // without adding printed windows to every exterior and courtyard.
                bool brick=setting!=null&&setting.brickFraction>=.5f&&h<27;
                finish=brick?new Color32(150,103,83,67):new Color32(190,179,159,65);
            }
            previous=a;
            float width=new Vector2(end.x-low.x,end.z-low.z).magnitude;
            var normal=Vector3.Cross(high-low,end-low).normalized;
            for(int side=0;side<2;side++){
                int j=outAt+side*4;
                points[j]=low;points[j+1]=high;points[j+2]=end;points[j+3]=endHigh;
                uv[j]=new Vector2(0,low.y);uv[j+1]=new Vector2(0,high.y);
                uv[j+2]=new Vector2(width,end.y);uv[j+3]=new Vector2(width,endHigh.y);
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
    void ReadFrontageOpenings(BinaryReader r,Page page){
        int count=r.ReadInt32();
        if(count<1||count>4096||r.BaseStream.Length-r.BaseStream.Position!=29L*count)
            throw new InvalidDataException("Invalid municipal opening count");
        // The regional page retains its solid wall. Place glazing at the back
        // of a proud casing so the jambs and sill read from a passing vehicle.
        var vertices=new List<Vector3>(count*48);var normals=new List<Vector3>(count*48);
        var uv=new List<Vector2>(count*48);var colors=new List<Color32>(count*48);
        var triangles=new List<int>(count*72);
        for(int i=0;i<count;i++){
            var axis=new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
            var normal=new Vector3(r.ReadSingle(),0,r.ReadSingle());
            float width=r.ReadSingle(),height=r.ReadSingle();
            int kind=r.ReadByte();
            if(!float.IsFinite(axis.x)||!float.IsFinite(axis.y)||!float.IsFinite(axis.z)||
                !(normal.sqrMagnitude>.999f&&normal.sqrMagnitude<1.001f)||
                !(width>=.6f&&width<=2.5f&&height>=1f&&height<=2.5f)||kind>3)
                throw new InvalidDataException("Invalid municipal opening");
            var right=new Vector3(-normal.z,0,normal.x);
            Vector3 World(Vector3 local)=>axis+right*local.x+Vector3.up*local.y+normal*local.z;
            void Quad(Vector3 a,Vector3 b,Vector3 c,Vector3 d,Color32 tint){
                int v=vertices.Count;
                Vector3 wa=World(a),wb=World(b),wc=World(c);
                vertices.Add(wa);vertices.Add(wb);vertices.Add(wc);vertices.Add(World(d));
                Vector3 n=Vector3.Cross(wb-wa,wc-wa).normalized;
                for(int j=0;j<4;j++){normals.Add(n);colors.Add(tint);}
                float w=Vector3.Distance(c,a),h=Vector3.Distance(b,a);
                uv.Add(Vector2.zero);uv.Add(new Vector2(0,h));uv.Add(new Vector2(w,0));uv.Add(new Vector2(w,h));
                triangles.Add(v);triangles.Add(v+1);triangles.Add(v+2);
                triangles.Add(v+2);triangles.Add(v+1);triangles.Add(v+3);
            }
            void Panel(float l,float b,float rr,float t,float depth,Color32 color)=>
                Quad(new(l,b,depth),new(l,t,depth),new(rr,b,depth),new(rr,t,depth),color);
            bool door=(kind&1)!=0,shop=kind>=2;
            var trim=shop?new Color32(116,119,112,0):new Color32(186,179,159,0);
            var shadow=shop?new Color32(70,77,75,0):new Color32(132,125,109,0);
            var glass=new Color32(52,70,70,23);
            float left=-width*.5f,rightEdge=width*.5f;
            float l=left+.065f,rr=rightEdge-.065f,b=door?.015f:.076f,t=height-.077f;
            const float front=.102f,back=.018f;
            Panel(left,0,l,height,front,trim);Panel(rr,0,rightEdge,height,front,trim);
            Panel(l,t,rr,height,front,trim);
            Quad(new(l,b,front),new(l,t,front),new(l,b,back),new(l,t,back),shadow);
            Quad(new(rr,b,back),new(rr,t,back),new(rr,b,front),new(rr,t,front),shadow);
            Quad(new(l,t,back),new(l,t,front),new(rr,t,back),new(rr,t,front),shadow);
            if(door){
                var leaf=shop?new Color32(85,69,53,0):new Color32(62,78,74,0);
                var panel=new Color32(49,65,62,0);
                Panel(l,b,rr,t,back,leaf);
                Panel(l+.085f,1.10f,rr-.085f,1.87f,back+.008f,glass);
                Panel(l+.085f,.20f,rr-.085f,.87f,back+.008f,shop?glass:panel);
                var brass=new Color32(135,120,91,0);
                Panel(rr-.074f,.93f,rr-.03f,1.06f,.042f,brass);
                Panel(rr-.135f,.986f,rr-.026f,1.018f,.076f,brass);
            }else{
                Panel(l,b,rr,t,back,glass);
                float rail=height*(shop?.69f:.49f);
                Panel(l,rail,rr,rail+.045f,.046f,trim);
                if(shop)Panel(-.028f,b,.028f,t,.045f,trim);
                float toe=.147f;
                Panel(left-.045f,-.027f,rightEdge+.045f,.038f,toe,trim);
                Quad(new(left-.045f,.038f,toe),new(left,.076f,back),
                     new(rightEdge+.045f,.038f,toe),new(rightEdge,.076f,back),trim);
            }
        }
        var mesh=new Mesh{name="Municipal facade openings",
            indexFormat=vertices.Count>65535?IndexFormat.UInt32:IndexFormat.UInt16};
        page.meshes.Add(mesh);
        mesh.SetVertices(vertices);mesh.SetNormals(normals);mesh.SetUVs(0,uv);mesh.SetColors(colors);mesh.SetTriangles(triangles,0);
        mesh.RecalculateBounds();
        var obj=new GameObject(mesh.name);obj.transform.SetParent(page.root.transform,false);
        obj.AddComponent<MeshFilter>().sharedMesh=mesh;
        obj.AddComponent<MeshRenderer>().sharedMaterial=material;
    }
    Page ReadPage(ZipArchive zip,int i){
        using var r=new BinaryReader(new MemoryStream(GeneratedArea.Read(zip,"Town/"+i+".bin",96*1024*1024)));
        uint version=r.ReadUInt32();
        bool openings=version==0x364e5754;
        int groupCount=version switch { 0x314e5754=>6, 0x324e5754=>7, 0x334e5754=>8, 0x344e5754=>10,
            0x354e5754 or 0x364e5754=>Groups.Length+GarageFinishes.Length, _=>throw new InvalidDataException("Unknown town mesh format") };
        var woodyMaterial=groupCount>=8?Resources.Load<Material>("WoodlandGround"):null;
        var page=new Page{root=new GameObject("Town section "+(i+1))};
        page.root.transform.SetParent(transform,false);
        Mesh roadMesh=null;
        Color32[] roadColors=null;
        try{
            for(int g=0;g<groupCount;g++){
                int finish=g-Groups.Length;
                bool garage=finish>=0;
                int n=r.ReadInt32(),m=r.ReadInt32();
                if(n<0||n>2000000||m<0||m>6000000||m%3!=0||(garage?20L:12L)*n+4L*m>r.BaseStream.Length-r.BaseStream.Position)throw new InvalidDataException("Invalid town mesh");
                if(n==0&&m==0)continue;
                var xyz=new Vector3[n];var uv=new Vector2[n];var colors=garage?null:new Color32[n];
                for(int j=0;j<n;j++){
                    xyz[j]=new Vector3(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
                    uv[j]=garage?new Vector2(r.ReadSingle(),r.ReadSingle()):new Vector2(xyz[j].x,xyz[j].z);
                    if(!garage)colors[j]=Colors[g];
                }
                if(g==1||g==7)page.sounds.AddVertices(AmbienceSites.Kind.Green,xyz);
                var indices=new int[m];
                for(int j=0;j<m;j++){indices[j]=r.ReadInt32();if((uint)indices[j]>=(uint)n)throw new InvalidDataException("Invalid town triangle");}
                string groupName=garage?"Parking garage "+GarageFinishes[finish]:Groups[g];
                var mesh=new Mesh{name=groupName,indexFormat=n>65535?IndexFormat.UInt32:IndexFormat.UInt16};
                page.meshes.Add(mesh);
                if(g!=3||!DressWalls(mesh,xyz,indices,session.Map.streetscape)){
                    mesh.vertices=xyz;mesh.uv=uv;mesh.triangles=indices;mesh.RecalculateNormals();
                    if(g==5){roadMesh=mesh;roadColors=colors;}
                    else if(garage)mesh.RecalculateTangents();
                    else mesh.colors32=colors;
                }
                mesh.RecalculateBounds();
                if(g==6){page.paving=mesh;SampleWalkSites(page,xyz,indices);}
                if(g==2)page.sounds.water.SurfaceMesh(xyz,indices,mesh.bounds);
                var obj=new GameObject(groupName);obj.transform.SetParent(page.root.transform,false);
                obj.AddComponent<MeshFilter>().sharedMesh=mesh;
                var renderer=obj.AddComponent<MeshRenderer>();
                if(garage){
                    string key=GarageFinishes[finish];
                    if(!garageMaterials[finish])garageMaterials[finish]=DistrictGeometry.CreateFinishMaterial(key,key,session.Location.area.Load<Texture2D>);
                    renderer.sharedMaterial=garageMaterials[finish];
                }else renderer.sharedMaterial=g==0 ? (CityAssetSet.Current.gaiaSoil ? CityAssetSet.Current.gaiaSoil : material) :
                    g==1 && grassMaterial ? grassMaterial : g==7&&woodyMaterial?woodyMaterial:material;
                if(garage||g!=2&&g<8)obj.AddComponent<MeshCollider>().sharedMesh=mesh;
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
                if(bytes<1||bytes>131072||bytes>r.BaseStream.Length-r.BaseStream.Position||
                    (!openings&&bytes!=r.BaseStream.Length-r.BaseStream.Position))
                    throw new InvalidDataException("Invalid town scenery length");
                var scenery=JsonUtility.FromJson<Scenery>(Encoding.UTF8.GetString(r.ReadBytes(bytes)));
                if(roadMesh&&scenery?.matchedRoadPaving==true){
                    Array.Fill(roadColors,new Color32(86,93,97,4));
                    var ranges=scenery.concreteRoadRanges;
                    if(ranges!=null){
                        if(ranges.Length%2!=0)throw new InvalidDataException("Invalid town road paving ranges");
                        for(int j=0;j<ranges.Length;j+=2){
                            int start=ranges[j],count=ranges[j+1];
                            if(start<0||count<=0||count>roadColors.Length-start)
                                throw new InvalidDataException("Invalid town road paving range");
                            Array.Fill(roadColors,new Color32(182,179,170,5),start,count);
                        }
                    }
                }
                var bounds=session.Map.town.pages[i];
                if(scenery?.sites!=null)foreach(var site in scenery.sites){
                    if(site?.model=="Umbrella Table"||site?.model=="News Box 02")page.sounds.Add(AmbienceSites.Kind.People,new Vector2(site.x,site.z),.45f);
                }
                ModernCityPlacement.Build(scenery?.sites,page.root.transform,
                    Rect.MinMaxRect(bounds.west,bounds.south,bounds.east,bounds.north));
            }
            if(openings)ReadFrontageOpenings(r,page);
            if(roadMesh)roadMesh.colors32=roadColors;
            return page;
        }catch{page.Release();throw;}
    }
}
