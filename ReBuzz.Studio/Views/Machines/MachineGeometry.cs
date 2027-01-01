// Fork (docs/specs/studio-mvp.md S3): the machine view's geometry, ported from BuzzGUI.MachineView
// (MachineCanvas, Connection, Clipper): where a machine's box is for its song position, a wire's
// ends clipped at the boxes, its direction arrow, and hit tests. Pure, so tests can check it.

using System;
using Avalonia;

namespace ReBuzz.Studio.Views.Machines
{
    /// <summary>
    /// Song positions (-2..2, as songs store them) to canvas pixels and back, as MachineCanvas does:
    /// the canvas is twice the view, so -1..1 fills the view when it is scrolled to the middle.
    /// </summary>
    internal readonly struct CanvasMap
    {
        /// <summary>MachineCanvas.CanvasSize in MachineView.xaml.</summary>
        public const double CanvasSize = 2;

        /// <summary>The machine box (#373): room for an icon tile, name, type subtitle and vertical level meter.</summary>
        public const double BoxWidth = 144, BoxHeight = 56;

        /// <summary>
        /// Fork (UX22, A-016, A-077, #373): the least size the view is laid out at, in canvas pixels. A song's positions are fractions of the view, and
        /// where a new machine is put at least 0.18 across and 0.16 down from another (BuzzGUI.Common.MachinePlacement), so a view narrower than
        /// this laid out at its own size would put boxes on each other. Raised for 144 × 56 boxes so placed machines never overlap.
        /// </summary>
        public const double MinViewWidth = 1640, MinViewHeight = 760;

        public CanvasMap(double width, double height)
        {
            Width = width;
            Height = height;
        }

        /// <summary>The map of a view of this size: the canvas is twice the view, the view at least <see cref="MinViewWidth"/> by <see cref="MinViewHeight"/>.</summary>
        public static CanvasMap ForView(Size view) =>
            new CanvasMap(CanvasSize * Math.Max(view.Width, MinViewWidth), CanvasSize * Math.Max(view.Height, MinViewHeight));

        public double Width { get; }
        public double Height { get; }

        double Cx => Width / 2;
        double Cy => Height / 2;
        double Sx => Cx / CanvasSize;
        double Sy => Cy / CanvasSize;

        /// <summary>The pixel of a song position (a box's centre).</summary>
        public Point PointAt(double x, double y) => new Point(Cx + x * Sx, Cy + y * Sy);

        /// <summary>
        /// A machine's box, as MachineCanvas.GetRect places it (rounded to whole pixels). Fork (UX22, A-016): never past the canvas's edge, so
        /// a box at the far end of the song's area is whole and the scroll extent holds it.
        /// </summary>
        public Rect BoxAt(double x, double y) =>
            new Rect(Math.Clamp(Math.Round(Cx + x * Sx - BoxWidth / 2), 0, Math.Max(0, Width - BoxWidth)),
                Math.Clamp(Math.Round(Cy + y * Sy - BoxHeight / 2), 0, Math.Max(0, Height - BoxHeight)), BoxWidth, BoxHeight);

        /// <summary>The song position of a pixel (MachineCanvas.GetPositionAtPoint).</summary>
        public Point PositionAt(Point p) => new Point((p.X - Cx) / Sx, (p.Y - Cy) / Sy);

        /// <summary>A pixel distance as a distance in song positions (for drags).</summary>
        public Vector PositionDelta(Vector pixels) => new Vector(pixels.X / Sx, pixels.Y / Sy);

        public Vector ScaleToPixels(Vector v) => new Vector(v.X * Sx, v.Y * Sy);

        /// <summary>Positions stay on the canvas (MachineCanvas.Drag).</summary>
        public static Point Clamp(Point p) =>
            new Point(Math.Clamp(p.X, -CanvasSize, CanvasSize), Math.Clamp(p.Y, -CanvasSize, CanvasSize));
    }

    /// <summary>A wire (#373): a smooth horizontal cubic Bézier curve between ports with a small direction arrow at the middle.</summary>
    internal readonly struct WireShape
    {
        public WireShape(Point start, Point control1, Point control2, Point end, Point mid, Point apex, Point left, Point right)
        {
            Start = start;
            Control1 = control1;
            Control2 = control2;
            End = end;
            Mid = mid;
            Apex = apex;
            Left = left;
            Right = right;
            Visible = true;
        }

        /// <summary>False when the boxes overlap: Connection hides the wire then.</summary>
        public bool Visible { get; }
        public Point Start { get; }
        public Point Control1 { get; }
        public Point Control2 { get; }
        public Point End { get; }
        public Point Mid { get; }

        /// <summary>The direction arrow at the middle of the curve, pointing toward the destination.</summary>
        public Point Apex { get; }
        public Point Left { get; }
        public Point Right { get; }
    }

    internal static class MachineGeometry
    {
        /// <summary>
        /// Fork (#373): smooth horizontal cubic Bézier curve from the output port to the input port.
        /// Drawn backwards (destination left of source), the handles still exit right and enter left with a gentle vertical bow so the curve reads cleanly.
        /// </summary>
        public static WireShape Wire(Rect src, Rect dst, Point? from = null, bool side = false)
        {
            if (src.Intersects(dst)) return default;
            Point sp = from ?? OutPort(src);
            Point dp = side ? SidePort(dst) : InPort(dst);

            double dx = dp.X - sp.X, dy = dp.Y - sp.Y;
            Point c1, c2;
            if (dx >= 0)
            {
                double h = Math.Clamp(Math.Max(dx * 0.5, Math.Abs(dy) * 0.25), 32, 180);
                c1 = new Point(sp.X + h, sp.Y);
                c2 = new Point(dp.X - h, dp.Y);
            }
            else
            {
                double h = Math.Clamp(-dx * 0.35 + 48, 48, 180);
                double bow = Math.Abs(dy) < 56 ? (dy >= 0 ? 44 : -44) : 0;
                c1 = new Point(sp.X + h, sp.Y + bow);
                c2 = new Point(dp.X - h, dp.Y - bow);
            }

            // #376: a sidechain wire comes in from above.
            if (side) c2 = new Point(dp.X, dp.Y - Math.Clamp(Math.Max(Math.Abs(dx), Math.Abs(dy)) * 0.35, 28, 120));

            var mid = BezierPoint(sp, c1, c2, dp, 0.5);
            var tan = BezierTangent(sp, c1, c2, dp, 0.5);
            if (tan.X * tan.X + tan.Y * tan.Y < 1e-6) tan = dp - sp;
            double angle = AngleBetween(new Vector(-1, 0), new Vector(tan.Y, -tan.X)) * Math.PI / 180;
            Point Turn(double x, double y) => new Point(mid.X + x * Math.Cos(angle) - y * Math.Sin(angle), mid.Y + x * Math.Sin(angle) + y * Math.Cos(angle));
            return new WireShape(sp, c1, c2, dp, mid, Turn(0, -5), Turn(-5.5, 5), Turn(5.5, 5));
        }

        /// <summary>Evaluates a cubic Bézier curve at parameter <paramref name="t"/> in [0, 1].</summary>
        public static Point BezierPoint(Point p0, Point p1, Point p2, Point p3, double t)
        {
            double u = 1 - t;
            double tt = t * t, uu = u * u;
            double uuu = uu * u, ttt = tt * t;
            return new Point(
                uuu * p0.X + 3 * uu * t * p1.X + 3 * u * tt * p2.X + ttt * p3.X,
                uuu * p0.Y + 3 * uu * t * p1.Y + 3 * u * tt * p2.Y + ttt * p3.Y);
        }

        /// <summary>Derivative (tangent vector) of a cubic Bézier curve at <paramref name="t"/>.</summary>
        public static Vector BezierTangent(Point p0, Point p1, Point p2, Point p3, double t)
        {
            double u = 1 - t;
            return new Vector(
                3 * u * u * (p1.X - p0.X) + 6 * u * t * (p2.X - p1.X) + 3 * t * t * (p3.X - p2.X),
                3 * u * u * (p1.Y - p0.Y) + 6 * u * t * (p2.Y - p1.Y) + 3 * t * t * (p3.Y - p2.Y));
        }

        /// <summary>WPF's Vector.AngleBetween, in degrees.</summary>
        public static double AngleBetween(Vector v1, Vector v2)
        {
            double sin = v1.X * v2.Y - v2.X * v1.Y;
            double cos = v1.X * v2.X + v1.Y * v2.Y;
            return Math.Atan2(sin, cos) * (180 / Math.PI);
        }

        /// <summary>The arrow at the curve's middle takes clicks (#373).</summary>
        public static bool HitsArrow(WireShape w, Point p)
        {
            if (!w.Visible) return false;
            if (InTriangle(p, w.Apex, w.Left, w.Right)) return true;
            var d = p - w.Mid;
            return d.X * d.X + d.Y * d.Y <= 9 * 9;
        }

        /// <summary>Hit test along the curved wire (#373): true when <paramref name="p"/> is within <paramref name="tolerance"/> pixels of the Bézier curve.</summary>
        public static bool HitsCurve(WireShape w, Point p, double tolerance = 6)
        {
            if (!w.Visible) return false;
            const int Steps = 16;
            double tol2 = tolerance * tolerance;
            Point prev = w.Start;
            for (int i = 1; i <= Steps; i++)
            {
                Point cur = BezierPoint(w.Start, w.Control1, w.Control2, w.End, i / (double)Steps);
                if (DistanceSquaredToSegment(p, prev, cur) <= tol2) return true;
                prev = cur;
            }
            return false;
        }

        static double DistanceSquaredToSegment(Point p, Point a, Point b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            double len2 = dx * dx + dy * dy;
            double t = len2 < 1e-9 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2, 0, 1);
            double qx = a.X + t * dx, qy = a.Y + t * dy;
            return (p.X - qx) * (p.X - qx) + (p.Y - qy) * (p.Y - qy);
        }

        /// <summary>Conservative bounding box of a curved wire for viewport culling (#373).</summary>
        public static Rect CurveBounds(WireShape w)
        {
            double minX = Math.Min(Math.Min(w.Start.X, w.End.X), Math.Min(w.Control1.X, w.Control2.X));
            double minY = Math.Min(Math.Min(w.Start.Y, w.End.Y), Math.Min(w.Control1.Y, w.Control2.Y));
            double maxX = Math.Max(Math.Max(w.Start.X, w.End.X), Math.Max(w.Control1.X, w.Control2.X));
            double maxY = Math.Max(Math.Max(w.Start.Y, w.End.Y), Math.Max(w.Control1.Y, w.Control2.Y));
            return new Rect(minX, minY, maxX - minX, maxY - minY).Inflate(24);
        }

        static bool InTriangle(Point p, Point a, Point b, Point c)
        {
            double Side(Point p1, Point p2, Point p3) => (p1.X - p3.X) * (p2.Y - p3.Y) - (p2.X - p3.X) * (p1.Y - p3.Y);
            double d1 = Side(p, a, b), d2 = Side(p, b, c), d3 = Side(p, c, a);
            bool neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
            return !(neg && pos);
        }

        /// <summary>The mute LED: 8×8 at top-left below the top color band (#373).</summary>
        public static Rect Led(Rect box) => new Rect(box.X + 5, box.Y + 5, 8, 8);

        /// <summary>Fork (docs/specs/neo-audio.md, #373): the arm dot, top-right clear of the delete button and icon tile.</summary>
        public static Rect ArmDot(Rect box) => new Rect(box.Right - 26, box.Y + 5, 10, 10);

        /// <summary>The delete button: 9×9, top-right below the top color band (#373).</summary>
        public static Rect DeleteButton(Rect box) => new Rect(box.Right - 13, box.Y + 5, 9, 9);

        /// <summary>The 28×28 rounded icon tile on the left of the box (#373).</summary>
        public static Rect IconTile(Rect box) => new Rect(box.X + 10, box.Y + 16, 28, 28);

        /// <summary>The small vertical level meter at the right edge of the box (#373).</summary>
        public static Rect LevelMeter(Rect box) => new Rect(box.Right - 10, box.Y + 16, 4, Math.Max(4, box.Height - 22));

        /// <summary>Fork (ux-overhaul.md P3d, #373): ports sit on the left (input) and right (output) edges, diameter 9 (hover 12).</summary>
        public const double PortRadius = 4.5, PortHoverRadius = 6.0, PortHit = 8;

        public static Point InPort(Rect box) => new Point(box.X, box.Center.Y);

        /// <summary>#376: a sidechain's port, at the middle of the top edge.</summary>
        public static Point SidePort(Rect box) => new Point(box.Center.X, box.Y);

        /// <summary>#376: the two halves of a box a wire is dropped on, when the machine has a sidechain: the top one is the sidechain.</summary>
        public static Rect DropHalf(Rect box, bool sidechain) => new Rect(box.X, sidechain ? box.Y : box.Center.Y, box.Width, box.Height / 2);

        public static Point OutPort(Rect box) => new Point(box.Right, box.Center.Y);

        /// <summary>
        /// Fork (docs/specs/multi-output.md): output <paramref name="index"/> of <paramref name="count"/> on the right edge: one output sits
        /// in the middle, as it always did, and several are spread evenly down the edge (the second of three in the middle).
        /// </summary>
        public static Point OutPort(Rect box, int index, int count) =>
            count <= 1 ? OutPort(box) : new Point(box.Right, box.Y + box.Height * (index + 1) / (count + 1));

        public static bool Near(Point centre, Point p, double radius = PortHit) =>
            (p.X - centre.X) * (p.X - centre.X) + (p.Y - centre.Y) * (p.Y - centre.Y) <= radius * radius;
    }

    /// <summary>BuzzGUI.MachineView's Clipper: a line from a box's centre clipped at its rounded border.</summary>
    internal static class Clipper
    {
        static double Sgn(double x) => x < 0 ? -1 : 1;

        // in: p1, p2 = line; out: p1, p2 = intersection coordinates
        public static bool LineCircleIntersect(ref Point p1, ref Point p2, Point cp, double r)
        {
            double x1 = p1.X - cp.X, y1 = p1.Y - cp.Y, x2 = p2.X - cp.X, y2 = p2.Y - cp.Y;
            double dx = x2 - x1, dy = y2 - y1;
            double dr = Math.Sqrt(dx * dx + dy * dy);
            double D = x1 * y2 - x2 * y1;
            double disc = r * r * dr * dr - D * D;
            if (disc <= 0) return false;
            p1 = new Point(cp.X + (D * dy - Sgn(dy) * dx * Math.Sqrt(disc)) / (dr * dr), cp.Y + (-D * dx - Math.Abs(dy) * Math.Sqrt(disc)) / (dr * dr));
            p2 = new Point(cp.X + (D * dy + Sgn(dy) * dx * Math.Sqrt(disc)) / (dr * dr), cp.Y + (-D * dx + Math.Abs(dy) * Math.Sqrt(disc)) / (dr * dr));
            return true;
        }

        public static Point ClipLineByRect(Point p1, Point p2, Rect r)
        {
            double x = p2.X, y = p2.Y;
            if (y < r.Top)
            {
                double a = (r.Top - p1.Y) / (y - p1.Y);
                x = p1.X + a * (x - p1.X);
                y = r.Top;
            }
            else if (y > r.Bottom)
            {
                double a = (r.Bottom - p1.Y) / (y - p1.Y);
                x = p1.X + a * (x - p1.X);
                y = r.Bottom;
            }
            if (x < r.Left)
            {
                double a = (r.Left - p1.X) / (x - p1.X);
                y = p1.Y + a * (y - p1.Y);
                x = r.Left;
            }
            else if (x > r.Right)
            {
                double a = (r.Right - p1.X) / (x - p1.X);
                y = p1.Y + a * (y - p1.Y);
                x = r.Right;
            }
            return new Point(x, y);
        }

        public static Point ClipLineByRoundedRect(Point p1, Point p2, Rect r, double rad)
        {
            p2 = ClipLineByRect(p1, p2, r);
            double rcx = r.Left + r.Width / 2, rcy = r.Top + r.Height / 2;
            Point i1 = p1, i2 = p2;
            if (i2.Y < rcy)
            {
                if (i2.X < rcx)
                {
                    if (LineCircleIntersect(ref i1, ref i2, new Point(r.Left + rad, r.Top + rad), rad) && i1.X < r.Left + rad && i1.Y < r.Top + rad)
                        p2 = i1;
                }
                else if (i2.X > rcx)
                {
                    if (LineCircleIntersect(ref i1, ref i2, new Point(r.Right - rad, r.Top + rad), rad) && i1.X > r.Right - rad && i1.Y < r.Top + rad)
                        p2 = i1;
                }
            }
            else
            {
                if (i2.X < rcx)
                {
                    if (LineCircleIntersect(ref i1, ref i2, new Point(r.Left + rad, r.Bottom - rad), rad) && i2.X < r.Left + rad && i2.Y > r.Bottom - rad)
                        p2 = i2;
                }
                else if (i2.X > rcx)
                {
                    if (LineCircleIntersect(ref i1, ref i2, new Point(r.Right - rad, r.Bottom - rad), rad) && i2.X > r.Right - rad && i2.Y > r.Bottom - rad)
                        p2 = i2;
                }
            }
            return p2;
        }

        public static void ClipLineByTwoRoundedRects(ref Point p1, ref Point p2, Rect r1, Rect r2, double rad)
        {
            p1 = ClipLineByRoundedRect(p1, p2, r1, rad);
            p2 = ClipLineByRoundedRect(p2, p1, r2, rad);
        }
    }
}
