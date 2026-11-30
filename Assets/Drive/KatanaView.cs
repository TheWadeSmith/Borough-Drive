using System.Collections.Generic;
using UnityEngine;

// One render-only mesh shared by the local and remote avatars.
public sealed class KatanaView
{
    static Mesh mesh;
    static Material[] finishes;
    readonly Transform prop;
    readonly HandgunView.Hand grip;
    readonly TrailRenderer trail;
    static Material trailFinish;

    public KatanaView(Animator animator)
    {
        grip = new HandgunView.Hand(animator, true);
        prop = new GameObject("Katana").transform;
        prop.SetParent(grip.wrist, false);
        if (!mesh) MakeMesh();
        prop.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
        prop.gameObject.AddComponent<MeshRenderer>().sharedMaterials = finishes;
        var tip=new GameObject("Blade sweep").transform;
        tip.SetParent(prop,false);tip.localPosition=new Vector3(0,.055f,.81f);
        trail=tip.gameObject.AddComponent<TrailRenderer>();
        if(!trailFinish)trailFinish=new Material(Resources.Load<Shader>("PulseTrail"));
        trail.sharedMaterial=trailFinish;trail.time=.105f;trail.minVertexDistance=.03f;
        trail.startWidth=.13f;trail.endWidth=.008f;trail.startColor=new Color(.78f,.93f,1,.62f);
        trail.endColor=new Color(.78f,.93f,1,0);trail.emitting=false;
    }

    public void Pose(float swing,Quaternion runningBlade,float carry)
    {
        prop.gameObject.SetActive(true);
        bool slashing=swing>=.20f && swing<=.73f;
        if(slashing && !trail.emitting)trail.Clear();
        trail.emitting=slashing;
        var frame=grip.PalmFrame;
        if(carry>0){
            var desired=runningBlade*Quaternion.Euler(82,0,0);
            var turn=Quaternion.Slerp(Quaternion.identity,desired*Quaternion.Inverse(frame),carry);
            grip.wrist.rotation=turn*grip.wrist.rotation;
            frame=grip.PalmFrame;
        }
        grip.CloseOnHilt();
        var palm = grip.middle ? grip.middle : grip.wrist;
        prop.SetPositionAndRotation(palm.position, frame * Quaternion.Euler(-82, 0, 0));
    }

    public void Hide()
    {
        if (!prop.gameObject.activeSelf) return;
        trail.emitting=false;trail.Clear();
        prop.gameObject.SetActive(false);
        grip.Relax();
    }

    static void MakeMesh()
    {
        var vertices = new List<Vector3>();
        var faces = new List<int>[] { new(), new(), new(), new() };
        void RingSegment(float z0, float z1, float rx0, float rx1, float ry0, float ry1,
                         float curve0, float curve1, int sides, int finish)
        {
            int start = vertices.Count;
            for (int end = 0; end < 2; end++)
            {
                for (int i = 0; i < sides; i++)
                {
                    float a = i * 2 * Mathf.PI / sides;
                    vertices.Add(new Vector3(Mathf.Cos(a) * (end == 0 ? rx0 : rx1),
                        Mathf.Sin(a) * (end == 0 ? ry0 : ry1) + (end == 0 ? curve0 : curve1), end == 0 ? z0 : z1));
                }
            }
            var tris = faces[finish];
            for (int i = 0; i < sides; i++)
            {
                int a = start+i, b = start+(i+1)%sides;
                tris.AddRange(new[] { a,b,b+sides, a,b+sides,a+sides });
                if (i > 0 && i < sides-1)
                    tris.AddRange(new[] { start,b,a, start+sides,a+sides,b+sides });
            }
        }
        RingSegment(-.17f,.09f,.018f,.018f,.022f,.022f,0,0,10,1);
        for (int i=0;i<9;i++)
        {
            float z=-.16f+i*.029f;
            RingSegment(z,z+.009f,.019f,.019f,.023f,.023f,0,0,10,2);
        }
        RingSegment(.09f,.104f,.045f,.045f,.052f,.052f,0,0,16,3);
        for(int i=0;i<12;i++)
        {
            float a=i/12f,b=(i+1)/12f;
            RingSegment(.104f+.79f*a,.104f+.79f*b,.005f,i==11?.001f:.005f,
                .023f*(1-.28f*a),i==11?.001f:.023f*(1-.28f*b),.064f*a*a,.064f*b*b,4,0);
        }
        mesh=new Mesh {name="Curved katana"};
        mesh.SetVertices(vertices);mesh.subMeshCount=faces.Length;
        for(int i=0;i<faces.Length;i++)mesh.SetTriangles(faces[i],i);
        mesh.RecalculateNormals();mesh.RecalculateBounds();
        var shader=Resources.Load<Shader>("Enamel");
        var colors=new[]{new Color(.81f,.87f,.92f),new Color(.10f,.13f,.17f),new Color(.26f,.31f,.36f),new Color(.63f,.44f,.21f)};
        finishes=new Material[colors.Length];
        for(int i=0;i<colors.Length;i++){
            finishes[i]=new Material(shader){color=colors[i]};
            finishes[i].SetFloat("_Gloss",i==0?.9f:.2f);
        }
    }
}
