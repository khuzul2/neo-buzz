// Fork (docs/specs/studio-mvp.md S3): a wire's amp control, after BuzzGUI.MachineView's AmpControl: a Volume
// knob and (for stereo inputs) a Pan knob, each with its caption and value, and the Insert and Disconnect
// buttons. It opens on the wire's arrow, sets the wire live while a knob turns, and when the pointer leaves it
// the change becomes one undo step.
// Fork (UX43, A-019): drawn in the kit's tokens: the panel surface and border, radius 6, flat knobs with a value arc,
// the values as the terms page writes them ("−7.2 dB"), and labelled buttons.

using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using BuzzGUI.Common;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Machines
{
    using Control = Avalonia.Controls.Control;

    internal sealed class AmpControl : Control
    {
        const double PanelWidth = 140, Corner = 6;
        const double MinAmp = 66;
        const int PanCenter = 0x4000, PanRight = 0x8000;
        const double SnapPixels = 8;

        /// <summary>Knob drag heights (AmpControl.xaml: the amp knob's DragHeight 128; Knob's default 100).</summary>
        const double AmpDragHeight = 128, PanDragHeight = 100;

        static readonly double MaxDb = Decibel.FromAmplitude((double)0xfffe / 0x4000);

        readonly ReBuzzCore core;
        IMachineConnection connection;
        int oldAmp, oldPan, newAmp, newPan;
        double ampValue, panValue;          // the knobs: 0..1, and -16384..16384

        enum Part { None, AmpKnob, PanKnob, Output, Insert, Disconnect }
        Part dragging, hovering;
        double dragStartY, dragStartValue;

        public AmpControl(ReBuzzCore core)
        {
            this.core = core;
            IsVisible = false;
            Width = PanelWidth;
            ClipToBounds = false;
        }

        /// <summary>The insert button's menu (an effect into the wire); set by MachineView.</summary>
        public Func<IMachineConnection, ContextMenu> InsertMenu { get; set; }

        /// <summary>The last From Output menu opened from the wire popup (tests).</summary>
        public ContextMenu OpenOutputMenu { get; private set; }

        public IMachineConnection Connection => IsVisible ? connection : null;

        bool HasPan => connection?.HasPan == true;
        bool HasMultipleOutputs => (connection?.Source?.OutputChannelCount ?? 0) > 1;

        // The layout: 1 px border, 5 px padding; knobs 24 px with their caption and value to the right; buttons 26 px high.
        Rect AmpKnob => new Rect(5, 5, 24, 24);
        Rect AmpLabel => new Rect(36, 3, PanelWidth - 36 - 5, 28);
        Rect PanKnob => new Rect(5, 41, 24, 24);
        Rect PanLabel => new Rect(36, 39, PanelWidth - 36 - 5, 28);
        double OutputTop => HasPan ? 73 : 37;
        double ButtonsTop => OutputTop + (HasMultipleOutputs ? ButtonHeight + 4 : 0);
        const double ButtonHeight = 26;
        double PanelHeight => ButtonsTop + ButtonHeight + 6;
        Rect OutputButton => new Rect(6, OutputTop, PanelWidth - 12, ButtonHeight);
        Rect InsertButton => new Rect(6, ButtonsTop, 52, ButtonHeight);
        Rect DisconnectButton => new Rect(60, ButtonsTop, PanelWidth - 60 - 6, ButtonHeight);

        /// <summary>
        /// Opens on a wire at a point (its parent's pixels), the amp knob under the pointer
        /// (AmpControl.Activate). With a left press it starts turning the amp knob.
        /// </summary>
        public void Show(IMachineConnection wire, Point at, PointerPressedEventArgs press)
        {
            if (wire != connection || !IsVisible)
            {
                if (IsVisible) Hide();
                connection = wire;
                Canvas.SetLeft(this, at.X - 16);
                Canvas.SetTop(this, at.Y - 16);
                Height = PanelHeight;
                newAmp = oldAmp = wire.Amp;
                ampValue = oldAmp <= 0 ? 0 : oldAmp >= 0xfffe ? 1 : Math.Min(1, (Decibel.FromAmplitude(oldAmp / (double)0x4000) + MinAmp) / (MinAmp + MaxDb));
                newPan = oldPan = wire.Pan;
                panValue = oldPan - PanCenter;
                hovering = Part.None;
                IsVisible = true;
                InvalidateVisual();
            }
            if (press != null)
            {
                BeginDrag(Part.AmpKnob, press.GetPosition(Parent as Visual ?? this).Y);
                press.Pointer.Capture(this);
            }
        }

        /// <summary>Closes and makes the change one undo step (AmpControl.Deactivate); or, without commit, just closes.</summary>
        public void Hide(bool commit = true)
        {
            if (!IsVisible) return;
            IsVisible = false;
            dragging = Part.None;
            var c = connection;
            connection = null;
            if (commit && c != null && (newAmp != oldAmp || newPan != oldPan))
                MachineEdits.SetWire(core, c, oldAmp, oldPan, newAmp, newPan);
        }

        void BeginDrag(Part knob, double y)
        {
            dragging = knob;
            dragStartY = y;
            dragStartValue = knob == Part.AmpKnob ? ampValue : panValue;
            if (knob == Part.PanKnob)
            {
                double snap = SnapPixels * 2 * PanCenter / PanDragHeight;
                if (dragStartValue < 0) dragStartValue -= snap;
                else if (dragStartValue > 0) dragStartValue += snap;
            }
        }

        /// <summary>Knob.g_MouseMove: up turns right; Control turns ten times finer; the pan knob sticks at the centre.</summary>
        void DragTo(double y, KeyModifiers mods)
        {
            double dy = dragStartY - y;
            if (mods.HasFlag(KeyModifiers.Control)) dy /= 10;
            if (dragging == Part.AmpKnob)
                SetAmp(Math.Clamp(dragStartValue + dy / AmpDragHeight, 0, 1));
            else if (dragging == Part.PanKnob)
            {
                double range = 2.0 * PanCenter;
                double v = dragStartValue + dy * range / PanDragHeight;
                double snap = SnapPixels * range / PanDragHeight;
                if ((v > 0 && v < snap) || (v < 0 && v > -snap)) v = 0;
                else if (v > 0) v -= snap;
                else if (v < 0) v += snap;
                SetPan(Math.Clamp(v, -PanCenter, PanCenter));
            }
        }

        void SetAmp(double v)
        {
            ampValue = v;
            newAmp = v == 0 ? 0 : (int)Math.Round(Decibel.ToAmplitude(v * (MinAmp + MaxDb) - MinAmp) * 0x4000);
            if (connection != null) core.SongCore.SetConnectionParameter(connection, 0, connection.Amp, newAmp);
            InvalidateVisual();
        }

        void SetPan(double v)
        {
            panValue = v;
            newPan = (int)Math.Round(v + PanCenter);
            if (connection != null) core.SongCore.SetConnectionParameter(connection, 1, connection.Pan, newPan);
            InvalidateVisual();
        }

        Part PartAt(Point p)
        {
            if (AmpKnob.Contains(p)) return Part.AmpKnob;
            if (HasPan && PanKnob.Contains(p)) return Part.PanKnob;
            if (HasMultipleOutputs && OutputButton.Contains(p)) return Part.Output;
            if (InsertButton.Contains(p)) return Part.Insert;
            if (DisconnectButton.Contains(p)) return Part.Disconnect;
            return Part.None;
        }

        public Rect OutputButtonRect => OutputButton;

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            e.Handled = true;
            var pt = e.GetCurrentPoint(this);
            var part = PartAt(pt.Position);
            var kind = pt.Properties.PointerUpdateKind;
            if (kind == PointerUpdateKind.MiddleButtonPressed)
            {
                Disconnect();
                return;
            }
            if (kind == PointerUpdateKind.RightButtonPressed)
            {
                // A right click resets a knob: 0 dB, centre.
                if (part == Part.AmpKnob) SetAmp(Math.Min(1, MinAmp / (MinAmp + MaxDb)));
                else if (part == Part.PanKnob) SetPan(0);
                return;
            }
            if (kind != PointerUpdateKind.LeftButtonPressed) return;
            switch (part)
            {
                case Part.AmpKnob:
                case Part.PanKnob:
                    BeginDrag(part, e.GetPosition(Parent as Visual ?? this).Y);
                    e.Pointer.Capture(this);
                    break;
                case Part.Output:
                    var outWire = connection;
                    var outMenu = MachineMenus.ForWireOutput(core, outWire);
                    OpenOutputMenu = outMenu;
                    Hide();
                    if (Parent is Control outParent) outMenu.Open(outParent);
                    break;
                case Part.Insert:
                    var wire = connection;
                    var menu = InsertMenu?.Invoke(wire);
                    Hide();
                    if (menu != null && Parent is Control parent) menu.Open(parent);
                    break;
                case Part.Disconnect:
                    Disconnect();
                    break;
            }
        }

        void Disconnect()
        {
            var c = connection;
            // The disconnect is the undo step: the wire goes as it was before the knobs turned, so undo brings that back.
            if (c != null && (newAmp != oldAmp || newPan != oldPan))
            {
                core.SongCore.SetConnectionParameter(c, 0, newAmp, oldAmp);
                core.SongCore.SetConnectionParameter(c, 1, newPan, oldPan);
            }
            Hide(commit: false);
            if (c != null) MachineEdits.Disconnect(core, c);
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (dragging != Part.None)
            {
                DragTo(e.GetPosition(Parent as Visual ?? this).Y, e.KeyModifiers);
                return;
            }
            var p = e.GetPosition(this);
            if (!new Rect(Bounds.Size).Contains(p))
            {
                Hide();
                return;
            }
            var part = PartAt(p);
            if (part != hovering)
            {
                hovering = part;
                InvalidateVisual();
            }
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (dragging == Part.None) return;
            dragging = Part.None;
            e.Pointer.Capture(null);
            e.Handled = true;
            if (!new Rect(Bounds.Size).Contains(e.GetPosition(this))) Hide();
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            if (dragging == Part.None) Hide();
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            // Knob.OnMouseWheel: 1/78 of the range a notch, an eighth of that with Control.
            double step = e.Delta.Y * (e.KeyModifiers.HasFlag(KeyModifiers.Control) ? 1 / (8 * 78.0) : 1 / 78.0);
            var part = PartAt(e.GetPosition(this));
            if (part == Part.AmpKnob) SetAmp(Math.Clamp(ampValue + step, 0, 1));
            else if (part == Part.PanKnob) SetPan(Math.Clamp(panValue + step * 2 * PanCenter, -PanCenter, PanCenter));
            e.Handled = true;
        }

        /// <summary>The wire's volume as the panel shows it, written as docs/specs/terms.md has it: "−7.2 dB", "−∞ dB".</summary>
        public string VolumeText => NeoBuzz.Dsp.ValueFormat.Db(newAmp > 0 ? Decibel.FromAmplitude(newAmp * (1.0 / 0x4000)) : double.NegativeInfinity, 1, signed: false);

        /// <summary>The wire's pan as the panel shows it: "Center", "Left", "Right", or "L 44%" and "R 44%".</summary>
        public string PanText
        {
            get
            {
                int v = newPan;
                if (v == PanCenter) return "Center";
                if (v <= 0) return "Left";
                if (v >= PanRight) return "Right";
                return v < PanCenter
                    ? "L " + NeoBuzz.Dsp.ValueFormat.Percent((PanCenter - v) * (100.0 / PanCenter))
                    : "R " + NeoBuzz.Dsp.ValueFormat.Percent((v - PanCenter) * (100.0 / PanCenter));
            }
        }

        #region Drawing

        static readonly Typeface Face = new Typeface(StudioTokens.UiFont);
        static readonly Typeface BoldFace = new Typeface(StudioTokens.UiFont, FontStyle.Normal, FontWeight.SemiBold);

        public override void Render(DrawingContext ctx)
        {
            if (connection == null) return;
            // The panel surface of the kit, opaque (it was translucent over the box behind it), radius 6, a 1 px border.
            ctx.DrawRectangle(StudioTokens.SurfacePanelBrush, new Pen(StudioTokens.SurfaceBorderBrush, 1), new Rect(Bounds.Size).Deflate(0.5), Corner, Corner);
            DrawKnob(ctx, AmpKnob, ampValue, 0, hovering == Part.AmpKnob || dragging == Part.AmpKnob);
            DrawValue(ctx, AmpLabel, "Volume", VolumeText);
            if (HasPan)
            {
                DrawKnob(ctx, PanKnob, (panValue + PanCenter) / (2.0 * PanCenter), 0.5, hovering == Part.PanKnob || dragging == Part.PanKnob);
                DrawValue(ctx, PanLabel, "Pan", PanText);
            }
            if (HasMultipleOutputs)
                DrawButton(ctx, OutputButton, "From: " + MachineMenus.OutputLabel(connection.Source, Math.Clamp(connection.SourceChannel, 0, connection.Source.OutputChannelCount - 1)) + " ▾", hovering == Part.Output);
            DrawButton(ctx, InsertButton, "Insert", hovering == Part.Insert);
            DrawButton(ctx, DisconnectButton, "Disconnect", hovering == Part.Disconnect);
        }

        /// <summary>A flat knob: a disc, a track over ±135°, the value as an arc from <paramref name="from"/> (0 left, 0.5 the middle) and a pointer.</summary>
        static void DrawKnob(DrawingContext ctx, Rect r, double normalized, double from, bool hot)
        {
            var c = r.Center;
            double radius = r.Width / 2 - 1;
            ctx.DrawEllipse(StudioTokens.SurfaceControlBrush, null, c, radius, radius);
            double track = radius - 2;
            Arc(ctx, new Pen(StudioTokens.ControlTrackBrush, 2.5, lineCap: PenLineCap.Round), c, track, -135, 135);
            double a0 = from * 270 - 135, a1 = normalized * 270 - 135;
            if (Math.Abs(a1 - a0) > 0.5)
                Arc(ctx, new Pen(StudioTokens.AccentBrush, 2.5, lineCap: PenLineCap.Round), c, track, Math.Min(a0, a1), Math.Max(a0, a1));
            double angle = a1 * Math.PI / 180;
            var tip = new Point(c.X + Math.Sin(angle) * (radius - 1), c.Y - Math.Cos(angle) * (radius - 1));
            ctx.DrawLine(new Pen(hot ? StudioTokens.AccentBrush : StudioTokens.TextPrimaryBrush, 2, lineCap: PenLineCap.Round), c, tip);
        }

        /// <summary>An arc of a circle from one angle to another (degrees clockwise from twelve o'clock).</summary>
        static void Arc(DrawingContext ctx, IPen pen, Point c, double radius, double from, double to)
        {
            Point At(double deg) => new Point(c.X + Math.Sin(deg * Math.PI / 180) * radius, c.Y - Math.Cos(deg * Math.PI / 180) * radius);
            var g = new StreamGeometry();
            using (var s = g.Open())
            {
                s.BeginFigure(At(from), false);
                s.ArcTo(At(to), new Size(radius, radius), 0, to - from > 180, SweepDirection.Clockwise);
                s.EndFigure(false);
            }
            ctx.DrawGeometry(null, pen, g);
        }

        /// <summary>A knob's caption over its value, to the right of it.</summary>
        static void DrawValue(DrawingContext ctx, Rect r, string caption, string value)
        {
            var cap = new FormattedText(caption, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, StudioTokens.FontCaption, StudioTokens.TextSecondaryBrush);
            var val = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, BoldFace, StudioTokens.FontBody, StudioTokens.TextPrimaryBrush) { MaxTextWidth = r.Width, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            double top = r.Y + (r.Height - cap.Height - val.Height) / 2;
            ctx.DrawText(cap, new Point(r.X, top));
            ctx.DrawText(val, new Point(r.X, top + cap.Height));
        }

        /// <summary>A flat labelled button: the control surface, the accent edge while the pointer is on it.</summary>
        static void DrawButton(DrawingContext ctx, Rect r, string label, bool hot)
        {
            ctx.DrawRectangle(StudioTokens.SurfaceControlBrush, new Pen(hot ? StudioTokens.AccentBrush : StudioTokens.SurfaceBorderBrush, 1), r.Deflate(0.5), 4, 4);
            var ft = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, StudioTokens.FontBody, StudioTokens.TextPrimaryBrush);
            ctx.DrawText(ft, new Point(r.X + (r.Width - ft.Width) / 2, r.Y + (r.Height - ft.Height) / 2));
        }

        #endregion
    }
}
