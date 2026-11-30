using UnityEngine;
using UnityEngine.InputSystem.DualShock;

public partial class DriveHud {
    CityAircraft lastDoorCraft;
    bool atAircraftDoor;
    float doorHintEnd;
    string streetPlaneNotice;
    float streetPlaneNoticeUntil;
    internal void StreetPlaneNotice(string note){streetPlaneNotice=note;streetPlaneNoticeUntil=Time.unscaledTime+6;}
    void DrawStreetPlaneNotice(){
        if(Time.unscaledTime>=streetPlaneNoticeUntil)return;
        var craft=session.Foot.Aircraft;
        if(craft==null||session.Foot.Mode==DriverMode.Flying)return;
        Vector3 screen=session.lens.WorldToViewportPoint(craft.hull.position+Vector3.up*2.5f);
        float x=Mathf.Clamp(screen.z>0?screen.x*width:width*.5f,160,width-160);
        float y=Mathf.Clamp(screen.z>0?(1-screen.y)*height:83,83,height-170);
        Box(x-145,y,290,30,ink);Label(x-142,y,284,30,streetPlaneNotice,16,ivory,true,TextAnchor.MiddleCenter);
    }
    bool FlightPanelVisible(){
        DrawStreetPlaneNotice();
        var foot=session.Foot;
        if(foot.Aircraft==null)return false;
        bool atDoor=foot.Mode==DriverMode.Walking&&Vector3.Distance(foot.Position,foot.Aircraft.Door)<3.3f;
        if(atDoor&&(!atAircraftDoor||foot.Aircraft!=lastDoorCraft))doorHintEnd=Time.unscaledTime+4;
        lastDoorCraft=foot.Aircraft;atAircraftDoor=atDoor;
        return foot.Mode==DriverMode.Flying||atDoor;
    }
    void DrawFlightPanel(DriveCar car){
        var foot=session.Foot;var craft=foot.Aircraft;
        bool flying=foot.Mode==DriverMode.Flying,pad=car.PadActive;
        if(!flying&&Time.unscaledTime>doorHintEnd)return;
        float w=312,x=width-w-26,y=height-(flying?141:114);
        GlassPanel.Draw(new Rect(x,y,w,flying?111:84),null,15);
        Label(x+16,y+7,w-32,29,CityFleet.AircraftNames[craft.Type],23,ivory,true);
        if(!flying){
            Label(x+16,y+43,w-32,27,(pad?BoroughPad.West:"F")+"  Board"+(CityAircraft.StreetPlane(craft.Type)?"":"     "+(pad?BoroughPad.East:"B")+"  Return to street"),16,gold);
            return;
        }
        bool heli=craft.Type==CityAircraft.Helicopter;
        string power=Mathf.RoundToInt(craft.Throttle*100)+(heli?"% power":"% throttle");
        Label(x+16,y+39,w-32,26,Mathf.RoundToInt(craft.Speed*3.6f)+" km/h     "+power,19,gold,true);
        Label(x+16,y+70,w-32,23,craft.Grounded?"On ground":Mathf.RoundToInt(craft.HeightAboveGround)+" m above ground",16,ivory);
    }
    // Shared Controls screen supplies the page switcher and selects the input device.
    void DrawFlightControls(float left,float top,float sw,bool pad){
        bool sony=BoroughPad.Device is DualShockGamepad;
        string triggers=sony?"R2 / L2":"RT / LT";
        string pedals=BoroughPad.LB+" / "+BoroughPad.RB;
        string[] labels={"Board / exit when stopped","Helicopter climb / descend","Helicopter travel","Helicopter turn / sidestep","Helicopter stabilize","Plane throttle / taxi brake","Plane bank / turn","Plane climb / descend","Plane level / wheel brake","Precision rudder · plane","Orbit camera","Return from launch pad"};
        string[] keys=pad?new[]{BoroughPad.West,triggers,"Left stick forward / back",pedals+" / left stick sideways","Release sticks and triggers or "+BoroughPad.South,triggers+" / "+BoroughPad.South,"Left stick sideways","Left stick pull / push",BoroughPad.South,pedals,"Right stick",BoroughPad.East}:
            new[]{"F","Space / Left Ctrl","W / S","A / D to turn · Q / E to sidestep","Release movement keys or Shift","W / S","A / D","Space / Left Ctrl","Left Shift","Q / E","Hold RMB and move mouse","B"};
        for(int i=0;i<labels.Length;i++){
            float y=top+i*27;
            Label(left+4,y,sw*.48f,26,labels[i],16,MenuText);
            Label(left+sw*.44f,y,sw*.55f,26,keys[i],15,GlassPanel.Seafoam,false,TextAnchor.MiddleRight);
            Box(left,y+26,sw,1,new Color(.68f,.82f,.87f,.16f));
        }
    }
}
