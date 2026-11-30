using System;
using System.Collections;
using System.IO;
using UnityEngine;

// Exercises contact physics, the on-foot shot path, the drivable fleet, and repair in a player.
public sealed class VehicleWearCheck : MonoBehaviour
{
    string folder;
    bool failed;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Launch(){
        var args=Environment.GetCommandLineArgs();
        int i=Array.IndexOf(args,"-vehicleWearCheck");if(i<0||i+1>=args.Length)return;
        var check=new GameObject("Vehicle wear check").AddComponent<VehicleWearCheck>();
        check.folder=Path.GetFullPath(args[i+1]);Application.runInBackground=true;
    }
    void Check(bool pass,string label){
        failed|=!pass;File.AppendAllText(Path.Combine(folder,"checks.txt"),(pass?"PASS ":"FAIL ")+label+Environment.NewLine);
    }
    IEnumerator Start(){
        Directory.CreateDirectory(folder);yield return DriveSmoke.LoadForCheck();
        var s=FindAnyObjectByType<DistrictSession>();var car=s.Car;var foot=s.Foot;var wear=car.Wear;
        car.SetImmunity(false);car.Repair();car.SetModel(0,false);yield return new WaitForSeconds(.45f);
        foot.Interact();yield return new WaitForSeconds(1.35f);foot.SetDrawn(true);yield return new WaitForSeconds(.4f);
        var person=foot.GetComponentInChildren<CharacterController>();var body=car.transform;
        var original=body.position;var facing=body.rotation;
        void Stand(Vector3 where){person.enabled=false;person.transform.position=where;person.enabled=true;Physics.SyncTransforms();}
        bool Shoot(Vector3 target)=>foot.Fire((target-foot.Position-Vector3.up*1.44f).normalized);
        for(int i=0;i<4;i++){
            var tire=wear.WheelCenter(i);
            var outwards=body.right*(i%2==0?-1:1);
            Stand(tire+outwards*3.2f-Vector3.up*.25f);
            if(i==0){
                bool panelHit=Shoot(body.TransformPoint(new Vector3(-.83f,.66f,0)))&&wear.FlatMask==0;
                Check(panelHit,"A body-panel hit leaves the tires inflated");yield return new WaitForSeconds(.37f);
                Vector3 middle=(foot.Position+Vector3.up*1.44f+tire)*.5f;
                var screen=GameObject.CreatePrimitive(PrimitiveType.Cube);screen.transform.position=middle;Physics.SyncTransforms();
                bool occluded=Shoot(tire)&&wear.FlatMask==0;screen.SetActive(false);Destroy(screen);
                Check(occluded,"Solid cover protects a wheel");yield return new WaitForSeconds(.37f);
            }
            bool fired=Shoot(tire);yield return new WaitForFixedUpdate();yield return new WaitForFixedUpdate();
            var wheels=car.GetComponentsInChildren<WheelCollider>();
            bool limited=wheels[i].radius<.25f&&wheels[i].sidewaysFriction.stiffness<.8f;
            Check(fired&&wear.FlatMask==((1<<(i+1))-1)&&limited,"Shot flattens only wheel "+i+" and reduces its radius and grip");
            if(i==0){
                var close=wear.WheelCenter(i);
                DriveSmoke.Capture(s.lens,close-body.right*1.80f+body.forward*.66f+Vector3.up*.30f,close+Vector3.up*.16f,Path.Combine(folder,"Flat tire.jpg"));
            }
            yield return new WaitForSeconds(.37f);
        }
        car.Repair();yield return new WaitForFixedUpdate();yield return new WaitForFixedUpdate();
        Check(wear.FlatMask==0&&Array.TrueForAll(car.GetComponentsInChildren<WheelCollider>(),w=>w.radius>.33f&&w.sidewaysFriction.stiffness>1),
            "Repair restores all four tires and grip");
        // A test deck above the live map keeps the collision speed and direction repeatable.
        var center=original+Vector3.up*55;
        var deck=GameObject.CreatePrimitive(PrimitiveType.Cube);deck.transform.SetPositionAndRotation(center-Vector3.up*.5f,facing);deck.transform.localScale=new Vector3(19,1,24);
        var wall=GameObject.CreatePrimitive(PrimitiveType.Cube);wall.transform.SetPositionAndRotation(center+body.forward*4+Vector3.up*1.2f,facing);wall.transform.localScale=new Vector3(9,2.4f,1);
        car.Unstuck(center+Vector3.up*.08f,facing);car.SetAway(false);yield return new WaitForSeconds(.30f);
        car.Body.linearVelocity=body.forward*20;
        yield return new WaitForSeconds(1.1f);
        var plume=car.GetComponentInChildren<ParticleSystem>();
        Check(car.Condition<65&&(wear.State&15)>0&&wear.SmokeLevel>0&&plume&&plume.particleCount>0,
            "Physical frontal collision crushes nose and emits engine smoke at "+car.Condition.ToString("0")+"% condition");
        wall.SetActive(false);car.Unstuck(original,facing);yield return new WaitForSeconds(1.8f);
        var target=body.TransformPoint(new Vector3(0,1.05f,.45f));
        var eye=target+body.right*3.55f+body.forward*3.25f+Vector3.up*.86f;
        DriveSmoke.Capture(s.lens,eye,target,Path.Combine(folder,"Impact and smoke.jpg"));
        car.Repair();yield return null;
        DriveSmoke.Capture(s.lens,eye,target,Path.Combine(folder,"Repaired.jpg"));
        Check(wear.State==0&&wear.SmokeLevel==0&&(!plume||plume.particleCount==0),"Repair clears dents and smoke");
        car.Unstuck(center+Vector3.up*.06f,facing);wall.transform.SetPositionAndRotation(center+body.right*4+Vector3.up*1.2f,facing*Quaternion.Euler(0,90,0));
        wall.SetActive(true);yield return new WaitForSeconds(.25f);car.Body.linearVelocity=body.right*16;yield return new WaitForSeconds(.8f);
        Check(((wear.State>>12)&15)>0,"A broadside collision dents the struck side");
        wall.SetActive(false);deck.SetActive(false);car.Unstuck(original,facing);car.SetAway(true);car.Repair();
        Transform npc=null;int slot=-1;
        for(int i=0;i<s.Traffic.Count;i++){npc=s.Traffic.VehicleTransform(i);if(npc){slot=i;break;}}
        if(npc){
            var trafficWear=npc.GetComponent<VehicleWear>();var wheel=trafficWear.WheelCenter(0);
            Stand(wheel-npc.right*2.8f-Vector3.up*.24f);yield return null;
            bool popped=Shoot(trafficWear.WheelCenter(0))&&trafficWear.Flat(0);
            yield return new WaitForSeconds(.7f);
            Check(popped,"Live traffic accepts a wheel hit");
            float until=Time.time+3;
            do{
                Stand(npc.TransformPoint(new Vector3(-1.48f,0,-.18f)));
                yield return new WaitForFixedUpdate();
            }while(s.Traffic.SpeedAt(slot)>1&&Time.time<until);
            bool entered=foot.Interact();yield return new WaitForSeconds(1.45f);
            Check(entered&&foot.Mode==DriverMode.Driving&&car.Wear.Flat(0)&&s.Traffic.Parked(slot),
                "Taking a stopped traffic car carries its flat tire into the drivable car ("+foot.Mode+", slot "+slot+")");
            bool fleet=true;
            for(int id=0;id<DriveCar.Models.Length;id++){
                car.SetModel(id,false);yield return null;yield return new WaitForFixedUpdate();
                var shell=car.transform.Find("Vehicle bodywork/"+DriveCar.Models[id]);
                fleet&=car.Wear.Model==id&&shell&&shell.GetComponent<Renderer>().sharedMaterial.GetVector("_Flats").x==1;
            }
            Check(fleet,"All eight fleet models display the transferred front-left flat");
        }else Check(false,"An active traffic vehicle is available");
        Application.Quit(failed?4:0);
    }
}
