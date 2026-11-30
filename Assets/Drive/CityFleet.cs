using UnityEngine;

public sealed class CityFleet : ScriptableObject
{
    [System.Serializable] public class Vehicle {
        public Mesh shell,leftDoor,rightDoor,lamps,combined;
        public Mesh openShell,openTraffic;
        public Mesh[] breakaway;
        public Vector3 hoodHinge;
        public Mesh[] wheels=new Mesh[4];
        public Material[] materials;
        public Vector3[] wheelCenters;
        public Vector3 leftHinge,rightHinge,entry,passengerEntry;
        public Bounds bounds;
        public float roof;
        public Vector3 Entry(int side)=>side<0?entry:passengerEntry;
    }
    public Vehicle[] vehicles;
    public GameObject host,guest;
    public GameObject[] aircraft;
    public static readonly string[] AircraftNames={"BlueJayStriped","Gyrocopter","Ultralight","Paramotor","Helicopter"};
    static CityFleet instance;
    public static CityFleet Current=>instance?instance:instance=Resources.Load<CityFleet>("Fleet/CityFleet");
    public static Vehicle Road(int id)=>Current.vehicles[id];
}
