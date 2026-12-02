using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public sealed partial class DriverCareer
{
    sealed class Person { public Transform root;public WalkerRig rig;public bool seated; }
    readonly Dictionary<int,Person> passengers=new();
    readonly HashSet<int> visiblePassengers=new();
    readonly List<int> oldPeople=new();
    readonly Dictionary<int,GameObject> phones=new();
    IEnumerator RiderLine(string cue){
        float until=Time.unscaledTime+5;
        while(voice&&voice.isPlaying&&Time.unscaledTime<until)yield return null;
        if(voice&&Active)Play(cue,1);
    }
    void ReleasePeople(){
        foreach(var person in passengers.Values)if(person.root)Destroy(person.root.gameObject);passengers.Clear();
        foreach(var phone in phones.Values)if(phone)Destroy(phone);phones.Clear();
    }
    IEnumerator LeaveDisabledCar(Person person){
        var actor=person.root;var vehicle=actor.parent;
        if(!vehicle){Destroy(actor.gameObject);yield break;}
        int model=vehicle==session.Car.transform?session.Car.ModelType:session.Link.Peer?session.Link.Peer.ModelType:0;
        var spec=CityFleet.Road(model);
        Vector3 start=actor.position;
        Vector3 exit=vehicle.TransformPoint(spec.passengerEntry);
        for(int i=0;i<4;i++){
            int side=i%2==0?1:-1;
            var candidate=vehicle.TransformPoint(spec.Entry(side)+new Vector3(side*.25f,0,i<2?0:-.9f));
            if(!Physics.Raycast(candidate+Vector3.up*2,Vector3.down,out var floor,5,1,QueryTriggerInteraction.Ignore))continue;
            if(Physics.CheckCapsule(floor.point+Vector3.up*.42f,floor.point+Vector3.up*1.45f,.27f,1|(1<<11),QueryTriggerInteraction.Ignore))continue;
            exit=floor.point;break;
        }
        Vector3 away=Vector3.ProjectOnPlane(exit-vehicle.position,Vector3.up).normalized;
        if(away.sqrMagnitude<.1f)away=vehicle.right;
        var turn=Quaternion.LookRotation(away);var rotation=actor.rotation;
        actor.SetParent(vehicle.parent,true);
        for(float t=0;t<1&&actor;t+=Time.deltaTime/.70f){
            actor.SetPositionAndRotation(Vector3.Lerp(start,exit,Mathf.SmoothStep(0,1,t)),Quaternion.Slerp(rotation,turn,t));
            person.rig.Boarding(1-t,Mathf.Sin(t*Mathf.PI),model);yield return null;
        }
        if(!actor)yield break;
        actor.SetPositionAndRotation(exit,turn);float distance=6;
        if(Physics.SphereCast(exit+Vector3.up,.26f,away,out var hit,distance,1|(1<<11),QueryTriggerInteraction.Ignore))
            distance=Mathf.Max(0,hit.distance-.3f);
        for(float d=0;d<distance&&actor;d+=Time.deltaTime*3.8f){
            var step=exit+away*d;
            if(!Physics.Raycast(step+Vector3.up*1.5f,Vector3.down,out var floor,3,1,QueryTriggerInteraction.Ignore))break;
            actor.position=floor.point;person.rig.Walk(d*2*Mathf.PI/WalkerRig.Stride(3.8f),3.8f,0);yield return null;
        }
        if(actor)Destroy(actor.gameObject);
    }
    static string FareOutfitName(int job)=>job%2==0?"Arjun Nair":"Meera Shah";

    internal void FareImpact(DriveCar vehicle){
        if(!Active||!session.Ready||vehicle!=session.Car||vehicle.Away||session.Foot.Mode!=DriverMode.Driving)return;
        foreach(var account in shift.accounts)foreach(var job in account.jobs){
            if(!job.ride||!job.aboard||job.district!=session.Location.id||VehicleOwner(job,account)!=LocalKey||
                !passengers.TryGetValue(job.id,out var person)||!person.seated||!person.root||
                person.root.parent!=vehicle.transform)continue;
            session.Traffic.PlayFareImpact(vehicle.transform,vehicle.ModelType,job.id,FareOutfitName(job.id));
            return;
        }
    }

    void PresentPeople(){
        visiblePassengers.Clear();
        foreach(var a in shift.accounts)foreach(var j in a.jobs){
            if(!j.ride||j.district!=session.Location.id)continue;
            string who=VehicleOwner(j,a);bool local=who==LocalKey;
            var vehicle=local?session.Car.transform:session.Link.Peer?session.Link.Peer.transform:null;
            if(j.aboard&&!vehicle)continue;
            visiblePassengers.Add(j.id);
            if(!passengers.TryGetValue(j.id,out var p)){
                var root=new GameObject("Fare passenger").transform;
                var outfit=Resources.Load<GameObject>("Pedestrians/Residents/"+FareOutfitName(j.id));
                if(!outfit){Destroy(root.gameObject);continue;}
                p=new Person{root=root,rig=new WalkerRig(root,outfit)};passengers[j.id]=p;
            }
            if(j.aboard){
                int type=local?session.Car.ModelType:session.Link.Peer.ModelType;
                p.root.SetParent(vehicle,false);p.root.localPosition=CoupeBody.SeatAnchor(type,1);p.root.localRotation=Quaternion.identity;
                if(!p.seated)p.rig.Boarding(1,0,type);p.seated=true;
            }else{
                p.root.SetParent(transform,true);p.root.position=j.pickup.door;
                var dir=j.pickup.curb-p.root.position;dir.y=0;if(dir.sqrMagnitude>0)p.root.rotation=Quaternion.LookRotation(dir);
                p.rig.Walk(0,0,0);
            }
        }
        oldPeople.Clear();foreach(var id in passengers.Keys)if(!visiblePassengers.Contains(id))oldPeople.Add(id);
        foreach(int id in oldPeople){
            var p=passengers[id];passengers.Remove(id);
            if(p.seated&&p.root&&shift.accounts.Exists(a=>a.entries.Exists(e=>e.job==id&&e.wreckExit)))
                StartCoroutine(LeaveDisabledCar(p));
            else if(p.root)Destroy(p.root.gameObject);
        }
        foreach(var c in shift.cases){
            if(c.caller<0||c.caller>=session.Crowd.people.Length)continue;
            var walker=session.Crowd.people[c.caller];
            bool show=c.state==CareerHeat.Investigate&&c.phase<3.5f&&walker&&walker.isActiveAndEnabled;
            if(!show){if(phones.TryGetValue(c.id,out var old)){Destroy(old);phones.Remove(c.id);}continue;}
            if(!phones.ContainsKey(c.id)){
                var phone=GameObject.CreatePrimitive(PrimitiveType.Cube);Destroy(phone.GetComponent<Collider>());
                phone.name="Witness calling dispatch";phone.transform.SetParent(walker.transform,false);
                phone.transform.localScale=new Vector3(.074f,.145f,.014f);phone.transform.localPosition=new Vector3(.13f,1.55f,.06f);
                phone.GetComponent<Renderer>().material.color=new Color(.05f,.08f,.10f);phones[c.id]=phone;
            }
        }
    }
}
