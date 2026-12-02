using System.Text;
using NeoBuzz.Amp;
using NeoBuzz.Dsp;
using static NeoBuzz.MachineTests.AmpRig;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// The diagnostic blind A/B pack of AMP2d (issue 231), for the project owner. Local only, never committed: run by hand with
    ///   NEO_AMP_PACK=/some/folder NEO_AMP_SOURCES=/folder/with/the/guitar/wavs dotnet test NeoBuzz.MachineTests --filter "FullyQualifiedName~NeoAmpSectionBlindPack"
    /// Eight pairs; in each, exactly one section differs (Preamp, Power amp or Cabinet model). The sources are GuitarSet excerpts (CC BY 4.0) read
    /// from where they are, and our own bass line; nothing of them is copied into the repository.
    /// </summary>
    [TestFixture]
    public class NeoAmpSectionBlindPack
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

        static double RelDiffDb(float[] a, float[] b)
        {
            double d = 0, s = 0;
            for (int i = 0; i < a.Length; i++) { d += (a[i] - (double)b[i]) * (a[i] - (double)b[i]); s += a[i] * (double)a[i]; }
            return 10 * Math.Log10(d / s + 1e-30);
        }

        static double PeakDb(float[] y)
        {
            double pk = 0;
            foreach (float s in y) pk = Math.Max(pk, Math.Abs(s));
            return 20 * Math.Log10(pk);
        }

        static readonly string[] SectionNames = { "Preamp", "Power amp", "Cabinet model" };
        static readonly int[] SectionParam = { P.Preamp, P.PowerAmp, P.CabModel };
        static readonly string[][] Choices = { new[] { "Shaped", "Tube" }, new[] { "Simple", "Push-pull" }, new[] { "Designed", "Physical" } };

        /// <summary>
        /// The knobs of the three presets as AMP2c's phase c voiced them on the Circuit engine (the commit 8e552697c, the state of version 1: 37 values), which is what the project owner
        /// heard and preferred on Circuit. They are used here, in the pack, and nowhere else: the factory presets ship as main has them.
        /// </summary>
        static readonly Dictionary<string, string> PhaseC = new()
        {
            ["Clean — Glassy"] = "0=2;1=500;2=0;3=589;4=1;5=400;6=500;7=520;8=420;9=150;10=400;11=200;12=350;13=1;14=1;15=0;16=150;17=463;18=1000;19=0;20=25;21=488;22=1000;23=1000;24=1;25=500;26=0;27=0;28=0;29=700;30=750;31=0;32=1;33=500;34=0;35=0;36=500",
            ["Lead — Singing Sustain"] = "0=2;1=500;2=250;3=589;4=4;5=700;6=420;7=750;8=480;9=500;10=300;11=350;12=620;13=1;14=3;15=0;16=400;17=0;18=574;19=0;20=25;21=444;22=1000;23=1000;24=1;25=500;26=0;27=0;28=0;29=700;30=750;31=0;32=1;33=500;34=0;35=0;36=500",
            ["Bass — Growl"] = "0=2;1=500;2=0;3=589;4=7;5=550;6=500;7=700;8=350;9=400;10=400;11=450;12=650;13=1;14=5;15=0;16=200;17=0;18=1000;19=0;20=25;21=442;22=1000;23=1000;24=1;25=500;26=0;27=0;28=0;29=700;30=750;31=0;32=1;33=500;34=0;35=0;36=500",
        };

        /// <summary>A state of version 1 (Engine on Circuit, 37 values) migrated to the current table as a song saved then is: all three sections on Circuit, the knobs as phase c had them.</summary>
        static ParamValues PhaseCCircuit(string preset)
        {
            var saved = new int[37];
            foreach (var pair in PhaseC[preset].Split(';')) { var kv = pair.Split('='); saved[int.Parse(kv[0])] = int.Parse(kv[1]); }
            var migrated = AmpMigrations.Chain.MigrateGlobals(1, saved);
            var r = new ParamValues(Params.Table);
            for (int i = 0; i < migrated.Length && i < Params.Table.Length; i++) r.Set(i, migrated[i]);
            return r;
        }

        /// <summary>Items 01 to 04: the factory preset with all three sections on Classic. Items 05 to 08: the preset as phase c voiced it, all three sections on Circuit.</summary>
        static ParamValues Base(string preset, bool circuit)
        {
            return circuit ? PhaseCCircuit(preset) : NeoAmpLabD.PresetValues(preset, 0);
        }

        record Item(string Source, string Preset, bool Circuit, int Section, string What);

        // The section named is the one that differs; "from" is the end the preset stands on, the swapped file has that section on the other choice.
        static readonly Item[] Items =
        {
            new("05-strummed-chords.wav", "Clean — Warm Jazz", false, 2, "strummed chords"),
            new("01-rock-chords.wav", "Crunch — Classic Rock", false, 0, "rock chords"),
            new("01-rock-chords.wav", "Crunch — Classic Rock", false, 2, "the same rock chords"),
            new("02-rock-lead.wav", "High Gain — Tight Rhythm", false, 1, "a rock lead line"),
            new("04-funk-lead.wav", "Lead — Singing Sustain", true, 2, "a funk lead line"),
            new("04-funk-lead.wav", "Lead — Singing Sustain", true, 0, "the same funk lead line"),
            new("bass", "Bass — Growl", true, 2, "a bass line"),
            new("05-strummed-chords.wav", "Clean — Glassy", true, 0, "strummed chords"),
        };

        [Test, Explicit("writes the diagnostic blind pack: set NEO_AMP_PACK and NEO_AMP_SOURCES")]
        public void WriteTheDiagnosticPack()
        {
            string dir = Environment.GetEnvironmentVariable("NEO_AMP_PACK");
            string src = Environment.GetEnvironmentVariable("NEO_AMP_SOURCES");
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(src)) Assert.Inconclusive("set NEO_AMP_PACK and NEO_AMP_SOURCES");
            Directory.CreateDirectory(dir);

            // Which slot the swapped render takes: exactly half the items (4 of 8), by a seeded shuffle.
            var swappedInA = new[] { true, true, true, true, false, false, false, false };
            var rng = new Random(2314);
            for (int i = swappedInA.Length - 1; i > 0; i--) { int j = rng.Next(i + 1); (swappedInA[i], swappedInA[j]) = (swappedInA[j], swappedInA[i]); }
            Assert.That(swappedInA.Count(b => b), Is.EqualTo(4));

            var readme = new StringBuilder();
            var key = new StringBuilder();
            key.AppendLine("{"); key.AppendLine("  \"seed\": 2314,"); key.AppendLine("  \"items\": [");
            readme.AppendLine("# Neo Amp, one section at a time: diagnostic blind A/B pack (AMP2d, issue 231)");
            readme.AppendLine();
            readme.AppendLine("Local only, not committed. Eight items, two files each (`NN-a.wav`, `NN-b.wav`). In every item **exactly one section of the amp differs** (Preamp: Shaped or Tube; Power amp: Simple or Push-pull; Cabinet model: Designed or Physical); every other knob is the same, so what you hear is that section. `key.json` says which file is which; do not open it before you have listened.");
            readme.AppendLine();
            readme.AppendLine("Files: mono, 48 kHz, 24-bit PCM WAV, 12 to 15 s.");
            readme.AppendLine();
            readme.AppendLine("**Settings.** Every item is a factory preset with its knobs as main ships it; only the three sections differ. Items 01 to 04 start with all three sections on Classic (Shaped, Simple, Designed, which renders exactly what main renders) and swap one section to the other choice. Items 05 to 08 start with all three on Circuit (Tube, Push-pull, Physical), with the knobs of the three presets as the Circuit engine voiced them in phase c (the voicing the project owner preferred on Circuit; used in this pack only, they do not ship), and swap one section back to the Classic choice. The tube and speaker knobs sit at the own values of the preset's voicing and cabinet. Each section's level is calibrated per voicing on our own material (`MixLevels`), so the swap is not a level change.");
            readme.AppendLine();
            readme.AppendLine("**Loudness matching.** Integrated loudness after ITU-R BS.1770-4 (K-weighting, gated), measured on each file. The column Matched by is the correction the pack applied to the swapped render so that both files are equally loud (it is small on items 01 to 04, whose levels are calibrated; on items 05 to 08 it is larger, because the phase c knobs are not the knobs the levels were calibrated on); then one gain brings the louder peak to -3 dBFS. Both files of a pair are within 0.1 LU.");
            readme.AppendLine();
            readme.AppendLine("**Sources.** Real guitar playing: GuitarSet (Q. Xi, R. M. Bittner, J. Pauwels, X. Ye and J. P. Bello, \"GuitarSet: A Dataset for Guitar Transcription\", ISMIR 2018; Zenodo record 3371780; licence CC BY 4.0), a magnetic pickup, excerpts read from where they are and never copied into the repository. Item 07 is the bass line of our own plucked-string model.");
            readme.AppendLine();
            readme.AppendLine("Click detector (`ClickDetector.Find`, second difference against its local mean) on every file: clicks the source itself has are not counted.");
            readme.AppendLine();
            readme.AppendLine("| Item | Source | Preset | Starts from | Section that differs | Length | Peak a | Peak b | Integrated a | Integrated b | Matched by | A minus B against the signal | Clicks a | Clicks b |");
            readme.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
            int clicksTotal = 0;
            var bass = AmpSources.Bass(12.0, 0.25);
            for (int i = 0; i < Items.Length; i++)
            {
                var it = Items[i];
                Assert.That(it.Source, Is.EqualTo(NeoAmpPackSources.FileFor(it.Preset)), "the pack plays each preset on the source its levels were calibrated on");
                var x = it.Source == "bass" ? bass : NeoAmpPackSources.ReadWav(Path.Combine(src, it.Source));
                var baseV = Base(it.Preset, it.Circuit);
                var swapV = Base(it.Preset, it.Circuit);
                swapV.Set(SectionParam[it.Section], it.Circuit ? 0 : 1);
                Assert.That(baseV[SectionParam[it.Section]], Is.EqualTo(it.Circuit ? 1 : 0));
                for (int s = 0; s < 3; s++) if (s != it.Section) Assert.That(swapV[SectionParam[s]], Is.EqualTo(baseV[SectionParam[s]]));
                var basic = Run(Engine(baseV), x);
                var swapped = Run(Engine(swapV), x);
                double lb = Bs1770.Integrated(basic), ls = Bs1770.Integrated(swapped);
                double matchDb = lb - ls;
                swapped = Scaled(swapped, matchDb);
                double top = Math.Max(PeakDb(basic), PeakDb(swapped));
                double commonDb = -3.0 - top;
                basic = Scaled(basic, commonDb); swapped = Scaled(swapped, commonDb);
                double ib = Bs1770.Integrated(basic), isw = Bs1770.Integrated(swapped);
                double diffDb = RelDiffDb(basic, swapped);
                Assert.That(diffDb, Is.GreaterThan(-40.0), $"item {i + 1}: the two files differ by {diffDb:0.0} dB against the signal");
                Assert.That(Math.Abs(ib - isw), Is.LessThan(0.1), $"item {i + 1}: loudness {ib:0.00} against {isw:0.00} LUFS");

                bool sIsA = swappedInA[i];
                var a = sIsA ? swapped : basic;
                var b = sIsA ? basic : swapped;
                var dry = new HashSet<int>(ClickDetector.Find(x));
                int Clicks(float[] y) => ClickDetector.Find(y).Count(c => !dry.Any(d => Math.Abs(d - c) < 64));
                int ca = Clicks(a), cb = Clicks(b);
                clicksTotal += ca + cb;
                string id = (i + 1).ToString("00");
                WriteWav24(Path.Combine(dir, id + "-a.wav"), a);
                WriteWav24(Path.Combine(dir, id + "-b.wav"), b);
                string sec = SectionNames[it.Section];
                string fromChoice = Choices[it.Section][it.Circuit ? 1 : 0], toChoice = Choices[it.Section][it.Circuit ? 0 : 1];
                double ia = sIsA ? isw : ib, ibb = sIsA ? ib : isw;
                readme.AppendLine($"| {id} | {(it.Source == "bass" ? "bass line (own)" : it.Source)} | {it.Preset} | {(it.Circuit ? "Circuit" : "Classic")} | {sec}: {fromChoice} / {toChoice} | {a.Length / (double)Rate:0.0} s | {PeakDb(a):0.0} dBFS | {PeakDb(b):0.0} dBFS | {ia:0.0} LUFS | {ibb:0.0} LUFS | {(matchDb < 0 ? "-" : "+")}{Math.Abs(matchDb):0.00} dB | {diffDb:0.0} dB | {ca} | {cb} |");
                key.AppendLine($"    {{ \"item\": \"{id}\", \"a\": \"{(sIsA ? toChoice : fromChoice)}\", \"b\": \"{(sIsA ? fromChoice : toChoice)}\", \"section\": \"{sec}\", \"preset\": \"{it.Preset}\", \"startsFrom\": \"{(it.Circuit ? "Circuit" : "Classic")}\" }}{(i < Items.Length - 1 ? "," : "")}");
            }
            key.AppendLine("  ]"); key.AppendLine("}");
            readme.AppendLine();
            readme.AppendLine($"Click detector, all 16 files: {clicksTotal} new clicks. The last-but-two column, A minus B against the signal, is the level of the difference of the two files (after matching) relative to the signal: every pair differs by more than -40 dB. Swapped render in slot A: {swappedInA.Count(v => v)} of 8 items.");
            File.WriteAllText(Path.Combine(dir, "README.md"), readme.ToString());
            File.WriteAllText(Path.Combine(dir, "key.json"), key.ToString());
            TestContext.Out.WriteLine(readme.ToString());
            Assert.That(clicksTotal, Is.EqualTo(0));
        }
    }
}
