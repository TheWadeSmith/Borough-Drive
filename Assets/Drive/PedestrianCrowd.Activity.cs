using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

public partial class PedestrianCrowd
{
    const int StreamSlots = 64;
    const float WalkCell = 100;
    const float WalkAdmission = 182;
    int CoreCount => ZoneCount * PerZone;
    bool StreamWalks => PopulationScale.Regional(Session);
    ulong streamMask;
    readonly float[] nextReuse = new float[StreamSlots];
    readonly IList<Vector3>[] streamPaths = new IList<Vector3>[StreamSlots];
    readonly Dictionary<Vector2Int, List<Vector3>> coreWalkSites = new();
    readonly List<Vector3> localWalkSites = new(), peerWalkSites = new();
    readonly HashSet<Vector2Int> walkDistricts = new(), walkStations = new();
    readonly System.Random walkRandom = new(14283);
    float nextWalkStream;
    bool walkTurn;
    internal int PageActiveCount {
        get {
            int total=0;
            for(int i=CoreCount;i<Count;i++)if(people[i]&&people[i].isActiveAndEnabled&&IsOuterWalk(people[i].SnapshotPosition))total++;
            return total;
        }
    }

    static Vector2Int WalkBucket(Vector3 p) => new(Mathf.FloorToInt(p.x / WalkCell), Mathf.FloorToInt(p.z / WalkCell));
    static float WalkDistance(Vector3 a, Vector3 b)
    {
        float x = a.x - b.x, z = a.z - b.z;
        return x*x + z*z;
    }
    bool IsOuterWalk(Vector3 p) => Session.Town &&
        (Mathf.Abs(p.x)>Session.Map.halfX || Mathf.Abs(p.z)>Session.Map.halfZ);

    void IndexCoreWalks()
    {
        foreach (var at in District.destinations)
        {
            var cell = WalkBucket(at);
            if (!coreWalkSites.TryGetValue(cell, out var sites)) coreWalkSites[cell] = sites = new List<Vector3>();
            sites.Add(at);
        }
    }

    void FillWalkSites(Vector3 at, List<Vector3> found)
    {
        found.Clear();
        if (Session.Town) Session.Town.CollectActivityWalks(at, WalkAdmission, found);
        if (IsOuterWalk(at)) return;
        var min = WalkBucket(at - Vector3.one * WalkAdmission);
        var max = WalkBucket(at + Vector3.one * WalkAdmission);
        for(int x=min.x;x<=max.x;x++)
        for(int z=min.y;z<=max.y;z++)
        {
            if(!coreWalkSites.TryGetValue(new Vector2Int(x,z),out var sites))continue;
            foreach(var site in sites)
                if(WalkDistance(at,site)<WalkAdmission*WalkAdmission)found.Add(site);
        }
    }

    void ApplyStreamMask(ulong wanted)
    {
        ulong removed = streamMask & ~wanted;
        if (removed != 0)
        {
            for (int i = 0; i < StreamSlots; i++)
            {
                if ((removed & (1UL << i)) == 0) continue;
                RemoveWalker(CoreCount + i);
                streamPaths[i] = null;
                // Publish one or more inactive snapshots before this ID can be reused.
                nextReuse[i] = Time.unscaledTime + .5f;
            }
        }
        streamMask = wanted;
    }

    int RegionalWalkDemand(List<Vector3> sites,int core,bool separate)
    {
        if(sites.Count<2)return 0;
        walkDistricts.Clear();
        walkStations.Clear();
        foreach(var site in sites)
        {
            walkDistricts.Add(WalkBucket(site));
            walkStations.Add(new Vector2Int(Mathf.FloorToInt(site.x/17),Mathf.FloorToInt(site.z/17)));
        }
        int baseline=PopulationScale.Target(separate?16:24,Density);
        int extra=PopulationScale.Target(Mathf.Clamp((walkDistricts.Count-2)*3,0,20),Density);
        // Existing core residents fill the base demand. Walkable surrounding
        // districts can support additional streamed residents.
        return Mathf.Min(walkStations.Count,Mathf.Max(0,baseline-core)+extra);
    }

    static bool WalkNearerPeer(Vector3 at,Vector3 local,Vector3 remote) =>
        WalkDistance(at,remote)<WalkDistance(at,local);

    void StreamWalkers()
    {
        if(Time.unscaledTime<nextWalkStream)return;
        nextWalkStream=Time.unscaledTime+.35f;
        var local=Session.PlayerPosition;
        bool peer=Session.Link.Together;
        Vector3 remote=peer?Session.Link.Friend.position:default;
        bool separate=peer&&WalkDistance(local,remote)>145*145;
        int limit=Mathf.Min(StreamSlots,PopulationScale.Target(separate?56:40,Density));
        ulong keep=streamMask;
        int localCount=0,peerCount=0,activeStreams=0;
        for(int i=0;i<StreamSlots;i++)
        {
            var person=people[CoreCount+i];
            if(!person)continue;
            Vector3 at=person.SnapshotPosition;
            bool near=WalkDistance(at,local)<255*255||peer&&WalkDistance(at,remote)<255*255;
            if(!near||activeStreams>=limit||Session.Town&&!Session.Town.ActivityGroundLoaded(at))
            {
                keep&=~(1UL<<i);
                continue;
            }
            activeStreams++;
            if(separate&&WalkNearerPeer(at,local,remote))peerCount++;
            else localCount++;
        }
        ApplyStreamMask(keep);
        if(limit==0)return;

        int localCore=0,peerCore=0;
        for(int i=0;i<CoreCount;i++)
        {
            var person=people[i];
            if(!person||!person.isActiveAndEnabled||person.Down)continue;
            var at=person.SnapshotPosition;
            if(separate&&WalkNearerPeer(at,local,remote))
            {
                if(WalkDistance(at,remote)<WalkAdmission*WalkAdmission)peerCore++;
            }
            else if(WalkDistance(at,local)<WalkAdmission*WalkAdmission)localCore++;
        }
        FillWalkSites(local,localWalkSites);
        peerWalkSites.Clear();
        if(separate)
        {
            FillWalkSites(remote,peerWalkSites);
            localWalkSites.RemoveAll(at=>WalkNearerPeer(at,local,remote));
            peerWalkSites.RemoveAll(at=>!WalkNearerPeer(at,local,remote));
        }
        int localTarget=RegionalWalkDemand(localWalkSites,localCore,separate);
        int peerTarget=RegionalWalkDemand(peerWalkSites,peerCore,separate);
        PopulationScale.ShareCapacity(ref localTarget,ref peerTarget,limit);

        // A second player can need room while the first still holds the pool.
        // Recycle only the overrepresented side's farthest walker beyond both near views.
        if((localCount<localTarget||peerCount<peerTarget)&&activeStreams>=localTarget+peerTarget)
        {
            bool releasePeer=peerCount-peerTarget>localCount-localTarget;
            int release=-1;
            float distance=145*145;
            for(int i=0;i<StreamSlots;i++)
            {
                var person=people[CoreCount+i];
                if(!person||person.Down)continue;
                var at=person.SnapshotPosition;
                if((separate&&WalkNearerPeer(at,local,remote))!=releasePeer)continue;
                float gap=WalkDistance(at,local);
                if(peer)gap=Mathf.Min(gap,WalkDistance(at,remote));
                if(gap<=distance)continue;
                distance=gap;
                release=i;
            }
            if(release<0)return;
            ApplyStreamMask(streamMask&~(1UL<<release));
            if(releasePeer)peerCount--;else localCount--;
            activeStreams--;
        }

        Vector3[] localPaths=null,peerPaths=null;
        int budget=Mathf.Min(6,3+(localTarget+peerTarget)/16);
        for(int i=0;i<StreamSlots&&budget>0&&activeStreams<localTarget+peerTarget;i++)
        {
            if(people[CoreCount+i]||Time.unscaledTime<nextReuse[i])continue;
            bool fillLocal=localCount<localTarget,fillPeer=peerCount<peerTarget;
            if(!fillLocal&&!fillPeer)break;
            int localFill=localCount*peerTarget,peerFill=peerCount*localTarget;
            bool remoteFirst=fillPeer&&(!fillLocal||peerFill<localFill||peerFill==localFill&&walkTurn);
            bool placed=remoteFirst ?
                TryStreamWalker(i,peerWalkSites,ref peerPaths,local,peer,remote)||
                    fillLocal&&TryStreamWalker(i,localWalkSites,ref localPaths,local,peer,remote) :
                TryStreamWalker(i,localWalkSites,ref localPaths,local,peer,remote)||
                    fillPeer&&TryStreamWalker(i,peerWalkSites,ref peerPaths,local,peer,remote);
            if(!placed)break;
            var admitted=people[CoreCount+i].SnapshotPosition;
            if(separate&&WalkNearerPeer(admitted,local,remote))peerCount++;
            else localCount++;
            walkTurn=!walkTurn;
            activeStreams++;
            budget--;
        }
    }

    bool TryStreamWalker(int slot,List<Vector3> sites,ref Vector3[] paths,Vector3 local,bool peer,Vector3 remote)
    {
        if(sites.Count<2)return false;
        var boundary=Session.Map.Boundary;
        for(int i=0;i<24;i++){
            var candidate=sites[walkRandom.Next(sites.Count)];
            if(WalkDistance(candidate,local)<28*28||peer&&WalkDistance(candidate,remote)<28*28)continue;
            if(!NavMesh.SamplePosition(candidate,out var hit,.85f,WalkOnly))continue;
            Vector3 at=hit.position;
            if((boundary&&!boundary.Contains(new Vector2(at.x,at.z),2))||
                (Session.Town&&!Session.Town.ActivityGroundLoaded(at)))continue;
            bool crowded=false;
            foreach(var person in people){
                if(!person||!person.isActiveAndEnabled||WalkDistance(person.SnapshotPosition,at)>=3*3)continue;
                crowded=true;break;
            }
            if(crowded||Physics.CheckCapsule(at+Vector3.up*.35f,at+Vector3.up*1.43f,.26f,1|(1<<2)|(1<<11),QueryTriggerInteraction.Ignore))continue;
            // The residents admitted together can share an immutable destination set.
            streamPaths[slot]=paths??=sites.ToArray();
            streamMask|=1UL<<slot;
            Spawn(CoreCount+slot,at,(slot*137)%360);
            return true;
        }
        return false;
    }
}
