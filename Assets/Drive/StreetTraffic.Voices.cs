using System;
using System.IO;
using UnityEngine;

public sealed partial class StreetTraffic
{
    enum CabinCue : byte { Gunfire, Warning, Impact, PassengerImpact }
    readonly struct CabinLine
    {
        public readonly byte Slot, Outfit, Take;
        public readonly CabinCue Cue;

        public CabinLine(byte slot, byte outfit, CabinCue cue, byte take)
        {
            Slot = slot;
            Outfit = outfit;
            Cue = cue;
            Take = take;
        }
    }

    const float CabinVoiceRange = 20f;
    internal const int CabinVoicePacketSize = 4;
    static readonly string CabinCapturePath = DriverCareer.Arg("-traffic-voice-capture");
    static bool cabinCaptureStarted;
    static readonly bool TraceCabinVoice = Array.IndexOf(Environment.GetCommandLineArgs(), "-traffic-voice-trace") >= 0;

    readonly System.Random cabinRandom = new System.Random();
    readonly byte[,] lastCabinPlayed = new byte[PedestrianVoiceBank.Actors.Length, 4];
    readonly byte[,] lastCabinTake = new byte[PedestrianVoiceBank.Actors.Length, 4];
    readonly AudioClip[,,] cabinClips = new AudioClip[PedestrianVoiceBank.Actors.Length, 4, 2];
    readonly bool[,] cabinLoaded = new bool[PedestrianVoiceBank.Actors.Length, 4];
    CabinLine? pendingCabinLine, outgoingCabinLine;
    float pendingCabinRange, pendingCabinTime, outgoingCabinUntil, nextCabinEvent, nextCabinPlayback, nextFareImpact;
    AudioSource cabinVoice;
    AudioLowPassFilter cabinFilter;
    Transform cabinVehicle;
    Vector3 cabinVoiceAnchor;
    int cabinVoiceSlot;

    bool OccupiedCivilianCabin(int slot)
    {
        if (slot < 0 || slot >= Count) return false;
        var car = cars[slot];
        return car.body.gameObject.activeSelf && !car.parked.valid && !car.responding && !car.officerOutside &&
            !car.wantsOut && !car.wear.Burning && car.wear.Condition > 0 && ModelAt(slot) != 8;
    }

    bool LocalCabinPassenger(int slot) =>
        session.Foot.Mode == DriverMode.Passenger && session.Foot.Ride == slot + 2 && session.Foot.Seated > .95f && session.Foot.Health > 0;

    bool CabinHasPassenger(int slot)
    {
        var friend = session.Link.Friend;
        return LocalCabinPassenger(slot) || session.Link.Together && friend.mode == DriverMode.Passenger &&
            friend.ride == slot + 2 && friend.seated > .95f && friend.hp > 0;
    }

    void QueueCabinGunfire(int slot)
    {
        QueueCabinLine(slot, CabinHasPassenger(slot) ? CabinCue.Warning : CabinCue.Gunfire);
    }

    internal void ObserveCabinImpact(int slot)
    {
        if (Watching || !session.Ready || !OccupiedCivilianCabin(slot)) return;
        var car = cars[slot];
        if (Time.time < car.nextCabinImpact) return;
        car.nextCabinImpact = Time.time + 4f;
        QueueCabinLine(slot, CabinCue.Impact);
    }

    void QueueCabinLine(int slot, CabinCue cue)
    {
        if (!session.Ready || Watching || !OccupiedCivilianCabin(slot) || Time.time < nextCabinEvent) return;
        var car = cars[slot];
        Vector3 point = car.body.position;
        float range = (point - session.PlayerPosition).sqrMagnitude;
        if (session.Link.Together && session.Link.Peer)
            range = Mathf.Min(range, (point - session.Link.Peer.transform.position).sqrMagnitude,
                (point - session.Link.Friend.position).sqrMagnitude);
        if (range >= CabinVoiceRange * CabinVoiceRange || pendingCabinLine.HasValue && range >= pendingCabinRange) return;
        pendingCabinLine = new CabinLine((byte)slot, (byte)DriverOutfit(slot), cue, 0);
        pendingCabinRange = range;
        pendingCabinTime = Time.time;
    }

    byte PickCabinTake(int actor, CabinCue cue)
    {
        int category = (int)cue;
        byte last = lastCabinTake[actor, category];
        byte first = last == 0 ? (byte)cabinRandom.Next(1, 3) : (byte)(3 - last);
        byte take = GetCabinClip(actor, cue, first) ? first : (byte)(3 - first);
        // Missing alternatives should not make a single surviving take repeat indefinitely.
        if (take == last || !GetCabinClip(actor, cue, take)) return 0;
        lastCabinTake[actor, category] = take;
        return take;
    }

    AudioClip GetCabinClip(int actor, CabinCue cue, byte take)
    {
        int category = (int)cue;
        if (!cabinLoaded[actor, category])
        {
            string path = "VehicleVoices/" + PedestrianVoiceBank.Actors[actor] + "/" + cue + "/";
            cabinClips[actor, category, 0] = Resources.Load<AudioClip>(path + "01");
            cabinClips[actor, category, 1] = Resources.Load<AudioClip>(path + "02");
            cabinLoaded[actor, category] = true;
        }
        return cabinClips[actor, category, take - 1];
    }

    void LateUpdate()
    {
        StartCabinCapture();
        if (cabinVoice && cabinVoice.isPlaying)
        {
            if (RadioHasPriority())
            {
                cabinVoice.Stop();
                VoiceTrace("interrupted by career audio");
            }
            else if (!session.Ready || !cabinVehicle || !cabinVehicle.gameObject.activeInHierarchy ||
                cabinVoiceSlot >= 0 && !OccupiedCivilianCabin(cabinVoiceSlot) ||
                DriveSound.Level(DriveSound.Bus.Voices) == 0)
                cabinVoice.Stop();
            else
                SampleCabinVoice();
        }
        if (!pendingCabinLine.HasValue) return;
        var line = pendingCabinLine.Value;
        if (Time.time - pendingCabinTime < .12f) return;
        pendingCabinLine = null;
        if (!session.Ready || Watching || !OccupiedCivilianCabin(line.Slot) || DriverOutfit(line.Slot) != line.Outfit ||
            line.Cue == CabinCue.Warning && !CabinHasPassenger(line.Slot)) return;

        float probability = line.Cue == CabinCue.Warning ? .85f : line.Cue == CabinCue.Gunfire ? .66f : .60f;
        if (pendingCabinRange > 100f) probability *= .62f;
        nextCabinEvent = Time.time + 1.2f; // Treat adjacent cars swept into the same incident as one opportunity.
        if (cabinRandom.NextDouble() >= probability)
        {
            VoiceTrace($"sample skipped slot={line.Slot} cue={line.Cue}");
            return;
        }
        byte take = PickCabinTake(CabinActor(line), line.Cue);
        if (take == 0) return;
        line = new CabinLine(line.Slot, line.Outfit, line.Cue, take);
        nextCabinEvent = Time.time + 3.4f;
        VoiceTrace($"selected slot={line.Slot} outfit={line.Outfit} cue={line.Cue} take={line.Take}");
        PlayTrafficLine(line);
        if (session.Link.Together)
        {
            outgoingCabinLine = line;
            outgoingCabinUntil = Time.unscaledTime + .45f;
        }
    }

    int CabinActor(CabinLine line) =>
        PedestrianVoiceBank.ActorFor(line.Outfit, session.Crowd.Outfits[line.Outfit].name);

    internal bool HasCabinVoicePacket => outgoingCabinLine.HasValue && outgoingCabinUntil >= Time.unscaledTime;

    internal void WriteCabinVoice(BinaryWriter writer)
    {
        var line = outgoingCabinLine.Value;
        writer.Write(line.Slot);
        writer.Write(line.Outfit);
        writer.Write((byte)line.Cue);
        writer.Write(line.Take);
        outgoingCabinLine = null;
    }

    internal bool ReadCabinVoice(BinaryReader reader)
    {
        var line = new CabinLine(reader.ReadByte(), reader.ReadByte(), (CabinCue)reader.ReadByte(), reader.ReadByte());
        if (line.Slot >= StreetTraffic.Capacity || line.Outfit >= session.Crowd.Outfits.Length ||
            (byte)line.Cue > (byte)CabinCue.Impact || line.Take < 1 || line.Take > 2) return false;
        // A car can leave the streamed snapshot before the trailer reaches this peer.
        // TCP delivers the trailer once, independently of replica physics and route changes.
        if (session.Ready && line.Slot < Count) PlayTrafficLine(line);
        return true;
    }

    void PlayTrafficLine(CabinLine line)
    {
        if (!OccupiedCivilianCabin(line.Slot) || DriverOutfit(line.Slot) != line.Outfit) return;
        var vehicle = cars[line.Slot].body.transform;
        var seat = CoupeBody.SeatAnchor(ModelAt(line.Slot), -1) + Vector3.up * .55f;
        int actor = CabinActor(line);
        if (PlayCabinLine(vehicle, seat, line.Slot, actor, line.Cue, line.Take))
            VoiceTrace($"played slot={line.Slot} actor={PedestrianVoiceBank.Actors[actor]} cue={line.Cue} take={line.Take}");
    }

    internal void PlayFareImpact(Transform vehicle, int model, int job, string outfit)
    {
        if (!session.Ready || Time.time < nextFareImpact) return;
        nextFareImpact = Time.time + 10f;
        int actor = PedestrianVoiceBank.ActorFor(job, outfit);
        const CabinCue cue = CabinCue.PassengerImpact;
        byte take = PickCabinTake(actor, cue);
        var seat = CoupeBody.SeatAnchor(model, 1) + Vector3.up * .55f;
        if (take != 0 && PlayCabinLine(vehicle, seat, -1, actor, cue, take))
            VoiceTrace($"played fare actor={PedestrianVoiceBank.Actors[actor]} cue={cue} take={take}");
    }

    bool RadioHasPriority() => session.TryGetComponent<DriverCareer>(out var career) && career.CareerVoicePlaying;

    bool PlayCabinLine(Transform vehicle, Vector3 seat, int slot, int actor, CabinCue cue, byte take)
    {
        if (!vehicle || DriveSound.Level(DriveSound.Bus.Voices) == 0 || Time.time < nextCabinPlayback) return false;
        if (RadioHasPriority())
        {
            VoiceTrace($"suppressed by career audio cue={cue}");
            return false;
        }
        bool sameCar = slot < 0 || LocalCabinPassenger(slot);
        if (!sameCar && ((vehicle.position - session.lens.transform.position).sqrMagnitude >= CabinVoiceRange * CabinVoiceRange ||
            session.Crowd.Feedback.Speaking)) return false;
        if (lastCabinPlayed[actor, (int)cue] == take) return false;
        var clip = GetCabinClip(actor, cue, take);
        if (!clip) return false;
        if (!cabinVoice)
        {
            var speaker = new GameObject("Vehicle cabin voice");
            speaker.transform.SetParent(transform, false);
            cabinVoice = DriveSound.Source(speaker, DriveSound.Bus.Voices);
            cabinVoice.playOnAwake = false;
            cabinVoice.spatialBlend = 1;
            cabinVoice.dopplerLevel = 0;
            cabinVoice.priority = 195;
            cabinVoice.minDistance = 1.4f;
            cabinVoice.maxDistance = CabinVoiceRange;
            cabinVoice.rolloffMode = AudioRolloffMode.Custom;
            cabinVoice.SetCustomCurve(AudioSourceCurveType.CustomRolloff, new AnimationCurve(
                new Keyframe(0, 1), new Keyframe(.18f, .65f), new Keyframe(.45f, .22f), new Keyframe(1, 0)));
            cabinFilter = speaker.AddComponent<AudioLowPassFilter>();
            cabinFilter.lowpassResonanceQ = 1;
        }
        cabinVehicle = vehicle;
        cabinVoiceAnchor = seat;
        cabinVoiceSlot = slot;
        SampleCabinVoice();
        cabinVoice.clip = clip;
        cabinVoice.Play();
        lastCabinPlayed[actor, (int)cue] = take;
        nextCabinPlayback = Time.time + Mathf.Max(clip.length + .15f, 2.5f);
        return true;
    }

    void SampleCabinVoice()
    {
        Vector3 point = cabinVehicle.TransformPoint(cabinVoiceAnchor);
        cabinVoice.transform.position = point;
        bool sameCar = cabinVoiceSlot < 0 || LocalCabinPassenger(cabinVoiceSlot);
        if (sameCar && session.Foot.InsideCabin)
        {
            cabinVoice.volume = .32f;
            cabinFilter.cutoffFrequency = 12000;
            return;
        }
        PedestrianFeedback.StreetAcoustics(session, point, out float gain, out float cutoff);
        cabinVoice.volume = (sameCar ? .28f : .24f) * gain;
        cabinFilter.cutoffFrequency = Mathf.Min(cutoff, sameCar ? 3800f : 2350f);
    }

    void StartCabinCapture()
    {
        if (cabinCaptureStarted || CabinCapturePath == null || !session.Ready ||
            !session.lens.TryGetComponent<AudioListener>(out var listener)) return;
        cabinCaptureStarted = true;
        var capture = listener.gameObject.AddComponent<CareerCheckAudio>();
        try
        {
            capture.OpenSilentCapture(CabinCapturePath, 180f);
            VoiceTrace("recording listener mix for up to 180 seconds");
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
        {
            Destroy(capture);
            Debug.LogWarning("[TrafficVoice] Capture failed: " + ex.Message);
        }
    }

    static void VoiceTrace(string message)
    {
        if (TraceCabinVoice) Debug.Log("[TrafficVoice] " + message);
    }
}
