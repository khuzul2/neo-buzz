// Fork (docs/specs/ux-overhaul.md §11, MX1): the mixer's parts, drawn in code and shared by every density of the one mixer
// (Full, Compact, Header): the slider that is a fader, a pan or a send, and the peak meter. They moved out of the Session View
// (docs/specs/session-view.md 0.4), where they were born, and behave as they did.

using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Session;

namespace ReBuzz.Studio.Views.Mixer
{
    using Control = Avalonia.Controls.Control;

    internal enum StripKind { Track, Group, Return, Master, Output }

    /// <summary>How much of a strip shows: Full (every part), Compact (name, fader, meter, pan, On, Solo, Arm) or Header (the parts laid out sideways, for a track header).</summary>
    internal enum MixerDensity { Full, Compact, Header,
        /// <summary>The Session View's sub-strip of an extra output (MODFU3): a short strip under its machine's column, with the wire's own fader, pan, mute and solo.</summary>
        Sub }

    /// <summary>
    /// Slider drawn in one pass: horizontal (sends, pan; caption and value inside) or
    /// vertical (fader with a thumb). Dragging is relative, so a click doesn't jump; Shift
    /// is fine control; the wheel steps; double-click resets.
    /// </summary>
    internal sealed class MixerBar : Control
    {
        static readonly Cursor SizeNS = new Cursor(StandardCursorType.SizeNorthSouth);
        static readonly Cursor SizeWE = new Cursor(StandardCursorType.SizeWestEast);

        readonly bool vertical;
        readonly bool bipolar;
        readonly IBrush fill;
        double current;
        string valueText = "";
        Point? last;
        IPointer capturedPointer;
        const double ThumbHeight = 10;

        public double DefaultValue { get; set; }
        public double? Mark { get; set; }
        public string Caption { get; set; } = "";

        /// <summary>UX40 (A-027): a unit written after a numeric value text ("-5.0" shows as "−5.0 dB"); words such as "off" stay as they are.</summary>
        public string ValueUnit { get; set; } = "";

        /// <summary>UX40 (A-027): the two ends of a slider-style bar ("A", "B"): the bar is drawn as a track with a cap, the ends at its sides, the value above.</summary>
        public (string Left, string Right)? Ends { get; set; }

        bool rotary;

        /// <summary>Draws and drags as a hardware-style L / Center / R rotary pan knob instead of a flat horizontal bar.</summary>
        public bool Rotary
        {
            get => rotary;
            set
            {
                if (rotary == value) return;
                rotary = value;
                Cursor = rotary || vertical ? SizeNS : SizeWE;
                InvalidateVisual();
            }
        }

        /// <summary>What the bar writes for its value text: a minus sign for a hyphen, and the unit after a no-break space.</summary>
        internal static string DisplayValue(string text, string unit)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(unit) || !(char.IsDigit(text[^1]) || text[^1] == '.')) return text;
            return text.Replace('-', '\u2212') + "\u00A0" + unit;
        }
        public bool IsDragging => last != null;

        /// <summary>Raised when a pointer drag starts on this bar.</summary>
        public event Action DragStarted;

        /// <summary>Raised when the user changes the value (not when it's set from code).</summary>
        public event Action<double> Changed;

        /// <summary>Raised when a drag ends (the clip panel commits a dragged value then).</summary>
        public event Action DragEnded;

        public MixerBar(bool vertical, bool bipolar, IBrush fill)
        {
            this.vertical = vertical;
            this.bipolar = bipolar;
            this.fill = fill;
            Cursor = vertical ? SizeNS : SizeWE;
            ClipToBounds = true;
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsEnabledProperty)
            {
                Opacity = IsEnabled ? 1.0 : 0.35;
                InvalidateVisual();
            }
        }

        public double Value
        {
            get => current;
            set
            {
                double v = Math.Clamp(value, 0, 1);
                if (Math.Abs(v - current) < 1e-9) return;
                current = v;
                InvalidateVisual();
            }
        }

        public string ValueText
        {
            get => valueText;
            set
            {
                value ??= "";
                if (value == valueText) return;
                valueText = value;
                InvalidateVisual();
            }
        }

        /// <summary>Sets the value as the user would (raises <see cref="Changed"/>).</summary>
        internal void SetByUser(double v)
        {
            v = Math.Clamp(v, 0, 1);
            if (Math.Abs(v - current) < 1e-9) return;
            Value = v;
            Changed?.Invoke(v);
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!IsEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            if (e.ClickCount == 2)
            {
                SetByUser(DefaultValue);
            }
            else
            {
                last = e.GetPosition(this);
                capturedPointer = e.Pointer;
                e.Pointer.Capture(this);
                DragStarted?.Invoke();
            }
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (last is not Point from) return;
            var p = e.GetPosition(this);
            double length = rotary ? 100.0 : (vertical ? Math.Max(1, Bounds.Height - ThumbHeight) : Math.Max(1, Bounds.Width));
            double delta = rotary ? (p.X - from.X) + (from.Y - p.Y) : (vertical ? from.Y - p.Y : p.X - from.X);
            double scale = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0.1 : 1.0;
            last = p;
            SetByUser(current + delta / length * scale);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            EndDrag();
            e.Handled = true;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            EndDrag();
        }

        /// <summary>Cancels an active drag and releases pointer capture.</summary>
        public void CancelDrag()
        {
            bool wasDragging = last != null;
            last = null;
            var ptr = capturedPointer;
            capturedPointer = null;
            if (ReferenceEquals(ptr?.Captured, this)) ptr.Capture(null);
            if (wasDragging) DragEnded?.Invoke();
        }

        void EndDrag()
        {
            if (last == null) { capturedPointer = null; return; }
            last = null;
            var ptr = capturedPointer;
            capturedPointer = null;
            if (ReferenceEquals(ptr?.Captured, this)) ptr.Capture(null);
            DragEnded?.Invoke();
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            if (!IsEnabled) return;
            double step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0.005 : 0.02;
            double delta = Math.Abs(e.Delta.Y) >= Math.Abs(e.Delta.X) ? e.Delta.Y : e.Delta.X;
            SetByUser(current + Math.Sign(delta) * step);
            e.Handled = true;
        }

        public override void Render(DrawingContext dc)
        {
            double w = Bounds.Width, h = Bounds.Height;
            if (w <= 0 || h <= 0) return;
            dc.FillRectangle(SessionPalette.Transparent, new Rect(0, 0, w, h));   // hit area

            if (vertical)
            {
                double travel = h - ThumbHeight;
                double y = ThumbHeight / 2 + (1 - current) * travel;
                var groove = new Rect(w / 2 - 2, ThumbHeight / 2, 4, travel);
                dc.FillRectangle(SessionPalette.Groove, groove);
                dc.FillRectangle(fill, new Rect(w / 2 - 2, y, 4, Math.Max(0, groove.Bottom - y)));
                if (Mark is double mark)
                {
                    double my = ThumbHeight / 2 + (1 - mark) * travel;
                    dc.FillRectangle(SessionPalette.DimText, new Rect(0, Math.Round(my), 5, 1));
                    dc.FillRectangle(SessionPalette.DimText, new Rect(w - 5, Math.Round(my), 5, 1));
                }
                // UX11 (A-002): the cap is the text-secondary fill with a 1 pt border (the surface's border token), so it reads on the strip in both themes.
                dc.DrawRectangle(CapFill, CapPen, new Rect(2.5, y - ThumbHeight / 2 + 0.5, w - 5, ThumbHeight - 1), 2, 2);
                dc.FillRectangle(CapNotch, new Rect(5, Math.Round(y), w - 10, 1));
                return;
            }

            if (rotary)
            {
                RenderRotary(dc, w, h);
                return;
            }

            if (Ends is { } ends)
            {
                RenderSlider(dc, w, h, ends);
                return;
            }
            dc.DrawRectangle(SessionPalette.Groove, null, new Rect(0, 0, w, h), 2, 2);
            if (bipolar)
            {
                double x0 = w / 2, x1 = current * w;
                dc.FillRectangle(fill, new Rect(Math.Min(x0, x1), 0, Math.Max(1, Math.Abs(x1 - x0)), h));
            }
            else if (current > 0)
            {
                using (dc.PushOpacity(0.6))
                    dc.DrawRectangle(fill, null, new Rect(0, 0, current * w, h), 2, 2);
            }

            // UX40: caption left, value right, both inside the bar; when they do not both fit, the caption keeps its last word ("Send A" becomes "A").
            FormattedText value = string.IsNullOrEmpty(valueText) ? null : MakeText(DisplayValue(valueText, ValueUnit), 11, SessionPalette.Text, tabular: true);
            if (!string.IsNullOrEmpty(Caption))
            {
                var caption = MakeText(Caption, 11, SessionPalette.Text);
                if (value != null && caption.Width + value.Width + 12 > w && Caption.LastIndexOf(' ') > 0)
                    caption = MakeText(Caption.Substring(Caption.LastIndexOf(' ') + 1), 11, SessionPalette.Text);
                dc.DrawText(caption, new Point(4, (h - caption.Height) / 2));
            }
            if (value != null)
                dc.DrawText(value, new Point(Math.Max(0, w - value.Width - 4), (h - value.Height) / 2));
        }

        /// <summary>A bipolar L / Center / R rotary pan knob: 270-degree track arc, 12 o'clock center tick, active pan arc, dial cap with needle, L/R end marks, and value readout.</summary>
        void RenderRotary(DrawingContext dc, double w, double h)
        {
            double r = Math.Clamp(Math.Min((h - 4) * 0.5, 11.5), 7.5, 11.5);
            FormattedText readout = string.IsNullOrEmpty(valueText) ? null : MakeText(DisplayValue(valueText, ValueUnit), 10.5, SessionPalette.Text, tabular: true);
            bool sideReadout = readout != null && w >= 84;
            double cx = sideReadout ? Math.Max(r + 14, Math.Min(w * 0.36, w - readout.Width - r - 16)) : w * 0.5;
            double cy = h * 0.5 + 1.0;

            const double Sweep = 1.5 * Math.PI; // 270 degrees
            static double AngleOf(double v) => -0.5 * Math.PI + (v - 0.5) * Sweep;

            DrawArc(dc, KnobTrackPen, cx, cy, r, AngleOf(0), AngleOf(1));
            if (Math.Abs(current - 0.5) > 0.005)
            {
                var activePen = new Pen(fill, 2.4, lineCap: PenLineCap.Round);
                if (current > 0.5) DrawArc(dc, activePen, cx, cy, r, AngleOf(0.5), AngleOf(current));
                else DrawArc(dc, activePen, cx, cy, r, AngleOf(current), AngleOf(0.5));
            }

            // 12 o'clock center detent tick ("C")
            bool centered = Math.Abs(current - 0.5) <= 0.01;
            dc.FillRectangle(centered ? fill : SessionPalette.DimText, new Rect(Math.Round(cx) - 0.5, Math.Max(0, cy - r - 4), 1.5, 3));

            // Inner rotary cap + pointer line
            double capR = Math.Max(4, r - 3.0);
            dc.DrawEllipse(StudioTokens.SurfacePanelBrush, CapPen, new Point(cx, cy), capR, capR);
            double ang = AngleOf(current);
            double cos = Math.Cos(ang), sin = Math.Sin(ang);
            dc.DrawLine(KnobNeedlePen,
                new Point(cx + cos * 1.5, cy + sin * 1.5),
                new Point(cx + cos * (capR - 1.0), cy + sin * (capR - 1.0)));

            // L and R markers flanking the dial
            var lMark = MakeText("L", 9.5, current < 0.48 ? SessionPalette.Text : SessionPalette.LabelText);
            var rMark = MakeText("R", 9.5, current > 0.52 ? SessionPalette.Text : SessionPalette.LabelText);
            dc.DrawText(lMark, new Point(Math.Max(1, cx - r - lMark.Width - 3.5), cy - lMark.Height * 0.4));
            dc.DrawText(rMark, new Point(Math.Min(w - rMark.Width - 1, cx + r + 3.5), cy - rMark.Height * 0.4));

            if (sideReadout)
                dc.DrawText(readout, new Point(Math.Max(cx + r + rMark.Width + 6, w - readout.Width - 3), (h - readout.Height) * 0.5));
        }

        static void DrawArc(DrawingContext dc, IPen pen, double cx, double cy, double r, double a0, double a1)
        {
            double span = a1 - a0;
            if (Math.Abs(span) < 1e-4) return;
            var p0 = new Point(cx + Math.Cos(a0) * r, cy + Math.Sin(a0) * r);
            var p1 = new Point(cx + Math.Cos(a1) * r, cy + Math.Sin(a1) * r);
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                ctx.BeginFigure(p0, isFilled: false);
                ctx.ArcTo(p1, new Size(r, r), 0, isLargeArc: Math.Abs(span) > Math.PI, SweepDirection.Clockwise);
                ctx.EndFigure(isClosed: false);
            }
            dc.DrawGeometry(null, pen, geo);
        }

        /// <summary>A slider with its ends named (the crossfader): the value on the top line, then the end names either side of a track with a cap.</summary>
        void RenderSlider(DrawingContext dc, double w, double h, (string Left, string Right) ends)
        {
            const double cap = 10;
            var left = MakeText(ends.Left, 11, SessionPalette.Text);
            var right = MakeText(ends.Right, 11, SessionPalette.Text);
            double lineH = Math.Min(h, 14);
            double trackY = h - lineH / 2;
            dc.DrawText(left, new Point(2, trackY - left.Height / 2));
            dc.DrawText(right, new Point(w - right.Width - 2, trackY - right.Height / 2));
            double x0 = 2 + left.Width + 6, x1 = w - right.Width - 8;
            double travel = Math.Max(1, x1 - x0 - cap);
            var track = new Rect(x0, trackY - 2, Math.Max(1, x1 - x0), 4);
            dc.DrawRectangle(SessionPalette.Groove, null, track, 2, 2);
            double cx = x0 + cap / 2 + current * travel;
            dc.FillRectangle(SessionPalette.DimText, new Rect(Math.Round(x0 + cap / 2 + 0.5 * travel), trackY - 5, 1, 10));
            dc.DrawRectangle(CapFill, CapPen, new Rect(cx - cap / 2 + 0.5, trackY - 7 + 0.5, cap - 1, 13), 2, 2);
            if (!string.IsNullOrEmpty(valueText) && h > lineH + 4)
            {
                var text = MakeText(valueText, 11, SessionPalette.Text, tabular: true);
                dc.DrawText(text, new Point((w - text.Width) / 2, 1));
            }
        }

        /// <summary>The fader cap's fill: the theme's secondary text (at least 3:1 on the mixer strip in both themes).</summary>
        internal static readonly IBrush CapFill = StudioTokens.TextSecondaryBrush;

        /// <summary>The cap's 1 pt edge, which keeps it apart from the strip (and from the groove it slides over).</summary>
        static readonly IPen CapPen = new Pen(StudioTokens.TextPrimaryBrush, 1);
        static readonly IPen KnobTrackPen = new Pen(SessionPalette.Groove, 2.2, lineCap: PenLineCap.Round);
        static readonly IPen KnobNeedlePen = new Pen(StudioTokens.TextPrimaryBrush, 1.7, lineCap: PenLineCap.Round);

        /// <summary>The line across the cap's middle: the strip's own colour, so it is dark on a light cap and light on a dark one.</summary>
        static readonly IBrush CapNotch = StudioTokens.SurfacePanelBrush;

        static readonly FontFeatureCollection Tabular = FontFeatureCollection.Parse("tnum");

        static FormattedText MakeText(string text, double size, IBrush brush, bool tabular = false)
        {
            var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface.Default, size, brush);
            if (tabular) ft.SetFontFeatures(Tabular);      // the digits are all as wide
            return ft;
        }
    }

    /// <summary>
    /// Stereo peak meter, vertical or sideways: green, yellow from -12 dB, red above 0 dB, with a peak hold (a thin line at the loudest
    /// level of the last second and a half, falling after).
    /// </summary>
    internal sealed class MeterBar : Control
    {
        static readonly double Yellow = SessionMixer.LevelOfDb(-12);
        static readonly double Red = SessionMixer.LevelOfDb(0);

        readonly bool sideways;
        double left, right, holdLeft, holdRight;

        public double Left => left;
        public double Right => right;

        /// <summary>The held peak of the louder channel, 0..1 on the meter's scale.</summary>
        public double Hold => Math.Max(holdLeft, holdRight);

        public MeterBar(bool sideways = false)
        {
            this.sideways = sideways;
            ToolTip.SetTip(this, "Peak, post-fader (−60 … +6 dB); the line is the held peak");
        }

        public void Set(double l, double r, double holdL = 0, double holdR = 0)
        {
            if (Math.Abs(l - left) < 0.002 && Math.Abs(r - right) < 0.002 && Math.Abs(holdL - holdLeft) < 0.004 && Math.Abs(holdR - holdRight) < 0.004) return;
            left = l;
            right = r;
            holdLeft = holdL;
            holdRight = holdR;
            InvalidateVisual();
        }

        public override void Render(DrawingContext dc)
        {
            double w = Bounds.Width, h = Bounds.Height;
            if (w <= 0 || h <= 0) return;
            if (sideways)
            {
                double bar = Math.Floor((h - 1) / 2);
                DrawAcross(dc, 0, bar, w, left, holdLeft);
                DrawAcross(dc, bar + 1, bar, w, right, holdRight);
                dc.FillRectangle(SessionPalette.DimText, new Rect(Math.Round(Red * w), 0, 1, h));
                return;
            }
            double across = Math.Floor((w - 1) / 2);
            Draw(dc, 0, across, h, left, holdLeft);
            Draw(dc, across + 1, across, h, right, holdRight);
            double zero = Math.Round((1 - Red) * h);
            dc.FillRectangle(SessionPalette.DimText, new Rect(0, zero, w, 1));
        }

        static void Draw(DrawingContext dc, double x, double width, double h, double level, double hold)
        {
            dc.FillRectangle(SessionPalette.Groove, new Rect(x, 0, width, h));
            if (level > 0)
            {
                Segment(dc, x, width, h, 0, Math.Min(level, Yellow), SessionPalette.MeterLow);
                if (level > Yellow) Segment(dc, x, width, h, Yellow, Math.Min(level, Red), SessionPalette.MeterMid);
                if (level > Red) Segment(dc, x, width, h, Red, level, SessionPalette.MeterHigh);
            }
            if (hold > level && hold > 0.01) dc.FillRectangle(SessionPalette.Text, new Rect(x, Math.Round((1 - hold) * h), width, 1));
        }

        static void Segment(DrawingContext dc, double x, double width, double h, double from, double to, IBrush brush) =>
            dc.FillRectangle(brush, new Rect(x, (1 - to) * h, width, Math.Max(0, (to - from) * h)));

        static void DrawAcross(DrawingContext dc, double y, double height, double w, double level, double hold)
        {
            dc.FillRectangle(SessionPalette.Groove, new Rect(0, y, w, height));
            if (level > 0)
            {
                dc.FillRectangle(SessionPalette.MeterLow, new Rect(0, y, Math.Min(level, Yellow) * w, height));
                if (level > Yellow) dc.FillRectangle(SessionPalette.MeterMid, new Rect(Yellow * w, y, (Math.Min(level, Red) - Yellow) * w, height));
                if (level > Red) dc.FillRectangle(SessionPalette.MeterHigh, new Rect(Red * w, y, (level - Red) * w, height));
            }
            if (hold > level && hold > 0.01) dc.FillRectangle(SessionPalette.Text, new Rect(Math.Round(hold * w), y, 1, height));
        }
    }
}
