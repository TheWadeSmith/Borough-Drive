using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

public partial class DriveHud
{
    [Serializable] sealed class IconLayout { public Rect frame,uv;public IconMark[] marks;public int scanned; }
    internal string CheckAddressIndex(out bool equal){
        var places=session.Map.places;
        var points=new Vector2[4096];var expected=new DistrictPlace[points.Length];
        var rng=new System.Random(813);
        for(int i=0;i<points.Length;i++){
            var near=places.Length>0?places[rng.Next(places.Length)]:null;
            points[i]=i%2==0&&near!=null?new Vector2(near.x+(float)rng.NextDouble()*4,near.z):
                new Vector2(((float)rng.NextDouble()*2-1)*session.Map.WorldX,((float)rng.NextDouble()*2-1)*session.Map.WorldZ);
        }
        var watch=System.Diagnostics.Stopwatch.StartNew();
        for(int i=0;i<points.Length;i++){
            float best=225;
            foreach(var place in places){
                if(place==null)continue;
                float d=(new Vector2(place.x,place.z)-points[i]).sqrMagnitude;
                if(d<best){best=d;expected[i]=place;}
            }
        }
        double linear=watch.Elapsed.TotalMilliseconds;
        NearestAddress(points[0],225);watch.Restart();equal=true;
        for(int i=0;i<points.Length;i++)if(NearestAddress(points[i],225)!=expected[i])equal=false;
        return $"{places.Length} places | {points.Length} queries | linear {linear:F2} ms | indexed {watch.Elapsed.TotalMilliseconds:F2} ms | same results {equal}";
    }
    internal string CaptureIconLayout(bool expanded){
        Rect frame=expanded?AtlasFrame(width,height):MinimapFrame();
        return JsonUtility.ToJson(new IconLayout{frame=frame,uv=expanded?AtlasUV:MinimapUV(session.Car,frame),
            marks=iconMarks.ToArray(),scanned=VisibleIconCandidates});
    }
}
public partial class DriveSmoke
{
    IEnumerator CheckMapIcons(DistrictSession session){
        InputSystem.settings.backgroundBehavior=InputSettings.BackgroundBehavior.IgnoreFocus;
        var keyboard=CheckKeyboard??AddCheckKeyboard();
        var hud=session.GetComponent<DriveHud>();
        var mouse=InputSystem.AddDevice<Mouse>();
        IEnumerator Snapshot(string view,bool expanded){
            yield return new WaitForEndOfFrame();
            File.WriteAllText(Path.Combine(folder,view+".json"),hud.CaptureIconLayout(expanded));
            ScreenCapture.CaptureScreenshot(Path.Combine(folder,view+".png"));
        }
        yield return Snapshot("Minimap",false);
        InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.M));
        yield return null;yield return null;
        InputSystem.QueueStateEvent(keyboard,new KeyboardState());
        yield return new WaitForSecondsRealtime(.6f);
        int overview=hud.VisiblePlaceCount;
        yield return Snapshot("Overview",true);
        var box=hud.FirstIconBox;var scale=Mathf.Max(.35f,Mathf.Min(Screen.width/1440f,Screen.height/810f));
        var target=box.center*scale;
        InputSystem.QueueStateEvent(mouse,new MouseState{position=new Vector2(target.x,Screen.height-target.y)});
        yield return new WaitForSecondsRealtime(.25f);
        string hover=hud.HoveredPlace;
        yield return Snapshot("Place name",true);
        for(int i=0;i<3;i++){
            InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.Equals));yield return null;yield return null;
            InputSystem.QueueStateEvent(keyboard,new KeyboardState());yield return null;yield return null;
        }
        yield return new WaitForSecondsRealtime(.6f);
        yield return Snapshot("Zoomed",true);
        var frames=new List<float>(120);
        for(int i=0;i<120;i++){yield return null;frames.Add(Time.unscaledDeltaTime*1000);}
        frames.Sort();
        string addressCheck=hud.CheckAddressIndex(out bool equal);
        File.WriteAllText(Path.Combine(folder,"address-index.txt"),addressCheck);
        bool success=equal&&session.Car.MapOpen&&overview>0&&hud.VisiblePlaceCount>0&&hud.MapZoom>1.5f&&!string.IsNullOrEmpty(hover);
        File.WriteAllText(Path.Combine(folder,"map-icon-result.txt"),
            $"{(success?"PASS":"FAIL")} | {session.DistrictName} | overview {overview} | hover {hover} | zoom {hud.MapZoom:F2} | visible {hud.VisiblePlaceCount} | scanned {hud.VisibleIconCandidates} | median {frames[60]:F2} ms, p99 {frames[117]:F2} ms, worst {frames[119]:F2} ms");
        Application.Quit(success?0:27);
    }
}

