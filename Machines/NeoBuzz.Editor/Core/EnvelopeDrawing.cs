#nullable disable
// Neo editor kit, toolkit-free core: drawing an envelope with a pointer (Neo FM6's drawn envelopes, issue #360). Points in time from the key press,
// each segment to the next bent by a curve, a point where the note holds and, if wanted, one it loops back to. As with Breakpoints.cs the pointer
// arrives as plain calls and the envelope itself is the machine's (IEnvelopeShape), so what is drawn is what plays.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NeoBuzz.Dsp;

namespace NeoBuzz.Editor
{
    /// <summary>An envelope: where its points come from, where edits go, and how its level is shown.</summary>
    internal interface IEnvelopeShape
    {
        int Count { get; }
        /// <summary>A point's time in seconds from the key press (the first is at 0).</summary>
        double Time(int i);
        double Level(int i);
        /// <summary>The curve of the segment from point <paramref name="i"/> to the next, −1 … 1 (0 straight, below 0 a fast start).</summary>
        double Curve(int i);
        /// <summary>The point the note waits at while the key is held.</summary>
        int Hold { get; }
        /// <summary>The point the loop starts at (it ends at the hold point), or −1.</summary>
        int Loop { get; }
        /// <summary>The level at a time, the hold and the loop left out.</summary>
        double Value(double seconds);
        int MaxPoints { get; }
        double MaxSeconds { get; }
        /// <summary>Whether it is what plays (an envelope shown but not playing is dimmed until pressed).</summary>
        bool Live { get; }
        /// <summary>Called when an edit starts: makes what is shown the envelope that plays.</summary>
        void MakeLive();
        void Set(IReadOnlyList<(double Time, double Level, double Curve)> points, int hold, int loop);
        /// <summary>A gesture starts: its changes are one undo step, ended by <see cref="EndEdit"/>.</summary>
        void BeginEdit();
        void EndEdit();
        /// <summary>A level's height in the picture, 0 (bottom) … 1 (top), and back.</summary>
        double ToHeight(double level);
        double FromHeight(double height);
        /// <summary>How far an arrow key moves a level.</summary>
        double LevelStep { get; }
        string LevelText(double level);
        /// <summary>The levels that get a line in the picture; the first is the baseline the fill stands on.</summary>
        IReadOnlyList<double> Lines { get; }
    }

    /// <summary>What a graph surface that uses Alt and Ctrl implements: called before each press and move.</summary>
    internal interface IGraphModifiers
    {
        void Modifiers(bool alt, bool ctrl);
    }

    /// <summary>
    /// The pointer and the keyboard on an envelope. A press on empty space adds a point and drags it; a point is dragged between its neighbors (Ctrl
    /// moves the later ones along). Alt and a drag bend the segment under the pointer, as its diamond does; a double-click straightens a segment or
    /// removes a point. The flags in the strip on top are dragged to the points the note holds at and loops from. The wheel zooms around the pointer,
    /// Shift and the wheel (or a drag on the times) scroll. Freehand: a drag draws the envelope over the time it covers. Shift is fine.
    /// </summary>
    internal sealed class EnvelopeInput : IGraphInputPlus, IGraphModifiers
    {
        public const double Reach = 8, PointRadius = 4, FineScale = 0.1, CurvePerPixel = 1.0 / 60, LeastSpan = 0.005;
        /// <summary>How much of the width the envelope takes when it is fitted.</summary>
        const double Fitted = 0.94;
        /// <summary>How far from a drawn line (pixels) the points that replace it may be.</summary>
        const double FreehandError = 1.5;

        enum Drag { None, Point, Curve, Hold, Loop, Scroll, Draw }

        readonly IEnvelopeShape shape;
        readonly SortedDictionary<int, double> stroke = new SortedDictionary<int, double>();
        List<(double Time, double Level, double Curve)> points;
        Drag drag;
        int index, hold, loop;
        bool editing, alt, ctrl, justAdded, zoomed, moved;
        double lastX, lastY, pointX, pointY, from, span = 1;

        public EnvelopeInput(IEnvelopeShape shape)
        {
            this.shape = shape;
        }

        public IEnvelopeShape Shape => shape;
        /// <summary>Where the envelope, the flags above it and the times below it are; set by <see cref="DrawnEnvelopePainter"/>.</summary>
        public NeoRect Plot { get; private set; } = new NeoRect(0, 0, 1, 1);
        public NeoRect Flags { get; private set; }
        public NeoRect Times { get; private set; }

        public int HoverPoint { get; private set; } = -1;
        public int HoverCurve { get; private set; } = -1;
        public bool Inside { get; private set; }
        public bool Capturing => drag != Drag.None;
        /// <summary>The point the keys act on, or −1.</summary>
        public int Selected { get; private set; } = -1;
        /// <summary>The keys were used last, not the pointer: the selected point's values stay in view.</summary>
        public bool Keyed { get; private set; }
        public int DraggedPoint => drag == Drag.Point ? index : -1;
        /// <summary>A drag draws the envelope instead of moving points.</summary>
        public bool Freehand { get; set; }
        /// <summary>The step times snap to in seconds, from the key press; null or 0: none.</summary>
        public Func<double> Grid { get; set; }
        /// <summary>The freehand line being drawn: a height (0 … 1) for each column.</summary>
        public IReadOnlyDictionary<int, double> Stroke => stroke;
        public bool Drawing => drag == Drag.Draw;
        /// <summary>The time at the left edge, and the time the width stands for.</summary>
        public double From => from;
        public double Span => span;
        public bool Zoomed => zoomed;

        public double GridStep => Math.Max(0, Grid?.Invoke() ?? 0);

        public void Lay(NeoRect plot, NeoRect flags, NeoRect times)
        {
            Plot = plot;
            Flags = flags;
            Times = times;
            // Fitted unless zoomed; while something is dragged the scale stands still under it.
            if (!zoomed && !Capturing) Fit();
        }

        double Length => shape.Time(shape.Count - 1);
        double FitSpan => Math.Max(LeastSpan * 4, Length / Fitted);

        /// <summary>Shows the whole envelope.</summary>
        public void Fit()
        {
            zoomed = false;
            from = 0;
            span = FitSpan;
        }

        public double PX(double time) => Plot.X + (time - from) / span * Plot.Width;
        public double PY(double level) => Plot.Bottom - shape.ToHeight(level) * Plot.Height;
        double ToTime(double px) => Math.Clamp(from + (px - Plot.X) / Math.Max(1, Plot.Width) * span, 0, shape.MaxSeconds);
        double ToLevel(double py) => shape.FromHeight(Math.Clamp((Plot.Bottom - py) / Math.Max(1, Plot.Height), 0, 1));

        double Snap(double time, bool fine)
        {
            double step = GridStep;
            return fine || step <= 0 ? time : Math.Round(time / step) * step;
        }

        /// <summary>Whether segment <paramref name="i"/> has a diamond: it goes somewhere and there is room.</summary>
        public bool HasHandle(int i) =>
            i >= 0 && i + 1 < shape.Count && (shape.Time(i + 1) - shape.Time(i)) / span * Plot.Width >= 3.5 * Reach && shape.Level(i) != shape.Level(i + 1);

        public NeoPoint Handle(int i)
        {
            double t = (shape.Time(i) + shape.Time(i + 1)) / 2;
            return new NeoPoint(PX(t), PY(shape.Value(t)));
        }

        public NeoPoint PointAt(int i) => new NeoPoint(PX(shape.Time(i)), PY(shape.Level(i)));

        int HitPoint(double x, double y)
        {
            int best = -1;
            double near = Reach * Reach;
            for (int i = 0; i < shape.Count; i++)
            {
                var p = PointAt(i);
                double d = (p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y);
                if (d <= near) { near = d; best = i; }
            }
            return best;
        }

        int HitHandle(double x, double y)
        {
            for (int i = 0; i + 1 < shape.Count; i++)
            {
                if (!HasHandle(i)) continue;
                var h = Handle(i);
                if (Math.Abs(h.X - x) <= Reach && Math.Abs(h.Y - y) <= Reach) return i;
            }
            return -1;
        }

        /// <summary>The segment a time is in, or −1 after the last point.</summary>
        int SegmentAt(double time)
        {
            for (int i = shape.Count - 2; i >= 0; i--) if (time >= shape.Time(i)) return time <= shape.Time(i + 1) ? i : -1;
            return -1;
        }

        int Nearest(double time)
        {
            int best = 0;
            for (int i = 1; i < shape.Count; i++) if (Math.Abs(shape.Time(i) - time) < Math.Abs(shape.Time(best) - time)) best = i;
            return best;
        }

        // ---- Edits

        void Take()
        {
            points = new List<(double, double, double)>(shape.Count + 1);
            for (int i = 0; i < shape.Count; i++) points.Add((shape.Time(i), shape.Level(i), shape.Curve(i)));
            hold = shape.Hold;
            loop = shape.Loop;
        }

        void Begin()
        {
            if (!editing)
            {
                editing = true;
                shape.BeginEdit();
            }
            shape.MakeLive();
            Take();
        }

        void End()
        {
            if (!editing) return;
            editing = false;
            shape.EndEdit();
        }

        void Put() => shape.Set(points, hold, loop);

        /// <summary>One edit of its own: a step of the undo history.</summary>
        void Once(Action edit)
        {
            Begin();
            edit();
            Put();
            End();
        }

        /// <summary>Whether a point can go: not the first or the last.</summary>
        public bool CanRemove(int i) => i > 0 && i < shape.Count - 1;

        public void Remove(int i)
        {
            if (!CanRemove(i)) return;
            Once(() => RemoveAt(i));
            Selected = HoverPoint = -1;
        }

        void RemoveAt(int i)
        {
            points.RemoveAt(i);
            // A flag on the point that goes falls back to the one before it.
            if (hold >= i) hold--;
            if (loop >= i) loop--;
            if (loop >= hold) loop = -1;
        }

        public void SetHold(int i) => Once(() =>
        {
            hold = i;
            if (loop >= hold) loop = -1;
        });

        /// <summary>The loop on (from the point before the hold point's stage, or the one given) or off.</summary>
        public void ToggleLoop(int start = -1)
        {
            if (shape.Loop >= 0 && (start < 0 || start == shape.Loop)) Once(() => loop = -1);
            else if (start >= 0 && start < shape.Hold) Once(() => loop = start);
            else if (start < 0 && shape.Hold > 0) Once(() => loop = Math.Max(0, hold - 2));
            // A hold at the very start leaves nothing to go round: the loop takes the first stage.
            else if (start < 0) Once(() => { hold = 1; loop = 0; });
        }

        /// <summary>Puts a whole envelope in (a shape from the menu, a pasted one).</summary>
        public void Replace(IReadOnlyList<(double Time, double Level, double Curve)> to, int newHold, int newLoop)
        {
            Once(() =>
            {
                points = to.ToList();
                hold = newHold;
                loop = newLoop;
            });
            Selected = HoverPoint = HoverCurve = -1;
            Fit();
        }

        // ---- The pointer

        public void Modifiers(bool alt, bool ctrl)
        {
            this.alt = alt;
            this.ctrl = ctrl;
        }

        public bool Down(double x, double y, int clicks, bool fine)
        {
            lastX = x;
            lastY = y;
            moved = false;
            bool added = justAdded && clicks >= 2;
            justAdded = false;
            if (Times.Contains(x, y))
            {
                if (clicks >= 2) Fit(); else drag = Drag.Scroll;
                return true;
            }
            if (Flags.Contains(x, y))
            {
                bool onLoop = shape.Loop >= 0 && Math.Abs(PX(shape.Time(shape.Loop)) - x) <= Reach, onHold = Math.Abs(PX(shape.Time(shape.Hold)) - x) <= Reach;
                if (!onLoop && !onHold) return false;
                Begin();
                drag = onHold && !(onLoop && x < PX(shape.Time(shape.Hold))) ? Drag.Hold : Drag.Loop;
                return true;
            }
            int p = HitPoint(x, y);
            if (p < 0 && !Plot.Contains(x, y)) return false;
            if (Freehand && !alt)
            {
                stroke.Clear();
                drag = Drag.Draw;
                Stroked(x, y, x, y);
                return true;
            }
            if (p >= 0 && !alt)
            {
                Selected = p;
                if (clicks >= 2)
                {
                    // The second click of a double-click that added the point leaves it.
                    if (!added) Remove(p);
                    return true;
                }
                Begin();
                Grab(p);
                return true;
            }
            int c = HitHandle(x, y);
            if (alt && c < 0) c = SegmentAt(ToTime(x));
            if (c >= 0)
            {
                if (clicks >= 2)
                {
                    Once(() => points[c] = (points[c].Time, points[c].Level, 0));
                    return true;
                }
                Begin();
                drag = Drag.Curve;
                index = HoverCurve = c;
                return true;
            }
            if (alt || shape.Count >= shape.MaxPoints) return true;
            Begin();
            double t = Snap(ToTime(x), fine);
            int at = points.Count;
            while (at > 0 && points[at - 1].Time > t) at--;
            Insert(at, t, ToLevel(y));
            Put();
            justAdded = true;
            Grab(at);
            return true;
        }

        /// <summary>Adds a point on the line at a time: the envelope stays as it is.</summary>
        public void AddPoint(double time)
        {
            if (shape.Count >= shape.MaxPoints) return;
            Once(() =>
            {
                int at = points.Count;
                while (at > 0 && points[at - 1].Time > time) at--;
                Insert(at, time, shape.Value(time));
            });
        }

        void Insert(int at, double time, double level)
        {
            double curve = 0;
            if (at > 0 && at < points.Count)
            {
                // The two parts of a bent segment, each bent by its share: together they run as the whole did.
                var p = points[at - 1];
                double part = points[at].Time > p.Time ? (time - p.Time) / (points[at].Time - p.Time) : 0;
                points[at - 1] = (p.Time, p.Level, p.Curve * part);
                curve = p.Curve * (1 - part);
            }
            points.Insert(at, (time, level, curve));
            if (hold >= at) hold++;
            if (loop >= at) loop++;
            Selected = HoverPoint = at;
        }

        void Grab(int p)
        {
            drag = Drag.Point;
            index = p;
            pointX = PX(points[p].Time);
            pointY = PY(points[p].Level);
        }

        public bool Move(double x, double y, bool fine)
        {
            Keyed = false;
            if (drag == Drag.None) return Hover(x, y);
            if (!moved && Math.Abs(x - lastX) + Math.Abs(y - lastY) < 1) return false;
            moved = true;
            double by = fine ? FineScale : 1, dx = (x - lastX) * by, dy = (y - lastY) * by, wasX = lastX, wasY = lastY;
            lastX = x;
            lastY = y;
            switch (drag)
            {
                case Drag.Point:
                    pointX += dx;
                    pointY += dy;
                    MovePoint(index, index == 0 ? 0 : Snap(ToTime(pointX), fine), ToLevel(pointY), ctrl);
                    break;
                case Drag.Curve:
                    // Up bends the middle up: a fast start on a rising segment (a curve below 0), a slow one on a falling one.
                    var p = points[index];
                    double rises = points[index + 1].Level >= p.Level ? 1 : -1;
                    points[index] = (p.Time, p.Level, Math.Clamp(p.Curve + dy * CurvePerPixel * rises, -1, 1));
                    break;
                case Drag.Hold:
                    hold = Nearest(ToTime(x));
                    loop = shape.Loop >= hold ? -1 : shape.Loop;
                    break;
                case Drag.Loop:
                    loop = Math.Min(Nearest(ToTime(x)), hold - 1);
                    break;
                case Drag.Scroll:
                    Scroll(-(x - wasX) / Math.Max(1, Plot.Width) * span);
                    return true;
                case Drag.Draw:
                    Stroked(wasX, wasY, x, y);
                    return true;
            }
            Put();
            return true;
        }

        void MovePoint(int i, double time, double level, bool along)
        {
            var p = points[i];
            double low = i > 0 ? points[i - 1].Time : 0, high = i == 0 ? 0 : i + 1 < points.Count && !along ? points[i + 1].Time : shape.MaxSeconds;
            if (along && i > 0) high = shape.MaxSeconds - (points[points.Count - 1].Time - p.Time);
            time = Math.Clamp(time, low, Math.Max(low, high));
            points[i] = (time, level, p.Curve);
            if (along) for (int k = i + 1; k < points.Count; k++) points[k] = (Math.Max(points[k - 1].Time, points[k].Time + time - p.Time), points[k].Level, points[k].Curve);
        }

        bool Hover(double x, double y)
        {
            bool inside = Plot.Contains(x, y) || Flags.Contains(x, y);
            int p = Freehand ? -1 : HitPoint(x, y), c = p >= 0 || Freehand ? -1 : HitHandle(x, y);
            if (alt && Plot.Contains(x, y))
            {
                p = -1;
                c = SegmentAt(ToTime(x));
            }
            bool changed = p != HoverPoint || c != HoverCurve || inside != Inside;
            HoverPoint = p;
            HoverCurve = c;
            Inside = inside;
            return changed;
        }

        public bool Up()
        {
            if (drag == Drag.None && !editing) return false;
            if (drag == Drag.Draw)
            {
                if (stroke.Count > 1) Draw();
                stroke.Clear();
            }
            HoverPoint = drag == Drag.Point ? index : -1;
            drag = Drag.None;
            End();
            return true;
        }

        public bool Wheel(double x, double y, int delta, bool fine)
        {
            if (delta == 0 || Capturing) return false;
            double notches = delta / 120.0;
            if (fine)
            {
                if (!zoomed) return false;
                Scroll(-notches * span / 8);
                return true;
            }
            double at = from + (x - Plot.X) / Math.Max(1, Plot.Width) * span, wide = Math.Max(LeastSpan, span * Math.Pow(0.8, notches));
            if (wide >= FitSpan)
            {
                Fit();
                return true;
            }
            from += (at - from) * (1 - wide / span);
            span = wide;
            zoomed = true;
            Scroll(0);
            return true;
        }

        void Scroll(double by)
        {
            if (zoomed) from = Math.Clamp(from + by, 0, Math.Max(0, FitSpan - span));
        }

        public bool Leave()
        {
            if (Capturing || !Inside && HoverPoint < 0 && HoverCurve < 0) return false;
            Inside = false;
            HoverPoint = HoverCurve = -1;
            return true;
        }

        // ---- Freehand

        /// <summary>Fills the columns between two pointer positions, over what an earlier part of the drag left there.</summary>
        void Stroked(double x0, double y0, double x1, double y1)
        {
            int a = Column(x0), b = Column(x1), step = Math.Sign(b - a);
            for (int c = a; ; c += step)
            {
                double y = a == b ? y1 : y0 + (y1 - y0) * (c - a) / (b - a);
                stroke[c] = Math.Clamp((Plot.Bottom - y) / Math.Max(1, Plot.Height), 0, 1);
                if (c == b) break;
            }
        }

        int Column(double x) => (int)Math.Round(Math.Clamp(x, Plot.Left, Plot.Right));

        void Draw()
        {
            var line = stroke.Select(s => (X: (double)s.Key, Y: s.Value * Plot.Height)).ToList();
            Begin();
            double start = ToTime(line[0].X), end = ToTime(line[line.Count - 1].X), near = Reach / Math.Max(1, Plot.Width) * span, holdTime = points[hold].Time, loopTime = loop >= 0 ? points[loop].Time : -1;
            if (start <= near) start = 0;
            var before = points.Where(p => p.Time < start).ToList();
            var after = points.Where(p => p.Time > end + near).ToList();
            var drawn = new List<(double Time, double Level, double Curve)>();
            double Height(double from, double to, double x, double curve) => shape.ToHeight(shape.FromHeight(from) + (shape.FromHeight(to) - shape.FromHeight(from)) * Bend(x, curve));
            foreach (var (i, curve) in Simplify(line.Select(p => (p.X, p.Y / Math.Max(1, Plot.Height))).ToList(), Math.Max(2, shape.MaxPoints - before.Count - after.Count), FreehandError / Math.Max(1, Plot.Height), Height))
                drawn.Add((i == 0 ? start : ToTime(line[i].X), shape.FromHeight(line[i].Y / Math.Max(1, Plot.Height)), curve));
            points = before.Concat(drawn).Concat(after).ToList();
            // The old points beside a long stroke make way when there are more than an envelope takes.
            while (points.Count > shape.MaxPoints) points.RemoveAt(before.Count > 1 ? 1 : points.Count - 2);
            int At(double time) => Enumerable.Range(0, points.Count).OrderBy(i => Math.Abs(points[i].Time - time)).First();
            hold = At(holdTime);
            // The release needs somewhere to go: a hold on the last point goes one back.
            if (hold == points.Count - 1 && hold > 0 && holdTime < Length) hold--;
            loop = loop >= 0 ? At(loopTime) : -1;
            if (loop >= hold) loop = -1;
            Put();
            Selected = -1;
        }

        /// <summary>How far along a segment is at <paramref name="x"/> (0 … 1) of its time, bent by <paramref name="curve"/> (as the envelopes play it).</summary>
        static double Bend(double x, double curve) => Math.Abs(curve) < 0.001 ? x : (Math.Exp(6 * curve * x) - 1) / (Math.Exp(6 * curve) - 1);

        /// <summary>
        /// The places of a drawn line that keep its shape, each with the curve of the segment from it to the next: its ends, then the one furthest off the
        /// bent lines between them, again and again until all of it is within <paramref name="error"/> or there are <paramref name="most"/>.
        /// </summary>
        /// <param name="height">The height of a bent segment (from, to, how far along it, its curve).</param>
        internal static List<(int Place, double Curve)> Simplify(IReadOnlyList<(double X, double Y)> line, int most, double error, Func<double, double, double, double, double> height)
        {
            (double Curve, int Worst, double Off) Best(int a, int b)
            {
                (double Curve, int Worst, double Off) best = (0, -1, double.MaxValue);
                if (b - a < 2) return (0, -1, 0);
                int stride = Math.Max(1, (b - a) / 48);
                for (int k = -20; k <= 20; k++)
                {
                    double curve = k / 20.0, off = 0;
                    int worst = -1;
                    for (int i = a + 1; i < b; i += stride)
                    {
                        double d = Math.Abs(height(line[a].Y, line[b].Y, (line[i].X - line[a].X) / (line[b].X - line[a].X), curve) - line[i].Y);
                        if (d > off) { off = d; worst = i; }
                    }
                    if (off < best.Off - 1e-9 || Math.Abs(off - best.Off) <= 1e-9 && Math.Abs(curve) < Math.Abs(best.Curve)) best = (curve, worst, off);
                }
                return best;
            }
            var kept = new List<int> { 0, line.Count - 1 };
            var fits = new List<(double Curve, int Worst, double Off)> { Best(0, line.Count - 1) };
            while (kept.Count < most)
            {
                int at = 0;
                for (int k = 1; k < fits.Count; k++) if (fits[k].Off > fits[at].Off) at = k;
                if (fits[at].Off <= error || fits[at].Worst < 0) break;
                int split = fits[at].Worst;
                kept.Insert(at + 1, split);
                fits[at] = Best(kept[at], split);
                fits.Insert(at + 1, Best(split, kept[at + 2]));
            }
            return kept.Select((place, k) => (place, k < fits.Count ? fits[k].Curve : 0)).ToList();
        }

        // ---- The keyboard

        public bool RightDown(double x, double y) => false;
        public bool Text(string text) => false;
        public bool WantsText => false;

        public bool Key(string key, bool ctrl, bool shift)
        {
            if (Capturing) return false;
            Keyed = true;
            int n = shape.Count, i = Selected >= n ? -1 : Selected;
            switch (key)
            {
                case "Left" or "Right" when ctrl || i < 0:
                    Selected = i < 0 ? (key == "Left" ? n - 1 : 0) : Math.Clamp(i + (key == "Left" ? -1 : 1), 0, n - 1);
                    return true;
                case "Home": Selected = 0; return true;
                case "End": Selected = n - 1; return true;
                case "Escape" when i >= 0: Selected = -1; return true;
                case "F": Fit(); return true;
                case "L": ToggleLoop(i >= 0 && i < shape.Hold ? i : -1); return true;
            }
            if (i < 0) return false;
            double by = shift ? FineScale : 1, step = GridStep;
            switch (key)
            {
                case "Left" or "Right" when i > 0:
                    double way = key == "Left" ? -1 : 1;
                    // With a grid the point goes from line to line; without, a hundredth of the picture.
                    double to = step > 0 && !shift ? (way > 0 ? Math.Floor(shape.Time(i) / step + 1e-6) + 1 : Math.Ceiling(shape.Time(i) / step - 1e-6) - 1) * step : shape.Time(i) + way * by * span / 100;
                    Once(() => MovePoint(i, to, points[i].Level, false));
                    return true;
                case "Up" or "Down":
                    Once(() => MovePoint(i, points[i].Time, shape.FromHeight(shape.ToHeight(points[i].Level + (key == "Up" ? 1 : -1) * by * shape.LevelStep)), false));
                    return true;
                case "Delete" or "Back": Remove(i); return true;
                case "H": SetHold(i); return true;
            }
            return false;
        }
    }

    /// <summary>Draws an envelope: its lines and times, the loop, the curve as it plays, the points and diamonds, the flags and what the pointer is on.</summary>
    internal static class DrawnEnvelopePainter
    {
        const double Side = 8, FlagHeight = 13, TimeHeight = 13, Room = 6, LeastLabel = 58;

        /// <param name="others">Envelopes to draw faintly behind (the other operators'), each a level (0 … 1 of the height) at a time.</param>
        /// <param name="compact">A small picture: no times below it and no labels on its lines.</param>
        public static void Draw(INeoCanvas c, NeoRect r, EnvelopeInput input, NeoColor accent, bool compact = false, IEnumerable<Func<double, double>> others = null)
        {
            var shape = input.Shape;
            double below = compact ? Room + 1 : TimeHeight + Room;
            var plot = new NeoRect(r.X + Side, r.Y + FlagHeight + Room, Math.Max(1, r.Width - 2 * Side), Math.Max(1, r.Height - FlagHeight - Room - below));
            input.Lay(plot, new NeoRect(plot.X - Side, r.Y, plot.Width + 2 * Side, FlagHeight + 1), compact ? default : new NeoRect(r.X, plot.Bottom + Room, r.Width, TimeHeight));
            bool live = shape.Live;
            var color = live ? accent : Palette.DimText;
            var grid = new NeoStroke(Palette.Grid, 1, false);

            c.PushClip(r);
            foreach (double level in shape.Lines)
            {
                double y = Math.Round(input.PY(level)) + 0.5;
                c.Line(plot.Left, y, plot.Right, y, grid);
            }
            double step = input.GridStep, unit = Tick(input.Span * LeastLabel / plot.Width);
            bool snap = step > 0 && step / input.Span * plot.Width >= 5;
            if (!compact || snap)
                for (double k = Math.Ceiling(input.From / (snap ? step : unit)), at; (at = k * (snap ? step : unit)) <= input.From + input.Span; k++)
                {
                    double x = Math.Round(input.PX(at)) + 0.5;
                    c.Line(x, plot.Top, x, plot.Bottom, grid);
                }
            if (!compact)
            {
                for (double k = Math.Ceiling(input.From / unit), at; (at = k * unit) <= input.From + input.Span; k++)
                {
                    double x = input.PX(at);
                    if (x < plot.Right - 20) c.Text(ValueFormat.Normalize(TimeText(at)), x, input.Times.Y + 1, 10, Palette.DimText, align: k == 0 ? NeoAlign.Left : NeoAlign.Center);
                }
                foreach (double level in shape.Lines)
                    c.Text(ValueFormat.Normalize(shape.LevelText(level)), plot.Right - 2, Math.Min(input.PY(level) + 1, plot.Bottom - 12), 9.5, Palette.DimText, align: NeoAlign.Right);
            }

            double holdX = input.PX(shape.Time(shape.Hold));
            if (shape.Loop >= 0)
            {
                double loopX = input.PX(shape.Time(shape.Loop));
                c.Rect(new NeoRect(loopX, plot.Top, Math.Max(0, holdX - loopX), plot.Height), color.WithAlpha(0x18), NeoStroke.None);
                c.Line(loopX, r.Y + 2, loopX, plot.Bottom, new NeoStroke(color.WithAlpha(0x60), 1, false));
            }
            c.Line(holdX, r.Y + 2, holdX, plot.Bottom, new NeoStroke(color.WithAlpha(0x80), 1, false));

            int steps = Math.Max(2, (int)plot.Width);
            if (others != null)
                foreach (var other in others)
                {
                    var faint = new NeoPath();
                    for (int i = 0; i <= steps; i += 2) faint.LineTo(plot.X + i, plot.Bottom - other(input.From + input.Span * i / steps) * plot.Height, smoothJoin: true);
                    c.Path(faint, NeoFill.None, new NeoStroke(Palette.DimText.WithAlpha(0x48), 1));
                }

            var line = Line(input, steps);
            double foot = input.PY(shape.Lines[0]);
            var fill = new NeoPath().MoveTo(line[0].X, foot);
            foreach (var p in line) fill.LineTo(p);
            fill.LineTo(line[line.Count - 1].X, foot).Close();
            c.PushClip(new NeoRect(plot.X - Side, plot.Y - Room, plot.Width + 2 * Side, plot.Height + 2 * Room));
            c.Path(fill, color.WithAlpha(live ? (byte)0x24 : (byte)0x12), NeoStroke.None);
            c.Path(NeoPath.Polyline(line), NeoFill.None, new NeoStroke(color, live ? 1.7 : 1.3));
            if (input.Drawing && input.Stroke.Count > 1)
                c.Path(NeoPath.Polyline(input.Stroke.Select(s => new NeoPoint(s.Key, plot.Bottom - s.Value * plot.Height))), NeoFill.None, new NeoStroke(Palette.Text, 2));

            bool points = !input.Freehand;
            if (points && (input.Inside || input.Capturing))
                for (int i = 0; i + 1 < shape.Count; i++)
                {
                    if (!input.HasHandle(i)) continue;
                    var h = input.Handle(i);
                    double s = i == input.HoverCurve ? 5 : 3.5;
                    c.Path(new NeoPath().MoveTo(h.X, h.Y - s).LineTo(h.X + s, h.Y).LineTo(h.X, h.Y + s).LineTo(h.X - s, h.Y).Close(), i == input.HoverCurve ? color : Palette.Panel, new NeoStroke(color, 1.2));
                }
            int hot = input.DraggedPoint >= 0 ? input.DraggedPoint : input.HoverPoint;
            for (int i = 0; i < shape.Count; i++)
            {
                var p = input.PointAt(i);
                if (p.X < plot.X - Side || p.X > plot.Right + Side) continue;
                bool lit = i == hot || i == input.Selected;
                double size = !points ? 2 : lit ? EnvelopeInput.PointRadius + 1 : EnvelopeInput.PointRadius;
                c.Ellipse(p, size, size, lit && points ? color : Palette.Panel, new NeoStroke(color, 1.5));
            }
            c.PopClip();

            if (shape.Loop >= 0) Flag(c, r, input.PX(shape.Time(shape.Loop)), "Loop", color, true);
            Flag(c, r, holdX, "Hold", color, false);

            if (hot < 0) hot = input.Selected < shape.Count ? input.Selected : -1;
            if (hot >= 0 && (input.Inside || input.Capturing || input.Keyed))
            {
                // In the corner the point is not in.
                bool left = input.PX(shape.Time(hot)) > plot.X + plot.Width / 2;
                string text = ValueFormat.Normalize(TimeText(shape.Time(hot)) + ", " + shape.LevelText(shape.Level(hot)));
                double wide = c.MeasureText(text, 11) + 8, x = left ? plot.Left + 6 : plot.Right - (compact ? 0 : 48) - wide;
                c.Rect(new NeoRect(x, plot.Top + 2, wide, 16), Palette.Panel, NeoStroke.None, 3);
                c.Text(text, x + 4, plot.Top + 3, 11, Palette.Text);
            }
            c.PopClip();
        }

        /// <summary>The curve as it plays, a point a pixel and the envelope's own points between them (a fast attack keeps its peak).</summary>
        static List<NeoPoint> Line(EnvelopeInput input, int steps)
        {
            var shape = input.Shape;
            var line = new List<NeoPoint>(steps + shape.Count);
            int next = 0;
            while (next < shape.Count && shape.Time(next) < input.From) next++;
            for (int i = 0; i <= steps; i++)
            {
                double at = input.From + input.Span * i / steps;
                for (; next < shape.Count && shape.Time(next) <= at; next++) line.Add(input.PointAt(next));
                if (at > shape.Time(shape.Count - 1)) break;
                line.Add(new NeoPoint(input.PX(at), input.PY(shape.Value(at))));
            }
            if (line.Count == 0) line.Add(input.PointAt(shape.Count - 1));
            return line;
        }

        static void Flag(INeoCanvas c, NeoRect r, double x, string text, NeoColor color, bool leftward)
        {
            if (x < r.X || x > r.Right) return;
            double w = c.MeasureText(text, 9.5) + 8;
            // The hold's flag flies to the right of its line, the loop's to the left; at an edge the other way.
            bool left = leftward ? x - w >= r.X : x + w > r.Right;
            var box = new NeoRect(left ? x - w : x, r.Y + 1, w, FlagHeight - 1);
            c.Rect(box, Palette.Panel, new NeoStroke(color, 1), 2);
            c.Text(text, box.X + 4, box.Y + 0.5, 9.5, color);
        }

        /// <summary>The least of 1, 2 and 5 times a power of ten that is at least <paramref name="least"/>.</summary>
        internal static double Tick(double least)
        {
            double ten = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(1e-6, least))));
            foreach (double by in new[] { 1.0, 2, 5 }) if (by * ten >= least * (1 - 1e-9)) return by * ten;
            return 10 * ten;
        }

        /// <summary>"1.5 ms", "320 ms", "1.20 s".</summary>
        public static string TimeText(double seconds)
        {
            var c = CultureInfo.InvariantCulture;
            double ms = seconds * 1000;
            if (ms <= 0) return "0 ms";
            return ms < 9.95 ? ms.ToString("0.0", c) + " ms" : ms < 999.5 ? ms.ToString("0", c) + " ms" : seconds.ToString(seconds < 9.995 ? "0.00" : "0.0", c) + " s";
        }
    }
}
