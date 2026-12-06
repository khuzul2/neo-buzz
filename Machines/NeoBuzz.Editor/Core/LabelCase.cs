#nullable disable
// UX58 (#301): the one label formatter. Every label a person reads on a control, a panel or a Device panel cell is Title Case
// (docs/specs/terms.md section 2, machines.md section 4): "Voice mode" is "Voice Mode", "Velocity to amp" is "Velocity to Amp".
// The editor kit's bound controls and the studio's Device panel both call it, so there is one rule and one place.
//
//  - Small words (a, an, and, as, at, by, for, in, of, on, or, the, to, with) stay lower case unless they open the label.
//  - A word with a capital after its first letter (LFO, ADSR, MIDI, EQ, FM, PW, dB, kHz), a single letter ("A", "B" or "x"
//    in "Osc A") and a unit (dB, Hz, kHz, ms, st, oct, cents, s) stay as they are; so does anything that starts with a digit
//    or a symbol ("2×", "1/4", "→").
//  - A slash or a hyphen starts a new part, each capitalized: "odd/even" is "Odd/Even", "pre-delay" is "Pre-Delay".
//  - A bracket or a quote before a word is skipped: "(linear)" is "(Linear)".
//  - A cryptic abbreviation is written out ("Warp 1 amt" is "Warp 1 Amount", "Hf damp" is "High Damping", "LM freq" is "Low Mid
//    Freq", "Xover" is "Crossover"; see Expansions); the standards stay (LFO, ADSR, MIDI, EQ, FM, Env, Osc, Mod, Freq).
//  - A hyphen that opens a word is a minus (U+2212): "-Lin" is "\u2212Lin".
//  - An arrow between two words reads "to": "Vel → amp" is "Velocity to Amp", "→ filter 2" is "To Filter 2"; a closing arrow stays.
// The parameter's own name never changes (songs, presets and MIDI maps keep it): this is for display only.
//
// Toolkit-free, so the machines' tests and the studio share it.

using System;
using System.Collections.Generic;
using System.Text;

namespace NeoBuzz.Editor
{
    internal static class LabelCase
    {
        static readonly HashSet<string> Small = new HashSet<string>(StringComparer.Ordinal)
        {
            "a", "an", "and", "as", "at", "by", "for", "in", "of", "on", "or", "the", "to", "with",
        };

        static readonly HashSet<string> Units = new HashSet<string>(StringComparer.Ordinal)
        {
            "dB", "dBFS", "dBTP", "Hz", "kHz", "ms", "st", "oct", "cents", "s", "x",
        };

        /// <summary>
        /// The words a label writes out (UX58): each key stands for itself in lower case or with a capital first letter ("amt", "Amt"),
        /// never in capitals ("SC" is the sidechain, "IR" the impulse response, "HF" a high-frequency loss). The expansion is Title Case.
        /// </summary>
        static readonly Dictionary<string, string> Expansions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "acc", "Accent" }, { "amt", "Amount" }, { "att", "Attack" }, { "ch", "Channel" }, { "comp", "Compressor" },
            { "crv", "Curve" }, { "damp", "Damping" }, { "dec", "Decay" }, { "dep", "Depth" }, { "dest", "Destination" },
            { "div", "Division" }, { "flt", "Filter" }, { "hf", "High" },
            { "ir", "Reverb" }, { "perc", "Percussion" }, { "pos", "Position" }, { "rel", "Release" }, { "reso", "Resonance" },
            { "rot", "Rotation" }, { "sc", "Scaling" }, { "semi", "Semitone" }, { "sens", "Sensitivity" },
            { "thresh", "Threshold" }, { "transp", "Transpose" }, { "uni", "Unison" }, { "vel", "Velocity" }, { "vib", "Vibrato" },
            { "whl", "Wheel" }, { "xover", "Crossover" },
        };

        /// <summary>Capitals that stand for a longer name: "LM" and "HM" (Neo Strip's mid bands), "XO" (a crossover).</summary>
        static readonly Dictionary<string, string> CapitalExpansions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "LM", "Low Mid" }, { "HM", "High Mid" }, { "XO", "Crossover" },
        };

        /// <summary>The label in Title Case; null and "" come back as they are.</summary>
        public static string Format(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            var words = s.Split(' ');
            bool first = true;
            int last = words.Length - 1;
            while (last > 0 && words[last].Length == 0) last--;
            for (int i = 0; i < words.Length; i++)
            {
                string w = words[i];
                if (w.Length == 0) continue;
                if (i == last && i > 0 && (w == "\u2192" || w == "->")) continue;       // a closing arrow points on: it is not "to"
                bool hasLetter = false;
                foreach (char c in w) if (char.IsLetter(c)) { hasLetter = true; break; }
                words[i] = Word(w, first);
                if (hasLetter) first = false;
            }
            return string.Join(" ", words);
        }

        /// <summary>Each label in Title Case (the choices of a switch or a list); null stays null.</summary>
        public static string[] FormatAll(string[] names)
        {
            if (names == null) return null;
            var r = new string[names.Length];
            for (int i = 0; i < r.Length; i++) r[i] = Format(names[i]);
            return r;
        }

        /// <summary>True when <see cref="Format"/> leaves the label as it is.</summary>
        public static bool IsTitleCase(string s) => s == null || Format(s) == s;

        static string Word(string w, bool first)
        {
            if (w == "\u2192" || w == "->") return first ? "To" : "to";
            if (w.Length > 1 && w[0] == '-' && char.IsLetter(w[1])) w = "\u2212" + w.Substring(1);   // "-Lin" is "\u2212Lin": a minus is U+2212
            int start = 0;
            while (start < w.Length && !char.IsLetterOrDigit(w[start])) start++;
            if (start >= w.Length) return w;
            int end = w.Length;
            while (end > start && !char.IsLetterOrDigit(w[end - 1]) && w[end - 1] != '%') end--;
            var core = w.Substring(start, end - start);
            var sb = new StringBuilder(w.Length);
            sb.Append(w, 0, start);
            int p = 0;
            bool opening = first;
            while (p < core.Length)
            {
                int q = p;
                while (q < core.Length && core[q] != '/' && core[q] != '-') q++;
                sb.Append(Part(core.Substring(p, q - p), opening));
                if (q < core.Length) sb.Append(core[q]);
                p = q + 1;
                opening = false;
            }
            sb.Append(w, end, w.Length - end);
            return sb.ToString();
        }

        static string Part(string p, bool first)
        {
            if (p.Length == 0 || !char.IsLetter(p[0])) return p;
            if (Units.Contains(p)) return p;
            if (CapitalExpansions.TryGetValue(p, out var capital)) return capital;
            if (p.Length > 1 && Expansions.TryGetValue(p.ToLowerInvariant(), out var longer) && (p == p.ToLowerInvariant() || p.Substring(1) == p.Substring(1).ToLowerInvariant()))
                return longer;
            for (int i = 1; i < p.Length; i++)
                if (char.IsUpper(p[i])) return p;                  // LFO, PW, dB, iPad: it has its own case
            if (p.Length == 1) return first ? p.ToUpperInvariant() : p; // "A" and "x" stay; a lone "a" that opens a label is "A"
            if (!first && Small.Contains(p.ToLowerInvariant())) return p.ToLowerInvariant();
            return char.ToUpperInvariant(p[0]) + p.Substring(1);
        }
    }
}
