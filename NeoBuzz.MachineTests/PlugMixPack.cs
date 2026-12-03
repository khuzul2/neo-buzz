using System.Text;
using Buzz.MachineInterface;
using NeoBuzz.Analysis;
using NeoBuzz.Plug;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// The Neo Plug FX Mix listening pack (UX52): the plug-in path at Mix 0, 50 and 100 % on two of the shared test signals (the drum loop and
    /// the mixed loop), 48 kHz 16-bit stereo WAV, with a README. The plug-in is a fake that reports 2047 samples of latency and muffles its input
    /// (two one-pole low-passes at 700 Hz), so a dry that was not aligned would comb audibly at 50 %. Files of one source are matched by
    /// integrated loudness (BS.1770-4, within 0.1 LU), then one common gain puts the highest peak at -3 dBFS. Local only, never committed:
    ///   NEO_PLUG_MIX_PACK=/some/folder dotnet test NeoBuzz.MachineTests --filter "FullyQualifiedName~PlugMixPack"
    /// </summary>
    [TestFixture]
    public class PlugMixPack
    {
        const int Rate = Measure.Rate;
        const int Latency = 2047;
        const double Seconds = 8;

        sealed class Muffler
        {
            readonly Sample[] ring = new Sample[1 << 13];
            int pos;
            float aL, aR, bL, bR;
            readonly float k = 1f - (float)Math.Exp(-2 * Math.PI * 700 / Rate);
            public void Process(Sample[] input, Sample[] output, int n)
            {
                for (int i = 0; i < n; i++)
                {
                    pos = (pos + 1) & (ring.Length - 1);
                    ring[pos] = input[i];
                    var d = ring[(pos - Latency) & (ring.Length - 1)];
                    aL += k * (d.L - aL); aR += k * (d.R - aR);
                    bL += k * (aL - bL); bR += k * (aR - bR);
                    output[i] = new Sample { L = bL, R = bR };
                }
            }
        }

        static (float[] L, float[] R) Render(float[] mono, int mixRaw)
        {
            var stage = new PlugMixStage();
            var plug = new Muffler();
            int n = mono.Length;
            var oL = new float[n];
            var oR = new float[n];
            var inp = new Sample[256];
            var outp = new Sample[256];
            for (int at = 0; at < n; at += 256)
            {
                int m = Math.Min(256, n - at);
                for (int i = 0; i < m; i++) inp[i] = new Sample { L = mono[at + i] * 32768f, R = mono[at + i] * 32768f };
                stage.Keep(inp, m);
                plug.Process(inp, outp, m);
                stage.Apply(outp, m, Latency, mixRaw, Rate);
                for (int i = 0; i < m; i++) { oL[at + i] = outp[i].L / 32768f; oR[at + i] = outp[i].R / 32768f; }
            }
            return (oL, oR);
        }

        static void WriteWav(string path, float[] l, float[] r)
        {
            using var f = File.Create(path);
            using var w = new BinaryWriter(f);
            int n = l.Length, bytes = n * 4;
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + bytes); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(Rate); w.Write(Rate * 4); w.Write((short)4); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(bytes);
            for (int i = 0; i < n; i++)
            {
                w.Write((short)Math.Clamp((int)Math.Round(l[i] * 32767.0), -32768, 32767));
                w.Write((short)Math.Clamp((int)Math.Round(r[i] * 32767.0), -32768, 32767));
            }
        }

        static double Lufs(float[] l, float[] r)
        {
            var m = new LoudnessMeter(Rate);
            m.Process(l, r, 0, l.Length);
            return m.Integrated;
        }

        static float[] Repeat(float[] x, double seconds)
        {
            var y = new float[(int)(Rate * seconds)];
            for (int i = 0; i < y.Length; i++) y[i] = x[i % x.Length];
            return y;
        }

        [Test, Explicit("writes the listening pack: set NEO_PLUG_MIX_PACK to an output folder")]
        public void WriteTheListeningPack()
        {
            string dir = Environment.GetEnvironmentVariable("NEO_PLUG_MIX_PACK");
            if (string.IsNullOrEmpty(dir)) Assert.Ignore("NEO_PLUG_MIX_PACK is not set");
            Directory.CreateDirectory(dir);
            var drums = FxGoldenTests.DrumLoop(Rate, 2);
            var chord = FxGoldenTests.Chord(Rate, 2);
            var mixedLoop = drums.Zip(chord, (d, c) => d * 0.8f + c * 0.6f).ToArray();
            var sources = new[] { ("drums", Repeat(drums, Seconds)), ("mixed-loop", Repeat(mixedLoop, Seconds)) };
            var log = new StringBuilder();
            log.AppendLine("# Neo Plug FX: Mix 0, 50 and 100 % (UX52)");
            log.AppendLine();
            log.AppendLine($"The plug-in path with a fake plug-in that reports {Latency} samples of latency ({Latency * 1000.0 / Rate:0.0} ms at 48 kHz) and muffles what it hosts (two low-passes at 700 Hz). 8 s each, 48 kHz 16-bit stereo. Rendered with the machine's own Mix stage.");
            log.AppendLine("Loudness matched per source: integrated loudness (ITU-R BS.1770-4) equal within 0.1 LU, then one common gain, highest peak -3 dBFS.");
            log.AppendLine();
            log.AppendLine("What to hear: 100 % is the muffled plug-in only. 0 % is the clean input (late by the latency, so a start 43 ms later). 50 % is the two together, clean attack over a muffled body, and it must sound like a blend, never hollow or phasey (a comb would mean the dry is not aligned with the plug-in).");
            log.AppendLine();
            log.AppendLine("| File | Source | Mix | Peak | Integrated | Gain applied | New clicks |");
            log.AppendLine("|---|---|---|---|---|---|---|");
            int total = 0;
            foreach (var (name, src) in sources)
            {
                var rend = new[] { 0, 500, 1000 }.Select(m => (Mix: m, Out: Render(src, m))).ToList();
                double target = rend.Average(r => Lufs(r.Out.L, r.Out.R));
                var gains = rend.Select(r => (float)Math.Pow(10, (target - Lufs(r.Out.L, r.Out.R)) / 20)).ToList();
                float peak = 0;
                for (int k = 0; k < rend.Count; k++)
                    for (int i = 0; i < src.Length; i++) peak = Math.Max(peak, Math.Max(Math.Abs(rend[k].Out.L[i]), Math.Abs(rend[k].Out.R[i])) * gains[k]);
                float common = (float)Math.Pow(10, -3.0 / 20) / peak;
                for (int k = 0; k < rend.Count; k++)
                {
                    var (mix, o) = rend[k];
                    float g = gains[k] * common;
                    for (int i = 0; i < src.Length; i++) { o.L[i] *= g; o.R[i] *= g; }
                    // The drum loop has hard transients of its own (the detector reads them as clicks): count only the clicks that are not in the
                    // source itself, delayed by the latency and at the same gain.
                    var own = new float[src.Length];
                    for (int i = Latency; i < own.Length; i++) own[i] = src[i - Latency] * g;
                    var ownClicks = ClickDetector.Find(own);
                    var all = ClickDetector.Find(o.L);
                    int clicks = all.Count(c => !ownClicks.Any(q => Math.Abs(q - c) <= 96));
                    total += clicks;
                    double pk = 0;
                    for (int i = 0; i < src.Length; i++) pk = Math.Max(pk, Math.Max(Math.Abs(o.L[i]), Math.Abs(o.R[i])));
                    string file = $"{name}-mix-{mix / 10:000}.wav";
                    WriteWav(Path.Combine(dir, file), o.L, o.R);
                    log.AppendLine($"| {file} | {name} | {mix / 10} % | {20 * Math.Log10(pk):0.0} dBFS | {Lufs(o.L, o.R):0.0} LUFS | {20 * Math.Log10(g):+0.0;-0.0} dB | {clicks} |");
                    TestContext.Out.WriteLine($"{file}: peak {20 * Math.Log10(pk):0.0} dBFS, {Lufs(o.L, o.R):0.0} LUFS, clicks {clicks}");
                }
            }
            log.AppendLine();
            log.AppendLine($"Click detector (second difference against its local mean; clicks the source has by itself do not count), all files: {total} new clicks.");
            File.WriteAllText(Path.Combine(dir, "README.md"), log.ToString());
            Assert.That(total, Is.EqualTo(0));
        }
    }
}
