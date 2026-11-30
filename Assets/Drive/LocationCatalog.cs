using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;

[Serializable]
public sealed class SurveyCoverage
{
    public int buildings,lidarRoofs,photoFronts;
    public string Summary=>$"{buildings} buildings · {lidarRoofs} LiDAR roofs · {photoFronts} photo-referenced fronts";
}

[Serializable]
public class DriveLocation
{
    public string id,name,region;
    public SurveyCoverage surveyCoverage;
    public int columns,rows,perZone,schema,landmarkModels,landmarkReview;
    [NonSerialized] public ulong key;
    [NonSerialized] public string prefix;
    [NonSerialized] public AssetBundle pack;
    [NonSerialized] internal string bundlePath;
    [NonSerialized] internal byte[] digest;
    [NonSerialized] internal bool sharedCopy;
    internal string SourcePath=>area?.path??bundlePath;
    internal bool Shareable=>area!=null||LocationCatalog.KnownBundle(digest);
    [NonSerialized] public GeneratedArea area;
    public T Load<T>(string name) where T:UnityEngine.Object =>
        area!=null?area.Load<T>(name):pack?pack.LoadAsset<T>(name.ToLowerInvariant()):Resources.Load<T>(prefix+name);
}

public static class LocationCatalog
{
    static List<DriveLocation> list;
    public static string Folder=>Path.GetFullPath(Path.Combine(Application.dataPath,"..","Locations"));
    internal static string CheckUserFolder;
    public static string UserFolder=>CheckUserFolder??Path.Combine(Application.persistentDataPath,"Locations");
    public static string DiscoveryNotice {get;private set;}
    public static IReadOnlyList<DriveLocation> All{
        get{if(list==null)Discover();return list;}
    }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Reset(){if(list!=null)foreach(var e in list){if(e.pack)e.pack.Unload(false);e.area?.Release();}list=null;DiscoveryNotice=null;}
    static void Discover(){
        list=new List<DriveLocation>{
            new(){id="manhattan",name="Financial District",region="Lower Manhattan",prefix="",key=0,columns=1,rows=1,perZone=200},
            new(){id="frederick",name="Downtown Frederick",region="Frederick, Maryland",prefix="Frederick/",key=1,columns=5,rows=4,perZone=80}};
        foreach(var folder in new[]{Folder,UserFolder,SharedFolder}){
            if(!Directory.Exists(folder))continue;
            bool shared=folder==SharedFolder;
            foreach(string pattern in new[]{"*.boroughmap","*.borougharea"}){
                if(folder==UserFolder&&pattern=="*.boroughmap")continue;
                var files=Directory.GetFiles(folder,pattern);Array.Sort(files,StringComparer.OrdinalIgnoreCase);
                foreach(string file in files){
                    if(list.Count>=255)return;
                    try{
                        if(pattern=="*.borougharea"){
                            var area=ReadArea(file);
                            if(shared&&(!CacheNameMatches(file,area.digest)||ByKey(area.key)>=0))continue;
                            AddArea(area,shared);
                        }else{
                            byte[] digest=FileDigest(file);
                            if(shared&&(!CacheNameMatches(file,digest)||!KnownBundle(digest)||ByKey(ContentKey(digest))>=0))continue;
                            AddBundle(file,digest,shared);
                        }
                    }catch(Exception ex){DiscoveryNotice=Path.GetFileName(file)+" · "+ex.Message;Debug.LogWarning(DiscoveryNotice);}
                }
            }
        }
    }
    internal static string SharedFolder=>Path.Combine(UserFolder,"Shared");
    internal static ulong ContentKey(byte[] digest)=>BitConverter.ToUInt64(digest,0)|0x8000000000000000UL;
    internal static byte[] FileDigest(string file){
        using var sha=SHA256.Create();using var stream=File.OpenRead(file);
        return sha.ComputeHash(stream);
    }
    internal static string Hex(byte[] digest)=>BitConverter.ToString(digest).Replace("-","");
    static bool CacheNameMatches(string file,byte[] digest)=>
        string.Equals(Path.GetFileNameWithoutExtension(file),Hex(digest),StringComparison.OrdinalIgnoreCase);
    // Unity bundles can contain prefabs and behaviours. Auto-install only published game bundles.
    internal static bool KnownBundle(byte[] digest)=>digest!=null&&Hex(digest) is
        "2EEFBC41391F795B2D79D3232B52D0C234ABB368672BDC5D4476967FA21FBF08" or
        "51FFA7C298EF5EAE776B30D93BD95E6D47B78183F596F7302486C6ED62F8A27F" or
        "7339AC4BDB2E77D92CA9DEF1430D2E0F4404C515043A3AF63A20ED9DC88F372B";
    internal static void AddBundle(string file,byte[] digest,bool shared){
        AssetBundle bundle=null;
        try{
            bundle=AssetBundle.LoadFromFile(file);
            if(!bundle)throw new InvalidDataException("Unity could not open this Windows location pack.");
            var manifest=bundle.LoadAsset<TextAsset>("location");
            var d=manifest?JsonUtility.FromJson<DriveLocation>(manifest.text):null;
            if(d==null||d.schema!=1||string.IsNullOrWhiteSpace(d.id)||string.IsNullOrWhiteSpace(d.name)||
                d.columns<1||d.columns>5||d.rows<1||d.rows>5||d.perZone<1||d.perZone>100)
                throw new InvalidDataException("Invalid or duplicate district manifest.");
            foreach(string asset in new[]{"district","streets","walkingdistrict","trafficroutes","districtmap","streetblades","streetbladelayout"})
                if(!bundle.Contains(asset))throw new InvalidDataException("Missing "+asset);
            d.key=ContentKey(digest);d.digest=digest;d.bundlePath=file;d.pack=bundle;AddArea(d,shared);
        }catch{if(bundle)bundle.Unload(true);throw;}
    }
    public static DriveLocation ReadArea(string file,byte[] verifiedDigest=null){
        if(new FileInfo(file).Length>16L*1024*1024*1024)throw new InvalidDataException("Location package exceeds 16 GiB");
        using var archive=System.IO.Compression.ZipFile.OpenRead(file);
        bool municipal=archive.GetEntry("Town/sources.json")!=null;
        long maxBytes=(municipal?16384L:512L)*1024*1024;
        // Six street finishes and three regional trims can each contribute three maps.
        const int districtEntries=80+3*(6+3);
        // Count each approved finish and one optional municipal road survey. All previous
        // limits continue to apply to the rest of the location package.
        var optionalEntries=new HashSet<string>(StringComparer.Ordinal);
        foreach(var entry in archive.Entries){
            if(System.Text.RegularExpressions.Regex.IsMatch(entry.FullName,
                @"^(?:Finishes/(?:(?:brownstoneashlar|limestoneband|canvaswine|coursedstone|limestucco)-(?:color|normal|surface)|(?:canvasspruce|canvasflax|buffarch|ivoryenamel|ironenamel|umberenamel|ivorybase|ironbase|umberbase)-color)\.png|Sources/area-[a-z0-9-]+-[a-f0-9]{10}-road-survey\.json\.gz)$"))
                optionalEntries.Add(entry.FullName.EndsWith("-road-survey.json.gz",StringComparison.Ordinal) ? "road survey" : entry.FullName);
        }
        if(new FileInfo(file).Length>maxBytes||archive.Entries.Count>(municipal?16464:districtEntries)+optionalEntries.Count)throw new InvalidDataException("Location package exceeds its size limit");
        foreach(var entry in GeneratedArea.Required)if(archive.GetEntry(entry)==null)throw new InvalidDataException("Missing "+entry);
        var d=JsonUtility.FromJson<DriveLocation>(System.Text.Encoding.UTF8.GetString(GeneratedArea.Read(archive,"location.json",4096)));
        if(d==null||d.schema!=1||string.IsNullOrEmpty(d.id)||!System.Text.RegularExpressions.Regex.IsMatch(d.id,@"^[a-z][a-z0-9-]{1,47}$")||
            string.IsNullOrWhiteSpace(d.name)||d.name.Length>64||d.region==null||d.region.Length>100||
            d.columns<1||d.columns>5||d.rows<1||d.rows>5||d.perZone<1||d.perZone>100)throw new InvalidDataException("Invalid area manifest");
        d.digest=verifiedDigest??FileDigest(file);d.key=ContentKey(d.digest);
        d.area=new GeneratedArea(file);return d;
    }
    public static byte RegisterArea(string file){
        return AddArea(ReadArea(file));
    }
    public static byte AddArea(DriveLocation d,bool shared=false){
        if(list.Count>=255||list.Exists(e=>(!shared&&!e.sharedCopy&&e.id==d.id)||e.key==d.key))throw new InvalidDataException("Duplicate area or district limit reached");
        d.sharedCopy=shared;list.Add(d);return (byte)(list.Count-1);
    }
    public static bool IsUserArea(DriveLocation location){
        if(location?.area==null)return false;
        var path=Path.GetFullPath(location.area.path);
        return string.Equals(Path.GetDirectoryName(path),Path.GetFullPath(UserFolder),StringComparison.OrdinalIgnoreCase)
            &&string.Equals(Path.GetExtension(path),".borougharea",StringComparison.OrdinalIgnoreCase);
    }
    public static byte ReplaceArea(DriveLocation old,DriveLocation next,string stage){
        int index=list.IndexOf(old);
        if(index<0||!IsUserArea(old)||next.id!=old.id||list.Exists(d=>d!=old&&d.key==next.key))
            throw new InvalidDataException("The saved location changed. Open Saved areas again.");
        File.Replace(stage,old.area.path,null);
        next.area.path=old.area.path;
        list[index]=next;old.area.Release();
        return (byte)index;
    }
    public static void DeleteArea(DriveLocation old){
        if(!IsUserArea(old)||!list.Contains(old))throw new InvalidDataException("Choose a saved player area.");
        File.Delete(old.area.path);
        list.Remove(old);old.area.Release();
    }
    public static byte Next(byte id)=>(byte)((id+1)%All.Count);
    public static int ByKey(ulong key){for(int i=0;i<All.Count;i++)if(All[i].key==key)return i;return -1;}
}

