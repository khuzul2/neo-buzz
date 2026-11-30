using System.Text;
using NeoBuzz.Dsp;
using static NeoBuzz.MachineTests.PrismRig;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// The listening pack of AI1b (#229): Neo Mallet's Resonator and Neo Grain's Live input, three presets each, 8 bars (16 s) at 120 BPM, written as
    /// 16-bit 48 kHz stereo WAV files with a README. Local only, never committed: run it by hand with NEO_AI1B_PACK set to the output folder.
    ///   NEO_AI1B_PACK=/some/folder dotnet test NeoBuzz.MachineTests --filter "FullyQualifiedName~InstrumentInputPack"
    /// Mallet: a four-bar Neo Drums loop (twice) is wired into Neo Mallet in Resonator mode; Neo Poly's chord progression (a bar each: Am, F, C, G, twice)
    /// supplies the notes that are held, so the drums ring at the chords' pitches (the file is Neo Mallet's output only).
    /// Grain: the same drums with the Neo Poly pad playing the chords is the input of Neo Grain in Live mode; the same chords are the notes held on Neo Grain.
    /// </summary>
    [TestFixture]
    public class InstrumentInputPack
    {
        const int Bars = 8;
        static readonly int StepSamples = (int)(Spb(120) / 4);          // a sixteenth
        static readonly int Length = (int)(Spb(120) * 4 * Bars);
        static readonly int Bar = (int)(Spb(120) * 4);
        static readonly int[][] Chords = { new[] { 45, 52, 57, 60 }, new[] { 41, 48, 57, 60 }, new[] { 48, 52, 55, 60 }, new[] { 43, 50, 55, 59 } };

        static ParamValues PresetValues(ParamDef[] table, string machine, string preset)
        {
            var found = PresetTests.AllPresets().First(p => p.Machine == machine && p.Preset == preset);
            var v = new ParamValues(table);
            foreach (var kv in found.Values) if (kv.Key >= 0) v.Set(kv.Key, kv.Value);
            return v;
        }

        static (float[] L, float[] R) Run(Action<float[], float[], int> process, Func<float[], float[], int, int> feed, Action<int> atBlock)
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
                feed?.Invoke(l, r, pos);
                process(l, r, n);
                Array.Copy(l, 0, ol, pos, n);
                Array.Copy(r, 0, or, pos, n);
            }
            return (ol, or);
        }

        static (float[] L, float[] R) Drums()
        {
            var v = PresetValues(NeoBuzz.Drums.Params.Table, "Neo Drums", "Classic — Punchy Kit");
            var e = new NeoBuzz.Drums.DrumsEngine(v);
            e.SetSampleRate(Rate);
            return Run((l, r, n) => e.Process(l, r, n), null, pos =>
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

        static (float[] L, float[] R) Pad()
        {
            var v = PresetValues(NeoBuzz.Poly.Params.Table, "Neo Poly", "Pad — Warm Strings");
            var e = new NeoBuzz.Poly.PolyEngine(v);
            e.SetSampleRate(Rate);
            return Run((l, r, n) => e.Process(l, r, n), null, pos => Chord(pos, (k, n) => e.NoteOn(k, n, 0.7f), k => e.NoteOff(k)));
        }

        /// <summary>The chords of a bar each: on at the bar's start, off at nine tenths of it.</summary>
        static void Chord(int pos, Action<int, int> on, Action<int> off)
        {
            for (int c = 0; c < Bars; c++)
            {
                if (c * Bar >= pos && c * Bar < pos + 256) for (int k = 0; k < 4; k++) on(k, Chords[c % 4][k]);
                int at = c * Bar + (int)(Bar * 0.9);
                if (at >= pos && at < pos + 256) for (int k = 0; k < 4; k++) off(k);
            }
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

        static string Slug(string s) =>
            new string(s.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Replace("--", "-").Trim('-');

        static Dictionary<string, string> Comments(string folder)
        {
            var map = new Dictionary<string, string>();
            string dir = TestContext.CurrentContext.TestDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "Machines", folder, "Presets.txt"))) dir = Path.GetDirectoryName(dir);
            if (dir == null) return map;
            string name = null;
            foreach (var line in File.ReadAllLines(Path.Combine(dir, "Machines", folder, "Presets.txt")))
            {
                if (line.StartsWith("preset \"")) name = line.Substring(8).TrimEnd('"');
                else if (name != null && line.StartsWith("comment \"")) map[name] = line.Substring(9).TrimEnd('"');
            }
            return map;
        }

        static (double Peak, double Rms) Levels(float[] l, float[] r)
        {
            double pk = 1e-12, sq = 0;
            for (int i = 0; i < l.Length; i++) { pk = Math.Max(pk, Math.Max(Math.Abs(l[i]), Math.Abs(r[i]))); sq += (double)l[i] * l[i] + (double)r[i] * r[i]; }
            return (20 * Math.Log10(pk), 10 * Math.Log10(sq / (2.0 * l.Length) + 1e-30));
        }

        /// <summary>Clicks in a file that its own source does not have (within 96 samples of one in the source does not count).</summary>
        static int Clicks(float[] l, float[] r, float[] sl, float[] sr)
        {
            var own = ClickDetector.Find(sl).Concat(ClickDetector.Find(sr)).ToList();
            return ClickDetector.Find(l).Concat(ClickDetector.Find(r)).Count(c => !own.Any(o => Math.Abs(o - c) <= 96));
        }

        [Test, Explicit("writes the listening pack: set NEO_AI1B_PACK to an output folder")]
        public void WriteTheListeningPack()
        {
            string dir = Environment.GetEnvironmentVariable("NEO_AI1B_PACK");
            if (string.IsNullOrEmpty(dir)) Assert.Inconclusive("set NEO_AI1B_PACK");
            Directory.CreateDirectory(dir);
            var (dl, dr) = Drums();
            var (cl, cr) = Pad();
            var log = new StringBuilder();
            log.AppendLine("# AI1b listening pack: instrument input");
            log.AppendLine();
            log.AppendLine($"Six files, {Length / (double)Rate:0.0} s each, 120 BPM in 4/4, {Bars} bars, 48 kHz, 16-bit, stereo WAV. The source is a four-bar loop of Neo Drums (\"Classic — Punchy Kit\") played twice.");
            log.AppendLine("Chords of a bar each (Am, F, C, G, twice), held for nine tenths of the bar. Click detector (second difference against its local mean) on every file: clicks that the source itself does not have.");
            log.AppendLine();
            int clicksTotal = 0, index = 0;

            log.AppendLine("## Neo Mallet, Source = Resonator (files 01 to 03)");
            log.AppendLine();
            log.AppendLine("The drum loop alone is wired into Neo Mallet (the file is Neo Mallet's output only); Neo Poly's chords supply the notes held on Neo Mallet. Every drum hit sets bodies going at the held chord's pitches (the chord changes each bar, notes released after nine tenths of it, so the ringing falls with Release before the next chord); the part of the loop that Mix keeps is heard dry, with no delay. Where no note is held there is no ringing.");
            log.AppendLine();
            log.AppendLine("| File | Preset | What to listen for | Peak | RMS | Clicks |");
            log.AppendLine("|---|---|---|---|---|---|");
            var mc = Comments("NeoMallet");
            foreach (var p in PresetTests.AllPresets().Where(p => p.Machine == "Neo Mallet" && p.Preset.StartsWith("Resonator —")))
            {
                index++;
                var e = new NeoBuzz.Mallet.MalletEngine(PresetValues(NeoBuzz.Mallet.Params.Table, "Neo Mallet", p.Preset));
                e.SetSampleRate(Rate);
                var (wl, wr) = Run((l, r, n) => e.Process(l, r, n), (l, r, pos) => { int n = Math.Min(256, Length - pos); Array.Copy(dl, pos, l, 0, n); Array.Copy(dr, pos, r, 0, n); 
                    return 0; }, pos => Chord(pos, (k, n) => e.NoteOn(k, n, 0.8f), k => e.NoteOff(k)));
                var (pk, rms) = Levels(wl, wr);
                int clicks = Clicks(wl, wr, dl, dr); clicksTotal += clicks;
                string file = $"{index:00}-mallet-{Slug(p.Preset)}.wav";
                WriteWav(Path.Combine(dir, file), wl, wr);
                log.AppendLine($"| {file} | {p.Preset} | {mc.GetValueOrDefault(p.Preset, "")} | {pk:0.0} dBFS | {rms:0.0} dBFS | {clicks} |");
            }
            log.AppendLine();

            log.AppendLine("## Neo Grain, Grains from = Live (files 04 to 06)");
            log.AppendLine();
            log.AppendLine("The drums with the Neo Poly pad under them (at -3 dBFS peak) are wired into Neo Grain, and the same chords are held on Neo Grain, so the grains are cut from what has just played. The first four seconds fill the buffer: Position reaches back up to four seconds, so deeper settings sound after that long. For \"Live — Frozen Shimmer\" Freeze goes on at bar 5 (8.0 s) and off at bar 7 (12.0 s): while it is on, what is in the buffer keeps playing and the song after it is not heard in the grains.");
            log.AppendLine();
            log.AppendLine("| File | Preset | What to listen for | Peak | RMS | Clicks |");
            log.AppendLine("|---|---|---|---|---|---|");
            var song = new float[Length]; var songR = new float[Length];
            double sp = 1e-9;
            for (int i = 0; i < Length; i++) { song[i] = dl[i] + 0.45f * cl[i]; songR[i] = dr[i] + 0.45f * cr[i]; sp = Math.Max(sp, Math.Max(Math.Abs(song[i]), Math.Abs(songR[i]))); }
            float g = (float)(Math.Pow(10, -3.0 / 20) / sp);
            for (int i = 0; i < Length; i++) { song[i] *= g; songR[i] *= g; }
            var gc = Comments("NeoGrain");
            foreach (var p in PresetTests.AllPresets().Where(p => p.Machine == "Neo Grain" && p.Preset.StartsWith("Live —")))
            {
                index++;
                var v = PresetValues(NeoBuzz.Grain.Params.Table, "Neo Grain", p.Preset);
                var e = new NeoBuzz.Grain.GrainEngine(v);
                e.SetSampleRate(Rate);
                bool shimmer = p.Preset.Contains("Frozen Shimmer");
                var (wl, wr) = Run((l, r, n) => e.Process(l, r, n), (l, r, pos) => { int n = Math.Min(256, Length - pos); Array.Copy(song, pos, l, 0, n); Array.Copy(songR, pos, r, 0, n); return 0; }, pos =>
                {
                    Chord(pos, (k, n) => e.NoteOn(k, n, 0.8f), k => e.NoteOff(k));
                    if (shimmer && 4 * Bar >= pos && 4 * Bar < pos + 256) v.Set(NeoBuzz.Grain.P.Freeze, 1);
                    if (shimmer && 6 * Bar >= pos && 6 * Bar < pos + 256) v.Set(NeoBuzz.Grain.P.Freeze, 0);
                });
                var (pk, rms) = Levels(wl, wr);
                int clicks = Clicks(wl, wr, song, songR); clicksTotal += clicks;
                string file = $"{index:00}-grain-{Slug(p.Preset)}.wav";
                WriteWav(Path.Combine(dir, file), wl, wr);
                log.AppendLine($"| {file} | {p.Preset} | {gc.GetValueOrDefault(p.Preset, "")} | {pk:0.0} dBFS | {rms:0.0} dBFS | {clicks} |");
            }
            log.AppendLine();
            log.AppendLine($"Click detector, all files: {clicksTotal} clicks.");
            File.WriteAllText(Path.Combine(dir, "README.md"), log.ToString());
            Assert.That(clicksTotal, Is.EqualTo(0));
        }

        // ------------------------------------------------------------------------------------------ round 3 (AI1d): smooth Live presets, no notes held

        /// <summary>A soft pad (Neo Poly "Pad — Warm Strings"), one voice at a time, eight legato notes of a bar (2 s) each: the next note starts before the last one ends, so there is no gap. Alone, at a -6 dBFS peak.</summary>
        static (float[] L, float[] R) PadPhrase(out int[] notes)
        {
            notes = new[] { 57, 60, 64, 62, 60, 57, 64, 60 };
            var ns = notes;
            var v = PresetValues(NeoBuzz.Poly.Params.Table, "Neo Poly", "Pad — Warm Strings");
            var e = new NeoBuzz.Poly.PolyEngine(v);
            e.SetSampleRate(Rate);
            var (l, r) = Run((a, b, n) => e.Process(a, b, n), null, pos =>
            {
                for (int c = 0; c < Bars; c++)
                {
                    if (c * Bar >= pos && c * Bar < pos + 256) e.NoteOn(c, ns[c], 0.7f);
                    int off = (c + 1) * Bar + Rate / 100;                        // 10 ms after the next note has begun
                    if (off >= pos && off < pos + 256) e.NoteOff(c);
                }
            });
            return Level(l, r, -6);
        }

        /// <summary>Neo Poly "Keys — Electric Piano": sixteen notes of a beat (1 s) each with real attacks, alone, at a -6 dBFS peak.</summary>
        static (float[] L, float[] R) KeysPhrase(out int[] notes)
        {
            notes = new[] { 57, 60, 64, 60, 62, 65, 64, 60, 57, 60, 64, 67, 65, 62, 60, 57 };
            var ns = notes;
            var v = PresetValues(NeoBuzz.Poly.Params.Table, "Neo Poly", "Keys — Electric Piano");
            var e = new NeoBuzz.Poly.PolyEngine(v);
            e.SetSampleRate(Rate);
            int beat = Rate;
            var (l, r) = Run((a, b, n) => e.Process(a, b, n), null, pos =>
            {
                for (int c = 0; c < ns.Length; c++)
                {
                    if (c * beat >= pos && c * beat < pos + 256) e.NoteOn(c, ns[c], 0.8f);
                    int off = c * beat + (int)(beat * 0.9);
                    if (off >= pos && off < pos + 256) e.NoteOff(c);
                }
            });
            return Level(l, r, -6);
        }

        static (float[] L, float[] R) Level(float[] l, float[] r, double peakDb)
        {
            double pk = 1e-12;
            for (int i = 0; i < l.Length; i++) pk = Math.Max(pk, Math.Max(Math.Abs(l[i]), Math.Abs(r[i])));
            float g = (float)(Math.Pow(10, peakDb / 20) / pk);
            var ol = new float[l.Length]; var or = new float[l.Length];
            for (int i = 0; i < l.Length; i++) { ol[i] = l[i] * g; or[i] = r[i] * g; }
            return (ol, or);
        }

        static double Db(float[] x, int a, int b) { double s = 0; for (int i = a; i < b; i++) s += (double)x[i] * x[i]; return 10 * Math.Log10(s / (b - a) + 1e-30); }

        /// <summary>The lowest 10 ms level (dBFS RMS) of a signal from <paramref name="from"/> on: digital silence in a phrase shows here.</summary>
        static double LowestLevel(float[] x, int from)
        {
            int w = Rate / 100; double lo = 0;
            for (int at = from; at + w <= x.Length; at += w) lo = Math.Min(lo, Db(x, at, at + w));
            return lo;
        }

        static string Json(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

        /// <summary>The mean of the 10 ms levels (dB, power of both channels) from <paramref name="a"/> to <paramref name="b"/>, a level under -80 dB counting as -80.</summary>
        internal static double MeanLevel(float[] l, float[] r, int a, int b)
        {
            int w = Rate / 100; double sum = 0; int count = 0;
            for (int at = a; at + w <= b; at += w)
            {
                double sq = 0;
                for (int i = 0; i < w; i++) sq += (double)l[at + i] * l[at + i] + (double)r[at + i] * r[at + i];
                sum += Math.Max(-80.0, 10 * Math.Log10(sq / (2.0 * w) + 1e-30)); count++;
            }
            return sum / count;
        }

        /// <summary>A Live preset on a pad: the engine's own output (Drone on, no note held, Mix as the preset has it), from the start.</summary>
        static (float[] L, float[] R) CloudOfPad(Dictionary<int, int> preset, float[] il, float[] ir)
        {
            var v = new ParamValues(NeoBuzz.Grain.Params.Table);
            foreach (var kv in preset) v.Set(kv.Key, kv.Value);
            var e = new NeoBuzz.Grain.GrainEngine(v);
            e.SetSampleRate(Rate);
            e.Playing = true;
            return Run((l, r, n) => e.Process(l, r, n), (l, r, pos) => { int n = Math.Min(256, Length - pos); Array.Copy(il, pos, l, 0, n); Array.Copy(ir, pos, r, 0, n); return 0; }, pos => { });
        }

        [Test]
        public void EveryLivePresetSitsWithin2DbOfThePadAndNeverHitsTheLimiter()
        {
            var (padL, padR) = PadPhrase(out _);
            double dry = MeanLevel(padL, padR, 3 * Rate, Length);
            var bad = new List<string>();
            foreach (var p in PresetTests.AllPresets().Where(p => p.Machine == "Neo Grain" && p.Preset.StartsWith("Live —")))
            {
                var (wl, wr) = CloudOfPad(p.Values.Where(kv => kv.Key >= 0).ToDictionary(kv => kv.Key, kv => kv.Value), padL, padR);
                double cloud = MeanLevel(wl, wr, 3 * Rate, Length);
                double peak = 0; int hits = 0;
                for (int i = 0; i < Length; i++) { double a = Math.Max(Math.Abs(wl[i]), Math.Abs(wr[i])); peak = Math.Max(peak, a); if (a > 0.7) hits++; }
                TestContext.Out.WriteLine($"LEVEL {p.Preset}: mean 10 ms level {cloud:0.0} dB against the dry pad's {dry:0.0} dB ({cloud - dry:+0.0;-0.0} dB); peak {20 * Math.Log10(peak):0.0} dBFS; {hits} samples over the limiter's knee (0.7)");
                if (Math.Abs(cloud - dry) > 2.0) bad.Add($"{p.Preset}: {cloud - dry:+0.0;-0.0} dB against the dry pad");
                if (hits > 0) bad.Add($"{p.Preset}: {hits} samples reach the limiter's knee");
            }
            Assert.That(bad, Is.Empty, "each preset within 2 dB of the dry pad, no sample at the limiter's knee");
        }

        /// <summary>
        /// How different a Live preset's cloud is from the input it is cut from: the pad goes through the preset at Mix 100 (the cloud alone, Drone on), the cloud is
        /// lined up with the dry (the lag, within 200 frames, where they agree best), and the residual is the energy of (cloud - gain x dry) against the energy of the
        /// dry, in dB, from 5 s on (the buffer is full). The gain is the one that fits best, so a plain change of level does not count as a difference; the plain
        /// difference (gain 1) is given as well. The nearer to 0 dB, the less the cloud is anything but the input.
        /// </summary>
        internal static (double Fitted, double Plain, int Lag) CloudResidual(Dictionary<int, int> preset, float[] dl, float[] dr)
        {
            var v = new ParamValues(NeoBuzz.Grain.Params.Table);
            foreach (var kv in preset) v.Set(kv.Key, kv.Value);
            v.Set(NeoBuzz.Grain.P.Mix, 1000);
            var e = new NeoBuzz.Grain.GrainEngine(v);
            e.SetSampleRate(Rate);
            e.Playing = true;
            var (wl, wr) = Run((l, r, n) => e.Process(l, r, n), (l, r, pos) => { int n = Math.Min(256, Length - pos); Array.Copy(dl, pos, l, 0, n); Array.Copy(dr, pos, r, 0, n); return 0; }, pos => { });
            int from = 5 * Rate, n2 = Length - from - 400;
            double bestC = double.NegativeInfinity; int lag = 0;
            for (int d = 0; d <= 200; d++)
            {
                double c = 0;
                for (int i = from; i < from + Rate; i += 3) c += (double)wl[i + d] * dl[i] + (double)wr[i + d] * dr[i];
                if (c > bestC) { bestC = c; lag = d; }
            }
            double wd = 0, dd = 0, ww = 0;
            for (int i = from; i < from + n2; i++)
            {
                wd += (double)wl[i + lag] * dl[i] + (double)wr[i + lag] * dr[i];
                dd += (double)dl[i] * dl[i] + (double)dr[i] * dr[i];
                ww += (double)wl[i + lag] * wl[i + lag] + (double)wr[i + lag] * wr[i + lag];
            }
            double g = wd / dd;
            double fitted = ww - 2 * g * wd + g * g * dd, plain = ww - 2 * wd + dd;
            return (10 * Math.Log10(Math.Max(fitted, 1e-30) / dd), 10 * Math.Log10(Math.Max(plain, 1e-30) / dd), lag);
        }

        /// <summary>The cloud alone (Mix 100) of a preset on the keys: the residual against the dry keys and the side (L-R) level against the mid (L+R) level, in dB, from 5 s on.</summary>
        internal static (double Fitted, double Plain, double SideToMid) HaloOnKeys(Dictionary<int, int> preset)
        {
            var (kl, kr) = KeysPhrase(out _);
            var (fitted, plain, _) = CloudResidual(preset, kl, kr);
            var v = new ParamValues(NeoBuzz.Grain.Params.Table);
            foreach (var kv in preset) v.Set(kv.Key, kv.Value);
            v.Set(NeoBuzz.Grain.P.Mix, 1000);
            var e = new NeoBuzz.Grain.GrainEngine(v);
            e.SetSampleRate(Rate);
            e.Playing = true;
            var (wl, wr) = Run((l, r, n) => e.Process(l, r, n), (l, r, pos) => { int n = Math.Min(256, Length - pos); Array.Copy(kl, pos, l, 0, n); Array.Copy(kr, pos, r, 0, n); return 0; }, pos => { });
            double m = 0, sd = 0;
            for (int i = 5 * Rate; i < Length; i++) { double a = (wl[i] + wr[i]) * 0.5, b = (wl[i] - wr[i]) * 0.5; m += a * a; sd += b * b; }
            return (fitted, plain, 10 * Math.Log10(Math.Max(sd, 1e-30) / Math.Max(m, 1e-30)));
        }

        [Test]
        public void SoftHaloIsClearlyAudibleLikeForLike()
        {
            var halo = PresetTests.AllPresets().First(p => p.Machine == "Neo Grain" && p.Preset == "Live — Soft Halo");
            var d = halo.Values.Where(kv => kv.Key >= 0).ToDictionary(kv => kv.Key, kv => kv.Value);
            var (keysSide, bloom, padDry, padOut) = LikeForLike(d);
            TestContext.Out.WriteLine($"HALO keys: side {keysSide:0.0} dB against mid, bloom {bloom:+0.0;-0.0} dB; pad: side against mid {padDry:0.0} dB dry, {padOut:0.0} dB with the halo");
            Assert.That(keysSide, Is.GreaterThanOrEqualTo(-12.0), "on the keys (mono) the halo's side is at most 12 dB under its mid");
            Assert.That(bloom, Is.GreaterThanOrEqualTo(6.0), "on the keys the level 0.6 to 0.9 s after each attack is at least 6 dB above the dry note's");
            Assert.That(padOut, Is.GreaterThanOrEqualTo(padDry - 1.0), "on the pad the halo is not narrower than the dry (side against mid within 1 dB of it, or wider)");
        }

        [Test]
        public void TheOtherLivePresetsAreBitIdenticalWithLiveStereoOff()
        {
            // The hashes of the renders of AI1d's head, before Live stereo existed (the pad and the keys phrase, each preset's own Mix, Drone on).
            var before = new Dictionary<string, string>
            {
                ["Live — Octave Shimmer|pad"] = "ed3a7a44fb43e8d0d8a6642917e39cb9",
                ["Live — Octave Shimmer|keys"] = "eb192c680a6647f0857b9c7159eb8709",
                ["Live — Low Octave Bed|pad"] = "89a7812f788a0a474cdde4ca9ec8de3d",
                ["Live — Low Octave Bed|keys"] = "dcd2c2df87b65c6b8e566b7e8588a6bb",
            };
            foreach (var kv in before)
            {
                var parts = kv.Key.Split('|');
                Assert.That(LiveRenderHash(parts[0], parts[1] == "keys"), Is.EqualTo(kv.Value), $"{kv.Key}: the render is the one before Live stereo, bit for bit");
            }
            foreach (var name in new[] { "Live — Octave Shimmer", "Live — Low Octave Bed" })
            {
                var p = PresetTests.AllPresets().First(x => x.Machine == "Neo Grain" && x.Preset == name);
                Assert.That(p.Values.TryGetValue(NeoBuzz.Grain.P.LiveStereo, out int ls) ? ls : 0, Is.EqualTo(0), name + ": Live stereo is Off");
            }
        }

        /// <summary>Like for like: the preset as it ships (its own Mix) on the keys and on the pad. Returns the keys' side against mid, the keys' bloom (the level 0.6 to 0.9 s after each attack against the dry note's, dB, mean over the notes 5 s on), the pad's side against mid dry and with the preset.</summary>
        internal static (double KeysSide, double Bloom, double PadSideDry, double PadSideOut) LikeForLike(Dictionary<int, int> preset)
        {
            double Side(float[] l, float[] r, int from, int to)
            {
                double m = 0, sd = 0;
                for (int i = from; i < to; i++) { double a = (l[i] + r[i]) * 0.5, b = (l[i] - r[i]) * 0.5; m += a * a; sd += b * b; }
                return 10 * Math.Log10(Math.Max(sd, 1e-30) / Math.Max(m, 1e-30));
            }
            (float[], float[]) Through(float[] il, float[] ir)
            {
                var v = new ParamValues(NeoBuzz.Grain.Params.Table);
                foreach (var kv in preset) v.Set(kv.Key, kv.Value);
                var e = new NeoBuzz.Grain.GrainEngine(v);
                e.SetSampleRate(Rate);
                e.Playing = true;
                return Run((l, r, n) => e.Process(l, r, n), (l, r, pos) => { int n = Math.Min(256, Length - pos); Array.Copy(il, pos, l, 0, n); Array.Copy(ir, pos, r, 0, n); return 0; }, pos => { });
            }
            var (kl, kr) = KeysPhrase(out _);
            var (ol, or) = Through(kl, kr);
            double bloom = 0; int cnt = 0;
            for (int k = 5; k < 15; k++)
            {
                int a = (int)((k + 0.6) * Rate), b = (int)((k + 0.9) * Rate);
                double d = 0, o = 0;
                for (int i = a; i < b; i++) { d += 0.5 * ((double)kl[i] * kl[i] + (double)kr[i] * kr[i]); o += 0.5 * ((double)ol[i] * ol[i] + (double)or[i] * or[i]); }
                bloom += 10 * Math.Log10(Math.Max(o, 1e-30) / Math.Max(d, 1e-30)); cnt++;
            }
            var (pl, pr) = PadPhrase(out _);
            var (ql, qr) = Through(pl, pr);
            return (Side(ol, or, 5 * Rate, Length), bloom / cnt, Side(pl, pr, 5 * Rate, Length), Side(ql, qr, 5 * Rate, Length));
        }

        [Test, Explicit("measures like for like")]
        public void MeasureLikeForLike()
        {
            var halo = PresetTests.AllPresets().First(p => p.Machine == "Neo Grain" && p.Preset == "Live — Soft Halo");
            var d = halo.Values.Where(kv => kv.Key >= 0).ToDictionary(kv => kv.Key, kv => kv.Value);
            var (ks, bl, pd, po) = LikeForLike(d);
            TestContext.Out.WriteLine($"LIKE keys side {ks:0.0} dB, bloom {bl:+0.0;-0.0} dB; pad side dry {pd:0.0} dB, with halo {po:0.0} dB");
        }

        /// <summary>SHA-256 (first 32 hex digits) of the bits of a Live preset's render on the pad or the keys (its own Mix, Drone on, no note held).</summary>
        internal static string LiveRenderHash(string preset, bool keys)
        {
            var p = PresetTests.AllPresets().First(x => x.Machine == "Neo Grain" && x.Preset == preset);
            var (il, ir) = keys ? KeysPhrase(out _) : PadPhrase(out _);
            var (l, r) = CloudOfPad(p.Values.Where(kv => kv.Key >= 0).ToDictionary(kv => kv.Key, kv => kv.Value), il, ir);
            var bytes = new byte[l.Length * 8];
            for (int i = 0; i < l.Length; i++) { BitConverter.GetBytes(l[i]).CopyTo(bytes, i * 8); BitConverter.GetBytes(r[i]).CopyTo(bytes, i * 8 + 4); }
            using var sha = System.Security.Cryptography.SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(bytes)).Substring(0, 32).ToLowerInvariant();
        }

        [Test, Explicit("prints the hashes of the renders that must stay bit for bit")]
        public void PrintTheLiveRenderHashes()
        {
            foreach (var name in new[] { "Live — Octave Shimmer", "Live — Low Octave Bed" })
                foreach (bool keys in new[] { false, true })
                    TestContext.Out.WriteLine($"HASH {name}|{(keys ? "keys" : "pad")}|{LiveRenderHash(name, keys)}");
        }

        [Test, Explicit("writes the like-for-like pack of Soft Halo (round 4): set NEO_AI1F_PACK to an output folder")]
        public void WriteTheLikeForLikePack()
        {
            string dir = Environment.GetEnvironmentVariable("NEO_AI1F_PACK");
            if (string.IsNullOrEmpty(dir)) Assert.Inconclusive("set NEO_AI1F_PACK");
            Directory.CreateDirectory(dir);
            string[] names = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };
            string Note(int n) => names[n % 12] + (n / 12 - 1);
            int half = 8 * Rate, fade = Rate / 100;
            var log = new StringBuilder();
            var json = new StringBuilder("{\n");
            log.AppendLine("# AI1f listening pack: Neo Grain Live, Soft Halo, like for like (round 4)");
            log.AppendLine();
            log.AppendLine("Two files, 16.0 s each, 48 kHz, 16-bit, stereo WAV, levelled to a -3.0 dBFS peak (one gain for the whole file, so the two halves keep their real level against each other). Each file plays one phrase twice: the dry input first (0 to 8 s), then the same phrase through Live — Soft Halo (8 to 16 s). The cloud has no history before 8 s: the engine hears the phrase from its start. Both halves are cut to 8 s with a 10 ms fade at the cut.");
            log.AppendLine("Keys: Neo Poly \"Keys — Electric Piano\", the first eight notes of a beat (1 s) each. Pad: Neo Poly \"Pad — Warm Strings\", the first four legato notes of 2 s each.");
            log.AppendLine();
            log.AppendLine("| File | Input | Peak | Side against mid: dry / Soft Halo | Mean 10 ms level: dry / Soft Halo | Bloom (level 0.6 to 0.9 s after each attack, Soft Halo against dry) | Samples at the limiter's knee (Soft Halo half) | Clicks (detector) | One-sample jumps |");
            log.AppendLine("|---|---|---|---|---|---|---|---|---|");
            var vals = PresetValues(NeoBuzz.Grain.Params.Table, "Neo Grain", "Live — Soft Halo");
            Assert.That(vals.Choice(NeoBuzz.Grain.P.LiveStereo), Is.EqualTo(2), "Soft Halo: Live stereo Wide");
            int clicksTotal = 0, jumpsTotal = 0;
            var takes = new[] { ("keys", "01-soft-halo-keys-dry-then-halo.wav"), ("pad", "02-soft-halo-pad-dry-then-halo.wav") };
            for (int t = 0; t < takes.Length; t++)
            {
                var (material, file) = takes[t];
                bool pad = material == "pad";
                var (fl, fr) = pad ? PadPhrase(out var padNotes) : KeysPhrase(out padNotes);
                int[] ns = padNotes;
                var il = new float[Length]; var ir = new float[Length];
                Array.Copy(fl, il, half); Array.Copy(fr, ir, half);
                var e = new NeoBuzz.Grain.GrainEngine(PresetValues(NeoBuzz.Grain.Params.Table, "Neo Grain", "Live — Soft Halo"));
                e.SetSampleRate(Rate);
                e.Playing = true;
                var (hl, hr) = Run((l, r, n) => e.Process(l, r, n), (l, r, pos) => { int n = Math.Min(256, Length - pos); Array.Copy(il, pos, l, 0, n); Array.Copy(ir, pos, r, 0, n); return 0; }, pos => { });
                var ol = new float[Length]; var or = new float[Length]; var dl = new float[Length]; var dr = new float[Length];
                for (int i = 0; i < half; i++)
                {
                    float wOut = i >= half - fade ? (half - 1 - i) / (float)fade : 1f, wIn = i < fade ? i / (float)fade : 1f;
                    ol[i] = il[i] * wOut; or[i] = ir[i] * wOut;
                    ol[half + i] = hl[i] * wIn; or[half + i] = hr[i] * wIn;
                    dl[i] = ol[i]; dr[i] = or[i]; dl[half + i] = ol[i]; dr[half + i] = or[i];       // the reference for the detectors: the same dry phrase twice
                }
                double SideMid(float[] l, float[] r, int a, int b)
                {
                    double m = 0, sd = 0;
                    for (int i = a; i < b; i++) { double x = (l[i] + r[i]) * 0.5, y = (l[i] - r[i]) * 0.5; m += x * x; sd += y * y; }
                    return 10 * Math.Log10(Math.Max(sd, 1e-30) / Math.Max(m, 1e-30));
                }
                double sideDry = SideMid(ol, or, 0, half), sideHalo = SideMid(ol, or, half, 2 * half);
                double lvDry = MeanLevel(ol, or, 0, half), lvHalo = MeanLevel(ol, or, half, 2 * half);
                string bloom = "(legato: no decay to lift)";
                if (!pad)
                {
                    double b = 0; int cnt = 0;
                    for (int k = 1; k < 8; k++)
                    {
                        int a0 = (int)((k + 0.6) * Rate), a1 = (int)((k + 0.9) * Rate);
                        double d = 0, o = 0;
                        for (int i = a0; i < a1; i++) { d += 0.5 * ((double)ol[i] * ol[i] + (double)or[i] * or[i]); o += 0.5 * ((double)ol[half + i] * ol[half + i] + (double)or[half + i] * or[half + i]); }
                        b += 10 * Math.Log10(o / d); cnt++;
                    }
                    bloom = $"{b / cnt:+0.0;-0.0} dB";
                }
                int knee = 0;
                for (int i = half; i < 2 * half; i++) if (Math.Max(Math.Abs(ol[i]), Math.Abs(or[i])) > 0.7) knee++;
                var (wl, wr) = Level(ol, or, -3);
                var (sl, sr) = Level(dl, dr, -3);
                var (pk, _) = Levels(wl, wr);
                int clicks = Clicks(wl, wr, sl, sr); clicksTotal += clicks;
                int jumps = GrainTests.OneSampleJumps(wl, sl, 1.0, 0.04).Count + GrainTests.OneSampleJumps(wr, sr, 1.0, 0.04).Count; jumpsTotal += jumps;
                WriteWav(Path.Combine(dir, file), wl, wr);
                log.AppendLine($"| {file} | {(pad ? "Neo Poly pad, 4 legato notes of 2 s" : "Neo Poly keys, 8 notes of 1 s")} | {pk:0.0} dBFS | {sideDry:0.0} / {sideHalo:0.0} dB | {lvDry:0.0} / {lvHalo:0.0} dB ({lvHalo - lvDry:+0.0;-0.0}) | {bloom} | {knee} | {clicks} | {jumps} |");
                json.AppendLine($"  \"{file}\": [");
                var ev = new List<(double T, string What)>();
                double step = pad ? 2.0 : 1.0;
                int count = pad ? 4 : 8;
                for (int c = 0; c < count; c++) ev.Add((c * step, "note " + Note(ns[c]) + (pad ? " begins (legato), dry" : " struck, dry")));
                ev.Add((0.0, "the phrase, dry (the input alone)"));
                ev.Add((8.0, "the same phrase with Soft Halo"));
                for (int c = 0; c < count; c++) ev.Add((8.0 + c * step + (c == 0 ? 0.001 : 0), "note " + Note(ns[c]) + (pad ? " begins (legato), with Soft Halo" : " struck, with Soft Halo")));
                ev.Add((16.0, "end"));
                ev.Sort((x, y) => x.T.CompareTo(y.T));
                json.AppendLine(string.Join(",\n", ev.Select(x => $"    {{ \"t\": {x.T:0.0}, \"what\": \"{Json(x.What)}\" }}")));
                json.AppendLine(t == takes.Length - 1 ? "  ]" : "  ],");
            }
            json.AppendLine("}");
            var haloVals = PresetTests.AllPresets().First(p => p.Machine == "Neo Grain" && p.Preset == "Live — Soft Halo").Values.Where(kv => kv.Key >= 0).ToDictionary(kv => kv.Key, kv => kv.Value);
            var (ks, bl, pd, po) = LikeForLike(haloVals);
            log.AppendLine();
            log.AppendLine($"Gates (unit tests, the full 16-note keys phrase and the 8-note pad phrase, from 5 s on): keys side against mid {ks:0.0} dB (at least -12 dB), keys bloom {bl:+0.0;-0.0} dB (at least +6 dB), pad side against mid {pd:0.0} dB dry / {po:0.0} dB with Soft Halo (not narrower than the dry minus 1 dB). Round 4's first version (mono cloud, Pan spread 100 %) measured: keys side -19.8 dB, bloom +1.0 dB, pad side -14.4 dB.");
            log.AppendLine("Soft Halo uses Live stereo = Wide and Bloom = 100 % (new, off by default), Mix 100 %: the dry is not in the Soft Halo half.");
            log.AppendLine($"Click detector on both files: {clicksTotal} clicks; one-sample jumps: {jumpsTotal}.");
            File.WriteAllText(Path.Combine(dir, "README.md"), log.ToString());
            File.WriteAllText(Path.Combine(dir, "timeline.json"), json.ToString());
            Assert.That(clicksTotal, Is.EqualTo(0), "0 clicks");
            Assert.That(jumpsTotal, Is.EqualTo(0), "0 one-sample jumps");
        }

        [Test, Explicit("measures how far a Live preset's cloud is from its input")]
        public void MeasureTheCloudResidual()
        {
            var (padL, padR) = PadPhrase(out _);
            foreach (var p in PresetTests.AllPresets().Where(p => p.Machine == "Neo Grain" && p.Preset.StartsWith("Live —")))
            {
                var (fitted, plain, lag) = CloudResidual(p.Values.Where(kv => kv.Key >= 0).ToDictionary(kv => kv.Key, kv => kv.Value), padL, padR);
                TestContext.Out.WriteLine($"RESID {p.Preset}: cloud against the dry pad, residual {fitted:0.0} dB (best gain), {plain:0.0} dB (gain 1), lag {lag} frames");
            }
        }

        [Test, Explicit("writes the round 3 listening pack: set NEO_AI1D_PACK to an output folder")]
        public void WriteTheRoundThreeListeningPack()
        {
            string dir = Environment.GetEnvironmentVariable("NEO_AI1E_PACK");
            bool round4 = !string.IsNullOrEmpty(dir);
            if (!round4) dir = Environment.GetEnvironmentVariable("NEO_AI1D_PACK");
            if (string.IsNullOrEmpty(dir)) Assert.Inconclusive("set NEO_AI1D_PACK (or NEO_AI1E_PACK for the round 4 pack of takes 01 and 02)");
            Directory.CreateDirectory(dir);
            var (padL, padR) = PadPhrase(out var padNotes);
            var (keyL, keyR) = KeysPhrase(out var keyNotes);
            string[] names = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };
            string Note(int n) => names[n % 12] + (n / 12 - 1);
            int intro = 3 * Rate, fade = Rate / 20;
            var log = new StringBuilder();
            var json = new StringBuilder("{\n");
            log.AppendLine(round4 ? "# AI1e listening pack: Neo Grain, Grains from = Live, round 4 (Soft Halo clearly audible on the keys)" : "# AI1d listening pack: Neo Grain, Grains from = Live, round 3 (smooth)");
            log.AppendLine();
            log.AppendLine($"{(round4 ? "Two" : "Four")} files, {Length / (double)Rate:0.0} s each, 48 kHz, 16-bit, stereo WAV, levelled to a -3.0 dBFS peak. No notes are held: every preset has Drone on. Each file starts with 3.0 s of the input dry (nothing of the cloud); the cloud comes in at 3.0 s (the buffer has been recording since 0 s), crossfaded over 50 ms.");
            log.AppendLine("The pad is Neo Poly \"Pad — Warm Strings\", one voice at a time, eight legato notes of 2 s each (each starts before the last ends, so no silence between them). The keys are Neo Poly \"Keys — Electric Piano\", sixteen notes of 1 s each with real attacks.");
            log.AppendLine();
            log.AppendLine($"Lowest 10 ms level of the pad phrase after 0.5 s: {LowestLevel(padL, Rate / 2):0.0} dBFS (no digital silence between its notes); of the keys phrase: {LowestLevel(keyL, Rate / 2):0.0} dBFS (the notes ring out).");
            log.AppendLine();
            log.AppendLine("| File | Preset | Input | Peak | RMS dry 0-3 s / cloud 3 s on | Mean 10 ms level: input / cloud, 3 s on | Samples at the limiter's knee | Input onsets / output onsets (3 s on) | Clicks (detector) | One-sample jumps |");
            log.AppendLine("|---|---|---|---|---|---|---|---|---|---|");
            var takes = new[]
            {
                ("Live — Soft Halo", "pad", "01-grain-soft-halo-pad.wav"),
                ("Live — Soft Halo", "keys", "02-grain-soft-halo-keys.wav"),
                ("Live — Octave Shimmer", "pad", "03-grain-octave-shimmer-pad.wav"),
                ("Live — Low Octave Bed", "pad", "04-grain-low-octave-bed-pad.wav"),
            };
            if (round4) takes = takes.Take(2).ToArray();
            int clicksTotal = 0, jumpsTotal = 0;
            foreach (var (preset, material, file) in takes)
            {
                bool pad = material == "pad", shimmer = preset.Contains("Shimmer");
                var il = pad ? padL : keyL; var ir = pad ? padR : keyR;
                var v = PresetValues(NeoBuzz.Grain.Params.Table, "Neo Grain", preset);
                double ratio = Math.Pow(2, v.Value(NeoBuzz.Grain.P.Pitch) / 12.0);
                Assert.That(v.On(NeoBuzz.Grain.P.Drone), Is.True, preset + ": Drone on");
                var e = new NeoBuzz.Grain.GrainEngine(v);
                e.SetSampleRate(Rate);
                var (wl, wr) = Run((l, r, n) => e.Process(l, r, n), (l, r, pos) => { int n = Math.Min(256, Length - pos); Array.Copy(il, pos, l, 0, n); Array.Copy(ir, pos, r, 0, n); return 0; }, pos =>
                {
                    e.Playing = pos + 256 > intro;
                    if (shimmer && 7 * Rate >= pos && 7 * Rate < pos + 256) v.Set(NeoBuzz.Grain.P.Freeze, 1);
                    if (shimmer && 13 * Rate >= pos && 13 * Rate < pos + 256) v.Set(NeoBuzz.Grain.P.Freeze, 0);
                });
                for (int i = 0; i < Length; i++)
                {
                    double w = Math.Clamp((i - intro) / (double)fade, 0, 1);
                    wl[i] = (float)((1 - w) * il[i] + w * wl[i]); wr[i] = (float)((1 - w) * ir[i] + w * wr[i]);
                }
                double meanIn = MeanLevel(il, ir, intro, Length), meanOut = MeanLevel(wl, wr, intro, Length);
                int knee = 0;
                for (int i = intro; i < Length; i++) if (Math.Max(Math.Abs(wl[i]), Math.Abs(wr[i])) > 0.7) knee++;
                (wl, wr) = Level(wl, wr, -3);
                var (sl, sr) = Level(il, ir, -3);
                var (pk, rms) = Levels(wl, wr);
                int clicks = Clicks(wl, wr, sl, sr); clicksTotal += clicks;
                int jumps = GrainTests.OneSampleJumps(wl, sl, ratio, shimmer ? 4.1 : 0.04).Count + GrainTests.OneSampleJumps(wr, sr, ratio, shimmer ? 4.1 : 0.04).Count; jumpsTotal += jumps;
                int onIn = GrainTests.SmoothOnsets(sl.Skip(intro).ToArray()).Count, onOut = GrainTests.SmoothOnsets(wl.Skip(intro).ToArray()).Count;
                WriteWav(Path.Combine(dir, file), wl, wr);
                log.AppendLine($"| {file} | {preset} | {(pad ? "Neo Poly pad phrase alone" : "Neo Poly keys phrase alone")} | {pk:0.0} dBFS | {Db(wl, 0, intro):0.0} / {Db(wl, intro, Length):0.0} dBFS | {meanIn:0.0} / {meanOut:0.0} dB ({meanOut - meanIn:+0.0;-0.0}) | {knee} | {onIn} / {onOut} | {clicks} | {jumps} |");

                json.AppendLine($"  \"{file}\": [");
                var ev = new List<(double T, string What)> { (0.0, "the input alone, dry (" + (pad ? "pad phrase" : "keys phrase") + ")") };
                for (int c = 0; c < (pad ? padNotes.Length : keyNotes.Length); c++)
                    ev.Add((c * (pad ? 2.0 : 1.0), "note " + Note(pad ? padNotes[c] : keyNotes[c]) + (pad ? " begins (legato)" : " struck")));
                ev.Add((3.0, preset + " comes in (Drone on, no note held), crossfaded over 50 ms"));
                if (shimmer) { ev.Add((7.0, "Freeze on: the cloud holds the note sounding now, the phrase goes on under it")); ev.Add((13.0, "Freeze off: the cloud follows the input again")); }
                ev.Add((16.0, "end"));
                ev.Sort((a, b2) => a.T.CompareTo(b2.T));
                json.AppendLine(string.Join(",\n", ev.Select(x => $"    {{ \"t\": {x.T:0.0}, \"what\": \"{Json(x.What)}\" }}")));
                json.AppendLine(file == takes[^1].Item3 ? "  ]" : "  ],");
            }
            json.AppendLine("}");
            log.AppendLine();
            log.AppendLine("Time map: see timeline.json (per file, seconds and plain words). 0-3 s every file is the input dry; the cloud is in from 3.0 s. Freeze (take 03, in the round 3 pack) is on from 7.0 s to 13.0 s.");
            log.AppendLine();
            log.AppendLine("## The gates (unit tests, synthetic input: a plucked note, a legato note change, a held 200 Hz note with two overtones)");
            log.AppendLine();
            log.AppendLine("| Preset | Pluck: onsets in the output | Held note: 10 ms level spread | Note change 200 to 300 Hz: old note falls within 150 ms | Within 50 ms of the input starting | Held note, cloud alone: 10 ms level through Freeze on / off | Residual of the cloud (Mix 100) against the dry pad, best gain / gain 1 |");
            log.AppendLine("|---|---|---|---|---|---|---|");
            int glen = Rate * 3;
            foreach (var p in PresetTests.AllPresets().Where(p => p.Machine == "Neo Grain" && p.Preset.StartsWith("Live —")))
            {
                var vals = new Dictionary<int, int>(p.Values.Where(kv => kv.Key >= 0).ToDictionary(kv => kv.Key, kv => kv.Value));
                var pluck = GrainTests.PluckedNote(glen, Rate / 2);
                int on = GrainTests.SmoothOnsets(GrainTests.Mono(GrainTests.PlayDrone(vals, pluck, glen))).Count;
                double spread = GrainTests.LevelSpread(vals, 200);
                int clen = Rate * 4, change = Rate * 2;
                var chg = GrainTests.Mono(GrainTests.PlayDrone(vals, GrainTests.LegatoChange(clen, change, 200, 300), clen));
                double ratio = Math.Pow(2, NeoBuzz.Grain.Params.Table[NeoBuzz.Grain.P.Pitch].Value(vals.GetValueOrDefault(NeoBuzz.Grain.P.Pitch, NeoBuzz.Grain.Params.Table[NeoBuzz.Grain.P.Pitch].Default)) / 12.0);
                double before = Math.Max(GrainTests.ToneDb(chg, change - Rate / 20, 200), GrainTests.ToneDb(chg, change - Rate / 20, 200 * ratio));
                double after = Math.Max(GrainTests.ToneDb(chg, change + Rate * 15 / 100, 200), GrainTests.ToneDb(chg, change + Rate * 15 / 100, 200 * ratio));
                var start = new float[Rate * 2];
                for (int i = Rate / 2; i < start.Length; i++) start[i] = (float)(0.5 * Math.Sin(2 * Math.PI * 220 * i / Rate));
                var first = GrainTests.Mono(GrainTests.PlayDrone(vals, start, start.Length));
                double fp = 20 * Math.Log10(first.Skip(Rate / 2).Take(Rate / 20).Max(Math.Abs) + 1e-12);
                var (fOn, fOff, _) = GrainTests.FreezeDeviation(vals);
                var (resFit, resPlain, _) = CloudResidual(vals, padL, padR);
                log.AppendLine($"| {p.Preset} | {on} | {spread:0.00} dB | {before - after:0.0} dB | {fp:0.0} dBFS | {fOn:0.00} / {fOff:0.00} dB | {resFit:0.0} / {resPlain:0.0} dB |");
            }
            log.AppendLine();
            var haloVals = PresetTests.AllPresets().First(p => p.Machine == "Neo Grain" && p.Preset == "Live — Soft Halo").Values.Where(kv => kv.Key >= 0).ToDictionary(kv => kv.Key, kv => kv.Value);
            var (hk, hkp, hs) = HaloOnKeys(haloVals);
            log.AppendLine($"Soft Halo on the keys, cloud alone (Mix 100) against the dry keys: residual {hk:0.0} dB (best gain) / {hkp:0.0} dB (gain 1); side (L-R) against mid (L+R) {hs:0.0} dB. Before this round: -17.9 / -4.5 dB and -24.2 dB. On the pad: see the table (before this round -4.2 / -3.4 dB).");
            log.AppendLine();
            log.AppendLine("Gates added in this round: the cloud carries through Freeze on and off within 1.5 dB (the cloud alone, a held note); every Live preset sits within 2 dB of the dry pad (mean 10 ms level, 3 s on) with no sample at the limiter's knee (0.7). The residual column is how far the cloud is from its input: a cloud under -8 dB would be too like it to hear.");
            log.AppendLine();
            log.AppendLine($"Click detector on all files: {clicksTotal} clicks. One-sample jumps (a second difference over 0.01 and 5 times its local mean that the input does not have): {jumpsTotal}.");
            File.WriteAllText(Path.Combine(dir, "README.md"), log.ToString());
            File.WriteAllText(Path.Combine(dir, "timeline.json"), json.ToString());
            Assert.That(clicksTotal, Is.EqualTo(0));
            Assert.That(jumpsTotal, Is.EqualTo(0));
        }
    }
}
