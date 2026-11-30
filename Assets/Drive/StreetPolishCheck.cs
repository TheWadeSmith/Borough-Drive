using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

// Opt-in, standalone gameplay and render regression.
public sealed class StreetPolishCheck : MonoBehaviour
{
    string folder;
    bool failed;
    int motionFrame;
    IEnumerator Motion(DistrictSession s,Transform actor,Vector3 cameraOffset,int frames){
        bool record=Array.IndexOf(Environment.GetCommandLineArgs(),"-recordSteps")>=0;
        for(int n=0;n<frames;n++,motionFrame++){
            yield return new WaitForEndOfFrame();
            if(!record||motionFrame%3!=0)continue;
            var center=actor.position+Vector3.up*.95f;
            DriveSmoke.Capture(s.lens,center+cameraOffset,center,Path.Combine(folder,$"step-{motionFrame/3:D3}.jpg"));
        }
    }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Launch(){
        var args=Environment.GetCommandLineArgs();
        int i=Array.IndexOf(args,"-polishCheck");
        if(i<0||i+1>=args.Length)return;
        var check=new GameObject("Street polish check").AddComponent<StreetPolishCheck>();
        check.folder=Path.GetFullPath(args[i+1]);Application.runInBackground=true;
    }
    void Check(bool ok,string detail){
        failed|=!ok;
        File.AppendAllText(Path.Combine(folder,"checks.txt"),(ok?"PASS ":"FAIL ")+detail+Environment.NewLine);
    }
    IEnumerator Start(){
        Directory.CreateDirectory(folder);
        yield return DriveSmoke.LoadForCheck();
        var s=FindAnyObjectByType<DistrictSession>();
        yield return new WaitForSeconds(.8f);
        var car=s.Car;var foot=s.Foot;var course=s.Course;
        bool night=s.Extras.Night;
        foreach(int type in new[]{0,4}){
            car.SetModel(type,false);
            foreach(bool dark in new[]{false,true}){
                s.Extras.SetNight(dark);yield return null;
                var target=car.transform.TransformPoint(new Vector3(0,.66f,0));
                DriveSmoke.Capture(s.lens,car.transform.TransformPoint(new Vector3(-3.45f,1.19f,4.25f)),target,
                    Path.Combine(folder,DriveCar.Models[type]+(dark?" night":" day")+".jpg"));
                if(!dark){
                    var contact=car.transform.Find("Vehicle bodywork/Tire contact shadows").GetComponent<Renderer>();
                    contact.enabled=false;
                    DriveSmoke.Capture(s.lens,car.transform.TransformPoint(new Vector3(-3.45f,1.19f,4.25f)),target,
                        Path.Combine(folder,DriveCar.Models[type]+" contact off.jpg"));
                    contact.enabled=true;
                }
            }
        }
        s.Extras.SetNight(night);car.SetModel(0,false);
        Check(car.transform.Find("Vehicle bodywork/Tire contact shadows")&&s.Traffic.GetComponentInChildren<MeshFilter>(true),
            "Vehicle contact shadows loaded");
        CaptureExit(s);
        Check(course&&course.Available,"Financial District lot created");
        if(!course||!course.Available){Application.Quit(4);yield break;}
        foot.Interact();yield return new WaitForSeconds(1.4f);
        var controller=foot.GetComponentInChildren<CharacterController>();
        bool Heard(string clip)=>Array.Exists(foot.GetComponentsInChildren<AudioSource>(),v=>v.name=="Impact voice"&&v.clip&&v.clip.name==clip&&v.isPlaying);
        foot.SetDrawn(true);yield return new WaitForSeconds(.4f);
        bool groundShot=foot.Fire(Vector3.down);
        var dust=foot.transform.Find("Pavement dust").GetComponent<ParticleSystem>();
        Check(groundShot&&dust.particleCount>0&&Heard("Pavement"),"Live pavement hit emits a dust puff and grit sound");
        yield return new WaitForSeconds(.36f);
        var towardCar=car.transform.TransformPoint(Vector3.up*.67f)-(foot.Position+Vector3.up*1.44f);
        Check(foot.Fire(towardCar.normalized)&&Heard("Panel"),"Live car panel hit plays its metallic tick");
        foot.SetDrawn(false);
        void Warp(Vector3 at){controller.enabled=false;controller.transform.position=at+Vector3.up*.05f;controller.enabled=true;Physics.SyncTransforms();}
        Warp(course.StartPoint);
        var keys=InputSystem.AddDevice<Keyboard>();
        var mouse=InputSystem.AddDevice<Mouse>();
        var pad=InputSystem.AddDevice<Gamepad>();
        float previousStep=Time.captureDeltaTime;Time.captureDeltaTime=1f/60;
        Vector3 camOffset=controller.transform.right*3.55f+controller.transform.forward*1.35f+Vector3.up*.19f;
        InputSystem.QueueStateEvent(keys,new KeyboardState(Key.W));
        yield return Motion(s,controller.transform,camOffset,42);
        Vector3 front=controller.transform.forward;
        InputSystem.QueueStateEvent(keys,new KeyboardState(Key.S));
        yield return Motion(s,controller.transform,camOffset,36);
        Check(Vector3.Dot(front,controller.transform.forward)<-.90f&&foot.Speed>1.3f,"Walking reversal completes a facing change and picks up the new stride");
        InputSystem.QueueStateEvent(keys,new KeyboardState(Key.S,Key.LeftShift));
        yield return Motion(s,controller.transform,camOffset,36);
        Check(foot.Speed>4,"Reverse walk opens into a run");
        InputSystem.QueueStateEvent(mouse,new MouseState().WithButton(MouseButton.Right));
        InputSystem.QueueStateEvent(keys,new KeyboardState(Key.D,Key.LeftShift,Key.H));
        yield return Motion(s,controller.transform,camOffset,39);
        Check(foot.Focusing&&foot.Speed>1&&foot.Speed<1.5f&&Vector3.Dot(controller.transform.forward,Vector3.ProjectOnPlane(foot.Aim,Vector3.up).normalized)>.95f,"Aimed sidestep holds camera heading and walk pace");
        InputSystem.QueueStateEvent(keys,new KeyboardState());
        yield return Motion(s,controller.transform,camOffset,15);
        Check(foot.Speed<.08f,"Character settles on release");
        InputSystem.QueueStateEvent(pad,new GamepadState().WithButton(GamepadButton.DpadDown));
        yield return new WaitForSeconds(.40f);InputSystem.QueueStateEvent(pad,new GamepadState());
        Check(!foot.Drawn&&!foot.Focusing&&!foot.Fire(Vector3.up),"D-pad holsters and clears held shoulder aim");
        Warp(course.StartPoint);yield return new WaitForSeconds(.2f);
        InputSystem.QueueStateEvent(pad,new GamepadState().WithButton(GamepadButton.South));
        yield return new WaitForSeconds(.08f);
        InputSystem.QueueStateEvent(pad,new GamepadState());
        yield return new WaitForSeconds(.32f);
        Check(course.Running&&foot.WeaponReady,"Gamepad starts a timed round and draws the holstered pistol");
        if(course.Running){
            var target=course.ActiveLight;
            DriveSmoke.Capture(s.lens,foot.Position+Vector3.up*1.55f,target,Path.Combine(folder,"Pulse Circuit.jpg"));
            foot.Fire(Vector3.up);yield return new WaitForSeconds(.35f);
            Check(course.Hits==0&&course.ShotsFired==1&&course.Accuracy==0&&foot.Charge==7,"Miss counts as one shot and leaves the active light up");
            float elapsed=course.Elapsed;car.Pause(true);yield return new WaitForSecondsRealtime(.16f);
            Check(Mathf.Abs(course.Elapsed-elapsed)<.04f,"Pause suspends the course clock");car.Pause(false);
            const string record="Borough.FinancialDistrict.PulseCircuit.1";
            bool existed=PlayerPrefs.HasKey(record);float prior=PlayerPrefs.GetFloat(record);
            try{
                for(int i=0;i<10&&course.Running;i++){
                    if(foot.Charge==0){
                        InputSystem.QueueStateEvent(keys,new KeyboardState(Key.R));
                        yield return new WaitForSeconds(.08f);InputSystem.QueueStateEvent(keys,new KeyboardState());
                        yield return new WaitForSeconds(FootDriver.RechargeDuration+.1f);
                    }
                    for(int frame=0;frame<7;frame++){
                        var ray=s.lens.ViewportPointToRay(new Vector3(.5f,.5f,0));
                        var want=(course.ActiveLight-ray.origin).normalized;var seen=ray.direction;
                        float yaw=Vector3.SignedAngle(Vector3.ProjectOnPlane(seen,Vector3.up),Vector3.ProjectOnPlane(want,Vector3.up),Vector3.up);
                        float up=(Mathf.Asin(want.y)-Mathf.Asin(seen.y))*Mathf.Rad2Deg;
                        InputSystem.QueueDeltaStateEvent(mouse.delta,new Vector2(yaw/.12f,up/.10f));
                        yield return new WaitForEndOfFrame();
                    }
                    InputSystem.QueueStateEvent(mouse,new MouseState().WithButton(MouseButton.Right).WithButton(MouseButton.Left));
                    yield return new WaitForSeconds(.08f);
                    if(i==0){
                        var bank=foot.transform.Find("Pulse Circuit lot");
                        var lights=Array.ConvertAll(Array.FindAll(bank.GetComponentsInChildren<Renderer>(),r=>r.name=="Light"),r=>r.sharedMaterial.color);
                        Check(Heard("Plate")&&Array.Exists(lights,c=>c.g>.95f&&c.b>.85f)&&!Array.Exists(lights,c=>c.r>.9f&&c.g<.8f),
                            "Scored plate rings and flashes before the next amber light");
                        DriveSmoke.Capture(s.lens,s.lens.transform.position,target,Path.Combine(folder,"Plate feedback.jpg"));
                    }
                    InputSystem.QueueStateEvent(mouse,new MouseState().WithButton(MouseButton.Right));
                    yield return new WaitForSeconds(.32f);
                    if(course.Hits!=i+1)break;
                }
                Check(course.Hits==10&&!course.Running&&course.Best>0&&PlayerPrefs.GetFloat(record)==course.Best,
                    $"Crosshair hits, recharge, finish and saved best ({course.Hits}/10, {course.Elapsed:0.00}s)");
                Check(course.ShotsFired==11&&course.Accuracy==91&&course.ScoreLine.Contains("91%")&&course.Prompt(false).Contains("Finished"),
                    "Finish shows time, 11 shots and 91% accuracy for 10 hits");
                yield return new WaitForEndOfFrame();
                var resultFrame=ScreenCapture.CaptureScreenshotAsTexture();
                try{File.WriteAllBytes(Path.Combine(folder,"Results.png"),resultFrame.EncodeToPNG());}
                finally{Destroy(resultFrame);}
            }finally{
                if(existed)PlayerPrefs.SetFloat(record,prior);else PlayerPrefs.DeleteKey(record);
                PlayerPrefs.Save();
            }
            InputSystem.QueueStateEvent(keys,new KeyboardState(Key.E));yield return new WaitForSeconds(.08f);
            Check(course.Running&&course.Hits==0&&course.ShotsFired==0&&course.Accuracy==0,"Restart clears shots, hits and accuracy");
            Warp(course.StartPoint+Vector3.right*7);yield return new WaitForSeconds(.08f);
            Check(!course.Running,"Leaving the box ends the round");
        }
        Time.captureDeltaTime=previousStep;
        InputSystem.RemoveDevice(keys);InputSystem.RemoveDevice(mouse);InputSystem.RemoveDevice(pad);
        for(int id=0;id<LocationCatalog.All.Count;id++){
            var location=LocationCatalog.All[id];
            if(location.id!="frederick"&&location.id!="area-walnut-pond")continue;
            s.ChangeMap((byte)id,s.Visit+1);
            float until=Time.realtimeSinceStartup+65;
            while((!s.Ready||s.lens.cullingMask==0)&&Time.realtimeSinceStartup<until)yield return null;
            Check(s.Ready&&s.MapId==id&&s.lens.cullingMask!=0&&!s.Course,"Travel to "+location.name+" restores the gameplay camera and clears the course");
            if(s.Ready&&s.lens.cullingMask!=0){yield return new WaitForEndOfFrame();CaptureExit(s);}
        }
        Application.Quit(failed?4:0);
    }
    void CaptureExit(DistrictSession s){
        Check(s.Exits&&s.Exits.Count>0,s.DistrictName+" dressed exits "+(s.Exits?s.Exits.Count:0)+", urban fronts "+(s.Exits?s.Exits.UrbanCount:0));
        if(!s.Exits||s.Exits.Count==0)return;
        var p=s.Exits.Portals[0];
        var end=new Vector3(p.x,s.Map.ground.Height(p.x,p.y),p.y);
        var dir=new Vector3(p.z,0,p.w);
        foreach(float distance in new[]{24f,4f}){
            var eye=end-dir*distance;eye.y=s.Map.ground.Height(eye.x,eye.z)+1.8f;
            DriveSmoke.Capture(s.lens,eye,eye+dir*28,Path.Combine(folder,s.DistrictName+" exit "+distance+".jpg"));
        }
    }
}
