using UnityEngine;

public partial class DriveHud
{
    public static Rect PauseRect(float w,float h)=>new Rect((w-914)*.5f,(h-574)*.5f,914,574);
    static readonly Color MenuText=GlassPanel.Paper,TextMuted=new(.745f,.816f,.857f),Selection=new(.23f,.59f,.68f,.285f),RowFill=new(.48f,.66f,.79f,.105f);
    GUIStyle addressStyle;
    static string Toggle(bool active)=>active?"On":"Off";
    void Row(int id,Rect r,string title,string value="",bool locked=false){
        bool hover=r.Contains(Event.current.mousePosition);
        var color=id==selected?Selection:hover&&!locked?new Color(.40f,.65f,.79f,.215f):RowFill;
        var surface=r;
        if(id==selected)surface.xMin-=session.Feel.UiPulse*30;
        GlassPanel.Round(surface,color,10);
        float left=string.IsNullOrEmpty(value)?r.width-32:r.width*.50f-22;
        Label(r.x+15,r.y,left,r.height,title,r.width<340?16:19,locked?TextMuted:MenuText);
        if(value.Length>0)Label(r.x+r.width*.50f,r.y,r.width*.50f-16,r.height,value,r.width<340?16:18,locked?TextMuted:GlassPanel.Seafoam,true,TextAnchor.MiddleRight);
        if(Hit(r)){selected=id;Activate(id);}
    }
    void Stepper(int id,Rect r,string label,string detail,string value,int level,int max,bool locked){
        GlassPanel.Round(r,id==selected?Selection:RowFill,12);
        Label(r.x+16,r.y+5,r.width*.5f,29,label,22,MenuText,true);
        Label(r.x+16,r.y+33,r.width*.52f,22,detail,14,TextMuted);
        float start=r.xMax-164;
        for(int side=0;side<2;side++){
            int step=side==0?-1:1;
            var b=new Rect(start+side*112,r.center.y-18,36,36);
            bool ok=!locked&&(step<0?level>0:level<max);
            GlassPanel.Round(b,ok?new Color(.40f,.71f,.78f,.25f):new Color(.33f,.55f,.68f,.09f),10);
            Label(b.x,b.y,b.width,b.height,side==0?"−":"+",23,ok?GlassPanel.Paper:TextMuted,false,TextAnchor.MiddleCenter);
            if(Hit(b)){selected=id;if(ok)Activate(id,step);}
        }
        Label(start+37,r.center.y-21,75,42,value,25,GlassPanel.Gold,true,TextAnchor.MiddleCenter);
        if(Hit(r))selected=id;
    }
    Rect NetBackRow(float x,float y,float w,bool guest)=>new Rect(x,y+67+(guest?4:5)*51,w,43);
    void DrawPause(){
        var pane=PauseRect(width,height);float x=pane.x,y=pane.y;
        GUI.color=new Color(.04f,.12f,.17f,.32f);GUI.DrawTexture(new Rect(0,0,width,height),Texture2D.whiteTexture);GUI.color=Color.white;
        GlassPanel.Draw(pane,session.GraphicsOptions.MenuBackdrop,24);
        GlassPanel.Round(new Rect(x+11,y+11,198,493),GlassPanel.Harbor,17);
        var car=session.Car;var world=session.Extras;var net=session.Link;
        Label(x+26,y+20,174,36,"BOROUGH DRIVE",25,GlassPanel.Paper,true);
        var mode=GetComponent<DriverCareer>()?.Mode??CareerMode.Sandbox;
        Label(x+27,y+53,178,21,(net.IsGuest?"Guest":net.IsHost?"Host":"Singleplayer")+"  ·  "+DriverCareer.ModeName(mode),14,GlassPanel.Gold);
        Box(x+27,y+85,162,1,new Color(.85f,.93f,.87f,.25f));
        for(int i=0;i<Tabs.Length;i++){
            var b=new Rect(x+20,y+100+i*50,180,42);bool on=tab==i;
            if(on||b.Contains(Event.current.mousePosition))GlassPanel.Round(b,on?new Color(.22f,.48f,.61f,.52f):new Color(.57f,.74f,.85f,.13f),11);
            GlassPanel.Round(new Rect(b.x+10,b.center.y-2.5f,5,5),on?GlassPanel.Gold:new Color(.57f,.72f,.82f,.75f),2.5f);
            Label(b.x+21,b.y,b.width-27,b.height,Tabs[i],20,on?MenuText:GlassPanel.Paper,on);
            if(Hit(b))PickTab(i);
        }
        Label(x+27,y+463,166,25,"v"+Application.version,14,TextMuted);
        float left=x+243,top=y+107,sw=pane.width-270;
        Label(left,y+20,sw,54,travelOpen?"Travel together":tuningOpen?"Vehicle tuning":spawnMenu?"Spawn a vehicle":Tabs[tab],43,MenuText,true);
        Label(left,y+73,sw,22,tuningOpen?"Your "+DriveCar.Models[car.ModelType]:session.DistrictName+"  /  "+session.Region,16,TextMuted);
        Rect Line(int n)=>new Rect(left,top+n*51,sw,43);
        string hint="";
        if(travelOpen){
            hint=DrawDestinations(left,top,sw);
        }else if(Current==Page.World){
            bool guest=net.IsGuest;
            string region=session.MapId==0?" in district":" per zone";
            Stepper(0,new Rect(left,top,sw,56),"Pedestrians",session.Crowd.PerZoneTarget+" target"+region,PopulationScale.Label(session.Crowd.Density),session.Crowd.Density,PopulationScale.PedestrianMax,guest);
            Stepper(1,new Rect(left,top+60,sw,56),"NPC cars",session.Traffic.ActiveCount+" active / "+session.Traffic.Target+" target",PopulationScale.Label(session.Traffic.Density),session.Traffic.Density,PopulationScale.TrafficMax,guest);
            Row(2,new Rect(left,top+120,sw,36),"Night lighting",GetComponent<DriverCareer>()?.Active==true?"Career clock":Toggle(world.Night),guest);
            Row(3,new Rect(left,top+161,sw,36),"Jump ramps",Toggle(world.Ramps),guest);
            Row(4,new Rect(left,top+202,sw,36),"Travel together",mode==CareerMode.Campaign?"Frederick only  ·  Campaign":net.IsHost&&net.FriendChoice.HasValue?"Friend suggested a district":"Choose destination",mode==CareerMode.Campaign);
            Row(5,new Rect(left,top+243,sw,36),"Session mode","‹  "+DriverCareer.ModeName(mode)+"  ›",guest);
            Row(6,new Rect(left,top+284,sw,36),"Sound settings","Adjust volumes");
            float half=(sw-10)*.44f,third=(sw-half-20)*.5f;
            string buildStatus=AreaMenuStatus();
            Row(7,new Rect(left,top+325,half,36),buildStatus.Length==0?"Create new map":"Build activity",buildStatus);
            Row(8,new Rect(left+half+10,top+325,third,36),"Saved areas");
            Row(9,new Rect(left+half+third+20,top+325,third,36),"Building photos");
            hint=selected==7?(buildStatus.Length==0?"Generate a new area while you keep driving.":"Open the current build for progress and available actions."):
                selected==8?"Browse maps saved on this PC.":
                selected==9?"Link local photos to building addresses and check their use on the last render.":
                selected==4&&mode==CareerMode.Campaign?"Campaign stays in Downtown Frederick. Switch to Free play to explore other areas.":
                selected==5?(guest?"The host chooses the session mode.":mode==CareerMode.Campaign?"Campaign: chapters on Downtown Frederick, its own save. Cheats are off.":
                mode==CareerMode.FreePlay?"Free play: jobs and pay on any area, its own save. Cheats are off.":"Sandbox: no jobs or pay, every cheat available. Pauses jobs and the shift clock for everyone."):
                guest?"Suggest a destination in Travel together. The host starts the trip.":"Population changes take effect on both players’ streets.";
        }else if(Current==Page.Drive){
            Row(0,Line(0),"Resume driving");Row(1,Line(1),"Camera",car.ViewName,car.Away);
            Row(2,Line(2),"Repair in place",Mathf.CeilToInt(car.Condition)+"%",car.Away);
            Row(3,Line(3),"Unstuck");Row(4,Line(4),"Fast sprint",Toggle(session.Foot.FastSprint));
            Row(5,Line(5),"Feedback strength",session.Feel.LevelName);
            Row(6,Line(6),confirmAreaExit==6?"Cancel build and return":"Return to main menu",confirmAreaExit==6?"Select again":"");
            Row(7,Line(7),confirmAreaExit==7?"Cancel build and quit":"Quit to desktop",confirmAreaExit==7?"Select again":"");
            if(confirmAreaExit>=0)hint="Leaving ends the current area build. Keep driving to let it finish.";
        }else if(spawnMenu){
            for(int i=0;i<DriveCar.Models.Length;i++){
                float cw=(sw-10)*.5f;
                Row(i,new Rect(left+(i%2)*(cw+10),top+(i/2)*47,cw,40),DriveCar.Models[i]);
            }
            for(int a=0;a<CityFleet.AircraftNames.Length;a++){
                int row=a+DriveCar.Models.Length;float cw=(sw-10)*.5f;
                Row(row,new Rect(left+(row%2)*(cw+10),top+(row/2)*47,cw,40),CityFleet.AircraftNames[a]);
            }
            Row(DriveCar.Models.Length+CityFleet.AircraftNames.Length,new Rect(left,top+((DriveCar.Models.Length+CityFleet.AircraftNames.Length+1)/2)*47,sw,40),"Back to vehicle");
            hint="Choose a vehicle. Aircraft spawn on a clear street nearby.";
        }else if(tuningOpen){
            for(int i=0;i<CarTuning.Names.Length;i++){
                var setting=(CarTuning.Setting)i;
                Stepper(i,new Rect(left,top+i*61,sw,56),CarTuning.Names[i],CarTuning.Descriptions[i],
                    car.Tuning.Display(setting),car.Tuning.Level(setting),CarTuning.Steps,false);
            }
            float half=(sw-10)*.5f;
            Row(5,new Rect(left,top+309,half,43),"Restore stock tuning");
            Row(6,new Rect(left+half+10,top+309,half,43),"Back to vehicle");
            hint="100% is stock. Your setup for this model is saved on this PC.";
        }else if(Current==Page.Vehicle){
            bool locked=mode!=CareerMode.Sandbox;const string sandbox="Sandbox only";
            Row(0,Line(0),"Vehicle",DriveCar.Models[car.ModelType],locked);Row(1,Line(1),"Paint",CoupeBody.PaintNames[car.PaintIndex]);
            Row(2,Line(2),"Tuning",locked?"Stock  ·  "+sandbox:"Edit setup",locked);Row(3,Line(3),"Headlights",Toggle(world.Headlights));
            float half=(sw-10)*.5f;
            Rect Assist(int row,int column)=>new Rect(left+column*(half+10),Line(row).y,half,43);
            Row(4,Assist(4,0),"Super speed",locked?sandbox:Toggle(car.SuperSpeed),locked);
            Row(5,Assist(4,1),"Super handling",locked?sandbox:Toggle(car.SuperHandling),locked);
            Row(6,Assist(5,0),"No damage",locked?sandbox:Toggle(car.Immune),locked);
            Row(7,Assist(5,1),"Super Impact",locked?sandbox:Toggle(car.SuperImpact),locked);
            Row(VehicleSpawnRow,Line(6),"Spawn car or aircraft…",locked?sandbox:"",locked);
            hint=locked?DriverCareer.ModeName(mode)+" keeps paint and headlights. Vehicle, tuning, assists and spawning are Sandbox-only.":
                selected==7?"Launch other vehicles with a hard hit.":DriveCar.ModelNotes[car.ModelType]+". Park to change vehicles.";
        }else if(Current==Page.Sound){
            for(int i=0;i<DriveSound.Labels.Length;i++){
                var bus=(DriveSound.Bus)i;
                var row=Line(i);
                GlassPanel.Round(row,i==selected?Selection:RowFill,10);
                Label(row.x+15,row.y,188,row.height,DriveSound.Labels[i],19,MenuText);
                var slider=new Rect(row.x+211,row.center.y-8,row.width-303,22);
                if(Event.current.type==EventType.MouseDown&&row.Contains(Event.current.mousePosition))selected=i;
                int level=DriveSound.Level(bus);
                int next=Mathf.RoundToInt(GUI.HorizontalSlider(slider,level,0,10));
                if(next!=level)DriveSound.Set(bus,next,true);
                Label(row.xMax-78,row.y,60,row.height,(next*10)+"%",18,GlassPanel.Seafoam,true,TextAnchor.MiddleRight);
            }
        }else if(Current==Page.Graphics){
            float cw=(sw-10)*.5f;
            for(int i=0;i<GraphicsOrder.Length;i++){
                int k=GraphicsOrder[i];
                Row(i,new Rect(left+(i%2)*(cw+10),top+(i/2)*54,cw,46),DriveGraphics.Names[k],session.GraphicsOptions.Value(k));
            }
        }else if(Current==Page.Controls){
            DrawBindings(left,top,sw);
            hint="Select a topic or switch the displayed input device.";
        }else if(!DirectControls){hint=DrawPrivate(left,top,sw);}else{
            style.wordWrap=true;
            Label(left,top,sw,52,net.Status,19,GlassPanel.Seafoam);
            style.wordWrap=false;
            if(net.SharingMap){
                Box(left,top+53,sw,4,RowFill);
                if(net.ShareProgress>0)Box(left,top+53,sw*net.ShareProgress,4,GlassPanel.Seafoam);
            }
            float start=top+67;
            Rect NetRow(int n)=>new Rect(left,start+n*51,sw,43);
            Row(0,NetRow(0),net.IsHost?"Stop hosting":net.IsGuest?"Disconnect":"Host an internet drive");
            var field=NetRow(1);GlassPanel.Round(field,selected==1?Selection:RowFill,10);
            Label(left+15,field.y,185,43,net.IsHost?"Your host address":"Friend’s IPv4",18,MenuText);
            if(net.IsHost)Label(left+186,field.y,sw-202,43,net.Internet==null?net.Address:net.Internet.PublicIP??"Lookup available",19,GlassPanel.Seafoam,true,TextAnchor.MiddleRight);
            else{
                var input=new Rect(left+189,field.y+4,sw-204,35);
                if(!net.Active&&Event.current.type==EventType.MouseDown&&input.Contains(Event.current.mousePosition))selected=1;
                addressStyle??=new GUIStyle(GUI.skin.textField){font=body,fontSize=19,alignment=TextAnchor.MiddleLeft};
                GUI.SetNextControlName("Host IPv4");hostAddress=GUI.TextField(input,hostAddress,15,addressStyle);
                if(focusAddress){GUI.FocusControl("Host IPv4");focusAddress=false;}
            }
            Row(2,NetRow(2),net.IsHost?(net.Internet==null?"Copy LAN address":net.Internet.PublicIP!=null?"Copy internet IP":"Look up internet IP"):"Paste friend’s IP");
            Row(3,NetRow(3),net.Active?"Return to driving":"Join drive");
            if(!net.IsGuest)Row(4,NetRow(4),net.IsHost?"Copy LAN address":"Host on local network",net.IsHost?net.Address:"");
            hint=net.Internet?.RouterStatus??"Internet guests use the host’s public IPv4. LAN guests use the local IP.";
            Row(net.IsGuest?4:5,NetBackRow(left,top,sw,net.IsGuest),"Back to private games","",net.Active);
        }
        if(Time.unscaledTime<noticeUntil)hint=notice;
        Label(left,y+473,sw,30,hint,15,TextMuted);
        Box(x+25,y+518,pane.width-50,1,new Color(.69f,.82f,.90f,.24f));
        string controls=car.PadActive?BoroughPad.LB+" / "+BoroughPad.RB+"   Tabs       D-pad / stick   Navigate       "+BoroughPad.South+"   Select       "+BoroughPad.East+"   Back":"Tab   Switch section         ↑ ↓   Select         ← →   Adjust         Enter   Confirm         Esc   Resume";
        if(travelOpen)controls=car.PadActive?"D-pad up / down   Browse      Left / right   Page      A   Select      Menu   Resume":"↑ ↓   Browse      ← →   Page      Enter   Select      Esc   Resume";
        Label(x+28,y+529,pane.width-55,28,controls,14,TextMuted);
    }
}

