// The listening pack of AW4c (round 5): --pack4c OUT WARPTOOL ONNX N SELECT_SEED DIR[:SET] ... Each DIR holds NAME.wav / NAME.json items (tools/aw2/fetch.py's), of which the test half is
// read. Every clip is cut as Pack4 cuts it (AW4_SECONDS from 10 s, 15 by default) and analysed twice on the cut: today's auto-warp (as main has it) and the hybrid (today's beats, the
// network's vote on bar 1 and the bar lines, at the minimum strength of the code). Of the clips whose bar 1 differs between the two (and that are CC BY or CC0), N are taken by a seeded
// shuffle (at most N/4 rounded up from one set) and rendered twice with the same render (Pack5.Render: the audio warped by the markers at the render tempo, Signalsmith Stretch, and a click
// on the grid with a higher, louder tick on each bar line). Files: NN-name--hyb.wav and NN-name--today.wav; pack-info.tsv has what tools/aw2/aw4cpack.py needs (tempo, source, licence, phases,
// the vote's strength, whether each bar 1 is right against the annotation, the click detector's counts). How many clips differ in all is in pack-log.txt.
using System.Globalization;
using System.Text.Json;
using NeoBuzz.PitchEval;
using ReBuzz.Core.Clips;

namespace NeoBuzz.AutoWarpEval
{
    internal static class Pack4c
    {
        sealed record Cand(string Set, string Name, string Wav, float[] W, int Rate, double Song, string Source, string Licence, AutoWarpResult Today, AutoWarpResult Hyb, bool TodayRight, bool HybRight, bool TodayLevel, bool HybLevel);

        public static int Run(string[] a, int at)
        {
            if (a.Length < at + 6) { Console.Error.WriteLine("--pack4c OUT WARPTOOL ONNX N SEED DIR[:SET] ..."); return 2; }
            string outDir = a[at], warp = a[at + 1];
            var bt = Aw4Commands.LoadNet(a[at + 2]);
            int want = int.Parse(a[at + 3], CultureInfo.InvariantCulture), seed = int.Parse(a[at + 4], CultureInfo.InvariantCulture);
            Directory.CreateDirectory(outDir);
            var aw2 = Aw2Commands.LoadModel("embedded");
            double seconds = double.Parse(Environment.GetEnvironmentVariable("AW4_SECONDS") ?? "15", CultureInfo.InvariantCulture);
            var log = new List<string>();
            var cands = new List<Cand>();
            int seen = 0, noLicence = 0;
            for (int d = at + 5; d < a.Length; d++)
            {
                string dir = a[d], set = Path.GetFileName(dir.TrimEnd('/'));
                if (dir.Contains(':')) { set = dir[(dir.LastIndexOf(':') + 1)..]; dir = dir[..dir.LastIndexOf(':')]; }
                foreach (var wav in Directory.GetFiles(dir, "*.wav").OrderBy(f => f, StringComparer.Ordinal))
                {
                    string json = Path.ChangeExtension(wav, ".json");
                    if (!File.Exists(json)) continue;
                    using var doc = JsonDocument.Parse(File.ReadAllText(json));
                    var root = doc.RootElement;
                    if ((root.TryGetProperty("split", out var sp) ? sp.GetString() : "") != "test") continue;
                    string licence = root.TryGetProperty("licence", out var l) ? l.GetString() ?? "" : "", source = root.TryGetProperty("source", out var s) ? s.GetString() ?? "" : "";
                    string lu = licence.ToUpperInvariant();
                    if (!(lu.Contains("CC0") || lu.Contains("CC-BY") || lu.Contains("CC BY") || lu.Contains("PUBLIC DOMAIN")) || lu.Contains("NC") || lu.Contains("ND") || lu.Contains("MEASURE")) { noLicence++; continue; }
                    seen++;
                    double[] gtB = root.GetProperty("beats").EnumerateArray().Select(e => e.GetDouble()).ToArray();
                    double[] gtD = root.GetProperty("downbeats").EnumerateArray().Select(e => e.GetDouble()).ToArray();
                    var (x, rate) = Wav.Read(wav);
                    int s0 = Math.Min(x.Length / 4, 10 * rate), len = Math.Min(x.Length - s0, (int)(seconds * rate));
                    if (len < 8 * rate) continue;
                    var w = new float[len];
                    Array.Copy(x, s0, w, 0, len);
                    var srcT = new AudioSource(w, w, rate);
                    BeatTrack today; AutoWarpResult rToday;
                    using (BeatThis.Scope(null)) using (BeatModel.Scope(aw2)) { today = BeatTracker.Of(srcT); rToday = AudioAnalysis.AutoWarp(srcT, 4); }
                    if (!rToday.Found) continue;
                    var srcH = new AudioSource(w, w, rate);
                    var net = BeatThisTracker.TrackFrom(srcH, BeatThisTracker.Run(srcH, bt));
                    var hint = net == null ? null : BeatThisTracker.HintOf(net);
                    var rHyb = AudioAnalysis.FromTrack(srcT, today, 4, 0, hint);
                    if (!rHyb.Found || !(rHyb.PhaseFromNetwork || rHyb.OctaveKind != 0)) continue;
                    // The render tempo: the annotation's, folded to 80..160 and rounded to 5 BPM.
                    var gap = gtB.Zip(gtB.Skip(1), (p, q) => q - p).OrderBy(v => v).ToArray();
                    double bpm = gap.Length == 0 ? 120 : 60 / gap[gap.Length / 2];
                    while (bpm < 80) bpm *= 2;
                    while (bpm >= 160) bpm /= 2;
                    double song = Math.Round(bpm / 5) * 5;
                    // Bar 1 against the annotation, on the cut: the first annotated downbeat in it (from 1 s on) has a bar line of the grid within 70 ms.
                    double t0 = s0 / (double)rate;
                    var first = gtD.Where(v => v >= t0 + 1.0 && v < t0 + seconds - 1.0).Select(v => v - t0).DefaultIfEmpty(double.NaN).First();
                    bool Right(AutoWarpResult r) => !double.IsNaN(first) && Aw3Commands.Describe(srcT, r, rate, 4)["downbeats"] is double[] ds && ds.Any(v => Math.Abs(v - first) <= 0.07);
                    // The metrical level against the annotation: the median gap of the grid's beats within 12 % of the annotated beats' (not half, not double).
                    double annGap = gap.Length == 0 ? 0 : gap[gap.Length / 2];
                    bool Level(AutoWarpResult r)
                    {
                        if (annGap <= 0 || Aw3Commands.Describe(srcT, r, rate, 4)["beats"] is not double[] bs || bs.Length < 3) return false;
                        var g = bs.Zip(bs.Skip(1), (p, q) => q - p).OrderBy(v => v).ToArray();
                        return Math.Abs(g[g.Length / 2] / annGap - 1) <= 0.12;
                    }
                    cands.Add(new Cand(set, Path.GetFileNameWithoutExtension(wav), wav, w, rate, song, source, licence, rToday, rHyb, Right(rToday), Right(rHyb), Level(rToday), Level(rHyb)));
                }
            }
            log.Add($"clips read (test half, CC BY or CC0): {seen}; set aside for another licence: {noLicence}; whose bar 1 or metrical level the hybrid changes on the cut: {cands.Count} (the level: {cands.Count(c => c.Hyb.OctaveKind != 0)})");
            foreach (var g in cands.GroupBy(c => c.Set)) log.Add($"  {g.Key}: {g.Count()} (hybrid's bar 1 right {g.Count(c => c.HybRight)}, today's right {g.Count(c => c.TodayRight)}; level changed {g.Count(c => c.Hyb.OctaveKind != 0)}: hybrid's level right {g.Count(c => c.Hyb.OctaveKind != 0 && c.HybLevel)}, today's {g.Count(c => c.Hyb.OctaveKind != 0 && c.TodayLevel)})");
            // A seeded shuffle, at most ceil(N/4) from one set (a rule of the pack: no one set fills it).
            var rng = new Random(seed);
            var order = cands.OrderBy(c => c.Set, StringComparer.Ordinal).ThenBy(c => c.Name, StringComparer.Ordinal).OrderBy(_ => rng.Next()).ToList();
            int cap = (want + 3) / 4;
            var pick = new List<Cand>();
            var done = new Dictionary<Cand, (float[] cT, float[] cH, int kt, int kh, double tT, double tH)>();
            var clicky = new List<string>();
            // Rendering is part of the choice: a clip whose hybrid render has clicks that today's has not is set aside (the pack's rule: no clicks beyond what both share).
            bool Clean(Cand c)
            {
                if (done.ContainsKey(c)) return true;
                if (clicky.Contains(c.Name)) return false;
                // Each version at its own tempo, the one it found, with no fold: the music plays at its natural speed and the level shows only as the click's rate and the bar length.
                double tT = RenderTempo(c.Today, c.Song), tH = RenderTempo(c.Hyb, c.Song);
                // Both over the same source span: from the later of the two first bar lines to the end of the excerpt. Each keeps its own tempo; a click may start mid-bar in one of them.
                var mT = Markers(c.W, c.Rate, c.Today, tT); var mH = Markers(c.W, c.Rate, c.Hyb, tH);
                double from = Math.Max(FirstBar(mT), FirstBar(mH));
                var (yT, cT) = Pack5.Render(c.W, c.Rate, From(mT, from), tT, warp);
                var (yH, cH) = Pack5.Render(c.W, c.Rate, From(mH, from), tH, warp);
                int kt = Pack5.Clicks(yT, c.Rate), kh = Pack5.Clicks(yH, c.Rate);
                // A check, not a filter: a pair whose two lengths differ by more than 5% is reported (the pack's log and KEY), not set aside.
                if (Math.Abs(yT.Length / (double)yH.Length - 1) > 0.05) log.Add($"LENGTH CHECK FAILED (not set aside): {c.Name} ({c.Set}), {yT.Length / (double)c.Rate:0.00} s against {yH.Length / (double)c.Rate:0.00} s");
                if (kh > kt) { clicky.Add(c.Name); log.Add($"set aside, clicks (today {kt}, hybrid {kh}): {c.Name} ({c.Set})"); return false; }
                done[c] = (cT, cH, kt, kh, tT, tH);
                return true;
            }
            int minLevel = 3;                                                                  // AW4d: at least this many where the level switched (fewer if the clean sources have fewer)
            foreach (var c in order) if (pick.Count(p => p.Hyb.OctaveKind != 0) < minLevel && c.Hyb.OctaveKind != 0 && pick.Count < want && pick.Count(p => p.Set == c.Set) < cap && Clean(c)) pick.Add(c);
            foreach (var c in order) if (pick.Count < want && !pick.Contains(c) && pick.Count(p => p.Set == c.Set) < cap && Clean(c)) pick.Add(c);
            foreach (var c in order) if (pick.Count < want && !pick.Contains(c) && Clean(c)) pick.Add(c);          // fewer sets than that: the cap gives way
            log.Add($"taken: {pick.Count} of {want} wanted (seed {seed}, at most {cap} from one set), {pick.Count(c => c.Hyb.OctaveKind != 0)} where the level switched, {clicky.Count} set aside for clicks");
            var rows = new List<string> { "n\tname\tset\tsource\tlicence\tsong_bpm\ttoday_phase\thyb_phase\tstrength\ttoday_right\thyb_right\tclicks_today\tclicks_hyb\tbpm\tmarkers_today\tmarkers_hyb\trender_today\trender_hyb\tsecs_today\tsecs_hyb\toct_kind\ttoday_level_right\thyb_level_right" };
            int n = 0;
            foreach (var c in pick)
            {
                n++;
                var (cT, cH, kt, kh, tT, tH) = done[c];
                Pack.WriteWav(Path.Combine(outDir, $"{n:00}-{c.Name}--today.wav"), cT, c.Rate);
                Pack.WriteWav(Path.Combine(outDir, $"{n:00}-{c.Name}--hyb.wav"), cH, c.Rate);
                rows.Add(string.Join("\t", n, c.Name, c.Set, c.Source, c.Licence, c.Song.ToString(CultureInfo.InvariantCulture), c.Today.Phase, c.Hyb.Phase, c.Hyb.VoteStrength.ToString("0.000", CultureInfo.InvariantCulture),
                    c.TodayRight ? "yes" : "no", c.HybRight ? "yes" : "no", kt, kh, c.Today.Bpm.ToString("0.0", CultureInfo.InvariantCulture), c.Today.Markers.Count, c.Hyb.Markers.Count, tT.ToString("0.0", CultureInfo.InvariantCulture), tH.ToString("0.0", CultureInfo.InvariantCulture), (cT.Length / (double)c.Rate).ToString("0.00", CultureInfo.InvariantCulture), (cH.Length / (double)c.Rate).ToString("0.00", CultureInfo.InvariantCulture), c.Hyb.OctaveKind, c.TodayLevel ? "yes" : "no", c.HybLevel ? "yes" : "no"));
                log.Add($"{n:00}-{c.Name} ({c.Set}): render {tT:0.0} / {tH:0.0} BPM (today / hybrid), today's bar 1 on beat {c.Today.Phase} ({(c.TodayRight ? "right" : "wrong")}), the hybrid's on beat {c.Hyb.Phase} ({(c.HybRight ? "right" : "wrong")}), vote strength {c.Hyb.VoteStrength:0.000}; clicks today {kt} hybrid {kh}");
            }
            File.WriteAllLines(Path.Combine(outDir, "pack-info.tsv"), rows);
            File.WriteAllLines(Path.Combine(outDir, "pack-log.txt"), log);
            Console.WriteLine(string.Join("\n", log));
            return 0;
        }

        /// <summary>The sample of the first marker at or after beat 0 (where Pack5.Render starts).</summary>
        static double FirstBar(List<(double Sample, double Beat)> m)
        {
            int i = m.FindIndex(x => x.Beat >= -0.01);
            return m[i < 0 || i + 1 >= m.Count ? 0 : i].Sample;
        }

        /// <summary>The markers from a source sample on: one at that sample (its beat on the map) and the markers after it.</summary>
        static List<(double Sample, double Beat)> From(List<(double Sample, double Beat)> m, double sample)
        {
            int i = 0;
            while (i + 2 < m.Count && m[i + 1].Sample <= sample) i++;
            var a = m[i]; var b = m[i + 1];
            double beat = a.Beat + (sample - a.Sample) * (b.Beat - a.Beat) / (b.Sample - a.Sample);
            var r = new List<(double Sample, double Beat)> { (sample, beat) };
            foreach (var x in m) if (x.Sample > sample + 1e-6) r.Add(x);
            return r;
        }

        /// <summary>The tempo a version is rendered at: the one it found (AW4d: no fold to 80..160, so a version at the annotated level is not stretched against one at another).</summary>
        static double RenderTempo(AutoWarpResult r, double fallback) => r.Bpm > 0 ? r.Bpm : fallback;

        /// <summary>What the app has after auto-warp: its markers, or the clip's own straight line (from the tempo found) when there are none (as Pack5 has it).</summary>
        static List<(double Sample, double Beat)> Markers(float[] w, int rate, AutoWarpResult r, double song) => WarpMath.Effective(r.Markers, w.Length, rate, r.Bpm > 0 ? r.Bpm : song);
    }
}
