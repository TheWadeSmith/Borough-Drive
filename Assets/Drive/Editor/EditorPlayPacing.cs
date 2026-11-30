using System.Reflection;
using UnityEditor;
using UnityEngine;

// Game view has its own refresh-sync switch in Unity 6000.6. Preserve each layout's edit-mode preference.
[InitializeOnLoad]
static class EditorPlayPacing
{
    const string Key="BoroughDrive.PlaySync.";
    static readonly System.Type GameView=typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView");
    const BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
    static readonly PropertyInfo Sync=GameView?.GetProperty("vSyncEnabled",Flags);
    static readonly MethodInfo Apply=GameView?.GetMethod("SetVSync",Flags,null,new[]{typeof(bool)},null);
    static EditorPlayPacing(){EditorApplication.playModeStateChanged+=Changed;}
    static void Changed(PlayModeStateChange state){
        bool start=state==PlayModeStateChange.EnteredPlayMode;
        if(!start&&state!=PlayModeStateChange.ExitingPlayMode)return;
        if(start){
            SessionState.SetInt(Key+"quality",QualitySettings.vSyncCount);
            SessionState.SetInt(Key+"target",Application.targetFrameRate);
            QualitySettings.vSyncCount=1;Application.targetFrameRate=-1;
        }else{
            QualitySettings.vSyncCount=SessionState.GetInt(Key+"quality",QualitySettings.vSyncCount);
            Application.targetFrameRate=SessionState.GetInt(Key+"target",Application.targetFrameRate);
        }
        if(Sync==null||Apply==null)return;
        foreach(var view in Resources.FindObjectsOfTypeAll(GameView)){
            string key=Key+view.GetEntityId();
            if(start)SessionState.SetBool(key,(bool)Sync.GetValue(view));
            else if(SessionState.GetInt(key+".saved",0)==0)continue;
            bool value=start||SessionState.GetBool(key,false);
            Sync.SetValue(view,value);Apply.Invoke(view,new object[]{value});
            SessionState.SetInt(key+".saved",start?1:0);
        }
    }
}
