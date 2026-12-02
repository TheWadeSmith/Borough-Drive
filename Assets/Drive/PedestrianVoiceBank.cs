using System;
using System.Collections.Generic;
using UnityEngine;

// Each outfit keeps the same actor across all four reactions.
internal sealed class PedestrianVoiceBank
{
    internal static readonly string[] Actors = { "Laura", "Roger", "Sarah", "Callum", "Meera", "Arjun", "Riya", "Kabir" };
    internal enum Cue { Protest, Escape, Shock, Help, Flinch, Contact, Effort }
    static readonly string[] Reactions = Enum.GetNames(typeof(Cue));
    static readonly string[,] ReturningLines = {
        { "ProtestB", null, "ShockB", null },
        { "ProtestA", null, "ShockA", null },
        { null, "EscapeB", null, "HelpB" },
        { null, "EscapeA", null, "HelpA" }
    };

    sealed class Pool
    {
        public readonly AudioClip[] clips;
        public readonly int[] lastHeard;
        public Pool(AudioClip[] clips)
        {
            this.clips = clips;
            lastHeard = new int[clips.Length];
        }
    }

    readonly Pool[,] pools = new Pool[Actors.Length, Reactions.Length];
    readonly Dictionary<int, int> lastBySpeaker = new Dictionary<int, int>();
    int playNumber;

    public PedestrianVoiceBank()
    {
        var random = new System.Random();
        for (int actor = 0; actor < Actors.Length; actor++)
        for (int role = 0; role < Reactions.Length; role++)
        {
            string path = "Pedestrians/Voices/" + Actors[actor] + "/" + Reactions[role];
            var clips = new List<AudioClip>(Resources.LoadAll<AudioClip>(path));
            string previous = actor < ReturningLines.GetLength(0) && role < ReturningLines.GetLength(1)
                ? ReturningLines[actor, role] : role == (int)Cue.Flinch ? "Brace" : role == (int)Cue.Effort ? "Protest" : null;
            if (previous != null)
            {
                var clip = Resources.Load<AudioClip>("Pedestrians/" + previous);
                if (clip) clips.Add(clip);
            }
            for (int i = clips.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                (clips[i], clips[j]) = (clips[j], clips[i]);
            }
            pools[actor, role] = new Pool(clips.ToArray());
        }
    }

    internal static int ActorFor(int identity, string outfitName) => outfitName switch {
        "Meera Shah" => 4, "Arjun Nair" => 5, "Riya Verma" => 6, "Kabir Sethi" => 7,
        _ => identity % 4
    };

    public AudioClip Next(int walkerId, int role, string outfitName = null)
    {
        int actor = ActorFor(walkerId, outfitName);
        var pool = pools[actor, role];
        if (pool.clips.Length == 0) return null;
        int key = walkerId * Reactions.Length + role;
        if (!lastBySpeaker.TryGetValue(key, out int last)) last = -1;
        int pick = -1;
        for (int i = 0; i < pool.clips.Length; i++)
        {
            if (i == last && pool.clips.Length > 1) continue;
            if (pick < 0 || pool.lastHeard[i] < pool.lastHeard[pick]) pick = i;
        }
        lastBySpeaker[key] = pick;
        pool.lastHeard[pick] = ++playNumber;
        return pool.clips[pick];
    }
}
