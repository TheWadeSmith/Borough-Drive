using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

// Read-only view of road traffic for the traffic-flow measurements below.
public sealed partial class StreetTraffic
{
    internal struct CheckView {
        public bool active,parked,kinematic,responding,detour;
        public int route,stopControl;public string blocker;
        public float distance,speed,target,halfLength,stopGap;
        public Vector3 position,lane,forward,velocity;
    }
    internal int CheckRouteCount=>routes.Length;
    internal TrafficCircuit CheckRoute(int i)=>routes[i];
    internal bool CheckDark(int i)=>signals.Dark(i);
    internal CheckView CheckCar(int i){
        var v=new CheckView{stopControl=-1,stopGap=float.PositiveInfinity};
        if(i<0||i>=Count||cars[i]==null)return v;
        var c=cars[i];v.active=c.body.gameObject.activeSelf;if(!v.active)return v;
        v.parked=c.parked.valid;v.kinematic=c.body.isKinematic;v.responding=c.responding;
        v.detour=c.bypassSide!=0||c.yieldUntil>Time.time||c.rejoining||Time.time<c.panicUntil;
        v.route=c.route;v.distance=c.distance;v.speed=c.speed;v.target=c.target;v.halfLength=c.hull.size.z*.5f;
        v.position=c.body.position;v.forward=c.body.rotation*Vector3.forward;
        v.velocity=c.body.isKinematic?v.forward*c.speed:c.body.linearVelocity;
        if(v.parked)return v;
        v.lane=Position(c,0);v.blocker=c.blocker?c.blocker.name+" (layer "+c.blocker.gameObject.layer+")":null;
        if(c.blocker){
            // Where the forward sweep meets the blocker, measured from the lane centre line ahead.
            var half=c.hull.size*.5f;var nose=c.body.position+c.body.rotation*(c.hull.center+Vector3.forward*(half.z-.25f));
            int n=Physics.BoxCastNonAlloc(nose,new Vector3(half.x+.08f,half.y*.72f,.18f),v.forward,hits,c.body.rotation,25,Physics.AllLayers,QueryTriggerInteraction.Collide);
            for(int h=0;h<n;h++){
                if(hits[h].collider!=c.blocker)continue;
                var p=new Vector2(hits[h].point.x,hits[h].point.z);float gap=float.MaxValue;var a=routes[c.route].At(c.distance);
                for(float d=1.5f;d<=40;d+=1.5f){var b=routes[c.route].At(c.distance+d);var ab=b-a;float t=ab.sqrMagnitude<1e-6f?0:Mathf.Clamp01(Vector2.Dot(p-a,ab)/ab.sqrMagnitude);gap=Mathf.Min(gap,(a+ab*t-p).magnitude);a=b;}
                v.blocker+=$" {gap:0.00} m from the lane centre, {hits[h].distance:0.0} m ahead";break;
            }
        }
        foreach(var stop in routes[c.route].stops){
            float d=Mathf.Repeat(stop.at-c.distance,routes[c.route].Length);
            if(d<v.stopGap){v.stopGap=d;v.stopControl=stop.control;}
        }
        return v;
    }
}

// Traffic-flow measurements: turns, junction boxes, jams and respawns, stop lines against crosswalks.
public sealed partial class CareerPlayCheck
{
    sealed class Junction {public Vector2 node;public readonly List<int> controls=new();public readonly List<(Vector2 a,Vector2 b,float half)> legs=new();}
    sealed class Corner {public float start,end,angle;}
    sealed class Track {
        public bool active,boxed;public int route=-1,corner=-1;public bool cornerFailed,cornerDynamic;
        public float stopped,stuck,reverse,cornerStuck;public bool reversed;public Vector3 last;public string blocker,why;
    }
    static Vector2 Flat(Vector3 p)=>new(p.x,p.z);
    static Vector2 Heading(float yaw)=>new(Mathf.Sin(yaw*Mathf.Deg2Rad),Mathf.Cos(yaw*Mathf.Deg2Rad));
    static float SegmentDistance(Vector2 p,Vector2 a,Vector2 b){var d=b-a;float t=d.sqrMagnitude<1e-6f?0:Mathf.Clamp01(Vector2.Dot(p-a,d)/d.sqrMagnitude);return (a+d*t-p).magnitude;}
    // Junction nodes come from the baked control data (3.7 m past each control), independent of runtime line placement.
    RoadControl[] BakedControls()=>JsonUtility.FromJson<CircuitSet>(s.Location.Load<TextAsset>("TrafficRoutes").text).controls??Array.Empty<RoadControl>();
    List<Junction> Junctions(RoadControl[] baked){
        var list=new List<Junction>();
        for(int i=0;i<baked.Length;i++){
            var node=new Vector2(baked[i].x,baked[i].z)+Heading(baked[i].yaw)*3.7f;
            var j=list.Find(x=>(x.node-node).sqrMagnitude<36);
            if(j==null){j=new Junction{node=node};list.Add(j);}
            j.controls.Add(i);
        }
        foreach(var j in list)foreach(var road in s.Map.roads){
            if(road.points==null)continue;float half=road.widthMetres>0?road.widthMetres*.5f:5;
            for(int k=1;k<road.points.Length;k++)
                if(SegmentDistance(j.node,road.points[k-1],road.points[k])<3)j.legs.Add((road.points[k-1],road.points[k],half));
        }
        return list;
    }
    static bool InBox(Junction j,Vector2 nose,Vector2 heading){
        if((nose-j.node).sqrMagnitude>30*30)return false;
        foreach(var leg in j.legs){
            var axis=(leg.b-leg.a).normalized;if(Mathf.Abs(Vector2.Dot(axis,heading))>.82f)continue;
            if(SegmentDistance(nose,leg.a-axis*3,leg.b+axis*3)<leg.half-.25f)return true;
        }
        return false;
    }
    static List<Corner> Corners(TrafficCircuit route){
        var list=new List<Corner>();int n=route.points.Length;if(n<12)return list;
        Vector2 Dir(int a,int b)=>route.points[((b%n)+n)%n]-route.points[((a%n)+n)%n];
        var sharp=new bool[n];
        for(int i=0;i<n;i++)sharp[i]=Mathf.Abs(Vector2.SignedAngle(Dir(i-3,i),Dir(i,i+3)))>25;
        int first=0;while(first<n&&sharp[first])first++;if(first==n)return list;
        for(int k=1;k<=n;k++){
            int i=(first+k)%n;if(!sharp[i]||sharp[(i-1+n)%n])continue;
            int j=i;while(sharp[(j+1)%n])j++;
            float angle=Vector2.SignedAngle(Dir(i-5,i-1),Dir(j+1,j+5));
            if(Mathf.Abs(angle)>=50)list.Add(new Corner{start=i*route.step-3,end=j*route.step+3,angle=angle});
        }
        return list;
    }
    static bool Within(float d,float start,float end,float length){float span=end-start;return Mathf.Repeat(d-start,length)<=span;}
    int ApproachAspect(Junction j,Vector2 heading,RoadControl[] baked){
        int result=-1;
        foreach(int i in j.controls){
            if(Vector2.Dot(Heading(baked[i].yaw),heading)<.7f)continue;
            if(baked[i].kind!=0||s.Traffic.CheckDark(i))return 3;
            result=TrafficSignals.Aspect(baked[i],s.Traffic.Clock);
        }
        return result;
    }
    // An off-road spot 14-24 m from the node that keeps nearby traffic physically simulated around the player car.
    bool Viewpoint(Junction j,out Vector3 at,out Quaternion q){
        at=default;q=Quaternion.identity;var half=new Vector3(1.05f,.7f,2.45f);
        for(int r=12;r<=30;r+=3)for(int k=0;k<16;k++){
            var p=j.node+Heading(k*22.5f+11)*r;bool road=false;
            foreach(var line in s.Map.roads){
                if(line.points==null)continue;float clear=(line.widthMetres>0?line.widthMetres*.5f:5)+1.8f;
                for(int i=1;i<line.points.Length&&!road;i++)road=SegmentDistance(p,line.points[i-1],line.points[i])<clear;
                if(road)break;
            }
            if(road)continue;
            float y=s.Map.ground.Height(p.x,p.y);
            if(!Physics.Raycast(new Vector3(p.x,y+30,p.y),Vector3.down,out var hit,40,1,QueryTriggerInteraction.Ignore)||Mathf.Abs(hit.point.y-y)>.7f||hit.normal.y<.9f)continue;
            var look=j.node-p;q=Quaternion.LookRotation(new Vector3(look.x,0,look.y));
            at=hit.point+Vector3.up*.25f;
            if(Physics.CheckBox(at+Vector3.up*.8f,half,q,Physics.AllLayers,QueryTriggerInteraction.Ignore))continue;
            return true;
        }
        return false;
    }
    IEnumerator TrafficScenario(){
        c.SetMissionMode(false);yield return Wait(.5f);
        if(scenario=="traffic-soak")yield return TrafficSoak();
        else if(scenario=="traffic-lines")yield return StopLineSurvey();
        else if(scenario=="traffic-recovery")yield return RecoveryTrials();
        else End(false,"unknown traffic scenario "+scenario);
    }
    // Off-road spots beside the busiest signalled junctions, so nearby traffic is physically simulated.
    List<(Junction j,Vector3 at,Quaternion q)> Viewpoints(RoadControl[] baked,List<Junction> junctions,int wanted,out int signalledCount){
        var signalled=junctions.FindAll(j=>j.controls.Exists(i=>baked[i].kind==0));signalledCount=signalled.Count;
        var load=new Dictionary<Junction,int>();
        foreach(var j in signalled){int n=0;for(int r=0;r<s.Traffic.CheckRouteCount;r++)foreach(var stop in s.Traffic.CheckRoute(r).stops)if(j.controls.Contains(stop.control))n++;load[j]=n;}
        signalled.Sort((a,b)=>load[b]!=load[a]?load[b].CompareTo(load[a]):a.node.x.CompareTo(b.node.x));
        var views=new List<(Junction j,Vector3 at,Quaternion q)>();
        foreach(var j in signalled){
            if(views.Count>=wanted)break;
            if(Viewpoint(j,out var at,out var q))views.Add((j,at,q));
        }
        return views;
    }
    IEnumerator TrafficSoak(){
        float seconds=float.TryParse(DriverCareer.Arg("-trafficSeconds"),out float t)?t:360;
        int density=int.TryParse(DriverCareer.Arg("-trafficDensity"),out int d)?d:4;
        var baked=BakedControls();var junctions=Junctions(baked);
        var views=Viewpoints(baked,junctions,8,out int signalledCount);
        var corners=new List<Corner>[s.Traffic.CheckRouteCount];int cornerTotal=0;
        for(int r=0;r<corners.Length;r++){corners[r]=Corners(s.Traffic.CheckRoute(r));cornerTotal+=corners[r].Count;}
        s.Traffic.SetDensity(density,false);
        Note($"SOAK {s.DistrictName} · {seconds:0} s · density {density} (target {s.Traffic.Target}) · routes {corners.Length} · turns {cornerTotal} · junctions {junctions.Count} ({signalledCount} signalled) · viewpoints {views.Count}");
        var recoveries=typeof(StreetTraffic).GetProperty("Recoveries");
        int recoveredAtStart=recoveries!=null?(int)recoveries.GetValue(s.Traffic):0;
        var tracks=new Track[StreetTraffic.Capacity];for(int i=0;i<tracks.Length;i++)tracks[i]=new Track();
        int attempts=0,dynamicAttempts=0,failures=0,dynamicFailures=0,completions=0,stuckEpisodes=0,boxStops=0,boxAtRed=0,boxAtAmber=0;
        int jams=0,deadlocks=0,stuckRespawns=0,otherRespawns=0,reversals=0,samples=0;long activeSum=0;int activeMin=int.MaxValue,activeMax=0;
        float frameSum=0;int frames=0;float began=Time.time;int view=-1,dynamicPeak=0;
        var failedAt=new List<string>();
        var longStops=new List<string>();var respawnLog=new List<string>();var recoveryLog=new List<string>();int lastRecoveries=recoveredAtStart;
        void EndStop(Track tr){if(tr.stopped>=40&&longStops.Count<30)longStops.Add($"{tr.stopped:0} s @{tr.last.x:0},{tr.last.z:0} {tr.why}");if(tr.stopped>=40)jams++;if(tr.stopped>=90)deadlocks++;tr.stopped=0;tr.boxed=false;}
        while(Time.time-began<seconds){
            int wanted=views.Count==0?-1:Mathf.Min(views.Count-1,(int)((Time.time-began)/seconds*views.Count));
            if(wanted!=view){
                if(view>=0)Note($"  view {view}: physically simulated cars up to {dynamicPeak}");
                view=wanted;dynamicPeak=0;yield return Place(views[view].at,views[view].q);
                Note($"  view {view}: player at {s.Car.Body.position.x:0},{s.Car.Body.position.z:0}, {Vector2.Distance(Flat(s.Car.Body.position),views[view].j.node):0} m from junction {views[view].j.node.x:0},{views[view].j.node.y:0}");
            }
            float dt=Time.deltaTime;frameSum+=Time.unscaledDeltaTime;frames++;
            int active=0,dynamic=0;
            for(int i=0;i<s.Traffic.Count&&i<tracks.Length;i++){
                var v=s.Traffic.CheckCar(i);var tr=tracks[i];
                if(!v.active||v.parked||v.responding){
                    if(tr.active&&!v.active){
                        bool stuck=tr.stopped>20||tr.stuck>10;
                        if(stuck){stuckRespawns++;if(respawnLog.Count<20)respawnLog.Add($"r{tr.route} @{tr.last.x:0},{tr.last.z:0} after {tr.stopped:0} s stopped, blocked by {tr.blocker??"nothing"}");}else if(i<s.Traffic.Target)otherRespawns++;
                        if(tr.corner>=0&&!tr.cornerFailed){failures++;if(tr.cornerDynamic)dynamicFailures++;failedAt.Add($"respawn r{tr.route} @{tr.last.x:0},{tr.last.z:0} blocked by {tr.blocker??"nothing"}");}
                    }
                    if(tr.active)EndStop(tr);
                    tracks[i]=new Track();continue;
                }
                active++;if(!v.kinematic)dynamic++;
                if(!tr.active){tr.active=true;tr.route=v.route;tr.last=v.position;continue;}
                if(v.route!=tr.route||(v.position-tr.last).sqrMagnitude>15*15){tracks[i]=new Track{active=true,route=v.route,last=v.position};continue;}
                tr.last=v.position;if(v.blocker!=null)tr.blocker=v.blocker;
                float speed=new Vector2(v.velocity.x,v.velocity.z).magnitude;
                float deviation=(Flat(v.lane)-Flat(v.position)).magnitude;
                bool stuckNow=!v.kinematic&&v.target>1&&speed<.3f;
                if(stuckNow){tr.stuck+=dt;if(tr.stuck>=3&&tr.stuck-dt<3)stuckEpisodes++;}else tr.stuck=0;
                // Turns: an attempt starts when the car enters a corner of its circuit.
                var route=s.Traffic.CheckRoute(v.route);int inCorner=-1;
                for(int k=0;k<corners[v.route].Count;k++)if(Within(v.distance,corners[v.route][k].start,corners[v.route][k].end,route.Length)){inCorner=k;break;}
                if(inCorner!=tr.corner){
                    if(tr.corner>=0&&!tr.cornerFailed)completions++;
                    tr.corner=inCorner;tr.cornerFailed=false;tr.cornerStuck=0;tr.cornerDynamic=!v.kinematic;
                    if(inCorner>=0){attempts++;if(!v.kinematic)dynamicAttempts++;}
                }else if(inCorner>=0){
                    tr.cornerDynamic|=!v.kinematic;
                    tr.cornerStuck=stuckNow?tr.cornerStuck+dt:0;
                    bool lost=deviation>2.5f&&!v.detour&&!v.kinematic;
                    if(!tr.cornerFailed&&(tr.cornerStuck>3||lost)){
                        tr.cornerFailed=true;failures++;if(tr.cornerDynamic)dynamicFailures++;
                        if(failedAt.Count<40)failedAt.Add($"{(lost?"off lane "+deviation.ToString("0.0")+" m":"stalled")} r{v.route} d{v.distance:0} @{v.position.x:0},{v.position.z:0} turn {corners[v.route][inCorner].angle:0}");
                    }
                }
                // Reversing while physically simulated is a visible recovery.
                if(!v.kinematic&&Vector3.Dot(v.velocity,v.forward)<-.4f){tr.reverse+=dt;if(tr.reverse>.4f&&!tr.reversed){tr.reversed=true;reversals++;}}else{tr.reverse=0;tr.reversed=false;}
                if(speed<.3f){
                    tr.stopped+=dt;
                    if(tr.stopped>=30&&tr.stopped-dt<30)tr.why=$"r{v.route} target {v.target:0.0} stop gap {v.stopGap:0.0} (control {v.stopControl}) blocked by {v.blocker??"nothing"}";
                    if(tr.stopped>=1&&!tr.boxed){
                        tr.boxed=true;var nose=Flat(v.position+v.forward*(v.halfLength-.3f));var h=Flat(v.forward).normalized;
                        foreach(var j in junctions){
                            if(!InBox(j,nose,h))continue;
                            boxStops++;int aspect=ApproachAspect(j,h,baked);if(aspect==0)boxAtRed++;else if(aspect==1)boxAtAmber++;
                            break;
                        }
                    }
                }else if(tr.stopped>0)EndStop(tr);
            }
            if(recoveries!=null){
                int now=(int)recoveries.GetValue(s.Traffic);
                if(now>lastRecoveries&&recoveryLog.Count<25){
                    var carsField=typeof(StreetTraffic).GetField("cars",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
                    var list=(Array)carsField.GetValue(s.Traffic);
                    for(int i=0;i<s.Traffic.Count;i++){
                        var o=list.GetValue(i);if(o==null)continue;var kind=o.GetType();
                        float until=(float)kind.GetField("reverseUntil").GetValue(o);if(until<Time.time+1.2f)continue;
                        var v=s.Traffic.CheckCar(i);
                        recoveryLog.Add($"slot {i} @{v.position.x:0},{v.position.z:0} target {v.target:0.0} speed {v.speed:0.0} body {v.velocity.magnitude:0.0} off lane {(Flat(v.lane)-Flat(v.position)).magnitude:0.0} attempts {kind.GetField("attempts").GetValue(o)} rejoining {kind.GetField("rejoining").GetValue(o)} blocked by {v.blocker??"nothing"}");
                    }
                }
                lastRecoveries=now;
            }
            dynamicPeak=Mathf.Max(dynamicPeak,dynamic);samples++;activeSum+=active;activeMin=Mathf.Min(activeMin,active);activeMax=Mathf.Max(activeMax,active);
            yield return null;
        }
        foreach(var tr in tracks)if(tr.active)EndStop(tr);
        int recovered=recoveries!=null?(int)recoveries.GetValue(s.Traffic)-recoveredAtStart:-1;
        Note($"turns: attempts {attempts} (physically simulated {dynamicAttempts}) · completed {completions} · failed or stalled {failures} (physically simulated {dynamicFailures}) · rate {(attempts>0?1000f*failures/attempts:0):0.0} per 1000");
        Note($"junction boxes: stops inside a box {boxStops} · with own signal red {boxAtRed} · amber {boxAtAmber}");
        Note($"flow: stuck episodes (wants to move, body stopped >=3 s) {stuckEpisodes} · stopped >=40 s {jams} · >=90 s {deadlocks} · reversing recoveries seen {reversals} · recoveries counted {recovered} · stuck respawns {stuckRespawns} · other removals {otherRespawns}");
        Note($"road traffic: target {s.Traffic.Target} · active mean {(samples>0?(float)activeSum/samples:0):0.0} min {activeMin} max {activeMax} · mean frame {(frames>0?1000*frameSum/frames:0):0.0} ms");
        foreach(var f in failedAt)Note("  failure "+f);
        foreach(var f in longStops)Note("  long stop "+f);
        foreach(var f in recoveryLog)Note("  recovery "+f);
        foreach(var f in respawnLog)Note("  stuck respawn "+f);
        End(true,"traffic soak measured");
    }
    // A low block (0.18-0.33 m) the forward sensor cannot see is dropped in front of a physically
    // simulated car. The car should stall against it, back up, and drive on once it is removed.
    IEnumerator RecoveryTrials(){
        var baked=BakedControls();var views=Viewpoints(baked,Junctions(baked),6,out _);
        s.Traffic.SetDensity(4,false);
        var recoveries=typeof(StreetTraffic).GetProperty("Recoveries");var respawns=typeof(StreetTraffic).GetProperty("Respawns");
        int Count(System.Reflection.PropertyInfo p)=>p!=null?(int)p.GetValue(s.Traffic):-1;
        int trials=0,valid=0,recovered=0,resumed=0,lost=0;
        foreach(var view in views){
            if(trials>=8)break;
            yield return Place(view.at,view.q);yield return Wait(4);
            for(int attempt=0;attempt<2&&trials<8;attempt++){
                int slot=-1;float best=float.MaxValue;
                for(int i=0;i<s.Traffic.Count;i++){
                    var v=s.Traffic.CheckCar(i);
                    if(!v.active||v.parked||v.responding||v.detour||v.kinematic||v.velocity.magnitude<2.5f||v.stopGap<22)continue;
                    bool clear=true;
                    for(int j=0;j<s.Traffic.Count&&clear;j++){
                        var o=s.Traffic.CheckCar(j);if(j==i||!o.active)continue;var rel=o.position-v.position;float ahead=Vector3.Dot(rel,v.forward);
                        clear=!(ahead>0&&ahead<18&&Vector3.Cross(v.forward,rel).magnitude<2.5f);
                    }
                    if(!clear)continue;
                    float d=(v.position-s.Car.Body.position).sqrMagnitude;if(d<best){best=d;slot=i;}
                }
                if(slot<0){yield return Wait(3);continue;}
                trials++;var car=s.Traffic.CheckCar(slot);var route=s.Traffic.CheckRoute(car.route);
                var spot=route.At(car.distance+car.halfLength+6);var along=route.At(car.distance+car.halfLength+7)-spot;
                var block=new GameObject("QA low curb");block.transform.SetPositionAndRotation(new Vector3(spot.x,s.Map.ground.Height(spot.x,spot.y)+.255f,spot.y),Quaternion.LookRotation(new Vector3(along.x,0,along.y)));
                block.AddComponent<BoxCollider>().size=new Vector3(3.4f,.15f,.5f);Physics.SyncTransforms();
                int r0=Count(recoveries),s0=Count(respawns);float began=Time.time,stalled=-1,backed=-1;var startAt=car.position;
                while(Time.time-began<25){
                    var v=s.Traffic.CheckCar(slot);if(!v.active||v.route!=car.route)break;
                    float speed=new Vector2(v.velocity.x,v.velocity.z).magnitude;
                    if(stalled<0&&speed<.3f&&v.target>1)stalled=Time.time-began;
                    if(stalled>=0&&backed<0&&Vector3.Dot(v.velocity,v.forward)<-.4f)backed=Time.time-began;
                    if(backed>=0&&Time.time-began>backed+2.5f)break;
                    yield return null;
                }
                Destroy(block);var after=s.Traffic.CheckCar(slot);float from=after.distance,moved=0;float clearAt=Time.time;
                while(Time.time-clearAt<25){
                    var v=s.Traffic.CheckCar(slot);if(!v.active||v.route!=car.route)break;
                    moved=Mathf.Repeat(v.distance-from,route.Length);if(moved>20&&moved<route.Length-50)break;
                    yield return null;
                }
                var end=s.Traffic.CheckCar(slot);bool gone=!end.active||end.route!=car.route;
                bool ok=backed>=0;bool drove=!gone&&moved>20&&moved<route.Length-50;
                if(stalled>=0){valid++;if(ok)recovered++;if(drove)resumed++;if(gone)lost++;}
                Note($"recovery {trials}: slot {slot} at {startAt.x:0},{startAt.z:0} · stalled at {(stalled<0?"never":stalled.ToString("0.0")+" s")} · backed up at {(backed<0?"never":backed.ToString("0.0")+" s")} · recoveries {Count(recoveries)-r0} · respawns {Count(respawns)-s0} · after removal drove {moved:0} m in {Time.time-clearAt:0.0} s{(gone?" · respawned":"")}");
                yield return Wait(1);
            }
        }
        Note($"RECOVERY SUMMARY trials {trials} · stalled against the block {valid} · of those backed up and retried {recovered} · drove on {resumed} · respawned {lost}");
        End(valid>=3&&recovered==valid&&resumed==valid,"stuck cars back up and drive on");
    }
    // Stop lines and NPC stopping points against the crosswalk on each approach.
    IEnumerator StopLineSurvey(){
        s.Traffic.SetDensity(0,false);yield return Wait(1);
        var baked=BakedControls();var bars=new List<Transform>();
        foreach(Transform child in s.Traffic.transform)if(child.name=="Stop line")bars.Add(child);
        int bar=0,withCrossing=0,behind=0,on=0,past=0,npcBehind=0,npcOn=0,npcPast=0,npcStops=0,npcSide=0;
        var setbacks=new List<float>();var overlaps=new List<string>();var captures=new List<(int control,float at,int route)>();
        for(int i=0;i<baked.Length;i++){
            if(baked[i].kind==2)continue;
            if(bar>=bars.Count){End(false,"stop line count");yield break;}
            var line=bars[bar++];var v=Heading(baked[i].yaw);var origin=new Vector2(baked[i].x,baked[i].z);
            float along=Vector2.Dot(Flat(line.position)-origin,v);
            float band=float.NegativeInfinity;
            foreach(var x in s.Map.curbCrossings??Array.Empty<CrossingApproaches.Crossing>()){
                var across=new Vector2(x.dx,x.dz).normalized;if(Mathf.Abs(Vector2.Dot(across,v))>.5f)continue;
                var rel=new Vector2(x.x,x.z)-origin;float at=Vector2.Dot(rel,v),side=Mathf.Abs(rel.x*v.y-rel.y*v.x);
                if(side<4.5f&&at>-16&&at<3.7f&&at>band)band=at;
            }
            if(float.IsNegativeInfinity(band))continue;
            withCrossing++;float up=band-1.57f,down=band+1.57f;
            if(along+.145f<=up){behind++;setbacks.Add(up-(along+.145f));}else if(along-.145f>=down)past++;else on++;
            for(int r=0;r<s.Traffic.CheckRouteCount;r++){
                var route=s.Traffic.CheckRoute(r);
                foreach(var stop in route.stops){
                    if(stop.control!=i)continue;
                    // Lanes that turn onto the approach after the line wait on their own street.
                    var lane=(route.At(stop.at-2.3f)-route.At(stop.at-6.3f)).normalized;
                    if(Vector2.Dot(lane,v)<.77f){npcSide++;continue;}
                    npcStops++;
                    float nose=Vector2.Dot(route.At(stop.at-2.3f+2.25f)-origin,v);
                    if(nose<=up)npcBehind++;else if(nose-4.5f>=down)npcPast++;else{npcOn++;if(overlaps.Count<12)overlaps.Add($"control {i} route {r}: nose {nose-up:0.00} m past the crosswalk edge, line {up-(along+.145f):0.00} m before it");}
                    if(baked[i].kind==0&&captures.Count<3&&!captures.Exists(cp=>cp.control==i))captures.Add((i,stop.at,r));
                }
            }
        }
        setbacks.Sort();
        Note($"LINES {s.DistrictName} · controls {baked.Length} · bars {bars.Count} · approaches with a crosswalk {withCrossing}: line behind crosswalk {behind} · on it {on} · past it {past} · setback median {(setbacks.Count>0?setbacks[setbacks.Count/2]:-1):0.00} m min {(setbacks.Count>0?setbacks[0]:-1):0.00} max {(setbacks.Count>0?setbacks[setbacks.Count-1]:-1):0.00}");
        Note($"NPC stopping points on those approaches {npcStops}: nose behind crosswalk {npcBehind} · on it {npcOn} · past it {npcPast} · lanes turning in after the line {npcSide}");
        foreach(var o in overlaps)Note("  NPC overlap "+o);
        int shot=0;
        foreach(var cp in captures){
            // The eye of a driver stopped with the nose at the line: 1.6 m behind the nose, 1.2 m up.
            var route=s.Traffic.CheckRoute(cp.route);float at=cp.at-2.3f+.65f;
            var flat=route.At(at);var ahead=(route.At(at+3)-route.At(at-1)).normalized;
            var eye=new Vector3(flat.x,s.Map.ground.Height(flat.x,flat.y)+1.2f,flat.y);
            DriveSmoke.Capture(s.lens,eye,eye+new Vector3(ahead.x,0,ahead.y)*10-Vector3.up*1.6f,Path.Combine(dir,role+"-driver-seat-"+(++shot)+".jpg"),50);
            Note($"capture {shot}: control {cp.control} at {flat.x:0.0},{flat.y:0.0}");
            yield return null;
        }
        // A line can stay past a crosswalk well outside the junction (mid-block); none may sit on one.
        End(on==0&&npcOn==0&&behind>=withCrossing*.95f,"stop lines and stopping points clear of crosswalks");
    }
}
