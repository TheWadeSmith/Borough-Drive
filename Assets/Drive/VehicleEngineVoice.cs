using UnityEngine;

// Road voices use RES2 exterior and interior idle, off-load, on-load and intake recordings.
// Aircraft use engine, propeller/main rotor and (where present) a second rotor.
public sealed class VehicleEngineVoice : MonoBehaviour
{
    static readonly float[] IdleRpm = {780,930,810,600,720,660,750,990,720};
    static readonly float[] ReferenceRpm = {2160,2520,2700,1680,2100,2040,2220,3000,2280};
    static readonly float[] GearRatio = {3.4f,2.3f,1.64f,1.27f,1.02f};
    static readonly string[] AirNames = {"BlueJayStriped","Gyrocopter","Ultralight","Paramotor","Helicopter"};
    static readonly float[] TopSpeed = {55,37,31,18,40};

    readonly AudioSource[] stems = new AudioSource[3];
    readonly AudioLowPassFilter[] enclosure = new AudioLowPassFilter[3];
    int identity = -1;
    float power, speedBefore, spool, rotor, level;
    public float Rpm {get; private set;}

    // The filter only affects this child, keeping tire, horn and impact cues intact.
    internal static VehicleEngineVoice Attach(Transform vehicle){
        var root = new GameObject("Engine sound");
        root.transform.SetParent(vehicle,false);
        return root.AddComponent<VehicleEngineVoice>();
    }

    void Awake(){


        for(int i=0;i<stems.Length;i++){
            var layer = new GameObject("Engine layer "+(i+1));
            layer.transform.SetParent(transform,false);
            var source = DriveSound.Source(layer,DriveSound.Bus.Vehicles);
            enclosure[i]=layer.AddComponent<AudioLowPassFilter>();
            enclosure[i].lowpassResonanceQ=1;
            source.playOnAwake=false; source.loop=true; source.spatialBlend=1;
            source.rolloffMode=AudioRolloffMode.Logarithmic;
            source.velocityUpdateMode=AudioVelocityUpdateMode.Dynamic;
            source.volume=0; stems[i]=source;
        }
    }

    void SetStem(int i,string folder,string name,bool air){
        var s=stems[i];
        s.Stop();s.volume=0;
        s.clip=name==null?null:Resources.Load<AudioClip>("VehicleEngines/"+folder+"/"+name);
        if(name!=null&&!s.clip)Debug.LogError("Missing vehicle sound "+folder+"/"+name);
        s.minDistance=air?13:6; s.maxDistance=air?270:75;
    }

    bool Prepare(int id,bool running,float gain){
        // Fade the old engine out before reusing its sources for another model.
        bool switching=identity!=id;
        level=Mathf.MoveTowards(level,running&&!switching?gain:0,Time.deltaTime*(switching?12:3.5f));
        if(switching){
            if(level>0){foreach(var s in stems)s.volume=Mathf.MoveTowards(s.volume,0,Time.deltaTime*5);return false;}
            identity=id;speedBefore=power=spool=rotor=0;
            bool air=id>=IdleRpm.Length;
            int type=air?id-IdleRpm.Length:id;
            string folder=air?AirNames[type]:type==8?"PoliceCar":DriveCar.Models[type];
            SetStem(0,folder,air?"engine":"idle",air);
            SetStem(1,folder,air?(type==4?"rotor":"prop"):"cruise",air);
            SetStem(2,folder,air?(type==1?"rotor":type==4?"tail":null):"load",air);
            Rpm=air?0:IdleRpm[type];
        }
        if(!running&&level<=0){Stop();return false;}
        return true;
    }

    void Play(int i,float pitch,float gain,bool nearbyDriver){
        var s=stems[i];
        if(!s.clip)return;
        s.priority=nearbyDriver?65:148;
        s.dopplerLevel=nearbyDriver && identity<IdleRpm.Length?0:.85f;
        s.pitch=Mathf.Clamp(pitch,.08f,3);
        s.volume=gain*level;
        if(!s.isPlaying&&!AudioListener.pause)s.Play();
    }

    Borough.Audio.RecordedRoadEngine recordedRoad;
    internal void Road(int id,float speed,float throttle,bool running,bool cabin,bool driver,float gain){
        Rpm=Borough.Audio.RecordedRoadEngine.Mix(ref recordedRoad,stems,enclosure,id,speed,throttle,running,cabin,driver,gain,DriveAudio.Gear(speed));
    }

    internal void Aircraft(CityAircraft craft,bool piloted,bool local,float gain){
        int type=craft.Type;
        if(!Prepare(IdleRpm.Length+type,piloted&&gain>0,gain))return;
        float dt=Time.deltaTime;
        float target=piloted?craft.Throttle:0;
        power=Mathf.MoveTowards(power,target,dt*(type==4?.50f:1.2f));
        spool=Mathf.MoveTowards(spool,piloted?1:0,dt*(type==4?.29f:.85f));
        float flow=Mathf.Clamp01(craft.Speed/TopSpeed[type]);
        float enginePitch=(type==4?Mathf.Lerp(.75f,1.10f,power):Mathf.Lerp(.42f,1.18f,power)+flow*.05f)*spool;
        foreach(var filter in enclosure)filter.enabled=false;
        Play(0,enginePitch,spool*(.23f+.26f*power),local);
        if(type==4){
            rotor=Mathf.MoveTowards(rotor,spool*Mathf.Lerp(.88f,1.04f,power),dt*.25f);
            Play(1,rotor,(.38f+.31f*power)*rotor,local);
            Play(2,rotor*1.03f,(.12f+.12f*flow)*rotor,local);
        }else{
            Play(1,enginePitch,(.15f+.34f*power+.11f*flow)*spool,local);
            if(type==1){
                // The gyro's overhead rotor is driven by forward airflow.
                rotor=Mathf.MoveTowards(rotor,Mathf.Sqrt(flow),dt*.31f);
                Play(2,.22f+.96f*rotor,.68f*rotor,local);
            }
        }
    }

    internal void Stop(){
        Borough.Audio.RecordedRoadEngine.Stop(recordedRoad);
        foreach(var s in stems)if(s&&s.isPlaying)s.Stop();
        level=power=spool=rotor=speedBefore=0;
        if(identity>=0&&identity<IdleRpm.Length)Rpm=IdleRpm[identity];
    }
    void OnDisable()=>Stop();
}

