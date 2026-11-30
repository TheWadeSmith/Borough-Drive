using UnityEngine;

internal sealed class ParkFootsteps
{
    AudioClip gravel,earth,wood;
    public AudioClip At(Vector3 feet){
        if(!Physics.Raycast(feet+Vector3.up*.55f,Vector3.down,out var hit,1.4f,1,QueryTriggerInteraction.Ignore))return null;
        var name=hit.collider.name;
        if(name.StartsWith("District finish gravel"))return gravel?gravel:gravel=Make(1);
        if(name.StartsWith("District finish earth"))return earth?earth:earth=Make(2);
        if(name.StartsWith("District finish boardwalk"))return wood?wood:wood=Make(3);
        return null;
    }
    static AudioClip Make(int surface){
        const int hz=22050;
        var random=new System.Random(632+surface);
        var samples=new float[hz/5];
        float low=0,crunch=0;
        for(int i=0;i<samples.Length;i++){
            float t=(float)i/hz;
            float noise=(float)random.NextDouble()*2-1;
            low=Mathf.Lerp(low,noise,surface==2?.095f:.32f);
            if(random.NextDouble()<.003 && t<.12f)crunch=(float)random.NextDouble();
            crunch*=.95f;
            float impact=Mathf.Sin(2*Mathf.PI*t*(surface==3?140:69))*Mathf.Exp(-t*43);
            float texture=surface==1?low*.72f+noise*crunch:surface==2?low*.65f:low*.15f+Mathf.Sin(t*1690)*Mathf.Exp(-t*52)*.22f;
            samples[i]=Mathf.Min(1,t*420)*(impact*.48f+texture*Mathf.Exp(-t*28))*(1-i/(float)samples.Length);
        }
        var clip=AudioClip.Create("Path footfall "+surface,samples.Length,1,hz,false);
        clip.SetData(samples,0);return clip;
    }
    public void Dispose(){Object.Destroy(gravel);Object.Destroy(earth);Object.Destroy(wood);}
}
