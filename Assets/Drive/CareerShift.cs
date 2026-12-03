using System;
using System.Collections.Generic;
using UnityEngine;

public enum CargoType { Standard, Sturdy, Fragile }

[Serializable] public class CareerJob
{
    public int id,customer,preference,stars,vehicle=-1;
    public bool ride,aboard,scared,rough,wrongSide;
    public bool package,premiumRide,vipRide;
    public CargoType cargoType;
    // Loss, rather than condition, defaults to sound cargo when an older save has no field.
    public float cargoLoss,blamedCargoLoss;
    public float expiresAt,selectAfter;
    public int offerSlot;
    public float Condition=>100-cargoLoss;
    public string StopSymbol=>aboard?"■ ↓":"● ↑";
    public string Kind=>ride?(vipRide?"VIP ride":premiumRide?"Premium ride":"Rides"):package?
        (cargoType==CargoType.Standard?"Packages":cargoType==CargoType.Fragile?"Fragile packages":"Sturdy packages"):"Food";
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
    public bool wreckExit,reviewed;
    public int day;
    public float minutes;
    public string category;
    public int job,basePay,bonus,tip,fine,stars;
    public string reason,label;
    public int Net=>basePay+bonus+tip-fine;
}
[Serializable] public class CareerDay
{
    public int day,net,closing;
}
[Serializable] public class CareerAccount
{
    public string key;
    public int balance,opening;
    public int reputation,highestTier,unlockDay;
    public int Tier=>Mathf.Max(Mathf.Clamp(highestTier,0,CareerEconomy.TierNames.Length-1),CareerEconomy.Tier(reputation));
    public void AddReputation(int delta,int day)
    {
        int before=Tier;
        reputation=Mathf.Max(0,reputation+delta);
        highestTier=Mathf.Max(before,CareerEconomy.Tier(reputation));
        if(highestTier>before)unlockDay=day;
    }
    public string parkedDistrict;public Vector3 parkedAt;public float parkedHeading;
    public List<CareerEntry> entries=new(),ledger=new();
    public List<CareerDay> dayHistory=new();
    public List<CareerJob> jobs=new(),offers=new();
    public List<int> reviews=new();
    public string priorReport="",message="";
    public int messageSerial;
    public float Rating {get{if(reviews.Count==0)return CareerEconomy.StartRating;float sum=0;foreach(int v in reviews)sum+=v;return sum/reviews.Count;}}
    public void Post(CareerEntry e)
    {
        entries.Add(e);ledger.Add(e);balance+=e.Net;
        if(e.reviewed||e.stars>0){reviews.Add(e.stars);if(reviews.Count>CareerEconomy.ReviewWindow)reviews.RemoveAt(0);}
        Note(e.reason);
    }
    public void BackfillLedger(int day)
    {
        ledger??=new();
        dayHistory??=new();
        // Pre-phone receipts are available only for the current shift, without timestamps.
        if(ledger.Count==0)
            foreach(var entry in entries)
            {
                entry.day=day;
                entry.minutes=-1;
                entry.category=entry.fine>0?"Citation":entry.stars>0?"Job":"Police";
                ledger.Add(entry);
            }
        highestTier=Tier;
    }
    public void Note(string msg){message=msg;messageSerial++;}
    public static string Cash(int cents)=>(cents<0?"−$":"$")+(Math.Abs(cents)/100f).ToString("0.00",System.Globalization.CultureInfo.InvariantCulture);
    public string Report(int day){
        int pay=0,bonus=0,tip=0,fine=0;
        var lines=new System.Text.StringBuilder();
        foreach(var e in entries){pay+=e.basePay;bonus+=e.bonus;tip+=e.tip;fine+=e.fine;
            lines.AppendLine(e.label+"   "+Cash(e.Net)+"   "+e.reason);}
        string carryover=jobs.Count==0?"All jobs settled.":jobs.Count==1?"1 job carries over.":$"{jobs.Count} jobs carry over.";
        return $"DAY {day}   •   5:00 AM\nOpening {Cash(opening)}     Base {Cash(pay)}     Speed {Cash(bonus)}     Tips {Cash(tip)}     Citations {Cash(-fine)}\nNET {Cash(balance-opening)}     Closing balance {Cash(balance)}\n"+lines+carryover;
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
    // Zero in older cases. Remember the original NPC if its cruiser is later replaced.
    public int officerOutfitPlusOne;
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
        foreach(var a in accounts)
        {
            a.priorReport=a.Report(day);
            RecordDay(a);
        }
    }
    internal void RecordDay(CareerAccount account)
    {
        if(!account.dayHistory.Exists(total=>total.day==day))
            account.dayHistory.Add(new CareerDay{day=day,net=account.balance-account.opening,closing=account.balance});
    }
    public void Morning(){
        if(!closed)return;day++;minutes=540;closed=false;
        foreach(var a in accounts)
        {
            a.entries.Clear();a.opening=a.balance;a.offers.Clear();
            a.ledger.RemoveAll(entry=>entry.day<=day-7);
        }
    }
}
