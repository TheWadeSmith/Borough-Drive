using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

public partial class DriveSmoke {
    bool CheckBoundary(DistrictSession session){
        var map=session.Map;
        var edge=map.Boundary;
        Vector2 center=new(map.spawn[0],map.spawn[1]),outside=default,inside=default;
        bool found=false,wall=false;
        for(int iz=-9;iz<=9&&!wall;iz++)for(int ix=-9;ix<=9&&!wall;ix++){
            outside=new Vector2(map.WorldX*ix*.111f,map.WorldZ*iz*.111f);
            if(edge.Contains(outside))continue;
            found=true;
            inside=edge.KeepInside(center,outside,3);
            if(!edge.Contains(inside,2.9f))continue;
            var direction=(outside-inside).normalized;
            var horizontal=new Vector3(direction.x,0,direction.y);
            var start=new Vector3(inside.x,map.ground.Height(inside.x,inside.y)+2,inside.y);
            wall=edge.GetComponent<Collider>().Raycast(new Ray(start,horizontal),out _,12);
        }
        bool blocked=wall&&!session.Foot.MapTeleport(outside,out var message);
        bool passed=found&&wall&&blocked&&edge.DistanceField;
        File.WriteAllText(Path.Combine(folder,"boundary-result.txt"),
            $"{(passed?"PASS":"FAIL")} | irregular edge {found} | wall hit {wall} | outside teleport rejected {blocked} | edge mist field {edge.DistanceField!=null} | {inside} toward {outside}");
        return passed;
    }

    IEnumerator TownCheck(DistrictSession session){
        InputSystem.settings.backgroundBehavior=InputSettings.BackgroundBehavior.IgnoreFocus;
        var keys=AddCheckKeyboard();var mouse=InputSystem.AddDevice<Mouse>();
        IEnumerator Press(Key key){
            InputSystem.QueueStateEvent(keys,new KeyboardState(key));yield return null;yield return null;
            InputSystem.QueueStateEvent(keys,new KeyboardState());yield return null;yield return null;
        }
        if(!session.Map.HasTown){Debug.LogError("Expected whole town");Application.Quit(11);yield break;}
        var car=session.Car;var map=session.Map;int count=session.Traffic.Count;
        int old=car.ModelType,next=(old+1)%DriveCar.Models.Length;
        bool saved=PlayerPrefs.HasKey("Borough.Car.Type");int preference=PlayerPrefs.GetInt("Borough.Car.Type");
        yield return Press(Key.Escape);yield return Press(Key.Tab);
        yield return Press(Key.UpArrow);yield return Press(Key.Enter);
        ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Player car menu.png"));yield return new WaitForEndOfFrame();
        yield return Press(Key.DownArrow);yield return Press(Key.Enter);
        bool spawned=car.ModelType==next&&session.Traffic.Count==count&&session.Foot.Mode==DriverMode.Driving;
        if(saved)PlayerPrefs.SetInt("Borough.Car.Type",preference);else PlayerPrefs.DeleteKey("Borough.Car.Type");
        PlayerPrefs.Save();
        yield return Press(Key.Escape);
        // Pick a recorded road beyond the detailed district using the packaged town pages.
        Vector2 at=default;float best=0;
        foreach(var page in map.town.pages){
            session.Town.PrepareAt(new Vector2((page.east+page.west)/2,(page.north+page.south)/2));
            foreach(var road in map.roads){
                for(int i=1;i<road.points.Length;i++){
                    var a=road.points[i-1];var b=road.points[i];var mid=(a+b)/2;
                    if(Mathf.Abs(mid.x)<map.halfX+85&&Mathf.Abs(mid.y)<map.halfZ+85)continue;
                    float length=(b-a).magnitude;if(length>best){best=length;at=mid;}
                }
            }
        }
        yield return Press(Key.M);yield return new WaitForSecondsRealtime(.5f);
        float units=Mathf.Max(.35f,Mathf.Min(Screen.width/1440f,Screen.height/810f));
        float w=Screen.width/units,h=Screen.height/units,aspect=map.WorldX/map.WorldZ;
        float fw=Mathf.Min(w*.74f,(h-156)*aspect),fh=fw/aspect;
        var pixel=new Vector2((w*.5f+at.x/(2*map.WorldX)*fw)*units,(h*.5f-2+at.y/(2*map.WorldZ)*fh)*units);
        ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Whole town map.png"));yield return new WaitForEndOfFrame();
        InputSystem.QueueStateEvent(mouse,new MouseState{position=pixel}.WithButton(MouseButton.Left));yield return null;yield return null;
        InputSystem.QueueStateEvent(mouse,new MouseState{position=pixel});yield return null;yield return null;
        yield return new WaitForSecondsRealtime(.8f);
        var now=car.transform.position;float error=Vector2.Distance(at,new Vector2(now.x,now.z));
        bool moved=best>0&&!car.MapOpen&&error<36;
        Capture(session.lens,now+car.transform.rotation*new Vector3(-9,9,-12),now+car.transform.forward*9,Path.Combine(folder,"Town street.jpg"));
        InputSystem.QueueStateEvent(keys,new KeyboardState(Key.Space));yield return new WaitForSecondsRealtime(.8f);
        InputSystem.QueueStateEvent(keys,new KeyboardState());yield return null;
        yield return Press(Key.F);yield return new WaitForSecondsRealtime(1.3f);
        int parkedTraffic=session.Traffic.Count;
        var feet=session.Foot.Position;bool walking=session.Foot.Mode==DriverMode.Walking;
        yield return Press(Key.Escape);yield return Press(Key.Enter);yield return Press(Key.Escape);
        bool parked=walking&&session.Foot.Mode==DriverMode.Walking&&Vector3.Distance(feet,session.Foot.Position)<1&&
            Vector3.Distance(feet,car.transform.position)>2&&car.Away&&session.Traffic.Count==parkedTraffic;
        if(saved)PlayerPrefs.SetInt("Borough.Car.Type",preference);else PlayerPrefs.DeleteKey("Borough.Car.Type");
        PlayerPrefs.Save();
        int groundPages=0;bool modeledGround=true;
        foreach(var renderer in session.Town.GetComponentsInChildren<MeshRenderer>()){
            if(renderer.name!="Municipal ground")continue;
            groundPages++;
            modeledGround &= renderer.sharedMaterial && renderer.sharedMaterial==CityAssetSet.Current.gaiaSoil;
        }
        modeledGround &= groundPages>0;
        var result=$"{map.town.name} | {map.town.pages.Length} sections | fleet selection {spawned} | traffic {count} to {session.Traffic.Count} | driverless spawn on foot {parked} (local traffic {parkedTraffic} to {session.Traffic.Count}) | click teleport {moved} | target error {error:F1} m | Gaia soil on {groundPages} loaded outer sections {modeledGround} | at {now}";
        int paint=0,paths=0;
        foreach(var renderer in session.Town.GetComponentsInChildren<MeshRenderer>()){
            if(renderer.name=="Pale lane paint"||renderer.name=="Yellow lane paint")paint++;
            if(renderer.name=="Pedestrian paving")paths++;
        }
        result+=$" | loaded paving meshes {paths}, lane-marking meshes {paint} | air density {Shader.GetGlobalFloat("_BDAirDensity"):F5}";
        File.WriteAllText(Path.Combine(folder,"town-result.txt"),result);Debug.Log(result);
        Application.Quit(spawned&&moved&&parked&&modeledGround?0:12);
    }
}
