using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// Decides whether a sprite has a see-through background worth tracing, so the Texture module can
    /// turn following on by itself the moment one is assigned.
    /// </summary>
    /// <remarks>
    /// Editor only, and cached per sprite: a rectangular photo must not pay for the test twice.
    /// </remarks>
    internal static class UIShapeSpriteAlpha
    {
        // Anti-aliased edges alone put a thin fringe of part-transparent texels on any sprite, so a
        // plain rectangle is not exactly opaque. Only a real see-through background clears this.
        const float MinTransparentFraction = 0.02f;
        const int SampleSize = 64;

        static readonly Dictionary<UIShapeObjectId, bool> s_cache = new Dictionary<UIShapeObjectId, bool>();

        internal static bool HasSeeThroughBackground(Sprite sprite)
        {
            if (sprite == null || sprite.texture == null) return false;
            UIShapeObjectId id = UIShapeObjectId.Of(sprite);
            if (s_cache.TryGetValue(id, out bool cached)) return cached;
            bool result = Measure(sprite);
            s_cache[id] = result;
            return result;
        }

        static bool Measure(Sprite sprite)
        {
            // The importer answers the cheap half for free: a source file with no alpha channel at
            // all cannot have a see-through background, and needs no pixels read.
            string path = AssetDatabase.GetAssetPath(sprite.texture);
            var importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer != null && !importer.DoesSourceTextureHaveAlpha()) return false;

            Texture tex = sprite.texture;
            Rect r = sprite.textureRect;
            if (tex.width <= 0 || tex.height <= 0 || r.width < 1f || r.height < 1f) return false;

            // Blit rather than GetPixels: this reads any texture, whether or not Read/Write is on,
            // whatever its compression, and the scale and offset pick the sprite out of its atlas.
            var rt = RenderTexture.GetTemporary(SampleSize, SampleSize, 0,
                RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var scale = new Vector2(r.width / tex.width, r.height / tex.height);
            var offset = new Vector2(r.x / tex.width, r.y / tex.height);
            Graphics.Blit(tex, rt, scale, offset);

            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            var copy = new Texture2D(SampleSize, SampleSize, TextureFormat.RGBA32, false, true);
            copy.ReadPixels(new Rect(0, 0, SampleSize, SampleSize), 0, 0);
            copy.Apply();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);

            int clear = 0;
            Color32[] px = copy.GetPixels32();
            foreach (Color32 c in px) if (c.a < 128) clear++;
            Object.DestroyImmediate(copy);

            return clear / (float)px.Length > MinTransparentFraction;
        }
    }
}
