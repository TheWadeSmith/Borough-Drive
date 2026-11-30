using UnityEngine;

public sealed class DistrictAmbience : MonoBehaviour
{
    DistrictSession session;
    AmbienceSites sites;
    AmbienceSites.Nearby nearby;
    AudioSource street,wind,chatter,water,wildlife;
    CityAssetSet clips;
    System.Random random;
    float density,windLevel,nextQuery,nextCall,callGain,voiceSpace=1;
    int lastCall=-1;
    bool waterActive;
    AudioSource court;
    AudioClip bounce;
    float nextBounce;

    public void Enter(DistrictSession owner,GameObject geometry){
        session=owner;clips=CityAssetSet.Current;
        if(!street){
            street=DriveSound.Source(gameObject,DriveSound.Bus.Ambience);
            street.playOnAwake=false;
            court=Layer("Basketball court");
            wind=Layer("District wind");chatter=Layer("Public places");water=Layer("Water's edge",DriveSound.Bus.Water);wildlife=Layer("Birds and insects");
        }
        Silence();
        sites=AmbienceSites.Core(owner.Map,geometry);
        nearby=default;lastCall=-1;voiceSpace=1;
        // Use stable map identity, independent of visit number and package compression.
        int seed=17;
        foreach(char c in owner.Location.id)seed=unchecked(seed*31+c);
        random=new System.Random(seed);
        float hectares=Mathf.Max(1,4*owner.Map.halfX*owner.Map.halfZ/10000f);
        density=Mathf.Clamp01(Mathf.Log(1+(owner.Map.shopSigns?.Length??0)/hectares)/2.6f);
        bool exposed=density<.4f;
        windLevel=exposed?.071f:.32f;
        Loop(street,Resources.Load<AudioClip>("Ambience/StreetAir"));
        Loop(wind,exposed?clips.openWind:clips.shelteredWind);
        Loop(chatter,clips.publicChatter);
        water.clip=clips.nearbyWater;water.loop=true;
        nextQuery=0;nextCall=Time.unscaledTime+Range(2,6);
    }

    AudioSource Layer(string title,DriveSound.Bus bus=DriveSound.Bus.Ambience){
        var child=new GameObject(title);
        child.transform.SetParent(transform,false);
        var source=DriveSound.Source(child,bus);
        source.playOnAwake=false;source.priority=180;source.dopplerLevel=0;
        return source;
    }

    float Range(float lo,float hi)=>Mathf.Lerp(lo,hi,(float)random.NextDouble());
    void Loop(AudioSource source,AudioClip clip){
        source.Stop();source.clip=clip;source.loop=true;source.volume=0;
        if(!clip)return;
        source.timeSamples=random.Next(clip.samples);
        source.Play();
    }
    void Silence(){
        street.volume=wind.volume=chatter.volume=water.volume=wildlife.volume=0;
        if(waterActive){water.Stop();waterActive=false;}
        wildlife.Stop();
        court.Stop();
    }

    void Update(){
        if(!session||!session.Ready||DriveSound.Level(DriveSound.Bus.Ambience)==0){if(street)Silence();return;}
        float dt=Mathf.Min(Time.unscaledDeltaTime,.15f);
        var pos=session.PlayerPosition;
        var at=new Vector2(pos.x,pos.z);
        if(Time.unscaledTime>=nextQuery){
            nearby=default;sites.Sample(pos,ref nearby);
            if(session.Town)session.Town.SampleSounds(pos,ref nearby);
            nextQuery=Time.unscaledTime+.25f;
        }
        bool night=session.Extras.Night;
        float master=session.Foot.InsideCabin?.38f:1f;
        if(!night && nearby.court.strength>.03f && Time.unscaledTime>=nextBounce){
            if(!bounce)bounce=BallBounce();
            court.panStereo=Direction(nearby.court,at);
            court.pitch=Range(.91f,1.07f);
            court.PlayOneShot(bounce,nearby.court.strength*master*.18f);
            nextBounce=Time.unscaledTime+(random.Next(4)==0?Range(2,4):Range(.42f,.74f));
        }
        float speed=Mathf.InverseLerp(0,32,session.Foot.TravelSpeed);
        voiceSpace=Mathf.MoveTowards(voiceSpace,session.Crowd.Feedback.Speaking?.50f:1f,dt*1.5f);
        Mix(street,master*Mathf.Lerp(.0084f,.0182f,speed),dt);
        Mix(wind,master*windLevel*(.65f+.24f*nearby.green.strength+.25f*speed),dt);
        Mix(chatter,master*voiceSpace*nearby.people.strength*Mathf.Lerp(.065f,.19f,density)*(night?.43f:1),dt);
        float wet=nearby.water.Gain(pos);
        bool audible=wet>0&&water.clip&&DriveSound.Level(DriveSound.Bus.Water)>0&&DriveSound.Level(DriveSound.Bus.Master)>0;
        if(audible){
            if(!waterActive){water.Play();waterActive=true;}
            water.volume=master*wet*.40f;
            var point=nearby.water.point;
            Pan(water,new AmbienceSites.Site{at=new Vector2(point.x,point.z),strength=wet},at,dt);
        }else if(waterActive){water.Stop();water.volume=0;waterActive=false;}
        Pan(chatter,nearby.people,at,dt);
        if(Time.unscaledTime>=nextCall){
            float green=nearby.green.strength;
            if(green>.12f && !wildlife.isPlaying){
                var calls=night?clips.cricketCalls:clips.birdCalls;
                if(calls!=null && calls.Length>0){
                    int k=random.Next(calls.Length);
                    if(k==lastCall&&calls.Length>1)k=(k+1)%calls.Length;
                    lastCall=k;wildlife.clip=calls[k];
                    callGain=night?.083f:wildlife.clip.name.Contains("sparrow")?.052f:.105f;
                    wildlife.panStereo=Direction(nearby.green,at);
                    wildlife.pitch=Range(.97f,1.035f);
                    wildlife.volume=master*green*callGain*voiceSpace;
                    wildlife.Play();
                }
                nextCall=Time.unscaledTime+Range(4,11)*Mathf.Lerp(1.9f,.78f,green)*(1+.4f*density);
            }else nextCall=Time.unscaledTime+Range(1,2.4f);
        }
        wildlife.volume=master*nearby.green.strength*callGain*voiceSpace;
    }
    static AudioClip BallBounce(){
        const int rate=22050;
        var samples=new float[rate/5];
        var noise=new System.Random(613);
        float phase=0;
        for(int i=0;i<samples.Length;i++){
            float t=(float)i/rate;
            phase+=2*Mathf.PI*(96+54*Mathf.Exp(-t*44))/rate;
            samples[i]=Mathf.Min(1,i/14f)*(.76f*Mathf.Sin(phase)*Mathf.Exp(-t*28)+
                .22f*((float)noise.NextDouble()*2-1)*Mathf.Exp(-t*150));
        }
        var clip=AudioClip.Create("Basketball on a hard court",samples.Length,1,rate,false);
        clip.SetData(samples,0);return clip;
    }
    void OnDestroy(){if(bounce)Destroy(bounce);}
    static void Mix(AudioSource source,float target,float dt){
        source.volume=Mathf.Lerp(source.volume,target,1-Mathf.Exp(-dt*2.4f));
    }
    float Direction(AmbienceSites.Site site,Vector2 at){
        var delta=site.at-at;
        var right=session.lens.transform.right;
        return .66f*Vector2.Dot(delta/Mathf.Max(delta.magnitude,3),new Vector2(right.x,right.z));
    }
    void Pan(AudioSource source,AmbienceSites.Site site,Vector2 at,float dt){
        float target=site.strength>0?Direction(site,at):0;
        source.panStereo=Mathf.MoveTowards(source.panStereo,target,dt*1.7f);
    }
}
