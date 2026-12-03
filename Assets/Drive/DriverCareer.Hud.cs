using System.Collections.Generic;
using UnityEngine;

public sealed partial class DriverCareer
{
    internal List<Vector3> guidance;
    int routeJob,lastReceipt;float routeAt,receiptUntil;
    Vector3 lastRouteOrigin;
    GUIStyle hudType;
    Font hudBody,hudDisplay;
    static readonly Color teal=new(.57f,.89f,.79f),cream=new(.97f,.95f,.87f),amber=new(1,.78f,.42f);
    static string ClockText(float n){
        int h=(int)n/60%24,m=(int)n%60;return $"{(h+11)%12+1}:{m:00} {(h<12?"AM":"PM")}";
    }
    static string Seconds(float n){int t=Mathf.CeilToInt(Mathf.Abs(n));return (n<0?"-":"")+$"{t/60}:{t%60:00}";}
    static string DeadlineText(float seconds)=>Seconds(Mathf.Abs(seconds))+(seconds<0?" overdue":" remaining");
    void DockText(float x,float y,float w,float h,string text,int size,Color color,bool heading=false,bool right=false){
        text=BoroughPad.Glyph(text);
        if(hudType==null){
            hudBody=Resources.Load<Font>("Interface");hudDisplay=Resources.Load<Font>("Display");
            hudType=new GUIStyle(GUI.skin.label){padding=new RectOffset(),wordWrap=true,clipping=TextClipping.Clip};
        }
        hudType.font=heading?hudDisplay:hudBody;hudType.fontSize=size;hudType.normal.textColor=color;
        hudType.alignment=right?TextAnchor.MiddleRight:TextAnchor.MiddleLeft;MenuTextFit.Draw(new Rect(x,y,w,h),text,hudType);
    }
    internal static Color StopColor(CareerJob job)=>job.aboard?GlassPanel.Gold:GlassPanel.Seafoam;
    internal CareerJob MapFocus=>Following();
    internal bool ShowsJobMarker(CareerJob job)=>job.district==session.Location.id&&(!job.scared||job.hasExitStop);
    internal static Vector3 StopPosition(CareerJob job,bool driving)=>driving||job.ride?job.Target.curb:job.Target.door;
    void OnGUI()
    {
        if(!session||!session.Ready||!session.Car||session.Car.MapOpen||session.Car.Paused||board||ReportOpen||session.Foot.WheelOpen)return;
        float scale=Mathf.Max(.35f,Mathf.Min(Screen.width/1440f,Screen.height/810f));
        var old=GUI.matrix;GUI.matrix=Matrix4x4.Scale(Vector3.one*scale);GUI.depth=-25;
        float width=Screen.width/scale,height=Screen.height/scale;
        var job=Following();
        if(GlanceOpen)
        {
            var area=new Rect((width-490)*.5f,height-132,490,100);
            GlassPanel.Draw(area,null,12);
            string title=job!=null?job.StopSymbol+"  "+job.Target.name:"Phone";
            DockText(area.x+16,area.y+9,455,37,title,22,cream,true);
            string detail=job!=null?DeadlineText(job.estimate-job.Eligible):"Press J again to open Jobs.";
            DockText(area.x+16,area.y+49,455,23,BoroughPad.Active?detail.Replace("J again","← again"):detail,16,teal);
            string alert=VisiblePolice()?.caption;
            if(string.IsNullOrEmpty(alert)&&Time.unscaledTime<receiptUntil)alert=Mine.message;
            if(!string.IsNullOrEmpty(alert))DockText(area.x+16,area.y+71,455,23,alert,15,amber);
        }
        if(!Active&&ShortcutCanStart&&session.GraphicsOptions.HudMode<2&&!CompactHud)
            MarkerText(new Rect(30,height-247,270,30),"J   Start "+ModeName(shift.campaign?CareerMode.Campaign:CareerMode.FreePlay)+" shift",cream);
        else if(job!=null&&ShowsJobMarker(job))
        {
            var target=StopPosition(job,false);
            float distance=Vector3.Distance(session.PlayerPosition,target);
            var screen=session.lens.WorldToViewportPoint(target+Vector3.up*1.7f);
            bool visible=screen.z>0&&screen.x>.08f&&screen.x<.87f&&screen.y>.20f&&screen.y<.93f;
            var delta=new Vector2(screen.x-.5f,.5f-screen.y)*(screen.z>0?1:-1);
            if(!visible&&delta.sqrMagnitude<.01f)delta=Vector2.down;
            var center=new Vector2(width*.5f,height*.5f);
            var edge=new Vector2(width*.40f,height*.34f);
            if(!visible)delta/=Mathf.Max(Mathf.Abs(delta.x),Mathf.Abs(delta.y));
            var pin=visible?new Vector2(screen.x*width,(1-screen.y)*height):center+Vector2.Scale(edge,delta);
            var rect=new Rect(pin.x-35,pin.y,215,30);
            string label=job.StopSymbol+$"  {distance:0} m";
            if(!visible)label=(Mathf.Abs(delta.x)>Mathf.Abs(delta.y)?(delta.x<0?"← ":"→ "):(delta.y<0?"↑ ":"↓ "))+label;
            if(visible&&distance<5)
                label=job.ride?"Y   Passenger curb":session.Foot.Mode==DriverMode.Walking?
                    (job.aboard?"Y   Door handoff":job.package?"Y   Collect package":"Y   Collect order"):"F   Exit at door";
            MarkerText(rect,label,StopColor(job));
        }
        GUI.matrix=old;
    }
    void MarkerText(Rect rect,string text,Color tint){
        text=BoroughPad.Glyph(text);
        DockText(rect.x+1,rect.y+2,rect.width,rect.height,text,19,Color.black,true);
        DockText(rect.x,rect.y,rect.width,rect.height,text,19,tint,true);
    }
}
