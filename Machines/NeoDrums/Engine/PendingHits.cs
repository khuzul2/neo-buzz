#nullable disable
// Neo Drums (docs/specs/machines.md §5): the hit columns' values, queued where ReBuzz sets them (its tick) and played at
// the next block's start, as notes are (NeoBuzz.Machine NoteInput). A track's row can hit every voice at once, each at
// its own velocity; an Accent on any track's row accents the whole tick. Pure; no allocation after construction.

using System;
using System.Threading;

namespace NeoBuzz.Drums
{
    internal sealed class PendingHits
    {
        readonly int tracks;
        readonly byte[] velocity;
        int any, accent;     // flags, set by Set and Accent (any thread) and taken by the audio thread; no lock, so neither waits for the other

        public PendingHits(int tracks)
        {
            this.tracks = Math.Max(1, tracks);
            velocity = new byte[this.tracks * DrumsEngine.VoiceCount];
        }

        /// <summary>A hit column's value: <paramref name="voice"/> on <paramref name="track"/> at <paramref name="value"/> (1 … 127).</summary>
        public void Set(int track, int voice, int value)
        {
            if ((uint)track >= (uint)tracks || (uint)voice >= DrumsEngine.VoiceCount || value <= 0) return;
            Volatile.Write(ref velocity[track * DrumsEngine.VoiceCount + voice], (byte)Math.Min(127, value));
            Volatile.Write(ref any, 1);
        }

        /// <summary>The Accent column on a row: the tick's hits are accented.</summary>
        public void Accent() => Volatile.Write(ref accent, 1);

        /// <summary>Whether the tick is accented (and clears it).</summary>
        public bool TakeAccent() => Volatile.Read(ref accent) != 0 && Interlocked.Exchange(ref accent, 0) != 0;

        /// <summary>At a block's start: plays what's queued, track by track, voice by voice.</summary>
        public void Drain(DrumsEngine engine, bool accented)
        {
            if (Volatile.Read(ref any) == 0) return;
            Volatile.Write(ref any, 0);
            for (int t = 0; t < tracks; t++)
                for (int v = 0; v < DrumsEngine.VoiceCount; v++)
                {
                    byte hit = Interlocked.Exchange(ref velocity[t * DrumsEngine.VoiceCount + v], 0);
                    if (hit != 0) engine.Hit(v, hit / 127f, accented);
                }
        }
    }
}
