using System;
using System.Collections.Generic;
using UnityEngine;

[Serializable]
public sealed class ModernCityPlacement
{
    public string model;
    public float x, y, z, yaw, width, height, depth;

    public static void Build(ModernCityPlacement[] sites, Transform district, Rect limits)
    {
        if (sites == null || sites.Length == 0) return;
        var kit = CityAssetSet.Current;
        var models = new Dictionary<string, Mesh>(StringComparer.Ordinal);
        foreach (var mesh in kit.modernCityMeshes)
            if (mesh) models[mesh.name] = mesh;

        var root = new GameObject("Modern City").transform;
        root.SetParent(district, false);
        foreach (var site in sites)
        {
            if (site == null || site.model == null || !models.TryGetValue(site.model, out var mesh)) continue;
            if (!(limits.Contains(new Vector2(site.x, site.z)) &&
                  float.IsFinite(site.y) && float.IsFinite(site.yaw) &&
                  site.width > 0 && site.width <= 60 && site.height > 0 && site.height <= 65 &&
                  site.depth > 0 && site.depth <= 60)) continue;
            if (root.childCount >= 256) break;

            var obj = new GameObject(site.model);
            obj.transform.SetParent(root, false);
            obj.transform.localPosition = new Vector3(site.x, site.y, site.z);
            obj.transform.localRotation = Quaternion.Euler(0, site.yaw, 0);
            var size = new Vector3(site.width, site.height, site.depth);
            var collider = obj.AddComponent<BoxCollider>();
            collider.center = Vector3.up * site.height * .5f;
            collider.size = size;

            // These FBX meshes are Z-up with independent pivots. Fit the local bounds to the reserved lot.
            var bounds = mesh.bounds;
            var visual = new GameObject("Model").transform;
            visual.SetParent(obj.transform, false);
            visual.localRotation = Quaternion.Euler(-90, 0, 0);
            visual.localScale = new Vector3(size.x / bounds.size.x, size.z / bounds.size.y, size.y / bounds.size.z);
            visual.localPosition = collider.center - visual.localRotation * Vector3.Scale(bounds.center, visual.localScale);
            visual.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = visual.gameObject.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = site.model.StartsWith("Building ", StringComparison.Ordinal) ? kit.modernBuildings :
                site.model == "Bench" || site.model == "Umbrella Table" ? kit.modernFurniture : kit.modernStreetProps;
        }
    }
}
