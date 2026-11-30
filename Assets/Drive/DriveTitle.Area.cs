using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.InputSystem;
using Debug=UnityEngine.Debug;

public sealed partial class DriveTitle
{
    [Serializable] sealed class Request {
        public string id,name,region,municipality,countryCode;
        public double latitude,longitude;
        public int width,depth,perZone;
        public bool quickBuild,localPhotosOnly,wholeTown;
        public Vector2[] boundary;
    }
    string areaName="",regionName="",latitude="",longitude="";
    readonly AreaPlaceSearch places=new();
    string queryText="";
    AreaPlaceSearch.Place chosen;
    bool showMatches,manualCenter,wholeTown;
    int highlight;
    string municipality;
    Request outlineFrame;
    bool quickBuild, localPhotosOnly, library, confirmDelete;
    static string SurveyPhotoFolder=>Environment.GetEnvironmentVariable("BOROUGH_SURVEY_PHOTOS")??Path.Combine(Application.persistentDataPath,"Survey Photos");
    int savedIndex;
    DriveLocation editing;
    string width="640",depth="640",population="60",feedback="",jobDir,finishedPath;
    static readonly int[] sizes={360,640,1000,1500};
    const int WholeCityCoreSize=2400;
    const int MaxAreaSide=5000;
    static readonly int[] presetWidths={73,135,98,100,175};
    static readonly string[] sizeLabels={"Block","Neighborhood","District","Large","Whole town / city"};
    int SizePreset=>wholeTown?sizes.Length:Array.FindIndex(sizes,v=>width==v.ToString()&&depth==width);
    void SetSize(int index){
        wholeTown=index==sizes.Length;
        width=depth=(wholeTown?WholeCityCoreSize:sizes[index]).ToString();feedback="";
    }
    readonly object workerLock=new object();
    AreaBuildProgress buildProgress;
    Vector2 buildLogScroll;
    bool followLog,verifying;
    Process worker;
    bool creating;
    GeneratedArea prepared;
    GUIStyle fieldStyle,buttonStyle,bodyStyle;

    // A recorded request can seed the same editable form in a player smoke run.
    internal void FillAreaForm(string json){
        var request=JsonUtility.FromJson<Request>(json);
        RememberOutline(request);
        places.Dispose();chosen=null;manualCenter=true;showMatches=false;
        municipality=request.municipality;wholeTown=request.wholeTown;quickBuild=request.quickBuild;localPhotosOnly=request.localPhotosOnly;areaName=request.name;regionName=request.region;
        latitude=request.latitude.ToString("R",CultureInfo.InvariantCulture);
        longitude=request.longitude.ToString("R",CultureInfo.InvariantCulture);
        width=request.width.ToString();depth=request.depth.ToString();population=request.perZone.ToString();
    }
    void OpenBuilder(){
        buildProgress=null;verifying=false;
        DiscardPrepared();library=false;editing=null;confirmDelete=false;creating=true;feedback="";finishedPath=null;
        if(chosen==null&&!manualCenter){places.Search(queryText);showMatches=true;highlight=0;}
    }
    void ChoosePlace(int index){
        if(index<0||index>=places.results.Count)return;
        chosen=places.results[index];municipality=chosen.municipality;places.Dispose();queryText=chosen.name;
        areaName=LimitName(chosen.name,60);
        regionName=LimitName(chosen.region,80);
        latitude=chosen.lat.ToString("R",CultureInfo.InvariantCulture);
        longitude=chosen.lon.ToString("R",CultureInfo.InvariantCulture);
        wholeTown=false;width=chosen.width.ToString();depth=chosen.depth.ToString();
        manualCenter=false;showMatches=false;feedback="";
    }
    internal void SearchForPlace(string text){
        queryText=text;chosen=null;municipality=null;manualCenter=false;showMatches=true;highlight=0;places.Search(text);feedback="";
    }
    internal bool HasSearchResults=>showMatches&&places.results.Count>0;
    static string LimitName(string name,int max){
        if(name.Length<=max)return name;
        int end=0;
        foreach(int boundary in StringInfo.ParseCombiningCharacters(name)){
            if(boundary>max)break;
            end=boundary;
        }
        return name.Substring(0,end);
    }
    void DiscardPrepared(){
        if(prepared!=null&&(!session||!session.Ready||session.Location.area!=prepared))prepared.Release();
        prepared=null;
    }
    void SetStatus(object sender,DataReceivedEventArgs e){
        if(string.IsNullOrWhiteSpace(e.Data))return;
        lock(workerLock){if(ReferenceEquals(worker,sender))buildProgress?.Receive(e.Data.Trim());}
    }
    static string ToolFolder(){
#if UNITY_EDITOR
        return Path.GetFullPath(Path.Combine(Application.dataPath,"..","Library","AreaBuilder"));
#else
        return Path.GetFullPath(Path.Combine(Application.dataPath,"..","AreaBuilder"));
#endif
    }
    static void KeepRegisteredFacades(DriveLocation old,Request config,string job){
        if(old?.area==null||!old.area.TryGeoOrigin(out var lat,out var lon)||
            Math.Abs(config.latitude-lat)>1e-9||Math.Abs(config.longitude-lon)>1e-9)return;
        using var zip=System.IO.Compression.ZipFile.OpenRead(old.area.path);
        if(zip.GetEntry("Sources/facade-photos.json")==null)return;
        var photos=GeneratedArea.Read(zip,"Sources/facade-photos.json",24*1024*1024);
        var map=JsonUtility.FromJson<DistrictData>(System.Text.Encoding.UTF8.GetString(GeneratedArea.Read(zip,"Streets.json",GeneratedArea.StreetDataLimit)));
        var dir=Directory.CreateDirectory(Path.Combine(job,"Source"));
        File.WriteAllBytes(Path.Combine(dir.FullName,"previous-facades.json"),photos);
        File.WriteAllText(Path.Combine(dir.FullName,"previous-ground.json"),JsonUtility.ToJson(map.ground));
    }
    static bool SameOutlineFrame(Request previous,Request next)=>
        previous!=null&&previous.wholeTown==next.wholeTown&&
        Math.Abs(previous.latitude-next.latitude)<1e-9&&Math.Abs(previous.longitude-next.longitude)<1e-9&&
        (next.wholeTown||(previous.width==next.width&&previous.depth==next.depth));

    void RememberOutline(Request request){
        areaOutline=request.boundary;
        outlineFrame=areaOutline==null?null:request;
    }

    void Generate(){
        if(worker!=null)return;
        if(!manualCenter&&chosen==null){feedback="Select a place to center the district.";return;}
        if(string.IsNullOrWhiteSpace(areaName)){feedback="Enter a name for this district.";return;}
        if(!double.TryParse(latitude,NumberStyles.Float,CultureInfo.InvariantCulture,out var lat)||
            !double.TryParse(longitude,NumberStyles.Float,CultureInfo.InvariantCulture,out var lon)||
            !(lat>=-80&&lat<=80&&lon>=-180&&lon<=180)){feedback="Enter latitude and longitude in decimal degrees.";return;}
        const int maxSide=MaxAreaSide;
        if(!int.TryParse(width,out var sx)||!int.TryParse(depth,out var sz)||sx<240||sx>maxSide||sz<240||sz>maxSide){
            feedback=$"Each side must measure 240 to {maxSide:N0} metres.";return;
        }
        if(!int.TryParse(population,out var pop)||pop<1||pop>100){feedback="Choose 1 to 100 pedestrians per zone.";return;}
        string slug=Regex.Replace(areaName.Trim().ToLowerInvariant(),"[^a-z0-9]+","-").Trim('-');
        if(slug.Length>26)slug=slug.Substring(0,26);
        string id="area-"+slug+"-"+Guid.NewGuid().ToString("N").Substring(0,10);
        var config=new Request{countryCode=manualCenter?null:chosen?.countryCode,id=editing?.id??id,quickBuild=quickBuild,wholeTown=wholeTown,localPhotosOnly=localPhotosOnly,municipality=municipality,name=areaName.Trim(),region=string.IsNullOrWhiteSpace(regionName)?"Custom district":regionName.Trim(),latitude=lat,longitude=lon,width=sx,depth=sz,perZone=pop};
        config.boundary=reviewing&&outlineEdited?editedOutline:SameOutlineFrame(outlineFrame,config)?areaOutline:null;
        if(!BoundaryReady){StartPreview(config);return;}
        RememberOutline(config);
        ClearPreview();
        try{
            string tools=ToolFolder(),exe=Path.Combine(tools,"Runtime","python.exe");
            if(!File.Exists(exe))throw new FileNotFoundException("AreaBuilder is missing. Extract the full Windows game ZIP.");
            Directory.CreateDirectory(LocationCatalog.UserFolder);
            jobDir=Path.Combine(LocationCatalog.UserFolder,".building",Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(jobDir);string cfg=Path.Combine(jobDir,"request.json");
            File.WriteAllText(cfg,JsonUtility.ToJson(config));
            KeepRegisteredFacades(editing,config,jobDir);
            var start=new ProcessStartInfo(exe,"-B -X utf8 -u \""+Path.Combine(tools,"MapSource","create_location.py")+"\" \""+cfg+"\""){
                WorkingDirectory=tools,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=System.Text.Encoding.UTF8,StandardErrorEncoding=System.Text.Encoding.UTF8};
            start.EnvironmentVariables["BOROUGH_AREA_JOB"]=jobDir;
            start.EnvironmentVariables["BOROUGH_SURVEY_PHOTOS"]=SurveyPhotoFolder;
            start.EnvironmentVariables["BOROUGH_PHOTO_SOURCES"]=localPhotosOnly?"local":"all";
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            if(string.IsNullOrEmpty(start.EnvironmentVariables["MAPILLARY_ACCESS_TOKEN"])){
                string key=Environment.GetEnvironmentVariable("MAPILLARY_ACCESS_TOKEN",EnvironmentVariableTarget.User);
                if(!string.IsNullOrEmpty(key))start.EnvironmentVariables["MAPILLARY_ACCESS_TOKEN"]=key;
            }
#endif
            lock(workerLock)buildProgress=new AreaBuildProgress(quickBuild,sx,sz,wholeTown);
            followLog=true;verifying=false;buildLogScroll=Vector2.zero;
            feedback="";worker=new Process{StartInfo=start};worker.OutputDataReceived+=SetStatus;worker.ErrorDataReceived+=SetStatus;
            worker.Start();worker.BeginOutputReadLine();worker.BeginErrorReadLine();
        }catch(Exception ex){feedback=ex.Message;buildProgress?.End(false,feedback);CloseBuilder();}
    }
    void UpdateBuilder(){
        if(reviewing){UpdatePreview();return;}
        if(library){UpdateLibrary();return;}
        if(worker!=null&&worker.HasExited){
            worker.WaitForExit();int code=worker.ExitCode;
            if(code==0&&!verifying){verifying=true;lock(workerLock)buildProgress.Advance(99,"Verifying the area and preparing navigation");return;}
            worker.Dispose();worker=null;verifying=false;
            try{
                if(code!=0){feedback=buildProgress.Diagnostic??"Area builder exited with code "+code;buildProgress.End(false,feedback);Debug.LogWarning(feedback);return;}
                string stage=Path.Combine(jobDir,"ready.borougharea");
                var pending=LocationCatalog.ReadArea(stage);
                pending.area.Prepare();prepared=pending.area;
                var layout=JsonUtility.FromJson<DistrictData>(pending.Load<TextAsset>("Streets").text);
                var lanes=JsonUtility.FromJson<CircuitSet>(pending.Load<TextAsset>("TrafficRoutes").text);
                string path=Path.Combine(LocationCatalog.UserFolder,pending.id+".borougharea");
                if(editing!=null){
                    path=editing.area.path;
                    mapId=LocationCatalog.ReplaceArea(editing,pending,stage);
                    editing=null;
                }else{
                    File.Move(stage,path);
                    pending.area.path=path;
                    try{mapId=LocationCatalog.AddArea(pending);}
                    catch{File.Move(path,stage);throw;}
                }
                SetPhotograph();selected=0;finishedPath=path;
                feedback=layout.spawnStreet+" · "+(layout.town?.name!=null?layout.town.name+" · "+layout.town.pages.Length+" town sections":width+" × "+depth+" m")+" · "+
                    lanes.routes.Length+" driving circuits · "+pending.columns*pending.rows+" zones";
                if(pending.surveyCoverage!=null&&pending.surveyCoverage.buildings>0)
                    feedback+="\n"+pending.surveyCoverage.Summary;
                if(pending.landmarkModels+pending.landmarkReview>0)
                    feedback+="\n"+pending.landmarkModels+" landmark models · "+pending.landmarkReview+" mapped sites awaiting review";
                followLog=true;buildProgress.End(true,feedback);Debug.Log("AREA_READY "+pending.id+" "+path);
            }catch(Exception ex){DiscardPrepared();feedback="Could not prepare this area · "+ex.Message;buildProgress.End(false,feedback);Debug.LogWarning(feedback);}
            finally{CleanJob();}
        }
        var keys=Keyboard.current;
        if(worker==null&&(keys?.tabKey.wasPressedThisFrame==true||Gamepad.current?.selectButton.wasPressedThisFrame==true)){OpenLibrary();return;}
        if(worker==null&&finishedPath==null){
            places.Tick();
            var pad=Gamepad.current;
            if(showMatches&&!manualCenter){
                int last=Mathf.Max(0,places.results.Count-1);
                if(keys?.downArrowKey.wasPressedThisFrame==true)highlight=Mathf.Min(last,highlight+1);
                if(keys?.upArrowKey.wasPressedThisFrame==true)highlight=Mathf.Max(0,highlight-1);
                if(keys?.enterKey.wasPressedThisFrame==true){ChoosePlace(highlight);return;}
                if(keys?.escapeKey.wasPressedThisFrame==true){showMatches=false;places.Dispose();return;}
                if(pad?.startButton.wasPressedThisFrame!=true)return;
            }
            
            bool next=Gamepad.current?.rightShoulder.wasPressedThisFrame==true||keys?.rightBracketKey.wasPressedThisFrame==true;
            bool previous=Gamepad.current?.leftShoulder.wasPressedThisFrame==true||keys?.leftBracketKey.wasPressedThisFrame==true;
            if(next||previous)SetSize((Mathf.Max(0,SizePreset)+(next?1:sizeLabels.Length-1))%sizeLabels.Length);
        }
        if(worker==null&&(
            keys?.enterKey.wasPressedThisFrame==true&&(finishedPath!=null||keys.ctrlKey.isPressed))){
            if(finishedPath!=null){BackFromBuilder();session.Begin(false,mapId);}
            else Generate();
        }
        if(Keyboard.current?.escapeKey.wasPressedThisFrame==true)BackFromBuilder();
    }
    void CleanJob(){
        if(jobDir==null)return;
        try{if(Directory.Exists(jobDir))Directory.Delete(jobDir,true);}
        catch(IOException ex){Debug.LogWarning("Could not clear area staging · "+ex.Message);}
        catch(UnauthorizedAccessException ex){Debug.LogWarning(ex.Message);}
        jobDir=null;
    }
    void CloseBuilder(){
        ClearPreview();
        places.Dispose();
        if(worker!=null){
            try{if(!worker.HasExited){worker.Kill();worker.WaitForExit(2500);}}
            catch(InvalidOperationException){}
            finally{worker.Dispose();worker=null;}
        }
        CleanJob();
    }
    void BackFromBuilder(){CloseBuilder();creating=false;}
    void OpenAreaFolder(){
        try{
            Directory.CreateDirectory(LocationCatalog.UserFolder);
            Process.Start(new ProcessStartInfo("explorer.exe","\""+LocationCatalog.UserFolder+"\""){UseShellExecute=true});
        }catch(Exception ex){feedback=ex.Message;}
    }
    void DrawBuilder(float x,float w,float h){
        fieldStyle??=new GUIStyle(GUI.skin.textField){font=regular,fontSize=23,padding=new RectOffset(10,8,5,5)};
        buttonStyle??=new GUIStyle(GUI.skin.button){font=condensed,fontSize=21};
        bodyStyle??=new GUIStyle(GUI.skin.label){font=regular,fontSize=19,wordWrap=true,alignment=TextAnchor.MiddleLeft};
        fieldStyle.normal.background=fieldStyle.hover.background=fieldStyle.focused.background=fieldStyle.active.background=null;
        fieldStyle.normal.textColor=fieldStyle.focused.textColor=fieldStyle.hover.textColor=fieldStyle.active.textColor=Cream;bodyStyle.normal.textColor=GlassPanel.Paper;
        float y=(h-584)*.5f;
        if(library){DrawLibrary(x,y);return;}
        Card(new Rect(x-22,y-10,668,600));
        if(reviewing){DrawBoundary(x,y);return;}
        if(buildProgress!=null&&(worker!=null||finishedPath!=null||buildProgress.Failed)){
            DrawBuildActivity(x,y);return;
        }
        Label(new Rect(x,y+8,610,52),editing==null?"CREATE AREA":"RERENDER AREA",45,Cream,true);
        var manageRect=new Rect(x+452,y+19,158,33);
        if(worker==null&&FormButton(manageRect,"Saved areas",buttonStyle))OpenLibrary();
        GUI.Label(new Rect(x,y+60,615,33),"Find a street, landmark or neighborhood, or enter its coordinates.",bodyStyle);
        bool editable=worker==null&&finishedPath==null;GUI.enabled=editable;
        void Field(string caption,ref string value,float left,float top,float sw,int length){
            Label(new Rect(left,top,sw,25),caption,17,Cream,true);
            var input=new Rect(left,top+27,sw,39);GlassPanel.Round(input,new Color(.44f,.67f,.80f,.19f),9);
            string control="Area field "+caption;
            bool preview=GUI.GetNameOfFocusedControl()!=control&&fieldStyle.CalcSize(new GUIContent(value)).x>sw;
            var normal=fieldStyle.normal.textColor;var hover=fieldStyle.hover.textColor;
            if(preview){fieldStyle.normal.textColor=Color.clear;fieldStyle.hover.textColor=Color.clear;}
            GUI.SetNextControlName(control);
            value=FormField(input,caption,value,length,fieldStyle);
            fieldStyle.normal.textColor=normal;fieldStyle.hover.textColor=hover;
            if(preview)Label(new Rect(input.x+9,input.y,sw-18,input.height),value,18,Cream);
        }
        var switchMode=new Rect(x+408,y+100,203,26);
        Label(switchMode,manualCenter?"Search by place name":"Enter coordinates",17,GlassPanel.Seafoam);
        if(FormButton(switchMode,GUIContent.none,GUIStyle.none)){
            municipality=null;manualCenter=!manualCenter;showMatches=!manualCenter;
            if(manualCenter)places.Dispose();else {chosen=null;places.Search(queryText);}
            GUI.FocusControl(null);feedback="";
        }
        if(manualCenter){
            Field("District name",ref areaName,x,y+134,290,60);
            Field("City or region",ref regionName,x+313,y+134,298,80);
            Field("Latitude",ref latitude,x,y+216,290,20);Field("Longitude",ref longitude,x+313,y+216,298,20);
        }else{
            var box=new Rect(x,y+130,611,43);
            Label(new Rect(x,y+100,350,26),"Search places",18,Cream,true);
            GlassPanel.Round(box,new Color(.44f,.67f,.80f,.19f),9);
            if(editable&&Event.current.type==EventType.MouseDown&&box.Contains(Event.current.mousePosition)&&!showMatches){
                showMatches=true;highlight=0;places.Search(queryText);
            }
            GUI.SetNextControlName("BoroughPlace");
            string entered=FormField(box,"Search places",queryText,110,fieldStyle);
            if(queryText.Length==0&&GUI.GetNameOfFocusedControl()!="BoroughPlace")
                Label(new Rect(box.x+11,box.y,box.width-18,box.height),"Search a place or choose a featured district",19,GlassPanel.Seafoam);
            if(entered!=queryText)SearchForPlace(entered);
            if(showMatches&&editable){
                float top=y+179;
                string hint=string.IsNullOrEmpty(queryText)?"Featured districts":places.Status;
                if(!string.IsNullOrEmpty(hint)){GUI.Label(new Rect(x,top,611,37),hint,bodyStyle);top+=38;}
                for(int i=0;i<places.results.Count;i++){
                    var row=new Rect(x,top+i*42,611,40);var place=places.results[i];
                    GlassPanel.Round(row,i==highlight?new Color(.22f,.46f,.56f,.90f):new Color(.05f,.12f,.19f,.94f),7);
                    Label(new Rect(row.x+10,row.y,row.width-145,row.height),place.Label,18,Cream);
                    Label(new Rect(row.xMax-126,row.y,120,row.height),place.kind,15,GlassPanel.Seafoam);
                    if(FormButton(row,GUIContent.none,GUIStyle.none)){ChoosePlace(i);GUI.FocusControl(null);break;}
                }
            }else if(chosen!=null){
                Label(new Rect(x,y+181,611,26),chosen.region+"   ·   "+chosen.kind,18,GlassPanel.Seafoam);
                Field("District name",ref areaName,x,y+218,326,60);
                Label(new Rect(x+348,y+218,263,26),"Recommended size",17,Cream,true);
                var recommended=new Rect(x+348,y+245,263,38);
                Label(recommended,chosen.width+" × "+chosen.depth+" m",22,GlassPanel.Seafoam);
                if(FormButton(recommended,GUIContent.none,GUIStyle.none)){wholeTown=false;width=chosen.width.ToString();depth=chosen.depth.ToString();}
            }
        }
        if(!showMatches||manualCenter){
            GUI.enabled=editable;
            Field(wholeTown?"Detailed core width (m)":"Width (m)",ref width,x,y+300,184,4);Field(wholeTown?"Core depth (m)":"Depth (m)",ref depth,x+204,y+300,184,4);GUI.enabled=editable;Field("People per zone",ref population,x+408,y+300,203,3);
            float left=x;int preset=SizePreset;
            for(int i=0;i<sizeLabels.Length;i++){
                var r=new Rect(left,y+373,presetWidths[i],35);left+=presetWidths[i]+7;
                GlassPanel.Round(r,i==preset?new Color(.22f,.49f,.62f,.75f):new Color(.38f,.58f,.73f,.18f),8);
                var align=type.alignment;type.alignment=TextAnchor.MiddleCenter;Label(r,sizeLabels[i],16,i==preset?GlassPanel.Gold:Cream,true);type.alignment=align;
                if(FormButton(r,GUIContent.none,GUIStyle.none))SetSize(i);
            }
        }
        GUI.enabled=true;
        if(wholeTown&&!showMatches)Label(new Rect(x,y+404,611,20),"Detailed core · terrain, streets and buildings across the rest of the city",14,GlassPanel.Seafoam);
        string msg=feedback;
        if(string.IsNullOrEmpty(msg)&&!showMatches)msg="";
        if(editable&&(!showMatches||manualCenter)&&string.IsNullOrEmpty(msg)){
            var detail=new Rect(x,y+425,quickBuild?611:199,42);
            if(FormButton(detail,quickBuild?"Detail  ·  Standard":"Detail  ·  Survey",buttonStyle))quickBuild=!quickBuild;
            if(!quickBuild){
                if(FormButton(new Rect(x+205,y+425,234,42),localPhotosOnly?"Photos  ·  Local only":"Photos  ·  Local + online",buttonStyle))localPhotosOnly=!localPhotosOnly;
                if(FormButton(new Rect(x+445,y+425,166,42),"Photo folder",buttonStyle)){
                    try{Directory.CreateDirectory(SurveyPhotoFolder);Process.Start(new ProcessStartInfo("explorer.exe","\""+SurveyPhotoFolder+"\""){UseShellExecute=true});}
                    catch(Exception ex){feedback=ex.Message;}
                }
            }
        }
        if(!showMatches||!editable)GUI.Label(new Rect(x,y+415,610,65),msg,bodyStyle);
        if(!manualCenter&&editable)Label(new Rect(x,y+548,611,22),"Place search · Photon / OpenStreetMap and Frederick County GIS",14,GlassPanel.Seafoam);
        bool Button(Rect r,string label,GUIStyle _){
            bool primary=label=="Drive now"||label=="Review boundary";
            GlassPanel.Round(r,primary?new Color(.17f,.43f,.53f,.86f):new Color(.40f,.68f,.76f,r.Contains(Event.current.mousePosition)?.25f:.14f),12);
            var previous=type.alignment;type.alignment=TextAnchor.MiddleCenter;
            Label(r,label,21,primary?GlassPanel.Paper:Cream,true);type.alignment=previous;
            return FormButton(r,GUIContent.none,GUIStyle.none);
        }
        if(worker==null){
            if(finishedPath!=null){
                if(Button(new Rect(x,y+487,185,52),"Drive now",buttonStyle)){BackFromBuilder();session.Begin(false,mapId);}
            }else{
                GUI.enabled=manualCenter||chosen!=null&&!showMatches;
                if(Button(new Rect(x,y+487,185,52),"Review boundary",buttonStyle))Generate();
                GUI.enabled=true;
            }
            if(Button(new Rect(x+197,y+487,214,52),"Open areas folder",buttonStyle))OpenAreaFolder();
        }
        if(Button(new Rect(x+432,y+487,179,52),worker==null?"Back to menu":"Cancel build",buttonStyle))BackFromBuilder();
    }
}

