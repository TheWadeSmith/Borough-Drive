using UnityEngine;

// Persistent engine fire follows the vehicle's replicated wear state.
public sealed class VehicleFire : MonoBehaviour
{
    ParticleSystem flames;
    Light glow;
    public static void Burst(Vector3 position){
        var bank=StreetArsenal.Current;
        if(bank.explosion){
            var effect=Object.Instantiate(bank.explosion,position,Quaternion.identity);
            effect.name="Launcher explosion";
            effect.transform.localScale*=2.3f;
            foreach(var system in effect.GetComponentsInChildren<ParticleSystem>(true)){
                var main=system.main;
                main.scalingMode=ParticleSystemScalingMode.Hierarchy;
            }
            Object.Destroy(effect,4);
        }
        if(bank.burst){
            var burst=new GameObject("Blast audio");
            burst.transform.position=position;
            var voice=DriveSound.Source(burst,DriveSound.Bus.Effects);
            voice.spatialBlend=1;voice.clip=bank.burst;voice.volume=StreetArsenal.BlastGain;
            voice.Play();Object.Destroy(burst,bank.burst.length);
        }
    }
    public void SetBurn(bool burning,int model){
        if(!burning){
            if(flames)flames.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
            if(glow)glow.enabled=false;
            enabled=false;return;
        }
        if(!flames)Build();
        enabled=true;
        flames.transform.localPosition=new Vector3(0,Mathf.Min(.80f,CoupeBody.RoofHeight(model)*.53f),DriveCar.LengthScale(model)*1.05f);
        glow.enabled=true;
        if(gameObject.activeInHierarchy&&!flames.isPlaying)flames.Play();
    }
    void Build(){
        var root=new GameObject("Engine flames");
        root.transform.SetParent(transform,false);
        flames=root.AddComponent<ParticleSystem>();
        flames.Stop(true,ParticleSystemStopBehavior.StopEmittingAndClear);
        var main=flames.main;main.loop=true;main.playOnAwake=false;main.maxParticles=95;
        main.simulationSpace=ParticleSystemSimulationSpace.World;
        main.startLifetime=new ParticleSystem.MinMaxCurve(.34f,.78f);
        main.startSpeed=new ParticleSystem.MinMaxCurve(.5f,1.65f);
        main.startSize=new ParticleSystem.MinMaxCurve(.32f,.74f);main.startColor=Color.white;
        var em=flames.emission;em.rateOverTime=46;
        var shape=flames.shape;shape.shapeType=ParticleSystemShapeType.Box;shape.scale=new Vector3(1.15f,.15f,.90f);
        var drift=flames.velocityOverLifetime;drift.enabled=true;
        drift.x=new ParticleSystem.MinMaxCurve(-.20f,.20f);drift.y=new ParticleSystem.MinMaxCurve(1.55f,2.45f);drift.z=new ParticleSystem.MinMaxCurve(-.14f,.14f);
        var color=flames.colorOverLifetime;color.enabled=true;
        var g=new Gradient();g.SetKeys(new[]{new GradientColorKey(new Color(1,.91f,.36f),0),new GradientColorKey(new Color(1,.41f,.045f),.35f),new GradientColorKey(new Color(.83f,.11f,.015f),.77f),new GradientColorKey(new Color(.16f,.05f,.035f),1)},
            new[]{new GradientAlphaKey(.95f,0),new GradientAlphaKey(.84f,.46f),new GradientAlphaKey(0,1)});color.color=g;
        var size=flames.sizeOverLifetime;size.enabled=true;size.size=new ParticleSystem.MinMaxCurve(1,AnimationCurve.EaseInOut(0,1,1,.15f));
        var sheet=flames.textureSheetAnimation;sheet.enabled=true;sheet.numTilesX=10;sheet.numTilesY=5;
        sheet.frameOverTime=new ParticleSystem.MinMaxCurve(1,AnimationCurve.Linear(0,.08f,1,.86f));
        var renderer=flames.GetComponent<ParticleSystemRenderer>();renderer.sharedMaterial=StreetArsenal.Current.flame;renderer.sortingFudge=1;
        glow=root.AddComponent<Light>();glow.type=LightType.Point;glow.range=5;glow.color=new Color(1,.36f,.065f);
        glow.shadows=LightShadows.None;glow.renderMode=LightRenderMode.ForceVertex;
    }
    void Update(){if(glow)glow.intensity=1.8f+.72f*Mathf.PerlinNoise(transform.position.x*.17f+transform.position.z*.06f,Time.time*14f);}
    void OnEnable(){if(flames&&gameObject.activeInHierarchy&&!flames.isPlaying)flames.Play();}
}
