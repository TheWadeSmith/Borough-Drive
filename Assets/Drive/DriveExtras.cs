using UnityEngine;
using UnityEngine.InputSystem;
using System.Collections.Generic;

[System.Serializable] public class RampSite {public string street;public float x,z,yaw;}

public class DriveExtras : MonoBehaviour
{
    public bool Night {get;private set;}
    public bool Ramps {get;private set;}
    internal bool? HeadlightOverride {get;private set;}
    public bool Headlights=>HeadlightOverride??Night;
    public float LastJump {get;private set;}
    public float JumpNotice {get;private set;}=-100;
    DistrictSession session;GameObject rampRoot;
    readonly List<Mesh> rampMeshes=new();
    Material steel,paint;
    Light sun;Quaternion dayRotation;Color dayLight,dayAmbient;
    Cubemap dayProbe,nightProbe;
    void ApplyProbe(){
        var probe=Night?nightProbe:dayProbe;
        Shader.SetGlobalTexture("_BDStreetProbe",probe);
        Shader.SetGlobalFloat("_BDProbeWeight",probe?1:0);
        Shader.SetGlobalVector("_BDSunDirection",-sun.transform.forward);
    }
    readonly Vector4[] lamps=new Vector4[8],headPositions=new Vector4[4],headDirections=new Vector4[4];
    readonly Vector4[] trafficHeadPositions=new Vector4[4],trafficHeadDirections=new Vector4[4];
    readonly Vector4[] vehicleCenters=new Vector4[2],vehicleAxes=new Vector4[2],vehicleDents=new Vector4[2];
    readonly float[] nearest=new float[8];
    Light[] fixtures;
    StreetLampField lampField;
    readonly Light[] beams=new Light[2];
    float nextLampUpdate,airTime;Vector3 liftOff;
    readonly Vector3 moon=new Vector3(.60f,.31f,.72f).normalized;
    public void Initialize(DistrictSession owner){
        session=owner;sun=RenderSettings.sun;
        VehicleStreetReflection.Attach(gameObject,owner.lens);
        bool london=DistrictLandscape.IsLondon(owner);
        var setting=owner.Map.streetscape;
        float water=setting!=null?setting.Waterfront:(owner.Location.id=="manhattan"?1f:0f);
        dayRotation=Quaternion.Euler(london?33:Mathf.Lerp(30,26,water),-139,0);
        dayLight=london?new Color(.99f,.955f,.89f):new Color(1,.925f,.81f);
        dayAmbient=london?new Color(.72f,.76f,.80f):new Color(.70f,.75f,.80f);
        Shader.SetGlobalFloat("_BDMaritime",london?.86f:Mathf.Lerp(.21f,.54f,water));
        Shader.SetGlobalFloat("_BDAirDensity",london?.0084f:Mathf.Lerp(.0060f,.0074f,water));
        sun.transform.rotation=dayRotation;sun.color=dayLight;sun.intensity=1.05f;sun.shadowStrength=london?.62f:.73f;RenderSettings.ambientLight=dayAmbient;
        dayProbe=Resources.Load<Cubemap>("WaterStreetDay");nightProbe=Resources.Load<Cubemap>("WaterStreetNight");ApplyProbe();
        Shader.SetGlobalFloat("_BDNight",0);Shader.SetGlobalVector("_BDMoon",moon);
        rampRoot=new GameObject("Optional street ramps");rampRoot.transform.SetParent(transform,false);rampRoot.SetActive(false);
        steel=NewMat("Ramp steel",new Color(.25f,.30f,.31f));paint=NewMat("Ramp stripes",new Color(.98f,.67f,.24f));
        foreach(var site in session.Map.ramps)MakeRamp(site,steel,paint);
        fixtures=new Light[session.Map.lamps.Length];
        lampField=new StreetLampField(session.Map.lamps,session.Map.ground);
        for(int i=0;i<fixtures.Length;i++){
            var site=session.Map.lamps[i];
            var l=new GameObject("Streetlight pool").AddComponent<Light>();l.transform.SetParent(transform);l.type=LightType.Point;l.color=new Color(1,.73f,.44f);l.range=19;l.intensity=2.1f;l.enabled=false;fixtures[i]=l;
            l.transform.position=new Vector3(site.x,session.Map.ground.Height(site.x,site.y)+5.94f,site.y);
        }
        for(int i=0;i<2;i++){
            var l=new GameObject("Low beam").AddComponent<Light>();l.transform.SetParent(session.Car.transform,false);
            l.type=LightType.Spot;l.spotAngle=48;l.innerSpotAngle=21;l.range=60;l.color=new Color(1,.93f,.76f);l.intensity=2.2f;l.enabled=false;beams[i]=l;
        }
        UpdateLampUniforms();UpdateHeadUniforms();
    }
    static Material NewMat(string name,Color c)=>new Material(Resources.Load<Shader>("Enamel")){name=name,color=c};
    void MakeRamp(RampSite site,Material steel,Material paint){
        var go=new GameObject("Jump ramp • "+site.street);go.transform.SetParent(rampRoot.transform,false);
        var heading=Quaternion.Euler(0,site.yaw,0)*Vector3.forward;
        var ground=session.Map.ground;
        float toe=ground.Height(site.x-heading.x*5.1f,site.z-heading.z*5.1f);
        float end=ground.Height(site.x+heading.x*5.1f,site.z+heading.z*5.1f);
        heading.y=(end-toe)/10.2f;
        go.transform.SetPositionAndRotation(new Vector3(site.x,(toe+end)*.5f-.023f,site.z),Quaternion.LookRotation(heading));
        // Closed wedge, flush toe and a single planar take-off surface.
        const float w=1.46f,half=5.1f,h=2.18f;
        Vector3 a=new(-w,0,-half),b=new(w,0,-half),c=new(-w,h,half),d=new(w,h,half),e=new(-w,0,half),f=new(w,0,half);
        var v=new[]{a,c,d,b, e,f,d,c, a,e,c, b,d,f, a,b,f,e};
        var tri=new[]{0,1,2,0,2,3,4,5,6,4,6,7,8,9,10,11,12,13,14,15,16,14,16,17};
        var mesh=new Mesh{name="Steel jump wedge",vertices=v,triangles=tri};mesh.RecalculateNormals();mesh.RecalculateBounds();
        rampMeshes.Add(mesh);
        go.AddComponent<MeshFilter>().sharedMesh=mesh;go.AddComponent<MeshRenderer>().sharedMaterial=steel;
        go.AddComponent<MeshCollider>().sharedMesh=mesh;
        void Bar(string name,Vector3 from,Vector3 to,float width){
            var tr=GameObject.CreatePrimitive(PrimitiveType.Cube).transform;Destroy(tr.GetComponent<Collider>());tr.name=name;tr.SetParent(go.transform,false);
            tr.localPosition=(from+to)*.5f;tr.localRotation=Quaternion.LookRotation(to-from,Vector3.up);tr.localScale=new Vector3(width,.029f,(to-from).magnitude);
            tr.GetComponent<Renderer>().sharedMaterial=paint;
        }
        var kit=CityAssetSet.Current;
        var cone=kit.trafficCone;
        if(cone){
            float scale=.68f/cone.bounds.size.y;
            foreach(float x in new[]{-1.76f,1.76f}){
                var marker=new GameObject("Ramp approach cone");
                marker.transform.SetParent(go.transform,false);
                marker.transform.localScale=Vector3.one*scale;
                marker.transform.localPosition=new Vector3(x,-cone.bounds.min.y*scale,-half-.38f);
                marker.AddComponent<MeshFilter>().sharedMesh=cone;
                marker.AddComponent<MeshRenderer>().sharedMaterial=kit.streetAtlas;
            }
        }
        float Y(float z)=>(z+half)*h/(half*2)+.025f;
        foreach(float x in new[]{-1.32f,1.32f}) Bar("Edge stripe",new Vector3(x,Y(-half),-half),new Vector3(x,Y(half),half),.13f);
        for(int j=0;j<3;j++){float z=-2.8f+j*2.3f;Vector3 tip=new(0,Y(z+.8f),z+.8f);
            foreach(float x in new[]{-.73f,.73f})Bar("Chevron",new Vector3(x,Y(z),z),tip,.14f);}
    }
    public void SetNight(bool enabled){
        if(Night==enabled)return; Night=enabled;
        sun.transform.rotation=Night?Quaternion.LookRotation(-moon):dayRotation;sun.color=Night?new Color(.60f,.71f,1):dayLight;sun.intensity=Night?.65f:1.05f;
        RenderSettings.ambientLight=Night?new Color(.11f,.15f,.25f):dayAmbient;
        Shader.SetGlobalFloat("_BDNight",Night?1:0);ApplyProbe();UpdateHeadUniforms();UpdateLampUniforms();
    }
    public void SetCareerLight(float minute){
        float sunrise=Mathf.SmoothStep(0,1,Mathf.InverseLerp(265,420,minute));
        float dusk=Mathf.SmoothStep(0,1,Mathf.InverseLerp(1210,1060,minute));
        float day=Mathf.Min(sunrise,dusk);
        bool dark=day<.48f;if(dark!=Night)SetNight(dark);
        float arc=Mathf.Clamp01((minute-330)/840f);
        var solar=Quaternion.Euler(8+47*Mathf.Sin(arc*Mathf.PI),-115+195*arc,0);
        sun.transform.rotation=Quaternion.Slerp(Quaternion.LookRotation(-moon),solar,day);
        float warmth=1-Mathf.Abs(2*day-1);
        sun.color=Color.Lerp(Color.Lerp(new Color(.60f,.71f,1),dayLight,day),new Color(1,.56f,.32f),warmth*.55f);
        sun.intensity=Mathf.Lerp(.47f,1.05f,day);
        RenderSettings.ambientLight=Color.Lerp(new Color(.11f,.15f,.25f),dayAmbient,day);
        Shader.SetGlobalFloat("_BDNight",1-day);Shader.SetGlobalVector("_BDSunDirection",-sun.transform.forward);
    }
    public void SetRamps(bool enabled){if(Ramps==enabled)return;Ramps=enabled;rampRoot.SetActive(enabled);airTime=0;}
    public void SetHeadlights(bool enabled){HeadlightOverride=enabled;UpdateHeadUniforms();}
    public void ApplyWorld(bool night,bool ramps){SetNight(night);SetRamps(ramps);}
    void Update(){
        if(session==null)return;
        var car=session.Car;
        if(car.RoadEngineRunning && !car.Paused && !car.MapOpen && !DriverCareer.MenuVisible && !BoroughPad.Blocked && (Keyboard.current?.hKey.wasPressedThisFrame==true||Gamepad.current?.dpad.right.wasPressedThisFrame==true))SetHeadlights(!Headlights);
        if(Night&&Time.unscaledTime>=nextLampUpdate){nextLampUpdate=Time.unscaledTime+.18f;UpdateLampUniforms();}
        if(!Ramps||car.Paused)return;
        if(car.Grounded==0&&car.Speed>4){if(airTime==0)liftOff=car.transform.position;airTime+=Time.deltaTime;}
        else if(airTime>0){
            if(airTime>.32f){Vector3 diff=car.transform.position-liftOff;diff.y=0;LastJump=diff.magnitude;JumpNotice=Time.time;if(!car.Away)session.Feel.Play(CityFeel.Cue.Landing,Mathf.Clamp01(airTime*1.35f));}
            airTime=0;
        }
    }
    void LateUpdate(){if(session!=null)UpdateHeadUniforms();}
    void UpdateLampUniforms(){
        for(int i=0;i<lamps.Length;i++){lamps[i]=Vector4.zero;nearest[i]=float.PositiveInfinity;}
        var eye=session.lens.transform.position;
        for(int i=0;i<fixtures.Length;i++){
            var light=fixtures[i];
            float distance=Vector3.Distance(eye,light.transform.position);
            float weight=Night&&!session.Fixtures.poles[i].Fallen?Mathf.SmoothStep(1,0,(distance-150)/100):0;
            light.enabled=weight>0;light.intensity=2.1f*weight;
            lampField.Weight(i,weight);
        }
        lampField.Upload();
        // Older optional map bundles still read the original eight-light uniform.
        if(Night){
            var p=eye;
            for(int index=0;index<session.Map.lamps.Length;index++){
                if(session.Fixtures.poles[index].Fallen)continue;
                var pos=session.Map.lamps[index];
                float distance=(new Vector2(p.x,p.z)-pos).sqrMagnitude;
                if(distance>nearest[7])continue;
                int at=7;while(at>0&&distance<nearest[at-1]){nearest[at]=nearest[at-1];lamps[at]=lamps[at-1];at--;}
                nearest[at]=distance;lamps[at]=new Vector4(pos.x,session.Map.ground.Height(pos.x,pos.y)+5.94f,pos.y,1);
            }
        }
        Shader.SetGlobalVectorArray("_BDLamps",lamps);
    }
    void UpdateHeadUniforms(){
        if(session==null)return;
        for(int i=0;i<2;i++){
            Transform tr=i==0?session.Car.transform:session.Link!=null&&session.Link.Peer!=null?session.Link.Peer.transform:null;
            if(!tr){vehicleCenters[i]=Vector4.zero;continue;}
            var wear=i==0?session.Car.Wear:session.Link.Peer.Wear;
            var p=tr.position;var f=new Vector2(tr.forward.x,tr.forward.z).normalized;
            vehicleCenters[i]=new Vector4(p.x,p.y+.10f,p.z,1);
            vehicleAxes[i]=new Vector4(f.x,f.y,DriveCar.LengthScale(wear.Model),0);
            vehicleDents[i]=wear.Dents;
        }
        Shader.SetGlobalVectorArray("_BDVehicleCenters",vehicleCenters);Shader.SetGlobalVectorArray("_BDVehicleAxes",vehicleAxes);
        Shader.SetGlobalVectorArray("_BDVehicleDents",vehicleDents);
        session.Car.UpdateLamps(Headlights);
        var peer=session.Link?session.Link.Peer:null;
        for(int i=0;i<4;i++){
            bool local=i<2;
            Transform car=local?session.Car.transform:peer?peer.transform:null;
            bool on=local?session.Car.HeadlightsEmitting:peer&&session.Link.PeerLamps;
            if(local&&beams[i])beams[i].enabled=on;
            if(!car||!on){headPositions[i]=headDirections[i]=Vector4.zero;continue;}
            int type=local?session.Car.ModelType:peer.ModelType;
            VehicleLampGeometry.HeadBeam(type,car,i%2,out var pos,out var aim);
            headPositions[i]=new Vector4(pos.x,pos.y,pos.z,1);
            headDirections[i]=aim;
            if(local&&beams[i])beams[i].transform.SetPositionAndRotation(pos,Quaternion.LookRotation(aim,car.up));
        }
        Shader.SetGlobalVectorArray("_BDHeadPos",headPositions);Shader.SetGlobalVectorArray("_BDHeadDir",headDirections);
        int traffic=session.Traffic?session.Traffic.FillTrafficHeadBeams(session.lens.transform.position,
            trafficHeadPositions,trafficHeadDirections):0;
        if(traffic>0){
            Shader.SetGlobalVectorArray("_BDTrafficHeadPos",trafficHeadPositions);
            Shader.SetGlobalVectorArray("_BDTrafficHeadDir",trafficHeadDirections);
        }
        Shader.SetGlobalInteger("_BDTrafficHeadCount",traffic);
    }
    void OnDestroy(){lampField?.Dispose();foreach(var mesh in rampMeshes)Destroy(mesh);if(steel)Destroy(steel);if(paint)Destroy(paint);foreach(var beam in beams)if(beam)Destroy(beam.gameObject);Shader.SetGlobalFloat("_BDNight",0);Shader.SetGlobalVectorArray("_BDLamps",new Vector4[8]);Shader.SetGlobalVectorArray("_BDHeadPos",new Vector4[4]);Shader.SetGlobalInteger("_BDTrafficHeadCount",0);}
}



