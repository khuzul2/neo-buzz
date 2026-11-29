#nullable disable
using System.Globalization;
using System.Text;
using NeoBuzz.Dsp;
using NeoBuzz.Groove;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// The Neo Groove listening pack (docs/specs/neo-groove.md, AGENTS.md section 5): seven of the eight factory presets on one straight line, 8 bars at 120 BPM (16 s), a Neo Drums
    /// hat and kick line and a Neo Poly chord stab line, each through its own Neo Groove at the preset's settings; the eighth, Backbeat Accent (velocity only), is heard in the gallery and the tests.
    /// An eighth file takes the groove from a wave: 7 s of a Neo Drums loop of our own with a strong swing (the source), then 8 s of the straight line through Neo Groove reading that loop.
    /// 48 kHz 16-bit WAV files and a README (what each holds, peak, RMS, the click detector), local only, never committed. The lookahead is the host's to compensate: every note of both
    /// lines leaves the machine at its own time, so the whole song is that late, as compensation would line it up.
    ///   NEO_GROOVE_PACK=/some/folder dotnet test NeoBuzz.MachineTests --filter "FullyQualifiedName~NeoGroovePack"
    /// </summary>
    [TestFixture]
    public class NeoGroovePack
    {
        const int Rate = 48000, Block = 64;
        const double Spb = 24000;                       // 120 BPM
        const int Step = 6000;                          // a sixteenth
        const int Bars = 8;
        static readonly int Length = (int)(Spb * 4 * Bars);

        sealed class Note { public long On, Off; public int Pitch, Vel; }

        static List<Note> Straight(bool drums)
        {
            var list = new List<Note>();
            for (int s = 0; s < Bars * 16; s++)
            {
                int b = s % 16;
                long at = (long)s * Step;
                if (drums)
                {
                    list.Add(new Note { On = at, Off = at + 1500, Pitch = 42, Vel = b % 4 == 0 ? 100 : 80 });                          // a hat on every sixteenth
                    if (b == 0 || b == 8 || b == 10) list.Add(new Note { On = at, Off = at + 3000, Pitch = 36, Vel = b == 0 ? 120 : 105 });   // the kick
                }
                else if (b == 0 || b == 6 || b == 10)                                                                                  // chord stabs
                    foreach (int p in new[] { 57, 60, 64, 67 }) list.Add(new Note { On = at, Off = at + 2800, Pitch = p, Vel = 100 });
            }
            return list;
        }

        /// <summary>The notes through a Neo Groove at the given values, blocks of 64: what it sends, as (absolute sample, kind, pitch, velocity).</summary>
        static List<(long T, int Kind, int Pitch, int Vel)> Through(List<Note> notes, Action<ParamValues> setup, GrooveTemplate stored)
        {
            var v = new ParamValues(Params.Table);
            setup?.Invoke(v);
            var e = new GrooveEngine(v);
            e.SetSampleRate(Rate);
            e.Stored = stored;
            e.SamplesPerBeat = Spb;
            e.Playing = true;
            var events = new List<(long T, bool On, int Pitch, int Vel)>();
            foreach (var n in notes) { events.Add((n.On, true, n.Pitch, n.Vel)); events.Add((n.Off, false, n.Pitch, 0)); }
            var sorted = events.Select((x, i) => (x, i)).OrderBy(z => z.x.T).ThenBy(z => z.i).Select(z => z.x).ToList();
            var sent = new List<(long, int, int, int)>();
            int next = 0;
            for (long pos = 0; pos < Length + 48000; pos += Block)
            {
                e.Beat = pos / Spb;
                while (next < sorted.Count && sorted[next].T < pos + Block)
                {
                    var x = sorted[next++];
                    e.Input(new GrooveEvent { Offset = (int)(x.T - pos), Kind = x.On ? GrooveEvent.On : GrooveEvent.Off, Data1 = (byte)x.Pitch, Data2 = x.Vel });
                }
                foreach (var o in e.Process(Block)) sent.Add((pos + o.Offset, o.Kind, o.Data1, o.Data2));
            }
            return sent;
        }

        static Dictionary<int, int> PresetValuesOf(string machine, string preset) =>
            PresetTests.AllPresets().First(p => p.Machine == machine && p.Preset == preset).Values.Where(kv => kv.Key >= 0).ToDictionary(kv => kv.Key, kv => kv.Value);

        static ParamValues Values(ParamDef[] table, Dictionary<int, int> raw)
        {
            var v = new ParamValues(table);
            foreach (var kv in raw) v.Set(kv.Key, kv.Value);
            return v;
        }

        /// <summary>The kit's hat and kick, sample-accurate: the audio runs between the events.</summary>
        static (float[], float[]) RenderDrums(List<(long T, int Kind, int Pitch, int Vel)> sent, int length = -1)
        {
            if (length < 0) length = Length + 24000;
            var e = new NeoBuzz.Drums.DrumsEngine(Values(NeoBuzz.Drums.Params.Table, PresetValuesOf("Neo Drums", "Classic — Punchy Kit")));
            e.SetSampleRate(Rate);
            return Render(sent, length, (k, p, vel) => e.NoteOn(p == 36 ? 0 : p == 38 ? 1 : p == 42 ? 2 : 3, p, vel / 127f), null, (l, r, n) => e.Process(l, r, n));
        }

        static (float[], float[]) RenderChords(List<(long T, int Kind, int Pitch, int Vel)> sent, int length = -1)
        {
            if (length < 0) length = Length + 24000;
            var e = new NeoBuzz.Poly.PolyEngine(Values(NeoBuzz.Poly.Params.Table, PresetValuesOf("Neo Poly", "Keys — Chord Stab Bright")));
            e.SetSampleRate(Rate);
            var keyOf = new Dictionary<int, int>();
            int nextKey = 0;
            return Render(sent, length, (k, p, vel) => { int key = nextKey++ % 8; keyOf[p] = key; e.NoteOn(key, p, vel / 127f); }, p => { if (keyOf.TryGetValue(p, out int key)) e.NoteOff(key); }, (l, r, n) => e.Process(l, r, n));
        }

        static (float[], float[]) Render(List<(long T, int Kind, int Pitch, int Vel)> sent, int length, Action<int, int, int> on, Action<int> off, Action<float[], float[], int> process)
        {
            var ol = new float[length];
            var or = new float[length];
            var l = new float[Block];
            var r = new float[Block];
            int next = 0;
            var ev = sent.OrderBy(s => s.T).ToList();
            for (int pos = 0; pos < length; pos += Block)
            {
                int done = 0;
                int n = Math.Min(Block, length - pos);
                while (done < n)
                {
                    int cut = n;
                    while (next < ev.Count && ev[next].T < pos + cut)
                    {
                        int at = (int)Math.Max(0, ev[next].T - pos);
                        if (at > done) { cut = at; break; }
                        var e = ev[next++];
                        if (e.Kind == GrooveEvent.On) on(0, e.Pitch, e.Vel); else off?.Invoke(e.Pitch);
                    }
                    int len = cut - done;
                    if (len > 0)
                    {
                        // Process writes at the start of its buffers: render the segment and copy it to its place.
                        Array.Clear(l, 0, Block); Array.Clear(r, 0, Block);
                        process(l, r, len);
                        Array.Copy(l, 0, ol, pos + done, len);
                        Array.Copy(r, 0, or, pos + done, len);
                        done += len;
                    }
                }
            }
            return (ol, or);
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

        static (float[] L, float[] R) Mix(int length, params (float[] L, float[] R, float Gain)[] parts)
        {
            var l = new float[length];
            var r = new float[length];
            foreach (var p in parts)
                for (int i = 0; i < length && i < p.L.Length; i++) { l[i] += p.Gain * p.L[i]; r[i] += p.Gain * p.R[i]; }
            double peak = 1e-9;
            for (int i = 0; i < length; i++) peak = Math.Max(peak, Math.Max(Math.Abs(l[i]), Math.Abs(r[i])));
            float g = (float)(Math.Pow(10, -3.0 / 20) / peak);              // -3 dBFS peak
            for (int i = 0; i < length; i++) { l[i] *= g; r[i] *= g; }
            return (l, r);
        }

        static (float[] L, float[] R) Song(Dictionary<int, int> grooveValues, GrooveTemplate stored = null)
        {
            Action<ParamValues> setup = v => { foreach (var kv in grooveValues) v.Set(kv.Key, kv.Value); };
            var dr = RenderDrums(Through(Straight(true), setup, stored));
            var ch = RenderChords(Through(Straight(false), setup, stored));
            return Mix(Length + 24000, (dr.Item1, dr.Item2, 1f), (ch.Item1, ch.Item2, 0.5f));
        }

        static string Slug(string s) => new string(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Replace("--", "-").Trim('-');

        static (double Peak, double Rms) Levels(float[] l, float[] r)
        {
            double pk = 1e-12, sq = 0;
            for (int i = 0; i < l.Length; i++) { pk = Math.Max(pk, Math.Max(Math.Abs(l[i]), Math.Abs(r[i]))); sq += (double)l[i] * l[i] + (double)r[i] * r[i]; }
            return (20 * Math.Log10(pk), 10 * Math.Log10(sq / (2.0 * l.Length) + 1e-30));
        }

        static float[] Mono(float[] l, float[] r) { var m = new float[l.Length]; for (int i = 0; i < m.Length; i++) m[i] = 0.5f * (l[i] + r[i]); return m; }

        [Test]
        public void EveryPresetRendersCleanAndAudible()
        {
            var presets = PresetTests.AllPresets().Where(p => p.Machine == "Neo Groove").ToList();
            Assert.That(presets.Count, Is.EqualTo(8));
            var straight = Song(new Dictionary<int, int> { [P.Groove] = 0, [P.Lookahead] = 0 });
            int baseline = ClickDetector.Find(Mono(straight.L, straight.R)).Count;
            foreach (var p in presets)
            {
                var (l, r) = Song(p.Values.Where(kv => kv.Key >= 0).ToDictionary(kv => kv.Key, kv => kv.Value));
                Assert.That(l.All(float.IsFinite) && r.All(float.IsFinite), Is.True, p.Preset);
                Assert.That(Levels(l, r).Peak, Is.GreaterThan(-12), p.Preset + " is audible");
                Assert.That(ClickDetector.Find(Mono(l, r)).Count, Is.LessThanOrEqualTo(baseline), p.Preset + ": clicks over the straight line's own");
            }
        }

        // ------------------------------------------------------------------------------------------------------------ the pack with a reference

        const long Bar = 96000;                         // a bar at 120 BPM, samples
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>A metronome on the grid, never through Neo Groove: a short click on every beat, the downbeat higher and louder (about -24 dBFS before the final levelling).</summary>
        static float[] Metronome(int length)
        {
            var m = new float[length];
            for (long beat = 0; beat * Spb < length; beat++)
            {
                bool down = beat % 4 == 0;
                double hz = down ? 1600 : 1000, amp = Math.Pow(10, (down ? -24.0 : -30.0) / 20);
                long at = (long)(beat * Spb);
                for (int i = 0; i < 2400 && at + i < length; i++)
                {
                    double env = Math.Exp(-i / 420.0) * Math.Min(1.0, i / 48.0);             // a millisecond of attack, no step at the start
                    m[at + i] += (float)(amp * env * Math.Sin(2 * Math.PI * hz * i / Rate));
                }
            }
            return m;
        }

        /// <summary>The lookahead taken off every event, as the host's compensation does: the line lands on the grid plus the groove's own shift.</summary>
        static List<(long T, int Kind, int Pitch, int Vel)> Compensated(List<(long T, int Kind, int Pitch, int Vel)> sent, int look) =>
            sent.Select(e => (Math.Max(0, e.T - look), e.Kind, e.Pitch, e.Vel)).ToList();

        static int LookaheadOf(Dictionary<int, int> values) { var v = new ParamValues(Params.Table); foreach (var kv in values) v.Set(kv.Key, kv.Value); return (int)Math.Floor(v.Value(P.Lookahead) * Rate / 1000.0 + 0.5); }

        /// <summary>The song's notes through Neo Groove, the first bars at <paramref name="first"/> and the rest at <paramref name="second"/>, the change on the bar line; then rendered, with the metronome, levelled to -3 dBFS.</summary>
        static (float[] L, float[] R) Take(Dictionary<int, int> first, Dictionary<int, int> second, long splitBar, int length, GrooveTemplate stored = null)
        {
            var drums = Straight(true); var chords = Straight(false);
            long cut = splitBar * Bar;
            List<(long T, int Kind, int Pitch, int Vel)> Line(List<Note> notes)
            {
                var sent = new List<(long T, int Kind, int Pitch, int Vel)>();
                foreach (var (values, range) in new[] { (first, notes.Where(n => n.On < cut).ToList()), (second, notes.Where(n => n.On >= cut).ToList()) })
                    sent.AddRange(Compensated(Through(range, v => { foreach (var kv in values) v.Set(kv.Key, kv.Value); }, stored), LookaheadOf(values)));
                return sent;
            }
            var dr = RenderDrums(Line(drums), length);
            var ch = RenderChords(Line(chords), length);
            return Levelled(length, Metronome(length), (dr.Item1, dr.Item2, 1f), (ch.Item1, ch.Item2, 0.5f));
        }

        /// <summary>The parts mixed and levelled to -3 dBFS, then the metronome added (its own level, never levelled with the song) and the sum brought back to a -3 dBFS peak.</summary>
        static (float[] L, float[] R) Levelled(int length, float[] click, params (float[] L, float[] R, float Gain)[] parts)
        {
            var (l, r) = Mix(length, parts);
            for (int i = 0; i < length; i++) { l[i] += click[i]; r[i] += click[i]; }
            double peak = 1e-9;
            for (int i = 0; i < length; i++) peak = Math.Max(peak, Math.Max(Math.Abs(l[i]), Math.Abs(r[i])));
            float g = (float)(Math.Pow(10, -3.0 / 20) / peak);
            for (int i = 0; i < length; i++) { l[i] *= g; r[i] *= g; }
            return (l, r);
        }

        [Test, Explicit("writes the local listening pack: set NEO_GROOVE_PACK to an output folder")]
        public void WritePack()
        {
            string dir = Environment.GetEnvironmentVariable("NEO_GROOVE_PACK");
            Assert.That(dir, Is.Not.Null.And.Not.Empty, "NEO_GROOVE_PACK names the folder");
            Directory.CreateDirectory(dir);
            var presets = PresetTests.AllPresets().Where(p => p.Machine == "Neo Groove" && p.Preset != "Accent — Backbeat Accent").ToList();
            Assert.That(presets.Count, Is.EqualTo(7));
            var comments = new Dictionary<string, string>();
            string root = TestContext.CurrentContext.TestDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "Machines", "NeoGroove", "Presets.txt"))) root = Path.GetDirectoryName(root);
            string name = null;
            foreach (var line in File.ReadAllLines(Path.Combine(root, "Machines", "NeoGroove", "Presets.txt")))
            {
                if (line.StartsWith("preset \"")) name = line.Substring(8).TrimEnd('"');
                else if (name != null && line.StartsWith("comment \"")) comments[name] = line.Substring(9).TrimEnd('"');
            }
            int tail = 24000, length = Length + tail;
            var timeline = new SortedDictionary<string, List<(double T, string What)>>();
            var log = new StringBuilder();
            log.AppendLine("Neo Groove listening pack (GRV1, issue #205), with a reference");
            log.AppendLine();
            log.AppendLine("Eight files, 48 kHz 16-bit stereo WAV, 120 BPM (a bar is 2.0 s), every file levelled to a -3 dBFS peak. A quiet metronome plays through every file on the grid: a click on every beat, the downbeat higher and louder (about -24 dBFS; the other beats -30). It goes into the output only, never through Neo Groove, so it is the fixed grid that the groove is heard against.");
            log.AppendLine();
            log.AppendLine("Files 01 to 07: a straight Neo Drums line (a closed hat on every sixteenth, the kick on beat 1, beat 3 and the sixteenth after it, the Classic - Punchy Kit preset) and a straight Neo Poly stab line (an Am chord with a G on top on the first, the seventh and the eleventh sixteenth of each bar), each through its own Neo Groove. Bars 1 to 4 (0 to 8 s) play the line straight: the preset's settings with Timing 0 % and Velocity 0 %. Bars 5 to 8 (8 to 16 s) play the preset. The change lands on the bar line at 8.0 s. Then a tail to 16.5 s. The Lookahead is compensated as in a song (the lines are put on the grid by the host's compensation), so the straight half lines up with the metronome and the preset half is heard against it.");
            log.AppendLine("The eighth preset, Accent - Backbeat Accent, changes only velocities and is heard in the gallery and the tests, not here.");
            log.AppendLine();
            log.AppendLine("File 08 (about 18 s): 0 to 6 s (bars 1 to 3) the swung source loop, a Neo Drums loop of our own with a strong swing (the offbeat sixteenths a fifth of a step late, accents); 6 to 10 s (bars 4 and 5) the straight line; 10 to 18 s (bars 6 to 9) the straight line through Neo Groove reading the groove from the source loop (Source Wave, 1/16, 2 bars, Timing 100 %, Velocity 100 %). Changes land on the bar line. The metronome plays throughout.");
            log.AppendLine();
            log.AppendLine("Click detector (second difference against its local mean, as the other packs) on every file, against a reference built the same way (the straight line with the metronome): 0 new clicks is the gate.");
            log.AppendLine();
            var refValues = new Dictionary<int, int> { [P.Groove] = 0, [P.Lookahead] = 0 };
            var refTake = Take(refValues, refValues, 4, length);
            int baseline = ClickDetector.Find(Mono(refTake.L, refTake.R)).Count;
            log.AppendLine($"Reference (the straight line, Neo Groove on Straight, with the metronome): {baseline} clicks (the kit's own).");
            log.AppendLine();
            log.AppendLine("| File | Preset | Time map | Peak | RMS | Clicks |");
            log.AppendLine("|---|---|---|---|---|---|");
            int index = 0;
            foreach (var p in presets)
            {
                index++;
                var preset = p.Values.Where(kv => kv.Key >= 0).ToDictionary(kv => kv.Key, kv => kv.Value);
                var plain = new Dictionary<int, int>(preset) { [P.Timing] = 0, [P.Velocity] = 0 };
                var (l, r) = Take(plain, preset, 4, length);
                string file = $"{index:00}-{Slug(p.Preset)}.wav";
                WriteWav(Path.Combine(dir, file), l, r);
                var (pk, rms) = Levels(l, r);
                int clicks = ClickDetector.Find(Mono(l, r)).Count;
                Assert.That(clicks, Is.LessThanOrEqualTo(baseline), file + ": new clicks");
                string what = comments.GetValueOrDefault(p.Preset, "");
                timeline[file] = new List<(double, string)>
                {
                    (0.0, "Bars 1 to 4: the line straight, on the metronome's grid. Listen to where the hats and the kick sit against the clicks."),
                    (2.0, "Bar 2, the same straight line."),
                    (4.0, "Bar 3, the same straight line."),
                    (6.0, "Bar 4, the last bar of the straight line."),
                    (8.0, "Bar 5: the change. The preset " + p.Preset + " now plays: " + what),
                    (16.0, "The line's last notes ring out."),
                };
                log.AppendLine(string.Format(Inv, "| {0} | {1} | 0-8 s straight, 8-16 s the preset (the change on the bar line at 8.0 s) | {2:0.0} dBFS | {3:0.0} dBFS | {4} |", file, p.Preset, pk, rms, clicks));
            }

            // The eighth file: the groove from a wave, 3 + 2 + 4 bars (18 s) with the metronome.
            index++;
            var loop = SourceLoop(out int loopLen);
            var template = GrooveAnalysis.FromLoop(loop, loopLen, Rate, 1, 0, 1, out string why);       // 2 bars, 1/16
            Assert.That(template, Is.Not.Null, why);
            int len8 = (int)(9 * Bar) + 12000;
            var wave = new Dictionary<int, int> { [P.Source] = 1, [P.Grid] = 1, [P.Feel] = 0, [P.Bars] = 1, [P.Timing] = 100, [P.Velocity] = 100, [P.Lookahead] = 20, [P.LengthMode] = 0 };
            var plainLine = new Dictionary<int, int> { [P.Groove] = 0, [P.Lookahead] = 0 };
            var drumNotes = new List<Note>();
            for (int bar = 3; bar < 9; bar++)
                for (int s = 0; s < 16; s++)
                {
                    long at = bar * Bar + (long)s * Step;
                    drumNotes.Add(new Note { On = at, Off = at + 1500, Pitch = 42, Vel = s % 4 == 0 ? 100 : 80 });
                    if (s == 0 || s == 8 || s == 10) drumNotes.Add(new Note { On = at, Off = at + 3000, Pitch = 36, Vel = s == 0 ? 120 : 105 });
                }
            var sent8 = new List<(long T, int Kind, int Pitch, int Vel)>();
            sent8.AddRange(Compensated(Through(drumNotes.Where(n => n.On < 5 * Bar).ToList(), v => { foreach (var kv in plainLine) v.Set(kv.Key, kv.Value); }, null), 0));
            sent8.AddRange(Compensated(Through(drumNotes.Where(n => n.On >= 5 * Bar).ToList(), v => { foreach (var kv in wave) v.Set(kv.Key, kv.Value); }, template), LookaheadOf(wave)));
            var line8 = RenderDrums(sent8, len8);
            var src = new float[len8];
            for (int i = 0; i < 3 * Bar; i++) src[i] = loop[i % loopLen] * 0.9f;
            var (fl, fr) = Levelled(len8, Metronome(len8), (src, src, 1f), (line8.Item1, line8.Item2, 1f));
            string fromWave = $"{index:00}-groove-from-a-wave.wav";
            WriteWav(Path.Combine(dir, fromWave), fl, fr);
            var (wp, wr) = Levels(fl, fr);
            int wc = ClickDetector.Find(Mono(fl, fr)).Count;
            var plainRef = Levelled(len8, Metronome(len8), (src, src, 1f), (RenderDrums(Compensated(Through(drumNotes, v => { foreach (var kv in plainLine) v.Set(kv.Key, kv.Value); }, null), 0), len8).Item1, RenderDrums(Compensated(Through(drumNotes, v => { foreach (var kv in plainLine) v.Set(kv.Key, kv.Value); }, null), 0), len8).Item2, 1f));
            int wbase = ClickDetector.Find(Mono(plainRef.L, plainRef.R)).Count;
            Assert.That(wc, Is.LessThanOrEqualTo(wbase), fromWave + ": new clicks");
            timeline[fromWave] = new List<(double, string)>
            {
                (0.0, "Bars 1 to 3: the swung source loop, hats on every sixteenth with the offbeats late and accents, a kick. This is the groove that is taken from the wave."),
                (6.0, "Bars 4 and 5: the straight line, on the grid, no groove."),
                (10.0, "Bars 6 to 9: the same straight line through Neo Groove, which has read the groove from the source loop. It should swing and accent like the loop you heard first."),
                (18.0, "The last notes ring out."),
            };
            log.AppendLine(string.Format(Inv, "| {0} | (from a wave) | 0-6 s the swung source loop, 6-10 s the straight line, 10-18 s the line through the groove read from the loop | {1:0.0} dBFS | {2:0.0} dBFS | {3} |", fromWave, wp, wr, wc));
            log.AppendLine();
            log.AppendLine("The template taken from the loop (offset in % of a step, level in dB): " + string.Join(" ", Enumerable.Range(0, template.Steps).Select(i => string.Format(Inv, "{0:0}/{1:0.0}", template.Offset[i] / 100.0, template.Level[i] / 100.0))));
            var fullBandOnly = GrooveAnalysis.FromLoop(loop, loopLen, Rate, 1, 0, 1, out _, highBand: false);
            int Found(GrooveTemplate t) => Enumerable.Range(0, t.Steps).Count(i => Math.Abs(t.Offset[i] / 10000.0 * 6000 - ((i & 1) == 1 ? 0.2 * 6000 : 0)) <= 96 && ((i & 1) == 0 || t.Offset[i] != 0));
            log.AppendLine();
            log.AppendLine(string.Format(Inv, "Steps found within 2 ms of their known offset: {0} of {1} (the full band alone found {2} of {1}: the hats right after a kick, steps 1, 9 and 11 of each bar, were hidden by the kick and now are found in the band above 5 kHz).", Found(template), template.Steps, Found(fullBandOnly)));
            File.WriteAllText(Path.Combine(dir, "README.md"), log.ToString());

            // timeline.json: per file a list of { "t": seconds, "what": "..." }
            var json = new StringBuilder();
            json.AppendLine("{");
            int fi = 0;
            foreach (var kv in timeline)
            {
                json.Append("  ").Append(JsonStr(kv.Key)).AppendLine(": [");
                for (int k = 0; k < kv.Value.Count; k++)
                    json.Append("    { \"t\": ").Append(kv.Value[k].T.ToString("0.0", Inv)).Append(", \"what\": ").Append(JsonStr(kv.Value[k].What)).AppendLine(k + 1 < kv.Value.Count ? " }," : " }");
                json.Append("  ]").AppendLine(++fi < timeline.Count ? "," : "");
            }
            json.AppendLine("}");
            File.WriteAllText(Path.Combine(dir, "timeline.json"), json.ToString());
        }

        static string JsonStr(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

        /// <summary>7 s of Neo Drums of our own with a strong swing: two bars of a hat on every sixteenth (the offbeats a fifth of a step late, accented on the beats) and a kick, repeated.</summary>
        internal static float[] SourceLoop(out int length)
        {
            length = (int)(Spb * 8);                    // 2 bars of 4 beats
            var e = new NeoBuzz.Drums.DrumsEngine(Values(NeoBuzz.Drums.Params.Table, PresetValuesOf("Neo Drums", "Classic — Punchy Kit")));
            e.SetSampleRate(Rate);
            var sent = new List<(long, int, int, int)>();
            for (int s = 0; s < 32; s++)
            {
                int b = s % 16;
                long at = (long)Math.Round((s + ((s & 1) == 1 ? 0.2 : 0)) * Step);
                int vel = b % 4 == 0 ? 120 : (b % 2 == 0 ? 90 : 55);
                sent.Add((at, GrooveEvent.On, 42, vel));
                if (b == 0 || b == 8 || b == 10) sent.Add((at, GrooveEvent.On, 36, 118));
            }
            var (l, r) = Render(sent, length, (k, p, vel) => e.NoteOn(p == 36 ? 0 : 2, p, vel / 127f), null, (a, c, n) => e.Process(a, c, n));
            return Mono(l, r);
        }
    }
}
