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

        static float[] ReadWav(string path)
        {
            var b = File.ReadAllBytes(path);
            int pos = 12, bits = 0, channels = 0, rate = 0;
            while (pos + 8 <= b.Length)
            {
                string id = Encoding.ASCII.GetString(b, pos, 4);
                int size = BitConverter.ToInt32(b, pos + 4);
                if (id == "fmt ") { channels = BitConverter.ToInt16(b, pos + 10); rate = BitConverter.ToInt32(b, pos + 12); bits = BitConverter.ToInt16(b, pos + 22); }
                else if (id == "data")
                {
                    Assert.That(bits, Is.EqualTo(16)); Assert.That(channels, Is.EqualTo(1)); Assert.That(rate, Is.EqualTo(Rate));
                    int n = Math.Min(size, b.Length - pos - 8) / 2;
                    var x = new float[n];
                    for (int i = 0; i < n; i++) x[i] = BitConverter.ToInt16(b, pos + 8 + 2 * i) / 32768f;
                    return x;
                }
                pos += 8 + size + (size & 1);
            }
            throw new InvalidDataException(path);
        }

        static float[] Scaled(float[] y, double db)
        {
            float g = (float)Math.Pow(10, db / 20);
            var z = new float[y.Length];
            for (int i = 0; i < y.Length; i++) z[i] = y[i] * g;
            return z;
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

        /// <summary>Classic: the factory preset, which is main's preset plus the own values of its voicing and cabinet, all three sections at 0. Circuit: the phase c preset, migrated, all three at 1.</summary>
        static ParamValues Base(string preset, bool circuit)
        {
            if (circuit) return NeoAmpCircuitUnchangedTests.CircuitPreset(preset);
            return NeoAmpLabD.PresetValues(preset, 0);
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
            readme.AppendLine("**Settings.** Items 01 to 04 start from a factory preset exactly as main ships it (all three sections on Classic: Shaped, Simple, Designed) and swap one section to the other choice. Items 05 to 08 start from the Circuit setting of the preset (Tube, Push-pull, Physical, the phase c sound) and swap one section back to the Classic choice. The tube and speaker knobs sit at the own values of the preset's voicing and cabinet, so a swapped section plays the original circuit or driver.");
            readme.AppendLine();
            readme.AppendLine("**Loudness matching.** Integrated loudness after ITU-R BS.1770-4 (K-weighting, gated), measured on each file; the swapped render is turned to the loudness of the other, then one gain brings the louder peak to -3 dBFS.");
            readme.AppendLine();
            readme.AppendLine("**Sources.** Real guitar playing: GuitarSet (Q. Xi, R. M. Bittner, J. Pauwels, X. Ye and J. P. Bello, \"GuitarSet: A Dataset for Guitar Transcription\", ISMIR 2018; Zenodo record 3371780; licence CC BY 4.0), a magnetic pickup, excerpts read from where they are and never copied into the repository. Item 07 is the bass line of our own plucked-string model.");
            readme.AppendLine();
            readme.AppendLine("Click detector (`ClickDetector.Find`, second difference against its local mean) on every file: clicks the source itself has are not counted.");
            readme.AppendLine();
            readme.AppendLine("| Item | Source | Preset | Starts from | Section that differs | Length | Peak a | Peak b | Integrated a | Integrated b | Matched by | Clicks a | Clicks b |");
            readme.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|");
            int clicksTotal = 0;
            var bass = AmpSources.Bass(12.0, 0.25);
            for (int i = 0; i < Items.Length; i++)
            {
                var it = Items[i];
                var x = it.Source == "bass" ? bass : ReadWav(Path.Combine(src, it.Source));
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
                readme.AppendLine($"| {id} | {(it.Source == "bass" ? "bass line (own)" : it.Source)} | {it.Preset} | {(it.Circuit ? "Circuit" : "Classic")} | {sec}: {fromChoice} / {toChoice} | {a.Length / (double)Rate:0.0} s | {PeakDb(a):0.0} dBFS | {PeakDb(b):0.0} dBFS | {ia:0.0} LUFS | {ibb:0.0} LUFS | {matchDb:+0.0;-0.0} dB | {ca} | {cb} |");
                key.AppendLine($"    {{ \"item\": \"{id}\", \"a\": \"{(sIsA ? toChoice : fromChoice)}\", \"b\": \"{(sIsA ? fromChoice : toChoice)}\", \"section\": \"{sec}\", \"preset\": \"{it.Preset}\", \"startsFrom\": \"{(it.Circuit ? "Circuit" : "Classic")}\" }}{(i < Items.Length - 1 ? "," : "")}");
            }
            key.AppendLine("  ]"); key.AppendLine("}");
            readme.AppendLine();
            readme.AppendLine($"Click detector, all 16 files: {clicksTotal} new clicks. Swapped render in slot A: {swappedInA.Count(v => v)} of 8 items.");
            File.WriteAllText(Path.Combine(dir, "README.md"), readme.ToString());
            File.WriteAllText(Path.Combine(dir, "key.json"), key.ToString());
            TestContext.Out.WriteLine(readme.ToString());
            Assert.That(clicksTotal, Is.EqualTo(0));
        }
    }
}
