#nullable disable
// Fork addition (neo-buzz, docs/specs/neo-audio.md, AW1 as built): auto-warp. The beats of the audio (BeatTracker) become warp markers: one
// tempo and the first downbeat when the tempo is steady, a marker on every bar (and on the beats where the drift within a bar is large)
// when it is not. Pure (ReBuzz.SessionTests links this file).

using System;
using System.Collections.Generic;

namespace ReBuzz.Core.Clips
{
    /// <summary>What auto-warp found: the warp markers and the tempo (see <see cref="AudioAnalysis.AutoWarp"/>).</summary>
    internal sealed class AutoWarpResult
    {
        /// <summary>No beats were found: nothing to do (the markers are empty, the tempo 0).</summary>
        public bool Found;
        /// <summary>One tempo over the audio (within 1 %): the markers are the first downbeat only, or none for a loop of whole bars.</summary>
        public bool Steady;
        /// <summary>The tempo, BPM: the mean over the beats, or for a loop the one its whole bars make.</summary>
        public double Bpm;
        /// <summary>Audio sample, clip beat: beat 0 is the first downbeat (at or after the start asked for).</summary>
        public List<(double Sample, double Beat)> Markers = new List<(double, double)>();
        /// <summary>The audio sample of the first downbeat; the beats the tracker found from it on, and how many beats a bar has.</summary>
        public double FirstDownbeat;
        public double[] Beats = Array.Empty<double>();
        public int BeatsPerBar = 4;
        /// <summary>The audio is a whole number of bars at its tempo, and was kept as it was (a loop).</summary>
        public bool Loop;
        /// <summary>The beats came from the beat model (not AW1's DSP track): the telemetry of the model-or-DSP choice.</summary>
        public bool FromModel;
        /// <summary>Where the beats came from: "beatthis", "aw2" or "dsp" (AW4).</summary>
        public string Source = "dsp";
        /// <summary>
        /// AW4c: which beat of the tracker's beats is the first of its bar (0 to beats-per-bar-1), where the tracker would have put it (<see cref="TodayPhase"/>), the strength of the pretrained network's vote
        /// (<see cref="AudioAnalysis.VoteBarPhase"/>; -1 when there was no vote) and whether the bar lines follow it (the vote was strong enough and chose another phase).
        /// </summary>
        public int Phase, TodayPhase;
        public double VoteStrength = -1;
        public bool PhaseFromNetwork;
        /// <summary>The beats the phase counts in (the tracker's beats after the tempo octave, as today's auto-warp has them): the same whatever the vote says.</summary>
        public double[] TrackBeats = Array.Empty<double>();
        /// <summary>
        /// AW4d: the metrical level. <see cref="OctaveKind"/>: 0 today's level kept, +1 the network's double time (today's beats with a beat between each two), -1 its half time (every second one of today's).
        /// <see cref="OctaveAgree"/> (-1: not tested, no network beats or no period 2x or 0.5x today's): the confidence-weighted share of the network's beats that land on the grid of the other level.
        /// </summary>
        public int OctaveKind;
        public double OctaveAgree = -1;

        public void Deconstruct(out List<(double Sample, double Beat)> markers, out double bpm) { markers = Markers; bpm = Bpm; }
    }

    /// <summary>AW4c: the downbeats the pretrained network found (sample positions, with its confidence in each, 0 to 1) and its tempo: what the bar-phase vote counts.</summary>
    internal sealed class DownbeatHint
    {
        public double[] Samples = Array.Empty<double>();
        public double[] Conf = Array.Empty<double>();
        /// <summary>The network's median beat tempo, BPM (0 when it found none).</summary>
        public double Bpm;
        /// <summary>AW4d: all the network's beats (samples) and its confidence in each (0 to 1); null when the hint has only downbeats (then the metrical level is not touched).</summary>
        public double[] Beats, BeatConf;
    }

    internal static partial class AudioAnalysis
    {
        /// <summary>The most a beat may be off the straight line of its bar before it gets a marker of its own, seconds.</summary>
        const double BeatMarkerTolerance = 0.010;
        /// <summary>A tempo within this of one throughout (over 16 beats) is steady.</summary>
        const double SteadyTolerance = 0.01;

        /// <summary>
        /// Finds the beats of the audio, follows the tempo where it changes, and returns the warp markers and the tempo. Beat 0 of the markers
        /// is the first downbeat (of <paramref name="beatsPerBar"/> beats a bar), the first one at or after <paramref name="fromSeconds"/>.
        /// A steady tempo (within 1 %) gives the tempo and the first downbeat only (two markers on the straight line), and a loop of whole
        /// bars none at all (it stays as <see cref="Tempo(AudioSource,int)"/> has it); a tempo that moves gives a marker on every bar and
        /// on every beat that is more than 10 ms off the line of its bar. Off the audio thread; the beats are found once per source.
        /// </summary>
        public static AutoWarpResult AutoWarp(AudioSource source, int beatsPerBar = 4, double fromSeconds = 0, DownbeatHint hint = null)
        {
            var result = new AutoWarpResult { BeatsPerBar = Math.Clamp(beatsPerBar, 1, 16) };
            int bpb = result.BeatsPerBar;
            if (source == null || source.Length < 1) return result;
            return FromTrack(source, BeatTracker.Of(source), beatsPerBar, fromSeconds, hint);
        }

        /// <summary>
        /// Auto-warp as the app has it once the pretrained network has answered (AW4c): today's beats, tempo and markers, with the bar lines where the network's downbeats vote for them. Blocks for
        /// the network (a long file: seconds): the app never calls it on the UI thread (SessionLayout starts it after today's result is in); the evaluation and the listening pack do.
        /// </summary>
        public static AutoWarpResult AutoWarpHybrid(AudioSource source, int beatsPerBar = 4, double fromSeconds = 0)
            => AutoWarp(source, beatsPerBar, fromSeconds, NetworkHint(source));

        /// <summary>The pretrained network's downbeats of the audio for the vote (cached per source), or null: no network file, the source setting asks for another, or the network failed (then today's result stands).</summary>
        public static DownbeatHint NetworkHint(AudioSource source)
        {
            if (source == null || AutoWarpPolicy.Source != BeatSource.Auto) return null;
            return BeatThis.HintOf(source);
        }

        /// <summary>Whether the pretrained network could vote on this audio's bar lines (its file is here, or a hint is injected): a quick check, no analysis.</summary>
        public static bool CanVoteOnBars => AutoWarpPolicy.Source == BeatSource.Auto && BeatThis.CanHint;

        /// <summary>The markers for a beat track already found (AW3: the evaluation tool tries settings on one track). <paramref name="hint"/> (AW4c): the pretrained network's downbeats, which choose the bar phase when they vote strongly.</summary>
        internal static AutoWarpResult FromTrack(AudioSource source, BeatTrack track, int beatsPerBar = 4, double fromSeconds = 0, DownbeatHint hint = null)
        {
            var result = new AutoWarpResult { BeatsPerBar = Math.Clamp(beatsPerBar, 1, 16) };
            int bpb = result.BeatsPerBar;
            if (source == null || source.Length < 1 || track == null) return result;
            if (!track.Found) return result;
            int rate = source.SampleRate;

            // The tempo octave as Tempo has it: 80 to 160 BPM.
            var (beats, low, full, change) = track.FromModel ? (track.Beats, track.Low, track.Full, track.Change) : Octave(track);
            double[] downs = track.Down;
            if (track.FromModel && track.BarsFromDownbeats && BarsByDownbeats(beats, track.Down, bpb) is (double[] rb, double[] rd)) { beats = rb; downs = rd; }
            int n = beats.Length;
            if (n < 4) return result;

            int kindOfLevel = 0;
            // AW4d: when the network is confident that the metre is at double or half today's, the beats take its level: today's beats with one between each two, or every second one of today's.
            if (hint != null && hint.Beats != null && bpb > 1 && TryOctave(beats, hint, out int kind, out int off, out double agree))
            {
                result.OctaveAgree = agree;
                if (agree >= OctaveMin)
                {
                    result.OctaveKind = kind; kindOfLevel = kind;
                    beats = Resample(beats, kind, off, true);
                    if (downs != null) downs = Resample(downs, kind, off, false);
                    if (low != null) { low = Resample(low, kind, off, false); full = Resample(full, kind, off, false); change = Resample(change, kind, off, false); }
                    n = beats.Length;
                    if (n < 4) return new AutoWarpResult { BeatsPerBar = bpb };
                }
            }

            // The downbeat: the phase of the beats per bar that is accented most over the piece.
            int todayPhase = track.FromModel ? ModelPhase(downs, bpb) : DownbeatPhase(low, full, change, bpb);
            // AW4c: the beats, the tempo and the choice of octave are today's; only where bar 1 is can the network's downbeats change (a vote of those that land on the beats).
            int phase = todayPhase;
            if (hint != null && bpb > 1)
            {
                int voted = VoteBarPhase(beats, bpb, hint, out double strength, out _);
                if (voted >= 0)
                {
                    result.VoteStrength = strength;
                    if (strength >= BarVoteMin) phase = voted;
                }
            }
            double from = Math.Max(0, fromSeconds) * rate;
            int First(int ph)
            {
                for (int i = 0; i < n; i++)
                    if (i % bpb == ph && beats[i] >= from - 0.02 * rate) return i;
                return -1;
            }
            int i0 = First(todayPhase);
            if (i0 < 0 || n - i0 < 2) return result;
            int i1 = phase == todayPhase ? i0 : First(phase);
            if (i1 < 0 || n - i1 < 2) { i1 = i0; phase = todayPhase; }
            int m = n - i0;
            var b = new double[m];                       // today's beats from today's bar 1: the line, the tempo and the steady test are read from these whatever the phase
            Array.Copy(beats, i0, b, 0, m);
            int m1 = n - i1;
            var bb = new double[m1];                     // the beats from the chosen bar 1: where the markers go
            Array.Copy(beats, i1, bb, 0, m1);
            result.Beats = bb;
            result.FirstDownbeat = bb[0];
            result.Found = true;
            result.FromModel = track.FromModel;
            result.Source = track.Source;
            result.Phase = phase;
            result.TodayPhase = todayPhase;
            result.PhaseFromNetwork = phase != todayPhase;
            result.TrackBeats = beats;

            // A line through the beats: the steady tempo, and whether it is one.
            LineFit(b, out double a0, out double per);
            double bpm = 60.0 * rate / per;
            int win = Math.Min(kindOfLevel > 0 ? 32 : kindOfLevel < 0 ? 8 : 16, m - 1);      // 16 of today's beats, in the time they take at whatever level (AW4d)
            bool steady = true;
            for (int w = 0; w + win < m && steady; w += Math.Max(1, win / 4))
            {
                double local = (b[w + win] - b[w]) / win;
                if (Math.Abs(local / per - 1) > SteadyTolerance) steady = false;
            }
            double seconds = source.Seconds;

            if (steady)
            {
                // A loop of whole bars stays as it is (its start is its bar 1, its tempo the bars'): nothing changes for it.
                double bars = BarsTempo(seconds, bpb);
                if (bars > 0 && (Math.Abs(bars - bpm) / bpm < 0.015 || (track.FromModel && (Math.Abs(bars - 2 * bpm) / bars < 0.015 || Math.Abs(bars - 0.5 * bpm) / bars < 0.015))) && from <= 0)
                {
                    result.Steady = true;
                    result.Bpm = bars;
                    result.Loop = true;
                    // The loop's bar 1 is its start: the vote has nothing to move.
                    result.Beats = b; result.FirstDownbeat = b[0]; result.Phase = todayPhase; result.PhaseFromNetwork = false;
                    return result;
                }
                // AW3: a tempo within 1 % over 16 beats can still wander: the phase adds up (a human performance), and one straight line then lands tens of ms off the hits.
                // Steady also needs the beats to stay near the line (the residuals' 95th percentile and largest, ms).
                if (!ResidualsWithin(b, a0, per, rate)) steady = false;
            }
            result.Steady = steady;

            if (steady)
            {
                result.Bpm = Math.Round(bpm, 3);
                double spb = rate * 60.0 / result.Bpm;
                // Today's line, with beat 0 where the chosen bar 1 is on it (whole beats from today's: the line and so every beat time stay what they were).
                double s0 = a0 + spb * (i1 - i0);
                // A bar 1 before today's (AW4d: found on the AW4c numbers): the same bar lines, with bar 1 the first of them that is not before the start of the audio.
                while (i1 != i0 && s0 < 0 && i1 + bpb < n) { i1 += bpb; s0 += spb * bpb; }
                if (i1 != i0 && s0 >= 0 && i1 > 0) { var moved = new double[n - i1]; Array.Copy(beats, i1, moved, 0, moved.Length); result.Beats = moved; }
                if (s0 < 0) { s0 = a0; result.Phase = todayPhase; result.PhaseFromNetwork = false; result.Beats = b; result.FirstDownbeat = b[0]; i1 = i0; }
                int last = Math.Max(1, (int)Math.Floor((source.Length - s0) / spb));
                if (i1 == i0 && Math.Abs(s0) < 0.005 * rate && from <= 0 && Math.Abs(spb - per) < 0.0005 * spb) return result;       // already as the straight map has it
                result.Markers.Add((s0, 0));
                result.Markers.Add((s0 + spb * last, last));
                result.FirstDownbeat = s0;
                return result;
            }

            result.Bpm = Math.Round(60.0 * rate * (m - 1) / (b[m - 1] - b[0]), 3);
            var marks = new SortedSet<int>();
            for (int j = 0; j < m1; j += bpb) marks.Add(j);
            marks.Add(m1 - 1);
            // The beats within a bar that are off the straight line of their bar: split where most off, until none is.
            var bars2 = new List<int>(marks);
            double tol = BeatMarkerTolerance * rate;
            for (int k = 0; k + 1 < bars2.Count; k++) Split(bb, bars2[k], bars2[k + 1], tol, marks);
            foreach (int j in marks) result.Markers.Add((bb[j], j));
            return result;
        }

        /// <summary>AW4d: the network's beat period has to be within this share of 2x or 0.5x today's for its level to be considered.</summary>
        internal const double OctaveTolerance = 0.04;
        /// <summary>
        /// AW4d: how much of the network's beats (weighted by its confidence in each) have to land on the beats of the other level (<see cref="VoteSnap"/>) for the level to change. Above 1: never. Set on the
        /// validation halves (tools/aw2/aw4cscore.py tune: the mean of the sets is 0.905 from 0.80 to 0.96 on the 124 validation files, 0.900 with the level never changed; the largest of them, 0.96, as the level changes on fewest files there: a test run at 0.88 had the extra switches cost AAM and GuitarSet F25 under today's), never on a test half.
        /// </summary>
        internal static double OctaveMin = 0.96;

        static double MedianGap(double[] b)
        {
            var g = new double[b.Length - 1];
            for (int i = 1; i < b.Length; i++) g[i - 1] = b[i] - b[i - 1];
            Array.Sort(g);
            return g[g.Length / 2];
        }

        /// <summary>
        /// AW4d: whether the network's beat period is within <see cref="OctaveTolerance"/> of double or half today's: <paramref name="kind"/> +1 (the network is at double time) or -1 (half), for half the
        /// <paramref name="off"/>set (0 or 1) of today's beats that the network's beats sit on best, and the <paramref name="agree"/>ment of the network's beats with the new level's beats.
        /// </summary>
        internal static bool TryOctave(double[] beats, DownbeatHint hint, out int kind, out int off, out double agree)
        {
            kind = 0; off = 0; agree = 0;
            if (beats == null || beats.Length < 4 || hint?.Beats == null || hint.Beats.Length < 4) return false;
            double pt = MedianGap(beats), pn = MedianGap(hint.Beats);
            if (pt <= 0 || pn <= 0) return false;
            double r = pn / pt;
            if (Math.Abs(r - 0.5) <= 0.5 * OctaveTolerance) kind = 1;
            else if (Math.Abs(r - 2) <= 2 * OctaveTolerance) kind = -1;
            else return false;
            double best = -1;
            for (int o = 0; o < (kind > 0 ? 1 : 2); o++)
            {
                var grid = Resample(beats, kind, o, true);
                if (grid.Length < 2) continue;
                double a = Landing(grid, hint);
                if (a > best) { best = a; off = o; }
            }
            if (best < 0) return false;
            agree = best;
            return true;
        }

        /// <summary>The share (by the network's confidence in each beat) of the network's beats that land within <see cref="VoteSnap"/> of a beat of <paramref name="grid"/>.</summary>
        static double Landing(double[] grid, DownbeatHint hint)
        {
            double on = 0, all = 0;
            for (int k = 0; k < hint.Beats.Length; k++)
            {
                double t = hint.Beats[k], c = hint.BeatConf != null ? Math.Clamp(hint.BeatConf[k], 0, 1) : 1;
                all += c;
                int j = Array.BinarySearch(grid, t);
                if (j < 0) j = ~j;
                int lo = Math.Max(0, j - 1), hi = Math.Min(grid.Length - 1, j);
                double gap = hi > lo ? grid[hi] - grid[lo] : j >= grid.Length ? grid[grid.Length - 1] - grid[grid.Length - 2] : grid[1] - grid[0];
                double d = Math.Min(Math.Abs(grid[lo] - t), Math.Abs(grid[hi] - t));
                if (d <= VoteSnap * gap) on += c;
            }
            return all > 0 ? on / all : 0;
        }

        /// <summary>The beats (or their per-beat values: a beat between is 0) at another level: double (+1) puts one between each two, half (-1) keeps every second one from <paramref name="off"/>.</summary>
        static double[] Resample(double[] a, int kind, int off, bool interpolate)
        {
            if (kind > 0)
            {
                var r = new double[2 * a.Length - 1];
                for (int i = 0; i < a.Length; i++)
                {
                    r[2 * i] = a[i];
                    if (i + 1 < a.Length) r[2 * i + 1] = interpolate ? 0.5 * (a[i] + a[i + 1]) : 0;
                }
                return r;
            }
            int k = Math.Max(0, (a.Length - off + 1) / 2);
            var h = new double[k];
            for (int j = 0; j < k; j++) h[j] = a[off + 2 * j];
            return h;
        }

        /// <summary>AW4c: a network downbeat has to land within this share of a beat of one of today's beats to vote.</summary>
        internal const double VoteSnap = 0.25;
        /// <summary>
        /// AW4c: how strong the network's vote has to be (<see cref="VoteBarPhase"/>'s strength, 0 to 1) for the bar lines to follow it; a weaker vote keeps today's bar 1. Set on the validation half of the
        /// sets (tools/aw2/aw4cscore.py tune: the best mean is flat from 0.26 to 0.42 on the 124 validation files, so the middle, 0.34), never on a test half.
        /// </summary>
        internal static double BarVoteMin = 0.34;

        /// <summary>
        /// AW4c: the bar phase the pretrained network's downbeats vote for, among the tracker's <paramref name="beats"/> (bar phase p: beats p, p+bpb, p+2bpb...). Each network downbeat is snapped to the nearest
        /// of the beats if that is within <see cref="VoteSnap"/> of a beat (the beat gap it lies in), else dropped (a network at double or half today's tempo votes with those that land on today's beats only);
        /// two landing on the same beat count once. A snapped downbeat votes for its beat's phase with the network's confidence. Returns the phase with most votes, or -1 when none landed; the
        /// <paramref name="strength"/> is its lead over the second phase as a share of all the network's downbeats' confidence (the dropped ones too), 0 to 1: high when the downbeats are many, land on
        /// the beats and agree. A tie or no agreement is 0.
        /// </summary>
        internal static int VoteBarPhase(double[] beats, int bpb, DownbeatHint hint, out double strength, out int snapped)
        {
            strength = 0; snapped = 0;
            if (hint == null || beats == null || beats.Length < 2 || bpb < 2 || hint.Samples.Length == 0) return -1;
            var best = new Dictionary<int, double>();            // the beat -> the highest confidence of a downbeat that landed on it
            double total = 0;
            for (int k = 0; k < hint.Samples.Length; k++)
            {
                double t = hint.Samples[k], c = Math.Clamp(hint.Conf[k], 0, 1);
                total += c;
                int j = Array.BinarySearch(beats, t);
                if (j < 0) j = ~j;                               // the first beat at or after t
                int lo = Math.Max(0, j - 1), hi = Math.Min(beats.Length - 1, j);
                double gap = hi > lo ? beats[hi] - beats[lo] : j >= beats.Length ? beats[beats.Length - 1] - beats[beats.Length - 2] : beats[1] - beats[0];
                int nearest = Math.Abs(beats[lo] - t) <= Math.Abs(beats[hi] - t) ? lo : hi;
                if (Math.Abs(beats[nearest] - t) > VoteSnap * gap) continue;
                if (!best.TryGetValue(nearest, out double old) || c > old) best[nearest] = c;
            }
            if (best.Count == 0 || total <= 0) return -1;
            var score = new double[bpb];
            foreach (var kv in best) score[kv.Key % bpb] += kv.Value;
            snapped = best.Count;
            int top = 0;
            for (int p = 1; p < bpb; p++) if (score[p] > score[top] + 1e-12) top = p;
            double second = double.NegativeInfinity;
            for (int p = 0; p < bpb; p++) if (p != top && score[p] > second) second = score[p];
            strength = Math.Max(0, (score[top] - second) / total);
            return top;
        }

        /// <summary>AW3: the largest and the 95th percentile of the beats' distance from the line through them (ms) that still counts as steady. Infinite: not checked. Set on the validation split.</summary>
        internal static double SteadyResidualP95Ms = double.PositiveInfinity, SteadyResidualMaxMs = double.PositiveInfinity;

        static bool ResidualsWithin(double[] b, double a0, double per, int rate)
        {
            if (double.IsInfinity(SteadyResidualP95Ms) && double.IsInfinity(SteadyResidualMaxMs)) return true;
            int m = b.Length;
            var r = new double[m];
            for (int j = 0; j < m; j++) r[j] = Math.Abs(b[j] - (a0 + per * j)) * 1000.0 / rate;
            Array.Sort(r);
            double p95 = r[Math.Min(m - 1, (int)Math.Ceiling(0.95 * m) - 1)];
            return p95 <= SteadyResidualP95Ms && r[m - 1] <= SteadyResidualMaxMs;
        }

        static void Split(double[] b, int lo, int hi, double tol, SortedSet<int> marks)
        {
            if (hi - lo < 2) return;
            double worst = 0;
            int at = -1;
            for (int j = lo + 1; j < hi; j++)
            {
                double line = b[lo] + (b[hi] - b[lo]) * (j - lo) / (hi - lo);
                double dev = Math.Abs(b[j] - line);
                if (dev > worst) { worst = dev; at = j; }
            }
            if (at < 0 || worst <= tol) return;
            marks.Add(at);
            Split(b, lo, at, tol, marks);
            Split(b, at, hi, tol, marks);
        }

        /// <summary>The tempo the audio's length makes it as a whole number of bars (80 to 160 BPM), or 0 when none does: <see cref="Tempo(AudioSource,int,out bool)"/>'s rule.</summary>
        static double BarsTempo(double seconds, int beatsPerBar)
        {
            if (seconds <= 0) return 0;
            for (int bars = 1; bars <= 1024; bars *= 2)
            {
                double bpm = bars * beatsPerBar * 60 / seconds;
                if (bpm >= 80 && bpm < 160) return bpm;
                if (bpm >= 160) break;
            }
            return 0;
        }

        static void LineFit(double[] b, out double intercept, out double slope)
        {
            int m = b.Length;
            double sx = 0, sy = 0, sxx = 0, sxy = 0;
            for (int j = 0; j < m; j++) { sx += j; sy += b[j]; sxx += (double)j * j; sxy += j * b[j]; }
            double den = m * sxx - sx * sx;
            slope = den > 0 ? (m * sxy - sx * sy) / den : (b[m - 1] - b[0]) / Math.Max(1, m - 1);
            intercept = (sy - slope * sx) / m;
        }

        /// <summary>The tracker's beats at a tempo of 80 to 160 BPM: every second one when it found over 160, a beat between each two when it found under 80.</summary>
        static (double[] Beats, double[] Low, double[] Full, double[] Change) Octave(BeatTrack t)
        {
            int n = t.Beats.Length;
            if (t.MedianBpm >= 160)
            {
                // The offset whose beats are accented most.
                double[] sum = new double[2];
                for (int i = 0; i < n; i++) sum[i & 1] += t.Low[i] + t.Full[i];
                int off = sum[1] > sum[0] ? 1 : 0;
                int k = (n - off + 1) / 2;
                var bs = new double[k]; var lo = new double[k]; var fu = new double[k]; var ch = new double[k];
                for (int j = 0; j < k; j++)
                {
                    bs[j] = t.Beats[off + 2 * j]; lo[j] = t.Low[off + 2 * j]; fu[j] = t.Full[off + 2 * j]; ch[j] = t.Change[off + 2 * j];
                }
                return (bs, lo, fu, ch);
            }
            if (t.MedianBpm > 0 && t.MedianBpm < 80)
            {
                int k = 2 * n - 1;
                var bs = new double[k]; var lo = new double[k]; var fu = new double[k]; var ch = new double[k];
                for (int i = 0; i < n; i++)
                {
                    bs[2 * i] = t.Beats[i]; lo[2 * i] = t.Low[i]; fu[2 * i] = t.Full[i]; ch[2 * i] = t.Change[i];
                    if (i + 1 < n) bs[2 * i + 1] = 0.5 * (t.Beats[i] + t.Beats[i + 1]);
                }
                return (bs, lo, fu, ch);
            }
            return (t.Beats, t.Low, t.Full, t.Change);
        }

        const double WeightLow = 1.0, WeightFull = 0.6, WeightChange = 0.9;

        /// <summary>
        /// AW4: the beats of a network that finds the downbeats too, made to fit the grid's bars. Between two picked downbeats the grid needs <paramref name="bpb"/> beats: a bar with
        /// more or fewer (a beat the network missed or added) gets <paramref name="bpb"/> beats evenly spaced from one downbeat to the next, so one slip does not move every later bar.
        /// Null (the beats stay as they are) when the piece's usual bar is not that long (another time signature than the grid's) or has too few downbeats.
        /// </summary>
        internal static (double[] Beats, double[] Down)? BarsByDownbeats(double[] beats, double[] down, int bpb)
        {
            if (bpb < 2 || down == null || down.Length != beats.Length) return null;
            var d = new List<int>();
            for (int i = 0; i < beats.Length; i++) if (down[i] >= 0.5) d.Add(i);
            if (d.Count < 3) return null;
            var counts = new List<int>();
            for (int k = 0; k + 1 < d.Count; k++) counts.Add(d[k + 1] - d[k]);
            counts.Sort();
            if (counts[counts.Count / 2] != bpb) return null;
            var nb = new List<double>(beats.Length + bpb);
            var nd = new List<double>(beats.Length + bpb);
            for (int i = 0; i < d[0]; i++) { nb.Add(beats[i]); nd.Add(0); }
            for (int k = 0; k + 1 < d.Count; k++)
            {
                int c = d[k + 1] - d[k];
                for (int j = 0; j < bpb; j++)
                {
                    nb.Add(c == bpb ? beats[d[k] + j] : beats[d[k]] + (beats[d[k + 1]] - beats[d[k]]) * j / bpb);
                    nd.Add(j == 0 ? 1 : 0);
                }
            }
            for (int i = d[d.Count - 1]; i < beats.Length; i++) { nb.Add(beats[i]); nd.Add(i == d[d.Count - 1] ? 1 : 0); }
            return (nb.ToArray(), nd.ToArray());
        }

        /// <summary>Which beat (0 to bpb-1) of the beats is the first of its bar: the phase whose beats are accented most.</summary>
        static int DownbeatPhase(double[] low, double[] full, double[] change, int bpb)
        {
            if (bpb <= 1) return 0;
            int n = low.Length;
            var zl = Z(low); var zf = Z(full); var zc = Z(change);
            var sum = new double[bpb];
            for (int i = 0; i < n; i++) sum[i % bpb] += WeightLow * zl[i] + WeightFull * zf[i] + WeightChange * zc[i];
            int best = 0;
            for (int p = 1; p < bpb; p++) if (sum[p] > sum[best] + 1e-9) best = p;
            return best;
        }

        /// <summary>The model's bar phase: the phase of the beats whose downbeat activation is highest over the piece.</summary>
        static int ModelPhase(double[] down, int bpb)
        {
            if (bpb <= 1) return 0;
            var sum = new double[bpb];
            for (int i = 0; i < down.Length; i++) sum[i % bpb] += down[i];
            int best = 0;
            for (int p = 1; p < bpb; p++) if (sum[p] > sum[best] + 1e-9) best = p;
            return best;
        }

        static double[] Z(double[] x)
        {
            int n = x.Length;
            double mean = 0;
            foreach (var v in x) mean += v;
            mean /= n;
            double var = 0;
            foreach (var v in x) var += (v - mean) * (v - mean);
            double sd = Math.Sqrt(var / n);
            var z = new double[n];
            if (sd < 1e-12) return z;
            for (int i = 0; i < n; i++) z[i] = Math.Clamp((x[i] - mean) / sd, -2, 4);
            return z;
        }
    }
}
