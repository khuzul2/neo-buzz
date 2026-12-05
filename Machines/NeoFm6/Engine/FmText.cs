#nullable disable
// Neo FM6 (docs/specs/machines.md §5): how values read. The parameters keep classic six-operator FM's numbers;
// these add what the numbers mean (ratios, notes, Hz, seconds, semitones). A reading leads with the value in its unit and gives the 0 to 99 step second ("5.8 Hz · 35").

using System;
using System.Globalization;
using NeoBuzz.Dsp;

namespace NeoBuzz.Fm6
{
    internal static class FmText
    {
        static readonly CultureInfo C = CultureInfo.InvariantCulture;

        /// <summary>A MIDI note's name as the app names notes (the studio sets NoteText.Source).</summary>
        public static string Note(int midi) => NoteText.Name(midi);

        /// <summary>Operator frequency as the editor shows it: "×1.41" or "440 Hz".</summary>
        public static string Frequency(bool isFixed, int coarse, int fine, int detune)
        {
            if (isFixed)
            {
                double hz = SixOp.FixedHz(coarse, fine) * PortableMath.Pow(2, SixOp.FixedDetuneOctaves(detune));
                return hz >= 1000 ? (hz / 1000).ToString(hz >= 10000 ? "F1" : "F2", C) + " kHz" : hz.ToString(hz >= 100 ? "F0" : hz >= 10 ? "F1" : "F2", C) + " Hz";
            }
            double r = SixOp.Ratio(coarse, fine);
            return "×" + r.ToString(r >= 10 ? "F1" : "F2", C);
        }

        static int installed;

        /// <summary>Gives the parameter table its texts (once).</summary>
        public static void Install()
        {
            if (System.Threading.Interlocked.Exchange(ref installed, 1) != 0) return;
            var t = Params.Table;
            t[P.LfoSpeed].Describer = raw => $"{SixOp.LfoHz(raw).ToString(SixOp.LfoHz(raw) < 1 ? "F2" : "F1", C)} Hz · {raw}";
            t[P.LfoDelay].Describer = raw =>
            {
                if (raw == 0) return "none · 0";
                var (wait, fade) = SixOp.LfoDelay(raw);
                return $"{(wait + fade).ToString("F2", C)} s · {raw}";
            };
            for (int i = 0; i < 4; i++)
                t[P.PegL1 + i].Describer = raw =>
                {
                    double st = SixOp.PitchLevelOctaves(raw) * 12;
                    string s = Math.Abs(st) < 0.05 ? "0" : (st > 0 ? "+" : "−") + Math.Abs(st).ToString("F1", C);
                    return $"{s} st · {raw}";
                };
            for (int op = 0; op < 6; op++)
            {
                t[FmEngine.OpParam(op, P.O1Coarse - P.O1On)].Describer = raw => raw == 0 ? "×0.5 · 0" : $"×{raw} · {raw}";
                t[FmEngine.OpParam(op, P.O1Fine - P.O1On)].Describer = raw => raw == 0 ? "0" : $"+{raw}% · {raw}";
                t[FmEngine.OpParam(op, P.O1Break - P.O1On)].Describer = raw => $"{Note(raw + 21)} · {raw}";
            }
        }
    }
}
