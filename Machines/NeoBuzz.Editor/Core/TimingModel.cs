#nullable disable
// Neo editor kit, toolkit-free core (docs/sdk/tempo-sync.md, SYN1): what the shared tempo-time control shows and writes. A timing is Free
// (the machine's own rate knob, in ms or Hz) or Sync: a division (8 bars to 1/64) and a Feel (Straight, Dotted, Triplet, Quintuplet). A
// machine stores it in one of two shapes, and this model takes both:
//   A. the division list holds "Free" as an entry (Neo LFO, Neo Delay, Neo Poly ...): Free is entry 0 of the Sync parameter;
//   B. a separate Timing switch (Neo Arp, Neo Pulse, Neo Notes): raw 0 Song tempo, raw 1 Free time, and the list holds divisions only.
// The picker shows the divisions longest first, whatever order the list is stored in (stored order never changes), leaves the old inline
// entries ("1/16T", "1/8D") out and shows them as their division plus a Feel, and greys out a division that cannot fit a machine's longest
// time at the song's tempo. The controls in the toolkit (Controls: ParamTempoTime) only draw and route; the decisions are here, so they
// are tested without a window.

using System;
using System.Collections.Generic;
using NeoBuzz.Dsp;

namespace NeoBuzz.Editor
{
    /// <summary>The values a pick writes: each is a raw parameter value, or null when that parameter stays as it is.</summary>
    internal readonly struct TimingWrite
    {
        public TimingWrite(int? division, int? feel, int? mode)
        {
            Division = division; Feel = feel; Mode = mode;
        }

        public int? Division { get; }
        public int? Feel { get; }
        public int? Mode { get; }
    }

    internal sealed class TimingModel
    {
        readonly ParamDef division, feel, mode;
        readonly SyncEntry[] entries;
        readonly List<SyncEntry> picker;
        readonly int freeEntry = -1;

        /// <param name="division">The Sync (shape A) or Rate (shape B) list.</param>
        /// <param name="feel">The Feel parameter; null when the timing has none (shows Straight).</param>
        /// <param name="mode">The Song tempo / Free time switch of shape B; null for shape A.</param>
        /// <param name="outputHz">The free value is in Hz (an LFO) and the synced one is shown in Hz; otherwise in time.</param>
        /// <param name="maxSeconds">The longest time the machine runs (0: none): longer divisions are greyed out and clamp.</param>
        public TimingModel(ParamDef division, ParamDef feel, ParamDef mode, bool outputHz, double maxSeconds = 0)
        {
            this.division = division; this.feel = feel; this.mode = mode;
            OutputHz = outputHz;
            MaxSeconds = maxSeconds;
            entries = TempoSync.Entries(division.Names);
            picker = new List<SyncEntry>();
            foreach (var e in TempoSync.DisplayOrder(division.Names))
            {
                if (e.Free) freeEntry = e.Index;
                else picker.Add(e);
            }
        }

        public bool OutputHz { get; }
        public double MaxSeconds { get; }
        public bool HasMode => mode != null;
        public bool HasFeel => feel != null;

        /// <summary>The divisions the picker offers, longest first (no Free, no inline entries).</summary>
        public IReadOnlyList<SyncEntry> Divisions => picker;

        /// <summary>The Feel names, in stored order.</summary>
        public string[] FeelNames => feel?.Names ?? TempoSync.FeelNames;

        int Index(int raw) => Math.Clamp(raw - division.Min, 0, entries.Length - 1);

        /// <summary>Whether the timing runs on its own time (the rate knob) rather than the song's tempo.</summary>
        public bool IsFree(int divisionRaw, int modeRaw)
        {
            if (mode != null) return modeRaw - mode.Min == 1;
            return freeEntry >= 0 && Index(divisionRaw) == freeEntry;
        }

        /// <summary>The division the picker shows as chosen, and the Feel it shows (an inline entry reads as its division and Feel).</summary>
        public SyncEntry Shown(int divisionRaw, int feelRaw, out int shownFeel)
        {
            int f = feel != null ? feelRaw - feel.Min : 0;
            int plain = TempoSync.PlainIndex(division.Names, Index(divisionRaw), f, out shownFeel);
            return entries[Math.Clamp(plain, 0, entries.Length - 1)];
        }

        /// <summary>"Free", "1/8 dotted", "2 bars": what the division picker says.</summary>
        public string DivisionText(int divisionRaw, int feelRaw, int modeRaw)
        {
            if (IsFree(divisionRaw, modeRaw) && mode == null) return "Free";
            var e = Shown(divisionRaw, feelRaw, out int shownFeel);
            if (e.Free) return "Free";
            return TempoSync.Label(e.DivisionBeats, 0);
        }

        /// <summary>The Feel's name as shown (the inline feel of an old entry when the Feel is Straight).</summary>
        public int ShownFeel(int divisionRaw, int feelRaw)
        {
            Shown(divisionRaw, feelRaw, out int shownFeel);
            return shownFeel;
        }

        /// <summary>The value of a Free/Sync switch as the control shows it: 0 Free, 1 Sync.</summary>
        public int ModeIndex(int divisionRaw, int modeRaw) => IsFree(divisionRaw, modeRaw) ? 0 : 1;

        // ---- picks -------------------------------------------------------------------------------------------------------

        /// <summary>The user chose Free.</summary>
        public TimingWrite PickFree() => mode != null ? new TimingWrite(null, null, mode.Min + 1) : new TimingWrite(freeEntry >= 0 ? division.Min + freeEntry : (int?)null, null, null);

        /// <summary>The user chose Sync: back to the last division the timing had (<paramref name="lastDivisionRaw"/>), or a quarter note.</summary>
        public TimingWrite PickSync(int divisionRaw, int lastDivisionRaw)
        {
            if (mode != null) return new TimingWrite(null, null, mode.Min);
            if (!IsFree(divisionRaw, 0)) return new TimingWrite(null, null, null);
            if (lastDivisionRaw >= division.Min && lastDivisionRaw <= division.Max && !IsFree(lastDivisionRaw, 0)) return new TimingWrite(lastDivisionRaw, null, null);
            foreach (var e in picker) if (e.Beats == 1) return new TimingWrite(division.Min + e.Index, null, null);
            return new TimingWrite(picker.Count > 0 ? division.Min + picker[0].Index : (int?)null, null, null);
        }

        /// <summary>The user chose a division in the picker. An old inline entry's Feel is kept (1/16T then 1/8 is 1/8 triplet).</summary>
        public TimingWrite PickDivision(int divisionRaw, int feelRaw, SyncEntry picked)
        {
            int? f = null;
            if (feel != null && !IsFree(divisionRaw, 0))
            {
                Shown(divisionRaw, feelRaw, out int shown);
                int now = feelRaw - feel.Min;
                if (shown != now) f = feel.Min + shown;
            }
            return new TimingWrite(division.Min + picked.Index, f, mode != null ? mode.Min : (int?)null);
        }

        /// <summary>The user chose a Feel. On an old inline entry the division is first made plain, so the two never multiply.</summary>
        public TimingWrite PickFeel(int divisionRaw, int feelRaw, int newFeelRaw)
        {
            int idx = Index(divisionRaw);
            int plain = TempoSync.PlainIndex(division.Names, idx, feelRaw - (feel?.Min ?? 0), out _);
            return new TimingWrite(plain != idx ? division.Min + plain : (int?)null, newFeelRaw, null);
        }

        // ---- the knob in Sync -----------------------------------------------------------------------------------------------

        /// <summary>The divisions the knob steps through in Sync, longest first by length (a 16-bar entry an older list kept comes first, so it stays reachable).</summary>
        public IReadOnlyList<SyncEntry> Steps
        {
            get
            {
                if (steps == null)
                {
                    var l = new List<SyncEntry>(picker);
                    l.Sort((x, y) => y.Beats.CompareTo(x.Beats));
                    steps = l;
                }
                return steps;
            }
        }

        List<SyncEntry> steps;

        /// <summary>Where the stored division sits among <see cref="Steps"/> (0 when it is none of them).</summary>
        public int StepOf(int divisionRaw, int feelRaw)
        {
            var e = Shown(divisionRaw, feelRaw, out _);
            for (int i = 0; i < Steps.Count; i++) if (Steps[i].Index == e.Index) return i;
            return 0;
        }

        /// <summary>
        /// The knob moved to step <paramref name="step"/>. A division that cannot fit the machine's longest time at this tempo is passed over for
        /// the next shorter one that does (the picker greys those out); the Feel an old inline entry had is kept, as picking a division does.
        /// </summary>
        public TimingWrite PickStep(int divisionRaw, int feelRaw, int step, double bpm)
        {
            int n = Steps.Count;
            if (n == 0) return new TimingWrite(null, null, null);
            int i = Math.Clamp(step, 0, n - 1);
            int f = feel != null ? feelRaw - feel.Min : 0;
            while (i < n - 1 && !Fits(Steps[i], f, bpm)) i++;
            var w = PickDivision(divisionRaw, feelRaw, Steps[i]);
            return w;
        }

        /// <summary>What the knob reads in Sync: "1/8 dotted", "2 bars", with "(clamped)" after a division the machine cannot run at this tempo.</summary>
        public string KnobText(int divisionRaw, int feelRaw, int modeRaw, double bpm)
        {
            var e = Shown(divisionRaw, feelRaw, out int shownFeel);
            int f = feel != null ? feelRaw - feel.Min : 0;
            string t = TempoSync.Label(e.DivisionBeats, f != 0 ? f : shownFeel);
            return Clamped(divisionRaw, feelRaw, modeRaw, bpm) ? t + " (clamped)" : t;
        }

        /// <summary>
        /// The note of the stored division as the Sync readouts name it: "1/8", "2 bars"; with the Feel when it is not Straight, written "1/8D", "1/16T",
        /// "1/8Q" for a fraction (the old inline names) and in words for a bar count ("2 bars dotted").
        /// </summary>
        public string NoteLabel(int divisionRaw, int feelRaw)
        {
            var e = Shown(divisionRaw, feelRaw, out int shownFeel);
            int f = feel != null ? feelRaw - feel.Min : 0;
            int ff = f != 0 ? f : shownFeel;
            string plain = TempoSync.Label(e.DivisionBeats, 0);
            if (ff <= 0) return plain;
            if (plain.IndexOf('/') < 0) return TempoSync.Label(e.DivisionBeats, ff);
            return plain + (ff == 1 ? "D" : ff == 2 ? "T" : "Q");
        }

        /// <summary>
        /// UX49: a time in ms as the engine reads it once it is rounded to a multiple of the stored note at <paramref name="bpm"/> (Neo Prism's Low time and
        /// High time in Sync): "0", "1/8", "1/8×3", "1/16D×2". Null when the timing is Free.
        /// </summary>
        public string RoundedText(double ms, int divisionRaw, int feelRaw, double bpm)
        {
            double unit = Beats(divisionRaw, feelRaw, 0);
            if (unit <= 0) return null;
            int count = RoundedCount(ms, unit, bpm);
            string note = NoteLabel(divisionRaw, feelRaw);
            return count <= 0 ? "0" : count == 1 ? note : note + "×" + count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>How many notes of <paramref name="unitBeats"/> a time of <paramref name="ms"/> is rounded to at <paramref name="bpm"/> (the engine's own rounding).</summary>
        public static int RoundedCount(double ms, double unitBeats, double bpm) =>
            unitBeats <= 0 ? 0 : (int)Math.Round(ms / 1000.0 / TempoSync.Seconds(unitBeats, bpm));

        // ---- time --------------------------------------------------------------------------------------------------------

        /// <summary>The length in beats of the stored pair (inline feel included, then the Feel parameter); 0 when Free.</summary>
        public double Beats(int divisionRaw, int feelRaw, int modeRaw)
        {
            if (IsFree(divisionRaw, modeRaw)) return 0;
            var e = entries[Index(divisionRaw)];
            return TempoSync.Beats(e.Beats, feel != null ? feelRaw - feel.Min : 0);
        }

        /// <summary>Whether a division at the current Feel fits the machine's longest time at this tempo (always true with no longest time).</summary>
        public bool Fits(SyncEntry e, int feelRaw, double bpm)
        {
            if (MaxSeconds <= 0) return true;
            return TempoSync.Seconds(TempoSync.Beats(e.Beats, feel != null ? feelRaw - feel.Min : 0), bpm) <= MaxSeconds;
        }

        /// <summary>Whether the stored sync time is longer than the machine runs (it is clamped).</summary>
        public bool Clamped(int divisionRaw, int feelRaw, int modeRaw, double bpm)
        {
            double b = Beats(divisionRaw, feelRaw, modeRaw);
            return MaxSeconds > 0 && b > 0 && TempoSync.Seconds(b, bpm) > MaxSeconds;
        }

        /// <summary>What the readout says: "1/8 dotted = 375 ms at 120 BPM", "1/4 = 2.00 Hz at 120 BPM", "... (clamped to 10 s)". Free: the free value.</summary>
        public string Readout(int divisionRaw, int feelRaw, int modeRaw, double bpm, string freeValueText)
        {
            if (IsFree(divisionRaw, modeRaw)) return freeValueText ?? "";
            double beats = Beats(divisionRaw, feelRaw, modeRaw);
            if (beats <= 0) return freeValueText ?? "";
            var e = Shown(divisionRaw, feelRaw, out int shownFeel);
            string name = TempoSync.Label(e.DivisionBeats, feel != null ? (feelRaw - feel.Min != 0 ? feelRaw - feel.Min : shownFeel) : 0);
            string bpmText = Math.Round(bpm).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + NeoBuzz.Dsp.ValueFormat.Nbsp + "BPM";
            if (OutputHz) return name + " = " + ParamDef.Freq(TempoSync.Hz(beats, bpm)) + " at " + bpmText;
            double seconds = TempoSync.Seconds(beats, bpm);
            if (MaxSeconds > 0 && seconds > MaxSeconds) return name + " = " + ParamDef.Time(seconds) + ", clamped to " + ParamDef.Time(MaxSeconds) + " at " + bpmText;
            return name + " = " + ParamDef.Time(seconds) + " at " + bpmText;
        }
    }

    /// <summary>
    /// Where the tempo-time control's pieces sit (UX8, BP-5; UX33 halved its height): one layout for every timing. The knob (or the division
    /// drop-down of a timing with no knob of its own) stands at the control's top and the compact line (the Free | Sync switch and the Feel
    /// beside it) hangs under it. The line is the same height in Free and in Sync, so it never moves the knob. The control reserves room for
    /// the line under the knob only (it cost +48 px of height while it also reserved the same room above, for a shared centre line, and
    /// +24 px now); in a taller row the knob and its line stay together, centred.
    /// </summary>
    internal static class TempoTimeLayout
    {
        public const double LineHeight = 22, LineGap = 2, SwitchWidth = 72, FeelGap = 4, FeelWidth = 88, MinWidth = 88;

        /// <summary>The line's width: the switch, and the Feel beside it when the timing has one (hidden in Free, its room stays).</summary>
        public static double LineWidth(bool hasFeel) => hasFeel ? SwitchWidth + FeelGap + FeelWidth : SwitchWidth;

        /// <summary>The control's width: its knob's, the line's, or the least.</summary>
        public static double Width(double knobWidth, bool hasFeel) => Math.Max(Math.Max(MinWidth, knobWidth), LineWidth(hasFeel));

        /// <summary>The control's height for a knob (or drop-down) <paramref name="knobHeight"/> tall: the knob and the line under it (+24 px).</summary>
        public static double Height(double knobHeight) => knobHeight + LineGap + LineHeight;

        /// <summary>The knob's top in a control <paramref name="height"/> tall: the knob and its line are centred together (the top, when the control is as tall as it needs).</summary>
        public static double KnobTop(double height, double knobHeight) => (height - Height(knobHeight)) / 2;

        /// <summary>The line's top: under the knob.</summary>
        public static double LineTop(double height, double knobHeight) => KnobTop(height, knobHeight) + knobHeight + LineGap;

        /// <summary>The line's left edge in a control <paramref name="width"/> wide: centred.</summary>
        public static double LineLeft(double width, bool hasFeel) => (width - LineWidth(hasFeel)) / 2;
    }
}
