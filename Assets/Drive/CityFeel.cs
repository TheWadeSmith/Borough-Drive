using MoreMountains.Feedbacks;
using UnityEngine;
using UnityEngine.InputSystem;

// The FEEL players animate presentation proxies. Physics and network poses never read them.
public sealed class CityFeel : MonoBehaviour
{
    public enum Cue { Navigate, Confirm, Step, Door, Landing, Crash, Repair, Break, Blast, Swing, Shot, Score, Brake, Injury }
    static readonly string[] Levels={"Off","Reduced","Normal"};
    DistrictSession session;
    Transform cameraOffset,uiOffset;
    MMF_Player motion,interfacePulse;
    MMF_PositionSpring lift;
    MMF_RotationSpring tilt;
    MMF_ScaleSpring accent;
    Gamepad motorPad;
    float motorUntil,lastStep=-1;
    int level;
    readonly int[] counts=new int[(int)Cue.Injury+1];
    public int Count(Cue cue)=>counts[(int)cue];
    public int Level=>level;
    public float Strength=>level==2?1:level==1?.35f:0;
    public string LevelName=>Levels[level];
    public float UiPulse=>uiOffset&&level!=0?Mathf.Clamp(uiOffset.localScale.x-1,0,.16f):0;
    public float MotionAmount=>cameraOffset?cameraOffset.localPosition.magnitude:0;

    public void Initialize(DistrictSession owner){
        session=owner;level=Mathf.Clamp(PlayerPrefs.GetInt("Borough.FeedbackLevel",2),0,2);
        motion=Player("FEEL world and movement",out cameraOffset);
        lift=new MMF_PositionSpring{AnimatePositionTarget=cameraOffset,Space=MMF_PositionSpring.Spaces.Local,
            DampingX=.80f,DampingY=.75f,DampingZ=.78f,FrequencyX=6,FrequencyY=6,FrequencyZ=6};
        tilt=new MMF_RotationSpring{AnimateRotationTarget=cameraOffset,DampingX=.76f,DampingY=.8f,DampingZ=.74f,FrequencyX=5,FrequencyY=5,FrequencyZ=6};
        motion.AddFeedback(lift);motion.AddFeedback(tilt);motion.Initialization();
        interfacePulse=Player("FEEL interface",out uiOffset);
        accent=new MMF_ScaleSpring{AnimateScaleTarget=uiOffset,DampingX=.67f,DampingY=.67f,DampingZ=.67f,FrequencyX=5,FrequencyY=5,FrequencyZ=5};
        interfacePulse.AddFeedback(accent);interfacePulse.Initialization();
    }
    MMF_Player Player(string label,out Transform target){
        target=new GameObject(label).transform;target.SetParent(transform,false);
        var player=target.gameObject.AddComponent<MMF_Player>();
        player.AutoInitialization=false;player.ForceTimescaleMode=true;player.ForcedTimescaleMode=TimescaleModes.Unscaled;
        player.CanPlayWhileAlreadyPlaying=true;return player;
    }
    public void Cycle(int step){
        SetLevel((level+(step<0?2:1))%3,true);
    }
    public void SetLevel(int value,bool save){
        level=Mathf.Clamp(value,0,2);
        if(save){PlayerPrefs.SetInt("Borough.FeedbackLevel",level);PlayerPrefs.Save();}
        if(level==0)StopMotor();
    }
    public void Play(Cue cue,float weight=1,Vector3? source=null){
        float intensity=Strength*Mathf.Clamp01(weight);
        if(source.HasValue && session.Ready){
            float radius=cue==Cue.Blast?23:11;
            intensity*=Mathf.Clamp01(1-Vector3.Distance(source.Value,session.PlayerPosition)/radius);
        }
        if(intensity<.015f)return;
        if(cue==Cue.Step){
            if(Time.unscaledTime-lastStep<.20f)return;
            lastStep=Time.unscaledTime;
        }
        counts[(int)cue]++;
        // Vertical impulse, pitch impulse, interface accent, low/high motor envelope.
        (float up,float pitch,float ui,float vibration)=cue switch {
            Cue.Navigate=>(0,0,4.2f,.025f), Cue.Confirm=>(0,0,5.5f,.075f),
            Cue.Brake=>(-.48f,9.5f,0,.15f), Cue.Step=>(-.68f,0,0,0), Cue.Door=>(-.47f,3.6f,2.0f,.13f),
            Cue.Landing=>(-1.45f,16f,2f,.48f), Cue.Crash=>(0,0,0,.53f),
            Cue.Repair=>(.40f,-2.9f,4.3f,.17f), Cue.Break=>(-.36f,5f,0,.13f),
            Cue.Blast=>(-1.6f,19f,0,.54f), Cue.Swing=>(.09f,-3.8f,0,.095f),
            Cue.Injury=>(-.85f,10,4,.42f), Cue.Shot=>(0,-4.8f,0,.095f), _=>(0,0,5.4f,.13f)
        };
        if(up!=0||pitch!=0){
            lift.BumpPositionMin=lift.BumpPositionMax=Vector3.up*(up*intensity);
            tilt.BumpRotationMin=tilt.BumpRotationMax=Vector3.right*(pitch*intensity);
            motion.PlayFeedbacks();
        }
        if(ui>0){
            accent.BumpScaleMin=accent.BumpScaleMax=Vector3.one*(ui*intensity);
            interfacePulse.PlayFeedbacks();
        }
        if(vibration<=0||!Application.isFocused || !session.Car || !session.Car.PadActive || Gamepad.current==null)return;
        if(motorPad!=null && motorPad!=Gamepad.current)StopMotor();
        motorPad=Gamepad.current;
        float amount=Mathf.Clamp01(vibration*intensity);
        motorPad.SetMotorSpeeds(amount*.72f,amount);
        motorUntil=Time.unscaledTime+Mathf.Lerp(.035f,.18f,amount);
    }
    public void Apply(Camera lens){
        if(level==0||!cameraOffset)return;
        var offset=Vector3.ClampMagnitude(cameraOffset.localPosition,.045f);
        lens.transform.position+=lens.transform.rotation*offset;
        var angle=Mathf.Clamp(Mathf.DeltaAngle(0,cameraOffset.localEulerAngles.x),-.85f,.85f);
        lens.transform.rotation*=Quaternion.Euler(angle,0,0);
    }
    void Update(){if(motorPad!=null && Time.unscaledTime>=motorUntil)StopMotor();}
    void StopMotor(){if(motorPad!=null && motorPad.added)motorPad.SetMotorSpeeds(0,0);motorPad=null;}
    void OnApplicationFocus(bool focus){if(!focus)StopMotor();}
    void OnDisable(){StopMotor();}
}
