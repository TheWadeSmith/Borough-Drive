using UnityEngine;

// A personal setup is saved for each model on this driver's computer.
public sealed class CarTuning
{
    public enum Setting { EngineTorque, SteeringLock, RearGrip, BrakeForce, Suspension }
    public const int Steps=4, Stock=2;
    public static readonly string[] Names={"Engine torque","Steering lock","Rear tire grip","Brake force","Suspension stiffness"};
    public static readonly string[] Descriptions={
        "Pull at the driven wheels","Maximum front wheel angle","Lower for more drift",
        "Service brakes on both axles","Spring rate with matched damping"
    };
    readonly int[] levels=new int[Names.Length];
    // Campaign and Free play drive on stock until upgrades can be bought. The saved setup is kept for Sandbox.
    public bool StockOnly;
    string profile;

    public void Load(int model){
        profile="Borough.Tuning.1."+model+".";
        for(int i=0;i<levels.Length;i++)
            levels[i]=Mathf.Clamp(PlayerPrefs.GetInt(profile+(Setting)i,Stock),0,Steps);
    }
    public int Level(Setting setting)=>StockOnly?Stock:levels[(int)setting];
    public float Factor(Setting setting)=>1f+(Level(setting)-Stock)*.1f;
    public string Display(Setting setting)=>Mathf.RoundToInt(Factor(setting)*100)+"%";

    public void Adjust(Setting setting,int direction){
        int index=(int)setting;
        int level=Mathf.Clamp(levels[index]+direction,0,Steps);
        if(levels[index]==level)return;
        levels[index]=level;
        PlayerPrefs.SetInt(profile+setting,level);
        PlayerPrefs.Save();
    }
    public void Reset(){
        for(int i=0;i<levels.Length;i++){
            levels[i]=Stock;
            PlayerPrefs.DeleteKey(profile+(Setting)i);
        }
        PlayerPrefs.Save();
    }
}
