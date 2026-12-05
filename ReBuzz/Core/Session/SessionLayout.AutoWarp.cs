// Fork (docs/specs/neo-audio.md, AW1 as built): auto-warp in the layout. A clip's audio is analysed (BeatTracker, cached with the audio) and its markers
// and tempo replaced, as one undo step (EditAudio), on import for a long file, from the Audio page's Auto-warp button and from the agent's audio_clip_set.

using System;
using System.Collections.Generic;
using System.Linq;
using BuzzGUI.Interfaces;
using ReBuzz.Core.Clips;

namespace ReBuzz.Core.Session
{
    internal sealed partial class SessionLayout
    {
        /// <summary>What the page and the agent say when no beats are found.</summary>
        internal const string NoBeatsFound = "No beats were found in the audio (no steady pulse to follow), so the clip is as it was.";

        /// <summary>The beats of a clip's audio as auto-warp would mark them (null and a reason when it can't), from <paramref name="fromSeconds"/> on.</summary>
        internal AutoWarpResult AnalyseAutoWarp(IClip clip, double fromSeconds, out string error)
        {
            error = null;
            var audio = AudioOf(clip);
            var source = audio == null ? null : ClipAudioOf(audio)?.Source;
            if (source == null) { error = "The clip's audio is not there."; return null; }
            if (!double.IsFinite(fromSeconds) || fromSeconds < 0 || fromSeconds >= source.Seconds) { error = $"from_seconds: 0 to {source.Seconds:0.###} (the audio's length)."; return null; }
            var result = AudioAnalysis.AutoWarp(source, Session.BeatsPerBar, fromSeconds);
            if (!result.Found) error = NoBeatsFound;
            return result.Found ? result : null;
        }

        /// <summary>
        /// Puts what auto-warp found into the clip's settings: from the start (<paramref name="fromSeconds"/> 0) its markers and tempo are replaced; from
        /// later in the audio the markers before it stay and the rest are replaced, numbered on from the bar line of the clip's own grid nearest where
        /// they start, and the tempo is left. A tempo that is steady and starts on the downbeat is one tempo and no marker.
        /// </summary>
        internal void ApplyAutoWarp(SessionDocument.AudioSettings audio, AudioSource source, AutoWarpResult found, double fromSeconds, double? toSeconds = null)
        {
            int perBar = Math.Max(1, found.BeatsPerBar);
            if (toSeconds is double until) { ApplyAutoWarpRange(audio, source, found, fromSeconds, until); return; }
            if (fromSeconds <= 0)
            {
                audio.Markers = found.Markers.ToList();
                audio.Bpm = Math.Clamp(found.Bpm, 1, 999);
                return;
            }
            var old = MapOf(source, audio);
            double first = found.FirstDownbeat;
            double beat0 = Math.Round(old.BeatAt(first) / perBar) * perBar;
            var markers = (audio.Markers ?? new List<(double Sample, double Beat)>()).Where(m => m.Sample < first - 1).ToList();
            // The audio before has to keep the line it had: a marker at its start when it had none.
            if (markers.Count == 0) markers.Add((0, old.BeatAt(0)));
            foreach (var (sample, beat) in found.Markers) markers.Add((sample, beat0 + beat));
            audio.Markers = markers;
        }

        /// <summary>What the last "to grid" did (the page's message and the agent's answer read it right after the edit); null before the first.</summary>
        internal GridWarpReport LastGridReport { get; private set; }

        /// <summary>
        /// "To grid" (AW5): a marker on each transient, pulled toward the clip's grid by the song's Quantize strength. The markers are the clip's now (auto-warp has put
        /// its beats in them, or the clip's own line when it found none).
        /// </summary>
        internal void ApplyToGrid(SessionDocument.AudioSettings audio, AudioSource source, List<double> transients, GridWarpReport report, double fromSeconds, bool beatsFound, double? toSeconds = null)
        {
            LastGridReport = report;
            report.BeatsFound = beatsFound;
            var m = WarpMath.Effective(audio.Markers, source.Length, source.SampleRate, audio.Bpm);
            var r = WarpMath.ToGrid(m, transients, audio.AutoGridBeats, QuantizeStrength / 100.0, audio.AutoReach / 100.0, fromSeconds * source.SampleRate, source.Length, report, toSeconds is double u ? u * source.SampleRate : double.PositiveInfinity);
            if (r.Ok) audio.Markers = r.Markers;
            else report.Made = 0;
        }

        /// <summary>
        /// Auto-warp of a range (AW5, "Auto-warp selection"): the markers before <paramref name="fromSeconds"/> and after <paramref name="toSeconds"/> stay, the range's two ends are pinned
        /// with a marker on the line the clip has there (so the audio outside doesn't move), and inside it the beats auto-warp found take the place of the markers. The tempo is left.
        /// </summary>
        void ApplyAutoWarpRange(SessionDocument.AudioSettings audio, AudioSource source, AutoWarpResult found, double fromSeconds, double toSeconds)
        {
            int perBar = Math.Max(1, found.BeatsPerBar);
            double rate = source.SampleRate, from = Math.Max(0, fromSeconds) * rate, to = Math.Min(source.Length, toSeconds * rate);
            var old = WarpMath.Effective(audio.Markers, source.Length, rate, audio.Bpm);
            var result = old.Where(m => m.Sample < from - WarpMath.MinSamples || m.Sample > to + WarpMath.MinSamples).ToList();
            if (from > WarpMath.MinSamples) result.Add((from, WarpMath.BeatAt(old, from)));
            if (to < source.Length - WarpMath.MinSamples) result.Add((to, WarpMath.BeatAt(old, to)));
            // The beats found inside the range, numbered on from the bar line of the clip's own grid nearest the first of them.
            var inside = new List<(double Sample, double Beat)>();
            if (found.Found)
            {
                double beat0 = Math.Round(WarpMath.BeatAt(old, found.FirstDownbeat) / perBar) * perBar;
                if (found.Steady && found.Beats.Length > 0)
                    for (int j = 0; j < found.Beats.Length; j += perBar) inside.Add((found.Beats[j], beat0 + j));
                else
                    foreach (var (sample, beat) in found.Markers) inside.Add((sample, beat0 + beat));
            }
            // Only those that keep the markers in order and apart (the pins and the clip's own markers win).
            foreach (var m in inside.Where(m => m.Sample > from + WarpMath.MinSamples && m.Sample < to - WarpMath.MinSamples).OrderBy(m => m.Sample))
            {
                var trial = result.Append(m).OrderBy(x => x.Beat).ToList();
                if (WarpMath.Validate(trial) == null) result = trial;
            }
            audio.Markers = result.OrderBy(x => x.Beat).ToList();
        }

        /// <summary>Auto-warps a clip (undoable as one step); the tempo it found, or 0 and a reason in <paramref name="error"/>.</summary>
        public double AutoWarp(IClip clip, double fromSeconds, out string error, bool toGrid = false)
        {
            error = EditAudio(clip, new AudioClipEdit { AutoWarp = true, ToGrid = toGrid, FromSeconds = fromSeconds }, null, toGrid ? "Auto-warp to Grid" : "Auto-warp");
            return error == null ? AudioOf(clip)?.Bpm ?? 0 : 0;
        }

        /// <summary>
        /// Auto-warps several audio clips as one undo step (the command the clip menus will call): each by the beats, or to grid when <paramref name="toGrid"/>. <paramref name="options"/>
        /// (grid, sensitivity, reach) are saved with every clip first when given. A clip with no beats found is named in the answer and left as it was; the others are done.
        /// Returns why nothing was done, or null (then <see cref="LastGridReports"/> has what "to grid" did to each).
        /// </summary>
        internal string AutoWarpClips(IReadOnlyList<IClip> clips, bool toGrid, AudioClipEdit options = null, string label = null, double? fromSeconds = null, double? toSeconds = null)
        {
            if (clips == null || clips.Count == 0) return "No clip.";
            var reports = new List<(IClip Clip, GridWarpReport Report)>();
            var skipped = new List<string>();
            UndoStack.BeginActionGroup();
            try
            {
                UndoStack.Label(label ?? ((toSeconds != null ? "Auto-warp Selection" : "Auto-warp") + (toGrid ? " to Grid" : "")));
                foreach (var clip in clips)
                {
                    var edit = new AudioClipEdit { AutoWarp = true, ToGrid = toGrid, AutoGrid = options?.AutoGrid, AutoSensitivity = options?.AutoSensitivity, AutoReach = options?.AutoReach, AutoLeaveSustained = options?.AutoLeaveSustained, FromSeconds = fromSeconds, ToSeconds = toSeconds };
                    string why = EditAudio(clip, edit, null);
                    if (why != null) skipped.Add($"{clip?.Name}: {why}");
                    else if (toGrid && LastGridReport != null) reports.Add((clip, LastGridReport));
                }
            }
            finally { UndoStack.EndActionGroup(); }
            LastGridReports = reports;
            return skipped.Count == clips.Count ? string.Join(" ", skipped) : null;
        }

        /// <summary>What "to grid" did to each clip of the last <see cref="AutoWarpClips"/>.</summary>
        internal IReadOnlyList<(IClip Clip, GridWarpReport Report)> LastGridReports { get; private set; } = Array.Empty<(IClip, GridWarpReport)>();

        /// <summary>
        /// A file just imported (not yet in a slot) that is longer than eight bars and has a tempo is warped by its beats where they move; false when it isn't
        /// (the preference is off, it is shorter, or no beats were found: it keeps the one tempo the import found).
        /// </summary>
        bool AutoWarpOnImport(SessionDocument.AudioSettings settings, AudioSource source, double beats, out Action<IClip> barPhase)
        {
            barPhase = null;
            if (!AutoWarpPolicy.Enabled || beats <= AutoWarpPolicy.LongBars * Math.Max(1, Session.BeatsPerBar)) return false;
            var before = settings.Clone();
            var found = AudioAnalysis.AutoWarp(source, Session.BeatsPerBar);
            bool grid = AutoWarpPolicy.Mode == AutoWarpMode.Grid;
            if (!found.Found && !grid) return false;
            if (found.Found) ApplyAutoWarp(settings, source, found, 0);
            List<double> onsets = null;
            int gated = 0;
            if (grid)
            {
                onsets = AudioAnalysis.GridOnsets(source, settings.AutoSensitivity, out gated);
                ApplyToGrid(settings, source, onsets, new GridWarpReport { Gated = gated }, 0, found.Found);
                if (!found.Found && settings.Markers.Count < 2) return false;
            }
            if (found.Found)
            {
                // AW4c: the bar lines are today's now; the pretrained network may move them a little later (see StartBarPhase).
                int perBar = Session.BeatsPerBar;
                var afterMarkers = settings.Markers.ToList();
                double afterBpm = settings.Bpm;
                barPhase = clip => StartBarPhase(clip, source, perBar, 0, null, afterMarkers, afterBpm, w2 =>
                {
                    var s2 = before.Clone();
                    ApplyAutoWarp(s2, source, w2, 0);
                    if (onsets != null) WithGridReport(() => ApplyToGrid(s2, source, onsets, new GridWarpReport { Gated = gated }, 0, true));
                    return (s2.Markers, s2.Bpm);
                });
            }
            return true;
        }

        /// <summary>Runs <paramref name="work"/> and leaves <see cref="LastGridReport"/> as it was (a later bar-phase step is not an "Auto-warp to grid" the user ran).</summary>
        void WithGridReport(Action work)
        {
            var saved = LastGridReport;
            try { work(); }
            finally { LastGridReport = saved; }
        }

        // ------------------------------------------------------------------ AW4c: the bar lines from the pretrained network, later

        /// <summary>Bar-phase steps still running or waiting for the UI (tests and tools wait for 0).</summary>
        internal int BarPhasePending => System.Threading.Volatile.Read(ref barPhasePending);
        int barPhasePending;
        /// <summary>Raised on the UI thread when a bar-phase step is over: the clip, and whether it moved the bar lines (one undo step) or left the clip as it was.</summary>
        internal event Action<IClip, bool> BarPhaseDone;

        /// <summary>
        /// AW4c: today's auto-warp has just been applied to <paramref name="clip"/> (<paramref name="afterMarkers"/> and <paramref name="afterBpm"/> are what it left). The pretrained network now
        /// runs on a worker thread, in the background: the clip is usable with today's result and the UI never waits. When the network is done and its downbeats vote strongly for another bar 1
        /// (<see cref="AudioAnalysis.VoteBarPhase"/>), <paramref name="rebuild"/> makes what the same command would have made with that bar phase and it replaces the markers and tempo as one
        /// undo step, unless the clip's markers or tempo are not what auto-warp left (the user has edited them, or the clip is gone), when nothing is done and nothing goes on the undo stack. No
        /// network file, or a network that fails: today's result stays, silently.
        /// </summary>
        void StartBarPhase(IClip clip, AudioSource source, int beatsPerBar, double fromSeconds, double? toSeconds, List<(double Sample, double Beat)> afterMarkers, double afterBpm,
                           Func<AutoWarpResult, (List<(double Sample, double Beat)> Markers, double Bpm)?> rebuild)
        {
            if (clip == null || source == null || !AudioAnalysis.CanVoteOnBars) return;
            System.Threading.Interlocked.Increment(ref barPhasePending);
            void Finish(bool moved)
            {
                System.Threading.Interlocked.Decrement(ref barPhasePending);
                BarPhaseDone?.Invoke(clip, moved);
            }
            System.Threading.Tasks.Task.Run(() =>
            {
                AutoWarpResult voted = null;
                try
                {
                    var hint = AudioAnalysis.NetworkHint(source);
                    if (hint != null) voted = AudioAnalysis.AutoWarp(source, beatsPerBar, fromSeconds, hint);
                }
                catch (Exception) { voted = null; }
                if (voted == null || !voted.Found || !voted.PhaseFromNetwork) { dispatcher.BeginInvoke(() => Finish(false)); return; }
                dispatcher.BeginInvoke(() =>
                {
                    bool moved = false;
                    try { moved = ApplyBarPhase(clip, source, afterMarkers, afterBpm, voted, rebuild); }
                    catch (Exception) { moved = false; }
                    Finish(moved);
                });
            });
        }

        /// <summary>The step of <see cref="StartBarPhase"/> on the UI thread; whether it changed the clip.</summary>
        bool ApplyBarPhase(IClip clip, AudioSource source, List<(double Sample, double Beat)> afterMarkers, double afterBpm, AutoWarpResult voted,
                           Func<AutoWarpResult, (List<(double Sample, double Beat)> Markers, double Bpm)?> rebuild)
        {
            var now = clip?.Machine == null ? null : ClipOf(clip)?.Audio;
            if (now == null || !ReferenceEquals(AudioSourceOf(clip), source)) return false;
            // The user has edited the markers or the tempo since auto-warp: their work is not undone, and no step is made.
            if (now.Bpm != afterBpm || !SameMarkers(now.Markers, afterMarkers)) return false;
            var made = rebuild(voted);
            if (made == null || (made.Value.Bpm == now.Bpm && SameMarkers(made.Value.Markers, now.Markers))) return false;
            UndoStack.BeginActionGroup();
            try
            {
                UndoStack.Label("Auto-warp bar lines");
                var settings = ClipOf(clip).Clone();
                settings.Audio.Markers = made.Value.Markers.ToList();
                settings.Audio.Bpm = Math.Clamp(made.Value.Bpm, 1, 999);
                SetAudio(clip, settings.Audio);
                SetClipSettings(clip, settings);
            }
            finally { UndoStack.EndActionGroup(); }
            return true;
        }

        static bool SameMarkers(IReadOnlyList<(double Sample, double Beat)> a, IReadOnlyList<(double Sample, double Beat)> b)
        {
            if (a == null || b == null) return a == b;
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) if (a[i].Sample != b[i].Sample || a[i].Beat != b[i].Beat) return false;
            return true;
        }
    }
}
