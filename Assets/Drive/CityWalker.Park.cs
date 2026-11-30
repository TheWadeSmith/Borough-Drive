using UnityEngine;
using UnityEngine.AI;

public partial class CityWalker
{
    StreetObject parkGoal;
    Vector3 parkApproach;
    ParkCircuit circuit;
    int circuitIndex, circuitRemaining;
    float seatedAt, seatedUntil, nextParkVisit;
    float nextSeatLook;
    public bool ParkVisitor => parkGoal!=null && State==Motion.Walking;
    public bool SittingInPark => ParkVisitor && seatedUntil>Time.time;
    internal bool SettledOnBench => SittingInPark && Time.time-seatedAt>.7f;
    internal StreetObject IntendedSeat => ParkVisitor && parkGoal.kind=="bench"?parkGoal:null;
    public bool FollowingParkCircuit => ParkVisitor && circuit!=null;

    bool BenchTaken(StreetObject seat,bool occupiedOnly=false){
        foreach(var p in crowd.people){
            if(!p || p==this || !p.isActiveAndEnabled || !p.ParkVisitor || p.parkGoal!=seat)continue;
            var at=p.FloorPosition;
            if(p.SittingInPark || (!occupiedOnly && new Vector2(at.x-seat.x,at.z-seat.z).sqrMagnitude<36))return true;
        }
        return false;
    }

    void RestAlongPath(){
        if(Time.time<nextSeatLook || circuit!=null || seatedUntil>Time.time || crowd.Session.Link.Together)return;
        nextSeatLook=Time.time+2.8f+(Id%5)*.43f;
        if(Id%3==0)return;
        var here=transform.position;
        foreach(var seat in crowd.ParkAmenities){
            if(seat.kind!="bench")continue;
            var offset=new Vector2(here.x-seat.x,here.z-seat.z);
            if(offset.sqrMagnitude>36 || BenchTaken(seat,true))continue;
            var target=new Vector3(seat.x,crowd.Session.Map.ground.Height(seat.x,seat.z),seat.z);
            if(offset.sqrMagnitude>2.15f*2.15f){
                if(parkGoal==seat || BenchTaken(seat))continue;
                var landing=target+new Vector3(seat.nx,0,seat.nz)*.82f;
                if(!NavMesh.SamplePosition(landing,out var hit,1.45f,PedestrianCrowd.WalkOnly) ||
                    Vector2.Distance(new Vector2(seat.x,seat.z),new Vector2(hit.position.x,hit.position.z))>1.85f ||
                    !agent.CalculatePath(hit.position,path) || path.status!=NavMeshPathStatus.PathComplete)continue;
                agent.SetPath(path);parkGoal=seat;parkApproach=hit.position;bypassLeg=0;
                return;
            }
            if(Mathf.Abs(here.y-target.y)>.5f || Physics.Linecast(here+Vector3.up*1.18f,target+Vector3.up*1.18f,WalkingSolids,QueryTriggerInteraction.Ignore))continue;
            parkGoal=seat;parkApproach=here;bypassLeg=0;
            if(ArriveAtPark())return;
        }
    }

    bool StartCircuit(){
        var routes=crowd.Session.Map.parkCircuits;
        if(routes==null || routes.Length==0)return false;
        var position=transform.position;
        float best=float.NegativeInfinity;
        foreach(var route in routes){
            if(route?.stops==null || route.stops.Length<4 || (route.quiet && Id%3!=0))continue;
            for(int i=0;i<route.stops.Length;i++){
                var stop=route.stops[i];
                float dx=stop.x-position.x,dz=stop.z-position.z;
                float distance=Mathf.Sqrt(dx*dx+dz*dz);
                if(distance>55)continue;
                float score=Mathf.Min(route.metres,450)*.04f-distance;
                if(score<=best)continue;
                best=score;circuit=route;circuitIndex=i;
            }
        }
        if(circuit==null)return false;
        circuitRemaining=circuit.stops.Length+1;
        return RouteCircuitLeg();
    }

    bool RouteCircuitLeg(){
        var goal=circuit.stops[circuitIndex];
        var target=new Vector3(goal.x,crowd.Session.Map.ground.Height(goal.x,goal.z),goal.z);
        if(NavMesh.SamplePosition(target,out var hit,1.5f,PedestrianCrowd.WalkOnly) &&
           agent.CalculatePath(hit.position,path) && path.status==NavMeshPathStatus.PathComplete){
            agent.SetPath(path);parkGoal=goal;parkApproach=hit.position;agent.speed=2.65f;return true;
        }
        circuit=null;parkGoal=null;agent.speed=walkSpeed;
        return false;
    }

    bool TryParkVisit(){
        if(crowd.Session.Link.Together){circuit=null;return false;}
        if(circuit!=null){
            if(parkGoal==null)return RouteCircuitLeg();
            // The previous leg was interrupted before arrival.
            circuit=null;parkGoal=null;agent.speed=walkSpeed;
        }
        if(Time.time<nextParkVisit)return false;
        nextParkVisit=Time.time+18+random.Next(32);
        parkGoal=null;
        if(Id%7==0 && StartCircuit())return true;
        var amenities=crowd.ParkAmenities;
        if(amenities.Length==0)return false;
        var local=System.DateTime.Now;
        var career=crowd.Session.GetComponent<DriverCareer>();float hour=career&&career.Active?career.Hour:local.Hour;
        bool busy=!crowd.Session.Extras.Night && hour>=9 && hour<19;
        int draws=busy && (local.DayOfWeek==System.DayOfWeek.Saturday || local.DayOfWeek==System.DayOfWeek.Sunday)?18:busy?12:5;
        var position=transform.position;
        // A nearby companion can use the same public destination while avoiding the leader's seat.
        CityWalker partner=null;
        if(Id%4==1 && Id>0 && Id<crowd.people.Length){
            var leader=crowd.people[Id-1];
            if(leader && leader.ParkVisitor && leader.circuit==null && !leader.SittingInPark && leader.parkGoal.kind!="bench" &&
                Vector3.Distance(leader.FloorPosition,position)<9)partner=leader;
        }
        for(int i=0;i<=draws;i++){
            StreetObject goal;
            if(i==draws){
                // Large parks can have dozens of amenities spread over several blocks.
                // Give a walker one local destination when the sampled goals were unreachable.
                goal=null;
                float closest=72*72;
                foreach(var candidate in amenities){
                    if(candidate.kind=="bench")continue;
                    float dx=candidate.x-position.x,dz=candidate.z-position.z;
                    float squared=dx*dx+dz*dz;
                    if(squared<25 || squared>=closest)continue;
                    closest=squared;goal=candidate;
                }
                if(goal==null)break;
            }else goal=i==0 && partner?partner.parkGoal:amenities[random.Next(amenities.Length)];
            var facing=new Vector3(goal.nx,0,goal.nz).normalized;
            var target=new Vector3(goal.x,0,goal.z)+facing*(goal.kind=="bench"?.76f:1.7f);
            float distance=Vector2.Distance(new Vector2(target.x,target.z),new Vector2(position.x,position.z));
            if(distance<5 || distance>(Id%7==0?125:72))continue;
            if(i==0 && partner)target+=Vector3.Cross(Vector3.up,partner.transform.forward)*.9f;
            target.y=crowd.Session.Map.ground.Height(target.x,target.z);
            if(goal.kind=="bench" && (distance>18 || BenchTaken(goal)))continue;
            if(!NavMesh.SamplePosition(target,out var hit,2.1f,PedestrianCrowd.WalkOnly) || !agent.CalculatePath(hit.position,path) || path.status!=NavMeshPathStatus.PathComplete)continue;
            if(goal.kind=="bench" && (new Vector2(hit.position.x-goal.x,hit.position.z-goal.z)).sqrMagnitude>1.85f*1.85f)continue;
            agent.SetPath(path);parkGoal=goal;parkApproach=hit.position;
            agent.speed=Id%7==0 && goal.kind!="bench"?2.65f:walkSpeed;
            return true;
        }
        return false;
    }

    bool ArriveAtPark(){
        if(parkGoal==null || Response!=Reaction.None || State!=Motion.Walking)return false;
        var center=new Vector3(parkGoal.x,transform.position.y,parkGoal.z);
        if(Vector3.Distance(center,transform.position)>3.6f){circuit=null;parkGoal=null;agent.speed=walkSpeed;return false;}
        agent.ResetPath();agent.speed=walkSpeed;
        if(circuit!=null){
            parkGoal=null;
            if(--circuitRemaining>0){
                circuitIndex=(circuitIndex+1)%circuit.stops.Length;
                nextDecision=Time.time;
            }else{circuit=null;nextParkVisit=Time.time+75;nextDecision=Time.time+2;}
            return true;
        }
        nextDecision=Time.time+4+random.Next(13);nextParkVisit=nextDecision+20;
        // The validated navigation point sits beside the bench. The bench itself
        // was removed from the walking mesh as a solid obstacle.
        if(parkGoal.kind=="bench" && !BenchTaken(parkGoal,true) && Vector3.Distance(parkApproach,transform.position)<.85f &&
            Vector3.Distance(center,transform.position)<2.15f){
            var face=new Vector3(parkGoal.nx,0,parkGoal.nz).normalized;
            if(face.sqrMagnitude>.5f)transform.rotation=Quaternion.LookRotation(face);
            seatedAt=Time.time;seatedUntil=nextDecision;nextSeatLook=nextDecision+65;
        }else parkGoal=null;
        return true;
    }
}
