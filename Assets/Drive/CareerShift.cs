using System;
using System.Collections.Generic;
using UnityEngine;

[Serializable] public class CareerJob
{
    public int id,customer,preference,stars,vehicle=-1;
    public bool ride,aboard,scared,rough,wrongSide;
    public string district,driver,helper;
    public CareerStreets.Stop pickup,drop,exitStop;
    public bool hasExitStop;
    public float estimate,elapsed,allowance,metres,travelled;
    public int baseCents;
    public float Eligible=>Mathf.Max(0,elapsed-allowance);
    public CareerStreets.Stop Target=>scared&&hasExitStop?exitStop:aboard?drop:pickup;
    public int Bonus=>Mathf.RoundToInt(baseCents*CareerEconomy.SpeedBonusMax*Mathf.Clamp01(1-Eligible/estimate));
}
[Serializable] public class CareerEntry
{
    public bool wreckExit;
    public int job,basePay,bonus,tip,fine,stars;
    public string reason,label;
    public int Net=>basePay+bonus+tip-fine;
}
[Serializable] public class CareerAccount
{
    public string key;
    public int balance,opening;
    // Stored from Phase 1 so tiers can unlock later. Older saves load with 0.
    public int reputation;
    public int Tier=>CareerEconomy.Tier(reputation);
    public string parkedDistrict;public Vector3 parkedAt;public float parkedHeading;
    public List<CareerEntry> entries=new();
    public List<CareerJob> jobs=new(),offers=new();
    public List<int> reviews=new();
    public string priorReport="",message="";
    public int messageSerial;
    public float Rating {get{if(reviews.Count==0)return CareerEconomy.StartRating;float sum=0;foreach(int v in reviews)sum+=v;return sum/reviews.Count;}}
    public void Post(CareerEntry e){
        entries.Add(e);balance+=e.Net;
        if(e.stars>0){reviews.Add(e.stars);if(reviews.Count>CareerEconomy.ReviewWindow)reviews.RemoveAt(0);}
        Note(e.reason);
    }
    public void Note(string msg){message=msg;messageSerial++;}
    public static string Cash(int cents)=>(cents<0?"−$":"$")+(Math.Abs(cents)/100f).ToString("0.00",System.Globalization.CultureInfo.InvariantCulture);
    public string Report(int day){
        int pay=0,bonus=0,tip=0,fine=0;
        var lines=new System.Text.StringBuilder();
        foreach(var e in entries){pay+=e.basePay;bonus+=e.bonus;tip+=e.tip;fine+=e.fine;
            lines.AppendLine(e.label+"   "+Cash(e.Net)+"   "+e.reason);}
        return $"DAY {day}   •   5:00 AM\nOpening {Cash(opening)}     Base {Cash(pay)}     Speed {Cash(bonus)}     Tips {Cash(tip)}     Citations {Cash(-fine)}\nNET {Cash(balance-opening)}     Closing balance {Cash(balance)}\n"+lines+
            (jobs.Count>0?"Carrying over: "+string.Join(", ",jobs.ConvertAll(j=>j.Target.name)):"All jobs settled.");
    }
}
public enum CareerHeat { Clear,Investigate,Signal,Roadside,Pursuit,Backup,Search }
[Serializable] public class CareerCase
{
    public CareerHeat state;
    public int id,witnesses,severity,serial,warnings,caller=-1;
    public string target="",reason="",caption="",cue="";
    public bool identified,cooperating,final,settled,cruiserWreck,backupWreck;
    public float phase,opportunity,stationary,lost,previousSpeed,sinceIncident;
    public Vector3 incident,cruiser,backup,finalPosition,lastSeen;
    public float heading,backupHeading;
    public int patrolSlot=-1,backupSlot=-1,shotSerial;
    public Vector3 shotStart,shotEnd,officerAt;public bool officerOut;
    // What the officer on foot is doing, shared with the guest so both players read the same intent.
    public byte officerTask;public bool officerArmed;
    [NonSerialized] public float nextShot,returnFireUntil;
    // Damage the officer on foot has taken. Host only: the guest sees the fall through the crowd.
    [NonSerialized] public int officerWounds;
    [NonSerialized] public float pressure,lastIncidentAt=-1000;
    [NonSerialized] public Vector3 lastIncidentPoint;
    [NonSerialized] public int lastIncidentKind;
    public void Announce(string text,string sound){caption=text;cue=sound;serial++;}
}
[Serializable] public class CareerShift
{
    public bool active,closed;
    // Which save slot this shift belongs to. Saves from before 1.23.6 have no flag and load as Free play.
    public bool campaign;
    public int day=1,serial=1;
    public float minutes=540;
    public List<CareerAccount> accounts=new();
    public List<CareerCase> cases=new();
    public CareerAccount Account(string key){
        var p=accounts.Find(a=>a.key==key);
        if(p==null){int start=campaign?CareerEconomy.StartBalance:0;p=new CareerAccount{key=key,balance=start,opening=start};accounts.Add(p);}return p;
    }
    public CareerCase Case(string key){
        var p=cases.Find(a=>a.target==key);
        if(p==null){p=new CareerCase{target=key};cases.Add(p);}return p;
    }
    public void Close(){
        if(closed)return;minutes=1740;closed=true;
        foreach(var a in accounts)a.priorReport=a.Report(day);
    }
    public void Morning(){
        if(!closed)return;day++;minutes=540;closed=false;
        foreach(var a in accounts){a.entries.Clear();a.opening=a.balance;a.offers.Clear();}
    }
}
