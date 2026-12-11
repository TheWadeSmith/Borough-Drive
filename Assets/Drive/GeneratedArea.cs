using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using UnityEngine;
using Object=UnityEngine.Object;

// Only named data entries are consumed. Shared area files never supply executable code.
public sealed class GeneratedArea
{
    public static readonly string[] Required={"location.json","District.borough","Walks.bytes","Streets.json","TrafficRoutes.json","DistrictMap.png","StreetBlades.png","StreetBladeLayout.json","Storefronts.png","BuildingPlaques.png","CivicSigns.png"};
    internal const int StreetDataLimit=192*1024*1024;
    public string path {get; internal set;}
    readonly Dictionary<string,Object> assets=new();
    readonly List<Object> native=new();
    GameObject geometry;
    DistrictNavigation.SavedNavigation navigation;
    public GeneratedArea(string file){path=file;}
    [Serializable] sealed class Origin { public double latitude,longitude; public int width,depth; }
    public bool TryGeoOrigin(out double latitude,out double longitude){
        latitude=longitude=0;
        try{
            using var zip=ZipFile.OpenRead(path);
            var src=JsonUtility.FromJson<Origin>(Encoding.UTF8.GetString(Read(zip,"Sources/location.json",65536)));
            if(src==null||src.width<=0||src.depth<=0||!(src.latitude>=-80&&src.latitude<=80&&src.longitude>=-180&&src.longitude<=180))return false;
            latitude=src.latitude;longitude=src.longitude;return true;
        }catch(Exception e) when(e is IOException||e is InvalidDataException||e is UnauthorizedAccessException||e is ArgumentException){return false;}
    }

    public static byte[] Read(ZipArchive archive,string entry,int limit)
    {
        var member=archive.GetEntry(entry);
        if(member==null||member.Length<1||member.Length>limit)throw new InvalidDataException("Missing or oversized "+entry);
        var bytes=new byte[(int)member.Length];
        using var stream=member.Open();
        int offset=0;
        while(offset<bytes.Length){
            int count=stream.Read(bytes,offset,bytes.Length-offset);
            if(count==0)throw new EndOfStreamException(entry);
            offset+=count;
        }
        return bytes;
    }
    static Texture2D Texture(byte[] bytes,string label)
    {
        int Be32(int p)=>(bytes[p]<<24)|(bytes[p+1]<<16)|(bytes[p+2]<<8)|bytes[p+3];
        if(bytes.Length<24||Be32(0)!=unchecked((int)0x89504e47)||Be32(16)<1||Be32(20)<1||
            Be32(16)>8192||Be32(20)>8192||(long)Be32(16)*Be32(20)>24000000)
            throw new InvalidDataException("Invalid image dimensions for "+label);
        var texture=new Texture2D(2,2,TextureFormat.RGBA32,true,label.StartsWith("Finishes/")&&!label.EndsWith("-color")){name=label,wrapMode=TextureWrapMode.Clamp,anisoLevel=4};
        if(texture.LoadImage(bytes,true))return texture;
        Object.Destroy(texture);throw new InvalidDataException("Could not read "+label);
    }
    // The session may destroy the parent before entering the same saved area again.
    // Unity keeps the destroyed wrapper, but this area still owns its assets.
    void ReleaseDestroyedGeometry(){
        if(!geometry&&!ReferenceEquals(geometry,null))Release();
    }
    public T Load<T>(string name) where T:Object
    {
        ReleaseDestroyedGeometry();
        if(assets.TryGetValue(name,out var value)&&value)return (T)value;
        using var archive=ZipFile.OpenRead(path);
        if(typeof(T)==typeof(Texture2D))value=Texture(Read(archive,name+".png",24000000),name);
        else if(typeof(T)==typeof(TextAsset)){
            int limit=name=="Streets"?StreetDataLimit:24000000;
            value=new TextAsset(Encoding.UTF8.GetString(Read(archive,name+".json",limit)));
        }
        else throw new InvalidDataException("Missing generated asset "+name);
        assets[name]=value;return (T)value;
    }
    // Build before publishing, and again on a fresh launch. A prepared district is consumed by LoadDrive.
    public void ReleasePreview(){
        if(geometry)return;
        foreach(string key in new[]{"DistrictMap","DistrictTitle"})
            if(assets.TryGetValue(key,out var preview)){if(preview)Object.Destroy(preview);assets.Remove(key);}
    }
    public Texture2D Preview(){
        using(var archive=ZipFile.OpenRead(path)){
            if(archive.GetEntry("DistrictTitle.png")!=null){
                try{return Load<Texture2D>("DistrictTitle");}
                catch(InvalidDataException e){Debug.LogWarning("District photograph unavailable · "+e.Message);}
            }
        }
        return Load<Texture2D>("DistrictMap");
    }
    public void Prepare()
    {
        if(geometry)return;
        ReleaseDestroyedGeometry();
        try{
            using var archive=ZipFile.OpenRead(path);
            var map=JsonUtility.FromJson<DistrictData>(Load<TextAsset>("Streets").text);
            if(map?.ground?.values==null||map.ground.cols<2||map.ground.rows<2||
               (long)map.ground.cols*map.ground.rows!=map.ground.values.Length||map.ground.step<=0)throw new InvalidDataException("Invalid street terrain grid");
            if(map.spawn?.Length!=3)throw new InvalidDataException("Invalid street spawn point");
            if(map.roads==null||map.roads.Length==0)throw new InvalidDataException("Area has no roads");
            if(map.signs==null||map.lamps==null||map.places==null||map.ramps==null)
                throw new InvalidDataException("Missing street layout records");
            if(map.signs.Length+map.lamps.Length>byte.MaxValue)
                throw new InvalidDataException($"Too many street fixtures ({map.signs.Length} signs + {map.lamps.Length} lights, maximum {byte.MaxValue})");
            if(map.halfX<100||map.halfZ<100||
               map.halfX>2500||map.halfZ>2500||!float.IsFinite(map.halfX+map.halfZ))throw new InvalidDataException("Invalid street layout dimensions");
            if(map.HasTown){
                var town=map.town;var grid=map.ground.regional;
                if(town.halfX<map.halfX||town.halfZ<map.halfZ||!float.IsFinite(town.halfX+town.halfZ)||
                    town.pages.Length>16384||grid?.values==null||grid.cols<2||grid.rows<2||grid.step<=0||
                    (long)grid.cols*grid.rows!=grid.values.Length)throw new InvalidDataException("Invalid municipal terrain");
                for(int i=0;i<town.pages.Length;i++){
                    var page=town.pages[i];var entry=archive.GetEntry("Town/"+i+".bin");
                    if(page==null||!(page.west<page.east&&page.south<page.north)||entry==null||entry.Length<56||entry.Length>96L*1024*1024)
                        throw new InvalidDataException("Invalid municipal section "+(i+1));
                }
            }
            bool ValidPad(float[] p)=>p?.Length==3&&float.IsFinite(p[2])&&Mathf.Abs(p[0])<=map.halfX&&Mathf.Abs(p[1])<=map.halfZ;
            if(!ValidPad(map.spawn)||map.guestSpawn is {Length:>0}&&(!ValidPad(map.guestSpawn)||
                new Vector2(map.spawn[0]-map.guestSpawn[0],map.spawn[1]-map.guestSpawn[1]).sqrMagnitude<8.5f*8.5f))
                throw new InvalidDataException("Invalid road starting positions");
            var streetShader=Shader.Find("Borough/Streetscape");var leafShader=Shader.Find("Borough/Street foliage");
            var signs=Resources.Load<Shader>("PrintedSign");var leaves=Resources.Load<Texture2D>("PlantSprays");
            if(!streetShader||!leafShader||!leaves||!signs)throw new InvalidDataException("Missing district materials");
            geometry=new GameObject("Generated streets");geometry.SetActive(false);
            var street=new Material(streetShader);native.Add(street);
            street.SetTexture("_BDTurf",CityAssetSet.Current.turf);
            street.SetTexture("_BDScans",Resources.Load<Texture2D>("ScannedSurfaces"));
            street.SetTexture("_BDNormals",Resources.Load<Texture2D>("SurfaceNormalsRoughness"));
            var foliage=new Material(leafShader){mainTexture=leaves};native.Add(foliage);
            var meshEntry=archive.GetEntry("District.borough");
            float side=2*Mathf.Max(map.halfX,map.halfZ);
            long meshLimit=(side>3000?1792L:side>1500?768L:320L)*1024*1024;
            if(meshEntry==null||meshEntry.Length<8||meshEntry.Length>meshLimit)
                throw new InvalidDataException("Missing or oversized District.borough");
            using(var mesh=new BinaryReader(new BufferedStream(meshEntry.Open(),128*1024)))
                DistrictGeometry.Build(mesh,geometry,map,street,foliage,(key,obj)=>native.Add(obj),null,Load<Texture2D>,signs,Resources.Load<Shader>("StoreGlass"),
                    Resources.Load<Shader>("LandmarkExterior"),name=>Resources.Load<Texture2D>("LandmarkSurfaces/"+name),meshEntry.Length,
                    Resources.Load<Texture2D>("RegionalConiferSprays"));
            var walk=Read(archive,"Walks.bytes",96*1024*1024);
            navigation=DistrictNavigation.OpenSaved(walk);
            var district=ScriptableObject.CreateInstance<PedestrianDistrict>();assets["WalkingDistrict"]=district;
            district.nav=navigation.Mesh;district.destinations=navigation.Destinations;
            district.outfits=Resources.Load<PedestrianDistrict>("WalkingDistrict").outfits;
            Load<TextAsset>("StreetBladeLayout");Load<Texture2D>("StreetBlades");
            Load<Texture2D>("DistrictMap");
            var traffic=JsonUtility.FromJson<CircuitSet>(Load<TextAsset>("TrafficRoutes").text);
            if(traffic?.routes==null||traffic.routes.Length>255||traffic.controls==null||
                Array.Exists(traffic.routes,c=>c?.points==null||c.points.Length<3||c.step<=0||c.stops==null))
                throw new InvalidDataException("Invalid traffic circuits");
        }catch{Release();throw;}
    }
    public GameObject Enter(){
        Prepare();geometry.SetActive(true);return geometry;
    }
    public void Release()
    {
        if(geometry)Object.Destroy(geometry);geometry=null;
        foreach(var value in assets.Values)if(value)Object.Destroy(value);
        foreach(var value in native)if(value)Object.Destroy(value);
        assets.Clear();native.Clear();
        DistrictNavigation.RetireSaved(navigation);navigation=null;
    }
}

