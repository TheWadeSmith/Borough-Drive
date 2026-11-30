using System.Collections;
using System.IO;
using System.Net;
using UnityEngine;

public partial class DriveSmoke
{
    IEnumerator PeerTravel(DistrictSession session,string role){
        bool host=role=="host";
        string receipt=Path.Combine(folder,"peer-"+role+".txt");
        session.Begin(false);
        float limit=Time.realtimeSinceStartup+90;
        while(!session.Ready&&Time.realtimeSinceStartup<limit)yield return null;
        if(!session.Ready){File.WriteAllText(receipt,"Initial district failed to load");Application.Quit(31);yield break;}
        var net=session.Link;
        if(host)net.Host(IPAddress.Loopback,28464);
        else net.Join("127.0.0.1",28464);
        string wanted=File.ReadAllText(Path.Combine(folder,"requested-map.txt")).Trim();
        byte target=0;
        for(int i=0;i<LocationCatalog.All.Count;i++)if(LocationCatalog.All[i].id==wanted)target=(byte)i;
        while(!net.Together&&Time.realtimeSinceStartup<limit)yield return null;
        if(!net.Together||target==0){File.WriteAllText(receipt,"Missing peer or district");Application.Quit(32);yield break;}
        ulong key=LocationCatalog.All[target].key;
        net.TravelChoice=key;
        if(host){
            while((net.FriendChoice!=key||net.FriendHasDestination(key)!=true)&&Time.realtimeSinceStartup<limit)yield return null;
            if(net.FriendChoice!=key||net.FriendHasDestination(key)!=true){File.WriteAllText(receipt,"Destination handshake failed");Application.Quit(33);yield break;}
            session.ChangeMap(target,session.Visit+1);
        }
        while((!session.Ready||!net.Together||session.MapId!=target)&&Time.realtimeSinceStartup<limit)yield return null;
        yield return new WaitForSecondsRealtime(3);
        bool arrived=session.Ready&&net.Together&&session.MapId==target&&net.Peer;
        File.WriteAllText(receipt,$"Arrived {arrived} in {session.Location.name}, visit {session.Visit}, received {net.FramesReceived} frames, separation {(net.Peer?Vector3.Distance(net.Peer.transform.position,session.Car.transform.position):0):F1} m");
        yield return new WaitForSecondsRealtime(host?4:1);
        net.Leave();Application.Quit(arrived?0:34);
    }
}
