#nullable disable
// Neo Groove (docs/specs/neo-groove.md §5): "Grid from: Beats". The beats and bars of a recording from auto-warp's beat model (linked as source), then the
// groove over that grid (GrooveAnalysis.FromBeats). Runs on the analysis thread only.

using System;
using NeoBuzz.Dsp;
using ReBuzz.Core.Clips;

namespace NeoBuzz.Groove
{
    internal static class GrooveBeats
    {
        public static GrooveTemplate Analyse(float[] x, int count, int rate, int grid, int feel, int barsChoice, out string reason)
        {
            reason = null;
            int n = Math.Min(count, (int)(GrooveAnalysis.MaxSeconds * rate));
            if (n < rate * 2) { reason = "the wave is too short for the beat model"; return null; }
            var track = BeatTracker.Of(new AudioSource(x, n, rate));
            if (track == null || !track.Found) { reason = "no beats were found"; return null; }
            // The bar's first beat: of four phases, the one whose beats the model hears as downbeats most (a bar of four beats).
            int first = 0;
            if (track.Down != null && track.Down.Length == track.Beats.Length)
            {
                double best = double.MinValue;
                for (int ph = 0; ph < 4; ph++)
                {
                    double sum = 0; int c = 0;
                    for (int k = ph; k < track.Down.Length; k += 4) { sum += track.Down[k]; c++; }
                    if (c > 0 && sum / c > best) { best = sum / c; first = ph; }
                }
            }
            return GrooveAnalysis.FromBeats(x, n, rate, grid, feel, barsChoice, track.Beats, first, out reason);
        }
    }
}
