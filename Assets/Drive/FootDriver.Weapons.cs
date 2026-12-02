using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.AI;

public sealed partial class FootDriver
{
    public enum Weapon : byte { Unarmed, Sidearm, Pistol, SMG, Rifle, Shotgun, MachineGun, Sniper, Launcher, Katana }
    public Weapon Equipped => bladeDrawn ? Weapon.Katana : Drawn ? activeGun : Weapon.Unarmed;
    public Weapon Highlighted { get; private set; }
    public bool WheelOpen { get; private set; }
    Weapon activeGun=Weapon.Sidearm,peerGun=Weapon.Sidearm;
    readonly int[] magazines={0,8,12,20,18,5,32,4,1,0};
    public int Capacity=>StreetArsenal.Capacity(activeGun);
    bool bladeDrawn, strikePending;
    float bladeReady, swingAt=-10, peerSwingAt=-10;
    byte swingSequence;
    Vector2 wheelPoint;
    Quaternion swingFacing;
    Vector3 swingAim;
    const float SwingDuration=.56f;
    public const float SwingContactPhase=.36f;
    const float SwingContact=SwingDuration*SwingContactPhase;
    const float CrowdBlastRadius=9f;

    public static NavMeshObstacle PersonalSpace(GameObject person)
    {
        var obstacle=person.AddComponent<NavMeshObstacle>();
        obstacle.shape=NavMeshObstacleShape.Capsule;
        obstacle.center=Vector3.up*.86f;
        obstacle.height=1.72f;
        obstacle.radius=.41f;
        obstacle.carving=false;
        obstacle.enabled=false;
        return obstacle;
    }

    void Equip(Weapon weapon)
    {
        if(Mode!=DriverMode.Walking || Health==0 || Equipped==weapon)return;
        Holster();
        if(weapon!=Weapon.Unarmed && weapon!=Weapon.Katana){activeGun=weapon;Charge=magazines[(int)weapon];SetDrawn(true);}
        if(weapon==Weapon.Katana){bladeDrawn=true;bladeReady=Time.time+.26f;}
    }

    bool ChooseWeapon(Keyboard keys, Gamepad pad, Vector2 mouseDelta, Vector2 stick)
    {
        bool held=keys?.tabKey.isPressed==true || pad?.leftShoulder.isPressed==true;
        if(!held && !WheelOpen)return false;
        if(!held){Equip(Highlighted);WheelOpen=false;return true;}
        if(!WheelOpen){Highlighted=Equipped;wheelPoint=Vector2.zero;WheelOpen=true;}
        if(stick.sqrMagnitude>.20f)wheelPoint=stick;
        else if(mouseDelta.sqrMagnitude>.01f)wheelPoint=Vector2.ClampMagnitude(wheelPoint+mouseDelta/68f,1);
        if(wheelPoint.sqrMagnitude>.10f)
        {
            float step=360f/StreetArsenal.Names.Length;
            float angle=Mathf.Repeat(Mathf.Atan2(wheelPoint.x,wheelPoint.y)*Mathf.Rad2Deg+step*.5f,360);
            Highlighted=(Weapon)((int)(angle/step)%StreetArsenal.Names.Length);
        }
        return true;
    }

    byte parries;
    float guardAt=-10,peerGuardAt=-10;
    public bool Guarding=>bladeDrawn&&Time.time-guardAt<.34f;
    public void PeerGuard(DriverPresence peer){
        if(peer.katana&&peer.mode==DriverMode.Walking&&PeerHealth>0&&Time.time-peerGuardAt>.85f)
            peerGuardAt=Time.time;
    }
    void BeginSwing()
    {
        if((!bladeDrawn&&Equipped!=Weapon.Unarmed) || Guarding || (bladeDrawn&&Time.time<bladeReady) || Time.time-swingAt<SwingDuration)return;
        swingAt=Time.time;
        swingAim=SightDirection();
        swingSequence=(byte)((swingSequence+1)&3);
        swingFacing=Quaternion.Euler(0,yaw,0);
        actor.rotation=swingFacing;
        strikePending=true;session.Feel.Play(CityFeel.Cue.Swing);
    }

    void TickSwing()
    {
        if(!strikePending || Time.time-swingAt<SwingContact)return;
        strikePending=false;
        if(!session.Link.IsGuest)ResolveSwing(Position,swingFacing*Vector3.forward,swingAim,false,bladeDrawn);
    }

    public void PeerSwing(DriverPresence presence)
    {
        if((!presence.katana&&presence.weapon!=Weapon.Unarmed) || presence.mode!=DriverMode.Walking || Time.time-peerSwingAt<.38f)return;
        if((session.Link.IsHost?PeerHealth:presence.hp)==0)return;
        peerSwingAt=Time.time;
        if(session.Link.IsHost)StartCoroutine(ResolvePeerCut(presence));
    }
    System.Collections.IEnumerator ResolvePeerCut(DriverPresence start)
    {
        yield return new WaitForSeconds(SwingContact);
        var current=session.Link.Friend;
        if(session.Link.IsHost && session.Link.Together && current.weapon==start.weapon && current.mode==DriverMode.Walking &&
           current.swings==start.swings && PeerHealth>0)
            ResolveSwing(current.position,Quaternion.Euler(0,start.yaw,0)*Vector3.forward,start.aim,true,start.katana);
    }
    public float PeerSwingPhase=>Mathf.Clamp01((Time.time-peerSwingAt)/SwingDuration);


    void ShotgunSpread(Vector3 origin,Vector3 direction,Collider center,Collider shooter,bool fromPeer){
        var right=Vector3.Cross(Vector3.up,direction).normalized;
        for(int i=-1;i<=1;i+=2){
            var ray=(direction+right*(i*.105f)).normalized;
            bool hit=TraceBullet(new Ray(origin,ray),shooter,out var h);
            session.Traffic?.ObserveGunfire(origin,ray,hit?h.distance:Mathf.Infinity,
                hit?h.collider.GetComponentInParent<VehicleWear>():null);
            if(!hit||h.collider==center)continue;
            if(h.collider.GetComponentInParent<CityWalker>() is CityWalker p){
                int health=p.Health;p.FirearmImpact(ray,p.IsHead(h.collider)?CityWalker.MaxHealth:20);
                if(p.Health<health)ConfirmPerson(fromPeer);
            }else if(h.collider.TryGetComponent<OfficerTarget>(out var officer)){
                if(officer.Shot(ray,h.point,20,fromPeer))ConfirmPerson(fromPeer);
            }else if(h.collider==(fromPeer?controller:session.Link.Peer?.FootCollider)&&Hurt(!fromPeer,20,ray*2))ConfirmPerson(fromPeer);
        }
    }
    readonly RaycastHit[] rocketContacts=new RaycastHit[32];
    public byte GuestCarBlasts {get;private set;}
    Material rocketSurface;
    void FireRocket(Vector3 origin,Vector3 direction,bool fromPeer,bool authoritative){
        var voice=fromPeer?remotePulse:localPulse;
        voice.transform.position=origin;
        voice.PlayOneShot(StreetArsenal.Current.reports[StreetArsenal.Index(Weapon.Launcher)],StreetArsenal.ReportGain(Weapon.Launcher));
        if(!fromPeer)lastShotEnd=origin+direction*60;
        if(authoritative)session.Crowd.Feedback.Incident(origin-Vector3.up,StreetEvent.Gunfire,null,fromPeer?session.Link.Peer.Avatar:actor);
        StartCoroutine(LaunchRocket(origin,direction,authoritative,fromPeer&&session.Link.Peer?session.Link.Peer.FootCollider:controller));
    }
    System.Collections.IEnumerator LaunchRocket(Vector3 origin,Vector3 direction,bool authoritative,Collider shooter){
        var rocket=GameObject.CreatePrimitive(PrimitiveType.Sphere);
        rocket.name="Arcade rocket";rocket.transform.SetParent(transform,true);
        var col=rocket.GetComponent<Collider>();col.enabled=false;Destroy(col);
        if(!rocketSurface){
            rocketSurface=new Material(Resources.Load<Shader>("Enamel")){color=new Color(1,.64f,.17f)};
            rocketSurface.SetFloat("_Emit",1);
        }
        rocket.GetComponent<Renderer>().sharedMaterial=rocketSurface;
        rocket.transform.localScale=new Vector3(.095f,.095f,.25f);
        rocket.transform.SetPositionAndRotation(origin,Quaternion.LookRotation(direction));
        float travelled=0;Vector3 position=origin;VehicleWear direct=null;
        while(travelled<60){
            yield return null;
            float step=Mathf.Min(60-travelled,Time.deltaTime*34);
            if(step<=0)continue;
            int count=Physics.SphereCastNonAlloc(position,.085f,direction,rocketContacts,step,
                (1<<0)|(1<<2)|(1<<10)|(1<<11)|(1<<12),QueryTriggerInteraction.Collide);
            float nearest=float.PositiveInfinity;RaycastHit impact=default;
            for(int i=0;i<count;i++){
                var h=rocketContacts[i];if(h.collider==shooter||h.distance>=nearest||IgnoreTrigger(h.collider)&&!h.collider.TryGetComponent<VehicleWear>(out _))continue;
                impact=h;nearest=h.distance;
            }
            if(impact.collider){
                direct=impact.collider.GetComponentInParent<VehicleWear>();
                if(authoritative&&!(session.Course&&session.Course.Running)&&session.ParkedFleet)
                    direct=session.ParkedFleet.Hit(impact.collider.transform)??direct;
                position+=direction*Mathf.Max(0,nearest-.025f);break;
            }
            travelled+=step;position+=direction*step;rocket.transform.position=position;
        }
        Destroy(rocket);
        VehicleFire.Burst(position);session.Feel.Play(CityFeel.Cue.Blast,1,position);
        if(authoritative && !(session.Course && session.Course.Running))BlastAt(position,direct,shooter!=controller);
    }
    void BlastAt(Vector3 center,VehicleWear direct,bool fromPeer=false){
        if(direct)Ignite(direct);
        void BlastPlayer(bool peer,Vector3 feet){
            var target=feet+Vector3.up*.95f;
            var offset=target-center;float distance=offset.magnitude;
            if(distance>=CrowdBlastRadius || Physics.Linecast(center,target,(1<<0)|(1<<2)|(1<<11),QueryTriggerInteraction.Ignore))return;
            float strength=1-Mathf.InverseLerp(1.8f,CrowdBlastRadius,distance);
            if(Hurt(peer,Mathf.CeilToInt(100*strength),(offset.normalized+Vector3.up*.3f)*6*strength)&&peer!=fromPeer)ConfirmPerson(fromPeer);
        }
        BlastPlayer(false,Position);
        if(session.Link.Together)BlastPlayer(true,session.Link.Friend.position);
        // A pedestrian's standing trigger is disabled when they fall. Query the
        // crowd directly so a packed group or a fallen NPC cannot drop out.
        foreach(var walker in session.Crowd.people){
            if(!walker || !walker.isActiveAndEnabled || (walker.CutMask&15)==15)continue;
            Vector3 offset=walker.MeleeTarget-center;
            if(offset.sqrMagnitude>CrowdBlastRadius*CrowdBlastRadius)continue;
            // Ragdolls share layer 11 with traffic. One victim must never shield the next.
            if(Physics.Linecast(center,walker.MeleeTarget,(1<<0)|(1<<2),QueryTriggerInteraction.Ignore))continue;
            int before=walker.Health;walker.BlastImpact(offset,1-Mathf.Clamp01(offset.magnitude/CrowdBlastRadius));
            if(walker.Health<before)ConfirmPerson(fromPeer);
        }
        // After the crowd, so the body an officer leaves behind is not struck twice by one blast.
        session.GetComponent<DriverCareer>()?.BlastOfficers(center,CrowdBlastRadius,fromPeer);
        foreach(var collider in Physics.OverlapSphere(center,2.2f,(1<<0)|(1<<11),QueryTriggerInteraction.Ignore)){
            var car=collider.GetComponentInParent<VehicleWear>();
            if(car){
                if(car==direct||car.Burning||collider.isTrigger||!(collider is BoxCollider||collider is CapsuleCollider||collider is SphereCollider))continue;
                var closest=collider.ClosestPoint(center);
                if((closest-center).sqrMagnitude>2.2f*2.2f)continue;
                if(Physics.Linecast(center,closest,out var wall,(1<<0)|(1<<2)|(1<<11),QueryTriggerInteraction.Ignore)&&wall.collider.GetComponentInParent<VehicleWear>()!=car)continue;
                Ignite(car);
            }
        }
    }
    void Ignite(VehicleWear car){
        if(car.Burning||car.Protected)return;
        if(car==session.Car.Wear){session.Car.Ignite();return;}
        if(session.Link.Peer&&car==session.Link.Peer.Wear){
            // One host decision per blast, including cars represented by several colliders.
            if(Time.time>=nextGuestIgnition){GuestCarBlasts++;nextGuestIgnition=Time.time+.20f;}
        }else{
            car.Ignite();

        }
    }
    float nextGuestIgnition;

    void ResolveSwing(Vector3 feet, Vector3 forward,Vector3 aim,bool fromPeer,bool blade)
    {
        if(session.Course && session.Course.Running)return;
        Vector3 origin=feet+Vector3.up*.95f;
        bool hit=false;
        if(session.Link.Together){
            Vector3 target=(fromPeer?Position:session.Link.Friend.position)+Vector3.up*.95f;
            Vector3 delta=target-origin;
            float reach=blade?2.1f:1.5f;
            if(delta.sqrMagnitude<=reach*reach && Vector3.Dot(forward,delta.normalized)>.4f &&
               !Physics.Linecast(origin,target,(1<<0)|(1<<2)|(1<<11),QueryTriggerInteraction.Ignore))
                {
                    bool guard=fromPeer?Guarding:session.Link.Friend.katana&&Time.time-peerGuardAt<.34f;
                    var facing=fromPeer?actor.forward:Quaternion.Euler(0,session.Link.Friend.yaw,0)*Vector3.forward;
                    if(guard&&Vector3.Dot(facing,-forward)>.25f){
                        Show("Parried");impacts.Clash(target);
                        parries++;
                    }else hit=Hurt(!fromPeer,blade?48:16,forward*(blade?4:2.6f));
                }
            if(hit&&!fromPeer)hitUntil=Time.time+.2f;
        }
        if(!blade)return;
        foreach(var walker in session.Crowd.people)
        {
            if(!walker || !walker.isActiveAndEnabled || walker.CutMask==CityWalker.AllCuts)continue;
            Vector3 head=walker.HeadCenter;
            Vector3 toHead=head-(feet+Vector3.up*1.44f);
            float along=Vector3.Dot(toHead,aim);
            bool headCut=(walker.CutMask&CityWalker.HeadCut)==0 && along>0 && (toHead-aim*along).sqrMagnitude<.16f*.16f;
            var target=headCut?head:walker.MeleeTarget;
            var offset=target-origin;
            var flat=Vector3.ProjectOnPlane(offset,Vector3.up);
            if(offset.sqrMagnitude>1.80f*1.80f || Mathf.Abs(offset.y)>1.15f || Vector3.Dot(forward,flat.normalized)<.42f)continue;
            if(Physics.Linecast(origin,target,out var cover,(1<<0)|(1<<2)|(1<<11),QueryTriggerInteraction.Ignore) && cover.collider.GetComponentInParent<CityWalker>()!=walker)continue;
            var strike=origin+forward*1.05f+Vector3.up*aim.y*.65f;
            walker.SlashImpact(forward,strike,aim.y<-.30f,headCut);hit=true;
        }
        session.Crowd.Feedback.Incident(feet,StreetEvent.BladeSwing,null,fromPeer?session.Link.Peer.Avatar:actor);
        if(hit)session.Crowd.Feedback.Incident(feet,StreetEvent.PersonHit);
    }
}
