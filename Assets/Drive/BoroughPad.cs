using UnityEngine;
using UnityEngine.InputSystem;

// Sample once per frame so every open screen sees the same repeat and device state.
public static class BoroughPad
{
    static int sampled=-1,consumed=-1;
    static Gamepad previous;
    static Vector2Int held,step;
    static float nextRepeat;
    static bool usingPad;
    public static bool Active { get { Sample();return usingPad; } }
    public static Vector2Int Step { get { Sample();return Blocked?Vector2Int.zero:step; } }
    public static bool Blocked=>consumed==Time.frameCount;
    public static void Consume()=>consumed=Time.frameCount;
    public static Gamepad Device=>Application.isFocused||DriveSmoke.CheckPad!=null?Gamepad.current:null;
    public static bool Confirm=>!Blocked&&Device?.buttonSouth.wasPressedThisFrame==true;
    public static bool Back=>!Blocked&&Device?.buttonEast.wasPressedThisFrame==true;
    public static string South=>Sony?"Cross":"A";
    public static string East=>Sony?"Circle":"B";
    public static string West=>Sony?"Square":"X";
    public static string North=>Sony?"Triangle":"Y";
    public static string RB=>Sony?"R1":"RB";
    public static string LB=>Sony?"L1":"LB";
    public static string Map=>Sony?"Share":"View";
    static bool Sony=>Device is UnityEngine.InputSystem.DualShock.DualShockGamepad;
    public static string Glyph(string text){
        if(!Active||string.IsNullOrEmpty(text))return text;
        return text.Replace("F2   Expand","Hold ←   Expand").Replace("F2   Minimize","Hold ←   Minimize")
            .Replace("M   Map",Map+"   Map").Replace("J   Start driver shift","←   Start driver shift").Replace("J   Dispatch","←   Dispatch").Replace("N   Switch stop","Dispatch   Choose route")
            .Replace("Y   ",RB+"   ").Replace("F   Exit",West+"   Exit").Replace("press K to surrender","open Dispatch to surrender");
    }
    static void Sample(){
        if(sampled==Time.frameCount)return;
        sampled=Time.frameCount;step=Vector2Int.zero;
        var pad=Device;
        if(previous!=pad){previous=pad;held=Vector2Int.zero;usingPad=false;}
        if(pad==null)return;
        var mouse=Mouse.current;var kb=Keyboard.current;
        var stick=pad.leftStick.ReadValue();
        var raw=pad.dpad.ReadValue();
        if(raw.sqrMagnitude<.25f)raw=stick;
        var dir=Vector2Int.zero;
        if(raw.sqrMagnitude>.30f){
            if(Mathf.Abs(raw.x)>Mathf.Abs(raw.y))dir.x=raw.x>0?1:-1;
            else dir.y=raw.y>0?1:-1;
        }
        if(dir!=Vector2Int.zero&&(held!=dir||Time.unscaledTime>=nextRepeat)){
            step=dir;nextRepeat=Time.unscaledTime+(dir==held?.14f:.41f);
        }
        held=dir;
        if(kb?.anyKey.wasPressedThisFrame==true||mouse!=null&&(mouse.delta.ReadValue().sqrMagnitude>4||mouse.leftButton.wasPressedThisFrame||mouse.scroll.ReadValue().sqrMagnitude>0))usingPad=false;
        else if(dir!=Vector2Int.zero||pad.rightStick.ReadValue().sqrMagnitude>.12f||pad.wasUpdatedThisFrame&&
            (pad.buttonSouth.isPressed||pad.buttonEast.isPressed||pad.buttonWest.isPressed||pad.buttonNorth.isPressed||pad.startButton.isPressed||pad.selectButton.isPressed||pad.leftShoulder.isPressed||pad.rightShoulder.isPressed||pad.leftTrigger.isPressed||pad.rightTrigger.isPressed||pad.leftStickButton.isPressed||pad.rightStickButton.isPressed))usingPad=true;
    }
}
