using System.Text;
using NeoBuzz.Amp;
using NeoBuzz.Dsp;
using static NeoBuzz.MachineTests.AmpRig;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// The listening renders of the Circuit engine (AMP2b), for the project owner. Local only, never committed: run by hand with
    ///   NEO_AMP_RENDERS=/some/folder NEO_AMP_SOURCES=/folder/with/the/guitar/wavs dotnet test NeoBuzz.MachineTests --filter "FullyQualifiedName~NeoAmpCircuitPack"
    /// The sources are real guitar playing (GuitarSet, CC BY 4.0, a magnetic pickup, mono, 48 kHz) read from where they are; nothing of them is copied
    /// into the repository. Crunch on 01-rock-chords.wav and High gain on 02-rock-lead.wav, each on the Classic and the Circuit engine at the same Gain, the
    /// closed 4x12 with one microphone at 10 cm, loudness-matched by one gain after the amp (the loudest 400 ms at -18 dBFS RMS); and a touch-response
    /// source of our own (one chord picked from soft to hard) through Crunch on the Circuit engine.
    /// </summary>
    [TestFixture]
    public class NeoAmpCircuitPack
    {
        static void WriteWav(string path, float[] x)
        {
            using var f = File.Create(path);
            using var w = new BinaryWriter(f);
            int n = x.Length, bytes = n * 2;
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + bytes); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(bytes);
            for (int i = 0; i < n; i++) w.Write((short)Math.Clamp((int)Math.Round(x[i] * 32767.0), -32768, 32767));
        }

        /// <summary>A 16-bit mono PCM WAV.</summary>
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

        static double Midi(int m) => 440.0 * Math.Pow(2.0, (m - 69) / 12.0);

        /// <summary>One chord picked eight times, from soft to hard (peaks from -36 to -6 dBFS), 1.5 s apart.</summary>
        static float[] TouchSource()
        {
            const double Gap = 1.5;
            var x = new float[(int)(8 * Gap * Rate)];
            int[] chord = { 40, 47, 52, 56, 59, 64 };
            for (int k = 0; k < 8; k++)
            {
                double peak = Math.Pow(10, (-36.0 + 30.0 * k / 7) / 20);
                var one = new float[(int)((Gap + 0.4) * Rate)];
                for (int s = 0; s < chord.Length; s++)
                    AmpSources.Mix(one, AmpSources.Pluck(Midi(chord[s]), Gap + 0.4, 0.5, (uint)(s + 3), 1.6, 0.18 + 0.02 * s), (int)(s * 0.012 * Rate), 1f);
                double top = 0;
                foreach (float v in one) top = Math.Max(top, Math.Abs(v));
                for (int i = 0; i < one.Length && k * (int)(Gap * Rate) + i < x.Length; i++) x[k * (int)(Gap * Rate) + i] += (float)(one[i] / top * peak);
            }
            return x;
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

        static float[] Levelled(float[] y, out double gainDb)
        {
            gainDb = -18 - AmpSources.Loudest400Db(y);
            float g = (float)Math.Pow(10, gainDb / 20);
            var z = new float[y.Length];
            for (int i = 0; i < y.Length; i++) z[i] = y[i] * g;
            return z;
        }

        [Test, Explicit("writes the Circuit engine's listening renders: set NEO_AMP_RENDERS and NEO_AMP_SOURCES")]
        public void WriteTheRenders()
        {
            string dir = Environment.GetEnvironmentVariable("NEO_AMP_RENDERS");
            string src = Environment.GetEnvironmentVariable("NEO_AMP_SOURCES");
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(src)) Assert.Inconclusive("set NEO_AMP_RENDERS and NEO_AMP_SOURCES");
            Directory.CreateDirectory(dir);
            var log = new StringBuilder();
            log.AppendLine("# Neo Amp, the Circuit engine: listening renders (AMP2b, issue 231)");
            log.AppendLine();
            log.AppendLine("Local only, not committed. 48 kHz, 16-bit, mono WAV, about 12 to 14 s each. The machine: closed 4x12, one dynamic cardioid microphone at 10 cm (centre of the cone, on axis, Mic 2 off), Quality 4x, Mix 100 %, Amount 100 %, the default knobs of the voicing (Bass, Mid, Treble 50 %, Sag 30 %, Presence 40 %, Resonance 30 %, Master 60 %).");
            log.AppendLine();
            log.AppendLine("**Sources.** Real guitar playing: GuitarSet (Q. Xi, R. M. Bittner, J. Pauwels, X. Ye and J. P. Bello, \"GuitarSet: A Dataset for Guitar Transcription\", ISMIR 2018; Zenodo 3371780; CC BY 4.0), an acoustic steel-string guitar through a magnetic pickup, mono, peaks at -12 dBFS, read from where they are kept and never copied into the repository. The touch-response source is our own: one E chord from a plucked-string model, picked eight times from soft to hard (peaks -36 to -6 dBFS, 1.5 s apart).");
            log.AppendLine();
            log.AppendLine("**Loudness matching.** Each pair is played at the *same Gain*; then one gain is applied after the amp to every file (not inside it) so that the loudest 400 ms of the file is at -18 dBFS RMS. The gain applied is in the table. The touch-response file is levelled the same way, and its soft-to-hard order is kept.");
            log.AppendLine();
            log.AppendLine("Click detector (`ClickDetector.Find`, second difference against its local mean) on every file: the dry source's own clicks are not counted.");
            log.AppendLine();
            log.AppendLine("| File | Voicing | Engine | Source | Gain | Peak | RMS | Loudest 400 ms before the level gain | Level gain | Clicks | 5 to 10 kHz share of the energy | Against Classic |");
            log.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|");
            int clicksTotal = 0;
            var share = new Dictionary<string, double>();
            void Render(string file, int voicing, string voicingName, int engine, string sourceName, float[] x, double gainDb)
            {
                var v = new ParamValues(Params.Table);
                v.Set(P.EngineKind, engine);
                Voicing(v, voicing);
                Cabinet(v, 3);
                Set(v, P.Gain, gainDb);
                Set(v, P.MicDist, 10);
                v.Set(P.Mic2, 0);
                v.Set(P.Quality, 1);
                var y = Run(Engine(v), x);
                double before = AmpSources.Loudest400Db(y);
                var z = Levelled(y, out double lg);
                var dry = new HashSet<int>(ClickDetector.Find(x));
                var clicks = ClickDetector.Find(z).Where(c => !dry.Any(d => Math.Abs(d - c) < 64)).ToList();
                clicksTotal += clicks.Count;
                double pk = 0, sq = 0;
                foreach (float s in z) { pk = Math.Max(pk, Math.Abs(s)); sq += (double)s * s; }
                WriteWav(Path.Combine(dir, file), z);
                double band = BandShare(z, 5000, 10000);
                if (engine == 0) share[sourceName] = band;
                string vs = engine == 0 || !share.ContainsKey(sourceName) ? "" : $"{band - share[sourceName]:+0.0;-0.0} dB";
                log.AppendLine($"| {file} | {voicingName} | {(engine == 0 ? "Classic" : "Circuit")} | {sourceName} | {gainDb:0} dB | {20 * Math.Log10(pk):0.0} dBFS | {10 * Math.Log10(sq / z.Length):0.0} dBFS | {before:0.0} dBFS | {lg:+0.0;-0.0} dB | {clicks.Count}{(clicks.Count > 0 ? " at " + string.Join(", ", clicks.Take(6).Select(c => $"{c / (double)Rate:0.000} s")) : "")} | {band:0.0} dB | {vs} |");
            }
            var chords = ReadWav(Path.Combine(src, "01-rock-chords.wav"));
            var lead = ReadWav(Path.Combine(src, "02-rock-lead.wav"));
            Render("01-crunch-classic.wav", 2, "Crunch", 0, "01-rock-chords", chords, 20);
            Render("02-crunch-circuit.wav", 2, "Crunch", 1, "01-rock-chords", chords, 20);
            Render("03-high-gain-classic.wav", 5, "High gain", 0, "02-rock-lead", lead, 32);
            Render("04-high-gain-circuit.wav", 5, "High gain", 1, "02-rock-lead", lead, 32);
            Render("05-touch-response-crunch-circuit.wav", 2, "Crunch", 1, "one chord, soft to hard (own)", TouchSource(), 14);
            log.AppendLine();
            log.AppendLine($"Click detector, all files: {clicksTotal} new clicks.");
            File.WriteAllText(Path.Combine(dir, "README.md"), log.ToString());
            TestContext.Out.WriteLine(log.ToString());
            Assert.That(clicksTotal, Is.EqualTo(0));
        }
    }
}
