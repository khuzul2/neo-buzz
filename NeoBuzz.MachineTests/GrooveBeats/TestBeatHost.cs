#nullable disable
// Stands for the host in the Neo Groove beat tests (docs/specs/neo-groove.md §5): the machine asks its host for the beats through IBeatAnalysisHost; here the host
// is auto-warp's beat model linked as source, over the small in-memory AudioSource below (the host's own AudioSource streams and caches audio).

using System;
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;
using NeoBuzz.Groove;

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

namespace NeoBuzz.Groove
{
    /// <summary>The tests' way in: the machine passes its host's beat model, the tests pass this one.</summary>
    internal static partial class GrooveBeats
    {
        public static GrooveTemplate Analyse(float[] x, int count, int rate, int grid, int feel, int barsChoice, out string reason)
            => Analyse(new NeoBuzz.MachineTests.TestBeatHost(), x, count, rate, grid, feel, barsChoice, out reason);
    }
}

namespace NeoBuzz.MachineTests
{
    internal sealed class TestBeatHost : IBeatAnalysisHost
    {
        public bool TrackBeats(float[] mono, int count, int sampleRate, out double[] beats, out double[] down)
        {
            beats = Array.Empty<double>(); down = null;
            var track = ReBuzz.Core.Clips.BeatTracker.Of(new ReBuzz.Core.Clips.AudioSource(mono, count, sampleRate));
            if (track == null || !track.Found) return false;
            beats = track.Beats;
            down = track.Down != null && track.Down.Length == track.Beats.Length ? track.Down : null;
            return true;
        }
    }
}
