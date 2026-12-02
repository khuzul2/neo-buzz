using System.Globalization;
using NeoBuzz.Amp;
using NeoBuzz.Dsp;
using static NeoBuzz.MachineTests.AmpRig;

namespace NeoBuzz.MachineTests
{
    /// <summary>AMP2d lab: calibrates the sections' joint gain and the loudness of every mix (local, Explicit; the numbers go into AmpSections.cs).</summary>
    [TestFixture]
    public class NeoAmpLabD
    {
        static readonly string[] Presets =
        {
            "Clean — Warm Jazz", "Clean — Glassy", "Crunch — Edge of Breakup", "Crunch — Classic Rock", "Lead — Singing Sustain", "High Gain — Tight Rhythm", "Bass — Round Clean", "Bass — Growl",
        };

        /// <summary>The voicing each preset names, in the order of Presets: Clean 0, Bright clean 1, Crunch 2, Classic rock 3, Lead 4, High gain 5, Bass clean 6, Bass drive 7.</summary>
        static readonly int[] VoicingOf = { 0, 1, 2, 3, 4, 5, 6, 7 };

        internal static ParamValues PresetValues(string preset, int mix)
        {
            var p = PresetTests.AllPresets().First(q => q.Machine == "Neo Amp" && q.Preset == preset);
            var v = new ParamValues(Params.Table);
            foreach (var kv in p.Values) if (kv.Key >= 0) v.Set(kv.Key, kv.Value);
            v.Set(P.Preamp, mix & 1); v.Set(P.PowerAmp, (mix >> 1) & 1); v.Set(P.CabModel, (mix >> 2) & 1);
            return v;
        }

        static double LoudnessOf(string preset, int mix, float[] x)
        {
            var e = Engine(PresetValues(preset, mix));
            return Bs1770.Integrated(Run(e, x));
        }

        [Test, Explicit("lab: the joint gain and the mix levels")]
        public void Calibrate()
        {
            var jv = new double[8];
            var sv = new double[8];
            var table = new double[64];
            var report = new System.Text.StringBuilder();
            for (int i = 0; i < Presets.Length; i++)
            {
                string preset = Presets[i];
                int vo = VoicingOf[i];
                var x = AmpSources.ForPreset(preset, 8.0);
                MixLevels.Table[vo * 8 + 0] = 0;
                for (int m = 0; m < 8; m++) MixLevels.Table[vo * 8 + m] = 0;
                // the joint gain: the Shaped preamp into the Push-pull stage as loud as the Tube preamp into it (cabinet Designed, both)
                MixLevels.JointVolts[vo] = 1;
                double target = LoudnessOf(preset, 2 + 1 * 0 + 1, x);               // Tube + Push-pull + Designed
                double lo = Math.Log(0.02), hi = Math.Log(2000);
                for (int it = 0; it < 14; it++)
                {
                    double mid = 0.5 * (lo + hi);
                    MixLevels.JointVolts[vo] = Math.Exp(mid);
                    double l = LoudnessOf(preset, 2, x);                            // Shaped + Push-pull
                    if (l < target) lo = mid; else hi = mid;
                }
                jv[vo] = Math.Exp(0.5 * (lo + hi));
                MixLevels.JointVolts[vo] = jv[vo];
                // the same for the Simple power stage: the Tube preamp into it as loud as the Shaped preamp
                MixLevels.SimpleVolts[vo] = 1;
                double target0 = LoudnessOf(preset, 0, x);
                lo = Math.Log(0.02); hi = Math.Log(2000);
                for (int it = 0; it < 14; it++)
                {
                    double mid = 0.5 * (lo + hi);
                    MixLevels.SimpleVolts[vo] = Math.Exp(mid);
                    double l = LoudnessOf(preset, 1, x);                            // Tube + Simple
                    if (l > target0) lo = mid; else hi = mid;                       // more volts to divide by = quieter
                }
                sv[vo] = Math.Exp(0.5 * (lo + hi));
                MixLevels.SimpleVolts[vo] = sv[vo];
                var L = new double[8];
                for (int m = 0; m < 8; m++) L[m] = LoudnessOf(preset, m, x);
                double d = L[7] - L[0];
                for (int m = 0; m < 8; m++)
                {
                    int n = (m & 1) + ((m >> 1) & 1) + ((m >> 2) & 1);
                    double t = n <= 1 ? L[0] : L[7];                                // one section from Classic is as loud as Classic, one from Circuit as Circuit
                    table[vo * 8 + m] = m == 0 || m == 7 ? 0 : t - L[m];
                }
                report.AppendLine($"{preset}: JointVolts {jv[vo]:0.0000}, SimpleVolts {sv[vo]:0.0000}; loudness LUFS per mix [{string.Join(", ", L.Select(q => q.ToString("0.0", CultureInfo.InvariantCulture)))}]; classic to circuit {d:0.0} LU; trims [{string.Join(", ", Enumerable.Range(0, 8).Select(m => table[vo * 8 + m].ToString("0.00", CultureInfo.InvariantCulture)))}]");
            }
            report.AppendLine("JointVolts = { " + string.Join(", ", jv.Select(q => q.ToString("0.0000", CultureInfo.InvariantCulture))) + " };");
            report.AppendLine("SimpleVolts = { " + string.Join(", ", sv.Select(q => q.ToString("0.0000", CultureInfo.InvariantCulture))) + " };");
            report.AppendLine("Table = { " + string.Join(", ", table.Select(q => q.ToString("0.00", CultureInfo.InvariantCulture))) + " };");
            File.WriteAllText("/tmp/claude-0/-home-claude/b18d67b6-dcfb-5893-8c6e-23e254f49871/scratchpad/amp2d-lab-levels.txt", report.ToString());
            TestContext.Out.WriteLine(report.ToString());
        }
    }
}
