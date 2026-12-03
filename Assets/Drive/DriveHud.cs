using UnityEngine;
using UnityEngine.InputSystem;

public partial class DriveHud : MonoBehaviour
{
    public DistrictSession session;
    Font display,body;
    Texture2D map,marker;
    GUIStyle style;
    readonly Color ink=new(.063f,.104f,.114f,.94f), soft=new(.71f,.77f,.73f), ivory=new(.975f,.957f,.87f), gold=new(.99f,.72f,.32f), line=new(.43f,.52f,.50f,.55f);
    float width,height,scale;
    AudioSource menuVoice;
    int selected;
    bool previouslyPaused;
    void Awake()
    {
        display=Resources.Load<Font>("Display");body=Resources.Load<Font>("Interface");
        menuVoice=CityAssetSet.InterfaceVoice(gameObject);
        marker=MakeMarkerAtlas();
    }
    public void LoadMap(){map=session.Location.Load<Texture2D>("DistrictMap");PrepareAtlas();previouslyPaused=false;PickTab(0);}
    const int MarkerPixels=32, Bearings=72, Columns=12;
    Texture2D MakeMarkerAtlas()
    {
        // Render the bearings in texture space. A UI rotation matrix also rotates
        // the scaled GUI origin on some Game View sizes, displacing the car.
        int rows=Bearings/Columns;
        var atlas=new Texture2D(Columns*MarkerPixels,rows*MarkerPixels,TextureFormat.RGBA32,false){
            filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
        var pixels=new Color32[atlas.width*atlas.height];
        Color32 outline=new Color32(26,41,44,255),amber=gold,center=new Color32(255,245,206,255);
        for(int k=0;k<Bearings;k++){
            float yaw=k*2*Mathf.PI/Bearings;
            Vector2 forward=new Vector2(Mathf.Sin(yaw),Mathf.Cos(yaw));
            Vector2 right=new Vector2(forward.y,-forward.x);
            int ox=(k%Columns)*MarkerPixels,oy=(k/Columns)*MarkerPixels;
            for(int y=0;y<MarkerPixels;y++) for(int x=0;x<MarkerPixels;x++){
                Vector2 offset=new Vector2(x+.5f-MarkerPixels/2f,y+.5f-MarkerPixels/2f);
                float r=offset.magnitude,along=Vector2.Dot(offset,forward),side=Mathf.Abs(Vector2.Dot(offset,right));
                Color32 color=default;
                if(along>=4.2f&&along<14.5f&&side<(14.5f-along)*.53f) color=outline;
                if(along>=5.6f&&along<12.1f&&side<(12.1f-along)*.46f) color=amber;
                if(r<6.5f)color=outline;
                if(r<4.65f)color=amber;
                if(r<1.75f)color=center;
                pixels[(oy+y)*atlas.width+ox+x]=color;
            }
        }
        atlas.SetPixels32(pixels);atlas.Apply(false,true);return atlas;
    }
    void DrawMapMarker(Rect frame,Rect uv,Vector2 position,float yaw)
    {
        float mapX=(position.x-uv.x)/uv.width;
        float mapY=(position.y-uv.y)/uv.height;
        var center=new Vector2(frame.x+mapX*frame.width,frame.yMax-mapY*frame.height);
        int bearing=Mathf.RoundToInt(Mathf.Repeat(yaw,360)*Bearings/360f)%Bearings;
        int rows=Bearings/Columns;
        var tile=new Rect((bearing%Columns)/(float)Columns,(bearing/Columns)/(float)rows,1f/Columns,1f/rows);
        const float diameter=23;
        GUI.DrawTextureWithTexCoords(new Rect(center.x-diameter/2,center.y-diameter/2,diameter,diameter),marker,tile,true);
    }

    int tab;
    bool tuningOpen,spawnMenu;
    string hostAddress="",notice="";
    bool focusAddress;
    int confirmAreaExit=-1;
    float noticeUntil;
    enum Page { Drive,Vehicle,World,Multiplayer,Graphics,Controls,Sound }
    static readonly string[] Tabs={"Drive","Vehicle","World","Multiplayer","Graphics","Controls","Sound"};
    static readonly int[] GraphicsOrder={0,11,1,2,5,4,3,10,6,7,8,9};
    Page Current=>(Page)tab;
    const int VehicleSpawnRow=8;
    int RowCount=>travelOpen?TravelVisible+2:Current switch {Page.Drive=>8,Page.Vehicle=>spawnMenu?DriveCar.Models.Length+CityFleet.AircraftNames.Length+1:tuningOpen?7:VehicleSpawnRow+1,Page.World=>10,Page.Controls=>2,Page.Graphics=>GraphicsOrder.Length,Page.Sound=>DriveSound.Labels.Length,Page.Multiplayer=>MultiplayerRows,_=>0};
    public void OpenMultiplayer(){advancedConnection=false;enterInvite=false;PickTab((int)Page.Multiplayer);session.Car.Pause(true);}
    void Update(){
        if(session?.Car==null||PadTextEntry.Open||BoroughPad.Blocked||DriverCareer.MenuVisible||areaOverlay&&areaOverlay.AreaOverlayOpen)return;
        var car=session.Car;
        if(car.MapOpen){TickAtlas(car);previouslyPaused=false;return;}
        if(atlasAmount<=0)atlasWasOpen=false;
        if(!car.Paused){if(travelOpen)CloseTravel();previouslyPaused=false;confirmAreaExit=-1;return;}
        if(!previouslyPaused){selected=0;previouslyPaused=true;return;}
        var k=Keyboard.current;var g=Gamepad.current;
        if(k?.tabKey.wasPressedThisFrame==true||g?.rightShoulder.wasPressedThisFrame==true){PickTab((tab+1)%Tabs.Length);return;}
        if(g?.leftShoulder.wasPressedThisFrame==true){PickTab((tab+Tabs.Length-1)%Tabs.Length);return;}
        if(BoroughPad.Back){
            if(confirmAreaExit>=0){confirmAreaExit=-1;BoroughPad.Consume();return;}
            if(BackFromRoom()){BoroughPad.Consume();return;}
            if(travelOpen)CloseTravel();
            else if(spawnMenu){spawnMenu=false;selected=VehicleSpawnRow;}
            else if(tuningOpen){tuningOpen=false;selected=2;}
            else car.Pause(false);
            BoroughPad.Consume();return;
        }
        if(RowCount==0)return;
        if(travelOpen&&k?.homeKey.wasPressedThisFrame==true){travelFirst=0;selected=0;return;}
        bool editing=Current==Page.Multiplayer&&(DirectControls?selected==1:enterInvite&&selected==0);
        bool up=k?.upArrowKey.wasPressedThisFrame==true||(!editing&&k?.wKey.wasPressedThisFrame==true)||BoroughPad.Step.y>0;
        bool down=k?.downArrowKey.wasPressedThisFrame==true||(!editing&&k?.sKey.wasPressedThisFrame==true)||BoroughPad.Step.y<0;
        bool left=k?.leftArrowKey.wasPressedThisFrame==true||BoroughPad.Step.x<0;
        bool right=k?.rightArrowKey.wasPressedThisFrame==true||BoroughPad.Step.x>0;
        bool spawnGrid=Current==Page.Vehicle&&spawnMenu;
        if(up||down||spawnGrid&&(left||right)){
            int delta=up?(spawnGrid?-2:-1):down?(spawnGrid?2:1):left?-1:1;
            selected=(selected+delta+RowCount)%RowCount;confirmAreaExit=-1;
            session.Feel.Play(CityFeel.Cue.Navigate);menuVoice.PlayOneShot(CityAssetSet.Current.navigate,.25f);
        }
        if(travelOpen&&(left||right)){PageTravel(left?-1:1);return;}
        bool adjustable=Current==Page.Controls||Current==Page.Sound||Current==Page.Drive&&selected==5||Current==Page.Graphics||Current==Page.World&&(selected<2||selected==5)||
            Current==Page.Vehicle&&!spawnMenu&&selected<(tuningOpen?CarTuning.Names.Length:2);
        if((left||right)&&adjustable){Activate(selected,left?-1:1);return;}
        if(k?.enterKey.wasPressedThisFrame==true||BoroughPad.Confirm){Activate(selected);BoroughPad.Consume();}
    }
    void PickTab(int next){confirmAreaExit=-1;if(session?.Link&&session.Link.InLobby)next=(int)Page.Multiplayer;if(tab!=next&&session!=null)session.Feel.Play(CityFeel.Cue.Navigate);if(travelOpen)CloseTravel();tab=next;selected=0;focusAddress=false;tuningOpen=false;spawnMenu=false;}
    void Say(string msg){notice=msg;noticeUntil=Time.unscaledTime+3;}
    bool CheatsLocked=>GetComponent<DriverCareer>()?.CheatsLocked==true;
    // Session mode cycles Sandbox → Free play → Campaign. The campaign is only offered on Downtown Frederick.
    void CycleMode(DriverCareer career,int step){
        int next=((int)career.Mode+step+3)%3;
        if((CareerMode)next==CareerMode.Campaign&&!DriverCareer.CampaignArea(session.MapId)){
            next=(next+step+3)%3;Say("Campaign plays on Downtown Frederick. Start it from the title, or travel there first.");
        }
        career.SetMode((CareerMode)next);
    }
    void Activate(int i,int step=1)
    {
        session.Feel.Play(CityFeel.Cue.Confirm);
        menuVoice.PlayOneShot(CityAssetSet.Current.confirm,.32f);
        var car=session.Car;var extras=session.Extras;var link=session.Link;
        if(travelOpen){ActivateTravel(i);return;}
        if(Current==Page.Drive){
            if(i!=confirmAreaExit)confirmAreaExit=-1;
            switch(i){
                case 0:car.Pause(false);break;
                case 1:if(!car.Away)car.SwitchCamera();break;
                case 2:if(!car.Away){car.RoadsideRepair();car.Pause(false);}break;
                case 3:car.Pause(false);session.Foot.Unstuck();break;
                case 4:session.Foot.CycleSprint();break;
                case 5:session.Feel.Cycle(step);break;
                case 6:
                    if(ConfirmAreaExit(i)){car.Pause(false);link.Leave();UnityEngine.SceneManagement.SceneManager.LoadScene(gameObject.scene.name);}
                    break;
                case 7:
                    if(ConfirmAreaExit(i)){link.Leave();Application.Quit();}
                    break;
            }
            return;
        }
        if(Current==Page.Vehicle){
            // Campaign and Free play keep paint and headlights; vehicle changes, tuning, assists and spawning are Sandbox-only.
            if(CheatsLocked&&(spawnMenu||tuningOpen||i!=1&&i!=3)){
                if(spawnMenu||tuningOpen){selected=spawnMenu?VehicleSpawnRow:2;spawnMenu=tuningOpen=false;}
                Say(GetComponent<DriverCareer>().CheatLockNote);return;
            }
            if(spawnMenu){
                if(i==DriveCar.Models.Length+CityFleet.AircraftNames.Length){spawnMenu=false;selected=VehicleSpawnRow;}
                else if(i>=DriveCar.Models.Length){var previous=session.Foot.Aircraft;string result=session.Foot.SpawnAircraft(i-DriveCar.Models.Length);Say(result);if(session.Foot.Aircraft!=previous){spawnMenu=false;car.Pause(false);}}
                else Say(session.Foot.SpawnPlayerCar(i));
                return;
            }
            if(tuningOpen){
                if(i<CarTuning.Names.Length)car.AdjustTuning((CarTuning.Setting)i,step);
                else if(i==CarTuning.Names.Length){car.ResetTuning();Say("Restored this model's stock tuning.");}
                else{tuningOpen=false;selected=2;}
                return;
            }
            switch(i){
                case 0:if(car.Speed<1&&!car.Away)car.SetModel((car.ModelType+step+DriveCar.Models.Length)%DriveCar.Models.Length);else Say("Park before changing vehicles");break;
                case 1:car.SetPaint((car.PaintIndex+step+CoupeBody.PaintNames.Length)%CoupeBody.PaintNames.Length);break;
                case 2:tuningOpen=true;selected=0;break;
                case 3:extras.SetHeadlights(!extras.Headlights);break;
                case 4:car.SuperSpeed=!car.SuperSpeed;break;
                case 5:car.SuperHandling=!car.SuperHandling;break;
                case 6:car.SetImmunity(!car.Immune);break;
                case 7:car.SuperImpact=!car.SuperImpact;break;
                case VehicleSpawnRow:spawnMenu=true;selected=car.ModelType;break;
            }
            return;
        }
        if(Current==Page.World){
            if(link.IsGuest&&(i<4||i==5)){Say("The host controls this setting.");return;}
            switch(i){
                case 0:session.Crowd.SetDensity(Mathf.Clamp(session.Crowd.Density+step,0,PopulationScale.PedestrianMax),true);break;
                case 1:session.Traffic.SetDensity(Mathf.Clamp(session.Traffic.Density+step,0,PopulationScale.TrafficMax),true);break;
                case 2:if(GetComponent<DriverCareer>()?.Active!=true)extras.SetNight(!extras.Night);break;
                case 3:extras.SetRamps(!extras.Ramps);break;
                case 4:OpenTravel();break;
                case 5:var career=GetComponent<DriverCareer>();if(career)CycleMode(career,step);break;
                case 6:PickTab((int)Page.Sound);break;
                case 7:OpenAreaOverlay(DriveTitle.AreaView.Create);break;
                case 8:OpenAreaOverlay(DriveTitle.AreaView.Saved);break;
                case 9:OpenAreaOverlay(DriveTitle.AreaView.BuildingPhotos);break;
            }
            return;
        }
        if(Current==Page.Controls){
            if(i==0)ChangeBindingPage(step);else previewPad=!(previewPad??BoroughPad.Active);
            return;
        }
        if(Current==Page.Sound){var bus=(DriveSound.Bus)i;DriveSound.Set(bus,DriveSound.Level(bus)+step,true);return;}
        if(Current==Page.Graphics){session.GraphicsOptions.Cycle(GraphicsOrder[i],step);return;}
        if(Current!=Page.Multiplayer)return;
        if(!DirectControls){PrivateAction(i);return;}
        if(i==(link.IsGuest?4:5)){if(!link.Active){advancedConnection=false;selected=0;}else Say("Disconnect to leave direct connection settings.");return;}
        if(i==0){if(link.Active)link.Leave();else link.Host(internet:true);return;}
        if(i==1){
            if(!link.Active&&BoroughPad.Active)PadTextEntry.Edit(gameObject,"Friend’s IPv4",hostAddress,15,value=>hostAddress=value.Trim());
            else focusAddress=!link.Active;
            return;
        }
        if(i==2){
            if(link.IsHost){
                var address=link.Internet==null?link.Address:link.Internet.PublicIP;
                if(address==null){link.Internet.Lookup();Say("Looking up your public IPv4…");}
                else {GUIUtility.systemCopyBuffer=address;Say("Host IP copied");}
            }
            else if(!link.Active){string clip=GUIUtility.systemCopyBuffer.Trim();if(clip.Length<=15&&System.Net.IPAddress.TryParse(clip,out var ip)&&ip.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork){hostAddress=clip;Say("Host IP pasted");}else Say("Clipboard needs an IPv4 address");}
            return;
        }
        if(i==4){
            if(link.IsHost){GUIUtility.systemCopyBuffer=link.Address;Say("LAN IP copied");}
            else if(!link.Active)link.Host();
            return;
        }
        if(link.Active)car.Pause(false);else link.Join(hostAddress);
    }


    void Box(float x,float y,float w,float h,Color color)
    {
        if(w>14&&h>14)GlassPanel.Round(new Rect(x,y,w,h),color,Mathf.Min(13,h*.32f));
        else{GUI.color=color;GUI.DrawTexture(new Rect(x,y,w,h),Texture2D.whiteTexture);GUI.color=Color.white;}
    }
    void Label(float x,float y,float w,float h,string text,int size,Color color,bool condensed=false,TextAnchor align=TextAnchor.MiddleLeft)
    {
        style.font=condensed?display:body;style.fontSize=size;style.alignment=align;style.normal.textColor=color;
        MenuTextFit.Draw(new Rect(x,y,w,h),BoroughPad.Glyph(text),style);
    }
    void OnGUI()
    {
        if(session?.Car==null||areaOverlay&&areaOverlay.AreaOverlayOpen)return;
        style??=new GUIStyle(GUI.skin.label){padding=new RectOffset(0,0,0,0),margin=new RectOffset(0,0,0,0),wordWrap=false,clipping=TextClipping.Clip};
        scale=Mathf.Max(.35f,Mathf.Min(Screen.width/1440f,Screen.height/810f));
        width=Screen.width/scale;height=Screen.height/scale;
        var matrix=GUI.matrix;GUI.matrix=Matrix4x4.Scale(new Vector3(scale,scale,1));
        var car=session.Car;
        if(car.MapOpen||atlasAmount>0){
            if(atlasAmount<1)DrawMapTransition(car);else DrawFullMap(car);
            GUI.matrix=matrix;GUI.color=Color.white;return;
        }
        if(DriverCareer.MenuVisible){GUI.matrix=matrix;return;}
        if(car.Paused){DrawPause();GUI.matrix=matrix;GUI.color=Color.white;return;}
        float hurt=session.Foot.HurtFlash;
        if(hurt>0){
            var red=new Color(.76f,.055f,.035f,hurt*.77f);
            float edge=4+10*hurt;
            Box(0,0,width,edge,red);Box(0,height-edge,width,edge,red);
            Box(0,0,edge,height,red);Box(width-edge,0,edge,height,red);
        }
        if(session.Foot.WheelOpen){GUI.matrix=matrix;GUI.color=Color.white;return;}
        int hud=session.GraphicsOptions.HudMode;
        var career=GetComponent<DriverCareer>();
        bool dispatch=career&&(career.Active||career.HasDirections);
        if(hud==0&&!dispatch)DrawHeader(car);
        var prompt=session.Course?session.Course.Prompt(car.PadActive):null;
        if(prompt!=null){
            string score=session.Course.ScoreLine;
            Box(width*.5f-220,92,440,score==null?32:54,ink);
            Label(width*.5f-216,92,432,32,prompt,17,gold,true,TextAnchor.MiddleCenter);
            if(score!=null)Label(width*.5f-216,121,432,18,score,14,ivory,false,TextAnchor.MiddleCenter);
        }
        if(hud<2){
            DrawMap(car,dispatch?career:null);
            if(FlightPanelVisible())DrawFlightPanel(car);
            else if(session.Foot.Out){if(!dispatch||!career.CompactHud||session.Foot.Drawn)DrawPerson(car);}
            else if(!dispatch||!career.CompactHud&&car.View!=1)DrawCluster(car);
        }
        else Label(18,height-28,300,20,"© OpenStreetMap contributors",12,ivory);
        if(!car.Away&&(car.Condition<=0 || Time.time-car.DamageTime<2.4f)){
            string msg=car.Condition<=0?(car.PadActive?"ENGINE DISABLED   ·   Y / TRIANGLE TO REPAIR":"ENGINE DISABLED   ·   R TO REPAIR"):$"IMPACT    -{Mathf.CeilToInt(car.LastDamage)}% CONDITION";
            float w=350;Box((width-w)/2,32,w,40,ink);Box((width-w)/2,32,4,40,gold);Label((width-w)/2,32,w,40,msg,17,gold,true,TextAnchor.MiddleCenter);
        }
        if(hud<2&&session.Extras.Ramps&&Time.time-session.Extras.JumpNotice<2.8f){Box(width*.5f-102,83,204,34,ink);Label(width*.5f-102,83,204,34,$"JUMP    {session.Extras.LastJump:0.0} m",21,gold,true,TextAnchor.MiddleCenter);}
        if(session.Link.SharingMap){
            Box(width*.5f-190,height-82,380,45,ink);
            Label(width*.5f-184,height-82,368,45,session.Link.Status,19,ivory,false,TextAnchor.MiddleCenter);
        }
        if(hud==0&&session.Link.Active){
            string status=session.Link.Together?"MULTIPLAYER    2 / 2":"MULTIPLAYER    1 / 2";
            if(dispatch){if(!career.CompactHud)Label(38,height-228,235,17,status,12,soft,true);}
            else{Box(26,91,265,26,ink);Label(39,91,244,26,status,14,soft,true);}
        }

        DrawAreaJobNotice();
        GUI.matrix=matrix;GUI.color=Color.white;
    }
    void DrawHeader(DriveCar car)
    {
        GlassPanel.Draw(new Rect(26,24,265,63),null,15);
        // A street-grid monogram, drawn at UI resolution.
        Box(44,42,6,29,gold);Box(53,37,6,34,gold);Box(62,47,6,24,gold);
        Box(42,61,29,3,ink);
        Label(81,28,203,32,"BOROUGH DRIVE",28,ivory,true);
        Label(82,59,202,18,session.Region.ToUpperInvariant(),11,soft);
        string key=car.PadActive?"MENU":"ESC";
        Box(width-140,24,114,35,ink);
        Box(width-131,31,38,21,new Color(.24f,.31f,.31f));
        Label(width-131,30,38,22,key,13,ivory,true,TextAnchor.MiddleCenter);
        Label(width-83,25,58,31,"Controls",15,ivory);
    }
    void DrawMap(DriveCar car,DriverCareer career)
    {
        float x=26,y=height-212,w=244;
        if(career){
            Rect pane=career.DrivingPane(height);
            GlassPanel.Draw(pane,session.GraphicsOptions.CareerBackdrop,8);
            if(career.CompactHud){
                Rect mini=MinimapFrame();DrawMapContents(car,mini,MinimapUV(car,mini));
                if(!career.HasDispatchDetail){
                    Label(8,height-144,192,21,career.IdleShift,13,ivory);
                    Label(8,height-41,192,19,"M   Map     F2   Expand",13,ivory);
                    Label(8,height-22,192,18,"© OpenStreetMap contributors",12,soft);
                    return;
                }
                career.DrawDispatchInfo(new Rect(mini.xMax+13,pane.y+11,pane.width-mini.xMax-22,124));
                Label(8,height-22,210,18,"© OpenStreetMap contributors",12,soft);
                Label(pane.width-226,height-22,215,18,"M   Map      F2   Expand",14,ivory,false,TextAnchor.MiddleRight);
                return;
            }
            if(career.HasDispatchDetail){
                Box(278,height-206,1,176,line);
                career.DrawDispatchInfo(new Rect(294,height-222,pane.width-308,218));
            }
        }else GlassPanel.Draw(new Rect(x,y,w,179),null,15);
        bool idle=career&&!career.HasDispatchDetail;
        string status=idle?career.IdleShift:"CURRENT STREET";
        if(career&&car.View==1&&!session.Foot.Out){
            string gear=car.Reverse?"R":DriveAudio.Gear(car.Speed).ToString();
            string wear=car.Wear.FlatMask!=0?"FLAT TIRE":car.Wear.SmokeLevel>0?"ENGINE SMOKING":
                car.Condition<99.5f?"Condition "+Mathf.CeilToInt(car.Condition)+"%":"";
            if(!string.IsNullOrEmpty(wear))status="Gear "+gear+"   ·   "+wear;
            else status+="   ·   G"+gear;
        }
        Label(x+12,y+2,w-14,17,status,idle?14:12,idle?ivory:soft);
        Label(x+12,y+13,w-20,28,session.Street,23,ivory,true);
        Rect frame=MinimapFrame();
        DrawMapContents(car,frame,MinimapUV(car,frame));
        Label(x,y+180,w,17,"© OpenStreetMap contributors",12,new Color(.96f,.95f,.88f));
        Label(x+w-120,y+180,120,17,car.PadActive?"View  ·  Full map":"M  ·  Full map",12,ivory,false,TextAnchor.MiddleRight);
    }
    Vector2 MapUV(Vector3 p)=>new Vector2(.5f+p.x/(2*session.Map.WorldX),.5f+p.z/(2*session.Map.WorldZ));
    void DrawMapContents(DriveCar car,Rect frame,Rect uv,bool expanded=false)
    {
        GUI.DrawTextureWithTexCoords(frame,map,uv);
        DrawPlaceIcons(frame,uv,expanded);
        Vector2 Project(Vector3 world){
            var p=MapUV(world);
            return new Vector2(frame.x+(p.x-uv.x)/uv.width*frame.width,frame.yMax-(p.y-uv.y)/uv.height*frame.height);
        }
        if(session.Extras.Ramps)foreach(var ramp in session.Map.ramps){
            var q=Project(new Vector3(ramp.x,0,ramp.z));if(!frame.Contains(q))continue;
            Box(q.x-4,q.y-4,8,8,ink);Box(q.x-2.5f,q.y-1,5,3,gold);Box(q.x-.5f,q.y-3,3,3,gold);
        }
        if(session.Course&&session.Course.Available&&uv.Contains(MapUV(session.Course.StartPoint))){
            var q=Project(session.Course.StartPoint);
            Box(q.x-6,q.y-6,12,12,ink);Box(q.x-3,q.y-3,6,6,gold);
            if(expanded){
                float labelX=Mathf.Clamp(q.x+9,frame.x+3,frame.xMax-101);
                float labelY=Mathf.Clamp(q.y-23,frame.y+2,frame.yMax-21);
                Box(labelX,labelY,98,19,ink);Label(labelX+5,labelY,92,19,"Pulse Circuit",13,gold,true);
            }
        }
        if(session.Link.Peer!=null&&(!expanded||uv.Contains(MapUV(session.Link.Peer.DriverPosition)))){
            var q=Project(session.Link.Peer.DriverPosition);
            q.x=Mathf.Clamp(q.x,frame.x+5,frame.xMax-5);q.y=Mathf.Clamp(q.y,frame.y+5,frame.yMax-5);
            Box(q.x-4,q.y-4,8,8,ink);Box(q.x-2.5f,q.y-2.5f,5,5,new Color(.39f,.94f,.94f));
        }
        DrawWaypoint(frame,uv);
        if(!expanded)DrawMapMarker(frame,uv,MapUV(session.PlayerPosition),session.PlayerHeading);
        Box(frame.xMax-22,frame.y+4,18,18,ink);Label(frame.xMax-22,frame.y+3,18,19,"N",12,ivory,true,TextAnchor.MiddleCenter);
        if(expanded||frame.width<130)return;
        float metres=ScaleDistance(frame,uv,46,out float bar);
        Box(frame.x+4,frame.yMax-20,bar+38,17,ink);
        Box(frame.x+8,frame.yMax-9,bar,2,ivory);
        Box(frame.x+8,frame.yMax-12,2,5,ivory);Box(frame.x+6+bar,frame.yMax-12,2,5,ivory);
        Label(frame.x+12+bar,frame.yMax-20,30,17,metres.ToString("0")+" m",10,ivory);
    }
    void DrawPerson(DriveCar car){
        var foot=session.Foot;bool riding=foot.Mode==DriverMode.Passenger;
        bool walking=foot.Mode==DriverMode.Walking&&foot.Health>0;
        float x=width-285,y=height-(walking?206:164);GlassPanel.Draw(new Rect(x,y,259,walking?174:132),null,15);
        if(walking&&foot.Drawn){
            float cx=width*.5f,cy=height*.5f,gap=(foot.Focusing?4:7)+foot.Kick*6;
            var color=foot.HitFeedback?gold:ivory;
            Box(cx-gap-5,cy-1,5,2,color);Box(cx+gap,cy-1,5,2,color);
            Box(cx-1,cy-gap-5,2,5,color);Box(cx-1,cy+gap,2,5,color);
            Label(x+15,y+126,232,20,foot.Recharging?"RELOADING":StreetArsenal.Names[(int)foot.Equipped].ToUpperInvariant()+"     "+foot.Charge+" / "+foot.Capacity,14,gold,true);
            if(foot.Recharging)Box(x+15,y+151,228*foot.RechargeProgress,3,gold);
            else Label(x+15,y+148,232,18,car.PadActive?"LT Aim   Y Reload   D-pad ↓ Stow":"RMB Aim   R Reload   H Holster",13,soft);
        }else if(walking){
            Label(x+15,y+126,232,20,foot.Equipped==FootDriver.Weapon.Katana?"KATANA":"UNARMED",14,gold,true);
            Label(x+15,y+148,232,18,foot.Equipped==FootDriver.Weapon.Katana?(car.PadActive?"LT   Parry":"Right mouse   Parry"):(car.PadActive?"Hold LB   Weapon wheel":"Hold Tab   Weapon wheel"),13,soft);
        }
        Label(x+15,y+9,225,23,riding?"FRONT PASSENGER":foot.Health==0?"DOWNED":"ON FOOT",16,gold,true);
        string status=riding?Mathf.RoundToInt(foot.TravelSpeed*2.23694f)+" mph   ·   "+foot.RideName:
            foot.Health==0?"Revive in place":foot.Health+"% health"+(foot.Shield>0?"   ·   Protected":"");
        Label(x+15,y+33,229,30,status,22,ivory,true);
        Box(x+15,y+69,228,1,line);
        string a=riding?(car.PadActive?"D-pad up   Exit / request stop":"G   Exit / request stop"):foot.Health==0?(car.PadActive?"Y   Revive":"R   Revive"):(car.PadActive?"X   Drive     D-pad up   Ride":"F   Drive or take car     G   Ride");
        Label(x+15,y+76,232,24,a,15,ivory);
        string moveHint=car.PadActive?"L3   Sprint":"Shift   Sprint";
        if(foot.Equipped==FootDriver.Weapon.Katana)moveHint+=car.PadActive?"     RT   Slash":"     Left mouse   Slash";
        if(foot.Equipped==FootDriver.Weapon.Unarmed&&session.Link.Together)moveHint+=car.PadActive?"     RT   Punch":"     Left mouse   Punch";
        if(foot.Drawn)moveHint+=car.PadActive?"     RT   Fire":"     Left mouse   Fire";
        Label(x+15,y+101,232,22,riding?(car.PadActive?"B   View     Right stick   Look":"C   View     Hold RMB   Look"):moveHint,14,soft);
    }
    void DrawCluster(DriveCar car)
    {
        float x=width-253,y=height-173;
        GlassPanel.Draw(new Rect(x,y,227,140),null,15);
        int mph=Mathf.RoundToInt(car.Speed*2.23694f);
        Label(x+12,y+6,115,74,mph.ToString("00"),64,ivory,true);
        Label(x+126,y+25,38,31,"MPH",18,soft,true);
        Box(x+174,y+18,1,47,line);
        Label(x+179,y+15,38,16,"GEAR",10,soft,false,TextAnchor.MiddleCenter);
        Label(x+177,y+29,42,37,car.Reverse?"R":DriveAudio.Gear(car.Speed).ToString(),30,gold,true,TextAnchor.MiddleCenter);
        Box(x+13,y+82,201,1,line);
        string status=car.Wear.FlatMask!=0?"FLAT TIRE":car.Wear.SmokeLevel>0?"ENGINE SMOKING":"VEHICLE CONDITION";
        Label(x+13,y+89,141,20,status,12,car.Wear.FlatMask!=0||car.Wear.SmokeLevel>0?gold:soft);
        Label(x+151,y+86,63,25,Mathf.CeilToInt(car.Condition)+"%",18,ivory,true,TextAnchor.MiddleRight);
        float progress=car.Condition/100;Color color=progress>.55f?new Color(.55f,.76f,.65f):progress>.23f?gold:new Color(.95f,.39f,.28f);
        for(int i=0;i<20;i++){
            Box(x+13+i*10.05f,y+117,8.4f,7,new Color(.25f,.33f,.33f));
            float fill=Mathf.Clamp01(progress*20-i);if(fill>0)Box(x+13+i*10.05f,y+117,8.4f*fill,7,color);
        }
        if(session.GraphicsOptions.HudMode==0&&car.Speed<.75f && Time.time<18 && !car.Paused)
        {
            string tip=car.PadActive?"RT  Accelerate     LT  Brake     X  Exit":"W  Accelerate     S  Brake     F  Exit";
            Box(width*.5f-187,24,374,35,ink);Label(width*.5f-184,24,368,35,tip,15,ivory,false,TextAnchor.MiddleCenter);
        }
    }
    bool Hit(Rect r){
        if(Event.current.type!=EventType.MouseDown||Event.current.button!=0||!r.Contains(Event.current.mousePosition))return false;
        Event.current.Use();return true;
    }
    void OnDestroy(){DisposeWheel();if(menuVoice)Destroy(menuVoice);if(marker)Destroy(marker);}
}
