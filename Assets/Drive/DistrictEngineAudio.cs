using UnityEngine;

// Reads replicated and local state after pose updates without owning vehicle controls.
[DefaultExecutionOrder(200)]
public sealed class DistrictEngineAudio : MonoBehaviour
{
    DistrictSession session;
    readonly int[] slots={-1,-1,-1,-1};
    readonly float[] distances=new float[4];
    readonly int[] nearest=new int[4];
    readonly VehicleEngineVoice[] voices=new VehicleEngineVoice[4];
    VehicleEngineVoice peerRoad,localAir,peerAir;
    float nextTraffic;
    void Awake()=>session=GetComponent<DistrictSession>();

    void LateUpdate(){
        if(!session.Ready||!session.Foot||!session.Link||!session.Traffic){Silence();return;}
        var peer=session.Link.Peer;
        var friend=session.Link.Friend;
        TrackAircraft(ref localAir,session.Foot.Aircraft,session.Foot.Mode==DriverMode.Flying,true);
        TrackAircraft(ref peerAir,peer?peer.Plane:null,peer&&friend.mode==DriverMode.Flying,false);
        if(peer){
            var rig=Bind(ref peerRoad,peer.transform);
            rig.Road(peer.ModelType,peer.Velocity.magnitude,-1,!peer.OnFoot&&peer.Wear.Condition>0&&!friend.carStored&&(peer.transform.position-session.lens.transform.position).sqrMagnitude<85*85,false,false,.82f);
        }else if(peerRoad)peerRoad.Stop();
        if(Time.time>=nextTraffic){nextTraffic=Time.time+.22f;ChooseTraffic();}
        for(int i=0;i<slots.Length;i++){
            if(!voices[i]||slots[i]<0)continue;
            int slot=slots[i];
            var tr=session.Traffic.VehicleTransform(slot);
            if(!tr||!voices[i].transform.IsChildOf(tr)){voices[i].Stop();continue;}
            var car=session.Traffic;
            bool running=!car.Parked(slot)&&tr.GetComponent<VehicleWear>().Condition>0;
            float dist=Vector3.Distance(tr.position,session.lens.transform.position);
            voices[i].Road(car.ModelAt(slot),car.SpeedAt(slot),-1,running,false,false,.64f*(1-Mathf.InverseLerp(40,68,dist)));
        }
    }

    static VehicleEngineVoice Bind(ref VehicleEngineVoice voice,Transform owner){
        if(voice&&voice.transform.parent==owner)return voice;
        if(voice)voice.Stop();
        voice=owner.GetComponentInChildren<VehicleEngineVoice>(true);
        if(!voice)voice=VehicleEngineVoice.Attach(owner);
        return voice;
    }

    void TrackAircraft(ref VehicleEngineVoice voice,CityAircraft craft,bool pilot,bool local){
        if(craft==null||!craft.hull){if(voice)voice.Stop();return;}
        if(!pilot&&!voice)return;
        float distance=(craft.hull.position-session.lens.transform.position).magnitude;
        Bind(ref voice,craft.hull).Aircraft(craft,pilot,local,local?1:1-Mathf.InverseLerp(170,270,distance));
    }

    void ChooseTraffic(){
        var cars=session.Traffic;
        Vector3 eye=session.lens.transform.position;
        for(int i=0;i<nearest.Length;i++){nearest[i]=-1;distances[i]=68*68;}
        for(int id=0;id<cars.Count;id++){
            var tr=cars.VehicleTransform(id);
            if(!tr||cars.Parked(id))continue;
            float distance=(tr.position-eye).sqrMagnitude;
            // A small preference for an already audible car avoids swapping at ties.
            if(System.Array.IndexOf(slots,id)>=0)distance*=.90f;
            for(int n=0;n<nearest.Length;n++){
                if(distance>=distances[n])continue;
                for(int j=nearest.Length-1;j>n;j--){nearest[j]=nearest[j-1];distances[j]=distances[j-1];}
                nearest[n]=id;distances[n]=distance;break;
            }
        }
        for(int i=0;i<slots.Length;i++){
            if(slots[i]<0||System.Array.IndexOf(nearest,slots[i])>=0)continue;
            if(voices[i]){voices[i].Stop();voices[i].transform.SetParent(transform,false);}
            slots[i]=-1;
        }
        foreach(int id in nearest){
            if(id<0||System.Array.IndexOf(slots,id)>=0)continue;
            int free=System.Array.IndexOf(slots,-1);
            slots[free]=id;
            var owner=cars.VehicleTransform(id);
            if(!voices[free])voices[free]=VehicleEngineVoice.Attach(owner);
            else voices[free].transform.SetParent(owner,false);
        }
    }

    void Silence(){
        if(peerRoad)peerRoad.Stop();
        if(localAir)localAir.Stop();
        if(peerAir)peerAir.Stop();
        for(int i=0;i<voices.Length;i++){if(voices[i]&&slots[i]>=0){voices[i].Stop();voices[i].transform.SetParent(transform,false);}slots[i]=-1;}
        nextTraffic=0;
    }
    void OnDisable()=>Silence();
}

