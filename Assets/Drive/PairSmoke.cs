using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

// Opt-in two-player check. Both players use the normal Host / Join paths.
public class PairSmoke : MonoBehaviour
{
    string role,folder;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Optional(){
        var args=Environment.GetCommandLineArgs();int i=Array.IndexOf(args,"-drivePair");
        if(i<0||i+2>=args.Length)return;
        var t=new GameObject("Pair check").AddComponent<PairSmoke>();t.role=args[i+1];t.folder=args[i+2];Application.runInBackground=true;
    }
    [Serializable] class Evidence{
        public bool passed,joined,sawWorld,peerMoved,disconnect,rejoined,crowdShared,guestAgentsOff;public int guestPathQueries;public int firstFrames,lastFrames;
        public float localTravel,peerTravel,peakSpeed;
        public bool fallenLamp,guestSign,fixturesOnRejoin,deathShared;
        public bool travelled,cornerSpawn,zoneStreaming,zonesRetired,bothDistricts;
        public int activeAtCorner,activeAfterTravel;
    }
    IEnumerator Start(){
        yield return DriveSmoke.LoadForCheck();
        Directory.CreateDirectory(folder);yield return new WaitForSecondsRealtime(.7f);
        var s=FindAnyObjectByType<DistrictSession>();var net=s.Link;var e=new Evidence();bool host=role=="host";
        var kb=InputSystem.AddDevice<Keyboard>();
        if(host){net.Host();File.WriteAllText(Path.Combine(folder,"ready"),net.IsHost?"ready":"failed");}
        else net.Join(DriveLink.LocalAddress().ToString());
        float deadline=Time.realtimeSinceStartup+50;
        while(!net.Together&&Time.realtimeSinceStartup<deadline)yield return null;
        if(net.Together){
            e.joined=true;Vector3 first=net.Peer.transform.position,own=s.Car.Body.position;int routes=s.Crowd.PathQueries;
            if(host){
                s.Extras.SetNight(true);s.Extras.SetRamps(true);s.Car.SetPaint(4,false);
                s.Crowd.people[2].Impact(Vector3.right*20,s.Car.transform);
                s.Fixtures.poles[0].Tip(Vector3.forward*12);
            }
            else yield return new WaitForSecondsRealtime(.45f);
            float endInput=Time.realtimeSinceStartup+1.65f;
            while(Time.realtimeSinceStartup<endInput){
                InputSystem.QueueStateEvent(kb,new KeyboardState(Key.W));
                e.peakSpeed=Mathf.Max(e.peakSpeed,s.Car.Speed);
                yield return null;
            }
            InputSystem.QueueStateEvent(kb,new KeyboardState());
            yield return new WaitForSecondsRealtime(.40f);
            e.crowdShared=host || (net.CrowdFrames>4&&s.Crowd.people[2].State!=CityWalker.Motion.Walking&&net.Peer!=null&&net.Peer.PaintIndex==4&&net.Peer.Spatter!=0);
            e.guestAgentsOff=host || System.Array.TrueForAll(s.Crowd.people,p=>!p.AgentEnabled&&p.PhysicalLimbs==0);
            e.guestPathQueries=host?0:s.Crowd.PathQueries-routes;
            e.sawWorld=s.Extras.Night&&s.Extras.Ramps;e.firstFrames=net.FramesReceived;
            e.localTravel=Vector3.Distance(s.Car.Body.position,own);
            e.peerTravel=net.Peer==null?0:Vector3.Distance(net.Peer.transform.position,first);
            e.peerMoved=e.peerTravel>1;
            e.fallenLamp=s.Fixtures.poles[0].Fallen;
            e.deathShared=s.Crowd.people[2].Health==0&&s.Crowd.people[2].State==CityWalker.Motion.Dead;
            if(!host){
                var sign=DriveSmoke.FindApproachablePole(s,false,out var heading);
                if(sign){Debug.Log("Guest driving into "+sign.name+" at "+sign.Base);DriveSmoke.LaunchAtPole(s.Car,sign,heading,12);}
            }
            float signBy=Time.realtimeSinceStartup+4;
            while(Time.realtimeSinceStartup<signBy){
                foreach(var pole in s.Fixtures.poles)
                    if(!pole.lamp&&pole.Fallen&&(host||pole.Body.isKinematic))e.guestSign=true;
                if(e.guestSign)break;
                yield return null;
            }
            if(!host){
                net.Leave();e.disconnect=!net.Active;
                yield return new WaitForSecondsRealtime(1.0f);net.Join(DriveLink.LocalAddress().ToString());
            }else{
                while(net.Together&&Time.realtimeSinceStartup<deadline)yield return null;
                e.disconnect=!net.Together&&net.IsHost;
            }
            while(!net.Together&&Time.realtimeSinceStartup<deadline)yield return null;
            e.rejoined=net.Together;
            yield return new WaitForSecondsRealtime(host?1.3f:.9f);e.lastFrames=net.FramesReceived;
            e.fixturesOnRejoin=s.Fixtures.poles[0].Fallen&&Array.Exists(s.Fixtures.poles,p=>!p.lamp&&p.Fallen);
            if(host)s.ChangeMap(1,s.Visit+1);
            float travelBy=Time.realtimeSinceStartup+32;
            while((s.MapId!=1||!s.Ready||!net.Together)&&Time.realtimeSinceStartup<travelBy)yield return null;
            e.travelled=s.Ready&&s.MapId==1&&net.Together;
            if(e.travelled){
                if(!host){float by=Time.realtimeSinceStartup+5;while(net.CrowdFrames<5&&Time.realtimeSinceStartup<by)yield return null;}
                var car=s.Car;
                Vector3 spawn=new(s.Map.spawn[0],car.Body.position.y,s.Map.spawn[1]);
                if(!host)spawn-=Quaternion.Euler(0,s.Map.spawn[2],0)*Vector3.forward*9;
                e.cornerSpawn=Vector3.Distance(car.Body.position,spawn)<1.5f&&Physics.Raycast(car.Body.position+Vector3.up*2,Vector3.down,out var road,4,1,QueryTriggerInteraction.Ignore)&&road.collider.name.StartsWith("Road bed");
                uint initial=s.Crowd.ActiveZones;
                e.activeAtCorner=Array.FindAll(s.Crowd.people,p=>p&&p.isActiveAndEnabled).Length;
                if(!host){
                    yield return new WaitForSecondsRealtime(.8f);
                    // Drive a distant zone loaded by the host while the host stays at Market/Patrick.
                    var street=Array.Find(s.Map.roads,r=>r.name=="West Patrick Street"&&Array.Exists(r.points,p=>p.x < -450));
                    if(street!=null){
                        var pt=new Vector2(-490,0);
                        for(int i=1;i<street.points.Length;i++){
                            var a=street.points[i-1];var b=street.points[i];
                            if((a.x+490)*(b.x+490)<=0&&Mathf.Abs(b.x-a.x)>.1f){pt=Vector2.Lerp(a,b,(-490-a.x)/(b.x-a.x));break;}
                        }
                        car.Body.position=new Vector3(pt.x,s.Map.ground.Height(pt.x,pt.y)+.15f,pt.y);car.Body.linearVelocity=Vector3.zero;
                    }
                }
                float zoneBy=Time.realtimeSinceStartup+6;
                while(s.Crowd.ActiveZones==initial&&Time.realtimeSinceStartup<zoneBy)yield return null;
                yield return new WaitForSecondsRealtime(.75f);
                e.activeAfterTravel=Array.FindAll(s.Crowd.people,p=>p&&p.isActiveAndEnabled).Length;
                e.zoneStreaming=initial!=s.Crowd.ActiveZones&&e.activeAtCorner>0&&e.activeAfterTravel<1600&&(!host||e.activeAtCorner>=400);
                if(!host)e.guestAgentsOff&=Array.TrueForAll(s.Crowd.people,p=>!p||!p.gameObject.activeSelf||!p.AgentEnabled);
                if(host&&net.Peer){
                    yield return new WaitForSecondsRealtime(1);
                    car.Body.position=net.Peer.transform.position+Vector3.back*10;car.Body.linearVelocity=Vector3.zero;
                }
                zoneBy=Time.realtimeSinceStartup+5;
                while((initial&~s.Crowd.ActiveZones)==0&&Time.realtimeSinceStartup<zoneBy)yield return null;
                e.zonesRetired=(initial&~s.Crowd.ActiveZones)!=0&&Array.Exists(s.Crowd.people,p=>p&&!p.gameObject.activeSelf);
                if(host){yield return new WaitForSecondsRealtime(1);s.ChangeMap(0,s.Visit+1);}
                travelBy=Time.realtimeSinceStartup+32;
                while((s.MapId!=0||!s.Ready||!net.Together)&&Time.realtimeSinceStartup<travelBy)yield return null;
                e.bothDistricts=s.MapId==0&&s.Ready&&net.Together;
                yield return new WaitForSecondsRealtime(host?1f:.6f);
            }
        }
        e.passed=e.bothDistricts&&e.travelled&&e.cornerSpawn&&e.zoneStreaming&&e.zonesRetired&&e.deathShared&&e.fallenLamp&&e.guestSign&&e.fixturesOnRejoin&&e.crowdShared&&e.guestAgentsOff&&e.guestPathQueries==0&&e.joined&&e.sawWorld&&e.peerMoved&&e.disconnect&&e.rejoined&&e.firstFrames>8&&e.lastFrames>4;
        File.WriteAllText(Path.Combine(folder,role+".json"),JsonUtility.ToJson(e,true));net.Leave();Application.Quit(e.passed?0:2);
    }
}

