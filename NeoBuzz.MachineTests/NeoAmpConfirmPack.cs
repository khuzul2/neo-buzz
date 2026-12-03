using System.Text;
using NeoBuzz.Amp;
using NeoBuzz.Dsp;
using static NeoBuzz.MachineTests.AmpRig;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// The confirmation pack of AMP2d (issue 231): two blind pairs for the two presets that combine two section picks the project owner never heard together. Local only, never committed:
    ///   NEO_AMP_CONFIRM=/some/folder NEO_AMP_SOURCES=/folder/with/the/guitar/wavs dotnet test NeoBuzz.MachineTests --filter "FullyQualifiedName~NeoAmpConfirmPack"
    /// </summary>
    [TestFixture]
    public class NeoAmpConfirmPack
    {
        static void WriteWav24(string path, float[] x)
        {
            using var f = File.Create(path);
            using var w = new BinaryWriter(f);
            int n = x.Length, bytes = n * 3;
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + bytes); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 3); w.Write((short)3); w.Write((short)24);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(bytes);
            for (int i = 0; i < n; i++)
            {
                int v = Math.Clamp((int)Math.Round(x[i] * 8388607.0), -8388608, 8388607);
                w.Write((byte)(v & 0xFF)); w.Write((byte)((v >> 8) & 0xFF)); w.Write((byte)((v >> 16) & 0xFF));
            }
        }

        static float[] Scaled(float[] y, double db)
        {
            float g = (float)Math.Pow(10, db / 20);
            var z = new float[y.Length];
            for (int i = 0; i < y.Length; i++) z[i] = y[i] * g;
            return z;
        }

        static double PeakDb(float[] y) { double pk = 0; foreach (float s in y) pk = Math.Max(pk, Math.Abs(s)); return 20 * Math.Log10(pk); }

        static double RelDiffDb(float[] a, float[] b)
        {
            double d = 0, s = 0;
            for (int i = 0; i < a.Length; i++) { d += (a[i] - (double)b[i]) * (a[i] - (double)b[i]); s += a[i] * (double)a[i]; }
            return 10 * Math.Log10(d / s + 1e-30);
        }

        static ParamValues Shipped(string preset)
        {
            var p = PresetTests.AllPresets().First(q => q.Machine == "Neo Amp" && q.Preset == preset);
            var v = new ParamValues(Params.Table);
            foreach (var kv in p.Values) if (kv.Key >= 0) v.Set(kv.Key, kv.Value);
            return v;
        }

        record Pair(string Preset, string Source, string FinalName, string OtherName, int[] FinalSections, int[] OtherSections, string What);

        // sections: Preamp (0 Shaped, 1 Tube), Power amp (0 Simple, 1 Push-pull), Cabinet model (0 Designed, 1 Physical)
        static readonly Pair[] Pairs =
        {
            new("Crunch — Classic Rock", "01-rock-chords.wav", "the preset as it ships: Tube + Simple + Physical", "only the Tube preamp (pair 02's choice): Tube + Simple + Designed", new[] { 1, 0, 1 }, new[] { 1, 0, 0 }, "rock chords"),
            new("Lead — Singing Sustain", "04-funk-lead.wav", "the preset as it ships: Shaped + Push-pull + Designed", "only the Designed cabinet (pair 05's choice): Tube + Push-pull + Designed", new[] { 0, 1, 0 }, new[] { 1, 1, 0 }, "a funk lead line"),
        };

        [Test, Explicit("writes the confirmation pack: set NEO_AMP_CONFIRM and NEO_AMP_SOURCES")]
        public void WriteTheConfirmationPack()
        {
            string dir = Environment.GetEnvironmentVariable("NEO_AMP_CONFIRM");
            string src = Environment.GetEnvironmentVariable("NEO_AMP_SOURCES");
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(src)) Assert.Inconclusive("set NEO_AMP_CONFIRM and NEO_AMP_SOURCES");
            Directory.CreateDirectory(dir);
            // The final version takes slot A in exactly one of the two pairs, by a seeded shuffle.
            var finalInA = new[] { true, false };
            var rng = new Random(2314);
            for (int i = finalInA.Length - 1; i > 0; i--) { int j = rng.Next(i + 1); (finalInA[i], finalInA[j]) = (finalInA[j], finalInA[i]); }
            Assert.That(finalInA.Count(b => b), Is.EqualTo(1));

            string[] sec = { "Preamp", "Power amp", "Cabinet model" };
            string[][] ch = { new[] { "Shaped", "Tube" }, new[] { "Simple", "Push-pull" }, new[] { "Designed", "Physical" } };
            int[] sp = { P.Preamp, P.PowerAmp, P.CabModel };
            var readme = new StringBuilder();
            var key = new StringBuilder("{\n  \"seed\": 2314,\n  \"items\": [\n");
            readme.AppendLine("# Neo Amp, the two combined presets: confirmation blind A/B pack (AMP2d, issue 231)");
            readme.AppendLine();
            readme.AppendLine("Local only, not committed. Two items, two files each (`NN-a.wav`, `NN-b.wav`). In each, one file is the factory preset as it now ships and the other is the same preset with one section on the choice you picked in the earlier pack. The two presets combine two picks you never heard together; this checks that the combination is the one you want. In one item the final preset is A, in the other B (seeded shuffle, key in `key.json`).");
            readme.AppendLine();
            readme.AppendLine("Files: mono, 48 kHz, 24-bit PCM WAV, 14 s. Loudness matched after ITU-R BS.1770-4 (both files within 0.1 LU), then one gain brings the louder peak to -3 dBFS. Click detector (`ClickDetector.Find`, second difference against its local mean) on every file: clicks the source has are not counted. Source: GuitarSet (Xi, Bittner, Pauwels, Ye, Bello, ISMIR 2018; Zenodo 3371780; CC BY 4.0), read from where it is, never copied into the repository.");
            readme.AppendLine();
            readme.AppendLine("| Item | Source | Preset | Final version | Other version | Peak a | Peak b | Integrated a | Integrated b | Matched by | A minus B against the signal | Clicks a | Clicks b |");
            readme.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|");
            int clicks = 0;
            for (int i = 0; i < Pairs.Length; i++)
            {
                var it = Pairs[i];
                var x = NeoAmpPackSources.ReadWav(Path.Combine(src, it.Source));
                var vf = Shipped(it.Preset); var vo = Shipped(it.Preset);
                for (int s = 0; s < 3; s++) { Assert.That(vf[sp[s]], Is.EqualTo(it.FinalSections[s]), $"{it.Preset} ships with {sec[s]} {ch[s][it.FinalSections[s]]}"); vo.Set(sp[s], it.OtherSections[s]); }
                var fin = Run(Engine(vf), x); var oth = Run(Engine(vo), x);
                double matchDb = Bs1770.Integrated(fin) - Bs1770.Integrated(oth);
                oth = Scaled(oth, matchDb);
                double common = -3.0 - Math.Max(PeakDb(fin), PeakDb(oth));
                fin = Scaled(fin, common); oth = Scaled(oth, common);
                double lf = Bs1770.Integrated(fin), lo = Bs1770.Integrated(oth), diff = RelDiffDb(fin, oth);
                Assert.That(Math.Abs(lf - lo), Is.LessThan(0.1));
                bool fa = finalInA[i];
                var a = fa ? fin : oth; var b = fa ? oth : fin;
                var dry = new HashSet<int>(ClickDetector.Find(x));
                int Clicks(float[] y) => ClickDetector.Find(y).Count(c => !dry.Any(d => Math.Abs(d - c) < 64));
                int ca = Clicks(a), cb = Clicks(b); clicks += ca + cb;
                string id = (i + 1).ToString("00");
                WriteWav24(Path.Combine(dir, id + "-a.wav"), a); WriteWav24(Path.Combine(dir, id + "-b.wav"), b);
                readme.AppendLine($"| {id} | {it.Source} | {it.Preset} | {it.FinalName} | {it.OtherName} | {PeakDb(a):0.0} dBFS | {PeakDb(b):0.0} dBFS | {(fa ? lf : lo):0.00} LUFS | {(fa ? lo : lf):0.00} LUFS | {(matchDb < 0 ? "-" : "+")}{Math.Abs(matchDb):0.00} dB | {diff:0.0} dB | {ca} | {cb} |");
                key.AppendLine($"    {{ \"item\": \"{id}\", \"a\": \"{(fa ? "final" : "other")}\", \"b\": \"{(fa ? "other" : "final")}\", \"preset\": \"{it.Preset}\", \"final\": \"{it.FinalName}\", \"other\": \"{it.OtherName}\" }}{(i < Pairs.Length - 1 ? "," : "")}");
            }
            key.AppendLine("  ]"); key.AppendLine("}");
            readme.AppendLine();
            readme.AppendLine($"Click detector, all 4 files: {clicks} new clicks. Final version in slot A: 1 of 2 items.");
            File.WriteAllText(Path.Combine(dir, "README.md"), readme.ToString());
            File.WriteAllText(Path.Combine(dir, "key.json"), key.ToString());
            TestContext.Out.WriteLine(readme.ToString());
            Assert.That(clicks, Is.EqualTo(0));
        }
    }
}
