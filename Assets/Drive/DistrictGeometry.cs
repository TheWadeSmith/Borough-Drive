using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object=UnityEngine.Object;

public static class DistrictGeometry
{
    internal const string NaturalLawnEdgePrefix = "Natural lawn edge [";

    internal static string FinishKey(string title)
    {
        const string districtFinish="District finish ";
        if(title.StartsWith(districtFinish,System.StringComparison.Ordinal))return title.Split(' ')[2];
        // Marked tiles keep their physical layer names for crossing and collider consumers.
        int end=title.IndexOf(" [",System.StringComparison.Ordinal);
        if(end<0)return null;
        return title.Substring(0,end) switch {
            "Sidewalks (survey) / broomconcrete" or "Surveyed paths / broomconcrete" or
            "Driveways / broomconcrete" or "Surveyed parking / broomconcrete" => "broomconcrete",
            "Granite curbs / castconcrete" => "castconcrete",
            "Surveyed parking / gravel" => "gravel",
            _ => null
        };
    }

    static string ReliefSource(string key) => key switch {
        "canvasspruce" or "canvasflax" => "canvaswine",
        _ when key.StartsWith("paintedbrick",System.StringComparison.Ordinal) => "paintedbrick",
        _ when key.StartsWith("stainedwood",System.StringComparison.Ordinal) => "stainedwood",
        "ivoryenamel" or "ironenamel" or "umberenamel" => "sashenamel",
        "ivorybase" or "ironbase" or "umberbase" => "shopbase",
        "buffarch" => "archbrick",
        _ => key
    };
    // Multiples of both the 24-byte vertex record and the four-byte index.
    const int TileReadBytes=192*1024;
    internal static Material CreateFinishMaterial(string key,string materialKey,System.Func<string,Texture2D> atlas){
        var shader=Shader.Find("Standard");
        if(!shader)throw new InvalidDataException("Missing district finish shader");
        var color=atlas("Finishes/"+key+"-color");
        string relief=ReliefSource(key);
        var normal=atlas("Finishes/"+relief+"-normal");
        var surface=atlas("Finishes/"+relief+"-surface");
        var skin=new Material(shader){name="District "+materialKey};
        void Bind(string property,Texture2D texture){
            texture.wrapMode=TextureWrapMode.Repeat;
            texture.filterMode=FilterMode.Trilinear;
            skin.SetTexture(property,texture);
            skin.SetTextureScale(property,Vector2.one/1.92f);
        }
        Bind("_MainTex",color);Bind("_BumpMap",normal);Bind("_MetallicGlossMap",surface);
        skin.EnableKeyword("_NORMALMAP");skin.EnableKeyword("_METALLICGLOSSMAP");
        skin.SetFloat("_GlossMapScale",1f);
        return skin;
    }
    static void ReadBlock(BinaryReader file,byte[] payload,int length){
        int read=0;
        while(read<length){
            int count=file.Read(payload,read,length-read);
            if(count==0)throw new EndOfStreamException("Incomplete district geometry tile");
            read+=count;
        }
    }

    static void ReadTile(BinaryReader file, Vector3[] positions, Vector2[] uv, Color32[] colors,
        int[] triangles, byte[] payload)
    {
        if(payload!=null){
            for(int i=0;i<positions.Length;){
                int count=Math.Min(TileReadBytes/24,positions.Length-i);
                ReadBlock(file,payload,count*24);
                var vertices=MemoryMarshal.Cast<byte,float>(payload.AsSpan(0,count*24));
                for(int j=0,word=0;j<count;j++,word+=6){
                    positions[i+j]=new Vector3(vertices[word],vertices[word+1],vertices[word+2]);
                    uv[i+j]=new Vector2(vertices[word+3],vertices[word+4]);
                    int c=word*4+20;
                    colors[i+j]=new Color32(payload[c],payload[c+1],payload[c+2],payload[c+3]);
                }
                i+=count;
            }
            for(int i=0;i<triangles.Length;){
                int count=Math.Min(TileReadBytes/4,triangles.Length-i);
                ReadBlock(file,payload,count*4);
                MemoryMarshal.Cast<byte,int>(payload.AsSpan(0,count*4)).CopyTo(triangles.AsSpan(i,count));
                i+=count;
            }
        }else{
            for(int i=0;i<positions.Length;i++){
                positions[i]=new Vector3(file.ReadSingle(),file.ReadSingle(),file.ReadSingle());
                uv[i]=new Vector2(file.ReadSingle(),file.ReadSingle());
                colors[i]=new Color32(file.ReadByte(),file.ReadByte(),file.ReadByte(),file.ReadByte());
            }
            for(int i=0;i<triangles.Length;i++)triangles[i]=file.ReadInt32();
        }
        for(int i=0;i<triangles.Length;i++)
            if((uint)triangles[i]>=(uint)positions.Length)throw new InvalidDataException("Invalid district vertex index");
    }

    static Vector3 TerrainNormal(DistrictGround ground, Vector3 vertex, float spacing)
    {
        return new Vector3(ground.Height(vertex.x-spacing,vertex.z)-ground.Height(vertex.x+spacing,vertex.z),2*spacing,
            ground.Height(vertex.x,vertex.z-spacing)-ground.Height(vertex.x,vertex.z+spacing)).normalized;
    }

    internal static bool GroundPavementOffset(string title, out float offset)
    {
        // Only at-grade tops emitted against the shared height grid.
        offset=-.025f;
        if(title.StartsWith("Road bed [",StringComparison.Ordinal))return true;
        offset=.12f;
        return title.StartsWith("Sidewalks [",StringComparison.Ordinal) ||
            title.StartsWith("Sidewalks (survey) [",StringComparison.Ordinal) ||
            title.StartsWith("Sidewalks (survey) / broomconcrete [",StringComparison.Ordinal);
    }

    internal static void SmoothGroundPavement(DistrictGround ground, float offset,
        Vector3[] positions, int[] triangles, Vector3[] normals)
    {
        // A sidewalk tile can also contain a fitted entrance or a level landing.
        // Keep the existing normals of any triangle that leaves the ordinary slab.
        const float heightTolerance=.004f;
        var atGrade=new bool[positions.Length];
        var authored=new bool[positions.Length];
        for(int i=0;i<positions.Length;i++){
            var p=positions[i];
            atGrade[i]=Mathf.Abs(p.y-ground.Height(p.x,p.z)-offset)<=heightTolerance;
        }
        for(int i=0;i<triangles.Length;i+=3){
            int a=triangles[i],b=triangles[i+1],c=triangles[i+2];
            if(!atGrade[a]||!atGrade[b]||!atGrade[c])authored[a]=authored[b]=authored[c]=true;
        }
        float spacing=Mathf.Max(1,ground.step*.5f);
        for(int i=0;i<positions.Length;i++)
            if(atGrade[i]&&!authored[i])normals[i]=TerrainNormal(ground,positions[i],spacing);
    }

    public static void Build(BinaryReader file, GameObject root, DistrictData map, Material material, Material foliage,
        System.Action<string,Object> save, System.Action<Mesh> prepareCollision, System.Func<string,Texture2D> atlas, Shader signShader, Shader glassShader, Shader landmarkShader, System.Func<string,Texture2D> landmarkTexture, long? meshLength=null, Texture2D coniferTexture=null)
    {
        long remaining=(meshLength??(file.BaseStream.Length-file.BaseStream.Position))-8;
        if(Encoding.ASCII.GetString(file.ReadBytes(4))!="BD01")throw new InvalidDataException("Unrecognized district mesh format");
        ParkedFleetSites.Build(root,map);
        var fixtures=new FixtureMeshes(map);
        var finishes=new FacadeFinish();
        int count = file.ReadInt32();
        float side=2*Mathf.Max(map.halfX,map.halfZ);
        int limit=side>3000?140000:40000;
        if(count<1||count>limit)throw new InvalidDataException("Invalid district tile count");
        var meshNames=new HashSet<string>();
        Material glass=null,fineLeaves=null,regionalNeedles=null,groundcover=null;
        var districtFinishes=new Dictionary<string,Material>();
        var landmarkMaterials=new Dictionary<string,Material>();
        var shopLights=new List<ShopWindowLights.Source>();
        var roofCover=new List<Vector3>();
        Material shopInterior=null;
        byte[] payload=BitConverter.IsLittleEndian?new byte[TileReadBytes]:null;
        for (int i=0; i<count; i++)
        {
            int nameLength=file.ReadUInt16();
            var title=Encoding.UTF8.GetString(file.ReadBytes(nameLength));
            remaining-=nameLength+11;
            bool collides = file.ReadBoolean();
            bool cutoutGroundcover=title.StartsWith("Planted ground cover cutout [",System.StringComparison.Ordinal);
            bool lawnEdge=title.StartsWith(NaturalLawnEdgePrefix,System.StringComparison.Ordinal);
            if(cutoutGroundcover||lawnEdge)collides=false;
            // Keep legacy as well as freshly baked water tops render-only.
            if (title.StartsWith("Mapped water [",System.StringComparison.Ordinal) ||
                title.StartsWith("Harbor and river backdrop [",System.StringComparison.Ordinal) ||
                title.StartsWith("East River [",System.StringComparison.Ordinal))
                collides = false;
            if(!meshNames.Add(title))title+=collides?" solid":" details";
            int vc = file.ReadInt32(), ic = file.ReadInt32();
            long bytes=24L*vc+4L*ic;
            if(vc<0||vc>2000000||ic<0||ic>6000000||ic%3!=0||bytes>remaining)
                throw new InvalidDataException("Invalid district geometry lengths");
            remaining-=bytes;
            var pos = new Vector3[vc];
            var uv = new Vector2[vc];
            var colors = new Color32[vc];
            var triangles = new int[ic];
            ReadTile(file,pos,uv,colors,triangles,payload);
            // Older saved areas encoded photo-space UVs on these otherwise valid ground meshes.
            if(title.StartsWith("Aerial ground")){
                title="Unclassified ground"+title.Substring("Aerial ground".Length);
                for(int j=0;j<vc;j++)uv[j]=new Vector2(pos[j].x,pos[j].z);
            }
            if(fixtures.Collect(title,pos,uv,colors,triangles)) continue;
            bool displayInterior=ShopWindowLights.IsDisplay(title);
            if(displayInterior)ShopWindowLights.Collect(pos,colors,triangles,map,shopLights);
            StreetRoofCover.Collect(title,pos,triangles,roofCover);
            var mesh = new Mesh {name=title, indexFormat=vc>65535 ? IndexFormat.UInt32 : IndexFormat.UInt16};
            mesh.vertices=pos; mesh.uv=uv; mesh.colors32=colors; mesh.triangles=triangles;
            mesh.RecalculateBounds();
            if(collides && title.StartsWith("Commercial hardware collision [",System.StringComparison.Ordinal)){
                save("mesh."+title,mesh);
                var proxy=new GameObject(title);
                proxy.transform.SetParent(root.transform,false);
                prepareCollision?.Invoke(mesh);
                proxy.AddComponent<MeshCollider>().sharedMesh=mesh;
                continue;
            }
            mesh.RecalculateNormals();
            if(lawnEdge||title.StartsWith("Gardens [")||title.StartsWith("Woodland ground [")||title.StartsWith("Shrub beds [")||title.StartsWith("Unclassified ground [")||title.StartsWith("Coastal ground [")){
                var smooth=new Vector3[pos.Length];
                float d=Mathf.Max(1,map.ground.step*.5f);
                for(int j=0;j<pos.Length;j++)smooth[j]=TerrainNormal(map.ground,pos[j],d);
                mesh.normals=smooth;
            }else if(GroundPavementOffset(title,out float offset) && map.ground?.values!=null &&
                map.ground.cols>=2 && map.ground.rows>=2 && map.ground.step>0 &&
                map.ground.values.LongLength==(long)map.ground.cols*map.ground.rows){
                var normals=mesh.normals;
                SmoothGroundPavement(map.ground,offset,pos,triangles,normals);
                mesh.normals=normals;
            }
            if(title.StartsWith("Street furniture"))SmoothCurves(mesh,pos,colors);
            bool tree=title.StartsWith("Tree canopies")||title.StartsWith("Shrub crowns");
            bool detailedNeedles=false;
            if(tree){
                if(coniferTexture && title.StartsWith("Tree canopies conifer regional",System.StringComparison.Ordinal)){
                    if(!regionalNeedles){
                        regionalNeedles=new Material(foliage){name="Regional conifer branchlets",mainTexture=coniferTexture};
                        save("regional conifer branchlets",regionalNeedles);
                    }
                    detailedNeedles=true;
                }
                Object.DestroyImmediate(mesh);
                mesh=StreetTrees.Canopies(title,pos,detailedNeedles:detailedNeedles);
            }
            finishes.Collect(title,mesh,pos,colors);
            save("mesh."+title,mesh);
            var tile=new GameObject(title);
            tile.transform.SetParent(root.transform,false);
            tile.AddComponent<MeshFilter>().sharedMesh=mesh;
            var renderer=tile.AddComponent<MeshRenderer>();
            bool measuredFoliage=title.StartsWith("LiDAR foliage");
            string key=FinishKey(title);
            if(key!=null){
                if(!System.Text.RegularExpressions.Regex.IsMatch(key,"^(paintedbrick[0-9a-f]{6}|stainedwood[0-9a-f]{6}|stationtile|stairaggregate|brownstoneashlar|limestoneband|canvaswine|canvasspruce|canvasflax|coursedstone|ivoryenamel|umberenamel|ironenamel|ivorybase|umberbase|ironbase|buffarch|limestucco|pressedbrick|buffbrick|archbrick|formedstone|sashenamel|displayglass|shopbase|delawaretrim|chesapeaketrim|lancastertrim|flemish|cutstone|seamroof|weathertrim|paintedporch|shopframe|bevelsiding|brick|commonbrick|paintedbrick|clapboard|stone|stucco|metal|earth|gravel|boardwalk|hedge|bark|mulch|worniron|castconcrete|broomconcrete)$"))
                    throw new InvalidDataException("Unknown district finish");
                bool gravelParking=key=="gravel" && title.StartsWith("Surveyed parking / gravel [",System.StringComparison.Ordinal);
                bool plantingBed=key=="mulch" && title.StartsWith("District finish mulch planting bed [",System.StringComparison.Ordinal);
                string materialKey=gravelParking?"gravel-parking":plantingBed?"mulch-planting-bed":key;
                if(!districtFinishes.TryGetValue(materialKey,out var skin)){
                    skin=CreateFinishMaterial(key,materialKey,atlas);
                    // A broad dry gravel slab needs a lower diffuse response in direct sun.
                    if(gravelParking){skin.color=new Color(.62f,.65f,.71f,1f);skin.SetFloat("_GlossMapScale",.40f);}
                    // Keep existing planting-bed art neutral in full sun.
                    else if(plantingBed){
                        skin.color=new Color(.67f,.72f,.76f,1f);
                        skin.SetFloat("_GlossMapScale",.55f);
                    }
                    // Daylit photo samples include illumination. Keep pale paint below clipping in the street lighting.
                    else if(key.Length=="paintedbrick".Length+6 && key.StartsWith("paintedbrick",System.StringComparison.Ordinal))
                        skin.color=new Color(.75f,.75f,.75f,1f);
                    districtFinishes.Add(materialKey,skin);save("finish."+materialKey,skin);
                }
                mesh.RecalculateTangents();renderer.sharedMaterial=skin;
            }else if(title.StartsWith("Landmark ",System.StringComparison.Ordinal)||title.StartsWith("Surveyed skyline ",System.StringComparison.Ordinal)){
                var fields=title.Split(' ');
                if(fields.Length!=4 || !System.Text.RegularExpressions.Regex.IsMatch(fields[2],@"^[a-z0-9_-]{1,64}$"))
                    throw new InvalidDataException("Invalid landmark surface");
                var surface=fields[2];
                if(!landmarkMaterials.TryGetValue(surface,out var exterior)){
                    if(!landmarkShader)throw new InvalidDataException("Missing landmark shader");
                    exterior=new Material(landmarkShader){name="Landmark exterior "+surface};
                    save("landmark material "+surface,exterior);
                    if(surface!="stone"){
                        var texture=landmarkTexture(surface);
                        if(!texture)throw new InvalidDataException("Missing landmark texture "+surface);
                        exterior.mainTexture=texture;
                    }
                    if(surface=="one-world-trade-center"){
                        var site=System.Array.Find(map.landmarks??new DistrictLandmark[0],s=>s.id=="freedom-tower");
                        if(site!=null){
                            exterior.SetFloat("_TowerGlass",1);
                            exterior.SetFloat("_TowerBase",site.y);
                        }
                    }
                    landmarkMaterials.Add(surface,exterior);
                }
                renderer.sharedMaterial=exterior;
            }else if(title.StartsWith("Storefront glazing") ||
                     title.StartsWith("Display window glass [",System.StringComparison.Ordinal)){
                if(!glass){
                    glass=new Material(glassShader){name="Display and canopy glass"};
                    save("Storefront glass material",glass);
                }
                renderer.sharedMaterial=glass;
            }else renderer.sharedMaterial=tree||measuredFoliage?foliage:material;
            if(displayInterior){
                if(!shopInterior){
                    shopInterior=new Material(material){name="Lit display interiors"};
                    shopInterior.SetFloat("_BDShopInterior",1);
                    save("Display interior material",shopInterior);
                }
                renderer.sharedMaterial=shopInterior;
            }
            if(tree && title.Contains(" fine [")){
                if(!fineLeaves){fineLeaves=new Material(foliage){name="Fine branches",mainTexture=atlas("Finishes/leaf-sprays")};save("fine leaf sprays",fineLeaves);}
                renderer.sharedMaterial=fineLeaves;
            }
            if(cutoutGroundcover){
                if(!groundcover){
                    var texture=atlas("Finishes/groundcover-color");
                    if(!texture)throw new InvalidDataException("Missing planting-bed groundcover atlas");
                    texture.wrapMode=TextureWrapMode.Clamp;
                    texture.filterMode=FilterMode.Trilinear;
                    texture.anisoLevel=4;
                    groundcover=new Material(foliage){name="Planting-bed leaf cutouts",mainTexture=texture};
                    groundcover.mainTextureScale=new Vector2(1f,2f);
                    groundcover.SetFloat("_Cutoff",.40f);
                    save("planting-bed leaf cutouts",groundcover);
                }
                renderer.sharedMaterial=groundcover;
            }
            bool upperBays=title.StartsWith("Upper facade bays");
            if (!collides) renderer.shadowCastingMode = tree || upperBays || title.StartsWith("District finish ") || title.StartsWith("Street carpentry ") || title.StartsWith("Roof coping") || title.StartsWith("Roof parapet") || title.StartsWith("Tree branches") || title.StartsWith("Architectural relief") || title.StartsWith("Awning") || title.StartsWith("Street furniture") ? ShadowCastingMode.On : ShadowCastingMode.Off;
            if(measuredFoliage)renderer.shadowCastingMode=ShadowCastingMode.On;
            if(tree){
                var lowMesh=StreetTrees.Canopies(title,pos,true);save("lod."+title,lowMesh);
                var low=new GameObject("Distant sprays");low.transform.SetParent(tile.transform,false);
                low.AddComponent<MeshFilter>().sharedMesh=lowMesh;
                var distant=low.AddComponent<MeshRenderer>();distant.sharedMaterial=renderer.sharedMaterial;
                distant.shadowCastingMode=ShadowCastingMode.Off;
                if(detailedNeedles)renderer.sharedMaterial=regionalNeedles;
                var lod=tile.AddComponent<LODGroup>();
                // Set local bounds explicitly: vertices are in district coordinates inside an identity tile.
                lod.localReferencePoint=mesh.bounds.center;lod.size=Mathf.Max(12,mesh.bounds.size.magnitude*.72f);
                lod.SetLODs(new[]{new LOD(.47f,new Renderer[]{renderer}),new LOD(.075f,new Renderer[]{distant})});
            }else if(title.StartsWith("Display interiors",System.StringComparison.Ordinal)){
                var lod=tile.AddComponent<LODGroup>();
                lod.localReferencePoint=mesh.bounds.center;lod.size=Mathf.Clamp(mesh.bounds.size.magnitude,16,55);
                lod.SetLODs(new[]{new LOD(.32f,new Renderer[]{renderer})});
            }else if(upperBays){
                var lod=tile.AddComponent<LODGroup>();
                lod.localReferencePoint=mesh.bounds.center;lod.size=Mathf.Clamp(mesh.bounds.size.magnitude,24,115);
                lod.SetLODs(new[]{new LOD(.17f,new Renderer[]{renderer})});
            }else if(title.StartsWith("Planted ground cover")||title.StartsWith("Tree branches")||title.StartsWith("Street litter and leaves")||title.StartsWith("Kerb weathering")){
                var lod=tile.AddComponent<LODGroup>();lod.localReferencePoint=mesh.bounds.center;
                lod.size=Mathf.Max(12,mesh.bounds.size.magnitude*.72f);
                lod.SetLODs(new[]{new LOD(.40f,new Renderer[]{renderer})});
            }
            // Mapped paving is the walkable brick or stone wearing surface above the sidewalk slab.
            if(collides || title.StartsWith("Mapped paving")) {
                prepareCollision?.Invoke(mesh);
                tile.AddComponent<MeshCollider>().sharedMesh=mesh;
            }
        }
        ShopWindowLights.Attach(root,shopLights);
        StreetRoofCover.Attach(root,roofCover,map.parkingLayout);
        finishes.Apply();
        fixtures.Finish(save,root.transform,material);
        void Signs(ShopSign[] signs,string name){
            if(signs!=null)StorefrontMeshes.Build(save,root.transform,signs,name,atlas(name),signShader);
        }
        var prints=map.shopSigns;
        if(map.shopBlades is {Length:>0}){
            var combined=new List<ShopSign>(prints??System.Array.Empty<ShopSign>());
            combined.AddRange(map.shopBlades);prints=combined.ToArray();
        }
        Signs(prints,"Storefronts");Signs(map.plaques,"BuildingPlaques");Signs(map.civicSigns,"CivicSigns");
        if(!root.GetComponent<DistrictSignVisibility>())root.AddComponent<DistrictSignVisibility>();
        // Legacy area packs contain optional photographic decals. The underlying shell remains driveable.
    }
    // Each baked face carries its own vertices. Average only the curved
    // surfaces, preserving the crisp edges on signboards and stone plinths.
    static void SmoothCurves(Mesh mesh,Vector3[] positions,Color32[] colors)
    {
        var normals=mesh.normals;
        var sums=new Dictionary<Vector3,Vector3>();
        for(int i=0;i<positions.Length;i++){
            if(colors[i].a!=18 && colors[i].a!=19)continue;
            sums.TryGetValue(positions[i],out var sum);
            sums[positions[i]]=sum+normals[i];
        }
        for(int i=0;i<positions.Length;i++)
            if(colors[i].a==18 || colors[i].a==19)normals[i]=sums[positions[i]].normalized;
        mesh.normals=normals;
    }
}



public sealed class DistrictSignVisibility : MonoBehaviour
{
    Renderer[] signs;
    bool hidden;
    internal static bool IsSign(string title) =>
        title.StartsWith("Storefronts ", System.StringComparison.Ordinal) ||
        title.StartsWith("BuildingPlaques ", System.StringComparison.Ordinal) ||
        title.StartsWith("CivicSigns ", System.StringComparison.Ordinal) ||
        title.Contains(" sign fitting [");

    void Start(){
        signs=System.Array.FindAll(GetComponentsInChildren<Renderer>(true),r=>IsSign(r.name));
        if(System.Array.IndexOf(System.Environment.GetCommandLineArgs(),"-hideShopSigns")>=0)SetHidden(true);
    }
    void Update(){
        var keyboard=UnityEngine.InputSystem.Keyboard.current;
        if(keyboard!=null && keyboard.f8Key.wasPressedThisFrame)SetHidden(!hidden);
    }
    void SetHidden(bool value){
        hidden=value;
        foreach(var renderer in signs)if(renderer)renderer.forceRenderingOff=value;
    }
}
