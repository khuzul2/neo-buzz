#nullable disable
// Neo Groove (docs/specs/neo-groove.md): the groove template and the analysis that makes one from audio. A template lays a groove out
// over 1, 2 or 4 bars in steps (1/8, 1/16 or 1/32 of a quarter note, straight or triplets): for each step the offset of the hit from the
// step line, in 1/100 % of a step (so it follows the song's tempo), and its level in 1/100 dB against the mean level of the template's hits
// (an accent is above 0, a ghost note below). A step with no hit is neutral (0, 0).
//
// The analysis: the audio's onsets from OnsetDetector (refined to the sample), each placed on the grid (a fixed grid for a loop, the beats
// the auto-warp beat model found for a recording), folded onto the template's length, the median offset and the mean level of each step.
// It runs on a worker thread, never on the audio thread. Basic IEEE operations only (no libm), sums in a fixed order.

using System;
using System.Collections.Generic;

namespace NeoBuzz.Dsp
{
    /// <summary>A groove laid out in steps. Immutable once built: the engine swaps whole templates between blocks.</summary>
    internal sealed class GrooveTemplate
    {
        public const int Version = 1;
        public const int MaxSteps = 4 * 4 * 12;         // 4 bars of 1/32 triplets

        /// <summary>The Grid choice (0 = 1/8, 1 = 1/16, 2 = 1/32), the Feel choice (0 straight, 1 triplet) and the Bars choice (0 = 1, 1 = 2, 2 = 4).</summary>
        public readonly int Grid, Feel, BarsChoice;
        public readonly int Steps;
        /// <summary>Offset of each step's hit from its line, 1/100 % of a step (late is positive).</summary>
        public readonly short[] Offset;
        /// <summary>Level of each step's hit, 1/100 dB against the mean of the template's hits.</summary>
        public readonly short[] Level;

        public GrooveTemplate(int grid, int feel, int barsChoice)
        {
            Grid = Math.Clamp(grid, 0, 2); Feel = Math.Clamp(feel, 0, 1); BarsChoice = Math.Clamp(barsChoice, 0, 2);
            Steps = StepCount(Grid, Feel, BarsChoice);
            Offset = new short[Steps];
            Level = new short[Steps];
        }

        public int Bars => 1 << BarsChoice;
        public int StepsPerBeat => StepsPerBeatOf(Grid, Feel);

        public static int StepsPerBeatOf(int grid, int feel)
        {
            int straight = grid == 0 ? 2 : grid == 1 ? 4 : 8;
            return feel == 1 ? straight * 3 / 2 : straight;
        }

        public static int StepCount(int grid, int feel, int barsChoice) => (1 << barsChoice) * 4 * StepsPerBeatOf(grid, feel);

        public bool SameGrid(int grid, int feel, int barsChoice) => Grid == grid && Feel == feel && BarsChoice == barsChoice;

        // ---------------------------------------------------------------------------------------------------- state (saved in the song)

        /// <summary>Header: version, grid, feel, bars, steps (int16); then per step offset and level (int16, little endian).</summary>
        public byte[] ToBytes()
        {
            var b = new byte[10 + Steps * 4];
            Put(b, 0, Version); Put(b, 2, Grid); Put(b, 4, Feel); Put(b, 6, BarsChoice); Put(b, 8, Steps);
            for (int i = 0; i < Steps; i++) { Put(b, 10 + i * 4, Offset[i]); Put(b, 12 + i * 4, Level[i]); }
            return b;
        }

        /// <summary>Reads a saved template; null when the data is not a template this build understands (a newer version is left alone).</summary>
        public static GrooveTemplate FromBytes(byte[] b)
        {
            if (b == null || b.Length < 10) return null;
            int ver = Get(b, 0), grid = Get(b, 2), feel = Get(b, 4), bars = Get(b, 6), steps = Get(b, 8);
            if (ver < 1 || ver > Version || grid < 0 || grid > 2 || feel < 0 || feel > 1 || bars < 0 || bars > 2) return null;
            if (steps != StepCount(grid, feel, bars) || b.Length < 10 + steps * 4) return null;
            var t = new GrooveTemplate(grid, feel, bars);
            for (int i = 0; i < steps; i++) { t.Offset[i] = (short)Get(b, 10 + i * 4); t.Level[i] = (short)Get(b, 12 + i * 4); }
            return t;
        }

        static void Put(byte[] b, int at, int v) { b[at] = (byte)(v & 255); b[at + 1] = (byte)((v >> 8) & 255); }
        static int Get(byte[] b, int at) => (short)(b[at] | (b[at + 1] << 8));

        public bool SameContent(GrooveTemplate o)
        {
            if (o == null || !SameGrid(o.Grid, o.Feel, o.BarsChoice)) return false;
            for (int i = 0; i < Steps; i++) if (Offset[i] != o.Offset[i] || Level[i] != o.Level[i]) return false;
            return true;
        }
    }

    internal static class GrooveAnalysis
    {
        /// <summary>The longest audio read, seconds.</summary>
        public const double MaxSeconds = 30;

        /// <summary>A hit: its position on the template's grid, in steps from the start of the audio's grid, and its level in dB.</summary>
        struct Hit { public double Pos; public float Db; }

        /// <summary>
        /// The groove of a steady loop: the audio holds <paramref name="barsChoice"/>'s number of bars (the downbeat at its first sample), so the grid is the audio's length
        /// divided into the template's steps. Null and a reason when no groove is found.
        /// </summary>
        public static GrooveTemplate FromLoop(float[] x, int count, int rate, int grid, int feel, int barsChoice, out string reason, bool highBand = true)
        {
            reason = null;
            if (x == null || count < rate / 4) { reason = "the wave is too short"; return null; }
            int steps = GrooveTemplate.StepCount(grid, feel, barsChoice);
            double perSample = steps / (double)count;
            // A loop starts on its first hit as often as not, and a detector needs sound before an onset: the end of the loop, which comes before its start
            // when it repeats, is put in front, and the hits found in it are ignored.
            int pre = Math.Min(count / 2, rate * 3 / 10);
            var padded = new float[pre + count];
            Array.Copy(x, count - pre, padded, 0, pre);
            Array.Copy(x, 0, padded, pre, count);
            var hits = Onsets(padded, padded.Length, rate, t => (t - pre) * perSample, pre, highBand);
            return Fold(hits, grid, feel, barsChoice, steps, out reason);
        }

        /// <summary>
        /// The groove of a recording: <paramref name="beats"/> are the sample positions of its beats (from the auto-warp beat model) and <paramref name="firstBarBeat"/> the index
        /// of one that starts a bar. A hit's grid position runs on a line between the two beats around it, so a player who drifts doesn't read as groove.
        /// </summary>
        public static GrooveTemplate FromBeats(float[] x, int count, int rate, int grid, int feel, int barsChoice, double[] beats, int firstBarBeat, out string reason)
        {
            reason = null;
            if (beats == null || beats.Length < 4) { reason = "no beats were found"; return null; }
            int spb = GrooveTemplate.StepsPerBeatOf(grid, feel);
            int steps = GrooveTemplate.StepCount(grid, feel, barsChoice);
            var hits = Onsets(x, count, rate, t =>
            {
                // Beat index k with beats[k] <= t < beats[k+1]; before the first or after the last beat the nearest spacing continues.
                int lo = 0, hi = beats.Length - 2;
                if (t < beats[0]) lo = 0;
                else if (t >= beats[hi]) lo = hi;
                else
                {
                    int a = 0, b = hi;
                    while (a < b) { int m = (a + b + 1) >> 1; if (beats[m] <= t) a = m; else b = m - 1; }
                    lo = a;
                }
                double span = beats[lo + 1] - beats[lo];
                if (span <= 0) span = 1;
                double beat = lo - firstBarBeat + (t - beats[lo]) / span;
                return beat * spb;
            });
            return Fold(hits, grid, feel, barsChoice, steps, out reason);
        }

        /// <summary>The high band's corner, Hz: a hat or the top of a snare sits above it, a kick's body doesn't.</summary>
        const double HighBandHz = 5000;

        /// <summary>A high-band hit this close to a full-band one, seconds, is the same hit.</summary>
        const double SameHitSeconds = 0.012;

        /// <summary>
        /// The hits of the audio, found in two bands. The full band finds the loud hits, and a loud onset masks the detector for a while after it, so a hat 150 ms after a kick is
        /// missed; the same detector on the audio above <see cref="HighBandHz"/> (the kick's body is gone from it) finds those. A high-band hit counts when no full-band hit is
        /// within <see cref="SameHitSeconds"/> of it; its level is the full band's, as every level is.
        /// </summary>
        static List<Hit> Onsets(float[] x, int count, int rate, Func<double, double> toStep, long skipBefore = 0, bool highBand = true)
        {
            int max = Math.Min(count, (int)(MaxSeconds * rate));
            var full = Detect(x, max, rate);
            var high = highBand ? Detect(HighPass(x, max, rate), max, rate) : new List<long>();
            long near = (long)(SameHitSeconds * rate);
            var at = new List<long>(full.Count + high.Count);
            at.AddRange(full);
            int f = 0;
            foreach (long h in high)
            {
                while (f < full.Count && full[f] < h - near) f++;
                bool same = f < full.Count && full[f] <= h + near;
                if (!same) at.Add(h);
            }
            at.Sort();
            var hits = new List<Hit>(at.Count);
            for (int i = 0; i < at.Count; i++)
            {
                long a = at[i];
                if (a >= max || a < skipBefore) continue;
                // The level: the RMS from a millisecond before the onset to 16 ms after it, or half way to the next onset when that is sooner. A window this wide doesn't
                // depend on the sample the onset was placed at, as the detector's 12 ms after it does.
                long next = i + 1 < at.Count ? at[i + 1] : max;
                long from = Math.Max(0, a - rate / 1000), to = Math.Min(max, a + Math.Min(rate * 16 / 1000, Math.Max(rate / 1000, (next - a) / 2)));
                double sum = 0;
                for (long k = from; k < to; k++) sum += (double)x[k] * x[k];
                double ms = to > from ? sum / (to - from) : 0;
                float db = ms > 1e-12 ? (float)(10 * PortableMath.Log10(ms)) : -120f;
                hits.Add(new Hit { Pos = toStep(a), Db = db });
            }
            return hits;
        }

        /// <summary>The onset positions (samples) the shared detector finds in the first <paramref name="max"/> samples, in order.</summary>
        static List<long> Detect(float[] x, int max, int rate)
        {
            var det = new OnsetDetector(rate);
            var events = new OnsetEvent[det.MaxEvents(max) + 8];
            int n = det.Process(x, 0, max, events, 0);
            // The detector reports a hit a hop late: feed it silence to finish the last one.
            var tail = new float[det.FrameSize * 2];
            if (n < events.Length - det.MaxEvents(tail.Length)) n += det.Process(tail, 0, tail.Length, events, n);
            var list = new List<long>(n);
            for (int i = 0; i < n; i++) list.Add(events[i].Sample);
            list.Sort();
            return list;
        }

        /// <summary>A copy of the first <paramref name="max"/> samples above <see cref="HighBandHz"/>: two second-order Butterworth high-passes in a row (24 dB per octave).</summary>
        static float[] HighPass(float[] x, int max, int rate)
        {
            double w = 2 * Math.PI * HighBandHz / rate, cs = PortableMath.Cos(w), al = PortableMath.Sin(w) / Math.Sqrt(2);
            double a0 = 1 + al, b0 = (1 + cs) / 2 / a0, b1 = -(1 + cs) / a0, b2 = b0, a1 = -2 * cs / a0, a2 = (1 - al) / a0;
            var y = new float[max];
            double x1 = 0, x2 = 0, y1 = 0, y2 = 0, u1 = 0, u2 = 0, v1 = 0, v2 = 0;
            for (int i = 0; i < max; i++)
            {
                double xi = x[i];
                double yi = b0 * xi + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
                x2 = x1; x1 = xi; y2 = y1; y1 = yi;
                double vi = b0 * yi + b1 * u1 + b2 * u2 - a1 * v1 - a2 * v2;
                u2 = u1; u1 = yi; v2 = v1; v1 = vi;
                y[i] = (float)vi;
            }
            return y;
        }

        static GrooveTemplate Fold(List<Hit> hits, int grid, int feel, int barsChoice, int steps, out string reason)
        {
            reason = null;
            if (hits.Count < 2) { reason = "no hits were found in the wave"; return null; }
            var offs = new List<double>[steps];
            var dbs = new List<double>[steps];
            for (int i = 0; i < hits.Count; i++)
            {
                double p = hits[i].Pos;
                double s = Math.Floor(p + 0.5);
                double d = p - s;
                int idx = (int)(((long)s % steps + steps) % steps);
                (offs[idx] ??= new List<double>()).Add(d);
                (dbs[idx] ??= new List<double>()).Add(hits[i].Db);
            }
            var t = new GrooveTemplate(grid, feel, barsChoice);
            double sum = 0; int filled = 0;
            var meanDb = new double[steps];
            for (int i = 0; i < steps; i++)
            {
                if (offs[i] == null) continue;
                offs[i].Sort();
                double med = Median(offs[i]);
                t.Offset[i] = (short)Math.Clamp((int)Math.Floor(med * 10000 + 0.5), -15000, 15000);
                double m = 0;
                for (int k = 0; k < dbs[i].Count; k++) m += dbs[i][k];
                meanDb[i] = m / dbs[i].Count;
                sum += meanDb[i]; filled++;
            }
            if (filled < 2) { reason = "no hits were found in the wave"; return null; }
            double mean = sum / filled;
            for (int i = 0; i < steps; i++)
                if (offs[i] != null) t.Level[i] = (short)Math.Clamp((int)Math.Floor((meanDb[i] - mean) * 100 + 0.5), -4000, 4000);
            return t;
        }

        static double Median(List<double> sorted)
        {
            int n = sorted.Count;
            return (n & 1) == 1 ? sorted[n / 2] : 0.5 * (sorted[n / 2 - 1] + sorted[n / 2]);
        }
    }
}
