using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

public sealed partial class CollectionPlayCheck
{
    IEnumerator MenuFrame(string name){
        yield return null;yield return new WaitForEndOfFrame();
        var frame=ScreenCapture.CaptureScreenshotAsTexture();
        File.WriteAllBytes(FileAt(name+".png"),frame.EncodeToPNG());Destroy(frame);
    }
    IEnumerator StartFromTitle(){
        yield return Tap(Key.Enter);
        if(role=="road"&&s.Loading)yield return MenuFrame("Loading");
        yield return WaitFor(()=>s.Ready,"normal title to driving",150);
        yield return new WaitForSeconds(.6f);
    }
    IEnumerator AlphaMenuCheck(){
        yield return new WaitForSecondsRealtime(.5f);
        Note(Application.version+" "+Screen.width+"x"+Screen.height);
        if(role=="art"){
            yield return StartFromTitle();
            for(int district=0;district<2;district++){
                if(district==1){s.ChangeMap(1,s.Visit+1);yield return WaitFor(()=>s.Ready,"Frederick street",140);}
                int model=district==0?7:1;
                s.Car.SetModel(model,false);s.Car.SetPaint(district==0?4:0,false);
                yield return new WaitForSeconds(.6f);
                var t=s.Car.transform;
                for(int n=0;n<3;n++){
                    var eye=t.TransformPoint(new Vector3(n==2?4.5f:-4.5f,1.45f+n*.35f,5.8f+n*.32f));
                    var center=t.TransformPoint(new Vector3(0,.8f,0));
                    var right=Vector3.Cross(Vector3.up,(center-eye).normalized).normalized;
                    DriveSmoke.Capture(s.lens,eye,center-right*2.3f+Vector3.up*.38f,FileAt(s.Location.id+"-"+n+".jpg"),48);
                }
                Note(s.Location.id+" "+DriveCar.Models[model]+" "+CityFleet.Road(model).shell.name);
            }
            yield break;
        }
        yield return MenuFrame("Manhattan");
        if(role=="road"){DontDestroyOnLoad(gameObject);yield return StartFromTitle();yield return RoadSelection();yield break;}
        yield return Tap(Key.DownArrow);yield return Tap(Key.DownArrow);
        yield return Tap(Key.RightArrow);yield return MenuFrame("Frederick");
        yield return Tap(Key.RightArrow);yield return MenuFrame("Area-selection");
        if(role=="title")yield break;
        yield return Tap(Key.DownArrow);yield return Tap(Key.Enter);yield return MenuFrame("Place-search");
        var form=FindAnyObjectByType<DriveTitle>();
        form.FillAreaForm("{\"name\":\"日本橋・São João – Straße de l’Île aux Érables et du Marché\",\"region\":\"東京都 · Québec\",\"latitude\":35.68,\"longitude\":139.77,\"width\":100,\"depth\":300,\"perZone\":12}");
        yield return MenuFrame("Multilingual-form");Press(Key.LeftCtrl,Key.Enter);yield return null;yield return null;Press();yield return null;
        yield return MenuFrame("Validation-error");
        yield return Tap(Key.Escape);
    }
    IEnumerator RoadSelection(){
        var car=s.Car;
        const string preference="Borough.Car.Type";
        bool saved=PlayerPrefs.HasKey(preference);int old=PlayerPrefs.GetInt(preference);
        Vector3 start=car.Body.position;Quaternion facing=car.Body.rotation;
        try{
            yield return MenuFrame("HUD");
            yield return Tap(Key.J);yield return MenuFrame("Dispatch");yield return Tap(Key.J);
            yield return Tap(Key.M);yield return new WaitForSecondsRealtime(.55f);yield return MenuFrame("Map");yield return Tap(Key.M);
            yield return new WaitForSecondsRealtime(.4f);
            yield return Tap(Key.Escape);yield return MenuFrame("Drive");
            yield return Tap(Key.Tab);yield return MenuFrame("Vehicle");
            yield return Tap(Key.UpArrow);yield return Tap(Key.Enter);yield return MenuFrame("Spawn-list");
            yield return Tap(Key.Tab);yield return MenuFrame("World-and-mode");
            yield return Tap(Key.Tab);yield return MenuFrame("Multiplayer");
            yield return Tap(Key.Tab);yield return MenuFrame("Graphics");
            yield return Tap(Key.Tab);yield return MenuFrame("Controls");
            yield return Tap(Key.Tab);yield return MenuFrame("Sound");
            yield return Tap(Key.Escape);
            int first=car.ModelType;
            for(int i=0;i<DriveCar.Models.Length;i++){
                car.Unstuck(start,facing);
                yield return Tap(Key.Escape);
                // The pause menu keeps its tab when reopened. Navigate by the displayed tab order.
                if(i==0){yield return Tap(Key.Tab);yield return Tap(Key.Tab);}
                yield return Tap(Key.RightArrow);int id=car.ModelType;
                Require(id==(first+i+1)%DriveCar.Models.Length,"selected road menu slot "+i);
                var spec=CityFleet.Road(id);
                var filter=car.transform.Find("Vehicle bodywork/"+DriveCar.Models[id]).GetComponent<MeshFilter>();
                Require(filter.sharedMesh==spec.shell,"rendered slot "+id);
                yield return Tap(Key.Escape);Press(Key.W);
                yield return WaitFor(()=>Vector3.Distance(start,car.Body.position)>2,"drive "+id,12);Press();
                var t=car.transform;
                DriveSmoke.Capture(s.lens,t.TransformPoint(new Vector3(-4.6f,2,5.9f)),t.TransformPoint(Vector3.up*.85f),FileAt(id+"-"+DriveCar.Models[id]+".jpg"),49);
                Note("Driven "+id+" "+DriveCar.Models[id]+" mesh "+spec.shell.name);
                while(car.View!=1)yield return Tap(Key.C);
                Require(filter.GetComponent<MeshRenderer>().enabled,"pack shell visible in cockpit");
                yield return MenuFrame("Cockpit-"+id);
                while(car.View!=0)yield return Tap(Key.C);
                yield return null;
            }
            car.Unstuck(start,facing);yield return Tap(Key.Escape);
            for(int i=0;i<6;i++)yield return Tap(Key.Tab);
            for(int i=0;i<6;i++)yield return Tap(Key.DownArrow);
            yield return Tap(Key.Enter);
            yield return WaitFor(()=>FindAnyObjectByType<DriveTitle>(),"return to main menu",30);
            yield return MenuFrame("Returning-player");
        }finally{
            if(saved)PlayerPrefs.SetInt(preference,old);else PlayerPrefs.DeleteKey(preference);
            PlayerPrefs.Save();
        }
    }
}
