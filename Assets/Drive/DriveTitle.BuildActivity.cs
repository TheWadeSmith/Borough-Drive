using UnityEngine;

public sealed partial class DriveTitle
{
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
        logText??=new GUIStyle(bodyStyle){fontSize=17,wordWrap=true,alignment=TextAnchor.UpperLeft};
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
            Label(new Rect(x,y+223,254,29),"BUILD ACTIVITY",19,Cream,true);
            type.alignment=TextAnchor.MiddleRight;
            if(!area.Finished&&!area.Failed&&!area.AwaitingSave)Label(new Rect(x+254,y+223,357,29),"Current step  "+AreaBuildProgress.TimeLabel(area.StageAge),17,GlassPanel.Seafoam);
            type.alignment=align;
            var panel=new Rect(x,y+260,611,244);
            GlassPanel.Round(panel,new Color(.035f,.075f,.105f,.80f),9);
            var view=new Rect(panel.x+8,panel.y+7,panel.width-16,panel.height-14);
            float rowWidth=view.width-89,height=0;
            foreach(var entry in area.Entries)height+=Mathf.Max(23,logText.CalcHeight(new GUIContent(entry.message),rowWidth))+6;
            bool waiting=!area.Finished&&!area.Failed&&!area.AwaitingSave&&area.QuietSeconds>=12;
            if(waiting)height+=29;
            var content=new Rect(0,0,view.width-22,Mathf.Max(height,view.height));
            float bottom=Mathf.Max(0,height-view.height);
            if(followLog&&Event.current.type!=EventType.ScrollWheel)buildLogScroll.y=bottom;
            buildLogScroll=GUI.BeginScrollView(view,buildLogScroll,content,false,false);
            float top=0, visibleTop=buildLogScroll.y, visibleBottom=visibleTop+view.height;
            foreach(var entry in area.Entries){
                float row=Mathf.Max(23,logText.CalcHeight(new GUIContent(entry.message),rowWidth));
                if(top>=visibleTop && top+Mathf.Max(24,row+1)<=visibleBottom){
                    Label(new Rect(5,top,58,24),AreaBuildProgress.TimeLabel(entry.seconds),16,GlassPanel.Seafoam);
                    GUI.Label(new Rect(68,top+1,rowWidth,row),entry.message,logText);
                }else if(row+1>view.height && top<visibleBottom && top+row+1>visibleTop){
                    // Very long source diagnostics can span a page. Clip only at text-line boundaries.
                    float line=logText.lineHeight;
                    float first=Mathf.Max(0,Mathf.Ceil((visibleTop-top-1)/line)*line);
                    float last=Mathf.Min(row,Mathf.Floor((visibleBottom-top-1)/line)*line);
                    if(last>first){
                        GUI.BeginGroup(new Rect(68,top+1+first,rowWidth,last-first));
                        GUI.Label(new Rect(0,-first,rowWidth,row),entry.message,logText);
                        GUI.EndGroup();
                    }
                }
                top+=row+6;
            }
            if(waiting && top>=visibleTop && top+24<=visibleBottom)Label(new Rect(68,top,rowWidth,24),"Waiting for the next update · "+AreaBuildProgress.TimeLabel(area.QuietSeconds),16,GlassPanel.Seafoam);
            GUI.EndScrollView();
            followLog=buildLogScroll.y>=bottom-2;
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
    }
}
