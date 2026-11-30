using UnityEngine;
using UnityEngine.Audio;

internal static class DriveSound
{
    internal enum Bus { Master,Vehicles,Voices,Effects,Ambience,Water,Interface }
    internal static readonly string[] Labels={"Master volume","Vehicles","Pedestrian voices","Sound effects","Ambience","Water","Menu sounds"};
    static readonly string[] Keys=System.Enum.GetNames(typeof(Bus));
    static readonly AudioMixerGroup[] Groups=new AudioMixerGroup[Keys.Length];
    static readonly int[] Levels=new int[Keys.Length];
    static AudioMixer mixer;
    internal static int Level(Bus bus)=>Levels[(int)bus];

    // Called from the session's Start, after Unity initializes the audio mixer.
    internal static void Load(){
        mixer=Resources.Load<AudioMixer>("BoroughSound");
        for(int i=0;i<Keys.Length;i++){
            var matches=mixer.FindMatchingGroups(Keys[i]);
            Groups[i]=System.Array.Find(matches,g=>g.name==Keys[i]);
            int legacy=PlayerPrefs.GetInt("Borough.StreetAmbience",2);
            int fallback=(Bus)i==Bus.Ambience?(legacy==0?0:legacy==1?7:10):10;
            Set((Bus)i,PlayerPrefs.GetInt("Borough.Sound."+Keys[i],fallback),false);
        }
    }
    internal static void Set(Bus bus,int value,bool save){
        int i=(int)bus;
        Levels[i]=Mathf.Clamp(value,0,10);
        float gain=Levels[i]*.1f;gain*=gain;
        if(bus==Bus.Master)AudioListener.volume=ControllerJourneyCheck.Silent?0:gain;
        else mixer.SetFloat(Keys[i]+"Volume",gain>0?20*Mathf.Log10(gain):-80);
        if(save){PlayerPrefs.SetInt("Borough.Sound."+Keys[i],Levels[i]);PlayerPrefs.Save();}
    }
    internal static AudioSource Source(GameObject owner,Bus bus){
        var source=owner.AddComponent<AudioSource>();
        source.outputAudioMixerGroup=Groups[(int)bus];
        return source;
    }
}
