using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

public partial class PedestrianCrowd
{
    const int StreamSlots = 64;
    const float WalkCell = 100;
    const float WalkAdmission = 182;
    int CoreCount => ZoneCount * PerZone;
    bool StreamWalks => Session.Location.area != null &&
        (Session.Town || Session.Map.halfX >= 400 || Session.Map.halfZ >= 400);
    ulong streamMask;
    readonly float[] nextReuse = new float[StreamSlots];
    readonly IList<Vector3>[] streamPaths = new IList<Vector3>[StreamSlots];
    readonly Dictionary<Vector2Int, List<Vector3>> coreWalkSites = new();
    readonly List<Vector3> localWalkSites = new(), peerWalkSites = new();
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

    void StreamWalkers()
    {
        if(Time.unscaledTime<nextWalkStream)return;
        nextWalkStream=Time.unscaledTime+.35f;
        var local=Session.PlayerPosition;
        bool peer=Session.Link.Together;
        Vector3 remote=peer?Session.Link.Friend.position:default;
        float retain=255*255;
        ulong keep=streamMask;
        int activeStreams=0;
        int limit=PopulationScale.Target(24,Density);
        bool separate=peer&&WalkDistance(local,remote)>145*145;
        for(int i=0;i<StreamSlots;i++){
            var person=people[CoreCount+i];
            if(!person)continue;
            Vector3 p=person.SnapshotPosition;
            bool near=WalkDistance(p,local)<retain||peer&&WalkDistance(p,remote)<retain;
            if(!near||activeStreams>=limit||Session.Town&&!Session.Town.ActivityGroundLoaded(p)){
                keep&=~(1UL<<i);
                continue;
            }
            activeStreams++;
        }
        ApplyStreamMask(keep);
        if(limit==0)return;
        int localCount=0,peerCount=0;
        foreach(var person in people){
            if(!person||!person.isActiveAndEnabled||person.Down)continue;
            if(WalkDistance(person.SnapshotPosition,local)<160*160)localCount++;
            if(separate&&WalkDistance(person.SnapshotPosition,remote)<160*160)peerCount++;
        }
        int target=PopulationScale.Target(separate?16:24,Density);
        if(localCount<target)FillWalkSites(local,localWalkSites);else localWalkSites.Clear();
        if(separate&&peerCount<target)FillWalkSites(remote,peerWalkSites);else peerWalkSites.Clear();
        if(activeStreams>=limit){
            if(peerWalkSites.Count==0||peerCount>=target/2||localCount<=target/2)return;
            int release=-1;float distance=145*145;
            for(int i=0;i<StreamSlots;i++){
                var person=people[CoreCount+i];
                if(!person||person.Down||WalkDistance(person.SnapshotPosition,remote)<160*160)continue;
                float gap=WalkDistance(person.SnapshotPosition,local);
                if(gap>distance){distance=gap;release=i;}
            }
            if(release<0)return;
            ApplyStreamMask(streamMask&~(1UL<<release));
            activeStreams--;
        }
        for(int i=0,budget=3;i<StreamSlots&&budget>0&&activeStreams<limit;i++){
            if(people[CoreCount+i]||Time.unscaledTime<nextReuse[i])continue;
            bool other=peerWalkSites.Count>0&&(localWalkSites.Count==0||peerCount<localCount||
                peerCount==localCount&&walkTurn);
            var sites=other?peerWalkSites:localWalkSites;
            if(!TryStreamWalker(i,sites,local,peer,remote)){
                var backup=other?localWalkSites:peerWalkSites;
                if(!TryStreamWalker(i,backup,local,peer,remote))break;
            }
            var admitted=people[CoreCount+i].SnapshotPosition;
            if(WalkDistance(admitted,local)<160*160)localCount++;
            if(separate&&WalkDistance(admitted,remote)<160*160)peerCount++;
            if(localCount>=target)localWalkSites.Clear();
            if(peerCount>=target)peerWalkSites.Clear();
            walkTurn=!walkTurn;
            activeStreams++;budget--;
        }
    }

    bool TryStreamWalker(int slot,List<Vector3> sites,Vector3 local,bool peer,Vector3 remote)
    {
        if(sites.Count<2)return false;
        var boundary=Session.Map.Boundary;
        for(int i=0;i<24;i++){
            var candidate=sites[walkRandom.Next(sites.Count)];
            if(WalkDistance(candidate,local)<28*28||peer&&WalkDistance(candidate,remote)<28*28)continue;
            if(!NavMesh.SamplePosition(candidate,out var hit,.85f,WalkOnly))continue;
            Vector3 at=hit.position;
            if(boundary&&!boundary.Contains(new Vector2(at.x,at.z),2))continue;
            bool crowded=false;
            foreach(var person in people){
                if(!person||!person.isActiveAndEnabled||WalkDistance(person.SnapshotPosition,at)>=3*3)continue;
                crowded=true;break;
            }
            if(crowded||Physics.CheckCapsule(at+Vector3.up*.35f,at+Vector3.up*1.43f,.26f,1|(1<<2)|(1<<11),QueryTriggerInteraction.Ignore))continue;
            // Keep an immutable target set for this resident until it leaves the area.
            streamPaths[slot]=sites.ToArray();
            streamMask|=1UL<<slot;
            Spawn(CoreCount+slot,at,(slot*137)%360);
            return true;
        }
        return false;
    }
}
