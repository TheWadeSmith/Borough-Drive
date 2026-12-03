using System;
using System.Collections;
using System.IO;
using System.Reflection;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

// Opt-in Windows acceptance runner. Requests inject pad states; observations only read game state.
public sealed class ControllerJourneyCheck : MonoBehaviour
{
    internal static bool Silent {get;private set;}
    string dir;
    Gamepad pad;
    Keyboard keys;
    DistrictSession session;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void IsolateAreas(){
        string path=DriverCareer.Arg("-padJourney");
        if(path==null)return;
        Silent=true;
        AudioListener.volume=0;
        LocationCatalog.CheckUserFolder=Path.Combine(path,"Areas");
        InputSystem.onEvent+=(input,device)=>{if(device!=null&&device.native)input.handled=true;};
    }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot(){
        string path=DriverCareer.Arg("-padJourney");
        if(path==null)return;
        var go=new GameObject("Controller journey");DontDestroyOnLoad(go);
        go.AddComponent<ControllerJourneyCheck>().dir=path;
    }
    static object Read(object o,string field)=>o?.GetType().GetField(field,BindingFlags.NonPublic|BindingFlags.Instance)?.GetValue(o);
    static string Prop(object o,string field)=>o?.GetType().GetProperty(field,BindingFlags.NonPublic|BindingFlags.Instance)?.GetValue(o)?.ToString();
    string State(){
        if(!session)session=FindFirstObjectByType<DistrictSession>();
        if(!session)return "no-session";
        var title=session.GetComponent<DriveTitle>();var car=session.Car;var hud=session.GetComponent<DriveHud>();var c=session.GetComponent<DriverCareer>();
        string entry=$" master={AudioListener.volume:F2} profile={Application.productName}"+(PadTextEntry.Open?" entry="+Read(FindFirstObjectByType<PadTextEntry>(),"value"):"");
        if(!session.Ready)return $"title={Read(title,"selected")} creating={Read(title,"creating")} screen={Prop(title,"FormScreen")} focus={Read(title,"formFocus")} count={Read(title,"formCount")} career={((bool?)Read(title,"careerCampaign")==true?"campaign":"freeplay")} query={Read(title,"queryText")} name={Read(title,"areaName")} reviewReady={title?.BoundaryReady} progress={title?.AreaBuildPercent} error={Read(title,"feedback")} loading={session.Loading}"+entry;
        return $"ready mode={session.Foot.Mode} speed={car.Speed:F2} paused={car.Paused} map={car.MapOpen} pin={hud.HasWaypoint} tab={Read(hud,"tab")} row={Read(hud,"selected")} spawn={Read(hud,"spawnMenu")} tune={Read(hud,"tuningOpen")} travel={Read(hud,"travelOpen")} address={Read(hud,"hostAddress")} host={session.Link.IsHost} guest={session.Link.IsGuest} peers={session.Link.Together} missions={c.Active} cmode={c.Mode} slot={(c.shift.campaign?"campaign":"freeplay")} locked={c.CheatsLocked} rating={c.Mine.Rating:F1} district={session.MapId} dispatch={DriverCareer.MenuVisible} phone={c.PhoneApp} page={c.PhonePage} focus={c.PhoneFocus.Replace(' ','-')} glance={c.GlanceOpen} offers={c.Mine.offers.Count} jobs={c.Mine.jobs.Count} compact={c.CompactHud} gps={c.GpsDestination} balance={c.Mine.balance} aboard={c.Mine.jobs.FindAll(j=>j.aboard).Count} model={car.ModelType} gear={session.Foot.Equipped} view={car.View} street={session.Street} connected={pad!=null&&pad.added} aircraft={session.Foot.Aircraft!=null} notice=\"{Read(hud,"notice")}\""+entry;
    }
    IEnumerator Start(){
        Directory.CreateDirectory(dir);InputSystem.settings.backgroundBehavior=InputSettings.BackgroundBehavior.IgnoreFocus;
        pad=DriveSmoke.CareerPad();keys=DriveSmoke.AddCareerKeyboard();int index=0;
        while(true){
            string prefix=Path.Combine(dir,(++index).ToString("D4"));
            while(!File.Exists(prefix+".cmd"))yield return null;
            foreach(string line in File.ReadAllLines(prefix+".cmd")){
                var parts=line.Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries);
                if(parts.Length==0)continue;
                if(parts[0]=="quit"){Application.Quit();yield break;}
                if(parts[0]=="wait"){yield return new WaitForSecondsRealtime(float.Parse(parts[1],System.Globalization.CultureInfo.InvariantCulture));continue;}
                if(parts[0]=="shot"){ScreenCapture.CaptureScreenshot(Path.Combine(dir,parts[1]+".png"));yield return new WaitForEndOfFrame();continue;}
                if(parts[0]=="state"){File.AppendAllText(Path.Combine(dir,"events.txt"),line+" | "+State()+Environment.NewLine);continue;}
                if(parts[0]=="reconnect"){InputSystem.RemoveDevice(pad);yield return null;pad=DriveSmoke.CareerPad();yield return null;continue;}
                // Separate optional placement fixture for isolated curb and door handoff checks.
                // It positions an accepted job's driver and never accepts, hands off, or settles work.
                if(parts[0]=="fixture-curb"||parts[0]=="fixture-door"){
                    var job=session.GetComponent<DriverCareer>().Mine.jobs[0];
                    if(parts[0]=="fixture-door")session.Foot.MapTeleport(CareerStreets.Flat(job.Target.door),out _);
                    else session.Car.Unstuck(job.Target.curb+Vector3.up*.1f,session.Car.transform.rotation);
                    yield return new WaitForSecondsRealtime(1);continue;
                }
                // kb-<Key> tokens press keyboard keys instead of pad buttons, for keyboard-only journeys.
                if(parts[0].StartsWith("kb-")){
                    var held=Array.ConvertAll(parts[0].Split('+'),t=>(Key)Enum.Parse(typeof(Key),t.Substring(3),true));
                    InputSystem.QueueStateEvent(keys,new KeyboardState(held));yield return null;
                    if(parts.Length>1)yield return new WaitForSecondsRealtime(float.Parse(parts[1],System.Globalization.CultureInfo.InvariantCulture));
                    InputSystem.QueueStateEvent(keys,new KeyboardState());yield return null;yield return null;continue;
                }
                GamepadState input=default;
                foreach(string token in parts[0].Split('+')){
                    if(token=="stickdown")input.leftStick=Vector2.down;
                    else if(token=="stickright")input.leftStick=Vector2.right;
                    else if(token=="move")input.leftStick=Vector2.up;
                    else if(token=="gas")input.rightTrigger=1;
                    else if(token=="brake")input.leftTrigger=1;
                    else input=input.WithButton((GamepadButton)Enum.Parse(typeof(GamepadButton),token,true));
                }
                InputSystem.QueueStateEvent(pad,input);yield return null;
                if(parts.Length>1)yield return new WaitForSecondsRealtime(float.Parse(parts[1],System.Globalization.CultureInfo.InvariantCulture));
                InputSystem.QueueStateEvent(pad,new GamepadState());yield return null;yield return null;
            }
            File.WriteAllText(prefix+".done",State());
        }
    }
}
