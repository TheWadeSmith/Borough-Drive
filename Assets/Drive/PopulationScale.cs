using UnityEngine;

public static class PopulationScale
{
    public const int Normal=2, PedestrianMax=4, TrafficMax=6;
    static readonly float[] factors={0,.5f,1,1.5f,2,3,4};
    static readonly string[] labels={"Off","0.5×","1×","1.5×","2×","3×","4×"};
    public static int Target(int baseline,int level)=>Mathf.RoundToInt(baseline*factors[level]);
    internal static bool Regional(DistrictSession session) => session.Location.area != null &&
        (session.Town || session.Map.halfX >= 400 || session.Map.halfZ >= 400);

    internal static void ShareCapacity(ref int local,ref int peer,int capacity)
    {
        int demand=local+peer;
        if(demand<=capacity)return;
        if(local==0){peer=capacity;return;}
        if(peer==0){local=capacity;return;}
        peer=Mathf.Clamp(Mathf.RoundToInt(peer*(float)capacity/demand),1,capacity-1);
        local=capacity-peer;
    }

    public static string Label(int level)=>labels[level];
    public static int Pedestrians=>Mathf.Clamp(PlayerPrefs.GetInt("Borough.PedestrianScale",Normal),0,PedestrianMax);
    public static int Traffic {
        get{
            if(!PlayerPrefs.HasKey("Borough.TrafficScale")&&!PlayerPrefs.HasKey("Borough.Traffic"))return 4; // 2x traffic on a fresh profile.
            int previous=PlayerPrefs.GetInt("Borough.Traffic",1);
            return Mathf.Clamp(PlayerPrefs.GetInt("Borough.TrafficScale",previous==0?0:previous==2?4:Normal),0,TrafficMax);
        }
    }
}

