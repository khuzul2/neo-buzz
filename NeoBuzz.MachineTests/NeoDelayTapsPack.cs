using System.Text;
using NeoBuzz.Dsp;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// The Neo Delay taps listening pack (EXT2, docs/specs/neo-delay.md): each "Taps — " preset on one four-bar drum loop (Neo Drums) with a short chord phrase
    /// (Neo Poly) under it at 120 BPM, played twice (8 bars, 16 s), written as 16-bit 48 kHz WAV files with a README. Local only, never committed: run it by hand
    /// with NEO_DELAY_TAPS_PACK set to the output folder.
    ///   NEO_DELAY_TAPS_PACK=/some/folder dotnet test NeoBuzz.MachineTests --filter "FullyQualifiedName~NeoDelayTapsPack"
    /// </summary>
    [TestFixture]
    public class NeoDelayTapsPack
    {
        const int Rate = Measure.Rate;
        const int Bars = 8;
        static readonly int Beat = Rate / 2;                                  // 120 BPM
        static readonly int StepSamples = Beat / 4;
        static readonly int Length = Beat * 4 * Bars;

        static ParamValues PresetValues(ParamDef[] table, string machine, string preset)
        {
            var found = PresetTests.AllPresets().First(p => p.Machine == machine && p.Preset == preset);
            var v = new ParamValues(table);
            foreach (var kv in found.Values) if (kv.Key >= 0) v.Set(kv.Key, kv.Value);
            return v;
        }

        static (float[] L, float[] R) Run(Action<float[], float[], int> process, Action<int> atBlock)
        {
            var ol = new float[Length];
            var or = new float[Length];
            var l = new float[256];
            var r = new float[256];
            for (int pos = 0; pos < Length; pos += 256)
            {
                atBlock(pos);
                int n = Math.Min(256, Length - pos);
                Array.Clear(l, 0, 256);
                Array.Clear(r, 0, 256);
                process(l, r, n);
                Array.Copy(l, 0, ol, pos, n);
                Array.Copy(r, 0, or, pos, n);
            }
            return (ol, or);
        }

        static (float[], float[]) Drums()
        {
            var e = new NeoBuzz.Drums.DrumsEngine(PresetValues(NeoBuzz.Drums.Params.Table, "Neo Drums", "Classic — Punchy Kit"));
            e.SetSampleRate(Rate);
            return Run((l, r, n) => e.Process(l, r, n), pos =>
            {
                for (int s = 0; s < Bars * 16; s++)
                {
                    int at = s * StepSamples;
                    if (at < pos || at >= pos + 256) continue;
                    int b = s % 16, bar = (s / 16) % 4;
                    if (b == 0 || b == 10 || b == 8 || (b == 13 && bar % 2 == 1)) e.NoteOn(0, 36, b == 0 ? 0.95f : 0.8f);
                    if (b == 4 || b == 12) e.NoteOn(1, 38, 0.9f);
                    if (b % 2 == 0) e.NoteOn(2, 42, b % 4 == 0 ? 0.8f : 0.5f);
                    if (b == 14) e.NoteOn(3, 46, 0.6f);
                }
            });
        }

        /// <summary>A short phrase (single notes, so the taps' echoes are heard apart): a pluck every half bar.</summary>
        static (float[], float[]) Phrase()
        {
            var e = new NeoBuzz.Poly.PolyEngine(PresetValues(NeoBuzz.Poly.Params.Table, "Neo Poly", "Pad — Warm Strings"));
            e.SetSampleRate(Rate);
            int[] notes = { 57, 60, 64, 60, 53, 57, 60, 57 };
            int half = Beat * 2;
            return Run((l, r, n) => e.Process(l, r, n), pos =>
            {
                for (int c = 0; c < Bars * 2; c++)
                {
                    if (c * half >= pos && c * half < pos + 256) e.NoteOn(0, notes[c % notes.Length], 0.75f);
                    int off = c * half + Beat / 2;
                    if (off >= pos && off < pos + 256) e.NoteOff(0);
                }
            });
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

        static Dictionary<string, string> Comments(string root)
        {
            var map = new Dictionary<string, string>();
            string name = null;
            foreach (var line in File.ReadAllLines(Path.Combine(root, "Machines", "NeoDelay", "Presets.txt")))
            {
                if (line.StartsWith("preset \"")) name = line.Substring(8).TrimEnd('"');
                else if (name != null && line.StartsWith("comment \"")) map[name] = line.Substring(9).TrimEnd('"');
            }
            return map;
        }

        static string Slug(string s) =>
            new string(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Replace("--", "-").Trim('-');

        [Test, Explicit("writes the listening pack: set NEO_DELAY_TAPS_PACK to an output folder")]
        public void WriteTheListeningPack()
        {
            string dir = Environment.GetEnvironmentVariable("NEO_DELAY_TAPS_PACK");
            if (string.IsNullOrEmpty(dir)) Assert.Inconclusive("set NEO_DELAY_TAPS_PACK");
            Directory.CreateDirectory(dir);
            string root = TestContext.CurrentContext.TestDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "Machines", "NeoDelay", "Presets.txt"))) root = Path.GetDirectoryName(root);
            var comments = root == null ? new Dictionary<string, string>() : Comments(root);

            var (dl, dr) = Drums();
            var (pl, pr) = Phrase();
            var l = new float[Length];
            var r = new float[Length];
            double peak = 1e-9;
            for (int i = 0; i < Length; i++)
            {
                l[i] = dl[i] + 0.6f * pl[i]; r[i] = dr[i] + 0.6f * pr[i];
                peak = Math.Max(peak, Math.Max(Math.Abs(l[i]), Math.Abs(r[i])));
            }
            float g = (float)(Math.Pow(10, -3.0 / 20) / peak);               // loud material: -3 dBFS peak, room for the echoes on top
            for (int i = 0; i < Length; i++) { l[i] *= g; r[i] *= g; }
            var srcClicksL = ClickDetector.Find(l);
            var srcClicksR = ClickDetector.Find(r);

            var log = new StringBuilder();
            log.AppendLine("# Neo Delay taps listening pack (EXT2, issue #191)");
            log.AppendLine();
            log.AppendLine("Source: a four-bar drum loop (Neo Drums, \"Classic — Punchy Kit\") with a plucked phrase (Neo Poly, \"Pad — Warm Strings\", one note every half bar) over it,");
            log.AppendLine($"120 BPM in 4/4, played twice ({Bars} bars, {Length / (double)Rate:0.0} s), at -3 dBFS peak before Neo Delay. Every file: 48 kHz, 16-bit, stereo WAV, the machine at one \"Taps — \" preset");
            log.AppendLine("(the song's tempo drives the synced taps). Click detector (second difference against its local mean) on every file: clicks the source itself does not have.");
            log.AppendLine();
            log.AppendLine("| File | Preset | Taps | What to listen for | Peak | RMS | Clicks |");
            log.AppendLine("|---|---|---|---|---|---|---|");
            int index = 0, clicksTotal = 0;
            foreach (var p in NeoDelayTapsTests.TapPresets().Where(p => p.Name.StartsWith("Taps — ")))
            {
                index++;
                var (ol, or) = NeoDelayTapsTests.RenderPreset(p, l, r);
                var clicks = ClickDetector.Find(ol).Where(c => !srcClicksL.Any(o => Math.Abs(o - c) <= 96))
                    .Union(ClickDetector.Find(or).Where(c => !srcClicksR.Any(o => Math.Abs(o - c) <= 96))).ToList();
                clicksTotal += clicks.Count;
                double pk = 0, sq = 0;
                for (int i = 0; i < Length; i++)
                {
                    pk = Math.Max(pk, Math.Max(Math.Abs(ol[i]), Math.Abs(or[i])));
                    sq += (double)ol[i] * ol[i] + (double)or[i] * or[i];
                }
                double rms = Math.Sqrt(sq / (2.0 * Length));
                string file = $"{index:00}-{Slug(p.Name)}.wav";
                WriteWav(Path.Combine(dir, file), ol, or);
                log.AppendLine($"| {file} | {p.Name} | {p.Taps.Count} | {comments.GetValueOrDefault(p.Name, "")} | {20 * Math.Log10(pk):0.0} dBFS | {20 * Math.Log10(rms):0.0} dBFS | {clicks.Count} |");
            }
            log.AppendLine();
            log.AppendLine($"Click detector, all files: {clicksTotal} clicks.");
            File.WriteAllText(Path.Combine(dir, "README.md"), log.ToString());
            Assert.That(clicksTotal, Is.EqualTo(0));
        }
    }
}
