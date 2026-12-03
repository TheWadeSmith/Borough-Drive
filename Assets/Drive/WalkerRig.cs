using System.IO;
using UnityEngine;

public sealed class WalkerRig
{
    const int Count=11;
    static readonly HumanBodyBones[] Bones={HumanBodyBones.Hips,HumanBodyBones.Spine,HumanBodyBones.Head,HumanBodyBones.LeftUpperArm,HumanBodyBones.LeftLowerArm,HumanBodyBones.RightUpperArm,HumanBodyBones.RightLowerArm,HumanBodyBones.LeftUpperLeg,HumanBodyBones.LeftLowerLeg,HumanBodyBones.RightUpperLeg,HumanBodyBones.RightLowerLeg};
    static readonly HumanBodyBones[] Ends={HumanBodyBones.Spine,HumanBodyBones.Neck,HumanBodyBones.LastBone,HumanBodyBones.LeftLowerArm,HumanBodyBones.LeftHand,HumanBodyBones.RightLowerArm,HumanBodyBones.RightHand,HumanBodyBones.LeftLowerLeg,HumanBodyBones.LeftFoot,HumanBodyBones.RightLowerLeg,HumanBodyBones.RightFoot};
    static readonly int[] Parents={-1,0,1,1,3,1,5,0,7,0,9};
    static readonly float[] Radii={.155f,.145f,.107f,.058f,.049f,.058f,.049f,.087f,.068f,.087f,.068f};
    static readonly float[] Mass={8,14,4,2,1.6f,2,1.6f,6,3.8f,6,3.8f};
    readonly Transform owner,model;
    readonly GameObject outfit;
    static readonly System.Collections.Generic.Dictionary<GameObject,float> crownOffsets=new();
    readonly Transform[] bones=new Transform[Count],tips=new Transform[Count];
    readonly Quaternion[] rest=new Quaternion[Count],relativeRotation=new Quaternion[Count],netRotation=new Quaternion[Count];
    readonly Vector3[] restPos=new Vector3[Count],relativeStart=new Vector3[Count],netPosition=new Vector3[Count];
    readonly Rigidbody[] bodies=new Rigidbody[Count];readonly CapsuleCollider[] colliders=new CapsuleCollider[Count];
    readonly Vector3[] fallLocalPosition=new Vector3[Count];
    Vector3 fallHip;
    readonly Quaternion[] fallRotation=new Quaternion[Count],riseRotation=new Quaternion[Count];
    readonly Vector3[] previousNetPos=new Vector3[Count];readonly Quaternion[] previousNetRot=new Quaternion[Count];float receivedPose;
    bool built,remote,fallRendering;
    readonly SkinnedMeshRenderer[] skins;
    readonly LODGroup lod;
    Vector3 restHip;
    readonly Collider[] extremities=new Collider[4];
    float fallFloor;
    public Vector3 RenderPosition=>remote?netPosition[0]:built?bodies[0].position:owner.position;
    void FallRendering(bool enabled){
        if(fallRendering==enabled)return;
        fallRendering=enabled;
        // The supplied LOD bounds describe an upright character. Keep the outfit
        // skinned through a tumble and track the hips with its rendering root.
        if(lod)lod.ForceLOD(enabled?1:-1);
        foreach(var skin in skins)skin.updateWhenOffscreen=enabled;
    }
    public void StartRise(){
        ShowFall();
        fallHip=bones[0].position;
        for(int i=0;i<Count;i++){fallLocalPosition[i]=bones[i].localPosition;fallRotation[i]=bones[i].rotation;}
        Stop();
        FallRendering(true);
    }
    public void Rise(float t,float offset){
        // Sample the standing animation on its original skeleton each frame.
        for(int i=1;i<Count;i++)bones[i].localPosition=restPos[i];
        Walk(0,0,offset);
        model.localPosition+=Vector3.down*(.24f*(1-t));
        Aim(7,new Vector3(-.07f,-1,.43f*(1-t)));Aim(9,new Vector3(.07f,-1,.48f*(1-t)));
        Aim(8,new Vector3(0,-1,-.65f*(1-t)));Aim(10,new Vector3(0,-1,-.58f*(1-t)));
        Vector3 standingHip=bones[0].position;
        for(int i=0;i<Count;i++)riseRotation[i]=bones[i].rotation;
        float blend=Mathf.SmoothStep(0,1,Mathf.Clamp01(t*1.25f));
        bones[0].position=Vector3.Lerp(fallHip,standingHip,blend);
        for(int i=0;i<Count;i++){
            if(i>0)bones[i].localPosition=Vector3.Lerp(fallLocalPosition[i],restPos[i],blend);
            bones[i].rotation=Quaternion.Slerp(fallRotation[i],riseRotation[i],blend);
        }
        if(t>=1)FallRendering(false);
    }
    public Vector3 Hip=>built?bodies[0].position:bones[0].position;
    public int PhysicalLimbs=>built&&colliders[0].enabled?Count:0;
    public bool Sleeping{
        get{
            if(!built||!bodies[0].IsSleeping())return false;
            if(skinCuts==0)return true;
            for(int i=1;i<Count;i++)if(!bodies[i].IsSleeping())return false;
            return true;
        }
    }
    public bool HeadDetached {get;set;}
    public Vector3 HeadCenter=>built && !remote && colliders[2].enabled?bodies[2].position:bones[2].position+owner.up*.09f;
    public bool IsHead(Collider collider)=>built && collider==colliders[2];
    static readonly int[] limbRoots={3,5,7,9,2};
    public int ClosestAttachedLimb(byte mask,Vector3 strike,bool low){
        int pick=-1;float best=float.PositiveInfinity;
        for(int bit=0;bit<4;bit++){
            if((mask&(1<<bit))!=0)continue;
            float cost=(bones[limbRoots[bit]].position-strike).sqrMagnitude;
            if((bit>=2)!=low)cost+=.9f;
            if(cost<best){best=cost;pick=bit;}
        }
        return pick;
    }
    public float LimbDistance(int bit)=>Vector3.Distance(bones[limbRoots[bit]].position,bones[0].position);
    byte skinCuts;
    public void SeparateSkin(byte cuts){
        byte combined=(byte)(skinCuts|cuts);
        if(combined==skinCuts)return;
        if(skinCuts==0 || skinCuts==CityWalker.HeadCut)
            foreach(var skin in skins)LimbCutMeshes.Apply(skin,combined==CityWalker.HeadCut);
        skinCuts=combined;
    }
    public void BlastKick(Vector3 kick){
        foreach(var body in bodies){
            body.WakeUp();
            body.linearVelocity+=kick;
        }
    }
    public void ReleaseLimb(int bit,Vector3 direction){
        SeparateSkin((byte)(1<<bit));
        int i=limbRoots[bit];var rb=bodies[i];
        if(rb.TryGetComponent<CharacterJoint>(out var joint))Object.Destroy(joint);
        if(bit==4)HeadDetached=true;
        var outward=bit==4?Vector3.up:owner.right*(bit%2==0?-1:1);
        var velocity=direction*1.6f+outward*3.1f+Vector3.up*2.9f;
        for(int j=i;j<=i+(bit==4?0:1);j++){
            bodies[j].WakeUp();bodies[j].linearVelocity+=velocity;
            bodies[j].angularVelocity=Vector3.Cross(Vector3.up,outward)*5;
        }
    }
    readonly StreetGait walkingMotion;
    readonly Transform[] gaitJoints=new Transform[StreetGait.Joints.Length];
    readonly Quaternion[] gaitRest=new Quaternion[StreetGait.Joints.Length];
    float terrainLift;
    readonly bool suitedDriver;
    int planted=-1;
    Vector3 plantedAt,plantOffset;
    public static WalkerRig Driver(Transform owner,bool guest){
        string role=guest?"Guest":"Host";
        return new WalkerRig(owner,guest?CityFleet.Current.guest:CityFleet.Current.host,Resources.Load<StreetGait>("Drivers/"+role+"Gait"));
    }
    public void RemoveDriver(){model.gameObject.SetActive(false);Object.Destroy(model.gameObject);foreach(var part in bodies)if(part)Object.Destroy(part.gameObject);}
    public WalkerRig(Transform owner,GameObject prefab,StreetGait motion=null){
        suitedDriver=motion;
        walkingMotion=motion?motion:StreetGait.Current;
        this.owner=owner;outfit=prefab;model=Object.Instantiate(prefab,owner).transform;model.localPosition=Vector3.zero;model.localRotation=Quaternion.identity;
        var animator=model.GetComponentInChildren<Animator>();animator.applyRootMotion=false;
        driverAnimator=animator;
        for(int i=0;i<Count;i++){bones[i]=animator.GetBoneTransform(Bones[i]);tips[i]=Ends[i]==HumanBodyBones.LastBone?null:animator.GetBoneTransform(Ends[i]);rest[i]=bones[i].localRotation;restPos[i]=bones[i].localPosition;}
        for(int j=0;j<gaitJoints.Length;j++){
            gaitJoints[j]=animator.GetBoneTransform(StreetGait.Joints[j]);
            if(gaitJoints[j])gaitRest[j]=gaitJoints[j].localRotation;
        }
        animator.enabled=false;FitShoes(prefab);
        skins=model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        lod=model.GetComponentInChildren<LODGroup>();
        restHip=model.InverseTransformPoint(bones[0].position);
        foreach(var skin in skins)skin.updateWhenOffscreen=false;
    }
    PoliceUniform uniform;
    internal void SetOfficerUniform(bool officer){
        if(officer)uniform??=new PoliceUniform(skins);
        else if(uniform!=null){uniform.Restore();uniform=null;}
    }
    void ResetPose(){for(int j=0;j<gaitJoints.Length;j++)if(gaitJoints[j])gaitJoints[j].localRotation=gaitRest[j];for(int i=0;i<Count;i++){bones[i].localPosition=restPos[i];bones[i].localRotation=rest[i];}}
    void Aim(int i,Vector3 direction){
        Vector3 from=tips[i].position-bones[i].position;
        bones[i].rotation=Quaternion.FromToRotation(from.normalized,owner.rotation*direction.normalized)*bones[i].rotation;
    }
    public void StreetReaction(CityWalker.Reaction act,bool right,float age){
        bool brace=act==CityWalker.Reaction.Brace||act==CityWalker.Reaction.Cower||act==CityWalker.Reaction.Dodge;
        float weight=Mathf.SmoothStep(0,1,age/.18f);
        float sign=right?1:-1;int arm=right?5:3;
        float glance=act==CityWalker.Reaction.Flee?Mathf.Max(0,Mathf.Sin(age*3.7f))*.72f:act==CityWalker.Reaction.Watch?.55f:.22f;
        bones[2].rotation=Quaternion.AngleAxis(sign*49*weight*glance,owner.up)*bones[2].rotation;
        if(act==CityWalker.Reaction.Watch)return;
        if(act==CityWalker.Reaction.Flee||act==CityWalker.Reaction.Cower||act==CityWalker.Reaction.Dodge)
            bones[1].rotation=Quaternion.AngleAxis(weight*(act==CityWalker.Reaction.Cower?32:13),owner.right)*bones[1].rotation;
        if(act==CityWalker.Reaction.Flee)return;
        if(act==CityWalker.Reaction.Protest)weight*=.53f+.47f*Mathf.Abs(Mathf.Sin(age*4.2f));
        void Reach(int index,Vector3 direction){
            var before=bones[index].rotation;Aim(index,direction);
            bones[index].rotation=Quaternion.Slerp(before,bones[index].rotation,weight);
        }
        if(act==CityWalker.Reaction.CallOut){
            Reach(arm,new Vector3(sign*.66f,-.28f,.55f));Reach(arm+1,new Vector3(-sign*.58f,.94f,-.18f));return;
        }
        Reach(arm,new Vector3(sign*(brace?.56f:.85f),brace?-.36f:.12f,.66f));
        Reach(arm+1,new Vector3(sign*(brace?-.46f:.12f),.87f,.29f));
        if(brace){
            int other=right?3:5;
            Reach(other,new Vector3(-sign*.46f,-.39f,.74f));
            Reach(other+1,new Vector3(sign*.28f,.84f,.40f));
        }
    }
    readonly Quaternion[] footRest=new Quaternion[2];
    float sole,neutralBottom;
    static readonly System.Collections.Generic.Dictionary<GameObject,float> soleCache=new();
    void FitShoes(GameObject prefab){
        var soleKey=prefab;
        if(!soleCache.TryGetValue(soleKey,out neutralBottom)){
            var baked=new Mesh();float bottom=float.PositiveInfinity;
            foreach(var skin in model.GetComponentsInChildren<SkinnedMeshRenderer>()){
                string n=skin.name.ToLowerInvariant();if(!n.Contains("hipoly")&&(!n.Contains("shoe")||!n.Contains("lod0")))continue;
                skin.BakeMesh(baked);
                foreach(var v in baked.vertices)bottom=Mathf.Min(bottom,owner.InverseTransformPoint(skin.transform.TransformPoint(v)).y);
            }
            Object.Destroy(baked);
            neutralBottom=float.IsInfinity(bottom)?0:Mathf.Clamp(bottom,-.12f,.16f);soleCache[soleKey]=neutralBottom;
        }
        sole=Mathf.Clamp(owner.InverseTransformPoint(tips[8].position).y-neutralBottom,.045f,.19f);
        for(int side=0;side<2;side++){
            var foot=tips[side==0?8:10];footRest[side]=Quaternion.Inverse(owner.rotation)*foot.rotation;

        }
    }
    public void Visible(bool visible){if(model.gameObject.activeSelf!=visible){model.gameObject.SetActive(visible);terrainLift=0;}}
    float CrownAboveHead(){
        if(crownOffsets.TryGetValue(outfit,out var cached))return cached;
        var mesh=new Mesh();var vertices=new System.Collections.Generic.List<Vector3>();
        float highest=0;
        foreach(var skin in skins){
            skin.BakeMesh(mesh);mesh.GetVertices(vertices);
            var toOwner=owner.worldToLocalMatrix*skin.localToWorldMatrix;
            foreach(var v in vertices)highest=Mathf.Max(highest,toOwner.MultiplyPoint3x4(v).y);
        }
        Object.Destroy(mesh);
        return crownOffsets[outfit]=highest-owner.InverseTransformPoint(bones[2].position).y;
    }
    public void ParkSeat(Vector3 seat,float blend){
        Boarding(blend,0);
        model.localPosition+=owner.InverseTransformPoint(seat)*blend;
    }
    public void Boarding(float seated,float reach,int vehicleModel=-1){
        ResetPose();model.localRotation=Quaternion.identity;
        model.localPosition=Vector3.down*(neutralBottom+seated*.43f);
        bones[1].rotation=Quaternion.AngleAxis(-11f*seated,owner.right)*bones[1].rotation;
        for(int side=0;side<2;side++){
            int thigh=side==0?7:9,arm=side==0?3:5;float sign=side==0?-1:1;
            Aim(thigh,new Vector3(sign*.11f,-1+seated*.83f,seated*.97f));
            Aim(thigh+1,new Vector3(0,-1,-seated*.25f));
            Aim(arm,new Vector3(sign*(.13f+reach*.43f),-.9f,seated*.62f+reach*.24f));
            Aim(arm+1,new Vector3(sign*.09f,-1+seated*.76f,seated+.1f));
        }
        if(vehicleModel>=0&&seated>0){
            float anchor=CoupeBody.SeatAnchor(vehicleModel,1).y;
            float crown=owner.InverseTransformPoint(bones[2].position).y+CrownAboveHead();
            float excess=crown+anchor+.09f-CoupeBody.RoofHeight(vehicleModel);
            if(excess>0)model.localPosition+=Vector3.down*(excess*seated);
            for(int side=0;side<2;side++){
                int thigh=side==0?7:9,shin=thigh+1;var foot=tips[shin];
                var hip=bones[thigh].position;var knee=bones[shin].position;
                var target=owner.TransformPoint(new Vector3(side==0?-.10f:.10f,.24f+sole-anchor,.51f));
                target=Vector3.Lerp(foot.position,target,seated);
                Vector3 dir=(target-hip).normalized;
                float a=Vector3.Distance(hip,knee),b=Vector3.Distance(knee,foot.position);
                float span=Mathf.Clamp(Vector3.Distance(hip,target),Mathf.Abs(a-b)+.001f,a+b-.001f);
                float along=(a*a-b*b+span*span)/(2*span);
                Vector3 bend=Vector3.ProjectOnPlane(owner.up,dir).normalized;
                Vector3 goal=hip+dir*along+bend*Mathf.Sqrt(Mathf.Max(0,a*a-along*along));
                bones[thigh].rotation=Quaternion.FromToRotation(knee-hip,goal-hip)*bones[thigh].rotation;
                bones[shin].rotation=Quaternion.FromToRotation(foot.position-bones[shin].position,target-bones[shin].position)*bones[shin].rotation;
                foot.rotation=Quaternion.Slerp(foot.rotation,owner.rotation*footRest[side],seated);
            }
        }
        terrainLift=0;
    }
    public bool DriverFallen => fallRendering;
    public void DriverFall(Vector3 impulse, bool simulate){
        if(simulate&&(!fallRendering||remote)){StowImmediately();Fall(impulse);}
        if(!fallRendering)return;
        if(!remote)ProtectGround();
        ShowFall();
    }
    public void Upright(){
        if(fallRendering)Stop();
        model.localRotation=Quaternion.identity;
    }
    Vector3 Ground(Vector3 at,float floor,bool detailed){
        if(detailed&&Physics.Raycast(new Vector3(at.x,floor+.54f,at.z),Vector3.down,out var hit,1.12f,1,QueryTriggerInteraction.Ignore)&&hit.normal.y>.58f&&Mathf.Abs(hit.point.y-floor)<.32f)at.y=hit.point.y;
        else at.y=floor;
        return at;
    }
    public static float Stride(float speed)=>Mathf.Lerp(1.46f,2.95f,Mathf.InverseLerp(1.65f,5.35f,speed))+Mathf.Max(0,speed-5.35f)*.43f;
    float gaitSpeed, gaitPhase;
    bool jumping;
    public void Airborne(float tuck){
        jumping=true;
        gaitSpeed=gaitPhase=terrainLift=0;
        planted=-1;plantOffset=Vector3.zero;
        ResetPose();
        model.localRotation=Quaternion.Euler(4*tuck,0,0);
        model.localPosition=Vector3.down*(neutralBottom+.035f+.07f*tuck);
        Aim(7,new Vector3(-.06f,-1,.24f+.70f*tuck));
        Aim(8,new Vector3(0,-1,-.14f-.95f*tuck));
        Aim(9,new Vector3(.08f,-1,.06f+.33f*tuck));
        Aim(10,new Vector3(0,-1,-.12f-.94f*tuck));
        Aim(3,new Vector3(-.24f,-1,.32f+.27f*tuck));
        Aim(4,new Vector3(-.03f,-.60f,.68f));
        Aim(5,new Vector3(.23f,-1,-.22f-.20f*tuck));
        Aim(6,new Vector3(.06f,-.75f,.55f));
    }
    public void Walk(float phase,float speed,float groundOffset,bool detailed=true,float crouch=0,Vector3 localTravel=default){
        jumping=false;gaitSpeed=speed;gaitPhase=phase;
        var gait=walkingMotion;
        if(!gait||!gait.Ready)return;
        float moving=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.03f,.85f,speed));
        float run=Mathf.SmoothStep(0,1,Mathf.InverseLerp(2.0f,4.7f,speed));
        var idle=new StreetGait.Sample(gait.standing,Time.time/gait.standing.duration+phase*.03f);
        bool strafe=gait.left!=null&&gait.left.Ready&&localTravel.sqrMagnitude>.001f;
        var longitudinal=strafe&&localTravel.z<0?gait.backward:gait.walking;
        float side=strafe?Mathf.Abs(localTravel.x)/(Mathf.Abs(localTravel.x)+Mathf.Abs(localTravel.z)):0;
        var walk=new StreetGait.Sample(longitudinal,phase/(2*Mathf.PI));
        var lateral=new StreetGait.Sample(side>0?(localTravel.x<0?gait.left:gait.right):longitudinal,phase/(2*Mathf.PI));
        var sprint=new StreetGait.Sample(gait.running,phase/(2*Mathf.PI));
        for(int j=0;j<gaitJoints.Length;j++){
            if(!gaitJoints[j])continue;
            var walking=side>0?Quaternion.Slerp(walk.Joint(j),lateral.Joint(j),side):walk.Joint(j);
            var stride=Quaternion.Slerp(walking,sprint.Joint(j),run);
            gaitJoints[j].localRotation=gaitRest[j]*Quaternion.Slerp(idle.Joint(j),stride,moving);
        }
        bones[0].localPosition=restPos[0];
        float hip=Mathf.Lerp(idle.HipHeight,Mathf.Lerp(Mathf.Lerp(walk.HipHeight,lateral.HipHeight,side),sprint.HipHeight,run),moving);
        model.localRotation=suitedDriver?Quaternion.Euler(4f*run,0,Mathf.Sin(phase)*1.5f*run):Quaternion.identity;
        model.localPosition=Vector3.up*(groundOffset-neutralBottom+hip-crouch);
        float floor=owner.position.y+groundOffset;
        var low=tips[tips[8].position.y<tips[10].position.y?8:10].position;
        float sink=Ground(low,floor,detailed).y-(low.y-sole);
        float target=Mathf.Clamp(sink,-.085f*(1-run*moving),.20f);
        terrainLift=Mathf.Lerp(terrainLift,target,1-Mathf.Exp(-24*Time.deltaTime));
        model.localPosition+=Vector3.up*Mathf.Max(terrainLift,Mathf.Min(target,.10f));
        if(suitedDriver)PlantStep(speed);
    }
    void PlantStep(float speed){
        var left=tips[8].position;
        var right=tips[10].position;
        int lower=left.y<=right.y?8:10;
        float heightDifference=Mathf.Abs(left.y-right.y);
        if(speed<.06f||speed>3.8f){
            planted=-1;
            plantOffset=Vector3.MoveTowards(plantOffset,Vector3.zero,Time.deltaTime*1.4f);
        }else{
            if(planted<0||(lower!=planted&&heightDifference>.028f)){
                planted=lower;
                plantedAt=tips[lower].position+plantOffset;
            }
            var correction=Vector3.ProjectOnPlane(plantedAt-tips[planted].position,Vector3.up);
            if(correction.sqrMagnitude>.28f*.28f){planted=-1;correction=Vector3.zero;}
            plantOffset=Vector3.MoveTowards(plantOffset,Vector3.ClampMagnitude(correction,.105f),Time.deltaTime*1.8f);
        }
        model.position+=plantOffset;
    }
    readonly Animator driverAnimator;
    HandgunView handgun;
    FirearmView firearm;
    bool importedVisible;
    KatanaView katana;
    float bladeCarryWeight;
    public void Punch(float phase,byte sequence){
        if(phase>=1)return;
        int arm=(sequence&1)==0?3:5;
        float sign=arm==3?-1:1;
        float extend=phase<FootDriver.SwingContactPhase?phase/FootDriver.SwingContactPhase:
            1-Mathf.InverseLerp(FootDriver.SwingContactPhase,.85f,phase);
        float weight=Mathf.SmoothStep(0,1,Mathf.Min(phase/.12f,(1-phase)/.24f));
        var shoulder=bones[arm].localRotation;var elbow=bones[arm+1].localRotation;
        Aim(arm,new Vector3(sign*.22f,Mathf.Lerp(-.55f,.08f,extend),.8f));
        Aim(arm+1,new Vector3(-sign*.14f,Mathf.Lerp(.85f,.02f,extend),Mathf.Lerp(.25f,1,extend)));
        bones[arm].localRotation=Quaternion.Slerp(shoulder,bones[arm].localRotation,weight);
        bones[arm+1].localRotation=Quaternion.Slerp(elbow,bones[arm+1].localRotation,weight);
    }
    public void Blade(float draw,float phase,byte sequence,bool guarding=false){
        if(!driverAnimator)return;
        firearm?.Hide();importedVisible=false;handgun?.Hide();
        drawPhase=0;
        katana??=new KatanaView(driverAnimator);
        if(walkingMotion.bladeGuard?.Ready==true && walkingMotion.bladeCuts?.Length==4){
            var guard=new StreetGait.Sample(walkingMotion.bladeGuard,Time.time/walkingMotion.bladeGuard.duration);
            var clip=walkingMotion.bladeCuts[(sequence+3)&3];
            // Warp the clip around its measured blade pass, preserving windup and recovery.
            float contact=FootDriver.SwingContactPhase;
            float at=phase<=contact?Mathf.Lerp(0,clip.contactPhase,phase/contact):
                Mathf.Lerp(clip.contactPhase,1,(phase-contact)/(1-contact));
            var cut=new StreetGait.Sample(clip,Mathf.Min(at,31f/32));
            float attack=Mathf.SmoothStep(0,1,phase/.13f)*Mathf.SmoothStep(0,1,(1-phase)/.21f);
            float legWeight=jumping?0:1-Mathf.InverseLerp(.15f,1.85f,gaitSpeed);
            for(int j=0;j<gaitJoints.Length;j++){
                var bone=gaitJoints[j];
                if(!bone)continue;
                bool leg=(j>=8 && j<=13)||j>=19;
                float weight=draw*(leg?legWeight:j==0?Mathf.Lerp(.5f,1,legWeight):1);
                // Let the free arm pump and the torso twist through the sprint.
                float running=Mathf.InverseLerp(2,5,gaitSpeed)*(1-attack);
                bool swordArm=j==6||j==7||j==15||j==18;
                if(!leg)weight*=1-running*(swordArm?.38f:.92f);
                var pose=Quaternion.Slerp(guard.Joint(j),cut.Joint(j),attack);
                bone.localRotation=Quaternion.Slerp(bone.localRotation,gaitRest[j]*pose,weight);
            }
            model.localPosition+=Vector3.up*(cut.HipHeight-guard.HipHeight)*attack*draw*legWeight;
        }
        if(guarding){
            Aim(5,new Vector3(.18f,-.2f,.72f));Aim(6,new Vector3(-.65f,.66f,.32f));
        }
        float carry=guarding?0:Mathf.InverseLerp(2.2f,4.8f,gaitSpeed)*Mathf.SmoothStep(0,1,Mathf.InverseLerp(.72f,1,phase));
        bladeCarryWeight=Mathf.MoveTowards(bladeCarryWeight,carry,Time.deltaTime*9);
        katana.Pose(phase,owner.rotation*Quaternion.LookRotation(new Vector3(.36f,-.18f+Mathf.Sin(gaitPhase)*.08f,-1)),bladeCarryWeight);
    }
    float aimWeight,reloadWeight,reloadTime;
    float drawPhase;
    public bool DrawComplete=>drawPhase>=1;
    public void StowImmediately(){
        firearm?.Hide();importedVisible=false;bladeCarryWeight=0;
        drawPhase=aimWeight=reloadWeight=reloadTime=0;handgun?.Hide();katana?.Hide();
    }
    public Vector3 Muzzle=>importedVisible?firearm.Muzzle:handgun!=null?handgun.Muzzle:owner.position+Vector3.up*1.44f;
    public void Sidearm(bool drawn,bool aim,bool charging,Vector3 direction,float kick,FootDriver.Weapon weapon=FootDriver.Weapon.Sidearm){
        importedVisible=false;
        if(!StreetArsenal.Imported(weapon))firearm?.Hide();
        if(!driverAnimator)return;
        katana?.Hide();
        drawPhase=Mathf.MoveTowards(drawPhase,drawn?1:0,Time.deltaTime*3.6f);
        if(drawPhase==0){StowImmediately();return;}
        if(drawPhase<1){
            float reach=Mathf.Sin(Mathf.PI*drawPhase);
            var upper=bones[5].localRotation;var lower=bones[6].localRotation;
            Aim(5,new Vector3(.23f,-.92f,-.15f));Aim(6,new Vector3(-.18f,-.62f,.32f));
            bones[5].localRotation=Quaternion.Slerp(upper,bones[5].localRotation,reach);
            bones[6].localRotation=Quaternion.Slerp(lower,bones[6].localRotation,reach);
            if(drawPhase<.46f){handgun?.Hide();return;}
        }
        handgun??=new HandgunView(driverAnimator);
        var local=owner.InverseTransformDirection(direction);
        aimWeight=Mathf.MoveTowards(aimWeight,aim||kick>0||charging?1:0,Time.deltaTime*8);
        reloadWeight=Mathf.MoveTowards(reloadWeight,charging?1:0,Time.deltaTime*6);
        reloadTime=charging?Mathf.Min(FootDriver.RechargeDuration,reloadTime+Time.deltaTime):0;
        bool longGun=StreetArsenal.Imported(weapon)&&weapon!=FootDriver.Weapon.Pistol;
        if(longGun){
            float pump=Mathf.Sin(gaitPhase)*Mathf.InverseLerp(2,5,gaitSpeed)*(1-aimWeight);
            Aim(5,new Vector3(.19f,-.68f,.54f+pump*.22f));Aim(6,new Vector3(-.25f,.08f,.73f));
            Aim(3,new Vector3(.14f,-.56f,.60f+pump*.16f));Aim(4,new Vector3(.50f,.12f,.61f));
        }
        if(aimWeight>0){
            Quaternion upperR=bones[5].localRotation,lowerR=bones[6].localRotation;
            Quaternion upperL=bones[3].localRotation,lowerL=bones[4].localRotation;
            var lead=Vector3.Lerp(new Vector3(.07f,local.y*.70f+.15f,.87f),new Vector3(-.24f,-.49f,.57f),reloadWeight);
            Aim(5,lead);Aim(6,Vector3.Lerp(local+Vector3.up*(.15f+kick*.17f),new Vector3(-.33f,.34f,.52f),reloadWeight));
            Aim(3,new Vector3(.21f,-.49f,.5f));Aim(4,new Vector3(.58f,.24f,.7f));
            bones[5].localRotation=Quaternion.Slerp(upperR,bones[5].localRotation,aimWeight);
            bones[6].localRotation=Quaternion.Slerp(lowerR,bones[6].localRotation,aimWeight);
            bones[3].localRotation=Quaternion.Slerp(upperL,bones[3].localRotation,aimWeight);
            bones[4].localRotation=Quaternion.Slerp(lowerL,bones[4].localRotation,aimWeight);
        }
        var lowered=longGun?owner.forward*.94f-owner.up*.30f:owner.forward*.38f-owner.up*.92f;
        var raised=Vector3.Slerp(direction,owner.forward*.7f+owner.up*.55f,reloadWeight);
        var facing=Vector3.Slerp(lowered,raised,aimWeight);
        handgun.Pose(Quaternion.LookRotation(facing,owner.up)*Quaternion.Euler(-kick*7,0,-reloadWeight*16),
            aimWeight*(1-reloadWeight),reloadWeight,reloadTime/FootDriver.RechargeDuration,kick);
        if(StreetArsenal.Imported(weapon)){
            firearm??=new FirearmView(handgun.root.parent);
            var foregrip=firearm.Pose(weapon,handgun.root);
            handgun.root.gameObject.SetActive(false);importedVisible=true;
            if(weapon!=FootDriver.Weapon.Pistol)handgun.SupportWrist(foregrip,.92f*(1-reloadWeight));
        }
    }
    public float LowestSole()=>Mathf.Min(tips[8].position.y,tips[10].position.y)-sole;


    Vector3 End(int i)=>tips[i]?tips[i].position:bones[i].position+owner.up*.185f;
    void Build(){
        if(built)return;built=true;
        for(int i=0;i<Count;i++){
            var part=new GameObject(Bones[i]+" \u2022 physics");part.layer=11;part.transform.SetParent(owner,false);
            if(owner.TryGetComponent<CityWalker>(out var walker))part.AddComponent<WalkerVehicleContact>().Walker=walker;
            var rb=part.AddComponent<Rigidbody>();rb.isKinematic=true;rb.mass=Mass[i];rb.solverIterations=12;rb.solverVelocityIterations=4;rb.maxDepenetrationVelocity=4;rb.angularDamping=.56f;
            var col=part.AddComponent<CapsuleCollider>();col.direction=1;col.radius=Radii[i];col.enabled=false;bodies[i]=rb;colliders[i]=col;
        }
        Align();
        for(int j=0;j<4;j++){
            var tip=tips[j==0?8:j==1?10:j==2?4:6];
            var rb=bodies[j==0?8:j==1?10:j==2?4:6];
            var guard=new GameObject(j<2?"Shoe contact":"Hand contact").transform;
            guard.SetParent(rb.transform,true);
            guard.SetPositionAndRotation(tip.position,owner.rotation);
            if(j<2){
                var box=guard.gameObject.AddComponent<BoxCollider>();
                box.center=new Vector3(0,-sole+.057f,.043f);box.size=new Vector3(.138f,.116f,.255f);extremities[j]=box;
            }else{
                var palm=guard.gameObject.AddComponent<SphereCollider>();
                palm.radius=.075f;palm.center=guard.InverseTransformVector((tip.position-bones[j==2?4:6].position).normalized*.052f);
                extremities[j]=palm;
            }
            guard.gameObject.layer=11;extremities[j].enabled=false;
        }
        for(int i=1;i<Count;i++){
            var rb=bodies[i];var parent=bodies[Parents[i]];var joint=rb.gameObject.AddComponent<CharacterJoint>();
            joint.connectedBody=parent;joint.autoConfigureConnectedAnchor=false;joint.anchor=rb.transform.InverseTransformPoint(bones[i].position);joint.connectedAnchor=parent.transform.InverseTransformPoint(bones[i].position);
            joint.lowTwistLimit=new SoftJointLimit{limit=-28};joint.highTwistLimit=new SoftJointLimit{limit=28};
            joint.swing1Limit=new SoftJointLimit{limit=53};joint.swing2Limit=new SoftJointLimit{limit=44};
            joint.enableProjection=true;joint.projectionDistance=.075f;joint.projectionAngle=12;joint.enableCollision=false;
        }
    }
    void Align(){
        for(int i=0;i<Count;i++){
            Vector3 start=bones[i].position,end=End(i),ax=end-start;
            var rb=bodies[i];var q=Quaternion.FromToRotation(Vector3.up,ax.normalized);
            rb.transform.SetPositionAndRotation((start+end)/2,q);rb.position=(start+end)/2;rb.rotation=q;
            colliders[i].height=Mathf.Max(Radii[i]*2+.01f,ax.magnitude+Radii[i]*.85f);
            relativeRotation[i]=Quaternion.Inverse(q)*bones[i].rotation;
            relativeStart[i]=Quaternion.Inverse(q)*(start-rb.position);
            if(i>0&&rb.TryGetComponent<CharacterJoint>(out var joint)){
                joint.anchor=rb.transform.InverseTransformPoint(start);joint.connectedAnchor=bodies[Parents[i]].transform.InverseTransformPoint(start);
            }
        }
    }
    public void Fall(Vector3 velocity){
        Build();Align();remote=false;FallRendering(true);
        for(int j=0;j<4;j++){
            int index=j==0?8:j==1?10:j==2?4:6;
            var guard=extremities[j];guard.transform.SetPositionAndRotation(tips[index].position,owner.rotation);
            guard.enabled=true;
        }
        fallFloor=owner.position.y;
        for(int i=0;i<Count;i++){
            var rb=bodies[i];colliders[i].enabled=true;rb.isKinematic=false;rb.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;
            for(int j=0;j<i;j++)Physics.IgnoreCollision(colliders[i],colliders[j],true);
            rb.linearVelocity=Vector3.ClampMagnitude(velocity,6.2f)*(.62f+(i==1?.18f:0))+Vector3.up*.46f;
            rb.angularVelocity=Vector3.Cross(Vector3.up,velocity.normalized)*1.1f;rb.WakeUp();
        }
        for(int j=0;j<extremities.Length;j++){
            foreach(var capsule in colliders)Physics.IgnoreCollision(extremities[j],capsule);
            for(int k=0;k<j;k++)Physics.IgnoreCollision(extremities[j],extremities[k]);
        }
    }
    public void Stop(){
        if(built)for(int i=0;i<Count;i++){var rb=bodies[i];colliders[i].enabled=false;rb.collisionDetectionMode=CollisionDetectionMode.Discrete;rb.isKinematic=true;}
        if(built)foreach(var guard in extremities)guard.enabled=false;
        remote=false;terrainLift=0;FallRendering(false);model.localPosition=Vector3.zero;ResetPose();
    }
    // CCD handles ordinary contacts. Recover the whole articulated rig together
    // if a fast or overlapping car forces the pelvis through the thin pavement.
    public void ProtectGround(){
        Vector3 hip=bodies[0].position;
        var ray=new Vector3(hip.x,Mathf.Max(hip.y+.55f,fallFloor+.55f),hip.z);
        if(!Physics.Raycast(ray,Vector3.down,out var hit,4f,1,QueryTriggerInteraction.Ignore)||hit.normal.y<.65f)return;
        fallFloor=hit.point.y;
        float lift=fallFloor+.105f-hip.y;
        if(lift<=.025f)return;
        foreach(var part in bodies){
            part.position+=Vector3.up*lift;
            Vector3 v=part.linearVelocity;if(v.y<0){v.y=0;part.linearVelocity=v;}
        }
    }
    public void ShowFall(){
        model.position=RenderPosition-owner.rotation*restHip;
        float blend=Mathf.Clamp01((Time.unscaledTime-receivedPose)/.12f);
        for(int i=0;i<Count;i++){
            var rotation=remote?Quaternion.Slerp(previousNetRot[i],netRotation[i],blend):bodies[i].rotation*relativeRotation[i];
            if(Bones[i]==HumanBodyBones.Head && !HeadDetached){
                // The skinned neck is between the simulated spine and head.
                bones[i].localPosition=restPos[i];
                bones[i].rotation=rotation;
            }else{
                var position=remote?Vector3.Lerp(previousNetPos[i],netPosition[i],blend):bodies[i].position+bodies[i].rotation*relativeStart[i];
                bones[i].SetPositionAndRotation(position,rotation);
            }
        }
    }
    static short Pack(float v)=> (short)Mathf.RoundToInt(Mathf.Clamp(v,-1,1)*32767);
    public void WritePose(BinaryWriter w,Vector3 origin,bool rising){
        for(int i=0;i<Count;i++){
            var rb=bodies[i];Vector3 p=(rising?bones[i].position:rb.position+rb.rotation*relativeStart[i])-origin;var q=rising?bones[i].rotation:rb.rotation*relativeRotation[i];
            w.Write((short)Mathf.RoundToInt(Mathf.Clamp(p.x,-32,32)*1000));w.Write((short)Mathf.RoundToInt(Mathf.Clamp(p.y,-32,32)*1000));w.Write((short)Mathf.RoundToInt(Mathf.Clamp(p.z,-32,32)*1000));
            w.Write(Pack(q.x));w.Write(Pack(q.y));w.Write(Pack(q.z));w.Write(Pack(q.w));
        }
    }
    public void ReadPose(BinaryReader r,Vector3 origin){
        bool first=!remote;remote=true;FallRendering(true);receivedPose=Time.unscaledTime;
        for(int i=0;i<Count;i++){
            previousNetPos[i]=bones[i].position;previousNetRot[i]=bones[i].rotation;
            netPosition[i]=origin+new Vector3(r.ReadInt16(),r.ReadInt16(),r.ReadInt16())*.001f;
            var q=new Quaternion(r.ReadInt16()/32767f,r.ReadInt16()/32767f,r.ReadInt16()/32767f,r.ReadInt16()/32767f);
            netRotation[i]=q.normalized;if(first){previousNetPos[i]=netPosition[i];previousNetRot[i]=netRotation[i];}
        }
    }
}
