using System;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

public static class BakeCityAssets
{
    const string Male="Assets/Kevin Iglesias/Human Animations/Animations/Male/";
    [MenuItem("Borough Drive/Bake fleet and pedestrian gait")]
    public static void Bake(){
        FleetMeshBaker.Bake();
        BakeGaits();
    }
    public static void BakeGaits(){
        BakeGait(Resources.Load<PedestrianDistrict>("WalkingDistrict").outfits[1],"Assets/Resources/StreetGait.asset");
        BakePlayerGaits();
    }
    public static void BakePlayerGaits(){
        foreach(string role in new[]{"Host","Guest"})
            BakeGait(role=="Host"?CityFleet.Current.host:CityFleet.Current.guest,"Assets/Resources/Drivers/"+role+"Gait.asset");
        EnsureBladeGaits(true);
        AssetDatabase.SaveAssets();
    }
    static void BakeGait(GameObject outfit,string path){
        var gait=AssetDatabase.LoadAssetAtPath<StreetGait>(path);
        if(!gait){gait=ScriptableObject.CreateInstance<StreetGait>();AssetDatabase.CreateAsset(gait,path);}
        gait.standing=Sample(outfit,Male+"Idles/HumanM@Idle01.fbx");
        gait.walking=Sample(outfit,Male+"Movement/Walk/HumanM@Walk01_Forward.fbx");
        gait.running=Sample(outfit,Male+"Movement/Run/HumanM@Run01_Forward.fbx");
        if(path.Contains("/Drivers/")){
            gait.left=Sample(outfit,Male+"Movement/Walk/HumanM@Walk01_Left.fbx");
            gait.right=Sample(outfit,Male+"Movement/Walk/HumanM@Walk01_Right.fbx");
            gait.backward=Sample(outfit,Male+"Movement/Walk/HumanM@Walk01_Backward.fbx");
        }
        EditorUtility.SetDirty(gait);
    }
    public static void EnsureBladeGaits(bool force=false){
        foreach(string role in new[]{"Host","Guest"}){
            var gait=Resources.Load<StreetGait>("Drivers/"+role+"Gait");
            if(!force&&gait.bladeGuard?.Ready==true && gait.bladeCuts?.Length==4 &&
               Array.TrueForAll(gait.bladeCuts,cut=>cut?.Ready==true))continue;
            var outfit=role=="Host"?CityFleet.Current.host:CityFleet.Current.guest;
            const string sword=Male+"Combat/1H/HumanM@";
            gait.bladeGuard=Sample(outfit,sword+"CombatIdle1H01.fbx");
            gait.bladeCuts=new StreetGait.Cycle[4];
            for(int i=0;i<gait.bladeCuts.Length;i++)
                gait.bladeCuts[i]=Sample(outfit,sword+"Attack1H0"+(i+1)+"_R.fbx",true);
            EditorUtility.SetDirty(gait);
        }
        AssetDatabase.SaveAssets();
    }
    static StreetGait.Cycle Sample(GameObject outfit,string path,bool swordCut=false){
        var clip=AssetDatabase.LoadAllAssetsAtPath(path).OfType<AnimationClip>().First(c=>c.humanMotion&&!c.name.StartsWith("__"));
        var actor=UnityEngine.Object.Instantiate(outfit);
        var graph=PlayableGraph.Create("Sample full-body gait");
        try{
            var animator=actor.GetComponentInChildren<Animator>();
            animator.applyRootMotion=false;animator.cullingMode=AnimatorCullingMode.AlwaysAnimate;
            var joints=StreetGait.Joints.Select(animator.GetBoneTransform).ToArray();
            var rest=joints.Select(b=>b?Quaternion.Inverse(b.localRotation):Quaternion.identity).ToArray();
            float neutral=actor.transform.InverseTransformPoint(joints[0].position).y;
            var result=new StreetGait.Cycle{rotations=new Quaternion[StreetGait.Frames*joints.Length],hips=new float[StreetGait.Frames],duration=clip.length};
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            var player=AnimationClipPlayable.Create(graph,clip);
            AnimationPlayableOutput.Create(graph,"Outfit",animator).SetSourcePlayable(player);
            graph.Play();
            var index=animator.GetBoneTransform(HumanBodyBones.RightIndexProximal);
            var little=animator.GetBoneTransform(HumanBodyBones.RightLittleProximal);
            Vector3 previousTip=default;
            float best=float.NegativeInfinity;
            for(int frame=0;frame<StreetGait.Frames;frame++){
                player.SetTime(clip.length*frame/StreetGait.Frames);graph.Evaluate(0);
                for(int j=0;j<joints.Length;j++)
                    result.rotations[frame*joints.Length+j]=joints[j]?rest[j]*joints[j].localRotation:Quaternion.identity;
                if(swordCut){
                    Vector3 axis=(index.position-little.position).normalized;
                    Vector3 tip=actor.transform.InverseTransformPoint(index.position+axis*.88f);
                    // Find the fastest forward-facing portion of this particular cut.
                    float score=(tip-previousTip).magnitude* Mathf.Clamp01(tip.z+.15f);
                    if(frame>=5 && frame<=24 && score>best){
                        best=score;
                        result.contactPhase=(frame-.5f)/StreetGait.Frames;
                    }
                    previousTip=tip;
                }
                result.hips[frame]=actor.transform.InverseTransformPoint(joints[0].position).y-neutral;
            }
            return result;
        }finally{graph.Destroy();UnityEngine.Object.DestroyImmediate(actor);}
    }
}
