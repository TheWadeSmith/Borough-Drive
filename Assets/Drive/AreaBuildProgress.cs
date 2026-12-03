using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using UnityEngine;

sealed class AreaBuildProgress
{
    public readonly struct Entry {
        public readonly int seconds;public readonly string message;
        public Entry(int time,string text){seconds=time;message=text;}
    }
    readonly List<Entry> history=new();
    readonly Stopwatch clock=new();
    readonly string timingKey;
    double expectedSeconds,lastStageTime;
    int? lastWorkerSignal;
    static readonly Regex RemoteAddress=new(@"(?i)\b[a-z][a-z0-9+.-]*://[^\s<>""']+",
        RegexOptions.CultureInvariant);
    static readonly Regex Credential=new(@"(?i)\b(?:(?:bearer|basic)\s+[a-z0-9._~+/=-]+|(?:[a-z0-9]+[_-])*(?:access[ _-]?token|token|api[ _-]?key|secret|password|authorization)\b[""']?\s*[:=]\s*(?:(?:bearer|basic)\s+)?(?:""[^""]*""|'[^']*'|[^\s,;]+))",
        RegexOptions.CultureInvariant);
    public int Percent {get;private set;}
    public bool Finished {get;private set;}
    public bool Failed {get;private set;}
    public string Stage {get;private set;}
    public const string PauseToSave="Map rendered · Pause to save";
    public bool AwaitingSave=>Stage==PauseToSave;
    public string Diagnostic {get;private set;}
    public string LastWorkerOperation {get;private set;}
    public string PhaseDetail {get;private set;}
    public int? WorkerSignalAge=>lastWorkerSignal is int seconds?Elapsed-seconds:null;
    public int Elapsed=>(int)clock.Elapsed.TotalSeconds;
    public int StageAge=>(int)(clock.Elapsed.TotalSeconds-lastStageTime);
    public int QuietSeconds=>history.Count==0?0:Elapsed-history[history.Count-1].seconds;
    public IReadOnlyList<Entry> Entries=>history;
    public AreaBuildProgress(bool quick,int width,int depth,bool wholeTown=false){
        double area=width*(double)depth;
        int sizeBucket=area<=400*400?0:area<=750*750?1:area<=1100*1100?2:3;
        timingKey="Borough.AreaBuild.Seconds."+(quick?"standard":"survey")+"."+sizeBucket+(wholeTown?".town":"");
        float initial=(quick?55:130)*(float)(.6+.4*area/(640*640));
        expectedSeconds=PlayerPrefs.GetFloat(timingKey,wholeTown?initial*1.6f:initial);
        clock.Start();Advance(0,"Starting the area builder");
    }
    public void Receive(string line){
        if(Finished||Failed)return;
        if(line.StartsWith("BD_STAGE\t",StringComparison.Ordinal)){
            var fields=line.Split(new[]{'\t'},3);
            if(fields.Length==3&&int.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out int value)&&value<=98
                &&ReadWorkerMessage(fields[2]) is string stage){
                if(value>=Percent)Advance(value,stage);
                else Add(stage);
            }
        }else if(line.StartsWith("BD_ACTIVITY\t",StringComparison.Ordinal)){
            if(ReadWorkerMessage(line.Substring("BD_ACTIVITY\t".Length)) is string activity)Add(activity);
        }else if(line.StartsWith("BD_DETAIL\t",StringComparison.Ordinal)){
            if(ReadWorkerMessage(line.Substring("BD_DETAIL\t".Length),detail:true) is string detail){
                PhaseDetail=detail;Add(detail);
            }
        }else if(line.StartsWith("Area creation failed:",StringComparison.Ordinal)){
            Diagnostic=ReadWorkerMessage(line);
        }
    }
    string ReadWorkerMessage(string message,bool detail=false){
        string safe=SafeText(message);
        if(string.IsNullOrWhiteSpace(safe))return null;
        lastWorkerSignal=Elapsed;
        if(!detail)LastWorkerOperation=safe;
        return safe;
    }
    // Worker events can contain service error text. Never expose request URLs or credentials.
    internal static string SafeText(string message){
        if(string.IsNullOrWhiteSpace(message))return "";
        var safe=Credential.Replace(RemoteAddress.Replace(message,"map service"),"credentials hidden");
        return safe.Length<=512?safe:safe.Substring(0,512)+"…";
    }
    public void Note(string message)=>Add(SafeText(message));
    public void Advance(int percent,string title){
        if(percent==Percent&&Stage==title)return;
        double now=clock.Elapsed.TotalSeconds;
        // Network acquisition is bursty. Blend its evidence with previous builds of this size.
        if(percent>Percent&&percent>=10&&now>2){
            double measured=now*100/percent;
            expectedSeconds=expectedSeconds*.65+measured*.35;
        }
        if(Stage!=title)PhaseDetail=null;
        Percent=percent;Stage=title;lastStageTime=now;Add(title);
    }
    void Add(string message){
        if(string.IsNullOrWhiteSpace(message))return;
        if(history.Count>0&&history[history.Count-1].message==message)return;
        if(history.Count==160)history.RemoveAt(0);
        history.Add(new Entry(Elapsed,message));
    }
    public void End(bool success,string message,bool learn=true){
        if(success){
            Advance(100,"Area ready to drive");
            Add(message);
            if(learn){
                float previous=PlayerPrefs.GetFloat(timingKey,(float)clock.Elapsed.TotalSeconds);
                PlayerPrefs.SetFloat(timingKey,(float)(previous*.35+clock.Elapsed.TotalSeconds*.65));
            }
        }else{PhaseDetail=null;Stage="Area creation stopped";Add(message);Failed=true;}
        Finished=success;clock.Stop();
    }
    public string Estimate(){
        if(Finished)return "Ready to drive";
        if(Failed)return "Build stopped";
        if(AwaitingSave)return "Save starts when you pause";
        double left=expectedSeconds*(1-Percent*.01)-(clock.Elapsed.TotalSeconds-lastStageTime);
        if(left<1)return Percent>=94?"Finishing up":"Updating estimate…";
        int rounded=(int)Math.Ceiling(left/(left>60?15:5))*(left>60?15:5);
        return "About "+(rounded>=60?(rounded/60)+"m"+(rounded%60==0?"":" "+rounded%60+"s"):rounded+"s")+" left";
    }
    public static string TimeLabel(int seconds)=>$"{seconds/60}:{seconds%60:00}";
}
