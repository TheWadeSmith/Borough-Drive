using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;

public sealed class PulseCourse : MonoBehaviour
{
    const string BestKey="Borough.FinancialDistrict.PulseCircuit.1";
    const float Limit=45;
    static readonly int[] Route={1,3,0,4,2,0,3,1,4,2};
    readonly Collider[] plates=new Collider[5];
    readonly Renderer[] cores=new Renderer[5];
    Material frame,dark,teal,amber,hitLight;
    GameObject lot;
    DistrictSession session;
    public Vector3 StartPoint=>lot.transform.position;
    public bool Available=>lot&&lot.activeSelf;
    public bool Running {get;private set;}
    public int Hits {get;private set;}
    public int ShotsFired {get;private set;}
    public int Accuracy=>ShotsFired==0?0:Mathf.RoundToInt(100f*Hits/ShotsFired);
    public string ScoreLine=>Running||Time.time<resultUntil?$"{Hits} hits   ·   {ShotsFired} shots   ·   {Accuracy}% accuracy":null;
    int flashing=-1;
    float flashUntil;
    public float Elapsed {get;private set;}
    public float Best {get;private set;}
    public Vector3 ActiveLight=>plates[Route[Mathf.Min(Hits,Route.Length-1)]].bounds.center;
    string result;
    float resultUntil;
    public void Build(DistrictSession owner){
        session=owner;
        // This open apron on Water Street has a clear pedestrian path along its street side.
        var at=new Vector3(75.19f,5.79f,-180.37f);
        var rotation=Quaternion.Euler(0,270,0);
        lot=new GameObject("Pulse Circuit lot");lot.transform.SetParent(transform,false);
        lot.transform.SetPositionAndRotation(at,rotation);
        Material Finish(Color color,float emission=0){
            var mat=new Material(Resources.Load<Shader>("Enamel")){color=color};
            mat.SetFloat("_Gloss",.06f);mat.SetFloat("_CoatReflection",0);mat.SetFloat("_Emit",emission);
            return mat;
        }
        frame=Finish(new Color(.11f,.17f,.19f));dark=Finish(new Color(.036f,.070f,.077f));
        teal=Finish(new Color(.23f,.83f,.76f),.26f);amber=Finish(new Color(1,.58f,.14f),.60f);
        hitLight=Finish(new Color(.57f,1f,.90f),.95f);
        Part("Start line",new Vector3(0,.045f,0),new Vector3(2.1f,.022f,.16f),teal);
        for(int side=-1;side<=1;side+=2)
            Part("Start box",new Vector3(side*1.01f,.045f,-.42f),new Vector3(.08f,.022f,.82f),teal);
        var plinth=Part("Signal bank plinth",new Vector3(0,.075f,7),new Vector3(4.65f,.15f,2.25f),frame);
        var obstacle=plinth.gameObject.AddComponent<NavMeshObstacle>();
        obstacle.shape=NavMeshObstacleShape.Box;obstacle.size=Vector3.one;obstacle.carving=true;
        for(int i=0;i<5;i++){
            float x=(i-2)*.90f, z=6.1f+Mathf.Abs(i-2)*.56f;
            float height=1.10f+(i%3)*.36f;
            Part("Pedestal",new Vector3(x,.12f,z),new Vector3(.76f,.20f,.62f),frame);
            Part("Signal post",new Vector3(x,height*.5f,z),new Vector3(.12f,height,.14f),frame);
            var pos=new Vector3(x,height,z);
            var plate=Part("Signal "+(i+1),pos,new Vector3(.76f,.76f,.14f),frame,true);
            plates[i]=plate.GetComponent<Collider>();
            cores[i]=Part("Light",pos-Vector3.forward*.09f,new Vector3(.63f,.63f,.07f),dark);
            Part("Signal inset",pos-Vector3.forward*.14f,new Vector3(.18f,.18f,.025f),teal);
        }
        Part("Pulse Circuit sign",new Vector3(0,2.57f,7.8f),new Vector3(4.2f,.55f,.16f),frame);
        for(int side=-1;side<=1;side+=2)
            Part("Sign support",new Vector3(side*1.97f,1.25f,7.88f),new Vector3(.09f,2.5f,.10f),frame);
        var letters=new GameObject("PULSE CIRCUIT").AddComponent<TextMesh>();
        letters.transform.SetParent(lot.transform,false);letters.transform.localPosition=new Vector3(0,2.57f,7.70f);
        letters.anchor=TextAnchor.MiddleCenter;letters.alignment=TextAlignment.Center;letters.fontSize=72;
        letters.characterSize=.056f;letters.text="P U L S E   C I R C U I T";letters.color=new Color(.74f,.98f,.89f);
        WorldLettering.Bind(letters);
        Best=PlayerPrefs.GetFloat(BestKey,0);
        Debug.Log("Pulse Circuit start at "+at+"; facing "+rotation.eulerAngles.y);
    }
    Renderer Part(string label,Vector3 p,Vector3 scale,Material mat,bool solid=false){
        var go=GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name=label;go.transform.SetParent(lot.transform,false);go.transform.localPosition=p;go.transform.localScale=scale;
        var col=go.GetComponent<Collider>();
        if(!solid){col.enabled=false;Destroy(col);}
        var renderer=go.GetComponent<Renderer>();renderer.sharedMaterial=mat;
        return renderer;
    }
    float Distance=>Vector3.Distance(session.Foot.Position,StartPoint);
    public string Prompt(bool pad){
        if(!Available)return null;
        if(Running)return $"PULSE CIRCUIT     {Hits} / {Route.Length}      {Limit-Elapsed:0.0}s left";
        if(Time.time<resultUntil)return result;
        if(session.Foot.Mode!=DriverMode.Walking||session.Foot.Health==0||Distance>3)return null;
        if(Distance>1.4f)return "Pulse Circuit     Step onto the teal line";
        return (pad?"A / Cross":"E")+"   Start Pulse Circuit"+(Best>0?$"     Best {Best:0.00}s":"     Hit the amber lights");
    }
    void Update(){
        if(!session||!session.Ready||!lot)return;
        bool solo=!session.Link.Active;
        if(lot.activeSelf!=solo)lot.SetActive(solo);
        if(!solo||session.Foot.Mode!=DriverMode.Walking||session.Foot.Health<=0){
            if(Running)Finish("Run ended");return;
        }
        if(session.Car.Paused||session.Car.MapOpen)return;
        if(flashing>=0&&Time.time>=flashUntil){
            cores[flashing].sharedMaterial=dark;flashing=-1;
            if(Running)cores[Route[Hits]].sharedMaterial=amber;
        }
        if(Running){
            Elapsed+=Time.deltaTime;
            if(Elapsed>=Limit)Finish("Time up");
            else if(Distance>2.4f)Finish("Left the start box");
        }else if(!DriverCareer.MenuVisible&&!BoroughPad.Blocked&&Distance<=1.4f&&(Keyboard.current?.eKey.wasPressedThisFrame==true||Gamepad.current?.buttonSouth.wasPressedThisFrame==true)){
            if(flashing>=0)cores[flashing].sharedMaterial=dark;
            flashing=-1;Running=true;Hits=ShotsFired=0;Elapsed=0;resultUntil=0;
            session.Foot.ReadyPracticeCell();cores[Route[0]].sharedMaterial=amber;
        }
    }
    public bool IsPlate(Collider hit)=>hit&&System.Array.IndexOf(plates,hit)>=0;
    public bool Score(Collider hit){
        if(!Running)return false;
        ShotsFired++;
        if(flashing>=0||hit!=plates[Route[Hits]])return false;
        flashing=Route[Hits];flashUntil=Time.time+.16f;
        cores[flashing].sharedMaterial=hitLight;
        session.Feel.Play(CityFeel.Cue.Score);
        if(++Hits==Route.Length){
            if(Best<=0||Elapsed<Best){Best=Elapsed;PlayerPrefs.SetFloat(BestKey,Best);PlayerPrefs.Save();}
            Finish($"Finished in {Elapsed:0.00}s     Best {Best:0.00}s");
        }
        return true;
    }
    void Finish(string message){
        Running=false;result=message;resultUntil=Time.time+7;
        for(int i=0;i<cores.Length;i++)if(i!=flashing)cores[i].sharedMaterial=dark;
    }
    void OnDestroy(){foreach(var mat in new[]{frame,dark,teal,amber,hitLight})if(mat)Destroy(mat);}
}
