using System.Security.Cryptography;
using NeoBuzz.Dsp;
using NeoBuzz.Split;
using static NeoBuzz.MachineTests.SplitRig;

namespace NeoBuzz.MachineTests
{
    /// <summary>What the Neo Split engine did before SPL1b (commit abcd17809), as numbers: the baseline of two gates in NeoSplitGating.</summary>
    internal static class SplitBaseline
    {
        public static readonly string[] TransientPresets = { "Transient — Punchy Hits", "Transient — Soft Attacks", "Transient — Long Body" };
        public static readonly string[] OtherPresets =
        {
            "Bands — Two-Way Bass and Top", "Bands — Three-Way Mix", "Bands — Four-Way Master", "Bands — Sub Under 60 Hz", "Mid / Side — Mid and Side",
        };

        public static ParamValues Preset(string name)
        {
            var found = PresetTests.AllPresets().First(p => p.Machine == "Neo Split" && p.Preset == name);
            var v = Values();
            foreach (var kv in found.Values) if (kv.Key >= 0) v.Set(kv.Key, kv.Value);
            return v;
        }

        /// <summary>The source of the bit-identical check: stereo pink noise with a sine on top, 1.5 s.</summary>
        public static (float[] L, float[] R) Source()
        {
            var a = Measure.PinkNoise(Rate * 3 / 2, 0.3);
            var b = Measure.PinkNoise(Rate * 3 / 2 + 777, 0.25, 999);
            var l = new float[a.Length];
            var r = new float[a.Length];
            for (int i = 0; i < a.Length; i++)
            {
                l[i] = a[i] + 0.2f * (float)PortableMath.Sin(2 * Math.PI * 330 * i / Rate);
                r[i] = b[i + 777] * 0.9f + 0.1f * (float)PortableMath.Sin(2 * Math.PI * 1500 * i / Rate);
            }
            return (l, r);
        }

        public static string Hash(string preset)
        {
            var (l, r) = Source();
            var e = Engine(Preset(preset));
            var (ol, or) = Run(e, l, r);
            using var sha = SHA256.Create();
            var bytes = new List<byte>();
            for (int o = 0; o < 4; o++)
            {
                foreach (var x in ol[o]) bytes.AddRange(BitConverter.GetBytes(x));
                foreach (var x in or[o]) bytes.AddRange(BitConverter.GetBytes(x));
            }
            return Convert.ToHexString(sha.ComputeHash(bytes.ToArray())).Substring(0, 16);
        }

        /// <summary>The hits of the kicks and snares of the drum loop (6 s) as (sample, key), once each.</summary>
        public static List<(int Sample, int Key)> Hits() => DrumHits(3).Where(h => h.Key == 36 || h.Key == 38).GroupBy(h => h.Sample).Select(g => g.First()).Where(h => h.Sample + 2000 < Rate * 6).ToList();

        /// <summary>Per hit, the energy of Out 1 (both channels) in the 5 ms from the hit's arrival in the delayed audio, dB.</summary>
        public static double[] HitEnergyDb(string preset, ParamValues v = null)
        {
            var (l, r) = DrumsAndPad(Rate * 6);
            var e = Engine(v ?? Preset(preset));
            var (ol, or) = Run(e, l, r);
            int lat = e.Latency, win = Rate * 5 / 1000;
            return Hits().Select(h =>
            {
                double s = 0;
                for (int i = h.Sample + lat; i < h.Sample + lat + win; i++) s += (double)ol[0][i] * ol[0][i] + (double)or[0][i] * or[0][i];
                return 10 * Math.Log10(s + 1e-20);
            }).ToArray();
        }
    }

    [TestFixture]
    public class NeoSplitBaseline
    {
        [Test, Explicit("prints the baseline numbers")]
        public void Print()
        {
            foreach (var p in SplitBaseline.OtherPresets) TestContext.Out.WriteLine($"BASE hash \"{p}\" {SplitBaseline.Hash(p)}");
            foreach (var p in SplitBaseline.TransientPresets) TestContext.Out.WriteLine($"BASE energy \"{p}\" " + string.Join(", ", SplitBaseline.HitEnergyDb(p).Select(x => x.ToString("F2", System.Globalization.CultureInfo.InvariantCulture))));
        }
    }
}
