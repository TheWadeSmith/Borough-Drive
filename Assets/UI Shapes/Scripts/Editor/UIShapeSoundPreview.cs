using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace PrizmGames.UIShapes
{
    /// <summary>
    /// Keeps the preview object ticking in edit mode. An Audio Source is only processed on an object
    /// Unity is updating, and outside play mode that needs ExecuteAlways.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("")]
    class UIShapeSoundPreviewDriver : MonoBehaviour
    {
    }

    /// <summary>
    /// The Audio Source behind the Sound module's Play button.
    /// </summary>
    /// <remarks>
    /// It is the editor's own, never the shape's. Writing pitch on the user's component would mark
    /// the scene as modified, which working in the inspector must never do, and the button has to
    /// work before the object has an Audio Source at all.
    ///
    /// It must be a real Audio Source. The editor's own preview channel, `UnityEditor.AudioUtil`,
    /// takes a clip and nothing else, and plays IMPORTED assets only, so neither a volume and pitch
    /// argument nor a clip with the two baked in can go through it.
    ///
    /// Outside play mode the audio system is not always being driven, and a voice started then is
    /// scheduled and never rendered - it arrives late, whenever something wakes the system. Three
    /// things guard against that, and all three are needed: the object carries an ExecuteAlways
    /// driver, because an Audio Source is only processed on an object Unity keeps ticking; the system
    /// is restarted before a press that follows a pause; and it is driven by hand for as long as the
    /// clip lasts. Do not drop any of them without testing a press after several idle minutes, which
    /// is the only case that fails. None of the three runs in play mode, which drives the system
    /// itself and must never have its voices stopped.
    ///
    /// The object outlives the inspector on purpose. It is torn down only before an assembly reload,
    /// because the inspector is rebuilt often and destroying the source from there cuts a short click
    /// before it can be heard.
    /// </remarks>
    static class UIShapeSoundPreview
    {
        const string ObjectName = "UI Shapes Sound Preview";

        // How long the audio system is assumed to stay awake after a preview. A press inside this
        // window plays straight away, so pressing repeatedly layers instead of restarting the system.
        const double AwakeSeconds = 3.0;

        static GameObject s_object;
        static AudioSource s_source;
        static double s_lastPlay = double.NegativeInfinity;

        static UIShapeSoundPreview()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Dispose;
        }

        /// <summary>
        /// Auditions one clip. The work is queued rather than done here, because an inspector pass is
        /// not a safe place to start editor work.
        /// </summary>
        public static void Play(AudioClip clip, float volume, float pitch)
        {
            if (clip == null) return;
            EditorApplication.delayCall += () => PlayNow(clip, volume, pitch);
        }

        /// <summary>Drops the preview object. Only an assembly reload calls this.</summary>
        public static void Dispose()
        {
            if (s_object != null) Object.DestroyImmediate(s_object);
            s_object = null;
            s_source = null;
        }

        /// <summary>
        /// Restarts the audio system when a press follows a pause, then emits one tick later. Edit
        /// mode only: it wakes a system Unity has stopped driving. The ExecuteAlways driver and the
        /// hand-driven pump are needed as well, and none of the three is enough on its own.
        /// </summary>
        static void PlayNow(AudioClip clip, float volume, float pitch)
        {
            if (clip == null) return;

            // Never restart the system in play mode: that would stop every voice in the user's
            // running game, and play mode needs no waking. The flag also covers the moment the
            // change begins, when a queued press would otherwise land on a starting game.
            if (!EditorApplication.isPlayingOrWillChangePlaymode
                && EditorApplication.timeSinceStartup - s_lastPlay > AwakeSeconds)
            {
                // The restart drops every voice, so the source is rebuilt and the clip is emitted on
                // the next tick, on a running system.
                AudioSettings.Reset(AudioSettings.GetConfiguration());
                Dispose();
                s_lastPlay = EditorApplication.timeSinceStartup;
                EditorApplication.delayCall += () => Emit(clip, volume, pitch);
                return;
            }

            Emit(clip, volume, pitch);
        }

        static void Emit(AudioClip clip, float volume, float pitch)
        {
            if (clip == null) return;

            s_lastPlay = EditorApplication.timeSinceStartup;
            EnsureSource();
            if (s_source == null) return;

            // Pitch belongs to the source, so it is written before the call, exactly as the runtime
            // does it. PlayOneShot layers, so pressing the button repeatedly sounds like clicking
            // the control repeatedly will.
            s_source.pitch = pitch;
            s_source.PlayOneShot(clip, volume);

            // Play mode renders the voice on its own.
            if (!EditorApplication.isPlayingOrWillChangePlaymode)
                PumpAudio(clip.length / Mathf.Max(pitch, 0.01f) + 0.25f);
        }

        static void EnsureSource()
        {
            if (s_source != null) return;

            s_object = new GameObject(ObjectName) { hideFlags = HideFlags.HideAndDontSave };
            s_object.AddComponent<UIShapeSoundPreviewDriver>();
            s_source = s_object.AddComponent<AudioSource>();
            s_source.playOnAwake = false;
            s_source.spatialBlend = 0f; // 2D: the object sits at the origin and must not be panned

            // Nothing is heard without a listener. A scene that already has one keeps it, because a
            // second listener makes Unity log a warning every frame.
            if (Object.FindAnyObjectByType<AudioListener>() == null)
                s_object.AddComponent<AudioListener>();
        }

        static MethodInfo s_updateAudio;
        static bool s_updateAudioResolved;
        static double s_pumpUntil;
        static bool s_pumping;

        /// <summary>
        /// Drives the audio system for a while, so a voice started in edit mode is rendered. One pump
        /// serves every press: a later one only extends the deadline.
        /// </summary>
        static void PumpAudio(float seconds)
        {
            s_pumpUntil = EditorApplication.timeSinceStartup + seconds;
            if (s_pumping) return;

            if (!s_updateAudioResolved)
            {
                s_updateAudioResolved = true;
                System.Type api = System.Type.GetType("UnityEditor.AudioUtil, UnityEditor");
                s_updateAudio = api?.GetMethod("UpdateAudio",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                    null, System.Type.EmptyTypes, null);
            }
            if (s_updateAudio == null) return;

            s_pumping = true;
            EditorApplication.CallbackFunction pump = null;
            pump = () =>
            {
                s_updateAudio.Invoke(null, null);
                if (EditorApplication.timeSinceStartup < s_pumpUntil) return;
                EditorApplication.update -= pump;
                s_pumping = false;
            };
            EditorApplication.update += pump;
        }
    }
}
