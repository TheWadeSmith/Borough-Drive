using UnityEngine;
using UnityEngine.Rendering;

// All nearby vehicles share one street capture. Sample the previous complete cube
// while refreshing individual faces so drivers never see a partly updated panorama.
public sealed class VehicleStreetReflection : MonoBehaviour
{
    static readonly int Street = Shader.PropertyToID("_BDVehicleStreet");
    static readonly int Origin = Shader.PropertyToID("_BDVehicleStreetOrigin");
    Camera viewer, capture;
    RenderTexture front, back;
    Vector3 pending, published;
    float nextFace;
    int face = -1;
    bool ready;
    float capturedNight;
    static VehicleStreetReflection publisher;

    public static void Attach(GameObject district, Camera viewer)
    {
        if (!viewer) return;
        var component = district.AddComponent<VehicleStreetReflection>();
        component.viewer = viewer;
    }

    static RenderTexture Cube()
    {
        var texture = new RenderTexture(128, 128, 16, RenderTextureFormat.ARGB32) {
            dimension = TextureDimension.Cube, useMipMap = true, autoGenerateMips = false,
            filterMode = FilterMode.Trilinear, name = "Vehicle street reflection"
        };
        texture.Create();
        return texture;
    }

    void LateUpdate()
    {
        if (!viewer || viewer.cullingMask == 0 || Time.timeScale <= 0 || Time.unscaledTime < nextFace) return;
        var eye = viewer.transform.position;
        if (!capture) {
            var child = new GameObject("Vehicle reflection camera");
            child.transform.SetParent(transform, false);
            capture = child.AddComponent<Camera>();
            capture.enabled = false;
            capture.renderingPath = RenderingPath.Forward;
            capture.allowHDR = false;
            capture.allowMSAA = false;
            capture.useOcclusionCulling = false;
            capture.depthTextureMode = DepthTextureMode.None;
            capture.nearClipPlane = 3.4f;
            capture.farClipPlane = 82;
            front = Cube();
            back = Cube();
        }
        if (face < 0) {
            if (ready && (eye - published).sqrMagnitude < 144 &&
                capture.backgroundColor == viewer.backgroundColor &&
                Mathf.Abs(Shader.GetGlobalFloat("_BDNight") - capturedNight) < .08f) return;
            pending = eye;
            capturedNight = Shader.GetGlobalFloat("_BDNight");
            capture.transform.position = pending;
            capture.clearFlags = viewer.clearFlags;
            capture.backgroundColor = viewer.backgroundColor;
            capture.cullingMask = viewer.cullingMask & ~(1 << 5);
            face = 0;
        }
        nextFace = Time.unscaledTime + .085f;
        if (!capture.RenderToCubemap(back, 1 << face)) { enabled = false; return; }
        if (++face < 6) return;
        back.GenerateMips();
        var previous = front; front = back; back = previous;
        published = pending;
        Shader.SetGlobalTexture(Street, front);
        Shader.SetGlobalVector(Origin, new Vector4(pending.x,pending.y,pending.z,1));
        publisher = this;
        ready = true;
        face = -1;
    }

    void OnDisable()
    {
        if (publisher == this) {
            Shader.SetGlobalVector(Origin, Vector4.zero);
            Shader.SetGlobalTexture(Street, null);
            publisher = null;
        }
        ready = false;
        face = -1;
    }
    void OnDestroy()
    {
        if (capture) Destroy(capture.gameObject);
        if (front) { front.Release(); Destroy(front); }
        if (back) { back.Release(); Destroy(back); }
    }
}
