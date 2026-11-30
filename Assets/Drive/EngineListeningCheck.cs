using System;
using System.Collections;
using System.IO;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

// Enabled only by the existing standalone -collectionCheck harness.
// Position the check listener after the gameplay camera and before traffic selects nearby cars.
[DefaultExecutionOrder(100)]
public sealed class EngineListeningCheck : MonoBehaviour
{
    readonly object gate=new object();
    float[] buffer;
    int used,channels;
    internal bool fixedMic;
    internal Vector3 observation;
    internal Quaternion direction;

    // Verification-only early hook. Redirect this process's HKCU before gameplay
    // reads its settings and capture the listener before silencing device output.
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
    static extern int RegCreateKeyEx(IntPtr root,string name,int reserved,string cls,int options,int access,IntPtr security,out IntPtr key,out int disposition);
    [DllImport("advapi32.dll")] static extern int RegOverridePredefKey(IntPtr root,IntPtr key);
    internal static bool ProfileReady {get;private set;}
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSplashScreen)]
    static void Isolate(){
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
        string role=DriverCareer.Arg("-collectionRole");
        if(DriverCareer.Arg("-collectionCheck")==null||role==null||!role.StartsWith("engine",StringComparison.Ordinal))return;
        AudioListener.volume=0;
        var user=new IntPtr(unchecked((int)0x80000001));
        string branch=@"Software\BoroughDriveAudioQA\"+Guid.NewGuid().ToString("N");
        if(RegCreateKeyEx(user,branch,0,null,1,0xF003F,IntPtr.Zero,out var isolated,out _)!=0)
            throw new InvalidOperationException("Could not create a private volatile test profile");
        int rc=RegOverridePredefKey(user,isolated); // Process lifetime handle for the override.
        if(rc!=0)throw new InvalidOperationException("Could not isolate test preferences: "+rc);
        ProfileReady=true;Debug.Log("ENGINE_QA isolated volatile preferences");
#else
        ProfileReady=true;
#endif
    }
    internal void Record(){
        lock(gate){used=0;channels=0;buffer=new float[AudioSettings.outputSampleRate*2*45];}
    }
    void LateUpdate(){
        if(fixedMic)transform.SetPositionAndRotation(observation,direction);
    }
    void OnAudioFilterRead(float[] audio,int count){
        lock(gate){
            if(buffer!=null){
                channels=count;
                int n=Math.Min(audio.Length,buffer.Length-used);
                Array.Copy(audio,0,buffer,used,n);used+=n;
            }
            Array.Clear(audio,0,audio.Length);
        }
    }
    internal void Save(string path){
        float[] pcm;int length,ch;
        lock(gate){pcm=buffer;length=used;ch=channels;buffer=null;}
        if(ch!=2||length<AudioSettings.outputSampleRate/2)throw new IOException("No stereo listener output for "+path+" channels "+ch+" values "+length);
        bool silent=path.EndsWith("-muted.wav")||path.EndsWith("-far.wav");
        double energy=0;for(int i=0;i<length;i++)energy+=pcm[i]*pcm[i];
        double rms=Math.Sqrt(energy/length);
        if(silent?rms>.0004:rms<.001)throw new IOException("Unexpected listener RMS "+rms+" for "+path);
        int rate=AudioSettings.outputSampleRate;
        using(var w=new BinaryWriter(File.Create(path))){
            void Four(string id)=>w.Write(System.Text.Encoding.ASCII.GetBytes(id));
            Four("RIFF");w.Write(36+length*2);Four("WAVE");Four("fmt ");w.Write(16);
            w.Write((short)1);w.Write((short)ch);w.Write(rate);w.Write(rate*ch*2);w.Write((short)(ch*2));w.Write((short)16);
            Four("data");w.Write(length*2);
            for(int i=0;i<length;i++)w.Write((short)Mathf.RoundToInt(Mathf.Clamp(pcm[i],-1,1)*32767));
        }
    }
}

public sealed partial class CollectionPlayCheck
{
    EngineListeningCheck microphone;
    IEnumerator Engines(){
        microphone=s.lens.GetComponent<EngineListeningCheck>();
        Require(microphone,"silent listener installed before scene startup");
        // Isolate the Vehicles stem through the normal settings bus. Preferences
        // are never saved, and this standalone process exits at the end of the take.
        foreach(DriveSound.Bus bus in Enum.GetValues(typeof(DriveSound.Bus)))
            DriveSound.Set(bus,bus==DriveSound.Bus.Master||bus==DriveSound.Bus.Vehicles?10:0,false);
        if(role=="engineRoad")yield return RoadTakes();
        else if(role=="engineWorld")yield return WorldTakes();
        else if(role=="enginePatrol")yield return PatrolTake();
        else yield return FlightTake(int.Parse(DriverCareer.Arg("-engineCraft")));
    }

    IEnumerator RoadTakes(){
        var car=s.Car;
        var platform=GameObject.CreatePrimitive(PrimitiveType.Cube);
        var start=car.Body.position+Vector3.up*190;
        platform.transform.position=start-Vector3.up*.51f;platform.transform.localScale=new Vector3(120,1,700);
        Physics.SyncTransforms();
        while(car.View!=0)car.SwitchCamera();
        for(int id=0;id<DriveCar.Models.Length;id++){
            var name=DriveCar.Models[id];Press();car.SetModel(id,false);
            car.Unstuck(start+Vector3.up*.15f,Quaternion.identity);
            yield return new WaitForSeconds(1);
            Require(car.Grounded==4,"ground contact "+name);
            microphone.Record();yield return new WaitForSecondsRealtime(2);
            Press(Key.W);yield return new WaitForSecondsRealtime(4);
            float peak=car.Speed;Press();yield return new WaitForSecondsRealtime(1.3f);
            microphone.Save(FileAt(name+".wav"));Require(peak>2,"accelerated "+name);
            Note(name+" 2 s idle, 4 s full pedal, 1.3 s lift; end-of-pull "+peak.ToString("F1")+" m/s");
        }
        car.SwitchCamera();Press();yield return new WaitForSeconds(.4f);
        microphone.Record();Press(Key.W);yield return new WaitForSecondsRealtime(2);
        microphone.Save(FileAt("Roadster-cockpit.wav"));Press();
        DriveSound.Set(DriveSound.Bus.Vehicles,0,false);yield return new WaitForSeconds(.45f);
        microphone.Record();yield return new WaitForSecondsRealtime(1.5f);microphone.Save(FileAt("muted.wav"));
    }

    IEnumerator WorldTakes(){
        var car=s.Car;
        var rig=car.GetComponentInChildren<VehicleEngineVoice>();
        var stems=rig.GetComponentsInChildren<AudioSource>();
        Require(Array.TrueForAll(stems,v=>v.clip&&v.clip.name.StartsWith("RES2 ")&&v.outputAudioMixerGroup.name=="Vehicles")&&Array.Exists(stems,v=>v.isPlaying),"routed RES2 road engine");
        car.Ignite();yield return new WaitForSeconds(.8f);
        Require(Array.TrueForAll(stems,v=>!v.isPlaying),"wreck stops engine");
        car.Repair();yield return new WaitForSeconds(.8f);
        Require(Array.Exists(stems,v=>v.isPlaying),"repair restarts engine");
        car.Unstuck(car.transform.position,car.transform.rotation);
        yield return new WaitForSeconds(.7f);
        Require(s.Foot.Interact(),"driver exit requested");yield return WaitFor(()=>s.Foot.Mode==DriverMode.Walking,"driver exit");
        yield return new WaitForSeconds(.6f);
        Require(Array.TrueForAll(stems,v=>!v.isPlaying),"driver exit stops all engine stems");
        int id=-1;
        yield return WaitFor(()=>{
            for(int i=0;i<s.Traffic.Count;i++)
                if(s.Traffic.VehicleTransform(i)&&!s.Traffic.Parked(i)&&s.Traffic.SpeedAt(i)>4){id=i;return true;}
            return false;
        },"moving traffic");
        var vehicle=s.Traffic.VehicleTransform(id);
        microphone.observation=vehicle.TransformPoint(new Vector3(5,1.6f,11));
        microphone.direction=Quaternion.LookRotation(vehicle.position-microphone.observation);
        microphone.fixedMic=true;yield return new WaitForSeconds(.6f);
        var nearby=vehicle.GetComponentInChildren<VehicleEngineVoice>();
        Require(nearby&&Array.Exists(nearby.GetComponentsInChildren<AudioSource>(),src=>src.isPlaying&&src.volume>.01f),"selected traffic car has an audible engine");
        microphone.Record();yield return new WaitForSecondsRealtime(5);
        microphone.Save(FileAt("traffic.wav"));
        microphone.observation+=Vector3.up*200;yield return new WaitForSeconds(.8f);
        microphone.Record();yield return new WaitForSecondsRealtime(1.5f);microphone.Save(FileAt("far.wav"));
        var trafficStems=s.Traffic.GetComponentsInChildren<VehicleEngineVoice>(true);
        Require(Array.TrueForAll(trafficStems,v=>Array.TrueForAll(v.GetComponentsInChildren<AudioSource>(),src=>!src.isPlaying)),"no playing traffic source beyond range");
        Note("Routed RES2 road engine, wreck shutdown, repair restart, exit silence and out-of-range traffic verified. Roadside mic passed "+DriveCar.Models[s.Traffic.ModelAt(id)]+".");
    }
    IEnumerator PatrolTake(){
        var career=s.GetComponent<DriverCareer>();
        career.StartShift();yield return WaitFor(()=>career.transform.Find("Borough Police patrol"),"police patrol",50);
        var patrol=career.transform.Find("Borough Police patrol");
        s.Car.SetAway(true);
        yield return new WaitForSeconds(1);
        microphone.observation=patrol.TransformPoint(new Vector3(6,1.8f,10));
        microphone.direction=Quaternion.LookRotation(patrol.position-microphone.observation);
        microphone.fixedMic=true;
        microphone.Record();var before=patrol.position;yield return new WaitForSecondsRealtime(6);
        microphone.Save(FileAt("PoliceCar.wav"));Note("Actual career cruiser displacement "+Vector3.Distance(before,patrol.position).ToString("F1")+" m");
    }

    IEnumerator FlightTake(int type){
        string name=CityFleet.AircraftNames[type];
        string result=s.Foot.SpawnAircraft(type);Note(result);
        yield return WaitFor(()=>s.Foot.Aircraft?.Type==type,"spawn "+name);
        if(CityAircraft.StreetPlane(type)){
            if(s.Foot.Mode==DriverMode.Driving){yield return Tap(Key.F);yield return WaitFor(()=>s.Foot.Mode==DriverMode.Walking,"leave car");}
            var feet=s.Foot.Avatar.GetComponent<CharacterController>();feet.enabled=false;
            s.Foot.Avatar.position=s.Foot.Aircraft.Door+Vector3.up*.07f;feet.enabled=true;Physics.SyncTransforms();
        }
        yield return new WaitForSeconds(.3f);
        microphone.Record();
        yield return Tap(Key.F);yield return WaitFor(()=>s.Foot.Mode==DriverMode.Flying,"board "+name,8);
        var plane=s.Foot.Aircraft;float runway=plane.hull.position.y;
        bool heli=type==4;
        var pad=DriveSmoke.CareerPad();
        void FlightInput(float power,float pitch){
            InputSystem.QueueStateEvent(pad,new GamepadState{rightTrigger=Mathf.Max(0,power),leftTrigger=Mathf.Max(0,-power),leftStick=new Vector2(0,pitch)});
        }
        if(heli)yield return new WaitForSecondsRealtime(3.5f);
        FlightInput(1,heli?0:-.82f);
        yield return WaitFor(()=>!plane.Grounded&&plane.hull.position.y>runway+(heli?8:4),"climb "+name,38);
        FlightInput(0,0);yield return new WaitForSecondsRealtime(heli?2:0.5f);
        microphone.Save(FileAt(name+(heli?"-spool-hover":"-takeoff")+".wav"));
        Note(name+" airborne; "+plane.Speed.ToString("F1")+" m/s, throttle "+plane.Throttle.ToString("F2")+", height "+(plane.hull.position.y-runway).ToString("F1"));
        if(heli){
            var yaw=Quaternion.Euler(0,plane.hull.eulerAngles.y,0);
            microphone.observation=plane.hull.position+yaw*new Vector3(10,-2,31);
            microphone.direction=Quaternion.LookRotation(yaw*Vector3.left);
            microphone.fixedMic=true;
            yield return new WaitForSecondsRealtime(.25f);
            microphone.Record();FlightInput(0,1);float nearest=float.MaxValue;
            float until=Time.realtimeSinceStartup+6;
            while(Time.realtimeSinceStartup<until){nearest=Mathf.Min(nearest,Vector3.Distance(plane.hull.position,microphone.observation));yield return null;}
            microphone.Save(FileAt(name+"-flyby.wav"));
            Note("Fixed observer; closest "+nearest.ToString("F1")+" m, finish "+Vector3.Distance(plane.hull.position,microphone.observation).ToString("F1")+" m");
        }else{
            float top=plane.hull.position.y;
            microphone.Record();FlightInput(-1,.4f);
            yield return WaitFor(()=>plane.Throttle<=.40f,"reduce power "+name,5);
            FlightInput(0,type==3?.75f:.4f);yield return new WaitForSecondsRealtime(type==3?2.6f:1.5f);
            Note("Approach height change "+(plane.hull.position.y-top).ToString("F1")+" m");
            microphone.Save(FileAt(name+"-approach.wav"));
            Note("Approach end "+plane.Speed.ToString("F1")+" m/s, throttle "+plane.Throttle.ToString("F2")+", grounded "+plane.Grounded);
        }
        FlightInput(0,0);Press();
    }
}

