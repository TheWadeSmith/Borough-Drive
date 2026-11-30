using UnityEngine;
using UnityEngine.AI;

public enum StreetEvent { Horn, ClosePass, OnCourse, Crash, PersonHit, Gunfire, BladeSwing }

public partial class CityWalker
{
    public enum Reaction : byte { None, Watch, Brace, Dodge, Protest, Flee, Cower, CallOut, FightBack }
    public Reaction Response=>reaction==8?Reaction.FightBack:(Reaction)(reaction&7);
    bool targetingPeer;
    byte returnShots;
    float nextReturnShot;
    public int Reactions {get;private set;}
    public bool CanReact=>!isRemote&&State==Motion.Walking&&agent.enabled&&agent.isOnNavMesh;
    byte reaction;
    float reactionAt=-20,until,nextStimulus,rememberUntil;
    int priority;
    Vector3 interest,escape,savedDestination;
    Transform watchedCar;
    bool hadRoute,followUp;
    Reaction afterRecovery;
    static readonly float[] EscapeAngles={0,40,-40,78,-78};
    static int Urgency(StreetEvent e)=>e==StreetEvent.Gunfire||e==StreetEvent.BladeSwing?4:e==StreetEvent.PersonHit||e==StreetEvent.OnCourse?3:e==StreetEvent.Crash?2:1;
    public bool CanNotice(StreetEvent e)=>CanReact&&(Time.time>=nextStimulus&&Response==Reaction.None||Urgency(e)>priority);
    void StartReaction(byte value,Vector3 position,bool audible){
        reaction=value;reactionAt=Time.time;Reactions++;
        if(Response==Reaction.FightBack)return;
        if(!audible||Response==Reaction.Watch)return;
        var cue = Response switch {
            Reaction.Protest => PedestrianVoiceBank.Cue.Protest,
            Reaction.Flee => PedestrianVoiceBank.Cue.Escape,
            Reaction.Cower => PedestrianVoiceBank.Cue.Shock,
            Reaction.CallOut => PedestrianVoiceBank.Cue.Help,
            _ => PedestrianVoiceBank.Cue.Flinch
        };
        crowd.Feedback.Sound(cue,this,position+Vector3.up*1.48f);
    }
    bool EscapeRoute(Vector3 away,float metres){
        if(away.sqrMagnitude<.01f)away=transform.forward;
        away=away.normalized;
        var origin=agent.nextPosition;Vector3 best=origin;float bestScore=.85f;
        foreach(float angle in EscapeAngles){
            Vector3 dir=Quaternion.Euler(0,angle,0)*away;
            Vector3 far=origin+dir*metres;
            if(NavMesh.Raycast(origin,far,out var hit,PedestrianCrowd.WalkOnly))far=hit.position-dir*.43f;
            if(!NavMesh.SamplePosition(far,out var pad,.62f,PedestrianCrowd.WalkOnly)||Mathf.Abs(pad.position.y-origin.y)>2.5f)continue;
            var delta=pad.position-origin;
            if(Vector3.Dot(delta,dir)<.8f||NavMesh.Raycast(origin,pad.position,out _,PedestrianCrowd.WalkOnly))continue;
            if(IsRoad(pad.position)||IsRoad(origin+delta*.5f))continue;
            if(Blocked(transform.position,Vector3.ClampMagnitude(delta,1.3f)))continue;
            float score=Vector3.Dot(delta,away)+delta.magnitude*.16f;
            if(score>bestScore){bestScore=score;best=pad.position;if(score>metres*.94f)break;}
        }
        if(bestScore<=.85f)return false;
        agent.isStopped=false;return agent.SetDestination(best);
    }
    void Begin(Reaction act,float seconds,bool right,bool audible=true){
        if(act==Reaction.Flee||act==Reaction.Dodge){
            bool flee=act==Reaction.Flee;
            if(EscapeRoute(escape,flee?10+(Id%7):2.9f)){
                agent.speed=flee?3.65f+(Id%6)*.15f:3.2f;agent.acceleration=flee?9:15;
            }else act=Reaction.Cower;
        }
        if(act!=Reaction.Flee&&act!=Reaction.Dodge)agent.isStopped=true;
        until=Time.time+seconds;
        StartReaction((byte)((byte)act|(right?8:0)),transform.position,audible);
    }
    public bool Notice(StreetEvent trigger,Vector3 point,Vector3 away,Transform source=null){
        if(!CanNotice(trigger))return false;
        int urgency=Urgency(trigger);
        bool wary=Time.time<rememberUntil;
        if(Response==Reaction.None){hadRoute=agent.hasPath&&!agent.pathPending;if(hadRoute)savedDestination=bypassLeg!=0?originalGoal:agent.destination;bypassLeg=0;stalledFor=0;}
        priority=urgency;rememberUntil=Time.time+12;nextStimulus=Time.time+(urgency>=3?5:2.8f);
        interest=point;watchedCar=source;escape=Vector3.ProjectOnPlane(away,Vector3.up);
        bool right=Vector3.Dot(point-transform.position,transform.right)>=0;
        bool calm=(Id%5)<2;
        followUp=trigger==StreetEvent.ClosePass||trigger==StreetEvent.OnCourse;
        if(source&&!wary&&(trigger==StreetEvent.Gunfire||trigger==StreetEvent.BladeSwing)&&
           (source.position-transform.position).sqrMagnitude<24*24 && random.NextDouble()<.01){
            targetingPeer=crowd.Session.Link.Peer&&source==crowd.Session.Link.Peer.Avatar;
            followUp=false;nextReturnShot=Time.time+.85f;returnShots=0;
            Begin(Reaction.FightBack,3.4f,false,false);
        }else if(trigger==StreetEvent.BladeSwing){
            Begin(calm&&!wary?Reaction.Cower:Reaction.Flee,2.1f+(Id%4)*.25f,right);
        }else if(trigger==StreetEvent.Gunfire||trigger==StreetEvent.PersonHit&&!calm||wary&&followUp){
            followUp=false;Begin(Reaction.Flee,2.9f+(Id%4)*.32f,right);
        }else if(trigger==StreetEvent.OnCourse)Begin(Reaction.Dodge,.85f,right);
        else if(trigger==StreetEvent.ClosePass)Begin(Reaction.Brace,.55f,right);
        else if(trigger==StreetEvent.Horn)Begin(wary||Id%2==0?Reaction.Protest:Reaction.Watch,1.2f+(Id%4)*.18f,right);
        else Begin(trigger==StreetEvent.PersonHit?Reaction.CallOut:calm?Reaction.Watch:Reaction.Brace,1.9f+(Id%4)*.32f,right);
        return true;
    }
    public void CareerCall(Vector3 at){
        if(!CanReact)return;
        interest=at;escape=transform.position-at;priority=3;nextStimulus=Time.time+3;
        Begin(Reaction.CallOut,3.2f,Vector3.Dot(transform.right,at-transform.position)>=0,false);
    }
    void TickReaction(){
        if(afterRecovery!=Reaction.None&&CanReact){
            var act=afterRecovery;afterRecovery=Reaction.None;escape=transform.position-interest;
            priority=2;rememberUntil=Time.time+12;nextStimulus=Time.time+2.8f;
            Begin(act,act==Reaction.Flee?3.2f:1.75f,Vector3.Dot(interest-transform.position,transform.right)>0);
        }
        if(Response==Reaction.None)return;
        if(Response==Reaction.FightBack){
            var s=crowd.Session;
            bool standing=targetingPeer?s.Link.Together&&s.Link.Friend.mode==DriverMode.Walking&&s.Foot.PeerHealth>0:s.Foot.Mode==DriverMode.Walking&&s.Foot.Health>0;
            if(!standing||!watchedCar||Time.time>=until||(watchedCar.position-transform.position).sqrMagnitude>24*24){
                followUp=false;watchedCar=null;Begin(Reaction.Flee,3.2f,false);return;
            }
            if(Time.time>=nextReturnShot){
                nextReturnShot=Time.time+1.05f;
                if(s.Foot.NpcShot(this,targetingPeer,watchedCar.position+Vector3.up*1.05f))returnShots++;
            }
        }
        if((Response==Reaction.Dodge||Response==Reaction.Flee)&&Time.time-reactionAt>.48f&&!agent.pathPending&&
           agent.velocity.sqrMagnitude<.08f&&Time.time<until-.4f){
            Begin(Reaction.Cower,Mathf.Min(1.5f,until-Time.time),(reaction&8)!=0,false);
        }
        if(Time.time>=until){
            if(followUp){
                followUp=false;
                bool movingAway=watchedCar&&(watchedCar.position-transform.position).sqrMagnitude>4;
                if(movingAway&&Id%4!=0)Begin(Reaction.Protest,1.3f+(Id%4)*.22f,(reaction&8)!=0);
                else Begin(Reaction.Watch,1.0f,(reaction&8)!=0,false);
            }else{ClearReaction(true);return;}
        }
        if(agent.isStopped){
            var facing=(watchedCar?watchedCar.position:interest)-transform.position;facing.y=0;
            if(facing.sqrMagnitude>.4f)transform.rotation=Quaternion.RotateTowards(transform.rotation,Quaternion.LookRotation(facing),Time.deltaTime*270);
        }
    }
    void ClearReaction(bool resume){
        if(Response==Reaction.FightBack)rig?.StowImmediately();
        reaction=0;followUp=false;watchedCar=null;
        agent.speed=walkSpeed;agent.acceleration=2.9f;
        if(resume&&agent.enabled&&agent.isOnNavMesh){
            agent.isStopped=false;agent.ResetPath();
            if(hadRoute)agent.SetDestination(savedDestination);
            nextDecision=Time.time+.12f;
        }
        hadRoute=false;
    }
}
