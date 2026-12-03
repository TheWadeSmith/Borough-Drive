using UnityEngine;

// Built-in pipeline image effect; the HUD is drawn after this camera pass.
[RequireComponent(typeof(Camera))]
public class DriveGraphics : MonoBehaviour
{
    const string Prefix="Borough.Graphics.2.";
    public static readonly string[] Names={"Quality preset","Color grade","Depth of field","Vignette","Sun rays","Bloom","Shadows","Crowd draw distance","Chase camera","Driving HUD","Chromatic aberration","Material style"};
    static readonly string[][] Choices={
        new[]{"Performance","Balanced","High"},
        new[]{"Neutral","City film","Golden hour"},
        new[]{"Off","Subtle","Cinematic"},
        new[]{"Off","Subtle","Medium"},
        new[]{"Off","Subtle","Strong"},
        new[]{"Off","Subtle","Medium"},
        new[]{"Off","Soft","High"},
        new[]{"75 m","115 m","160 m"},
        new[]{"Classic","Cinematic"},
        new[]{"Full","Instruments","Clean"},
        new[]{"Off","Subtle","Medium"},new[]{"Natural","Classic"}};
    readonly int[] options={1,1,1,1,1,1,1,1,1,0,1,0};
    Camera lens;Material material;
    float focus=40,nextFocus;
    public float CrowdDistance=>options[7]==0?75:options[7]==1?115:160;
    public bool CinematicChase=>options[8]==1;
    public int HudMode=>options[9];
    public string Value(int row){
        if(row==0){
            int preset=options[0];
            for(int i=1;i<=7;i++)if(options[i]!=PresetValue(preset,i))return Choices[0][preset]+" · custom";
            if(options[10]!=(preset==0?0:1))return Choices[0][preset]+" · custom";
        }
        return Choices[row][options[row]];
    }
    static int PresetValue(int preset,int row)=>row==1?1:row>=6?preset:preset==0?0:1;
    public int Option(int row)=>options[row];
    void Awake(){
        lens=GetComponent<Camera>();
        // Earlier optional location bundles carry a shader that reads the global atlases.
        Shader.SetGlobalTexture("_BDScans",Resources.Load<Texture2D>("ScannedSurfaces"));
        Shader.SetGlobalTexture("_BDNormals",Resources.Load<Texture2D>("SurfaceNormalsRoughness"));
        Shader.SetGlobalTexture("_BDTurf",CityAssetSet.Current.turf);
        var shader=Resources.Load<Shader>("CityFilm");
        if(shader&&shader.isSupported)material=new Material(shader){hideFlags=HideFlags.DontSave};
        for(int i=0;i<options.Length;i++)options[i]=Mathf.Clamp(PlayerPrefs.GetInt(Prefix+i,options[i]),0,Choices[i].Length-1);
        Apply();
    }
    public void Set(int row,int value,bool persist=true){
        options[row]=(value+Choices[row].Length)%Choices[row].Length;
        if(row==0){
            for(int i=1;i<=7;i++)options[i]=PresetValue(options[0],i);
            options[10]=options[0]==0?0:1;
        }
        if(persist){for(int i=0;i<options.Length;i++)PlayerPrefs.SetInt(Prefix+i,options[i]);PlayerPrefs.Save();}
        Apply();
    }
    public void Cycle(int row,int step=1)=>Set(row,options[row]+step);
    void Apply(){
        Shader.SetGlobalFloat("_BDClassic",options[11]);
        Shader.SetGlobalFloat("_BDNatural",1-options[11]);
        QualitySettings.antiAliasing=options[0]==0?0:options[0]==1?2:4;
        QualitySettings.shadows=options[6]==0?ShadowQuality.Disable:ShadowQuality.All;
        QualitySettings.shadowResolution=options[6]==2?ShadowResolution.VeryHigh:ShadowResolution.Medium;
        QualitySettings.shadowDistance=options[6]==2?160:98;QualitySettings.shadowCascades=options[6]==2?4:2;
        lens.allowHDR=true;lens.allowMSAA=options[0]!=0;
        lens.depthTextureMode=material?DepthTextureMode.Depth:DepthTextureMode.None;
    }
    void LateUpdate(){
        if(Time.unscaledTime<nextFocus||options[2]==0)return;nextFocus=Time.unscaledTime+.12f;
        var ray=lens.ViewportPointToRay(new Vector3(.50f,.55f,0));
        float target=Physics.Raycast(ray,out var hit,140,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore)?Mathf.Clamp(hit.distance,22,84):58;
        focus=Mathf.Lerp(focus,target,.18f);
    }
    public DistrictSession session;
    float gameplayClip;
    void OnPreCull(){
        ShopWindowLights.Refresh(lens,options[0]);
        StreetRoofCover.Refresh(lens);
        var sites=session?.Map?.landmarks;
        if(sites==null || sites.Length==0 || gameplayClip>0)return;
        gameplayClip=lens.farClipPlane;
        // Extend only the render pass. Physics and the driving camera keep their normal ranges.
        lens.farClipPlane=Mathf.Max(gameplayClip,10000);
    }
    void OnPostRender(){
        if(gameplayClip<=0)return;
        lens.farClipPlane=gameplayClip;gameplayClip=0;
    }
    readonly System.Collections.Generic.List<Bounds> landmarkBounds=new();
    internal bool LandmarkAt(Vector2 site,float padding){
        foreach(var bounds in landmarkBounds){
            if(site.x>=bounds.min.x-padding&&site.x<=bounds.max.x+padding&&
               site.y>=bounds.min.z-padding&&site.y<=bounds.max.z+padding)return true;
        }
        return false;
    }
    internal void SetLandmarkBounds(Transform geometry){
        landmarkBounds.Clear();
        const int maximum=32;
        var minima=new Vector4[maximum];
        var maxima=new Vector4[maximum];
        int count=0;
        foreach(Transform child in geometry){
            bool backdrop=child.name.StartsWith("Surveyed skyline ",System.StringComparison.Ordinal);
            if(!backdrop&&!child.name.StartsWith("Landmark ",System.StringComparison.Ordinal))continue;
            if(!child.TryGetComponent<MeshRenderer>(out var renderer))continue;
            var bounds=renderer.bounds;
            if(!backdrop)landmarkBounds.Add(bounds);
            if(count==maximum)continue;
            bounds.Expand(3f);
            Vector3 minimum=bounds.min;
            minima[count]=new Vector4(minimum.x,minimum.y,minimum.z,backdrop?1:0);
            maxima[count]=bounds.max;
            count++;
        }
        if(!material)return;
        material.SetInt("_LandmarkCount",count);
        material.SetVectorArray("_LandmarkMin",minima);
        material.SetVectorArray("_LandmarkMax",maxima);
    }
    readonly GlassPanel menuGlass=new GlassPanel(),careerGlass=new GlassPanel();
    public Texture CareerBackdrop=>careerGlass.Backdrop;
    DriverCareer career;
    float nextGlass;
    Rect previousGlassArea;
    public Texture MenuBackdrop=>menuGlass.Backdrop;
    void OnRenderImage(RenderTexture src,RenderTexture dst){
        if(session&&session.Ready&&session.Car.Paused){
            float uiScale=Mathf.Max(.35f,Mathf.Min(src.width/1440f,src.height/810f));
            float w=src.width/uiScale,h=src.height/uiScale;
            Rect pane=DriveHud.PauseRect(w,h);
            menuGlass.Capture(src,GlassPanel.Fraction(pane,w,h),w/h,pane.size,24);
        }
        if(session&&session.Ready&&!session.Car.MapOpen&&(!session.Car.Paused||DriverCareer.MenuVisible)){
            if(!career)career=session.GetComponent<DriverCareer>();
            if(career&&(DriverCareer.MenuVisible||HudMode<2&&(career.Active||career.HasDirections))){
                float scale=Mathf.Min(src.width/1440f,src.height/810f);
                float w=src.width/scale,h=src.height/scale;
                Rect pane=DriverCareer.MenuVisible?new Rect(0,0,DriverCareer.SheetWidth,h):career.DrivingPane(h);
                Rect area=GlassPanel.Fraction(pane,w,h);
                if(area!=previousGlassArea||Time.unscaledTime>=nextGlass){
                    careerGlass.Capture(src,area,w/h,pane.size,DriverCareer.MenuVisible?0:8);
                    previousGlassArea=area;nextGlass=Time.unscaledTime+.05f;
                }
            }
        }
        if(!material){Graphics.Blit(src,dst);return;}
        bool night=Shader.GetGlobalFloat("_BDNight")>.5f;
        var sun=RenderSettings.sun;
        Vector3 sunlight=sun?-sun.transform.forward:Vector3.up;
        Shader.SetGlobalVector("_BDSunDirection",sunlight);
        Vector3 screen=lens.WorldToViewportPoint(lens.transform.position+sunlight*200);
        float shafts=!night&&screen.z>0&&screen.x>-.38f&&screen.x<1.38f&&screen.y>-.3f&&screen.y<1.36f?options[4]:0;
        material.SetVector("_Parameters",new Vector4(options[1],options[2],options[3],options[5]));
        material.SetVector("_SunScreen",new Vector4(screen.x,screen.y,shafts,night?1:0));
        material.SetVector("_Look",new Vector4(focus,options[0],(float)src.width/src.height,src.height/900f));
        material.SetFloat("_Fringing",options[10]);
        var map=session?session.Map:null;
        material.SetVector("_MappedWater",new Vector4(map!=null&&map.landmarkWater?1:0,map?.landmarkWaterY??0,0,0));

        if(map!=null){
            float band=Mathf.Clamp(Mathf.Min(map.WorldX,map.WorldZ)*.13f,16,65);
            var boundary=map.Boundary?map.Boundary.DistanceField:null;
            material.SetTexture("_BoundaryDistance",boundary?boundary:Texture2D.whiteTexture);
            bool flying=session.Foot&&session.Foot.Mode==DriverMode.Flying;
            material.SetVector("_MapEdge",new Vector4(map.WorldX,map.WorldZ,band,flying?-1:boundary?2:1));
            var exits=session.Exits;
            material.SetInt("_ExitCount",exits?exits.Count:0);
            if(exits&&exits.Count>0)material.SetVectorArray("_Exits",exits.Portals);
            float extent=Mathf.Tan(lens.fieldOfView*.5f*Mathf.Deg2Rad);
            material.SetVector("_ViewRight",lens.transform.right*extent*lens.aspect);
            material.SetVector("_ViewUp",lens.transform.up*extent);
            material.SetVector("_ViewForward",lens.transform.forward);
            material.SetVector("_EyeWorld",lens.transform.position);
        }else material.SetVector("_MapEdge",Vector4.zero);
        RenderTexture low=null,blur=null;
        try{
            if(options[5]>0||shafts>0){
                int w=Mathf.Max(8,src.width/4),h=Mathf.Max(8,src.height/4);
                low=RenderTexture.GetTemporary(w,h,0,RenderTextureFormat.ARGB32);
                blur=RenderTexture.GetTemporary(w,h,0,RenderTextureFormat.ARGB32);
                low.filterMode=blur.filterMode=FilterMode.Bilinear;low.wrapMode=blur.wrapMode=TextureWrapMode.Clamp;
                Graphics.Blit(src,low,material,0);
                material.SetVector("_BlurAxis",new Vector4(1f/w,0,0,0));Graphics.Blit(low,blur,material,1);
                material.SetVector("_BlurAxis",new Vector4(0,1f/h,0,0));Graphics.Blit(blur,low,material,1);
                material.SetTexture("_LightBuffer",low);
            }else material.SetTexture("_LightBuffer",Texture2D.blackTexture);
            Graphics.Blit(src,dst,material,2);
        }finally{if(blur)RenderTexture.ReleaseTemporary(blur);if(low)RenderTexture.ReleaseTemporary(low);}
    }
    void OnDestroy(){ShopWindowLights.Clear();StreetRoofCover.Clear(true);menuGlass.Dispose();careerGlass.Dispose();if(material)Destroy(material);}
}
