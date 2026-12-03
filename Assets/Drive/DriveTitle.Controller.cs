using UnityEngine;
using UnityEngine.InputSystem;
using System.Collections.Generic;

public sealed partial class DriveTitle
{
    int formFocus, formCount, formIndex;
    string formScreen;
    bool pressForm,keyboardActivityFocus;
    readonly Dictionary<string,string> edited=new();
    string FormScreen=>buildingPhotos?PhotoScreen:cacheSettings?"cache":library?(confirmDelete?"delete":"library"):reviewing?"boundary":buildProgress!=null&&(JobBusy||finishedPath!=null||buildProgress.Failed)?"activity":showMatches&&!manualCenter?"places":manualCenter?"coordinates":"search";
    void BeginForm(){
        if(formScreen!=FormScreen){formScreen=FormScreen;formFocus=0;pressForm=false;keyboardActivityFocus=false;}
        formIndex=0;
    }
    void EndForm(){
        if(Event.current.type!=EventType.Repaint)return;
        formCount=formIndex;formFocus=Mathf.Clamp(formFocus,0,Mathf.Max(0,formCount-1));pressForm=false;
    }
    bool FocusControl(Rect rect){
        if(!GUI.enabled)return false;
        int i=formIndex++;
        if(Event.current.type!=EventType.Repaint||!(BoroughPad.Active||keyboardActivityFocus)||i!=formFocus||PadTextEntry.Open)return false;
        GlassPanel.Round(new Rect(rect.x,rect.y,rect.width,3),GlassPanel.Gold,1);
        if(!pressForm)return false;
        pressForm=false;return true;
    }
    bool FormButton(Rect rect,string label,GUIStyle style)=>FormButton(rect,new GUIContent(label),style);
    bool FormButton(Rect rect,GUIContent label,GUIStyle style){
        bool selected=FocusControl(rect);
        return GUI.Button(rect,label,style)||selected;
    }
    string FormField(Rect rect,string label,string value,int limit,GUIStyle style,bool path=false,bool nativeKeyboard=false){
        if(edited.TryGetValue(label,out var result)){edited.Remove(label);value=result;}
        if(FocusControl(rect)){
            if(nativeKeyboard&&keyboardActivityFocus&&!BoroughPad.Active)GUI.FocusControl(label);
            else PadTextEntry.Edit(gameObject,label,value,limit,v=>edited[label]=v,path);
        }
        return GUI.TextField(rect,value,limit,style);
    }
    void NavigateForm(){
        if(PadTextEntry.Open||BoroughPad.Blocked||cacheSettings&&clearingCache!=null)return;
        if(buildingPhotos){
            if(NavigatePhotoKeyboard(Keyboard.current))return;
            if(Mouse.current?.leftButton.wasPressedThisFrame==true||BoroughPad.Active)keyboardActivityFocus=false;
        }
        if(FormScreen=="activity"&&Keyboard.current is Keyboard keys){
            int keyboardMove=(keys.rightArrowKey.wasPressedThisFrame||keys.downArrowKey.wasPressedThisFrame?1:0)
                -(keys.leftArrowKey.wasPressedThisFrame||keys.upArrowKey.wasPressedThisFrame?1:0);
            bool keyboardPress=keyboardActivityFocus&&keys.spaceKey.wasPressedThisFrame;
            int page=(keys.pageDownKey.wasPressedThisFrame?1:0)-(keys.pageUpKey.wasPressedThisFrame?1:0);
            if(ShowAreaDetails&&page!=0){
                followLog=false;buildLogScroll.y=Mathf.Max(0,buildLogScroll.y+page*100);
                return;
            }
            if(keyboardMove!=0||keyboardPress){
                keyboardActivityFocus=true;
                if(formCount>0&&keyboardMove!=0)formFocus=(formFocus+keyboardMove+formCount)%formCount;
                if(keyboardPress)pressForm=true;
                return;
            }
            if(Mouse.current?.leftButton.wasPressedThisFrame==true||BoroughPad.Active)keyboardActivityFocus=false;
        }
        var p=BoroughPad.Device;
        if(p==null||(!buildingPhotos&&NavigateOutline(p)))return;
        if(BoroughPad.Back){
            if(buildingPhotos)BackFromBuildingPhotos();
            else if(cacheSettings)cacheSettings=false;
            else if(library&&confirmDelete){confirmDelete=false;feedback="";}
            else if(library)OpenBuilder();
            else if(reviewing)ClearPreview();
            else if(showMatches){showMatches=false;places.Dispose();}
            else BackFromBuilder();
            BoroughPad.Consume();return;
        }
        float scroll=p.rightStick.ReadValue().y;
        if(FormScreen=="activity"&&ShowAreaDetails&&Mathf.Abs(scroll)>.35f){
            followLog=false;buildLogScroll.y=Mathf.Max(0,buildLogScroll.y-scroll*Time.unscaledDeltaTime*400);
        }
        var step=BoroughPad.Step;
        int move=step.x!=0?step.x:-step.y;
        if(formCount>0&&move!=0)formFocus=(formFocus+move+formCount)%formCount;
        if(BoroughPad.Confirm){pressForm=true;BoroughPad.Consume();}
    }
}
