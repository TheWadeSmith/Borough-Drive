using UnityEngine;
using UnityEngine.UI;

public sealed partial class DriverCareer
{
    internal Canvas dashboard;
    const string CompactPreference="Borough.DriverCareer.CompactHUD";
    bool compactHud;
    internal bool CompactHud=>compactHud&&(Active||HasDirections);
    void ToggleHud(){
        compactHud=!compactHud;
        if(Arg("-careerCheck")==null){PlayerPrefs.SetInt(CompactPreference,compactHud?1:0);PlayerPrefs.Save();}
    }
    internal bool HasDispatchDetail=>HasDirections||Active&&(Mine.jobs.Count>0||VisiblePolice()!=null||Time.unscaledTime<receiptUntil||shift.minutes>=1710);
    internal string IdleShift=>$"Day {shift.day}   ·   {ClockText(shift.minutes)}    J   Dispatch";
    internal float CompactHeight=>HasDispatchDetail?164:144;
    internal Rect DrivingPane(float h)=>CompactHud?new Rect(0,h-CompactHeight,HasDispatchDetail?528:208,CompactHeight):new Rect(0,h-228,HasDispatchDetail?710:282,228);
    internal bool HasDirections=>!string.IsNullOrEmpty(maneuver);
    internal void RefreshDashboard(){
        if(!dashboard){
            var root=new GameObject("Driver dispatch",typeof(RectTransform),typeof(Canvas),typeof(CanvasScaler));
            root.transform.SetParent(transform,false);root.layer=5;dashboard=root.GetComponent<Canvas>();
            dashboard.renderMode=RenderMode.ScreenSpaceOverlay;dashboard.sortingOrder=6;
            var scaler=root.GetComponent<CanvasScaler>();scaler.uiScaleMode=CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution=new Vector2(1440,810);scaler.screenMatchMode=CanvasScaler.ScreenMatchMode.Expand;
        }
        dashboard.enabled=session.Ready&&(board||ReportOpen)&&(!session.Car.Paused||shift.closed)&&!session.Car.MapOpen;
        DrawCareerMenu();
    }
    void LateUpdate(){if(session&&session.Ready)RefreshDashboard();}
    CareerCase VisiblePolice(){
        CareerCase nearby=null;
        foreach(var item in shift.cases){
            if(string.IsNullOrEmpty(item.caption)||item.state==CareerHeat.Clear&&item.phase>7)continue;
            if(item.target==LocalKey)return item;
            if(session.Link.Together&&(InFriendCar(owner)||Vector3.Distance(session.PlayerPosition,item.cruiser)<45))nearby=item;
        }
        return nearby;
    }
    void PoliceCopy(CareerCase police,out string heading,out string caption,out string context){
            bool local=police.target==LocalKey;
            bool chase=police.state==CareerHeat.Pursuit||police.state==CareerHeat.Backup;
            string target=police.state==CareerHeat.Investigate?"AREA INVESTIGATION":local?"YOUR VEHICLE":"FRIEND’S VEHICLE";
            string heat=police.state==CareerHeat.Backup?"   /   HEAT 3":police.state==CareerHeat.Pursuit?"   /   HEAT 2":
                police.state==CareerHeat.Roadside||police.state==CareerHeat.Signal?"   /   HEAT 1":"";
            heading="POLICE   /   "+target+heat;
            caption=police.caption.Replace("Your vehicle · ","").Replace(" · Route restored","");
            if(police.cooperating&&police.state==CareerHeat.Roadside)caption="Hold here";
            else if(police.cooperating&&police.caption.StartsWith("Stop acknowledged"))caption="Stop acknowledged";
            context=chase&&local?"Stop · K or Dispatch → Surrender":police.cooperating?(local?"Job timers paused":"Their timers paused")+"   ·   "+police.reason:maneuver;
            if(police.officerOut&&police.state!=CareerHeat.Clear){
                heading+="   /   OFFICER ON FOOT";
                if(local)context=police.officerTask==OfficerWindow?"Officer at your window · Hold here":
                    police.officerTask==OfficerCover?"Officer behind cover · Stop · K or Dispatch → Surrender":
                    police.officerTask==OfficerSearch?"Officer searching on foot":
                    police.officerTask==OfficerReturn?"Officer returning to the cruiser":
                    police.state==CareerHeat.Signal||police.state==CareerHeat.Roadside?"Officer walking up · Hold here":"Officer on foot · Stop · K or Dispatch → Surrender";
            }
    }
    void DrawCompactInfo(CareerAccount a,CareerCase police,float w){
        string heading,title,detail;
        if(police!=null)PoliceCopy(police,out heading,out title,out detail);
        else{
            string movement=session.Foot.Out?"On foot":Mathf.RoundToInt(session.Car.Speed*2.23694f)+" mph";
            if(!session.Foot.Out&&(session.Car.Wear.FlatMask!=0||session.Car.Wear.SmokeLevel>0))
                movement+=session.Car.Wear.FlatMask!=0?"   ·   Flat tire":"   ·   Engine smoking";
            heading=(Active?ClockText(shift.minutes)+"    /    ":"")+movement;
            title=HasDirections?maneuver:shift.minutes>=1710?"Closing at 5:00 AM":session.Street;
            detail=HasDirections?navigationDetail:Active&&Time.unscaledTime<receiptUntil?a.message:"J   Dispatch";
        }
        DockText(0,0,w,19,heading,14,police!=null?amber:teal);
        DockText(0,19,w,42,title,20,cream,true);
        DockText(0,62,w,39,detail,15,police!=null?amber:cream);
        string clocks="";
        for(int i=0;Active&&i<a.jobs.Count;i++){
            var j=a.jobs[i];float left=j.estimate-j.Eligible;
            clocks+=(i==0?"":"      ")+(i==focusedJob?"› ":"")+(a.jobs.Count>1?"#"+(i+1)+"  ":"")+Seconds(Mathf.Abs(left))+(left<0?" late":" left");
        }
        DockText(0,100,w,20,clocks,15,teal);
    }
    internal void DrawDispatchInfo(Rect bounds){
        GUI.BeginGroup(bounds);
        float w=bounds.width;
        var a=Mine;var police=Active?VisiblePolice():null;
        if(CompactHud){DrawCompactInfo(a,police,w);GUI.EndGroup();return;}
        if(Active)DockText(0,0,w,24,$"DAY {shift.day}   /   {ClockText(shift.minutes)}     {CareerAccount.Cash(a.balance)}",16,teal);
        if(police!=null){
            PoliceCopy(police,out string heading,out string caption,out string context);
            DockText(0,27,w,21,heading,15,amber);DockText(0,48,w,56,caption,24,cream,true);
            if(!string.IsNullOrEmpty(context))DockText(0,106,w,28,context,16,amber);
        }else{
            string title=HasDirections?maneuver:shift.minutes>=1710?"Closing at 5:00 AM":"Ready for dispatch";
            DockText(0,28,w,44,title,30,cream,true);
            string detail=HasDirections?navigationDetail:shift.minutes>=1710?"Unfinished jobs resume at 9:00 AM.":"Open dispatch to choose a job.";
            DockText(0,74,w,44,detail,18,cream);
        }
        if(Active){
            for(int i=0;i<a.jobs.Count;i++){
                var j=a.jobs[i];string action=j.scared?"Safe exit":j.aboard?"Drop off":"Pick up";
                string name=j.scared&&!j.hasExitStop?"Nearest safe curb":j.Target.name;
                bool selected=i==Mathf.Clamp(focusedJob,0,a.jobs.Count-1);
                DockText(0,139+24*i,w-130,24,(selected?"›  ":"    ")+action+"  "+name,16,selected?teal:cream);
                DockText(w-128,139+24*i,128,24,DeadlineText(j.estimate-j.Eligible),15,cream,false,true);
            }
            if(police==null&&!string.IsNullOrEmpty(a.message)){
                if(a.jobs.Count==0)DockText(0,125,w,61,a.message,16,cream);
                else if(a.jobs.Count==1&&(a.message.Contains("★")||a.message.StartsWith("Passenger · ")))
                    DockText(0,160,w,30,a.message,15,cream);
            }
            string controls=a.jobs.Count>1?"J   Dispatch       N   Switch stop":"J   Dispatch";
            DockText(0,191,w,23,controls+"       F2   Minimize",14,teal);
        }
        GUI.EndGroup();
    }
}
