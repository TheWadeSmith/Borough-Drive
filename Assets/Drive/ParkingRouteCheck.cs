using System;
using System.IO;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

public static class ParkingRouteCheck {
    [Serializable] public class Step {public float x,z;public string action,label;}
    [Serializable] public class View { public float x,z,h,tx,tz,th; public string name; }
    [Serializable] public class Spec {public View[] views; public Step[] route;public float startX,startZ,heading;public string peer;public int port;}
    public static bool Enabled(string path)=>File.Exists(Path.Combine(path,"parking-route.json"));
    static void Frame(Camera cam,Vector3 at,Vector3 target,string path){
        var rt=RenderTexture.GetTemporary(1280,720,24);var tex=new Texture2D(1280,720,TextureFormat.RGB24,false);
        var position=cam.transform.position;var rotation=cam.transform.rotation;var old=cam.targetTexture;var active=RenderTexture.active;
        try{cam.transform.SetPositionAndRotation(at,Quaternion.LookRotation(target-at));cam.targetTexture=rt;cam.Render();RenderTexture.active=rt;tex.ReadPixels(new Rect(0,0,1280,720),0,0);tex.Apply();File.WriteAllBytes(path,tex.EncodeToJPG(88));}
        finally{cam.targetTexture=old;RenderTexture.active=active;cam.transform.SetPositionAndRotation(position,rotation);RenderTexture.ReleaseTemporary(rt);UnityEngine.Object.Destroy(tex);}
    }
    public static IEnumerator Run(DistrictSession s,string folder){
        var spec=Newtonsoft.Json.JsonConvert.DeserializeObject<Spec>(File.ReadAllText(Path.Combine(folder,"parking-route.json")));
        var log=new List<string>();var frameTimes=new List<float>();
        void Record(string msg){log.Add(msg);File.WriteAllLines(Path.Combine(folder,"route-result.txt"),log);}
        void Snapshot(string label){
        var fleet=s.GetComponentsInChildren<ParkedFleetResources>(true);
        if(fleet.Length==0)fleet=UnityEngine.Object.FindObjectsByType<ParkedFleetResources>(FindObjectsSortMode.None);
        var poses=new List<string>();
        foreach(var item in fleet)foreach(Transform tr in item.transform)if(tr.name.StartsWith("Parked ")){
            var c=tr.GetComponent<BoxCollider>();poses.Add(FormattableString.Invariant($"{tr.name}|{tr.position.x:F2}|{tr.position.y:F2}|{tr.position.z:F2}|{tr.eulerAngles.y:F2}|{(c&&c.enabled)}"));
        }
        poses.Sort(StringComparer.Ordinal);File.WriteAllLines(Path.Combine(folder,label+"-poses.txt"),poses);
        string digest=BitConverter.ToString(SHA256.Create().ComputeHash(System.Text.Encoding.UTF8.GetBytes(string.Join("\n",poses)))).Replace("-","");
        Record($"{label} parked colliders {poses.Count}, SHA256 {digest}");
        }
        Snapshot("Initial");
        File.Copy(Path.Combine(folder,"Initial-poses.txt"),Path.Combine(folder,"parked-poses.txt"),true);
        if(!string.IsNullOrEmpty(spec.peer)){
            if(spec.peer=="host")s.Link.Host(null,spec.port);else s.Link.Join("127.0.0.1",spec.port);
            float wait=Time.realtimeSinceStartup+35;while(!s.Link.Connected&&Time.realtimeSinceStartup<wait)yield return null;
            Record("Peer "+spec.peer+" connected "+s.Link.Connected);yield return new WaitForSecondsRealtime(2);
            Record("Connected after settle "+s.Link.Connected+" ready "+s.Ready+" area "+s.DistrictName);
            Snapshot("Connected");yield return new WaitForSecondsRealtime(1);yield break;
        }
        foreach(var v in spec.views??Array.Empty<View>()){
            var a=new Vector3(v.x,s.Map.ground.Height(v.x,v.z)+v.h,v.z);
            var b=new Vector3(v.tx,s.Map.ground.Height(v.tx,v.tz)+v.th,v.tz);
            DriveSmoke.Capture(s.lens,a,b,Path.Combine(folder,Path.GetFileName(v.name)+".jpg"));
        }
        if(spec.route==null||spec.route.Length==0)yield break;
        QualitySettings.vSyncCount=0;Application.targetFrameRate=-1;
        InputSystem.settings.backgroundBehavior=InputSettings.BackgroundBehavior.IgnoreFocus;
        var pad=InputSystem.AddDevice<Gamepad>("Parking path check");
        typeof(DriveSmoke).GetProperty("CheckPad",BindingFlags.NonPublic|BindingFlags.Static).GetSetMethod(true).Invoke(null,new object[]{pad});
        var car=s.Car;Vector3 Ground(float x,float z)=>new Vector3(x,s.Map.ground.Height(x,z),z);
        var start=Ground(spec.startX,spec.startZ)+Vector3.up*.38f;car.Unstuck(start,Quaternion.Euler(0,spec.heading,0));
        yield return new WaitForSecondsRealtime(.8f);
        int completed=0;bool success=true;
        foreach(var step in spec.route){
            var target=Ground(step.x,step.z);
            if(step.action=="exit" || step.action=="enter"){
                InputSystem.QueueStateEvent(pad,new GamepadState{buttons=0});yield return null;
                car.Body.linearVelocity=Vector3.zero;car.Body.angularVelocity=Vector3.zero;
                bool ok=s.Foot.Interact();yield return new WaitForSecondsRealtime(1.4f);
                Record(step.action+" interaction "+ok+" mode "+s.Foot.Mode);if(!ok){success=false;break;}continue;
            }
            bool walk=step.action=="walk",reverse=step.action=="reverse";float begin=Time.realtimeSinceStartup;
            float nearest=10000,dist=10000,limit=walk?1.85f:step.action=="park"||step.action=="pump"?1.05f:1.75f;
            var previousFoot=s.Foot.Position;float progressCheck=begin+1,sideUntil=0;int attempts=0;
            while(Time.realtimeSinceStartup-begin<25){
                Vector3 pos=walk?s.Foot.Position:car.transform.position;Vector3 to=target-pos;to.y=0;dist=to.magnitude;nearest=Mathf.Min(nearest,dist);if(dist<limit)break;
                float turn=Vector3.SignedAngle(walk?Quaternion.Euler(0,s.Foot.Heading,0)*Vector3.forward:car.transform.forward,reverse?-to:to,Vector3.up);
                if(walk){
                    var aim=s.Foot.Aim;aim.y=0;var wish=to.normalized;
                    if(Time.realtimeSinceStartup>progressCheck){
                        if(Vector3.Distance(s.Foot.Position,previousFoot)<.4f){sideUntil=Time.realtimeSinceStartup+.9f;attempts++;}
                        previousFoot=s.Foot.Position;progressCheck=Time.realtimeSinceStartup+1.4f;
                    }
                    if(Time.realtimeSinceStartup<sideUntil)wish=Quaternion.Euler(0,attempts%2==0?90:-90,0)*wish;
                    var local=Quaternion.Inverse(Quaternion.LookRotation(aim))*wish;
                    InputSystem.QueueStateEvent(pad,new GamepadState{leftStick=new Vector2(local.x,local.z)}.WithButton(GamepadButton.LeftStick));
                }
                else{
                    float desired=Mathf.Min(reverse?2.0f:4.1f,Mathf.Max(1.15f,dist*.44f));if(Mathf.Abs(turn)>38)desired=Mathf.Min(desired,1.65f);
                    float speed=car.SignedSpeed*(reverse?-1:1);float throttle=Mathf.Clamp01((desired-speed)*.55f+.12f);
                    InputSystem.QueueStateEvent(pad,new GamepadState{leftStick=new Vector2(Mathf.Clamp(turn/24*(reverse?-1:1),-1,1),0),rightTrigger=reverse?0:throttle,leftTrigger=reverse?throttle:0});
                }
                double tick=Time.realtimeSinceStartupAsDouble;yield return null;frameTimes.Add((float)((Time.realtimeSinceStartupAsDouble-tick)*1000));
            }
            InputSystem.QueueStateEvent(pad,new GamepadState());Record(FormattableString.Invariant($"{step.label}: nearest {nearest:F2} m, final {dist:F2} m, position {(walk?s.Foot.Position:car.transform.position)}, heading {car.transform.eulerAngles.y:F0}, grounded {car.Grounded}"));
            if(dist>limit){
                var at=walk?s.Foot.Position:car.transform.position;
                Record("Nearby colliders: "+string.Join(", ",Physics.OverlapSphere(at+Vector3.up*.7f,2.5f).Select(v=>v.name).Distinct()));
                Record("Foot "+s.Foot.Mode+" health "+s.Foot.Health+" aim "+s.Foot.Aim+"; car paused "+car.Paused+" map "+car.MapOpen);
                Frame(s.lens,at+Vector3.up*8-car.transform.forward*5,at,Path.Combine(folder,"Last maneuver.jpg"));
                success=false;break;
            }
            if(step.action=="park"||step.action=="pump"){
                InputSystem.QueueStateEvent(pad,new GamepadState().WithButton(GamepadButton.South));yield return new WaitForSecondsRealtime(.65f);
                Frame(s.lens,car.transform.position+car.transform.forward*2.55f+Vector3.up*1.42f,car.transform.position+car.transform.forward*12+Vector3.up,Path.Combine(folder,step.action+".jpg"));
            }
            completed++;
        }
        InputSystem.QueueStateEvent(pad,new GamepadState());InputSystem.RemoveDevice(pad);
        frameTimes.Sort();if(frameTimes.Count>0)Record(FormattableString.Invariant($"Driving route frames {frameTimes.Count}, median {frameTimes[frameTimes.Count/2]:F2} ms, p95 {frameTimes[(int)(frameTimes.Count*.95)]:F2} ms"));
        Record((success?"PASS":"INCOMPLETE")+" route "+completed+" checkpoints");
    }
}

