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
    void OnGUI(){
        if(!session||!session.Ready||!session.Car||session.Car.MapOpen||session.Car.Paused||board||ReportOpen||
            session.GraphicsOptions.HudMode>=2||CompactHud||session.Foot.WheelOpen)return;
        float scale=Mathf.Max(.35f,Mathf.Min(Screen.width/1440f,Screen.height/810f));
        var old=GUI.matrix;GUI.matrix=Matrix4x4.Scale(Vector3.one*scale);GUI.depth=-25;
        if(!Active&&ShortcutCanStart){
            var hint=new Rect(30,Screen.height/scale-247,235,30);
            MarkerText(hint,"J   Start "+ModeName(shift.campaign?CareerMode.Campaign:CareerMode.FreePlay)+" shift");
        }else{
            var job=Following();
            if(job!=null&&(!job.scared||job.hasExitStop)){
                var target=job.ride?job.Target.curb:job.Target.door;
                float distance=Vector3.Distance(session.PlayerPosition,target);
                var screen=session.lens.WorldToViewportPoint(target+Vector3.up*1.7f);
                if(distance<80&&screen.z>0&&screen.x>.04f&&screen.x<.90f&&screen.y>.3f&&screen.y<.94f){
                    var rect=new Rect(screen.x*Screen.width/scale,(1-screen.y)*Screen.height/scale,180,30);
                    string label=$"◆  {distance:0} m";
                    if(distance<5)label=job.ride?"Y   Passenger curb":session.Foot.Mode==DriverMode.Walking?"Y   Door handoff":"F   Exit at door";
                    MarkerText(rect,label);
                }
            }
        }
        GUI.matrix=old;
    }
    void MarkerText(Rect rect,string text){
        text=BoroughPad.Glyph(text);
        DockText(rect.x+1,rect.y+2,rect.width,rect.height,text,19,Color.black,true);
        DockText(rect.x,rect.y,rect.width,rect.height,text,19,cream,true);
    }
}
