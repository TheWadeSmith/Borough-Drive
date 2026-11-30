using System;
using System.Collections;
using System.IO;
using UnityEngine;

public sealed class StreetDamageCheck:MonoBehaviour
{
    string folder;int failed;bool signalsOnly;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Launch(){
        var args=Environment.GetCommandLineArgs();int i=Array.IndexOf(args,"-streetDamageCheck");
        bool signals=i<0;
        if(signals)i=Array.IndexOf(args,"-trafficLightCheck");
        if(i<0||i+1>=args.Length)return;
        var test=new GameObject("Street damage inspection").AddComponent<StreetDamageCheck>();test.folder=args[i+1];test.signalsOnly=signals;
        Application.runInBackground=true;
    }
    void Check(bool pass,string label){
        if(!pass)failed++;
        File.AppendAllText(Path.Combine(folder,"street.txt"),(pass?"PASS ":"FAIL ")+label+Environment.NewLine);
    }
    IEnumerator CheckSignals(DistrictSession s){
        var tiles=Array.FindAll(s.Traffic.GetComponentsInChildren<FurnitureTile>(),t=>t.name=="Traffic light");
        Array.Sort(tiles,(a,b)=>(a.transform.position-s.Car.transform.position).sqrMagnitude.CompareTo((b.transform.position-s.Car.transform.position).sqrMagnitude));
        int impacts=0;
        foreach(var tile in tiles){
            var at=tile.transform.position;
            Vector3 dir=Vector3.zero;
            for(int a=0;a<8;a++){
                var f=Quaternion.Euler(0,a*45,0)*Vector3.forward;
                if(!Physics.CheckBox(at-f*3.9f+Vector3.up*.88f,new Vector3(.95f,.44f,3.45f),Quaternion.LookRotation(f),1,QueryTriggerInteraction.Ignore)){dir=f;break;}
            }
            if(dir==Vector3.zero)continue;
            int id=tile.standalone;
            s.Furniture.Crash(id,dir);
            Check(!s.Furniture.Broken(id),"A low-speed tap leaves the signal upright");
            var start=at-dir*3.75f;start.y=s.Map.ground.Height(start.x,start.z)+.19f;
            var heading=Quaternion.LookRotation(dir);
            if(impacts==0){
                s.Car.Unstuck(start,heading);s.Car.Body.linearVelocity=dir*14;
            }else{
                var npc=s.Traffic.VehicleTransform(0);
                if(!npc){Check(false,"Traffic car available");yield break;}
                s.Car.Unstuck(at-dir*13,heading);
                var body=npc.GetComponent<Rigidbody>();
                body.position=start;body.rotation=heading;
                yield return new WaitForFixedUpdate();
                s.Traffic.Contact(0,14);
                body.isKinematic=false;body.position=start;body.rotation=heading;body.linearVelocity=dir*14;
            }
            Physics.SyncTransforms();
            float end=Time.time+1.5f;
            while(!s.Furniture.Broken(id)&&Time.time<end)yield return new WaitForFixedUpdate();
            Check(s.Furniture.Broken(id)&&!tile.gameObject.activeInHierarchy,(impacts==0?"Player":"Traffic")+" car physically destroys mast and removes its standing colliders");
            var fragments=s.Furniture.GetComponentsInChildren<FurnitureFragment>();
            bool mast=false,dark=false;
            foreach(var part in fragments){
                if((part.transform.position-at).sqrMagnitude>25)continue;
                mast|=part.transform.Find("Galvanized mast")!=null;
                var lens=part.transform.Find("Signal lens");
                dark|=lens && lens.GetComponent<Renderer>().sharedMaterial.GetFloat("_Emit")==0;
            }
            Check(mast&&dark,"Mast and unlit housing fall as debris");
            if(impacts++==0)
                DriveSmoke.Capture(s.lens,at-dir*4+Vector3.up*2+Vector3.Cross(Vector3.up,dir)*3,at+Vector3.up*1.5f,Path.Combine(folder,"signal.jpg"));
            if(impacts==2)break;
        }
        Check(impacts==2,"Exercised two independent traffic signals");
    }
    IEnumerator Start(){
        Directory.CreateDirectory(folder);yield return DriveSmoke.LoadForCheck();var session=FindAnyObjectByType<DistrictSession>();
        if(signalsOnly){
            yield return CheckSignals(session);
            File.WriteAllText(Path.Combine(folder,"complete.txt"),failed.ToString());
            Application.Quit(failed==0?0:4);yield break;
        }
        for(int map=0;map<LocationCatalog.All.Count;map++){
            if(map>0){session.ChangeMap((byte)map,session.Visit+1);while(!session.Ready)yield return null;}
            var furniture=session.Furniture;
            var tiles=furniture.GetComponentsInChildren<FurnitureTile>();
            var props=Array.FindAll(tiles,t=>t.standalone>=0 && t.name!="Traffic light");
            var glazing=Array.Find(tiles,t=>t.paneStart>=0&&t.GetComponent<MeshFilter>().sharedMesh.triangles.Length>=12);
            if(glazing){
                var solid=glazing.GetComponent<MeshCollider>();var mesh=solid.sharedMesh;
                var v=mesh.vertices;var faces=mesh.triangles;
                var at=(v[faces[0]]+v[faces[1]]+v[faces[2]])/3;
                var normal=Vector3.Cross(v[faces[1]]-v[faces[0]],v[faces[2]]-v[faces[0]]).normalized;
                var ray=new Ray(at+normal*.35f,-normal);
                bool struck=solid.Raycast(ray,out var pane,.7f);
                if(struck)furniture.Shoot(solid,pane.point,ray.direction,pane.triangleIndex);
                Check(struck&&solid.sharedMesh&&solid.sharedMesh.triangles.Length==faces.Length-6&&!solid.Raycast(ray,out _,.7f),"One display pane shatters and clears its collider while adjacent panes remain");
            }
            Check(props.Length>0||session.Map.streetObjects?.Length==0,session.DistrictName+" has "+props.Length+" supplemental props and "+(session.Map.streetObjects?.Length??0)+" mapped objects");
            if(map==0){
                Check(Array.Exists(props,p=>p.name=="telephone kiosk")&&Array.Exists(props,p=>p.name=="newsstand")&&Array.Exists(props,p=>p.name=="Sidewalk litter bin"),"Phone kiosk, newsstand and supplied bin placed on Manhattan sidewalks");
                var stand=Array.Find(props,p=>p.name=="newsstand");
                if(stand){
                    var aim=stand.transform.position+Vector3.up;
                    DriveSmoke.Capture(session.lens,aim+stand.transform.forward*3.4f+stand.transform.right*1.2f+Vector3.up*.4f,aim,Path.Combine(folder,"Newsstand.jpg"));
                }
                var bin=Array.Find(props,p=>p.name=="Sidewalk litter bin");
                if(bin){
                    var direction=-bin.transform.forward;
                    var start=bin.transform.position-direction*4.4f;
                    start.y=session.Map.ground.Height(start.x,start.z)+.24f;
                    session.Car.Unstuck(start,Quaternion.LookRotation(direction));
                    session.Car.Body.linearVelocity=direction*14;Physics.SyncTransforms();
                    float until=Time.realtimeSinceStartup+1.6f;
                    while(!furniture.Broken(bin.standalone)&&Time.realtimeSinceStartup<until)yield return null;
                    Check(furniture.Broken(bin.standalone),"Moving player car physically knocks out an imported curb bin");
                }
            }
            if(props.Length>0){
                var p=props[0];var col=p.GetComponent<Collider>();int id=p.standalone;
                furniture.Crash(id,Vector3.forward*.5f);
                Check(!furniture.Broken(id),"Slow contact leaves "+p.name+" standing");
                int shots=0;while(shots++<6&&!furniture.Broken(id))furniture.Shoot(col,col.bounds.center,Vector3.forward);
                Check(furniture.Broken(id)&&!p.gameObject.activeInHierarchy,"Repeated hits clear the supplemental prop and collider");
            }
            var entries=session.Map.streetObjects??Array.Empty<StreetObject>();
            bool found=false;
            for(int id=0;id<entries.Length&&!found;id++){
                var obj=entries[id];if(obj.kind!="litter bin"&&obj.kind!="bench"&&obj.kind!="mailbox")continue;
                var top=new Vector3(obj.x,session.Map.ground.Height(obj.x,obj.z)+3,obj.z);
                foreach(var hit in Physics.RaycastAll(top,Vector3.down,3.2f,1,QueryTriggerInteraction.Ignore)){
                    var t=hit.collider.GetComponent<FurnitureTile>();if(!t||t.standalone>=0||t.Identify(hit.point,hit.triangleIndex)!=id)continue;
                    var ray=new Ray(top,Vector3.down);var mesh=hit.collider as MeshCollider;
                    for(int k=0;k<6&&!furniture.Broken(id);k++)furniture.Shoot(hit.collider,hit.point,Vector3.forward,hit.triangleIndex);
                    Check(furniture.Broken(id)&&!mesh.Raycast(ray,out _,3.2f),"Mapped "+obj.kind+" breaks out of its original mesh collider in "+session.DistrictName);
                    found=true;break;
                }
            }
            if(Array.Exists(entries,e=>e.kind=="litter bin"||e.kind=="bench"||e.kind=="mailbox"))Check(found,"Found a live mapped furniture collider in "+session.DistrictName);
        }
        File.WriteAllText(Path.Combine(folder,"complete.txt"),failed.ToString());Application.Quit(failed==0?0:4);
    }
}
