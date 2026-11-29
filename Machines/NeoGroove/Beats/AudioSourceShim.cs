#nullable disable
// Neo Groove (docs/specs/neo-groove.md §5): the beat model of auto-warp (ReBuzz/Core/Clips/BeatTracker.cs, BeatModel*.cs, BeatFront.cs) is linked into this
// machine as source, as tools/AutoWarpEval links it. They read audio through ReBuzz's AudioSource (streamed, cached audio); this is the small stand-in with the
// members they use, for audio that is already in memory (a mono mixdown of a wave).

using System;

namespace ReBuzz.Core.Clips
{
    internal sealed class AudioSource
    {
        readonly float[] samples;
        public readonly int SampleRate;
        public readonly int Length;

        public AudioSource(float[] mono, int length, int sampleRate)
        {
            samples = mono ?? Array.Empty<float>();
            Length = Math.Min(length, samples.Length);
            SampleRate = Math.Max(1, sampleRate);
        }

        public bool IsMono => true;

        public void CopyExact(int channel, long start, Span<float> destination)
        {
            destination.Clear();
            if (start < 0 || start >= Length) return;
            int n = (int)Math.Min(destination.Length, Length - start);
            samples.AsSpan((int)start, n).CopyTo(destination);
        }

        public AudioSource ForAnalysis() => this;
    }
}
