using System.Collections.Generic;
using UnityEngine;

// Only backing quads in a saved district contribute storefront spill.
[DisallowMultipleComponent]
public sealed class ShopWindowLights : MonoBehaviour
{
    const int Limit = 6;
    // Display backing modes from elevation_plan.py. Other interior faces start at 140.
    const int BackingMode = 128;
    const int ProfileCount = 12;
    const float LegacyStrength = .44f, LegacyWarmth = .5f;
    const float NearRange = 52f;
    const float FarRange = 70f;
    static readonly int Count = Shader.PropertyToID("_BDShopCount");
    static readonly int Positions = Shader.PropertyToID("_BDShopPos");
    static readonly int Shapes = Shader.PropertyToID("_BDShopShape");
    static readonly int Night = Shader.PropertyToID("_BDNight");
    static readonly List<ShopWindowLights> Active = new();
    static readonly Vector4[] positions = new Vector4[Limit], shapes = new Vector4[Limit];
    static readonly float[] scores = new float[Limit];
    static float nextUpdate;
    static int publishedCount;
    static int lastPreset;
    static Vector3 lastEye, lastLook;

    [System.Serializable]
    public struct Source
    {
        public Vector3 center;
        public Vector3 forward;
        public float halfWidth;
        public float strength;
        public float warmth;
    }

    [SerializeField] Source[] windows;

    internal static void Attach(GameObject root, List<Source> sources)
    {
        if (sources.Count == 0) return;
        var list = root.GetComponent<ShopWindowLights>();
        if (!list) list = root.AddComponent<ShopWindowLights>();
        list.windows = sources.ToArray();
        nextUpdate = 0;
    }

    void OnEnable()
    {
        Active.Add(this);
        nextUpdate = 0;
    }

    void OnDisable()
    {
        Active.Remove(this);
        nextUpdate = 0;
        if (Active.Count == 0) Clear();
    }

    internal static bool IsDisplay(string title) =>
        title.StartsWith("Display interiors [", System.StringComparison.Ordinal);

    internal static void Collect(Vector3[] vertices, Color32[] colors, int[] indices, DistrictData map,
        List<Source> sources)
    {
        for (int i = 0; i + 5 < indices.Length; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2], d = indices[i + 5];
            if (indices[i + 3] != a || indices[i + 4] != c ||
                !TryBacking(colors[a], out float strength, out float warmth) ||
                !SameColor(colors[a], colors[b]) || !SameColor(colors[a], colors[c]) ||
                !SameColor(colors[a], colors[d]))
                continue;
            Vector3 rise = vertices[b] - vertices[a], run = vertices[c] - vertices[b];
            if (rise.y < .75f || rise.y > 3.1f || Mathf.Abs(run.y) > .08f) continue;
            float span = run.magnitude;
            if (span < .53f || span > 12f) continue;
            Vector3 center = (vertices[a] + vertices[b] + vertices[c] + vertices[d]) * .25f;
            float sill = center.y - rise.y * .5f - map.ground.Height(center.x, center.z);
            if (sill < .16f || sill > 1.65f) continue;
            Vector3 normal = Vector3.Cross(rise, run);
            if (Mathf.Abs(normal.y) > normal.magnitude * .12f) continue;
            normal.y = 0;
            if (normal.sqrMagnitude < .01f) continue;
            normal.Normalize();
            sources.Add(new Source { center = center + normal * .82f, forward = normal,
                                     halfWidth = Mathf.Min(span * .5f, 3.5f),
                                     strength = strength, warmth = warmth });
            i += 3;
        }
    }

    static bool SameColor(Color32 a, Color32 b) =>
        a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;

    static bool TryBacking(Color32 color, out float strength, out float warmth)
    {
        int profile = color.a - BackingMode;
        if (profile >= 0 && profile < ProfileCount)
        {
            strength = .19f + .15f * (profile % 4);
            warmth = (profile / 4) * .5f;
            return true;
        }
        strength = LegacyStrength;
        warmth = LegacyWarmth;
        return color.a == 0 && color.r == 87 && color.g == 83 && color.b == 73;
    }

    internal static void Refresh(Camera camera, int preset)
    {
        if (!camera || camera.cullingMask == 0 || Shader.GetGlobalFloat(Night) <= .10f)
        {
            Clear();
            return;
        }
        Vector3 eye = camera.transform.position, look = camera.transform.forward;
        if (Time.unscaledTime < nextUpdate && preset == lastPreset && (eye - lastEye).sqrMagnitude < 16 &&
            Vector3.Dot(look, lastLook) > .965f) return;
        nextUpdate = Time.unscaledTime + .18f;
        lastEye = eye;
        lastLook = look;
        lastPreset = preset;
        int cap = preset == 0 ? 3 : preset == 1 ? 5 : Limit;
        int count = 0;
        foreach (var district in Active)
        {
            if (district.windows == null ||
                (camera.cullingMask & (1 << district.gameObject.layer)) == 0) continue;
            var frame = district.transform;
            Vector3 localEye = frame.InverseTransformPoint(eye);
            Vector3 localLook = frame.InverseTransformDirection(look);
            foreach (var window in district.windows)
            {
                Vector3 offset = localEye - window.center;
                float distance = offset.sqrMagnitude;
                if (distance >= FarRange * FarRange) continue;
                float radius = Mathf.Sqrt(distance);
                float alignment = -Vector3.Dot(offset, localLook) / Mathf.Max(radius, .01f);
                // Keep sources just outside the frame eligible for reflected light.
                float viewPenalty = 625 * (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(.05f, .78f, alignment)));
                float score = distance + viewPenalty + Mathf.Max(0, -Vector3.Dot(offset, window.forward)) * 5;
                if (count == cap && score >= scores[count - 1]) continue;
                int at = Mathf.Min(count, cap - 1);
                while (at > 0 && score < scores[at - 1])
                {
                    scores[at] = scores[at - 1];
                    positions[at] = positions[at - 1];
                    shapes[at] = shapes[at - 1];
                    --at;
                }
                scores[at] = score;
                float weight = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(NearRange, FarRange, radius));
                Vector3 center = frame.TransformPoint(window.center);
                Vector3 forward = frame.TransformDirection(window.forward);
                positions[at] = new Vector4(center.x, center.y, center.z, window.halfWidth);
                // Legacy imported scene data may already contain a serialized source list.
                float strength = window.strength > 0 ? window.strength : LegacyStrength;
                float warmth = window.strength > 0 ? window.warmth : LegacyWarmth;
                shapes[at] = new Vector4(forward.x, forward.z, weight * strength, warmth);
                count = Mathf.Min(count + 1, cap);
            }
        }
        if (count == 0) { Clear(); return; }
        System.Array.Clear(positions, count, Limit - count);
        System.Array.Clear(shapes, count, Limit - count);
        Shader.SetGlobalVectorArray(Positions, positions);
        Shader.SetGlobalVectorArray(Shapes, shapes);
        Shader.SetGlobalInteger(Count, count);
        publishedCount = count;
    }

    internal static void Clear()
    {
        if (publishedCount == 0) return;
        System.Array.Clear(positions, 0, Limit);
        System.Array.Clear(shapes, 0, Limit);
        Shader.SetGlobalVectorArray(Positions, positions);
        Shader.SetGlobalVectorArray(Shapes, shapes);
        Shader.SetGlobalInteger(Count, 0);
        publishedCount = 0;
        nextUpdate = 0;
    }
}
