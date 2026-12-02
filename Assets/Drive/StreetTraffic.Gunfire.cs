using UnityEngine;

public sealed partial class StreetTraffic
{
    const float GunfirePanicSeconds=7f;
    const float NearMissRange=80f;
    const float NearMissMargin=.85f;
    const float EvasiveLaneOffset=3f;

    // Keep the existing top panic pace even on a faster posted road.
    static float GunfireCruiseTarget(float cruise,bool panicking)=>panicking?Mathf.Min(cruise*1.65f,17.5f):cruise;

    internal void ObserveGunfire(Vector3 origin,Vector3 direction,float impactDistance,VehicleWear struck){
        if(Watching)return;
        if(struck&&struck.Traffic==this&&struck.Slot<Count&&CanFleeGunfire(struck.Slot)){
            StartGunfirePanic(struck.Slot,origin+direction*impactDistance);
        }
        float length=Mathf.Min(NearMissRange,impactDistance);
        for(int i=0;i<Count;i++){
            var c=cars[i];
            if(struck==c.wear||!c.body.gameObject.activeSelf||c.parked.valid)continue;
            var center=c.body.position+c.body.rotation*c.hull.center;
            if(!TryGunfireProjection(origin,direction,length,center,out var near))continue;
            var hull=c.hull.ClosestPoint(near);
            if((near-hull).sqrMagnitude>NearMissMargin*NearMissMargin||!CanFleeGunfire(i))continue;
            if(Physics.Linecast(near,hull,out var cover,Physics.AllLayers,QueryTriggerInteraction.Ignore)&&cover.rigidbody!=c.body)continue;
            StartGunfirePanic(i,near);
        }
    }
    bool CanFleeGunfire(int id){
        var c=cars[id];
        return c.body.gameObject.activeSelf&&!c.parked.valid&&c.outfit>=0&&!c.officerOutside&&
            !c.responding&&!c.wantsOut&&!c.wear.Burning&&c.wear.Condition>0&&ModelAt(id)!=8;
    }
    static bool TryGunfireProjection(Vector3 origin,Vector3 direction,float length,Vector3 center,out Vector3 near){
        float along=Vector3.Dot(center-origin,direction);
        near=origin+direction*along;
        return along>=0&&along<=length;
    }
    void StartGunfirePanic(int slot,Vector3 threat){
        var c=cars[slot];
        float now=Time.time;
        if(now>=c.panicUntil){
            QueueCabinGunfire(slot);
            float side=Vector3.Dot(threat-c.body.position,c.body.rotation*Vector3.right);
            c.panicSide=side>=0?-1:1;
            c.panicLaneOffset=0;
            c.nextPanicLaneCheck=0;
            c.nextSense=0;
        }
        c.panicUntil=now+GunfirePanicSeconds;
    }

    // Compare the physical body with the commanded lane position even during a lane change.
    Vector3 TrafficTrackingPoint(Vehicle c){
        var center=Position(c,0);
        if(c.panicOffset!=0&&!c.rejoining&&!c.gliding&&c.bypassSide==0)
            center+=Rotation(c)*Vector3.right*c.panicOffset;
        return center;
    }
    void ApplyPanicSteering(int id,Vehicle c,ref Vector3 center,ref Quaternion heading){
        if(c.rejoining||c.gliding||c.bypassSide!=0||Time.fixedTime<c.recoverUntil)return;
        var right=heading*Vector3.right;
        var fromCenter=c.body.position-center;
        bool nearCenter=fromCenter.sqrMagnitude<1.25f*1.25f;
        if((fromCenter-right*c.panicOffset).sqrMagnitude>=1.25f*1.25f){
            // Collision recovery can hand back a centered car with an old lateral intent.
            if(!nearCenter)return;
            c.panicOffset=c.panicLaneOffset=0;
        }
        float now=Time.time;
        bool movingUnderFire=now<c.panicUntil&&c.speed>1.5f&&!c.signalHold&&
            !CrossesControl(c,c.distance,Mathf.Max(10,c.speed*1.8f));
        float wanted=0;
        if(movingUnderFire){
            if(now>=c.nextPanicLaneCheck&&c.speed>=4){
                c.nextPanicLaneCheck=now+1;
                if(FindTravelLane(c)){
                    float first=c.panicLaneOffset!=0?c.panicLaneOffset:c.panicSide*EvasiveLaneOffset;
                    c.panicLaneOffset=PanicLaneClear(c,first)?first:PanicLaneClear(c,-first)?-first:0;
                }else c.panicLaneOffset=0;
            }
            wanted=c.panicLaneOffset+Mathf.Sin(c.distance*.24f+id)*.55f;
        }else c.panicLaneOffset=0;
        float dt=Time.fixedDeltaTime;
        float previous=c.panicOffset;
        float next=Mathf.MoveTowards(previous,wanted,dt*2.1f);
        bool movingIntoLane=Mathf.Abs(next)>1.25f&&Mathf.Abs(next)>Mathf.Abs(previous);
        if(next!=previous&&(!movingIntoLane||c.passStreet!=null)&&CorridorClear(c,center+right*next,heading,movingIntoLane,true))
            c.panicOffset=next;
        center+=right*c.panicOffset;
        float yaw=Mathf.Atan2(c.panicOffset-previous,Mathf.Max(.04f,c.speed*dt))*Mathf.Rad2Deg;
        heading*=Quaternion.Euler(0,Mathf.Clamp(yaw,-14,14),0);
    }
    bool PanicLaneClear(Vehicle c,float offset){
        for(int ahead=4;ahead<=12;ahead+=4){
            var at=Position(c,ahead);
            var lane=Position(c,ahead+1)-Position(c,ahead-1);
            if(lane.sqrMagnitude<.25f)return false;
            var heading=Quaternion.LookRotation(lane);
            if(!CorridorClear(c,at+heading*Vector3.right*offset,heading,true,true))return false;
        }
        return true;
    }
}
