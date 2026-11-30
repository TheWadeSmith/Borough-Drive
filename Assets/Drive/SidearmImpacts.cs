using UnityEngine;

// One world-space particle cloud and a small ring of spatial voices per district.
public sealed class SidearmImpacts : MonoBehaviour
{
    readonly AudioSource[] voices=new AudioSource[4];
    AudioClip pavement,panel,plate,pop;
    ParticleSystem dust;
    Material dustMaterial;
    int nextVoice;

    public void Initialize(){
        pavement=Resources.Load<AudioClip>("Sidearm/Pavement");
        panel=Resources.Load<AudioClip>("Sidearm/Panel");
        plate=Resources.Load<AudioClip>("Sidearm/Plate");
        pop=Resources.Load<AudioClip>("Sidearm/TirePop");
        for(int i=0;i<voices.Length;i++){
            var go=new GameObject("Impact voice");go.transform.SetParent(transform,false);
            var voice=DriveSound.Source(go,DriveSound.Bus.Effects);voice.playOnAwake=false;voice.spatialBlend=1;
            voice.dopplerLevel=0;voice.minDistance=3;voice.maxDistance=42;voices[i]=voice;
        }
        dust=new GameObject("Pavement dust").AddComponent<ParticleSystem>();dust.transform.SetParent(transform,false);
        dust.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
        var main=dust.main;main.playOnAwake=false;main.loop=true;main.maxParticles=96;main.simulationSpace=ParticleSystemSimulationSpace.World;
        var emission=dust.emission;emission.enabled=false;var shape=dust.shape;shape.enabled=false;
        var fade=dust.colorOverLifetime;fade.enabled=true;
        var gradient=new Gradient();gradient.SetKeys(new[]{new GradientColorKey(Color.white,0),new GradientColorKey(Color.white,1)},
            new[]{new GradientAlphaKey(.85f,0),new GradientAlphaKey(.42f,.40f),new GradientAlphaKey(0,1)});
        fade.color=gradient;
        var size=dust.sizeOverLifetime;size.enabled=true;size.size=new ParticleSystem.MinMaxCurve(1,AnimationCurve.Linear(0,.42f,1,1.65f));
        dustMaterial=new Material(Resources.Load<Shader>("Sidearm/PavementDust"));
        dust.GetComponent<ParticleSystemRenderer>().sharedMaterial=dustMaterial;dust.Play();
    }
    internal void Clash(Vector3 point)=>Sound(plate,point,.85f);
    public bool Play(DistrictSession session,Collider surface,Vector3 point,Vector3 normal){
        if(session.Course&&session.Course.IsPlate(surface)){
            Sound(plate,point,.57f);return true;
        }
        var body=surface.attachedRigidbody;
        if(body&&(body==session.Car.Body||body.GetComponent<RemoteCoupe>()||session.Traffic.OwnsBody(body))){
            Sound(panel,point,.60f);return true;
        }
        string label=surface.name;
        if(!(label.StartsWith("Road bed")||label.StartsWith("Sidewalks")||label.StartsWith("Granite curbs")||
            label.StartsWith("Mapped paving")||label.StartsWith("Walkways")))return true;
        Sound(pavement,point,.36f);
        for(int i=0;i<9;i++){
            var scatter=Vector3.ProjectOnPlane(Random.insideUnitSphere,normal);
            var particle=new ParticleSystem.EmitParams{
                position=point+normal*.045f+scatter*.032f,
                velocity=normal*Random.Range(.14f,.47f)+scatter*.38f+Vector3.up*.10f,
                startLifetime=Random.Range(.23f,.42f),startSize=Random.Range(.10f,.21f),
                rotation=Random.Range(0,360),startColor=new Color(.62f,.58f,.52f,.78f)
            };
            dust.Emit(particle,1);
        }
        return false;
    }
    public void TirePop(Vector3 point)=>Sound(pop,point,.70f);
    void Sound(AudioClip clip,Vector3 point,float gain){
        var voice=voices[nextVoice];nextVoice=(nextVoice+1)%voices.Length;
        voice.transform.position=point;voice.clip=clip;voice.pitch=clip==plate?1:Random.Range(.95f,1.05f);
        voice.volume=gain;voice.Play();
    }
    void OnDestroy(){if(dustMaterial)Destroy(dustMaterial);}
}
