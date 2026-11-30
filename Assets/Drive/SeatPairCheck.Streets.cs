using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

public partial class SeatPairCheck
{
    void RequireStreet(bool ok,string reason){
        if(ok)return;
        File.WriteAllText(Path.Combine(folder,role+"-failed.txt"),reason);
        Debug.LogError(reason);Application.Quit(10);throw new InvalidOperationException(reason);
    }
    int Reactions(){
        int total=0;foreach(var p in s.Crowd.people)if(p)total+=p.Reactions;
        return total;
    }
    void CheckPlanting(){
        int crowns=0,grass=0;
        foreach(var lod in FindObjectsByType<LODGroup>(FindObjectsInactive.Exclude)){
            if(lod.name.StartsWith("Tree canopies")){
                var levels=lod.GetLODs();
                RequireStreet(levels.Length==2&&levels[1].renderers.Length==1,"Missing distant tree mesh");
                crowns++;
            }else if(lod.name.StartsWith("Planted ground cover"))grass++;
        }
        RequireStreet(crowns>0&&grass>0,"Missing tree or ground-cover tiles on "+s.Location.id);
    }
    bool AimPastWalker(){
        foreach(var p in s.Crowd.people){
            if(!p||!p.CanReact||!p.isActiveAndEnabled||(p.transform.position-s.Link.Peer.transform.position).sqrMagnitude>45*45)continue;
            for(int i=0;i<8;i++){
                var rotation=Quaternion.Euler(0,i*45,0);var ahead=rotation*Vector3.forward;
                var start=p.transform.position-ahead*8+rotation*Vector3.right*2.15f;
                start.y=s.Map.ground.Height(start.x,start.z)+.20f;
                if(Physics.CheckBox(start+ahead*4+Vector3.up*.87f,new Vector3(1.02f,.45f,6.5f),rotation,1,QueryTriggerInteraction.Ignore))continue;
                s.Car.Unstuck(start,rotation);s.Car.Body.linearVelocity=ahead*13;Physics.SyncTransforms();return true;
            }
        }
        return false;
    }
    IEnumerator Fixtures(bool lamp){
        var pole=DriveSmoke.FindApproachablePole(s,lamp,out var heading);
        RequireStreet(pole!=null,"No clear fixture approach");
        DriveSmoke.LaunchAtPole(s.Car,pole,heading,3.6f);
        yield return new WaitForSecondsRealtime(1.0f);
        RequireStreet(!pole.Fallen&&s.Car.Speed<3,"Fixture yielded to a parking-speed bump or failed to resist the car");
        float incoming=lamp?17:13;
        DriveSmoke.LaunchAtPole(s.Car,pole,heading,incoming);
        yield return Until(()=>pole.Fallen,"physical fixture fracture",4);
        float outgoing=Vector3.Dot(s.Car.Body.linearVelocity,heading);
        RequireStreet(outgoing<incoming-.65f,"Fixture imparted no measurable resistance");
        File.WriteAllText(Path.Combine(folder,role+"-fixture.txt"),pole.index+" "+incoming+" "+outgoing.ToString("F2"));
        yield return Until(()=>Other("saw-fixture"),"peer observes fallen fixture");
    }
    IEnumerator ObserveFixture(){
        string file=Path.Combine(folder,(host?"guest":"host")+"-fixture.txt");
        yield return Until(()=>File.Exists(file),"driver tests fixture");
        int index=int.Parse(File.ReadAllText(file).Split(' ')[0]);
        yield return Until(()=>s.Fixtures.poles[index].Fallen,"replicated fixture",5);Mark("saw-fixture");
    }
    IEnumerator ChooseTravelWithKeys(byte id){
        yield return Tap(Key.Escape);
        yield return Tap(Key.Tab);yield return Tap(Key.Tab);
        for(int i=0;i<4;i++)yield return Tap(Key.DownArrow);
        yield return Tap(Key.Enter);
        yield return Tap(Key.Home);
        if(LocationCatalog.All.Count>DriveHud.DestinationsPerPage){
            yield return Tap(Key.RightArrow);yield return Tap(Key.LeftArrow);
        }
        for(int i=0;i<id/DriveHud.DestinationsPerPage;i++)yield return Tap(Key.RightArrow);
        for(int i=0;i<id%DriveHud.DestinationsPerPage;i++)yield return Tap(Key.DownArrow);
        yield return Tap(Key.Enter);
    }
    IEnumerator SharedArrival(byte id,bool usePicker=false){
        string district=LocationCatalog.All[id].id;
        if(usePicker){
            byte suggested=id==1?(byte)0:id;
            if(!host){
                yield return ChooseTravelWithKeys(suggested);
                RequireStreet(s.Ready&&!s.Loading,"Browsing changed the guest's district");
                yield return Tap(Key.Enter);
            }else{
                yield return Until(()=>s.Link.FriendChoice==LocationCatalog.All[suggested].key,"guest proposes "+LocationCatalog.All[suggested].name);
                yield return ChooseTravelWithKeys(id);
                yield return Until(()=>s.Link.FriendHasDestination(LocationCatalog.All[id].key)==true,"guest confirms matching pack");
                RequireStreet(s.Ready&&!s.Loading,"Selecting a district started travel before confirmation");
                ScreenCapture.CaptureScreenshot(Path.Combine(folder,"Travel-"+district+".png"));
                yield return new WaitForSecondsRealtime(.25f);
                yield return Tap(Key.Enter);
            }
        }else if(host)s.ChangeMap(id,s.Visit+1);
        yield return Until(()=>s.Loading&&s.MapId==id,"both see destination "+district);
        if(!host&&id==1)System.Threading.Thread.Sleep(1300); // Simulate a slower guest loading this district.
        bool staged=false,sawCountdown=false;
        while(s.Loading){
            RequireStreet(s.Link.Connected&&s.SharedTravel&&s.Car.Body.isKinematic&&!s.Car.enabled,"Controls unlocked during shared travel");
            RequireStreet(s.GetComponent<DriveTitle>()!=null,"Shared travel screen missing");
            staged|=s.Staged;
            if(s.Link.Countdown>0&&!sawCountdown){
                sawCountdown=true;
                if(id==1)ScreenCapture.CaptureScreenshot(Path.Combine(folder,role+"-loading.png"));
            }
            yield return null;
        }
        long release=DateTime.UtcNow.Ticks;
        RequireStreet(staged&&sawCountdown&&s.Ready&&s.Link.Together&&s.Car.enabled&&!s.Car.Body.isKinematic,"Incomplete release barrier");
        var p=s.Car.Body.position;
        RequireStreet(Physics.Raycast(p+Vector3.up,Vector3.down,out var hit,4,1,QueryTriggerInteraction.Ignore)&&hit.collider.name.StartsWith("Road bed"),"Arrival was off road at "+p);
        float gap=Vector3.Distance(p,s.Link.Peer.transform.position);
        RequireStreet(gap>=8,"Overlapping arrivals at "+p);
        string receipt=Path.Combine(folder,role+"-arrival-"+district+".txt");
        File.WriteAllText(receipt,release+" "+gap.ToString("F2")+" "+s.Crowd.ActiveCount);
        Mark("arrived-"+district);yield return Until(()=>Other("arrived-"+district),"both released "+district);
        string other=Path.Combine(folder,(host?"guest":"host")+"-arrival-"+district+".txt");
        long peerTime=long.Parse(File.ReadAllText(other).Split(' ')[0]);
        RequireStreet(Math.Abs(peerTime-release)<TimeSpan.TicksPerMillisecond*250,"Release skew "+Math.Abs(peerTime-release)/TimeSpan.TicksPerMillisecond+" ms");
        yield return Until(()=>s.Crowd.ActiveCount>0&&s.Traffic.ActiveCount>0,"living district after travel");
        if(host){CheckPlanting();yield return new WaitForSecondsRealtime(.2f);Photo(district);}
    }
    IEnumerator StreetJourney(){
        Mark("watching");yield return Until(()=>Other("watching"),"both observe street");
        if(host){
            CheckPlanting();Photo("manhattan");
            if(File.Exists(Path.Combine(folder,"frontage-photos")))FrontagePhotos();
            bool reacted=false;
            for(int attempt=0;attempt<4&&!reacted;attempt++){
                RequireStreet(AimPastWalker(),"No clear test path past a pedestrian");
                yield return new WaitForSecondsRealtime(.52f);reacted=Reactions()>0;
            }
            RequireStreet(reacted,"No pedestrian reacted to close moving car");
        }
        yield return Until(()=>Reactions()>0,"visible shared near miss",10);
        Mark("reacted");yield return Until(()=>Other("reacted"),"both reacted");
        yield return WitnessJourney();
        if(host)yield return Fixtures(false);else yield return ObserveFixture();
        if(!host)yield return Fixtures(true);else yield return ObserveFixture();
        Mark("fixtures");yield return Until(()=>Other("fixtures"),"fixture checks complete");
        yield return SharedArrival(1);
        yield return SharedArrival(2);
        int generated=-1;for(int i=0;i<LocationCatalog.All.Count;i++)if(LocationCatalog.All[i].id=="eastport-waterfront")generated=i;
        RequireStreet(generated>=0,"Eastport is missing");
        yield return SharedArrival((byte)generated);
        File.WriteAllText(Path.Combine(folder,role+"-result.txt"),"PASS shared close pass, fleeing witness, recovery, resistant fixtures, planted districts and three map switches");
        Mark("finished");yield return Until(()=>Other("finished"),"completed both drives");
        yield return new WaitForSecondsRealtime(.35f);Application.Quit();
    }
    void FrontagePhotos(){
        var camera=s.lens;var previous=camera.transform.position;var rotation=camera.transform.rotation;var fov=camera.fieldOfView;
        try{
            camera.fieldOfView=51;
            void Street(string name,Vector3 target,Vector3 offset){
                camera.transform.position=target+offset;
                camera.transform.LookAt(target);Photo(name);
            }
            Street("Hanover",new Vector3(59.88f,9.12f,-179.03f),new Vector3(2.8f,-1.15f,-9.1f));
            Street("Hanover-Exterior",new Vector3(83f,24f,-152f),new Vector3(49f,-9f,13f));
            Street("Water-Hotels",new Vector3(281.7f,10.25f,15.65f),new Vector3(9.55f,-1.6f,-12.4f));
            Street("95-Wall",new Vector3(269.9f,8.9f,-39.55f),new Vector3(8.5f,-.50f,6.6f));
            Street("Newsstand",new Vector3(268.95f,6.95f,-.68f),new Vector3(4.5f,.27f,-6.2f));
            Street("Garden",new Vector3(98.46f,5.6f,-66.81f),new Vector3(-11,5,11));
        }finally{camera.transform.SetPositionAndRotation(previous,rotation);camera.fieldOfView=fov;}
    }
    IEnumerator WitnessJourney(){
        if(host){
            s.Car.Body.linearVelocity=Vector3.zero;s.Car.Body.angularVelocity=Vector3.zero;
            yield return new WaitForSecondsRealtime(.4f);
            yield return Tap(UnityEngine.InputSystem.Key.F);
            yield return Until(()=>s.Foot.Mode==DriverMode.Walking,"witness scenario on foot");
            s.Foot.SetDrawn(true);yield return Until(()=>s.Foot.WeaponReady,"sidearm drawn");
            RequireStreet(s.Foot.Fire(Vector3.up),"on-foot shot");
            yield return Until(()=>Array.Exists(s.Crowd.people,p=>p&&p.Response==CityWalker.Reaction.Flee),"witness takes an escape path");
            var runner=Array.Find(s.Crowd.people,p=>p&&p.Response==CityWalker.Reaction.Flee);
            File.WriteAllText(Path.Combine(folder,"runner-id"),runner.Id.ToString());
        }
        yield return Until(()=>File.Exists(Path.Combine(folder,"runner-id")),"shared witness ID");
        int id=int.Parse(File.ReadAllText(Path.Combine(folder,"runner-id")));
        yield return Until(()=>s.Crowd.people[id]&&s.Crowd.people[id].Response==CityWalker.Reaction.Flee,"same witness flees");
        var witness=s.Crowd.people[id];var start=witness.transform.position;
        yield return Until(()=>Vector3.Distance(witness.transform.position,start)>1,"witness moves on pavement",4);
        RequireStreet(witness.Health==CityWalker.MaxHealth&&witness.AgentEnabled==host,"incorrect witness damage or guest navigation authority");
        yield return Until(()=>witness.Response==CityWalker.Reaction.None,"witness calms down",8);
        File.WriteAllText(Path.Combine(folder,role+"-witness.txt"),id+" "+Vector3.Distance(witness.transform.position,start).ToString("F2")+" m; hp "+witness.Health);
        Mark("witness");yield return Until(()=>Other("witness"),"witness recovered on both peers");
        if(host)s.Foot.ResetToCar();
    }
}
