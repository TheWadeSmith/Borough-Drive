using UnityEngine;

public sealed partial class DriveTitle
{
    const string AreaDetailsPreference="Borough.AreaBuild.ShowDetails";
    bool? areaDetails;
    bool ShowAreaDetails=>areaDetails??=PlayerPrefs.GetInt(AreaDetailsPreference,0)==1;
    GUIStyle logText;
    internal bool AreaBuildFailed=>buildProgress!=null&&buildProgress.Failed;
    internal int AreaBuildPercent=>buildProgress?.Percent??-1;
    internal int AreaActivityCount=>buildProgress?.Entries.Count??0;
    internal string AreaEstimate=>buildProgress?.Estimate()??"";
    void DrawBuildActivity(float x,float y){
        var area=buildProgress;
        Label(new Rect(x,y+8,611,50),area.Finished?"AREA READY":area.Failed?"BUILD STOPPED":
            area.AwaitingSave?"READY TO SAVE":Job.Rerender?"RERENDERING AREA":"CREATING AREA",44,Cream,true);
        Label(new Rect(x,y+59,611,36),Job.Name,25,GlassPanel.Gold,true);
        logText??=new GUIStyle(bodyStyle){fontSize=17,wordWrap=true,richText=false,alignment=TextAnchor.UpperLeft};
        {
            Label(new Rect(x,y+106,525,33),area.Stage,22,GlassPanel.Paper,true);
            var align=type.alignment;type.alignment=TextAnchor.MiddleRight;
            if(!area.AwaitingSave)Label(new Rect(x+527,y+102,84,40),area.Percent+"%",31,GlassPanel.Paper,true);
            type.alignment=align;
            GlassPanel.Round(new Rect(x,y+149,611,10),new Color(.53f,.68f,.74f,.28f),5);
            if(!area.AwaitingSave&&area.Percent>0)GlassPanel.Round(new Rect(x,y+149,611*area.Percent*.01f,10),GlassPanel.Seafoam,5);
            Label(new Rect(x,y+166,335,29),area.Estimate(),19,Cream,true);
            type.alignment=TextAnchor.MiddleRight;
            Label(new Rect(x+337,y+166,274,29),"Elapsed  "+AreaBuildProgress.TimeLabel(area.Elapsed),18,GlassPanel.Seafoam);type.alignment=align;
            if(ShowAreaDetails)DrawAreaDetails(area,x,y);
            else{
                string summary=area.Finished||area.Failed?Job.Message:area.LastWorkerOperation;
                if(!string.IsNullOrEmpty(summary)&&summary!=area.Stage)
                    MenuTextFit.Draw(new Rect(x,y+268,610,74),summary,logText);
            }
        }
        if(area.Finished){
            if(FormButton(new Rect(x,y+526,175,42),overlayHud?"Switch district":"Drive now",buttonStyle))OpenBuiltArea(Job.Result);
            if(FormButton(new Rect(x+190,y+526,184,42),"Saved areas",buttonStyle))OpenLibrary();
        }else if(area.Failed&&FormButton(new Rect(x,y+526,175,42),"Edit request",buttonStyle))EditFailedArea();
        if(area.Failed&&FormButton(new Rect(x+190,y+526,184,42),"Retry area",buttonStyle))RetryFailedArea();
        if(!string.IsNullOrEmpty(areaTravelNotice)&&!overlayHud)Label(new Rect(x,y+505,611,20),areaTravelNotice,15,Amber);
        if(JobBusy&&FormButton(new Rect(x+209,y+526,184,42),"Cancel build",buttonStyle))Job.Cancel();
        if(FormButton(new Rect(x+432,y+526,179,42),overlayHud?(area.Finished?"Stay":"Keep driving"):"Back to menu",buttonStyle)){
            if(overlayHud)KeepDriving();else BackFromBuilder();
        }
        DrawAreaDetailsCheckbox(x,y);
    }

    void DrawAreaDetailsCheckbox(float x,float y){
        var row=new Rect(x,y+218,225,34);
        bool checkedBefore=ShowAreaDetails;
        GlassPanel.Round(row,row.Contains(Event.current.mousePosition)?new Color(.34f,.52f,.62f,.44f):GlassPanel.Harbor,7);
        GlassPanel.Round(new Rect(row.x+9,row.y+8,18,18),checkedBefore?GlassPanel.Seafoam:new Color(.8f,.9f,.93f,.58f),3);
        if(!checkedBefore)GlassPanel.Round(new Rect(row.x+11,row.y+10,14,14),GlassPanel.Harbor,2);
        else Label(new Rect(row.x+12,row.y+6,18,21),"✓",16,GlassPanel.Harbor);
        Label(new Rect(row.x+36,row.y,180,row.height),"Show details",18,Cream);
        if(keyboardActivityFocus)Label(new Rect(x+244,row.y,350,row.height),"Arrow keys to focus · Space to select",15,GlassPanel.Seafoam);
        if(FormButton(row,GUIContent.none,GUIStyle.none)){
            areaDetails=!checkedBefore;
            PlayerPrefs.SetInt(AreaDetailsPreference,checkedBefore?0:1);
            PlayerPrefs.Save();
            followLog=true;buildLogScroll=Vector2.zero;
        }
    }

    void DrawAreaDetails(AreaBuildProgress area,float x,float y){
        var signal=area.WorkerSignalAge;
        string signalText=signal is int age?"Last worker message  ·  "+AreaBuildProgress.TimeLabel(age)+" ago":"No worker message yet";
        bool quiet=signal>=15&&Job.WorkerRunning;
        Label(new Rect(x,y+257,611,24),Job.JobPhase+(quiet?" · No recent worker message":""),17,Cream,true);
        Label(new Rect(x,y+281,611,22),signalText,16,GlassPanel.Seafoam);
        if(Job.WorkerRunning)
            Label(new Rect(x,y+304,611,22),"Worker CPU  ·  "+(Job.WorkerCpu??"Sampling…"),16,GlassPanel.Seafoam);
        MenuTextFit.Draw(new Rect(x,y+328,610,38),area.PhaseDetail??area.LastWorkerOperation,logText);
        var panel=new Rect(x,y+375,611,129);
        GlassPanel.Round(panel,new Color(.035f,.075f,.105f,.80f),9);
        var view=new Rect(panel.x+8,panel.y+7,panel.width-16,panel.height-14);
        float rowWidth=view.width-89,height=0;
        foreach(var entry in area.Entries)height+=Mathf.Max(23,logText.CalcHeight(new GUIContent(entry.message),rowWidth))+6;
        var content=new Rect(0,0,view.width-22,Mathf.Max(height,view.height));
        float bottom=Mathf.Max(0,height-view.height);
        buildLogScroll.y=followLog&&Event.current.type!=EventType.ScrollWheel?bottom:Mathf.Clamp(buildLogScroll.y,0,bottom);
        buildLogScroll=GUI.BeginScrollView(view,buildLogScroll,content,false,false);
        float top=0, visibleTop=buildLogScroll.y, visibleBottom=visibleTop+view.height;
        foreach(var entry in area.Entries){
            float row=Mathf.Max(23,logText.CalcHeight(new GUIContent(entry.message),rowWidth));
            if(top+row>=visibleTop&&top<=visibleBottom){
                Label(new Rect(5,top,58,24),AreaBuildProgress.TimeLabel(entry.seconds),16,GlassPanel.Seafoam);
                GUI.Label(new Rect(68,top+1,rowWidth,row),entry.message,logText);
            }
            top+=row+6;
        }
        GUI.EndScrollView();
        followLog=buildLogScroll.y>=bottom-2;
    }
}
