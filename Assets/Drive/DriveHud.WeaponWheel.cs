using UnityEngine;
using UnityEngine.UI;

public partial class DriveHud
{
    Canvas wheelCanvas;
    Image[] wheelWedges;
    Text[] wheelLabels;
    Text wheelCenter,wheelHint;
    Sprite wedgeSprite,hubSprite;
    Texture2D wedgeTexture,hubTexture;
    int lastChoice=-1;
    const int WheelSize=510;
    static float SectorAngle=>360f/StreetArsenal.Names.Length;

    static RectTransform WheelRect(string name, Transform parent, Vector2 size, Vector2 point){
        var tr=(RectTransform)new GameObject(name,typeof(RectTransform)).transform;
        tr.gameObject.layer=5;tr.SetParent(parent,false);tr.sizeDelta=size;tr.anchoredPosition=point;return tr;
    }
    static Sprite WheelSprite(int size,bool hub,out Texture2D texture){
        var pixels=new Color32[size*size];
        for(int y=0;y<size;y++)for(int x=0;x<size;x++){
            float dx=x+.5f-size*.5f,dy=y+.5f-size*.5f;
            float r=Mathf.Sqrt(dx*dx+dy*dy),edge=size*.5f-1-r;
            if(!hub){
                float a=Mathf.Abs(Mathf.Atan2(dx,dy)*Mathf.Rad2Deg);
                edge=Mathf.Min(edge,Mathf.Min(r-112,(SectorAngle*.5f-a)*Mathf.Deg2Rad*r-1));
            }
            if(edge>0)pixels[y*size+x]=new Color32(255,255,255,(byte)(Mathf.Clamp01(edge)*255));
        }
        texture=new Texture2D(size,size,TextureFormat.RGBA32,false){wrapMode=TextureWrapMode.Clamp};
        texture.SetPixels32(pixels);texture.Apply(false,true);
        return Sprite.Create(texture,new Rect(0,0,size,size),new Vector2(.5f,.5f),100,0,SpriteMeshType.FullRect);
    }
    Text WheelText(string value,Vector2 pos,Vector2 size,int fontSize,Font font){
        var txt=WheelRect(value,wheelCanvas.transform,size,pos).gameObject.AddComponent<Text>();
        txt.font=font;txt.fontSize=fontSize;txt.alignment=TextAnchor.MiddleCenter;
        txt.horizontalOverflow=HorizontalWrapMode.Overflow;txt.verticalOverflow=VerticalWrapMode.Overflow;
        txt.color=ivory;txt.text=value;txt.raycastTarget=false;return txt;
    }
    void CreateWheel(){
        var go=new GameObject("Weapon wheel",typeof(RectTransform),typeof(Canvas),typeof(CanvasScaler));
        go.transform.SetParent(transform,false);
        go.layer=5;wheelCanvas=go.GetComponent<Canvas>();wheelCanvas.renderMode=RenderMode.ScreenSpaceOverlay;
        wheelCanvas.sortingOrder=100;
        var scaler=go.GetComponent<CanvasScaler>();scaler.uiScaleMode=CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution=new Vector2(1440,810);scaler.screenMatchMode=CanvasScaler.ScreenMatchMode.Expand;
        wedgeSprite=WheelSprite(WheelSize,false,out wedgeTexture);hubSprite=WheelSprite(218,true,out hubTexture);
        int n=StreetArsenal.Names.Length;
        wheelWedges=new Image[n];wheelLabels=new Text[n];
        for(int i=0;i<n;i++){
            float angle=i*SectorAngle;
            var wedge=WheelRect("Sector",go.transform,Vector2.one*WheelSize,Vector2.zero);
            wedge.localRotation=Quaternion.Euler(0,0,-angle);
            var image=wedge.gameObject.AddComponent<Image>();image.raycastTarget=false;image.sprite=wedgeSprite;wheelWedges[i]=image;
        }
        for(int i=0;i<n;i++){
            float a=i*SectorAngle*Mathf.Deg2Rad;
            wheelLabels[i]=WheelText(StreetArsenal.Short[i],new Vector2(Mathf.Sin(a),Mathf.Cos(a))*183,new Vector2(108,32),20,display);
        }
        var hub=WheelRect("Hub",go.transform,Vector2.one*218,Vector2.zero).gameObject.AddComponent<Image>();
        hub.sprite=hubSprite;hub.color=ink;hub.raycastTarget=false;
        wheelCenter=WheelText("Selection",Vector2.zero,new Vector2(216,42),23,display);
        wheelHint=WheelText("Release to equip",Vector2.down*278,new Vector2(340,28),16,body);
    }
    void UpdateWheel(){
        bool show=session.Foot && session.Foot.WheelOpen && !session.Car.Paused && !session.Car.MapOpen;
        if(!show){if(wheelCanvas)wheelCanvas.gameObject.SetActive(false);return;}
        if(!wheelCanvas)CreateWheel();
        wheelCanvas.gameObject.SetActive(true);
        int choice=(int)session.Foot.Highlighted;
        if(choice!=lastChoice){
            session.Feel.Play(CityFeel.Cue.Navigate);
            for(int i=0;i<wheelWedges.Length;i++){
                wheelWedges[i].color=i==choice?gold:new Color(.035f,.072f,.11f,.94f);
                wheelLabels[i].color=i==choice?ink:ivory;
            }
            wheelCenter.text=StreetArsenal.Names[choice];lastChoice=choice;
        }
        wheelCenter.rectTransform.localScale=Vector3.one*(1+session.Feel.UiPulse);
        wheelHint.text=session.Car.PadActive?"Release LB to equip":"Release Tab to equip";
    }
    void DisposeWheel(){
        if(wedgeSprite)Destroy(wedgeSprite);if(hubSprite)Destroy(hubSprite);
        if(wedgeTexture)Destroy(wedgeTexture);if(hubTexture)Destroy(hubTexture);
    }
}
