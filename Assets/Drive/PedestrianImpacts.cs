using UnityEngine;

// The host picks the take once so a nearby guest hears the same collision.
public sealed class PedestrianImpacts
{
    public const int ClipCount = 18;
    // Upright gait is capped at 4.9 m/s (235 on the wire). Down poses don't use gait.
    public const int FirstPackedCue = 256 - ClipCount;
    const float Range = 25f;
    static readonly string[] Families = { "Light", "Medium", "Heavy", "Body" };
    static readonly float[] Gains = { .40f, .44f, .48f, .37f };
    readonly AudioClip scuff = Resources.Load<AudioClip>("Pedestrians/RecoveryStep");
    readonly AudioClip[] clips = new AudioClip[ClipCount];
    readonly int[][] orders = new int[4][];
    readonly int[] remaining = new int[4];
    readonly int[] previous = { -1, -1, -1, -1 };
    readonly System.Random random = new System.Random();
    readonly AudioSource[] sources = new AudioSource[3];
    readonly AudioLowPassFilter[] filters = new AudioLowPassFilter[3];
    readonly PedestrianCrowd crowd;

    public PedestrianImpacts(PedestrianCrowd crowd)
    {
        this.crowd = crowd;
        for (int family = 0; family < Families.Length; family++) {
            int count = family == 3 ? 3 : 5;
            orders[family] = new int[count];
            for (int i = 0; i < count; i++) {
                int cue = family * 5 + i;
                orders[family][i] = cue;
                clips[cue] = Resources.Load<AudioClip>("Pedestrians/Impacts/" + Families[family] + (i + 1));
            }
        }
        for (int i = 0; i < sources.Length; i++) {
            var emitter = new GameObject("Pedestrian impact audio");
            emitter.transform.SetParent(crowd.transform, false);
            var source = DriveSound.Source(emitter,DriveSound.Bus.Effects);
            source.playOnAwake = false;
            source.spatialBlend = 1f;
            source.dopplerLevel = 0f;
            source.rolloffMode = AudioRolloffMode.Linear;
            source.minDistance = 1.5f;
            source.maxDistance = Range;
            sources[i] = source;
            filters[i] = emitter.AddComponent<AudioLowPassFilter>();
            filters[i].lowpassResonanceQ = 1f;
        }
    }

    public int Choose(Vector3 velocity, Transform vehicle, Vector3 point)
    {
        int family = 3;
        if (vehicle) {
            var motion = Vector3.ProjectOnPlane(velocity, Vector3.up);
            var toward = Vector3.ProjectOnPlane(point - vehicle.position, Vector3.up);
            float alignment = toward.sqrMagnitude < .01f ? 1f : Mathf.Abs(Vector3.Dot(motion.normalized, toward.normalized));
            float contactSpeed = motion.magnitude * Mathf.Lerp(.25f, 1f, alignment);
            family = contactSpeed < 4f ? 0 : contactSpeed < 11f ? 1 : 2;
        }
        return Draw(family);
    }

    int Draw(int family)
    {
        var order = orders[family];
        if (remaining[family] == 0) {
            for (int i = order.Length - 1; i > 0; i--) {
                int j = random.Next(i + 1);
                (order[i], order[j]) = (order[j], order[i]);
            }
            int end = order.Length - 1;
            if (order[end] == previous[family])
                (order[end], order[0]) = (order[0], order[end]);
            remaining[family] = order.Length;
        }
        int cue = order[--remaining[family]];
        previous[family] = cue;
        return cue;
    }

    public void Play(int cue, Vector3 point)
    {
        var session = crowd.Session;
        if (!session.Ready || (point - session.lens.transform.position).sqrMagnitude >= Range * Range) return;
        // Older hosts only send gait here. They still get a varied contact on this client.
        if (cue < 0 || cue >= clips.Length) cue = Draw(1);
        PlayClip(clips[cue],point,Gains[cue / 5]);
    }

    internal void Scuff(Vector3 point) {
        if (crowd.Session.Ready && (point-crowd.Session.lens.transform.position).sqrMagnitude < 12f*12f)
            PlayClip(scuff,point,.20f);
    }

    void PlayClip(AudioClip clip, Vector3 point, float level) {
        if (!clip) return;
        int slot = -1, active = 0;
        for (int i = 0; i < sources.Length; i++) {
            if (sources[i].isPlaying) active++;
            else if (slot < 0) slot = i;
        }
        if (slot < 0) return;
        var emitter = sources[slot];
        PedestrianFeedback.StreetAcoustics(crowd.Session, point, out float gain, out float cutoff);
        emitter.volume = level * gain / Mathf.Sqrt(1 + active);
        filters[slot].cutoffFrequency = cutoff;
        emitter.transform.position = point;
        emitter.clip = clip;
        emitter.Play();
    }
}
