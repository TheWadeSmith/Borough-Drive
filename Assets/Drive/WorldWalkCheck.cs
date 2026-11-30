using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

public static class WorldWalkCheck {
    [Serializable] public class Site {
        public float x,z,dx,dz,width,run,rise,length,carX,carZ,heading;
        public string entrance; public Vector2[] passage;
    }
    public static bool Enabled(string folder) => File.Exists(Path.Combine(folder,"entrance-walk.json"));
    public static IEnumerator Run(DistrictSession session,string folder){
        var site=JsonUtility.FromJson<Site>(File.ReadAllText(Path.Combine(folder,"entrance-walk.json")));
        var log=new List<string>();
        void Log(string value){log.Add(value);File.WriteAllLines(Path.Combine(folder,"entrance-result.txt"),log);}
        var lip=new Vector3(site.x,session.Map.ground.Height(site.x,site.z)+.12f,site.z);
        var direction=new Vector3(site.dx,0,site.dz).normalized;
        var end=lip+direction*(site.run+.60f)-Vector3.up*site.rise;
        var start=lip-direction*1.35f;
        bool navStart=NavMesh.SamplePosition(start,out var a,1.15f,NavMesh.AllAreas);
        bool navEnd=NavMesh.SamplePosition(end,out var b,.62f,NavMesh.AllAreas);
        var path=new NavMeshPath();
        bool complete=navStart&&navEnd&&NavMesh.CalculatePath(a.position,b.position,NavMesh.AllAreas,path)&&path.status==NavMeshPathStatus.PathComplete;
        Log($"Entrance {site.entrance} | approach {start:F2} | landing {end:F2} | surface NavMesh {navStart} | landing NavMesh {navEnd} | connected {complete}");
        float minClear=20;bool floors=true;
        foreach(float t in new[]{.12f,.3f,.55f,.8f,1f}){
            var p=lip+direction*(site.run*t+(t==1?.55f:0))-Vector3.up*(site.rise*t);
            var hits=Physics.RaycastAll(p+Vector3.up*.34f,Vector3.down,.70f,~0,QueryTriggerInteraction.Ignore);
            var floor=hits.Where(hit=>hit.normal.y>.64f && Mathf.Abs(hit.point.y-p.y)<.31f).OrderBy(hit=>Mathf.Abs(hit.point.y-p.y)).FirstOrDefault();
            floors&=floor.collider!=null;
            var head=Physics.RaycastAll(p+Vector3.up*.25f,Vector3.up,10,~0,QueryTriggerInteraction.Ignore).OrderBy(hit=>hit.distance).FirstOrDefault();
            minClear=Mathf.Min(minClear,head.collider?head.distance+.25f:10);
            Log($"Flight {t:F2} physical floor {floor.collider?.name} | obstruction above {head.collider?.name} | clearance {(head.collider?head.distance+.25f:10):F2} m");
        }
        var pad=InputSystem.AddDevice<Gamepad>("Entrance walk");
        InputSystem.settings.backgroundBehavior=InputSettings.BackgroundBehavior.IgnoreFocus;
        typeof(DriveSmoke).GetProperty("CheckPad",BindingFlags.Static|BindingFlags.NonPublic).GetSetMethod(true).Invoke(null,new object[]{pad});
        var car=session.Car;var foot=session.Foot;
        Vector3 launch=new Vector3(site.carX,session.Map.ground.Height(site.carX,site.carZ)+.34f,site.carZ);
        car.Unstuck(launch,Quaternion.Euler(0,site.heading,0));
        yield return new WaitForSecondsRealtime(.65f);
        bool exited=foot.Interact();yield return new WaitForSecondsRealtime(1.6f);
        Log($"Left car {exited}, {foot.Mode}, foot {foot.Position:F2}");
        var samples=new List<float>();bool walked=exited;float actualDrop=0;
        var journey=new List<Vector3>{start,lip+direction*.36f,end};
        if(site.passage!=null && site.passage.Length>1){
            for(int i=1;i<site.passage.Length;i++)journey.Add(new Vector3(site.passage[i].x,end.y,site.passage[i].y));
            var last=journey[journey.Count-1];
            bool valid=NavMesh.SamplePosition(last,out var terminus,.68f,NavMesh.AllAreas);
            complete=complete && valid && NavMesh.CalculatePath(a.position,terminus.position,NavMesh.AllAreas,path) && path.status==NavMeshPathStatus.PathComplete;
            Log($"Passage endpoint {last:F2} has connected navigation {complete}");
            for(int i=site.passage.Length-2;i>=0;i--)journey.Add(new Vector3(site.passage[i].x,end.y,site.passage[i].y));
        }
        journey.Add(start);
        foreach(var target in journey){
            float until=Time.realtimeSinceStartup+22;
            while(Time.realtimeSinceStartup<until && exited){
                Vector3 delta=target-foot.Position;delta.y=0;
                if(delta.magnitude<.36f)break;
                var aim=foot.Aim;aim.y=0;var local=Quaternion.Inverse(Quaternion.LookRotation(aim))*delta.normalized;
                InputSystem.QueueStateEvent(pad,new GamepadState{leftStick=new Vector2(local.x,local.z)*Mathf.Clamp(delta.magnitude,.45f,.88f)});
                samples.Add(Time.unscaledDeltaTime*1000);yield return null;
            }
            InputSystem.QueueStateEvent(pad,new GamepadState());yield return new WaitForSecondsRealtime(.32f);
            var error=foot.Position-target;float planar=new Vector2(error.x,error.z).magnitude;
            Log($"Waypoint {target:F2} | foot {foot.Position:F2} | horizontal error {planar:F2} m | height error {error.y:F2} m");
            if(target==end){
                actualDrop=lip.y-foot.Position.y;
                DriveSmoke.Capture(session.lens,foot.Position+Vector3.up*1.6f,lip+Vector3.up*.75f,Path.Combine(folder,"From the landing.jpg"));
            }
            if(planar>.65f || Mathf.Abs(error.y)>.65f){walked=false;break;}
        }
        InputSystem.RemoveDevice(pad);
        samples.Sort();if(samples.Count>0)Log($"Walking frames {samples.Count} median {samples[samples.Count/2]:F2} ms p95 {samples[(int)(samples.Count*.95)]:F2} ms max {samples[samples.Count-1]:F2} ms");
        Log($"{(walked&&complete&&floors&&minClear>1.85f&&actualDrop>site.rise-.45f?"PASS":"INCOMPLETE")} physical descent {actualDrop:F2} m, headroom {minClear:F2} m, navigation {complete}");
    }
}
