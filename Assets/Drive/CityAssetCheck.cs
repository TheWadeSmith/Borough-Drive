using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Febucci.TextAnimatorForUnity.TextMeshPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;

// Standalone regression, enabled only by -cityAssetCheck <output directory>.
public sealed class CityAssetCheck : MonoBehaviour
{
    string folder,role;
    readonly List<string> results=new();
    bool failed;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Launch()
    {
        var args=Environment.GetCommandLineArgs();
        int i=Array.IndexOf(args,"-cityAssetCheck");
        string peerRole=null;
        if(i<0 && Array.IndexOf(args,"-residentCheck") >= 0) {
            i=Array.IndexOf(args,"-residentCheck");
            peerRole="residents";
        }
        if(i<0){
            i=Array.IndexOf(args,"-cityAssetPair");
            if(i<0||i+2>=args.Length)return;
            peerRole=args[i+2];
        }
        if(i+1>=args.Length)return;
        var check=new GameObject("Imported asset check").AddComponent<CityAssetCheck>();
        check.role=peerRole;
        check.folder=Path.GetFullPath(args[i+1]);
        Application.runInBackground=true;
    }
    void Report(bool pass,string detail)
    {
        failed|=!pass;
        results.Add((pass?"PASS ":"FAIL ")+detail);
        File.WriteAllLines(Path.Combine(folder,(role??"checks")+".txt"),results);
    }
    IEnumerator CheckPair(DistrictSession session)
    {
        bool host=role=="host";
        var net=session.Link;
        string port=Path.Combine(folder,"port");
        float end=Time.realtimeSinceStartup+45;
        if(host){
            net.Host(System.Net.IPAddress.Loopback,0);
            File.WriteAllText(port,net.BoundPort.ToString());
        }else{
            while(!File.Exists(port)&&Time.realtimeSinceStartup<end)yield return null;
            if(File.Exists(port))net.Join("127.0.0.1",int.Parse(File.ReadAllText(port)));
        }
        while(!net.Together&&Time.realtimeSinceStartup<end)yield return null;
        Report(net.Together,"Loopback host and guest connected");
        if(net.Together){
            yield return new WaitForSecondsRealtime(.5f);
            var local=session.Car.GetComponentInChildren<SkinnedMeshRenderer>(true);
            var remote=net.Peer.GetComponentInChildren<SkinnedMeshRenderer>(true);
            string own=host?"m008":"m016",friend=host?"m016":"m008";
            Report(local&&local.name.Contains(own)&&remote&&remote.name.Contains(friend),"Local and remote suits in the correct driver seats");
            File.WriteAllText(Path.Combine(folder,role+".seated"),"ok");
            string other=host?"guest":"host";
            while(!File.Exists(Path.Combine(folder,other+".seated"))&&Time.realtimeSinceStartup<end)yield return null;
            bool exiting=session.Foot.Interact();
            while(exiting&&(session.Foot.Mode!=DriverMode.Walking||!net.Peer||!net.Peer.FootCollider.enabled)&&Time.realtimeSinceStartup<end)yield return null;
            var walker=local?local.GetComponentInParent<CharacterController>():null;
            bool localWalking=exiting&&session.Foot.Mode==DriverMode.Walking&&walker&&walker.enabled&&local.gameObject.activeInHierarchy;
            bool peerWalking=net.Peer&&net.Peer.FootCollider.enabled&&remote&&remote.gameObject.activeInHierarchy&&remote.transform.IsChildOf(net.Peer.FootCollider.transform);
            Report(localWalking&&peerWalking,"Local and remote suited men after leaving both cars (local "+localWalking+", remote "+peerWalking+")");
            File.WriteAllText(Path.Combine(folder,role+".walked"),"ok");
            while(!File.Exists(Path.Combine(folder,other+".walked"))&&Time.realtimeSinceStartup<end)yield return null;
            int before=net.Friend.shots;
            session.Foot.SetDrawn(true);
            yield return new WaitForSecondsRealtime(.50f);
            session.Foot.Fire(Vector3.up);
            float shotDeadline=Time.realtimeSinceStartup+5;
            while(net.Together&&net.Friend.shots==before&&Time.realtimeSinceStartup<shotDeadline)yield return null;
            Report(net.Together&&net.Friend.shots!=before&&net.Peer.SidearmKick>0,"Remote discharge starts the other driver's recoil");
            var remoteTracer=session.Foot.transform.Find("Friend tracer").GetComponent<LineRenderer>();
            Report(remoteTracer.GetPosition(1)!=remoteTracer.GetPosition(0),"Remote shot produces a distinct travelling tracer");
            File.WriteAllText(Path.Combine(folder,role+".fired"),"ok");
            while(!File.Exists(Path.Combine(folder,other+".fired"))&&Time.realtimeSinceStartup<shotDeadline)yield return null;
            // Put both walking controllers on a separate test deck to keep traffic out of the line of sight.
            Vector3 center=new Vector3(session.Map.spawn[0],410,session.Map.spawn[1]);
            var deck=GameObject.CreatePrimitive(PrimitiveType.Cube);deck.transform.position=center-Vector3.up*.5f;
            deck.transform.localScale=new Vector3(12,1,12);
            var cover=GameObject.CreatePrimitive(PrimitiveType.Cube);cover.transform.position=center+Vector3.up;
            cover.transform.localScale=new Vector3(4,2,.4f);
            walker.enabled=false;walker.transform.position=center+Vector3.forward*(host?2:-2)+Vector3.up*.04f;walker.enabled=true;
            Physics.SyncTransforms();
            float stagedUntil=Time.realtimeSinceStartup+6;
            while(Mathf.Abs(net.Friend.position.y-410)>1&&Time.realtimeSinceStartup<stagedUntil)yield return null;
            yield return new WaitForSecondsRealtime(.55f);
            int hp=host?session.Foot.Health:session.Foot.PeerHealth;
            if(!host)session.Foot.Fire(Vector3.forward);
            else{
                float coverEnd=Time.realtimeSinceStartup+3;
                while(net.Friend.shots<2&&Time.realtimeSinceStartup<coverEnd)yield return null;
            }
            yield return new WaitForSecondsRealtime(.4f);
            Report((host?session.Foot.Health:session.Foot.PeerHealth)==hp,"Solid cover blocks the guest shot");
            cover.SetActive(false);Physics.SyncTransforms();
            File.WriteAllText(Path.Combine(folder,role+".clear"),"ok");
            while(!File.Exists(Path.Combine(folder,other+".clear"))&&Time.realtimeSinceStartup<stagedUntil+5)yield return null;
            if(!host)session.Foot.Fire(Vector3.forward);
            float hitDeadline=Time.realtimeSinceStartup+4;
            while((host?session.Foot.Health:session.Foot.PeerHealth)==hp&&Time.realtimeSinceStartup<hitDeadline)yield return null;
            Report((host?session.Foot.Health:session.Foot.PeerHealth)==hp-34,"Open shot applies one host-authoritative hit on both players");
            File.WriteAllText(Path.Combine(folder,role+".hit"),"ok");
            while(!File.Exists(Path.Combine(folder,other+".hit"))&&Time.realtimeSinceStartup<hitDeadline+2)yield return null;
            Vector3 vehicleAt=center+Vector3.right*3;
            if(host){
                session.Car.SetImmunity(false);session.Car.Repair();
                session.Car.Unstuck(vehicleAt+Vector3.up*.08f,Quaternion.identity);
            }else{
                walker.enabled=false;walker.transform.position=center-Vector3.right*.8f+Vector3.forward*1.29f+Vector3.up*.08f;walker.enabled=true;
            }
            yield return new WaitForSecondsRealtime(.85f);
            if(!host){
                Vector3 target=net.Peer.Wear.WheelCenter(0);
                session.Foot.Fire((target-session.Foot.Position-Vector3.up*1.44f).normalized);
            }
            var observed=host?session.Car.Wear:net.Peer.Wear;
            float tireDeadline=Time.realtimeSinceStartup+4;
            while(!observed.Flat(0)&&Time.realtimeSinceStartup<tireDeadline)yield return null;
            Report(observed.FlatMask==1,"Guest shot punctures the host car and the same corner is visible to both players");
            File.WriteAllText(Path.Combine(folder,role+".flat"),"ok");
            while(!File.Exists(Path.Combine(folder,other+".flat"))&&Time.realtimeSinceStartup<tireDeadline+2)yield return null;
            session.Foot.SetDrawn(false);
            float stowDeadline=Time.realtimeSinceStartup+4;
            while(!net.Friend.holstered&&Time.realtimeSinceStartup<stowDeadline)yield return null;
            yield return new WaitForSecondsRealtime(.35f);
            bool peerHasGun=Array.Exists(net.Peer.FootCollider.GetComponentsInChildren<Transform>(),t=>t.name=="Glock sidearm");
            Report(net.Friend.holstered&&!peerHasGun,"Peer sees the pistol holstered");
            File.WriteAllText(Path.Combine(folder,role+".stow"),"ok");
            while(!File.Exists(Path.Combine(folder,other+".stow"))&&Time.realtimeSinceStartup<stowDeadline+2)yield return null;
            int slot=0;var traffic=session.Traffic.VehicleTransform(slot);
            if(!host&&traffic){
                var tr=traffic.transform;
                session.Car.Unstuck(tr.position+tr.forward*5+Vector3.up*.15f,tr.rotation);
                session.Traffic.CollisionAt((byte)slot,tr.TransformPoint(new Vector3(0,.6f,1.9f)),tr.forward,60);
            }
            float damageDeadline=Time.realtimeSinceStartup+5;
            var npcWear=traffic?traffic.GetComponent<VehicleWear>():null;
            while(npcWear&&npcWear.Condition>43&&Time.realtimeSinceStartup<damageDeadline)yield return null;
            Report(npcWear&&npcWear.Condition<=43&&npcWear.SmokeLevel>0,"Guest traffic collision report reaches the host and replicates smoking bodywork");
            var curb=System.Array.Find(session.Furniture.GetComponentsInChildren<FurnitureTile>(true),x=>x.standalone==(session.Map.streetObjects?.Length??0));
            int curbId=curb?curb.standalone:-1;
            if(host&&curb)session.Furniture.Crash(curbId,Vector3.right*15);
            float curbDeadline=Time.realtimeSinceStartup+4;
            while(!session.Furniture.Broken(curbId)&&Time.realtimeSinceStartup<curbDeadline)yield return null;
            Report(session.Furniture.Broken(curbId)&&curb&&!curb.gameObject.activeSelf,"Both peers remove the same struck curb prop");
            File.WriteAllText(Path.Combine(folder,role+".smoke"),"ok");
            while(!File.Exists(Path.Combine(folder,other+".smoke"))&&Time.realtimeSinceStartup<damageDeadline+2)yield return null;
            Destroy(cover);Destroy(deck);
        }
        net.Leave();
        Application.Quit(failed?4:0);
    }
    void CheckPedestrianImpacts(DistrictSession session)
    {
        var impacts = session.Crowd.Feedback.Impacts;
        var car = session.Car.transform;
        var front = car.position + car.forward * 2f;
        string[] families = { "Light", "Medium", "Heavy", "Body" };
        float[] speeds = { 2f, 8f, 16f, 4f };
        bool rotates = true;
        for (int family = 0; family < families.Length; family++) {
            int count = family == 3 ? 3 : 5, previous = -1;
            for (int cycle = 0; cycle < 3; cycle++) {
                var seen = new HashSet<int>();
                for (int n = 0; n < count; n++) {
                    int cue = impacts.Choose(car.forward * speeds[family], family == 3 ? null : car, front);
                    var clip = Resources.Load<AudioClip>("Pedestrians/Impacts/" + families[family] + (cue % 5 + 1));
                    rotates &= cue / 5 == family && cue != previous && seen.Add(cue) && clip && clip.samples > 0 && clip.channels == 1;
                    previous = cue;
                }
            }
        }
        int glancing = impacts.Choose(car.forward * 12f, car, car.position + car.right);
        Report(rotates && glancing < 5, "18 mono impact takes rotate without adjacent repeats; a fast glancing contact selects light foley");

        var people = session.Crowd.people;
        var host = Array.Find(people, p => p && p.isActiveAndEnabled && !p.Down);
        var guest = Array.Find(people, p => p && p != host && p.isActiveAndEnabled && !p.Down);
        if (!host || !guest) { Report(false, "No pedestrians for impact snapshot check"); return; }
        bool CopySnapshot() {
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes);
            host.Write(writer, false);
            bytes.Position = 0;
            using var reader = new BinaryReader(bytes);
            return guest.Read(reader, (int)bytes.Length) && bytes.Position == bytes.Length;
        }
        var emitters = Array.FindAll(session.Crowd.GetComponentsInChildren<AudioSource>(), a => a.name == "Pedestrian impact audio");
        void Clear() { foreach (var emitter in emitters) { emitter.Stop(); emitter.clip = null; } }
        AudioSource Playing() => Array.Find(emitters, a => a.isPlaying);
        var point = host.transform.position;
        session.lens.transform.position = point + Vector3.up * 2f;
        bool synced = CopySnapshot();
        Clear();
        var direction = Vector3.ProjectOnPlane(point - car.position, Vector3.up).normalized;
        host.Impact(direction * 8f, car);
        var source = Playing();
        var local = source ? source.clip : null;
        Clear();
        synced &= CopySnapshot();
        var remote = Playing();
        bool matches = local && local.name.StartsWith("Medium") && remote && remote.clip == local;
        Clear();
        synced &= CopySnapshot();
        Report(synced && matches && !Playing(), "Host and snapshot receiver played the same medium impact once: " + (local ? local.name : "missing"));
    }

    IEnumerator CheckResidents(DistrictSession session) {
        var crowd = session.Crowd;
        var bank = new PedestrianVoiceBank();
        string[] names = { "Meera Shah", "Arjun Nair", "Riya Verma", "Kabir Sethi" };
        var center = session.Car.transform.position + session.Car.transform.forward * 8;
        var side = session.Car.transform.right;
        var forward = session.Car.transform.forward;
        float revealDeadline=Time.realtimeSinceStartup+5f;
        while (session.lens.cullingMask==0 && Time.realtimeSinceStartup<revealDeadline) yield return null;
        Report(session.lens.cullingMask!=0,"Street camera is visible after the title transition");
        var display = new GameObject("Resident wardrobe check");
        for (int n=0;n<names.Length;n++) {
            var resident=Array.Find(crowd.people,p=>p && p.OutfitName==names[n]);
            Report(resident,"Spawned regular pedestrian "+names[n]);
            if (!resident) continue;
            var anchor=new GameObject(names[n]).transform;
            anchor.SetParent(display.transform);
            Vector3 at=center+side*((n-1.5f)*.88f);
            if(Physics.Raycast(at+Vector3.up*3,Vector3.down,out var ground,8,1))at.y=ground.point.y;
            anchor.SetPositionAndRotation(at,Quaternion.LookRotation(-forward));
            var rig=new WalkerRig(anchor,crowd.Outfits[resident.Id%crowd.Outfits.Length]);
            rig.Walk(n*.91f,.35f,0);
            bool rotated=true;
            foreach(PedestrianVoiceBank.Cue cue in Enum.GetValues(typeof(PedestrianVoiceBank.Cue))) {
                var a=bank.Next(resident.Id,(int)cue,names[n]);
                var b=bank.Next(resident.Id,(int)cue,names[n]);
                rotated &= a && b && a!=b && a.channels==1 && b.samples>0;
            }
            var ownContacts=Resources.LoadAll<AudioClip>("Pedestrians/Voices/"+names[n].Split(' ')[0]+"/Contact");
            rotated &= Array.IndexOf(ownContacts,bank.Next(resident.Id,(int)PedestrianVoiceBank.Cue.Contact,names[n]))>=0;
            Report(rotated,names[n]+" uses their own Indian English contact voice and distinct takes for each reaction");
        }
        DriveSmoke.Capture(session.lens,center-forward*3.1f+Vector3.up*1.48f,center+Vector3.up*.97f,Path.Combine(folder,"residents.jpg"));
        Destroy(display);
        var target=Array.Find(crowd.people,p=>p && p.CanReact && p.OutfitName=="Riya Verma");
        if(!target){Report(false,"Missing live reaction subject");yield break;}
        Vector3 point=target.transform.position;
        session.Car.Unstuck(point-target.transform.right*6+Vector3.up*.6f,target.transform.rotation);
        session.lens.transform.position=point+Vector3.up*2;
        target.Notice(StreetEvent.ClosePass,point+target.transform.forward,target.transform.right,null);
        var emitters=Array.FindAll(crowd.GetComponentsInChildren<AudioSource>(),a=>a.name=="Pedestrian reaction audio");
        AudioSource Heard(AudioClip[] pool)=>Array.Find(emitters,e=>e.isPlaying && Array.IndexOf(pool,e.clip)>=0);
        var flinches=new List<AudioClip>(Resources.LoadAll<AudioClip>("Pedestrians/Voices/Riya/Flinch"));
        flinches.Add(Resources.Load<AudioClip>("Pedestrians/Brace"));
        Report(Heard(flinches.ToArray()),"A close pass plays a flinch");
        target.Impact(Vector3.forward*2);
        var contacts=Resources.LoadAll<AudioClip>("Pedestrians/Voices/Riya/Contact");
        var cry=Heard(contacts);
        Report(cry && cry.spatialBlend==1 && cry.outputAudioMixerGroup.name=="Voices","A bump interrupts the flinch with a spatialized contact voice");
        yield return null;
        Report(target.Down && Heard(contacts),"Contact voice continues through the fall");
        bool scuff=false, effort=false;
        var effects=Array.FindAll(crowd.GetComponentsInChildren<AudioSource>(),a=>a.name=="Pedestrian impact audio");
        var recovery=new List<AudioClip>(Resources.LoadAll<AudioClip>("Pedestrians/Voices/Riya/Effort"));
        recovery.Add(Resources.Load<AudioClip>("Pedestrians/Protest"));
        float until=Time.realtimeSinceStartup+9;
        while(Time.realtimeSinceStartup<until && !(scuff && effort)) {
            session.lens.transform.position=point+Vector3.up*2;
            scuff |= Array.Exists(effects,e=>e.isPlaying && e.clip.name=="RecoveryStep");
            effort |= Heard(recovery.ToArray())!=null;
            yield return null;
        }
        Report(scuff && effort,"Standing back up plays a shoe scuff and a separate effort voice");
    }

    IEnumerator Start()
    {
        Directory.CreateDirectory(folder);
        yield return DriveSmoke.LoadForCheck();
        var session=FindAnyObjectByType<DistrictSession>();
        if(role=="residents"){yield return CheckResidents(session); Application.Quit(failed?2:0);yield break;}
        if(role!=null){yield return CheckPair(session);yield break;}
        var car=session.Car;
        car.SetModel(DriveCar.SportModel,false);
        car.SetPaint(2,false);
        var hud=session.GetComponent<DriveHud>();
        hud.Arrived(session.DistrictName);
        yield return new WaitForSecondsRealtime(.45f);
        var label=FindAnyObjectByType<TextAnimator_TMP>();
        string rendered=label?label.TMProComponent.GetParsedText():"";
        Report(rendered==session.DistrictName,"Febucci notice reads ["+rendered+"]");
        bool fleetValid=true;
        var fleet=CityFleet.Current;
        for(int i=0;i<DriveCar.Models.Length;i++){
            car.SetModel(i,false);
            car.SetPaint((i*4+2)%CoupeBody.PaintNames.Length,false);
            var body=car.transform.Find("Vehicle bodywork/"+DriveCar.Models[i]);
            var src=fleet.vehicles[i];
            fleetValid&=body&&body.GetComponent<MeshFilter>().sharedMesh==src.shell&&src.leftDoor.vertexCount>0&&src.rightDoor.vertexCount>0&&TrafficBody.MeshFor(i).vertexCount>=src.shell.vertexCount/2;
            var eye=car.transform.TransformPoint(new Vector3(-3.5f,1.62f,4.8f));
            DriveSmoke.Capture(session.lens,eye,car.transform.TransformPoint(Vector3.up*.88f),Path.Combine(folder,"Fleet-"+i+".jpg"));
        }
        Report(fleetValid,"Eight collection player bodies, articulated doors and baked traffic meshes");
        car.SetModel(0,false);car.SetPaint(2,false);
        var target=car.transform.TransformPoint(new Vector3(0,.83f,0));
        var offset=car.transform.TransformDirection(new Vector3(-3.2f,1.15f,4.7f));
        if(Physics.SphereCast(target,.12f,offset.normalized,out var wall,offset.magnitude,1))
            offset=offset.normalized*Mathf.Max(.6f,wall.distance-.16f);
        DriveSmoke.Capture(session.lens,target+offset,target,Path.Combine(folder,"Sedan.jpg"));
        DriveSmoke.Capture(session.lens,car.transform.TransformPoint(new Vector3(3.50f,1.47f,-4.55f)),target,Path.Combine(folder,"Sedan-rear.jpg"));
        var edge=car.transform.position+Vector3.up*1.8f;
        var outward=Vector3.back;
        float best=-1;
        foreach(var road in session.Map.roads){
            for(int end=0;end<2;end++){
                var pts=road.points;if(pts.Length<2)continue;
                var tip=pts[end==0?0:pts.Length-1];
                var near=pts[end==0?1:pts.Length-2];
                var line=(tip-near).normalized;
                bool xFace=Mathf.Abs(tip.x)/session.Map.halfX>Mathf.Abs(tip.y)/session.Map.halfZ;
                float margin=xFace?session.Map.halfX-Mathf.Abs(tip.x):session.Map.halfZ-Mathf.Abs(tip.y);
                var normal=xFace?new Vector2(Mathf.Sign(tip.x),0):new Vector2(0,Mathf.Sign(tip.y));
                float facing=Vector2.Dot(normal,line);
                if(margin>7||facing<.65f)continue;
                var roadPoint=tip-line*32;var eye=new Vector3(roadPoint.x,session.Map.ground.Height(roadPoint.x,roadPoint.y)+2.2f,roadPoint.y);
                var ray=new Vector3(line.x,0,line.y);
                if(Physics.CheckSphere(eye,.35f,1)||Physics.Raycast(eye,ray,30,1))continue;
                float score=facing+Mathf.Min(Vector2.Distance(near,tip),40)*.015f;
                if(score>best){best=score;edge=eye;outward=ray;}
            }
        }
        DriveSmoke.Capture(session.lens,edge,edge+outward*40,Path.Combine(folder,"Map-edge-day.jpg"));
        float endX=Mathf.Abs(outward.x)>.0001f?(session.Map.halfX-Mathf.Sign(outward.x)*edge.x)/Mathf.Abs(outward.x):float.PositiveInfinity;
        float endZ=Mathf.Abs(outward.z)>.0001f?(session.Map.halfZ-Mathf.Sign(outward.z)*edge.z)/Mathf.Abs(outward.z):float.PositiveInfinity;
        var nearEdge=edge+outward*Mathf.Max(0,Mathf.Min(endX,endZ)-2.5f);
        nearEdge.y=session.Map.ground.Height(nearEdge.x,nearEdge.z)+1.65f;
        DriveSmoke.Capture(session.lens,nearEdge,nearEdge+outward*4+Vector3.down*.75f,Path.Combine(folder,"Map-edge-close.jpg"));
        bool oldNight=session.Extras.Night;
        session.Extras.SetNight(true);
        DriveSmoke.Capture(session.lens,edge,edge+outward*40,Path.Combine(folder,"Map-edge-night.jpg"));
        session.Extras.SetNight(oldNight);
        var seated=car.GetComponentInChildren<SkinnedMeshRenderer>();
        Report(seated&&Array.Exists(CityFleet.Current.host.GetComponentsInChildren<SkinnedMeshRenderer>(true),skin=>skin.sharedMesh==seated.sharedMesh),"Collection driver in the Sedan");
        bool ramps=session.Extras.Ramps;
        session.Extras.SetRamps(true);
        var cone=GameObject.Find("Ramp approach cone");
        Report(cone&&cone.GetComponent<MeshFilter>().sharedMesh==CityAssetSet.Current.trafficCone,
            "Fantastic City Generator cones on active ramps");
        session.Extras.SetRamps(ramps);
        var assets=CityAssetSet.Current;
        Report(assets.pavement.Length==4&&Array.TrueForAll(assets.pavement,c=>c&&c.samples>0)&&assets.navigate&&assets.confirm&&assets.ready,"Footstep and interface clips");
        var ambience=session.GetComponent<DistrictAmbience>();
        Report(Array.Exists(ambience.GetComponents<AudioSource>(),source=>source.clip==Resources.Load<AudioClip>("Ambience/StreetAir")&&source.isPlaying),
            "Quiet street air");
        var streetVoices = new PedestrianVoiceBank();
        var heardLines = new HashSet<AudioClip>();
        for (int actor = 0; actor < 4; actor++)
        for (int reaction = 0; reaction < 4; reaction++)
        for (int take = 0; take < 4; take++)
        {
            var line = streetVoices.Next(actor, reaction);
            if (line && line.samples > 0 && line.channels == 1) heardLines.Add(line);
        }
        Report(heardLines.Count == 64, heardLines.Count + " distinct spatial pedestrian lines in the first rotations");
        bool grass=false;
        foreach(var renderer in FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None)){
            var material=renderer.sharedMaterial;
            if(material&&material.HasProperty("_BDTurf")&&material.GetTexture("_BDTurf")==assets.turf){grass=true;break;}
        }
        Report(grass,"Terrain Sample grass on active district material");
        var gait=StreetGait.Current;
        var suitedGait=Resources.Load<StreetGait>("Drivers/HostGait");
        bool moves=gait&&gait.Ready&&suitedGait&&suitedGait.Ready&&suitedGait.backward.Ready&&suitedGait.left.Ready&&suitedGait.right.Ready;
        if(moves){
            foreach(var cycle in new[]{suitedGait.walking,suitedGait.running}){
                var stance=new StreetGait.Sample(cycle,0);var swing=new StreetGait.Sample(cycle,.5f);
                moves&=Quaternion.Angle(stance.Joint(8),swing.Joint(8))>8&&Quaternion.Angle(stance.Joint(4),swing.Joint(4))>4;
            }
        }
        Report(moves,"Retargeted walk and run move hips, arms and legs; player has lateral and backward clips");
        var drops=session.Crowd.Drops;
        Vector3 point=car.transform.TransformPoint(new Vector3(2,.7f,1));
        drops.Emit(point,Vector3.down*2);
        yield return new WaitForSeconds(.9f);
        var deck=drops.transform.Find("Pavement and wall spatters").GetComponent<MeshRenderer>();
        Report(drops.SurfaceMarks>0&&deck.sharedMaterial.GetTexture("_Splatter")==assets.splatter,"HIVEMIND material and persistent pavement marks");
        bool exited=session.Foot.Interact();
        yield return new WaitForSeconds(1.4f);
        var local=session.Foot.GetComponentInChildren<CharacterController>().transform;
        var partner=new GameObject("Guest model validation").transform;
        partner.SetPositionAndRotation(local.position+local.right*.90f,local.rotation);
        var guestRig=WalkerRig.Driver(partner,true);
        guestRig.Walk(0,0,-.035f);
        var localSkin=local.GetComponentInChildren<SkinnedMeshRenderer>();
        var guestSkin=partner.GetComponentInChildren<SkinnedMeshRenderer>();
        Report(localSkin&&localSkin.name.Contains("m008")&&guestSkin&&guestSkin.name.Contains("m016"),"Distinct suited host and guest on foot");
        var peopleTarget=local.position+local.right*.45f+Vector3.up*.99f;
        DriveSmoke.Capture(session.lens,peopleTarget+local.forward*3.05f+Vector3.up*.15f,peopleTarget,Path.Combine(folder,"Drivers.jpg"));
        var away=Vector3.ProjectOnPlane(local.position-car.transform.position,Vector3.up).normalized;
        partner.position=local.position+away*.65f+local.forward*2;
        if(Physics.Raycast(partner.position+Vector3.up,Vector3.down,out var floor,3,1))partner.position=floor.point+Vector3.up*.035f;
        foreach(var skin in partner.GetComponentsInChildren<SkinnedMeshRenderer>())skin.updateWhenOffscreen=true;
        for(int motion=0;motion<2;motion++){
            for(int frame=0;frame<12;frame++){
                float phase=frame*Mathf.PI/6;
                guestRig.Walk(phase,motion==0?1.86f:5.35f,-.035f);
                yield return null;
                var center=partner.position+Vector3.up*.94f;
                DriveSmoke.Capture(session.lens,center+away*2.52f+partner.forward*.71f,center,Path.Combine(folder,(motion==0?"Walk-":"Run-")+frame.ToString("00")+".jpg"));
            }
        }
        Destroy(partner.gameObject);
        var keyboard=InputSystem.AddDevice<Keyboard>();
        InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.W));
        bool heard=false;
        for(float end=Time.unscaledTime+2;Time.unscaledTime<end;){
            var step=session.Foot.GetComponentInChildren<CharacterController>().GetComponent<AudioSource>();
            heard|=step.isPlaying;
            yield return null;
        }
        InputSystem.QueueStateEvent(keyboard,new KeyboardState());
        Report(exited&&session.Foot.Mode==DriverMode.Walking&&heard,"Driver door, on-foot movement and audible-source playback");
        var foot=session.Foot;
        Report(!foot.Drawn&&!foot.Fire(Vector3.up)&&!foot.StartRecharge(),"Driver exits holstered and cannot fire or reload");
        InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.H));yield return new WaitForSeconds(.42f);
        InputSystem.QueueStateEvent(keyboard,new KeyboardState());yield return null;
        Report(foot.WeaponReady&&!foot.Snapshot().holstered,"Keyboard draw equips the pistol");
        var rangeStop=GameObject.CreatePrimitive(PrimitiveType.Cube);
        var shotOrigin=foot.Position+Vector3.up*1.44f;
        rangeStop.transform.position=shotOrigin+Vector3.up*8;
        Physics.SyncTransforms();
        bool one=foot.Fire(Vector3.up)&&!foot.Fire(Vector3.up);
        var tracer=foot.transform.Find("Driver tracer").GetComponent<LineRenderer>();
        Vector3 initialHead=tracer.GetPosition(1);
        bool lit=tracer.enabled;
        yield return null;
        Report(lit&&tracer.enabled&&(tracer.GetPosition(1)-initialHead).sqrMagnitude>.001f,"Round travels away from the muzzle on successive frames");
        float deadline=Time.unscaledTime+.5f;while(tracer.enabled&&Time.unscaledTime<deadline)yield return null;
        var expectedStop=rangeStop.GetComponent<Collider>().ClosestPoint(shotOrigin);
        Report(Vector3.Distance(expectedStop,tracer.GetPosition(1))<.04f,"Tracer ends at the first blocking surface");
        Destroy(rangeStop);
        Report(one&&foot.Charge==FootDriver.CellCapacity-1,"One round consumed; repeat during cooldown rejected");
        Report(foot.StartRecharge()&&!foot.Fire(Vector3.up)&&foot.Recharging,"Reload locks firing");
        InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.H));yield return new WaitForSeconds(.4f);
        Report(!foot.Drawn&&!foot.Recharging&&foot.Charge==FootDriver.CellCapacity-1&&!foot.Fire(Vector3.up),"Holster cancels an unfinished reload and preserves rounds");
        InputSystem.QueueStateEvent(keyboard,new KeyboardState());yield return new WaitForSeconds(.08f);
        InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.H));yield return new WaitForSeconds(.4f);
        InputSystem.QueueStateEvent(keyboard,new KeyboardState());foot.StartRecharge();
        yield return new WaitForSeconds(FootDriver.RechargeDuration+.15f);
        Report(!foot.Recharging&&foot.Charge==FootDriver.CellCapacity,"Reload restores the full magazine");
        var mouse=InputSystem.AddDevice<Mouse>();
        float previousCaptureStep=Time.captureDeltaTime;
        Time.captureDeltaTime=1f/60;
        InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.W,Key.LeftShift));
        yield return new WaitForSeconds(.42f);
        float sprintSpeed=foot.Speed;
        float chaseDistance=Vector3.Distance(session.lens.transform.position,local.position+Vector3.up*1.48f);
        InputSystem.QueueStateEvent(mouse,new MouseState().WithButton(MouseButton.Right));
        float focusDeadline=Time.time+1;
        while(!foot.Focusing&&Time.time<focusDeadline)yield return null;
        yield return new WaitForEndOfFrame();
        float firstAimDistance=Vector3.Distance(session.lens.transform.position,local.position+Vector3.up*1.48f);
        yield return new WaitForSeconds(.75f);
        float aimDistance=Vector3.Distance(session.lens.transform.position,local.position+Vector3.up*1.48f);
        Report(sprintSpeed>4&&foot.Speed>.8f&&foot.Speed<1.5f&&firstAimDistance<chaseDistance-.03f&&firstAimDistance>aimDistance+.3f,
            $"Sprint into shoulder aim: speed {sprintSpeed:F2} to {foot.Speed:F2} m/s, camera {chaseDistance:F2} / {firstAimDistance:F2} / {aimDistance:F2} m");
        Time.captureDeltaTime=previousCaptureStep;
        InputSystem.QueueStateEvent(keyboard,new KeyboardState());
        Report(foot.Focusing&&session.lens.fieldOfView<57,"Shoulder aim and focused field of view");
        var centerAim=local.position+Vector3.up*1.14f;
        DriveSmoke.Capture(session.lens,centerAim+local.forward*2.4f+local.right*.9f,centerAim,Path.Combine(folder,"Pistol stance.jpg"));
        var pistol=Array.Find(local.GetComponentsInChildren<Transform>(),t=>t.name=="Glock sidearm");
        bool modelReady=pistol&&pistol.Find("Slide")&&pistol.Find("Frame");
        Report(modelReady&&pistol.Find("Inserted magazine").gameObject.activeInHierarchy,"Suited driver equipped frame, slide and seated magazine");
        if(modelReady){
            var center=pistol.TransformPoint(new Vector3(0,.03f,.035f));
            var eye=center+pistol.right*.65f+pistol.forward*.23f+pistol.up*.13f;
            DriveSmoke.Capture(session.lens,eye,center,Path.Combine(folder,"Pistol in hand.jpg"));
        }
        InputSystem.QueueStateEvent(mouse,new MouseState());yield return null;
        var pad=InputSystem.AddDevice<Gamepad>();
        InputSystem.QueueStateEvent(pad,new GamepadState{leftTrigger=1,rightTrigger=1});
        float shotDeadline=Time.time+.5f;
        while(foot.Charge==FootDriver.CellCapacity&&Time.time<shotDeadline)yield return null;
        var flash=foot.transform.Find("Driver muzzle flash").GetComponent<LineRenderer>();
        Report(flash.enabled&&Vector3.Distance(flash.GetPosition(0),flash.GetPosition(1))<.12f&&
            flash.GetComponent<AudioSource>().isPlaying,"The shot plays a spatial report with a short muzzle flash");
        yield return new WaitForSeconds(.68f);
        Report(foot.Charge==FootDriver.CellCapacity-1&&foot.Focusing&&car.PadActive,"Holding the controller trigger fires exactly one shot");
        for(int i=0;i<FootDriver.CellCapacity;i++){
            InputSystem.QueueStateEvent(pad,new GamepadState{leftTrigger=1});yield return new WaitForSeconds(.08f);
            InputSystem.QueueStateEvent(pad,new GamepadState{leftTrigger=1,rightTrigger=1});
            yield return new WaitForSeconds(.32f);
        }
        Report(foot.Recharging&&foot.Charge==0,"Separate trigger presses empty the magazine and the next press starts a reload");
        if(modelReady){
            var chest=local.position+Vector3.up*1.28f;
            Report(pistol.Find("Spare")&&pistol.Find("Spare").gameObject.activeInHierarchy&&!pistol.Find("Inserted magazine").gameObject.activeSelf,"Reload opens the grip and shows the replacement magazine in the support hand");
            DriveSmoke.Capture(session.lens,chest+local.forward*1.52f+local.right*.95f,chest,Path.Combine(folder,"Pistol reload.jpg"));
        }
        InputSystem.QueueStateEvent(pad,new GamepadState());yield return null;
        session.Foot.ResetToCar();
        Report(!foot.Focusing&&!foot.Recharging&&foot.Charge==0,"Boarding cancels aim and a partial reload");
        InputSystem.RemoveDevice(pad);
        var barrier=GameObject.CreatePrimitive(PrimitiveType.Cube);
        Vector3 origin=car.transform.position+Vector3.up*80;
        barrier.transform.position=origin+Vector3.forward*6;
        barrier.transform.localScale=new Vector3(8,8,.5f);
        car.Body.position=origin;
        car.Body.rotation=Quaternion.identity;
        car.Body.angularVelocity=Vector3.zero;
        car.Body.linearVelocity=Vector3.forward*13;
        float response=0;
        for(float end=Time.time+1.1f;Time.time<end;){
            yield return null;
            response=Mathf.Max(response,Mathf.Abs(car.ImpactPitch(0)));
        }
        Report(response>.02f&&response<=1.5f,"Feel impact spring peaked at "+response.ToString("F2")+" degrees");
        Destroy(barrier);
        CheckPedestrianImpacts(session);
        Application.Quit(failed?4:0);
    }
}
