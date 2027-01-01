#nullable disable
// Neo FM6 (issue #360): a classic envelope (four rates and levels) as a drawn one, which is where drawing starts, and a drawn envelope as the nearest
// classic one, for six-operator FM SysEx, which holds nothing else. Editor and file code: not for the audio thread.

using System;
using System.Collections.Generic;
using System.Linq;
using NeoBuzz.Dsp;

namespace NeoBuzz.Fm6
{
    internal static class EnvelopeConversion
    {
        /// <summary>A level of an envelope as dB below full level, for a note whose output level is <paramref name="outLevel"/>.</summary>
        static double Db(double level, int outLevel) => (level - outLevel - SixOpEnvelope.FullLevel) / SixOpEnvelope.PerDecibel;

        /// <summary>An operator's classic envelope, drawn: what a note at middle C and velocity 100 plays (<paramref name="outLevel"/>, <paramref name="rateScaling"/> of that note).</summary>
        public static DrawnEnvelope FromClassic(int[] rates, int[] levels, int outLevel, int rateScaling)
        {
            var points = new List<(double Time, double Level, double Curve)> { (0, DrawnEnvelope.Silence, 0) };
            double at = 0, from = 0;
            int hold = 0;
            for (int stage = 0; stage < 4; stage++)
            {
                double to = SixOpEnvelope.Target(levels[stage], outLevel), seconds = SixOpEnvelope.StageSeconds(stage, rates, levels, outLevel, rateScaling);
                bool waits = Math.Abs(to - from) < 1e-9 || (stage == 0 && levels[0] == 0);
                if (stage == 3 && levels[3] == 0)
                {
                    // The release to silence: its own slope, all the way down. From a hold level that is (almost) silent it is the time from the top, for notes let go
                    // before they get there.
                    double start = Db(from, outLevel);
                    seconds = (Math.Max(start, start < -60 ? 0 : start) - DrawnEnvelope.Silence) * SixOpEnvelope.PerDecibel / SixOpEnvelope.UnitsPerSecond(rates[3], rateScaling);
                    points.Add((at + seconds, DrawnEnvelope.Silence, 0));
                    break;
                }
                if (waits) points.Add((at += seconds, stage == 0 ? DrawnEnvelope.Silence : Db(from, outLevel), 0));
                else if (to > from)
                {
                    // A rise jumps to its start and then slows down; the curve that comes nearest.
                    double start = Math.Min(to, Math.Max(from, SixOpEnvelope.JumpTarget));
                    if (start > from) points.Add((at, Db(start, outLevel), 0));
                    points[^1] = (points[^1].Time, points[^1].Level, Bend(start, to, seconds));
                    points.Add((at += seconds, Db(to, outLevel), 0));
                    from = to;
                }
                else
                {
                    bool silent = stage == 2 && levels[stage] == 0;   // (held at silence: all the way down, at the same slope)
                    if (silent) seconds *= (Db(from, outLevel) - DrawnEnvelope.Silence) / Math.Max(1e-9, Db(from, outLevel) - Db(to, outLevel));
                    points.Add((at += seconds, silent ? DrawnEnvelope.Silence : Db(to, outLevel), 0));
                    from = to;
                }
                if (stage == 2) hold = points.Count - 1;
            }
            return Tidy(points, hold, false);
        }

        /// <summary>The pitch envelope, drawn.</summary>
        public static DrawnEnvelope FromClassicPitch(int[] rates, int[] levels)
        {
            var points = new List<(double Time, double Level, double Curve)> { (0, 12 * SixOp.PitchLevelOctaves(levels[3]), 0) };
            double at = 0;
            for (int stage = 0; stage < 4; stage++) points.Add((at += SixOpPitchEnvelope.StageSeconds(stage, rates, levels), 12 * SixOp.PitchLevelOctaves(levels[stage]), 0));
            // Nothing moves: room to draw in.
            if (at <= 0) return DrawnEnvelope.From(DrawnEnvelope.PitchDefault.Points().Select(p => (p.Time, points[0].Level, 0.0)).ToList(), 1, -1, true);
            return Tidy(points, 3, true);
        }

        /// <summary>Points that say nothing (the same place as the one before) left out; the hold point stays the hold point.</summary>
        static DrawnEnvelope Tidy(List<(double Time, double Level, double Curve)> points, int hold, bool pitch)
        {
            for (int i = points.Count - 1; i > 0 && points.Count > DrawnEnvelope.MinPoints; i--)
                if (points[i].Time - points[i - 1].Time < 1e-6 && Math.Abs(points[i].Level - points[i - 1].Level) < 1e-3)
                {
                    points[i - 1] = (points[i - 1].Time, points[i - 1].Level, points[i].Curve);
                    points.RemoveAt(i);
                    if (hold >= i) hold--;
                }
            return DrawnEnvelope.From(points, hold, -1, pitch);
        }

        /// <summary>The curve that follows a rise from <paramref name="start"/> to <paramref name="end"/> closest.</summary>
        static double Bend(double start, double end, double seconds)
        {
            if (end - start < 1 || seconds <= 0) return 0;
            // Where a rise is: each doubling at its own speed (17 less the doubling it is in), as SixOpEnvelope moves.
            const int Steps = 64;
            double[] when = new double[Steps + 1];
            for (int i = 1; i <= Steps; i++)
            {
                double mid = start + (end - start) * (i - 0.5) / Steps;
                when[i] = when[i - 1] + 1 / Math.Max(1, Math.Floor((17 * 256 - mid) / 256));
            }
            double best = 0, least = double.MaxValue;
            for (int c = -100; c <= 20; c++)
            {
                double worst = 0;
                for (int i = 1; i < Steps; i++) worst = Math.Max(worst, Math.Abs(DrawnEnvelope.Shape(when[i] / when[Steps], c / 100.0) - (double)i / Steps));
                if (worst < least) { least = worst; best = c / 100.0; }
            }
            return best;
        }

        /// <summary>
        /// The nearest four rates and levels: the peak on the way to the hold point, the point that says most between the two, the hold level and the end. Loops, bends
        /// and the other points are lost. <paramref name="speed"/> and <paramref name="depth"/> are the envelope's Time and Depth.
        /// </summary>
        public static (int[] Rates, int[] Levels) ToClassic(DrawnEnvelope e, bool pitch, double speed, double depth, int outLevel, int rateScaling)
        {
            double Y(int i) => pitch ? e.Level(i) * depth : e.Level(i) <= DrawnEnvelope.Silence && depth >= 1 ? DrawnEnvelope.Silence : e.Highest + (e.Level(i) - e.Highest) * depth;
            int hold = e.Hold, peak = 0;
            for (int i = 1; i <= hold; i++) if (pitch ? Math.Abs(Y(i) - Y(0)) > Math.Abs(Y(peak) - Y(0)) : Y(i) > Y(peak)) peak = i;
            int between = hold;
            double most = 0;
            for (int i = peak + 1; i < hold; i++)
            {
                double width = e.Time(hold) - e.Time(peak), line = width <= 0 ? Y(hold) : Y(peak) + (Y(hold) - Y(peak)) * (e.Time(i) - e.Time(peak)) / width;
                if (Math.Abs(Y(i) - line) > most) { most = Math.Abs(Y(i) - line); between = i; }
            }
            int[] at = { peak, between, hold, e.Count - 1 }, rates = { 99, 99, 99, 99 }, levels = new int[4];
            for (int i = 0; i < 4; i++) levels[i] = Nearest(Y(at[i]), pitch);
            for (int i = 0; i < 4; i++)
            {
                double want = (e.Time(at[i]) - (i == 0 ? 0 : e.Time(at[i - 1]))) / speed, off = double.MaxValue;
                int best = 99;
                for (int r = 99; r >= 0; r--)
                {
                    rates[i] = r;
                    double takes = pitch ? SixOpPitchEnvelope.StageSeconds(i, rates, levels) : SixOpEnvelope.StageSeconds(i, rates, levels, outLevel, rateScaling);
                    double d = Math.Abs(PortableMath.Log((takes + 1e-3) / (want + 1e-3)));
                    if (d < off - 1e-9) { off = d; best = r; }
                }
                rates[i] = best;
            }
            return (rates, levels);
        }

        static int Nearest(double y, bool pitch)
        {
            if (!pitch && y <= -90) return 0;
            int best = 0;
            double off = double.MaxValue;
            for (int l = 0; l <= 99; l++)
            {
                double d = Math.Abs((pitch ? 12 * SixOp.PitchLevelOctaves(l) : (((SixOp.ScaleOutLevel(l) >> 1) << 6) - 4032) / SixOpEnvelope.PerDecibel) - y);
                if (d <= off) { off = d; best = l; }
            }
            return best;
        }
    }
}
