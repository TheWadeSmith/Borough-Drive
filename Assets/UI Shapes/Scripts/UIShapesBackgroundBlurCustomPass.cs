// HDRP support for the Background Blur effect. Compiles only when HDRP >= 14 is installed
// (UISHAPES_HDRP comes from versionDefines on the asmdef, like the TMP and URP integrations -
// the package has no hard HDRP dependency).
//
// HDRP has no GrabPass, so this CustomPass copies the camera color into a persistent
// RTHandle and publishes it as the global texture _UIShapesBackground - the same global
// the URP renderer feature publishes, so "UI Shapes/BackgroundBlurURP" serves both SRPs.
// The capture runs at the After Post Process injection point, so a Screen Space - Overlay
// canvas (drawn after the camera) blurs the finished world image. UI drawn by the camera
// itself cannot be captured for a panel inside the same camera pass - the same documented
// limitation as URP vs Built-in.
//
// Unlike URP (renderer features live in project assets, which the user must edit), HDRP
// custom pass volumes are plain scene objects, so the setup is AUTOMATIC: UIShape registers
// itself here while an HDRP blur panel is active, and hidden global CustomPassVolumes with
// this pass are created on demand and destroyed when the last panel goes away. Users can
// also add the pass to their own volume; the automatic one is then simply redundant
// (last capture wins - they blit the same content).
//
// The capture target is allocated at the camera's actual pixel size (not an RTHandle-scaled
// buffer), so the UI shader can sample it with plain 0-1 screen UVs.
#if UISHAPES_HDRP
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// HDRP custom pass that captures the rendered frame for the UI Shape Background Blur
    /// effect. Added automatically to a hidden global volume while any blur panel is active;
    /// no manual setup is required (HDRP >= 14).
    /// </summary>
    public class UIShapesBackgroundBlurCustomPass : CustomPass
    {
        static readonly int BackgroundTexId = Shader.PropertyToID("_UIShapesBackground");
        // uv per texel of the capture. Published explicitly rather than relying on the engine's
        // automatic <name>_TexelSize, which is not dependable for a globally bound texture - and
        // the blur's tap prefilter and texel snap both fail visibly on a wrong value.
        static readonly int BackgroundTexelId = Shader.PropertyToID("_UIShapesBackgroundTexel");

        static readonly HashSet<UIShape> s_users = new HashSet<UIShape>();
        static GameObject s_volume;
#if UNITY_EDITOR
        // The Scene View camera draws the canvas itself before post-processing, so its capture
        // runs from a second volume before the transparent pass, or a panel would blur its own fill.
        static GameObject s_sceneViewVolume;
#endif

#if UNITY_EDITOR
        // Fast Enter Play Mode (Reload Domain off, the Unity 6 default) keeps statics between play
        // sessions. Clear the user set and tear down a leftover capture volume on play start, so a
        // ghost from the previous session neither keeps the pass alive nor leaks a hidden volume;
        // EnsureVolume recreates it on demand when a live panel needs it.
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStaticsOnEnterPlayMode()
        {
            s_users.Clear();
            DestroyVolumes();
        }
#endif

        /// <summary>
        /// Resolution the HDRP background capture is taken at (divisor of the camera size).
        /// Half (default) is virtually indistinguishable from Full for a blurred read while the
        /// blur samples 4x fewer pixels. Settable from code before/while blur panels are active;
        /// mirrors the URP renderer feature's Capture Resolution setting.
        /// </summary>
        public static BlurCaptureResolution CaptureResolution { get; set; }
            = BlurCaptureResolution.Half;

        RTHandle _capture;
        // Cameras this instance captures. A pass added to a user's own volume captures both.
        CameraType _cameras = CameraType.Game | CameraType.SceneView;

        /// <summary>Called by UIShape while it has an active Background Blur on HDRP.</summary>
        internal static void Register(UIShape shape)
        {
            s_users.Add(shape);
            if (s_volume != null) return;

            s_volume = CreateVolume("[UI Shapes] HDRP Background Capture",
                CustomPassInjectionPoint.AfterPostProcess, CameraType.Game);
#if UNITY_EDITOR
            s_sceneViewVolume = CreateVolume("[UI Shapes] HDRP Background Capture (Scene View)",
                CustomPassInjectionPoint.BeforeTransparent, CameraType.SceneView);
#endif
        }

        internal static void Unregister(UIShape shape)
        {
            if (!s_users.Remove(shape) || s_users.Count > 0) return;
            DestroyVolumes();
        }

        static GameObject CreateVolume(string name, CustomPassInjectionPoint injectionPoint, CameraType cameras)
        {
            var go = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
            var volume = go.AddComponent<CustomPassVolume>();
            volume.isGlobal = true;
            volume.injectionPoint = injectionPoint;
            volume.customPasses.Add(new UIShapesBackgroundBlurCustomPass { _cameras = cameras });
            return go;
        }

        static void DestroyVolumes()
        {
            DestroyVolume(ref s_volume);
#if UNITY_EDITOR
            DestroyVolume(ref s_sceneViewVolume);
#endif
        }

        static void DestroyVolume(ref GameObject go)
        {
            if (go == null) return;
            if (Application.isPlaying) Object.Destroy(go);
            else Object.DestroyImmediate(go);
            go = null;
        }

        protected override void Execute(CustomPassContext ctx)
        {
            HDCamera cam = ctx.hdCamera;
            if ((cam.camera.cameraType & _cameras) == 0) return;

            int downscale = Mathf.Max(1, (int)CaptureResolution);
            int width = Mathf.Max(1, cam.actualWidth / downscale);
            int height = Mathf.Max(1, cam.actualHeight / downscale);
            if (_capture == null || _capture.rt.width != width || _capture.rt.height != height)
            {
                _capture?.Release();
                // Trilinear + mips: the blur shader picks a mip per fragment so each of its
                // sparse taps reads an AVERAGE of the region it stands in for rather than a
                // single texel. That is what keeps a noisy, high-contrast backdrop from
                // rendering as sampling noise, and it costs no extra taps. Mips are generated
                // explicitly after the blit (autoGenerateMips would fire per SetRenderTarget).
                _capture = RTHandles.Alloc(width, height,
                    colorFormat: UnityEngine.Experimental.Rendering.GraphicsFormat.B10G11R11_UFloatPack32,
                    filterMode: FilterMode.Trilinear, wrapMode: TextureWrapMode.Clamp,
                    useMipMap: true, autoGenerateMips: false,
                    name: "_UIShapesBackground");
            }

            // bilinear: the target may be a downsampled capture
            HDUtils.BlitCameraTexture(ctx.cmd, ctx.cameraColorBuffer, _capture, 0f, true);
            // the mip chain the blur's per-tap prefilter reads (one chain over an already
            // downscaled capture - a small fraction of the blit it follows)
            ctx.cmd.GenerateMips(_capture);
            ctx.cmd.SetGlobalTexture(BackgroundTexId, _capture);
            ctx.cmd.SetGlobalVector(BackgroundTexelId,
                new Vector4(1f / width, 1f / height, width, height));
        }

        protected override void Cleanup()
        {
            _capture?.Release();
            _capture = null;
        }
    }
}
#endif
