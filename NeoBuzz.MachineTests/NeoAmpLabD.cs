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

        static double Median(IEnumerable<double> v) { var a = v.OrderBy(q => q).ToArray(); return a.Length % 2 == 1 ? a[a.Length / 2] : 0.5 * (a[a.Length / 2 - 1] + a[a.Length / 2]); }

        /// <summary>
        /// The mix levels from our own material (NeoAmpOwnMaterial): for each preset, the BS.1770-4 integrated loudness of the 8 mixes on each source with the level table zeroed; the trim of
        /// each mix is then chosen so that the mix is as loud as the all-Classic mix (0 dB, which renders what main renders) on the material as a whole. Three ways are tried (the midrange,
        /// the median and the mean of the per-source differences) and the numbers of each reported.
        /// </summary>
        [Test, Explicit("lab: the mix levels from our own material")]
        public void CalibrateOnOwnMaterial()
        {
            var tables = new Dictionary<string, double[]> { ["midrange"] = new double[64], ["median"] = new double[64], ["mean"] = new double[64] };
            var report = new System.Text.StringBuilder();
            for (int i = 0; i < Presets.Length; i++)
            {
                string preset = Presets[i];
                int vo = VoicingOf[i];
                var srcs = NeoAmpOwnMaterial.For(preset);
                for (int m = 0; m < 8; m++) MixLevels.Table[vo * 8 + m] = 0;
                var L = srcs.Select(q => Enumerable.Range(0, 8).Select(m => LoudnessOf(preset, m, q.X)).ToArray()).ToArray();
                foreach (var (name, table) in tables)
                {
                    var t = new double[8];
                    for (int m = 1; m < 8; m++)
                    {
                        var d = L.Select(l => l[0] - l[m]).ToArray();
                        t[m] = Math.Round(name == "midrange" ? 0.5 * (d.Min() + d.Max()) : name == "median" ? Median(d) : d.Average(), 2);
                        table[vo * 8 + m] = t[m];
                    }
                    // the gate's numbers: for each of the 12 swaps, |change| on each source; the median and the worst over the sources
                    double worstMedian = 0, worstMax = 0;
                    for (int a = 0; a < 8; a++)
                        for (int sct = 0; sct < 3; sct++)
                        {
                            if ((a & (1 << sct)) != 0) continue;
                            int b2 = a | (1 << sct);
                            var ch = L.Select(l => Math.Abs((l[a] + t[a]) - (l[b2] + t[b2]))).ToArray();
                            worstMedian = Math.Max(worstMedian, Median(ch)); worstMax = Math.Max(worstMax, ch.Max());
                        }
                    report.AppendLine($"{preset} [{name}]: worst median {worstMedian:0.00} LU, worst {worstMax:0.00} LU over {srcs.Length} sources");
                }
            }
            foreach (var (name, table) in tables) report.AppendLine($"Table {name} = {{ " + string.Join(", ", table.Select(q => q.ToString("0.00", CultureInfo.InvariantCulture))) + " };");
            File.WriteAllText("/tmp/claude-0/-home-claude/b18d67b6-dcfb-5893-8c6e-23e254f49871/scratchpad/amp2d-lab-own-levels.txt", report.ToString());
            TestContext.Out.WriteLine(report.ToString());
        }

        [Test, Explicit("lab: how far the mix levels hold on other sources; set NEO_AMP_SOURCES")]
        public void SpreadOfTheMixLevelsAcrossSources()
        {
            if (!NeoAmpPackSources.Available) Assert.Inconclusive("set NEO_AMP_SOURCES");
            var report = new System.Text.StringBuilder();
            var files = new[] { "01-rock-chords.wav", "02-rock-lead.wav", "03-funk-rhythm.wav", "04-funk-lead.wav", "05-strummed-chords.wav" };
            for (int i = 0; i < Presets.Length; i++)
            {
                string preset = Presets[i];
                var srcs = new List<(string, float[])>();
                if (preset.StartsWith("Bass")) { srcs.Add(("bass 0.25", AmpSources.Bass(12.0, 0.25))); srcs.Add(("bass 0.1", AmpSources.Bass(12.0, 0.1))); srcs.Add(("bass 0.5", AmpSources.Bass(12.0, 0.5))); }
                else
                {
                    foreach (var f in files) srcs.Add((f, NeoAmpPackSources.Load(f)));
                    srcs.Add(("own chords", AmpSources.Chords(8.0))); srcs.Add(("own riff", AmpSources.Riff(8.0)));
                }
                foreach (var (name, x) in srcs)
                {
                    var L = new double[8];
                    for (int m = 0; m < 8; m++) L[m] = LoudnessOf(preset, m, x);
                    report.AppendLine($"{preset} | {name} | input {Bs1770.Integrated(x):0.0} LUFS | gap to mix 0: [{string.Join(", ", L.Select(q => (q - L[0]).ToString("0.0", CultureInfo.InvariantCulture)))}]");
                }
            }
            File.WriteAllText("/tmp/claude-0/-home-claude/b18d67b6-dcfb-5893-8c6e-23e254f49871/scratchpad/amp2d-lab-spread.txt", report.ToString());
            TestContext.Out.WriteLine(report.ToString());
        }

        /// <summary>The Output of each factory preset that puts its loudest 400 ms at -18 dBFS RMS on its source (what FactoryPresetsAreLevelledToOneLoudnessOnTheirSources gates), with the preset as it ships.</summary>
        [Test, Explicit("lab: the Output of the presets")]
        public void LevelTheOutputsOfThePresets()
        {
            var sb = new System.Text.StringBuilder("{");
            foreach (var p in PresetTests.AllPresets().Where(q => q.Machine == "Neo Amp"))
            {
                var v = new ParamValues(Params.Table);
                foreach (var kv in p.Values) if (kv.Key >= 0) v.Set(kv.Key, kv.Value);
                var y = Run(Engine(v), AmpSources.ForPreset(p.Preset, 15.0));
                double loud = AmpSources.Loudest400Db(y);
                double now = v.Value(P.Output), want = Math.Round(now + (-18.0 - loud), 1);
                TestContext.Out.WriteLine($"{p.Preset}: loudest 400 ms {loud:0.00} dBFS at Output {now:0.0} dB -> Output {want:0.0} dB");
                sb.Append($"\"{p.Preset}\": {want.ToString("0.0", CultureInfo.InvariantCulture)}, ");
            }
            File.WriteAllText("/tmp/claude-0/-home-claude/b18d67b6-dcfb-5893-8c6e-23e254f49871/scratchpad/amp2e-outputs.txt", sb.Append("}").ToString());
        }

        [Test, Explicit("lab: each voicing's own stage cut")]
        public void OwnStageCuts()
        {
            var sb = new System.Text.StringBuilder();
            for (int v = 0; v < 8; v++)
            {
                double a = TubeOwn.Exact(v).Cut;
                double d = 192.0 / Math.PI * Math.Atan(Math.PI * a / 192.0);
                sb.AppendLine($"voicing {v}: own cut analog {a:0.00} kHz, digital at 192 kHz {d:0.00} kHz, own raw {TubeOwn.Setting(v).Cut}");
            }
            File.WriteAllText("/tmp/claude-0/-home-claude/b18d67b6-dcfb-5893-8c6e-23e254f49871/scratchpad/amp2d-owncuts.txt", sb.ToString());
        }
    }
}
