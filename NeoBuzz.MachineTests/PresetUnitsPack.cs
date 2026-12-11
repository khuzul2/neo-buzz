// CR36 (issue 341): the blind A/B listening pack for the factory presets whose values were typed in the wrong unit: every changed preset, the sound it had until now
// against the sound it was meant to have, on the sources its machine is made for. Explicit: it runs only when asked and writes to the folder in NEO_PRESET_UNITS_PACK
// (kept local, never committed):
//   NEO_PRESET_UNITS_PACK=/some/folder dotnet test NeoBuzz.MachineTests -m:1 --filter FullyQualifiedName~PresetUnitsPack
using System.Text;
using NeoBuzz.Dsp;

namespace NeoBuzz.MachineTests
{
    [TestFixture]
    public class PresetUnitsPack
    {
        const int Rate = PresetUnitsRig.Rate;

        sealed record Item(string Machine, string Preset, string Source, string Listen);

        // ---- sources ----------------------------------------------------------------------------------------

        static float[] Scale(float[] x, double db) { float g = (float)Math.Pow(10, db / 20); var y = new float[x.Length]; for (int i = 0; i < y.Length; i++) y[i] = x[i] * g; return y; }

        static double PeakOf(float[] l, float[] r) { double p = 1e-9; for (int i = 0; i < l.Length; i++) p = Math.Max(p, Math.Max(Math.Abs(l[i]), Math.Abs(r[i]))); return p; }

        static (float[] L, float[] R) ToPeak(float[] l, float[] r, double db)
        {
            double g = Math.Pow(10, db / 20) / PeakOf(l, r);
            return (Scale(l, 20 * Math.Log10(g)), Scale(r, 20 * Math.Log10(g)));
        }

        static (float[] L, float[] R) Poly(ParamValues v, int length, Action<NeoBuzz.Poly.PolyEngine, int> events)
        {
            var e = new NeoBuzz.Poly.PolyEngine(v);
            e.SetSampleRate(Rate);
            var ol = new float[length]; var or = new float[length];
            var l = new float[256]; var r = new float[256];
            for (int pos = 0; pos < length; pos += 256)
            {
                events(e, pos);
                int n = Math.Min(256, length - pos);
                Array.Clear(l, 0, 256); Array.Clear(r, 0, 256);
                e.Process(l, r, n);
                Array.Copy(l, 0, ol, pos, n); Array.Copy(r, 0, or, pos, n);
            }
            return (ol, or);
        }

        static bool In(int at, int pos) => at >= pos && at < pos + 256;

        /// <summary>Neo Poly, "Pad — Warm Strings": Am, F, C, G, a bar each at 120 BPM (8 s).</summary>
        static (float[] L, float[] R) Pad(int length)
        {
            var v = new ParamValues(NeoBuzz.Poly.Params.Table);
            var found = PresetTests.AllPresets().First(p => p.Machine == "Neo Poly" && p.Preset == "Pad — Warm Strings");
            foreach (var kv in found.Values) if (kv.Key >= 0) v.Set(kv.Key, kv.Value);
            int bar = PresetUnitsRig.Beat(120) * 4;
            int[][] chords = { new[] { 45, 52, 57, 60 }, new[] { 41, 48, 57, 60 }, new[] { 48, 52, 55, 60 }, new[] { 43, 50, 55, 59 } };
            return Poly(v, length, (e, pos) =>
            {
                for (int c = 0; c < 4; c++)
                {
                    if (In(c * bar, pos)) for (int k = 0; k < 4; k++) e.NoteOn(k, chords[c][k], 0.7f);
                    if (In(c * bar + (int)(bar * 0.9), pos)) for (int k = 0; k < 4; k++) e.NoteOff(k);
                }
            });
        }

        /// <summary>Neo Poly, a plain saw bass in E, eighths with rests (8 s at 120 BPM).</summary>
        static (float[] L, float[] R) Bass(int length)
        {
            var v = ArpPack.PlainPatch();
            v.Set(NeoBuzz.Poly.P.F1Cutoff, NeoBuzz.Poly.Params.Table[NeoBuzz.Poly.P.F1Cutoff].Raw(1400));
            v.Set(NeoBuzz.Poly.P.AmpD, NeoBuzz.Poly.Params.Table[NeoBuzz.Poly.P.AmpD].Raw(0.3));
            int step = PresetUnitsRig.Beat(120) / 4, bar = step * 16;
            int[] riff = { 40, -1, 40, 43, -1, 40, -1, 45, 40, -1, 40, 47, -1, 45, 43, -1 };
            return Poly(v, length, (e, pos) =>
            {
                for (int b = 0; b < 4; b++)
                    for (int s = 0; s < 16; s++)
                    {
                        int note = riff[s];
                        if (note < 0) continue;
                        int on = b * bar + s * step, off = on + (int)(step * 1.6);
                        if (In(on, pos)) e.NoteOn(s % 4, note, s % 4 == 0 ? 0.95f : 0.75f);
                        if (In(off, pos)) e.NoteOff(s % 4);
                    }
            });
        }

        /// <summary>A full mix: the drum loop with hats, the bass and the pad, each set to its place, 8 s at 120 BPM, peak -6 dBFS.</summary>
        static (float[] L, float[] R) FullMix()
        {
            int length = PresetUnitsRig.Beat(120) * 16;
            var (dl, dr) = PresetUnitsRig.DrumLoop(4, 120, true, out _);
            var (bl, br) = Bass(length);
            var (pl, pr) = Pad(length);
            (dl, dr) = ToPeak(dl, dr, -8); (bl, br) = ToPeak(bl, br, -11); (pl, pr) = ToPeak(pl, pr, -15);
            var l = new float[length]; var r = new float[length];
            for (int i = 0; i < length; i++) { l[i] = dl[i] + bl[i] + pl[i]; r[i] = dr[i] + br[i] + pr[i]; }
            return ToPeak(l, r, -6);
        }

        /// <summary>A sung line (Neo Harmony's test singer: a harmonic source through vowel formants) with an s after each note, 6 kHz band noise in short bursts: 9 s, peak -6 dBFS.</summary>
        static (float[] L, float[] R) SungLineWithEsses()
        {
            double[] midi = { 62, 64, 66, 64, 69, 66, 64, 62 };
            double[] morph = { 0.0, 0.3, 0.6, 0.3, 0.1, 0.5, 0.2, 0.0 };
            var notes = new SungNote[midi.Length];
            for (int i = 0; i < notes.Length; i++) notes[i] = new SungNote(0.2 + i * 1.1, 0.7, midi[i], morph[i]);
            double seconds = 0.2 + notes.Length * 1.1 + 0.3;
            var line = HarmonySinger.Sing(notes, 20, seconds, consonants: 0);
            var x = line.X;
            double pk = 1e-9; foreach (float s in x) pk = Math.Max(pk, Math.Abs(s));
            for (int i = 0; i < x.Length; i++) x[i] = (float)(x[i] / pk * 0.25);   // the voice at -12 dBFS
            // the esses: white noise through a band-pass at 6.5 kHz (Q 2) and one at 8.5 kHz, a 170 ms burst with a raised-cosine envelope, in the gap after each note
            var rng = new Random(341);
            double[] centres = { 6500, 8500, 6500, 7500, 6500, 8500, 7000, 6500 };
            for (int i = 0; i < notes.Length; i++)
            {
                int at = (int)((notes[i].Start + notes[i].Length + 0.03) * Rate), len = (int)(0.17 * Rate);
                double w0 = 2 * Math.PI * centres[i] / Rate, alpha = Math.Sin(w0) / (2 * 2.0);
                double b0 = alpha, b2 = -alpha, a0 = 1 + alpha, a1 = -2 * Math.Cos(w0), a2 = 1 - alpha;
                double x1 = 0, x2 = 0, y1 = 0, y2 = 0;
                for (int k = 0; k < len && at + k < x.Length; k++)
                {
                    double n = rng.NextDouble() * 2 - 1;
                    double y = (b0 * n + b2 * x2 - a1 * y1 - a2 * y2) / a0;
                    x2 = x1; x1 = n; y2 = y1; y1 = y;
                    double env = 0.5 - 0.5 * Math.Cos(2 * Math.PI * k / len);
                    x[at + k] += (float)(y * env * 0.9);
                }
            }
            return ToPeak(x, (float[])x.Clone(), -6);
        }

        // ---- running a preset -------------------------------------------------------------------------------

        static (float[] L, float[] R, int Latency) Through(string machine, ParamValues v, float[] l, float[] r)
        {
            var ol = new float[l.Length]; var or = new float[l.Length];
            var bl = new float[256]; var br = new float[256];
            Func<float[], float[], int, int> process;
            int latency;
            switch (machine)
            {
                case PresetUnitsRig.Gate:
                    { var e = new NeoBuzz.Gate.GateEngine(v); e.SetSampleRate(Rate); latency = e.Latency; process = (a, b, n) => { e.Process(a, b, null, null, n); return 0; }; break; }
                case PresetUnitsRig.DeEsser:
                    { var e = new NeoBuzz.DeEsser.DeEsserEngine(v); e.SetSampleRate(Rate); latency = e.Latency; process = (a, b, n) => { e.Process(a, b, n); return 0; }; break; }
                case PresetUnitsRig.Spectral:
                    { var e = new NeoBuzz.Spectral.SpectralEngine(v); e.SetSampleRate(Rate); latency = 2047; process = (a, b, n) => { e.Process(a, b, n); return 0; }; break; }
                default: throw new ArgumentException(machine);
            }
            for (int pos = 0; pos < l.Length; pos += 256)
            {
                int n = Math.Min(256, l.Length - pos);
                Array.Copy(l, pos, bl, 0, n); Array.Copy(r, pos, br, 0, n);
                process(bl, br, n);
                Array.Copy(bl, 0, ol, pos, n); Array.Copy(br, 0, or, pos, n);
            }
            return (ol, or, latency);
        }

        static int NewClicks(float[] sl, float[] sr, float[] ol, float[] or, int latency)
        {
            var source = ClickDetector.Find(sl, sr);
            return ClickDetector.Find(ol, or).Count(c => !source.Any(s => Math.Abs(s + latency - c) < 96));
        }

        static void WriteWav24(string path, float[] l, float[] r)
        {
            using var f = File.Create(path);
            using var w = new BinaryWriter(f);
            int n = l.Length, bytes = n * 6;
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + bytes); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16); w.Write((short)1); w.Write((short)2); w.Write(Rate); w.Write(Rate * 6); w.Write((short)6); w.Write((short)24);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(bytes);
            void Sample(float s) { int v = Math.Clamp((int)Math.Round(s * 8388607.0), -8388608, 8388607); w.Write((byte)(v & 0xFF)); w.Write((byte)((v >> 8) & 0xFF)); w.Write((byte)((v >> 16) & 0xFF)); }
            for (int i = 0; i < n; i++) { Sample(l[i]); Sample(r[i]); }
        }

        static string Changes(string machine, string preset) =>
            string.Join("; ", PresetUnitsRig.Fixes.Where(f => f.Machine == machine && f.Preset == preset && !f.MeansTheEnd)
                .Select(f => $"{f.Param} {Fmt(f.Old)} → {Fmt(f.New)}"));

        static string Fmt(double s) => s >= 1 ? $"{s:0.##} s" : $"{s * 1000:0.##} ms";

        static string DyeFile([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "Machines", "DyeEssence", "Dye Essence.prs.xml"));

        /// <summary>RMS of (a minus b) against the RMS of a, both channels, in dB: -6 dB or more is plainly audible, -20 dB is a faint difference.</summary>
        static double DiffDb(float[] al, float[] ar, float[] bl, float[] br)
        {
            double d = 0, s = 1e-30;
            for (int i = 0; i < al.Length; i++) { d += Math.Pow(al[i] - (double)bl[i], 2) + Math.Pow(ar[i] - (double)br[i], 2); s += (double)al[i] * al[i] + (double)ar[i] * ar[i]; }
            return 10 * Math.Log10(d / s + 1e-30);
        }

        static string Json(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

        // ---- the pack -----------------------------------------------------------------------------------------

        [Test, Explicit("writes the local listening pack")]
        public void Pack()
        {
            string dir = Environment.GetEnvironmentVariable("NEO_PRESET_UNITS_PACK");
            Assert.That(dir, Is.Not.Null.And.Not.Empty, "NEO_PRESET_UNITS_PACK names the folder");
            Directory.CreateDirectory(dir);

            var (drumL, drumR) = PresetUnitsRig.DrumLoop(4, 60, false, out _);
            (drumL, drumR) = ToPeak(drumL, drumR, -6);
            var (hatL, hatR) = PresetUnitsRig.DrumLoop(4, 120, true, out _);
            (hatL, hatR) = ToPeak(hatL, hatR, -6);
            var sung = SungLineWithEsses();
            var mix = FullMix();
            var pad = Pad(PresetUnitsRig.Beat(120) * 16);
            pad = ToPeak(pad.L, pad.R, -6);
            // Every source starts after 250 ms of silence: a hit at sample 0 is not a click the detector can see in the source, but is one once a machine delays it.
            static (float[] L, float[] R) Lead((float[] L, float[] R) s) => (new float[Rate / 4].Concat(s.L).ToArray(), new float[Rate / 4].Concat(s.R).ToArray());
            (drumL, drumR) = Lead((drumL, drumR)); (hatL, hatR) = Lead((hatL, hatR)); sung = Lead(sung); mix = Lead(mix); pad = Lead(pad);
            var sources = new Dictionary<string, (float[] L, float[] R, string Name)>
            {
                ["drums"] = (drumL, drumR, "kick and snare loop, 60 BPM, 4 bars, Neo Drums \"Classic — Punchy Kit\", peak -6 dBFS, 250 ms of silence first"),
                ["hats"] = (hatL, hatR, "drum loop with closed hats, 120 BPM, 4 bars, Neo Drums \"Classic — Punchy Kit\", peak -6 dBFS"),
                ["sung"] = (sung.L, sung.R, "sung line with an s after each note (synthetic singer plus band noise at 6.5 to 8.5 kHz), 9 s, peak -6 dBFS"),
                ["mix"] = (mix.L, mix.R, "full mix: drum loop with hats, saw bass, pad chords (Am F C G), 120 BPM, 8 s, peak -6 dBFS"),
                ["pad"] = (pad.L, pad.R, "Neo Poly \"Pad — Warm Strings\", Am F C G, 120 BPM, 8 s, peak -6 dBFS"),
            };

            var items = new List<Item>();
            string[] gateListen =
            {
                "the gate shuts between the hits: the tail of each hit is cut off cleanly after a short hold, and the room goes silent before the next hit; the other version stays open, so the tails run on and the silence never comes",
            };
            foreach (var p in PresetUnitsRig.Presets(PresetUnitsRig.Gate)) items.Add(new Item(PresetUnitsRig.Gate, p, "drums", gateListen[0]));
            foreach (var p in PresetUnitsRig.Presets(PresetUnitsRig.DeEsser))
            {
                items.Add(new Item(PresetUnitsRig.DeEsser, p, "sung", "the esses after each note: one version takes the hiss out in step with each s (short attack, quick release), the other reacts later or lets go too slowly and dulls the vowel after it"));
                if (p.StartsWith("Drums")) items.Add(new Item(PresetUnitsRig.DeEsser, p, "hats", "the hats and cymbals: how fast the harshness comes in and lets go"));
            }
            foreach (var p in PresetUnitsRig.Presets(PresetUnitsRig.Spectral))
            {
                items.Add(new Item(PresetUnitsRig.Spectral, p, "mix", "how fast the cuts follow the music: a short release lets the tone come back at once, a long one keeps it dull after the cause has gone"));
                items.Add(new Item(PresetUnitsRig.Spectral, p, "pad", "the chord changes: how quickly the cuts let go after each change"));
            }
            items.Add(new Item(PresetUnitsRig.Dye, "Texture — Bell Shimmer Bed", "chord", "the held chord: the grain length of the bell layer, long coarse grains against shorter, finer ones"));

            // New in slot A in exactly half the items (+-1), by a seeded shuffle.
            var newInA = new bool[items.Count];
            for (int i = 0; i < newInA.Length; i++) newInA[i] = i < newInA.Length / 2;
            var rng = new Random(341);
            for (int i = newInA.Length - 1; i > 0; i--) { int j = rng.Next(i + 1); (newInA[i], newInA[j]) = (newInA[j], newInA[i]); }
            Assert.That(Math.Abs(newInA.Count(b => b) - (items.Count - newInA.Count(b => b))), Is.LessThanOrEqualTo(1));

            var readme = new StringBuilder();
            var key = new StringBuilder("{\n  \"seed\": 341,\n  \"items\": [\n");
            readme.AppendLine("# Factory presets typed in the wrong unit: blind A/B listening pack (CR36, issue 341)");
            readme.AppendLine();
            readme.AppendLine("Local only, not committed. Each item is two files, `NN-a.wav` and `NN-b.wav`: the same preset on the same source, once with the values it had until now (milliseconds typed into parameters in seconds, which the old generator clamped to the range end) and once with the values it was meant to have. Which is which is in `key.json`; the New version is A in half the items (seeded shuffle).");
            readme.AppendLine();
            readme.AppendLine("Files: 48 kHz, 24-bit PCM stereo WAV. Every pair is matched by integrated loudness, ITU-R BS.1770-4 (both files within 0.1 LU, K-weighted, gated, the two channels summed), then one common gain brings the louder peak to -3 dBFS. Click detector (`ClickDetector.Find`, second difference against its local mean) on every file, counting only clicks the source does not have itself (a source click is looked for again after the machine's latency). \"A minus B\" is the RMS of the difference of the two files against the RMS of A, after the matching (-6 dB or more is plainly different, below -20 dB a faint difference).");
            readme.AppendLine();
            readme.AppendLine("Sources:");
            foreach (var s in items.Select(i => i.Source).Distinct()) readme.AppendLine($"- {s}: {(s == "chord" ? "Dye Essence, the held chord C3 E3 G3 B3 (held 4 s, released, 6 s) through the machine's own synth" : sources[s].Name)}");
            readme.AppendLine();
            readme.AppendLine("| Item | Machine | Preset | Source | What changed in the values | What to listen for | Peak a | Peak b | Integrated a | Integrated b | A minus B | Clicks a | Clicks b |");
            readme.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|");
            int clicksNew = 0, clicksOld = 0, index = 0;
            foreach (var it in items)
            {
                index++;
                string id = index.ToString("00");
                var now = PresetUnitsRig.Shipped(it.Machine, it.Preset);
                var then = PresetUnitsRig.Before(it.Machine, it.Preset);
                float[] nl, nr, ol, or; int latency; float[] sl, sr;
                if (it.Machine == PresetUnitsRig.Dye)
                {
                    var file = DyeFile();
                    var vals = (ParamValues v) => Enumerable.Range(0, v.Table.Length).ToDictionary(i => i, i => v[i]);
                    nl = PresetTests.RenderDyePreset(file, it.Preset, vals(now), null, Rate * 6); nr = (float[])nl.Clone();
                    ol = PresetTests.RenderDyePreset(file, it.Preset, vals(then), null, Rate * 6); or = (float[])ol.Clone();
                    sl = sr = new float[nl.Length]; latency = 0;
                }
                else
                {
                    var src = sources[it.Source];
                    sl = src.L; sr = src.R;
                    (nl, nr, latency) = Through(it.Machine, now, sl, sr);
                    (ol, or, _) = Through(it.Machine, then, sl, sr);
                }
                // Loudness-match New to Old (BS.1770-4), then one common gain: the higher peak at -3 dBFS. The absolute gate at -70 LUFS is not scale-free, so the
                // match is refined on the final files until the two agree to 0.01 LU.
                double matchDb = Bs1770.Integrated(ol, or) - Bs1770.Integrated(nl, nr), common = 0, lnew = 0, lold = 0;
                float[] fnl = nl, fnr = nr, fol = ol, f_or = or;
                for (int iter = 0; iter < 30; iter++)
                {
                    var ml = Scale(nl, matchDb); var mr = Scale(nr, matchDb);
                    common = -3.0 - 20 * Math.Log10(Math.Max(PeakOf(ml, mr), PeakOf(ol, or)));
                    fnl = Scale(ml, common); fnr = Scale(mr, common); fol = Scale(ol, common); f_or = Scale(or, common);
                    lnew = Bs1770.Integrated(fnl, fnr); lold = Bs1770.Integrated(fol, f_or);
                    if (Math.Abs(lnew - lold) < 0.01) break;
                    matchDb += lold - lnew;
                }
                nl = fnl; nr = fnr; ol = fol; or = f_or;
                Assert.That(Math.Abs(lnew - lold), Is.LessThan(0.1), $"{id} loudness matched");
                bool a = newInA[index - 1];
                var (al, ar) = a ? (nl, nr) : (ol, or);
                var (bl, br) = a ? (ol, or) : (nl, nr);
                int ca = NewClicks(sl, sr, al, ar, latency), cb = NewClicks(sl, sr, bl, br, latency);
                if (it.Machine == PresetUnitsRig.Dye) { ca = ClickDetector.Find(al, ar).Count; cb = ClickDetector.Find(bl, br).Count; }
                int cNew = a ? ca : cb, cOld = a ? cb : ca;
                clicksNew += cNew; clicksOld += cOld;
                WriteWav24(Path.Combine(dir, id + "-a.wav"), al, ar); WriteWav24(Path.Combine(dir, id + "-b.wav"), bl, br);
                double pa = 20 * Math.Log10(PeakOf(al, ar)), pb = 20 * Math.Log10(PeakOf(bl, br));
                readme.AppendLine($"| {id} | {it.Machine} | {it.Preset} | {it.Source} | {Changes(it.Machine, it.Preset)} | {it.Listen} | {pa:0.0} dBFS | {pb:0.0} dBFS | {(a ? lnew : lold):0.00} LUFS | {(a ? lold : lnew):0.00} LUFS | {DiffDb(nl, nr, ol, or):0.0} dB | {ca} | {cb} |");
                key.AppendLine($"    {{ \"item\": \"{id}\", \"a\": \"{(a ? "new" : "old")}\", \"b\": \"{(a ? "old" : "new")}\", \"machine\": \"{Json(it.Machine)}\", \"preset\": \"{Json(it.Preset)}\", \"source\": \"{it.Source}\", \"changes\": \"{Json(Changes(it.Machine, it.Preset))}\", \"gainOfNewBeforeCommonGainDb\": {matchDb:0.00}, \"commonGainDb\": {common:0.00}, \"clicksNew\": {cNew}, \"clicksOld\": {cOld} }}{(index < items.Count ? "," : "")}");
            }
            key.AppendLine("  ]"); key.AppendLine("}");
            int inA = newInA.Count(b => b);
            readme.AppendLine();
            readme.AppendLine($"Click detector, all {items.Count * 2} files: {clicksNew} new clicks in the New versions, {clicksOld} in the Old versions (every source starts after 250 ms of silence, so a first hit is not seen as a click once a machine delays it). New version in slot A: {inA} of {items.Count} items.");
            readme.AppendLine();
            readme.AppendLine("One value is not what the preset typed: Neo Spectral \"Guitar — Tame Boxiness\" was typed with a High limit of 900 Hz, but the limit starts at 2 kHz, so it stays at 2 kHz (it was already clamped there) and is not in this pack's changes.");
            File.WriteAllText(Path.Combine(dir, "README.md"), readme.ToString());
            File.WriteAllText(Path.Combine(dir, "key.json"), key.ToString());
            TestContext.Out.WriteLine(readme.ToString());
            Assert.That(clicksNew, Is.EqualTo(0), "no new clicks in any New render");
        }
    }
}
