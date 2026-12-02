using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

public sealed partial class DriverCareer
{
    internal const float SheetWidth=576;
    RectTransform menuRoot;
    RawImage sheetGlass;
    readonly List<GameObject> menuChildren=new();
    readonly List<(RectTransform box,Action action)> buttons=new();
    string menuStamp="";
    int reportPage,padRow;
    static readonly Color print=GlassPanel.Paper, mutedPrint=new(.82f,.86f,.87f),
        greenInk=GlassPanel.Seafoam, rule=new(.69f,.81f,.85f,.30f);

    RectTransform PositionRow(GameObject go,float x,float y,float w,float h){
        menuChildren.Add(go);var rt=(RectTransform)go.transform;rt.SetParent(menuRoot,false);
        rt.anchorMin=rt.anchorMax=rt.pivot=new Vector2(0,1);float fraction=SheetWidth/640f;rt.anchoredPosition=new Vector2(x*fraction,-y);rt.sizeDelta=new Vector2(w*fraction,h);return rt;
    }
    Text MenuText(string value,float x,float y,float w,float h,int size,Color color,bool heading=false,bool right=false){
        var go=new GameObject("Text",typeof(RectTransform),typeof(Text));go.layer=5;
        PositionRow(go,x,y,w,h);var label=go.GetComponent<Text>();
        label.font=Resources.Load<Font>(heading?"Display":"Interface");label.fontSize=size;label.color=color;label.text=value;
        label.alignment=right?TextAnchor.MiddleRight:TextAnchor.MiddleLeft;label.raycastTarget=false;
        label.supportRichText=false;label.resizeTextForBestFit=true;
        label.resizeTextMinSize=Mathf.Min(size,13);label.resizeTextMaxSize=size;
        label.horizontalOverflow=HorizontalWrapMode.Wrap;return label;
    }
    void Rule(float y){
        var go=new GameObject("Rule",typeof(RectTransform),typeof(Image));go.layer=5;
        PositionRow(go,36,y,568,1);var img=go.GetComponent<Image>();img.color=rule;img.raycastTarget=false;
    }
    void HitArea(string name,float x,float y,float w,float h,Action action){
        var go=new GameObject(name,typeof(RectTransform));go.layer=5;
        buttons.Add((PositionRow(go,x,y,w,h),action));
    }
    void Link(string label,float x,float y,float w,Action action,bool right=false,string key=null){
        var text=MenuText(label,x+12,y,w-24,44,18,greenInk,false,right);
        float fit=Mathf.Min(w,text.preferredWidth/(SheetWidth/640f)+24);
        HitArea(key??label,right?x+w-fit:x,y,fit,44,action);
    }
    void MenuClick(){
        if(!menuRoot||!dashboard.enabled||!menuRoot.gameObject.activeInHierarchy||(!Application.isFocused&&DriveSmoke.CheckPad==null)||BoroughPad.Blocked)return;
        if(BoroughPad.Active){
            if(BoroughPad.Back){if(!ReportOpen){if(history)history=false;else board=false;}BoroughPad.Consume();return;}
            int move=BoroughPad.Step.x!=0?BoroughPad.Step.x:-BoroughPad.Step.y;
            if(buttons.Count>0){
                padRow=(Mathf.Clamp(padRow,0,buttons.Count-1)+move+buttons.Count)%buttons.Count;
                if(move!=0)padMoved=true;
                PaintSelection();
                if(BoroughPad.Confirm){BoroughPad.Consume();buttons[padRow].action();return;}
            }
        }
        var mouse=Mouse.current;if(mouse==null||!mouse.leftButton.wasPressedThisFrame)return;
        foreach(var b in buttons)if(RectTransformUtility.RectangleContainsScreenPoint(b.box,mouse.position.ReadValue())){
            b.action();return;
        }
    }
    void DrawCareerMenu(){
        if(!menuRoot){
            var go=new GameObject("Dispatch sheet",typeof(RectTransform),typeof(RawImage));go.layer=5;
            menuRoot=(RectTransform)go.transform;menuRoot.SetParent(dashboard.transform,false);
            menuRoot.anchorMin=Vector2.zero;menuRoot.anchorMax=Vector2.up;menuRoot.pivot=Vector2.up;menuRoot.sizeDelta=new Vector2(SheetWidth,0);
            sheetGlass=go.GetComponent<RawImage>();sheetGlass.raycastTarget=false;
        }
        if(!board&&!ReportOpen){menuRoot.gameObject.SetActive(false);menuStamp="";padRow=0;padMoved=false;return;}
        menuRoot.gameObject.SetActive(true);
        sheetGlass.texture=session.GraphicsOptions.CareerBackdrop;
        sheetGlass.color=sheetGlass.texture?Color.white:GlassPanel.Harbor;
        var a=Mine;float bottom=menuRoot.rect.height;
        string stamp=string.Join("|",shift.campaign,shift.closed,history,shift.day,(int)shift.minutes,a.balance,a.messageSerial,
            shift.Case(LocalKey).state,a.jobs.Count,a.offers.Count,ItemIds(a.offers),ItemIds(a.jobs),reportPage,focusedJob,compactHud,Mathf.RoundToInt(bottom),BoroughPad.Active);
        if(stamp==menuStamp)return;
        bool report=shift.closed||history;
        string restore=menuStamp!=""&&lastPageWasReport==report&&padRow<buttons.Count?buttons[padRow].box.name:null;
        // Let arriving offers take initial focus until the driver chooses another action.
        if(!padMoved&&restore!=null&&!restore.StartsWith("Offer ",StringComparison.Ordinal))restore=null;
        if(restore==null){padRow=0;padMoved=false;}
        lastPageWasReport=report;menuStamp=stamp;
        foreach(var go in menuChildren){go.SetActive(false);Destroy(go);}menuChildren.Clear();buttons.Clear();
        MenuText(BoroughPad.Active?"↕  Choose   ·   "+BoroughPad.South+"  Select":ModeName(Mode).ToUpperInvariant(),36,27,240,25,17,greenInk,true);
        MenuText(report?(shift.closed?"5:00 AM   /   SHIFT CLOSED":"PREVIOUS SHIFT"):$"DAY {shift.day}   /   {ClockText(shift.minutes)}",278,27,326,25,16,mutedPrint,false,true);
        MenuText(report?"End of day":"Dispatch",34,54,568,88,54,print,true);
        if(report){DrawReport(a,bottom);RestoreSelection(restore);return;}
        MenuText($"Balance  {CareerAccount.Cash(a.balance)}      Recent rating  {a.Rating:0.0} / 5"+(shift.campaign?"      "+CareerEconomy.TierNames[a.Tier]:""),36,137,568,34,19,print);
        float row=202;
        for(int i=0;i<a.offers.Count&&i<3;i++){
            var j=a.offers[i];int index=j.id;Rule(row);
            string kind=j.ride?"RIDE   /   "+(j.customer==2?"HIGHER TIP":"BUDGET FARE")+"   /   "+
                (j.preference==2?"REQUESTED CURB":j.preference==0?"PUNCTUALITY":"COMFORT"):"DELIVERY";
            MenuText(kind,36,row+7,425,24,15,greenInk,true);
            MenuText(CareerAccount.Cash(j.baseCents)+" base",452,row+6,152,27,17,print,false,true);
            MenuText(j.pickup.name+"  →  "+j.drop.name,36,row+32,568,57,24,print,true);
            MenuText("ETA "+Seconds(j.estimate)+"   ·   Due "+ClockText(shift.minutes+j.estimate*.5f)+(shift.minutes+j.estimate*.5f>=1740?"   ·   Crosses closing":""),36,row+92,441,25,16,mutedPrint);
            offerLabels??=new Text[3];
            offerLabels[i]=MenuText(BoroughPad.Active?"Accept":"Accept  ["+(i+1)+"]",474,row+90,130,28,17,greenInk,false,true);
            HitArea("Offer "+index,22,row+2,596,123,()=>AcceptMenuOffer(index));row+=129;
        }
        if(a.offers.Count==0&&a.jobs.Count==0){
            MenuText(shift.Case(LocalKey).state>=CareerHeat.Pursuit?"Dispatch resumes when police clear you.":"No offers available in this area.",36,row,568,48,20,mutedPrint);row+=54;
        }
        for(int i=0;i<a.jobs.Count;i++){
            var j=a.jobs[i];int index=j.id;Rule(row);
            MenuText((i==focusedJob?"Current route":"Route here")+"   ·   "+DeadlineText(j.estimate-j.Eligible),36,row+4,568,24,16,greenInk);
            MenuText(j.Target.name,36,row+28,568,32,22,print,true);
            HitArea("Job "+index,22,row+2,596,61,()=>RouteMenuJob(index));row+=66;
        }
        MenuText(shift.minutes>=1710?"Closing at 5:00 AM. Unfinished jobs resume at 9:00 AM.":a.message,36,row+8,568,Mathf.Clamp(bottom-row-86,0,58),17,mutedPrint);
        Rule(bottom-73);
        if(shift.Case(LocalKey).state>=CareerHeat.Pursuit)Link("Surrender when stopped",36,bottom-114,285,()=>Act("surrender"));
        Link((compactHud?"Expand HUD":"Minimize HUD")+(BoroughPad.Active?"":"  [F2]"),36,bottom-61,185,ToggleHud,key:"HUD size");
        if(!string.IsNullOrEmpty(a.priorReport))Link("Previous report",229,bottom-61,152,()=>{history=true;reportPage=0;});
        Link(BoroughPad.Active?BoroughPad.East+"  Return to street":"Return to street  [J]",402,bottom-61,202,()=>board=false,true,"Street");
        RestoreSelection(restore);
    }
    void DrawReport(CareerAccount a,float bottom){
        string[] lines=a.priorReport.Split(new[]{'\n'},StringSplitOptions.RemoveEmptyEntries);
        if(lines.Length<3)MenuText("Your first report will be ready at 5:00 AM.",36,152,568,60,20,mutedPrint);
        else{
            MenuText(lines[0],36,145,568,30,17,greenInk);
            MenuText(lines[2],36,185,568,66,30,print,true);
            var totals=lines[1].Split(new[]{"     "},StringSplitOptions.RemoveEmptyEntries);
            for(int i=0;i<totals.Length;i++)MenuText(totals[i],36+(i%3)*190,251+(i/3)*29,187,28,17,mutedPrint);
            int count=Mathf.Max(0,lines.Length-4);reportPage=Mathf.Clamp(reportPage,0,Mathf.Max(0,(count-1)/5));
            float y=332;
            for(int i=0;i<5&&reportPage*5+i<count;i++){
                Rule(y);MenuText(lines[3+reportPage*5+i],36,y+2,568,53,17,print);y+=58;
            }
            MenuText(lines[lines.Length-1],36,y+4,568,56,18,greenInk);
            if(reportPage>0)Link("Previous entries",36,bottom-122,210,()=>reportPage--);
            if((reportPage+1)*5<count)Link("More entries",402,bottom-122,202,()=>reportPage++,true);
        }
        Rule(bottom-73);
        if(!shift.closed)Link("Back to dispatch",36,bottom-61,260,()=>history=false);
        else if(Guest)MenuText("Waiting for the host to start the morning.",36,bottom-61,568,44,18,greenInk);
        else{
            Link("Start next day   →   9:00 AM",36,bottom-61,335,()=>Act("morning"));
            Link("Explore instead",390,bottom-61,214,()=>SetMissionMode(false),true);
        }
    }

    RectTransform selection;
    Text[] offerLabels;
    bool padMoved,lastPageWasReport;
    static Sprite selectionSprite;

    // There are at most three displayed offers and two active jobs.
    static string ItemIds(List<CareerJob> items){
        return (items.Count>0?items[0].id.ToString():"")+"|"+(items.Count>1?items[1].id.ToString():"")+"|"+(items.Count>2?items[2].id.ToString():"");
    }
    void AcceptMenuOffer(int id){
        foreach(var offer in Mine.offers)if(offer.id==id){Act("accept",id);board=false;return;}
    }
    void RouteMenuJob(int id){
        for(int i=0;i<Mine.jobs.Count;i++)if(Mine.jobs[i].id==id){focusedJob=i;routeJob=-1;board=false;return;}
    }
    void RestoreSelection(string key){
        if(key!=null){
            bool found=false;
            for(int i=0;i<buttons.Count;i++)if(buttons[i].box.name==key){padRow=i;found=true;break;}
            if(!found&&key.StartsWith("Offer ",StringComparison.Ordinal)){
                padRow=Mathf.Min(padRow,Mathf.Max(0,Mathf.Min(3,Mine.offers.Count)-1));
            }
        }
        padRow=Mathf.Clamp(padRow,0,Mathf.Max(0,buttons.Count-1));
        PaintSelection();
    }
    void PaintSelection(){
        bool visible=BoroughPad.Active&&buttons.Count>0;
        if(visible){
            if(!selection)CreateSelection();
            var box=buttons[padRow].box;
            selection.anchoredPosition=box.anchoredPosition;selection.sizeDelta=box.sizeDelta;
        }
        if(selection)selection.gameObject.SetActive(visible);
        if(offerLabels==null)return;
        for(int i=0;i<offerLabels.Length;i++){
            var label=offerLabels[i];if(!label)continue;
            bool active=visible&&padRow==i;
            label.color=active?GlassPanel.Gold:greenInk;
            label.fontStyle=active?FontStyle.Bold:FontStyle.Normal;
        }
    }
    void CreateSelection(){
        var surface=new GameObject("Controller focus",typeof(RectTransform),typeof(Image));
        surface.layer=5;selection=(RectTransform)surface.transform;selection.SetParent(menuRoot,false);
        selection.anchorMin=selection.anchorMax=selection.pivot=Vector2.up;
        selection.SetAsFirstSibling();
        var fill=surface.GetComponent<Image>();fill.raycastTarget=false;
        fill.color=new Color(.18f,.49f,.61f,.72f);fill.sprite=RoundedSelection();fill.type=Image.Type.Sliced;
        var mark=new GameObject("Selected edge",typeof(RectTransform),typeof(Image));
        mark.layer=5;var edge=(RectTransform)mark.transform;edge.SetParent(selection,false);
        edge.anchorMin=Vector2.zero;edge.anchorMax=Vector2.up;edge.pivot=new Vector2(0,.5f);
        edge.anchoredPosition=new Vector2(4,0);edge.sizeDelta=new Vector2(4,-16);
        var gold=mark.GetComponent<Image>();gold.raycastTarget=false;gold.color=GlassPanel.Gold;
    }
    static Sprite RoundedSelection(){
        if(selectionSprite)return selectionSprite;
        const int size=24,radius=7;
        var texture=new Texture2D(size,size,TextureFormat.RGBA32,false){name="Dispatch focus corners",wrapMode=TextureWrapMode.Clamp};
        var pixels=new Color32[size*size];
        for(int y=0;y<size;y++)for(int x=0;x<size;x++){
            float dx=Mathf.Max(0,Mathf.Abs(x+.5f-size*.5f)-(size*.5f-radius));
            float dy=Mathf.Max(0,Mathf.Abs(y+.5f-size*.5f)-(size*.5f-radius));
            pixels[y*size+x]=new Color(1,1,1,Mathf.Clamp01(radius+.5f-Mathf.Sqrt(dx*dx+dy*dy)));
        }
        texture.SetPixels32(pixels);texture.Apply(false,true);
        selectionSprite=Sprite.Create(texture,new Rect(0,0,size,size),new Vector2(.5f,.5f),100,0,SpriteMeshType.FullRect,Vector4.one*radius);
        return selectionSprite;
    }
}
