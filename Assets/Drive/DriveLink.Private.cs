using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEngine;

public partial class DriveLink
{
    Process room;
    ConcurrentQueue<string> roomEvents;
    string localProof;
    bool roomHost,launchPending;
    float roomRetryAt,roomDeadline;
    internal bool Private=>room!=null;
    internal bool InLobby {get;private set;}
    internal string Invite {get;private set;}
    internal bool FriendPresent {get;private set;}
    internal bool PrivateHost=>Private&&roomHost;
    internal bool LaunchPending=>launchPending;
    internal static string NormalizeInvite(string value)=>(value??"").Trim().ToUpperInvariant().Replace(" ","").Replace("–","-");
    internal void OpenPrivate(bool hosting,string invite=""){
        if(Active)return;
        if(Time.unscaledTime<roomRetryAt){Status="Please wait a moment before trying again.";return;}
        invite=NormalizeInvite(invite);
        if(!hosting&&!Regex.IsMatch(invite,@"\A(?:[2-9A-HJ-NP-Z]{5}|[1-9][0-9]{0,7}-[2-9A-HJ-NP-Z]{4}-?[2-9A-HJ-NP-Z]{3})\z")){
            Status="Enter the five-character code from your host.";return;
        }
        roomRetryAt=Time.unscaledTime+3;
        try{
            string exe=Path.Combine(Application.streamingAssetsPath,"PrivateLobby","BoroughRelay.exe");
            if(!File.Exists(exe)){Status="Invite helper missing. Extract the complete Windows ZIP.";return;}
            byte[] bytes=new byte[32];using(var rng=RandomNumberGenerator.Create())rng.GetBytes(bytes);
            localProof=BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();
            roomHost=hosting;Invite=null;FriendPresent=false;InLobby=true;
            var events=roomEvents=new ConcurrentQueue<string>();
            room=new Process{StartInfo=new ProcessStartInfo(exe){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
                WorkingDirectory=Path.GetDirectoryName(exe)}};
            room.OutputDataReceived+=(sender,e)=>{if(e.Data!=null)events.Enqueue(e.Data);else events.Enqueue("EOF");};
            room.Start();room.BeginOutputReadLine();
            room.StandardInput.AutoFlush=true;
            room.StandardInput.WriteLine((hosting?"host ":"guest ")+Version+" "+localProof+(hosting?"":" "+invite));
            roomDeadline=Time.unscaledTime+45;
            Status=hosting?"Opening a private room…":"Looking for your friend…";
            ApplyPresence();
        }catch(Exception e) when(e is IOException||e is InvalidOperationException||e is System.ComponentModel.Win32Exception||e is UnauthorizedAccessException){
            Leave("Could not start the invite helper. Extract the complete Windows ZIP and retry.");
        }
    }
    async Task OpenBridge(TcpClient connection,int port,string proof){
        await connection.ConnectAsync(IPAddress.Loopback,port).ConfigureAwait(false);
        var data=Encoding.ASCII.GetBytes(proof);
        await connection.GetStream().WriteAsync(data,0,data.Length).ConfigureAwait(false);
    }
    internal void PrivateCommand(bool launch){
        if(!Private||!FriendPresent||launch&&(!roomHost||!Together))return;
        try{room.StandardInput.WriteLine(launch?"LAUNCH":"LOBBY");}
        catch(Exception e) when(e is IOException||e is InvalidOperationException){Leave("The private room closed.");}
    }
    void TickPrivate(){
        while(Private&&roomEvents.TryDequeue(out string line)){
            if(line.StartsWith("CODE ",StringComparison.Ordinal)){
                Invite=line.Substring(5);Status="Waiting for your friend";roomDeadline=Time.unscaledTime+605;
            }else if(line.StartsWith("READY ",StringComparison.Ordinal)&&int.TryParse(line.Substring(6),out int port)&&port>0&&port<=65535&&!FriendPresent){
                FriendPresent=true;roomDeadline=0;Invite=null;
                client=new TcpClient(AddressFamily.InterNetwork){NoDelay=true};
                pending=OpenBridge(client,port,localProof);
                pending.ContinueWith(t=>{var observed=t.Exception;},TaskContinuationOptions.OnlyOnFaulted);
                connectedAt=Time.unscaledTime;Status="Friend joined · syncing district";
                UnityEngine.Debug.Log("Private invite authenticated · production transit relay connected.");
            }else if(line=="LAUNCH"){launchPending=true;}
            else if(line=="LOBBY"){launchPending=false;InLobby=true;Session.GetComponent<DriveHud>()?.OpenMultiplayer();}
            else if(line.StartsWith("END ",StringComparison.Ordinal)){Leave(line.Substring(4));}
            else if(line=="EOF"){Leave("Private connection closed. Create or join a new room.");}
            else if(line.StartsWith("STATS ",StringComparison.Ordinal))UnityEngine.Debug.Log("Private relay bytes sent / received / seconds "+line.Substring(6));
        }
        if(!Private)return;
        if(roomDeadline>0&&Time.unscaledTime>=roomDeadline){Leave("Room expired or invite service unavailable. Please retry.");return;}
        if(launchPending&&Together&&Session.Ready){
            launchPending=false;InLobby=false;Session.Car.Pause(false);
        }else if(InLobby&&Session.Ready&&!Session.Car.Paused)Session.GetComponent<DriveHud>()?.OpenMultiplayer();
    }
    void ClosePrivate(){
        var old=room;room=null;Invite=null;FriendPresent=false;InLobby=false;launchPending=false;roomDeadline=0;localProof=null;
        if(old==null)return;
        try{old.StandardInput.Close();}catch(InvalidOperationException){}catch(IOException){}
        // EOF also closes the room if the player crashes. Never block Unity on process shutdown.
        Task.Run(()=>{try{if(!old.WaitForExit(5000))old.Kill();}catch(InvalidOperationException){}finally{old.Dispose();}});
    }
}

