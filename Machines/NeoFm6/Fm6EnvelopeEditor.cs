#nullable disable
// Neo FM6's envelope pictures (issue #356): the four rates and four levels as a line whose points are dragged. Across is time (each stage as wide as
// it lasts, on a scale that gives 10 ms and 10 s both room), up is level. The parameters stay the classic four rates and levels.

using System;
using System.Globalization;
#if !AVALONIA
using System.Windows;
using System.Windows.Controls;
#endif
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.Fm6
{
    /// <summary>
    /// The picture and the pointer on it. A point ends a stage: sideways sets the stage's rate (the time it takes), up and down its level. Shift is fine, a
    /// double-click puts the point's two parameters back to their defaults (as it does a knob), and the wheel moves the time.
    /// </summary>
    internal sealed class Fm6EnvelopeEditor : IGraphInput, IGraphModifiers
    {
        /// <summary>The least the picture's width stands for: shorter envelopes are drawn on one scale, so points stay where they are left.</summary>
        const double LeastSpan = 36;
        /// <summary>The width of the held level, and the reach of a point.</summary>
        const double HoldSpan = 4, StageRoom = 1.2, Reach = 11, Radius = 4.5, Fine = 0.1;

        readonly EditorContext ctx;
        readonly int rate1, level1, op;
        readonly int[] rates = new int[4], levels = new int[4];
        NeoRect plot = new NeoRect(0, 0, 200, 64);
        double span = LeastSpan, startX, startY, startPx, startPy;
        int drag = -1, hover = -1;
        bool alt;

        /// <param name="op">The operator (0 … 5), or −1 for the pitch envelope.</param>
        public Fm6EnvelopeEditor(EditorContext ctx, int rate1, int level1, int op)
        {
            this.ctx = ctx;
            this.rate1 = rate1;
            this.level1 = level1;
            this.op = op;
        }

        /// <summary>The pitch envelope's picture (a stage that goes nowhere takes no time).</summary>
        public bool Pitch => op < 0;
        public bool Capturing => drag >= 0;

        /// <summary>A click on the line between the points: a point is wanted at that time (seconds), which only a drawn envelope can have.</summary>
        public Action<double> AddPoint { get; set; }

        public void Modifiers(bool alt, bool ctrl) => this.alt = alt;

        public InteractiveGraph View(double width, double height)
        {
            var view = new InteractiveGraph(width, height, Draw, this)
            {
                Stretch = true,   // the size given is the least: the picture fills its column
                ToolTip = "Drag a point: sideways for the time a stage takes, up and down for its level. Shift is fine, a double-click resets the point.\nThe dashed line is the key's release."
                    + "\nClick the line to add a point: the envelope becomes a drawn one, with points and curves of its own."
                    + (Pitch ? "" : " Times are for middle C; Rate Scaling makes higher notes faster."),
            };
            Avalonia.Automation.AutomationProperties.SetName(view, Pitch ? "Pitch envelope" : $"Operator {op + 1} envelope");
            ctx.Changed += view.InvalidateVisual;
            return view;
        }

        void Read()
        {
            for (int i = 0; i < 4; i++)
            {
                rates[i] = ctx.Raw(rate1 + i);
                levels[i] = ctx.Raw(level1 + i);
            }
        }

        /// <summary>How long a stage takes now, in seconds (an operator's: middle C, at the operator's level).</summary>
        public double Seconds(int stage)
        {
            Read();
            return SecondsOf(stage);
        }

        double SecondsOf(int stage)
        {
            if (Pitch) return SixOpPitchEnvelope.StageSeconds(stage, rates, levels);
            int At(int op1) => ctx.Raw(FmEngine.OpParam(op, op1 - P.O1On));
            int outLevel = SixOp.OutLevel(At(P.O1Level), 60, 100, At(P.O1Break), At(P.O1LDepth), At(P.O1RDepth), At(P.O1LCurve), At(P.O1RCurve), At(P.O1VelSens));
            return SixOpEnvelope.StageSeconds(stage, rates, levels, outLevel, SixOp.ScaleRate(60, At(P.O1RateSc)));
        }

        /// <summary>"1.5 ms", "320 ms", "1.20 s".</summary>
        public static string Time(double seconds) => DrawnEnvelopePainter.TimeText(seconds);

        /// <summary>A stage's width in the picture: about the same step for every doubling of its time.</summary>
        static double Width(double seconds) => StageRoom + Math.Log2(1 + seconds / 0.01);

        double Total()
        {
            double t = HoldSpan;
            for (int i = 0; i < 4; i++) t += Width(SecondsOf(i));
            return t;
        }

        double Y(double level) => plot.Bottom - level / 99.0 * plot.Height;
        double X(double at) => Math.Min(plot.Right, plot.Left + at / span * plot.Width);

        /// <summary>Where point <paramref name="i"/> (0 … 3, the ends of the stages) is.</summary>
        public NeoPoint Point(int i)
        {
            Read();
            if (drag < 0) span = Math.Max(LeastSpan, Total());   // (while a point is dragged the scale stands still under it)
            return PointNow(i);
        }

        double Start(int stage)
        {
            double at = stage == 3 ? HoldSpan : 0;
            for (int i = 0; i < stage; i++) at += Width(SecondsOf(i));
            return at;
        }

        NeoPoint PointNow(int i) => new NeoPoint(X(Start(i) + Width(SecondsOf(i))), Y(levels[i]));

        int At(double x, double y)
        {
            int best = -1;
            double near = Reach * Reach;
            for (int i = 0; i < 4; i++)
            {
                var p = Point(i);
                double d = (p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y);
                if (d <= near) { near = d; best = i; }
            }
            return best;
        }

        /// <summary>The time (seconds from the key press, the held level left out) at a place on the line; null beside it. With Alt anywhere above or below it.</summary>
        double? TimeAt(double x, double y)
        {
            Point(0);   // (reads the parameters and the scale)
            double at = (x - plot.Left) / Math.Max(1, plot.Width) * span, time = 0, level = levels[3];
            for (int i = 0; i < 4; i++)
            {
                double start = Start(i), wide = Width(SecondsOf(i));
                if (at < start) return alt || Math.Abs(Y(level) - y) <= Reach ? time : null;   // on the held level
                double along = (at - start) / wide;
                if (along <= 1) return alt || Math.Abs(Y(0) + (Y(1) - Y(0)) * (level + (levels[i] - level) * along) - y) <= Reach ? time + SecondsOf(i) * along : null;
                time += SecondsOf(i);
                level = levels[i];
            }
            return null;
        }

        public bool Down(double x, double y, int clicks, bool fine)
        {
            int i = alt ? -1 : At(x, y);
            if (i < 0)
            {
                if (AddPoint == null || TimeAt(x, y) is not double time) return false;
                AddPoint(time);
                return true;
            }
            if (clicks >= 2)
            {
                drag = -1;
                ctx.Set(rate1 + i, ctx.Table[rate1 + i].Default);
                ctx.Set(level1 + i, ctx.Table[level1 + i].Default);
                return true;
            }
            var p = Point(i);
            drag = i;
            startX = x; startY = y; startPx = p.X; startPy = p.Y;
            return true;
        }

        public bool Move(double x, double y, bool fine)
        {
            if (drag < 0)
            {
                int h = At(x, y);
                if (h == hover) return false;
                hover = h;
                return true;
            }
            if (Math.Abs(x - startX) + Math.Abs(y - startY) < 1) return false;
            double by = fine ? Fine : 1, px = startPx + (x - startX) * by, py = startPy + (y - startY) * by;
            Read();
            levels[drag] = Math.Clamp((int)Math.Round((plot.Bottom - py) / Math.Max(1, plot.Height) * 99), 0, 99);
            ctx.Set(level1 + drag, levels[drag]);
            // The rate whose stage ends nearest the pointer; the one there is now when several do (a pitch stage that goes nowhere: all of them).
            double want = (Math.Clamp(px, plot.Left, plot.Right) - plot.Left) / Math.Max(1, plot.Width) * span - Start(drag);
            int now = rates[drag], best = now;
            double off = Math.Abs(Width(SecondsOf(drag)) - want);
            for (int r = 0; r <= 99; r++)
            {
                rates[drag] = r;
                double d = Math.Abs(Width(SecondsOf(drag)) - want);
                if (d < off - 1e-9 || (Math.Abs(d - off) <= 1e-9 && Math.Abs(r - now) < Math.Abs(best - now))) { off = d; best = r; }
            }
            rates[drag] = best;
            ctx.Set(rate1 + drag, best);
            return true;
        }

        public bool Up()
        {
            if (drag < 0) return false;
            hover = drag;
            drag = -1;
            return true;
        }

        public bool Wheel(double x, double y, int delta, bool fine)
        {
            int i = At(x, y);
            if (i < 0 || delta == 0) return false;
            // Up is longer: a lower rate.
            ctx.Set(rate1 + i, Math.Clamp(ctx.Raw(rate1 + i) - Math.Sign(delta) * Math.Max(1, Math.Abs(delta) / 120) * (fine ? 1 : 3), 0, 99));
            return true;
        }

        public bool Leave()
        {
            if (hover < 0 || drag >= 0) return false;
            hover = -1;
            return true;
        }

        void Draw(INeoCanvas c, NeoRect r)
        {
            const double pad = Radius + 3;
            plot = new NeoRect(r.X + pad, r.Y + pad, Math.Max(1, r.Width - 2 * pad), Math.Max(1, r.Height - 2 * pad));
            Read();
            if (drag < 0) span = Math.Max(LeastSpan, Total());
            var accent = ctx.Accent;
            if (Pitch) c.Line(plot.Left, Y(50), plot.Right, Y(50), new NeoStroke(Palette.Grid, 1, false));
            var points = new NeoPoint[4];
            for (int i = 0; i < 4; i++) points[i] = PointNow(i);
            double off = X(Start(3)), first = Y(levels[3]);
            var line = new NeoPath();
            line.MoveTo(plot.Left, first);
            for (int i = 0; i < 3; i++) line.LineTo(points[i].X, points[i].Y, smoothJoin: true);
            line.LineTo(off, points[2].Y, smoothJoin: true);
            line.LineTo(points[3].X, points[3].Y, smoothJoin: true);
            c.Line(off, plot.Top, off, plot.Bottom, new NeoStroke(accent.WithAlpha(0x50), 1, false));
            c.Path(line, NeoFill.None, new NeoStroke(accent, 1.5));
            int hot = drag >= 0 ? drag : hover;
            for (int i = 0; i < 4; i++)
            {
                double size = i == hot ? Radius + 1 : Radius - 1;
                c.Ellipse(points[i], size, size, i == hot ? accent : Palette.Panel, new NeoStroke(accent, 1.5));
            }
            if (hot < 0) return;
            double took = SecondsOf(hot);
            string level = Pitch ? NeoFm6Editor.Semitones(levels[hot]) : "level " + levels[hot].ToString(CultureInfo.InvariantCulture);
            string text = ValueFormat.Normalize((hot == 3 ? "Release" : "Stage " + (hot + 1)) + (took > 0 ? ": " + Time(took) : "") + ", " + level);
            // In the corner the point is not in.
            bool left = points[hot].X > plot.Left + plot.Width / 2;
            c.Text(text, left ? plot.Left : plot.Right, plot.Top - 3, 11, Palette.Text, false, left ? NeoAlign.Left : NeoAlign.Right);
        }
    }
}
