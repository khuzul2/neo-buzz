using NeoBuzz.Dsp;
using NeoBuzz.Split;
using static NeoBuzz.MachineTests.SplitRig;

namespace NeoBuzz.MachineTests
{
    /// <summary>SPL1c: Out 1 of "Transient — Punchy Hits" keeps the punch of each kick (below 150 Hz, first 40 ms) and snare (150 Hz to 1 kHz, first 30 ms).</summary>
    internal static class SplitPunch
    {
        public const string Preset = "Transient — Punchy Hits";

        static float[] Biquad(float[] x, double fc, bool high)
        {
            double w = 2 * Math.PI * fc / Rate, cs = Math.Cos(w), al = Math.Sin(w) / (2 * 0.70710678);
            double b0 = high ? (1 + cs) / 2 : (1 - cs) / 2, b1 = high ? -(1 + cs) : 1 - cs, b2 = b0, a0 = 1 + al, a1 = -2 * cs, a2 = 1 - al;
            var y = new float[x.Length];
            double x1 = 0, x2 = 0, y1 = 0, y2 = 0;
            for (int i = 0; i < x.Length; i++)
            {
                double o = (b0 * x[i] + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2) / a0;
                x2 = x1; x1 = x[i]; y2 = y1; y1 = o; y[i] = (float)o;
            }
            return y;
        }

        /// <summary>4th-order Butterworth band: low only (hi = 0), or from lo to hi.</summary>
        public static float[] Band(float[] x, double lo, double hi)
        {
            var y = x;
            if (lo > 0) y = Biquad(Biquad(y, lo, true), lo, true);
            if (hi > 0) y = Biquad(Biquad(y, hi, false), hi, false);
            return y;
        }

        static double Energy(float[] x, int from, int n)
        {
            double s = 0;
            for (int i = from; i < from + n; i++) s += (double)x[i] * x[i];
            return s;
        }

        /// <summary>For each kick (below 150 Hz, 40 ms) and each snare (150 Hz to 1 kHz, 30 ms) of the 6 s loop: Out 1's energy against the input's, dB.</summary>
        public static (double[] Kicks, double[] Snares) Ratios(ParamValues v)
        {
            var (l, r) = DrumsAndPad(Rate * 6);
            var e = Engine(v);
            var (ol, _) = Run(e, l, r);
            int lat = e.Latency;
            var inLow = Band(l, 0, 150);
            var outLow = Band(ol[0], 0, 150);
            var inMid = Band(l, 150, 1000);
            var outMid = Band(ol[0], 150, 1000);
            var kicks = new List<double>();
            var snares = new List<double>();
            foreach (var (at, key) in SplitBaseline.Hits())
            {
                if (key == 36) kicks.Add(10 * Math.Log10((Energy(outLow, at + lat, Rate * 40 / 1000) + 1e-20) / (Energy(inLow, at, Rate * 40 / 1000) + 1e-20)));
                else snares.Add(10 * Math.Log10((Energy(outMid, at + lat, Rate * 30 / 1000) + 1e-20) / (Energy(inMid, at, Rate * 30 / 1000) + 1e-20)));
            }
            return (kicks.ToArray(), snares.ToArray());
        }

        /// <summary>Out 1's energy away from the kicks and snares (more than 120 ms after one, which takes in the hats and the pad) against the same stretch of the input, dB.</summary>
        public static double Leak(ParamValues v)
        {
            var (l, r) = DrumsAndPad(Rate * 6);
            var e = Engine(v);
            var (ol, _) = Run(e, l, r);
            int lat = e.Latency;
            var hits = DrumHits(3).ToList();
            double a = 0, b = 0;
            for (int i = Rate / 2; i < Rate * 6 - lat; i++)
            {
                if (hits.Any(h => i >= h.Sample && i < h.Sample + Rate * 120 / 1000)) continue;
                a += (double)ol[0][i + lat] * ol[0][i + lat];
                b += (double)l[i] * l[i];
            }
            return 10 * Math.Log10((a + 1e-20) / (b + 1e-20));
        }

        /// <summary>Out 1's share of the input's energy over 30 ms from each hat that no kick or snare shares (best case: the mean over hats), dB.</summary>
        public static double Hats(ParamValues v)
        {
            var (l, r) = DrumsAndPad(Rate * 6);
            var e = Engine(v);
            var (ol, _) = Run(e, l, r);
            int lat = e.Latency;
            var all = DrumHits(3);
            double a = 0, b = 0;
            foreach (var (at, key) in all.Where(h => (h.Key == 42 || h.Key == 46) && !all.Any(o => o.Sample == h.Sample && (o.Key == 36 || o.Key == 38)) && h.Sample + 2000 < Rate * 6
                && !all.Any(o => (o.Key == 36 || o.Key == 38) && h.Sample - o.Sample > 0 && h.Sample - o.Sample < Rate * 120 / 1000)))
            {
                a += Energy(ol[0], at + lat, Rate * 30 / 1000);
                b += Energy(l, at, Rate * 30 / 1000);
            }
            return 10 * Math.Log10((a + 1e-20) / (b + 1e-20));
        }
    }

    [TestFixture]
    public class NeoSplitPunch
    {
        static (double O1, double O2) MixLevels(ParamValues v)
        {
            var (l, r) = Mix(Rate * 8);
            float pk = 0;
            for (int i = 0; i < l.Length; i++) pk = Math.Max(pk, Math.Max(Math.Abs(l[i]), Math.Abs(r[i])));
            l = l.Select(x => x / pk).ToArray();
            r = r.Select(x => x / pk).ToArray();
            var e = Engine(v);
            var (ol, _) = Run(e, l, r);
            double input = Rms(l, Rate, l.Length - Rate);
            return (20 * Math.Log10(Rms(ol[0], Rate, l.Length - Rate) / input), 20 * Math.Log10(Rms(ol[1], Rate, l.Length - Rate) / input));
        }

        [Test, Explicit("grid probe")]
        public void Grid()
        {
            foreach (double sens in new[] { 1.0 })
                foreach (double len in new[] { 30.0, 35 })
                    foreach (double sm in new[] { 40.0, 60 })
                    {
                        var v = Values(p => { Choose(p, SplitEngine.Mode.TransientBody); Set(p, P.Sensitivity, sens); Set(p, P.Length, len); Set(p, P.Smoothing, sm); });
                        var (k, s) = SplitPunch.Ratios(v);
                        TestContext.Out.WriteLine($"GRID sens {sens} len {len} sm {sm}: kick worst {k.Min():F1} (n {k.Length}), snare worst {s.Min():F1} (n {s.Length}), leak {SplitPunch.Leak(v):F1} dB, lone hats {SplitPunch.Hats(v):F1} dB, mix outs {MixLevels(v)}");
                    }
        }
    }
}
