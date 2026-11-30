using UnityEngine;

public partial class DriveHud
{
    bool advancedConnection,enterInvite,focusInvite;
    string inviteText="";
    bool DirectControls=>!session.Link.Private&&(advancedConnection||session.Link.Active);
    int MultiplayerRows=>DirectControls?(session.Link.IsGuest?5:6):session.Link.Private?
        (session.Link.PrivateHost&&session.Link.InLobby?3:2):enterInvite?4:3;

    bool BackFromRoom(){
        if(Current!=Page.Multiplayer)return false;
        if(session.Link.Private&&session.Link.InLobby){
            session.Link.Leave("You left the private room.");enterInvite=false;
        }else if(!session.Link.Active&&(advancedConnection||enterInvite)){
            advancedConnection=false;enterInvite=false;
        }else return false;
        selected=0;GUIFocusReset=true;return true;
    }
    bool GUIFocusReset;
    void PrivateAction(int row){
        var net=session.Link;
        if(net.Private){
            if(!net.InLobby){
                if(row==0)net.PrivateCommand(false);else net.Leave("You left the private drive.");
            }else if(net.PrivateHost){
                if(row==0){
                    if(net.Invite!=null){GUIUtility.systemCopyBuffer=net.Invite;Say("Invite code copied");}
                    else Say(net.FriendPresent?"Your friend is here.":"Opening room…");
                }else if(row==1){
                    if(net.Together)net.PrivateCommand(true);else Say("Waiting for your friend to finish joining.");
                }else net.Leave("Private room closed.");
            }else if(row==1)net.Leave("You left the private room.");
            selected=0;return;
        }
        if(!enterInvite){
            if(row==0)net.OpenPrivate(true);
            if(row==1){enterInvite=true;selected=0;focusInvite=!BoroughPad.Active;}
            if(row==2){advancedConnection=true;selected=0;}
            return;
        }
        if(row==0){
            if(BoroughPad.Active)PadTextEntry.Edit(gameObject,"Invite code",inviteText,22,value=>inviteText=DriveLink.NormalizeInvite(value));
            else focusInvite=true;
        }else if(row==1){inviteText=DriveLink.NormalizeInvite(GUIUtility.systemCopyBuffer);if(inviteText.Length>22)inviteText="";GUIFocusReset=true;}
        else if(row==2){net.OpenPrivate(false,inviteText);if(net.Private){enterInvite=false;selected=0;GUIFocusReset=true;}}
        else BackFromRoom();
    }
    string DrawPrivate(float left,float top,float sw){
        var net=session.Link;
        Rect R(int index)=>new Rect(left,top+72+index*51,sw,43);
        if(GUIFocusReset){GUI.FocusControl(null);GUIFocusReset=false;}
        Label(left,top,sw,37,net.Private?(net.FriendPresent?"Private lobby   ·   2 / 2":"Private lobby   ·   1 / 2"):
            enterInvite?"Join with code":"Play with a friend",26,MenuText,true);
        Label(left,top+36,sw,31,net.Private&&net.FriendPresent?(net.PrivateHost?"You · Host     /     Friend · Guest":"Friend · Host     /     You · Guest"):
            net.Status=="Solo drive"?"Invite-only  ·  Two drivers":net.Status,18,GlassPanel.Seafoam);
        if(net.Private){
            if(!net.InLobby){Row(0,R(0),"Return together to lobby");Row(1,R(1),"Leave private drive");return "Your friend stays connected when you return to the lobby.";}
            if(net.PrivateHost){
                Row(0,R(0),net.Invite!=null?"Copy code":"Invite code",net.Invite??(net.FriendPresent?"Redeemed":"Opening…"));
                Row(1,R(1),"Launch together",net.Together?"Ready":net.FriendPresent?"Syncing district":"Waiting for friend",!net.Together);
                Row(2,R(2),"Close private room");
            }else{
                Row(0,R(0),"Session",net.Together?"Waiting for host":net.FriendPresent?"Syncing district":"Connecting…",true);
                Row(1,R(1),"Leave private room");
            }
            if(net.SharingMap){Box(left,top+235,sw,4,RowFill);Box(left,top+235,sw*net.ShareProgress,4,GlassPanel.Seafoam);return net.Status;}
            return net.FriendPresent?"Private relay connected":net.PrivateHost?"Share the code with one friend. It expires in 10 minutes.":"Checking your invite…";
        }
        if(enterInvite){
            Rect field=R(0);GlassPanel.Round(field,selected==0?Selection:RowFill,10);
            Label(field.x+15,field.y,160,43,"Invite code",18,MenuText);
            addressStyle??=new GUIStyle(GUI.skin.textField){font=body,fontSize=19,alignment=TextAnchor.MiddleLeft};
            var input=new Rect(field.x+170,field.y+5,field.width-185,33);
            if(Event.current.type==EventType.MouseDown&&input.Contains(Event.current.mousePosition))selected=0;
            GUI.SetNextControlName("Private invite");
            inviteText=GUI.TextField(input,inviteText,22,addressStyle);
            if(focusInvite){GUI.FocusControl("Private invite");focusInvite=false;}
            Row(1,R(1),"Paste code");Row(2,R(2),"Join private game");Row(3,R(3),"Back");
            return "Enter your friend’s five-character code.";
        }
        Row(0,R(0),"Host private game");Row(1,R(1),"Join with code");Row(2,R(2),"Advanced","Direct IP");
        return "";
    }
}

