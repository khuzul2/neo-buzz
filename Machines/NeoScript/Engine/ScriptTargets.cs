#nullable disable
// Neo Script's targets (docs/specs/neo-script.md §5): what turns the 0 to 1 values the script sets into writes on the parameters the targets are bound to. A target is
// a ModSlot of the shared bank (NeoBuzz.Dsp/ModTargets.cs): the parameter behind a port, a depth, a curve and the stored range (RangeMin, RangeMax) the picker keeps.
// Unlike a modulator (which rides on the value the person set) a script's value is absolute: 0 is the low end of the target's range and 1 the high end, the range being
// the one stored with the target (else the parameter's own), narrowed to the parameter's safe range. The engine has already smoothed the value (the target's smooth time);
// a write is made once per block, and only when the integer changes.

using System;
using NeoBuzz.Dsp;

namespace NeoBuzz.Script
{
    internal static class ScriptTargets
    {
        /// <summary>The raw range a target's 0 and 1 reach: its stored range, inside the parameter's own and its safe range.</summary>
        public static void Range(ModSlot s, IModPort p, out int lo, out int hi)
        {
            lo = p.Min;
            hi = p.Max;
            if (s.HasRange)
            {
                lo = Math.Max(lo, Math.Min(s.RangeMin, s.RangeMax));
                hi = Math.Min(hi, Math.Max(s.RangeMin, s.RangeMax));
                if (hi < lo) { lo = p.Min; hi = p.Max; }
            }
            else
            {
                // No range of its own: the span a depth is a percentage of (a choice list that grew keeps its old end).
                hi = Math.Min(hi, Math.Max(lo, p.SpanMax));
            }
            int sl = Math.Max(lo, p.SafeMin), sh = Math.Min(hi, p.SafeMax);
            if (sh >= sl) { lo = sl; hi = sh; }
        }

        /// <summary>The raw value a script value <paramref name="u"/> (0 to 1) asks for on a target.</summary>
        public static int Raw(ModSlot s, IModPort p, double u)
        {
            Range(s, p, out int lo, out int hi);
            double x = ModBank.Bend(Math.Clamp(u, 0, 1), s.Curve);
            // Depth scales the swing around the middle of the range; a negative depth turns it over.
            double depth = Math.Clamp(s.Depth, -100, 100) / 100.0;
            x = 0.5 + (x - 0.5) * depth;
            double v = lo + x * (hi - lo);
            int raw = (int)Math.Round(v);
            return raw < lo ? lo : raw > hi ? hi : raw;
        }

        /// <summary>
        /// Writes every bound target the script drives: <paramref name="value"/>(slot) is the script's smoothed value, <paramref name="driven"/>(slot) whether it
        /// has set one. Returns how many parameters were written.
        /// </summary>
        public static int Apply(ModBank bank, Func<int, double> value, Func<int, bool> driven)
        {
            int writes = 0;
            lock (bank.Gate)
            {
                for (int i = 0; i < ModBank.Max; i++)
                {
                    var s = bank.Slots[i];
                    var p = s.Port;
                    if (!s.Used || p == null) continue;
                    if (!driven(i)) continue;
                    int cur = p.Get();
                    if (!s.Has)
                    {
                        // First look: what the person had set is the base, put back when the target is removed.
                        s.Base = cur;
                        s.Has = true;
                        s.Applied = int.MinValue;
                    }
                    int raw = Raw(s, p, value(i));
                    // Only a change of the script's value writes: a hand edit in between stays until the script moves the value again.
                    if (raw == s.Applied) continue;
                    s.Applied = raw;
                    if (raw == cur) continue;
                    p.Put(raw);
                    writes++;
                }
            }
            return writes;
        }
    }
}
