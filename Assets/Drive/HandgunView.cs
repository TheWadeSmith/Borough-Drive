using UnityEngine;

// Render-only prop shared by both suited avatars.
public sealed class HandgunView
{
    public sealed class Hand
    {
        public readonly Transform wrist,middle;
        readonly Transform[] fingers=new Transform[12];
        readonly Quaternion[] resting=new Quaternion[12];
        readonly Quaternion basis;
        readonly int mirror;
        public Hand(Animator animator,bool right){
            mirror=right?1:-1;
            wrist=animator.GetBoneTransform(right?HumanBodyBones.RightHand:HumanBodyBones.LeftHand);
            int first=(int)(right?HumanBodyBones.RightIndexProximal:HumanBodyBones.LeftIndexProximal);
            for(int i=0;i<fingers.Length;i++){
                fingers[i]=animator.GetBoneTransform((HumanBodyBones)(first+i));
                if(fingers[i])resting[i]=fingers[i].localRotation;
            }
            middle=fingers[3];
            if(middle&&fingers[0]&&fingers[9])
                basis=Quaternion.LookRotation(wrist.InverseTransformDirection(middle.position-wrist.position),
                    wrist.InverseTransformDirection(fingers[0].position-fingers[9].position));
            else basis=Quaternion.identity;
        }
        public Quaternion PalmFrame=>wrist.rotation*basis;
        public void CloseOnHilt(){
            var pose=PalmFrame*Quaternion.Inverse(Quaternion.LookRotation(new Vector3(.13f*mirror,-.29f,.94f),Vector3.up));
            Pose(pose,1);
        }
        public void Pose(Quaternion orientation,float blend){
            if(!middle)return;
            var target=orientation*Quaternion.LookRotation(new Vector3(.13f*mirror,-.29f,.94f),Vector3.up)*Quaternion.Inverse(basis);
            wrist.rotation=Quaternion.Slerp(wrist.rotation,target,blend);
            for(int i=0;i<fingers.Length;i++){
                var joint=fingers[i];if(!joint)continue;
                joint.localRotation=resting[i];
                if(i%3==2||!fingers[i+1])continue;
                bool index=i<3;
                var curl=i%3==0?new Vector3(-.72f*mirror,-.20f,index?.86f:.50f):new Vector3(-.84f*mirror,-.22f,index?.18f:-.65f);
                var turn=Quaternion.FromToRotation(fingers[i+1].position-joint.position,orientation*curl);
                joint.rotation=Quaternion.Slerp(joint.rotation,turn*joint.rotation,blend);
            }
        }
        public void Relax(){
            for(int i=0;i<fingers.Length;i++)if(fingers[i])fingers[i].localRotation=resting[i];
        }
    }
    static Material finish;
    readonly Hand right,left;
    readonly Transform upper,elbow,slide,spare,seatedMag;
    static readonly Vector3 magSeat=new Vector3(0,-.040f,-.023f);
    static readonly Quaternion magAngle=Quaternion.Euler(16,0,0);
    readonly Vector3 slideRest;
    public readonly Transform root;
    public Vector3 Muzzle=>root.TransformPoint(new Vector3(0,.054f,.14f));

    public HandgunView(Animator animator){
        right=new Hand(animator,true);left=new Hand(animator,false);
        upper=animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        elbow=animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
        root=Object.Instantiate(Resources.Load<GameObject>("Sidearm/ServicePistol"),right.wrist,false).transform;
        root.name="Glock sidearm";
        if(!finish){
            finish=new Material(Resources.Load<Shader>("Sidearm/PistolSurface"));
            finish.mainTexture=Resources.Load<Texture2D>("Sidearm/PistolFinish");
        }
        foreach(var renderer in root.GetComponentsInChildren<MeshRenderer>())renderer.sharedMaterial=finish;
        slide=root.Find("Slide");if(slide)slideRest=slide.localPosition;
        spare=root.Find("Spare");
        spare.localScale=new Vector3(1.24f,.97f,1.35f);
        seatedMag=Object.Instantiate(spare,root,false);
        seatedMag.name="Inserted magazine";
        seatedMag.SetLocalPositionAndRotation(magSeat,magAngle);
        spare.gameObject.SetActive(false);
    }
    public void Hide(){
        if(!root.gameObject.activeSelf)return;
        root.gameObject.SetActive(false);right.Relax();left.Relax();
    }
    public void Pose(Quaternion orientation,float support,float reload,float reloadPhase,float kick){
        root.gameObject.SetActive(true);
        right.Pose(orientation,1);
        Vector3 knuckle=right.middle?right.middle.position:right.wrist.position;
        root.SetPositionAndRotation(knuckle+orientation*new Vector3(-.017f,.021f,-.006f),orientation);
        if(slide)slide.localPosition=slideRest-Vector3.forward*(.014f*kick*kick*kick);
        float handBlend=Mathf.Max(support,reload);
        if(handBlend>.001f){
            var supporting=new Vector3(-.035f,-.039f,-.079f);
            float lift=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.18f,.73f,reloadPhase));
            var presenting=Vector3.Lerp(new Vector3(-.115f,-.17f,-.105f),new Vector3(-.036f,-.081f,-.077f),lift);
            var offset=Vector3.Lerp(supporting,presenting,reload);
            SupportWrist(root.position+orientation*offset,handBlend);
            left.Pose(orientation,handBlend);
        }else left.Relax();
        // The old magazine clears the grip before the replacement reaches the well.
        float withdrawal=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.03f,.22f,reloadPhase));
        bool emptyWell=reloadPhase>=.22f&&reloadPhase<.78f;
        seatedMag.gameObject.SetActive(!emptyWell);
        seatedMag.localPosition=magSeat+(reloadPhase<.22f?magAngle*Vector3.down*(.12f*withdrawal):Vector3.zero);
        bool visible=emptyWell;
        spare.gameObject.SetActive(visible);
        if(visible){
            var palm=left.middle?left.middle.position:left.wrist.position;
            float insert=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.55f,.78f,reloadPhase));
            spare.SetPositionAndRotation(Vector3.Lerp(palm+orientation*new Vector3(.014f,.030f,-.020f),root.TransformPoint(magSeat),insert),
                orientation*Quaternion.Slerp(Quaternion.Euler(-12,0,0),magAngle,insert));
        }
    }
    public void SupportWrist(Vector3 target,float blend){
        Vector3 shoulder=upper.position;
        float a=Vector3.Distance(shoulder,elbow.position),b=Vector3.Distance(elbow.position,left.wrist.position);
        Vector3 reach=target-shoulder;
        float d=Mathf.Clamp(reach.magnitude,Mathf.Abs(a-b)+.001f,a+b-.001f);
        Vector3 axis=reach.normalized;
        Vector3 bend=Vector3.ProjectOnPlane(elbow.position-shoulder,axis).normalized;
        float along=(a*a-b*b+d*d)/(2*d);
        Vector3 joint=shoulder+axis*along+bend*Mathf.Sqrt(Mathf.Max(0,a*a-along*along));
        var swing=Quaternion.FromToRotation(elbow.position-shoulder,joint-shoulder);
        upper.rotation=Quaternion.Slerp(upper.rotation,swing*upper.rotation,blend);
        var bendArm=Quaternion.FromToRotation(left.wrist.position-elbow.position,target-elbow.position);
        elbow.rotation=Quaternion.Slerp(elbow.rotation,bendArm*elbow.rotation,blend);
    }
}
