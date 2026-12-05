// AW4c of the evaluation tool (docs/specs/neo-audio.md, AW4c as built): auto-warp as a hybrid. Today's auto-warp finds the beats, the tempo and the octave; the pretrained network's downbeats
// vote on where bar 1 and the bar lines are.
//   --hybrid DIR SET ONNX OUT [--half h] [--limit n] [--tau T] [--onsets]
//                          for each NAME.wav / NAME.json of DIR: "aw2" (today's auto-warp, as main has it), "hyb0" (the hybrid taking every vote, whatever its strength), "hyb" (the hybrid as the
//                          app has it: a vote under --tau, default AudioAnalysis.BarVoteMin, keeps today's bar 1), "aw4" (the network alone, AW4b), in the schema of --aw4, with the vote's
//                          strength, the phases, whether the hybrid's tracker beats, tempo and steadiness are those of today's (bit for bit) and the time each took.
//   --main-ref DIR SET OUT [--half h] [--limit n]
//                          for each file: a hash of the bits of today's tracker beats, the tempo and the steadiness of today's auto-warp. Built with this branch and with origin/main (the pitch-eval job
//                          copies this file into main's tree), and compared by tools/aw2/aw4cscore.py: the beat times must be the same bit for bit.
// This file compiles against main's API too (BeatTracker.Of, AudioAnalysis.AutoWarp, BeatModel.Scope), for --main-ref; the hybrid command is behind AW4C.
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using NeoBuzz.PitchEval;
using ReBuzz.Core.Clips;

namespace NeoBuzz.AutoWarpEval
{
    internal static class Aw4cCommands
    {
        static string Hash(double[] v)
        {
            var b = new byte[v.Length * 8];
            for (int i = 0; i < v.Length; i++) BitConverter.TryWriteBytes(b.AsSpan(i * 8, 8), BitConverter.DoubleToInt64Bits(v[i]));
            return Convert.ToHexString(SHA256.HashData(b))[..16];
        }

        static bool Same(double[] a, double[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (BitConverter.DoubleToInt64Bits(a[i]) != BitConverter.DoubleToInt64Bits(b[i])) return false;
            return true;
        }

        sealed record Item(string Wav, string Set, string Name, string Half, int Bpb, double[] GtB, double[] GtD);

        static IEnumerable<Item> Items(string dir, string set, string halfFilter, int limit)
        {
            int n = 0;
            foreach (var wav in Directory.GetFiles(dir, "*.wav").OrderBy(f => f, StringComparer.Ordinal))
            {
                string json = Path.ChangeExtension(wav, ".json");
                if (!File.Exists(json)) continue;
                using var doc = JsonDocument.Parse(File.ReadAllText(json));
                var root = doc.RootElement;
                string sp = root.TryGetProperty("split", out var s0) ? s0.GetString() : "";
                string half = sp == "train" ? "dev" : sp == "val" ? "val" : "test";
                if (halfFilter != null && !halfFilter.Split(',').Contains(half)) continue;
                if (n++ >= limit) yield break;
                double[] gtB = root.GetProperty("beats").EnumerateArray().Select(e => e.GetDouble()).ToArray();
                double[] gtD = root.GetProperty("downbeats").EnumerateArray().Select(e => e.GetDouble()).ToArray();
                int bpb = root.TryGetProperty("beats_per_bar", out var pb) ? pb.GetInt32() : 4;
                yield return new Item(wav, set, Path.GetFileNameWithoutExtension(wav), half, bpb, gtB, gtD);
            }
        }

        public static int MainRef(string[] a, int at)
        {
            if (a.Length < at + 3) { Console.Error.WriteLine("--main-ref DIR SET OUT [--half h] [--limit n]"); return 2; }
            string dir = a[at], set = a[at + 1], outPath = a[at + 2], half = null;
            int limit = int.MaxValue;
            for (int i = at + 3; i < a.Length; i++)
                if (a[i] == "--half") half = a[++i]; else if (a[i] == "--limit") limit = int.Parse(a[++i], CultureInfo.InvariantCulture);
            var aw2 = Aw2Commands.LoadModel("embedded");
            var rows = new List<Dictionary<string, object>>();
            foreach (var it in Items(dir, set, half, limit))
            {
                var (x, rate) = Wav.Read(it.Wav);
                var src = new AudioSource(x, x, rate);
                BeatTrack track; AutoWarpResult r;
                using (BeatModel.Scope(aw2))
                {
                    track = BeatTracker.Of(src);
                    r = AudioAnalysis.AutoWarp(src, it.Bpb);
                }
                rows.Add(new Dictionary<string, object>
                {
                    ["set"] = it.Set, ["name"] = it.Name, ["half"] = it.Half, ["found"] = r.Found, ["beats"] = track.Beats.Length, ["beats_hash"] = Hash(track.Beats),
                    ["bpm_bits"] = BitConverter.DoubleToInt64Bits(r.Bpm).ToString(CultureInfo.InvariantCulture), ["steady"] = r.Steady, ["loop"] = r.Loop, ["markers"] = r.Markers.Count,
                });
            }
            File.WriteAllText(outPath, JsonSerializer.Serialize(rows));
            Console.WriteLine($"{rows.Count} files -> {outPath}");
            return 0;
        }
#if AW4C
        public static int Run(string[] a, int at)
        {
            if (a.Length < at + 4) { Console.Error.WriteLine("--hybrid DIR SET ONNX OUT [--half h] [--limit n] [--tau T] [--onsets]"); return 2; }
            string dir = a[at], set = a[at + 1], onnx = a[at + 2], outPath = a[at + 3], half = null;
            int limit = int.MaxValue;
            bool onsets = false;
            double tau = AudioAnalysis.BarVoteMin;
            for (int i = at + 4; i < a.Length; i++)
            {
                switch (a[i])
                {
                    case "--half": half = a[++i]; break;
                    case "--limit": limit = int.Parse(a[++i], CultureInfo.InvariantCulture); break;
                    case "--tau": tau = double.Parse(a[++i], CultureInfo.InvariantCulture); break;
                    case "--onsets": onsets = true; break;
                }
            }
            var bt = Aw4Commands.LoadNet(onnx);
            var aw2 = Aw2Commands.LoadModel("embedded");
            var rows = new List<Dictionary<string, object>>();
            foreach (var it in Items(dir, set, half, limit))
            {
                var (x, rate) = Wav.Read(it.Wav);
                var item = new Dictionary<string, object> { ["set"] = it.Set, ["name"] = it.Name, ["half"] = it.Half, ["bpb"] = it.Bpb, ["seconds"] = Math.Round(x.Length / (double)rate, 2), ["gt_beats"] = Aw3Commands.Round(it.GtB), ["gt_downbeats"] = Aw3Commands.Round(it.GtD) };
                var res = new Dictionary<string, object>();
                var ms = new Dictionary<string, double>();

                // Today's auto-warp, as main has it: the AW2 network (or AW1's DSP where it is not sure), no vote.
                var s2 = new AudioSource(x, x, rate);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                BeatTrack today; AutoWarpResult r2;
                using (BeatThis.Scope(null)) using (BeatModel.Scope(aw2))
                {
                    today = BeatTracker.Of(s2);
                    r2 = AudioAnalysis.AutoWarp(s2, it.Bpb);
                }
                ms["aw2"] = sw.Elapsed.TotalMilliseconds;
                res["aw2"] = Aw3Commands.Describe(s2, r2, rate, it.Bpb);

                // The network, once: its beats as AW4b has them (the "aw4" variant) and its downbeats as the vote counts them.
                var s4 = new AudioSource(x, x, rate);
                sw.Restart();
                var act = BeatThisTracker.Run(s4, bt);
                var netTrack = BeatThisTracker.TrackFrom(s4, act);
                var hint = netTrack == null ? null : BeatThisTracker.HintOf(netTrack);
                ms["network"] = sw.Elapsed.TotalMilliseconds;
                var r4 = netTrack == null ? new AutoWarpResult { BeatsPerBar = it.Bpb } : AudioAnalysis.FromTrack(s4, netTrack, it.Bpb);
                var d4 = Aw3Commands.Describe(s4, r4, rate, it.Bpb); d4["source"] = r4.Source;
                res["aw4"] = d4;

                // The hybrid: today's track and today's result, the bar lines from the vote, and (AW4d) the metrical level from the network when it is confident. All at their loosest here, the scorer
                // applies the minimums: hyb0 takes every vote and keeps today's level (AW4c); oct0 takes the network's level when its period is 2x or 0.5x today's and keeps that level's own bar 1; octv takes
                // the level and every vote; hyb is the app's (the minimums as set, --tau and the code's octave minimum).
                double was = AudioAnalysis.BarVoteMin, wasO = AudioAnalysis.OctaveMin;
                try
                {
                    AudioAnalysis.BarVoteMin = 0; AudioAnalysis.OctaveMin = 2;
                    sw.Restart();
                    var h0 = AudioAnalysis.FromTrack(s2, today, it.Bpb, 0, hint);
                    ms["hyb0"] = sw.Elapsed.TotalMilliseconds;
                    res["hyb0"] = Aw3Commands.Describe(s2, h0, rate, it.Bpb);
                    AudioAnalysis.OctaveMin = 0;
                    var ov = AudioAnalysis.FromTrack(s2, today, it.Bpb, 0, hint);
                    AudioAnalysis.BarVoteMin = 2;
                    var o0 = AudioAnalysis.FromTrack(s2, today, it.Bpb, 0, hint);
                    res["octv"] = Aw3Commands.Describe(s2, ov, rate, it.Bpb);
                    res["oct0"] = Aw3Commands.Describe(s2, o0, rate, it.Bpb);
                    AudioAnalysis.BarVoteMin = tau; AudioAnalysis.OctaveMin = wasO;
                    var h = AudioAnalysis.FromTrack(s2, today, it.Bpb, 0, hint);
                    res["hyb"] = Aw3Commands.Describe(s2, h, rate, it.Bpb);
                    var vote = new Dictionary<string, object>
                    {
                        ["strength"] = Math.Round(h0.VoteStrength, 4), ["today_phase"] = h0.TodayPhase, ["vote_phase"] = h0.Phase, ["moved"] = h0.PhaseFromNetwork, ["moved_at_tau"] = h.PhaseFromNetwork,
                        ["downbeats"] = hint?.Samples.Length ?? 0, ["net_bpm"] = Math.Round(hint?.Bpm ?? 0, 2), ["today_bpm"] = Math.Round(today.MedianBpm, 2), ["tau"] = tau,
                        // AW4d: the metrical level the network would give (kind +1 double, -1 half, 0 none: the period is not 2x or 0.5x today's), how much of its beats land on that level's beats, and the
                        // vote on that level's bar lines.
                        ["oct_kind"] = ov.OctaveKind, ["oct_agree"] = Math.Round(ov.OctaveAgree, 4), ["oct_strength"] = Math.Round(ov.VoteStrength, 4), ["oct_moved"] = ov.PhaseFromNetwork,
                        ["octave_at_min"] = h.OctaveKind, ["octave_min"] = wasO,
                        // Where the level is today's, the beat times, tempo and the steady/loop choice are today's whatever the vote: bit for bit.
                        ["identical"] = r2.Found == h0.Found && Same(r2.TrackBeats, h0.TrackBeats) && r2.Bpm == h0.Bpm && r2.Steady == h0.Steady && r2.Loop == h0.Loop
                                        && (h.OctaveKind != 0 || (r2.Found == h.Found && Same(r2.TrackBeats, h.TrackBeats) && r2.Bpm == h.Bpm && r2.Steady == h.Steady && r2.Loop == h.Loop)),
                    };
                    item["vote"] = vote;
                }
                finally { AudioAnalysis.BarVoteMin = was; AudioAnalysis.OctaveMin = wasO; }
                item["res"] = res;
                if (onsets) item["onsets"] = Aw3Commands.Onsets(s2);
                item["ms"] = ms.ToDictionary(k => k.Key, k => Math.Round(k.Value, 1));
                rows.Add(item);
            }
            File.WriteAllText(outPath, JsonSerializer.Serialize(rows));
            Console.WriteLine($"{rows.Count} files -> {outPath}");
            return 0;
        }
#endif
    }
}
