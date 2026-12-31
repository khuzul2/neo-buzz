#nullable disable
// Neo machines shared DSP (docs/specs/neo-patch.md §3, phase NM): the targets of a canvas modulator. Up to 8 slots,
// each a parameter of some machine (behind IModPort) with a depth, a polarity, an optional range and a curve. Once per
// update the bank turns the modulator's output (0 … 1) into a value for each target: base + depth × output × span,
// kept inside the target's range and its safe range, slewed so no write jumps further than the glide allows, and
// written once. A parameter someone else changes (a hand, the agent, automation) moves the base: the modulation rides
// on top of the new value. Removing a target (or the modulator) puts the base back. No allocation, and nothing but
// IEEE basic operations and PortableMath, so the null test holds on every platform.

using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace NeoBuzz.Dsp
{
    /// <summary>Choice lists that grew after songs saved modulator depths on them, by machine and parameter name, with their old last choice.</summary>
    internal static class LegacyChoiceSpans
    {
        /// <summary>SYN1 (tempo sync): the Sync, Rate and Feel lists that gained 1/64, bars, Free and Quintuplet at their end (SYN1a, SYN1b), with their old last choice.</summary>
        public static readonly (string Machine, string Parameter, int OldMax)[] SyncPins =
        {
            ("Neo Delay", "Sync", 8),
            ("Neo Delay", "Feel", 2),
            ("Neo LFO", "Feel", 2),
            ("Neo Random", "Feel", 2),
            ("Neo Arp", "Rate", 6),
            ("Neo Arp", "Feel", 2),
            ("Neo Pulse", "Rate", 6),
            ("Neo Pulse", "Feel", 2),
            ("Neo Notes", "Fixed rate", 6),
            ("Neo Notes", "Fixed feel", 2),
            ("Neo Notes", "Echo rate", 6),
            ("Neo Notes", "Echo feel", 2),
            // SYN1b
            ("Neo Step", "Rate", 8),
            ("Neo Chip", "Env sync", 11),
            ("Neo Chip", "Arp sync", 6),
            ("Neo Chop", "Slice feel", 2),
            ("Neo Chop", "Grid feel", 2),
            ("Neo Chop", "Retrigger feel", 2),
            ("Neo Chop", "Stop sync", 5),
            ("Neo Chop", "Start sync", 5),
            ("Neo Chop", "Gate rate", 4),
            ("Neo Chop", "Pan sync", 8),
            ("Neo Prism", "Scramble sync", 6),
            ("Neo Prism", "Delay sync", 4),
            ("Dye Essence", "LFO1 sync", 11),
            ("Dye Essence", "LFO2 sync", 11),
            ("Dye Essence", "LFO3 sync", 11),
            ("Dye Essence", "LFO4 sync", 11),
            ("Dye Essence", "Arp rate", 5),
            ("Dye Essence", "Arp feel", 2),
            ("Dye Essence", "Seq rate", 5),
            ("Dye Essence", "Seq feel", 2),
            ("Neo Poly", "LFO1 sync", 11),
            ("Neo Poly", "LFO2 sync", 11),
            ("Neo Wave", "LFO1 sync", 11),
            ("Neo Wave", "LFO2 sync", 11),
            ("Neo Ensemble", "Sync", 13),
            ("Neo Filter", "LFO sync", 18),
        };

        /// <summary>Neo Drive's Mode was 0 … 4 before EXT3; Neo Filter's Type was 0 … 6 before EXT1's Vowel; the tempo-sync lists of SYN1 are listed below. Null for every other parameter.</summary>
        public static int? OldMax(string machineName, string parameterName)
        {
            if (machineName == "Neo Drive" && parameterName == "Mode") return 4;
            if (machineName == "Neo Filter" && parameterName == "Type") return 6;
            foreach (var pin in SyncPins)
                if (pin.Machine == machineName && pin.Parameter == parameterName) return pin.OldMax;
            return null;
        }
    }

    /// <summary>One parameter, as the bank sees it (the host's IParameter behind it; fakes in the tests).</summary>
    internal interface IModPort
    {
        int Min { get; }
        int Max { get; }
        /// <summary>The range modulation may use (the manifest's safe range); the parameter's own when there is none.</summary>
        int SafeMin { get; }
        int SafeMax { get; }
        /// <summary>
        /// The top of the span a depth is a percentage of when a target names no range of its own: the parameter's own maximum, or the
        /// maximum it had before a choice list grew (Neo Drive's Mode: 4), so a saved depth moves what it moved.
        /// </summary>
        int SpanMax => Max;
        int Get();
        void Put(int raw);
    }

    internal sealed class ModSlot
    {
        public const int None = int.MinValue;

        // The setup (saved with the song).
        public bool Used;
        public string Machine = "";
        public string Param = "";
        public int ParamIndex = -1;
        public bool IsTrack;
        public int Track;
        public int Depth = 100;
        public bool Bipolar;
        public int RangeMin = None, RangeMax = None;
        /// <summary>
        /// The parameter's own range when the target was made or saved (song format 1, MODFU3): a depth is a percentage of it, so a choice list
        /// that grows later does not move what a saved depth reaches. None in a song saved before: then <see cref="LegacyChoiceSpans"/>, then the current range.
        /// </summary>
        public int ParamMin = None, ParamMax = None;
        public int Curve;
        /// <summary>What the song said the base and the last write were (a reload resumes from them).</summary>
        public int SavedBase = None, SavedApplied = None;

        // The run (under the bank's lock).
        public IModPort Port;
        public int State;          // BuzzGUI.Interfaces.ModulationState
        public bool Has;           // a value was written, so Applied and Base mean something
        public int Base, Applied;
        public double Y;
        public object Target;      // the machine, by identity (the host's IMachine)

        public bool HasRange => RangeMin != None && RangeMax != None;
        public bool HasParamRange => ParamMin != None && ParamMax != None;

        /// <summary>Keeps the port's range with the target when it has none yet (the pinned top of a list that grew, as the span used it), so the next save holds it.</summary>
        public void PinParamRange(IModPort p)
        {
            if (HasParamRange || p == null) return;
            ParamMin = p.Min;
            ParamMax = Math.Min(p.Max, Math.Max(p.Min, p.SpanMax));
        }

        /// <summary>Keeps the port's full range with a target that was just made.</summary>
        public void SetParamRange(IModPort p)
        {
            ParamMin = p?.Min ?? None;
            ParamMax = p?.Max ?? None;
        }
    }

    internal sealed class ModBank
    {
        public const int Max = 8;
        public readonly ModSlot[] Slots = new ModSlot[Max];
        public readonly object Gate = new object();
        /// <summary>An offline render is running: an update waits for the gate instead of skipping its block, so every render makes the same writes.</summary>
        public volatile bool Offline;
        const int OfflineWaitMs = 2000;   // no longer: a holder that waits for the render itself must not stop it for good
        double owed;   // seconds of updates the audio thread skipped because the gate was held (audio thread only)

        /// <summary>Seconds a write may take to cross the whole span (the glide).</summary>
        public double GlideSeconds = 0.03;

        public ModBank()
        {
            for (int i = 0; i < Max; i++) Slots[i] = new ModSlot();
        }

        /// <summary>The curve's effect on a 0 … 1 value: 0 straight, + eases in (slow start), − eases out.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static double Bend(double u, int curve)
        {
            if (curve == 0 || u <= 0 || u >= 1) return u;
            return PortableMath.Pow(u, PortableMath.Pow(2.0, curve / 50.0));
        }

        /// <summary>The bounds a target may take given its base: its range, narrowed to the safe range, widened to the base.</summary>
        public static void Bounds(ModSlot s, IModPort p, int baseValue, out int lo, out int hi)
        {
            lo = p.Min;
            hi = p.Max;
            if (s.HasRange)
            {
                lo = Math.Max(lo, Math.Min(s.RangeMin, s.RangeMax));
                hi = Math.Min(hi, Math.Max(s.RangeMin, s.RangeMax));
                if (hi < lo) { lo = p.Min; hi = p.Max; }
            }
            // Never past the safe range: but a base the person put outside it is theirs, not moved.
            lo = Math.Max(lo, Math.Min(p.SafeMin, baseValue));
            hi = Math.Min(hi, Math.Max(p.SafeMax, baseValue));
            if (lo > baseValue) lo = baseValue;
            if (hi < baseValue) hi = baseValue;
        }

        /// <summary>The span the depth is a percentage of: the range's width.</summary>
        public static int Span(ModSlot s, IModPort p)
        {
            int lo = p.Min, hi = s.HasRange ? p.Max : Math.Min(p.Max, Math.Max(p.Min, p.SpanMax));
            if (!s.HasRange && s.HasParamRange)
            {
                // The range the depth was made for, as stored: a list that has grown since does not move it.
                lo = Math.Clamp(Math.Min(s.ParamMin, s.ParamMax), p.Min, p.Max);
                hi = Math.Clamp(Math.Max(s.ParamMin, s.ParamMax), lo, p.Max);
            }
            if (s.HasRange)
            {
                lo = Math.Max(lo, Math.Min(s.RangeMin, s.RangeMax));
                hi = Math.Min(hi, Math.Max(s.RangeMin, s.RangeMax));
                if (hi < lo) { lo = p.Min; hi = p.Max; }
            }
            return Math.Max(1, hi - lo);
        }

        /// <summary>The value the modulation asks for at output <paramref name="u"/> (0 … 1), before the glide.</summary>
        public static double Desired(ModSlot s, IModPort p, int baseValue, double u)
        {
            double m = Bend(u, s.Curve);
            if (s.Bipolar) m = 2 * m - 1;
            double v = baseValue + s.Depth / 100.0 * m * Span(s, p);
            Bounds(s, p, baseValue, out int lo, out int hi);
            return v < lo ? lo : v > hi ? hi : v;
        }

        /// <summary>
        /// One update: <paramref name="u"/> is the modulator's output (0 … 1), <paramref name="dt"/> the seconds since the last
        /// update. Writes each active target at most once; returns how many writes it made.
        /// </summary>
        public int Update(double u, double dt)
        {
            int writes = 0;
            // The audio thread never waits for the UI or the timer, which hold the gate while they allocate and call into the host: a block
            // that finds it held writes nothing, and its time is added to the next one's, so the glide still crosses the span in its time.
            // An offline render has no deadline and must repeat to the sample, so it waits.
            if (!Monitor.TryEnter(Gate, Offline ? OfflineWaitMs : 0)) { owed += dt; return 0; }
            try
            {
                dt += owed;
                owed = 0;
                for (int i = 0; i < Max; i++)
                {
                    var s = Slots[i];
                    var p = s.Port;
                    if (!s.Used || p == null) continue;
                    int cur = p.Get();
                    if (!s.Has || cur != s.Applied)
                    {
                        // First look, or someone else wrote it: that is the base now (what the person set).
                        if (!s.Has && s.SavedBase != ModSlot.None && cur == s.SavedApplied)
                            s.Base = Math.Clamp(s.SavedBase, p.Min, p.Max);   // a reload: resume from the saved base
                        else
                            s.Base = cur;
                        s.SavedBase = s.SavedApplied = ModSlot.None;
                        s.Y = cur;
                        s.Has = true;
                        s.Applied = cur;
                    }
                    double want = Desired(s, p, s.Base, u);
                    double span = Span(s, p);
                    double step = GlideSeconds <= 0 ? double.MaxValue : span * dt / GlideSeconds;
                    double d = want - s.Y;
                    s.Y += d > step ? step : d < -step ? -step : d;
                    int write = (int)Math.Round(s.Y);
                    if (write < p.Min) write = p.Min;
                    else if (write > p.Max) write = p.Max;
                    if (write == s.Applied) continue;
                    p.Put(write);
                    s.Applied = write;
                    writes++;
                }
            }
            finally { Monitor.Exit(Gate); }
            return writes;
        }

        /// <summary>Puts a slot's parameter back at its base (when nobody changed it since) and clears the run.</summary>
        public void Release(int slot)
        {
            lock (Gate) ReleaseLocked(Slots[slot]);
        }

        public void ReleaseAll()
        {
            lock (Gate)
                for (int i = 0; i < Max; i++) ReleaseLocked(Slots[i]);
        }

        static void ReleaseLocked(ModSlot s)
        {
            var p = s.Port;
            if (p != null && s.Has)
            {
                try
                {
                    // Someone else's value (a hand edit since the last write) stays: it is the base.
                    if (p.Get() == s.Applied && s.Applied != s.Base) p.Put(s.Base);
                }
                catch (Exception) { }
            }
            s.Has = false;
            s.Y = 0;
        }

        /// <summary>Where a slot's modulation can reach from its base: the live range the device view shows.</summary>
        public static void Reach(ModSlot s, IModPort p, int baseValue, out int low, out int high)
        {
            double a = Desired(s, p, baseValue, 0), b = Desired(s, p, baseValue, 1);
            low = (int)Math.Round(Math.Min(a, b));
            high = (int)Math.Round(Math.Max(a, b));
        }
    }

    /// <summary>
    /// What a modulator machine's audio thread and its timer share, with no lock: whether the targets need finding again (set by a state load or a
    /// Listen change, taken once by the audio thread, which only kicks the timer), the flag that keeps two resolves from overlapping, and the
    /// first fault Work caught (kept once, after which the machine stops running, so a modulator that throws on every block allocates once).
    /// </summary>
    internal sealed class ModMaintenance
    {
        volatile bool needed = true;
        int busy;
        volatile string fault;

        /// <summary>A resolve is wanted (any thread).</summary>
        public void Request() => needed = true;

        /// <summary>Audio thread: true once per request. No allocation.</summary>
        public bool TakeRequest()
        {
            if (!needed) return false;
            needed = false;
            return true;
        }

        /// <summary>True for exactly one caller until <see cref="Exit"/>.</summary>
        public bool TryEnter() => Interlocked.CompareExchange(ref busy, 1, 0) == 0;

        public void Exit() => Volatile.Write(ref busy, 0);

        /// <summary>The first fault (null: none).</summary>
        public string Fault => fault;

        /// <summary>Keeps the first fault only; later ones allocate nothing.</summary>
        public void Record(Exception ex)
        {
            if (fault == null) fault = ex.GetType().Name + ": " + ex.Message;
        }
    }
}
