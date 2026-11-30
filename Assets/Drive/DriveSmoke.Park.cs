using System;
using System.IO;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

public partial class DriveSmoke
{
    [Serializable] sealed class ParkPoint {public Vector2 at,look;public string label;}
    [Serializable] sealed class ParkRoute {public string feature;public ParkPoint[] points;}
    IEnumerator ParkWalk(DistrictSession s){
        var route=JsonUtility.FromJson<ParkRoute>(File.ReadAllText(Path.Combine(folder,"park-walk.json")));
        var file=Path.Combine(folder,"Park walk.txt");File.WriteAllText(file,route.feature+"\n");
        void Note(string v)=>File.AppendAllText(file,v+"\n");
        Vector2 XZ(Vector3 p)=>new Vector2(p.x,p.z);
        Vector3 Ground(Vector2 v)=>new Vector3(v.x,s.Map.ground.Height(v.x,v.y),v.y);
        var foot=s.Foot;
        var pad=InputSystem.AddDevice<Gamepad>();CheckPad=pad;
        InputSystem.settings.backgroundBehavior=InputSettings.BackgroundBehavior.IgnoreFocus;
        if(foot.Mode==DriverMode.Driving){
            if(s.Location.name.Contains("Lumsden"))foot.MapTeleport(new Vector2(-34.6f,-179.9f),out _);
            else s.Car.Unstuck(s.Car.Body.position+Vector3.up*.08f,s.Car.transform.rotation);
            yield return new WaitForSecondsRealtime(.55f);
            for(int attempt=0;attempt<5 && foot.Mode==DriverMode.Driving;attempt++){
                if(foot.Interact())break;
                var car=s.Car;car.Unstuck(car.Body.position+car.transform.forward*2,Quaternion.AngleAxis(attempt==3?180:0,Vector3.up)*car.transform.rotation);
                yield return new WaitForSecondsRealtime(.3f);
            }
        }
        float until=Time.realtimeSinceStartup+5;
        while(foot.Mode!=DriverMode.Walking && Time.realtimeSinceStartup<until)yield return null;
        string failure=null;float travelled=0;
        if(foot.Mode!=DriverMode.Walking)failure="Could not exit car: "+foot.Mode;
        else if(!foot.MapTeleport(route.points[0].at,out var why))failure="Sidewalk start: "+why;
        var nav=new NavMeshPath();var moving=new HashSet<int>();var visitors=new HashSet<int>();
        float viewerClock=0;var previous=new Dictionary<int,float>();int busiest=0,busiestView=-1;string busiestMarker="";float busyMedian=0,busyP95=0;
        var frames=new List<float>();float largestError=0;
        var circuitVisitors=new HashSet<int>();var seatedVisitors=new HashSet<int>();
        bool checkBench=File.Exists(Path.Combine(folder,"observe-seats.txt"));
        var benches=checkBench?System.Array.FindAll(s.Crowd.ParkAmenities,o=>o.kind=="bench"):System.Array.Empty<StreetObject>();
        float closestSeat=float.MaxValue,bestApproach=float.MaxValue,seatHeightError=0;
        var seatSeekers=new HashSet<int>();
        int finishes=0;bool materialsOk=true;
        foreach(var renderer in FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None)){
            if(!renderer.name.StartsWith("District finish "))continue;
            finishes++;var m=renderer.sharedMaterial;
            materialsOk &= m && m.shader.isSupported && m.mainTexture && m.GetTexture("_BumpMap") && m.GetTexture("_MetallicGlossMap");
        }
        Note($"Finish mesh groups {finishes}, all PBR maps bound {materialsOk}");
        void Sample(){
            frames.Add(Time.unscaledDeltaTime*1000);
            if(Time.unscaledTime<viewerClock)return;viewerClock=Time.unscaledTime+.4f;
            int near=0;
            foreach(var p in s.Crowd.people){
                if(!p || !p.isActiveAndEnabled || Vector3.Distance(p.FloorPosition,foot.Position)>45)continue;
                near++;
                if(previous.TryGetValue(p.Id,out var dist)&&p.GaitDistance-dist>.25f)moving.Add(p.Id);
                previous[p.Id]=p.GaitDistance;
                if(p.ParkVisitor)visitors.Add(p.Id);
                if(checkBench){
                    var pos=p.FloorPosition;
                    foreach(var bench in benches){
                        float d=Vector2.Distance(new Vector2(bench.x,bench.z),new Vector2(pos.x,pos.z));
                        if(d<closestSeat){closestSeat=d;seatHeightError=pos.y-s.Map.ground.Height(bench.x,bench.z);}
                        if(p.IntendedSeat==bench){bestApproach=Mathf.Min(bestApproach,d);seatSeekers.Add(p.Id);}
                    }
                }
                if(p.FollowingParkCircuit)circuitVisitors.Add(p.Id);
                if(p.SettledOnBench){
                    if(checkBench && seatedVisitors.Count==0){
                        var target=p.FloorPosition+Vector3.up*.88f;
                        var eye=target+p.transform.forward*2.8f+p.transform.right*2.5f+Vector3.up*.78f;
                        Capture(s.lens,eye,target,Path.Combine(folder,"Occupied bench.jpg"),58);
                    }
                    seatedVisitors.Add(p.Id);
                }
            }
            busiest=Mathf.Max(busiest,near);
        }
        for(int i=0;i<route.points.Length && failure==null;i++){
            var step=route.points[i];var origin=foot.Position;
            if(!NavMesh.SamplePosition(origin,out var from,2.6f,PedestrianCrowd.WalkOnly) ||
               !NavMesh.SamplePosition(Ground(step.at),out var to,2.8f,PedestrianCrowd.WalkOnly) ||
               !NavMesh.CalculatePath(from.position,to.position,PedestrianCrowd.WalkOnly,nav) || nav.status!=NavMeshPathStatus.PathComplete){
                failure=$"No connected walk to point {i} from {origin:F2} to {step.at:F2}";break;
            }
            var corners=nav.corners;var last=foot.Position;
            for(int k=1;k<corners.Length && failure==null;k++){
                var dest=corners[k];until=Time.realtimeSinceStartup+8+Vector2.Distance(XZ(foot.Position),XZ(dest))/1.8f;
                float nextCheck=Time.realtimeSinceStartup+1,sideUntil=0;var lastCheck=foot.Position;int attempt=0;
                while(Vector2.Distance(XZ(foot.Position),XZ(dest))>.66f){
                    if(Time.realtimeSinceStartup>until){failure=$"Blocked at point {i}, position {foot.Position:F2}, corner {dest:F2}";break;}
                    var heading=dest-foot.Position;heading.y=0;heading.Normalize();
                    if(Time.realtimeSinceStartup>nextCheck){
                        if(Vector2.Distance(XZ(lastCheck),XZ(foot.Position))<.40f){sideUntil=Time.realtimeSinceStartup+.65f;attempt++;}
                        nextCheck=Time.realtimeSinceStartup+1;lastCheck=foot.Position;
                    }
                    if(Time.realtimeSinceStartup<sideUntil)heading=(Vector3.Cross(Vector3.up,heading)*(attempt%2==0?1:-1)-heading*.12f).normalized;
                    var aim=foot.Aim;aim.y=0;var local=Quaternion.Inverse(Quaternion.LookRotation(aim))*heading;
                    InputSystem.QueueStateEvent(pad,new GamepadState{leftStick=new Vector2(local.x,local.z)}.WithButton(GamepadButton.LeftStick));
                    Sample();yield return null;travelled+=Vector2.Distance(XZ(last),XZ(foot.Position));last=foot.Position;
                }
            }
            InputSystem.QueueStateEvent(pad,new GamepadState());yield return null;
            if(failure!=null)break;
            var err=Vector2.Distance(XZ(foot.Position),step.at);largestError=Mathf.Max(largestError,err);
            if(!String.IsNullOrEmpty(step.label)){
                var eye=foot.Position+Vector3.up*1.62f;var direction=Ground(step.look)+Vector3.up*.95f-eye;
                if(XZ(direction).sqrMagnitude<1)direction=foot.Aim;
                foot.PlayerRig.Visible(false);
                try{Capture(s.lens,eye,eye+direction,Path.Combine(folder,step.label+".jpg"),65);}
                finally{foot.PlayerRig.Visible(true); }
                var dwell=new List<float>();
                int vsync=QualitySettings.vSyncCount,cap=Application.targetFrameRate;
                QualitySettings.vSyncCount=0;Application.targetFrameRate=-1;
                void EyeView(Camera camera){if(camera==s.lens)camera.transform.SetPositionAndRotation(eye,Quaternion.LookRotation(direction));}
                Camera.onPreCull+=EyeView;foot.PlayerRig.Visible(false);
                // Hidden verification windows can skip presentation. Render the eye camera and
                // wait for one pixel so each timing includes a completed frame on this GPU.
                var rt=RenderTexture.GetTemporary(1600,900,24,RenderTextureFormat.ARGB32);
                var probe=new Texture2D(1,1,TextureFormat.RGB24,false);
                var previousTarget=s.lens.targetTexture;
                until=Time.realtimeSinceStartup+2.0f;
                for(int frame=0;frame<180 && (frame<24 || Time.realtimeSinceStartup<until);frame++){
                    yield return null;
                    var active=RenderTexture.active;
                    s.lens.targetTexture=rt;s.lens.Render();RenderTexture.active=rt;
                    probe.ReadPixels(new Rect(800,450,1,1),0,0,false);
                    RenderTexture.active=active;s.lens.targetTexture=previousTarget;
                    if(frame>3){Sample();dwell.Add(Time.unscaledDeltaTime*1000);}
                }
                RenderTexture.ReleaseTemporary(rt);Destroy(probe);
                Camera.onPreCull-=EyeView;foot.PlayerRig.Visible(true);QualitySettings.vSyncCount=vsync;Application.targetFrameRate=cap;
                int atView=Array.FindAll(s.Crowd.people,p=>p && p.isActiveAndEnabled && Vector3.Distance(p.FloorPosition,foot.Position)<45).Length;
                dwell.Sort();if(atView>busiestView){busiestView=atView;busiestMarker=step.label;busyMedian=dwell[dwell.Count/2];busyP95=dwell[(dwell.Count-1)*95/100];}
                Note($"{step.label} at {foot.Position:F2}; map error {err:F2} m; median {dwell[dwell.Count/2]:F1} ms, p95 {dwell[(dwell.Count-1)*95/100]:F1} ms");
            }
        }
        CheckPad=null;InputSystem.RemoveDevice(pad);
        frames.Sort();
        Note($"Busiest sampled eye-level view {busiestMarker}, {busiestView} nearby, uncapped median {busyMedian:F1} ms and p95 {busyP95:F1} ms at 1600 x 900 offscreen, single-pixel GPU readback");
        Note($"Walking distance {travelled:F1} m; largest waypoint error {largestError:F2} m; busiest 45 m radius {busiest} pedestrians; moving nearby {moving.Count}; park-directed nearby {visitors.Count}");
        if(frames.Count>0)Note($"Travel median {frames[frames.Count/2]:F1} ms, p95 {frames[(frames.Count-1)*95/100]:F1} ms, p99 {frames[(frames.Count-1)*99/100]:F1} ms");
        Note($"Distinct nearby circuit users {circuitVisitors.Count}, seated visitors {seatedVisitors.Count}");
        if(checkBench)Note($"Benches {benches.Length}, individuals approaching a seat {seatSeekers.Count}, closest passer {closestSeat:F2} m, local height difference {seatHeightError:F2} m, closest seat approach {bestApproach:F2} m");
        bool passed=failure==null && finishes>0 && materialsOk && largestError<4 && moving.Count>0 && visitors.Count>0 && (!checkBench || seatedVisitors.Count>0);
        Note(passed?"PASS":"FAIL "+failure);Application.Quit(passed?0:32);
    }
}
