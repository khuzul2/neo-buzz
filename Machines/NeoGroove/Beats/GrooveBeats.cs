#nullable disable
// Neo Groove (docs/specs/neo-groove.md §5): "Grid from: Beats". The beats and bars of a recording from auto-warp's beat model, which the host owns (one copy of
// the model and its weights: IBeatAnalysisHost), then the groove over that grid (GrooveAnalysis.FromBeats). Runs on the analysis thread only.

using System;
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;

namespace NeoBuzz.Groove
{
    internal static class GrooveBeats
    {
        /// <summary>The beat model to use when none is passed (the machine passes its host's; the tests set one).</summary>
        public static IBeatAnalysisHost Provider { get; set; }

        public static GrooveTemplate Analyse(float[] x, int count, int rate, int grid, int feel, int barsChoice, out string reason)
            => Analyse(Provider, x, count, rate, grid, feel, barsChoice, out reason);

        public static GrooveTemplate Analyse(IBeatAnalysisHost model, float[] x, int count, int rate, int grid, int feel, int barsChoice, out string reason)
        {
            reason = null;
            if (model == null) { reason = "this host has no beat model"; return null; }
            int n = Math.Min(count, (int)(GrooveAnalysis.MaxSeconds * rate));
            if (n < rate * 2) { reason = "the wave is too short for the beat model"; return null; }
            if (!model.TrackBeats(x, n, rate, out double[] beats, out double[] down)) { reason = "no beats were found"; return null; }
            // The bar's first beat: of four phases, the one whose beats the model hears as downbeats most (a bar of four beats).
            int first = 0;
            if (down != null && down.Length == beats.Length)
            {
                double best = double.MinValue;
                for (int ph = 0; ph < 4; ph++)
                {
                    double sum = 0; int c = 0;
                    for (int k = ph; k < down.Length; k += 4) { sum += down[k]; c++; }
                    if (c > 0 && sum / c > best) { best = sum / c; first = ph; }
                }
            }
            return GrooveAnalysis.FromBeats(x, n, rate, grid, feel, barsChoice, beats, first, out reason);
        }
    }
}
