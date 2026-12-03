using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

public sealed partial class DriverCareer
{
    string maneuver="",navigationDetail="",routeName="";
    float nextGps;
    Vector3? manualPoint;
    bool lastWalking,noLegalRoute,noLegalDrivingPath,walkingPathOutside;
    // Shorter wrong-way figures come from snapping a car or curb to the road centreline.
    const float NoticeableWrongWay=8;
    Vector3 goal;
    internal string GpsInstruction=>maneuver;
    internal string GpsDestination{
        get{
            var j=Following();
            return j!=null&&j.district==session.Location.id
                ?(j.scared?"Safe exit at ":j.aboard?"Drop off at ":"Pick up at ")+j.Target.name
                :guidance!=null?"Map waypoint":null;
        }
    }
    internal Vector3? GpsGoal=>guidance!=null?goal:(Vector3?)null;
    internal void SetManualGps(Vector3? point){
        if(point.HasValue&&session.Ready)EnsureMap();
        manualPoint=point;routeJob=-1;nextGps=0;
        if(!point.HasValue&&!Active){guidance=null;maneuver="";}
    }
    CareerJob Following(){
        if(!Active)return null;var a=Mine;
        if(focusedJob<a.jobs.Count&&a.jobs[focusedJob].district==session.Location.id)return a.jobs[focusedJob];
        int local=a.jobs.FindIndex(j=>j.district==session.Location.id);
        if(local>=0){focusedJob=local;return a.jobs[local];}
        foreach(var account in shift.accounts)foreach(var job in account.jobs)if(job.helper==LocalKey&&job.district==session.Location.id)return job;
        return null;
    }
    static string Units(float metres)=>metres>=1000?(metres/1000).ToString("0.0")+" km":Mathf.RoundToInt(metres)+" m";
    internal void Navigate(){
        var j=Following();bool job=j!=null&&j.district==session.Location.id;
        if(!job&&!manualPoint.HasValue){guidance=null;routeJob=-1;maneuver="";return;}
        bool walk=session.Foot.Mode==DriverMode.Walking;
        if(job&&j.scared&&!j.hasExitStop){
            guidance=null;routeJob=-1;maneuver="Find a safe curb";navigationDetail="Stop beside a sidewalk · Y to let the rider out";return;
        }
        var dest=job?(walk&&!j.ride?j.Target.door:j.Target.curb):manualPoint.Value;
        var start=session.PlayerPosition;int id=job?j.id:0;
        if(Time.unscaledTime<nextGps&&routeJob==id&&walk==lastWalking&&dest==goal)return;
        nextGps=Time.unscaledTime+.3f;
        bool changed=id!=routeJob||dest!=goal||lastWalking!=walk;
        bool moved=(start-lastRouteOrigin).sqrMagnitude>(walk?2:16);
        if(changed||moved||guidance==null&&Time.unscaledTime>=routeAt){
            routeJob=id;goal=dest;lastWalking=walk;lastRouteOrigin=start;routeAt=Time.unscaledTime+2;
            float wrongWay=0;
            noLegalDrivingPath=false;
            walkingPathOutside=false;
            if(walk){
                var path=new NavMeshPath();guidance=null;
                if(NavMesh.SamplePosition(start,out var from,6,PedestrianCrowd.ReturnMask)&&NavMesh.SamplePosition(dest,out var to,6,PedestrianCrowd.ReturnMask)&&NavMesh.CalculatePath(from.position,to.position,PedestrianCrowd.ReturnMask,path)&&path.status==NavMeshPathStatus.PathComplete){
                    var corners=path.corners;
                    walkingPathOutside=!streets.WalkingRouteInside(start,dest,corners);
                    if(!walkingPathOutside)guidance=new List<Vector3>(corners);
                }
            }else guidance=streets.LegalRoute(start,dest,out wrongWay,out noLegalDrivingPath,session.Car.transform.forward);
            noLegalRoute=wrongWay>NoticeableWrongWay;
            routeName=job?j.Target.street:streets.Road(CareerStreets.Flat(dest)).street;
        }
        float near=Vector3.Distance(start,dest);
        navigationDetail=job?j.Target.name:"Map waypoint";
        bool hasRoute=guidance!=null&&guidance.Count>=2;
        bool closeAcrossBoundary=walk&&!job&&near<4&&
            !streets.WalkingRouteInside(start,dest,System.Array.Empty<Vector3>());
        if(walk&&(walkingPathOutside||closeAcrossBoundary&&!hasRoute)){
            maneuver="No reachable walking path";return;
        }
        if(!job&&!walk&&noLegalDrivingPath){
            maneuver="No legal driving route to waypoint";return;
        }
        if(job&&j.scared&&near<7){maneuver="Stop at the safe curb";navigationDetail="Y   Let passenger out when stopped";return;}
        if(!closeAcrossBoundary&&near<(walk?4:7)){
            maneuver=job?(j.ride?"Stop at the curb":walk?"At the door":"Park here"):"Waypoint reached";
            navigationDetail=job?(j.ride?"Y   "+(j.aboard?"Drop off passenger":"Pick up passenger"):walk?"Y   "+(j.aboard?"Deliver order":"Collect order"):"F   Exit and walk to "+j.Target.name):routeName;return;
        }
        if(!hasRoute){maneuver="Return to a mapped "+(walk?"walkway":"street");return;}
        float total=CareerStreets.Length(guidance);if(walk){maneuver="Walk "+Units(total);return;}
        string warning=noLegalRoute?"Against one-way · ":"";
        Vector3 previous=Vector3.zero;float distance=0;
        // The short first and last segments connect a car or curb to the road centreline.
        for(int i=2;i<guidance.Count-1;i++){
            var step=guidance[i]-guidance[i-1];step.y=0;float length=step.magnitude;if(length<1.5f)continue;
            if(previous==Vector3.zero){
                var facing=session.Car.transform.forward;
                if(Vector3.Dot(facing,step.normalized)<-.7f&&session.Car.Speed>1){maneuver="Turn around when safe";navigationDetail=warning+routeName+" · "+Units(total)+" remaining";return;}
            }else{
                float angle=Vector3.SignedAngle(previous,step,Vector3.up);
                if(Mathf.Abs(angle)>=40){
                    string street=streets.Road(CareerStreets.Flat(guidance[i-1]+step*.5f)).street;
                    maneuver=(angle>0?"Turn right":"Turn left")+" in "+Units(distance);
                    navigationDetail=warning+street+" · "+Units(total)+" to destination";return;
                }
            }
            previous=step;distance+=length;
        }
        maneuver="Continue "+Units(total);
        navigationDetail=warning+(string.IsNullOrWhiteSpace(routeName)?"Destination":routeName)+" · "+(job?(j.ride?"Passenger curb":"Delivery stop"):"Waypoint");
    }
}

