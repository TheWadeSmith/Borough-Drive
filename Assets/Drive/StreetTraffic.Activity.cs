using System.Collections.Generic;
using UnityEngine;

public sealed partial class StreetTraffic
{
    const float SiteCell = 125f;
    const float BaseTrafficRadius = 285f;
    float trafficRadius = BaseTrafficRadius;
    float TrafficRetention => trafficRadius + 90f;
    const float PortalStation = 5f;
    const float CorridorLateralRange = 55f;
    const float CorridorUpstreamMin = 65f;
    const float CorridorUpstreamMax = 230f;
    readonly Dictionary<Vector2Int, List<LaneSite>> activitySites = new();
    readonly List<LaneSite> nearLocal = new(), nearPeer = new();
    float nextActivity, nextPeerBalance;
    bool alternateFocus;
    int regionalTarget;
    readonly HashSet<Vector2Int> trafficDistricts = new(), trafficStations = new();
    readonly float[] nextRouteAdmission = new float[255];
    readonly float[] closestCorridor = new float[255], observerStation = new float[255];

    readonly struct LaneSite
    {
        public readonly int Route;
        public readonly float Distance;
        public readonly Vector2 Position;
        public LaneSite(int route, float distance, Vector2 position)
        {
            Route = route;
            Distance = distance;
            Position = position;
        }
    }

    bool StreamsTraffic => session.Location.area != null;
    internal int BoundaryEntries { get; private set; }
    internal int BoundaryExits { get; private set; }
    internal int CorridorAdmissions { get; private set; }
    internal TrafficCircuit AmbientRoute(int slot) =>
        slot >= 0 && slot < Count && slot < Capacity && cars[slot].Active &&
        !cars[slot].parked.valid ? routes[cars[slot].route] : null;
    internal float AmbientDistance(int slot) => cars[slot].distance;

    static Vector2 GroundPoint(Vector3 p) => new(p.x, p.z);
    static Vector2Int ActivityCell(Vector2 at) => new(Mathf.FloorToInt(at.x / SiteCell), Mathf.FloorToInt(at.y / SiteCell));

    void IndexTrafficSites()
    {
        for (int r = 0; r < routes.Length; r++)
        {
            var route = routes[r];
            if (route.IsTrip)
                AddTrafficSite(r,0);
            else if (route.IsPortal)
            {
                // Leave the full hull inside the playable edge, facing inward.
                AddTrafficSite(r, Mathf.Min(PortalStation, route.Length * .2f));
                for (float d = 24; d < route.Length - 24; d += 18f) AddTrafficSite(r, d);
            }
            else for (float d = 0; d < route.Length; d += 18f) AddTrafficSite(r, d);
        }
        // Only cells with usable traffic routes extend the active neighbourhood.
        if (PopulationScale.Regional(session))
            trafficRadius = Mathf.Lerp(BaseTrafficRadius, 390f, Mathf.InverseLerp(24, 160, activitySites.Count));
    }

    void AddTrafficSite(int route, float distance)
    {
        var p = routes[route].At(distance);
        var cell = ActivityCell(p);
        if (!activitySites.TryGetValue(cell, out var sites)) activitySites[cell] = sites = new List<LaneSite>();
        sites.Add(new LaneSite(route, distance, p));
    }

    void TrafficSitesNear(Vector3 observer, List<LaneSite> nearby)
    {
        var focus = GroundPoint(observer);
        nearby.Clear();
        System.Array.Fill(closestCorridor,float.PositiveInfinity);
        var lo = ActivityCell(focus - Vector2.one * trafficRadius);
        var hi = ActivityCell(focus + Vector2.one * trafficRadius);
        for (int x = lo.x; x <= hi.x; x++)
        for (int z = lo.y; z <= hi.y; z++)
        {
            if (!activitySites.TryGetValue(new Vector2Int(x,z), out var sites)) continue;
            foreach (var site in sites)
            {
                float d = (site.Position - focus).sqrMagnitude;
                if (d >= trafficRadius * trafficRadius) continue;
                var route=routes[site.Route];
                if(route.IsPortal && d < closestCorridor[site.Route] && d < CorridorLateralRange*CorridorLateralRange &&
                    Mathf.Abs(RoutePoint(route,site.Distance).y-observer.y)<3.5f)
                {
                    closestCorridor[site.Route]=d;
                    observerStation[site.Route]=site.Distance;
                }
                if (d > 28 * 28) nearby.Add(site);
            }
        }
        for(int i=nearby.Count-1;i>=0;i--)
        {
            var site=nearby[i];
            var route=routes[site.Route];
            if(!IsCorridorSeed(route,site))continue;
            float inletDistance=(route.points[0]-focus).sqrMagnitude;
            if(!EligibleCorridorSeed(inletDistance,closestCorridor[site.Route],observerStation[site.Route],site.Distance,trafficRadius))
                nearby.RemoveAt(i);
        }
    }

    static bool IsCorridorSeed(TrafficCircuit route,LaneSite site)=>route.IsPortal&&site.Distance>PortalStation;

    internal static bool EligibleCorridorSeed(float entranceDistanceSquared,float corridorDistanceSquared,float viewerStation,float seedStation,float admissionRadius=BaseTrafficRadius)
    {
        float upstream=viewerStation-seedStation;
        return entranceDistanceSquared>admissionRadius*admissionRadius &&
            corridorDistanceSquared<CorridorLateralRange*CorridorLateralRange &&
            upstream>=CorridorUpstreamMin && upstream<=CorridorUpstreamMax;
    }

    bool OutsidePlayerViews(Vector3 candidate, bool peer)
    {
        Vector3 roof=candidate+Vector3.up*1.25f;
        var lens=session.lens;
        if(!lens)return false;
        Vector2 at=GroundPoint(candidate);
        if((at-GroundPoint(lens.transform.position)).sqrMagnitude<TrafficRetention*TrafficRetention)
        {
            Vector3 view=lens.WorldToViewportPoint(roof);
            if(view.z>0&&view.x>-.1f&&view.x<1.1f&&view.y>-.1f&&view.y<1.1f&&
                !Physics.Linecast(lens.transform.position,roof,1,QueryTriggerInteraction.Ignore))return false;
        }
        if(!peer)return true;
        var friend=session.Link.Friend;
        if((at-GroundPoint(friend.position)).sqrMagnitude>=TrafficRetention*TrafficRetention)return true;
        var eye=friend.position+Vector3.up*1.65f;
        if(Physics.Linecast(eye,roof,1,QueryTriggerInteraction.Ignore))return true;
        // Walking aim is replicated. A vehicle can use orbit/rear view, so
        // require an occluding surface for a clear-line driving observer.
        return friend.mode==DriverMode.Walking &&
            Vector2.Dot(GroundPoint(friend.aim).normalized,(GroundPoint(roof)-GroundPoint(eye)).normalized)<-.50f;
    }

    bool PeerTrafficFocus(out Vector2 point)
    {
        point = session.Link && session.Link.Together ? GroundPoint(session.Link.Friend.position) : default;
        return session.Link && session.Link.Together;
    }

    void StreamTrafficActivity()
    {
        if (Time.unscaledTime < nextActivity) return;
        nextActivity = Time.unscaledTime + .35f;
        Vector2 local = GroundPoint(session.PlayerPosition);
        bool peer = PeerTrafficFocus(out var remote);
        for (int i = 0; i < Count; i++)
        {
            var car = cars[i];
            if (!car.Active || car.responding || car.InSuperImpact || IsRidden(i)) continue;
            if (car.parked.valid)
            {
                if (car.tripParkedUntil>0 && Time.time>=car.tripParkedUntil && OutsidePlayerViews(car.body.position,peer))
                    Retire(i);
                continue;
            }
            var at = GroundPoint(car.body.position);
            if ((local - at).sqrMagnitude < TrafficRetention * TrafficRetention ||
                peer && (remote - at).sqrMagnitude < TrafficRetention * TrafficRetention) continue;
            Retire(i);
        }
        PopulateNearby(regionalTarget>=64?6:4);
    }

    bool NoAmbientSlotsFree()
    {
        for(int i=0;i<requestedSlots;i++)
            if(!cars[i].Active)return false;
        return true;
    }

    void FreeDistantTraffic(Vector2 local,Vector2 remote)
    {
        int candidate=-1;
        float best=150*150;
        for(int i=0;i<requestedSlots&&i<Count;i++){
            var car=cars[i];
            if(!car.Active||car.parked.valid||car.responding||car.InSuperImpact||IsRidden(i))continue;
            var position=GroundPoint(car.body.position);
            float distance=(position-local).sqrMagnitude;
            if(distance<=best||(position-remote).sqrMagnitude<trafficRadius*trafficRadius)continue;
            best=distance;candidate=i;
        }
        if(candidate>=0)Retire(candidate);
    }

    void PopulateNearby(int batch,bool reducingDensity=false)
    {
        if (requestedSlots == 0 || activitySites.Count == 0) return;
        var local = GroundPoint(session.PlayerPosition);
        bool peer = PeerTrafficFocus(out var remote);
        TrafficSitesNear(session.PlayerPosition, nearLocal);
        nearPeer.Clear();
        if (peer && (remote - local).sqrMagnitude > 130 * 130)
            TrafficSitesNear(session.Link.Friend.position, nearPeer);
        if (PopulationScale.Regional(session))
        {
            PopulateRegionalTraffic(batch,local,peer,remote,reducingDensity);
            return;
        }
        if (nearLocal.Count == 0 && nearPeer.Count == 0) return;
        int localCars = 0, peerCars = 0;
        for (int i = 0; i < Count; i++)
        {
            var car = cars[i];
            if (!car.Active || car.parked.valid || car.responding) continue;
            var at = GroundPoint(car.body.position);
            if (nearPeer.Count > 0 && (at - remote).sqrMagnitude < (at - local).sqrMagnitude) peerCars++;
            else localCars++;
        }
        EnsureSlots(requestedSlots);
        // Reserve room only when the remote focus has lane sites and the pool
        // is full. A peer away from roads should not churn nearby host traffic.
        if (nearPeer.Count > 0 && Time.unscaledTime >= nextPeerBalance &&
            localCars >= requestedSlots/2 && peerCars < requestedSlots/4 &&
            NoAmbientSlotsFree())
        {
            nextPeerBalance = Time.unscaledTime + 2;
            FreeDistantTraffic(local,remote);
        }
        for (int id = 0; id < requestedSlots && batch > 0; id++)
        {
            var car = cars[id];
            if (car.Active) continue;
            bool remoteFirst = nearPeer.Count > 0 && (nearLocal.Count == 0 || peerCars < localCars ||
                peerCars == localCars && alternateFocus);
            alternateFocus = !alternateFocus;
            var focusSites = remoteFirst ? nearPeer : nearLocal;
            var backupSites = remoteFirst ? nearLocal : nearPeer;
            if (!PlaceFromSites(id, car, focusSites, local, peer, remote) &&
                !PlaceFromSites(id, car, backupSites, local, peer, remote)) break;
            var admitted = GroundPoint(car.body.position);
            if (nearPeer.Count > 0 && (admitted-remote).sqrMagnitude < (admitted-local).sqrMagnitude) peerCars++;
            else localCars++;
            batch--;
        }
    }

    static bool NearerPeer(Vector2 at,Vector2 local,Vector2 remote) =>
        (at-remote).sqrMagnitude<(at-local).sqrMagnitude;

    int RegionalTrafficDemand(List<LaneSite> sites)
    {
        trafficStations.Clear();
        trafficDistricts.Clear();
        foreach(var site in sites)
        {
            var point=site.Position;
            // Several circuits can share a lane. Count spaced positions, not route entries.
            var station=new Vector2Int(Mathf.FloorToInt(point.x/20),Mathf.FloorToInt(point.y/20));
            if(trafficStations.Contains(station))continue;
            if(session.Town&&!session.Town.ActivityGroundLoaded(new Vector3(point.x,0,point.y)))continue;
            trafficStations.Add(station);
            trafficDistricts.Add(ActivityCell(point));
        }
        // At 1x, budget one moving car per three occupied 20 m cells plus one
        // per active road district. Overlapping routes cannot multiply demand.
        int stations=trafficStations.Count;
        int movingCars=(stations+2)/3+trafficDistricts.Count;
        return Mathf.Min(stations,PopulationScale.Target(movingCars,Density));
    }

    void PopulateRegionalTraffic(int batch,Vector2 local,bool peer,Vector2 remote,bool reducingDensity)
    {
        bool split=nearPeer.Count>0;
        if(split)
        {
            // The two searches can overlap even when the drivers have separated.
            nearLocal.RemoveAll(site=>NearerPeer(site.Position,local,remote));
            nearPeer.RemoveAll(site=>!NearerPeer(site.Position,local,remote));
        }
        int localTarget=RegionalTrafficDemand(nearLocal),peerTarget=RegionalTrafficDemand(nearPeer);
        PopulationScale.ShareCapacity(ref localTarget,ref peerTarget,Capacity);
        regionalTarget=localTarget+peerTarget;

        int localCars=0,peerCars=0;
        int occupiedEnd=RoadCount;
        for(int i=0;i<occupiedEnd;i++)
        {
            var car=cars[i];
            if(!car.Active||car.parked.valid||car.responding)continue;
            if(split&&NearerPeer(GroundPoint(car.body.position),local,remote))peerCars++;
            else localCars++;
        }
        // Lowered settings take effect immediately. While moving between regions,
        // release only distant cars outside both views and give each side time to fill.
        bool rebalance=Time.unscaledTime>=nextPeerBalance&&localCars+peerCars>=regionalTarget&&
            (localTarget>localCars||peerTarget>peerCars||localCars+peerCars>regionalTarget);
        if((reducingDensity&&localCars+peerCars>regionalTarget)||rebalance)
        {
            do
            {
                bool trimPeer=peerCars-peerTarget>localCars-localTarget;
                int slot=RegionalTrafficToRelease(local,peer,remote,split,trimPeer,reducingDensity);
                if(slot<0)break;
                Retire(slot);
                if(trimPeer)peerCars--;else localCars--;
            }while(reducingDensity&&localCars+peerCars>regionalTarget);
            nextPeerBalance=Time.unscaledTime+2;
        }

        for(int id=0;id<requestedSlots&&batch>0&&localCars+peerCars<regionalTarget;id++)
        {
            bool fillLocal=localCars<localTarget,fillPeer=peerCars<peerTarget;
            if(!fillLocal&&!fillPeer)break;
            if(id>=allocated)EnsureSlots(id+1);
            var car=cars[id];
            if(car.Active)continue;
            int localFill=localCars*peerTarget,peerFill=peerCars*localTarget;
            bool remoteFirst=fillPeer&&(!fillLocal||peerFill<localFill||peerFill==localFill&&alternateFocus);
            bool placed=remoteFirst ?
                PlaceFromSites(id,car,nearPeer,local,peer,remote)||fillLocal&&PlaceFromSites(id,car,nearLocal,local,peer,remote) :
                PlaceFromSites(id,car,nearLocal,local,peer,remote)||fillPeer&&PlaceFromSites(id,car,nearPeer,local,peer,remote);
            if(!placed)break;
            if(split&&NearerPeer(GroundPoint(car.body.position),local,remote))peerCars++;
            else localCars++;
            alternateFocus=!alternateFocus;
            batch--;
        }
    }

    int RegionalTrafficToRelease(Vector2 local,bool peer,Vector2 remote,bool split,bool trimPeer,bool force)
    {
        int slot=-1;
        float furthest=force?-1:145*145;
        int end=RoadCount;
        for(int i=0;i<end;i++)
        {
            var car=cars[i];
            if(!car.Active||car.parked.valid||car.responding||car.InSuperImpact||IsRidden(i))continue;
            var position=car.body.position;
            var at=GroundPoint(position);
            if((split&&NearerPeer(at,local,remote))!=trimPeer)continue;
            float distance=(at-local).sqrMagnitude;
            if(peer)distance=Mathf.Min(distance,(at-remote).sqrMagnitude);
            if(distance<=furthest||!force&&!OutsidePlayerViews(position,peer))continue;
            slot=i;
            furthest=distance;
        }
        return slot;
    }

    bool PlaceFromSites(int slot, Vehicle car, List<LaneSite> sites, Vector2 local, bool peer, Vector2 remote)
    {
        for (int attempt = 0; attempt < 36 && sites.Count > 0; attempt++)
        {
            int pick = random.Next(sites.Count);
            if (attempt == 0)
            {
                int trip = PickTripSite(slot,car,sites);
                if (trip>=0) pick=trip;
            }
            if (attempt == 0 && slot % 3 == 0 && !routes[sites[pick].Route].IsTrip)
            {
                int portal = sites.FindIndex(site => routes[site.Route].IsPortal &&
                    !IsCorridorSeed(routes[site.Route],site) && Time.unscaledTime >= nextRouteAdmission[site.Route]);
                if (portal >= 0) pick = portal;
            }
            LaneSite site = sites[pick];
            var route=routes[site.Route];
            bool seeded=IsCorridorSeed(route,site);
            if (route.IsPortal && Time.unscaledTime < nextRouteAdmission[site.Route]) continue;
            car.route = site.Route;
            car.distance = site.Distance;
            Vector3 pos = Position(car, 0);
            var heading = Rotation(car);
            if (session.Town && !session.Town.ActivityGroundLoaded(pos)) continue;
            if (seeded && !OutsidePlayerViews(pos,peer)) continue;
            if (session.Car.NearStartingPad(pos) || (site.Position - local).sqrMagnitude < 28 * 28 ||
                peer && (site.Position - remote).sqrMagnitude < 26 * 26) continue;
            if (Physics.CheckBox(pos + heading * car.hull.center, car.hull.size * .5f,
                                 heading, Physics.AllLayers, QueryTriggerInteraction.Ignore)) continue;
            bool blocked = false;
            Vector3 side = heading * Vector3.right;
            for (int i = 0; i < Count; i++)
            {
                if (i == slot || !cars[i].Active) continue;
                Vector3 gap = cars[i].body.position - pos;
                if (gap.sqrMagnitude >= 10 * 10 || Mathf.Abs(Vector3.Dot(gap, side)) >= 2.4f || Mathf.Abs(gap.y) >= 2.5f) continue;
                blocked = true;
                break;
            }
            if (blocked || route.IsTrip && !CanStartTrip(slot,car,route,peer)) continue;
            Count = Mathf.Max(Count, slot + 1);
            car.speed = car.target = route.IsPortal ? car.freeSpeed : 0;
            car.cleared = car.served = -1;
            car.stoppedAt = -1;
            car.nextSense = Time.fixedTime + slot * .012f;
            car.wear.SetState(0);
            SetOccupant(car, session.Crowd.EjectedOutfit(slot, pos));
            Enable(car, true);
            if (route.IsPortal)
            {
                nextRouteAdmission[site.Route] = Time.unscaledTime + 6;
                if(seeded)CorridorAdmissions++;
                else BoundaryEntries++;
            }
            return true;
        }
        return false;
    }
}
