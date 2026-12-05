// Fork (docs/specs/studio-mvp.md S4): the sequence editor's timeline, code-drawn as the WPF
// horizontal editor draws it (ReBuzzGUI/ModernSequenceEditorHorizontal, Default theme): the time
// ruler (TimelineElement), the track headers with mute, solo and disable (TrackHeaderControl),
// a row per sequence with its clip blocks and their contents (ClipVisual, ClipElement).
// SequenceOverlay draws above it what moves often (cursor, selection, drag ghosts, markers, the
// play position), so playback redraws only that layer. The mouse: click, drag to move, edges to
// resize, rubber-band selection, double click, the ruler, the wheel and pinch for scroll and zoom.

using ReBuzz.Studio.Shell.Design;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using ReBuzz.Core;

namespace ReBuzz.Studio.Views.Sequence
{
    using Control = Avalonia.Controls.Control;

    internal sealed class SequenceCanvas : Control
    {
        /// <summary>Resize snap (HorizontalSequenceEditorSettings.ResizeSnap).</summary>
        public const int ResizeSnap = 16;

        readonly ReBuzzCore core;
        readonly SequenceSongState state;
        readonly SequenceGeometry geo = new SequenceGeometry();
        readonly SequenceSelection selection = new SequenceSelection();
        readonly Dictionary<IClip, PreviewMark[]> previews = new Dictionary<IClip, PreviewMark[]>();
        readonly HashSet<IClip> watchedClips = new HashSet<IClip>();
        readonly Dictionary<IClipColumn, IClip> watchedColumns = new Dictionary<IClipColumn, IClip>();
        readonly List<ISequence> watchedSequences = new List<ISequence>();
        readonly HashSet<IMachine> watchedMachines = new HashSet<IMachine>();
        ISong song;
        int cursorTime, cursorRow;
        bool active;

        enum Drag { None, PendingMove, Move, ResizeLeft, ResizeRight, Select }
        Drag drag;
        Point pressPoint;
        int dragRow, dragTime, grabOffset, ghostTime, ghostLength;
        SequenceEvent dragEvent;
        double wheelZoom;

        public SequenceCanvas(ReBuzzCore core, SequenceSongState state)
        {
            this.core = core;
            this.state = state;
            Focusable = true;
            ClipToBounds = true;
            geo.TickWidth = state.Zoom;
            Overlay = new SequenceOverlay(this) { IsHitTestVisible = false };
            PointerTouchPadGestureMagnify += OnPinch;
        }

        public SequenceOverlay Overlay { get; }

        /// <summary>
        /// Fork (daw-modes.md AR6): Buzz's default orientation, time down the page and the tracks as columns, with the ruler on
        /// the left and the headers on top. Cursor, selection, edits and keys are in ticks and track rows either way.
        /// </summary>
        public bool Vertical
        {
            get => geo.Vertical;
            set
            {
                if (geo.Vertical == value) return;
                double ticks = geo.TimeScroll / geo.PxPerTick, rows = geo.RowScroll / geo.RowSize;
                drag = Drag.None;
                geo.Vertical = value;
                geo.SetScroll(ticks * geo.PxPerTick, rows * geo.RowSize);
                ClampScroll();
                BringCursorIntoView();
                shownTip = null;
                Changed();
            }
        }
        public SequenceGeometry Geometry => geo;
        public SequenceSelection Selection => selection;
        public ISong Song => core.Song;
        public int Rows => core.Song.Sequences.Count;
        public int CursorTime => cursorTime;
        public int CursorRow => cursorRow;
        public bool IsActive => active;
        public SongMeter TimeSignatures => state.TimeSignatures;

        /// <summary>Follow the play position while playing (scroll a page when it leaves the view).</summary>
        public bool Follow { get; set; } = true;

        /// <summary>The clip under the cursor goes to the clip editor as the cursor moves (AutoSelectClip, on by default in WPF).</summary>
        public bool AutoSelectClip { get; set; } = true;

        /// <summary>The edits, on the song's undo history.</summary>
        public SequenceEditing Edits => new SequenceEditing(core.Song, core.SongCore.ActionStack, state.TimeSignatures, state.Clipboard);

        /// <summary>The cursor moved (the clip list follows its track).</summary>
        public event Action CursorChanged;

        /// <summary>Scroll, zoom or extent changed (the scroll bars and the slider follow).</summary>
        public event Action ViewChanged;

        /// <summary>A double click on a clip block.</summary>
        public event Action<IClip> ClipDoubleClicked;

        /// <summary>A right click: the view opens its menu here.</summary>
        public event Action<Point> MenuRequested;

        /// <summary>The track headers or blocks changed (the clip list may need a refresh).</summary>
        public event Action TracksChanged;

        public ISequence SequenceAt(int row) => row >= 0 && row < Rows ? Song.Sequences[row] : null;

        public ISequence CursorSequence => SequenceAt(cursorRow);

        public int CursorSpan => state.TimeSignatures.GetBarLengthAt(cursorTime);

        /// <summary>A new clip's length (General settings' ClipLength).</summary>
        public static int NewClipLength => Math.Max(1, BuzzGUI.Common.Global.GeneralSettings?.ClipLength ?? 16);

        /// <summary>The end of the cursor's bar (Set End marks there).</summary>
        public int CursorBottomTime => cursorTime + CursorSpan;

        /// <summary>The event playing at a time on a row (GetSequenceEventAt): its start and the event.</summary>
        public (int Time, SequenceEvent Event) EventAt(int time, int row)
        {
            var seq = SequenceAt(row);
            if (seq == null) return (-1, null);
            foreach (var e in seq.Events)
                if (time >= e.Key && time < e.Key + SequenceGeometry.SpanOf(e.Value)) return (e.Key, e.Value);
            return (-1, null);
        }

        public IClip CursorClip
        {
            get
            {
                var (_, e) = EventAt(cursorTime, cursorRow);
                return e?.Type == SequenceEventType.PlayClip ? e.Clip : null;
            }
        }

        #region Engine events

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            song = core.Song;
            song.SequenceAdded += OnSequencesChanged;
            song.SequenceRemoved += OnSequencesChanged;
            song.SequenceChanged += OnSequencesChanged;
            song.PropertyChanged += OnSongChanged;
            core.PropertyChanged += OnBuzzChanged;
            state.Changed += OnStateChanged;
            ReBuzz.Core.Session.ClipColors.Changed += OnClipColourChanged;
            if (core.TrackColours is { } trackColours) trackColours.Changed += OnTrackColoursChanged;
            WatchSequences();
            geo.TickWidth = state.Zoom;
            ClampCursor();
            Changed();
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            if (song != null)
            {
                song.SequenceAdded -= OnSequencesChanged;
                song.SequenceRemoved -= OnSequencesChanged;
                song.SequenceChanged -= OnSequencesChanged;
                song.PropertyChanged -= OnSongChanged;
            }
            core.PropertyChanged -= OnBuzzChanged;
            state.Changed -= OnStateChanged;
            ReBuzz.Core.Session.ClipColors.Changed -= OnClipColourChanged;
            if (core.TrackColours is { } trackColours) trackColours.Changed -= OnTrackColoursChanged;
            UnwatchSequences();
            UnwatchClips();
            song = null;
            base.OnDetachedFromVisualTree(e);
        }

        static void OnUi(Action a)
        {
            if (Dispatcher.UIThread.CheckAccess()) a();
            else Dispatcher.UIThread.Post(a);
        }

        void OnSequencesChanged(int index, ISequence s) => OnUi(() =>
        {
            WatchSequences();
            UnwatchClips();      // clips are watched again as they are drawn (a closed song's let go)
            selection.Kill();
            ClampCursor();
            Changed();
            CursorChanged?.Invoke();
        });

        void OnSongChanged(object sender, PropertyChangedEventArgs e) => OnUi(() =>
        {
            switch (e.PropertyName)
            {
                case "PlayPosition":
                    FollowPlayPosition();
                    Overlay.InvalidateVisual();
                    break;
                case "SongEnd":
                case "LoopStart":
                case "LoopEnd":
                    Changed();
                    break;
            }
        });

        void OnBuzzChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "TPB" || e.PropertyName == "BPM") OnUi(Changed);
            else if (e.PropertyName == "Playing") OnUi(() => Overlay.InvalidateVisual());
        }

        void OnStateChanged() => OnUi(() =>
        {
            if (geo.TickWidth != state.Zoom) SetZoom(state.Zoom, null);
            Changed();
        });

        void OnClipColourChanged(IClip p) => OnUi(InvalidateVisual);
        void OnTrackColoursChanged() => OnUi(InvalidateVisual);

        void WatchSequences()
        {
            UnwatchSequences();
            foreach (var s in Song.Sequences)
            {
                watchedSequences.Add(s);
                s.PropertyChanged += OnSequenceChanged;
                s.EventChanged += OnEventChanged;
                s.SpanInserted += OnSpan;
                s.SpanDeleted += OnSpan;
                s.SpanCleared += OnSpan;
                if (s.Machine != null && watchedMachines.Add(s.Machine))
                    s.Machine.PropertyChanged += OnMachineChanged;
            }
        }

        void UnwatchSequences()
        {
            foreach (var s in watchedSequences)
            {
                s.PropertyChanged -= OnSequenceChanged;
                s.EventChanged -= OnEventChanged;
                s.SpanInserted -= OnSpan;
                s.SpanDeleted -= OnSpan;
                s.SpanCleared -= OnSpan;
            }
            watchedSequences.Clear();
            foreach (var m in watchedMachines) m.PropertyChanged -= OnMachineChanged;
            watchedMachines.Clear();
        }

        void OnSequenceChanged(object sender, PropertyChangedEventArgs e) => OnUi(Changed);
        void OnEventChanged(int time) => OnUi(Changed);
        void OnSpan(int time, int span) => OnUi(Changed);

        void OnMachineChanged(object sender, PropertyChangedEventArgs e)
        {
            // What the headers and blocks show (not IsActive, Position…, which change often).
            switch (e.PropertyName)
            {
                case "Name":
                case "IsMuted":
                case "IsSoloed":
                case "Clips":
                    OnUi(() =>
                    {
                        if (e.PropertyName == "Clips") previews.Clear();
                        Changed();
                    });
                    break;
            }
        }

        void Watch(IClip p)
        {
            if (!watchedClips.Add(p)) return;
            p.ClipChanged += OnClipContentChanged;
            p.PropertyChanged += OnClipPropertyChanged;
            p.ColumnAdded += OnClipContentChanged;
            p.ColumnRemoved += OnClipContentChanged;
            foreach (var c in p.Columns)
                if (watchedColumns.TryAdd(c, p)) c.EventsChanged += OnColumnEventsChanged;
        }

        void UnwatchClips()
        {
            foreach (var p in watchedClips)
            {
                p.ClipChanged -= OnClipContentChanged;
                p.PropertyChanged -= OnClipPropertyChanged;
                p.ColumnAdded -= OnClipContentChanged;
                p.ColumnRemoved -= OnClipContentChanged;
            }
            watchedClips.Clear();
            foreach (var c in watchedColumns.Keys) c.EventsChanged -= OnColumnEventsChanged;
            watchedColumns.Clear();
            previews.Clear();
        }

        void OnClipContentChanged(IClipColumn c) => OnUi(() =>
        {
            // A column came or went: watch the clip's columns afresh.
            previews.Clear();
            UnwatchClips();
            InvalidateVisual();
        });

        void OnClipPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != "Name" && e.PropertyName != "Length") return;
            OnUi(() =>
            {
                if (sender is IClip p) previews.Remove(p);
                Changed();
            });
        }

        void OnColumnEventsChanged(IEnumerable<ClipEvent> events, bool set) => OnUi(() =>
        {
            previews.Clear();
            InvalidateVisual();
        });

        /// <summary>Redraws both layers, and the scroll bars follow the extent.</summary>
        public void Changed()
        {
            ClampScroll();
            InvalidateVisual();
            Overlay.InvalidateVisual();
            ViewChanged?.Invoke();
            TracksChanged?.Invoke();
        }

        #endregion

        #region Cursor, scroll and zoom

        void ClampCursor()
        {
            if (cursorRow >= Rows) cursorRow = Math.Max(0, Rows - 1);
        }

        /// <summary>Moves the cursor to a cell (MoveCursor): snapped to its bar, kept in the tracks, brought into view.</summary>
        public void MoveCursor(int time, int row)
        {
            int t = state.TimeSignatures.Snap(Math.Max(0, time), int.MaxValue);
            int r = Math.Max(0, Math.Min(row, Rows - 1));
            if (t == cursorTime && r == cursorRow) return;
            cursorTime = t;
            cursorRow = r;
            CursorMoved();
        }

        /// <summary>Arrow keys (MoveCursorDelta): by bars and tracks; with <paramref name="select"/> the selection follows.</summary>
        public void MoveCursorDelta(int dx, int dy, int maxx, bool select)
        {
            if (select)
            {
                if (!selection.Selecting && !selection.NotEmpty) selection.Begin(cursorTime, cursorRow);
            }
            else selection.Kill();

            var tsl = state.TimeSignatures;
            if (dx != 0)
            {
                long t = cursorTime + (long)dx * tsl.GetBarLengthAt(cursorTime);
                cursorTime = tsl.Snap(Math.Max(0, t), maxx);
            }
            if (dy != 0)
                cursorRow = (int)Math.Max(0, Math.Min(Rows - 1, cursorRow + (long)dy));
            if (select) selection.Update(cursorTime, cursorRow);
            CursorMoved();
        }

        /// <summary>Fork (ux-overhaul.md P2c): true while the cursor moves because another view selected a track (nothing to publish).</summary>
        internal bool FollowingSelection { get; private set; }

        /// <summary>Another view selected a machine: the cursor goes to its track (the first one it has), keeping its time.</summary>
        internal void FollowTrackOf(IMachine machine)
        {
            int row = -1;
            for (int i = 0; i < Rows; i++)
                if (Song.Sequences[i].Machine == machine) { row = i; break; }
            if (row < 0 || row == cursorRow) return;
            FollowingSelection = true;
            try
            {
                cursorRow = row;
                CursorMoved();
            }
            finally
            {
                FollowingSelection = false;
            }
        }

        void CursorMoved()
        {
            BringCursorIntoView();
            Changed();
            CursorChanged?.Invoke();
            var seq = CursorSequence;
            if (seq?.Machine == null) return;
            // UpdateSelectedRow: the clip under the cursor to the editor; a generator takes MIDI.
            if (AutoSelectClip && CursorClip is IClip p)
            {
                try
                {
                    core.SetClipEditorClip(p);
                }
                catch (Exception e)
                {
                    core.DCWriteLine("Sequence editor: " + e.Message);
                }
            }
            var m = seq.Machine;
            if (m.DLL?.Info.Type == MachineType.Generator || m.IsControlMachine)
                core.MIDIFocusMachine = m;
        }

        Size Viewport => new Size(Math.Max(1, Bounds.Width - geo.LeadX), Math.Max(1, Bounds.Height - geo.LeadY));

        /// <summary>The scrollable size of the tracks: past the song end (and the cursor and blocks) by half a view.</summary>
        public Size Extent
        {
            get
            {
                int end = Math.Max(Song.SongEnd, CursorBottomTime);
                foreach (var s in Song.Sequences)
                {
                    var last = s.Events.LastOrDefault();
                    if (last.Value != null) end = Math.Max(end, last.Key + SequenceGeometry.SpanOf(last.Value));
                }
                return geo.Vertical
                    ? new Size(Rows * geo.TrackWidth + 1, end * geo.PxPerTick + Viewport.Height / 2)
                    : new Size(end * geo.PxPerTick + Viewport.Width / 2, Rows * geo.TrackHeight + 1);
            }
        }

        void ClampScroll()
        {
            var ext = Extent;
            var view = Viewport;
            geo.ScrollX = Math.Max(0, Math.Min(geo.ScrollX, ext.Width - view.Width));
            geo.ScrollY = Math.Max(0, Math.Min(geo.ScrollY, ext.Height - view.Height));
        }

        public void ScrollTo(double x, double y)
        {
            geo.ScrollX = x;
            geo.ScrollY = y;
            Changed();
        }

        void BringCursorIntoView()
        {
            // A-006: before the first layout the viewport is 1 px, and the cursor's block would scroll the timeline's start away (bars 1 and 2 under the header).
            if (Bounds.Width <= geo.LeadX + 1 || Bounds.Height <= geo.LeadY + 1) return;
            var view = Viewport;
            double along = geo.Vertical ? view.Height : view.Width, across = geo.Vertical ? view.Width : view.Height;
            double x = cursorTime * geo.PxPerTick, w = CursorSpan * geo.PxPerTick;
            double y = cursorRow * geo.RowSize;
            double time = geo.TimeScroll, rows = geo.RowScroll;
            if (x < time) time = x;
            else if (x + w > time + along) time = x + w - along;
            if (y < rows) rows = y;
            else if (y + geo.RowSize > rows + across) rows = y + geo.RowSize - across;
            geo.SetScroll(time, rows);
        }

        void FollowPlayPosition()
        {
            if (!Follow || !core.PlayRequested) return;
            double x = Song.PlayPosition * geo.PxPerTick;
            var view = Viewport;
            double along = geo.Vertical ? view.Height : view.Width;
            if (x < geo.TimeScroll || x > geo.TimeScroll + along - 2)
            {
                geo.SetScroll(Math.Max(0, x - along * 0.05), geo.RowScroll);
                ClampScroll();
                InvalidateVisual();
                ViewChanged?.Invoke();
            }
        }

        /// <summary>Sets the zoom (pixels per tick), keeping the tick under <paramref name="anchor"/> (a position along the time axis; or the view's start) in place.</summary>
        public void SetZoom(double tickWidth, double? anchor)
        {
            tickWidth = SequenceGeometry.ClampTickWidth(tickWidth);
            double lead = geo.Vertical ? geo.LeadY : geo.LeadX;
            double ax = anchor ?? lead;
            double tick = (ax - lead + geo.TimeScroll) / geo.PxPerTick;
            geo.TickWidth = tickWidth;
            geo.SetScroll(tick * geo.PxPerTick - (ax - lead), geo.RowScroll);
            state.Zoom = tickWidth;
            Changed();
        }

        protected override void OnSizeChanged(SizeChangedEventArgs e)
        {
            base.OnSizeChanged(e);
            ClampScroll();
            ViewChanged?.Invoke();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsKeyboardFocusWithinProperty)
            {
                active = IsKeyboardFocusWithin;
                Overlay.InvalidateVisual();
            }
        }

        #endregion

        #region Drawing

        static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-us");
        static readonly Typeface Font = new Typeface(new FontFamily("Segoe UI, Arial"));
        static readonly Typeface BoldFont = new Typeface(new FontFamily("Segoe UI, Arial"), FontStyle.Normal, FontWeight.Bold);

        // Fork (ux-overhaul.md §3.3, P2b): the colours are the theme's (StudioTheme.Sequence): the tokens' dark by default,
        // Classic Buzz's beige and brown (the Default theme's SequenceEditor.xaml) as an option.
        static SequenceLook Look => StudioTheme.Sequence;
        internal static IBrush BackgroundBrush => Look.Background;
        static IBrush TrackViewBrush => Look.TrackView;
        static IBrush RulerBrush => Look.Ruler;
        static IBrush HeaderViewBrush => Look.Header;
        static IBrush HeaderSelectedBrush => Look.HeaderSelected;
        static IPen BorderPen => Look.Border;
        static IBrush LineBrush => Look.Line;
        static IBrush TrackLineBrush => Look.TrackLine;
        static IBrush BarLineBrush => Look.BarLine;
        static IBrush NameBackBrush => Look.NameBack;
        static IPen NameBackPen => Look.NameBackPen;
        static IBrush NoteBrush => Look.Note;
        static IBrush OffBrush => Look.Off;
        static IBrush ParamBrush => Look.Param;
        static IPen EventBorderPen => Look.EventBorder;
        static IBrush MuteOnBrush => Look.MuteOn;
        static IBrush SoloOnBrush => Look.SoloOn;
        static IBrush ButtonOffBrush => Look.ButtonOff;
        static IPen ButtonPen => Look.ButtonBorder;

        Color Theme(string name)
        {
            var c = core.GetThemeColour(name);
            return Color.FromArgb(c.A, c.R, c.G, c.B);
        }

        static Color Blend(Color a, Color b, double f) => Color.FromArgb(
            (byte)(a.A + (b.A - a.A) * f), (byte)(a.R + (b.R - a.R) * f), (byte)(a.G + (b.G - a.G) * f), (byte)(a.B + (b.B - a.B) * f));

        /// <summary>A block's fill and its 3D edges (BrushSet: the colour blended 50% to white and 66% to black).</summary>
        readonly record struct BoxBrushes(IBrush Fill, IBrush Highlight, IBrush Shadow)
        {
            public static BoxBrushes Of(Color c) => new BoxBrushes(new SolidColorBrush(c), new SolidColorBrush(Blend(c, Colors.White, 0.5)), new SolidColorBrush(Blend(c, Colors.Black, 0.66)));
        }

        public override void Render(DrawingContext ctx)
        {
            var size = Bounds.Size;
            ctx.FillRectangle(BackgroundBrush, new Rect(size));
            if (song == null) return;
            var tracksArea = geo.TracksArea(size);
            var rulerArea = geo.RulerArea(size);
            var headerArea = geo.HeaderArea(size);

            var tsl = state.TimeSignatures;
            int firstTick = geo.TimeAtPoint(new Point(geo.LeadX, geo.LeadY));
            int lastTick = geo.TimeAtPoint(new Point(size.Width, size.Height)) + 1;
            var bars = tsl.GetBars(Math.Max(lastTick, 1) + 1).Where(b => b.Start + b.Length >= firstTick).ToList();

            DrawRuler(ctx, rulerArea, bars);
            DrawTracks(ctx, tracksArea, bars);
            DrawHeaders(ctx, headerArea);

            ctx.DrawRectangle(null, BorderPen, rulerArea.Deflate(0.5));
            ctx.DrawRectangle(null, BorderPen, headerArea.Deflate(0.5));
            ctx.DrawRectangle(null, BorderPen, tracksArea.Deflate(0.5));
        }

        /// <summary>The 1-based bar a tick is in, counted over the song's time signatures from its start.</summary>
        internal int BarNumberAt(int tick)
        {
            var tsl = state.TimeSignatures;
            int bar = 1;
            for (int t = 0; t + tsl.GetBarLengthAt(t) <= tick && bar < 1_000_000; t += Math.Max(1, tsl.GetBarLengthAt(t))) bar++;
            return bar;
        }

        /// <summary>The ruler's tooltip at a tick: "Bar 9 · tick 128".</summary>
        internal string RulerTip(int tick) => $"Bar {BarNumberAt(tick)} · tick {tick}\nClick: move the play position here";

        void DrawRuler(DrawingContext ctx, Rect area, List<(int Start, int Length)> bars)
        {
            using var clip = ctx.PushClip(area);
            ctx.FillRectangle(RulerBrush, area);
            var tsl = state.TimeSignatures;
            double lastLabelEnd = double.MinValue;
            // Fork (ux-overhaul.md §2, one time unit): bar numbers from 1, as the transport counts ("9" where it says 9.1.1;
            // the ruler counted ticks, 128). Ticks are in the ruler's tooltip (RulerTip). Bold where the time signature
            // changes; none that would overlap.
            int number = bars.Count > 0 ? BarNumberAt(bars[0].Start) - 1 : 0;      // the bars are consecutive: count on from the first
            foreach (var bar in bars)
            {
                number++;
                double x = geo.TimePos(bar.Start);
                if (bar.Start > 0)
                    ctx.FillRectangle(LineBrush, geo.Vertical ? new Rect(0, Math.Floor(x), area.Width, 1) : new Rect(Math.Floor(x), 0, 1, area.Height));
                if (x + 3 < lastLabelEnd) continue;
                var ft = new FormattedText(number.ToString(CultureInfo.InvariantCulture), Culture, FlowDirection.LeftToRight,
                    tsl.TimeSignatureChangesAt(bar.Start) ? BoldFont : Font, 12, Look.RulerText);
                if (geo.Vertical)
                {
                    // The vertical's ruler: the number right-aligned beside its line (the bars run down).
                    ctx.DrawText(ft, new Point(Math.Max(2, area.Width - 4 - ft.Width), x + 2));
                    lastLabelEnd = x + 2 + ft.Height + 2;
                }
                else
                {
                    ctx.DrawText(ft, new Point(x + 3, 3));
                    lastLabelEnd = x + 3 + ft.Width + 4;
                }
            }
            double end = Math.Floor(geo.TimePos(Song.SongEnd));
            ctx.FillRectangle(LineBrush, geo.Vertical ? new Rect(0, end, area.Width, 1) : new Rect(end, 0, 1, area.Height));
        }

        void DrawTracks(DrawingContext ctx, Rect area, List<(int Start, int Length)> bars)
        {
            using var clip = ctx.PushClip(area);
            ctx.FillRectangle(TrackViewBrush, area);

            foreach (var bar in bars)
            {
                double x = Math.Floor(geo.TimePos(bar.Start));
                if (bar.Start > 0) ctx.FillRectangle(BarLineBrush, geo.Vertical ? new Rect(area.X, x, area.Width, 1) : new Rect(x, area.Y, 1, area.Height));
            }

            int rows = Rows;
            int first = Math.Max(0, geo.RawRowAtPoint(area.TopLeft));
            int last = Math.Min(rows - 1, geo.RawRowAtPoint(area.BottomRight));
            for (int row = first; row <= last; row++)
            {
                var seq = Song.Sequences[row];
                foreach (var e in seq.Events)
                {
                    var r = geo.BlockRect(e.Key, row, e.Value);
                    if (geo.Vertical ? r.Bottom < area.Y || r.Y > area.Bottom : r.Right < area.X || r.X > area.Right) continue;
                    DrawBlock(ctx, r, e.Key, seq, e.Value);
                }
            }

            // Lines between the tracks (VerticalBackgroundMarker).
            for (int row = first; row <= last + 1; row++)
            {
                double y = Math.Floor(geo.RowPos(row));
                if (row > 0) ctx.FillRectangle(TrackLineBrush, geo.Vertical ? new Rect(y, area.Y, 1, area.Height) : new Rect(area.X, y, area.Width, 1));
            }
        }

        void DrawBlock(DrawingContext ctx, Rect r, int time, ISequence seq, SequenceEvent e)
        {
            double w = r.Width, h = r.Height;
            using var clip = ctx.PushClip(r);
            using var at = ctx.PushTransform(Matrix.CreateTranslation(r.X, r.Y));

            int kind = e.Type switch
            {
                SequenceEventType.Break => 1,
                SequenceEventType.Mute or SequenceEventType.Thru => 2,
                SequenceEventType.Off => 3,
                _ => 0,
            };
            string text = e.Type switch
            {
                SequenceEventType.PlayClip => e.Describe(),      // fork (0.5.1): with the part played and the volume
                SequenceEventType.Break => "<break>",
                SequenceEventType.Mute => "<mute>",
                SequenceEventType.Thru => "<thru>",
                _ => "<stop>",
            };
            var colour = BlockColour(kind, e.Clip);
            var box = BoxBrushes.Of(colour);

            // ClipVisual: border, fill, then the 3D highlight (top, left) and shadow (bottom, right).
            ctx.FillRectangle(Brushes.Black, new Rect(0, 0, w + 1, h + 1));
            if (h > 1) ctx.FillRectangle(box.Fill, new Rect(1, 1, w - 1, h - 1));
            ctx.FillRectangle(box.Highlight, new Rect(1, 1, w - 2, 1));
            if (h > 3) ctx.FillRectangle(box.Highlight, new Rect(1, 2, 1, h - 3));
            ctx.FillRectangle(box.Shadow, new Rect(2, h - 1, w - 2, 1));
            if (h > 3) ctx.FillRectangle(box.Shadow, new Rect(w - 1, 2, 1, h - 3));

            var textBrush = Look.BlockText ?? new SolidColorBrush(Theme("SE Text"));
            if (kind == 0)
            {
                DrawPreview(ctx, e, w, h);
                // A-006: a block that starts left of the tracks' edge (under the headers) writes its name from the visible part.
                double shift = NameShift(r);
                // UX55 (UX41's rule, A-035): a name with room for fewer than 3 characters is not drawn ("Bea"); the clip's tooltip says it (TipAt).
                if (ArrangementCanvas.LabelFits(NameRoom(r)))
                {
                    ctx.DrawRectangle(NameBackBrush, NameBackPen, new Rect(4.5 + shift, 2.5, Math.Max(0, w - 8 - shift), 15));
                    var ft = new FormattedText(text, Culture, FlowDirection.LeftToRight, Font, 12, textBrush) { MaxTextWidth = Math.Max(1, w - 10 - shift), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
                    ctx.DrawText(ft, new Point(6 + shift, 1));
                }
            }
            else
            {
                var ft = new FormattedText(text, Culture, FlowDirection.LeftToRight, Font, 12, textBrush);
                if (geo.Vertical)
                {
                    // The vertical: the name reads across a strip at the top of the block.
                    ctx.DrawRectangle(NameBackBrush, NameBackPen, new Rect(2.5, 2.5, Math.Max(0, w - 5), 16));
                    ctx.DrawText(ft, new Point(2 + Math.Max(0, (w - 4 - ft.Width) / 2), 2.5 + (16 - ft.Height) / 2));
                }
                else
                {
                    // The other kinds: their name turned upright in a strip on the left.
                    ctx.DrawRectangle(NameBackBrush, NameBackPen, new Rect(2.5, 2.5, 16, Math.Max(0, h - 4)));
                    using (ctx.PushTransform(Matrix.CreateRotation(-Math.PI / 2) * Matrix.CreateTranslation(2 + (16 - ft.Height) / 2, h - 4)))
                        ctx.DrawText(ft, new Point(0, 0));
                }
            }
        }

        /// <summary>How far a block that starts left of the tracks' edge (under the headers) moves its name to the visible part (A-006).</summary>
        double NameShift(Rect r) => geo.Vertical ? 0 : Math.Max(0, Math.Min(geo.LeadX - r.X, r.Width - 24));

        /// <summary>The width a clip block's name has (UX41's rule: the name is drawn when at least 3 characters fit).</summary>
        double NameRoom(Rect r) => r.Width - 10 - NameShift(r);

        /// <summary>Whether a clip block's name is too narrow to be drawn (its tooltip names the clip then).</summary>
        internal bool NameIsHidden(Rect r) => !ArrangementCanvas.LabelFits(NameRoom(r));

        /// <summary>
        /// A block's fill. A clip keeps the colour the song gave it (§3.4); one with none wears its machine's identity colour (P3h, decision 86;
        /// Classic Buzz keeps its own, one by the clip's place); the other kinds have their fixed colours.
        /// </summary>
        internal Color BlockColour(int kind, IClip clip)
        {
            int ci = kind == 0 && clip != null ? state.ColourIndexOf(clip) : -1;
            var palette = SequenceSongState.Palette;
            bool hasOwn = kind == 0 && clip != null && state.TryGet(clip, out int saved) && saved >= 0;
            if (kind == 0 && !hasOwn && !Look.IsClassic && clip?.Machine != null && Mixer.TrackColour.Of(clip.Machine) is { } identity) return identity;
            return ci >= 0 && ci < palette.Count
                ? Color.FromUInt32(palette[ci].Argb)
                : Look.BoxColours is { } own ? own[kind]
                : Theme(kind switch { 1 => "SE Break Box", 2 => "SE Mute Box", 3 => "SE Off Box", _ => "SE Clip Box" });
        }

        /// <summary>The clip's contents in the block, below the name (ClipElement's event hint canvas, DrawClipEvents).</summary>
        void DrawPreview(DrawingContext ctx, SequenceEvent e, double w, double h)
        {
            var p = e.Clip;
            if (p == null || p.Length <= 0) return;
            if (!previews.TryGetValue(p, out var marks))
            {
                Watch(p);
                previews[p] = marks = ClipPreview.Of(p);
            }
            if (marks.Length == 0) return;

            var area = new Rect(1, 17, Math.Max(0, w - 2), Math.Max(0, h - 18));
            using var clip = ctx.PushClip(area);
            bool vert = geo.Vertical;       // fork (AR6): time runs down, the lanes across
            double alongStart = vert ? area.Y : area.X, alongEnd = vert ? area.Bottom : area.Right;
            double acrossStart = vert ? area.X : area.Y, acrossSize = vert ? area.Width : area.Height;
            double drawWidth = p.Length * geo.PxPerTick;
            // WPF sizes the lanes to the whole track height and clips the lowest; here they fit the area below the name.
            double drawHeight = acrossSize * 0.9;
            double marginTop = acrossSize * 0.05;
            double lineWidth = Math.Max(drawWidth / p.Length, 6);       // ClipEventWidth
            double shift = -e.PlayedOffset * geo.PxPerTick;              // fork (0.5.1): an event that starts partway
            foreach (var m in marks)
            {
                double x = alongStart + shift + m.X * drawWidth - 1;
                if (x > alongEnd || x + Math.Max(lineWidth, m.Length * drawWidth) < alongStart) continue;
                double laneHeight, y;
                if (m.FixedHeight)
                {
                    laneHeight = 4;
                    y = marginTop + m.Lane / (double)m.Lanes * drawHeight;
                }
                else
                {
                    double lh = drawHeight / m.Lanes;
                    laneHeight = lh * 0.9;
                    y = marginTop + 0.1 * lh / 2 + m.Lane / (double)m.Lanes * drawHeight;
                }
                var brush = m.Kind switch { PreviewKind.Off => OffBrush, PreviewKind.Parameter => ParamBrush, _ => NoteBrush };
                double width = m.Length > 0 ? Math.Max(3, m.Length * drawWidth) : lineWidth;
                double across = Math.Round(acrossStart + y) + 0.5, acrossLen = Math.Max(1, laneHeight);
                ctx.DrawRectangle(brush, EventBorderPen, vert
                    ? new Rect(across, Math.Round(x) + 0.5, acrossLen, width)
                    : new Rect(Math.Round(x) + 0.5, across, width, acrossLen));
            }
        }

        void DrawHeaders(DrawingContext ctx, Rect area)
        {
            using var clip = ctx.PushClip(area);
            ctx.FillRectangle(HeaderViewBrush, area);
            bool vert = geo.Vertical;
            int rows = Rows;
            int first = Math.Max(0, geo.RawRowAtPoint(area.TopLeft));
            int last = Math.Min(rows - 1, geo.RawRowAtPoint(area.BottomRight));
            for (int row = first; row <= last; row++)
            {
                var seq = Song.Sequences[row];
                double y = geo.RowPos(row);
                var r = vert ? new Rect(y, 0, geo.TrackWidth, area.Height) : new Rect(0, y, area.Width, geo.TrackHeight);
                if (row == cursorRow) ctx.FillRectangle(HeaderSelectedBrush, r);
                // P3h: the track's machine's identity colour, a strip at the header's left edge (the vertical's: its top edge).
                if (!Look.IsClassic && Mixer.TrackColour.Of(seq.Machine) is { } identity)
                    ctx.FillRectangle(ReBuzz.Studio.Views.Session.SessionPalette.BrushOf(identity),
                        vert ? new Rect(Math.Floor(y) + 1, 0, Math.Max(1, geo.TrackWidth - 1), 4) : new Rect(0, Math.Floor(y) + 1, 4, Math.Max(1, geo.TrackHeight - 1)));
                // UX41 (A-032): the machine's name on the left above the buttons, as in the Arrangement's header (it was centred).
                double room = (vert ? geo.TrackWidth : area.Width) - 12;
                var name = new FormattedText(seq.Machine?.Name ?? "", Culture, FlowDirection.LeftToRight, Font, 12, Look.HeaderText)
                { MaxTextWidth = Math.Max(1, room), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
                if (vert)
                    ctx.DrawText(name, new Point(y + 8, 6 + (area.Height - SequenceGeometry.HeaderButtonSize - 10 - name.Height) / 2));
                else
                    ctx.DrawText(name, new Point(8, y + 4 + (geo.TrackHeight - SequenceGeometry.HeaderButtonSize - 4 - name.Height) / 2));

                DrawMute(ctx, HeaderButton(row, 0), seq.Machine?.IsMuted == true);
                DrawSolo(ctx, HeaderButton(row, 1), seq.Machine?.IsSoloed == true);
                DrawDisable(ctx, HeaderButton(row, 2), seq.IsDisabled);
                if (row > 0) ctx.FillRectangle(TrackLineBrush, vert ? new Rect(Math.Floor(y), 0, 1, area.Height) : new Rect(0, Math.Floor(y), area.Width, 1));
            }
        }

        /// <summary>A header's M, S or D button (TrackHeaderControl's bottom row: *, 16, 16, 16; 20 pt each, ux-overhaul.md §3.2).</summary>
        public Rect HeaderButton(int row, int index)
        {
            double s = SequenceGeometry.HeaderButtonSize;
            if (geo.Vertical)
                return new Rect(geo.RowPos(row) + geo.TrackWidth - 6 - (3 - index) * (s + 2), geo.LeadY - s - 2, s, s);
            return new Rect(SequenceGeometry.HeaderWidth - 6 - (3 - index) * (s + 2), geo.YOf(row) + geo.TrackHeight - s - 2, s, s);
        }

        /// <summary>The top left of a button's 16-unit icon, centred in the button.</summary>
        static Point IconAt(Rect r) => new Point(r.X + (r.Width - 16) / 2, r.Y + (r.Height - 16) / 2);

        static void ButtonBox(DrawingContext ctx, Rect r, IBrush fill) =>
            ctx.DrawRectangle(fill, ButtonPen, r.Deflate(1.5), 2, 2);

        /// <summary>mute_on/off_icon.png: a speaker, struck through when on.</summary>
        static void DrawMute(DrawingContext ctx, Rect r, bool on)
        {
            ButtonBox(ctx, r, on ? MuteOnBrush : ButtonOffBrush);
            var o = IconAt(r);
            var g = new StreamGeometry();
            using (var gc = g.Open())
            {
                gc.BeginFigure(new Point(o.X + 4, o.Y + 6.5), true);
                gc.LineTo(new Point(o.X + 6, o.Y + 6.5));
                gc.LineTo(new Point(o.X + 10, o.Y + 3.5));
                gc.LineTo(new Point(o.X + 10, o.Y + 12.5));
                gc.LineTo(new Point(o.X + 6, o.Y + 9.5));
                gc.LineTo(new Point(o.X + 4, o.Y + 9.5));
                gc.EndFigure(true);
            }
            ctx.DrawGeometry(on ? Look.MuteIconOn : Look.MuteIconOff, null, g);
            if (on) ctx.DrawLine(new Pen(Look.MuteStrike, 1.2), new Point(o.X + 4, o.Y + 4), new Point(o.X + 12, o.Y + 12));
        }

        /// <summary>solo_on/off_icon.png: an S, on green when on.</summary>
        static void DrawSolo(DrawingContext ctx, Rect r, bool on)
        {
            ButtonBox(ctx, r, on ? SoloOnBrush : ButtonOffBrush);
            var ft = new FormattedText("S", Culture, FlowDirection.LeftToRight, BoldFont, 11, on ? Look.SoloTextOn : Look.SoloTextOff);
            ctx.DrawText(ft, new Point(r.X + (r.Width - ft.Width) / 2, r.Y + (r.Height - ft.Height) / 2));
        }

        /// <summary>The D toggle (DisableColumnButtonStyle: a plain button with "D").</summary>
        static void DrawDisable(DrawingContext ctx, Rect r, bool on)
        {
            ButtonBox(ctx, r, on ? Look.DisableOn : ButtonOffBrush);
            var ft = new FormattedText("D", Culture, FlowDirection.LeftToRight, Font, 11, on ? Look.DisableTextOn : Look.DisableTextOff);
            ctx.DrawText(ft, new Point(r.X + (r.Width - ft.Width) / 2, r.Y + (r.Height - ft.Height) / 2));
        }

        #endregion

        #region Overlay state

        /// <summary>What the overlay draws for a drag in progress: a block's new place, or a resize's rectangle.</summary>
        internal (Rect Rect, bool Dashed, SequenceEvent Event)? Ghost
        {
            get
            {
                switch (drag)
                {
                    case Drag.Move:
                        return (geo.BlockRect(ghostTime, dragRow, dragEvent), false, dragEvent);
                    case Drag.ResizeLeft:
                    case Drag.ResizeRight:
                        return (geo.TickRect(ghostTime, ghostLength, dragRow), true, null);
                    default:
                        return null;
                }
            }
        }

        /// <summary>The play position's x (tests check it follows playback).</summary>
        public double PlayMarkerX => geo.TimePos(Song.PlayPosition);

        /// <summary>The play position along the time axis (x; the vertical's y): same as <see cref="PlayMarkerX"/>.</summary>
        public double PlayMarkerPos => PlayMarkerX;

        internal void DrawGhostBlock(DrawingContext ctx, Rect r, SequenceEvent e)
        {
            using (ctx.PushOpacity(0.6))
                DrawBlock(ctx, r, ghostTime, SequenceAt(dragRow), e);
        }

        #endregion

        #region Mouse

        static KeyModifiers CommandKey => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;

        static readonly Cursor ResizeCursor = new Cursor(StandardCursorType.SizeWestEast);
        static readonly Cursor ResizeCursorVertical = new Cursor(StandardCursorType.SizeNorthSouth);
        static readonly Cursor MoveCursorShape = new Cursor(StandardCursorType.Hand);

        /// <summary>The block and its part under a point: its row, start, event and part.</summary>
        public (int Row, int Time, SequenceEvent Event, BlockPart Part) BlockAt(Point p)
        {
            if (!geo.OverTracks(p)) return (-1, -1, null, BlockPart.None);
            int row = geo.RawRowAtPoint(p);
            var seq = SequenceAt(row);
            if (seq == null) return (-1, -1, null, BlockPart.None);
            // Later blocks are drawn over earlier ones: the last that holds the point.
            foreach (var e in seq.Events.Reverse())
            {
                var r = geo.BlockRect(e.Key, row, e.Value);
                var part = geo.PartAtBlock(r, p, e.Value.Type == SequenceEventType.PlayClip && e.Value.Clip != null);
                if (part != BlockPart.None) return (row, e.Key, e.Value, part);
            }
            return (row, -1, null, BlockPart.None);
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            Focus();
            var pt = e.GetCurrentPoint(this);
            var p = pt.Position;
            var kind = pt.Properties.PointerUpdateKind;
            var mods = e.KeyModifiers;
            e.Handled = true;
            if (drag != Drag.None) return;
            if (OperatingSystem.IsMacOS() && kind == PointerUpdateKind.LeftButtonPressed && mods.HasFlag(KeyModifiers.Control))
                kind = PointerUpdateKind.RightButtonPressed;      // Control-click is a right click on a Mac

            if (kind == PointerUpdateKind.RightButtonPressed)
            {
                // The cursor goes where the menu is for (the ruler: the time only); the menu opens on release.
                if (geo.OverTracks(p)) MoveCursor(geo.TimeAtPoint(p), geo.RowAtPoint(p, Rows));
                else if (geo.OverHeaders(p)) MoveCursor(cursorTime, geo.RowAtPoint(p, Rows));
                else if (geo.OverRuler(p)) MoveCursor(geo.TimeAtPoint(p), cursorRow);
                return;
            }
            if (kind != PointerUpdateKind.LeftButtonPressed) return;

            if (geo.OverRuler(p))
            {
                // A click on the ruler moves the play position there.
                Song.PlayPosition = state.TimeSignatures.Snap(geo.TimeAtPoint(p), int.MaxValue);
                return;
            }
            if (geo.OverHeaders(p))
            {
                PressHeader(p, e.ClickCount);
                return;
            }
            if (!geo.OverTracks(p) || Rows == 0) return;

            int time = geo.TimeAtPoint(p);
            int row = geo.RowAtPoint(p, Rows);
            var (brow, btime, ev, part) = BlockAt(p);

            if (e.ClickCount == 2 && !mods.HasFlag(KeyModifiers.Shift) && !mods.HasFlag(CommandKey))
            {
                // A double click: on a clip, choose it for editing; on an empty cell, make a clip there.
                if (ev?.Type == SequenceEventType.PlayClip && ev.Clip != null)
                {
                    MoveCursor(btime, brow);
                    ClipDoubleClicked?.Invoke(ev.Clip);
                }
                else if (ev == null)
                {
                    MoveCursor(time, row);
                    Edits.NewClipAt(cursorRow, cursorTime, NewClipLength);
                    CursorMoved();
                }
                return;
            }

            pressPoint = p;
            if (mods.HasFlag(KeyModifiers.Shift))
            {
                // Shift extends the selection from the cursor.
                if (!selection.NotEmpty) selection.Begin(cursorTime, cursorRow);
                selection.Update(time, row);
                drag = Drag.Select;
                e.Pointer.Capture(this);
                Changed();
                return;
            }

            if (ev != null && (part == BlockPart.LeftEdge || part == BlockPart.RightEdge))
            {
                MoveCursor(btime, brow);
                SelectBlock(brow, btime, ev);
                dragRow = brow;
                dragTime = btime;
                dragEvent = ev;
                ghostTime = btime;
                ghostLength = SequenceGeometry.SpanOf(ev);
                drag = part == BlockPart.LeftEdge ? Drag.ResizeLeft : Drag.ResizeRight;
                e.Pointer.Capture(this);
                Changed();
                return;
            }

            if (ev != null)
            {
                // A click on a block puts the cursor on it and selects it; a drag moves it.
                MoveCursor(btime, brow);
                SelectBlock(brow, btime, ev);
                dragRow = brow;
                dragTime = btime;
                dragEvent = ev;
                grabOffset = time - btime;
                ghostTime = btime;
                drag = Drag.PendingMove;
                e.Pointer.Capture(this);
                Changed();
                return;
            }

            // Empty space: the cursor goes there, and a drag selects (the WPF Dragger's selection).
            MoveCursor(time, row);
            selection.Kill();
            selection.Begin(cursorTime, cursorRow);
            drag = Drag.Select;
            e.Pointer.Capture(this);
            Changed();
        }

        /// <summary>The selection is a block's bars on its track.</summary>
        public void SelectBlock(int row, int time, SequenceEvent e)
        {
            selection.Begin(time, row);
            selection.Update(time + SequenceGeometry.SpanOf(e) - 1, row);
            selection.End();
        }

        void PressHeader(Point p, int clicks)
        {
            int row = geo.RawRowAtPoint(p);
            var seq = SequenceAt(row);
            if (seq == null) return;
            for (int i = 0; i < 3; i++)
            {
                if (!HeaderButton(row, i).Contains(p)) continue;
                // M, S and D are the machine's and the sequence's own switches (bound in WPF; not undo steps there either).
                if (i == 0 && seq.Machine != null) seq.Machine.IsMuted ^= true;
                else if (i == 1 && seq.Machine != null) seq.Machine.IsSoloed ^= true;
                else if (i == 2) seq.IsDisabled ^= true;
                Changed();
                return;
            }
            if (clicks == 2)
            {
                seq.Machine?.DoubleClick();      // the machine's window
                return;
            }
            MoveCursor(cursorTime, row);
        }

        /// <summary>What the pointer's tooltip says where it is (ux-overhaul.md P1): the ruler's bar and tick, the M, S, D buttons.</summary>
        internal string TipAt(Point p)
        {
            if (geo.OverRuler(p)) return RulerTip(Math.Max(0, geo.TimeAtPoint(p)));
            if (geo.OverTracks(p) && BlockAt(p) is (int brow, int btime, { Type: SequenceEventType.PlayClip, Clip: { } named } be, _) && brow >= 0
                && NameIsHidden(geo.BlockRect(btime, brow, be)))
                return named.Name;          // UX55: the name the narrow block has no room to draw
            if (!geo.OverHeaders(p)) return null;
            int row = geo.RawRowAtPoint(p);
            if (row < 0 || row >= Rows) return null;
            for (int i = 0; i < 3; i++)
                if (HeaderButton(row, i).Contains(p))
                    return i switch
                    {
                        0 => "Mute (M): silence the track's machine",
                        1 => "Solo (S): hear only the soloed machines",
                        _ => "Disable (D): this track's clips don't play (the machine still sounds)",
                    };
            return null;
        }

        string shownTip;

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var p = e.GetPosition(this);
            if (drag == Drag.None)
            {
                string tip = TipAt(p);
                if (tip != shownTip)
                {
                    shownTip = tip;
                    ToolTip.SetTip(this, tip);
                }
            }
            switch (drag)
            {
                case Drag.PendingMove:
                    if (Math.Abs(p.X - pressPoint.X) < 3 && Math.Abs(p.Y - pressPoint.Y) < 3) return;
                    drag = Drag.Move;
                    goto case Drag.Move;
                case Drag.Move:
                    AutoScroll(p);
                    ghostTime = state.TimeSignatures.Snap(Math.Max(0, geo.TimeAtPoint(p) - grabOffset), int.MaxValue);
                    Overlay.InvalidateVisual();
                    return;
                case Drag.ResizeRight:
                    AutoScroll(p);
                    ghostTime = dragTime;
                    ghostLength = SequenceGeometry.ResizeRightLength(dragTime, geo.TimeAtPoint(p), ResizeSnap);
                    Overlay.InvalidateVisual();
                    return;
                case Drag.ResizeLeft:
                    AutoScroll(p);
                    (ghostTime, ghostLength) = SequenceGeometry.ResizeLeft(dragTime, SequenceGeometry.SpanOf(dragEvent), geo.TimeAtPoint(p), ResizeSnap);
                    Overlay.InvalidateVisual();
                    return;
                case Drag.Select:
                    AutoScroll(p);
                    int t = geo.TimeAtPoint(p), r = geo.RowAtPoint(p, Rows);
                    if (selection.NotEmpty || Math.Abs(p.X - pressPoint.X) >= 3 || Math.Abs(p.Y - pressPoint.Y) >= 3)
                    {
                        selection.Update(t, r);
                        Overlay.InvalidateVisual();
                    }
                    return;
            }
            // Hovering: the edges of clip blocks resize.
            var (_, _, ev, part) = BlockAt(p);
            Cursor = part == BlockPart.LeftEdge || part == BlockPart.RightEdge ? (geo.Vertical ? ResizeCursorVertical : ResizeCursor) : ev != null ? MoveCursorShape : Cursor.Default;
        }

        /// <summary>A drag past the tracks' edges scrolls them.</summary>
        void AutoScroll(Point p)
        {
            double dx = 0, dy = 0;
            double sx = geo.Vertical ? geo.TrackWidth / 4 : 20, sy = geo.Vertical ? 20 : geo.TrackHeight / 4;
            if (p.X < geo.LeadX) dx = -sx;
            else if (p.X > Bounds.Width) dx = sx;
            if (p.Y < geo.LeadY) dy = -sy;
            else if (p.Y > Bounds.Height) dy = sy;
            if (dx != 0 || dy != 0) ScrollTo(geo.ScrollX + dx, geo.ScrollY + dy);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            var p = e.GetPosition(this);
            var button = e.InitialPressMouseButton;
            bool macRight = OperatingSystem.IsMacOS() && button == MouseButton.Left && e.KeyModifiers.HasFlag(KeyModifiers.Control) && drag == Drag.None;
            if (drag != Drag.None)
            {
                if (button != MouseButton.Left) return;
                var mods = e.KeyModifiers;
                EndDrag(true, mods.HasFlag(CommandKey) || mods.HasFlag(KeyModifiers.Control) || mods.HasFlag(KeyModifiers.Alt));
                e.Pointer.Capture(null);
                e.Handled = true;
                return;
            }
            if (button == MouseButton.Right || macRight)
            {
                MenuRequested?.Invoke(p);
                e.Handled = true;
            }
        }

        protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
        {
            base.OnPointerCaptureLost(e);
            if (drag != Drag.None) EndDrag(false, false);
        }

        void EndDrag(bool commit, bool clone)
        {
            var d = drag;
            drag = Drag.None;
            if (!commit)
            {
                Changed();
                return;
            }
            switch (d)
            {
                case Drag.Move:
                    if (ghostTime != dragTime && Edits.MoveEvent(dragRow, dragTime, ghostTime, clone))
                    {
                        MoveCursor(ghostTime, dragRow);
                        var seq = SequenceAt(dragRow);
                        if (seq != null && seq.Events.TryGetValue(ghostTime, out var moved)) SelectBlock(dragRow, ghostTime, moved);
                    }
                    break;
                case Drag.ResizeRight:
                    Edits.SetClipLength(dragEvent.Clip, ghostLength + dragEvent.PlayedOffset);
                    break;
                case Drag.ResizeLeft:
                    Edits.ResizeLeft(dragRow, dragTime, ghostTime, ghostLength + dragEvent.PlayedOffset);
                    MoveCursor(ghostTime, dragRow);
                    break;
                case Drag.Select:
                    selection.End();
                    break;
            }
            dragEvent = null;
            Changed();
            CursorChanged?.Invoke();
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            var p = e.GetPosition(this);
            if (e.KeyModifiers.HasFlag(CommandKey) || e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                // Ctrl (Command) + wheel zooms, around the pointer (WPF: zoomSlider += delta / 240, a notch is 120).
                wheelZoom += e.Delta.Y / 2;
                int steps = (int)Math.Truncate(wheelZoom / SequenceGeometry.TickWidthStep);
                if (steps != 0)
                {
                    wheelZoom -= steps * SequenceGeometry.TickWidthStep;
                    SetZoom(geo.TickWidth + steps * SequenceGeometry.TickWidthStep, geo.Vertical ? Math.Max(geo.LeadY, p.Y) : Math.Max(geo.LeadX, p.X));
                }
            }
            else
            {
                // The wheel scrolls the tracks; Shift turns it sideways; a trackpad scrolls both ways.
                var d = e.Delta;
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && d.X == 0) d = new Vector(d.Y, 0);
                ScrollTo(geo.ScrollX - d.X * 50, geo.ScrollY - d.Y * (geo.Vertical ? 48 : geo.TrackHeight / 2));
            }
            e.Handled = true;
        }

        /// <summary>A trackpad pinch zooms around the pointer.</summary>
        void OnPinch(object sender, PointerDeltaEventArgs e)
        {
            var at = e.GetPosition(this);
            SetZoom(geo.TickWidth * (1 + e.Delta.X), geo.Vertical ? Math.Max(geo.LeadY, at.Y) : Math.Max(geo.LeadX, at.X));
            e.Handled = true;
        }

        #endregion
    }

    /// <summary>
    /// The layer above the timeline: the selection, the cursor, a drag's ghost, the loop and song
    /// end markers and the play position (MarkerControl, CursorElement, SelectionLayer, resizeRect).
    /// </summary>
    internal sealed class SequenceOverlay : Control
    {
        readonly SequenceCanvas canvas;

        static SequenceLook Look => StudioTheme.Sequence;
        static IBrush CursorBrush => Look.Cursor;
        static IBrush CursorInactiveBrush => Look.CursorInactive;
        static IBrush SelectionBrush => Look.Selection;
        static IPen SelectionPen => Look.SelectionBorder;
        static IBrush ResizeFill => Look.ResizeFill;
        static IPen ResizePen => Look.ResizePen;
        static IBrush LoopBrush => Look.Loop;
        static IBrush SongEndBrush => Look.SongEnd;
        static IBrush PlayBrush => Look.Play;

        public SequenceOverlay(SequenceCanvas canvas)
        {
            this.canvas = canvas;
            ClipToBounds = true;
        }

        public override void Render(DrawingContext ctx)
        {
            var song = canvas.Song;
            if (song == null) return;
            var geo = canvas.Geometry;
            var size = Bounds.Size;
            var tracks = geo.TracksArea(size);
            // The ruler and the tracks: the markers run across both.
            var timeline = geo.Vertical ? new Rect(0, geo.LeadY, size.Width, Math.Max(0, size.Height - geo.LeadY)) : new Rect(geo.LeadX, 0, Math.Max(0, size.Width - geo.LeadX), size.Height);

            using (ctx.PushClip(tracks))
            {
                var tsl = canvas.TimeSignatures;
                if (canvas.Selection.NotEmpty)
                {
                    var s = canvas.Selection.Rect(tsl);
                    ctx.DrawRectangle(SelectionBrush, SelectionPen, geo.SpanRect(s.Time, s.Span, s.Row, s.Rows).Deflate(0.5));
                }
                if (canvas.Rows > 0)
                    ctx.FillRectangle(canvas.IsActive ? CursorBrush : CursorInactiveBrush, geo.CellRect(canvas.CursorTime, canvas.CursorRow, canvas.CursorSpan));
                if (canvas.Ghost is { } g)
                {
                    if (g.Dashed) ctx.DrawRectangle(ResizeFill, ResizePen, g.Rect.Deflate(0.5));
                    else canvas.DrawGhostBlock(ctx, g.Rect, g.Event);
                }
            }

            using (ctx.PushClip(timeline))
            {
                // MarkerControl: 1 px lines over the ruler and the tracks; small flags in the ruler mark them.
                double length = geo.Vertical ? size.Width : size.Height;
                if (song.LoopStart != 0) Marker(ctx, geo, geo.TimePos(song.LoopStart), LoopBrush, length, +1);
                Marker(ctx, geo, geo.TimePos(song.LoopEnd), LoopBrush, length, -1);
                Marker(ctx, geo, geo.TimePos(song.SongEnd), SongEndBrush, length, 0);
                Marker(ctx, geo, canvas.PlayMarkerX, PlayBrush, length, 0, flag: false);
            }
        }

        static IBrush PlayEdge => Look.PlayEdge;

        static void Marker(DrawingContext ctx, SequenceGeometry geo, double x, IBrush brush, double length, int side, bool flag = true)
        {
            bool vert = geo.Vertical;       // the vertical's markers are horizontal lines, flagged in the left ruler
            x = Math.Floor(x);
            if (ReferenceEquals(brush, PlayBrush))
            {
                // Fork (ux-overhaul.md §3.2): the playhead 2 pt wide with a dark edge, readable on any lane (1 px yellow on
                // tan was 2.76:1, gallery mac-071).
                ctx.FillRectangle(PlayEdge, vert ? new Rect(0, x - 1, length, 4) : new Rect(x - 1, 0, 4, length));
                ctx.FillRectangle(brush, vert ? new Rect(0, x, length, 2) : new Rect(x, 0, 2, length));
            }
            else
            {
                ctx.FillRectangle(brush, vert ? new Rect(0, x, length, 1) : new Rect(x, 0, 1, length));
            }
            if (!flag) return;
            var g = new StreamGeometry();
            using (var gc = g.Open())
            {
                double y = vert ? geo.LeadX : geo.LeadY;      // the flag points at the line from the ruler's inner edge
                // Along the time axis (a) and across it (c): the horizontal's (x, y) swapped for the vertical.
                Point P(double a, double c) => vert ? new Point(y - c, a) : new Point(a, y - c);
                if (side == 0)
                {
                    gc.BeginFigure(P(x - 4, 7), true);
                    gc.LineTo(P(x + 5, 7));
                    gc.LineTo(P(x + 0.5, 1));
                }
                else
                {
                    gc.BeginFigure(P(x + 0.5, 9), true);
                    gc.LineTo(P(x + 0.5 + side * 7, 5));
                    gc.LineTo(P(x + 0.5, 1));
                }
                gc.EndFigure(true);
            }
            ctx.DrawGeometry(brush, null, g);
        }
    }
}
