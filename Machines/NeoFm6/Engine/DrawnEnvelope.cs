#nullable disable
// Neo FM6's drawn envelopes (issue #360): up to 16 points, each a time (seconds, from the key press; for middle C) and a level (an operator's in dB,
// 0 its full level and -96 silence; the pitch's in semitones), each segment to the next point bent by a curve (-1 ... 1: 0 straight, below 0 a fast
// start, above a slow one). The note waits at the hold point until the key is released and then runs on from there; with a loop it goes round from
// the loop point to the hold point meanwhile. Kept in the machine's state as text ("0,-96 0.08,0,-0.45 1.2,-9 1.9,-96 hold:2 loop:1"), read by the
// editor, the plug-in and agents; the audio thread reads an immutable envelope (an edit replaces it whole).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using NeoBuzz.Dsp;

namespace NeoBuzz.Fm6
{
    internal sealed class DrawnEnvelope
    {
        public const int MinPoints = 2, MaxPoints = 16;
        /// <summary>The longest envelope, in seconds.</summary>
        public const double MaxSeconds = 120;
        /// <summary>An operator's silence (dB), and how far the pitch goes either way (semitones).</summary>
        public const double Silence = -96, PitchRange = 48;
        /// <summary>A loop shorter than this (seconds) does not go round: the note holds.</summary>
        public const double ShortestLoop = 0.001;

        // Values are kept to these steps, so an envelope and its text are the same thing.
        const double TimeStep = 1e-5, LevelStep = 1e-3, CurveStep = 1e-4;

        /// <summary>The envelopes of a machine nothing was drawn in: a short pluck with a held level, and no pitch movement.</summary>
        public static readonly DrawnEnvelope OperatorDefault = Parse("0,-96 0.005,0 0.4,-9 0.8,-96 hold:2", false), PitchDefault = Parse("0,0 0.1,0 0.2,0 hold:1", true);

        readonly double[] time, level, curve;

        DrawnEnvelope(double[] time, double[] level, double[] curve, int hold, int loop)
        {
            this.time = time;
            this.level = level;
            this.curve = curve;
            Hold = hold;
            Loop = loop;
            Highest = level[0];
            foreach (double y in level) Highest = Math.Max(Highest, y);
        }

        public static DrawnEnvelope Default(bool pitch) => pitch ? PitchDefault : OperatorDefault;

        public int Count => time.Length;
        public double Time(int i) => time[i];
        public double Level(int i) => level[i];
        /// <summary>The curve of the segment from point <paramref name="i"/> to the next.</summary>
        public double Curve(int i) => curve[i];
        /// <summary>The point the note waits at while the key is held.</summary>
        public int Hold { get; }
        /// <summary>The point the loop starts at (it runs to the hold point), or -1: no loop.</summary>
        public int Loop { get; }
        public double Highest { get; }
        public double Length => time[time.Length - 1];
        /// <summary>Whether it goes round while the key is held.</summary>
        public bool Loops => Loop >= 0 && time[Hold] - time[Loop] >= ShortestLoop;

        /// <summary>An envelope from points in order of time: the first one at 0, everything within range and rounded.</summary>
        public static DrawnEnvelope From(IReadOnlyList<(double Time, double Level, double Curve)> points, int hold, int loop, bool pitch)
        {
            if (points == null || points.Count < MinPoints) return Default(pitch);
            int n = Math.Min(points.Count, MaxPoints);
            double[] t = new double[n], y = new double[n], c = new double[n];
            double low = pitch ? -PitchRange : Silence, high = pitch ? PitchRange : 0, from = Finite(points[0].Time);
            for (int i = 0; i < n; i++)
            {
                t[i] = Math.Max(i > 0 ? t[i - 1] : 0, Round(Math.Clamp(Finite(points[i].Time) - from, 0, MaxSeconds), TimeStep));
                y[i] = Round(Math.Clamp(Finite(points[i].Level), low, high), LevelStep);
                c[i] = i == n - 1 ? 0 : Round(Math.Clamp(Finite(points[i].Curve), -1, 1), CurveStep);
            }
            hold = Math.Clamp(hold, 0, n - 1);
            return new DrawnEnvelope(t, y, c, hold, loop < 0 || loop >= hold ? -1 : loop);
        }

        static double Finite(double v) => double.IsFinite(v) ? v : 0;
        static double Round(double v, double step) => Math.Round(v / step) * step;

        public List<(double Time, double Level, double Curve)> Points()
        {
            var list = new List<(double, double, double)>(MaxPoints);
            for (int i = 0; i < Count; i++) list.Add((time[i], level[i], curve[i]));
            return list;
        }

        /// <summary>The envelope a text describes; the default for an empty or unreadable one.</summary>
        public static DrawnEnvelope Parse(string text, bool pitch) => TryParse(text, pitch, out var e, out _) ? e : Default(pitch);

        /// <summary>Reads an envelope's text: points "seconds,level" or "seconds,level,curve" in order of time, "hold:n" and "loop:n" (points count from 0).</summary>
        public static bool TryParse(string text, bool pitch, out DrawnEnvelope envelope, out string error)
        {
            envelope = null;
            error = null;
            var points = new List<(double, double, double)>();
            int hold = -1, loop = -1;
            double last = 0;
            foreach (var token in (text ?? "").Split(new[] { ' ', '\t', '\r', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (token.StartsWith("hold:", StringComparison.Ordinal) || token.StartsWith("loop:", StringComparison.Ordinal))
                {
                    if (!int.TryParse(token.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out int at))
                    {
                        error = $"\"{token}\": write the number of a point, counted from 0 (\"hold:2\")";
                        return false;
                    }
                    if (token[0] == 'h') hold = at; else loop = at;
                    continue;
                }
                var parts = token.Split(',');
                var v = new double[3];
                bool read = parts.Length is 2 or 3;
                for (int k = 0; read && k < parts.Length; k++) read = double.TryParse(parts[k], NumberStyles.Float, CultureInfo.InvariantCulture, out v[k]) && double.IsFinite(v[k]);
                double low = pitch ? -PitchRange : Silence, high = pitch ? PitchRange : 0;
                if (!read) error = $"\"{token}\" isn't a point: write seconds,level or seconds,level,curve (\"0.25,-6,-0.3\")";
                else if (v[0] < last || v[0] > MaxSeconds) error = $"{token}: the times go up, from 0 to {MaxSeconds.ToString(CultureInfo.InvariantCulture)} seconds";
                else if (v[1] < low || v[1] > high) error = pitch ? $"{token}: the level is -48 to 48 semitones" : $"{token}: the level is -96 to 0 dB";
                else if (v[2] < -1 || v[2] > 1) error = $"{token}: the curve is -1 to 1";
                if (error != null) return false;
                last = v[0];
                points.Add((v[0], v[1], v[2]));
            }
            if (points.Count < MinPoints || points.Count > MaxPoints) error = $"{points.Count} points; an envelope has {MinPoints} to {MaxPoints}";
            else if (hold >= points.Count || loop >= points.Count) error = $"hold and loop name one of the {points.Count} points, counted from 0";
            else if (loop >= 0 && loop >= (hold < 0 ? points.Count - 2 : hold)) error = "the loop starts at a point before the hold point";
            if (error != null) return false;
            envelope = From(points, hold < 0 ? points.Count - 2 : hold, loop, pitch);
            return true;
        }

        /// <summary>The envelope as text (Parse reads it back to the same envelope).</summary>
        public override string ToString()
        {
            var c = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            for (int i = 0; i < Count; i++)
            {
                sb.Append(time[i].ToString("0.#####", c)).Append(',').Append(level[i].ToString("0.###", c));
                if (curve[i] != 0) sb.Append(',').Append(curve[i].ToString("0.####", c));
                sb.Append(' ');
            }
            sb.Append("hold:").Append(Hold.ToString(c));
            if (Loop >= 0) sb.Append(" loop:").Append(Loop.ToString(c));
            return sb.ToString();
        }

        public bool SameAs(DrawnEnvelope other) => other != null && (ReferenceEquals(this, other) || ToString() == other.ToString());

        /// <summary>How far along a segment is at <paramref name="x"/> (0 ... 1) of its time.</summary>
        public static double Shape(double x, double curve)
        {
            x = Math.Clamp(x, 0, 1);
            if (Math.Abs(curve) < 0.001) return x;
            double k = 6 * curve;
            return PortableMath.Expm1(k * x) / PortableMath.Expm1(k);
        }

        /// <summary>The segment <paramref name="at"/> is in: the last point at or before it (the last of several at one time).</summary>
        int Segment(double at)
        {
            int i = Count - 1;
            while (i > 0 && time[i] > at) i--;
            return i;
        }

        double Along(int i, double from, double at)
        {
            if (i >= Count - 1) return level[Count - 1];
            double width = time[i + 1] - time[i];
            return width <= 0 ? level[i + 1] : from + (level[i + 1] - from) * Shape((at - time[i]) / width, curve[i]);
        }

        /// <summary>The level at a time from the key press, the hold and the loop left out.</summary>
        public double Value(double at)
        {
            int i = Segment(at);
            return Along(i, level[i], at);
        }

        /// <summary>The level <paramref name="since"/> seconds after a release at level <paramref name="from"/>: the way from the hold point on, started from there.</summary>
        public double Released(double since, double from)
        {
            double at = time[Hold] + since;
            int i = Math.Max(Hold, Segment(at));
            return Along(i, i == Hold ? from : level[i], at);
        }
    }

    /// <summary>A sounding note's place in a drawn envelope. It reads the envelope at every step, so an edit is heard in the notes that sound.</summary>
    internal struct DrawnPosition
    {
        double at, from;
        bool released;

        /// <summary>Released and at its last point.</summary>
        public bool Done { get; private set; }

        public void Start()
        {
            at = from = 0;
            released = Done = false;
        }

        /// <summary>The key is up: on from the level it is at, along the way from the hold point.</summary>
        public void Release(DrawnEnvelope e)
        {
            if (released) return;
            from = Level(e);
            released = true;
            at = 0;
        }

        /// <summary>Moves on by <paramref name="seconds"/> (of the envelope's own time).</summary>
        public void Move(DrawnEnvelope e, double seconds)
        {
            at += seconds;
            double hold = e.Time(e.Hold);
            if (released) Done = at >= e.Length - hold;
            else if (at >= hold)
            {
                double start = e.Loops ? e.Time(e.Loop) : hold;
                at = e.Loops ? start + (at - start) % (hold - start) : hold;
            }
        }

        /// <summary>The level where it is.</summary>
        public double Level(DrawnEnvelope e) =>
            released ? e.Released(at, from) : at >= e.Time(e.Hold) ? e.Level(e.Hold) : e.Value(at);
    }
}
