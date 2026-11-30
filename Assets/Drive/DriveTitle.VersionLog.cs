using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.InputSystem;

[Serializable]
public sealed class BoroughVersionLog
{
    [Serializable] public sealed class Entry { public string version, title; public string[] notes; }
    public Entry[] entries;

    public static BoroughVersionLog Read(string folder){
        var catalog=JsonUtility.FromJson<BoroughVersionLog>(File.ReadAllText(Path.Combine(folder,"VersionLog.json")));
        if(catalog?.entries==null||catalog.entries.Length==0)throw new InvalidDataException("Missing version entries.");
        Version previous=null;
        foreach(var entry in catalog.entries){
            if(entry==null||!Version.TryParse(entry.version,out var version)||(previous!=null&&version>=previous)||
               string.IsNullOrWhiteSpace(entry.title)||entry.notes==null||entry.notes.Length==0||Array.Exists(entry.notes,string.IsNullOrWhiteSpace))
                throw new InvalidDataException("Check the title, notes and descending version order at "+entry?.version);
            previous=version;
        }
        return catalog;
    }
}

public sealed partial class DriveTitle
{

    bool versionLogOpen;
    List<BoroughVersionLog.Entry> versionEntries;
    int versionPage;
    Vector2 versionScroll;
    float maxVersionScroll;
    GUIStyle noteStyle;

    static Rect VersionLogPane(float w,float h)=>new Rect((w-790)/2,(h-570)/2,790,570);

    void DrawVersionBadge(float w,float h){
        bool enabled=!creating&&!session.Loading;
        string caption=(enabled?"Version log   ·   ":"")+"ALPHA v"+Application.version;
        type.font=regular;type.fontSize=16;
        float width=Mathf.Ceil(type.CalcSize(new GUIContent(caption)).x)+40;
        Rect badge=new Rect(w-width-20,h-54,width,36);
        bool focused=enabled&&selected==Items.Length;
        bool hover=enabled&&badge.Contains(Event.current.mousePosition);
        Fill(badge,focused||hover?new Color(.16f,.38f,.49f,.98f):new Color(.025f,.045f,.065f,.9f));
        if(focused)Fill(new Rect(badge.x+7,badge.y+8,3,20),GlassPanel.Gold);
        type.alignment=TextAnchor.MiddleCenter;Label(badge,caption,16,GlassPanel.Paper);type.alignment=TextAnchor.MiddleLeft;
        if(enabled&&VersionClick(badge)){selected=Items.Length;Activate();}
    }
    static bool VersionClick(Rect rect){
        var e=Event.current;
        if(e.type!=EventType.MouseDown||e.button!=0||!rect.Contains(e.mousePosition))return false;
        e.Use();return true;
    }
    void OpenVersionLog(){
        if(versionEntries==null){
            versionEntries=new List<BoroughVersionLog.Entry>();
            try{
                var catalog=BoroughVersionLog.Read(Application.streamingAssetsPath);
                var current=new Version(Application.version);
                foreach(var entry in catalog.entries)
                    if(Version.TryParse(entry.version,out var number)&&number<=current)versionEntries.Add(entry);
            }catch(Exception ex) when(ex is IOException||ex is UnauthorizedAccessException||ex is ArgumentException||ex is InvalidDataException||ex is FormatException){
                Debug.LogWarning("Could not read version notes: "+ex.Message);
            }
        }
        versionLogOpen=true;versionPage=0;versionScroll=Vector2.zero;maxVersionScroll=0;BoroughPad.Consume();
    }
    void CloseVersionLog(){
        versionLogOpen=false;selected=Items.Length;BoroughPad.Consume();
        session.Feel.Play(CityFeel.Cue.Navigate);
    }
    void TurnVersionPage(int delta){
        int next=Mathf.Clamp(versionPage+delta,0,Mathf.Max(0,versionEntries.Count-1));
        if(next==versionPage)return;
        versionPage=next;versionScroll=Vector2.zero;maxVersionScroll=0;
        session.Feel.Play(CityFeel.Cue.Navigate);
    }
    void NavigateVersionLog(){
        var k=Keyboard.current;
        if(BoroughPad.Back||k?.escapeKey.wasPressedThisFrame==true){CloseVersionLog();return;}
        int turn=BoroughPad.Step.x;
        if(k?.leftArrowKey.wasPressedThisFrame==true)turn=-1;
        if(k?.rightArrowKey.wasPressedThisFrame==true)turn=1;
        if(turn!=0){TurnVersionPage(turn);return;}
        float scroll=-BoroughPad.Step.y*62;
        if(k!=null){
            if(k.upArrowKey.isPressed)scroll-=Time.unscaledDeltaTime*410;
            if(k.downArrowKey.isPressed)scroll+=Time.unscaledDeltaTime*410;
            if(k.pageDownKey.wasPressedThisFrame)scroll+=260;
            if(k.pageUpKey.wasPressedThisFrame)scroll-=260;
        }
        versionScroll.y=Mathf.Clamp(versionScroll.y+scroll,0,maxVersionScroll);
    }
    bool VersionButton(Rect rect,string caption,bool enabled=true){
        Color ink=enabled?Cream:new Color(.66f,.72f,.76f);
        bool hover=enabled&&rect.Contains(Event.current.mousePosition);
        Fill(rect,hover?new Color(.22f,.49f,.62f,.65f):new Color(.55f,.74f,.85f,enabled?.16f:.06f));
        type.alignment=TextAnchor.MiddleCenter;Label(rect,caption,19,ink,true);type.alignment=TextAnchor.MiddleLeft;
        return enabled&&VersionClick(rect);
    }
    void DrawVersionLog(float w,float h){
        Rect pane=VersionLogPane(w,h);Card(pane);
        float x=pane.x+34,y=pane.y+27,width=pane.width-68;
        Fill(new Rect(x,y,53,4),GlassPanel.Gold);
        Label(new Rect(x,y+12,width,56),"Version log",45,Cream,true);
        if(VersionButton(new Rect(pane.xMax-139,y+13,105,40),BoroughPad.Active?BoroughPad.East+"   Back":"Back")){CloseVersionLog();return;}
        if(versionEntries.Count==0){Label(new Rect(x,y+100,width,62),"No notes available for this build.",24,Cream);return;}
        var entry=versionEntries[versionPage];
        Label(new Rect(x,y+82,width,25),"ALPHA v"+entry.version+(entry.version==Application.version?"    /    THIS BUILD":""),18,GlassPanel.Seafoam);
        Label(new Rect(x,y+112,width,54),entry.title,35,Cream,true);
        Rect view=new Rect(x,y+182,width,277);
        noteStyle??=new GUIStyle(GUI.skin.label){wordWrap=true,alignment=TextAnchor.UpperLeft,padding=new RectOffset(),margin=new RectOffset()};
        noteStyle.font=regular;noteStyle.fontSize=21;noteStyle.normal.textColor=Cream;
        float textWidth=width-38,total=0;
        foreach(string note in entry.notes)total+=noteStyle.CalcHeight(new GUIContent(note),textWidth)+16;
        maxVersionScroll=Mathf.Max(0,total-16-view.height);
        versionScroll=GUI.BeginScrollView(view,versionScroll,new Rect(0,0,width-22,Mathf.Max(0,total-16)),false,false);
        float top=0;
        foreach(string note in entry.notes){
            float lines=noteStyle.CalcHeight(new GUIContent(note),textWidth);
            Fill(new Rect(1,top+11,5,5),GlassPanel.Seafoam);
            GUI.Label(new Rect(16,top,textWidth,lines),note,noteStyle);top+=lines+16;
        }
        GUI.EndScrollView();
        float footer=pane.yMax-69;
        if(VersionButton(new Rect(x,footer,113,40),"‹   Newer",versionPage>0))TurnVersionPage(-1);
        if(VersionButton(new Rect(x+122,footer,113,40),"Older   ›",versionPage+1<versionEntries.Count))TurnVersionPage(1);
        string nav="← →  Versions"+(maxVersionScroll>0?"     ↑ ↓  Scroll":"");
        type.alignment=TextAnchor.MiddleRight;Label(new Rect(x+255,footer,width-255,40),nav,16,GlassPanel.Seafoam);type.alignment=TextAnchor.MiddleLeft;
    }
}
