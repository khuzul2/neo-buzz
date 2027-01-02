// Fork (docs/specs/ux-overhaul.md P3b2, decisions 45-48): what the docked piano roll has around its grid: the bar and beat ruler
// above it (the song's bar length at the clip, the song's ticks a beat), the loop brace on that ruler (the song's own loop,
// dragged), the playhead's line, and the velocity lane below. All three follow the roll's horizontal scroll and zoom: they ask the
// roll where a time is (PianoRoll.X) and are given the scroll offset.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ReBuzz.Core.Notes;
using ReBuzz.Core.Session;
using ReBuzz.Studio.Shell.Design;
using ReBuzz.Studio.Views.Session;

namespace ReBuzz.Studio.Views.Detail
{
    using Control = Avalonia.Controls.Control;

    internal enum RulerMark { Bar, Beat }

    /// <summary>One line of the ruler: a tick of the clip, a bar's start or a beat, and the text on it ("" when there is no room).</summary>
    internal readonly record struct RulerLine(int Tick, RulerMark Kind, string Label);

    /// <summary>
    /// Dual-lane clip ruler over the Piano Roll (Option 6A):
    /// upper 18 px lane = draggable Clip Loop Brace (resize, slide, draw, double-click to toggle Loop);
    /// lower 18 px lane = bar/beat numbers + draggable Start (▶), End (◀), and right-edge Clip Length boundary.
    /// </summary>
    internal sealed class RollRuler : Control
    {
        public const double BarHeight = 36;
        public const double LoopLaneHeight = 18;
        internal const double HandleWidth = 8;
        const double EdgeGrab = 8;

        readonly PianoRoll roll;
        enum Gesture { None, Seek, LoopDraw, LoopStart, LoopEnd, LoopMove, ClipStart, ClipEnd, ClipLength }
        Gesture gesture;
        int anchorTick, dragSpan;
        int previewStart = -1, previewEnd = -1, previewClipStart = -1, previewLength = -1;
        double pressX;
        bool moved;
        string shownTip;

        public RollRuler(PianoRoll roll)
        {
            this.roll = roll;
            Height = BarHeight;
            ClipToBounds = true;
            Focusable = false;
            Cursor = new Cursor(StandardCursorType.Hand);
            Avalonia.Automation.AutomationProperties.SetName(this, "Ruler");
        }

        /// <summary>The horizontal scroll of the roll's viewer.</summary>
        public double OffsetX { get; set; }

        /// <summary>The bar's length in ticks.</summary>
        public int BarTicks { get; set; } = 16;

        public int Tpb { get; set; } = 4;

        /// <summary>The clip's length in ticks.</summary>
        public int LengthTicks { get; set; }

        /// <summary>The clip's Start marker in ticks (▶).</summary>
        public int ClipStartTick { get; set; }

        /// <summary>The clip's loop start in ticks, or -1 when none.</summary>
        public int LoopStartTick { get; set; } = -1;

        /// <summary>The clip's loop end (or clip end when LoopOn is false) in ticks.</summary>
        public int LoopEndTick { get; set; } = -1;

        /// <summary>Whether the clip's own Loop flag is active (brace lit in accent).</summary>
        public bool LoopOn { get; set; }

        /// <summary>Whether the ruler can edit clip loop/markers (true whenever a clip is loaded).</summary>
        public bool CanSetLoop { get; set; }

        /// <summary>The playhead in clip time (1/240 tick), or -1.</summary>
        public int Playhead { get; set; } = -1;

        /// <summary>Raised when a loop brace drag finishes: (startTick, endTick, enableLoop).</summary>
        public event Action<int, int, bool> LoopSet;

        /// <summary>Raised when double-clicking the loop brace toggles clip Loop.</summary>
        public event Action<bool> LoopToggled;

        /// <summary>Raised when dragging the Start (▶) marker finishes.</summary>
        public event Action<int> StartSet;

        /// <summary>Raised when dragging the End (◀) marker finishes.</summary>
        public event Action<int> EndSet;

        /// <summary>Raised when dragging the right-edge Clip Length boundary finishes.</summary>
        public event Action<int> LengthSet;

        // ------------------------------------------------------------------ marks (pure: tests call it)

        /// <summary>
        /// The ruler's lines between two ticks: a bar every <paramref name="barTicks"/>, beats every <paramref name="tpb"/> inside it
        /// (from the bar's start, so a bar that isn't a whole number of beats still starts on its line). Bar numbers go on the bar
        /// lines, thinned to leave 44 px a label; a beat's "bar.beat" only when its beats are 40 px or more apart.
        /// </summary>
        internal static List<RulerLine> Lines(int firstTick, int lastTick, int tpb, int barTicks, double tickWidth)
        {
            var list = new List<RulerLine>();
            tpb = Math.Max(1, tpb);
            barTicks = Math.Max(1, barTicks);
            double barPx = barTicks * tickWidth, beatPx = tpb * tickWidth;
            int every = Math.Max(1, (int)Math.Ceiling(44 / Math.Max(0.1, barPx)));
            int firstBar = Math.Max(0, firstTick / barTicks);
            for (int bar = firstBar; (long)bar * barTicks <= lastTick; bar++)
            {
                int start = bar * barTicks;
                list.Add(new RulerLine(start, RulerMark.Bar, bar % every == 0 ? (bar + 1).ToString(CultureInfo.InvariantCulture) : ""));
                if (beatPx < 6) continue;
                for (int beat = 1; start + beat * tpb < start + barTicks && start + beat * tpb <= lastTick; beat++)
                    list.Add(new RulerLine(start + beat * tpb, RulerMark.Beat,
                        beatPx >= 40 ? $"{bar + 1}.{beat + 1}" : ""));
            }
            return list;
        }

        // ------------------------------------------------------------------ drawing

        static readonly IPen BarPen = new Pen(StudioTokens.TextSecondaryBrush, 1);
        static readonly IPen BeatPen = new Pen(StudioTokens.SurfaceBorderBrush, 1);
        static readonly IPen EdgePen = new Pen(StudioTokens.SurfaceBorderBrush, 1);
        static readonly IPen AccentPen = new Pen(StudioTokens.AccentBrush, 1);

        public override void Render(DrawingContext dc)
        {
            double w = Bounds.Width, h = Bounds.Height;
            double lh = LoopLaneHeight;
            dc.FillRectangle(StudioTokens.SurfacePanelBrush, new Rect(0, 0, w, h));
            using (dc.PushOpacity(0.35))
                dc.FillRectangle(StudioTokens.SurfaceViewBrush, new Rect(roll.KeyColumn, 0, Math.Max(0, w - roll.KeyColumn), lh));
            dc.DrawLine(EdgePen, new Point(roll.KeyColumn, lh - 0.5), new Point(w, lh - 0.5));
            dc.DrawLine(EdgePen, new Point(0, h - 0.5), new Point(w, h - 0.5));

            int effectiveLen = gesture == Gesture.ClipLength && previewLength > 0 ? previewLength : Math.Max(1, LengthTicks);
            double tw = Math.Max(0.1, roll.TickWidth);
            int first = Math.Max(0, (int)Math.Floor(OffsetX / tw) - 1);
            int last = Math.Max(effectiveLen, (int)Math.Ceiling((OffsetX + w) / tw) + 1);

            // Bar & beat lines + labels in the lower 18 px lane.
            foreach (var line in Lines(first, last, Tpb, BarTicks, tw))
            {
                double x = Math.Round(roll.X(line.Tick * ClipNotes.TimeBase) - OffsetX) + 0.5;
                if (x < roll.KeyColumn || x > w) continue;
                bool bar = line.Kind == RulerMark.Bar;
                bool pastClip = line.Tick > effectiveLen;
                using (dc.PushOpacity(pastClip ? 0.45 : 1.0))
                {
                    if (bar)
                    {
                        using (dc.PushOpacity(0.35))
                            dc.DrawLine(BeatPen, new Point(x, 0), new Point(x, lh - 1));
                    }
                    dc.DrawLine(bar ? BarPen : BeatPen, new Point(x, bar ? lh + 1 : lh + 7), new Point(x, h - 1));
                    if (line.Label.Length > 0)
                    {
                        var text = new FormattedText(line.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default,
                            bar ? StudioTokens.FontCaption : 10, bar ? StudioTokens.TextPrimaryBrush : StudioTokens.TextSecondaryBrush);
                        dc.DrawText(text, new Point(x + 3, lh + 2));
                    }
                }
            }

            // Upper 18 px lane: Clip Loop Brace (#371: always-visible 8×18 grab handles, quiet when loop is off).
            bool loopDragging = gesture is Gesture.LoopDraw or Gesture.LoopStart or Gesture.LoopEnd or Gesture.LoopMove;
            int ls = loopDragging && moved ? previewStart : LoopStartTick;
            int le = loopDragging && moved ? previewEnd : LoopEndTick;
            if (CanSetLoop && ls >= 0 && le > ls)
            {
                double x0 = XOfTick(ls), x1 = XOfTick(le);
                double draw0 = Math.Max(roll.KeyColumn, x0), draw1 = Math.Min(w, x1);
                if (draw1 > draw0)
                {
                    bool activeLoop = LoopOn || (loopDragging && moved);
                    var brace = new Rect(draw0, 0, Math.Max(HandleWidth, draw1 - draw0), lh);
                    IBrush edgeBrush = activeLoop ? StudioTokens.AccentBrush : StudioTokens.TextSecondaryBrush;
                    using (dc.PushOpacity(activeLoop ? 0.28 : 0.14))
                        dc.FillRectangle(edgeBrush, brace);
                    using (dc.PushOpacity(activeLoop ? 1.0 : 0.65))
                    {
                        dc.FillRectangle(edgeBrush, new Rect(brace.X, 0, brace.Width, 2));
                        dc.DrawRectangle(null, activeLoop ? AccentPen : EdgePen, brace.Deflate(0.5));
                        double capW = Math.Min(HandleWidth, Math.Max(4, brace.Width * 0.45));
                        if (x0 >= roll.KeyColumn - HandleWidth)
                            dc.FillRectangle(edgeBrush, new Rect(brace.X, 0, capW, lh));
                        if (x1 <= w + HandleWidth)
                            dc.FillRectangle(edgeBrush, new Rect(brace.Right - capW, 0, capW, lh));
                    }
                }
            }

            // Lower 18 px lane: Start handle (▶), End handle (◀ when distinct from length), and Clip Length right-edge handle.
            // #371: Each handle is at least 8×18 and drawn all the time, quiet when loop is off.
            int startTick = gesture == Gesture.ClipStart && previewClipStart >= 0 ? previewClipStart : ClipStartTick;
            double startX = XOfTick(startTick);
            if (CanSetLoop && startX >= roll.KeyColumn - 2 && startX <= w + HandleWidth)
            {
                bool active = LoopOn || gesture == Gesture.ClipStart;
                var startBrush = active ? StudioTokens.AccentBrush : StudioTokens.TextSecondaryBrush;
                using (dc.PushOpacity(active ? 1.0 : 0.65))
                {
                    double sx = Math.Max(roll.KeyColumn, startX);
                    dc.FillRectangle(startBrush, new Rect(sx, lh, 2, h - lh));
                    DrawFlag(dc, sx, lh + 1, pointingRight: true, startBrush);
                }
            }

            int endTick = gesture == Gesture.ClipEnd && previewEnd > 0 ? previewEnd : (LoopEndTick > 0 ? LoopEndTick : effectiveLen);
            if (CanSetLoop && endTick > 0 && endTick < effectiveLen)
            {
                double endX = XOfTick(endTick);
                if (endX >= roll.KeyColumn - HandleWidth && endX <= w + 2)
                {
                    bool active = LoopOn || gesture == Gesture.ClipEnd;
                    var endBrush = active ? StudioTokens.AccentBrush : StudioTokens.TextSecondaryBrush;
                    using (dc.PushOpacity(active ? 1.0 : 0.65))
                    {
                        dc.FillRectangle(endBrush, new Rect(endX - 2, lh, 2, h - lh));
                        DrawFlag(dc, endX, lh + 1, pointingRight: false, endBrush);
                    }
                }
            }

            // Clip Length right-edge handle at effectiveLen: always drawn and draggable whether looping or not.
            double lenX = XOfTick(effectiveLen);
            if (CanSetLoop && lenX >= roll.KeyColumn - 2 && lenX <= w + HandleWidth)
            {
                double rx = Math.Round(lenX);
                bool active = gesture == Gesture.ClipLength;
                var handleBrush = active ? StudioTokens.AccentBrush : StudioTokens.TextSecondaryBrush;
                using (dc.PushOpacity(active || LoopOn ? 1.0 : 0.7))
                {
                    dc.FillRectangle(handleBrush, new Rect(rx - 1, lh, 3, h - lh));
                    DrawFlag(dc, rx, lh + 1, pointingRight: false, handleBrush);
                }
            }

            // Playhead triangle on the lower lane.
            if (Playhead >= 0)
            {
                double x = roll.X(Playhead) - OffsetX;
                if (x >= roll.KeyColumn && x <= w)
                {
                    var tri = new StreamGeometry();
                    using (var g = tri.Open())
                    {
                        g.BeginFigure(new Point(x - 4, lh), true);
                        g.LineTo(new Point(x + 4, lh));
                        g.LineTo(new Point(x, lh + 6));
                        g.EndFigure(true);
                    }
                    dc.DrawGeometry(StudioTokens.PlayBrush, null, tri);
                }
            }

            // Key-column gutter corner.
            dc.FillRectangle(StudioTokens.SurfacePanelBrush, new Rect(0, 0, roll.KeyColumn, h - 1));
            dc.DrawLine(EdgePen, new Point(roll.KeyColumn - 0.5, 0), new Point(roll.KeyColumn - 0.5, h));
            var loopLabel = new FormattedText("Loop", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10, StudioTokens.TextSecondaryBrush);
            dc.DrawText(loopLabel, new Point(6, 3));
            var barLabel = new FormattedText("Bar", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 10, StudioTokens.TextSecondaryBrush);
            dc.DrawText(barLabel, new Point(6, lh + 3));
        }

        static void DrawFlag(DrawingContext dc, double x, double top, bool pointingRight, IBrush brush)
        {
            var tri = new StreamGeometry();
            using (var g = tri.Open())
            {
                if (pointingRight)
                {
                    g.BeginFigure(new Point(x, top), true);
                    g.LineTo(new Point(x + 8, top + 5));
                    g.LineTo(new Point(x, top + 10));
                }
                else
                {
                    g.BeginFigure(new Point(x, top), true);
                    g.LineTo(new Point(x - 8, top + 5));
                    g.LineTo(new Point(x, top + 10));
                }
                g.EndFigure(true);
            }
            dc.DrawGeometry(brush, null, tri);
        }

        // ------------------------------------------------------------------ pointer interaction

        // #371: Snap to the roll's active grid in ticks; Shift or Alt frees to 1 tick.
        int GridTicks() => roll.Grid <= 1 ? 1 : Math.Max(1, (int)Math.Round(roll.Grid / (double)ClipNotes.TimeBase));

        int TickAt(double x, KeyModifiers mods, bool allowBeyondLength = false)
        {
            double tick = (x + OffsetX - roll.KeyColumn) / Math.Max(0.1, roll.TickWidth);
            bool free = mods.HasFlag(KeyModifiers.Shift) || mods.HasFlag(KeyModifiers.Alt);
            int step = free ? 1 : GridTicks();
            int snapped = (int)Math.Round(tick / step) * step;
            int max = allowBeyondLength ? ClipBoxEdits.MaxLengthTicks : Math.Max(1, LengthTicks);
            return Math.Clamp(snapped, allowBeyondLength ? Math.Max(1, step) : 0, max);
        }

        internal double XOfTick(int tick) => roll.X(tick * ClipNotes.TimeBase) - OffsetX;

        internal string CurrentTooltip => shownTip;

        internal string GestureNameAt(Point p) => HitTest(p).ToString();

        /// <summary>Hit-test rectangle of each handle (at least 8×18) for tests.</summary>
        internal Rect HandleRect(string kind)
        {
            double h = LoopLaneHeight;
            return kind switch
            {
                "LoopStart" => new Rect(XOfTick(Math.Max(0, LoopStartTick)) - 2, 0, HandleWidth + 4, h),
                "LoopEnd" => new Rect(XOfTick(LoopEndTick > 0 ? LoopEndTick : Math.Max(1, LengthTicks)) - HandleWidth - 2, 0, HandleWidth + 4, h),
                "ClipStart" => new Rect(XOfTick(ClipStartTick) - 2, h, HandleWidth + 4, h),
                "ClipEnd" => new Rect(XOfTick(LoopEndTick > 0 ? LoopEndTick : Math.Max(1, LengthTicks)) - HandleWidth - 2, h, HandleWidth + 4, h),
                "ClipLength" => new Rect(XOfTick(Math.Max(1, LengthTicks)) - EdgeGrab, h, EdgeGrab * 2, h),
                _ => default,
            };
        }

        Gesture HitTest(Point p)
        {
            if (p.X < roll.KeyColumn || !CanSetLoop) return Gesture.Seek;
            if (p.Y < LoopLaneHeight)
            {
                if (LoopStartTick >= 0 && LoopEndTick > LoopStartTick)
                {
                    double x0 = XOfTick(LoopStartTick), x1 = XOfTick(LoopEndTick);
                    double mid = (x0 + x1) * 0.5;
                    if (p.X >= x0 - 2 && p.X <= x0 + HandleWidth + 2 && p.X <= mid) return Gesture.LoopStart;
                    if (p.X >= x1 - HandleWidth - 2 && p.X <= x1 + 2 && p.X >= mid) return Gesture.LoopEnd;
                    if (p.X > x0 && p.X < x1) return Gesture.LoopMove;
                }
                return Gesture.LoopDraw;
            }
            // Lower lane: Start handle (▶), Clip Length right edge, End handle (◀ when distinct), or Seek/insert cursor.
            double sx = XOfTick(ClipStartTick);
            if (p.X >= sx - 2 && p.X <= sx + HandleWidth + 2) return Gesture.ClipStart;
            double lenX = XOfTick(Math.Max(1, LengthTicks));
            if (Math.Abs(p.X - lenX) <= EdgeGrab) return Gesture.ClipLength;
            if (LoopEndTick > 0 && LoopEndTick < LengthTicks)
            {
                double ex = XOfTick(LoopEndTick);
                if (p.X >= ex - HandleWidth - 2 && p.X <= ex + 2) return Gesture.ClipEnd;
            }
            return Gesture.Seek;
        }

        void UpdateHover(Point p)
        {
            var hit = HitTest(p);
            Cursor = hit switch
            {
                Gesture.LoopStart or Gesture.LoopEnd or Gesture.ClipStart or Gesture.ClipEnd or Gesture.ClipLength => new Cursor(StandardCursorType.SizeWestEast),
                Gesture.LoopMove => new Cursor(StandardCursorType.SizeAll),
                Gesture.LoopDraw => new Cursor(StandardCursorType.Cross),
                _ => new Cursor(StandardCursorType.Hand),
            };
            string tip = hit switch
            {
                Gesture.LoopStart => "Clip Loop Start: drag left or right to resize · Shift: free · Double-click: toggle Loop",
                Gesture.LoopEnd => "Clip Loop End: drag left or right to resize · Shift: free · Double-click: toggle Loop",
                Gesture.LoopMove => "Clip Loop Brace: drag left or right to slide · Double-click: toggle Loop · Shift: free",
                Gesture.LoopDraw => "Clip Loop Lane: drag to draw a loop range · Shift: free",
                Gesture.ClipStart => "Clip Start (▶): drag left or right to set where playback begins · Shift: free",
                Gesture.ClipEnd => "Clip End (◀): drag left or right to set where playback ends · Shift: free",
                Gesture.ClipLength => "Clip Length: drag left or right to change clip length · Shift: free",
                _ => "Click to set insert cursor · Drag handles on the ruler to edit clip loop and length",
            };
            if (tip != shownTip)
            {
                shownTip = tip;
                ToolTip.SetTip(this, tip);
            }
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            var p = e.GetPosition(this);
            if (p.X < roll.KeyColumn) return;

            var hit = HitTest(p);
            if (e.ClickCount == 2 && hit is Gesture.LoopStart or Gesture.LoopEnd or Gesture.LoopMove && CanSetLoop)
            {
                LoopToggled?.Invoke(!LoopOn);
                e.Handled = true;
                return;
            }

            moved = false;
            pressX = p.X;
            gesture = hit;
            int tick = TickAt(p.X, e.KeyModifiers);
            previewStart = LoopStartTick >= 0 ? LoopStartTick : 0;
            previewEnd = LoopEndTick > 0 ? LoopEndTick : Math.Max(1, LengthTicks);
            previewClipStart = ClipStartTick;
            previewLength = Math.Max(1, LengthTicks);

            switch (hit)
            {
                case Gesture.LoopStart:
                    anchorTick = previewEnd;
                    break;
                case Gesture.LoopEnd:
                    anchorTick = previewStart;
                    break;
                case Gesture.LoopMove:
                    dragSpan = Math.Max(1, previewEnd - previewStart);
                    anchorTick = (int)Math.Round((p.X + OffsetX - roll.KeyColumn) / Math.Max(0.1, roll.TickWidth)) - previewStart;
                    break;
                case Gesture.LoopDraw:
                    anchorTick = tick;
                    previewStart = tick;
                    previewEnd = tick;
                    break;
                case Gesture.ClipStart:
                    anchorTick = ClipStartTick;
                    break;
                case Gesture.ClipEnd:
                    anchorTick = previewEnd;
                    break;
                case Gesture.ClipLength:
                    anchorTick = LengthTicks;
                    break;
                default:
                    anchorTick = tick;
                    break;
            }
            e.Pointer.Capture(this);
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var p = e.GetPosition(this);
            if (gesture == Gesture.None)
            {
                UpdateHover(p);
                return;
            }
            var mods = e.KeyModifiers;
            bool free = mods.HasFlag(KeyModifiers.Shift) || mods.HasFlag(KeyModifiers.Alt);
            int step = free ? 1 : GridTicks();

            if (!moved && Math.Abs(p.X - pressX) < 3) return;
            moved = true;

            switch (gesture)
            {
                case Gesture.LoopStart:
                    {
                        int t = TickAt(p.X, mods);
                        previewStart = Math.Clamp(t, 0, Math.Max(0, anchorTick - Math.Min(step, anchorTick)));
                        previewEnd = anchorTick;
                        break;
                    }
                case Gesture.LoopEnd:
                    {
                        int t = TickAt(p.X, mods);
                        previewStart = anchorTick;
                        previewEnd = Math.Clamp(t, Math.Min(LengthTicks, anchorTick + step), Math.Max(1, LengthTicks));
                        break;
                    }
                case Gesture.LoopMove:
                    {
                        double raw = (p.X + OffsetX - roll.KeyColumn) / Math.Max(0.1, roll.TickWidth) - anchorTick;
                        int snapped = (int)Math.Round(raw / step) * step;
                        int maxStart = Math.Max(0, LengthTicks - dragSpan);
                        previewStart = Math.Clamp(snapped, 0, maxStart);
                        previewEnd = Math.Min(LengthTicks, previewStart + dragSpan);
                        break;
                    }
                case Gesture.LoopDraw:
                    {
                        int t = TickAt(p.X, mods);
                        int a = Math.Min(anchorTick, t), b = Math.Max(anchorTick, t);
                        previewStart = Math.Clamp(a, 0, Math.Max(0, LengthTicks - 1));
                        previewEnd = Math.Clamp(Math.Max(previewStart + step, b), previewStart + 1, Math.Max(1, LengthTicks));
                        break;
                    }
                case Gesture.ClipStart:
                    {
                        int t = TickAt(p.X, mods);
                        previewClipStart = Math.Clamp(t, 0, Math.Max(0, LengthTicks - 1));
                        break;
                    }
                case Gesture.ClipEnd:
                    {
                        int t = TickAt(p.X, mods);
                        previewEnd = Math.Clamp(t, 1, Math.Max(1, LengthTicks));
                        break;
                    }
                case Gesture.ClipLength:
                    {
                        previewLength = TickAt(p.X, mods, allowBeyondLength: true);
                        break;
                    }
            }
            InvalidateVisual();
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            Finish(commit: true);
            e.Handled = true;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            Finish(commit: false);
        }

        void Finish(bool commit)
        {
            if (gesture == Gesture.None) return;
            var was = gesture;
            gesture = Gesture.None;
            if (commit && moved && CanSetLoop)
            {
                switch (was)
                {
                    case Gesture.LoopStart:
                    case Gesture.LoopEnd:
                    case Gesture.LoopMove:
                        if (previewEnd > previewStart && previewStart >= 0)
                            LoopSet?.Invoke(previewStart, previewEnd, false);
                        break;
                    case Gesture.LoopDraw:
                        if (previewEnd > previewStart && previewStart >= 0)
                            LoopSet?.Invoke(previewStart, previewEnd, true);
                        break;
                    case Gesture.ClipStart:
                        if (previewClipStart >= 0) StartSet?.Invoke(previewClipStart);
                        break;
                    case Gesture.ClipEnd:
                        if (previewEnd > 0) EndSet?.Invoke(previewEnd);
                        break;
                    case Gesture.ClipLength:
                        if (previewLength > 0 && previewLength != LengthTicks) LengthSet?.Invoke(previewLength);
                        break;
                }
            }
            else if (commit && !moved && was is Gesture.Seek or Gesture.ClipStart)
            {
                roll.InsertTime = Math.Min(anchorTick * ClipNotes.TimeBase, Math.Max(0, roll.Source.Length - 1));
            }
            InvalidateVisual();
        }
    }

    /// <summary>The playhead's line over the roll: 2 pt in the play colour with a dark edge (ux-overhaul.md: playheads are 2 pt, ≥3:1).</summary>
    internal sealed class PlayheadLine : Control
    {
        static readonly IPen Edge = new ImmutablePen(Colors.Black.ToUInt32(), 4);
        static readonly IPen Line = new Pen(StudioTokens.PlayBrush, 2);

        public PlayheadLine()
        {
            IsHitTestVisible = false;
        }

        /// <summary>The line's x in this control, or a negative number for none.</summary>
        public double LineX { get; set; } = -1;

        /// <summary>The left of the grid (the roll's key column, which a machine that names its keys widens); the line isn't drawn left of it.</summary>
        public double Left { get; set; } = PianoRoll.KeysWidth;

        public override void Render(DrawingContext dc)
        {
            if (LineX < Left || LineX > Bounds.Width) return;
            dc.DrawLine(Edge, new Point(LineX, 0), new Point(LineX, Bounds.Height));
            dc.DrawLine(Line, new Point(LineX, 0), new Point(LineX, Bounds.Height));
        }
    }

    /// <summary>The velocity lane under the roll: a bar a note, dragged to set the velocity (one undo step a drag).</summary>
    internal sealed class VelocityLane : Control
    {
        public const double LaneHeight = 72;
        const double Pad = 6;
        const double Grab = 4;
        const double DragDistance = 3;

        readonly PianoRoll roll;
        double offsetX;
        List<ClipNote> from, to;
        int hitIndex = -1;
        double downY;
        bool dragging;

        public VelocityLane(PianoRoll roll)
        {
            this.roll = roll;
            Height = LaneHeight;
            ClipToBounds = true;
            Focusable = false;
            Avalonia.Automation.AutomationProperties.SetName(this, "Velocity lane");
            ToolTip.SetTip(this, "Velocity: drag a bar. With several notes selected, the drag changes them all by the same amount.");
        }

        public double OffsetX { get => offsetX; set { offsetX = value; InvalidateVisual(); } }

        // ------------------------------------------------------------------ geometry

        static double BarTop(int velocity) => LaneHeight - Pad - (velocity / 127.0) * (LaneHeight - 2 * Pad);

        static int VelocityAt(double y) => Math.Clamp((int)Math.Round((LaneHeight - Pad - y) / (LaneHeight - 2 * Pad) * 127), 1, 127);

        double BarWidth => Math.Clamp(roll.TickWidth * 0.5, 3, 6);

        double BarX(ClipNote n) => roll.X(n.Time) - offsetX;

        /// <summary>Where a note's bar is, for tests that drag it: its top centre in this control.</summary>
        internal Point BarPoint(ClipNote n) => new Point(BarX(n) + BarWidth / 2, BarTop(n.Velocity));

        internal int VelocityOfY(double y) => VelocityAt(y);

        internal double YOfVelocity(int velocity) => BarTop(velocity);

        // ------------------------------------------------------------------ drawing

        static readonly IPen GuidePen = new Pen(StudioTokens.SurfaceBorderBrush, 1);

        public override void Render(DrawingContext dc)
        {
            double w = Bounds.Width, h = Bounds.Height;
            dc.FillRectangle(StudioTokens.SurfaceViewBrush, new Rect(0, 0, w, h));
            dc.DrawLine(GuidePen, new Point(0, 0.5), new Point(w, 0.5));
            foreach (int v in new[] { 32, 64, 96, 127 })
            {
                double y = Math.Round(BarTop(v)) + 0.5;
                dc.DrawLine(GuidePen, new Point(roll.KeyColumn, y), new Point(w, y));
            }
            var selected = roll.Selection;
            var notes = roll.Notes;
            double bw = BarWidth;
            for (int i = 0; i < notes.Count; i++)
            {
                var n = notes[i];
                bool sel = selected.Contains(i);
                if (sel && to != null) continue;                         // the drag's preview instead
                DrawBar(dc, n, sel, bw, w);
            }
            if (to != null)
                foreach (var n in to) DrawBar(dc, n, true, bw, w);

            dc.FillRectangle(StudioTokens.SurfacePanelBrush, new Rect(0, 1, roll.KeyColumn, h - 1));
            var title = new FormattedText("Velocity", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, StudioTokens.FontCaption, StudioTokens.TextSecondaryBrush);
            dc.DrawText(title, new Point(3, 4));
            if (from != null || hitIndex >= 0)
            {
                var v = to != null && to.Count > 0 ? to[0].Velocity : hitIndex >= 0 && hitIndex < notes.Count ? notes[hitIndex].Velocity : 0;
                if (v > 0)
                    dc.DrawText(new FormattedText(v.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default,
                        StudioTokens.FontBody, StudioTokens.TextPrimaryBrush), new Point(3, 20));
            }
        }

        void DrawBar(DrawingContext dc, ClipNote n, bool sel, double bw, double w)
        {
            double x = BarX(n);
            if (x + bw < roll.KeyColumn || x > w) return;
            double top = BarTop(n.Velocity);
            dc.FillRectangle(sel ? PianoRoll.NoteSelected : PianoRoll.NoteFill, new Rect(x, top, bw, LaneHeight - Pad - top));
        }

        // ------------------------------------------------------------------ the drag

        int HitTest(Point p)
        {
            var notes = roll.Notes;
            int best = -1;
            double bestScore = double.MaxValue, bw = BarWidth;
            for (int i = 0; i < notes.Count; i++)
            {
                double x = BarX(notes[i]);
                double dx = p.X < x ? x - p.X : p.X > x + bw ? p.X - (x + bw) : 0;
                if (dx > Grab) continue;
                double score = dx * 1000 + Math.Abs(p.Y - BarTop(notes[i].Velocity));
                if (score < bestScore) { bestScore = score; best = i; }
            }
            return best;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            var p = e.GetPosition(this);
            if (p.X < roll.KeyColumn) return;
            int hit = HitTest(p);
            if (hit < 0) return;
            var mods = e.KeyModifiers;
            bool additive = mods.HasFlag(KeyModifiers.Shift) || SessionView.Normalize(mods).HasFlag(KeyModifiers.Control);
            if (additive) roll.ToggleSelect(hit);
            else if (!roll.Selection.Contains(hit)) roll.SelectOnly(new[] { hit });
            if (!roll.Selection.Contains(hit)) { InvalidateVisual(); e.Handled = true; return; }
            hitIndex = hit;
            from = roll.Selection.OrderBy(i => i).Select(i => roll.Notes[i]).ToList();
            downY = p.Y;
            dragging = false;
            e.Pointer.Capture(this);
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (from == null) return;
            double y = e.GetPosition(this).Y;
            if (!dragging)
            {
                if (Math.Abs(y - downY) < DragDistance) return;
                dragging = true;
            }
            to = Edited(from, roll.Notes[hitIndex < roll.Notes.Count ? hitIndex : 0].Velocity, y);
            InvalidateVisual();
        }

        /// <summary>One note: the velocity of the pointer, exactly. Several: all by the amount the pointer moved from where it went down.</summary>
        List<ClipNote> Edited(List<ClipNote> notes, int hitVelocity, double y) =>
            notes.Count == 1
                ? new List<ClipNote> { notes[0] with { Velocity = VelocityAt(y) } }
                : ClipNotes.Velocity(notes, VelocityAt(y) - VelocityAt(downY));

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            End(commit: true);
            e.Handled = true;
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            End(commit: false);
        }

        void End(bool commit)
        {
            var f = from;
            var t = to;
            from = null;
            to = null;
            hitIndex = -1;
            dragging = false;
            if (commit && f != null && t != null && !f.SequenceEqual(t))
                roll.ApplyEdit(f, t);                                    // one edit: one undo step
            InvalidateVisual();
        }
    }
}
