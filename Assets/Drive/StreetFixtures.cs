using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

public sealed class StreetFixtures
{
    public readonly BreakawayPole[] poles;
    readonly Queue<(byte id,Vector3 velocity)> requests=new();
    readonly bool[] sentRest;
    public StreetFixtures(DistrictSession session,GameObject geometry)
    {
        poles=new BreakawayPole[session.Map.lamps.Length+session.Map.signs.Length];
        if(poles.Length>255)throw new InvalidDataException("Fixture IDs exceed the district packet format");
        sentRest=new bool[poles.Length];
        foreach(var p in geometry.GetComponentsInChildren<BreakawayPole>()){poles[p.index]=p;p.Initialize(session);}
        if(Array.Exists(poles,p=>p==null))throw new InvalidDataException("Missing district fixture");
    }
    public void Request(int id,Vector3 velocity){if(requests.Count<poles.Length)requests.Enqueue(((byte)(id+1),velocity));}
    public bool HasRequest=>requests.Count>0;
    public void WriteRequest(BinaryWriter writer){
        if(requests.Count==0)return;
        var impact=requests.Dequeue();writer.Write(impact.id);
        writer.Write(impact.velocity.x);writer.Write(impact.velocity.y);writer.Write(impact.velocity.z);
    }
    public void Accept(byte request,Vector3 car,Vector3 velocity){
        if(request==0||request>poles.Length||!(velocity.sqrMagnitude<300*300))return;var p=poles[request-1];
        float reach=4+Mathf.Min(velocity.magnitude*.16f,8);
        if((p.Base-car).sqrMagnitude<=reach*reach)p.Tip(velocity);
    }
    public void Join(){requests.Clear();foreach(var p in poles)p.ResetFixture();}
    public void Leave(){requests.Clear();foreach(var p in poles)p.TakeAuthority();}
    public void Write(BinaryWriter w,bool full){
        long start=w.BaseStream.Position;w.Write((byte)0);byte count=0;
        foreach(var p in poles){
            if(!p.Fallen)continue;
            bool rest=p.Body.IsSleeping();
            if(!full&&rest&&sentRest[p.index])continue;
            sentRest[p.index]=rest;
            Vector3 at=p.Body.position;Quaternion q=p.Body.rotation;
            w.Write((byte)p.index);w.Write(at.x);w.Write(at.y);w.Write(at.z);
            w.Write(Pack(q.x));w.Write(Pack(q.y));w.Write(Pack(q.z));w.Write(Pack(q.w));count++;
        }
        long end=w.BaseStream.Position;w.BaseStream.Position=start;w.Write(count);w.BaseStream.Position=end;
    }
    static short Pack(float v)=>(short)Mathf.RoundToInt(Mathf.Clamp(v,-1,1)*32767);
    public bool Read(BinaryReader r,int end){
        if(r.BaseStream.Position>=end)return false;
        int count=r.ReadByte();
        if(count>poles.Length||end-r.BaseStream.Position<count*21+1)return false;
        for(int i=0;i<count;i++){
            int id=r.ReadByte();Vector3 p=new(r.ReadSingle(),r.ReadSingle(),r.ReadSingle());
            Quaternion q=new(r.ReadInt16()/32767f,r.ReadInt16()/32767f,r.ReadInt16()/32767f,r.ReadInt16()/32767f);
            if(id>=poles.Length||!(Mathf.Abs(p.x)<1000&&Mathf.Abs(p.z)<1000&&Mathf.Abs(p.y)<1000&&Quaternion.Dot(q,q)>.94f&&Quaternion.Dot(q,q)<1.06f))return false;
            poles[id].ApplyRemote(p,q.normalized);
        }
        return true;
    }
}
