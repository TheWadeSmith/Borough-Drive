using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEngine;

public partial class DriveLink
{
    // Control frames use the regular TCP envelope. The type is in the role byte
    // and the body begins at FrameSize, just like a normal gameplay payload.
    const byte RequestMap=3, MapOffer=4, MapChunk=5, MapUnavailable=6;
    const int ChunkBytes=64*1024, OfferBytes=8+1+8+32;
    const long MaxAreaBytes=16L*1024*1024*1024;
    ulong? wantedMap;
    bool requestPending,offerPending;
    ulong? unavailableKey;
    FileStream upload,download;
    IncrementalHash receivedHash;
    byte[] expectedDigest;
    string partialPath;
    long downloadSize;
    bool receivingBundle;
    internal bool SharingMap=>wantedMap.HasValue||upload!=null;
    internal float ShareProgress=>download!=null?(float)((double)download.Position/downloadSize):
        upload!=null?(float)((double)upload.Position/upload.Length):0;

    void WantMap(ulong key){
        if(wantedMap==key)return;
        CancelMapTransfer();
        wantedMap=key;requestPending=true;
        Status="Requesting the host's district...";
    }
    void CancelMapTransfer(){
        upload?.Dispose();upload=null;offerPending=false;unavailableKey=null;
        download?.Dispose();download=null;receivedHash?.Dispose();receivedHash=null;
        wantedMap=null;requestPending=false;expectedDigest=null;
        if(partialPath!=null){
            try{File.Delete(partialPath);}catch(Exception ex) when(ex is IOException||ex is UnauthorizedAccessException){Debug.LogWarning("Could not remove partial district: "+ex.Message);}
            partialPath=null;
        }
    }
    bool ValidPayload(byte type,uint size){
        if(type==7||type==8)return type==(IsHost?7:8)&&size>0&&size<=64000;
        if(type==(IsHost?2:1))
            return IsHost?size==0||size==8||size==21||size==24||size==37:size<=MaxFrame-FrameSize;
        if(IsHost)return type==RequestMap&&size==8;
        return type switch{
            MapOffer=>size==OfferBytes, MapUnavailable=>size==8,
            MapChunk=>size>8&&size<=8+ChunkBytes, _=>false
        };
    }
    void BeginControl(byte type,int bytes){
        Array.Clear(outbound,0,FrameSize);
        writer.BaseStream.Position=0;writer.Write(Magic);writer.Write(Version);writer.Write(type);
        writer.BaseStream.Position=FrameSize-4;writer.Write((uint)bytes);
        sendLength=FrameSize+bytes;
    }
    bool EncodeTransfer(){
        if(EncodeCareer())return true;
        if(requestPending){
            BeginControl(RequestMap,8);writer.Write(wantedMap.Value);requestPending=false;return true;
        }
        if(unavailableKey.HasValue){
            BeginControl(MapUnavailable,8);writer.Write(unavailableKey.Value);unavailableKey=null;return true;
        }
        if(upload==null)return false;
        var location=Session.Location;
        if(offerPending){
            BeginControl(MapOffer,OfferBytes);
            writer.Write(location.key);writer.Write((byte)(location.area==null?1:0));
            writer.Write(upload.Length);writer.Write(location.digest);offerPending=false;
        }else{
            int count=(int)Math.Min(ChunkBytes,upload.Length-upload.Position);
            BeginControl(MapChunk,8+count);writer.Write(location.key);
            int offset=0;
            while(offset<count){
                int read=upload.Read(outbound,FrameSize+8+offset,count-offset);
                if(read==0)throw new EndOfStreamException("The host's district file changed.");
                offset+=read;
            }
            Status=$"Sending district to friend   {ShareProgress:P0}";
            if(upload.Position==upload.Length){
                upload.Dispose();upload=null;Status="Waiting for your friend to enter the district...";
            }
        }
        return true;
    }
    bool ReadTransfer(byte type,int length){
        if(type==7||type==8)return ReadCareer(type,length);
        reader.BaseStream.Position=FrameSize;
        ulong key=reader.ReadUInt64();
        if(type==RequestMap){
            var location=Session.Location;
            if(key!=location.key||upload!=null)return true;
            if(!location.Shareable||!File.Exists(location.SourcePath)){unavailableKey=key;return true;}
            upload=File.OpenRead(location.SourcePath);
            if(upload.Length<1||upload.Length>MaxAreaBytes){upload.Dispose();upload=null;unavailableKey=key;return true;}
            offerPending=true;return true;
        }
        if(key!=wantedMap)return true; // An older destination may still be in the TCP send buffer.
        if(type==MapUnavailable){Leave("Host could not share this district. Choose another district.");return true;}
        if(type==MapOffer){
            if(download!=null)return false;
            byte format=reader.ReadByte();long size=reader.ReadInt64();var digest=reader.ReadBytes(32);
            if(format>1||size<1||size>MaxAreaBytes||LocationCatalog.ContentKey(digest)!=key||
                (format==1&&!LocationCatalog.KnownBundle(digest)))return false;
            if(LocationCatalog.All.Count>=255){Leave("District library is full. Free a slot and join again.");return true;}
            string folder=LocationCatalog.SharedFolder;
            Directory.CreateDirectory(folder);
            var disk=new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder)));
            if(disk.AvailableFreeSpace<size+64L*1024*1024){Leave("Too little disk space for the host's district.");return true;}
            var path=Path.Combine(folder,Guid.NewGuid().ToString("N")+".partial");
            download=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            partialPath=path;receivedHash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            expectedDigest=digest;downloadSize=size;receivingBundle=format==1;
            Status="Downloading district   0%";return true;
        }
        int count=length-FrameSize-8;
        if(download==null||count>downloadSize-download.Position)return false;
        download.Write(inbound,FrameSize+8,count);receivedHash.AppendData(inbound,FrameSize+8,count);
        Status=$"Downloading district   {ShareProgress:P0}";
        if(download.Position==downloadSize)FinishDownload();
        return true;
    }
    void FinishDownload(){
        download.Dispose();download=null;
        byte[] digest=receivedHash.GetHashAndReset();
        if(!digest.SequenceEqual(expectedDigest))throw new InvalidDataException("District download failed its integrity check.");
        var area=receivingBundle?null:LocationCatalog.ReadArea(partialPath,digest);
        string final=Path.Combine(LocationCatalog.SharedFolder,LocationCatalog.Hex(digest)+(receivingBundle?".boroughmap":".borougharea"));
        bool published=false;
        try{
            try{File.Move(partialPath,final);partialPath=null;published=true;}
            catch(IOException) when(File.Exists(final)){
                if(!LocationCatalog.FileDigest(final).SequenceEqual(digest)){
                    File.Replace(partialPath,final,null);partialPath=null;published=true;
                }
            }
            if(LocationCatalog.ByKey(wantedMap.Value)<0){
                if(receivingBundle)LocationCatalog.AddBundle(final,digest,true);
                else{area.area.path=final;LocationCatalog.AddArea(area,true);}
            }
        }catch{if(published)File.Delete(final);throw;}
        CancelMapTransfer();Status="District downloaded. Joining...";
    }
}
