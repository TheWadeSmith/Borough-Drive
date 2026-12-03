using System;
using System.Collections.Generic;
using UnityEngine;

public sealed partial class StreetTraffic
{
    const float TripArrivalDwell=18f;
    const float TripHoldLookahead=38f,TripHoldDistance=16f;
    const byte ParkedWithoutEjection=2;

    int PickTripSite(int slot,Vehicle car,List<LaneSite> sites)
    {
        if(TrafficBody.PatrolDriver(slot))return -1;
        uint seed=MixDriver(unchecked((uint)(slot+1)*2654435761u^(car.dispatchCount+1)*2246822519u));
        if((seed&3)!=1)return -1;
        int picked=-1;
        ulong best=ulong.MaxValue;
        for(int i=0;i<sites.Count;i++){
            var lane=routes[sites[i].Route];
            if(!lane.IsTrip)continue;
            var trip=lane.trip;
            bool used=false;
            for(int j=0;j<Count;j++){
                var other=cars[j];
                if(other?.Active!=true||other.parked.valid&&other.tripParkedUntil<=0)continue;
                if(routes[other.route].trip?.arrivalId==trip.arrivalId){used=true;break;}
            }
            if(used)continue;
            uint place=HashIdentity(seed,trip.placeId);
            var p=lane.points[0];
            uint origin=MixDriver(unchecked(seed^(uint)Mathf.RoundToInt(p.x*4)*374761393u^
                (uint)Mathf.RoundToInt(p.y*4)*668265263u));
            // Rank destinations first so multiple eligible starts do not multiply their odds.
            ulong score=((ulong)(place>>1)<<32)|origin;
            if(trip.placeId==car.recentTripPlace)score|=1UL<<63;
            if(score<best){best=score;picked=i;}
        }
        return picked;
    }

    static uint MixDriver(uint value){
        value=unchecked((value^(value>>16))*2246822519u);
        value=unchecked((value^(value>>13))*3266489917u);
        return value^(value>>16);
    }

    static uint HashIdentity(uint value,string key){
        foreach(char ch in key)value=unchecked((value^(uint)ch)*16777619u);
        return MixDriver(value);
    }

    bool CanStartTrip(int slot,Vehicle car,TrafficCircuit route,bool peer)
    {
        if(TrafficBody.Model(slot,session.Location.key)==8)return false;
        int active=0;
        for(int i=0;i<Count;i++){
            var other=cars[i];
            if(other?.Active!=true||other.parked.valid&&other.tripParkedUntil<=0)continue;
            var trip=routes[other.route].trip;
            if(!routes[other.route].IsTrip||trip==null)continue;
            if(string.Equals(trip.arrivalId,route.trip.arrivalId,StringComparison.Ordinal))return false;
            active++;
        }
        if(active>=Mathf.Max(1,Target/4))return false;
        var start=RoutePoint(route,0);
        if(!OutsidePlayerViews(start,peer)||!CorridorClear(car,start,Rotation(car),checkRoadCells:false))
            return false;
        var end=RoutePoint(route,route.Length);
        if(session.Town&&!session.Town.ActivityGroundLoaded(end))return false;
        return CorridorClear(car,end,TripEndHeading(route),checkRoadCells:false);
    }

    Quaternion TripEndHeading(TrafficCircuit route)
    {
        var delta=RoutePoint(route,route.Length)-RoutePoint(route,route.Length-2);
        var direction=new Vector3(route.trip.arrivalForwardX,0,route.trip.arrivalForwardZ);
        if(direction.sqrMagnitude>.5f){
            float horizontal=new Vector2(delta.x,delta.z).magnitude;
            delta=direction.normalized*horizontal;
        }
        return Quaternion.LookRotation(delta,Vector3.up);
    }

    Quaternion TripParkingHeading(Vehicle car,TrafficCircuit route,Quaternion heading)
    {
        float blend=Mathf.Clamp01(1-(route.Length-car.distance)/3);
        return blend>0?Quaternion.Slerp(heading,TripEndHeading(route),blend):heading;
    }

    static float TripArrivalSpeed(float remaining)=>Mathf.Sqrt(6f*Mathf.Max(0,remaining));

    float TripSpeed(Vehicle car,TrafficCircuit route,float target)
    {
        float remaining=route.Length-car.distance;
        if(remaining<TripHoldLookahead){
            // Stop before turning toward a bay that became occupied after admission.
            var end=RoutePoint(route,route.Length);
            if(!CorridorClear(car,end,TripEndHeading(route),checkRoadCells:false))
                remaining-=TripHoldDistance;
        }
        return Mathf.Min(target,TripArrivalSpeed(remaining));
    }

    bool CanBypassAtTripStation(Vehicle car)
    {
        var route=routes[car.route];
        return !route.IsTrip||route.Length-car.distance>=TripHoldLookahead;
    }

    bool TryParkArrivedTrip(int slot,Vehicle car,TrafficCircuit route)
    {
        var end=RoutePoint(route,route.Length);
        var heading=TripEndHeading(route);
        if(SpeedAt(slot)>.75f||(end-car.body.position).sqrMagnitude>.65f*.65f||
            Quaternion.Angle(heading,car.body.rotation)>14||!CorridorClear(car,end,heading,checkRoadCells:false))return false;

        var parked=AbandonedHere(slot,car);
        parked.abandoned=false;
        Park(slot,parked,ParkedWithoutEjection);
        car.tripParkedUntil=Time.time+TripArrivalDwell;
        return true;
    }
    const float DecisionLookahead=28f;
    readonly Dictionary<(string way,int direction,string node),List<(int route,int span)>> incomingLanes=new();
    bool incomingLanesReady;

    bool CivilianRouteReady(int id,Vehicle c)=>!Watching&&id<Capacity&&ModelAt(id)!=8&&!IsRidden(id)&&
        !c.parked.valid&&!c.responding&&!c.rejoining&&!c.impactRecovery&&!c.gliding&&!c.wantsOut&&
        !c.wear.Burning&&c.wear.Condition>0&&c.wear.FlatMask==0&&c.yieldUntil<=Time.time&&
        !c.signalHold&&!c.junctionYield&&Time.time>=c.panicUntil&&Mathf.Abs(c.panicOffset)<.1f&&
        c.bypassSide==0&&Time.fixedTime>=c.recoverUntil;

    static bool NextRoad(TrafficCircuit route,int span,out TrafficRoadSpan next)
    {
        next=null;
        if(span<0||route.roadSpans.Length<2||route.open&&span+1==route.roadSpans.Length)return false;
        var entry=route.roadSpans[span];
        next=route.roadSpans[(span+1)%route.roadSpans.Length];
        return !string.IsNullOrEmpty(entry.osmWay)&&!string.IsNullOrEmpty(entry.toNode)&&
            !string.IsNullOrEmpty(next.osmWay)&&entry.direction!=0&&next.direction!=0&&entry.toNode==next.fromNode;
    }

    void IndexIncomingLanes()
    {
        incomingLanesReady=true;
        for(int r=0;r<routes.Length;r++){
            var lane=routes[r];
            if(lane.SpanAt(0)<0)continue;
            for(int s=0;s<lane.roadSpans.Length;s++){
                if(!NextRoad(lane,s,out _))continue;
                var edge=lane.roadSpans[s];
                var key=(edge.osmWay,edge.direction,edge.toNode);
                if(!incomingLanes.TryGetValue(key,out var refs))incomingLanes[key]=refs=new();
                refs.Add((r,s));
            }
        }
    }

    static uint TurnRank(int driver,TrafficRoadSpan incoming,TrafficRoadSpan outgoing)
    {
        uint value=unchecked((uint)(driver+1)*2654435761u);
        foreach(char ch in incoming.toNode)value=unchecked((value^(uint)ch)*16777619u);
        foreach(char ch in outgoing.osmWay)value=unchecked((value^(uint)ch)*16777619u);
        value=unchecked((value^(uint)outgoing.direction)*2246822519u);
        return value^(value>>16);
    }

    bool ChooseRoadTurn(Vehicle car,bool obstructed)
    {
        var lane=routes[car.route];
        if(!obstructed){
            if(car.blocker||car.speed<1.2f||Time.fixedTime<car.nextRouteChoice)return false;
            car.nextRouteChoice=Time.fixedTime+.36f;
        }
        int current=lane.SpanAt(car.distance);
        if(!NextRoad(lane,current,out var currentTurn))return false;
        var incoming=lane.roadSpans[current];
        float remaining=incoming.endMeters-car.distance;
        if(remaining<6f||remaining>DecisionLookahead||!obstructed&&car.lastTurnNode==incoming.toNode||
           (Position(car,0)-car.body.position).sqrMagnitude>.78f*.78f)return false;
        if(!incomingLanesReady)IndexIncomingLanes();
        if(!incomingLanes.TryGetValue((incoming.osmWay,incoming.direction,incoming.toNode),out var refs))return false;
        int selected=car.route;
        float station=car.distance;
        uint rank=obstructed?uint.MaxValue:TurnRank(car.wear.Slot,incoming,currentTurn);
        bool found=false;
        foreach(var entry in refs){
            if(entry.route==car.route)continue;
            var option=routes[entry.route];
            if(lane.IsTrip!=option.IsTrip||lane.IsTrip&&lane.trip.arrivalId!=option.trip.arrivalId)continue;
            var next=option.roadSpans[(entry.span+1)%option.roadSpans.Length];
            if(next.osmWay==currentTurn.osmWay&&next.direction==currentTurn.direction)continue;
            var candidate=option.roadSpans[entry.span];
            float start=entry.span==0?0:option.roadSpans[entry.span-1].endMeters;
            float at=candidate.endMeters-remaining;
            if(at<start+.4f||option.open&&at+remaining+10f>=option.Length)continue;
            var join=RoutePoint(option,at);
            if((join-Position(car,0)).sqrMagnitude>.45f*.45f||
               (RoutePoint(option,at+2)-Position(car,2)).sqrMagnitude>.60f*.60f||
               (join-car.body.position).sqrMagnitude>.85f*.85f)continue;
            if((RoutePoint(option,candidate.endMeters+7)-Position(car,remaining+7)).sqrMagnitude<2.6f*2.6f||
               !SameIncomingControls(lane,car.distance,option,at,remaining))continue;
            found=true;
            uint value=TurnRank(car.wear.Slot,incoming,next);
            if(value>=rank||obstructed&&!RoadAlternativeClear(car,option,at,remaining+13))continue;
            selected=entry.route;station=at;rank=value;
        }
        if(!found)return false;
        car.lastTurnNode=incoming.toNode;
        if(selected==car.route)return false;
        car.route=selected;car.distance=station;
        car.blocker=null;car.blockedSince=-1;car.nextSense=0;
        // Send the real aligned pose alongside the route index at a handoff.
        car.impactPoseUntil=Mathf.Max(car.impactPoseUntil,Time.fixedTime+.24f);
        return true;
    }

    static bool SameIncomingControls(TrafficCircuit a,float from,TrafficCircuit b,float to,float reach)
    {
        bool Includes(TrafficCircuit source,float sourceAt,TrafficCircuit target,float targetAt)
        {
            foreach(var stop in source.stops){
                float gap=source.Ahead(sourceAt,stop.at);
                if(gap>reach)continue;
                bool matched=false;
                foreach(var test in target.stops)
                    if(test.control==stop.control&&Mathf.Abs(target.Ahead(targetAt,test.at)-gap)<2f){matched=true;break;}
                if(!matched)return false;
            }
            return true;
        }
        return Includes(a,from,b,to)&&Includes(b,to,a,from);
    }

    bool RoadAlternativeClear(Vehicle car,TrafficCircuit route,float at,float length)
    {
        Vector3 from=car.body.position;
        for(float d=1;d<=length+1;d+=1.5f){
            float sample=at+Mathf.Min(d,length);
            var point=RoutePoint(route,sample);
            var direction=RoutePoint(route,sample+1)-RoutePoint(route,sample-1);
            if(direction.sqrMagnitude<.01f||Mathf.Abs(point.y-from.y)>.40f)return false;
            var heading=Quaternion.LookRotation(direction);
            if(!CorridorClear(car,point,heading)||!ImpactClear(car,from,point-from,heading))return false;
            from=point;
        }
        return true;
    }

}
