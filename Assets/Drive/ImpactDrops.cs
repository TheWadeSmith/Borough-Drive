using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

public class ImpactDrops : MonoBehaviour
{
    const int MaxMarks = 2048;
    const int MaxPending = 1024;
    struct Mark {
        public Vector3 point, normal;
        public float size, angle, seed, arrival;
    }
    readonly List<Mark> pending = new(MaxPending);
    readonly Vector3[] vertices = new Vector3[MaxMarks * 4];
    readonly Vector2[] timing = new Vector2[MaxMarks * 4];
    Mesh surface;
    Material stain, spray;
    ParticleSystem particles;
    int slot, visibleCount;
    bool changed;
    public int Emissions { get; private set; }
    public int SurfaceMarks { get; private set; }

    void Awake()
    {
        var shader = Resources.Load<Shader>("StreetSpatter");
        stain = new Material(shader) { name = "Surface spatter" };
        stain.SetTexture("_Splatter", CityAssetSet.Current.splatter);
        spray = new Material(shader) { name = "Airborne droplets" };
        spray.SetFloat("_Airborne", 1);
        var cloud = new GameObject("Impact spray");
        cloud.transform.SetParent(transform, false);
        particles = cloud.AddComponent<ParticleSystem>();
        particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = particles.main;
        main.playOnAwake = false;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.cullingMode = ParticleSystemCullingMode.AlwaysSimulate;
        main.gravityModifier = 1;
        main.maxParticles = MaxPending;
        var emission = particles.emission;
        emission.enabled = false;
        var shape = particles.shape;
        shape.enabled = false;
        var particleRenderer = cloud.GetComponent<ParticleSystemRenderer>();
        particleRenderer.sharedMaterial = spray;
        particleRenderer.renderMode = ParticleSystemRenderMode.Stretch;
        particleRenderer.lengthScale = 1.15f;
        particleRenderer.velocityScale = .025f;
        particles.Play();

        var deck = new GameObject("Pavement and wall spatters");
        deck.transform.SetParent(transform, false);
        surface = new Mesh { name = "Persistent impact marks" };
        surface.MarkDynamic();
        surface.vertices = vertices;
        var uv = new Vector2[vertices.Length];
        var indices = new int[MaxMarks * 6];
        for (int i = 0; i < MaxMarks; i++) {
            int k = i * 4, t = i * 6;
            uv[k] = Vector2.zero; uv[k+1] = Vector2.right;
            uv[k+2] = Vector2.one; uv[k+3] = Vector2.up;
            indices[t] = k; indices[t+1] = k+1; indices[t+2] = k+2;
            indices[t+3] = k; indices[t+4] = k+2; indices[t+5] = k+3;
        }
        surface.uv = uv;
        surface.uv2 = timing;
        surface.triangles = indices;
        surface.bounds = new Bounds();
        deck.AddComponent<MeshFilter>().sharedMesh = surface;
        var renderer = deck.AddComponent<MeshRenderer>();
        renderer.sharedMaterial = stain;
        renderer.allowOcclusionWhenDynamic = false;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = true;
    }

    public void Emit(Vector3 at, Vector3 impulse)
    {
        var rng = new System.Random(++Emissions * 7919);
        float Roll() => (float)rng.NextDouble();
        float strength = Mathf.InverseLerp(1, 18, impulse.magnitude);
        int count = Mathf.RoundToInt(Mathf.Lerp(34, 62, strength));
        for (int i = 0; i < count; i++) {
            var start = at + new Vector3(Roll()-.5f, Roll()-.25f, Roll()-.5f) * .23f;
            var velocity = Vector3.ClampMagnitude(impulse, 12) * Mathf.Lerp(.12f, .38f, Roll())
                         + new Vector3((Roll()-.5f)*5f, .55f+Roll()*3.8f, (Roll()-.5f)*5f);
            float dropSize = Mathf.Lerp(.023f, .074f, Roll());
            float size = Mathf.Lerp(.036f, i%7==0 ? .31f : .13f, Roll());
            // Trace the ballistic arc once. The visible drop ends precisely where
            // its corresponding surface mark begins, including on walls and curbs.
            float lifetime = 1.4f;
            var previous = start;
            for (int step = 1; step <= 14; step++) {
                float t = step * .1f;
                var position = start + velocity*t + Physics.gravity*(.5f*t*t);
                if (Physics.Linecast(previous, position, out var hit, 1, QueryTriggerInteraction.Ignore)) {
                    lifetime = t-.1f + .1f*hit.distance/Mathf.Max(.0001f, Vector3.Distance(previous,position));
                    if (pending.Count < MaxPending)
                        pending.Add(CreateMark(hit,size,Roll(),Roll(),Time.time+lifetime));
                    break;
                }
                previous = position;
            }
            particles.Emit(new ParticleSystem.EmitParams {
                position=start, velocity=velocity, startSize=dropSize, startLifetime=lifetime
            }, 1);
        }
    }

    public void Landing(Vector3 at, int id)
    {
        if (Physics.Raycast(at+Vector3.up*.45f,Vector3.down,out var hit,1.1f,1,QueryTriggerInteraction.Ignore))
            Place(CreateMark(hit,.28f,(id*.618f)%1,(id*.37f)%1,Time.time));
    }

    static Mark CreateMark(RaycastHit hit,float radius,float rotation,float seed,float arrival)
    {
        // The visible lane markings sit slightly above the continuous road collider.
        float offset = hit.collider.name.StartsWith("Road bed") ? .032f :
                       hit.collider.name.StartsWith("Sidewalks") ? .023f : .004f;
        return new Mark { point=hit.point+hit.normal*offset, normal=hit.normal, size=radius,
                          angle=360*rotation, seed=seed, arrival=arrival };
    }

    void Place(Mark mark)
    {
        var reference = Mathf.Abs(mark.normal.y)>.8f ? Vector3.right : Vector3.up;
        var axis = Quaternion.AngleAxis(mark.angle,mark.normal) *
                   Vector3.Cross(mark.normal,reference).normalized * mark.size;
        var other = Vector3.Cross(mark.normal,axis) * (.71f+.27f*mark.seed);
        int i = slot*4;
        vertices[i] = transform.InverseTransformPoint(mark.point-axis-other);
        vertices[i+1] = transform.InverseTransformPoint(mark.point+axis-other);
        vertices[i+2] = transform.InverseTransformPoint(mark.point+axis+other);
        vertices[i+3] = transform.InverseTransformPoint(mark.point-axis+other);
        for (int j=0;j<4;j++) timing[i+j] = new Vector2(mark.arrival, mark.seed);
        slot = (slot+1)%MaxMarks;
        visibleCount = Mathf.Min(visibleCount+1,MaxMarks);
        SurfaceMarks++;
        changed = true;
    }

    void LateUpdate()
    {
        for (int i=pending.Count-1;i>=0;i--) {
            if (pending[i].arrival>Time.time) continue;
            Place(pending[i]);
            pending[i]=pending[pending.Count-1];
            pending.RemoveAt(pending.Count-1);
        }
        if (!changed) return;
        surface.vertices=vertices;
        surface.uv2=timing;
        var range=surface.GetSubMesh(0);
        range.indexCount=visibleCount*6;
        var bounds=new Bounds(vertices[0],Vector3.zero);
        for(int i=1;i<visibleCount*4;i++)bounds.Encapsulate(vertices[i]);
        bounds.Expand(.025f);
        range.bounds=bounds;
        range.firstVertex=0;
        range.vertexCount=visibleCount*4;
        surface.SetSubMesh(0,range,MeshUpdateFlags.DontRecalculateBounds);
        surface.bounds=bounds;
        changed=false;
    }

    void OnDestroy()
    {
        if (surface) Destroy(surface);
        if (stain) Destroy(stain);
        if (spray) Destroy(spray);
    }
}
