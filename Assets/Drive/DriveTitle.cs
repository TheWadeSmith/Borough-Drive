using UnityEngine;
using UnityEngine.InputSystem;

// The title and loading views share a still photographed in the playable district.
public sealed partial class DriveTitle : MonoBehaviour
{
    DistrictSession session;
    AudioSource menuVoice;
    Texture2D photograph, shade;
    Font condensed, regular;
    GUIStyle type;
    int selected, worldMask;byte mapId;
    readonly GlassPanel glass=new GlassPanel();
    Texture cachedPhoto;Rect cachedPane;float cachedAspect;
    void LateUpdate(){
        if(!session||session.Ready||!photograph)return;
        float scale=Mathf.Max(.15f,Mathf.Min(Screen.width/1280f,Screen.height/720f));
        float w=Screen.width/scale,h=Screen.height/scale,x=Mathf.Max(46,w*.074f);
        Rect rect=versionLogOpen?VersionLogPane(w,h):creating?new Rect(x-22,(h-584)*.5f-10,668,600):TitlePane(x,(h-550)*.5f);
        Rect norm=GlassPanel.Fraction(rect,w,h);
        if(photograph&&(cachedPhoto!=photograph||cachedPane!=norm||cachedAspect!=w/h)){
            glass.Capture(photograph,norm,w/h,rect.size,23,true,PhotoFocus);cachedPane=norm;cachedPhoto=photograph;cachedAspect=w/h;
        }
    }
    void Card(Rect rect)=>GlassPanel.Draw(rect,photograph?glass.Backdrop:null,23);
    float PhotoFocus=>mapId<2?.80f:.50f;
    Rect TitlePane(float x,float y)=>new Rect(x-26,y-7,444,session.Loading?287:526);
    CameraClearFlags clearFlags;
    static readonly Color Cream = GlassPanel.Paper;
    static readonly Color Amber = new(.96f,.68f,.31f);
    static readonly string[] Items = { "Singleplayer", "Multiplayer", "Map", "Create area", "Driver career", "Quit" };
    // Driver career starts Free play (the existing career, any area) or Campaign (its own save, Downtown Frederick).
    const string CareerModePreference="Borough.Career.Mode";
    bool careerCampaign;
    string CareerRow=>"Career  ·  "+(careerCampaign?"Campaign":"Free play");
    string CareerHint=>careerCampaign?"Campaign: a new career on Downtown Frederick with its own save. Economy on, cheats off.":
        "Free play: your existing career on any area, with its own save. Economy on, cheats off.";
    void ToggleCareerMode(){
        careerCampaign=!careerCampaign;PlayerPrefs.SetString(CareerModePreference,careerCampaign?"campaign":"freeplay");PlayerPrefs.Save();
        session.Feel.Play(CityFeel.Cue.Navigate);menuVoice.PlayOneShot(CityAssetSet.Current.navigate,.25f);
    }

    public void Initialize(DistrictSession owner)
    {
        menuVoice=CityAssetSet.InterfaceVoice(gameObject);
        session=owner;mapId=owner.MapId;careerCampaign=PlayerPrefs.GetString(CareerModePreference,"")=="campaign";
        SetPhotograph();
        condensed=Resources.Load<Font>("Display");
        regular=Resources.Load<Font>("Interface");
        shade=new Texture2D(128,1,TextureFormat.RGBA32,false) { wrapMode=TextureWrapMode.Clamp };
        for(int i=0;i<128;i++){
            float a=Mathf.Lerp(.96f,.03f,Mathf.SmoothStep(0,1,Mathf.InverseLerp(.10f,.72f,i/127f)));
            shade.SetPixel(i,0,new Color(.015f,.052f,.124f,a));
        }
        shade.Apply(false,true);
        worldMask=owner.lens.cullingMask;
        clearFlags=owner.lens.clearFlags;
        owner.lens.cullingMask=0;
        owner.lens.clearFlags=CameraClearFlags.SolidColor;
        owner.GraphicsOptions.enabled=false;
    }
    void SetPhotograph(){
        var location=LocationCatalog.All[mapId];
        if(mapId<2)photograph=Resources.Load<Texture2D>(mapId==1?"Frederick/MarketStreetTitle":"WaterStreetTitle");
        else try{photograph=location.area!=null?location.area.Preview():location.Load<Texture2D>(location.pack&&location.pack.Contains("districttitle")?"DistrictTitle":"DistrictMap");}
        catch(System.Exception ex){photograph=null;Debug.LogWarning("District preview unavailable · "+ex.Message);}
    }
    public void ShowDestination(byte id){mapId=id;SetPhotograph();}
    void CycleMap(int direction){
        menuVoice.PlayOneShot(CityAssetSet.Current.navigate,.25f);
        int count=LocationCatalog.All.Count;
        LocationCatalog.All[mapId].area?.ReleasePreview();
        mapId=(byte)((mapId+direction+count)%count);
        SetPhotograph();
    }

    void Update()
    {
        if(overlayHud){
            if(!session.Ready||!session.Car.Paused){BackFromBuilder();return;}
            if(!PadTextEntry.Open&&!BoroughPad.Blocked){NavigateForm();if(creating)UpdateBuilder();}
            return;
        }
        if(session.Ready){
            session.lens.cullingMask=worldMask;
            session.lens.clearFlags=clearFlags;
            session.GraphicsOptions.enabled=true;
            Destroy(this);
            return;
        }
        if(session.Loading||PadTextEntry.Open||BoroughPad.Blocked)return;
        if(versionLogOpen){NavigateVersionLog();return;}
        if(creating){NavigateForm();if(creating)UpdateBuilder();return;}
        int previous=selected;
        var k=Keyboard.current;var pad=Gamepad.current;
        if(k?.downArrowKey.wasPressedThisFrame==true||k?.sKey.wasPressedThisFrame==true||BoroughPad.Step.y<0)selected=(selected+1)%(Items.Length+1);
        if(k?.upArrowKey.wasPressedThisFrame==true||k?.wKey.wasPressedThisFrame==true||BoroughPad.Step.y>0)selected=(selected+Items.Length)%(Items.Length+1);
        if(previous!=selected){session.Feel.Play(CityFeel.Cue.Navigate);menuVoice.PlayOneShot(CityAssetSet.Current.navigate,.25f);}
        if(selected==2){
            if(k?.leftArrowKey.wasPressedThisFrame==true||BoroughPad.Step.x<0)CycleMap(-1);
            if(k?.rightArrowKey.wasPressedThisFrame==true||BoroughPad.Step.x>0)CycleMap(1);
        }
        if(selected==4&&(k?.leftArrowKey.wasPressedThisFrame==true||k?.rightArrowKey.wasPressedThisFrame==true||BoroughPad.Step.x!=0))ToggleCareerMode();
        if(k?.enterKey.wasPressedThisFrame==true||pad?.buttonSouth.wasPressedThisFrame==true||pad?.startButton.wasPressedThisFrame==true)Activate();
    }
    void Activate(){
        session.Feel.Play(CityFeel.Cue.Confirm);
        if(selected!=2)menuVoice.PlayOneShot(CityAssetSet.Current.confirm,.35f);
        if(selected<2)session.Begin(selected==1,mapId);
        else if(selected==2)CycleMap(1);
        else if(selected==3)OpenBuilder();
        else if(selected==4){session.OpenCareer=true;session.OpenCampaign=careerCampaign;byte chosen=mapId==0?(byte)1:mapId;string last=PlayerPrefs.GetString("Borough.Career.District","");
            if(mapId==0)for(int i=0;i<LocationCatalog.All.Count;i++)if(LocationCatalog.All[i].id==last){chosen=(byte)i;break;}
            if(careerCampaign)chosen=1;
            session.Begin(false,chosen);}
        else if(selected==Items.Length)OpenVersionLog();
        else Application.Quit();
    }

    void Label(Rect r,string value,int size,Color color,bool headline=false){
        type.font=headline?condensed:regular;
        type.fontSize=size;type.normal.textColor=color;
        MenuTextFit.Draw(r,value,type);
    }
    static void Fill(Rect r,Color color){
        GlassPanel.Round(r,color,Mathf.Min(11,r.height*.5f));
    }
    void OnGUI()
    {
        if(overlayHud){DrawAreaOverlay();return;}
        if(session==null||session.Ready)return;
        type??=new GUIStyle(GUI.skin.label){alignment=TextAnchor.MiddleLeft,wordWrap=false,padding=new RectOffset(),margin=new RectOffset()};
        var screen=new Rect(0,0,Screen.width,Screen.height);
        GUI.color=Color.white;
        if(photograph){
            float ratio=(screen.width/screen.height)/(photograph.width/(float)photograph.height);
            float sw=Mathf.Min(1,ratio),sh=Mathf.Min(1,1/ratio);
            GUI.DrawTextureWithTexCoords(screen,photograph,new Rect((1-sw)*PhotoFocus,(1-sh)*.5f,sw,sh));
        }
        GUI.DrawTexture(screen,shade);
        float scale=Mathf.Max(.15f,Mathf.Min(Screen.width/1280f,Screen.height/720f));
        float w=Screen.width/scale,h=Screen.height/scale;
        var old=GUI.matrix;GUI.matrix=Matrix4x4.Scale(new Vector3(scale,scale,1));
        float x=Mathf.Max(46,w*.074f),y=(h-550)*.50f;
        if(versionLogOpen){DrawVersionLog(w,h);GUI.matrix=old;return;}
        DrawVersionBadge(w,h);
        if(creating){BeginForm();DrawBuilder(x,w,h);EndForm();if(BoroughPad.Active)Label(new Rect(x,h-38,640,26),"D-pad / stick   Move     "+BoroughPad.South+"   Select     "+BoroughPad.East+"   Back",16,Cream);GUI.matrix=old;return;}
        Card(TitlePane(x,y));
        Fill(new Rect(x,y+6,53,4),GlassPanel.Gold);
        Label(new Rect(x,y+15,391,23),LocationCatalog.All[mapId].region,17,GlassPanel.Seafoam);
        Label(new Rect(x-2,y+40,405,78),"BOROUGH DRIVE",65,Cream,true);
        if(session.Loading){
            bool shared=session.SharedTravel&&session.Link&&session.Link.Connected;
            string status=session.Crowd!=null&&session.Crowd.Spawned>0&&session.Crowd.Spawned<session.Crowd.LoadingTarget
                ? "Preparing pedestrians    "+session.Crowd.Spawned+" / "+session.Crowd.LoadingTarget : session.LoadStage;
            float progress=session.LoadProgress;
            if(shared){
                progress=Mathf.Min(progress,session.Link.RemoteProgress);
                float countdown=session.Link.Countdown;
                status=countdown<0?"Preparing both drivers…":"Starting together in "+Mathf.Max(1,Mathf.CeilToInt(countdown));
            }
            if(shared&&session.Link.SharingMap){status=session.Link.Status;progress=session.Link.ShareProgress;}
            string name=session.DistrictName;var nameRect=new Rect(x,y+124,390,43);
            Label(nameRect,name,29,GlassPanel.Gold,true);
            Label(new Rect(x,y+177,390,40),status,21,Cream);
            Fill(new Rect(x,y+230,375,4),new Color(.74f,.74f,.75f,.4f));
            if(progress>0)Fill(new Rect(x,y+230,375*progress,4),GlassPanel.Seafoam);
        }else{
            for(int i=0;i<Items.Length;i++){
                var row=new Rect(x,y+132+i*63,392,53);
                bool active=i==selected;
                bool hover=row.Contains(Event.current.mousePosition);
                if(active){var surface=row;surface.xMin-=session.Feel.UiPulse*30;Fill(surface,new Color(.22f,.49f,.62f,.58f));Fill(new Rect(row.x+6,row.y+13,3,27),GlassPanel.Gold);}
                else Fill(row,hover?new Color(.47f,.70f,.81f,.21f):new Color(.55f,.74f,.85f,.105f));
                bool chooser=i==2||i==4;
                Label(new Rect(row.x+17,row.y,chooser?row.width-97:row.width-55,row.height),i==2?("Map  ·  "+(mapId==0?"Manhattan":mapId==1?"Frederick":LocationCatalog.All[mapId].name)):i==4?CareerRow:Items[i],25,active?GlassPanel.Paper:Cream,true);
                Color arrow=active?GlassPanel.Gold:GlassPanel.Seafoam;
                if(chooser)Label(new Rect(row.xMax-72,row.y,24,row.height),"‹",32,arrow,true);
                if(active||chooser)Label(new Rect(row.xMax-32,row.y,24,row.height),"›",32,arrow,true);
                var e=Event.current;
                if(e.type==EventType.MouseDown&&e.button==0&&row.Contains(e.mousePosition)){selected=i;bool back=chooser&&e.mousePosition.x>=row.xMax-86&&e.mousePosition.x<row.xMax-43;
                    bool next=i==4&&e.mousePosition.x>=row.xMax-43;e.Use();if(back&&i==2)CycleMap(-1);else if(back||next)ToggleCareerMode();else Activate();break;}
            }
        }
        Label(new Rect(x,h-49,480,27),"Map data © OpenStreetMap contributors",13,GlassPanel.Paper);
        if(session.AreaError!=null||LocationCatalog.DiscoveryNotice!=null)Label(new Rect(x,h-80,w-2*x,26),session.AreaError??LocationCatalog.DiscoveryNotice,14,Amber);
        else if(!session.Loading&&selected==4)Label(new Rect(x,h-80,w-2*x,26),CareerHint,15,GlassPanel.Seafoam);
        GUI.matrix=old;
    }
    void OnDestroy(){if(menuVoice)Destroy(menuVoice);glass.Dispose();CloseBuilder();if(overlayHud)overlayHud.AreaOverlayClosed(this);if(shade)Destroy(shade);}
}
