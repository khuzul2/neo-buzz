using NeoBuzz.Dsp;
using NeoBuzz.Split;
using static NeoBuzz.MachineTests.SplitRig;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// SPL1b: the Transient / Body split must not gate the sound under the hits with a hard edge. The check: the drums and the pad go through a
    /// preset, the engine's gain curve is kept, and that curve is applied to the pad alone (Out 1 = pad x g, Out 2 = pad x (1 - g)); the pad has
    /// no clicks of its own, so any click the click detector finds there is the gain's.
    /// </summary>
    internal static class SplitGating
    {
        public static readonly string[] TransientPresets = { "Transient — Punchy Hits", "Transient — Soft Attacks", "Transient — Long Body" };

        /// <summary>Cubic Hermite resampling of a 48 kHz signal to <paramref name="rate"/> (the sources are made at 48 kHz only).</summary>
        public static float[] Resample(float[] x, int rate)
        {
            if (rate == Rate) return (float[])x.Clone();
            int n = (int)((long)x.Length * rate / Rate);
            var y = new float[n];
            for (int i = 0; i < n; i++)
            {
                double pos = (double)i * Rate / rate;
                int k = (int)pos;
                double f = pos - k;
                double p0 = x[Math.Max(0, k - 1)], p1 = x[Math.Min(x.Length - 1, k)], p2 = x[Math.Min(x.Length - 1, k + 1)], p3 = x[Math.Min(x.Length - 1, k + 2)];
                y[i] = (float)(p1 + 0.5 * f * (p2 - p0 + f * (2 * p0 - 5 * p1 + 4 * p2 - p3 + f * (3 * (p1 - p2) + p3 - p0))));
            }
            return y;
        }

        /// <summary>The drums and the pad as the pack plays them (normalised to -3 dBFS together), and the pad alone at the same gain, at 48 kHz.</summary>
        public static (float[] L, float[] R, float[] PadL, float[] PadR) DrumsPadAndPad(int length)
        {
            var (dl, dr) = DrumLoop(length / (int)(Rate * 60.0 / Bpm * 4) + 1, length);
            var (pl, pr) = PadChord("Pad — Warm Strings", new[] { 57, 60, 64, 67 }, 14.5, length);
            var l = new float[length];
            var r = new float[length];
            var padL = new float[length];
            var padR = new float[length];
            double peak = 1e-9;
            for (int i = 0; i < length; i++)
            {
                l[i] = 0.9f * dl[i] + 0.7f * pl[i];
                r[i] = 0.9f * dr[i] + 0.7f * pr[i];
                peak = Math.Max(peak, Math.Max(Math.Abs(l[i]), Math.Abs(r[i])));
            }
            float g = (float)(Math.Pow(10, -3.0 / 20) / peak);
            for (int i = 0; i < length; i++)
            {
                l[i] *= g;
                r[i] *= g;
                padL[i] = 0.7f * pl[i] * g;
                padR[i] = 0.7f * pr[i] * g;
            }
            return (l, r, padL, padR);
        }

        /// <summary>The engine's gain curve over a run of the input, one value per input sample (the gain that is applied to the input delayed by the latency).</summary>
        public static float[] GainCurve(SplitEngine e, float[] l, float[] r)
        {
            var g = new float[l.Length];
            var bl = new float[Block];
            var br = new float[Block];
            for (int pos = 0; pos < l.Length; pos += Block)
            {
                int n = Math.Min(Block, l.Length - pos);
                Array.Copy(l, pos, bl, 0, n);
                Array.Copy(r, pos, br, 0, n);
                e.Process(bl, br, n);
                Array.Copy(e.SplitGain, 0, g, pos, n);
            }
            return g;
        }

        /// <summary>The clicks the gain curve puts in the pad alone: (Out 1, Out 2), each over both channels, those the delayed pad itself does not have.</summary>
        public static (int Out1, int Out2) PadAloneClicks(string preset, int rate, float[] curveOverride = null, double floor = ClickDetector.Floor)
        {
            var src = DrumsPadAndPad(Rate * 15);
            var l = Resample(src.L, rate);
            var r = Resample(src.R, rate);
            var pl = Resample(src.PadL, rate);
            var pr = Resample(src.PadR, rate);
            var v = Values();
            var found = PresetTests.AllPresets().First(p => p.Machine == "Neo Split" && p.Preset == preset);
            foreach (var kv in found.Values) if (kv.Key >= 0) v.Set(kv.Key, kv.Value);
            var e = Engine(v, rate);
            var g = curveOverride ?? GainCurve(e, l, r);
            int lat = e.Latency;
            int n = l.Length;
            var dl = new float[n];
            var dr = new float[n];
            var a1l = new float[n];
            var a1r = new float[n];
            var a2l = new float[n];
            var a2r = new float[n];
            for (int i = lat; i < n; i++)
            {
                dl[i] = pl[i - lat];
                dr[i] = pr[i - lat];
                a1l[i] = dl[i] * g[i];
                a1r[i] = dr[i] * g[i];
                a2l[i] = dl[i] * (1 - g[i]);
                a2r[i] = dr[i] * (1 - g[i]);
            }
            int Clicks(float[] y, float[] dry)
            {
                var own = new HashSet<int>(ClickDetector.Find(dry, -1, floor));
                return ClickDetector.Find(y, -1, floor).Count(c => !own.Any(x => Math.Abs(x - c) < 64));
            }
            return (Clicks(a1l, dl) + Clicks(a1r, dr), Clicks(a2l, dl) + Clicks(a2r, dr));
        }
    }
}
