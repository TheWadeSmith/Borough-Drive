using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

// Single opt-in player check. Input events stay inside this player process.
public partial class DriveSmoke : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void OptionalRun()
    {
        var args=Environment.GetCommandLineArgs();
        int index=Array.IndexOf(args,"-driveCheck");
        bool photos=false;
        if(index<0){index=Array.IndexOf(args,"-districtPhotos");photos=true;}
        bool area=false;
        if(index<0){index=Array.IndexOf(args,"-createAreaCheck");area=index>=0;}
        if(index<0||index+1>=args.Length)return;
        var runner=new GameObject("Driving check").AddComponent<DriveSmoke>();
        runner.folder=Path.GetFullPath(args[index+1]);runner.photosOnly=photos;runner.checkArea=area;
        string saved=Path.Combine(runner.folder,"Saved areas");
        if(area||File.Exists(Path.Combine(runner.folder,"town-check.txt"))||(photos&&Directory.Exists(saved)))LocationCatalog.CheckUserFolder=saved;
        Application.runInBackground=true;
    }
    internal static Keyboard CheckKeyboard {get;private set;}
    internal static Keyboard AddCareerKeyboard()=>AddCheckKeyboard();
    static Keyboard AddCheckKeyboard(){
        CheckKeyboard=InputSystem.AddDevice<Keyboard>();
        return CheckKeyboard;
    }
    string folder;
    bool photosOnly,checkArea;
    public static IEnumerator LoadForCheck(){
        // A hidden verification player owns its virtual devices even when a
        // second process has desktop focus. Normal play keeps the user's policy.
        InputSystem.settings.backgroundBehavior=InputSettings.BackgroundBehavior.IgnoreFocus;
        yield return null;
        var session=FindAnyObjectByType<DistrictSession>();
        session.Begin(false);
        while(!session.Ready)yield return null;
    }
    void Photograph(Camera cam,Vector3 eye,Vector3 target,string name){
        Capture(cam,eye,target,Path.Combine(folder,name+".jpg"));
    }
    public static void Capture(Camera cam,Vector3 eye,Vector3 target,string path,float verticalFov=58){
        var tr=cam.transform;Vector3 position=tr.position;Quaternion rotation=tr.rotation;
        float fov=cam.fieldOfView;var previous=cam.targetTexture;var active=RenderTexture.active;
        var rt=RenderTexture.GetTemporary(1600,900,24,RenderTextureFormat.ARGB32);
        var image=new Texture2D(rt.width,rt.height,TextureFormat.RGB24,false);
        try{
            cam.targetTexture=rt;cam.fieldOfView=verticalFov;tr.SetPositionAndRotation(eye,Quaternion.LookRotation(target-eye));
            cam.Render();RenderTexture.active=rt;
            image.ReadPixels(new Rect(0,0,rt.width,rt.height),0,0);image.Apply();
            File.WriteAllBytes(path,ImageConversion.EncodeToJPG(image,93));
        }finally{
            cam.targetTexture=previous;RenderTexture.active=active;tr.SetPositionAndRotation(position,rotation);
            cam.fieldOfView=fov;Destroy(image);RenderTexture.ReleaseTemporary(rt);
        }
    }
    [Serializable] sealed class AreaViews {public Vector3[] eyes,targets;}
    IEnumerator CheckGeneratedArea(){
        InputSystem.settings.backgroundBehavior=InputSettings.BackgroundBehavior.IgnoreFocus;
        var keyboard=AddCheckKeyboard();
        IEnumerator Tap(params Key[] keys){
            InputSystem.QueueStateEvent(keyboard,new KeyboardState(keys));yield return null;yield return null;
            InputSystem.QueueStateEvent(keyboard,new KeyboardState());yield return null;yield return null;
        }
        yield return null;yield return null;
        var s=FindAnyObjectByType<DistrictSession>();int maps=LocationCatalog.All.Count;
        for(int i=0;i<3;i++)yield return Tap(Key.DownArrow);
        yield return Tap(Key.Enter);
        string request=Path.Combine(folder,"request.json");
        var form=FindAnyObjectByType<DriveTitle>();
        string search=Path.Combine(folder,"search.txt");
        if(File.Exists(search)||!File.Exists(request)){
            form.SearchForPlace(File.Exists(search)?File.ReadAllText(search).Trim():"Eastport Waterfront");
            float deadline=Time.realtimeSinceStartup+14;
            while(!form.HasSearchResults&&Time.realtimeSinceStartup<deadline)yield return null;
            if(!form.HasSearchResults){Debug.LogError("Place lookup produced no suggestions");Application.Quit(5);yield break;}
            ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Place-search.png"));yield return new WaitForEndOfFrame();
            yield return Tap(Key.Enter);
        }else if(File.Exists(request))form.FillAreaForm(File.ReadAllText(request));
        ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Create-area.png"));
        yield return Tap(Key.LeftCtrl,Key.Enter);
        yield return ConfirmBoundary(form,Tap(Key.Enter));
        float until=Time.realtimeSinceStartup+(File.Exists(Path.Combine(folder,"town-check.txt"))?2400:480);
        bool capturedProgress=false;int lastPercent=-1;
        while(LocationCatalog.All.Count==maps&&Time.realtimeSinceStartup<until){
            int value=form.AreaBuildPercent;
            if(value>=0&&value!=lastPercent){
                if(value<lastPercent){Debug.LogError("Create Area progress moved backwards");Application.Quit(9);yield break;}
                File.AppendAllText(Path.Combine(folder,"activity-check.txt"),value+"% | "+form.AreaEstimate+" | "+form.AreaActivityCount+" entries\n");lastPercent=value;
            }
            if(!capturedProgress&&value>=18&&value<99&&form.AreaActivityCount>=3){
                ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Build activity.png"));capturedProgress=true;
            }
            yield return null;
        }
        if(LocationCatalog.All.Count==maps){Debug.LogError("Area menu did not publish a map");Application.Quit(2);yield break;}
        if(!capturedProgress||form.AreaBuildPercent!=100){Debug.LogError("Incomplete Create Area progress display");Application.Quit(9);yield break;}
        ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Area ready.png"));yield return new WaitForEndOfFrame();
        string failure=Path.Combine(folder,"failed-rerender.json");
        if(File.Exists(failure)){
            var working=LocationCatalog.All[maps];string file=working.area.path;
            byte[] digest=System.Security.Cryptography.SHA256.Create().ComputeHash(File.ReadAllBytes(file));
            yield return Tap(Key.Tab);yield return Tap(Key.Enter);form.FillAreaForm(File.ReadAllText(failure));
            yield return Tap(Key.LeftCtrl,Key.Enter);yield return ConfirmBoundary(form,Tap(Key.Enter));
            float limit=Time.realtimeSinceStartup+150;
            while(!form.AreaBuildFailed&&Time.realtimeSinceStartup<limit)yield return null;
            byte[] after=System.Security.Cryptography.SHA256.Create().ComputeHash(File.ReadAllBytes(file));
            bool intact=form.AreaBuildFailed&&Convert.ToBase64String(digest)==Convert.ToBase64String(after)&&LocationCatalog.All[maps].key==working.key;
            File.WriteAllText(Path.Combine(folder,"failed-rerender-result.txt"),intact?"PASS retained original file and catalog key":"FAIL");
            ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Recover area.png"));yield return new WaitForEndOfFrame();
            if(!intact){Application.Quit(37);yield break;}
            yield return Tap(Key.Escape);s.Begin(false,(byte)maps);
        }
        string repeatRequest=Path.Combine(folder,"rerender.json");
        if(File.Exists(repeatRequest)){
            var published=LocationCatalog.All[maps];
            ulong previous=published.key;
            yield return Tap(Key.Tab);yield return Tap(Key.Enter);
            form.FillAreaForm(File.ReadAllText(repeatRequest));
            yield return Tap(Key.LeftCtrl,Key.Enter);
            yield return ConfirmBoundary(form,Tap(Key.Enter));
            until=Time.realtimeSinceStartup+480;
            while(LocationCatalog.All[maps].key==previous&&Time.realtimeSinceStartup<until)yield return null;
            if(LocationCatalog.All.Count!=maps+1||LocationCatalog.All[maps].id!=published.id||LocationCatalog.All[maps].key==previous){
                Debug.LogError("Rerender did not replace the selected test area");Application.Quit(6);yield break;
            }
            string rerendered=LocationCatalog.All[maps].area.path;
            File.Copy(rerendered,Path.Combine(folder,"rerendered.borougharea"),true);
            yield return Tap(Key.Tab);yield return Tap(Key.Delete);yield return Tap(Key.Escape);
            if(!File.Exists(rerendered)){Debug.LogError("Cancel delete removed the area");Application.Quit(7);yield break;}
            yield return Tap(Key.Delete);yield return Tap(Key.Enter);
            if(File.Exists(rerendered)||LocationCatalog.All.Count!=maps){
                Debug.LogError("Confirmed delete left the area in the catalog");Application.Quit(8);yield break;
            }
            File.WriteAllText(Path.Combine(folder,"library-result.txt"),"PASS same polygon center, stable area ID, new content key, cancelled delete, confirmed delete");
            // Drive the exact replacement just verified, using the standard district loading path.
            byte restored=LocationCatalog.RegisterArea(Path.Combine(folder,"rerendered.borougharea"));
            s.Begin(false,restored);
        }else if(!File.Exists(failure))yield return Tap(Key.Enter);
        until=Time.realtimeSinceStartup+55;
        while(!s.Ready&&Time.realtimeSinceStartup<until)yield return null;
        if(!s.Ready){Debug.LogError("Generated area could not load");Application.Quit(3);yield break;}
        yield return new WaitForSecondsRealtime(1.2f);
        if((File.Exists(Path.Combine(folder,"boundary-drag-check.txt"))||File.Exists(Path.Combine(folder,"boundary-pad-check.txt")))&&!CheckBoundary(s)){Application.Quit(43);yield break;}
        if(File.Exists(Path.Combine(folder,"town-check.txt"))){yield return TownCheck(s);yield break;}
        var first=s.Car.Body.position;string road=s.Street;var map=s.Map;
        InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.W));yield return new WaitForSecondsRealtime(1.6f);
        InputSystem.QueueStateEvent(keyboard,new KeyboardState());yield return null;
        var delta=Vector3.Distance(first,s.Car.Body.position);
        var pos=s.Car.transform.position;
        Photograph(s.lens,s.lens.transform.position,pos+s.Car.transform.forward*3+Vector3.up,File.Exists(request)?"Generated-drive":"Eastport");
        if(File.Exists(Path.Combine(folder,"sign-toggle-check.txt"))){
            var signs=Array.FindAll(FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None),r=>DistrictSignVisibility.IsSign(r.name));
            int visible=Array.FindAll(signs,r=>!r.forceRenderingOff).Length;
            yield return Tap(Key.F8);
            int hidden=Array.FindAll(signs,r=>r.forceRenderingOff).Length;
            yield return Tap(Key.F8);
            int restored=Array.FindAll(signs,r=>!r.forceRenderingOff).Length;
            bool ok=visible>0 && hidden==signs.Length && restored==visible;
            File.WriteAllText(Path.Combine(folder,"sign-toggle-result.txt"),$"{(ok?"PASS":"FAIL")} visible {visible}, hidden {hidden}, restored {restored}");
            if(!ok){Application.Quit(42);yield break;}
        }
        CaptureViews(s);
        if(File.Exists(Path.Combine(folder,"park-walk.json"))){yield return ParkWalk(s);yield break;}
        var meshes=FindObjectsByType<MeshCollider>(FindObjectsSortMode.None);
        bool solid=Array.Exists(meshes,m=>m.name.StartsWith("Buildings"));
        var message=s.Location.id+" | "+road+" | "+map.roads.Length+" roads | "+s.Crowd.Spawned+" residents | "+s.Traffic.Count+" cars | "+
            s.Traffic.ControlCount+" controls | "+s.Crowd.District.destinations.Length+" walk anchors | "+s.Car.Grounded+" grounded wheels | "+delta.ToString("F2")+" m driven";
        bool passed=s.Location.area!=null&&solid&&s.Crowd.Spawned>0&&s.Crowd.District.nav&&OpenRoadCheck.TrafficReady(s)&&s.Car.Grounded>0&&delta>1;
        var setting=map.streetscape;
        if(setting!=null){
            var ramps=FindAnyObjectByType<CrossingApproaches>();
            var pots=FindAnyObjectByType<FrontagePlanting>();
            var wells=FindAnyObjectByType<PavementTreeWells>();
            File.WriteAllText(Path.Combine(folder,"streetscape.txt"),
                $"Water fraction {setting.waterFraction:F4} | brick fraction {setting.brickFraction:F3} | typical height {setting.typicalHeight:F1} m | air density {Shader.GetGlobalFloat("_BDAirDensity"):F5} | mapped crossing centres {map.curbCrossings?.Length??0} | graded approaches {ramps?.Count??0} | tree wells {wells?.Count??0} | frontage planters {pots?.Count??0}");
        }
        File.WriteAllText(Path.Combine(folder,"result.txt"),(passed?"PASS ":"FAIL ")+message);
        if(File.Exists(Path.Combine(folder,"map-icon-check.txt"))){yield return CheckMapIcons(s);yield break;}
        yield return LandmarkDrive(s);
        yield return NeighborhoodRun(s);
        Debug.Log(message);Application.Quit(passed?0:4);
    }
    IEnumerator ConfirmBoundary(DriveTitle form,IEnumerator accept){
        float until=Time.realtimeSinceStartup+180;
        while(!form.BoundaryReady&&Time.realtimeSinceStartup<until)yield return null;
        if(!form.BoundaryReady){Debug.LogError("Map review unavailable");Application.Quit(19);yield break;}
        if(File.Exists(Path.Combine(folder,"boundary-drag-check.txt"))&&!form.CheckOutlineDrag()){
            Debug.LogError("Boundary drag did not move the selected point");Application.Quit(44);yield break;
        }
        if(File.Exists(Path.Combine(folder,"boundary-pad-check.txt"))){
            yield return CheckPadBoundary(form);
            yield break;
        }
        ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Boundary.png"));
        yield return new WaitForEndOfFrame();yield return accept;
    }
    IEnumerator CheckPadBoundary(DriveTitle form){
        var pad=CareerPad();pad.MakeCurrent();
        InputSystem.QueueStateEvent(pad,new GamepadState{rightStick=Vector2.up});
        yield return null;yield return null;
        InputSystem.QueueStateEvent(pad,new GamepadState());
        yield return null;yield return null;
        IEnumerator TapPad(GamepadButton button){
            InputSystem.QueueStateEvent(pad,new GamepadState().WithButton(button));yield return null;yield return null;
            InputSystem.QueueStateEvent(pad,new GamepadState());yield return null;yield return null;
        }
        bool padWasActive=BoroughPad.Active;
        yield return TapPad(GamepadButton.South);
        bool entered=form.OutlinePadEditing;
        yield return TapPad(GamepadButton.DpadRight);
        int selected=form.OutlinePadPoint;
        var start=form.OutlinePoint(selected);
        InputSystem.QueueStateEvent(pad,new GamepadState{rightStick=Vector2.up});
        yield return new WaitForSecondsRealtime(.25f);
        InputSystem.QueueStateEvent(pad,new GamepadState());
        yield return null;yield return null;
        float moved=Vector2.Distance(start,form.OutlinePoint(selected));
        yield return TapPad(GamepadButton.East);
        bool left=!form.OutlinePadEditing&&form.BoundaryReady;
        File.WriteAllText(Path.Combine(folder,"boundary-pad-result.txt"),$"Pad active {padWasActive}, entered {entered}, selected {selected}, moved {moved:F2} m, exited {left}");
        if(!entered||selected!=1||moved<1||!left){
            Debug.LogError("Gamepad outline edit failed");Application.Quit(45);yield break;
        }
        yield return TapPad(GamepadButton.DpadRight);
        yield return TapPad(GamepadButton.DpadRight);
        yield return TapPad(GamepadButton.South);
        CheckPad=null;InputSystem.RemoveDevice(pad);
    }

    void CaptureViews(DistrictSession session){
        var path=Path.Combine(folder,"views.json");
        if(!File.Exists(path))return;
        var views=JsonUtility.FromJson<AreaViews>(File.ReadAllText(path));
        Vector3 GroundPoint(Vector3 v)=>v+Vector3.up*session.Map.ground.Height(v.x,v.z);
        for(int i=0;i<views.eyes.Length;i++)
            Photograph(session.lens,GroundPoint(views.eyes[i]),GroundPoint(views.targets[i]),"Street-view-"+(i+1));
        if(!File.Exists(Path.Combine(folder,"architecture-clay.txt")))return;
        var sun=RenderSettings.sun;
        if(!sun)foreach(var light in FindObjectsByType<Light>(FindObjectsSortMode.None))
            if(light.type==LightType.Directional && light.enabled){sun=light;break;}
        void ReliefView(int i,string label){
            var eye=GroundPoint(views.eyes[i]);var target=GroundPoint(views.targets[i]);
            var old=sun?sun.transform.rotation:Quaternion.identity;
            try{
                var along=target-eye;along.y=0;along.Normalize();
                if(sun && along.sqrMagnitude>.9f)
                    sun.transform.rotation=Quaternion.LookRotation(along*.78f+Vector3.Cross(Vector3.up,along)*.62f+Vector3.down*.63f);
                Photograph(session.lens,eye,target,label+"-"+(i+1));
            }finally{if(sun)sun.transform.rotation=old;}
        }
        for(int i=0;i<views.eyes.Length;i++)ReliefView(i,"Architecture-finish");
        var clay=new Material(Shader.Find("Standard")){color=new Color(.48f,.48f,.48f)};
        clay.SetFloat("_Glossiness",.13f);
        var originals=new System.Collections.Generic.Dictionary<Renderer,Material[]>();
        var signs=new System.Collections.Generic.List<Renderer>();
        try{
            foreach(var filter in FindObjectsByType<MeshFilter>(FindObjectsSortMode.None)){
                // District chunks carry the generator category followed by their grid coordinates.
                var n=filter.name;
                if(DistrictSignVisibility.IsSign(n)){
                    var sign=filter.GetComponent<MeshRenderer>();
                    if(sign && !sign.forceRenderingOff){sign.forceRenderingOff=true;signs.Add(sign);}
                    continue;
                }
                if(!(n.StartsWith("Storefronts ")||n.StartsWith("BuildingPlaques ")||n.StartsWith("CivicSigns ")||n.StartsWith("Buildings ")||n.StartsWith("District finish ")||n.StartsWith("Street carpentry ")||
                    n.StartsWith("Display interiors ")||n.StartsWith("Residential joinery ")||n.StartsWith("Architectural relief ")||n.StartsWith("Upper facade ")||
                    n.StartsWith("Roof ")||n.StartsWith("Surveyed roof ")||n.StartsWith("Raised building ")||n.StartsWith("Tower setbacks ")))continue;
                var renderer=filter.GetComponent<MeshRenderer>();if(!renderer)continue;
                var mats=renderer.sharedMaterials;originals[renderer]=mats;
                renderer.sharedMaterials=System.Array.ConvertAll(mats,m=>clay);
            }
            for(int i=0;i<views.eyes.Length;i++)
                ReliefView(i,"Clay");
            File.WriteAllText(Path.Combine(folder,"clay-meshes.txt"),originals.Count+" clay meshes, "+signs.Count+" hidden sign renderers");
            foreach(var pair in originals)pair.Key.sharedMaterials=pair.Value;
            for(int i=0;i<views.eyes.Length;i++)
                ReliefView(i,"Unlettered");
        }finally{
            foreach(var pair in originals)pair.Key.sharedMaterials=pair.Value;
            foreach(var sign in signs)sign.forceRenderingOff=false;
            Destroy(clay);
        }
    }
    IEnumerator DistrictPhotos(){
        string targetFile=Path.Combine(folder,"requested-map.txt");
        string target=File.Exists(targetFile)?File.ReadAllText(targetFile).Trim():null;
        yield return null;
        var session=FindAnyObjectByType<DistrictSession>();
        var peerRole=Array.IndexOf(Environment.GetCommandLineArgs(),"-neighborhoodPeer");
        if(peerRole>=0){yield return PeerTravel(session,Environment.GetCommandLineArgs()[peerRole+1]);yield break;}
        if(target!=null){
            int id=-1;
            for(int i=0;i<LocationCatalog.All.Count;i++)if(LocationCatalog.All[i].id==target){id=i;break;}
            if(id<0){Debug.LogError("Unknown capture location: "+target);Application.Quit(2);yield break;}
            session.Begin(false,(byte)id);
            while(!session.Ready&&session.Loading)yield return null;
            if(!session.Ready){Debug.LogError(session.AreaError);Application.Quit(3);yield break;}
            yield return new WaitForSecondsRealtime(1.2f);
            if(File.Exists(Path.Combine(folder,"boundary-check.txt"))&&!CheckBoundary(session)){Application.Quit(43);yield break;}
            if(File.Exists(Path.Combine(folder,"map-icon-check.txt"))){yield return CheckMapIcons(session);yield break;}
            if(File.Exists(Path.Combine(folder,"ambience-check.txt"))){yield return AmbienceCheck(session);yield break;}
            if(File.Exists(Path.Combine(folder,"town-check.txt"))){yield return TownCheck(session);yield break;}
            if(File.Exists(Path.Combine(folder,"street-finish-check.txt")))yield return StreetFinishCheck(session);
            if(File.Exists(Path.Combine(folder,"park-walk.json"))){yield return ParkWalk(session);yield break;}
            if(File.Exists(Path.Combine(folder,"frontage-check.json"))){yield return FrontageCheck(session);Application.Quit();yield break;}
            CaptureViews(session);
            if(File.Exists(Path.Combine(folder,"approach-drive.txt")))yield return CheckApproachDrive(session);
            yield return LandmarkDrive(session);
            yield return NeighborhoodRun(session);
            if(File.Exists(Path.Combine(folder,"scenery-check.txt"))){
                var root=session.Furniture.transform;
                var kit=CityAssetSet.Current;
                int modern=0,booths=0,pillars=0,bins=0,roof=0,plants=0;
                bool materials=true;
                foreach(var tr in root.GetComponentsInChildren<Transform>()){
                    if(tr.parent&&tr.parent.name=="Modern City")modern++;
                    else if(tr.name==kit.londonPhone.name)booths++;
                    else if(tr.name==kit.londonPillar.name)pillars++;
                    else if(tr.name==kit.londonBin.name)bins++;
                    else if(tr.name==kit.londonRoofA.name||tr.name==kit.londonRoofB.name)roof++;
                    else if(tr.name==kit.gaiaShrub.name)plants++;
                    else continue;
                    foreach(var renderer in tr.GetComponentsInChildren<MeshRenderer>())
                        foreach(var m in renderer.sharedMaterials)materials&=m&&m.shader&&m.shader.isSupported&&m.shader.name!="Hidden/InternalErrorShader";
                }
                var terrain=root.GetComponentInChildren<Terrain>();
                bool ground=terrain&&terrain.terrainData.terrainLayers.Length==3&&terrain.terrainData.terrainLayers[1].diffuseTexture;
                string proof=$"Modern City {modern}, London booths {booths}, pillar boxes {pillars}, bins {bins}, roof modules {roof}, Gaia terrain {ground}, shrubs {plants}, supported materials {materials}";
                File.WriteAllText(Path.Combine(folder,"scenery-result.txt"),proof);
                if(!materials||modern<(session.Map.modernCity?.Length??0)||(session.Map.gaiaTerrain!=null&&!ground)||
                    (session.Map.londonRoofs!=null&&(booths==0||roof!=session.Map.londonRoofs.Length))){
                    Debug.LogError(proof);Application.Quit(13);yield break;
                }
            }
            File.WriteAllText(Path.Combine(folder,"capture-result.txt"),session.Location.id+" | "+session.Location.surveyCoverage?.Summary);
            Application.Quit();yield break;
        }
        yield return LoadForCheck();
        for(int i=0;i<LocationCatalog.All.Count;i++){
            if(i!=0)session.ChangeMap((byte)i,session.Visit+1);
            while(!session.Ready)yield return null;
            yield return new WaitForSecondsRealtime(.8f);
            session.Car.SetModel(DriveCar.SportModel,false);
            session.Car.SetPaint(i==1?6:2,false);
            var car=session.Car.transform;
            Vector3 pivot=car.position+Vector3.up*.96f;
            Vector3 offset=car.TransformDirection(new Vector3(-3.7f,1.14f,-5.7f));
            if(Physics.SphereCast(pivot,.15f,offset.normalized,out var hit,offset.magnitude,1,QueryTriggerInteraction.Ignore))
                offset=offset.normalized*Mathf.Max(.5f,hit.distance-.18f);
            Photograph(session.lens,pivot+offset,car.TransformPoint(new Vector3(-2,1.42f,3.5f)),i+"-title");
            Vector3 At(float x,float z,float h)=>new Vector3(x,session.Map.ground.Height(x,z)+h,z);
            if(session.Location.id=="frederick"){
                Photograph(session.lens,At(-3,4,2.05f),At(16,-17,4.8f),"square-corner");
                Photograph(session.lens,At(5,-6,2.12f),At(-13,15,5.2f),"north-market");
            }
            if(session.Location.id=="manhattan")Photograph(session.lens,At(52,-34,2.4f),At(24,-39,8.8f),"beaver-street");
        }
        Application.Quit();
    }
    IEnumerator Start()
    {
        Directory.CreateDirectory(folder);
        if(checkArea){yield return CheckGeneratedArea();yield break;}
        if(photosOnly){yield return DistrictPhotos();yield break;}
        yield return null;
        ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Title.png"));
        yield return new WaitForSecondsRealtime(.20f);
        yield return LoadForCheck();
        yield return new WaitForSeconds(1.4f);
        var car=FindAnyObjectByType<DriveCar>();
        var session=FindAnyObjectByType<DistrictSession>();
        if(!car) {Debug.LogError("Driving check could not find a player.");Application.Quit(2);yield break;}
        var keyboard=AddCheckKeyboard();var gamepad=InputSystem.AddDevice<Gamepad>();
        var mouse=InputSystem.AddDevice<Mouse>();
        var pos=car.transform.position;
        ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Manhattan.png"));
        var result=new Result{grounded=car.Grounded};
        var witness=car.gameObject.AddComponent<DriveContactWitness>();
        yield return new WaitForSeconds(.4f);
        InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.W));
        yield return new WaitForSeconds(2.2f);
        result.keyboardMetres=Vector3.Distance(pos,car.transform.position);result.keyboardSpeed=car.Speed;
        var axles=car.GetComponentsInChildren<WheelCollider>();
        int powered=0,steeredPowered=0;
        foreach(var wheel in axles){
            if(Mathf.Abs(wheel.motorTorque)<=1)continue;
            powered++;if(wheel.transform.localPosition.z>0)steeredPowered++;
        }
        result.rearWheelDrive=powered==2&&steeredPowered==0;
        InputSystem.QueueStateEvent(keyboard,new KeyboardState());
        InputSystem.QueueStateEvent(gamepad,new GamepadState{rightTrigger=.65f,leftStick=new Vector2(.42f,0)});
        yield return new WaitForSeconds(.32f);
        result.gamepadSteer=car.SteerAngle;result.padActive=car.PadActive;result.padSpeed=car.Speed;
        InputSystem.QueueStateEvent(gamepad,new GamepadState{leftTrigger=1});
        yield return new WaitForSeconds(3.8f);
        result.reverse=car.Reverse;result.reverseSpeed=car.SignedSpeed;
        InputSystem.QueueStateEvent(gamepad,new GamepadState().WithButton(GamepadButton.North));
        yield return null;yield return null;
        InputSystem.QueueStateEvent(gamepad,new GamepadState());
        yield return new WaitForSeconds(.55f);
        result.repairs=car.Repairs;
        Vector3 origin=car.transform.position+Vector3.up*.76f;
        RaycastHit wall=default;
        for(int i=0;i<90;i++){
            Vector3 direction=Quaternion.Euler(0,i*4,0)*Vector3.forward;
            if(Physics.Raycast(origin,direction,out var hit,38,Physics.DefaultRaycastLayers)
               && hit.collider.name.StartsWith("Buildings") && Mathf.Abs(hit.normal.y)<.05f && hit.distance>4.5f)
            {
                if(!ClearImpactLane(hit,session))continue;
                wall=hit;break;
            }
        }
        if(wall.collider!=null){
            result.wall=wall.collider.name;
            Debug.Log($"Impact check targeting {result.wall} at {wall.point} along normal {wall.normal}");
            Vector3 n=wall.normal.normalized,tan=Vector3.Cross(Vector3.up,n).normalized;
            void Launch(bool glance){
                car.Repair();
                Vector3 heading=glance?(tan*.984f-n*.18f).normalized:-n;
                Vector3 at=wall.point+n*(glance?1.75f:6.0f)-(glance?tan*2.5f:Vector3.zero);
                at.y=session.Map.ground.Height(at.x,at.z)+.21f;
                car.transform.SetPositionAndRotation(at,Quaternion.LookRotation(heading));
                car.Body.position=at;car.Body.rotation=car.transform.rotation;car.Body.angularVelocity=Vector3.zero;car.Body.linearVelocity=heading*17;
                Physics.SyncTransforms();
            }
            witness.buildingHits=0;Launch(true);yield return new WaitForSeconds(.34f);result.glanceLoss=100-car.Condition;result.glanceContacts=witness.buildingHits;
            witness.buildingHits=0;Launch(false);yield return new WaitForSeconds(.52f);result.headOnLoss=100-car.Condition;result.headOnContacts=witness.buildingHits;
            Debug.Log($"Head-on check ended at {car.Body.position}, velocity {car.Body.linearVelocity}, condition {car.Condition}, contact {witness.lastCollider}");
        }
        var repairPosition=car.Body.position;var repairRotation=car.Body.rotation;var repairVelocity=car.Body.linearVelocity;
        car.Repair();
        result.repairedInPlace=car.Condition==100&&car.Body.position==repairPosition&&car.Body.rotation==repairRotation&&car.Body.linearVelocity==repairVelocity;
        InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.M));
        float animationBy=Time.realtimeSinceStartup+.65f;
        var hud=session.GetComponent<DriveHud>();
        while(Time.realtimeSinceStartup<animationBy){
            yield return null;
            if(hud.MapExpansion>0&&hud.MapExpansion<1)result.mapExpanded=true;
            if(hud.MapExpansion>=1)break;
        }
        result.mapOpened=car.MapOpen&&!car.Paused;
        float clock=Time.time;
        InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.Equals));
        yield return new WaitForSecondsRealtime(.30f);
        result.mapLive=Time.time-clock>.10f&&hud.MapZoom>1.1f;
        InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.RightArrow));
        yield return new WaitForSecondsRealtime(.12f);
        result.mapPan=!hud.FollowingCar;
        InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.F));
        yield return null;yield return null;
        result.mapFollow=hud.FollowingCar;
        InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.P));yield return null;yield return null;
        result.pinPlaced=hud.HasWaypoint;
        ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Atlas.png"));
        InputSystem.QueueStateEvent(keyboard,new KeyboardState());yield return null;yield return null;
        InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.M));yield return null;yield return null;
        result.mapClosed=!car.MapOpen&&!car.Paused;
        InputSystem.QueueStateEvent(keyboard,new KeyboardState());
        var heldMouse=new MouseState().WithButton(MouseButton.Right);
        InputSystem.QueueStateEvent(mouse,heldMouse);yield return null;yield return null;
        heldMouse.delta=new Vector2(155,-60);InputSystem.QueueStateEvent(mouse,heldMouse);
        yield return null;yield return null;
        result.mouseLook=car.LookYaw>10&&car.LookPitch>3;
        InputSystem.QueueStateEvent(mouse,new MouseState());yield return new WaitForSeconds(.65f);
        result.recentered=Mathf.Abs(car.LookYaw)<1;
        for(int kind=0;kind<2;kind++){
            bool lamp=kind==0;
            var pole=FindApproachablePole(session,lamp,out var heading);
            if(!pole)continue;
            LaunchAtPole(car,pole,heading,2.9f);
            yield return new WaitForSeconds(.65f);
            bool stayedUp=!pole.Fallen;
            LaunchAtPole(car,pole,heading,pole.Threshold+4);
            yield return new WaitForSeconds(1.5f);
            bool fell=stayedUp&&pole.Fallen&&Vector3.Angle(pole.transform.up,Vector3.up)>20;
            Debug.Log($"Fixture check {pole.index}, base {pole.Base}, upright after bump {stayedUp}, released {pole.Fallen}, tilt {Vector3.Angle(pole.transform.up,Vector3.up):0.0}, car {car.Body.position}");
            if(lamp)result.lampFell=fell;else result.signFell=fell;
        }
        car.Repair();
        if(wall.collider!=null){
            car.SetImmunity(true);car.SuperSpeed=true;car.SuperHandling=true;
            var n=wall.normal.normalized;var at=wall.point+n*6;at.y=session.Map.ground.Height(at.x,at.z)+.21f;
            car.Body.position=at;car.Body.rotation=Quaternion.LookRotation(-n);car.Body.linearVelocity=-n*17;
            yield return new WaitForSeconds(.55f);result.immune=car.Condition==100;
        }
        session.Extras.SetNight(true);session.Extras.SetRamps(true);car.SwitchCamera();
        result.cockpit=car.ViewName=="Cockpit"&&car.transform.Find("Driver cockpit").gameObject.activeSelf;
        result.lit=session.Extras.Headlights&&session.Extras.Night&&session.Map.lamps.Length>0;
        var ramp=session.Map.ramps[0];var q=Quaternion.Euler(0,ramp.yaw,0);
        var runUp=new Vector3(ramp.x,-.095f,ramp.z)-q*Vector3.forward*12;
        runUp.y+=session.Map.ground.Height(runUp.x,runUp.z);
        car.Body.position=runUp;car.Body.rotation=q;car.transform.SetPositionAndRotation(runUp,q);
        car.Body.angularVelocity=Vector3.zero;car.Body.linearVelocity=q*Vector3.forward*22;
        Physics.SyncTransforms();float finish=Time.time+2.5f;
        while(Time.time<finish){
            if(car.Grounded==0)result.jumpHeight=Mathf.Max(result.jumpHeight,car.Body.position.y-session.Map.ground.Height(car.Body.position.x,car.Body.position.z));
            yield return new WaitForFixedUpdate();
        }
        result.passed=result.mapLive&&result.mapPan&&result.mapFollow&&result.repairedInPlace&&result.rearWheelDrive&&result.mapOpened&&result.mapClosed&&result.mouseLook&&result.recentered&&result.lampFell&&result.signFell&&result.immune&&result.cockpit&&result.lit&&result.jumpHeight>1.4f&&result.glanceContacts>0&&result.headOnContacts>0&&result.grounded==4&&result.keyboardMetres>3&&result.keyboardSpeed>2&&result.gamepadSteer>2&&result.padActive&&result.padSpeed>result.keyboardSpeed&&result.reverse&&result.reverseSpeed<-.1f&&result.repairs>0&&result.headOnLoss>12&&result.headOnLoss>result.glanceLoss+8;
        session.Extras.SetHeadlights(false);
        session.ChangeMap(1,session.Visit+1);
        while(!session.Ready)yield return null;
        result.passed&=result.pinPlaced&&!hud.HasWaypoint&&!session.Extras.Headlights&&session.Extras.Night;
        car.Pause(true);ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Drive-menu.png"));
        yield return new WaitForSecondsRealtime(.12f);car.Pause(false);
        session.Extras.SetNight(false);
        while(car.View!=0)car.SwitchCamera();
        yield return new WaitForSeconds(.25f);
        ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Frederick.png"));
        session.Extras.SetRamps(true);
        var market=session.Map.ramps[session.Map.ramps.Length-1];var along=Quaternion.Euler(0,market.yaw,0);
        var deck=new Vector3(market.x,-.095f,market.z);
        result.marketApproach=Vector2.Distance(new Vector2(market.x,market.z),new Vector2(session.Map.spawn[0],session.Map.spawn[1]));
        var approach=deck-along*Vector3.forward*12;
        approach.y+=session.Map.ground.Height(approach.x,approach.z);
        car.Body.position=approach;car.Body.rotation=along;car.transform.SetPositionAndRotation(approach,along);
        car.Body.angularVelocity=Vector3.zero;car.Body.linearVelocity=along*Vector3.forward*22;Physics.SyncTransforms();
        finish=Time.time+2;
        while(Time.time<finish){if(car.Grounded==0)result.marketJump=Mathf.Max(result.marketJump,car.Body.position.y-session.Map.ground.Height(car.Body.position.x,car.Body.position.z));yield return new WaitForFixedUpdate();}
        result.passed&=result.mapExpanded&&session.Map.ramps.Length==4&&result.marketApproach>25&&result.marketApproach<90&&result.marketJump>1.4f;
        File.WriteAllText(Path.Combine(folder,"driving-check.json"),JsonUtility.ToJson(result,true));
        Debug.Log("DRIVING CHECK "+JsonUtility.ToJson(result));
        Application.Quit(result.passed?0:2);
    }
    static bool ClearImpactLane(RaycastHit wall,DistrictSession session){
        // Check the full bumper and glancing approach. A single ray can pick the edge of a doorway.
        Vector3 normal=wall.normal,tangent=Vector3.Cross(Vector3.up,normal).normalized;
        Vector3 face=wall.point;
        face.y=session.Map.ground.Height(face.x,face.z)+.85f;
        // The head-on launch starts six metres from the wall. Check its swept
        // body volume so the test cannot place the coupe inside a bench or bus stop.
        Vector3 center=face+normal*4.1f;
        center.y=session.Map.ground.Height(center.x,center.z)+.90f;
        var rotation=Quaternion.LookRotation(-normal);
        foreach(var collider in Physics.OverlapBox(center,new Vector3(1.03f,.53f,4.32f),rotation,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore)){
            if(collider!=wall.collider&&collider.attachedRigidbody!=session.Car.Body)return false;
        }
        foreach(float side in new[]{-2.7f,0,2.7f}){
            Vector3 start=face+tangent*side+normal*7.8f;
            if(!Physics.Raycast(start,-normal,out var hit,8.2f,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore)
                ||hit.collider!=wall.collider||Vector3.Dot(hit.normal,normal)<.985f||Mathf.Abs(hit.distance-7.8f)>.20f)return false;
        }
        return true;
    }
    public static BreakawayPole FindApproachablePole(DistrictSession session,bool lamp,out Vector3 heading){
        var candidates=(BreakawayPole[])session.Fixtures.poles.Clone();
        Vector3 start=new(session.Map.spawn[0],0,session.Map.spawn[1]);
        Array.Sort(candidates,(a,b)=>(a.Base-start).sqrMagnitude.CompareTo((b.Base-start).sqrMagnitude));
        foreach(var pole in candidates){
            if(pole.lamp!=lamp||pole.Fallen)continue;
            if(Mathf.Abs(pole.Base.x)>session.Map.halfX-12||Mathf.Abs(pole.Base.z)>session.Map.halfZ-12)continue;
            for(int i=0;i<8;i++){
                heading=Quaternion.Euler(0,i*45,0)*Vector3.forward;
                Vector3 center=pole.Base-heading*3.9f+Vector3.up*.88f;
                if(Physics.CheckBox(center,new Vector3(.95f,.44f,3.5f),Quaternion.LookRotation(heading),1,QueryTriggerInteraction.Ignore))continue;
                if(Physics.CheckSphere(pole.Base+heading*2.2f+Vector3.up*2.5f,1.8f,1,QueryTriggerInteraction.Ignore))continue;
                return pole;
            }
        }
        heading=default;return null;
    }
    public static void LaunchAtPole(DriveCar car,BreakawayPole pole,Vector3 heading,float speed){
        Vector3 p=pole.Base-heading*3.6f;var rotation=Quaternion.LookRotation(heading);
        car.transform.SetPositionAndRotation(p,rotation);car.Body.position=p;car.Body.rotation=rotation;
        car.Body.angularVelocity=Vector3.zero;car.Body.linearVelocity=heading*speed;Physics.SyncTransforms();
    }
    [Serializable] class Result
    {
        public bool passed,padActive,reverse,immune,cockpit,lit;public float jumpHeight;
        public bool mapLive,mapPan,mapFollow,repairedInPlace,rearWheelDrive,mapOpened,mapClosed,mouseLook,recentered,lampFell,signFell;
        public bool mapExpanded,pinPlaced;
        public float marketJump,marketApproach;
        public int grounded,repairs,glanceContacts,headOnContacts;
        public float keyboardMetres,keyboardSpeed,gamepadSteer,padSpeed,reverseSpeed,glanceLoss,headOnLoss;
        public string wall;
    }
}

public class DriveContactWitness : MonoBehaviour
{
    public int buildingHits;
    public string lastCollider;
    void OnCollisionEnter(Collision contact)
    {
        lastCollider=contact.collider.name;
        if(lastCollider.StartsWith("Buildings"))buildingHits++;
    }
}

