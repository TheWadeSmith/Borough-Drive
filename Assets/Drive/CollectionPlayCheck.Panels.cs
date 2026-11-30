using System;
using System.Collections;
using System.IO;
using System.Net;
using UnityEngine;

public sealed partial class CollectionPlayCheck {
    BreakawayBody Panels(VehicleWear wear)=>wear.GetComponent<BreakawayBody>();
    void CheckStages(VehicleWear wear,int hood,int front,int rear,string label){
        var panels=Panels(wear);
        Require(panels&&panels.Stage(0)==hood&&panels.Stage(1)==front&&panels.Stage(2)==rear,label+" | wear "+wear.State);
    }
    IEnumerator PanelPair(){
        if(Host){s.Link.Host(IPAddress.Loopback,0);File.WriteAllText(Path.Combine(folder,"port"),s.Link.BoundPort.ToString());}
        else{
            yield return WaitFor(()=>File.Exists(Path.Combine(folder,"port")),"host port",100);
            s.Link.Join("127.0.0.1",int.Parse(File.ReadAllText(Path.Combine(folder,"port"))));
        }
        yield return WaitFor(()=>s.Link.Together&&s.Link.Peer&&s.Link.FramesReceived>8,"connected",100);
        s.Car.SetImmunity(false);s.Car.Repair();yield return Sync("ready");
        foreach(bool hostOwns in new[]{true,false}){
            var wear=hostOwns==Host?s.Car.Wear:s.Link.Peer.Wear;
            string key=hostOwns?"host-car":"guest-car";var tr=wear.transform;
            if(hostOwns==Host)wear.Impact(tr.TransformPoint(Vector3.forward*2),tr.forward,17,83);
            yield return WaitFor(()=>Panels(wear)&&Panels(wear).Stage(0)==1,key+" loose on peer");
            CheckStages(wear,1,1,0,key+" hood and bumper hanging");yield return Sync(key+"-loose");
            if(hostOwns==Host)wear.Impact(tr.TransformPoint(Vector3.forward*2),tr.forward,28,55);
            yield return WaitFor(()=>Panels(wear).Stage(0)==2,key+" hood missing on peer");
            CheckStages(wear,2,2,0,key+" rear remains mounted");
            yield return Sync(key+"-off");
            if(hostOwns==Host)s.Car.Repair();
            yield return WaitFor(()=>!wear.HasSplitPanels,key+" repaired");
            Note(key+" loose front bumper and hood, both shed, rear intact, repaired on both peers.");
        }
        yield return Sync("finished");
    }
    IEnumerator PanelCourse(){
        var car=s.Car;int original=car.ModelType;car.SetImmunity(false);car.Repair();
        var street=car.Body.position;var facing=car.Body.rotation;
        var start=street+Vector3.up*55;
        var deck=GameObject.CreatePrimitive(PrimitiveType.Cube);
        deck.transform.SetPositionAndRotation(start-Vector3.up*.5f,facing);deck.transform.localScale=new Vector3(35,1,65);
        var wall=GameObject.CreatePrimitive(PrimitiveType.Cube);wall.transform.rotation=facing;wall.transform.localScale=new Vector3(8,2.4f,1);
        car.SetModel(0,false);var wear=car.Wear;
        void CaptureCollision(string name,bool rear=false){
            var body=car.transform;
            float end=rear?-1:1;
            var eye=body.TransformPoint(new Vector3(-3.7f,2.75f,end*4.6f));
            var target=body.TransformPoint(new Vector3(0,.64f,end*.62f));
            DriveSmoke.Capture(s.lens,eye,target,FileAt(name+".jpg"),50);
        }
        IEnumerator Crash(bool rear,float speed){
            var dir=(rear?-1:1)*(facing*Vector3.forward);
            wall.SetActive(false);car.Unstuck(start+Vector3.up*.16f,facing);
            yield return new WaitForSeconds(.45f);
            if(!rear&&speed==10)CaptureCollision("collision-1-intact");
            wall.transform.position=start+dir*4.3f+Vector3.up*1.2f;wall.SetActive(true);Physics.SyncTransforms();
            uint before=wear.State;car.Body.linearVelocity=dir*speed;
            yield return WaitFor(()=>wear.State!=before,"physical impact "+speed,5);
            Note("Wall collision "+speed+" m/s; front/rear dent "+(wear.State&15)+"/"+((wear.State>>4)&15));
            wall.SetActive(false);
            string shot=rear?(speed==10?"collision-4-rear-loose":"collision-5-rear-off"):
                (speed==10?"collision-2-front-loose":"collision-3-front-off");
            CaptureCollision(shot,rear);
        }
        yield return Crash(false,10f);CheckStages(wear,1,1,0,"physical front loosened");
        var hinge=car.transform.Find("Vehicle bodywork/"+DriveCar.Models[0]+"/Breakaway body panels/Hood mount");
        Require(hinge,"hood hinge on real car");float first=hinge.localEulerAngles.x;
        car.Unstuck(start+Vector3.up*.15f,facing);car.Body.linearVelocity=(facing*Vector3.forward)*15;
        float peakMotion=0,until=Time.time+.8f;
        while(Time.time<until){
            yield return null;
            peakMotion=Mathf.Max(peakMotion,Mathf.Abs(Mathf.DeltaAngle(first,hinge.localEulerAngles.x)));
        }
        Require(peakMotion>4,"hood moves while driving");
        yield return Crash(false,14);CheckStages(wear,2,2,0,"physical hood and front bumper released");
        Require(GameObject.Find("Detached Hood")&&GameObject.Find("Detached Front bumper"),"physical debris exists");
        yield return Crash(true,10);CheckStages(wear,2,2,1,"physical rear loosened");
        yield return Crash(true,14);CheckStages(wear,2,2,2,"physical rear released");
        car.Repair();yield return null;
        Require(!wear.HasSplitPanels,"repair after wall collisions");
        CaptureCollision("collision-6-repaired");
        for(int id=0;id<CityFleet.Current.vehicles.Length;id++){
            var spec=CityFleet.Road(id);Require(spec.openShell&&spec.openTraffic&&spec.breakaway.Length==3,"baked model "+id);
            foreach(var part in spec.breakaway)Require(part&&part.bounds.size.x>.85f&&part.vertexCount>=9,"model "+id+" has textured panel");
            if(id>=DriveCar.Models.Length)continue;
            car.Repair();car.SetModel(id,false);car.Ignite();yield return null;
            CheckStages(wear,2,2,2,"wreck shed all three on "+DriveCar.Models[id]);
            car.Repair();yield return null;Require(!wear.HasSplitPanels,"restore intact model "+id);
        }
        var traffic=s.Traffic.VehicleTransform(0);
        Require(traffic,"traffic available");var npcWear=traffic.GetComponent<VehicleWear>();
        s.Traffic.CollisionAt(0,traffic.TransformPoint(Vector3.back*2),-traffic.forward,20);
        CheckStages(npcWear,0,0,1,"traffic rear bumper hanging");
        Require(traffic.GetComponent<MeshFilter>().sharedMesh==CityFleet.Road(npcWear.Model).openTraffic,"traffic body cutout");
        s.Traffic.CollisionAt(0,traffic.TransformPoint(Vector3.back*2),-traffic.forward,24);
        CheckStages(npcWear,0,0,2,"traffic rear bumper removed");
        Note("Traffic collision path shed only the rear bumper on the combined traffic mesh.");
        Destroy(deck);Destroy(wall);car.SetModel(0,false);car.Unstuck(street+Vector3.up*.12f,facing);yield return new WaitForSeconds(.6f);
        var target=car.transform.TransformPoint(new Vector3(0,.8f,.65f));
        var eye=car.transform.TransformPoint(new Vector3(-4.3f,3.45f,4.3f));
        DriveSmoke.Capture(s.lens,eye,target,FileAt("intact.jpg"),53);
        car.Spatter.Add(CarSpatter.Encode(new Vector3(-.45f,.78f,1.75f)));
        wear.Impact(car.transform.TransformPoint(Vector3.forward*2),car.transform.forward,20,80);yield return null;
        DriveSmoke.Capture(s.lens,eye,target,FileAt("loose.jpg"),53);
        wear.Impact(car.transform.TransformPoint(Vector3.forward*2),car.transform.forward,26,54);yield return new WaitForSeconds(1.5f);
        DriveSmoke.Capture(s.lens,eye+car.transform.right*.5f+car.transform.forward*1.4f,target,FileAt("detached.jpg"),58);
        var detached=GameObject.Find("Detached Hood");
        Require(detached,"detached hood available to check coating");
        var coating=new MaterialPropertyBlock();
        detached.GetComponentInChildren<MeshRenderer>().GetPropertyBlock(coating);
        Require(coating.GetInt("_BDMarkCount")==1&&coating.GetVectorArray("_BDMarks").Length==8,
            "detached hood kept the originating car's contact mark");
        Note("Detached hood renderer retained the originating car's contact mark.");
        car.Repair();yield return null;Require(!wear.HasSplitPanels,"final repair");
        car.SetModel(original,false);Note("Four directional wall impacts, hood movement, physical debris, eight wreck and repair cycles, nine panel kits passed.");
    }
}
