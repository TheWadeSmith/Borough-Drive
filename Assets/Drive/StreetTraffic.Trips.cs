using System;
using UnityEngine;

public sealed partial class StreetTraffic
{
    const float TripArrivalDwell=18f;
    const float TripHoldLookahead=38f,TripHoldDistance=16f;
    const byte ParkedWithoutEjection=2;

    int PickTripSite(System.Collections.Generic.List<LaneSite> sites)
    {
        int selected=-1, seen=0;
        for(int i=0;i<sites.Count;i++)
            if(routes[sites[i].Route].IsTrip&&random.Next(++seen)==0)selected=i;
        return selected;
    }

    bool CanStartTrip(int slot,Vehicle car,TrafficCircuit route,bool peer)
    {
        if(TrafficBody.Model(slot,session.Location.key)==8)return false;
        int active=0;
        for(int i=0;i<Count;i++){
            var other=cars[i];
            if(!other.body.gameObject.activeSelf||other.parked.valid&&other.tripParkedUntil<=0)continue;
            var trip=routes[other.route].trip;
            if(!routes[other.route].IsTrip||trip==null)continue;
            if(string.Equals(trip.arrivalId,route.trip.arrivalId,StringComparison.Ordinal))return false;
            active++;
        }
        if(active>=Mathf.Max(1,requestedSlots/4))return false;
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
}
