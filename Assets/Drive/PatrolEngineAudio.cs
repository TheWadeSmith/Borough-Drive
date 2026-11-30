using UnityEngine;

public sealed class PatrolEngineAudio : MonoBehaviour
{
    VehicleEngineVoice voice;
    VehicleWear wear;
    Camera listener;
    Vector3 previous;
    float elapsed,speed;
    void Start(){listener=Camera.main;wear=GetComponent<VehicleWear>();voice=VehicleEngineVoice.Attach(transform);}
    void OnEnable(){previous=transform.position;elapsed=speed=0;}
    void LateUpdate(){
        elapsed+=Time.deltaTime;
        if(elapsed>=.12f){
            float travel=Vector3.Distance(transform.position,previous);
            speed=travel>12?0:travel/elapsed;
            previous=transform.position;elapsed=0;
        }
        float distance=listener?Vector3.Distance(listener.transform.position,transform.position):0;
        float gain=.85f*(1-Mathf.InverseLerp(50,85,distance));
        voice.Road(8,speed,-1,wear.Condition>0&&gain>0,false,false,gain);
    }
}

