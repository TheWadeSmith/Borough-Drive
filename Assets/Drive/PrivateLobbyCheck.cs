using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

// Opt-in packaged-player acceptance. All menu actions are virtual gamepad events.
public sealed class PrivateLobbyCheck : MonoBehaviour
{
    string folder,role;
    DistrictSession session;
    Gamepad pad;
    DriveLink Net=>session.Link;
    const GamepadButton Down=GamepadButton.DpadDown, Up=GamepadButton.DpadUp, Right=GamepadButton.DpadRight, Left=GamepadButton.DpadLeft, A=GamepadButton.South;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install(){
        string path=DriverCareer.Arg("-privateLobbyCheck"),side=DriverCareer.Arg("-privateRole");
        if(path==null||(side!="host"&&side!="guest"))return;
        var run=new GameObject("Private lobby acceptance").AddComponent<PrivateLobbyCheck>();
        run.folder=path;run.role=side;
    }
    string F(string name)=>Path.Combine(folder,name);
    void Note(string msg)=>File.AppendAllText(F(role+".txt"),Time.realtimeSinceStartup.ToString("F1")+" "+msg+Environment.NewLine);
    IEnumerator Until(Func<bool> condition,string label,float seconds=60){
        float end=Time.realtimeSinceStartup+seconds;
        while(!condition()&&Time.realtimeSinceStartup<end)yield return null;
        if(!condition()){Note("FAIL "+label+" · "+Net?.Status);Application.Quit(2);throw new InvalidOperationException(label);}
        Note(label);
    }
    IEnumerator Tap(GamepadButton button){
        InputSystem.QueueStateEvent(pad,new GamepadState().WithButton(button));
        yield return null;yield return null;
        InputSystem.QueueStateEvent(pad,new GamepadState());yield return null;yield return null;
    }
    IEnumerator Shot(string name){
        yield return new WaitForEndOfFrame();
        var tex=ScreenCapture.CaptureScreenshotAsTexture();File.WriteAllBytes(F(name+".jpg"),tex.EncodeToJPG(90));Destroy(tex);
    }
    IEnumerator TypeCode(string code){
        yield return Tap(A);
        yield return Until(()=>PadTextEntry.Open,"Controller keyboard opened");
        const string symbols="1234567890qwertyuiopasdfghjkl'zxcvbnm-.,";
        int pos=0,index=0;
        foreach(char c in code.ToLowerInvariant()){
            int next=symbols.IndexOf(c);
            if(next<0)throw new InvalidDataException("Unexpected invite character");
            while(pos/10!=next/10){bool down=pos<next;yield return Tap(down?Down:Up);pos+=down?10:-10;}
            while(pos!=next){bool right=pos<next;yield return Tap(right?Right:Left);pos+=right?1:-1;}
            yield return Tap(A);
            if(++index==code.Length)yield return Shot("2 - Controller code entry");
        }
        yield return Tap(GamepadButton.Start);
        yield return Tap(Down);yield return Tap(Down);yield return Tap(A);
    }
    IEnumerator Start(){
        Directory.CreateDirectory(folder);yield return null;
        Application.runInBackground=true;
        InputSystem.settings.backgroundBehavior=InputSettings.BackgroundBehavior.IgnoreFocus;
        pad=DriveSmoke.CareerPad();session=FindAnyObjectByType<DistrictSession>();
        yield return new WaitForSecondsRealtime(.8f);
        // Select Frederick at the title then choose Multiplayer.
        yield return Tap(Down);yield return Tap(Down);yield return Tap(Right);yield return Tap(Up);yield return Tap(A);
        yield return Until(()=>session.Ready&&session.Car.Paused,"Title Multiplayer opened",180);
        yield return new WaitForSecondsRealtime(.4f);
        if(role=="host"){
            yield return Tap(A);
            yield return Until(()=>Net.Invite!=null,"Allocated invite");
            yield return Tap(A);
            if(GUIUtility.systemCopyBuffer!=Net.Invite)throw new InvalidOperationException("Copy code failed");
            File.WriteAllText(F("invite.tmp"),Net.Invite);yield return Shot("1 - Host invite");
        }else{
            yield return Until(()=>File.Exists(F("invite.tmp")),"Host shared code",120);
            string code=File.ReadAllText(F("invite.tmp"));yield return Tap(Down);yield return Tap(A);
            yield return TypeCode(code);
        }
        yield return Until(()=>Net.FriendPresent&&Net.Together&&Net.InLobby&&session.Car.Paused,"Authenticated + district synced + in lobby",120);
        yield return Shot(role+" - Two drivers in lobby");File.WriteAllText(F(role+".joined"),"ok");
        if(role=="host"){
            yield return Until(()=>File.Exists(F("guest.joined")),"Guest ready");
            yield return Tap(Down);yield return Tap(A);
        }
        yield return Until(()=>Net.Together&&!Net.InLobby&&!session.Car.Paused,"Joint world entry");
        yield return new WaitForSecondsRealtime(12);
        yield return Shot(role+" - Shared world");
        Note("frames "+Net.FramesReceived+" sent "+Net.FramesSent+" crowd "+Net.CrowdFrames+" district "+session.DistrictName);
        File.WriteAllText(F(role+".world"),"ok");
        if(role=="guest"){
            yield return Until(()=>File.Exists(F("host.world")),"Host world confirmed");
            yield return Tap(GamepadButton.Start);yield return Tap(A);
        }
        yield return Until(()=>Net.InLobby&&Net.Together&&session.Car.Paused,"Returned together to the same lobby");
        yield return Shot(role+" - Returned to lobby");File.WriteAllText(F(role+".back"),"ok");
        if(role=="host"){
            yield return Until(()=>File.Exists(F("guest.back")),"Guest confirmed return");
            yield return Tap(Down);yield return Tap(Down);yield return Tap(A);
            yield return Until(()=>!Net.Private,"Host closed room");
        }else{
            yield return Until(()=>!Net.Private,"Host exit closed guest room");
            string old=File.ReadAllText(F("invite.tmp"));
            yield return Tap(Down);yield return Tap(A);
            GUIUtility.systemCopyBuffer=old;
            yield return Tap(Down);yield return Tap(A);yield return Tap(Down);yield return Tap(A);
            yield return Until(()=>Net.Private,"Expired code lookup started");
            yield return Until(()=>!Net.Private&&Net.Status.Contains("expired"),"Expired code rejected",55);
            yield return Shot("Guest - Expired invite");File.Delete(F("invite.tmp"));
        }
        Note("PASS");Application.Quit(0);
    }
}

