using UnityEngine;

// The host checks a short stretch ahead of each moving player. Guests only play events.
public sealed class PedestrianFeedback
{
    readonly PedestrianCrowd crowd;
    readonly Collider[] nearby=new Collider[48];
    readonly AudioSource[] voices=new AudioSource[2];
    readonly PedestrianVoiceBank.Cue[] playingCue = new PedestrianVoiceBank.Cue[2];
    readonly System.Collections.Generic.Dictionary<int,float> contactReady = new();
    static bool Spoken(PedestrianVoiceBank.Cue cue) => (int)cue < (int)PedestrianVoiceBank.Cue.Flinch;
    public PedestrianImpacts Impacts { get; }
    readonly PedestrianVoiceBank calls = new PedestrianVoiceBank();
    readonly AudioLowPassFilter[] filters = new AudioLowPassFilter[2];
    readonly CityWalker[] speakers = new CityWalker[2];
    readonly float[] vocalGain = new float[2], targetVolume = new float[2], targetCutoff = new float[2];
    const float VoiceRange = 30f;
    float nextAcoustics;
    public bool Speaking => (voices[0].isPlaying && Spoken(playingCue[0])) || (voices[1].isPlaying && Spoken(playingCue[1]));
    static readonly float[] SpeechChance = { .72f, .82f, .70f, .90f };
    readonly System.Random speechRandom = new System.Random();
    readonly System.Collections.Generic.Dictionary<int, float> speakerReady = new System.Collections.Generic.Dictionary<int, float>();
    float nextSpoken;
    float nextSweep,nextVoice;
    readonly float[] nextHorn=new float[2];
    readonly bool[] crashed=new bool[2];
    readonly float[] nextIncident=new float[(int)StreetEvent.BladeSwing+1];

    public PedestrianFeedback(PedestrianCrowd crowd){
        this.crowd=crowd;
        Impacts = new PedestrianImpacts(crowd);
        var falloff = new AnimationCurve(new Keyframe(0, 1), new Keyframe(.10f, .9f),
            new Keyframe(.25f, .48f), new Keyframe(.55f, .19f), new Keyframe(1, 0));
        for(int i=0;i<voices.Length;i++){
            var obj=new GameObject("Pedestrian reaction audio");
            obj.transform.SetParent(crowd.transform,false);
            var source=DriveSound.Source(obj,DriveSound.Bus.Voices);voices[i]=source;
            source.playOnAwake=false;source.spatialBlend=1;source.dopplerLevel=0;
            source.minDistance = 2f;
            source.maxDistance = VoiceRange;
            source.rolloffMode = AudioRolloffMode.Custom;
            source.SetCustomCurve(AudioSourceCurveType.CustomRolloff, falloff);
            filters[i] = obj.AddComponent<AudioLowPassFilter>();
            filters[i].lowpassResonanceQ = 1f;
        }
    }
    public void Update(){
        var s=crowd.Session;
        if (s.Ready) UpdateVoices();
        if(!s.Ready||s.Link.IsGuest||Time.time<nextSweep)return;
        nextSweep=Time.time+.14f;
        if(!s.Car.Away)Driver(0,s.Car.transform,s.Car.Body.linearVelocity,s.Car.SteerAngle,s.Car.Honking,s.Car.CrashRecent);
        var peer=s.Link.Peer;
        if(peer&&!peer.OnFoot)Driver(1,peer.transform,peer.Velocity,s.Link.LastVehicle.steer,s.Link.Friend.horn,s.Link.Friend.crash);
    }
    void Driver(int slot,Transform car,Vector3 velocity,float steer,bool horn,bool crash){
        if(crash&&!crashed[slot])Incident(car.position,StreetEvent.Crash);
        crashed[slot]=crash;
        if(horn&&Time.time>=nextHorn[slot]){
            Incident(car.position,StreetEvent.Horn,null,car);nextHorn[slot]=Time.time+3.2f;
        }
        Observe(car,velocity,steer);
    }
    public void Incident(Vector3 point,StreetEvent trigger,CityWalker exclude=null,Transform source=null){
        var s=crowd.Session;
        int kind=(int)trigger;
        if(!s.Ready||s.Link.IsGuest||Time.time<nextIncident[kind])return;
        nextIncident[kind]=Time.time+(trigger==StreetEvent.Gunfire?.55f:.28f);
        float radius=trigger==StreetEvent.BladeSwing?5.5f:trigger==StreetEvent.Horn?10:trigger==StreetEvent.Gunfire?24:16;
        int count=Physics.OverlapSphereNonAlloc(point,radius,nearby,1<<10,QueryTriggerInteraction.Collide);
        if(trigger==StreetEvent.Gunfire||trigger==StreetEvent.PersonHit||trigger==StreetEvent.BladeSwing)s.GetComponent<DriverCareer>()?.Attack(point,source,trigger);
        int budget=trigger==StreetEvent.Horn?2:5;
        for(int i=0;i<count&&budget>0;i++){
            if(!nearby[i].TryGetComponent<CityWalker>(out var p)||p==exclude||!p.CanNotice(trigger))continue;
            Vector3 delta=p.transform.position-point;
            if(trigger==StreetEvent.BladeSwing && Vector3.Dot(p.transform.forward,-delta.normalized)<.15f)continue;
            if(Mathf.Abs(delta.y)>3||Physics.Linecast(point+Vector3.up,p.transform.position+Vector3.up*1.4f,1,QueryTriggerInteraction.Ignore))continue;
            if(p.Notice(trigger,point,delta,source))budget--;
        }
    }
    void Observe(Transform car,Vector3 velocity,float steering){
        var flat=Vector3.ProjectOnPlane(velocity,Vector3.up);float speed=flat.magnitude;
        if(speed<6.5f)return;
        var direction=flat/speed;float reach=Mathf.Clamp(speed*.85f,6,25);
        bool sliding=Mathf.Abs(Vector3.Dot(direction,car.right))>.24f||Mathf.Abs(steering)>15;
        float width=sliding?4.0f:2.9f;
        var origin=car.position;
        int count=Physics.OverlapCapsuleNonAlloc(origin+Vector3.up,origin+Vector3.up+direction*reach,width,nearby,1<<10,QueryTriggerInteraction.Collide);
        CityWalker best=null;float nearest=float.PositiveInfinity;bool direct=false;Vector3 escape=default;
        for(int i=0;i<count;i++){
            if(!nearby[i].TryGetComponent<CityWalker>(out var p)||!p.CanReact)continue;
            var delta=p.transform.position-origin;if(Mathf.Abs(delta.y)>2)continue;
            delta.y=0;float forward=Vector3.Dot(delta,direction);
            if(forward<2.45f||forward>reach||forward>=nearest)continue;
            float side=(delta-direction*forward).magnitude;
            if(side>width||speed<10&&!sliding&&side>1.7f)continue;
            bool inPath=side<1.7f;
            if(!p.CanNotice(inPath?StreetEvent.OnCourse:StreetEvent.ClosePass))continue;
            if(Physics.Linecast(origin+direction*2.7f+Vector3.up,p.transform.position+Vector3.up,1,QueryTriggerInteraction.Ignore))continue;
            best=p;nearest=forward;direct=inPath;escape=delta-direction*forward;
            if(escape.sqrMagnitude<.08f)escape=Vector3.Cross(Vector3.up,direction)*(p.Id%2==0?1:-1);
        }
        if(best)best.Notice(direct?StreetEvent.OnCourse:StreetEvent.ClosePass,origin,escape,car);
    }
    internal static void StreetAcoustics(DistrictSession session, Vector3 point, out float gain, out float cutoff) {
        Vector3 listener = session.lens.transform.position;
        float distance = Vector3.Distance(listener, point);
        bool cabin = session.Foot && session.Foot.InsideCabin;
        // The default layer contains the static street geometry. Cars and walkers use other layers.
        bool blocked = Physics.Linecast(point, listener, 1, QueryTriggerInteraction.Ignore);
        cutoff = Mathf.Lerp(17000f, 7600f, Mathf.InverseLerp(3f, VoiceRange, distance));
        if (cabin) cutoff = Mathf.Min(cutoff, 3100f);
        if (blocked) cutoff = Mathf.Min(cutoff, 1450f);
        gain = (cabin ? .44f : 1f) * (blocked ? .43f : 1f);
    }

    void SampleStreet(int slot, Vector3 point) {
        StreetAcoustics(crowd.Session, point, out float gain, out targetCutoff[slot]);
        targetVolume[slot] = vocalGain[slot] * gain;
    }

    void UpdateVoices() {
        bool sample = Time.unscaledTime >= nextAcoustics;
        if (sample) nextAcoustics = Time.unscaledTime + .10f;
        float blend = 1f - Mathf.Exp(-15f * Time.unscaledDeltaTime);
        for (int i = 0; i < speakers.Length; i++) {
            var source = voices[i];
            if (!source.isPlaying) continue;
            var walker = speakers[i];
            if (!walker || !walker.isActiveAndEnabled || (walker.Down && Spoken(playingCue[i]))) {
                source.Stop();
                continue;
            }
            Vector3 mouth = walker.Down ? source.transform.position : walker.HeadCenter;
            source.transform.position = mouth;
            if (sample) SampleStreet(i, mouth);
            source.volume = Mathf.Lerp(source.volume, targetVolume[i], blend);
            filters[i].cutoffFrequency = Mathf.Lerp(filters[i].cutoffFrequency, targetCutoff[i], blend);
        }
    }

    internal void Recover(CityWalker walker, Vector3 point) {
        Impacts.Scuff(point);
        Sound(PedestrianVoiceBank.Cue.Effort,walker,point + Vector3.up*.75f);
    }

    internal void Sound(PedestrianVoiceBank.Cue cue, CityWalker walker, Vector3 point) {
        int id = walker.Id;
        bool spoken = Spoken(cue);
        bool contact = cue == PedestrianVoiceBank.Cue.Contact;
        if (!crowd.Session.Ready || (point - crowd.Session.lens.transform.position).sqrMagnitude >= VoiceRange * VoiceRange) return;
        if (contact) {
            if (contactReady.TryGetValue(id, out var ready) && Time.time < ready) return;
        } else if (Time.time < (spoken ? nextSpoken : nextVoice)) return;
        int slot = -1;
        for (int i = 0; i < voices.Length; i++) {
            if (!voices[i].isPlaying) { if (slot < 0) slot = i; continue; }
            if (speakers[i] != walker) continue;
            // A walker can finish a flinch with a spoken reaction to the same close pass.
            if (!contact && (!spoken || Spoken(playingCue[i]) || playingCue[i] == PedestrianVoiceBank.Cue.Contact)) return;
            slot = i;
            break;
        }
        if (slot < 0 && contact) {
            for (int i=0;i<voices.Length;i++) if (playingCue[i]!=PedestrianVoiceBank.Cue.Contact) {slot=i;break;}
        }
        if (slot < 0) return;
        var source = voices[slot];
        if (spoken) {
            if (speakerReady.TryGetValue(id, out var readyAt) && Time.time < readyAt) return;
            if (speechRandom.NextDouble() >= SpeechChance[(int)cue]) return;
        }
        var clip = calls.Next(id,(int)cue,walker.OutfitName);
        if (!clip) return;
        speakers[slot] = walker;
        playingCue[slot] = cue;
        if (contact) contactReady[id] = Time.time + .7f;
        nextVoice = Time.time + (spoken ? Mathf.Clamp(.95f + .32f * clip.length, 1.25f, 2.1f) : .8f);
        if (spoken) {
            nextSpoken = Time.time + Mathf.Max(clip.length + .35f, 2.75f + (float)speechRandom.NextDouble() * 1.5f);
            speakerReady[id] = Time.time + 11f;
        }
        vocalGain[slot] = contact ? .43f : spoken ? .30f : .27f;
        SampleStreet(slot, point);
        source.volume = targetVolume[slot];
        filters[slot].cutoffFrequency = targetCutoff[slot];
        source.transform.position = point;
        source.pitch = .98f + (id % 5) * .008f;
        source.clip = clip;
        source.Play();
    }
}
