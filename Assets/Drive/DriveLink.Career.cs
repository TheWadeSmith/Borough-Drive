using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

public partial class DriveLink
{
    [Serializable] sealed class Request { public string key,action; public int id; public bool officerRoles; }
    readonly Queue<Request> careerCommands=new();
    float nextCareer,helloAt;string guestKey;
    DriverCareer career;
    internal bool PeerOfficerRoles { get; private set; }
    void ResetCareerLink(){PeerOfficerRoles=false;careerCommands.Clear();guestKey=null;helloAt=nextCareer=0;}
    internal void CareerHello(string key){if(Time.unscaledTime>=helloAt){helloAt=Time.unscaledTime+4;CareerRequest(key,"join",0);}}
    internal void CareerRequest(string key,string action,int id){
        if(Together&&IsGuest&&careerCommands.Count<12)careerCommands.Enqueue(new Request{key=key,action=action,id=id,officerRoles=action=="join"});
    }
    bool EncodeCareer(){
        if(!Together||!Session.Ready)return false;
        if(!career)career=Session.GetComponent<DriverCareer>();if(!career)return false;
        string body;byte kind;
        if(IsGuest&&careerCommands.Count>0){body=JsonUtility.ToJson(careerCommands.Dequeue());kind=7;}
        else if(IsHost&&guestKey!=null&&Time.unscaledTime>=nextCareer){
            nextCareer=Time.unscaledTime+.30f;body=career.Wire(guestKey);kind=8;
        }else return false;
        var bytes=Encoding.UTF8.GetBytes(body);
        if(bytes.Length>64000)
        {
            Debug.LogWarning("Career packet exceeds the 64 KB transfer limit.");
            return false;
        }
        BeginControl(kind,bytes.Length);writer.Write(bytes);return true;
    }
    bool ReadCareer(byte type,int length){
        if(!Session.Ready||!Together)return true;
        if(!career)career=Session.GetComponent<DriverCareer>();if(!career)return true;
        var json=Encoding.UTF8.GetString(inbound,FrameSize,length-FrameSize);
        if(type==8){career.Receive(json);return true;}
        if(json.Length>240)return false;
        var req=JsonUtility.FromJson<Request>(json);
        if(req==null||string.IsNullOrEmpty(req.key)||req.key.Length>64)return false;
        if(req.action=="join"&&guestKey==null)guestKey=req.key;
        if(req.key!=guestKey)return true;
        if(req.action=="join")PeerOfficerRoles=req.officerRoles;
        career.Command(guestKey==career.owner?guestKey+"-guest":guestKey,req.action,req.id);return true;
    }
}
