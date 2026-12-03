using UnityEngine;

public partial class DriveHud
{
    internal const int DestinationsPerPage=5;
    bool travelOpen;
    int travelFirst,travelChoice;
    int TravelVisible=>Mathf.Min(DestinationsPerPage,LocationCatalog.All.Count-travelFirst);

    DriveTitle areaOverlay;
    AreaBuildJob areaBuild;

    AreaBuildJob CurrentAreaBuild=>areaBuild?areaBuild:areaBuild=session.GetComponent<AreaBuildJob>();
    bool ConfirmAreaExit(int action){
        var job=CurrentAreaBuild;
        if(!job||!job.Busy)return true;
        if(confirmAreaExit!=action){confirmAreaExit=action;return false;}
        job.Cancel();
        return true;
    }

    string AreaMenuStatus(){
        var job=CurrentAreaBuild;
        return !job?"":job.Busy?(job.Progress.AwaitingSave?"Pause to save":job.Progress.Percent+"%"):
            job.Unread?(job.Result!=null?"Area ready":"Build stopped"):"";
    }
    void DrawAreaJobNotice(){
        var job=CurrentAreaBuild;
        if(!job||!job.Busy&&!job.Unread)return;
        string message=job.Busy?(job.Progress.AwaitingSave?AreaBuildProgress.PauseToSave:job.Name+"  ·  "+job.Progress.Percent+"%"):
            job.Result!=null?job.Result.name+" saved  ·  World → Build activity":"Area build stopped  ·  World → Build activity";
        Box(width*.5f-220,53,440,30,ink);
        Label(width*.5f-214,53,428,30,message,16,ivory,false,TextAnchor.MiddleCenter);
    }
    void OpenAreaOverlay(DriveTitle.AreaView view){
        if(areaOverlay||!session.Ready)return;
        var panel=new GameObject("Area form");
        panel.transform.SetParent(transform,false);
        areaOverlay=panel.AddComponent<DriveTitle>();
        session.Car.AreaFormOpen=true;
        areaOverlay.InitializeAreaOverlay(session,this,view);
    }
    internal void AreaOverlayClosed(DriveTitle panel){
        if(!ReferenceEquals(areaOverlay,panel))return;
        areaOverlay=null;
        if(session.Car)session.Car.AreaFormOpen=false;
    }
    internal bool RequestAreaDestination(ulong key,out string reason){
        int destination=LocationCatalog.ByKey(key);
        reason="This area is no longer saved.";
        if(destination<0)return false;
        if(session.Link.IsGuest){reason="Only the host can switch districts. Your area is saved on this PC.";return false;}
        return RequestTravel(destination,out reason);
    }

    internal void TravelSuggested(int id){
        string message=id>=0?"Friend suggests "+LocationCatalog.All[id].name:"Friend suggested a district you haven't installed.";
        Say(message);arrivalName=message;arrivalUntil=Time.unscaledTime+4;
    }

    // Campaign is written for Downtown Frederick, so its host cannot travel; Free play and Sandbox can.
    bool CampaignHoldsTravel(){
        if(GetComponent<DriverCareer>()?.Mode!=CareerMode.Campaign)return false;
        Say(GetComponent<DriverCareer>().CampaignTravelNote);return true;
    }
    void OpenTravel(){
        if(CampaignHoldsTravel())return;
        var link=session.Link;
        ulong? preferred=link.IsHost?link.FriendChoice:link.IsGuest?link.TravelChoice:null;
        int id=preferred.HasValue?LocationCatalog.ByKey(preferred.Value):-1;
        travelOpen=true;noticeUntil=0;
        travelChoice=id>=0?id:session.MapId;
        travelFirst=travelChoice/DestinationsPerPage*DestinationsPerPage;
        selected=travelChoice-travelFirst;
        if(link.IsHost)link.TravelChoice=LocationCatalog.All[travelChoice].key;
    }

    void CloseTravel(){
        travelOpen=false;selected=4;
        if(session.Link.IsHost)session.Link.TravelChoice=null;
    }

    void PageTravel(int delta){
        int last=(LocationCatalog.All.Count-1)/DestinationsPerPage*DestinationsPerPage;
        int first=Mathf.Clamp(travelFirst+delta*DestinationsPerPage,0,last);
        if(first==travelFirst)return;
        travelFirst=first;selected=Mathf.Min(selected,TravelVisible-1);
        menuVoice.PlayOneShot(CityAssetSet.Current.navigate,.25f);
    }

    void ActivateTravel(int row){
        var link=session.Link;
        if(row<TravelVisible){
            travelChoice=travelFirst+row;
            if(link.IsHost)link.TravelChoice=LocationCatalog.All[travelChoice].key;
            selected=TravelVisible;noticeUntil=0;
            return;
        }
        if(row==TravelVisible+1){CloseTravel();return;}
        if(row!=TravelVisible||travelChoice==session.MapId)return;
        if(!RequestTravel(travelChoice,out string reason))Say(reason);
    }

    bool RequestTravel(int index,out string reason){
        var link=session.Link;
        var destination=LocationCatalog.All[index];
        reason="";
        if(index==session.MapId){reason="You’re already in this district.";return false;}
        if(GetComponent<DriverCareer>() is DriverCareer career&&career.Mode==CareerMode.Campaign){
            reason=career.CampaignTravelNote;return false;
        }
        if(link.IsGuest){
            if(!link.Together){reason="Wait for the host connection.";return false;}
            link.TravelChoice=destination.key;
            if(travelOpen)CloseTravel();
            Say("Suggested "+destination.name+" to the host.");return true;
        }
        if(link.Connected&&(!link.Together||(!destination.Shareable&&link.FriendHasDestination(destination.key)!=true))){
            reason=Availability(destination,index);return false;
        }
        if(travelOpen)CloseTravel();
        session.ChangeMap((byte)index,session.Visit+1);return true;
    }

    string Availability(DriveLocation choice,int index){
        if(index==session.MapId)return "You’re already in this district.";
        var link=session.Link;
        if(link.IsGuest)return "The host can accept your suggestion or pick another district.";
        if(!link.Connected)return choice.region;
        if(!link.Together)return "Waiting for your friend to finish joining.";
        if(choice.Shareable&&link.FriendHasDestination(choice.key)!=true)return "Your friend will download this district automatically if needed.";
        return link.FriendHasDestination(choice.key) switch {
            true=>"Both players have this district.",
            false=>"Your friend needs the matching location pack to travel here.",
            null=>"Checking your friend’s installed districts…"
        };
    }

    string DrawDestinations(float x,float y,float w){
        var catalog=LocationCatalog.All;var link=session.Link;
        var listRect=new Rect(x,y,w,278);
        if(Event.current.type==EventType.ScrollWheel&&listRect.Contains(Event.current.mousePosition)){
            PageTravel(Event.current.delta.y>0?1:-1);Event.current.Use();
        }
        Label(x,y,w-138,26,"Destinations",19,MenuText,true);
        Label(x+w-157,y,84,26,$"{travelFirst+1}–{travelFirst+TravelVisible} / {catalog.Count}",15,TextMuted,false,TextAnchor.MiddleRight);
        for(int i=0;i<2;i++){
            int step=i==0?-1:1;var arrow=new Rect(x+w-64+33*i,y,30,26);
            bool available=i==0?travelFirst>0:travelFirst+TravelVisible<catalog.Count;
            GlassPanel.Round(arrow,RowFill,7);
            Label(arrow.x,arrow.y,arrow.width,arrow.height,i==0?"‹":"›",22,available?MenuText:TextMuted,true,TextAnchor.MiddleCenter);
            if(Hit(arrow)&&available)PageTravel(step);
        }
        for(int i=0;i<TravelVisible;i++){
            int id=travelFirst+i;var item=catalog[id];var row=new Rect(x,y+34+i*48,w,44);
            bool chosen=id==travelChoice;
            GlassPanel.Round(row,selected==i||row.Contains(Event.current.mousePosition)?Selection:RowFill,9);
            if(chosen)GlassPanel.Round(new Rect(x+4,row.y+7,3,row.height-14),GlassPanel.Seafoam,1);
            Label(x+15,row.y+1,w-130,23,item.name,19,MenuText,true);
            Label(x+15,row.y+23,w-130,18,item.region,14,TextMuted);
            string state=id==session.MapId?"Here":link.IsHost&&link.FriendChoice==item.key?"Friend’s pick":chosen?"Selected":"";
            Label(x+w-119,row.y,106,row.height,state,15,GlassPanel.Seafoam,false,TextAnchor.MiddleRight);
            if(Hit(row))Activate(i);
        }
        var choice=catalog[travelChoice];
        bool enabled=travelChoice!=session.MapId&&(!link.Connected||link.IsGuest&&link.Together||link.IsHost&&link.Together&&(choice.Shareable||link.FriendHasDestination(choice.key)==true));
        var action=new Rect(x,y+286,w-112,47);
        GlassPanel.Round(action,enabled?Selection:RowFill,10);
        if(selected==TravelVisible)GlassPanel.Round(new Rect(x+4,action.y+7,3,33),GlassPanel.Gold,1);
        string caption=(link.IsGuest?"Suggest ":"Travel to ")+choice.name;
        Label(x+15,action.y,action.width-29,action.height,caption,19,enabled?GlassPanel.Paper:TextMuted,true);
        if(Hit(action))Activate(TravelVisible);
        Row(TravelVisible+1,new Rect(x+w-102,action.y,102,47),"Back");
        return Availability(choice,travelChoice);
    }
}
