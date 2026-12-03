using System;
using System.Collections.Generic;
using UnityEngine;

// Cars parked in lots, driveways and by the kerb are static proxies owned by ParkedFleetResources. A player who comes
// near one gets it swapped into a lot slot here: an ordinary parked traffic vehicle that can be boarded, driven,
// dented and pushed. Lot slots sit after the road slots, so they never count toward the road traffic target.
public sealed partial class StreetTraffic
{
    public const int LotSlots=15,Slots=Capacity+LotSlots;
    readonly int[] lotRecord=NoRecords();
    readonly byte[] lotRevision=new byte[LotSlots];
    readonly float[] lotLift=new float[LotSlots];
    readonly bool[] lotGone=new bool[LotSlots];
    readonly List<(Vector3 at,float reach,int take)> lotWatchers=new();
    readonly List<int> lotWanted=new(),lotNear=new();
    float nextLotUpdate,nextLotSweep;
    static int[] NoRecords(){var none=new int[LotSlots];Array.Fill(none,-1);return none;}
    // Road cars fill the slots below Capacity; lot slots must not stretch Count into a faster refill.
    int RoadCount{get{int n=Mathf.Min(Count,Capacity);while(n>0&&!cars[n-1].Active)n--;return n;}}
    float Lift(Vehicle c)=>c.wear.Slot>=Capacity?lotLift[c.wear.Slot-Capacity]:-.025f;
    // Road parking is flat on the road; a lot car keeps the grade and height it was baked with.
    Quaternion ParkedRotation(int id,ParkedCar car){
        if(id<Capacity)return Quaternion.Euler(0,car.yaw,0);
        var ground=session.Map.ground;
        lotLift[id-Capacity]=car.position.y-ground.Height(car.position.x,car.position.z);
        return ParkedFleetSites.Tilted(ground,car.position,car.yaw);
    }

    void AddWatcher(Vector3 at,DriverMode mode,float speed){
        if(mode==DriverMode.Driving)lotWatchers.Add((at,Mathf.Min(11,5+speed*.4f),4));
        else if(mode==DriverMode.Walking||mode==DriverMode.Entering||mode==DriverMode.Exiting)lotWatchers.Add((at,6,4));
    }
    bool WatchedWithin(Vector3 at,float extra){
        foreach(var w in lotWatchers)if((w.at-at).sqrMagnitude<(w.reach+extra)*(w.reach+extra))return true;
        return false;
    }
    // Host only: promote the cars nearest each player, release the ones nobody is near any more.
    void UpdateLots(){
        var fleet=session.ParkedFleet;
        if(Watching||!fleet||fleet.Count==0||Time.fixedTime<nextLotUpdate)return;
        nextLotUpdate=Time.fixedTime+.1f;
        lotWatchers.Clear();
        AddWatcher(session.PlayerPosition,session.Foot.Mode,session.Car.Speed);
        var link=session.Link;
        if(link&&link.Together&&link.Peer)AddWatcher(link.Peer.DriverPosition,link.Friend.mode,link.Peer.Velocity.magnitude);
        lotWanted.Clear();
        foreach(var w in lotWatchers){fleet.Nearest(w.at,w.reach,w.take,lotNear);lotWanted.AddRange(lotNear);}
        for(int s=0;s<LotSlots;s++){
            int record=lotRecord[s],id=Capacity+s;
            if(record<0)continue;
            fleet.Track(record,cars[id].body.position);
            if(cars[id].InSuperImpact||lotWanted.Contains(record)||IsRidden(id)||SpeedAt(id)>.35f||WatchedWithin(cars[id].body.position,8))continue;
            Retire(id);
        }
        foreach(int record in lotWanted){
            if(fleet.IsLive(record))continue;
            int slot=Array.IndexOf(lotRecord,-1);
            if(slot<0)break;
            PromoteLot(fleet,record,slot);
        }
        if(Time.fixedTime>=nextLotSweep){nextLotSweep=Time.fixedTime+1;fleet.Sweep(session.Crowd.SceneVacant);}
    }
    int PromoteImpactLot(ParkedFleetResources fleet,int record,Vector3 point){
        int live=fleet.LiveSlot(record);
        if(live>=0)return live;
        int slot=Array.IndexOf(lotRecord,-1);
        if(slot<0){
            float farthest=-1;
            for(int i=0;i<LotSlots;i++){
                int id=Capacity+i;
                var c=cars[id];
                if(c.InSuperImpact||SpeedAt(id)>.35f||IsRidden(id)||ShouldWaitAtDoor(id))continue;
                float distance=(c.body.position-point).sqrMagnitude;
                if(distance<=farthest)continue;
                farthest=distance;slot=i;
            }
            if(slot<0)return -1;
            Retire(Capacity+slot);
        }
        PromoteLot(fleet,record,slot);
        return Capacity+slot;
    }
    void PromoteLot(ParkedFleetResources fleet,int record,int slot){
        int id=Capacity+slot;
        EnsureVehicle(id);
        // Revisions only count up, so a guest that missed the car's whole stay still rebuilds the next one.
        byte revision=lotRevision[slot]==255?(byte)1:(byte)(lotRevision[slot]+1);
        var car=fleet.Take(record,slot);
        lotRecord[slot]=record;
        Park(id,car,revision);
        Count=Mathf.Max(Count,id+1);
    }
    // The player is swapping their own car into this lot slot; the record now holds that car, or nothing if it was stored.
    void LotTaken(int id,bool replaced){
        int slot=id-Capacity,record=lotRecord[slot];
        if(record<0)return;
        session.ParkedFleet.MarkLeft(record);
        lotGone[slot]=!replaced;
    }
    // Called as a lot slot stops being a vehicle: the record takes the car back, unless it is gone for good.
    void ReleaseLot(int id){
        if(id<Capacity)return;
        int slot=id-Capacity,record=lotRecord[slot];
        if(record<0)return;
        var fleet=session.ParkedFleet;var c=cars[id];
        lotRecord[slot]=-1;lotRevision[slot]=c.revision;
        var car=CurrentParked(c);
        fleet.Release(record,car,lotGone[slot]||fleet.Left(record)&&ParkedFleetResources.Damaged(car));
        lotGone[slot]=false;
    }
}
