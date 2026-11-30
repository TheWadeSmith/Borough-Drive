using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

public partial class DriveSmoke
{
    [Serializable] sealed class DriverViews { public Vector3[] poses; public Vector2[] look; public bool compareWithoutCar; }

    IEnumerator CheckApproachDrive(DistrictSession session){
        InputSystem.settings.backgroundBehavior=InputSettings.BackgroundBehavior.IgnoreFocus;
        var keys=AddCheckKeyboard();
        var car=session.Car;
        while(car.View!=1)car.SwitchCamera();
        var start=car.Body.position;
        InputSystem.QueueStateEvent(keys,new KeyboardState(Key.W));
        yield return new WaitForSecondsRealtime(1.8f);
        InputSystem.QueueStateEvent(keys,new KeyboardState());
        yield return null;
        float distance=Vector3.Distance(start,car.Body.position);
        var cam=session.lens;
        Capture(cam,cam.transform.position,cam.transform.position+cam.transform.forward,
                Path.Combine(folder,"Approach-drive.jpg"),cam.fieldOfView);
        File.WriteAllText(Path.Combine(folder,"approach-result.txt"),FormattableString.Invariant(
            $"{(distance>1&&car.Grounded>0?"PASS":"FAIL")} | {session.Street} | {distance:F2} m driven | {car.Grounded} grounded wheels"));
    }

    // Developer capture through the same car, suspension, cockpit and camera as a drive.
    IEnumerator LandmarkDrive(DistrictSession session)
    {
        string request=Path.Combine(folder,"driver-views.json");
        if(!File.Exists(request))yield break;
        var views=JsonUtility.FromJson<DriverViews>(File.ReadAllText(request));
        var car=session.Car;
        while(car.View!=1)car.SwitchCamera();
        for(int i=0;i<views.poses.Length;i++){
            var pose=views.poses[i]; // east metres, road heading in degrees, north metres
            var at=new Vector3(pose.x,session.Map.ground.Height(pose.x,pose.z)+.23f,pose.z);
            car.Unstuck(at,Quaternion.Euler(0,pose.y,0));
            yield return new WaitForSecondsRealtime(1.3f);
            yield return new WaitForEndOfFrame();
            var lens=session.lens;
            var eye=lens.transform.position;
            Vector2 look=views.look!=null&&i<views.look.Length?views.look[i]:Vector2.zero;
            var direction=lens.transform.rotation*Quaternion.Euler(Mathf.Clamp(look.y,-55,45),Mathf.Clamp(look.x,-105,105),0)*Vector3.forward;
            Capture(lens,eye,eye+direction,Path.Combine(folder,$"Driver-{i+1}.jpg"),lens.fieldOfView);
            if(views.compareWithoutCar){
                var renderers=Array.FindAll(car.GetComponentsInChildren<Renderer>(),r=>!r.forceRenderingOff);
                try{
                    foreach(var renderer in renderers)renderer.forceRenderingOff=true;
                    Capture(lens,eye,eye+direction,Path.Combine(folder,$"Driver-eye-{i+1}.jpg"),lens.fieldOfView);
                }finally{foreach(var renderer in renderers)renderer.forceRenderingOff=false;}
            }
            File.AppendAllText(Path.Combine(folder,"driver-views.txt"),FormattableString.Invariant(
                $"{i+1} | {session.Location.name} | {session.Street} | {car.Grounded} wheels | camera {lens.transform.position:F2} | angles {Quaternion.LookRotation(direction).eulerAngles:F2} | vertical FOV {lens.fieldOfView:F1}\n"));
        }
    }
}
