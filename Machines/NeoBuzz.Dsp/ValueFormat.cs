#nullable disable
// Neo machines shared DSP: the one formatter of numbers and units (UX10, owner decision D2). Every readout, from a knob's
// to a picture's legend, comes through here, so they agree:
//  - the minus is U+2212 and infinity "∞", never a hyphen-minus or "inf";
//  - Hz reads as kHz and ms as s from 1000;
//  - a whole percentage has no decimal ("100%", not "100.0%");
//  - one precision rule (UX49, <see cref="Precise"/>) for a time in ms and for the plain units (oct, cents, st, ×): at most 3 significant digits, never
//    more decimals than the parameter's step can produce, no trailing zeros, and zero without decimals ("0 ms", "0 oct"): "2.8 ms", "16 ms", "300 ms";
//  - no space before % ° ×, a no-break space (U+00A0) before every other unit ("−6.0 dB", "440 Hz", "+7 cents");
//  - one spelling for each unit: dB, st, cents, °, ×.
// Toolkit-free and free of libm (it runs beside the engine tables), so any front end may call it.

using System;
using System.Globalization;
using System.Text;

namespace NeoBuzz.Dsp
{
    internal static class ValueFormat
    {
        /// <summary>The minus sign (U+2212).</summary>
        public const string MinusSign = "−";

        /// <summary>The no-break space that stands before a unit.</summary>
        public const char Nbsp = ' ';

        /// <summary>Infinity.</summary>
        public const string Infinity = "∞";

        static readonly CultureInfo C = CultureInfo.InvariantCulture;

        /// <summary>The canonical spelling of a unit: "ct" and "cent" are "cents", "deg" is "°", "x" is "×", "semitones" is "st", "db" is "dB".</summary>
        public static string Unit(string unit)
        {
            if (string.IsNullOrEmpty(unit)) return "";
            switch (unit)
            {
                case "ct": case "Ct": case "cent": case "Cents": case "cents": return "cents";
                case "deg": case "degree": case "degrees": case "°": return "°";
                case "x": case "X": case "×": return "×";
                case "semitone": case "semitones": case "semi": case "semis": case "ST": case "St": case "st": return "st";
                case "db": case "DB": case "Db": case "dB": return "dB";
                case "hz": case "HZ": case "Hz": return "Hz";
                case "khz": case "KHz": case "KHZ": case "kHz": return "kHz";
                case "MS": case "Ms": case "msec": case "ms": return "ms";
                case "sec": case "secs": case "S": case "s": return "s";
                case "percent": case "pct": case "%": return "%";
                default: return unit;
            }
        }

        /// <summary>True when <paramref name="unit"/> (spelled in any way) is written close to its number: %, ° and ×.</summary>
        public static bool IsTight(string unit)
        {
            string u = Unit(unit);
            return u == "%" || u == "°" || u == "×";
        }

        /// <summary>A number with its unit: nothing between them for % ° ×, a no-break space for every other unit.</summary>
        public static string Join(string number, string unit)
        {
            string u = Unit(unit);
            if (u.Length == 0) return number;
            return IsTight(u) ? number + u : number + Nbsp + u;
        }

        /// <summary>
        /// A plain number, to <paramref name="digits"/> decimals: with U+2212 for a minus, "∞" for infinity, never "−0.0".
        /// <paramref name="signed"/>: a plus before a positive value.
        /// </summary>
        public static string Number(double v, int digits, bool signed = false)
        {
            if (double.IsNaN(v)) return "";
            if (double.IsPositiveInfinity(v)) return (signed ? "+" : "") + Infinity;
            if (double.IsNegativeInfinity(v)) return MinusSign + Infinity;
            if (digits < 0) digits = 0;
            if (digits > 9) digits = 9;
            string s = Math.Abs(v).ToString("F" + digits, C);
            if (IsZero(s)) return s;
            return (v < 0 ? MinusSign : signed ? "+" : "") + s;
        }

        static bool IsZero(string s)
        {
            foreach (char ch in s)
                if (ch != '0' && ch != '.') return false;
            return true;
        }

        /// <summary>The decimals three significant digits take at the size of <paramref name="v"/>: 0 from 100, 1 from 10, 2 from 1, then one more for each decade down.</summary>
        public static int SignificantDecimals(double v)
        {
            double a = Math.Abs(v);
            if (double.IsNaN(a) || double.IsInfinity(a) || a == 0 || a >= 100) return 0;
            if (a >= 10) return 1;
            if (a >= 1) return 2;
            if (a >= 0.1) return 3;
            if (a >= 0.01) return 4;
            return 5;
        }

        /// <summary>The decimals a step of <paramref name="step"/> can produce: 0 for 1 or more, 1 for 0.1, 2 for 0.01 or 0.05 (a step of 0 or less: no limit, 9).</summary>
        public static int StepDecimals(double step)
        {
            step = Math.Abs(step);
            if (double.IsNaN(step) || double.IsInfinity(step) || step <= 0) return 9;
            int d = 0;
            // A step of 0.25 produces two decimals, of 0.5 one: the decimals the step's own writing needs (to six places).
            while (d < 6 && Math.Abs(step * Pow10(d) - Math.Round(step * Pow10(d))) > 1e-6 * Math.Max(1, step * Pow10(d))) d++;
            return d;
        }

        static double Pow10(int n)
        {
            double p = 1;
            for (int i = 0; i < n; i++) p *= 10;
            return p;
        }

        /// <summary>
        /// The one precision rule for a readout (UX49): at most three significant digits ("300", "16", "2.8", "0.25"), never more decimals than
        /// <paramref name="maxDecimals"/> (the parameter's step or declared precision; below 0: no limit), no trailing zeros, and zero without decimals.
        /// Text only: the value, its range and what is saved do not change.
        /// </summary>
        public static string Precise(double v, int maxDecimals = -1, bool signed = false)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) return Number(v, 0, signed);
            int d = SignificantDecimals(v);
            if (maxDecimals >= 0 && maxDecimals < d) d = maxDecimals;
            string s = Number(v, d, signed);
            if (s.IndexOf('.') >= 0) s = s.TrimEnd('0').TrimEnd('.');
            return s.Length == 0 || s == "+" || s == MinusSign ? "0" : s;
        }

        /// <summary>Decibels: "−6.0 dB", "+3.0 dB", "−∞ dB".</summary>
        public static string Db(double db, int digits = 1, bool signed = true)
        {
            if (double.IsNegativeInfinity(db)) return Join(MinusSign + Infinity, "dB");
            return Join(Number(db, digits < 0 ? 1 : digits, signed), "dB");
        }

        /// <summary>
        /// A percentage (the number is already in percent): a whole one has no decimal ("100%"), another to
        /// <paramref name="digits"/> ("37.5%").
        /// </summary>
        public static string Percent(double percent, int digits = 0, bool signed = false)
        {
            if (double.IsInfinity(percent) || double.IsNaN(percent)) return Join(Number(percent, 0, signed), "%");
            double r = Math.Round(percent);
            int d = Math.Abs(percent - r) < 1e-9 || digits <= 0 ? 0 : digits;
            return Join(Number(percent, d, signed), "%");
        }

        /// <summary>Seconds, as "250 ms" below one second and "1.50 s" from it. <paramref name="msDigits"/> and <paramref name="sDigits"/> are the parameter's precisions (-1: see <see cref="AutoDigits"/>).</summary>
        public static string Seconds(double seconds, int msDigits = -1, int sDigits = -1, bool signed = false)
        {
            return Scaled(seconds * 1000, "ms", msDigits < 0 ? 1 : msDigits, sDigits, signed);
        }

        /// <summary>Hertz, as "440 Hz" below 1000 and "1.25 kHz" from it.</summary>
        public static string Hz(double hz, int hzDigits = -1, int kHzDigits = -1, bool signed = false)
        {
            return Scaled(hz, "Hz", hzDigits < 0 ? 0 : hzDigits, kHzDigits, signed);
        }

        /// <summary>
        /// A value in <paramref name="unit"/> (Hz or ms) that reads in the next unit up (kHz, s) from 1000, after rounding:
        /// 999.7 Hz is "1.00 kHz", not "1000 Hz".
        /// </summary>
        public static string Scaled(double v, string unit, int digits, int upDigits, bool signed = false)
        {
            unit = Unit(unit);
            string up = unit == "Hz" ? "kHz" : unit == "ms" ? "s" : null;
            if (up == null) return Join(Number(v, digits, signed), unit);
            if (double.IsInfinity(v) || double.IsNaN(v)) return Join(Number(v, digits, signed), unit);
            double a = Math.Abs(v);
            int shown = Math.Min(digits, 9);
            if (unit == "ms") shown = Math.Min(shown, SignificantDecimals(v));   // what Precise will write: 999.7 ms is "1000" at no decimals, so it reads as seconds
            if (a >= 1000 || Math.Round(a, shown) >= 1000)
            {
                // Three significant digits at the top of a range, decided per value: two decimals below 10 (kHz, s), one from 10.
                double scaled = v / 1000;
                return Join(Number(scaled, upDigits >= 0 ? upDigits : Math.Abs(scaled) >= 10 ? 1 : 2, signed), up);
            }
            return Join(unit == "ms" ? Precise(v, digits, signed) : Number(v, digits, signed), unit);
        }

        /// <summary>
        /// A value with a unit and a precision: scaled for Hz and ms, whole percentages without a decimal, the unit spelled
        /// and spaced as <see cref="Join"/> says. <paramref name="digits"/> below 0: <see cref="AutoDigits"/> of the range
        /// <paramref name="lo"/> … <paramref name="hi"/>.
        /// </summary>
        public static string Value(double v, string unit, int digits, bool signed, double lo, double hi, double step = 0)
        {
            string u = Unit(unit);
            if (digits < 0) digits = AutoDigits(u, lo, hi);
            // UX49: no more decimals than the step between two settings can produce (the step is in the unit of the value; 0: unknown).
            int cap = step > 0 ? StepDecimals(step) : 9;
            switch (u)
            {
                case "%": return Percent(v, digits, signed);
                case "Hz": return Scaled(v, "Hz", digits, -1, signed);
                case "ms": return Scaled(v, "ms", Math.Min(digits, cap), -1, signed);
                case "s":
                    // A time in seconds reads as a time: "16 ms" below a second, "1.22 s" from it. Its precision (in seconds) gives the milliseconds'.
                    return Scaled(v * 1000, "ms", Math.Min(Math.Max(0, digits - 3), step > 0 ? StepDecimals(step * 1000) : 9), -1, signed);
                // Octaves and cents read by the rule; the other units (dB, st, ×, °) keep their declared decimals ("−6.0 dB").
                case "oct":
                case "cents": return Join(Precise(v, Math.Min(digits, cap), signed), u);
                default: return Join(Number(v, digits, signed), u);
            }
        }

        /// <summary>
        /// The parameter's precision, the same for every value of it: from its range <paramref name="lo"/> … <paramref name="hi"/>
        /// (physical values, the ends' magnitudes). Hz and ms read whole when the range's low end is 10 or more, one decimal
        /// from 1, else two; at most one decimal when the range goes to 100 or more. Other units: whole from a range to 100,
        /// one decimal from 10, else two. kHz and s are decided per value: two decimals below 10, one from 10 (<see cref="Scaled"/>).
        /// </summary>
        public static int AutoDigits(string unit, double lo, double hi)
        {
            double a = Math.Abs(lo), b = Math.Abs(hi);
            if (double.IsInfinity(a) || double.IsNaN(a)) a = double.IsInfinity(b) || double.IsNaN(b) ? 0 : b;
            if (double.IsInfinity(b) || double.IsNaN(b)) b = a;
            double top = Math.Max(a, b), bottom = Math.Min(a, b);
            string u = Unit(unit);
            if (u == "Hz" || u == "ms")
            {
                double low = bottom > 0 ? bottom : top;   // a range that starts at 0 reads by its top
                int d = low >= 10 ? 0 : low >= 1 ? 1 : 2;
                if (top >= 100 && low >= 1) d = Math.Min(d, 1);
                if (top >= 100 && bottom == 0) d = 0;
                return d;
            }
            return top >= 100 ? 0 : top >= 10 ? 1 : 2;
        }

        /// <summary>A ratio n:1 ("4.0:1", "20:1", "∞:1").</summary>
        public static string Ratio(double v)
        {
            if (double.IsPositiveInfinity(v)) return Infinity + ":1";
            return Number(v, v < 10 ? 1 : 0) + ":1";
        }

        /// <summary>
        /// A readout some code wrote on its own, brought to the house style: a hyphen-minus before a digit or "inf" is
        /// U+2212, "inf" is "∞", a space before % ° × goes, and a space before another unit is a no-break space.
        /// Text already in style comes back unchanged.
        /// </summary>
        public static string Normalize(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var sb = new StringBuilder(text.Length + 2);
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch == '-' && (i == 0 || text[i - 1] == ' ' || text[i - 1] == '(' || text[i - 1] == '+' || text[i - 1] == Nbsp)
                    && i + 1 < text.Length && (char.IsDigit(text[i + 1]) || StartsWith(text, i + 1, "inf") || text[i + 1] == '∞'))
                {
                    sb.Append(MinusSign);
                    continue;
                }
                if (ch == 'i' && StartsWith(text, i, "inf") && (i + 3 >= text.Length || !char.IsLetter(text[i + 3]))
                    && (i == 0 || !char.IsLetter(text[i - 1])))
                {
                    sb.Append(Infinity);
                    i += 2;
                    continue;
                }
                if (ch == ' ' && sb.Length > 0 && (char.IsDigit(sb[sb.Length - 1]) || sb[sb.Length - 1] == '\u221E') && i + 1 < text.Length)
                {
                    int n = UnitLength(text, i + 1);
                    if (n > 0)
                    {
                        string u = Unit(text.Substring(i + 1, n));
                        if (IsTight(u)) { /* no space */ }
                        else sb.Append(Nbsp);
                        continue;
                    }
                }
                sb.Append(ch);
            }
            return sb.ToString();
        }

        static bool StartsWith(string s, int at, string what) => string.CompareOrdinal(s, at, what, 0, what.Length) == 0;

        // The length of a unit word at s[at], or 0: %, °, ×, dB, Hz, kHz, ms, s, st, cents (a whole word).
        static int UnitLength(string s, int at)
        {
            char c = s[at];
            if (c == '%' || c == '°' || c == '×') return 1;
            string[] units = { "cents", "kHz", "dB", "Hz", "ms", "st", "s" };
            foreach (string u in units)
            {
                if (!StartsWith(s, at, u)) continue;
                int end = at + u.Length;
                if (end >= s.Length || !char.IsLetterOrDigit(s[end]))
                {
                    return u.Length;
                }
            }
            return 0;
        }
    }
}
