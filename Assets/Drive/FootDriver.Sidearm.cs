using UnityEngine;

// Reload timing and local audiovisual feedback for the on-foot pistol.
public sealed partial class FootDriver
{
    public const int CellCapacity=8;
    public const float RechargeDuration=1.25f;
    public int Charge {get;private set;}=CellCapacity;
    public bool Focusing {get;private set;}
    public bool Drawn {get;private set;}
    public bool WeaponReady=>Drawn&&rig!=null&&rig.DrawComplete;
    public bool Recharging=>rechargeEnd>0;
    public float RechargeProgress=>Recharging?1-Mathf.Clamp01((rechargeEnd-Time.time)/RechargeDuration):0;
    public bool HitFeedback=>Time.time<hitUntil;
    public float Kick=>Mathf.Clamp01((flashUntil-Time.time)/.16f);
    float rechargeEnd,flashUntil,hitUntil,peerLastShot=-10;
    int peerCharge=CellCapacity;
    Vector3 lastDirection;
    AudioSource rechargeAudio,localPulse,remotePulse;
    AudioClip[] reports;
    AudioClip rechargeSound;
    LineRenderer spark;
    SidearmImpacts impacts;
    float sparkEnd;
    readonly System.Collections.Generic.List<RoundTrail> rounds=new();
    void LaunchTrail(Vector3 start,Vector3 end,bool peer){
        var round=rounds.Find(t=>!t.Active && t.Peer==peer);
        if(round==null){
            round=new RoundTrail(Trace(peer?"Friend tracer":"Driver tracer",Color.white),peer);
            rounds.Add(round);
        }
        round.Launch(start,Vector3.MoveTowards(start,end,session.lens.farClipPlane));
    }
    sealed class RoundTrail
    {
        readonly LineRenderer line;
        Vector3 start,end;
        float fired,duration;
        bool arrived;
        float streak;
        public bool Active=>line.enabled;
        public readonly bool Peer;
        public RoundTrail(LineRenderer line,bool peer){
            Peer=peer;
            this.line=line;
            line.startColor=new Color(1,.53f,.18f,.18f);
            line.endColor=new Color(1,.89f,.57f,.96f);
            line.startWidth=.014f;line.endWidth=.028f;
        }
        public void Launch(Vector3 muzzle,Vector3 impact){
            start=muzzle;end=impact;fired=Time.unscaledTime;
            float distance=Vector3.Distance(start,end);
            duration=Mathf.Max(distance/420f,.038f);
            streak=Mathf.Min(.18f,2f/Mathf.Max(.01f,distance));
            arrived=false;line.enabled=true;Step();
        }
        public void Step(){
            if(!line.enabled)return;
            float t=(Time.unscaledTime-fired)/duration;
            if(arrived){line.enabled=false;return;}
            if(t>=1){t=1-streak;arrived=true;}
            line.SetPosition(0,Vector3.Lerp(start,end,t));
            line.SetPosition(1,Vector3.Lerp(start,end,t+streak));
        }
    }
    public bool StartRecharge(){
        if(!WeaponReady||Mode!=DriverMode.Walking||Health<=0||Charge==Capacity||Recharging)return false;
        rechargeEnd=Time.time+RechargeDuration;
        var clip=StreetArsenal.Imported(activeGun)?StreetArsenal.Current.reloads[StreetArsenal.Index(activeGun)]:null;
        rechargeAudio.PlayOneShot(clip?clip:rechargeSound,.35f);
        return true;
    }
    public void ReadyPracticeCell(){
        Equip(Weapon.Sidearm);
        rechargeEnd=0;Charge=CellCapacity;
        if(rechargeAudio)rechargeAudio.Stop();
    }
    void UpdateCell(){
        if(rechargeEnd>0&&Time.time>=rechargeEnd){Charge=Capacity;rechargeEnd=0;}
    }
    public void SetDrawn(bool drawn){
        if(Mode!=DriverMode.Walking||Health<=0||Drawn==drawn)return;
        if(drawn && bladeDrawn)Holster();
        Drawn=drawn;
        if(!drawn)CancelHandling();
    }
    void CancelHandling(){
        Focusing=false;rechargeEnd=0;flashUntil=0;
        if(rechargeAudio)rechargeAudio.Stop();
    }
    void Holster(){
        if(Drawn)magazines[(int)activeGun]=Charge;
        activeGun=Weapon.Sidearm;Charge=magazines[(int)activeGun];
        guardAt=-10;bladeDrawn=false;strikePending=false;swingAt=-10;WheelOpen=false;
        Drawn=false;CancelHandling();rig?.StowImmediately();
    }
    void CreateSidearmEffects(){
        rounds.Add(new RoundTrail(Trace("Driver tracer",Color.white),false));
        rounds.Add(new RoundTrail(Trace("Friend tracer",Color.white),true));
        reports=new[]{Resources.Load<AudioClip>("Sidearm/Report0"),Resources.Load<AudioClip>("Sidearm/Report1")};
        rechargeSound=Resources.Load<AudioClip>("Sidearm/Magazine");
        rechargeAudio=DriveSound.Source(actor.gameObject,DriveSound.Bus.Effects);rechargeAudio.playOnAwake=false;
        localPulse=PulseVoice(localTrace);
        remotePulse=PulseVoice(remoteTrace);
        spark=Trace("Impact fleck",new Color(1,.76f,.46f,.72f));spark.positionCount=5;spark.startWidth=.016f;spark.endWidth=.005f;
        impacts=gameObject.AddComponent<SidearmImpacts>();impacts.Initialize();
    }
    LineRenderer MuzzleFlash(string label){
        var flash=Trace(label,new Color(1,.86f,.57f));
        flash.startColor=new Color(1,.94f,.73f,.95f);flash.endColor=new Color(1,.47f,.14f,0);
        flash.startWidth=.043f;flash.endWidth=.009f;
        return flash;
    }
    static AudioSource PulseVoice(LineRenderer trace){
        var voice=DriveSound.Source(trace.gameObject,DriveSound.Bus.Effects);voice.playOnAwake=false;
        voice.spatialBlend=1;voice.dopplerLevel=0;voice.minDistance=2;voice.maxDistance=44;
        return voice;
    }
    void ContactFlash(Vector3 at,Vector3 direction){
        Vector3 side=Vector3.Cross(direction,Vector3.up);
        if(side.sqrMagnitude<.02f)side=Vector3.right;
        side.Normalize();var up=Vector3.Cross(side,direction).normalized;
        spark.SetPosition(0,at+side*.095f);spark.SetPosition(1,at-side*.095f);
        spark.SetPosition(2,at);spark.SetPosition(3,at+up*.095f);spark.SetPosition(4,at-up*.095f);
        spark.enabled=true;sparkEnd=Time.unscaledTime+.055f;
    }
    Vector3 SightDirection(){
        var ray=session.lens.ViewportPointToRay(new Vector3(.5f,.5f,0));
        float distance=TraceBullet(ray,controller,out var hit)?hit.distance:Mathf.Infinity;
        VehicleWear.RaycastTire(ray,ref distance,out _,out _);
        return float.IsInfinity(distance)?ray.direction:(ray.GetPoint(distance)-(Position+Vector3.up*1.44f)).normalized;
    }
    static bool IgnoreTrigger(Collider c)=>c.isTrigger&&c.gameObject.layer!=10&&c.gameObject.layer!=12;
}
