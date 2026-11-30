using UnityEngine;

public class DriveAudio : MonoBehaviour
{
    AudioSource tires, hit;
    VehicleEngineVoice motor;
    DriveCar car;
    AudioClip bump;
    public float Rpm => motor.Rpm;
    void Awake()
    {
        car=GetComponent<DriveCar>();motor=VehicleEngineVoice.Attach(transform);
        tires=Loop(MakeScrub(),0);
        hit=DriveSound.Source(gameObject,DriveSound.Bus.Vehicles);hit.playOnAwake=false;hit.spatialBlend=0;
        var noise=new System.Random(154);
        const int rate=24000;
        var buf=new float[rate/2];float low=0;
        for(int i=0;i<buf.Length;i++){
            float t=(float)i/rate,env=Mathf.Exp(-t*12);
            low=Mathf.Lerp(low,(float)noise.NextDouble()*2-1,.20f);
            buf[i]=env*(.53f*Mathf.Sin(2*Mathf.PI*(87*t-62*t*t))+.95f*low)
                  +.18f*Mathf.Exp(-Mathf.Abs(t-.075f)*48)*(float)(noise.NextDouble()*2-1);
        }
        bump=AudioClip.Create("Panel impact",buf.Length,1,rate,false);bump.SetData(buf,0);
    }
    AudioSource Loop(AudioClip clip,float vol)
    {
        var s=DriveSound.Source(gameObject,DriveSound.Bus.Vehicles);s.clip=clip;s.loop=true;s.playOnAwake=false;s.volume=vol;s.spatialBlend=0;s.Play();return s;
    }
    AudioClip MakeScrub()
    {
        const int rate=24000;
        var buf=new float[rate];var random=new System.Random(61);float low=0,slow=0;
        for(int i=0;i<rate;i++){
            low=Mathf.Lerp(low,(float)random.NextDouble()*2-1,.24f);
            slow=Mathf.Lerp(slow,low,.045f);
            buf[i]=(low-slow)*.70f;
        }
        var clip=AudioClip.Create("Tire friction",rate,1,rate,false);clip.SetData(buf,0);return clip;
    }
    public void Mix(float metresPerSecond,float load,float slip,bool handbrake,bool wreck)
    {
        motor.Road(car.ModelType,metresPerSecond,load,!wreck&&!car.Stored&&!car.Away,car.View==1,true,1);
        tires.volume=Mathf.MoveTowards(tires.volume,Mathf.Clamp01(Mathf.Max(slip-.22f,handbrake?.55f:0)*Mathf.InverseLerp(2,10,metresPerSecond))*.32f,Time.deltaTime*2);
    }
    public static int Gear(float speed)=>speed<9?1:speed<16?2:speed<24?3:speed<32?4:5;
    void OnDestroy(){

        if(tires&&tires.clip)Destroy(tires.clip);
        if(bump)Destroy(bump);
    }
    public void Impact(float strength){hit.pitch=Mathf.Lerp(1.3f,.72f,strength);hit.PlayOneShot(bump,Mathf.Lerp(.14f,.85f,strength));}
}

