using Febucci.TextAnimatorForUnity.TextMeshPro;
using PrizmGames.UIShapes;
using TMPro;
using UnityEngine;

// Render transient messages on a separate canvas so Febucci owns the text mesh.
public partial class DriveHud
{
    Canvas noticeCanvas;
    RectTransform noticePanel;
    TextAnimator_TMP animatedNotice;
    UnityEngine.UI.Text literalNotice;
    string previousNotice, arrivalName;
    float arrivalUntil;

    public void Arrived(string district)
    {
        arrivalName=district;
        arrivalUntil=Time.unscaledTime+2.1f;
        menuVoice.PlayOneShot(CityAssetSet.Current.ready,.20f);
    }

    void BuildNotice()
    {
        var overlay=new GameObject("Driving notices",typeof(RectTransform),typeof(Canvas));
        overlay.transform.SetParent(transform,false);
        noticeCanvas=overlay.GetComponent<Canvas>();
        noticeCanvas.renderMode=RenderMode.ScreenSpaceOverlay;
        var panel=new GameObject("Notice panel",typeof(RectTransform));
        noticePanel=(RectTransform)panel.transform;
        noticePanel.SetParent(overlay.transform,false);
        noticePanel.anchorMin=noticePanel.anchorMax=new Vector2(.5f,0);
        noticePanel.sizeDelta=new Vector2(434,37);
        var shape=panel.AddComponent<UIShape>();
        shape.Fill=true;
        shape.FillColor=ink;
        shape.CornerRadius=7;

        var label=new GameObject("Notice text",typeof(RectTransform));
        label.transform.SetParent(panel.transform,false);
        var rect=(RectTransform)label.transform;
        rect.anchorMin=Vector2.zero;
        rect.anchorMax=Vector2.one;
        rect.offsetMin=new Vector2(8,0);
        rect.offsetMax=new Vector2(-8,0);
        var text=label.AddComponent<TextMeshProUGUI>();
        text.font=CityAssetSet.Current.noticeFont;
        text.fontSize=18;
        text.enableAutoSizing=true;text.fontSizeMin=13;text.fontSizeMax=18;
        text.overflowMode=TextOverflowModes.Ellipsis;
        text.alignment=TextAlignmentOptions.Center;
        text.color=gold;
        text.raycastTarget=false;
        animatedNotice=label.AddComponent<TextAnimator_TMP>();
        var plain=new GameObject("Literal notice",typeof(RectTransform),typeof(UnityEngine.UI.Text));
        plain.transform.SetParent(panel.transform,false);
        literalNotice=plain.GetComponent<UnityEngine.UI.Text>();
        var bounds=literalNotice.rectTransform;
        bounds.anchorMin=rect.anchorMin;bounds.anchorMax=rect.anchorMax;
        bounds.offsetMin=rect.offsetMin;bounds.offsetMax=rect.offsetMax;
        literalNotice.font=Resources.Load<Font>("Interface");literalNotice.color=gold;
        literalNotice.fontSize=18;literalNotice.resizeTextForBestFit=true;
        literalNotice.resizeTextMinSize=13;literalNotice.resizeTextMaxSize=18;
        literalNotice.supportRichText=false;literalNotice.alignment=TextAnchor.MiddleCenter;literalNotice.raycastTarget=false;
    }

    void UpdateNotice()
    {
        if(!session||!session.Ready||!session.Car)return;
        var car=session.Car;
        string message=null;
        if(!DriverCareer.MenuVisible&&!car.MapOpen&&!car.Paused&&atlasAmount<=0&&session.GraphicsOptions.HudMode<2){
            message=session.Foot.Notice;
            if(message==null&&Time.unscaledTime<arrivalUntil)message=arrivalName;
        }
        if(message==null){
            if(noticeCanvas)noticeCanvas.gameObject.SetActive(false);
            previousNotice=null;
            return;
        }
        if(!noticeCanvas)BuildNotice();
        noticeCanvas.gameObject.SetActive(true);
        float pixelScale=Mathf.Max(.35f,Mathf.Min(Screen.width/1440f,Screen.height/810f));
        noticeCanvas.scaleFactor=pixelScale;
        noticePanel.anchoredPosition=new Vector2(0,GetComponent<DriverCareer>()?.Active==true?251f:68.5f);
        if(message==previousNotice)return;
        previousNotice=message;
        // Keep reserved animation characters and international labels literal.
        bool plain=false;
        foreach(char c in message)if(c=='<'||c=='{'||c=='>'||c=='}'||!animatedNotice.TMProComponent.font.HasCharacter(c)){plain=true;break;}
        literalNotice.gameObject.SetActive(plain);animatedNotice.gameObject.SetActive(!plain);
        if(plain){literalNotice.text=message;return;}
        animatedNotice.SetText("{fade}"+message+"{/fade}",true);
        animatedNotice.SetVisibilityEntireText(true,true);
    }

    void OnDisable()
    {
        if(noticeCanvas)noticeCanvas.gameObject.SetActive(false);
        previousNotice=null;
    }
}
