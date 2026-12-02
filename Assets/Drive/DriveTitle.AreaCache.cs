using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.InputSystem;

static class AreaSourceCache
{
    internal const string RootPreference="Borough.Area.CacheRoot";
    internal static string DefaultPath=>Environment.GetEnvironmentVariable("BOROUGH_AREA_CACHE") is string configured&&configured.Length>0
        ?configured:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Borough Drive","AreaDownloads");

    static bool InFolder(string directory,string parent){
        string root=Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
        return directory.Equals(root,StringComparison.OrdinalIgnoreCase)||
            directory.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    }

    static string Validate(string root,string userFolder,string gameFolder){
        if(string.IsNullOrWhiteSpace(root))return DefaultPath;
        string expanded=Environment.ExpandEnvironmentVariables(root.Trim());
        string drive=Path.GetPathRoot(expanded);
        if(string.IsNullOrEmpty(drive)||drive.Length<=2)
            throw new ArgumentException("Enter an absolute Windows folder such as L:\\Maps.");
        string folder=Path.Combine(Path.GetFullPath(expanded),"Borough Drive Area Downloads");
        if(InFolder(folder,userFolder)||InFolder(folder,gameFolder))
            throw new ArgumentException("Choose a cache folder outside Saved Areas.");
        for(var part=new DirectoryInfo(folder);part!=null;part=part.Parent){
            try{
                if((File.GetAttributes(part.FullName)&FileAttributes.ReparsePoint)!=0)
                    throw new ArgumentException("Choose the cache folder directly, without a junction or folder link.");
            }catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
        }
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
        Label(new Rect(x,y+8,611,52),"AREA CACHE",45,Cream,true);
        GUI.Label(new Rect(x,y+64,611,45),"Downloaded map sources are kept separately from Saved Areas. The download cache keeps up to 160 MiB.",bodyStyle);
        if(FormButton(new Rect(x,y+130,304,44),ReuseSources?"Reuse downloads and saved match":"Fresh sources",buttonStyle)){
            reuseSourcesOverride=!ReuseSources;
            PlayerPrefs.SetInt("Borough.Area.ReuseSources",ReuseSources?1:0);PlayerPrefs.Save();
        }
        Label(new Rect(x,y+206,611,25),"Custom parent folder",19,Cream,true);
        var input=new Rect(x,y+241,611,42);
        GlassPanel.Round(input,new Color(.44f,.67f,.80f,.19f),9);
        cacheRootDraft=FormField(input,"Cache parent folder",cacheRootDraft,240,fieldStyle,true);
        Label(new Rect(x,y+306,611,24),"Download cache location",18,GlassPanel.Seafoam);
        GUI.Label(new Rect(x,y+334,611,65),cachePathLabel,bodyStyle);
        if(!string.IsNullOrEmpty(cacheStatus))GUI.Label(new Rect(x,y+407,611,54),cacheStatus,bodyStyle);
        if(FormButton(new Rect(x,y+515,175,46),"Apply folder",buttonStyle))ApplyAreaCache(cacheRootDraft);
        if(FormButton(new Rect(x+190,y+515,190,46),"Use default",buttonStyle))ApplyAreaCache("");
        if(FormButton(new Rect(x+421,y+515,190,46),"Back",buttonStyle))cacheSettings=false;
    }
}
