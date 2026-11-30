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
    Mesh yieldMark;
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
    public TrafficSignals(Transform parent,RoadControl[] data,DistrictGround ground,DistrictFurniture furniture){
        controls=data;lenses=new Renderer[data.Length][];current=new int[data.Length];masts=new GameObject[data.Length];
        var pole=Finish(new Color(.29f,.32f,.31f));var caseMat=Finish(new Color(.18f,.19f,.18f));var white=Finish(new Color(.85f,.84f,.76f));
        Color[] hues={new(.99f,.07f,.035f),new(1,.63f,.06f),new(.10f,.9f,.42f)};
        for(int j=0;j<3;j++){lit[j]=Finish(hues[j],.82f);unlit[j]=Finish(hues[j]*.17f);}
        var regulatory=new Material(Resources.Load<Shader>("RoadSignFace")){mainTexture=Resources.Load<Texture2D>("RegulatorySigns")};materials.Add(regulatory);
        var yieldFace=new Material(regulatory);materials.Add(yieldFace);regulatory.mainTextureScale=yieldFace.mainTextureScale=new Vector2(.5f,1);yieldFace.mainTextureOffset=new Vector2(.5f,0);
        for(int i=0;i<data.Length;i++){
            var c=data[i];var mast=new GameObject(c.kind==0?"Traffic light":c.kind==1?"Stop sign":"Yield sign").transform;
            mast.SetParent(parent,false);mast.SetPositionAndRotation(new Vector3(c.poleX,ground.Height(c.poleX,c.poleZ)+.12f,c.poleZ),Quaternion.Euler(0,c.yaw,0));
            float height=c.kind==0?3.95f:2.45f;
            Part(mast,"Galvanized mast",PrimitiveType.Cylinder,Vector3.up*(height/2),new Vector3(.125f,height/2,.125f),pole,c.kind!=0);
            if(c.kind==0){
                Part(mast,"Signal housing",PrimitiveType.Cube,new Vector3(0,3.8f,-.11f),new Vector3(.42f,1.12f,.28f),caseMat);
                lenses[i]=new Renderer[3];current[i]=-1;
                for(int j=0;j<3;j++)lenses[i][j]=Part(mast,"Signal lens",PrimitiveType.Sphere,new Vector3(0,4.14f-j*.34f,-.26f),new Vector3(.255f,.255f,.08f),unlit[j]).GetComponent<Renderer>();
                var shaft=mast.gameObject.AddComponent<CapsuleCollider>();
                shaft.center=Vector3.up*(height*.5f);shaft.height=height;shaft.radius=.075f;
                var housing=mast.gameObject.AddComponent<BoxCollider>();
                housing.center=new Vector3(0,3.8f,-.11f);housing.size=new Vector3(.42f,1.12f,.28f);
                masts[i]=mast.gameObject;
                int control=i;
                furniture.AddSignal(mast.gameObject,()=>SetAspect(control,-1));
            }else Part(mast,"Regulatory face",PrimitiveType.Quad,new Vector3(0,2.38f,-.08f),new Vector3(.83f,.83f,1),c.kind==1?regulatory:yieldFace);
            var dir=Quaternion.Euler(0,c.yaw,0);
            var right=dir*Vector3.right;
            float side=furniture.Map.drivingSide=="left"?-1:1;
            // The control point is on the centreline. Size the bar to the controlled
            // lane using the surveyed mast setback and conform it to both road gradients.
            float verge=Vector3.Dot(new Vector3(c.poleX-c.x,0,c.poleZ-c.z),right)*side;
            float lane=Mathf.Clamp(verge-1.1f,2.35f,3.6f);
            var at=new Vector3(c.x,0,c.z)+right*(side*lane*.5f);
            at.y=ground.Height(at.x,at.z)-.010f;
            var normal=new Vector3(ground.Height(at.x-.4f,at.z)-ground.Height(at.x+.4f,at.z),.8f,
                ground.Height(at.x,at.z-.4f)-ground.Height(at.x,at.z+.4f)).normalized;
            dir=Quaternion.LookRotation(Vector3.ProjectOnPlane(dir*Vector3.forward,normal),normal);
            if(c.kind==2){
                if(!yieldMark)yieldMark=MakeYieldMark();
                var teeth=new GameObject("Yield line");teeth.transform.SetParent(parent,false);
                teeth.transform.SetPositionAndRotation(at+Vector3.up*.008f,dir);
                teeth.AddComponent<MeshFilter>().sharedMesh=yieldMark;
                var renderer=teeth.AddComponent<MeshRenderer>();renderer.sharedMaterial=white;
                renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
            }else{
                var bar=Part(parent,"Stop line",PrimitiveType.Cube,at,new Vector3(lane-.18f,.008f,.29f),white);
                bar.transform.rotation=dir;bar.GetComponent<Renderer>().shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
            }
        }Update(0);
    }
    static Mesh MakeYieldMark(){
        var vertices=new Vector3[15];var indices=new int[15];
        for(int i=0;i<5;i++){
            int j=i*3;float x=(i-2)*.49f;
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
    public void Dispose(){if(yieldMark)Object.Destroy(yieldMark);foreach(var m in materials)Object.Destroy(m);}
}
