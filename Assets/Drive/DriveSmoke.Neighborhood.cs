using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

public partial class DriveSmoke
{
    internal static Gamepad CheckPad {get;private set;}
    internal static Gamepad CareerPad()=>CheckPad=InputSystem.AddDevice<Gamepad>();
    [Serializable] sealed class Journey {public Vector2[] road;public Vector2 door;public bool hasDoor;}
    IEnumerator NeighborhoodRun(DistrictSession s){
        var path=Path.Combine(folder,"journey.json");
        if(!File.Exists(path))yield break;
        var plan=JsonUtility.FromJson<Journey>(File.ReadAllText(path));
        string log=Path.Combine(folder,"journey-result.txt");
        File.WriteAllText(log,"District "+s.Location.name+"\n");
        void Note(string line)=>File.AppendAllText(log,line+"\n");
        InputSystem.settings.backgroundBehavior=InputSettings.BackgroundBehavior.IgnoreFocus;
        var pad=InputSystem.AddDevice<Gamepad>();CheckPad=pad;var car=s.Car;
        Vector2 XZ(Vector3 p)=>new Vector2(p.x,p.z);
        void Input(GamepadState state)=>InputSystem.QueueStateEvent(pad,state);
        s.Traffic.SetDensity(PopulationScale.Normal,false);
        while(car.View!=1)car.SwitchCamera();
        var waypoints=new List<Vector2>();
        if(plan.road!=null&&plan.road.Length>=2){
            waypoints.AddRange(plan.road);
            var direction=(plan.road[1]-plan.road[0]).normalized;
            var start=plan.road[0];
            car.Unstuck(new Vector3(start.x,s.Map.ground.Height(start.x,start.y)+.23f,start.y),Quaternion.LookRotation(new Vector3(direction.x,0,direction.y)));
            yield return new WaitForSecondsRealtime(1.3f);
        }else{
            var routes=JsonUtility.FromJson<CircuitSet>(s.Location.Load<TextAsset>("TrafficRoutes").text).routes;
            float best=float.PositiveInfinity;TrafficCircuit lane=null;int begin=0;
            foreach(var route in routes)for(int i=0;i<route.points.Length;i++){
                var delta=route.points[(i+1)%route.points.Length]-route.points[i];
                var score=Vector2.Distance(route.points[i],XZ(car.transform.position))+8*(1-Vector2.Dot(delta.normalized,XZ(car.transform.forward)));
                if(score<best){best=score;lane=route;begin=i;}
            }
            if(lane==null){Note("No connected route");yield break;}
            for(float distance=3;distance<=135;distance+=3)waypoints.Add(lane.At(begin*lane.step+distance));
            Vector2 last=waypoints[waypoints.Count-1];
            var heading=(last-waypoints[waypoints.Count-2]).normalized;
            waypoints.Add(last+4*heading+new Vector2(heading.y,-heading.x)*(s.Map.drivingSide=="left"?-1.3f:1.3f));
        }
        var first=XZ(car.transform.position);int index=0;float end=Time.realtimeSinceStartup+115;
        float lastAdvance=Time.realtimeSinceStartup;
        int bypass=0;
        var times=new List<float>();var streets=new List<string>();
        while(index<waypoints.Count&&Time.realtimeSinceStartup<end){
            var pos=XZ(car.transform.position);
            if(Vector2.Distance(pos,waypoints[index])<(index==waypoints.Count-1?2.4f:5)){index++;lastAdvance=Time.realtimeSinceStartup;bypass=0;continue;}
            var target=waypoints[index]-pos;
            if(car.Speed<.8f&&Time.realtimeSinceStartup-lastAdvance>9&&bypass==0){
                // Check the other side of the obstruction before steering around it.
                foreach(int side in new[]{-1,1}){
                    var offset=car.transform.right*side*2.7f;var ahead=car.transform.forward;
                    var from=car.Body.position+Vector3.up*.8f+offset;
                    if(!Physics.SphereCast(from,.72f,ahead,out _,12,Physics.DefaultRaycastLayers,QueryTriggerInteraction.Ignore)){
                        bypass=side;break;
                    }
                }
            }
            if(bypass!=0){target+=XZ(car.transform.right)*bypass*3.3f;if(car.Speed>3)bypass=0;}
            var turn=Vector3.SignedAngle(car.transform.forward,new Vector3(target.x,0,target.y),Vector3.up);
            float desired=Mathf.Lerp(6.7f,2.8f,Mathf.Clamp01(Mathf.Abs(turn)/45));
            Input(new GamepadState{leftStick=new Vector2(Mathf.Clamp(turn/27,-1,1),0),rightTrigger=car.Speed<desired?.83f:0,leftTrigger=car.Speed>desired+1?.4f:0});
            if(streets.Count==0||streets[streets.Count-1]!=s.Street)streets.Add(s.Street);
            yield return null;times.Add(Time.unscaledDeltaTime*1000);
        }
        end=Time.realtimeSinceStartup+4;
        while(car.Speed>.15f&&Time.realtimeSinceStartup<end){Input(new GamepadState().WithButton(GamepadButton.South));yield return null;}
        Input(default);yield return null;
        times.Sort();if(times.Count>0)Note($"Drive samples {times.Count}, median {times[times.Count/2]:F1} ms, p99 {times[(int)((times.Count-1)*.99f)]:F1} ms, max {times[times.Count-1]:F1} ms");
        Note($"Waypoints {index}/{waypoints.Count}; displacement {Vector2.Distance(first,XZ(car.transform.position)):F1} m; parked speed {car.Speed:F2} m/s; {string.Join(" / ",streets)}");
        var camera=s.lens;Capture(camera,camera.transform.position,camera.transform.position+camera.transform.forward,Path.Combine(folder,"Destination approach.jpg"),camera.fieldOfView);
        var foot=s.Foot;
        Input(new GamepadState().WithButton(GamepadButton.West));yield return null;yield return null;Input(default);
        yield return new WaitForSecondsRealtime(1.6f);
        if(foot.Mode!=DriverMode.Walking){Note("Could not exit the car: "+foot.Mode);yield break;}
        Vector3 exit=foot.Position;var nav=new NavMeshPath();Vector3[] corners=null;
        if(NavMesh.SamplePosition(exit,out var startHit,14,PedestrianCrowd.WalkOnly)){
            float rank=float.MaxValue;
            foreach(var p in s.Crowd.District.destinations){
                float dist=Vector2.Distance(XZ(p),XZ(exit));
                if(dist<35||dist>125)continue;
                float score=plan.hasDoor?Vector2.Distance(plan.door,XZ(p)):Mathf.Abs(70-dist);
                if(score>=rank||!NavMesh.CalculatePath(startHit.position,p,PedestrianCrowd.WalkOnly,nav)||nav.status!=NavMeshPathStatus.PathComplete)continue;
                corners=nav.corners;rank=score;
            }
        }
        Note($"Exit at {foot.Position:F1}, route length {(corners==null?0:corners.Length)} corners");
        if(corners==null){Note("No continuous walk to a block destination from parking");yield break;}
        var steps=new List<Vector3>(corners);
        int outbound=steps.Count;
        for(int i=corners.Length-2;i>=0;i--)steps.Add(corners[i]);steps.Add(exit);
        index=0;end=Time.realtimeSinceStartup+120;float far=0;
        Vector3 lastWalk=foot.Position;float nextCheck=Time.realtimeSinceStartup+1.2f;
        Vector3 detour=Vector3.zero;float detourUntil=0;int attempts=0;
        while(index<steps.Count&&Time.realtimeSinceStartup<end){
            if(index==steps.Count-1)steps[index]=car.transform.TransformPoint(new Vector3(-1.75f,0,-.18f));
            var offset=steps[index]-foot.Position;offset.y=0;
            if(offset.magnitude<(index==steps.Count-1?1.05f:.82f)){
                index++;if(index==outbound)ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Walk destination.png"));
                continue;
            }
            if(Time.realtimeSinceStartup>=nextCheck){
                bool stalled=Vector2.Distance(XZ(lastWalk),XZ(foot.Position))<.45f;
                lastWalk=foot.Position;nextCheck=Time.realtimeSinceStartup+1.2f;
                if(stalled){
                    Vector3 side=Vector3.Cross(Vector3.up,offset.normalized);
                    detour=(attempts++%4<2?side:-side)-offset.normalized*.32f;
                    detourUntil=Time.realtimeSinceStartup+.85f;
                }
            }
            if(Time.realtimeSinceStartup<detourUntil)offset=detour;
            Vector3 aim=foot.Aim;aim.y=0;
            var local=Quaternion.Inverse(Quaternion.LookRotation(aim))*offset.normalized;
            Input(new GamepadState{leftStick=new Vector2(local.x,local.z)}.WithButton(GamepadButton.LeftStick));
            far=Mathf.Max(far,Vector2.Distance(XZ(exit),XZ(foot.Position)));
            yield return null;
        }
        Input(default);yield return null;
        Input(new GamepadState().WithButton(GamepadButton.West));yield return null;yield return null;Input(default);yield return new WaitForSecondsRealtime(1.6f);
        Note($"Walked {far:F1} m from the door; path corners {index}/{steps.Count}; returned to car {foot.Mode==DriverMode.Driving}");
        CheckPad=null;InputSystem.RemoveDevice(pad);
    }
}
