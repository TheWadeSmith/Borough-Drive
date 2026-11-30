using UnityEngine;

public sealed class CarHorn : MonoBehaviour
{
    static AudioClip tone;
    AudioSource source;
    void Awake(){
        if(!tone){
            const int hz=24000;var samples=new float[hz];
            for(int i=0;i<hz;i++){
                float t=i*2*Mathf.PI/hz;
                samples[i]=.32f*Mathf.Sin(405*t)+.28f*Mathf.Sin(486*t)+.12f*Mathf.Sin(810*t)+.08f*Mathf.Sin(972*t);
            }
            tone=AudioClip.Create("Two-tone horn",hz,1,hz,false);tone.SetData(samples,0);
        }
        source=DriveSound.Source(gameObject,DriveSound.Bus.Vehicles);source.clip=tone;source.loop=true;source.playOnAwake=false;
        source.spatialBlend=.88f;source.minDistance=4;source.maxDistance=65;source.volume=.35f;
    }
    public void Set(bool pressed){if(pressed&&!source.isPlaying)source.Play();else if(!pressed&&source.isPlaying)source.Stop();}
}
