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

        // The take: bars 0-3 isolated hits with room around them (a snare in bar 0, a short Neo Poly stab in bar 1, bars 2 and 3 for the tails), then bars 4-7 the drum loop with the phrase.
        const int LoopFrom = 4;
        static readonly int SnareAt = Beat / 4;                        // 0.125 s
        static readonly int StabAt = Beat * 4 + Beat / 4;              // 2.125 s: a bar later
        static readonly int StabLength = Beat / 2;
        static readonly int LoopStart = Beat * 4 * LoopFrom;           // 8 s

        static (float[], float[]) Drums()
        {
            var e = new NeoBuzz.Drums.DrumsEngine(PresetValues(NeoBuzz.Drums.Params.Table, "Neo Drums", "Classic — Punchy Kit"));
            e.SetSampleRate(Rate);
            return Run((l, r, n) => e.Process(l, r, n), pos =>
            {
                if (SnareAt >= pos && SnareAt < pos + 256) e.NoteOn(1, 38, 0.95f);
                for (int s = 0; s < (Bars - LoopFrom) * 16; s++)
                {
                    int at = LoopStart + s * StepSamples;
                    if (at < pos || at >= pos + 256) continue;
                    int b = s % 16, bar = (s / 16) % 4;
                    if (b == 0 || b == 10 || b == 8 || (b == 13 && bar % 2 == 1)) e.NoteOn(0, 36, b == 0 ? 0.95f : 0.8f);
                    if (b == 4 || b == 12) e.NoteOn(1, 38, 0.9f);
                    if (b % 2 == 0) e.NoteOn(2, 42, b % 4 == 0 ? 0.8f : 0.5f);
                    if (b == 14) e.NoteOn(3, 46, 0.6f);
                }
            });
        }

        /// <summary>Neo Poly: one short stab in bar 1, then a plucked phrase (a note every half bar) under the loop.</summary>
        static (float[], float[]) Phrase()
        {
            var e = new NeoBuzz.Poly.PolyEngine(PresetValues(NeoBuzz.Poly.Params.Table, "Neo Poly", "Pad — Warm Strings"));
            e.SetSampleRate(Rate);
            int[] notes = { 57, 60, 64, 60, 53, 57, 60, 57 };
            int half = Beat * 2;
            return Run((l, r, n) => e.Process(l, r, n), pos =>
            {
                if (StabAt >= pos && StabAt < pos + 256) e.NoteOn(0, 57, 0.8f);
                if (StabAt + StabLength >= pos && StabAt + StabLength < pos + 256) e.NoteOff(0);
                for (int c = 0; c < (Bars - LoopFrom) * 2; c++)
                {
                    int on = LoopStart + c * half;
                    if (on >= pos && on < pos + 256) e.NoteOn(0, notes[c % notes.Length], 0.75f);
                    int off = on + Beat / 2;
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
            for (int i = 0; i < Length; i++)
            {
                // the stab is level with the snare; the phrase sits under the loop
                float pg = i < LoopStart ? 0.9f : 0.6f;
                l[i] = dl[i] + pg * pl[i]; r[i] = dr[i] + pg * pr[i];
            }
            var srcClicksL = ClickDetector.Find(l);
            var srcClicksR = ClickDetector.Find(r);

            var log = new StringBuilder();
            var json = new StringBuilder("{\n");
            log.AppendLine("# Neo Delay taps listening pack (EXT2, issue #191)");
            log.AppendLine();
            log.AppendLine("Every file is 16 s at 120 BPM (a bar is 2 s), 48 kHz, 16-bit, stereo WAV, the machine at one \"Taps — \" preset, **levelled to a -3 dBFS peak** (the file, after Neo Delay). Same take in every file:");
            log.AppendLine();
            log.AppendLine("| Time | What plays |");
            log.AppendLine("|---|---|");
            log.AppendLine($"| 0.0 - 8.0 s (bars 1-4) | **Isolated hits with space around them**, so each tap's echo is heard on its own, with its time and pan: a single snare (Neo Drums) at {SnareAt / (double)Rate:0.000} s, then a short stab (Neo Poly, A3, {StabLength / (double)Rate:0.00} s) a bar later at {StabAt / (double)Rate:0.000} s; bars 3 and 4 are left empty for the tails. |");
            log.AppendLine($"| 8.0 - 16.0 s (bars 5-8) | The same preset on a **drum loop** (Neo Drums, \"Classic — Punchy Kit\") with a plucked phrase (Neo Poly, \"Pad — Warm Strings\", a note every half bar). |");
            log.AppendLine();
            log.AppendLine("`timeline.json` lists, for each file, what to listen for and when (seconds from the start). The taps' times below are at 120 BPM; pan and level are the tap's own settings (the main delay line adds its own echo and the stab and snare come through it too). Click detector (second difference against its local mean) on every file: clicks the source itself does not have.");
            log.AppendLine();
            log.AppendLine("| File | Preset | Taps | What to listen for | Peak | RMS | Clicks |");
            log.AppendLine("|---|---|---|---|---|---|---|");
            int index = 0, clicksTotal = 0;
            var presets = NeoDelayTapsTests.TapPresets().Where(p => p.Name.StartsWith("Taps — ")).ToList();
            foreach (var p in presets)
            {
                index++;
                var (ol, or) = NeoDelayTapsTests.RenderPreset(p, l, r);
                var clicks = ClickDetector.Find(ol).Where(c => !srcClicksL.Any(o => Math.Abs(o - c) <= 96))
                    .Union(ClickDetector.Find(or).Where(c => !srcClicksR.Any(o => Math.Abs(o - c) <= 96))).ToList();
                clicksTotal += clicks.Count;
                double pk0 = 1e-12;
                for (int i = 0; i < Length; i++) pk0 = Math.Max(pk0, Math.Max(Math.Abs(ol[i]), Math.Abs(or[i])));
                float g = (float)(Math.Pow(10, -3.0 / 20) / pk0);              // each file to a -3 dBFS peak
                double pk = 0, sq = 0;
                for (int i = 0; i < Length; i++)
                {
                    ol[i] *= g; or[i] *= g;
                    pk = Math.Max(pk, Math.Max(Math.Abs(ol[i]), Math.Abs(or[i])));
                    sq += (double)ol[i] * ol[i] + (double)or[i] * or[i];
                }
                double rms = Math.Sqrt(sq / (2.0 * Length));
                string file = $"{index:00}-{Slug(p.Name)}.wav";
                WriteWav(Path.Combine(dir, file), ol, or);
                log.AppendLine($"| {file} | {p.Name} | {p.Taps.Count} | {comments.GetValueOrDefault(p.Name, "")} | {20 * Math.Log10(pk):0.0} dBFS | {20 * Math.Log10(rms):0.0} dBFS | {clicks.Count} |");

                // The tap map: each tap's first echo of a hit, in time order.
                var map = new List<(double Ms, string Where, double Db, int Tap)>();
                for (int t = 0; t < p.Taps.Count; t++)
                {
                    var v = new ParamValues(NeoBuzz.Delay.Params.Taps);
                    foreach (var kv in p.Taps[t]) v.Set(kv.Key, kv.Value);
                    double ms = NeoBuzz.Delay.TapBank.Seconds(v, 120) * 1000;
                    double pan = v.Value(NeoBuzz.Delay.TapP.TapPan), db = v.Value(NeoBuzz.Delay.TapP.TapLevel);
                    map.Add((ms, pan < -0.2 ? "left" : pan > 0.2 ? "right" : "centre", db, t + 1));
                }
                map = map.OrderBy(m => m.Ms).ToList();
                string list = string.Join("; ", map.Select(m => $"tap {m.Tap} at +{m.Ms:0} ms ({m.Where}, {(double.IsNegativeInfinity(m.Db) ? "off" : m.Db.ToString("0") + " dB")})"));
                var events = new List<string>
                {
                    $"{{ \"t\": {SnareAt / (double)Rate:0.000}, \"what\": \"a single snare: hear the {p.Taps.Count} taps answer one by one, in time order: {list}\" }}",
                    $"{{ \"t\": {StabAt / (double)Rate:0.000}, \"what\": \"a short stab, a bar later: the same taps again, now on a held tone: {list}\" }}",
                    $"{{ \"t\": {Math.Min(LoopStart / (double)Rate - 0.5, StabAt / (double)Rate + map.Max(m => m.Ms) / 1000 + 0.3):0.000}, \"what\": \"after the last echo of the stab: silence, only the tails (a tap with feedback keeps repeating and fades; the others have stopped)\" }}",
                    $"{{ \"t\": {LoopStart / (double)Rate:0.000}, \"what\": \"the drum loop and the phrase start: the same preset on the full groove, the taps make a rhythm of their own with it\" }}",
                };
                json.AppendLine($"  \"{file}\": [");
                json.AppendLine("    " + string.Join(",\n    ", events));
                json.AppendLine("  ]" + (index < presets.Count ? "," : ""));
            }
            json.AppendLine("}");
            File.WriteAllText(Path.Combine(dir, "timeline.json"), json.ToString());
            log.AppendLine();
            log.AppendLine($"Click detector, all files: {clicksTotal} clicks.");
            File.WriteAllText(Path.Combine(dir, "README.md"), log.ToString());
            Assert.That(clicksTotal, Is.EqualTo(0));
        }
    }
}
