// URP support for the Background Blur effect. Compiles only when URP >= 14 is installed
// (UISHAPES_URP comes from versionDefines on the asmdef, like the TMP integration - the
// package has no hard URP dependency).
//
// URP has no GrabPass, so this ScriptableRendererFeature captures the camera color into a
// persistent render target and publishes it as the global texture _UIShapesBackground; the
// separate "UI Shapes/BackgroundBlurURP" shader samples it instead of grabbing. The capture
// runs after post-processing, so a Screen Space - Overlay canvas (drawn after the camera)
// blurs the finished world image. UI drawn by the camera itself cannot be captured for a
// panel inside the same camera pass - that is the documented URP limitation vs Built-in.
//
// The target is a persistent RTHandle (not a RenderGraph transient) because overlay UI
// samples it after all cameras - and RenderGraph textures are recycled when the graph ends.
#if UISHAPES_URP
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
#if UNITY_6000_0_OR_NEWER
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
#endif

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// Add this Renderer Feature to your URP Renderer to enable the UI Shape Background Blur
    /// effect (Universal Render Pipeline only; the Built-in pipeline needs no setup).
    /// </summary>
    public class UIShapesBackgroundBlurFeature : ScriptableRendererFeature
    {
        [Tooltip("When the background is captured. The default blurs the finished frame, which " +
                 "is right for Screen Space - Overlay canvases. Pick an earlier event only if a " +
                 "camera-rendered canvas must not appear in the capture.")]
        public RenderPassEvent captureEvent = RenderPassEvent.AfterRenderingPostProcessing;

        [Tooltip("Resolution of the background capture. Half looks virtually identical to " +
                 "Full and costs much less; Quarter is cheaper still and may shimmer on " +
                 "high-contrast detail.")]
        public BlurCaptureResolution captureResolution = BlurCaptureResolution.Half;

        /// <summary>
        /// True once the feature is running on a renderer. UIShape.IsSlotEnabled keeps the blur
        /// slot hidden on URP until then, so a missing setup shows nothing rather than a broken
        /// panel, and the UIShape inspector uses it to explain the required setup.
        /// </summary>
        public static bool CaptureActive { get; private set; }

        // Live blur panels, registered by UIShape each frame (same pattern as the HDRP custom
        // pass). The capture blit is a full-screen copy every frame - real bandwidth on mobile -
        // so it only runs while at least one panel actually samples it. With the feature merely
        // installed but no blur in use, the frame is untouched.
        static readonly HashSet<UIShape> s_panels = new HashSet<UIShape>();

        /// <summary>Called by UIShape while it has an active Background Blur on URP.</summary>
        internal static void Register(UIShape shape) => s_panels.Add(shape);

        internal static void Unregister(UIShape shape) => s_panels.Remove(shape);

#if UNITY_EDITOR
        // Fast Enter Play Mode (Reload Domain off, the Unity 6 default) keeps statics between play
        // sessions. Panels re-register each frame, but a leftover ghost from the previous session
        // would keep the set non-empty - so the capture blit would run every frame even with no
        // live panel, defeating the "installed but idle is free" optimization. Clear on play start.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStaticsOnEnterPlayMode()
        {
            s_panels.Clear();
            CaptureActive = false;
        }
#endif

        // Latest capture point in the Scene View: before the transparent pass that draws the UI.
        const RenderPassEvent SceneViewCaptureEvent = RenderPassEvent.BeforeRenderingTransparents;

        CapturePass _pass;

        public override void Create()
        {
            _pass = new CapturePass();
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            CameraType type = renderingData.cameraData.cameraType;
            if (type != CameraType.Game && type != CameraType.SceneView) return;
            // the feature is present and would capture - that's what the blur slot gates on
            // (a registered panel needs this true, or it could never enable itself)
            CaptureActive = true;
            // ... but the full-screen blit only runs while some panel actually samples it
            if (s_panels.Count == 0) return;
            // The Scene View camera draws the canvas itself in its transparent pass, so a later
            // capture would hold the UI and a panel would blur its own fill instead of the world.
            _pass.renderPassEvent = type == CameraType.SceneView && captureEvent > SceneViewCaptureEvent
                ? SceneViewCaptureEvent
                : captureEvent;
            _pass.downscale = Mathf.Max(1, (int)captureResolution);
            renderer.EnqueuePass(_pass);
        }

        protected override void Dispose(bool disposing)
        {
            if (_pass != null) _pass.Dispose();
            _pass = null;
            CaptureActive = false;
            base.Dispose(disposing);
        }

        class CapturePass : ScriptableRenderPass
        {
            static readonly int BackgroundTexId = Shader.PropertyToID("_UIShapesBackground");
            // uv per texel of the capture. Published explicitly rather than relying on the
            // engine's automatic <name>_TexelSize, which is not dependable for a globally bound
            // texture - and the blur's tap prefilter and texel snap both fail visibly on a wrong
            // value (a coarse snap grid renders the panel as a flat, banded slab).
            static readonly int BackgroundTexelId = Shader.PropertyToID("_UIShapesBackgroundTexel");

            RTHandle _capture;

            void PublishTexelSize()
            {
                if (_capture == null || _capture.rt == null) return;
                int w = _capture.rt.width, h = _capture.rt.height;
                Shader.SetGlobalVector(BackgroundTexelId, new Vector4(1f / w, 1f / h, w, h));
            }
            public int downscale = 2; // divisor from the feature's captureResolution

            public CapturePass()
            {
                profilingSampler = new ProfilingSampler("UI Shapes Background Capture");
                // The blit must read a real texture, never the camera target itself, so ask URP to
                // render this camera through an intermediate color texture. URP reads the request only
                // from enqueued passes, and the pass is enqueued only while a blur panel is live.
#if UNITY_6000_0_OR_NEWER
                requiresIntermediateTexture = true;
#else
                ConfigureInput(ScriptableRenderPassInput.Color);
#endif
            }

            void EnsureTarget(RenderTextureDescriptor desc)
            {
                desc.depthBufferBits = 0;
                desc.msaaSamples = 1;
                // downsampled capture: the blit samples bilinearly, and the blur shader's 0-1
                // screen UVs are resolution-independent, so nothing else needs to know
                desc.width = Mathf.Max(1, desc.width / downscale);
                desc.height = Mathf.Max(1, desc.height / downscale);
                // Mip chain + trilinear: the blur shader picks a mip per fragment so each of its
                // sparse taps reads an AVERAGE of the region it stands in for instead of point
                // sampling one texel. That is what keeps a noisy, high-contrast backdrop from
                // rendering as sampling noise, and it needs no extra taps. Generated explicitly
                // after the blit (autoGenerateMips is unreliable under an SRP), so it is one mip
                // chain over an ALREADY downscaled capture - a small fraction of the blit's cost.
                desc.useMipMap = true;
                desc.autoGenerateMips = false;
#if UNITY_6000_0_OR_NEWER
                RenderingUtils.ReAllocateHandleIfNeeded(ref _capture, desc,
                    FilterMode.Trilinear, TextureWrapMode.Clamp, name: "_UIShapesBackground");
#else
                RenderingUtils.ReAllocateIfNeeded(ref _capture, desc,
                    FilterMode.Trilinear, TextureWrapMode.Clamp, name: "_UIShapesBackground");
#endif
            }

#if UNITY_6000_0_OR_NEWER
            class PassData { public TextureHandle source; }

            class MipPassData { public RTHandle target; }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalResourceData resourceData = frameData.Get<UniversalResourceData>();
                UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
                // The camera target has no texture to sample. Skip this camera rather than throw;
                // the panel keeps the last capture.
                if (resourceData.isActiveTargetBackBuffer) return;
                EnsureTarget(cameraData.cameraTargetDescriptor);

                TextureHandle destination = renderGraph.ImportTexture(_capture);
                using (var builder = renderGraph.AddRasterRenderPass<PassData>(
                    "UI Shapes Background Capture", out var passData))
                {
                    passData.source = resourceData.activeColorTexture;
                    builder.UseTexture(resourceData.activeColorTexture);
                    builder.SetRenderAttachment(destination, 0);
                    // The overlay UI samples _UIShapesBackground OUTSIDE this render graph, so nothing
                    // in-graph consumes the capture - RenderGraph would cull the blit (leaving the target
                    // uninitialized/NaN, black in the Scene View). Keep the pass and publish the global.
                    builder.AllowPassCulling(false);
                    builder.AllowGlobalStateModification(true);
                    builder.SetGlobalTextureAfterPass(destination, BackgroundTexId);
                    builder.SetRenderFunc((PassData data, RasterGraphContext ctx) =>
                        // bilinear: the target may be a downsampled capture (see EnsureTarget)
                        Blitter.BlitTexture(ctx.cmd, data.source, new Vector4(1f, 1f, 0f, 0f), 0, true));
                }

                // Mip generation cannot run inside a raster pass, so it gets its own pass right
                // after the blit. UseTexture orders it after the blit; AllowPassCulling(false) is
                // required for the same reason the blit needs it - the mips are consumed by the
                // overlay UI OUTSIDE this graph, so nothing in-graph reads them.
                using (var builder = renderGraph.AddUnsafePass<MipPassData>(
                    "UI Shapes Background Mips", out var mipData))
                {
                    mipData.target = _capture;
                    builder.UseTexture(destination, AccessFlags.ReadWrite);
                    builder.AllowPassCulling(false);
                    builder.SetRenderFunc((MipPassData data, UnsafeGraphContext ctx) =>
                        CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd).GenerateMips(data.target));
                }

                Shader.SetGlobalTexture(BackgroundTexId, _capture);
                PublishTexelSize();
            }
#else
            public override void OnCameraSetup(CommandBuffer cmd, ref RenderingData renderingData)
            {
                EnsureTarget(renderingData.cameraData.cameraTargetDescriptor);
            }

            public override void Execute(ScriptableRenderContext context, ref RenderingData renderingData)
            {
                RTHandle source = renderingData.cameraData.renderer.cameraColorTargetHandle;
                // The camera target has no texture to sample. Skip this camera rather than throw;
                // the panel keeps the last capture.
                if (source == null || source.rt == null) return;
                CommandBuffer cmd = CommandBufferPool.Get("UI Shapes Background Capture");
                // bilinear: the target may be a downsampled capture (see EnsureTarget)
                Blitter.BlitCameraTexture(cmd, source, _capture, 0f, true);
                // the mip chain the blur's per-tap prefilter reads (see EnsureTarget)
                cmd.GenerateMips(_capture);
                cmd.SetGlobalTexture(BackgroundTexId, _capture);
                PublishTexelSize();
                context.ExecuteCommandBuffer(cmd);
                CommandBufferPool.Release(cmd);
            }
#endif

            public void Dispose()
            {
                if (_capture != null) _capture.Release();
                _capture = null;
            }
        }
    }
}
#endif
