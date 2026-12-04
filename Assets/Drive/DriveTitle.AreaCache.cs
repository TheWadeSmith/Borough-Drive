using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.InputSystem;

static class AreaSourceCache
{
    internal const string RootPreference="Borough.Area.CacheRoot";
    const string CustomFolderName="Borough Drive Area Downloads";
    static string LocalCachePath=>Environment.GetEnvironmentVariable("LOCALAPPDATA") is string local&&local.Length>0
        ?Path.Combine(local,"Borough Drive","AreaDownloads"):null;
    internal static string DefaultPath=>Environment.GetEnvironmentVariable("BOROUGH_AREA_CACHE") is string configured&&configured.Length>0
        ?configured:LocalCachePath;

    static bool InFolder(string directory,string parent){
        string root=Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
        return directory.Equals(root,StringComparison.OrdinalIgnoreCase)||
            directory.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    }

    static void RejectLinkedPath(string path){
        for(var part=new DirectoryInfo(path);part!=null;part=part.Parent){
            try{
                if((File.GetAttributes(part.FullName)&FileAttributes.ReparsePoint)!=0)
                    throw new ArgumentException("Choose the cache folder directly, without a junction or folder link.");
            }catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
        }
    }

    static bool IsWorkerArchive(FileInfo file){
        // An environment override can point at a folder shared with other software.
        using var archive=ZipFile.OpenRead(file.FullName);
        if(archive.Entries.Count!=2||archive.GetEntry("data")==null)return false;
        var source=GeneratedArea.Read(archive,"source.json",4096);
        return JObject.Parse(Encoding.UTF8.GetString(source)).HasValues;
    }

    internal static string Clear(string path,string userFolder,string gameFolder){
        if(string.IsNullOrWhiteSpace(path)||(Path.GetPathRoot(path)?.Length??0)<=2)
            throw new ArgumentException("Choose an absolute cache folder.");
        string root=Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
        if(root.Length<=Path.GetPathRoot(path).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar).Length||
            InFolder(root,userFolder)||InFolder(Path.GetFullPath(userFolder),root)||
            InFolder(root,gameFolder)||InFolder(Path.GetFullPath(gameFolder),root))
            throw new ArgumentException("Choose a dedicated cache folder outside Saved Areas.");
        int count=0,skipped=0;
        long bytes=0;
        RejectLinkedPath(root);
        bool dedicated=string.Equals(new DirectoryInfo(root).Name,CustomFolderName,StringComparison.OrdinalIgnoreCase)||
            (LocalCachePath is string local&&string.Equals(Path.GetFullPath(local),root,StringComparison.OrdinalIgnoreCase));
        // The worker publishes SHA-256-named entries directly in these folders.
        foreach(string name in new[]{"","SurfaceMasks","GroundMaterials","Navigation","PhotoCatalogs","PhotoFrames"}){
            string folder=Path.Combine(root,name);
            try{
                RejectLinkedPath(folder);
                foreach(var file in new DirectoryInfo(folder).EnumerateFiles("*.cache")){
                    if(!Regex.IsMatch(file.Name,@"\A[0-9a-fA-F]{64}\.cache\z"))continue;
                    try{
                        if((file.Attributes&FileAttributes.ReparsePoint)!=0){skipped++;continue;}
                        if(!dedicated&&!IsWorkerArchive(file)){skipped++;continue;}
                        long size=file.Length;
                        file.Delete();bytes+=size;count++;
                    }catch(FileNotFoundException){}catch(Exception error) when(error is InvalidDataException||
                        error is IOException||error is UnauthorizedAccessException||error is JsonException){skipped++;}
                }
            }catch(DirectoryNotFoundException){}catch(ArgumentException){skipped++;}catch(IOException){skipped++;}catch(UnauthorizedAccessException){skipped++;}
        }
        string result=count==0?"No cache entries cleared.":$"Cleared {count:N0} cache entries ({bytes/1048576d:N1} MiB).";
        return skipped==0?result:result+" Some entries could not be cleared.";
    }

    static string Validate(string root,string userFolder,string gameFolder){
        if(string.IsNullOrWhiteSpace(root))return DefaultPath;
        string expanded=Environment.ExpandEnvironmentVariables(root.Trim());
        string drive=Path.GetPathRoot(expanded);
        if(string.IsNullOrEmpty(drive)||drive.Length<=2)
            throw new ArgumentException("Enter an absolute Windows folder such as L:\\Maps.");
        string folder=Path.Combine(Path.GetFullPath(expanded),CustomFolderName);
        if(InFolder(folder,userFolder)||InFolder(folder,gameFolder))
            throw new ArgumentException("Choose a cache folder outside Saved Areas.");
        RejectLinkedPath(folder);
        Directory.CreateDirectory(folder);
        string probe=Path.Combine(folder,Guid.NewGuid().ToString("N")+".write-check");
        using(var stream=new FileStream(probe,FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose)){}
        return folder;
    }

    internal static bool TryCustom(string root,out string folder,out string error){
        return TryCustom(root,LocationCatalog.UserFolder,LocationCatalog.Folder,out folder,out error);
    }

    static bool TryCustom(string root,string userFolder,string gameFolder,out string folder,out string error){
        try{folder=Validate(root,userFolder,gameFolder);error=null;return true;}
        catch(Exception failure) when(failure is IOException||failure is UnauthorizedAccessException||
            failure is ArgumentException||failure is NotSupportedException||failure is System.Security.SecurityException){
            folder=DefaultPath;error=failure.Message;return false;
        }
    }

    internal static string Configure(ProcessStartInfo start,string root,bool reuse,string userFolder,string gameFolder){
        if(!reuse){
            start.EnvironmentVariables["BOROUGH_AREA_CACHE_DISABLED"]="1";
            return null;
        }
        if(string.IsNullOrWhiteSpace(root))return null;
        if(!TryCustom(root,userFolder,gameFolder,out string path,out _))return "Custom download cache unavailable. Using the default download cache.";
        start.EnvironmentVariables["BOROUGH_AREA_CACHE"]=path;
        return null;
    }
}

public sealed partial class DriveTitle
{
    bool cacheSettings;
    static Task<string> clearingCache;
    string cacheRootOverride, cacheRootDraft, cachePathLabel, cacheStatus;
    bool? reuseSourcesOverride;
    string CacheRoot=>cacheRootOverride??PlayerPrefs.GetString(AreaSourceCache.RootPreference,"");

    static string CacheLabel(string label)=>string.IsNullOrWhiteSpace(label)?""
        :Regex.Replace(label.Trim().Normalize(NormalizationForm.FormC),@"\s+"," ").ToUpperInvariant();

    static Vector2[] CanonicalOutline(Vector2[] source){
        if(source==null||source.Length==0)return null;
        int count=source.Length;
        if(count>1&&source[0].Equals(source[count-1]))count--;
        int first=0,direction=1;
        Vector2 Point(int start,int sign,int offset)=>source[(start+sign*offset+count)%count];
        int Compare(int start,int sign){
            for(int offset=0;offset<count;offset++){
                var a=Point(start,sign,offset);var b=Point(first,direction,offset);
                int x=a.x.CompareTo(b.x);
                if(x!=0)return x;
                int y=a.y.CompareTo(b.y);
                if(y!=0)return y;
            }
            return 0;
        }
        for(int start=0;start<count;start++){
            if(Compare(start,1)<0){first=start;direction=1;}
            if(Compare(start,-1)<0){first=start;direction=-1;}
        }
        var outline=new Vector2[count];
        for(int i=0;i<count;i++){
            var point=Point(first,direction,i);
            outline[i]=new Vector2(point.x==0?0:point.x,point.y==0?0:point.y);
        }
        return outline;
    }

    static string AreaRequestKey(Request request,string tools){
        string revision;
        try{
            revision=File.ReadAllText(Path.Combine(tools,"GeneratorFingerprint.txt")).Trim();
        }catch(Exception error) when(error is IOException||error is UnauthorizedAccessException){return null;}
        if(!Regex.IsMatch(revision,@"\A[0-9A-F]{64}\z"))return null;
        var canonical=request.Copy();
        canonical.id=null;canonical.reuseKey=null;canonical.catalogIdentity=null;
        canonical.name=CacheLabel(request.name);canonical.region=CacheLabel(request.region);
        canonical.municipality=CacheLabel(request.municipality);canonical.countryCode=CacheLabel(request.countryCode);
        canonical.boundary=CanonicalOutline(request.boundary);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string value)=>hash.AppendData(Encoding.UTF8.GetBytes(value+"\n"));
        Add("Borough area request 3");Add(Application.version);Add(revision);Add(JsonUtility.ToJson(canonical));
        return LocationCatalog.Hex(hash.GetHashAndReset());
    }

    static string AreaRequestWithCatalog(string requestKey,string identity){
        if(requestKey==null)return null;
        using var hash=SHA256.Create();
        return LocationCatalog.Hex(hash.ComputeHash(Encoding.UTF8.GetBytes(
            "Borough area catalog 1\n"+requestKey+"\n"+identity)));
    }

    void OpenAreaCache(){
        cacheSettings=true;cacheRootDraft=CacheRoot;cacheStatus="";
        if(!AreaSourceCache.TryCustom(cacheRootDraft,out cachePathLabel,out _))
            cacheStatus="Custom folder unavailable. Using the default download cache.";
    }

    void ApplyAreaCache(string root){
        if(!AreaSourceCache.TryCustom(root,out var path,out var error)){
            cacheStatus=error;
            return;
        }
        root=root.Trim();
        cacheRootOverride=cacheRootDraft=root;cachePathLabel=path;cacheStatus="Cache folder saved.";
        PlayerPrefs.SetString(AreaSourceCache.RootPreference,root);PlayerPrefs.Save();
    }

    void DrawAreaCache(float x,float y){
        if(clearingCache!=null&&clearingCache.IsCompleted){
            cacheStatus=clearingCache.IsFaulted?clearingCache.Exception.GetBaseException().Message:clearingCache.Result;
            clearingCache=null;
        }
        bool enabled=GUI.enabled;
        GUI.enabled=enabled&&clearingCache==null;
        Label(new Rect(x,y+8,611,52),"AREA CACHE",45,Cream,true);
        GUI.Label(new Rect(x,y+64,611,52),"Clear downloaded sources and temporary build data from the location below. Saved areas and learned observations are kept.",bodyStyle);
        if(FormButton(new Rect(x,y+130,304,44),ReuseSources?"Reuse downloads and saved match":"Fresh sources",buttonStyle)){
            reuseSourcesOverride=!ReuseSources;
            PlayerPrefs.SetInt("Borough.Area.ReuseSources",ReuseSources?1:0);PlayerPrefs.Save();
        }
        Label(new Rect(x,y+206,611,25),"Custom parent folder",19,Cream,true);
        var input=new Rect(x,y+241,611,42);
        GlassPanel.Round(input,new Color(.44f,.67f,.80f,.19f),9);
        cacheRootDraft=FormField(input,"Cache parent folder",cacheRootDraft,240,fieldStyle,true);
        Label(new Rect(x,y+306,611,24),"Download cache location",18,GlassPanel.Seafoam);
        GUI.Label(new Rect(x,y+334,611,65),cachePathLabel??"No download cache configured",bodyStyle);
        if(!string.IsNullOrEmpty(cachePathLabel)&&!Job.Busy&&FormButton(new Rect(x,y+459,190,44),"Clear cache",buttonStyle)){
            string path=cachePathLabel,user=LocationCatalog.UserFolder,game=LocationCatalog.Folder;
            cacheStatus="Clearing cache…";
            clearingCache=Task.Run(()=>AreaSourceCache.Clear(path,user,game));
        }
        if(!string.IsNullOrEmpty(cacheStatus))GUI.Label(new Rect(x,y+403,611,52),cacheStatus,bodyStyle);
        if(FormButton(new Rect(x,y+515,175,46),"Apply folder",buttonStyle))ApplyAreaCache(cacheRootDraft);
        if(FormButton(new Rect(x+190,y+515,190,46),"Use default",buttonStyle))ApplyAreaCache("");
        if(FormButton(new Rect(x+421,y+515,190,46),"Back",buttonStyle))cacheSettings=false;
        GUI.enabled=enabled;
    }
}
