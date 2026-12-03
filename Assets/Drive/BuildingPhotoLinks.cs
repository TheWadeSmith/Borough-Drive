using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using UnityEngine;

internal sealed class BuildingPhotoLinks
{
    internal const int MaxLinks=256, MaxPhotoBytes=24*1024*1024;
    const int MaxManifestBytes=256*1024;
    internal const string Manifest="building-photo-links.json";
    internal static readonly string[] Sides={"Front","North","East","South","West"};
    static readonly Regex FileCardinal=new(@"\s+(north|east|south|west|n|e|s|w)$",RegexOptions.IgnoreCase);
    static readonly Regex FileStreet=new(@"^(?<street>\d[\p{L}\p{Nd}-]*\s+[^,]+?\b(?:ave|avenue|blvd|boulevard|cir|circle|ct|court|dr|drive|hwy|highway|ln|lane|pl|place|pkwy|parkway|rd|road|st|street|terrace|trl|trail|way)\b)(?<place>.*)$",RegexOptions.IgnoreCase);
    internal static (string Query,int Side,bool Corner) AddressFromFileName(string file,string context)
    {
        string stem=Regex.Replace(Path.GetFileNameWithoutExtension(file),@"[_\s]+"," ").Trim();
        int side=0;
        var cardinal=FileCardinal.Match(stem);
        if(cardinal.Success){
            side=char.ToUpperInvariant(cardinal.Groups[1].Value[0]) switch {'N'=>1,'E'=>2,'S'=>3,'W'=>4,_=>0};
            stem=stem.Substring(0,cardinal.Index).TrimEnd(' ','-','(', '[');
        }
        var corner=Regex.Match(stem,@"\s*(?:-\s*|\()?\bcorner(?:\s+(?:angle|view))?\)?$",RegexOptions.IgnoreCase);
        if(corner.Success)stem=stem.Substring(0,corner.Index).TrimEnd();
        int comma=stem.IndexOf(',');
        string addressText=comma<0?stem:stem.Substring(0,comma).TrimEnd();
        var address=FileStreet.Match(addressText);
        if(!address.Success)return ("",0,false);
        string street=comma<0?address.Groups["street"].Value:addressText.TrimEnd('.');
        string place=(comma<0?address.Groups["place"].Value:stem.Substring(comma+1)).Trim(' ', ',', '.');
        if(comma<0){
            var postalDirection=Regex.Match(place,@"^(?<direction>NE|NW|SE|SW)\b\s*(?<place>.*)$",RegexOptions.IgnoreCase);
            if(postalDirection.Success){
                street+=" "+postalDirection.Groups["direction"].Value;
                place=postalDirection.Groups["place"].Value;
            }
        }
        if(string.IsNullOrWhiteSpace(place)||Regex.IsMatch(place,@"^\d+$"))place=context;
        else if(!place.Contains(",")){
            var state=Regex.Match(place,@"^(?<city>.+?)\s+(?<state>[A-Z]{2}(?:\s+\d{5})?)$",RegexOptions.IgnoreCase);
            if(state.Success)place=state.Groups["city"].Value+", "+state.Groups["state"].Value;
        }
        return (string.IsNullOrWhiteSpace(place)?street:street+", "+place,side,corner.Success);
    }
    [Serializable] internal sealed class Link
    {
        public string id,file,number,street,region,side;
        public double latitude,longitude;
        public bool cornerView;
        public string Address=>number+" "+street;
    }
    [Serializable] internal sealed class Outcome
    {
        public string id,status;
    }
    [Serializable] internal sealed class RenderReport
    {
        public Outcome[] photos;
        public int used,inferred,unresolved,inferredWalls,duplicates;
        public string problem;
    }
    [Serializable] sealed class Document
    {
        public int version=1;
        public Link[] links=Array.Empty<Link>();
    }

    static bool FileError(Exception e)=>e is IOException||e is InvalidDataException||e is UnauthorizedAccessException||
        e is ArgumentException||e is NotSupportedException;

    internal static string Resolve(string root,string relative)
    {
        if(string.IsNullOrEmpty(relative)||relative.Length>240)return null;
        var components=relative.Split('/');
        if(components.Length>2||components.Any(p=>p.Length==0||p=="."||p==".."||p.IndexOfAny(Path.GetInvalidFileNameChars())>=0))return null;
        string type=Path.GetExtension(relative).ToLowerInvariant();
        if(type!=".jpg"&&type!=".jpeg"&&type!=".png")return null;
        try{
            string path=root;
            foreach(var component in components){
                path=Path.Combine(path,component);
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return null;
            }
            return File.Exists(path)?path:null;
        }catch(Exception e) when(FileError(e)){return null;}
    }

    static byte[] Read(string path,int limit)
    {
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(stream.Length<1||stream.Length>limit)throw new InvalidDataException("The file is empty or exceeds its size limit.");
        var bytes=new byte[(int)stream.Length];
        int offset=0;
        while(offset<bytes.Length){
            int count=stream.Read(bytes,offset,bytes.Length-offset);
            if(count==0)throw new EndOfStreamException();
            offset+=count;
        }
        return bytes;
    }

    static byte[] ReadManifest(string root)
    {
        try{return Read(Path.Combine(root,Manifest),MaxManifestBytes);}
        catch(FileNotFoundException){return null;}
        catch(DirectoryNotFoundException){return null;}
    }

    static Document Parse(byte[] bytes)
    {
        if(bytes==null)return new Document();
        var data=JsonUtility.FromJson<Document>(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
        if(data==null||data.version!=1||data.links==null||data.links.Length>MaxLinks)
            throw new InvalidDataException("Building photo links could not be read.");
        if(data.links.Any(l=>l==null||!Guid.TryParseExact(l.id,"N",out _)||string.IsNullOrWhiteSpace(l.file)||
             string.IsNullOrWhiteSpace(l.number)||string.IsNullOrWhiteSpace(l.street)||string.IsNullOrWhiteSpace(l.region)||
             !Array.Exists(Sides,s=>s.Equals(l.side,StringComparison.OrdinalIgnoreCase))||
             !(l.latitude>=-80&&l.latitude<=80&&l.longitude>=-180&&l.longitude<=180))||
             data.links.Select(l=>l.file).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=data.links.Length||
             data.links.Select(l=>l.id).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=data.links.Length)
            throw new InvalidDataException("Building photo links contain an invalid entry.");
        return data;
    }

    internal static Link[] Load(string root)=>Parse(ReadManifest(root)).links;

    internal static Link[] Save(string root,string file,Link replacement,string expectedId)
    {
        Directory.CreateDirectory(root);
        if(replacement!=null&&Resolve(root,file)==null)throw new IOException("This photo is no longer in the Survey Photos folder.");
        using var gate=new FileStream(Path.Combine(root,Manifest+".lock"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None);
        byte[] previous=ReadManifest(root);
        var data=Parse(previous);
        var existing=Array.Find(data.links,l=>string.Equals(l.file,file,StringComparison.OrdinalIgnoreCase));
        if(existing?.id!=expectedId)throw new IOException("This link changed. Refresh the photo list first.");
        var links=data.links.Where(l=>l!=existing).ToList();
        if(replacement!=null){
            if(links.Count>=MaxLinks)throw new IOException("Unlink a photo before adding another. This folder can hold 256 links.");
            links.Add(replacement);
        }
        data.links=links.ToArray();
        string path=Path.Combine(root,Manifest),temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        byte[] updated=Encoding.UTF8.GetBytes(JsonUtility.ToJson(data,true));
        if(updated.Length>MaxManifestBytes)throw new IOException("The link list reached its size limit. Unlink a photo to make room.");
        Parse(updated);
        try{
            File.WriteAllBytes(temp,updated);
            if(previous!=null)File.Replace(temp,path,null);
            else File.Move(temp,path);
        }finally{
            if(File.Exists(temp))File.Delete(temp);
        }
        return data.links;
    }

    internal static (string[] Files,bool Limited) Inventory(string root,IEnumerable<Link> links,CancellationToken token)
    {
        var files=new HashSet<string>(links.Select(l=>l.file),StringComparer.OrdinalIgnoreCase);
        if(!Directory.Exists(root))return (files.OrderBy(s=>s,StringComparer.OrdinalIgnoreCase).ToArray(),false);
        const int maxEntries=2500;
        int entries=0;
        bool limited=false;
        var pending=new List<string>{root};
        for(int i=0;i<pending.Count&&!limited;i++){
            string folder=pending[i];
            foreach(string path in Directory.EnumerateFileSystemEntries(folder)){
                token.ThrowIfCancellationRequested();
                if(++entries>maxEntries){limited=true;break;}
                string name=Path.GetFileName(path);
                if(i==0&&pending.Count<=100&&Directory.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)==0){
                    pending.Add(path);continue;
                }
                string relative=i==0?name:Path.GetFileName(folder)+"/"+name;
                if(Resolve(root,relative)!=null)files.Add(relative);
            }
        }
        return (files.OrderBy(s=>s,StringComparer.OrdinalIgnoreCase).ToArray(),limited);
    }

    internal static (byte[] Document,string Stamp) Snapshot(string root)
    {
        byte[] bytes;
        try{bytes=ReadManifest(root);}
        catch(Exception e) when(FileError(e)){return (Array.Empty<byte>(),"unreadable building photo links");}
        if(bytes==null)return (Encoding.UTF8.GetBytes("{\"version\":1,\"links\":[]}"),"");
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(bytes);
        Link[] links;
        try{links=Parse(bytes).links;}
        catch(Exception e) when(FileError(e)){return (bytes,LocationCatalog.Hex(hash.GetHashAndReset()));}
        if(links.Length==0)return (bytes,"");
        foreach(var link in links){
            string path=Resolve(root,link.file);
            if(path==null)continue;
            try{
                var info=new FileInfo(path);
                hash.AppendData(Encoding.UTF8.GetBytes($"\n{link.id}:{info.Length}:{info.LastWriteTimeUtc.Ticks}"));
            }catch(Exception e) when(FileError(e)){ /* The worker will report missing or unreadable files. */ }
        }
        return (bytes,LocationCatalog.Hex(hash.GetHashAndReset()));
    }

    internal static RenderReport LastRender(string archive)
    {
        if(string.IsNullOrEmpty(archive))return null;
        using var zip=ZipFile.OpenRead(archive);
        const string member="Sources/building-photo-report.json";
        if(zip.GetEntry(member)==null)return null;
        return JsonUtility.FromJson<RenderReport>(Encoding.UTF8.GetString(GeneratedArea.Read(zip,member,128*1024)));
    }

    internal static byte[] PreviewBytes(string root,string relative)
    {
        string path=Resolve(root,relative);
        if(path==null)return null;
        try{
            var bytes=Read(path,MaxPhotoBytes);
            var (w,h)=Dimensions(bytes);
            return w>0&&h>0&&w<=8192&&h<=8192&&(long)w*h<=24_000_000?bytes:null;
        }catch(Exception e) when(FileError(e)){return null;}
    }

    static (int Width,int Height) Dimensions(byte[] b)
    {
        int Word(int i)=>(b[i]<<8)|b[i+1];
        int Dword(int i)=>(Word(i)<<16)|Word(i+2);
        if(b.Length>=24&&Dword(0)==unchecked((int)0x89504E47)&&Dword(4)==0x0D0A1A0A&&Dword(12)==0x49484452)
            return (Dword(16),Dword(20));
        if(b.Length<4||Word(0)!=0xFFD8)return default;
        int pos=2;
        while(pos<b.Length&&b[pos++]==0xFF){
            while(pos<b.Length&&b[pos]==0xFF)pos++;
            if(pos>=b.Length)break;
            int marker=b[pos++];
            if(marker==0xDA||marker==0xD9||pos+1>=b.Length)break;
            int size=Word(pos);
            if(size<2||size>b.Length-pos)break;
            if(marker>=0xC0&&marker<=0xCF&&marker!=0xC4&&marker!=0xC8&&marker!=0xCC&&size>=7)
                return (Word(pos+5),Word(pos+3));
            pos+=size;
        }
        return default;
    }
}

