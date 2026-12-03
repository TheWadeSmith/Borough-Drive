using System.Collections.Generic;
using UnityEngine;

public sealed class TrafficSignals
{
    readonly RoadControl[] controls;
    readonly Renderer[][] lenses;
    readonly List<Material> materials=new();
    readonly Material[] lit=new Material[3],unlit=new Material[3];
    readonly int[] current;
    readonly GameObject[] masts;
    public bool Dark(int i)=>masts[i] && !masts[i].activeSelf;
    float next;
    readonly Dictionary<int,Mesh> yieldMarks=new();
    // Baked controls sit 3.7 m before the junction node, which can be on a crosswalk or inside a
    // wide junction. Move each one back to about 1.2 m before the crosswalk, or 1 m before the
    // crossing carriageway, and move the lane stops with it. Returns, per control, the distance
    // from the line to the far edge of the junction, which a car needs free before it enters.
    const float BakedSetback=3.7f,CrosswalkHalf=1.57f,MaxSetback=20;
    public static float[] PlaceStopLines(RoadControl[] controls,TrafficCircuit[] routes,DistrictData map){
        var clearance=new float[controls.Length];var shift=new float[controls.Length];
        var crossings=map.curbCrossings??System.Array.Empty<CrossingApproaches.Crossing>();
        for(int i=0;i<controls.Length;i++){
            var c=controls[i];var v=new Vector2(Mathf.Sin(c.yaw*Mathf.Deg2Rad),Mathf.Cos(c.yaw*Mathf.Deg2Rad));
            var node=new Vector2(c.x,c.z)+v*BakedSetback;
            float edge=0,far=0;
            foreach(var road in map.roads){
                if(road.points==null)continue;float half=road.widthMetres>0?road.widthMetres*.5f:5;
                for(int k=1;k<road.points.Length;k++){
                    var a=road.points[k-1];var b=road.points[k];var axis=b-a;float length=axis.magnitude;
                    if(length<.5f||SegmentDistance(node,a,b)>2)continue;
                    axis/=length;float along=Mathf.Abs(Vector2.Dot(axis,v));
                    if(along>.82f){far=Mathf.Max(far,half);continue;}
                    float reach=half/Mathf.Max(.5f,Mathf.Sqrt(1-along*along));
                    edge=Mathf.Max(edge,reach);
                }
            }
            float crosswalk=0;
            foreach(var x in crossings){
                var across=new Vector2(x.dx,x.dz).normalized;
                if(c.HasPaintSpan){
                    float trafficSide=map.drivingSide=="left"?-1:1;
                    crosswalk=Mathf.Max(crosswalk,ApproachCrosswalkSetback(node,v,across,x,trafficSide*c.paintOffset,c.paintSpan,edge));
                    continue;
                }
                if(Mathf.Abs(Vector2.Dot(across,v))>.5f)continue;
                var rel=node-new Vector2(x.x,x.z);float upstream=Vector2.Dot(rel,v),side=Mathf.Abs(rel.x*v.y-rel.y*v.x);
                if(side<4.5f&&upstream>-1&&upstream<edge+8)crosswalk=Mathf.Max(crosswalk,upstream+CrosswalkHalf+1.2f);
            }
            float setback=Mathf.Min(MaxSetback,Mathf.Max(BakedSetback,edge+1,crosswalk));
            // Wider approaches can have a skewed crosswalk more than 20 m from the intersection centre.
            if(c.HasPaintSpan){
                setback=Mathf.Max(setback,crosswalk);
                if(setback>c.paintRoom)c.unpaintedApproach=true;
            }
            shift[i]=setback-BakedSetback;c.x-=v.x*shift[i];c.z-=v.y*shift[i];
            clearance[i]=setback+Mathf.Max(3,Mathf.Max(edge,far));
        }
        // Each lane stops where it crosses the moved line, which on a curving approach is not
        // simply the same distance further back along the lane.
        foreach(var route in routes)foreach(var stop in route.stops){
            if(stop.control<0||stop.control>=shift.Length||shift[stop.control]<=0)continue;
            var c=controls[stop.control];var line=new Vector2(c.x,c.z);
            var v=new Vector2(Mathf.Sin(c.yaw*Mathf.Deg2Rad),Mathf.Cos(c.yaw*Mathf.Deg2Rad));
            float at=stop.at-shift[stop.control],ahead=Vector2.Dot(route.At(stop.at)-line,v);
            for(float d=stop.at-.25f;d>=stop.at-shift[stop.control]-24;d-=.25f){
                float side=Vector2.Dot(route.At(d)-line,v);
                if(side<=0){at=d+.25f*side/(side-ahead);break;}
                ahead=side;
            }
            stop.at=route.Station(at);
        }
        return clearance;
    }
    internal static float ApproachCrosswalkSetback(Vector2 node,Vector2 travel,Vector2 across,
        CrossingApproaches.Crossing crossing,float lateralCenter,float span,float junctionEdge){
        var right=new Vector2(travel.y,-travel.x);
        float lateral=Vector2.Dot(across,right),along=Vector2.Dot(across,travel);
        if(Mathf.Abs(lateral)<.70f)return 0;
        var delta=new Vector2(crossing.x,crossing.z)-node;
        float upstream=-Vector2.Dot(delta,travel);
        if(upstream< -1||upstream>junctionEdge+8)return 0;
        float center=Vector2.Dot(delta,right),left=lateralCenter-span*.5f,rightEdge=lateralCenter+span*.5f;
        float reach=crossing.reach*Mathf.Abs(lateral)+CrosswalkHalf*Mathf.Abs(along);
        if(center+reach<left||center-reach>rightEdge)return 0;
        // Project both ends of the painted bar against the near edge of the skew crossing.
        float skew=along/lateral;
        float nearEdge=upstream+Mathf.Max((center-left)*skew,(center-rightEdge)*skew);
        return nearEdge+(CrosswalkHalf+1.22f)/Mathf.Abs(lateral)+.18f;
    }
    internal static float SegmentDistance(Vector2 p,Vector2 a,Vector2 b){
        var d=b-a;float t=d.sqrMagnitude<1e-6f?0:Mathf.Clamp01(Vector2.Dot(p-a,d)/d.sqrMagnitude);
        return (a+d*t-p).magnitude;
    }
    public static int Aspect(RoadControl c,float clock){
        float t=Mathf.Repeat(clock+c.group*7.3f+c.phase*18f,36);
        return t<14?2:t<16.5f?1:0;
    }
    Material Finish(Color c,float glow=0){
        var m=new Material(Resources.Load<Shader>("Enamel")){color=c};m.SetFloat("_Emit",glow);materials.Add(m);return m;
    }
    static GameObject Part(Transform root,string name,PrimitiveType shape,Vector3 position,Vector3 size,Material mat,bool solid=false){
        var go=GameObject.CreatePrimitive(shape);go.name=name;go.transform.SetParent(root,false);
        go.transform.localPosition=position;go.transform.localScale=size;go.GetComponent<Renderer>().sharedMaterial=mat;
        if(!solid){var col=go.GetComponent<Collider>();col.enabled=false;Object.Destroy(col);}return go;
    }
    public TrafficSignals(Transform parent,RoadControl[] data,DistrictGround ground,DistrictFurniture furniture,SpeedLimitSign[] speedSigns){
        controls=data;lenses=new Renderer[data.Length][];current=new int[data.Length];masts=new GameObject[data.Length];
        var pole=Finish(new Color(.29f,.32f,.31f));var caseMat=Finish(new Color(.18f,.19f,.18f));var white=Finish(new Color(.85f,.84f,.76f));
        Color[] hues={new(.99f,.07f,.035f),new(1,.63f,.06f),new(.10f,.9f,.42f)};
        for(int j=0;j<3;j++){lit[j]=Finish(hues[j],.82f);unlit[j]=Finish(hues[j]*.17f);}
        var regulatory=new Material(Resources.Load<Shader>("RoadSignFace")){mainTexture=Resources.Load<Texture2D>("RegulatorySigns")};materials.Add(regulatory);
        var yieldFace=new Material(regulatory);materials.Add(yieldFace);regulatory.mainTextureScale=yieldFace.mainTextureScale=new Vector2(.5f,1);yieldFace.mainTextureOffset=new Vector2(.5f,0);
        int first=furniture.ReserveRoadFixtures(data.Length+(speedSigns?.Length??0));
        for(int i=0;i<data.Length;i++){
            var c=data[i];var mast=new GameObject(c.kind==0?"Traffic light":c.kind==1?"Stop sign":"Yield sign").transform;
            var atPole=c.VisualPole;
            mast.SetParent(parent,false);mast.SetPositionAndRotation(new Vector3(atPole.x,ground.Height(atPole.x,atPole.y)+.12f,atPole.y),Quaternion.Euler(0,c.yaw,0));
            bool overhead=c.Overhead;
            float headY=overhead?c.mastHeight:3.8f;
            float height=overhead?headY+.86f:c.kind==0?3.95f:2.45f;
            float diameter=overhead?.28f:.125f;
            Part(mast,"Galvanized mast",PrimitiveType.Cylinder,Vector3.up*(height/2),new Vector3(diameter,height/2,diameter),pole,c.kind!=0);
            if(c.kind==0){
                float headX=overhead?-c.mastSpan:0;
                if(overhead){
                    Part(mast,"Signal mast arm",PrimitiveType.Cylinder,new Vector3(headX*.5f,headY+.75f,0),
                        new Vector3(.16f,c.mastSpan*.5f+.10f,.16f),pole).transform.localRotation=Quaternion.Euler(0,0,90);
                    Part(mast,"Signal hanger",PrimitiveType.Cube,new Vector3(headX,headY+.64f,0),new Vector3(.12f,.26f,.12f),pole);
                    Part(mast,"Signal backplate",PrimitiveType.Cube,new Vector3(headX,headY,.014f),new Vector3(.58f,1.28f,.055f),caseMat);
                }
                var head=new Vector3(headX,headY,-.11f);
                Part(mast,"Signal housing",PrimitiveType.Cube,head,new Vector3(.42f,1.12f,.28f),caseMat);
                lenses[i]=new Renderer[3];current[i]=-1;
                for(int j=0;j<3;j++)lenses[i][j]=Part(mast,"Signal lens",PrimitiveType.Sphere,new Vector3(headX,headY+(.34f-j*.34f),-.26f),new Vector3(.255f,.255f,.08f),unlit[j]).GetComponent<Renderer>();
                var shaft=mast.gameObject.AddComponent<CapsuleCollider>();
                shaft.center=Vector3.up*(height*.5f);shaft.height=height;shaft.radius=overhead?.14f:.075f;
                var housing=mast.gameObject.AddComponent<BoxCollider>();
                housing.center=head;housing.size=new Vector3(.42f,1.12f,.28f);
                if(overhead)SignMount.CarvePost(mast.gameObject,.30f);
                masts[i]=mast.gameObject;
                int control=i;
                furniture.AddSignal(mast.gameObject,first+i,()=>SetAspect(control,-1));
            }else Part(mast,"Regulatory face",PrimitiveType.Quad,new Vector3(0,2.38f,-.08f),new Vector3(.83f,.83f,1),c.kind==1?regulatory:yieldFace);
            if(c.unpaintedApproach)continue;
            var dir=Quaternion.Euler(0,c.yaw,0);
            var right=dir*Vector3.right;
            float side=furniture.Map.drivingSide=="left"?-1:1;
            // The control point is on the centreline. Size the bar to the controlled
            // lane using the surveyed mast setback and conform it to both road gradients.
            float verge=Vector3.Dot(new Vector3(c.poleX-c.x,0,c.poleZ-c.z),right)*side;
            float lane=Mathf.Clamp(verge-1.1f,2.35f,3.6f);
            float span=c.HasPaintSpan?c.paintSpan:lane-.18f;
            var at=new Vector3(c.x,0,c.z)+right*(side*(c.HasPaintSpan?c.paintOffset:lane*.5f));
            at.y=ground.Height(at.x,at.z)-.010f;
            var normal=new Vector3(ground.Height(at.x-.4f,at.z)-ground.Height(at.x+.4f,at.z),.8f,
                ground.Height(at.x,at.z-.4f)-ground.Height(at.x,at.z+.4f)).normalized;
            dir=Quaternion.LookRotation(Vector3.ProjectOnPlane(dir*Vector3.forward,normal),normal);
            if(c.kind==2){
                int count=c.HasPaintSpan?Mathf.Max(1,1+Mathf.FloorToInt((span-.32f)/.49f)):5;
                if(!yieldMarks.TryGetValue(count,out var yieldMark))yieldMarks.Add(count,yieldMark=MakeYieldMark(count));
                var teeth=new GameObject("Yield line");teeth.transform.SetParent(parent,false);
                teeth.transform.SetPositionAndRotation(at+Vector3.up*.008f,dir);
                teeth.AddComponent<MeshFilter>().sharedMesh=yieldMark;
                var renderer=teeth.AddComponent<MeshRenderer>();renderer.sharedMaterial=white;
                renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
            }else{
                var bar=Part(parent,"Stop line",PrimitiveType.Cube,at,new Vector3(span,.008f,c.HasPaintSpan ? .36f : .29f),white);
                bar.transform.rotation=dir;bar.GetComponent<Renderer>().shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }
        PlaceSpeedSigns(parent,speedSigns,ground,furniture,pole,first+data.Length);
        Update(0);
    }
    internal static bool ValidSpeedSign(SpeedLimitSign sign,DistrictData map)=>
        sign!=null&&sign.mph>=5&&sign.mph<=85&&!float.IsNaN(sign.yaw)&&!float.IsInfinity(sign.yaw)
        &&Mathf.Abs(sign.x)<=map.halfX&&Mathf.Abs(sign.z)<=map.halfZ;
    void PlaceSpeedSigns(Transform parent,SpeedLimitSign[] sites,DistrictGround ground,DistrictFurniture furniture,Material galvanized,int first){
        if(sites==null||sites.Length==0)return;
        var shader=Resources.Load<Shader>("RoadSignFace");
        var atlas=Resources.Load<Texture2D>("SpeedLimitFaces");
        if(!shader||!atlas)return;
        var faces=new Dictionary<int,Material>();
        for(int i=0;i<sites.Length;i++){
            var sign=sites[i];
            if(!ValidSpeedSign(sign,furniture.Map))continue;
            if(!faces.TryGetValue(sign.mph,out var material)){
                int tile=sign.mph-5;
                material=new Material(shader){mainTexture=atlas,mainTextureScale=Vector2.one/9,
                    mainTextureOffset=new Vector2(tile%9,8-tile/9)/9};
                faces.Add(sign.mph,material);materials.Add(material);
            }
            var root=new GameObject("Speed limit "+sign.mph+" mph").transform;
            root.SetParent(parent,false);
            root.SetPositionAndRotation(new Vector3(sign.x,ground.Height(sign.x,sign.z)+.12f,sign.z),Quaternion.Euler(0,sign.yaw,0));
            var postCenter=Vector3.up*1.17f;
            var postSize=new Vector3(.06f,2.34f,.06f);
            Part(root,"Galvanized sign post",PrimitiveType.Cube,postCenter,postSize,galvanized);
            // Both contacts must reach the breakable fixture on the root, including bumper-height hits.
            var post=root.gameObject.AddComponent<BoxCollider>();post.center=postCenter;post.size=postSize;
            var centre=new Vector3(0,2.40f,-.045f);
            Part(root,"Speed limit face",PrimitiveType.Quad,centre,new Vector3(.61f,.762f,1),material);
            var plate=root.gameObject.AddComponent<BoxCollider>();plate.center=centre;plate.size=new Vector3(.61f,.762f,.055f);
            root.gameObject.AddComponent<SignMount>();
            SignMount.CarvePost(root.gameObject);
            furniture.AddSignPost(root.gameObject,first+i);
        }
    }
    static Mesh MakeYieldMark(int count){
        var vertices=new Vector3[3*count];var indices=new int[3*count];
        for(int i=0;i<count;i++){
            int j=i*3;float x=(i-(count-1)*.5f)*.49f;
            vertices[j]=new Vector3(x-.16f,0,.17f);
            vertices[j+1]=new Vector3(x+.16f,0,.17f);
            vertices[j+2]=new Vector3(x,0,-.27f);
            indices[j]=j;indices[j+1]=j+1;indices[j+2]=j+2;
        }
        var mesh=new Mesh{name="Yield triangles",vertices=vertices,triangles=indices};mesh.RecalculateNormals();return mesh;
    }
    public void Update(float clock){
        if(clock<next && next-clock<.26f)return;next=clock+.2f;
        for(int i=0;i<controls.Length;i++){
            if(lenses[i]!=null && !Dark(i))SetAspect(i,Aspect(controls[i],clock));
        }
    }
    void SetAspect(int i,int aspect){
        if(current[i]==aspect)return;
        current[i]=aspect;
        for(int j=0;j<3;j++)lenses[i][j].sharedMaterial=j==aspect?lit[j]:unlit[j];
    }
    public void Dispose(){foreach(var mesh in yieldMarks.Values)Object.Destroy(mesh);foreach(var m in materials)Object.Destroy(m);}
}
