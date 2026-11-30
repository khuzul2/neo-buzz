using System.Text;
using NeoBuzz.Amp;
using NeoBuzz.Dsp;
using static NeoBuzz.MachineTests.AmpRig;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// The blind A/B listening pack of the Circuit engine (AMP2c, issue 231), for the project owner. Local only, never committed: run by hand with
    ///   NEO_AMP_PACK=/some/folder NEO_AMP_SOURCES=/folder/with/the/guitar/wavs dotnet test NeoBuzz.MachineTests --filter "FullyQualifiedName~NeoAmpCircuitBlindPack"
    /// The sources are real guitar playing (GuitarSet, CC BY 4.0, a magnetic pickup, mono, 48 kHz, 16-bit) read from where they are; nothing of them is
    /// copied into the repository. The two bass presets play the bass line of our own plucked-string model (AmpSources.Bass).
    /// </summary>
    [TestFixture]
    public class NeoAmpCircuitBlindPack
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

        /// <summary>A 16-bit mono PCM WAV at 48 kHz.</summary>
        static float[] ReadWav(string path)
        {
            var b = File.ReadAllBytes(path);
            int pos = 12;
            int bits = 0, channels = 0, rate = 0;
            while (pos + 8 <= b.Length)
            {
                string id = Encoding.ASCII.GetString(b, pos, 4);
                int size = BitConverter.ToInt32(b, pos + 4);
                if (id == "fmt ") { channels = BitConverter.ToInt16(b, pos + 10); rate = BitConverter.ToInt32(b, pos + 12); bits = BitConverter.ToInt16(b, pos + 22); }
                else if (id == "data")
                {
                    Assert.That(bits, Is.EqualTo(16));
                    Assert.That(channels, Is.EqualTo(1));
                    Assert.That(rate, Is.EqualTo(Rate));
                    int n = Math.Min(size, b.Length - pos - 8) / 2;
                    var x = new float[n];
                    for (int i = 0; i < n; i++) x[i] = BitConverter.ToInt16(b, pos + 8 + 2 * i) / 32768f;
                    return x;
                }
                pos += 8 + size + (size & 1);
            }
            throw new InvalidDataException(path);
        }

        /// <summary>The share of the energy that lies between <paramref name="lo"/> and <paramref name="hi"/> Hz, dB (half-overlapping blocks of 8192, no window).</summary>
        static double BandShare(float[] y, double lo, double hi)
        {
            const int N = 8192;
            double tot = 0, band = 0;
            for (int off = 0; off + N <= y.Length; off += N / 2)
            {
                var m = Measure.Spectrum(y, off, N);
                for (int k = 1; k < m.Length; k++)
                {
                    double f = k * (double)Rate / N, e = m[k] * m[k];
                    tot += e;
                    if (f >= lo && f < hi) band += e;
                }
            }
            return 10 * Math.Log10(band / tot);
        }

        /// <summary>Classic plays the preset exactly as origin/main ships it (the literal table of NeoAmpUnchangedTests, which must render main's bits); Circuit plays the re-voiced factory preset.</summary>
        static ParamValues PresetValues(string preset, int engine)
        {
            var v = new ParamValues(Params.Table);
            if (engine == 0)
            {
                foreach (var pair in NeoAmpUnchangedTests.MainPresets[preset].Split(';')) { var a = pair.Split('='); v.Set(int.Parse(a[0]), int.Parse(a[1])); }
                Assert.That(v[P.EngineKind], Is.EqualTo(0));
                return v;
            }
            var p = PresetTests.AllPresets().First(q => q.Machine == "Neo Amp" && q.Preset == preset);
            foreach (var kv in p.Values) if (kv.Key >= 0) v.Set(kv.Key, kv.Value);
            v.Set(P.EngineKind, engine);
            return v;
        }

        static string Show(ParamValues v, int i)
        {
            var d = Params.Table[i];
            double x = v.Value(i);
            if (d.Names != null && d.Names.Length > 0) return d.Names[Math.Clamp((int)Math.Round(x), 0, d.Names.Length - 1)].Replace('_', ' ');
            return x.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + (string.IsNullOrEmpty(d.Unit) ? "" : " " + d.Unit);
        }

        /// <summary>The knobs that differ between the two presets, "Name: Classic value / Circuit value" (Engine is the switch itself and not listed).</summary>
        static string Differences(string preset)
        {
            var c = PresetValues(preset, 0);
            var n = PresetValues(preset, 1);
            var parts = new List<string>();
            for (int i = 0; i < Params.Table.Length; i++)
            {
                if (i == P.EngineKind || c[i] == n[i]) continue;
                parts.Add($"{Params.Table[i].Name}: {Show(c, i)} / {Show(n, i)}");
            }
            return parts.Count == 0 ? "no knob differs, only the engine" : string.Join("; ", parts);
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

        record Item(string Source, string Preset, string Voicing, string What);

        static readonly Item[] Items =
        {
            new("05-strummed-chords.wav", "Clean — Warm Jazz", "Clean", "strummed chords, the clean voicing"),
            new("03-funk-rhythm.wav", "Crunch — Edge of Breakup", "Crunch", "a funk rhythm part, the edge-of-breakup preset"),
            new("01-rock-chords.wav", "Crunch — Classic Rock", "Classic rock", "rock chords, the crunch preset"),
            new("02-rock-lead.wav", "High Gain — Tight Rhythm", "High gain", "a rock lead line, the high-gain preset"),
            new("04-funk-lead.wav", "Lead — Singing Sustain", "Lead", "a funk lead line, the lead preset"),
            new("05-strummed-chords.wav", "Clean — Glassy", "Bright clean", "strummed chords, the bright clean preset"),
            new("bass", "Bass — Round Clean", "Bass clean", "a bass line, the clean bass preset"),
            new("bass", "Bass — Growl", "Bass drive", "the same bass line, the driven bass preset"),
        };

        [Test, Explicit("writes the blind A/B pack: set NEO_AMP_PACK and NEO_AMP_SOURCES")]
        public void WriteTheBlindPack()
        {
            string dir = Environment.GetEnvironmentVariable("NEO_AMP_PACK");
            string src = Environment.GetEnvironmentVariable("NEO_AMP_SOURCES");
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(src)) Assert.Inconclusive("set NEO_AMP_PACK and NEO_AMP_SOURCES");
            Directory.CreateDirectory(dir);

            // Which slot the Circuit render takes: exactly half the items (4 of 8), by a seeded shuffle.
            var circuitInA = new[] { true, true, true, true, false, false, false, false };
            var rng = new Random(231);
            for (int i = circuitInA.Length - 1; i > 0; i--) { int j = rng.Next(i + 1); (circuitInA[i], circuitInA[j]) = (circuitInA[j], circuitInA[i]); }
            Assert.That(circuitInA.Count(b => b), Is.EqualTo(4));

            var readme = new StringBuilder();
            var key = new StringBuilder();
            key.AppendLine("{");
            key.AppendLine("  \"seed\": 231,");
            key.AppendLine("  \"items\": [");
            readme.AppendLine("# Neo Amp, Classic against Circuit: blind A/B pack (AMP2c, issue 231)");
            readme.AppendLine();
            readme.AppendLine("Local only, not committed. Eight items, two files each (`NN-a.wav`, `NN-b.wav`): one is the Classic engine, the other the Circuit engine, each at the factory preset's own settings (see Settings). Which is which is in `key.json`, which you should not open until you have chosen. For each item say which you prefer (or that you hear no difference), and what is wrong with the other.");
            readme.AppendLine();
            readme.AppendLine("Files: mono, 48 kHz, 24-bit PCM WAV, 12 to 14 s.");
            readme.AppendLine();
            readme.AppendLine("**Settings.** Each item is a factory preset of the Neo Amp, by name. One file plays the preset **as the main branch ships it, on the Classic engine** (exactly the values of the shipped preset; it renders bit for bit what main renders). The other plays the **re-voiced preset of this branch on the Circuit engine**. The two presets of an item have the same name and purpose but not all the same knob values (the re-voiced one was tuned on the circuit): the knobs that differ are listed under the table as `Name: Classic preset value / Circuit preset value` (that column order is fixed and does not tell you which file is which); `key.json` has the same lists. Quality is 4x in both, Mix 100 %, Amount 100 %.");
            readme.AppendLine();
            readme.AppendLine("**Loudness matching.** The loudest 400 ms of each file (RMS, dBFS) is measured; the Circuit render is turned by the difference so that both have the same loudest 400 ms, then one gain is applied to both files of the pair (after the amp, not inside it) so that the higher peak of the two is at -3 dBFS. The gains are in `key.json`; the other file's peak is a little under -3 dBFS if its crest factor is lower.");
            readme.AppendLine();
            readme.AppendLine("**Sources.** Real guitar playing: GuitarSet (Q. Xi, R. M. Bittner, J. Pauwels, X. Ye and J. P. Bello, \"GuitarSet: A Dataset for Guitar Transcription\", ISMIR 2018; Zenodo record 3371780; licence CC BY 4.0), an acoustic steel-string guitar through a magnetic pickup, mono, peaks at -12 dBFS. The two bass items play a bass line of our own plucked-string model. Credit GuitarSet wherever these files are played.");
            readme.AppendLine();
            readme.AppendLine("Click detector (`ClickDetector.Find`, second difference against its local mean) on every file: clicks the source itself has are not counted.");
            readme.AppendLine();
            readme.AppendLine("| Item | Source | Preset | Voicing | What | Length | Peak a | Peak b | Loudest 400 ms a | Loudest 400 ms b | Clicks a | Clicks b |");
            readme.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|");
            int clicksTotal = 0;
            var bass = AmpSources.Bass(12.0, 0.25);
            for (int i = 0; i < Items.Length; i++)
            {
                var it = Items[i];
                var x = it.Source == "bass" ? bass : ReadWav(Path.Combine(src, it.Source));
                var classic = Run(Engine(PresetValues(it.Preset, 0)), x);
                var circuit = Run(Engine(PresetValues(it.Preset, 1)), x);
                double lc = AmpSources.Loudest400Db(classic), ln = AmpSources.Loudest400Db(circuit);
                double matchDb = lc - ln;                                  // Circuit turned to Classic's loudest 400 ms
                circuit = Scaled(circuit, matchDb);
                double top = Math.Max(PeakDb(classic), PeakDb(circuit));
                double commonDb = -3.0 - top;
                classic = Scaled(classic, commonDb);
                circuit = Scaled(circuit, commonDb);
                double wholeC = Db(Rms(classic, 0, classic.Length)), wholeN = Db(Rms(circuit, 0, circuit.Length));
                double fizzC = BandShare(classic, 5000, 10000), fizzN = BandShare(circuit, 5000, 10000);

                bool nIsA = circuitInA[i];
                var a = nIsA ? circuit : classic;
                var b = nIsA ? classic : circuit;
                var dry = new HashSet<int>(ClickDetector.Find(x));
                int Clicks(float[] y) => ClickDetector.Find(y).Count(c => !dry.Any(d => Math.Abs(d - c) < 64));
                int ca = Clicks(a), cb = Clicks(b);
                clicksTotal += ca + cb;
                string id = (i + 1).ToString("00");
                string diffText = Differences(it.Preset).Replace((char)34, (char)39);
                WriteWav24(Path.Combine(dir, id + "-a.wav"), a);
                WriteWav24(Path.Combine(dir, id + "-b.wav"), b);
                readme.AppendLine($"| {id} | {(it.Source == "bass" ? "bass line (own)" : it.Source)} | {it.Preset} | {it.Voicing} | {it.What} | {a.Length / (double)Rate:0.0} s | {PeakDb(a):0.0} dBFS | {PeakDb(b):0.0} dBFS | {AmpSources.Loudest400Db(a):0.0} dBFS | {AmpSources.Loudest400Db(b):0.0} dBFS | {ca} | {cb} |");
                key.AppendLine($"    {{ \"item\": \"{id}\", \"a\": \"{(nIsA ? "Circuit" : "Classic")}\", \"b\": \"{(nIsA ? "Classic" : "Circuit")}\", \"preset\": \"{it.Preset}\", \"knobsThatDiffer_ClassicPresetOfMain_slash_CircuitPresetOfThisBranch\": \"{diffText}\", \"circuitMatchGainDb\": {matchDb:0.00}, \"commonGainDb\": {commonDb:0.00}, \"wholeFileRmsDbClassic\": {wholeC:0.0}, \"wholeFileRmsDbCircuit\": {wholeN:0.0}, \"share5to10kHzDbClassic\": {fizzC:0.0}, \"share5to10kHzDbCircuit\": {fizzN:0.0} }}{(i < Items.Length - 1 ? "," : "")}");
            }
            key.AppendLine("  ]");
            key.AppendLine("}");
            readme.AppendLine();
            readme.AppendLine("**The knobs that differ between the two presets of each item** (Classic preset as main ships it / Circuit preset of this branch; a fraction such as 0.45 is 45 %):");
            readme.AppendLine();
            foreach (var it in Items) readme.AppendLine($"- {it.Preset}: {Differences(it.Preset)}");
            readme.AppendLine();
            readme.AppendLine($"Click detector, all 16 files: {clicksTotal} new clicks.");
            File.WriteAllText(Path.Combine(dir, "README.md"), readme.ToString());
            File.WriteAllText(Path.Combine(dir, "key.json"), key.ToString());
            TestContext.Out.WriteLine(readme.ToString());
            Assert.That(clicksTotal, Is.EqualTo(0));
        }

        [Test, Explicit("the fizz gate on the played excerpts: set NEO_AMP_SOURCES")]
        public void TheFizzOfCrunchHighGainAndLeadOnPlayedGuitarIsWithin3dBOfClassic()
        {
            string src = Environment.GetEnvironmentVariable("NEO_AMP_SOURCES");
            if (string.IsNullOrEmpty(src)) Assert.Inconclusive("set NEO_AMP_SOURCES");
            foreach (var (file, voicing, gain, name) in new[] { ("01-rock-chords.wav", 2, 20.0, "Crunch"), ("02-rock-lead.wav", 5, 32.0, "High gain"), ("04-funk-lead.wav", 4, 28.0, "Lead") })
            {
                var x = ReadWav(Path.Combine(src, file));
                var share = new double[2];
                for (int eng = 0; eng < 2; eng++)
                {
                    var v = Values(s => { s.Set(P.EngineKind, eng); Voicing(s, voicing); Cabinet(s, 3); Set(s, P.Gain, gain); Set(s, P.MicDist, 10); s.Set(P.Mic2, 0); s.Set(P.Quality, 1); });
                    share[eng] = BandShare(Run(Engine(v), x), 5000, 10000);
                }
                Measure.Report($"Neo Amp fizz on played guitar, {name} on {file} (Gain {gain:0}): the 5-10 kHz share is {share[0]:0.0} dB on Classic and {share[1]:0.0} dB on Circuit, Circuit minus Classic {share[1] - share[0]:+0.0;-0.0} dB (gate: within 3 dB)");
                Assert.That(share[1] - share[0], Is.LessThan(3.0), name);
            }
        }
    }
}
