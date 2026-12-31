// Fork (UX pass 2, Option 6A): undoable clip length, double/halve (with note & clip envelope
// duplication), clip region markers (Start, End, Loop Start, Loop Length, Loop toggle), and
// bar.beat.tick length parsing/formatting for the Piano Roll Clip Box and RollRuler.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Notes;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Views.Sequence;

namespace ReBuzz.Studio.Views.Detail
{
    internal static class ClipBoxEdits
    {
        public const int MinLengthTicks = 1;
        public const int MaxLengthTicks = 16384;

        /// <summary>Resolved clip region in ticks: Start, LoopStart, LoopEnd (clamped to clip length) and Loop flag.</summary>
        public readonly record struct RegionState(bool Loop, int Start, int LoopStart, int LoopEnd, int Length);

        public static RegionState ReadRegion(ReBuzzCore core, IClip clip)
        {
            int length = Math.Max(1, clip?.Length ?? 1);
            var settings = core?.SessionLayout != null && clip != null ? core.SessionLayout.ClipOf(clip) : new SessionDocument.ClipSettings();
            var (start, loopStart, end) = new ClipShape(settings.Start, settings.LoopStart, settings.LoopEnd, settings.Loop).Resolve(length);
            return new RegionState(settings.Loop, start, loopStart, end, length);
        }

        /// <summary>Sets the clip's length in ticks in one undo step, clamping clip markers if the clip shrank.</summary>
        public static int SetLength(ReBuzzCore core, IClip clip, int newLengthTicks)
        {
            if (core == null || clip == null) return 0;
            int target = Math.Clamp(newLengthTicks, MinLengthTicks, MaxLengthTicks);
            if (target == clip.Length) return target;
            var stack = core.SongCore?.ActionStack;
            if (stack == null) { clip.Length = target; return target; }
            stack.BeginActionGroup();
            try
            {
                stack.Do(new SetLengthAction(clip, target));
                var layout = core.SessionLayout;
                if (layout != null)
                {
                    var c = layout.ClipOf(clip);
                    bool changed = false;
                    if (c.Start >= target) { c.Start = Math.Max(0, target - 1); changed = true; }
                    if (c.LoopStart >= target) { c.LoopStart = Math.Max(0, target - 1); changed = true; }
                    if (c.LoopEnd > target) { c.LoopEnd = 0; changed = true; }
                    if (changed) layout.SetClipSettings(clip, c);
                }
            }
            finally { stack.EndActionGroup(); }
            return clip.Length;
        }

        /// <summary>Halves the clip's length (minimum 1 tick) in one undo step.</summary>
        public static int HalveLength(ReBuzzCore core, IClip clip)
        {
            if (core == null || clip == null) return 0;
            int target = Math.Max(MinLengthTicks, clip.Length / 2);
            return SetLength(core, clip, target);
        }

        /// <summary>
        /// Doubles the clip's length and duplicates its notes and clip automation envelopes into the
        /// second half, all in one atomic undo step on the song's history.
        /// </summary>
        public static int DoubleLength(ReBuzzCore core, IClip clip)
        {
            if (core == null || clip == null) return 0;
            int oldLength = Math.Max(1, clip.Length);
            int newLength = Math.Min(MaxLengthTicks, oldLength * 2);
            if (newLength <= oldLength) return oldLength;

            int shift = oldLength * ClipNotes.TimeBase;
            int maxTime = newLength * ClipNotes.TimeBase;
            var stack = core.SongCore?.ActionStack;
            if (stack == null) return oldLength;

            stack.BeginActionGroup();
            try
            {
                // 1. Double the clip length.
                stack.Do(new SetLengthAction(clip, newLength));

                // 2. Duplicate notes into the second half.
                var noteSource = SongNotes.For(core, clip);
                if (noteSource != null)
                {
                    var existing = noteSource.Notes();
                    var copies = new List<ClipNote>();
                    foreach (var n in existing)
                    {
                        if (n.Time >= shift) continue;
                        int nextTime = n.Time + shift;
                        if (nextTime >= maxTime) continue;
                        int nextDur = Math.Min(n.Duration, maxTime - nextTime);
                        if (nextDur <= 0) continue;
                        copies.Add(n with { Time = nextTime, Duration = nextDur });
                    }
                    if (copies.Count > 0)
                        noteSource.Edit(Array.Empty<ClipNote>(), copies);
                }

                // 3. Duplicate clip envelopes into the second half.
                var envEditor = new ClipEnvelopeEditor(core);
                foreach (var key in ClipEnvelopes.KeysWithData(clip))
                {
                    var env = ClipEnvelopes.Read(clip, key);
                    if (env?.Engine?.Points is not { Count: > 0 } pts) continue;
                    var merged = new List<AutoPoint>(pts.Count * 2);
                    foreach (var p in pts)
                        if (p.Time < shift) merged.Add(p);
                    foreach (var p in pts)
                    {
                        if (p.Time >= shift) continue;
                        int nextTime = p.Time + shift;
                        if (nextTime < maxTime)
                            merged.Add(p with { Time = nextTime });
                    }
                    if (merged.Count > pts.Count)
                        envEditor.Replace(env, merged);
                }

                // 4. If clip loop end was pinned to the old end, extend it to follow the new length.
                var layout = core.SessionLayout;
                if (layout != null)
                {
                    var c = layout.ClipOf(clip);
                    if (c.LoopEnd == oldLength)
                    {
                        c.LoopEnd = 0;
                        layout.SetClipSettings(clip, c);
                    }
                }
            }
            finally { stack.EndActionGroup(); }
            return clip.Length;
        }

        /// <summary>Updates the clip's Loop, Start, LoopStart and/or LoopEnd settings (undoable).</summary>
        public static void SetRegion(ReBuzzCore core, IClip clip, bool? loop = null, int? start = null, int? loopStart = null, int? loopEnd = null)
        {
            var layout = core?.SessionLayout;
            if (layout == null || clip == null) return;
            int length = Math.Max(1, clip.Length);
            var c = layout.ClipOf(clip);
            if (loop.HasValue) c.Loop = loop.Value;
            if (start.HasValue) c.Start = Math.Clamp(start.Value, 0, Math.Max(0, length - 1));
            if (loopStart.HasValue) c.LoopStart = Math.Clamp(loopStart.Value, 0, Math.Max(0, length - 1));
            if (loopEnd.HasValue)
            {
                int le = Math.Clamp(loopEnd.Value, 1, length);
                c.LoopEnd = le >= length ? 0 : le;
            }
            // Keep LoopStart strictly before effective LoopEnd.
            int effectiveEnd = c.LoopEnd > 0 && c.LoopEnd <= length ? c.LoopEnd : length;
            if (c.LoopStart >= effectiveEnd) c.LoopStart = Math.Max(0, effectiveEnd - 1);
            layout.SetClipSettings(clip, c);
        }

        /// <summary>Formats a clip length in ticks as 0-based bars.beats.ticks (e.g. 1 bar = "1.0.0", 2 beats = "0.2.0").</summary>
        public static string FormatLength(int ticks, int ticksPerBeat, int beatsPerBar)
        {
            int tpb = Math.Max(1, ticksPerBeat), bpb = Math.Max(1, beatsPerBar);
            int t = Math.Max(0, ticks);
            int bars = t / (tpb * bpb);
            int beats = (t / tpb) % bpb;
            int rest = t % tpb;
            return $"{bars}.{beats}.{rest}";
        }

        /// <summary>
        /// Parses a length typed as bars.beats.ticks ("2.0.0", "1.2", "4"), beats ("4b"),
        /// or ticks ("16t"). Returns false if unparseable or &lt;= 0.
        /// </summary>
        public static bool TryParseLength(string text, int ticksPerBeat, int beatsPerBar, out int ticks)
        {
            ticks = 0;
            text = text?.Trim() ?? "";
            if (text.Length == 0) return false;
            int tpb = Math.Max(1, ticksPerBeat), bpb = Math.Max(1, beatsPerBar);

            if (text.EndsWith("t", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(text[..^1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int t) || t < 1) return false;
                ticks = Math.Min(MaxLengthTicks, t);
                return true;
            }
            if (text.EndsWith("b", StringComparison.OrdinalIgnoreCase) && !text.EndsWith("bar", StringComparison.OrdinalIgnoreCase) && !text.EndsWith("bars", StringComparison.OrdinalIgnoreCase))
            {
                if (!double.TryParse(text[..^1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double b) || b <= 0) return false;
                ticks = Math.Clamp((int)Math.Round(b * tpb), 1, MaxLengthTicks);
                return true;
            }

            // Strip optional "bars" / "bar" suffix.
            if (text.EndsWith("bars", StringComparison.OrdinalIgnoreCase)) text = text[..^4].Trim();
            else if (text.EndsWith("bar", StringComparison.OrdinalIgnoreCase)) text = text[..^3].Trim();

            var parts = text.Split('.');
            if (parts.Length > 3) return false;
            var v = new int[3];
            for (int i = 0; i < parts.Length; i++)
                if (!int.TryParse(parts[i].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out v[i]) || v[i] < 0) return false;
            long total = ((long)v[0] * bpb + v[1]) * tpb + v[2];
            if (total < 1 || total > MaxLengthTicks) return false;
            ticks = (int)total;
            return true;
        }
    }
}
