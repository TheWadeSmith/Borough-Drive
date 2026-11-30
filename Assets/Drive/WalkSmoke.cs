using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.AI;

// A single opt-in regression: real vehicle contact, road return, pavement recovery.
public class WalkSmoke : MonoBehaviour
{
    string folder;
    Transform head;
    Vector3 restHead;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Optional(){
        var a=Environment.GetCommandLineArgs();int i=Array.IndexOf(a,"-walkCheck");if(i<0||i+1>=a.Length)return;
        new GameObject("Pedestrian check").AddComponent<WalkSmoke>().folder=a[i+1];Application.runInBackground=true;
    }
    [Serializable] class Result{public bool passed,walking,blood,articulated,roadRise,returning,returned,sidewalkRise,continued,coat,coatCleared,visible=true;public int population,marks,sampledFrames;public float carLoss,returnWalk,worstFloorOverlap,worstHeadOffset;public string note,impactSound;}
    void SampleFall(CityWalker ped,Result result){
        CheckHead(result);
        var baked=new Mesh();
        var skins=ped.GetComponentsInChildren<SkinnedMeshRenderer>();
        result.visible&=ped.VisibleRig&&skins.Length>0;
        foreach(var skin in skins){
            if(!skin.name.EndsWith("lod1"))continue;
            skin.BakeMesh(baked);
            Vector3 low=new Vector3(0,1000,0);
            foreach(var v in baked.vertices){
                var p=skin.transform.TransformPoint(v);
                if(p.y<low.y)low=p;
            }
            if(Physics.Raycast(low+Vector3.up,Vector3.down,out var floor,2f,1,QueryTriggerInteraction.Ignore))
                result.worstFloorOverlap=Mathf.Max(result.worstFloorOverlap,floor.point.y-low.y);
        }
        Destroy(baked);result.sampledFrames++;
    }
    void CheckHead(Result result){
        result.worstHeadOffset=Mathf.Max(result.worstHeadOffset,Vector3.Distance(head.position,head.parent.TransformPoint(restHead)));
    }
    IEnumerator Start(){
        yield return DriveSmoke.LoadForCheck();
        Directory.CreateDirectory(folder);yield return new WaitForSeconds(.9f);
        var s=FindAnyObjectByType<DistrictSession>();var c=s.Car;var ped=s.Crowd.people[0];var agent=ped.GetComponent<NavMeshAgent>();var result=new Result();
        var heading=c.transform.forward;heading.y=0;heading.Normalize();Vector3 origin=c.transform.position;
        Vector3 crossing=default;bool found=false;
        for(float d=13;d<91;d+=.55f){
            var guess=origin+heading*d;guess.y=s.Map.ground.Height(guess.x,guess.z);
            if(!NavMesh.SamplePosition(guess,out var nav,.78f,1))continue;
            if(!Physics.Raycast(nav.position+Vector3.up,Vector3.down,out var ray,3,1,QueryTriggerInteraction.Ignore)||!ray.collider.name.StartsWith("Road bed"))continue;
            crossing=nav.position;found=true;break;
        }
        if(!found){result.note="No crossing available for check";Finish(result);yield break;}
        yield return new WaitForSeconds(.9f);result.walking=ped.GaitDistance>.22f;
        head=ped.GetComponentInChildren<Animator>().GetBoneTransform(HumanBodyBones.Head);restHead=head.localPosition;
        agent.ResetPath();agent.Warp(crossing);agent.isStopped=true;
        Vector3 start=crossing-heading*7;start.y=s.Map.ground.Height(start.x,start.z)-.094f;c.Body.position=start;c.Body.rotation=Quaternion.LookRotation(heading);
        c.transform.SetPositionAndRotation(start,c.Body.rotation);c.Body.linearVelocity=heading*10;Physics.SyncTransforms();
        float until=Time.time+1.6f,initial=c.Condition;
        while(Time.time<until&&ped.State!=CityWalker.Motion.Fallen)yield return new WaitForFixedUpdate();
        var contactSource=Array.Find(s.Crowd.GetComponentsInChildren<AudioSource>(),a=>a.name=="Pedestrian impact audio" && a.isPlaying && a.clip);
        result.impactSound=contactSource?contactSource.clip.name:null;
        result.articulated=ped.PhysicalLimbs==11;result.blood=s.Crowd.Drops.Emissions>0;result.carLoss=initial-c.Condition;
        result.population=s.Crowd.Spawned;result.coat=c.Spatter.Packed!=0;
        void PhotographCoating(string name){
            var car=c.transform;
            DriveSmoke.Capture(s.lens,car.TransformPoint(new Vector3(-1.6f,2.25f,4.2f)),
                car.TransformPoint(new Vector3(0,.76f,1.12f)),Path.Combine(folder,name+".jpg"),43);
        }
        PhotographCoating("Vehicle after contact");
        for(int i=0;i<4;i++){yield return new WaitForSeconds(.11f);yield return new WaitForEndOfFrame();SampleFall(ped,result);}
        c.Repair();result.coatCleared=c.Spatter.Packed==0;
        PhotographCoating("Vehicle after repair");
        for(int i=0;i<3;i++){yield return new WaitForSeconds(.25f);yield return new WaitForEndOfFrame();SampleFall(ped,result);}
        result.marks=s.Crowd.Drops.SurfaceMarks;
        var prev=ped.State;var stand=Vector3.zero;until=Time.time+32;
        while(Time.time<until){
            var st=ped.State;
            CheckHead(result);
            if(st!=prev){Debug.Log("Pedestrian check: "+prev+" to "+st);prev=st;}
            if(st==CityWalker.Motion.GettingUp)result.roadRise=true;
            if(st==CityWalker.Motion.Returning){if(!result.returning)stand=ped.transform.position;result.returning=true;}
            if(result.returning&&st==CityWalker.Motion.Walking){result.returned=true;result.returnWalk=Vector3.Distance(stand,ped.transform.position);break;}
            yield return null;
        }
        if(!result.returned){result.note="Road return ended in "+ped.State;Finish(result);yield break;}
        // A second contact on clear pavement should resume ordinary navigation directly.
        Vector3 safe=ped.transform.position;
        foreach(var p in s.Crowd.District.destinations){
            if(Vector3.Distance(p,ped.transform.position)>60)continue;
            if(!Physics.Raycast(p+Vector3.up,Vector3.down,out var ground,2,1,QueryTriggerInteraction.Ignore)||!ground.collider.name.StartsWith("Sidewalks"))continue;
            if(Physics.CheckCapsule(p+Vector3.up*1.5f,p+Vector3.up*1.7f,1.17f,1,QueryTriggerInteraction.Ignore))continue;
            bool wide=true;
            foreach(var v in new[]{Vector3.left,Vector3.right,Vector3.forward,Vector3.back}){
                if(!Physics.Raycast(p+v*1.1f+Vector3.up,Vector3.down,out var side,2,1,QueryTriggerInteraction.Ignore)||!side.collider.name.StartsWith("Sidewalks"))wide=false;
            }
            if(wide){safe=p;break;}
        }
        agent.ResetPath();agent.Warp(safe);ped.Impact(Vector3.zero);float distance=ped.GaitDistance;until=Time.time+14;
        while(Time.time<until){
            if(ped.State==CityWalker.Motion.GettingUp)result.sidewalkRise=true;
            if(result.sidewalkRise&&ped.State==CityWalker.Motion.Walking&&ped.GaitDistance>distance+.7f){result.continued=true;break;}
            yield return null;
        }
        result.passed=!string.IsNullOrEmpty(result.impactSound)&&result.population==PopulationScale.Target(PedestrianCrowd.ManhattanCount,s.Crowd.Density)&&result.coat&&result.coatCleared&&result.visible&&result.marks>=15&&result.worstFloorOverlap<.085f&&result.walking&&result.blood&&result.articulated&&result.carLoss<.01f&&result.roadRise&&result.returning&&result.returned&&result.returnWalk>1&&result.sidewalkRise&&result.continued;
        Finish(result);
    }
    void Finish(Result r){r.passed&=r.worstHeadOffset<.002f;File.WriteAllText(Path.Combine(folder,"walk.json"),JsonUtility.ToJson(r,true));Debug.Log("WALK CHECK "+JsonUtility.ToJson(r));Application.Quit(r.passed?0:2);}
}

