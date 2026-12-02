using System;
using UnityEngine;
using UnityEngine.InputSystem;

[DefaultExecutionOrder(-400)]
public sealed class PadTextEntry : MonoBehaviour
{
    static PadTextEntry current;
    public static bool Open=>current;
    string caption,value;
    int limit,key;
    bool upper,path;
    Action<string> submit;
    GUIStyle title,copy,keyStyle,field;
    const int Columns=10;
    const string letters="1234567890qwertyuiopasdfghjkl'zxcvbnm-.,";
    const string pathKeys=":\\/_%";
    int BottomCount=>path?5+pathKeys.Length:5;
    public static void Edit(GameObject owner,string label,string value,int limit,Action<string> done,bool path=false){
        if(current)return;
        current=owner.AddComponent<PadTextEntry>();
        current.caption=label;current.value=value;current.limit=limit;current.submit=done;current.path=path;
        BoroughPad.Consume();
    }
    void Finish(bool apply){
        var done=submit;submit=null;current=null;BoroughPad.Consume();Destroy(this);
        if(apply)done(value);
    }
    void Add(string symbol){if(value.Length+symbol.Length<=limit)value+=symbol;}
    void Erase(){if(value.Length>0)value=value.Substring(0,value.Length-1);}
    string KeyLabel(int i){
        if(i<letters.Length){string c=letters[i].ToString();return upper?c.ToUpperInvariant():c;}
        return i switch {40=>"Shift",41=>"Space",42=>"Erase",43=>"Clear",44=>"Done",_=>pathKeys[i-45].ToString()};
    }
    void SelectKey(int i){
        if(i<40||i>=45){Add(KeyLabel(i));return;}
        switch(i){case 40:upper=!upper;break;case 41:Add(" ");break;case 42:Erase();break;case 43:value="";break;case 44:Finish(true);break;}
    }
    void Update(){
        if(current!=this||BoroughPad.Blocked)return;
        var p=BoroughPad.Device;var k=Keyboard.current;
        if(BoroughPad.Back||k?.escapeKey.wasPressedThisFrame==true){Finish(false);return;}
        if(p?.startButton.wasPressedThisFrame==true||k?.enterKey.wasPressedThisFrame==true){Finish(true);return;}
        if(p?.buttonWest.wasPressedThisFrame==true)Erase();
        if(p?.buttonNorth.wasPressedThisFrame==true)Add(" ");
        var d=BoroughPad.Step;
        int row=key/Columns,col=key%Columns;
        if(d.y!=0){int next=(row-d.y+5)%5;key=next*Columns+Mathf.Min(col,(next==4?BottomCount:Columns)-1);}
        if(d.x!=0){int n=row==4?BottomCount:Columns;key=row*10+(col+d.x+n)%n;}
        if(BoroughPad.Confirm)SelectKey(key);
    }
    void OnGUI(){
        if(current!=this)return;
        GUI.depth=-10000;
        float scale=Mathf.Max(.35f,Mathf.Min(Screen.width/1100f,Screen.height/650f));
        var old=GUI.matrix;GUI.matrix=Matrix4x4.Scale(Vector3.one*scale);
        float w=Screen.width/scale,h=Screen.height/scale;
        GUI.ModalWindow(0x424450,new Rect((w-660)/2,(h-430)/2,660,430),Draw,GUIContent.none,GUIStyle.none);
        GUI.matrix=old;
    }
    void Draw(int id){
        if(title==null){
            copy=new GUIStyle(GUI.skin.label){font=Resources.Load<Font>("Interface"),fontSize=15};
            title=new GUIStyle(copy){font=Resources.Load<Font>("Display"),fontSize=28};
            keyStyle=new GUIStyle(title){fontSize=22,alignment=TextAnchor.MiddleCenter};
            field=new GUIStyle(GUI.skin.textField){font=copy.font,fontSize=20,alignment=TextAnchor.MiddleLeft};
        }
        GlassPanel.Draw(new Rect(0,0,660,430),null,18);
        GUI.Label(new Rect(24,10,605,37),caption,title);
        value=GUI.TextField(new Rect(24,53,612,39),value,limit,field);
        for(int i=0;i<4*Columns+BottomCount;i++){
            int row=i/Columns;float cell=row==4?600f/BottomCount:60;
            Rect r=new(27+(i%Columns)*cell,106+row*48,cell-4,42);
            GlassPanel.Round(r,i==key?new Color(.21f,.49f,.60f,.92f):new Color(.28f,.42f,.52f,.50f),7);
            if(i==key)GlassPanel.Round(new Rect(r.x+6,r.yMax-4,r.width-12,2),GlassPanel.Gold,1);
            if(GUI.Button(r,KeyLabel(i),keyStyle))SelectKey(i);
        }
        GUI.Label(new Rect(26,355,615,28),BoroughPad.South+"   Type      "+BoroughPad.West+"   Erase      "+BoroughPad.North+"   Space      Menu   Done      "+BoroughPad.East+"   Cancel",copy);
        if(GUI.Button(new Rect(26,388,115,30),"Cancel",copy))Finish(false);
    }
    void OnDestroy(){if(current==this)current=null;}
}
