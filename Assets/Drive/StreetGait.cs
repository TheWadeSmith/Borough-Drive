using UnityEngine;

public sealed class StreetGait : ScriptableObject
{
    public const int Frames=32;
    public static readonly HumanBodyBones[] Joints={
        HumanBodyBones.Hips,HumanBodyBones.Spine,HumanBodyBones.Chest,HumanBodyBones.Head,
        HumanBodyBones.LeftUpperArm,HumanBodyBones.LeftLowerArm,HumanBodyBones.RightUpperArm,HumanBodyBones.RightLowerArm,
        HumanBodyBones.LeftUpperLeg,HumanBodyBones.LeftLowerLeg,HumanBodyBones.LeftFoot,
        HumanBodyBones.RightUpperLeg,HumanBodyBones.RightLowerLeg,HumanBodyBones.RightFoot,
        HumanBodyBones.LeftShoulder,HumanBodyBones.RightShoulder,HumanBodyBones.Neck,
        HumanBodyBones.LeftHand,HumanBodyBones.RightHand,HumanBodyBones.LeftToes,HumanBodyBones.RightToes};
    [System.Serializable] public class Cycle
    {
        public Quaternion[] rotations;
        public float[] hips;
        public float duration,contactPhase;
        public bool Ready=>rotations!=null&&rotations.Length==Frames*Joints.Length&&hips!=null&&hips.Length==Frames&&duration>0;
    }
    public Cycle standing,walking,running,left,right,backward;
    public Cycle bladeGuard;
    public Cycle[] bladeCuts;
    static StreetGait instance;
    public static StreetGait Current=>instance?instance:instance=Resources.Load<StreetGait>("StreetGait");
    public bool Ready=>standing!=null&&standing.Ready&&walking!=null&&walking.Ready&&running!=null&&running.Ready;

    public struct Sample
    {
        Cycle clip; int a,b;float t;
        public Sample(Cycle clip,float phase){
            this.clip=clip;
            float frame=Mathf.Repeat(phase,1)*Frames;
            a=Mathf.Min((int)frame,Frames-1);b=(a+1)%Frames;t=frame-a;
        }
        public Quaternion Joint(int i)=>Quaternion.Slerp(clip.rotations[a*Joints.Length+i],clip.rotations[b*Joints.Length+i],t);
        public float HipHeight=>Mathf.Lerp(clip.hips[a],clip.hips[b],t);
    }
    public Quaternion Arm(int bone,float phase,float speedBlend){
        var walk=new Sample(walking,phase/(2*Mathf.PI));var run=new Sample(running,phase/(2*Mathf.PI));
        return Quaternion.Slerp(walk.Joint(4+bone),run.Joint(4+bone),speedBlend);
    }
}
