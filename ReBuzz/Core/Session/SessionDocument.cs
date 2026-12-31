#nullable disable
// Session View layout (fork addition). See docs/specs/session-view.md, section 4.2.
//
// The grid as stored in a song: scenes (rows), tracks (columns, one per sequence) and which
// clip sits in which slot. Pure data with no ReBuzz types, so it can be unit tested on its
// own (ReBuzz.SessionTests links this file). Tracks are identified by sequence index plus
// machine name, clips by clip name; SessionLayout keeps these in step with the live song.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace ReBuzz.Core.Session
{
    internal sealed class SessionDocument
    {
        /// <summary>Name of the song's BGUI subsection holding the layout.</summary>
        public const string SubSectionName = "SessionView";
        /// <summary>2 (NA2): audio clips' fades, crossfade tail and reverse (an older reader skips the attributes it doesn't know; the layout has no minimum reader).</summary>
        public const int FormatVersion = 2;

        /// <summary>A new or auto-filled grid shows at least this many scenes.</summary>
        public const int MinScenes = 8;

        /// <summary>Maximum master boost gain (+12 dB = 0xfffe / 0x4000, matching SessionMixer.MaxMasterGain without linking SessionMixer).</summary>
        internal const double MaxMasterGain = (double)0xfffe / 0x4000;

        public sealed class Scene
        {
            public string Name { get; set; } = "";
            /// <summary>Index into the theme's clip colours, -1 for none.</summary>
            public int ColorIndex { get; set; } = -1;
            /// <summary>Tempo (BPM) set when the scene launches; 0 for none (0.5).</summary>
            public int Tempo { get; set; }
            /// <summary>Beats per bar set when the scene launches; 0 for none (0.5).</summary>
            public int BeatsPerBar { get; set; }
            /// <summary>Scene follow actions (0.6); never linked.</summary>
            public FollowSettings Follow { get; set; } = new FollowSettings();
        }

        /// <summary>
        /// Follow actions of a clip or scene (0.6, Live's): off by default; when on, at the follow
        /// time action A happens with <see cref="ChanceA"/> percent, else B. Actions are names of
        /// ClipFollowAction values. The time is "bars.beats.ticks" (Live's bars-beats-sixteenths;
        /// a tick is a sixteenth at 4 ticks per beat). Jump targets are scene rows, -1 for none.
        /// </summary>
        public sealed class FollowSettings
        {
            public const string DefaultTime = "1.0.0";

            public bool On { get; set; }
            public string A { get; set; } = "Next";
            public string B { get; set; } = "None";
            public int ChanceA { get; set; } = 100;
            /// <summary>Clips: at the end of the clip (after <see cref="Multiplier"/> loops) rather than after the time.</summary>
            public bool Linked { get; set; } = true;
            public int Multiplier { get; set; } = 1;
            public string Time { get; set; } = DefaultTime;
            public int JumpA { get; set; } = -1;
            public int JumpB { get; set; } = -1;

            public bool IsDefault =>
                !On && A == "Next" && B == "None" && ChanceA == 100 && Linked && Multiplier == 1 &&
                Time == DefaultTime && JumpA == -1 && JumpB == -1;

            public FollowSettings Clone() => (FollowSettings)MemberwiseClone();

            /// <summary>Ticks of a "bars.beats.ticks" time ("2", "1.2", "0.0.3" too); null if it isn't one.</summary>
            public static int? TicksOf(string time, int beatsPerBar, int ticksPerBeat)
            {
                var parts = (time ?? "").Trim().Split('.');
                if (parts.Length < 1 || parts.Length > 3) return null;
                var v = new int[3];
                for (int i = 0; i < parts.Length; i++)
                    if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out v[i])) return null;
                long ticks = ((long)v[0] * Math.Max(1, beatsPerBar) + v[1]) * Math.Max(1, ticksPerBeat) + v[2];
                return ticks > 0 && ticks <= 1_000_000 ? (int)ticks : null;
            }

            internal XElement ToXml()
            {
                var e = new XElement("Follow");
                if (On) e.SetAttributeValue("on", "true");
                if (A != "Next") e.SetAttributeValue("a", A);
                if (B != "None") e.SetAttributeValue("b", B);
                if (ChanceA != 100) e.SetAttributeValue("chanceA", ChanceA);
                if (!Linked) e.SetAttributeValue("linked", "false");
                if (Multiplier != 1) e.SetAttributeValue("multiplier", Multiplier);
                if (Time != DefaultTime) e.SetAttributeValue("time", Time);
                if (JumpA != -1) e.SetAttributeValue("jumpA", JumpA);
                if (JumpB != -1) e.SetAttributeValue("jumpB", JumpB);
                return e;
            }

            internal static FollowSettings FromXml(XElement e)
            {
                if (e == null) return new FollowSettings();
                string time = (string)e.Attribute("time") ?? DefaultTime;
                return new FollowSettings
                {
                    On = (string)e.Attribute("on") == "true",
                    A = (string)e.Attribute("a") ?? "Next",
                    B = (string)e.Attribute("b") ?? "None",
                    ChanceA = Math.Clamp(IntAttr(e, "chanceA", 100), 0, 100),
                    Linked = (string)e.Attribute("linked") != "false",
                    Multiplier = Math.Clamp(IntAttr(e, "multiplier", 1), 1, 999),
                    Time = TicksOf(time, 4, 4) != null ? time : DefaultTime,
                    JumpA = Math.Max(-1, IntAttr(e, "jumpA", -1)),
                    JumpB = Math.Max(-1, IntAttr(e, "jumpB", -1))
                };
            }
        }

        /// <summary>
        /// Launch settings of a clip (0.5, Live's clip view): stored per clip, since a clip is a
        /// clip. Ticks are clip rows. Launch modes and quantizations are names of
        /// ClipLaunchMode and LaunchQuantization values ("Global" for the session's).
        /// </summary>
        public sealed class ClipSettings
        {
            public const string GlobalQuantization = "Global";

            public string Mode { get; set; } = "Trigger";
            public string Quantization { get; set; } = GlobalQuantization;
            public bool Legato { get; set; }
            public bool Loop { get; set; } = true;
            /// <summary>Start marker in ticks.</summary>
            public int Start { get; set; }
            public int LoopStart { get; set; }
            /// <summary>Loop end (or end, without loop) in ticks, exclusive; 0 for the clip's end.</summary>
            public int LoopEnd { get; set; }
            /// <summary>Velocity sensitivity in percent: 0 none, 100 the softest note is silent.</summary>
            public int Velocity { get; set; }
            /// <summary>Follow actions (0.6).</summary>
            public FollowSettings Follow { get; set; } = new FollowSettings();
            /// <summary>An audio clip's audio (1.0); null for a clip clip.</summary>
            public AudioSettings Audio { get; set; }

            public bool IsDefault =>
                Mode == "Trigger" && Quantization == GlobalQuantization && !Legato && Loop &&
                Start == 0 && LoopStart == 0 && LoopEnd == 0 && Velocity == 0 && (Follow == null || Follow.IsDefault) && Audio == null;

            public ClipSettings Clone()
            {
                var c = (ClipSettings)MemberwiseClone();
                c.Follow = (Follow ?? new FollowSettings()).Clone();
                c.Audio = Audio?.Clone();
                return c;
            }

            internal XElement ToXml(string machine, string clip)
            {
                var e = new XElement("Clip", new XAttribute("machine", machine), new XAttribute("pattern", clip));
                if (Mode != "Trigger") e.SetAttributeValue("mode", Mode);
                if (Quantization != GlobalQuantization) e.SetAttributeValue("quantization", Quantization);
                if (Legato) e.SetAttributeValue("legato", "true");
                if (!Loop) e.SetAttributeValue("loop", "false");
                if (Start != 0) e.SetAttributeValue("start", Start);
                if (LoopStart != 0) e.SetAttributeValue("loopStart", LoopStart);
                if (LoopEnd != 0) e.SetAttributeValue("loopEnd", LoopEnd);
                if (Velocity != 0) e.SetAttributeValue("velocity", Velocity);
                if (Follow != null && !Follow.IsDefault) e.Add(Follow.ToXml());
                if (Audio != null) e.Add(Audio.ToXml());
                return e;
            }

            internal static ClipSettings FromXml(XElement e) => new ClipSettings
            {
                Mode = (string)e.Attribute("mode") ?? "Trigger",
                Quantization = (string)e.Attribute("quantization") ?? GlobalQuantization,
                Legato = (string)e.Attribute("legato") == "true",
                Loop = (string)e.Attribute("loop") != "false",
                Start = Math.Max(0, IntAttr(e, "start", 0)),
                LoopStart = Math.Max(0, IntAttr(e, "loopStart", 0)),
                LoopEnd = Math.Max(0, IntAttr(e, "loopEnd", 0)),
                Velocity = Math.Clamp(IntAttr(e, "velocity", 0), 0, 100),
                Follow = FollowSettings.FromXml(e.Element("Follow")),
                Audio = AudioSettings.FromXml(e.Element("Audio"))
            };
        }

        /// <summary>
        /// An audio clip's audio (1.0): the wave it plays (an index into the song's wavetable),
        /// the audio's tempo, how it follows the song's (its warp mode, and for Beats what is kept:
        /// the transients, or a grid), its warp markers, gain and pitch.
        /// </summary>
        public sealed class AudioSettings
        {
            public static readonly string[] WarpModes = { "Off", "Repitch", "Beats", "Complex", "Pro" };
            public static readonly string[] PreserveModes = { "Transients", "1/4", "1/8", "1/16" };

            /// <summary>
            /// The audio asset the clip plays (the song's audio store, docs/specs/neo-audio.md). Empty on a clip an older song made: it plays
            /// <see cref="Wave"/> until the layout migrates it to an asset (the wave stays as it is).
            /// </summary>
            public string Asset { get; set; } = "";
            /// <summary>Index into the wavetable (0-based): the wave an older song's clip played, and the wave a .bmx export writes the asset into.</summary>
            public int Wave { get; set; }
            /// <summary>The audio's tempo: its length in beats is its seconds times this over 60.</summary>
            public double Bpm { get; set; } = 120;
            /// <summary>The warp mode a new audio clip starts in (the user's decision of 2026-11-21).</summary>
            public const string DefaultWarp = "Pro";
            /// <summary>What a saved clip with no <c>warp</c> attribute means: the mode every song made before Pro became the default was saved with.</summary>
            public const string WarpWhenNotSaved = "Beats";
            public string Warp { get; set; } = DefaultWarp;
            public string Preserve { get; set; } = "Transients";
            /// <summary>Warp markers: this audio sample is heard on this clip beat. Fewer than two: straight, from <see cref="Bpm"/>.</summary>
            public List<(double Sample, double Beat)> Markers { get; set; } = new List<(double, double)>();
            public double GainDb { get; set; }
            /// <summary>Semitones, -48 to 48.</summary>
            public int Transpose { get; set; }
            /// <summary>Cents, -50 to 50.</summary>
            public int Detune { get; set; }

            /// <summary>Fade in over this many beats from the clip's start in the arrangement (NA2); 0 for none.</summary>
            public double FadeIn { get; set; }
            /// <summary>Fade out over this many beats to the clip's end in the arrangement.</summary>
            public double FadeOut { get; set; }
            /// <summary>The clip's audio goes on this many beats past its end, falling away, under what starts there (the first half of a crossfade).</summary>
            public double Tail { get; set; }
            /// <summary>The fade in is the second half of a crossfade (an equal-power curve), not a straight line.</summary>
            public bool CrossIn { get; set; }
            /// <summary>The audio plays backwards.</summary>
            public bool Reverse { get; set; }

            /// <summary>The grids "Auto-warp to grid" (AW5) puts transients on, with their length in beats.</summary>
            public static readonly (string Name, double Beats)[] AutoGrids =
                { ("1/4", 1), ("1/8", 0.5), ("1/16", 0.25), ("1/32", 0.125), ("1/4T", 2.0 / 3), ("1/8T", 1.0 / 3), ("1/16T", 1.0 / 6) };
            public const string DefaultAutoGrid = "1/16";
            public const int DefaultAutoSensitivity = 60, DefaultAutoReach = 40;
            /// <summary>The grid of Auto-warp to grid (one of <see cref="AutoGrids"/>); saved with the clip.</summary>
            public string AutoGrid { get; set; } = DefaultAutoGrid;
            /// <summary>Its transient detection's sensitivity, 0 to 100 (50: the detector as it is for slicing).</summary>
            public int AutoSensitivity { get; set; } = DefaultAutoSensitivity;
            /// <summary>Its reach, 0 to 50 %: a transient further than this share of a grid step from every line is left alone.</summary>
            public int AutoReach { get; set; } = DefaultAutoReach;
            /// <summary>Auto-warp to grid leaves long notes and pauses alone: no marker in a quiet or sustained passage (the Options popover's check box).</summary>
            public bool AutoLeaveSustained { get; set; } = true;
            /// <summary>The grid in beats (a name that is none of the grids counts as 1/16).</summary>
            public double AutoGridBeats => AutoGrids.FirstOrDefault(g => g.Name == AutoGrid) is var f && f.Name != null ? f.Beats : 0.25;

            public double Semitones => Transpose + Detune / 100.0;
            public float Gain => (float)Math.Pow(10, GainDb / 20);

            /// <summary>The grid Beats mode slices on (in beats; with transients, beats too), by <see cref="Preserve"/>.</summary>
            public double Grid => Preserve switch { "1/8" => 0.5, "1/16" => 0.25, _ => 1 };
            public bool PreservesTransients => Preserve != "1/4" && Preserve != "1/8" && Preserve != "1/16";

            public AudioSettings Clone()
            {
                var a = (AudioSettings)MemberwiseClone();
                a.Markers = new List<(double, double)>(Markers ?? new List<(double, double)>());
                return a;
            }

            internal XElement ToXml()
            {
                var e = new XElement("Audio", new XAttribute("wave", Wave), new XAttribute("bpm", Num(Bpm)));
                if (!string.IsNullOrEmpty(Asset)) e.SetAttributeValue("asset", Asset);
                // Pro (NA5) is written as Complex with pro="true": a build that does not know Pro reads Complex, the best mode it has, and
                // ignores the attribute; one that does reads Pro. No format version changes (an unknown attribute is no reason to refuse a file).
                if (Warp == "Pro") { e.SetAttributeValue("warp", "Complex"); e.SetAttributeValue("pro", "true"); }
                else if (Warp != WarpWhenNotSaved) e.SetAttributeValue("warp", Warp);       // written whenever it differs from what a missing attribute means
                if (Preserve != "Transients") e.SetAttributeValue("preserve", Preserve);
                if (GainDb != 0) e.SetAttributeValue("gain", Num(GainDb));
                if (Transpose != 0) e.SetAttributeValue("transpose", Transpose);
                if (Detune != 0) e.SetAttributeValue("detune", Detune);
                if (FadeIn != 0) e.SetAttributeValue("fadeIn", Num(FadeIn));
                if (FadeOut != 0) e.SetAttributeValue("fadeOut", Num(FadeOut));
                if (Tail != 0) e.SetAttributeValue("tail", Num(Tail));
                if (CrossIn) e.SetAttributeValue("crossIn", "true");
                if (Reverse) e.SetAttributeValue("reverse", "true");
                if (AutoGrid != DefaultAutoGrid) e.SetAttributeValue("autoGrid", AutoGrid);
                if (AutoSensitivity != DefaultAutoSensitivity) e.SetAttributeValue("autoSens", AutoSensitivity);
                if (AutoReach != DefaultAutoReach) e.SetAttributeValue("autoReach", AutoReach);
                if (!AutoLeaveSustained) e.SetAttributeValue("autoSustained", "false");
                foreach (var (sample, beat) in Markers ?? new List<(double, double)>())
                    e.Add(new XElement("Marker", new XAttribute("sample", Num(sample)), new XAttribute("beat", Num(beat))));
                return e;
            }

            internal static AudioSettings FromXml(XElement e)
            {
                if (e == null) return null;
                string warp = (string)e.Attribute("warp") ?? WarpWhenNotSaved;           // an older song: no attribute is Beats, whatever a new clip starts in
                if (warp == "Complex" && (string)e.Attribute("pro") == "true") warp = "Pro";
                string preserve = (string)e.Attribute("preserve") ?? "Transients";
                var a = new AudioSettings
                {
                    Asset = (string)e.Attribute("asset") ?? "",
                    Wave = Math.Max(0, IntAttr(e, "wave", 0)),
                    Bpm = Math.Clamp(DoubleAttr(e, "bpm", 120), 1, 999),
                    Warp = Array.IndexOf(WarpModes, warp) >= 0 ? warp : WarpWhenNotSaved,
                    Preserve = Array.IndexOf(PreserveModes, preserve) >= 0 ? preserve : "Transients",
                    GainDb = Math.Clamp(DoubleAttr(e, "gain", 0), -70, 24),
                    Transpose = Math.Clamp(IntAttr(e, "transpose", 0), -48, 48),
                    Detune = Math.Clamp(IntAttr(e, "detune", 0), -50, 50),
                    FadeIn = Math.Clamp(DoubleAttr(e, "fadeIn", 0), 0, 1e6),
                    FadeOut = Math.Clamp(DoubleAttr(e, "fadeOut", 0), 0, 1e6),
                    Tail = Math.Clamp(DoubleAttr(e, "tail", 0), 0, 1e6),
                    CrossIn = (string)e.Attribute("crossIn") == "true",
                    Reverse = (string)e.Attribute("reverse") == "true",
                    AutoSensitivity = Math.Clamp(IntAttr(e, "autoSens", DefaultAutoSensitivity), 0, 100),
                    AutoReach = Math.Clamp(IntAttr(e, "autoReach", DefaultAutoReach), 0, 50),
                    AutoLeaveSustained = (string)e.Attribute("autoSustained") != "false",
                };
                string grid = (string)e.Attribute("autoGrid");
                if (grid != null && AutoGrids.Any(g => g.Name == grid)) a.AutoGrid = grid;
                foreach (var m in e.Elements("Marker"))
                {
                    double sample = DoubleAttr(m, "sample", double.NaN), beat = DoubleAttr(m, "beat", double.NaN);
                    if (double.IsFinite(sample) && double.IsFinite(beat)) a.Markers.Add((sample, beat));
                }
                return a;
            }

            static string Num(double v) => v.ToString("R", CultureInfo.InvariantCulture);
        }

        /// <summary>Clip settings by (machine, clip); clips without an entry use the defaults.</summary>
        public Dictionary<(string Machine, string Clip), ClipSettings> Clips { get; } = new Dictionary<(string, string), ClipSettings>();

        /// <summary>A clip's clip settings (a copy; the defaults if it has none).</summary>
        public ClipSettings GetClip(string machine, string clip) =>
            Clips.TryGetValue((machine ?? "", clip ?? ""), out var c) ? c.Clone() : new ClipSettings();

        /// <summary>Stores a clip's clip settings; default settings remove the entry.</summary>
        public void SetClip(string machine, string clip, ClipSettings settings)
        {
            var key = (machine ?? "", clip ?? "");
            if (settings == null || settings.IsDefault)
                Clips.Remove(key);
            else
                Clips[key] = settings.Clone();
        }

        public sealed class Track
        {
            /// <summary>Index in ISong.Sequences when last reconciled.</summary>
            public int Sequence { get; set; }
            public string Machine { get; set; } = "";
            /// <summary>Index into the theme's clip colours, -1 for none.</summary>
            public int ColorIndex { get; set; } = -1;
            /// <summary>Scene index to clip name.</summary>
            public SortedDictionary<int, string> Slots { get; } = new SortedDictionary<int, string>();

            public Track Clone()
            {
                var t = new Track { Sequence = Sequence, Machine = Machine, ColorIndex = ColorIndex };
                foreach (var s in Slots) t.Slots[s.Key] = s.Value;
                return t;
            }

            public bool IsEmpty => Slots.Count == 0 && ColorIndex < 0;
        }

        /// <summary>What the layout needs to know about one sequence of the song.</summary>
        public readonly record struct SongTrack(string Machine, IReadOnlyList<string> Clips);

        /// <summary>
        /// The session's settings (0.6.1): time signature and quantization, view and performance
        /// state, the song's MIDI map. They are saved with the layout but are not grid edits:
        /// undo snapshots share the live instance, so undoing a grid edit never changes them.
        /// </summary>
        public SessionSettings Settings { get; set; } = new SessionSettings();

        public int BeatsPerBar { get => Settings.BeatsPerBar; set => Settings.BeatsPerBar = value; }
        public string LaunchQuantization { get => Settings.LaunchQuantization; set => Settings.LaunchQuantization = value; }
        /// <summary>Length of clips created in the grid, in bars.</summary>
        public int ClipBars { get => Settings.ClipBars; set => Settings.ClipBars = value; }
        /// <summary>MIDI mapping stored with this song, overriding the user's; null for none.</summary>
        public SessionMidiMap SongMidi { get => Settings.SongMidi; set => Settings.SongMidi = value; }
        /// <summary>Clip and scene follow actions happen (Live's global switch, 0.6).</summary>
        public bool FollowActionsEnabled { get => Settings.FollowActionsEnabled; set => Settings.FollowActionsEnabled = value; }
        /// <summary>A scene launch stops the clips of tracks it has no clip for (Live's stop buttons in empty slots).</summary>
        public bool ScenesStopOtherClips { get => Settings.ScenesStopOtherClips; set => Settings.ScenesStopOtherClips = value; }
        /// <summary>Crossfader side of a machine: "A" or "B" (none if absent).</summary>
        public Dictionary<string, string> Crossfade => Settings.Crossfade;
        /// <summary>Crossfader: 0 all A, 1 all B.</summary>
        public double CrossfaderPosition { get => Settings.CrossfaderPosition; set => Settings.CrossfaderPosition = value; }
        /// <summary>Crossfader curve: "Dipless", "Constant power" or "Fast cut".</summary>
        public string CrossfaderCurve { get => Settings.CrossfaderCurve; set => Settings.CrossfaderCurve = value; }
        /// <summary>Whether the mixer section is shown under the grid.</summary>
        public bool ShowMixer { get => Settings.ShowMixer; set => Settings.ShowMixer = value; }
        /// <summary>Whether the mixer strips show their input row (Audio From, MIDI From, Monitor, meter).</summary>
        public bool ShowIO { get => Settings.ShowIO; set => Settings.ShowIO = value; }
        /// <summary>Whether the clip panel is shown beside the grid (0.5).</summary>
        public bool ShowClipPanel { get => Settings.ShowClipPanel; set => Settings.ShowClipPanel = value; }
        /// <summary>Machine groups shown folded (by name).</summary>
        public HashSet<string> CollapsedGroups => Settings.CollapsedGroups;
        /// <summary>Length of new takes in bars (0.7); 0 records until stopped.</summary>
        public int RecordBars { get => Settings.RecordBars; set => Settings.RecordBars = value; }
        /// <summary>Bars the metronome counts in before a take recorded from a stopped transport (0.7).</summary>
        public int CountInBars { get => Settings.CountInBars; set => Settings.CountInBars = value; }
        /// <summary>The metronome clicks while the session plays (0.7).</summary>
        public bool Metronome { get => Settings.Metronome; set => Settings.Metronome = value; }
        /// <summary>How far Quantize moves a warp marker toward the grid, in percent (WM1): the Audio page's field, kept with the song.</summary>
        public int QuantizeStrength { get => Settings.QuantizeStrength; set => Settings.QuantizeStrength = value; }

        /// <summary>Made up from the song, not edited yet (0.6.1): not saved, so plain songs stay plain. Not serialized.</summary>
        internal bool AutoFilled { get; set; }

        // Mixer (0.4): routing is part of the layout (undoable).
        /// <summary>Machines shown as return tracks (by name, in order); tracks send to them.</summary>
        public List<string> Returns { get; } = new List<string>();
        /// <summary>Machine the Cue buttons connect tracks to (a second output), or "" for none. A setting (0.4).</summary>
        public string CueMachine { get => Settings.CueMachine; set => Settings.CueMachine = value ?? ""; }
        /// <summary>Master fader boost above 0 dB (1.0 .. MaxMasterGain, default 1.0).</summary>
        public double MasterBoostGain { get => Settings.MasterBoostGain; set => Settings.MasterBoostGain = value; }
        public List<Scene> Scenes { get; } = new List<Scene>();
        public List<Track> Tracks { get; } = new List<Track>();

        /// <summary>
        /// What each machine's tracks listen to (docs/specs/neo-audio.md "Inputs and arm"), by machine name. A machine with no entry has
        /// the defaults: audio from what is wired, MIDI from all inputs. Edits are undo steps; arm is not kept here.
        /// </summary>
        public Dictionary<string, TrackInput> Inputs { get; } = new Dictionary<string, TrackInput>(StringComparer.Ordinal);

        /// <summary>A machine's inputs (a copy; the defaults if it has none).</summary>
        public TrackInput GetInput(string machine) => machine != null && Inputs.TryGetValue(machine, out var i) ? i.Clone() : new TrackInput();

        /// <summary>Stores a machine's inputs; the defaults remove the entry.</summary>
        public void SetInput(string machine, TrackInput input)
        {
            if (string.IsNullOrEmpty(machine)) return;
            if (input == null || input.IsDefault) Inputs.Remove(machine);
            else Inputs[machine] = input.Clone();
        }

        // ------------------------------------------------------------------ identity (0.6.1)

        /// <summary>
        /// Marks a retired name: a deleted clip's or machine's name as the layout keeps it
        /// (in undo snapshots and the graveyard) until the object comes back, so that a new
        /// clip or machine reusing the name inherits nothing. A private-use character no song
        /// uses; retired names are never written to files.
        /// </summary>
        public const char RetiredMark = '\uE000';

        public static string Retire(string name, int id) => $"{RetiredMark}{id}{RetiredMark}{name}";

        public static bool IsRetired(string name) => !string.IsNullOrEmpty(name) && name[0] == RetiredMark;

        /// <summary>
        /// Forgets a retired name for good (0.6.2: nothing will bring it back): its places become
        /// empty and its settings go.
        /// </summary>
        public void PurgeRetired(string retired)
        {
            if (!IsRetired(retired)) return;
            foreach (var t in Tracks)
            {
                if (t.Machine == retired) t.Machine = "";
                foreach (var key in t.Slots.Where(s => s.Value == retired).Select(s => s.Key).ToList())
                    t.Slots.Remove(key);
            }
            foreach (var key in Clips.Keys.Where(k => k.Machine == retired || k.Clip == retired).ToList())
                Clips.Remove(key);
            Crossfade.Remove(retired);
            Inputs.Remove(retired);
            Returns.Remove(retired);
            if (CueMachine == retired) CueMachine = "";
        }

        /// <summary>A new sequence at <paramref name="index"/> (0.6.1): an empty track there, later ones move down.</summary>
        public Track InsertTrack(int index, string machine)
        {
            index = Math.Clamp(index, 0, Tracks.Count);
            var track = new Track { Machine = machine ?? "" };
            Tracks.Insert(index, track);
            Renumber();
            return track;
        }

        /// <summary>The sequence at <paramref name="index"/> was removed (0.6.1): its track goes. Returns it.</summary>
        public Track RemoveTrack(int index)
        {
            if (index < 0 || index >= Tracks.Count) return null;
            var track = Tracks[index];
            Tracks.RemoveAt(index);
            Renumber();
            return track;
        }

        /// <summary>
        /// A removed sequence came back at <paramref name="index"/> (0.6.2): the empty track made
        /// for it there gets <paramref name="track"/>'s contents, if it is still empty and of
        /// the same machine. Returns whether it did.
        /// </summary>
        public bool PutTrack(int index, Track track)
        {
            if (track == null || index < 0 || index >= Tracks.Count) return false;
            var here = Tracks[index];
            if (!here.IsEmpty || here.Machine != track.Machine) return false;
            var copy = track.Clone();
            copy.Sequence = index;
            Tracks[index] = copy;
            EnsureScenes();
            return true;
        }

        /// <summary>Two sequences swapped places (0.6.1): their tracks follow.</summary>
        public void SwapTracks(int a, int b)
        {
            if (a == b || a < 0 || b < 0 || a >= Tracks.Count || b >= Tracks.Count) return;
            (Tracks[a], Tracks[b]) = (Tracks[b], Tracks[a]);
            Renumber();
        }

        void Renumber()
        {
            for (int i = 0; i < Tracks.Count; i++)
                Tracks[i].Sequence = i;
        }

        /// <summary>A deep copy (retired names included) sharing <see cref="Settings"/>: an undo snapshot.</summary>
        public SessionDocument CloneLayout()
        {
            var copy = Load(new MemoryStream(ToBytes())) ?? new SessionDocument();
            copy.Settings = Settings;
            return copy;
        }

        // ------------------------------------------------------------------ building

        /// <summary>
        /// Grid for a song without session data: one track per sequence, each machine's clips
        /// down the scenes in order.
        /// </summary>
        public static SessionDocument AutoFill(IReadOnlyList<SongTrack> song)
        {
            var doc = new SessionDocument();
            for (int i = 0; i < song.Count; i++)
            {
                var track = new Track { Sequence = i, Machine = song[i].Machine ?? "" };
                var clips = song[i].Clips ?? Array.Empty<string>();
                for (int p = 0; p < clips.Count; p++)
                    track.Slots[p] = clips[p];
                doc.Tracks.Add(track);
            }
            doc.EnsureScenes();
            return doc;
        }

        /// <summary>
        /// Brings the tracks in line with the song's sequences (same order) and drops slots whose
        /// clip no longer exists. A track is matched to a sequence by, in order: same index and
        /// machine; same machine elsewhere (sequence moved); same index whose machine is gone from
        /// the song (machine renamed). Unmatched sequences get empty tracks; unmatched tracks go.
        /// </summary>
        public void Reconcile(IReadOnlyList<SongTrack> song)
        {
            var used = new HashSet<Track>();
            var songMachines = new HashSet<string>(song.Select(s => s.Machine ?? ""));
            var result = new List<Track>(song.Count);

            for (int i = 0; i < song.Count; i++)
            {
                string machine = song[i].Machine ?? "";
                var track =
                    Tracks.FirstOrDefault(t => !used.Contains(t) && t.Sequence == i && t.Machine == machine) ??
                    Tracks.FirstOrDefault(t => !used.Contains(t) && t.Machine == machine) ??
                    Tracks.FirstOrDefault(t => !used.Contains(t) && t.Sequence == i && !songMachines.Contains(t.Machine)) ??
                    new Track();
                used.Add(track);
                track.Sequence = i;
                track.Machine = machine;

                var clips = new HashSet<string>(song[i].Clips ?? Array.Empty<string>());
                // A retired clip keeps its place (0.6.2): an undo may bring it back there.
                foreach (var scene in track.Slots.Where(s => !clips.Contains(s.Value) && !IsRetired(s.Value)).Select(s => s.Key).ToList())
                    track.Slots.Remove(scene);

                result.Add(track);
            }

            Tracks.Clear();
            Tracks.AddRange(result);
            EnsureScenes();

            // Clip settings of deleted clips go (machines without a track keep theirs: the
            // track may come back with an undo).
            var clipsByMachine = new Dictionary<string, HashSet<string>>();
            foreach (var t in song)
            {
                if (!clipsByMachine.TryGetValue(t.Machine ?? "", out var set))
                    clipsByMachine[t.Machine ?? ""] = set = new HashSet<string>();
                set.UnionWith(t.Clips ?? Array.Empty<string>());
            }
            foreach (var key in Clips.Keys.Where(k => !IsRetired(k.Clip) && clipsByMachine.TryGetValue(k.Machine, out var set) && !set.Contains(k.Clip)).ToList())
                Clips.Remove(key);
        }

        /// <summary>Makes sure every used scene row exists, and at least <see cref="MinScenes"/>.</summary>
        public void EnsureScenes()
        {
            int needed = MinScenes;
            foreach (var t in Tracks)
                if (t.Slots.Count > 0) needed = Math.Max(needed, t.Slots.Keys.Max() + 1);
            while (Scenes.Count < needed)
                Scenes.Add(new Scene());
        }

        // ------------------------------------------------------------------ editing

        /// <summary>The clip in a slot, or null (a retired clip's place counts as empty, 0.6.2).</summary>
        public string GetSlot(int track, int scene) =>
            track >= 0 && track < Tracks.Count && Tracks[track].Slots.TryGetValue(scene, out var p) && !IsRetired(p) ? p : null;

        public void SetSlot(int track, int scene, string clip)
        {
            if (track < 0 || track >= Tracks.Count) throw new ArgumentOutOfRangeException(nameof(track));
            if (scene < 0) throw new ArgumentOutOfRangeException(nameof(scene));
            if (string.IsNullOrEmpty(clip))
                Tracks[track].Slots.Remove(scene);
            else
                Tracks[track].Slots[scene] = clip;
            EnsureScenes();
        }

        public void ClearSlot(int track, int scene) => SetSlot(track, scene, null);

        /// <summary>Inserts an empty scene at <paramref name="index"/>, moving later rows down.</summary>
        public void InsertScene(int index)
        {
            index = Math.Clamp(index, 0, Scenes.Count);
            Scenes.Insert(index, new Scene());
            foreach (var t in Tracks)
                ShiftSlots(t, index, +1);
            ShiftJumps(index, +1, removed: -1);
        }

        /// <summary>Removes a scene and its slots, moving later rows up.</summary>
        public void RemoveScene(int index)
        {
            if (index < 0 || index >= Scenes.Count) return;
            Scenes.RemoveAt(index);
            foreach (var t in Tracks)
            {
                t.Slots.Remove(index);
                ShiftSlots(t, index + 1, -1);
            }
            ShiftJumps(index + 1, -1, removed: index);
            EnsureScenes();
        }

        /// <summary>
        /// Follow actions' Jump targets (scene rows) follow rows inserted or removed (0.6.1): rows
        /// from <paramref name="from"/> move by <paramref name="delta"/>; a jump to the
        /// <paramref name="removed"/> row has nowhere to go and is cleared.
        /// </summary>
        void ShiftJumps(int from, int delta, int removed)
        {
            int Shift(int row) => row < 0 ? row : row == removed ? -1 : row >= from ? row + delta : row;
            var all = Scenes.Select(sc => sc.Follow).Concat(Clips.Values.Select(c => c.Follow)).Where(f => f != null);
            foreach (var f in all)
            {
                f.JumpA = Shift(f.JumpA);
                f.JumpB = Shift(f.JumpB);
            }
        }

        /// <summary>Most scene rows a layout may have (0.6.1: a damaged file can't allocate millions).</summary>
        public const int MaxScenes = 4096;
        /// <summary>Longest fixed take, in bars (0.7).</summary>
        public const int MaxRecordBars = 64;
        /// <summary>Longest count-in, in bars (0.7).</summary>
        public const int MaxCountInBars = 4;

        /// <summary>Inserts a copy of a scene (name, colour, slots) below it.</summary>
        public void DuplicateScene(int index)
        {
            if (index < 0 || index >= Scenes.Count) return;
            var source = Scenes[index];
            InsertScene(index + 1);
            Scenes[index + 1].Name = source.Name;
            Scenes[index + 1].ColorIndex = source.ColorIndex;
            Scenes[index + 1].Tempo = source.Tempo;
            Scenes[index + 1].BeatsPerBar = source.BeatsPerBar;
            Scenes[index + 1].Follow = source.Follow.Clone();
            foreach (var t in Tracks)
                if (t.Slots.TryGetValue(index, out var p))
                    t.Slots[index + 1] = p;
        }

        /// <summary>
        /// Moves (or copies) a slot's clip to another scene of the same track, replacing what was
        /// there. Returns false if the source slot is empty.
        /// </summary>
        public bool MoveSlot(int track, int fromScene, int toScene, bool copy)
        {
            if (track < 0 || track >= Tracks.Count || toScene < 0) return false;
            var slots = Tracks[track].Slots;
            if (!slots.TryGetValue(fromScene, out var clip) || IsRetired(clip)) return false;
            if (fromScene == toScene) return true;
            if (!copy) slots.Remove(fromScene);
            slots[toScene] = clip;
            EnsureScenes();
            return true;
        }

        static void ShiftSlots(Track track, int from, int delta)
        {
            var moved = track.Slots.Where(s => s.Key >= from).ToList();
            foreach (var s in moved) track.Slots.Remove(s.Key);
            foreach (var s in moved) track.Slots[s.Key + delta] = s.Value;
        }

        public void RenameClip(string machine, string oldName, string newName)
        {
            foreach (var t in Tracks.Where(t => t.Machine == machine))
                foreach (var scene in t.Slots.Where(s => s.Value == oldName).Select(s => s.Key).ToList())
                    t.Slots[scene] = newName;
            if (Clips.Remove((machine, oldName), out var clip))
                Clips[(machine, newName)] = clip;
        }

        public void RenameMachine(string oldName, string newName)
        {
            foreach (var t in Tracks.Where(t => t.Machine == oldName))
                t.Machine = newName;
            foreach (var key in Clips.Keys.Where(k => k.Machine == oldName).ToList())
            {
                Clips.Remove(key, out var clip);
                Clips[(newName, key.Clip)] = clip;
            }
            if (Crossfade.Remove(oldName, out var side))
                Crossfade[newName] = side;
            if (Inputs.Remove(oldName, out var input))
                Inputs[newName] = input;
            foreach (var other in Inputs.Values)
                if (other.Audio.Kind == AudioFromKind.Track && other.Audio.Machine == oldName)
                    other.Audio = AudioFrom.Track(newName);
            for (int i = 0; i < Returns.Count; i++)
                if (Returns[i] == oldName) Returns[i] = newName;
            if (CueMachine == oldName) CueMachine = newName;
        }

        /// <summary>Clips of a scene row: (track index, clip name) for every filled slot.</summary>
        public IEnumerable<(int Track, string Clip)> SceneSlots(int scene)
        {
            for (int i = 0; i < Tracks.Count; i++)
                if (Tracks[i].Slots.TryGetValue(scene, out var p) && !IsRetired(p))
                    yield return (i, p);
        }

        // ------------------------------------------------------------------ persistence

        /// <summary>
        /// The layout as XML. Retired names (0.6.1) are left out unless
        /// <paramref name="includeRetired"/> (snapshots and copies keep them; files never do).
        /// </summary>
        public XDocument ToXml(bool includeRetired = false)
        {
            bool Keep(string name) => includeRetired || !IsRetired(name);
            var root = new XElement("Session",
                new XAttribute("version", FormatVersion),
                new XAttribute("beatsPerBar", BeatsPerBar),
                new XAttribute("launchQuantization", LaunchQuantization ?? "Bar"),
                new XAttribute("clipBars", ClipBars),
                ShowClipPanel ? null : new XAttribute("showClipPanel", "false"),
                FollowActionsEnabled ? null : new XAttribute("followActions", "false"),
                ScenesStopOtherClips ? new XAttribute("scenesStopOtherClips", "true") : null,
                QuantizeStrength == 100 ? null : new XAttribute("quantizeStrength", QuantizeStrength),
                new XElement("Scenes", Scenes.Select(s =>
                {
                    var e = new XElement("Scene");
                    if (!string.IsNullOrEmpty(s.Name)) e.SetAttributeValue("name", s.Name);
                    if (s.ColorIndex >= 0) e.SetAttributeValue("colorIndex", s.ColorIndex);
                    if (s.Tempo > 0) e.SetAttributeValue("tempo", s.Tempo);
                    if (s.BeatsPerBar > 0) e.SetAttributeValue("beatsPerBar", s.BeatsPerBar);
                    if (s.Follow != null && !s.Follow.IsDefault) e.Add(s.Follow.ToXml());
                    return e;
                })),
                new XElement("Tracks", Tracks.Select(t =>
                {
                    var e = new XElement("Track",
                        new XAttribute("sequence", t.Sequence),
                        new XAttribute("machine", Keep(t.Machine) ? t.Machine ?? "" : ""));
                    if (t.ColorIndex >= 0) e.SetAttributeValue("colorIndex", t.ColorIndex);
                    e.Add(t.Slots.Where(s => Keep(s.Value)).Select(s => new XElement("Slot",
                        new XAttribute("scene", s.Key),
                        new XAttribute("pattern", s.Value))));
                    return e;
                })),
                MixerXml(Keep),
                RecordBars == 0 && CountInBars == 0 && !Metronome ? null : new XElement("Record",
                    RecordBars == 0 ? null : new XAttribute("bars", RecordBars),
                    CountInBars == 0 ? null : new XAttribute("countIn", CountInBars),
                    Metronome ? new XAttribute("metronome", "true") : null),
                !Clips.Keys.Any(k => Keep(k.Machine) && Keep(k.Clip)) ? null : new XElement("Clips",
                    Clips.Where(c => Keep(c.Key.Machine) && Keep(c.Key.Clip))
                         .OrderBy(c => c.Key.Machine, StringComparer.Ordinal).ThenBy(c => c.Key.Clip, StringComparer.Ordinal)
                         .Select(c => c.Value.ToXml(c.Key.Machine, c.Key.Clip))),
                SongMidi?.ToXml(),
                !Inputs.Keys.Any(Keep) ? null : new XElement("Inputs",
                    Inputs.Where(i => Keep(i.Key) && !i.Value.IsDefault)
                          .OrderBy(i => i.Key, StringComparer.Ordinal)
                          .Select(i => i.Value.ToXml(i.Key))));
            return new XDocument(root);
        }

        XElement MixerXml(Func<string, bool> keep)
        {
            var e = new XElement("Mixer", new XAttribute("show", ShowMixer ? "true" : "false"));
            if (ShowIO) e.SetAttributeValue("io", "true");
            if (!string.IsNullOrEmpty(CueMachine) && keep(CueMachine)) e.SetAttributeValue("cue", CueMachine);
            if (MasterBoostGain > 1.0001) e.SetAttributeValue("masterGain", MasterBoostGain.ToString("0.######", CultureInfo.InvariantCulture));
            e.Add(Returns.Where(keep).Select(r => new XElement("Return", new XAttribute("machine", r))));
            e.Add(CollapsedGroups.OrderBy(g => g, StringComparer.Ordinal).Select(g => new XElement("Collapsed", new XAttribute("group", g))));
            var x = new XElement("Crossfader",
                new XAttribute("position", CrossfaderPosition.ToString("0.###", CultureInfo.InvariantCulture)),
                new XAttribute("curve", CrossfaderCurve ?? "Dipless"),
                Crossfade.Where(c => keep(c.Key)).OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => new XElement("Assign", new XAttribute("machine", c.Key), new XAttribute("side", c.Value))));
            if (Crossfade.Keys.Any(keep) || CrossfaderPosition != 0.5 || CrossfaderCurve != "Dipless")
                e.Add(x);
            return e;
        }

        /// <summary>Everything, retired names included (copies and change detection).</summary>
        public byte[] ToBytes() => new UTF8Encoding(false).GetBytes(ToXml(includeRetired: true).ToString(SaveOptions.DisableFormatting));

        /// <summary>Writes UTF-8 XML for a song file (no retired names); leaves the stream open.</summary>
        public void Save(Stream stream)
        {
            var bytes = new UTF8Encoding(false).GetBytes(ToXml().ToString(SaveOptions.None));
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush();
        }

        /// <summary>
        /// Reads a layout. Unknown elements and attributes are ignored and missing ones take
        /// defaults, so newer files still open. Returns null if the data isn't a session layout.
        /// </summary>
        public static SessionDocument Load(Stream stream)
        {
            if (stream == null) return null;
            try
            {
                var root = XDocument.Load(stream).Root;
                if (root == null || root.Name.LocalName != "Session") return null;

                var doc = new SessionDocument
                {
                    BeatsPerBar = Math.Clamp(IntAttr(root, "beatsPerBar", 4), 1, 64),
                    LaunchQuantization = (string)root.Attribute("launchQuantization") ?? "Bar",
                    ClipBars = Math.Clamp(IntAttr(root, "clipBars", 1), 1, 64),
                    ShowClipPanel = (string)root.Attribute("showClipPanel") != "false",
                    FollowActionsEnabled = (string)root.Attribute("followActions") != "false",
                    ScenesStopOtherClips = (string)root.Attribute("scenesStopOtherClips") == "true",
                    QuantizeStrength = Math.Clamp(IntAttr(root, "quantizeStrength", 100), 0, 100),
                    SongMidi = root.Element("Midi") is XElement midi ? SessionMidiMap.FromXml(midi) : null,
                };
                if (root.Element("Record") is XElement record)
                {
                    doc.RecordBars = Math.Clamp(IntAttr(record, "bars", 0), 0, MaxRecordBars);
                    doc.CountInBars = Math.Clamp(IntAttr(record, "countIn", 0), 0, MaxCountInBars);
                    doc.Metronome = (string)record.Attribute("metronome") == "true";
                }
                if (root.Element("Mixer") is XElement mixer)
                {
                    doc.ShowMixer = (string)mixer.Attribute("show") != "false";
                    doc.ShowIO = (string)mixer.Attribute("io") == "true";
                    doc.CueMachine = (string)mixer.Attribute("cue") ?? "";
                    doc.MasterBoostGain = Math.Clamp(DoubleAttr(mixer, "masterGain", 1.0), 1.0, MaxMasterGain);
                    foreach (var r in mixer.Elements("Return"))
                        if ((string)r.Attribute("machine") is string name && name.Length > 0 && !doc.Returns.Contains(name))
                            doc.Returns.Add(name);
                    foreach (var g in mixer.Elements("Collapsed"))
                        if ((string)g.Attribute("group") is string name && name.Length > 0)
                            doc.CollapsedGroups.Add(name);
                    if (mixer.Element("Crossfader") is XElement x)
                    {
                        if (double.TryParse((string)x.Attribute("position"), NumberStyles.Float, CultureInfo.InvariantCulture, out double pos) && !double.IsNaN(pos))
                            doc.CrossfaderPosition = Math.Clamp(pos, 0, 1);
                        doc.CrossfaderCurve = (string)x.Attribute("curve") ?? "Dipless";
                        foreach (var a in x.Elements("Assign"))
                            if ((string)a.Attribute("machine") is string m && m.Length > 0 && (string)a.Attribute("side") is string side && (side == "A" || side == "B"))
                                doc.Crossfade[m] = side;
                    }
                }
                foreach (var s in root.Element("Scenes")?.Elements("Scene") ?? Enumerable.Empty<XElement>())
                    doc.Scenes.Add(new Scene
                    {
                        Name = (string)s.Attribute("name") ?? "",
                        ColorIndex = IntAttr(s, "colorIndex", -1),
                        Tempo = Math.Clamp(IntAttr(s, "tempo", 0), 0, 500),
                        BeatsPerBar = Math.Clamp(IntAttr(s, "beatsPerBar", 0), 0, 64),
                        Follow = FollowSettings.FromXml(s.Element("Follow"))
                    });
                foreach (var c in root.Element("Clips")?.Elements("Clip") ?? Enumerable.Empty<XElement>())
                {
                    string machine = (string)c.Attribute("machine");
                    string clip = (string)c.Attribute("pattern");
                    if (!string.IsNullOrEmpty(machine) && !string.IsNullOrEmpty(clip))
                        doc.SetClip(machine, clip, ClipSettings.FromXml(c));
                }
                foreach (var i in root.Element("Inputs")?.Elements("Input") ?? Enumerable.Empty<XElement>())
                    if ((string)i.Attribute("machine") is string machineName && machineName.Length > 0)
                        doc.SetInput(machineName, TrackInput.FromXml(i));
                foreach (var t in root.Element("Tracks")?.Elements("Track") ?? Enumerable.Empty<XElement>())
                {
                    var track = new Track
                    {
                        Sequence = IntAttr(t, "sequence", doc.Tracks.Count),
                        Machine = (string)t.Attribute("machine") ?? "",
                        ColorIndex = IntAttr(t, "colorIndex", -1),
                    };
                    foreach (var slot in t.Elements("Slot"))
                    {
                        int scene = IntAttr(slot, "scene", -1);
                        string clip = (string)slot.Attribute("pattern");
                        if (scene >= 0 && scene < MaxScenes && !string.IsNullOrEmpty(clip))
                            track.Slots[scene] = clip;
                    }
                    doc.Tracks.Add(track);
                }
                doc.EnsureScenes();
                return doc;
            }
            catch (System.Xml.XmlException)
            {
                return null;
            }
        }

        static int IntAttr(XElement e, string name, int fallback) =>
            int.TryParse((string)e.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;

        static double DoubleAttr(XElement e, string name, double fallback) =>
            double.TryParse((string)e.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : fallback;
    }

    /// <summary>
    /// Session settings (0.6.1): what a song keeps besides its grid. Not grid edits: undo
    /// snapshots share the live instance (<see cref="SessionDocument.CloneLayout"/>).
    /// </summary>
    internal sealed class SessionSettings
    {
        public int BeatsPerBar { get; set; } = 4;
        public string LaunchQuantization { get; set; } = "Bar";
        public int ClipBars { get; set; } = 1;
        public SessionMidiMap SongMidi { get; set; }
        public bool FollowActionsEnabled { get; set; } = true;
        public bool ScenesStopOtherClips { get; set; }
        public Dictionary<string, string> Crossfade { get; } = new Dictionary<string, string>();
        public double CrossfaderPosition { get; set; } = 0.5;
        public string CrossfaderCurve { get; set; } = "Dipless";
        public bool ShowMixer { get; set; } = true;
        public bool ShowIO { get; set; }
        public bool ShowClipPanel { get; set; } = true;
        public HashSet<string> CollapsedGroups { get; } = new HashSet<string>();
        public string CueMachine { get; set; } = "";
        public double MasterBoostGain { get; set; } = 1.0;
        public int RecordBars { get; set; }
        public int CountInBars { get; set; }
        public bool Metronome { get; set; }
        public int QuantizeStrength { get; set; } = 100;
    }
}
