using UnityEngine;
using W=FootDriver.Weapon;

public sealed class StreetArsenal : ScriptableObject
{
    public GameObject[] models;
    public AudioClip[] reports, reloads;
    public AudioClip burst;
    public GameObject explosion;
    public Material flame;
    public static readonly string[] Names={"Unarmed","Glock","Semi-auto pistol","Submachine gun","Assault rifle","Combat shotgun","Machine gun","Sniper rifle","Missile launcher","Katana"};
    public static readonly string[] Short={"Unarmed","Glock","Pistol","SMG","Rifle","Shotgun","MG","Sniper","Launcher","Katana"};
    public static readonly string[] AssetNames={"Semi-Automatic Pistol","Submachine Gun","Assault Rifle","Combat Shotgun","General-Purpose Machine Gun","Sniper Rifle","Shoulder-Launched Missile"};
    static readonly int[] Sizes={0,8,12,20,18,5,32,4,1,0};
    static readonly float[] Delays={0,.32f,.25f,.135f,.18f,.70f,.16f,.90f,1.1f,0};
    static readonly int[] Damage={0,34,29,19,30,49,25,90,100,0};
    static StreetArsenal current;
    public static StreetArsenal Current=>current?current:(current=Resources.Load<StreetArsenal>("StreetArsenal"));
    public static bool Imported(W w)=>w>=W.Pistol && w<=W.Launcher;
    public static int Index(W w)=>(int)w-(int)W.Pistol;
    public static int Capacity(W w)=>Sizes[(int)w];
    public static float Delay(W w)=>Delays[(int)w];
    public static int Power(W w)=>Damage[(int)w];
    // Decibel trims include sustained fire at each weapon's actual repeat rate.
    static readonly float[] ReportDb={0,-6,-5,-12,-12,-10.5f,-12,-10.5f,-10,0};
    public static float ReportGain(W weapon)=>Mathf.Pow(10,ReportDb[(int)weapon]/20f);
    public static readonly float BlastGain=Mathf.Pow(10,-14.5f/20f);
    public static bool Automatic(W w)=>w==W.SMG||w==W.Rifle||w==W.MachineGun;
}
