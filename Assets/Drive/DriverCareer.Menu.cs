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
    enum BankScreen { Today,History,PastDay,Receipt,Report }
    bool bankApp;
    BankScreen bankScreen,receiptBack,reportBack;
    int bankPage,historyPage,pastDay,pendingAccept;
    CareerEntry bankReceipt;
    string returnFocus;
    float glanceUntil,pendingUntil,nextPageScroll;
    int lastPhoneHealth=-1;
    float lastPhoneCondition=-1;
    CareerHeat lastPhoneHeat;
    bool lastPhoneRiderScared;
    internal string PhoneApp=>!board?"street":bankApp?"bank":"jobs";
    internal string PhonePage=>ReportOpen?"End of day":!bankApp?"Jobs":bankScreen.ToString();
    internal string PhoneFocus=>board&&padRow<buttons.Count?buttons[padRow].box.name:"";
    internal bool GlanceOpen=>Time.unscaledTime<glanceUntil;
    void OpenPhone(bool force=false)
    {
        if(session.Foot.Mode==DriverMode.Flying||!force&&!GlanceOpen&&
            session.Foot.Mode==DriverMode.Driving&&session.Car.Speed>2&&shift.Case(LocalKey).state<CareerHeat.Pursuit)
        {
            glanceUntil=Time.unscaledTime+5;
            return;
        }
        EnsureMap();
        Act("board");
        board=true;bankApp=false;bankScreen=BankScreen.Today;
        glanceUntil=0;menuStamp="";returnFocus=null;
    }
    void ClosePhone()
    {
        board=false;pendingAccept=0;menuStamp="";
        if(Guest&&bankApp){Act("bank",-1);ClearGuestBank();}
        bankApp=false;
    }
    void UpdatePhoneInterruptions()
    {
        int health=session.Foot.Health;
        float condition=session.Car.Condition;
        var heat=VisiblePolice()?.state??CareerHeat.Clear;
        bool scared=Following()?.scared==true;
        if(board&&(lastPhoneHealth>=0&&health<lastPhoneHealth||lastPhoneCondition>=0&&condition<lastPhoneCondition||
            heat!=lastPhoneHeat&&(heat==CareerHeat.Signal||heat==CareerHeat.Pursuit||heat==CareerHeat.Backup)||scared&&!lastPhoneRiderScared))
            ClosePhone();
        lastPhoneHealth=health;lastPhoneCondition=condition;lastPhoneHeat=heat;lastPhoneRiderScared=scared;
        if(pendingAccept!=0&&Time.unscaledTime>=pendingUntil)
        {
            pendingAccept=0;
            menuStamp="";
        }
    }
    void SwitchApp(bool bank)
    {
        if(bankApp==bank)return;
        if(Guest){ClearGuestBank();if(!bank)Act("bank",-1);}
        bankApp=bank;bankScreen=BankScreen.Today;bankPage=0;returnFocus=null;menuStamp="";nextBankRequest=0;
    }
    void BankBack()
    {
        switch(bankScreen)
        {
            case BankScreen.Receipt:
                bankScreen=receiptBack;returnFocus=receiptFocus;break;
            case BankScreen.Report:
                bankScreen=reportBack;returnFocus="Previous report";break;
            case BankScreen.PastDay:
                bankScreen=BankScreen.History;bankPage=historyPage;returnFocus="Day "+pastDay;break;
            case BankScreen.History:
                bankScreen=BankScreen.Today;bankPage=0;returnFocus="History";break;
            default:
                ClosePhone();break;
        }
        nextBankRequest=0;menuStamp="";
    }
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
        label.resizeTextMinSize=Mathf.Min(size,15);label.resizeTextMaxSize=size;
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
    void MenuClick()
    {
        if(!menuRoot||!dashboard.enabled||!menuRoot.gameObject.activeInHierarchy||
            (!Application.isFocused&&DriveSmoke.CheckPad==null)||BoroughPad.Blocked)return;
        var keys=Keyboard.current;
        var pad=BoroughPad.Device;
        if(BoroughPad.Back||keys?.escapeKey.wasPressedThisFrame==true||keys?.backspaceKey.wasPressedThisFrame==true)
        {
            if(!ReportOpen){if(bankApp)BankBack();else ClosePhone();}
            BoroughPad.Consume();return;
        }
        if(!ReportOpen&&(keys?.qKey.wasPressedThisFrame==true||keys?.eKey.wasPressedThisFrame==true||
            pad?.leftShoulder.wasPressedThisFrame==true||pad?.rightShoulder.wasPressedThisFrame==true))
        {
            if(pendingAccept==0)SwitchApp(!bankApp);
            BoroughPad.Consume();return;
        }
        int move=-BoroughPad.Step.y;
        if(move==0&&BoroughPad.Step.x>0)move=1;
        if(keys!=null)
        {
            if(keys.upArrowKey.wasPressedThisFrame||keys.wKey.wasPressedThisFrame||keys.leftArrowKey.wasPressedThisFrame||keys.aKey.wasPressedThisFrame)move=-1;
            if(keys.downArrowKey.wasPressedThisFrame||keys.sKey.wasPressedThisFrame||keys.rightArrowKey.wasPressedThisFrame||keys.dKey.wasPressedThisFrame)move=1;
        }
        if(buttons.Count>0)
        {
            if(move!=0){padRow=(Mathf.Clamp(padRow,0,buttons.Count-1)+move+buttons.Count)%buttons.Count;PaintSelection();}
            if(BoroughPad.Confirm||keys?.enterKey.wasPressedThisFrame==true||keys?.numpadEnterKey.wasPressedThisFrame==true)
            {
                BoroughPad.Consume();buttons[padRow].action();return;
            }
        }
        var mouse=Mouse.current;
        if((ReportOpen||bankApp)&&Time.unscaledTime>=nextPageScroll)
        {
            float scroll=mouse?.scroll.ReadValue().y??0;
            float stick=pad?.rightStick.ReadValue().y??0;
            int pages=Mathf.Abs(stick)>.55f?-System.Math.Sign(stick):-System.Math.Sign(scroll);
            if(pages!=0){ChangePhonePage(pages);nextPageScroll=Time.unscaledTime+.25f;}
        }
        if(mouse==null||!mouse.leftButton.wasPressedThisFrame)return;
        for(int index=0;index<buttons.Count;index++)
            if(RectTransformUtility.RectangleContainsScreenPoint(buttons[index].box,mouse.position.ReadValue()))
            {
                padRow=index;PaintSelection();buttons[index].action();return;
            }
    }
    int bankPageCount,reportPageCount;
    string receiptFocus;
    void ChangePhonePage(int direction)
    {
        if(ReportOpen||bankScreen==BankScreen.Report)reportPage=Mathf.Clamp(reportPage+direction,0,reportPageCount);
        else if(bankScreen!=BankScreen.Receipt)
        {
            bankPage=Mathf.Clamp(bankPage+direction,0,bankPageCount);
            nextBankRequest=0;
        }
    }
    void DrawCareerMenu()
    {
        if(!menuRoot)
        {
            var go=new GameObject("Career phone",typeof(RectTransform),typeof(RawImage));go.layer=5;
            menuRoot=(RectTransform)go.transform;menuRoot.SetParent(dashboard.transform,false);
            menuRoot.anchorMin=Vector2.zero;menuRoot.anchorMax=Vector2.up;menuRoot.pivot=Vector2.up;menuRoot.sizeDelta=new Vector2(SheetWidth,0);
            sheetGlass=go.GetComponent<RawImage>();sheetGlass.raycastTarget=false;
        }
        if(!board&&!ReportOpen){menuRoot.gameObject.SetActive(false);menuStamp="";padRow=0;return;}
        menuRoot.gameObject.SetActive(true);
        sheetGlass.texture=session.GraphicsOptions.CareerBackdrop;
        sheetGlass.color=sheetGlass.texture?Color.white:GlassPanel.Harbor;
        var a=Mine;
        var police=shift.Case(LocalKey).state;
        var bank=bankApp&&!ReportOpen&&bankScreen!=BankScreen.Report&&bankScreen!=BankScreen.Receipt?
            BankPage(a,bankScreen==BankScreen.History?0:bankScreen==BankScreen.PastDay?pastDay:shift.day,bankPage):null;
        string stamp=string.Join("|",shift.campaign,shift.closed,shift.day,(int)shift.minutes,a.balance,a.messageSerial,
            a.Tier,a.reputation,police,bankApp,bankScreen,bankPage,pastDay,bank?.count,reportPage,pendingAccept,
            ItemIds(a.offers),ItemIds(a.jobs),focusedJob,BoroughPad.Active,Mathf.RoundToInt(menuRoot.rect.height));
        if(stamp==menuStamp){RefreshOfferTimers();return;}
        string restore=returnFocus??(menuStamp!=""&&padRow<buttons.Count?buttons[padRow].box.name:null);
        returnFocus=null;
        if(restore==null)padRow=0;
        menuStamp=stamp;
        foreach(var go in menuChildren){go.SetActive(false);Destroy(go);}
        menuChildren.Clear();buttons.Clear();Array.Clear(offerTimers,0,offerTimers.Length);
        float bottom=menuRoot.rect.height;
        MenuText($"DAY {shift.day}   ·   {ClockText(shift.minutes)}",36,24,220,31,17,greenInk,true);
        MenuText(CareerAccount.Cash(a.balance),248,24,130,31,17,print,false,true);
        MenuText(police==CareerHeat.Clear?"POLICE CLEAR":police.ToString().ToUpperInvariant(),386,24,218,31,16,
            police==CareerHeat.Clear?mutedPrint:GlassPanel.Gold,false,true);
        Rule(63);
        MenuText(ReportOpen?"End of day":bankApp?"Bank":"Jobs",34,72,568,70,47,print,true);
        MenuText($"{CareerEconomy.TierNames[a.Tier]}   ·   {a.reputation} rep   ·   {a.Rating:0.0} / 5",36,144,568,29,18,mutedPrint);
        if(ReportOpen)DrawReport(a,bottom);
        else
        {
            if(bankApp)DrawBank(a,bank,bottom);
            else DrawJobs(a,police,bottom);
            DrawPhoneDock(a,bottom);
        }
        RestoreSelection(restore);
        RefreshOfferTimers();
    }
    readonly Text[] offerTimers=new Text[3];
    readonly int[] shownOfferSeconds={-1,-1,-1};
    void RefreshOfferTimers()
    {
        var offers=Mine.offers;
        for(int index=0;index<offers.Count&&index<offerTimers.Length;index++)
        {
            var label=offerTimers[index];if(!label)continue;
            int left=Mathf.CeilToInt(Mathf.Max(0,offers[index].expiresAt-OfferClock));
            if(left==shownOfferSeconds[index]&&label.text.Length>0)continue;
            shownOfferSeconds[index]=left;
            label.text=left>0?Seconds(left)+" to accept":"Refreshing…";
        }
    }
    void DrawJobs(CareerAccount a,CareerHeat police,float bottom)
    {
        float y=184;
        if(police>=CareerHeat.Pursuit)
        {
            MenuText("Offers resume when police clear you.",36,y,568,46,19,mutedPrint);
            Link("Surrender when stopped",32,y+51,430,()=>Act("surrender"));
            y+=108;
        }
        else for(int i=0;i<a.offers.Count&&i<3;i++)
        {
            var j=a.offers[i];int id=j.id;Rule(y);
            MenuText(j.Kind.ToUpperInvariant(),36,y+4,392,21,15,greenInk,true);
            MenuText(CareerAccount.Cash(j.baseCents)+" base",438,y+4,166,21,17,print,false,true);
            MenuText(j.pickup.name+"  →  "+j.drop.name,36,y+26,568,49,22,print,true);
            MenuText("ETA "+Seconds(j.estimate),36,y+76,200,22,16,mutedPrint);
            offerTimers[i]=MenuText("",237,y+76,185,22,15,mutedPrint);
            MenuText(pendingAccept==id?"Sending…":BoroughPad.Active?"Accept":"Accept  ["+(i+1)+"]",
                426,y+73,178,27,17,greenInk,false,true);
            HitArea("Offer "+j.offerSlot,22,y+1,596,100,()=>AcceptMenuOffer(id));
            y+=104;
        }
        if(a.offers.Count==0&&police<CareerHeat.Pursuit)
        {
            string empty=LocalJobs(a)>0?"Finish an active job to open more offers.":
                AllowsPackages(a)&&streets.packages.Count==0?"No mapped parcel pickup is reachable here.":
                "No reachable offers in this area.";
            MenuText(empty,36,y,568,42,17,mutedPrint);y+=44;
        }
        foreach(var j in a.jobs)
        {
            if(j.district!=session.Location.id)continue;
            int id=j.id;Rule(y);
            string marker=j.StopSymbol+(j.aboard?" Drop-off":" Pickup");
            string cargo=!j.ride&&j.aboard?$"   ·   Cargo {Mathf.RoundToInt(j.Condition)}%":"";
            MenuText(marker+"   ·   "+j.Kind+cargo,36,y+2,418,20,15,StopColor(j));
            MenuText(Seconds(j.estimate-j.Eligible),458,y+3,146,20,16,mutedPrint,false,true);
            MenuText(j.Target.name,36,y+21,568,25,18,print);
            HitArea("Job "+id,22,y+1,596,46,()=>RouteMenuJob(id));
            y+=48;
        }
        string alert=shift.minutes>=1710?"Closing at 5:00 AM. Jobs resume at 9:00 AM.":a.message;
        if(string.IsNullOrEmpty(alert)&&a.offers.Count>0&&AllowsPackages(a)&&(streets.packages.Count==0||streets.homes.Count==0))
            alert="No reachable parcel pickup and delivery pair is mapped here.";
        MenuText(alert,36,y+3,568,Mathf.Max(0,Mathf.Min(48,bottom-y-120)),16,mutedPrint);
    }
    void DrawPhoneDock(CareerAccount a,float bottom)
    {
        Rule(bottom-101);
        MenuText(BoroughPad.Active?BoroughPad.LB+" / "+BoroughPad.RB+"  Apps":"Q / E   Apps",36,bottom-97,250,28,15,mutedPrint);
        Link(BoroughPad.Active?BoroughPad.East+"  Back":"Esc   Back",444,bottom-102,160,
            ()=>{if(bankApp)BankBack();else ClosePhone();},true,"Back");
        MenuText(bankApp?"Jobs":"●  Jobs",48,bottom-65,173,44,20,bankApp?mutedPrint:greenInk,true);
        HitArea("Jobs app",36,bottom-65,178,44,()=>SwitchApp(false));
        MenuText(bankApp?"●  Bank":"Bank",229,bottom-65,173,44,20,bankApp?greenInk:mutedPrint,true);
        HitArea("Bank app",217,bottom-65,178,44,()=>SwitchApp(true));
        if(shift.campaign&&a.Tier<2)
            MenuText(a.Tier==0?"Packages · Courier":"Rides · Driver",403,bottom-65,201,44,16,mutedPrint,false,true);
    }
    void DrawBank(CareerAccount a,BankPageData page,float bottom)
    {
        if(bankScreen==BankScreen.Report){DrawReport(a,bottom-56);return;}
        if(bankScreen==BankScreen.Receipt)
        {
            var e=bankReceipt;
            MenuText(e.category+"   ·   DAY "+e.day+"   ·   "+EntryTime(e),36,182,568,34,17,greenInk);
            MenuText(e.label,36,223,568,58,28,print,true);
            MenuText(e.reason,36,293,568,58,19,mutedPrint);
            MenuText($"Base {CareerAccount.Cash(e.basePay)}   ·   Speed {CareerAccount.Cash(e.bonus)}   ·   Tip {CareerAccount.Cash(e.tip)}",
                36,375,568,49,17,print);
            if(e.fine>0)MenuText("Charge "+CareerAccount.Cash(-e.fine),36,435,568,38,17,print);
            MenuText("Net  "+CareerAccount.Cash(e.Net),36,493,568,52,28,greenInk,true);
            return;
        }
        string title=bankScreen==BankScreen.History?"Day history":bankScreen==BankScreen.PastDay?"Day "+pastDay:"Today";
        MenuText(title,36,182,240,43,24,print,true);
        if(bankScreen!=BankScreen.History)Link("History",376,182,228,()=>{bankScreen=BankScreen.History;bankPage=0;nextBankRequest=0;menuStamp="";},true,"History");
        if(page==null){MenuText("Loading transactions…",36,237,568,55,18,mutedPrint);return;}
        bankPageCount=Mathf.Max(0,(page.count-1)/BankPageSize);
        if(page.count==0)MenuText(bankScreen==BankScreen.PastDay?"Itemized receipts are retained for seven days.":
            bankScreen==BankScreen.History?"Day totals appear after the first shift closes.":"No transactions today.",36,237,568,55,18,mutedPrint);
        float y=237;
        foreach(var e in page.lines)
        {
            Rule(y);
            string key="Receipt "+e.day+"-"+e.minutes+"-"+e.job+"-"+e.category;
            MenuText(EntryTime(e)+"   ·   "+e.category,36,y+1,390,21,15,mutedPrint);
            MenuText(e.label,36,y+24,390,29,18,print);
            MenuText(CareerAccount.Cash(e.Net),436,y+8,168,43,19,greenInk,false,true);
            HitArea(key,22,y+1,596,55,()=>{receiptBack=bankScreen;receiptFocus=key;bankReceipt=e;bankScreen=BankScreen.Receipt;menuStamp="";});
            y+=60;
        }
        foreach(var day in page.totals)
        {
            Rule(y);
            MenuText($"Day {day.day}   ·   Closing {CareerAccount.Cash(day.closing)}",36,y+3,403,50,18,print);
            MenuText(CareerAccount.Cash(day.net),443,y+3,161,50,19,greenInk,false,true);
            HitArea("Day "+day.day,22,y+1,596,55,()=>{historyPage=bankPage;pastDay=day.day;bankPage=0;bankScreen=BankScreen.PastDay;nextBankRequest=0;menuStamp="";});
            y+=60;
        }
        if(bankPage>0)Link("Newer",36,y+8,130,()=>ChangePhonePage(-1));
        if(bankPage<bankPageCount)Link("Older",462,y+8,142,()=>ChangePhonePage(1),true);
        if(!string.IsNullOrEmpty(a.priorReport))
            Link("Previous report",336,bottom-157,268,()=>{reportBack=bankScreen;bankScreen=BankScreen.Report;reportPage=0;menuStamp="";},true,"Previous report");
    }
    static string EntryTime(CareerEntry e)=>e.minutes<0?"Time unavailable":ClockText(e.minutes);
    void DrawReport(CareerAccount a,float bottom){
        string[] lines=a.priorReport.Split(new[]{'\n'},StringSplitOptions.RemoveEmptyEntries);
        if(lines.Length<3)MenuText("Your first report will be ready at 5:00 AM.",36,152,568,60,20,mutedPrint);
        else{
            MenuText(lines[0],36,145,568,30,17,greenInk);
            MenuText(lines[2],36,185,568,66,30,print,true);
            var totals=lines[1].Split(new[]{"     "},StringSplitOptions.RemoveEmptyEntries);
            for(int i=0;i<totals.Length;i++)MenuText(totals[i],36+(i%3)*190,251+(i/3)*29,187,28,17,mutedPrint);
            int count=Mathf.Max(0,lines.Length-4);reportPageCount=Mathf.Max(0,(count-1)/5);reportPage=Mathf.Clamp(reportPage,0,reportPageCount);
            float y=332;
            for(int i=0;i<5&&reportPage*5+i<count;i++){
                Rule(y);MenuText(lines[3+reportPage*5+i],36,y+2,568,53,17,print);y+=58;
            }
            MenuText(lines[lines.Length-1],36,y+4,568,56,18,greenInk);
            if(reportPage>0)Link("Previous entries",36,bottom-122,210,()=>reportPage--);
            if((reportPage+1)*5<count)Link("More entries",402,bottom-122,202,()=>reportPage++,true);
        }
        Rule(bottom-73);
        if(!shift.closed)return;
        if(Guest)MenuText("Waiting for the host to start the morning.",36,bottom-61,568,44,18,greenInk);
        else{
            Link("Start next day   →   9:00 AM",36,bottom-61,335,()=>Act("morning"));
            Link("Explore instead",390,bottom-61,214,()=>SetMissionMode(false),true);
        }
    }

    RectTransform selection;
    static Sprite selectionSprite;

    // Include live cargo and job stage without allocating UI objects every frame.
    static string ItemIds(List<CareerJob> items){
        var stamp=new System.Text.StringBuilder();
        foreach(var item in items)
            stamp.Append(item.id).Append('/').Append(item.aboard).Append('/').Append(Mathf.RoundToInt(item.Condition)).Append(';');
        return stamp.ToString();
    }
    void AcceptMenuOffer(int id){
        if(!board||bankApp||pendingAccept!=0)return;
        var offer=Mine.offers.Find(j=>j.id==id);
        if(offer==null||offer.expiresAt>0&&(OfferClock<offer.selectAfter||OfferClock>=offer.expiresAt))return;
        if(Guest){pendingAccept=id;pendingUntil=Time.unscaledTime+3;Act("accept",id);return;}
        Act("accept",id);
        if(Mine.jobs.Exists(job=>job.id==id))ClosePhone();
    }
    void RouteMenuJob(int id){
        FocusLocalJob(id);ClosePhone();
    }
    void FocusLocalJob(int id)
    {
        int index=Mine.jobs.FindIndex(job=>job.id==id&&job.district==session.Location.id);
        if(index>=0){focusedJob=index;routeJob=-1;}
    }
    void CycleLocalJobs()
    {
        var jobs=Mine.jobs;
        for(int offset=1;offset<jobs.Count;offset++)
        {
            int index=(focusedJob+offset)%jobs.Count;
            if(jobs[index].district!=session.Location.id)continue;
            focusedJob=index;routeJob=-1;return;
        }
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
        bool visible=buttons.Count>0;
        if(visible){
            if(!selection)CreateSelection();
            var box=buttons[padRow].box;
            selection.anchoredPosition=box.anchoredPosition;selection.sizeDelta=box.sizeDelta;
        }
        if(selection)selection.gameObject.SetActive(visible);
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
