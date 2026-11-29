using System.Text;
using NeoBuzz.Chord;
using NeoBuzz.Dsp;
using NeoBuzz.Harmony;
using static NeoBuzz.MachineTests.HarmonyRig;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// The Neo Harmony listening pack (docs/specs/neo-harmony.md, HAR1): every factory preset on one sung line, 15 s, written as 16-bit 48 kHz stereo WAV files
    /// with a README (the peak and RMS of each file, the click detector's result). The line is the test singer (additive harmonic synthesis through vowel formants,
    /// vibrato, glides, noise-burst consonants), the first 3 s alone then the harmonies in, each file turned to a -3 dBFS peak; the Chords preset has a four-chord progression
    /// from Neo Chord (C, F, G, C) on its note input. The engine's latency is taken out (a host compensates it). Local only, never committed: run it by hand
    ///   NEO_HARMONY_PACK=/some/folder dotnet test NeoBuzz.MachineTests --filter "FullyQualifiedName~NeoHarmonyPack"
    /// </summary>
    [TestFixture]
    public class NeoHarmonyPack
    {
        const int Rate = 48000;
        const double Seconds = 15.0;
        static readonly int[] Degrees = { 0, 2, 4, 5, 4, 2, 0, 1, 2, 4, 7, 5, 4, 2, 4, 2, 1, 0, -1, 0, 2, 0 };

        static string Slug(string s) => new string(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Replace("--", "-").Trim('-');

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

        /// <summary>Each preset's comment from Presets.txt (what the preset does), found by walking up from the test folder.</summary>
        static Dictionary<string, string> Comments()
        {
            var map = new Dictionary<string, string>();
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Machines", "NeoHarmony", "Presets.txt"))) dir = Path.GetDirectoryName(dir);
            if (dir == null) return map;
            string name = null;
            foreach (var line in File.ReadAllLines(Path.Combine(dir, "Machines", "NeoHarmony", "Presets.txt")))
            {
                if (line.StartsWith("preset \"")) name = line.Substring(8).TrimEnd('"');
                else if (name != null && line.StartsWith("comment \"")) map[name] = line.Substring(9).TrimEnd('"');
            }
            return map;
        }

        static double PeakDb(float[] a, float[] b, int from)
        {
            double pk = 1e-12;
            for (int i = from; i < a.Length; i++) pk = Math.Max(pk, Math.Max(Math.Abs(a[i]), Math.Abs(b[i])));
            return 20 * Math.Log10(pk);
        }

        static double RmsDb(float[] a, float[] b, int from)
        {
            double sq = 0;
            for (int i = from; i < a.Length; i++) sq += (double)a[i] * a[i] + (double)b[i] * b[i];
            return 10 * Math.Log10(sq / (2.0 * (a.Length - from)) + 1e-30);
        }

        /// <summary>Neo Chord's note events for a C, F, G, C progression, a chord per 3.75 s (Major Triads).</summary>
        static List<(long T, bool On, int Note, int Vel)> Progression()
        {
            var preset = PresetTests.AllPresets().First(p => p.Machine == "Neo Chord" && p.Preset == "Chords — Major Triads");
            var rig = new NeoChordTests.Rig(64, v => { foreach (var kv in preset.Values) if (kv.Key >= 0) v.Set(kv.Key, kv.Value); });
            int[] roots = { 48, 53, 55, 48 };
            for (int bar = 0; bar < 4; bar++)
            {
                rig.On((long)(bar * 3.75 * Rate), roots[bar], 100);
                rig.Off((long)((bar * 3.75 + 3.6) * Rate), roots[bar]);
            }
            rig.Run((long)(Seconds * Rate));
            return rig.Sent.Where(s => s.Ev.Kind == ChordEvent.On || s.Ev.Kind == ChordEvent.Off).Select(s => (s.T, s.Ev.Kind == ChordEvent.On, (int)s.Ev.Data1, (int)s.Ev.Data2)).ToList();
        }

        const double HarmoniesIn = 3.0;
        static readonly string[] Ordinal = { "unison", "second", "third", "fourth", "fifth", "sixth", "seventh", "octave" };

        /// <summary>A voice in plain words: "a third above", "an octave below", "the next chord tone above".</summary>
        static string Words(int step, int oct, bool chords)
        {
            string how;
            if (chords)
                how = step == 0 ? "the nearest chord tone" : $"the {(Math.Abs(step) == 1 ? "next" : Math.Abs(step) == 2 ? "second" : "third")} chord tone {(step > 0 ? "above" : "below")} the sung note";
            else
            {
                string name = Ordinal[Math.Min(7, Math.Abs(step))];
                string art = name == "octave" || name == "unison" ? "an " : "a ";
                how = step == 0 ? "the sung note" : art + name + (step > 0 ? " above" : " below");
            }
            return oct == 0 ? how : $"{how}, {(oct > 0 ? "+" : "-")}{Math.Abs(oct)} octave{(Math.Abs(oct) > 1 ? "s" : "")}";
        }

        [Test, Explicit("writes the listening pack: set NEO_HARMONY_PACK to an output folder")]
        public void WriteTheListeningPack()
        {
            string dir = Environment.GetEnvironmentVariable("NEO_HARMONY_PACK");
            if (string.IsNullOrEmpty(dir)) Assert.Inconclusive("set NEO_HARMONY_PACK");
            Directory.CreateDirectory(dir);
            var presets = PresetTests.AllPresets().Where(p => p.Machine == "Neo Harmony").ToList();
            Assert.That(presets.Count, Is.EqualTo(8));
            var comments = Comments();
            var chordEvents = Progression();
            string[] chordNames = { "C major (C E G)", "F major (F A C)", "G major (G B D)", "C major (C E G)" };

            var log = new StringBuilder();
            log.AppendLine("# Neo Harmony listening pack (HAR1)").AppendLine();
            log.AppendLine("Source: one sung line (our own test singer: additive harmonic synthesis through vowel formants, vibrato 35 cents, glides, noise-burst consonants),");
            log.AppendLine($"{Seconds:0} s, in each preset's own key and scale. Every file: 48 kHz, 16-bit, stereo WAV, the engine's latency taken out (a host compensates it).");
            log.AppendLine($"**How each take runs:** the first {HarmoniesIn:0} s are the sung line alone (Neo Harmony's Amount at 0 %, which is the input unchanged); at {HarmoniesIn:0.0} s Amount goes to the preset's own value and the harmonies come in");
            log.AppendLine("(in the Falling preset the lead goes away at that moment, because its Dry level is Off: harmonies only). **Level:** every file is turned to a -3 dBFS peak as a whole (one gain per file, so the");
            log.AppendLine("sung line alone is quieter than -3 dBFS where the harmonies add to it). The Chords preset has a four-chord progression from Neo Chord (Major Triads: C, F, G, C, 3.75 s each) on its note input, and a");
            log.AppendLine("sung line of long notes held across the changes, so you hear the voices move when each chord lands. Time maps are below and in timeline.json (a list per file of { t, what }).");
            log.AppendLine("Click detector (second difference against its local mean) on both channels of every file; the dry line has 0 clicks.").AppendLine();
            log.AppendLine("| File | Preset | What to listen for | Peak | RMS | Clicks |");
            log.AppendLine("|---|---|---|---|---|---|");
            var maps = new StringBuilder();
            var timelines = new Dictionary<string, List<Dictionary<string, object>>>();
            int index = 0, clicksTotal = 0;
            foreach (var p in presets)
            {
                var v = new ParamValues(NeoBuzz.Harmony.Params.Table);
                foreach (var kv in p.Values) if (kv.Key >= 0) v.Set(kv.Key, kv.Value);
                int key = v[Idx("Key")], scale = v[Idx("Scale")];
                bool chords = v[Idx("Mode")] == 1;
                SungNote[] notes;
                if (chords)
                {
                    // Long notes (C major), three of them spanning a chord change at 3.75, 7.5 and 11.25 s.
                    double[][] n = { new[] { 0.1, 1.6, 64 }, new[] { 1.85, 1.35, 67 }, new[] { 3.3, 1.9, 64 }, new[] { 5.4, 1.5, 65 }, new[] { 7.0, 1.9, 67 }, new[] { 9.1, 1.5, 64 }, new[] { 10.7, 1.9, 62 }, new[] { 12.8, 2.0, 64 } };
                    notes = n.Select((a, k) => new SungNote(a[0], a[1], a[2], (k % 5) / 4.0)).ToArray();
                }
                else notes = HarmonySinger.Melody(key, scale, 60, 0.62, 0.04, Degrees);
                SungLine line = null; int dryClicks = 0;
                for (ulong seed = 3; seed < 20; seed++)   // a source with no click of its own (the singer's noise bursts are random)
                {
                    line = HarmonySinger.Sing(notes, 35, Seconds, seed);
                    dryClicks = ClickDetector.Find(line.X).Count;
                    if (dryClicks == 0) break;
                }
                var x = line.X;

                int amount = v[Idx("Amount")], ev = 0;
                var r = Run(x, v, 64, (b, e) =>
                {
                    long at = (long)b * 64;
                    v.Set(Idx("Amount"), at < HarmoniesIn * Rate ? 0 : amount);      // the line alone, then the harmonies
                    if (!chords) return;
                    while (ev < chordEvents.Count && chordEvents[ev].T < at + 64)
                    {
                        e.MidiNote(0, chordEvents[ev].Note, chordEvents[ev].On ? Math.Max(1, chordEvents[ev].Vel) : 0);
                        ev++;
                    }
                });
                int lat = r.Latency;
                int len = x.Length - lat;
                var ol = new float[len]; var or = new float[len];
                Array.Copy(r.L, lat, ol, 0, len); Array.Copy(r.R, lat, or, 0, len);
                // -3 dBFS peak, one gain per file
                double pre = Math.Pow(10, PeakDb(ol, or, 0) / 20);
                float gain = (float)(Math.Pow(10, -3.0 / 20) / pre);
                for (int i = 0; i < len; i++) { ol[i] *= gain; or[i] *= gain; }
                int clicks = ClickDetector.Find(ol).Count + ClickDetector.Find(or).Count;
                Assert.That(ol.All(float.IsFinite) && or.All(float.IsFinite), Is.True, p.Preset);
                double pk = PeakDb(ol, or, 0), rms = RmsDb(ol, or, 0);
                string file = $"{++index:00}-{Slug(p.Preset)}.wav";
                WriteWav(Path.Combine(dir, file), ol, or);
                clicksTotal += clicks;

                var tl = new List<Dictionary<string, object>>();
                void At(double t, string what) => tl.Add(new Dictionary<string, object> { ["t"] = t, ["what"] = what });
                At(0.0, "the sung line alone, no harmonies (Amount at 0 %)");
                var parts = new List<string>();
                for (int k = 1; k <= 4; k++)
                    if (v[Idx($"V{k}On")] == 1) parts.Add($"voice {k}: " + Words(v[Idx($"V{k}Step")] - 7, v[Idx($"V{k}Oct")] - 2, chords));
                string lead = v[Idx("DryLevel")] == 0 ? "; the sung line itself goes away (Dry level Off): harmonies only" : "";
                At(HarmoniesIn, "harmonies in: " + string.Join("; ", parts) + lead);
                if (chords)
                {
                    for (int c = 0; c < 4; c++)
                        At(c * 3.75, c == 0 ? $"the note input holds {chordNames[0]} (the voices take its tones once they are in, at 3 s)" : $"chord change on the note input to {chordNames[c]}: the voices move to its tones");
                    tl.Sort((a, b2) => ((double)a["t"]).CompareTo((double)b2["t"]));
                }
                timelines[file] = tl;
                maps.AppendLine($"### {file}").AppendLine();
                foreach (var e in tl) maps.AppendLine($"- {(double)e["t"]:0.00} s: {e["what"]}");
                maps.AppendLine();

                TestContext.Out.WriteLine($"{file}: peak {pk:0.0} dBFS, RMS {rms:0.0} dBFS, {clicks} clicks (dry {dryClicks})");
                log.AppendLine($"| {file} | {p.Preset} | {(comments.TryGetValue(p.Preset, out var c2) ? c2 : "")} | {pk:0.0} dBFS | {rms:0.0} dBFS | {clicks} |");
            }
            log.AppendLine().AppendLine($"Clicks over the eight files: {clicksTotal}.").AppendLine();
            log.AppendLine("## Time maps").AppendLine().Append(maps);
            File.WriteAllText(Path.Combine(dir, "README.md"), log.ToString());
            File.WriteAllText(Path.Combine(dir, "timeline.json"), System.Text.Json.JsonSerializer.Serialize(timelines, new System.Text.Json.JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            Assert.That(clicksTotal, Is.EqualTo(0), "no click in any file");
        }
    }
}
