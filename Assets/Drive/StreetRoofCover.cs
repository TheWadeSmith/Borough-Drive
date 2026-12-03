using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;

[DisallowMultipleComponent]
public sealed class StreetRoofCover : MonoBehaviour
{
    const int Cells = 96;
    const float Cell = 1.5f;
    const float Span = Cells * Cell;
    const float Empty = -10000f;
    static readonly int CoverHeight = Shader.PropertyToID("_BDCoverHeight");
    static readonly int CoverRect = Shader.PropertyToID("_BDCoverRect");
    static readonly int Night = Shader.PropertyToID("_BDNight");
    static readonly List<StreetRoofCover> Active = new();
    static readonly float[] heights = new float[Cells * Cells];
    static Texture2D texture;
    static Vector2 corner;
    static int layerMask;
    static bool dirty = true, published;
    [SerializeField] Vector3[] soffits;

    sealed class RoofReceipt { public RoofStation[] stations { get; set; } }
    sealed class RoofStation
    {
        public float? coverSoffitM { get; set; }
        public float[][] coverFootprint { get; set; }
    }

    internal static void Collect(string title, Vector3[] vertices, int[] indices, List<Vector3> points)
    {
        if (!title.StartsWith("Bridge soffit [", System.StringComparison.Ordinal) &&
            !title.StartsWith("Surveyed fuel soffit [", System.StringComparison.Ordinal) &&
            !title.StartsWith("Arcade soffits [", System.StringComparison.Ordinal) &&
            !title.StartsWith("Fuel canopy [", System.StringComparison.Ordinal) &&
            !title.StartsWith("Fuel pitched_canopy [", System.StringComparison.Ordinal)) return;
        foreach (int index in indices) points.Add(vertices[index]);
    }

    internal static void Attach(GameObject root, List<Vector3> points, string parkingLayout)
    {
        CollectReviewedCover(points, parkingLayout);
        if (points.Count == 0) return;
        var source = root.GetComponent<StreetRoofCover>();
        if (!source) source = root.AddComponent<StreetRoofCover>();
        source.soffits = points.ToArray();
        dirty = true;
    }

    static void CollectReviewedCover(List<Vector3> points, string parkingLayout)
    {
        if (string.IsNullOrEmpty(parkingLayout) ||
            parkingLayout.IndexOf("\"coverSoffitM\"", System.StringComparison.Ordinal) < 0) return;
        RoofReceipt receipt;
        try { receipt = JsonConvert.DeserializeObject<RoofReceipt>(parkingLayout); }
        catch (JsonException) { return; }
        if (receipt?.stations == null) return;
        foreach (var station in receipt.stations)
        {
            if (station?.coverFootprint is not { Length: 4 } footprint ||
                station.coverSoffitM is not float height || !float.IsFinite(height)) continue;
            var corners = new Vector3[4];
            bool valid = true;
            for (int i = 0; i < corners.Length; i++)
            {
                var p = footprint[i];
                if (p is not { Length: 2 } || !float.IsFinite(p[0]) || !float.IsFinite(p[1]))
                {
                    valid = false;
                    break;
                }
                corners[i] = new Vector3(p[0], height, p[1]);
            }
            if (!valid) continue;
            points.Add(corners[0]); points.Add(corners[1]); points.Add(corners[2]);
            points.Add(corners[0]); points.Add(corners[2]); points.Add(corners[3]);
        }
    }

    void OnEnable() { Active.Add(this); dirty = true; }
    void OnDisable() { Active.Remove(this); dirty = true; if (Active.Count == 0) Clear(); }

    internal static void Refresh(Camera camera)
    {
        if (!camera || camera.cullingMask == 0 || Active.Count == 0 ||
            Shader.GetGlobalFloat(Night) <= .11f || !SystemInfo.SupportsTextureFormat(TextureFormat.RFloat))
        {
            Clear();
            return;
        }
        Vector3 eye = camera.transform.position;
        // Moving the camera slides the raster along the same world-space lattice.
        const float Snap = Cell * 6;
        var origin = new Vector2(Mathf.Floor((eye.x - Span * .5f) / Snap) * Snap,
                                 Mathf.Floor((eye.z - Span * .5f) / Snap) * Snap);
        if (!dirty && published && origin == corner && layerMask == camera.cullingMask) return;
        dirty = false;
        corner = origin;
        layerMask = camera.cullingMask;
        System.Array.Fill(heights, Empty);
        bool wroteCover = false;
        foreach (var source in Active)
        {
            if (source.soffits == null || (layerMask & (1 << source.gameObject.layer)) == 0) continue;
            Matrix4x4 localToWorld = source.transform.localToWorldMatrix;
            for (int i = 0; i < source.soffits.Length; i += 3)
                wroteCover |= Draw(localToWorld.MultiplyPoint3x4(source.soffits[i]),
                    localToWorld.MultiplyPoint3x4(source.soffits[i+1]),
                    localToWorld.MultiplyPoint3x4(source.soffits[i+2]));
        }
        if (!wroteCover)
        {
            if (published) Shader.SetGlobalVector(CoverRect, Vector4.zero);
            published = true; // Keep the empty camera extent cached, too.
            return;
        }
        if (!texture)
            texture = new Texture2D(Cells, Cells, TextureFormat.RFloat, false, true)
            {
                name = "Nearby street roof clearance", filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave
            };
        texture.SetPixelData(heights, 0);
        texture.Apply(false, false);
        Shader.SetGlobalTexture(CoverHeight, texture);
        Shader.SetGlobalVector(CoverRect, new Vector4(corner.x, corner.y, 1 / Span, 1));
        published = true;
    }

    static bool Draw(Vector3 a, Vector3 b, Vector3 c)
    {
        // The same projected footprint can cover a lower road while leaving
        // the road deck above its own soffit exposed.
        var u = new Vector2(b.x - a.x, b.z - a.z);
        var v = new Vector2(c.x - a.x, c.z - a.z);
        float area = Cross(u, v);
        if (Mathf.Abs(area) < .0001f) return false;
        int x0 = Mathf.Max(0, Mathf.CeilToInt((Mathf.Min(a.x, Mathf.Min(b.x, c.x)) - corner.x) / Cell - .5f));
        int x1 = Mathf.Min(Cells - 1, Mathf.FloorToInt((Mathf.Max(a.x, Mathf.Max(b.x, c.x)) - corner.x) / Cell - .5f));
        int z0 = Mathf.Max(0, Mathf.CeilToInt((Mathf.Min(a.z, Mathf.Min(b.z, c.z)) - corner.y) / Cell - .5f));
        int z1 = Mathf.Min(Cells - 1, Mathf.FloorToInt((Mathf.Max(a.z, Mathf.Max(b.z, c.z)) - corner.y) / Cell - .5f));
        bool wrote = false;
        for (int z = z0; z <= z1; z++)
        for (int x = x0; x <= x1; x++)
        {
            var point = new Vector2(corner.x + (x + .5f) * Cell - a.x, corner.y + (z + .5f) * Cell - a.z);
            float s = Cross(point, v) / area, t = Cross(u, point) / area;
            if (s < -.0001f || t < -.0001f || s + t > 1.0001f) continue;
            float y = a.y + (b.y - a.y) * s + (c.y - a.y) * t;
            int at = z * Cells + x;
            heights[at] = Mathf.Max(heights[at], y);
            wrote = true;
        }
        return wrote;
    }

    static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

    internal static void Clear(bool release = false)
    {
        if (published) Shader.SetGlobalVector(CoverRect, Vector4.zero);
        published = false;
        if (!release || !texture) return;
        Shader.SetGlobalTexture(CoverHeight, null);
        Destroy(texture);
        texture = null;
    }
}
