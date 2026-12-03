using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;

// oneway is +1 along the points, -1 against them, and 0 for two-way or unrecorded roads.
[Serializable] public class StreetLine {public string name;public float widthMetres;public Vector2[] points;public int oneway;}
[Serializable] public class StreetSign {public float x,z,yaw;public string a,b;}
[Serializable] public class HeightGrid {
    public int x,z,step,cols,rows;
    public float datum;
    public float[] values;
    public float Sample(float east,float north){
        float gx=Mathf.Clamp((east-x)/step,0,cols-1), gz=Mathf.Clamp((north-z)/step,0,rows-1);
        int i=Mathf.Min((int)gx,cols-2), j=Mathf.Min((int)gz,rows-2), k=j*cols+i;
        float u=gx-i,w=gz-j,a=values[k],b=values[k+1],c=values[k+cols],d=values[k+cols+1];
        return u>=w?a+u*(b-a)+w*(d-b):a+w*(c-a)+u*(d-c);
    }
}
[Serializable] public class DistrictGround : HeightGrid {
    public HeightGrid regional,local;
    public float Height(float east,float north){
        if(local?.values!=null&&local.step==1&&local.cols>=2&&local.rows>=2&&
           local.values.LongLength==(long)local.cols*local.rows&&
           east>local.x&&east<(float)local.x+local.cols-1&&north>local.z&&north<(float)local.z+local.rows-1)
            return local.Sample(east,north);
        float height=Sample(east,north);
        if(regional?.values==null||regional.values.Length==0)return height;
        float gap=Mathf.Max(Mathf.Max(x-east,east-(x+(cols-1)*step)),Mathf.Max(z-north,north-(z+(rows-1)*step)));
        return gap<=0?height:Mathf.Lerp(height,regional.Sample(east,north),gap/60);
    }
}
[Serializable] public class DistrictPlace {public string osm,name,address,icon;public float x,z;}
[Serializable] public class ShopSign {public float[] printPath;public bool turnPrint;public string tenant,kind;public float x,y,z,nx,nz,w,h,u,v,uw,vh;}
[Serializable] public class StreetObject {public string kind,tile;public bool park;public float x,z,nx,nz;public int[] body,detail;}
[Serializable] public class ParkCircuit {public bool quiet;public float metres;public StreetObject[] stops;}
[Serializable] public class ParkFacility {public string kind,sport;public float x,z;}
[Serializable] public class DistrictLandmark {public string id,name,osm,context;public float x,y,z;}
[Serializable] public sealed class StreetscapeSetting {
    public float waterFraction, brickFraction, typicalHeight;
    public float Waterfront => Mathf.SmoothStep(0,1,Mathf.InverseLerp(.015f,.18f,waterFraction));
    public bool BrickFrontages => brickFraction>=.35f && typicalHeight>0 && typicalHeight<=17;
    [Serializable] class LegacyWalls {public string material;public float heightMetres;}
    [Serializable] class LegacyBuilding {public LegacyWalls architecture;}
    [Serializable] class LegacyDistrict {public LegacyBuilding[] buildings;}

    public static StreetscapeSetting FromExistingArea(string json,DistrictData map,GameObject geometry){
        var setting=new StreetscapeSetting();
        var heights=new System.Collections.Generic.List<float>();int materials=0,bricks=0;
        foreach(var building in JsonUtility.FromJson<LegacyDistrict>(json).buildings??Array.Empty<LegacyBuilding>()){
            var wall=building?.architecture;if(wall==null)continue;
            if(wall.heightMetres>0)heights.Add(wall.heightMetres);
            if(string.IsNullOrEmpty(wall.material))continue;
            materials++;if(wall.material.IndexOf("brick",StringComparison.OrdinalIgnoreCase)>=0)bricks++;
        }
        heights.Sort();if(heights.Count>0)setting.typicalHeight=heights[heights.Count/2];
        setting.brickFraction=bricks/(float)Math.Max(1,materials);
        double water=0;
        foreach(var filter in geometry.GetComponentsInChildren<MeshFilter>()){
            if(!filter.name.StartsWith("Mapped water",StringComparison.Ordinal))continue;
            var mesh=filter.sharedMesh;if(!mesh||!mesh.isReadable)continue;
            var points=mesh.vertices;var indices=mesh.triangles;
            for(int i=0;i+2<indices.Length;i+=3){
                var a=points[indices[i]];var b=points[indices[i+1]];var c=points[indices[i+2]];
                var mid=(a+b+c)/3f;if(Mathf.Abs(mid.x)>map.halfX||Mathf.Abs(mid.z)>map.halfZ)continue;
                water+=Math.Abs((b.x-a.x)*(c.z-a.z)-(c.x-a.x)*(b.z-a.z))*.5;
            }
        }
        setting.waterFraction=Mathf.Clamp01((float)(water/Math.Max(1,4*map.halfX*map.halfZ)));
        return setting;
    }
}
[Serializable] public class DistrictData {public string furnitureTraffic;public string parkingLayout;public CareerStreets.Building[] buildings;public StreetscapeSetting streetscape;public string drivingSide;public CrossingApproaches.Crossing[] curbCrossings;public DistrictLandmark[] landmarks;public bool landmarkWater;public float landmarkWaterY;public ModernCityPlacement[] modernCity,londonRoofs;public bool temperateGrassFinish;public GaiaLandCover gaiaTerrain;public string groundBlend,roadCells;public int roadCols,roadRows;public TownExtent town;[NonSerialized] public DistrictBoundary Boundary;public bool HasTown=>town?.pages!=null&&!string.IsNullOrEmpty(town.name);public float WorldX=>HasTown?town.halfX:halfX;public float WorldZ=>HasTown?town.halfZ:halfZ;public float halfX,halfZ;public string spawnStreet;public float[] spawn,guestSpawn;public StreetLine[] roads;public StreetSign[] signs;public Vector2[] lamps;public RampSite[] ramps;public DistrictGround ground;public DistrictPlace[] places,parks,treeLocations;public StreetObject[] streetObjects,parkStops;public ParkCircuit[] parkCircuits;public ParkFacility[] parkFacilities;public ShopSign[] shopSigns,shopBlades,plaques,civicSigns,facadePhotos;}

public class DistrictSession : MonoBehaviour
{
    public DriveCar Car {get;private set;}
    public CityFeel Feel {get;private set;}
    internal ParkedFleetResources ParkedFleet {get;private set;}
    public DistrictData Map {get;private set;}
    public string Street {get;private set;}="Water Street";
    public byte MapId {get;private set;}
    public uint Visit {get;private set;}
    public DriveLocation Location=>LocationCatalog.All[MapId];
    public string DistrictName=>Location.name;
    public string Region=>Location.region;
    GameObject districtRoot,editorDistrict;
    GeneratedArea activeArea;
    public string AreaError {get; private set;}
    void OnDestroy(){SetGameplayCursor(false);activeArea?.Release();}
    DriveHud hud;
    public Camera lens;
    public DriveGraphics GraphicsOptions {get;private set;}
    internal bool SuperImpactAllowed=>Ready&&GetComponent<DriverCareer>()?.CheatsLocked!=true;
    public DriveExtras Extras {get;private set;}
    public DriveLink Link {get;private set;}
    public PedestrianCrowd Crowd {get;private set;}
    public FootDriver Foot {get;private set;}
    public TownPages Town {get;private set;}
    public StreetTraffic Traffic {get;private set;}
    public ExitScenery Exits {get;private set;}
    public PulseCourse Course {get;private set;}
    public Vector3 PlayerPosition=>Foot&&Foot.Out?Foot.Position:Car.transform.position;
    public float PlayerHeading=>Foot&&Foot.Out?Foot.Heading:Car.transform.eulerAngles.y;
    public StreetFixtures Fixtures {get;private set;}
    public DistrictFurniture Furniture {get;private set;}
    internal bool OpenCareer,OpenCampaign;
    public bool Ready {get;private set;}
    public bool Loading {get;private set;}
    public bool SharedTravel {get;private set;}
    public bool Staged {get;private set;}
    public bool Primed {get;private set;}
    byte previousMap;uint previousVisit;
    public string LoadStage {get;set;}
    public float LoadProgress=>Ready||Primed?1:Staged?.97f:Crowd!=null&&!Crowd.Ready?.35f+.60f*Mathf.Clamp01(Crowd.Spawned/(float)Mathf.Max(1,Crowd.LoadingTarget)):Car!=null?.28f:.09f;
    float nextStreet,camYaw;
    float lookAhead,verticalSpeed,bank,chaseDistance;
    int lastView=-1,lastRepairs=-1;
    void Start()
    {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        if(Array.IndexOf(Environment.GetCommandLineArgs(),"-screen-fullscreen")<0)
            Screen.SetResolution(Display.main.systemWidth,Display.main.systemHeight,FullScreenMode.FullScreenWindow);
#endif
        DriveSound.Load();
        gameObject.AddComponent<DistrictEngineAudio>();
        editorDistrict=GameObject.Find("District");
#if !UNITY_EDITOR
        QualitySettings.vSyncCount=0;Application.targetFrameRate=60;
#endif
        QualitySettings.shadowDistance=85;QualitySettings.shadows=ShadowQuality.All;
        Feel=gameObject.AddComponent<CityFeel>();Feel.Initialize(this);
        Time.fixedDeltaTime=.01666667f;GraphicsOptions=lens.gameObject.AddComponent<DriveGraphics>();GraphicsOptions.session=this;
        Application.runInBackground=true;
        SetGameplayCursor(false);
        var title=gameObject.AddComponent<DriveTitle>();title.Initialize(this);
        if(DriverCareer.Arg("-careerCheck")!=null){int choice=1;string wanted=DriverCareer.Arg("-careerMap");
            if(wanted!=null)for(int i=0;i<LocationCatalog.All.Count;i++)if(LocationCatalog.All[i].name.IndexOf(wanted,StringComparison.OrdinalIgnoreCase)>=0){choice=i;break;}
            Begin(false,(byte)choice);
        }
    }
    public void Begin(bool multiplayer,byte mapId=0)
    {
        if(Loading||Ready)return;
        AreaError=null;MapId=mapId;Loading=true;LoadStage="Loading "+DistrictName;
        StartCoroutine(LoadDrive(multiplayer));
    }
    internal void CheckSavedAreaMutation(DriveLocation area){
        if(!LocationCatalog.IsUserArea(area)||LocationCatalog.ByKey(area.key)<0)
            throw new InvalidOperationException("Choose an area saved on this PC.");
        if(Loading||Ready&&ReferenceEquals(Location,area))
            throw new InvalidOperationException("Leave this area before replacing or deleting it.");
        if(Link&&Link.Active)
            throw new InvalidOperationException("Disconnect multiplayer before replacing or deleting a saved area.");
    }

    internal void DeleteSavedArea(DriveLocation area){
        CheckSavedAreaMutation(area);
        var job=GetComponent<AreaBuildJob>();
        if(job&&job.IsReplacing(area))throw new InvalidOperationException("Cancel this area's rerender before deleting it.");
        var active=Ready?Location:null;
        LocationCatalog.DeleteArea(area);
        if(job)job.ForgetResult(area);
        if(active!=null){
            MapId=(byte)LocationCatalog.ByKey(active.key);
            previousMap=MapId;
        }
    }

    public void ChangeMap(byte id,uint visit,bool joinBarrier=false){
        if(id>=LocationCatalog.All.Count||Loading||!Ready)return;
        previousMap=MapId;previousVisit=Visit;
        SharedTravel=joinBarrier||Link.IsHost&&Link.Connected;Staged=Primed=false;
        MapId=id;Visit=visit;Ready=false;Loading=true;
        LoadStage="Travelling to "+DistrictName;
        Link.ResetWorld();
        Car.CloseMap();Car.Pause(true);Car.enabled=false;Car.Body.isKinematic=true;
        hud.enabled=false;
        gameObject.AddComponent<DriveTitle>().Initialize(this);
        StartCoroutine(LoadDrive(false));
    }
    bool PrepareArea(byte id){
        try{LocationCatalog.All[id].area?.Prepare();return true;}
        catch(Exception ex){AreaError="Could not load area \u00b7 "+ex.Message;Debug.LogWarning(AreaError);if(Link&&Link.IsGuest)Link.Leave(AreaError);return false;}
    }
    static void BindSurface(Material material,string slot,string resource){
        if(material.HasProperty(slot) && !material.GetTexture(slot)){
            var texture=Resources.Load<Texture2D>(resource);
            if(texture)material.SetTexture(slot,texture);
        }
    }
    IEnumerator LoadDrive(bool multiplayer)
    {
        yield return null;
        // Let both peers present the destination before synchronous geometry work.
        if(SharedTravel)yield return new WaitForSecondsRealtime(.12f);
        if(!PrepareArea(MapId)){
            Loading=false;SharedTravel=false;
            if(Car&&hud){if(Link.Connected)Link.Leave(AreaError);MapId=previousMap;Visit=previousVisit;Car.Body.isKinematic=false;Car.enabled=true;Car.Pause(false);hud.enabled=true;Ready=true;}
            yield break;
        }
        bool night=Extras&&Extras.Night,ramps=Extras&&Extras.Ramps;
        bool? headlights=Extras?Extras.HeadlightOverride:null;
        if(districtRoot){districtRoot.SetActive(false);Destroy(districtRoot);}
        Town=null;Extras=null;Crowd=null;Fixtures=null;Foot=null;Traffic=null;
        if(Car){Car.CloseMap();Car.Pause(true);Car.enabled=false;Car.Body.isKinematic=true;}
        yield return null;
        if(activeArea!=Location.area)activeArea?.Release();
        activeArea=Location.area;
        var streetsJson=Location.Load<TextAsset>("Streets").text;
        Map=JsonUtility.FromJson<DistrictData>(streetsJson);
        districtRoot=new GameObject(DistrictName+" drive");
        GameObject geometry;
        if(editorDistrict&&MapId==0){geometry=editorDistrict;editorDistrict=null;}
        else{
            if(editorDistrict){editorDistrict.SetActive(false);Destroy(editorDistrict);editorDistrict=null;}
            if(activeArea!=null)geometry=activeArea.Enter();
            else if(Location.pack){
                var request=Location.pack.LoadAssetAsync<GameObject>("district");yield return request;geometry=Instantiate((GameObject)request.asset);
            }else{
                var request=Resources.LoadAsync<GameObject>(Location.prefix+"District");yield return request;geometry=Instantiate((GameObject)request.asset);
            }
        }
        geometry.transform.SetParent(districtRoot.transform,false);
        ParkedFleetSites.Rebind(geometry,Map);
        ParkedFleet=geometry.GetComponentInChildren<ParkedFleetResources>(true);
        if(ParkedFleet)ParkedFleet.IndexCars(Map);
        if(activeArea!=null&&Map.streetscape==null)Map.streetscape=StreetscapeSetting.FromExistingArea(streetsJson,Map,geometry);
        GraphicsOptions.SetLandmarkBounds(geometry.transform);
        ModernCityPlacement.Build(Map.modernCity,geometry.transform,Rect.MinMaxRect(-Map.halfX,-Map.halfZ,Map.halfX,Map.halfZ));
        var landscape=districtRoot.AddComponent<DistrictLandscape>();
        landscape.Apply(Map,geometry);
        districtRoot.AddComponent<CrossingApproaches>().Build(Map,geometry);
        // Imported district materials can lose external texture references in a player build.
        // Bind each shared surface material once per location, including older map packs.
        var surfaces=new System.Collections.Generic.HashSet<Material>();
        var atlases=new System.Collections.Generic.Dictionary<string,Texture2D>();
        var properties=new MaterialPropertyBlock();
        Material streetSurface=null,foliage=null;
        foreach(var renderer in geometry.GetComponentsInChildren<MeshRenderer>()){
            var material=renderer.sharedMaterial;
            if(!foliage&&material&&material.shader&&material.shader.name=="Borough/Street foliage")foliage=material;
            if(material && surfaces.Add(material) && material.shader && material.shader.name=="Borough/Streetscape"){
                if(!streetSurface)streetSurface=material;
                BindSurface(material,"_BDScans","ScannedSurfaces");
                BindSurface(material,"_BDNormals","SurfaceNormalsRoughness");
                if(material.HasProperty("_BDTurf"))material.SetTexture("_BDTurf",CityAssetSet.Current.turf);
            }
            string label=renderer.name;
            if(label.StartsWith("Lane paint")||label.StartsWith("Crosswalks")||label.StartsWith("Stop lines")){
                renderer.GetPropertyBlock(properties);
                properties.SetFloat("_BDMarking",1);
                renderer.SetPropertyBlock(properties);
            }
            if(material&&material.HasProperty("_BDLegacyRoof")){
                int tile=label.IndexOf(" [",StringComparison.Ordinal);
                string layer=tile<0?label:label.Substring(0,tile);
                if(layer is "Buildings" or "Shaped roofs" or "Surveyed roof planes" or "Tower setbacks" or "Raised building parts" or "Outbuildings"){
                    renderer.GetPropertyBlock(properties);
                    properties.SetFloat("_BDLegacyRoof",1);
                    renderer.SetPropertyBlock(properties);
                }
            }
            int space=label.IndexOf(' ');if(space<0)continue;
            string atlas=label.Substring(0,space);
            if(atlas!="Storefronts"&&atlas!="BuildingPlaques"&&atlas!="CivicSigns")continue;
            if(material && material.mainTexture)continue;
            if(!atlases.TryGetValue(atlas,out var texture)){
                texture=Location.Load<Texture2D>(atlas);
                atlases.Add(atlas,texture);
            }
            if(!texture)continue;
            renderer.GetPropertyBlock(properties);
            properties.SetTexture("_MainTex",texture);
            renderer.SetPropertyBlock(properties);
        }
        var edge=new GameObject("District boundary");
        edge.transform.SetParent(districtRoot.transform,false);
        Map.Boundary=edge.AddComponent<DistrictBoundary>();
        Map.Boundary.Initialize(Map,activeArea);
        if(Map.HasTown){
            Town=districtRoot.AddComponent<TownPages>();Town.Initialize(this,streetSurface);
        }
        var treeWells=new GameObject("Pavement tree wells");
        treeWells.transform.SetParent(districtRoot.transform,false);
        treeWells.AddComponent<PavementTreeWells>().Build(Map,streetSurface);
        districtRoot.AddComponent<FrontagePlanting>().Build(this,streetSurface);
        if(!Car)Car=new GameObject("Player vehicle").AddComponent<DriveCar>();
        Car.Session=this;Car.Feel=Feel;Car.Body.isKinematic=false;
        Vector3 start=new Vector3(Map.spawn[0],Map.ground.Height(Map.spawn[0],Map.spawn[1])+.22f,Map.spawn[1]);var direction=Quaternion.Euler(0,Map.spawn[2],0);
        Physics.SyncTransforms();
        if(!Car.SetSpawn(start,direction,Map,Link&&Link.IsGuest)){
            AreaError="Could not enter "+DistrictName+" \u00b7 two separate road positions are required.";
            if(Link&&Link.Active)Link.Leave(AreaError);
            Car.Body.isKinematic=true;Car.enabled=false;Car.Pause(true);
            SharedTravel=Staged=Primed=false;
            districtRoot.SetActive(false);Destroy(districtRoot);activeArea?.Release();activeArea=null;
            if(hud&&MapId!=previousMap){
                MapId=previousMap;Visit=previousVisit;
                GetComponent<DriveTitle>().ShowDestination(MapId);
                yield return LoadDrive(false);
            }else Loading=false;
            yield break;
        }
        camYaw=Car.transform.eulerAngles.y;
        Car.Body.isKinematic=true;
        Street=DistrictName;nextStreet=0;
        Car.Pause(true);Car.enabled=false;LoadStage="Preparing streets and lighting";
        yield return null;
        Fixtures=new StreetFixtures(this,geometry);
        Furniture=districtRoot.AddComponent<DistrictFurniture>();Furniture.Build(this,geometry);
        Exits=districtRoot.AddComponent<ExitScenery>();if(!Map.HasTown)Exits.Build(Map,streetSurface,foliage);
        districtRoot.AddComponent<StreetBlades>().Build(Map,Fixtures,Location);
        Physics.SyncTransforms();
        districtRoot.AddComponent<OneWaySigns>().Build(this,Furniture);
        Extras=districtRoot.AddComponent<DriveExtras>();Extras.Initialize(this);
        Extras.SetNight(night);if(headlights.HasValue)Extras.SetHeadlights(headlights.Value);Extras.SetRamps(ramps);
        if(!Link){Link=gameObject.AddComponent<DriveLink>();Link.Initialize(this);}
        LoadStage="Loading pedestrian navigation";
        Crowd=districtRoot.AddComponent<PedestrianCrowd>();
        yield return Crowd.Initialize(this);
        Foot=districtRoot.AddComponent<FootDriver>();Foot.Initialize(this);
        Course=MapId==0?districtRoot.AddComponent<PulseCourse>():null;
        if(Course)Course.Build(this);
        Traffic=districtRoot.AddComponent<StreetTraffic>();Traffic.Initialize(this);
        var ambience=GetComponent<DistrictAmbience>();
        if(!ambience)ambience=gameObject.AddComponent<DistrictAmbience>();
        ambience.Enter(this,geometry);
        if(!hud){hud=gameObject.AddComponent<DriveHud>();hud.session=this;}
        hud.LoadMap();Staged=true;
        if(SharedTravel&&Link.IsGuest){
            while(Link.Connected&&Link.CrowdFrames==0)yield return null;
            if(Link.Connected)yield return Crowd.DressArrival(Car.transform.position);
        }
        Primed=true;
        while(SharedTravel&&Link.Connected&&!Link.CanLaunch)yield return null;
        Staged=false;SharedTravel=false;Car.Body.isKinematic=false;hud.enabled=true;
        Ready=true;Loading=false;Car.enabled=true;Car.Pause(false);
        var career=GetComponent<DriverCareer>();if(!career)career=gameObject.AddComponent<DriverCareer>();
        if(OpenCareer){OpenCareer=OpenCampaign=false;career.OpenBoard();}
        hud.Arrived(DistrictName);
        SnapCamera(true);
        if(multiplayer)hud.OpenMultiplayer();
    }
    void Update()
    {
        if(!Ready||Time.time<nextStreet)return;
        nextStreet=Time.time+.24f;
        Vector2 p=new Vector2(PlayerPosition.x,PlayerPosition.z);
        float best=float.PositiveInfinity;Street="Off road";
        foreach(var road in Map.roads)
            for(int j=1;j<road.points.Length;j++){
                var a=road.points[j-1];var delta=road.points[j]-a;
                float along=Mathf.Clamp01(Vector2.Dot(p-a,delta)/Mathf.Max(.001f,delta.sqrMagnitude));
                float dist=(p-a-delta*along).sqrMagnitude;
                float reach=(road.widthMetres>0?road.widthMetres*.5f:4f)+(Foot&&Foot.Out?6f:2.5f);
                if(dist<=reach*reach&&dist<best){best=dist;Street=road.name;}
            }
    }
    static void SetGameplayCursor(bool capture){
        var mode=capture?CursorLockMode.Locked:CursorLockMode.None;
        if(Cursor.lockState!=mode)Cursor.lockState=mode;
        if(Cursor.visible==capture)Cursor.visible=!capture;
    }
    void OnApplicationFocus(bool focused)=>SetGameplayCursor(focused&&Ready&&Car&&!Car.Paused&&!Car.MapOpen&&!DriverCareer.MenuVisible);
    void LateUpdate(){
        SetGameplayCursor(Application.isFocused&&Ready&&Car&&!Car.Paused&&!Car.MapOpen&&!DriverCareer.MenuVisible);
        if(Ready&&!Car.Paused){SnapCamera(false);if(!Car.MapOpen)Feel.Apply(lens);}
    }
    void SnapCamera(bool first)
    {
        if(Foot&&Foot.Out){Foot.CameraPose(lens);lastView=-1;return;}
        float impact=Car.ImpactPitch(Time.deltaTime)*Feel.Strength;
        var tr=Car.transform;
        bool snap=first||lastView!=Car.View||lastRepairs!=Car.Repairs;
        lastView=Car.View;lastRepairs=Car.Repairs;
        if(Car.View==1){
            lens.nearClipPlane=.035f;lens.fieldOfView=67;
            lens.transform.SetPositionAndRotation(tr.TransformPoint(DriverCockpit.Eye(Car.ModelType)),tr.rotation*Quaternion.Euler(3.5f+Car.LookPitch,Car.LookYaw,0));return;
        }
        lens.nearClipPlane=.13f;
        if(Car.View==2){
            lens.transform.SetPositionAndRotation(tr.TransformPoint(new Vector3(0,1.39f,.53f)),tr.rotation*Quaternion.Euler(2.5f+Car.LookPitch,Car.LookYaw,0));
            lens.fieldOfView=73;return;
        }
        float heading=tr.eulerAngles.y;
        camYaw=snap?heading:Mathf.LerpAngle(camYaw,heading,1-Mathf.Exp(-6.5f*Time.deltaTime));
        Quaternion orbit=Quaternion.Euler(0,camYaw+Car.LookYaw,0);
        Vector3 forward=orbit*Vector3.forward;
        Vector3 anchor=tr.position+Vector3.up*1.08f;
        float speed=Car.Speed;
        bool cinema=GraphicsOptions.CinematicChase;
        float ease=snap?1:1-Mathf.Exp(-3.5f*Time.deltaTime);
        float moving=Mathf.InverseLerp(2,19,speed);
        lookAhead=Mathf.Lerp(lookAhead,cinema?Mathf.Clamp(Car.SteerAngle/18,-1,1)*moving*1.7f:0,ease);
        bank=Mathf.Lerp(bank,cinema?Mathf.Clamp(-Car.Body.angularVelocity.y*1.45f,-2,2)*moving:0,ease);
        verticalSpeed=Mathf.Lerp(verticalSpeed,cinema?Mathf.Clamp(Car.Body.linearVelocity.y*.065f,-.24f,.24f):0,ease);
        Vector3 offset=-forward*Mathf.Lerp(6.25f,7.25f,Mathf.InverseLerp(0,30,speed))+Vector3.up*2.57f;
        if(cinema)offset+=Vector3.up*(-.24f-verticalSpeed);
        offset=Quaternion.AngleAxis(Car.LookPitch,orbit*Vector3.right)*offset;
        offset+=orbit*Vector3.left*.72f;
        float clearance=offset.magnitude;
        Vector3 direction=offset/clearance;
        if(Physics.SphereCast(anchor,.23f,direction,out var hit,clearance,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore))
            clearance=Mathf.Max(.03f,hit.distance-.13f);
        chaseDistance=snap||clearance<chaseDistance?clearance:Mathf.Lerp(chaseDistance,clearance,1-Mathf.Exp(-4.5f*Time.deltaTime));
        Vector3 pos=anchor+direction*chaseDistance;
        lens.transform.position=pos;
        Vector3 aim=anchor+forward*(cinema?6.0f:4.5f)+Vector3.up*(cinema?.53f:.32f);
        aim+=Vector3.Cross(Vector3.up,forward)*lookAhead;
        lens.transform.rotation=Quaternion.LookRotation(aim-pos,Vector3.up)*Quaternion.Euler(cinema?impact:0,0,bank);
        lens.fieldOfView=Mathf.Lerp(61,69,Mathf.InverseLerp(4,34,speed));
    }
}






