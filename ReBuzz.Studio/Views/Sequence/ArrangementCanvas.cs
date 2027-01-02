// Fork (docs/specs/daw-modes.md AR1, §4): the Sequence tab's Arrangement mode. The same timeline as
// the tracker mode's canvas (ruler, bars, zoom, play position) with a track for each machine and a
// lane for each of its sequences, and clips on the lanes (ReBuzz.Core.ClipEditor): draw (double
// click), move, copy (Ctrl/Cmd: an independent copy with a clip of its own; Alt/Option: linked,
// the same clip), trim by the edges, repeat by the right edge when the clip loops, split, join,
// make unique, the shared badge. The Master's tempo and markers are on top; lanes the Session
// View has taken over are greyed. Edits are steps of the song's history (ClipEditAction).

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
using BuzzGUI.Common.Actions.SongActions;
using BuzzGUI.Interfaces;
using ReBuzz.Core;
using ReBuzz.Core.Actions;
using ReBuzz.Core.Clips;
using ReBuzz.Studio.Shell.Design;

namespace ReBuzz.Studio.Views.Sequence
{
    using Control = Avalonia.Controls.Control;

    internal sealed partial class ArrangementCanvas : Control
    {
        /// <summary>A clip's edges: the left and right this many pixels (less on a narrow clip) trim.</summary>
        const double EdgeWidth = 7;
        const double ClipInset = 3;

        readonly ReBuzzCore core;
        readonly SequenceSongState state;
        readonly SequenceGeometry geo = new SequenceGeometry();
        readonly ClipEditor editor;
        readonly Dictionary<IClip, PreviewMark[]> previews = new();
        readonly HashSet<IClip> watchedClips = new();
        readonly List<ISequence> watchedSequences = new();
        readonly Dictionary<ISequence, List<ClipItem>> items = new();
        readonly Dictionary<IClip, int> uses = new();
        List<ArrangementRow> rows = new();
        ISong song;
        bool active;
        ClipItem selected;
        ISequence cursorLane;
        int cursorTime;
        double wheelZoom;

        internal enum LoopHit { None, Start, End, Body }

        enum Drag { None, PendingMove, Move, TrimLeft, TrimRight, Comp, FadeIn, FadeOut, Gain, Stretch, LoopStart, LoopEnd, LoopMove, LoopDraw, Seek }
        Drag drag;
        Point pressPoint;
        ClipItem dragItem;
        int grabOffset, ghostTime, ghostLength;
        ISequence ghostLane;
        ClipEditor.CopyMode ghostMode;
        int compFrom;
        bool compMoved;
        int loopDragStart, loopDragEnd, loopDragAnchor, loopDragSpan;
        bool loopDragMoved;

        public ArrangementCanvas(ReBuzzCore core, SequenceSongState state)
        {
            this.core = core;
            this.state = state;
            editor = new ClipEditor(core);
            Focusable = true;
            ClipToBounds = true;
            geo.TickWidth = state.Zoom;
            Overlay = new ArrangementOverlay(this) { IsHitTestVisible = false };
            PointerTouchPadGestureMagnify += OnPinch;
            InitDrop();         // DD1 (ArrangementCanvas.Drop.cs)
        }

        public ArrangementOverlay Overlay { get; }
        public SequenceGeometry Geometry => geo;
        public ClipEditor Editor => editor;
        public ISong Song => core.Song;
        public SongMeter TimeSignatures => state.TimeSignatures;
        public IReadOnlyList<ArrangementRow> Rows => rows;
        public bool IsActive => active;
        public bool Follow { get; set; } = true;
        public int CursorTime => cursorTime;
        public ISequence CursorLane => cursorLane;
        public ClipItem Selected => selected;

        /// <summary>The last edit's refusal, or null (the view shows it in its status line).</summary>
        public string Status { get; private set; }

        public event Action ViewChanged;
        public event Action SelectionChanged;
        public event Action<IClip> ClipDoubleClicked;
        /// <summary>Fork (daw-modes.md AR2): a clip was opened for its notes (a double click, P): the view's piano roll shows it.</summary>
        public event Action<IClip> ClipOpened;
        public event Action<Point> MenuRequested;
        public event Action StatusChanged;

        static KeyModifiers CommandKey => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        int TicksPerBeat => Math.Max(1, core.TPB);

        // ------------------------------------------------------------------ what is where

        public IReadOnlyList<ClipItem> ItemsOf(ISequence lane) => lane != null && items.TryGetValue(lane, out var list) ? list : Array.Empty<ClipItem>();

        public ArrangementRow RowOf(ISequence lane) => rows.FirstOrDefault(r => r.Lane == lane);

        public double YOf(ArrangementRow r) => SequenceGeometry.RulerHeight + r.Top - geo.ScrollY;

        /// <summary>A clip's rectangle (the lane's row, inset), in the canvas's pixels.</summary>
        public Rect ClipRect(ClipItem item)
        {
            var row = RowOf(item.Sequence);
            if (row == null) return default;
            double x = geo.XOf(item.Time), w = Math.Max(SequenceGeometry.MinBlockWidth, (item.End - item.Time) * geo.TickWidth);
            return new Rect(x, YOf(row) + ClipInset, w, row.Height - 2 * ClipInset);
        }

        /// <summary>The number of places a clip is used in (clips on the lanes and slots of the session), for the shared badge.</summary>
        public int UsesOf(IClip clip) => clip != null && uses.TryGetValue(clip, out int n) ? n : 0;

        (ClipItem Item, BlockPart Part) ClipAt(Point p)
        {
            if (p.X < SequenceGeometry.HeaderWidth || p.Y < SequenceGeometry.RulerHeight) return (null, BlockPart.None);
            foreach (var row in rows.Where(r => r.Kind == ArrangementRowKind.Lane && !r.Folded && r.Lane != null))
            {
                if (p.Y < YOf(row) || p.Y >= YOf(row) + row.Height) continue;
                foreach (var item in ItemsOf(row.Lane))
                {
                    var r = ClipRect(item);
                    var part = SequenceGeometry.PartAt(r, p, true);
                    if (part == BlockPart.None) continue;
                    // The edges are narrower on a short clip, and a clip that doesn't loop can't be made longer by its right edge past its clip.
                    double edge = Math.Min(EdgeWidth, r.Width / 4);
                    part = p.X < r.X + edge ? BlockPart.LeftEdge : p.X >= r.Right - edge ? BlockPart.RightEdge : BlockPart.Body;
                    return (item, part);
                }
            }
            return (null, BlockPart.None);
        }

        /// <summary>The lane row at a y (not the folded ones), or null.</summary>
        ArrangementRow LaneRowAt(double y) => rows.FirstOrDefault(r => r.Kind == ArrangementRowKind.Lane && !r.Folded && y >= YOf(r) && y < YOf(r) + r.Height);

        /// <summary>The grid a clip snaps to: a beat, or a tick with Shift held.</summary>
        int Snap(int tick, bool fine) => fine ? Math.Max(0, tick) : Math.Max(0, (int)Math.Round(tick / (double)TicksPerBeat) * TicksPerBeat);

        // ------------------------------------------------------------------ engine events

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
            if (core.Arrangement != null) core.Arrangement.Changed += OnStoreChanged;
            if (core.MarkerStore != null) core.MarkerStore.Changed += OnStoreChanged;
            if (core.SessionCore is { } session)
            {
                session.TrackStateChanged += OnTrackState;
                session.PropertyChanged += OnSessionChanged;
            }
            ReBuzz.Core.Session.ClipColors.Changed += OnClipColourChanged;
            if (core.TrackColours is { } trackColours) trackColours.Changed += OnTrackColoursChanged;
            WatchSequences();
            geo.TickWidth = state.Zoom;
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
            if (core.Arrangement != null) core.Arrangement.Changed -= OnStoreChanged;
            if (core.MarkerStore != null) core.MarkerStore.Changed -= OnStoreChanged;
            if (core.SessionCore is { } session)
            {
                session.TrackStateChanged -= OnTrackState;
                session.PropertyChanged -= OnSessionChanged;
            }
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
            if (index < 0 || !Song.Sequences.Contains(s)) clipboard = null;
            UnwatchClips();
            Changed();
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
            else if (e.PropertyName == "Looping") OnUi(() => { InvalidateVisual(); Overlay.InvalidateVisual(); });
        }

        void OnStateChanged() => OnUi(() =>
        {
            if (geo.TickWidth != state.Zoom) SetZoom(state.Zoom, null);
            Changed();
        });

        void OnStoreChanged() => OnUi(() => { ClearCurves(); Changed(); });
        void OnTrackState(ISequence s) => OnUi(InvalidateVisual);
        void OnSessionChanged(object sender, PropertyChangedEventArgs e) => OnUi(InvalidateVisual);
        void OnClipColourChanged(IClip p) => OnUi(InvalidateVisual);
        void OnTrackColoursChanged() => OnUi(InvalidateVisual);

        void WatchSequences()
        {
            UnwatchSequences();
            foreach (var s in Song.Sequences)
            {
                watchedSequences.Add(s);
                s.EventChanged += OnEventChanged;
                s.SpanInserted += OnSpan;
                s.SpanDeleted += OnSpan;
                s.SpanCleared += OnSpan;
            }
        }

        void UnwatchSequences()
        {
            foreach (var s in watchedSequences)
            {
                s.EventChanged -= OnEventChanged;
                s.SpanInserted -= OnSpan;
                s.SpanDeleted -= OnSpan;
                s.SpanCleared -= OnSpan;
            }
            watchedSequences.Clear();
        }

        void OnEventChanged(int time) => OnUi(Changed);
        void OnSpan(int time, int span) => OnUi(Changed);

        void Watch(IClip p)
        {
            if (!watchedClips.Add(p)) return;
            p.ClipChanged += OnClipContentChanged;
            p.PropertyChanged += OnClipPropertyChanged;
            p.ColumnAdded += OnClipContentChanged;
            p.ColumnRemoved += OnClipContentChanged;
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
            UnwatchColumns();
            previews.Clear();
            ClearCurves();
        }

        void OnClipContentChanged(IClipColumn c) => OnUi(() =>
        {
            if (c != null) WatchColumn(c);
            previews.Clear();
            ClearCurves();
            RefreshLanes();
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

        /// <summary>Reads the clips again and redraws both layers; the scroll bars follow the extent.</summary>
        public void Changed()
        {
            if (song == null) return;
            if (!IsVisible)
            {
                // The tracker mode is showing: hold nothing of the song (the mode switch reads it all again).
                items.Clear();
                uses.Clear();
                lanes.Clear();
                SelectPoint(null, -1);
                rows = new List<ArrangementRow>();
                selected = null;
                clipboard = null;
                UnwatchClips();
                return;
            }
            bool hadRows = rows.Count > 0;
            rows = BuildRows();
            if (hadRows) RevealNewTakeLanes();
            shownTakes = rows.Where(r => r.Lane != null && core.Arrangement?.RoleOf(r.Lane) == LaneRole.Take).Select(r => r.Lane).ToHashSet();
            items.Clear();
            uses.Clear();
            foreach (var row in rows.Where(r => r.Kind == ArrangementRowKind.Lane))
                foreach (var lane in row.Lanes)
                    if (!items.ContainsKey(lane)) items[lane] = editor.Read(lane);
            foreach (var item in items.Values.SelectMany(l => l))
                uses[item.Clip] = uses.GetValueOrDefault(item.Clip) + 1;
            var doc = core.SessionLayout?.Document;
            if (doc != null)
                foreach (var track in doc.Tracks)
                    foreach (var name in track.Slots.Values)
                        if (Song.Machines.FirstOrDefault(m => m.Name == track.Machine)?.Clips.FirstOrDefault(p => p.Name == name) is { } clip)
                            uses[clip] = uses.GetValueOrDefault(clip) + 1;
            if (selected != null) selected = items.Values.SelectMany(l => l).FirstOrDefault(i => i.Equals(selected));
            ReadLanes();
            if (cursorLane != null && !Song.Sequences.Contains(cursorLane)) cursorLane = null;
            cursorLane ??= Song.Sequences.FirstOrDefault();
            ClampScroll();
            InvalidateVisual();
            Overlay.InvalidateVisual();
            ViewChanged?.Invoke();
        }

        /// <summary>Says something in the view's status line (recording, links).</summary>
        public void ShowStatus(string text) => SetStatus(text);

        void SetStatus(string text)
        {
            Status = text;
            StatusChanged?.Invoke();
        }

        // ------------------------------------------------------------------ cursor, scroll and zoom

        public void Select(ClipItem item)
        {
            selected = item;
            if (item != null) { cursorLane = item.Sequence; cursorTime = item.Time; }
            Overlay.InvalidateVisual();
            InvalidateVisual();
            SelectionChanged?.Invoke();
        }

        public void MoveCursor(int time, ISequence lane)
        {
            cursorTime = Math.Max(0, time);
            if (lane != null) cursorLane = lane;
            BringIntoView(cursorTime);
            Overlay.InvalidateVisual();
            SelectionChanged?.Invoke();
        }

        Size Viewport => new Size(Math.Max(1, Bounds.Width - SequenceGeometry.HeaderWidth), Math.Max(1, Bounds.Height - SequenceGeometry.RulerHeight));

        /// <summary>The scrollable size of the tracks: past the song end and the clips by half a view.</summary>
        public Size Extent
        {
            get
            {
                int end = Song.SongEnd;
                foreach (var item in items.Values.SelectMany(l => l)) end = Math.Max(end, item.End);
                return new Size(end * geo.TickWidth + Viewport.Width / 2, ArrangementLayout.TotalHeight(rows) + 1);
            }
        }

        /// <summary>A-014: take lanes that just opened (a recording made them, or the track's take button showed them) scroll into view.</summary>
        HashSet<ISequence> shownTakes = new();

        void RevealNewTakeLanes()
        {
            var before = shownTakes;
            if (core.Arrangement == null || Bounds.Height <= SequenceGeometry.RulerHeight + 1) return;
            var fresh = rows.Where(r => r.Lane != null && !before.Contains(r.Lane) && core.Arrangement.RoleOf(r.Lane) == LaneRole.Take).ToList();
            if (fresh.Count == 0) return;
            double top = fresh[0].Top, bottom = fresh[^1].Bottom, view = Viewport.Height;
            if (bottom > geo.ScrollY + view) geo.ScrollY = Math.Min(bottom - view, top);
            else if (top < geo.ScrollY) geo.ScrollY = top;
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

        void BringIntoView(int tick)
        {
            if (Bounds.Width <= SequenceGeometry.HeaderWidth + 1) return;      // not laid out yet: the 1 px viewport would scroll the start away (A-006)
            var view = Viewport;
            double x = tick * geo.TickWidth;
            if (x < geo.ScrollX) geo.ScrollX = x;
            else if (x > geo.ScrollX + view.Width - 8) geo.ScrollX = x - view.Width + 8;
            ClampScroll();
            InvalidateVisual();
            ViewChanged?.Invoke();
        }

        void FollowPlayPosition()
        {
            if (!Follow || !core.PlayRequested) return;
            double x = Song.PlayPosition * geo.TickWidth;
            var view = Viewport;
            if (x < geo.ScrollX || x > geo.ScrollX + view.Width - 2)
            {
                geo.ScrollX = Math.Max(0, x - view.Width * 0.05);
                ClampScroll();
                InvalidateVisual();
                ViewChanged?.Invoke();
            }
        }

        public void SetZoom(double tickWidth, double? anchorX)
        {
            tickWidth = SequenceGeometry.ClampTickWidth(tickWidth);
            double ax = anchorX ?? SequenceGeometry.HeaderWidth;
            double tick = (ax - SequenceGeometry.HeaderWidth + geo.ScrollX) / geo.TickWidth;
            geo.TickWidth = tickWidth;
            geo.ScrollX = tick * tickWidth - (ax - SequenceGeometry.HeaderWidth);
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

        // ------------------------------------------------------------------ drawing

        static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-us");
        static readonly Typeface Font = new Typeface(new FontFamily("Segoe UI, Arial"));
        static readonly Typeface BoldFont = new Typeface(new FontFamily("Segoe UI, Arial"), FontStyle.Normal, FontWeight.Bold);
        static SequenceLook Look => StudioTheme.Sequence;

        static FormattedText Text(string s, IBrush brush, double size = 12, bool bold = false, double maxWidth = 0) =>
            new FormattedText(s, Culture, FlowDirection.LeftToRight, bold ? BoldFont : Font, size, brush)
            { MaxTextWidth = maxWidth > 0 ? maxWidth : double.PositiveInfinity, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };

        static Color Blend(Color a, Color b, double f) => Color.FromArgb(
            (byte)(a.A + (b.A - a.A) * f), (byte)(a.R + (b.R - a.R) * f), (byte)(a.G + (b.G - a.G) * f), (byte)(a.B + (b.B - a.B) * f));

        /// <summary>A clip's fill: its clip's colour, as the tracker mode's blocks (SequenceCanvas.BlockColour).</summary>
        internal Color ColourOf(IClip clip)
        {
            var palette = SequenceSongState.Palette;
            int ci = clip != null ? state.ColourIndexOf(clip) : -1;
            bool hasOwn = clip != null && state.TryGet(clip, out int saved) && saved >= 0;
            if (!hasOwn && !Look.IsClassic && clip?.Machine != null && Mixer.TrackColour.Of(clip.Machine) is { } identity) return identity;
            return ci >= 0 && ci < palette.Count
                ? Color.FromUInt32(palette[ci].Argb)
                : Look.BoxColours is { } own ? own[0] : (Color)StudioTokens.Accent;
        }

        public override void Render(DrawingContext ctx)
        {
            var size = Bounds.Size;
            ctx.FillRectangle(Look.Background, new Rect(size));
            if (song == null) return;
            double hw = SequenceGeometry.HeaderWidth, rh = SequenceGeometry.RulerHeight;
            var tracksArea = new Rect(hw, rh, Math.Max(0, size.Width - hw), Math.Max(0, size.Height - rh));
            var rulerArea = new Rect(hw, 0, Math.Max(0, size.Width - hw), rh);
            var tsl = state.TimeSignatures;
            int lastTick = geo.TimeAt(size.Width) + 1;
            var bars = tsl.GetBars(Math.Max(lastTick, 1) + 1).Where(b => b.Start + b.Length >= geo.TimeAt(hw)).ToList();

            DrawRuler(ctx, rulerArea, bars);
            DrawTracks(ctx, tracksArea, bars);
            DrawMoreBelow(ctx, tracksArea);
            ctx.DrawRectangle(null, Look.Border, rulerArea.Deflate(0.5));
            ctx.DrawRectangle(null, Look.Border, tracksArea.Deflate(0.5));
        }

        /// <summary>A-014: tracks below the view fade in at its bottom edge, so it is clear there is more (the scroll bar says the same).</summary>
        internal bool MoreBelow => geo.ScrollY + Viewport.Height < ArrangementLayout.TotalHeight(rows) - 1;

        void DrawMoreBelow(DrawingContext ctx, Rect area)
        {
            if (!MoreBelow || area.Height < 60) return;
            var bg = Look.Background is ISolidColorBrush solid ? solid.Color : Colors.Black;
            var fade = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.FromArgb(0, bg.R, bg.G, bg.B), 0), new GradientStop(Color.FromArgb(230, bg.R, bg.G, bg.B), 1) },
            };
            ctx.FillRectangle(fade, new Rect(area.X, area.Bottom - 24, area.Width, 24));
        }

        /// <summary>The 1-based bar a tick is in, counted over the song's time signatures.</summary>
        internal int BarNumberAt(int tick)
        {
            var tsl = state.TimeSignatures;
            int bar = 1;
            for (int t = 0; t + tsl.GetBarLengthAt(t) <= tick && bar < 1_000_000; t += Math.Max(1, tsl.GetBarLengthAt(t))) bar++;
            return bar;
        }

        /// <summary>"Bar 3, beat 2" for a tick (the tooltips' time).</summary>
        internal string BarBeat(int tick)
        {
            var tsl = state.TimeSignatures;
            int start = tsl.Snap(tick, int.MaxValue);
            return $"bar {BarNumberAt(tick)}.{(tick - start) / TicksPerBeat + 1}";
        }

        internal bool IsLoopDrag => drag is Drag.LoopStart or Drag.LoopEnd or Drag.LoopMove or Drag.LoopDraw;
        internal bool IsLoopActive => core.Looping || (IsLoopDrag && (loopDragMoved || drag != Drag.LoopDraw));

        internal (int Start, int End) EffectiveLoop() =>
            IsLoopDrag && (drag != Drag.LoopDraw || loopDragMoved)
                ? (loopDragStart, loopDragEnd)
                : (Song?.LoopStart ?? 0, Song?.LoopEnd ?? 0);

        internal LoopHit HitLoopBrace(Point p)
        {
            if (Song == null || !SequenceGeometry.InLoopLane(p) || Song.LoopEnd <= Song.LoopStart) return LoopHit.None;
            double x0 = geo.XOf(Song.LoopStart), x1 = geo.XOf(Song.LoopEnd);
            double mid = (x0 + x1) * 0.5;
            const double hitRadius = 7;
            if (Math.Abs(p.X - x0) <= hitRadius && p.X <= mid) return LoopHit.Start;
            if (Math.Abs(p.X - x1) <= hitRadius && p.X >= mid) return LoopHit.End;
            if (p.X > x0 && p.X < x1) return LoopHit.Body;
            return LoopHit.None;
        }

        internal void CommitLoop(int start, int end, bool enableLoop)
        {
            if (Song == null) return;
            start = Math.Max(0, start);
            end = Math.Max(start + 1, end);
            bool markersChanged = start != Song.LoopStart || end != Song.LoopEnd;
            bool enableChanged = enableLoop && !core.Looping;
            if (!markersChanged && !enableChanged) return;
            var stack = core.SongCore.ActionStack;
            stack.BeginActionGroup();
            try
            {
                if (end > Song.SongEnd) stack.Do(new SetMarkerAction(Song, SongMarkers.SongEnd, end));
                if (end > Song.LoopEnd)
                {
                    stack.Do(new SetMarkerAction(Song, SongMarkers.LoopEnd, end));
                    if (start != Song.LoopStart) stack.Do(new SetMarkerAction(Song, SongMarkers.LoopStart, start));
                }
                else
                {
                    if (start != Song.LoopStart) stack.Do(new SetMarkerAction(Song, SongMarkers.LoopStart, start));
                    if (end != Song.LoopEnd) stack.Do(new SetMarkerAction(Song, SongMarkers.LoopEnd, end));
                }
                if (enableChanged) TransportEdits.SetLooping(core, true);
            }
            finally { stack.EndActionGroup(); }
        }

        void DrawRuler(DrawingContext ctx, Rect area, List<(int Start, int Length)> bars)
        {
            using var clip = ctx.PushClip(area);
            ctx.FillRectangle(Look.Ruler, area);
            double lh = SequenceGeometry.LoopLaneHeight;

            // Upper 18 px Loop Brace lane backdrop + crisp divider above the bar/seek lane.
            using (ctx.PushOpacity(0.22))
                ctx.FillRectangle(Look.Background, new Rect(area.X, 0, area.Width, lh));
            ctx.FillRectangle(Look.TrackLine, new Rect(area.X, lh - 1, area.Width, 1));

            var tsl = state.TimeSignatures;
            double lastLabelEnd = double.MinValue;
            int number = bars.Count > 0 ? BarNumberAt(bars[0].Start) - 1 : 0;
            foreach (var bar in bars)
            {
                number++;
                double x = geo.XOf(bar.Start);
                if (bar.Start > 0)
                {
                    using (ctx.PushOpacity(0.35))
                        ctx.FillRectangle(Look.Line, new Rect(Math.Floor(x), 0, 1, lh - 1));
                    ctx.FillRectangle(Look.Line, new Rect(Math.Floor(x), lh, 1, area.Height - lh));
                }
                if (x + 3 < lastLabelEnd) continue;
                var ft = Text(number.ToString(CultureInfo.InvariantCulture), Look.RulerText, 11, tsl.TimeSignatureChangesAt(bar.Start));
                ctx.DrawText(ft, new Point(x + 3, lh + 1));
                lastLabelEnd = x + 3 + ft.Width + 4;
            }

            // Loop brace in upper 18 px lane (Option 4A).
            var (ls, le) = EffectiveLoop();
            if (le > ls)
            {
                double x0 = geo.XOf(ls), x1 = geo.XOf(le);
                if (x1 >= area.X - 6 && x0 <= area.Right + 6)
                {
                    double bw = Math.Max(6, x1 - x0);
                    var brace = new Rect(x0, 2, bw, lh - 5);
                    bool activeLoop = IsLoopActive;
                    IBrush edgeBrush = activeLoop ? StudioTokens.AccentBrush : Look.ControlBorder;
                    using (ctx.PushOpacity(activeLoop ? 0.28 : 0.16))
                        ctx.FillRectangle(activeLoop ? StudioTokens.AccentBrush : Look.HeaderText, brace);
                    ctx.FillRectangle(edgeBrush, new Rect(brace.X, brace.Y, brace.Width, 2));
                    ctx.DrawRectangle(null, PenFor(edgeBrush, 1), brace.Deflate(0.5));

                    double capW = Math.Min(6, Math.Max(2, bw * 0.25));
                    ctx.FillRectangle(edgeBrush, new Rect(brace.X, brace.Y, capW, brace.Height));
                    ctx.FillRectangle(edgeBrush, new Rect(brace.Right - capW, brace.Y, capW, brace.Height));
                    if (activeLoop && capW >= 5)
                    {
                        using var grip = ctx.PushOpacity(0.8);
                        ctx.FillRectangle(StudioTokens.White, new Rect(Math.Floor(brace.X + capW * 0.5), brace.Y + 3, 1, Math.Max(2, brace.Height - 6)));
                        ctx.FillRectangle(StudioTokens.White, new Rect(Math.Floor(brace.Right - capW * 0.5), brace.Y + 3, 1, Math.Max(2, brace.Height - 6)));
                    }

                    if (bw >= 54)
                    {
                        int span = le - ls;
                        int barLen = Math.Max(1, tsl.GetBarLengthAt(ls));
                        string label = span % barLen == 0
                            ? (span / barLen == 1 ? "1 bar" : $"{span / barLen} bars")
                            : $"{span / (double)TicksPerBeat:0.#} beats";
                        var ft = Text(label, activeLoop ? Look.HeaderText : Look.RulerText, 10, activeLoop, Math.Max(1, bw - capW * 2 - 6));
                        double tx = Math.Max(area.X + 4, brace.X + capW + 4);
                        if (tx + ft.Width <= brace.Right - capW - 2)
                            ctx.DrawText(ft, new Point(tx, brace.Y + Math.Max(0, (brace.Height - ft.Height) * 0.5) - 0.5));
                    }
                }
            }
        }

        void DrawTracks(DrawingContext ctx, Rect area, List<(int Start, int Length)> bars)
        {
            using var clip = ctx.PushClip(area);
            ctx.FillRectangle(Look.TrackView, area);

            // The meter grid: a line at each bar, a fainter one at each beat when a beat is wide enough to tell apart.
            double beatWidth = TicksPerBeat * geo.TickWidth;
            foreach (var bar in bars)
            {
                if (beatWidth >= 14)
                {
                    using var faint = ctx.PushOpacity(0.45);
                    for (int t = bar.Start + TicksPerBeat; t < bar.Start + bar.Length; t += TicksPerBeat)
                        ctx.FillRectangle(Look.BarLine, new Rect(Math.Floor(geo.XOf(t)), area.Y, 1, area.Height));
                }
                if (bar.Start > 0) ctx.FillRectangle(Look.BarLine, new Rect(Math.Floor(geo.XOf(bar.Start)), area.Y, 1, area.Height));
            }

            var session = core.SessionCore;
            views.Clear();
            foreach (var row in rows)
            {
                double y = YOf(row);
                if (y + row.Height < area.Y || y > area.Bottom) continue;
                switch (row.Kind)
                {
                    case ArrangementRowKind.Tempo: DrawTempo(ctx, area, row, y); break;
                    case ArrangementRowKind.Markers: DrawMarkers(ctx, area, row, y); break;
                    case ArrangementRowKind.Parameter: DrawParameter(ctx, area, row, y); break;
                    default:
                        if (row.Folded)
                        {
                            foreach (var lane in row.Lanes)
                                foreach (var item in ItemsOf(lane)) DrawFolded(ctx, area, item, y, row.Height);
                        }
                        else
                        {
                            foreach (var item in ItemsOf(row.Lane))
                            {
                                var r = ClipRect(item);
                                if (r.Right < area.X || r.X > area.Right) continue;
                                DrawClip(ctx, r, item);
                            }
                            DrawCrossfades(ctx, row);
                            DrawLoose(ctx, area, row, y);
                            if (row.Param != null) DrawParameter(ctx, area, row, y);
                            if (session != null && session.IsArrangementOverridden(row.Lane))
                            {
                                using var dim = ctx.PushOpacity(0.55);
                                ctx.FillRectangle(Look.Background, new Rect(area.X, y, area.Width, row.Height));
                            }
                        }
                        break;
                }
                ctx.FillRectangle(Look.TrackLine, new Rect(area.X, Math.Floor(y + row.Height), area.Width, 1));
            }
        }

        /// <summary>Break, mute, thru and stop events of a lane: small marks, as the tracker mode keeps them.</summary>
        void DrawLoose(DrawingContext ctx, Rect area, ArrangementRow row, double y)
        {
            foreach (var kv in row.Lane.Events)
            {
                if (kv.Value.Type == SequenceEventType.PlayClip) continue;
                double x = geo.XOf(kv.Key);
                if (x < area.X - 8 || x > area.Right) continue;
                ctx.FillRectangle(Look.Off, new Rect(Math.Floor(x), y + ClipInset, 3, row.Height - 2 * ClipInset));
            }
        }

        readonly record struct ClipBrushes(IBrush Fill, IBrush Highlight, IBrush Shadow, IPen LoopDash, IBrush Note);
        static readonly Dictionary<Color, ClipBrushes> clipBrushCache = new();
        static readonly Dictionary<uint, IPen> cachedPens = new();

        static ClipBrushes BrushesFor(Color colour)
        {
            if (!clipBrushCache.TryGetValue(colour, out var set))
            {
                if (clipBrushCache.Count > 256) clipBrushCache.Clear();
                var fill = new SolidColorBrush(colour).ToImmutable();
                var hi = new SolidColorBrush(Blend(colour, Colors.White, 0.5)).ToImmutable();
                var sh = new SolidColorBrush(Blend(colour, Colors.Black, 0.66)).ToImmutable();
                var dash = new Pen(sh, 1, DashStyle.Dash).ToImmutable();
                clipBrushCache[colour] = set = new ClipBrushes(fill, hi, sh, dash, new SolidColorBrush(NoteShade(colour)).ToImmutable());
            }
            return set;
        }

        /// <summary>
        /// The notes drawn on a clip of this colour (#367): its own hue, darkened on a light clip and lightened on a dark one until it reads
        /// (at least 3:1). One bright green for every clip was lost on the green ones.
        /// </summary>
        internal static Color NoteShade(Color clip)
        {
            var towards = StudioTokens.TextOn(clip);
            for (double f = 0.6; f < 1; f += 0.1)
                if (Blend(clip, towards, f) is var shade && StudioTokens.Contrast(shade, clip) >= 3.2) return shade;
            return towards;
        }

        static IPen PenFor(IBrush brush, double thickness)
        {
            if (brush is ISolidColorBrush sb)
            {
                uint key = sb.Color.ToUInt32() ^ (uint)((int)Math.Round(thickness * 10) * 2654435761u);
                if (!cachedPens.TryGetValue(key, out var pen))
                {
                    if (cachedPens.Count > 128) cachedPens.Clear();
                    cachedPens[key] = pen = new Pen(new SolidColorBrush(sb.Color).ToImmutable(), thickness).ToImmutable();
                }
                return pen;
            }
            return new Pen(brush, thickness);
        }

        void DrawTempo(DrawingContext ctx, Rect area, ArrangementRow row, double y)
        {
            var changes = TempoLane.Changes(Song);
            int bpm0 = changes.Count > 0 && changes[0].Tick == 0 ? changes[0].Bpm : core.BPM;
            var steps = new List<(int Tick, int Bpm)>();
            if (changes.Count == 0 || changes[0].Tick > 0) steps.Add((0, bpm0));
            steps.AddRange(changes);
            int lo = steps.Min(s => s.Bpm), hi = steps.Max(s => s.Bpm);
            if (hi - lo < 20) { lo -= 10; hi += 10; }
            double Y(int bpm) => y + 6 + (row.Height - 12) * (1 - (bpm - lo) / (double)(hi - lo));
            var pen = PenFor(Look.Param, 1.5);
            for (int i = 0; i < steps.Count; i++)
            {
                double x0 = geo.XOf(steps[i].Tick), x1 = i + 1 < steps.Count ? geo.XOf(steps[i + 1].Tick) : area.Right;
                ctx.DrawLine(pen, new Point(x0, Y(steps[i].Bpm)), new Point(x1, Y(steps[i].Bpm)));
                if (i + 1 < steps.Count) ctx.DrawLine(pen, new Point(x1, Y(steps[i].Bpm)), new Point(x1, Y(steps[i + 1].Bpm)));
                if (x0 + 40 > area.X && x0 < area.Right)
                    ctx.DrawText(Text(steps[i].Bpm.ToString(CultureInfo.InvariantCulture), Look.HeaderText, 11), new Point(Math.Max(x0 + 3, area.X + 4), Y(steps[i].Bpm) - 15));      // A-005: from the lane's padding, never under the header
            }
        }

        void DrawMarkers(DrawingContext ctx, Rect area, ArrangementRow row, double y)
        {
            var brush = Look.HeaderText;
            foreach (var (name, tick) in core.MarkerStore?.All ?? Array.Empty<(string, int)>())
            {
                double x = Math.Floor(geo.XOf(tick));
                if (x > area.Right || x + 200 < area.X) continue;
                ctx.FillRectangle(Look.Param, new Rect(x, y + 2, 2, row.Height - 4));
                ctx.DrawText(Text(name, brush, 11), new Point(x + 5, y + 4));
            }
            DrawFlag(ctx, area, geo.XOf(Song.LoopStart), y, row.Height, Look.Loop, "loop", Song.LoopStart != 0);
            DrawFlag(ctx, area, geo.XOf(Song.LoopEnd), y, row.Height, Look.Loop, "", true);
            DrawFlag(ctx, area, geo.XOf(Song.SongEnd), y, row.Height, Look.SongEnd, "end", true);
        }

        void DrawFlag(DrawingContext ctx, Rect area, double x, double y, double h, IBrush brush, string label, bool show)
        {
            if (!show || x < area.X || x > area.Right) return;
            ctx.FillRectangle(brush, new Rect(Math.Floor(x), y, 2, h));
            if (label.Length > 0) ctx.DrawText(Text(label, Look.HeaderText, 10), new Point(x + 4, y + 6));
        }

        void DrawFolded(DrawingContext ctx, Rect area, ClipItem item, double y, double h)
        {
            double x0 = geo.XOf(item.Time), x1 = geo.XOf(item.End);
            if (x1 < area.X || x0 > area.Right) return;
            ctx.FillRectangle(BrushesFor(ColourOf(item.Clip)).Fill, new Rect(x0, y + 8, Math.Max(2, x1 - x0), h - 16));
        }

        void DrawClip(DrawingContext ctx, Rect r, ClipItem item)
        {
            var spec = item.Spec;
            var palette = BrushesFor(ColourOf(spec.Clip));
            var fill = palette.Fill;
            var highlight = palette.Highlight;
            var shadow = palette.Shadow;
            double w = r.Width, h = r.Height;
            bool isSelected = selected != null && selected.Equals(item);
            using var clip = ctx.PushClip(r.Inflate(1));
            using var at = ctx.PushTransform(Matrix.CreateTranslation(r.X, r.Y));
            ctx.FillRectangle(Brushes.Black, new Rect(0, 0, w + 1, h + 1));
            if (h > 1) ctx.FillRectangle(fill, new Rect(1, 1, w - 1, h - 1));
            ctx.FillRectangle(highlight, new Rect(1, 1, w - 2, 1));
            if (h > 3) ctx.FillRectangle(highlight, new Rect(1, 2, 1, h - 3));
            ctx.FillRectangle(shadow, new Rect(2, h - 1, w - 2, 1));
            if (h > 3) ctx.FillRectangle(shadow, new Rect(w - 1, 2, 1, h - 3));

            // The previews and the loop's repeats, a part at a time: a repeat starts with a dashed line.
            var audio = ViewOf(item);
            var segments = item.Actual;
            for (int i = 0; i < segments.Count; i++)
            {
                var s = segments[i];
                double sx = (s.Time - item.Time) * geo.TickWidth, sw = s.Length * geo.TickWidth;
                if (r.X + sx > Bounds.Width || r.X + sx + sw < 0) continue;
                if (i > 0) ctx.DrawLine(palette.LoopDash, new Point(sx, 1), new Point(sx, h - 1));
                if (audio != null) DrawWaveform(ctx, audio, item, s, sx, sw, h, shadow);
                else if (core.Arrangement?.RoleOf(item.Sequence) == LaneRole.Automation) DrawAutomationLine(ctx, spec.Clip, s, sx, sw, h);
                else DrawPreview(ctx, spec.Clip, s, sx, sw, h, palette.Note);
            }
            if (envelopesOn && !automationMode && core.Arrangement?.RoleOf(item.Sequence) != LaneRole.Automation) DrawEnvelopes(ctx, item, segments, h);

            // The name, the loop and the shared badge, in a strip above the preview.
            var textBrush = Look.BlockText ?? Brushes.Black;
            string name = spec.Clip.Name + (segments.Count > 1 ? $" ×{segments.Count}" : "") + (spec.Gain < 1.0 ? $" {Math.Round(spec.Gain * 100)}%" : "");
            // PL1: the name gets the room first; a badge that does not fit beside it shrinks to a small icon, and goes if even that does not fit.
            double badges = 0;
            double nameWidth = Math.Min(Text(name, textBrush, 12).Width, Math.Max(1, w - 12));
            double room = w - 12 - nameWidth;
            int n = UsesOf(spec.Clip);
            if (n > 1) badges += DrawBadge(ctx, w - 4 - badges, 3, $"shared {n}", $"{n}", Look.Param, textBrush, room - badges);
            if (spec.Loop) badges += DrawBadge(ctx, w - 4 - badges, 3, "loop", "\u21BB", Look.Note, textBrush, room - badges);
            if (audio != null && audio.Reverse) badges += DrawBadge(ctx, w - 4 - badges, 3, "rev", "\u25C0", Look.Param, textBrush, room - badges);
            if (audio != null && audio.Audio.Warp == "Off") badges += DrawBadge(ctx, w - 4 - badges, 3, "unwarped", "\u2260", Look.Off, textBrush, room - badges);
            // A-006: a clip that starts left of the tracks' edge writes its name from the visible part.
            double shift = Math.Max(0, Math.Min(SequenceGeometry.HeaderWidth - r.X, w - 24));
            // UX41 (A-035): a name with room for fewer than 3 characters is not drawn (it was "…"); the tooltip says it.
            double labelRoom = w - 12 - badges - shift;
            if (LabelFits(labelRoom))
            {
                ctx.DrawRectangle(Look.NameBack, Look.NameBackPen, new Rect(4.5 + shift, 2.5, Math.Max(0, w - 8 - badges - shift), 15));
                ctx.DrawText(Text(name, textBrush, 12, maxWidth: Math.Max(1, labelRoom)), new Point(6 + shift, 1));
            }

            if (audio != null)
            {
                DrawWarpMarkers(ctx, audio, item, h, highlight);
                DrawAudioDecor(ctx, audio, item, w, h, shadow);
            }
            if (isSelected) ctx.DrawRectangle(null, PenFor(Look.SelectionBorder.Brush, 2), new Rect(1, 1, Math.Max(1, w - 1), Math.Max(1, h - 1)));
        }

        /// <summary>UX41 (A-035), UX61: whether a clip's name has room for at least 2 characters and the ellipsis ("Be…"); a name that does not fit whole ends in the ellipsis, never in a bare cut, and below this room it is not drawn (its tooltip names the clip).</summary>
        internal static bool LabelFits(double room) => room >= Text("ab\u2026", Brushes.Black, 12).Width;

        /// <summary>UX41 (A-035): where the shared badge is drawn on a clip, in the canvas's points (null when the clip is not shared).</summary>
        Rect? SharedBadgeRect(ClipItem item)
        {
            int n = UsesOf(item.Spec.Clip);
            if (n < 2) return null;
            var r = ClipRect(item);
            double bw = Text($"{n}", Brushes.Black, 10, true).Width + 8;
            return new Rect(r.X + r.Width - 4 - bw, r.Y + 3, bw, 13);
        }

        /// <summary>A small pill at the right of a clip's name strip; returns its width with its gap.</summary>
        static double DrawBadge(DrawingContext ctx, double right, double top, string text, string icon, IBrush back, IBrush fore, double room)
        {
            var ft = Text(text, fore, 10, true);
            double w = ft.Width + 8;
            if (w + 3 > room)
            {
                ft = Text(icon, fore, 10, true);      // narrow: the small icon in place of the word
                w = ft.Width + 8;
                if (w + 3 > room) return 0;
            }
            if (right - w < 14) return 0;
            ctx.DrawRectangle(back, Look.EventBorder, new Rect(right - w + 0.5, top + 0.5, w, 13), 3, 3);
            ctx.DrawText(ft, new Point(right - w + 4.5, top));
            return w + 3;
        }

        void DrawPreview(DrawingContext ctx, IClip p, ClipSegment s, double sx, double sw, double h, IBrush note)
        {
            if (p.Length <= 0) return;
            if (!previews.TryGetValue(p, out var marks))
            {
                Watch(p);
                previews[p] = marks = ClipPreview.Of(p);
            }
            if (marks.Length == 0) return;
            var area = new Rect(sx + 1, 19, Math.Max(0, sw - 2), Math.Max(0, h - 21));
            using var clip = ctx.PushClip(area);
            double drawWidth = p.Length * geo.TickWidth;
            double drawHeight = area.Height * 0.9, marginTop = area.Height * 0.05;
            double lineWidth = Math.Max(drawWidth / p.Length, 6);
            double shift = -s.Offset * geo.TickWidth;
            foreach (var m in marks)
            {
                double x = area.X + shift + m.X * drawWidth - 1;
                if (x > area.Right || x + Math.Max(lineWidth, m.Length * drawWidth) < area.X) continue;
                double laneHeight, yy;
                if (m.FixedHeight) { laneHeight = 4; yy = marginTop + m.Lane / (double)m.Lanes * drawHeight; }
                else { double lh = drawHeight / m.Lanes; laneHeight = lh * 0.9; yy = marginTop + 0.1 * lh / 2 + m.Lane / (double)m.Lanes * drawHeight; }
                var brush = m.Kind switch { PreviewKind.Off => Look.Off, PreviewKind.Parameter => Look.Param, _ => note };
                double width = m.Length > 0 ? Math.Max(3, m.Length * drawWidth) : lineWidth;
                ctx.DrawRectangle(brush, Look.EventBorder, new Rect(Math.Round(x) + 0.5, Math.Round(area.Y + yy) + 0.5, width, Math.Max(1, laneHeight)));
            }
        }

        // ------------------------------------------------------------------ the ghost (what a drag would make)

        internal (Rect Rect, string Label)? Ghost
        {
            get
            {
                if (drag is Drag.None or Drag.PendingMove or Drag.FadeIn or Drag.FadeOut or Drag.Gain || dragItem == null) return null;
                var row = RowOf(ghostLane ?? dragItem.Sequence);
                if (row == null) return null;
                var r = new Rect(geo.XOf(ghostTime), YOf(row) + ClipInset, Math.Max(SequenceGeometry.MinBlockWidth, ghostLength * geo.TickWidth), row.Height - 2 * ClipInset);
                string label = drag switch
                {
                    Drag.Move => ghostMode switch { ClipEditor.CopyMode.Independent => "copy", ClipEditor.CopyMode.Linked => "linked copy", _ => "" },
                    Drag.Comp => "comp",
                    Drag.Stretch => "stretch",
                    _ => "",
                };
                return (r, label);
            }
        }

        public double PlayMarkerX => geo.XOf(Song.PlayPosition);

        /// <summary>Daw-modes.md AR5: a track that records shows a red band from where its take began to the play position.</summary>
        internal void DrawRecording(DrawingContext ctx)
        {
            var takes = core.Arrangement?.Takes;
            if (takes == null || !takes.IsRecording) return;
            foreach (var (lane, origin) in takes.Live)
            {
                var row = RowOf(lane);
                if (row == null) continue;
                int to = Math.Max(origin, Song.PlayPosition);
                if (takes.IsLoopRecording) to = Song.LoopEnd;
                double x = geo.XOf(origin);
                var r = new Rect(x, YOf(row) + ClipInset, Math.Max(SequenceGeometry.MinBlockWidth, geo.XOf(to) - x), row.Height - 2 * ClipInset);
                ctx.DrawRectangle(Look.Record, Look.RecordPen, r.Deflate(0.5));
            }
            DrawLiveAudio(ctx, takes);
        }

        /// <summary>NA4b: an audio track that records shows its waveform growing from where the take began (the peaks the audio thread keeps).</summary>
        void DrawLiveAudio(DrawingContext ctx, ArrangementRecorder takes)
        {
            double rate = Math.Max(1, ReBuzzCore.masterInfo?.SamplesPerSec ?? 44100);
            double framesPerTick = rate * 60.0 / (Math.Max(1, core.BPM) * Math.Max(1, core.TPB));
            foreach (var (lane, start, capture) in takes.LiveAudio)
            {
                var row = RowOf(lane);
                if (row == null || capture == null) continue;
                double mid = YOf(row) + row.Height / 2, half = row.Height / 2 - ClipInset - 2;
                int count = capture.PeakCount;
                if (count <= 0) continue;
                double x0 = geo.XOf(start);
                var pen = Look.RecordPen;
                for (double x = Math.Max(x0, SequenceGeometry.HeaderWidth); x < Overlay.Bounds.Width + SequenceGeometry.HeaderWidth + 4096 && x < x0 + 1e6; x += 1)
                {
                    int t0 = (int)geo.TimeAt(x), t1 = (int)geo.TimeAt(x + 1);
                    long f0 = (long)Math.Max(0, (t0 - start) * framesPerTick), f1 = (long)Math.Max(f0 + 1, (Math.Max(t1, t0 + 1) - start) * framesPerTick);
                    int b0 = (int)(f0 >> AudioCapture.PeakShift), b1 = (int)Math.Min(count - 1, f1 >> AudioCapture.PeakShift);
                    if (b0 >= count) break;
                    float peak = 0;
                    for (int b = b0; b <= b1; b++) peak = Math.Max(peak, capture.PeakAt(b));
                    double h = Math.Min(half, Math.Max(1, peak * half));
                    ctx.DrawLine(pen, new Point(x, mid - h), new Point(x, mid + h));
                }
            }
        }

        // ------------------------------------------------------------------ the mouse

        internal string TipAt(Point p)
        {
            if (ParameterRowAt(p.Y) is { } prow && p.X >= SequenceGeometry.HeaderWidth) return ParameterTip(prow, p);
            if (SequenceGeometry.InLoopLane(p))
            {
                string range = $"Loop: {BarBeat(Song.LoopStart)} – {BarBeat(Song.LoopEnd)}";
                return HitLoopBrace(p) switch
                {
                    LoopHit.Start => $"{range}\nDrag: move loop start · Shift: free · Double-click: toggle loop",
                    LoopHit.End => $"{range}\nDrag: move loop end · Shift: free · Double-click: toggle loop",
                    LoopHit.Body => $"{range}\nDrag: slide loop · Double-click: {(core.Looping ? "disable" : "enable")} loop · Shift: free",
                    _ => $"{BarBeat(geo.TimeAt(p.X))}\nDrag: draw a new loop range · Shift: free",
                };
            }
            if (SequenceGeometry.InSeekLane(p)) return $"{BarBeat(geo.TimeAt(p.X))}\nClick or drag: move the play position · Shift: free";
            var (item, part) = ClipAt(p);
            if (item == null) return null;
            if (IsAudioItem(item)) return AudioTip(item, part, p);
            var s = item.Spec;
            if (SharedBadgeRect(item) is { } badge && badge.Inflate(2).Contains(p))
                return $"Shared clip: used in {UsesOf(s.Clip)} places, so an edit here changes all of them.\nMake unique gives this place a clip of its own.";
            string text = $"{s.Clip.Name} · {BarBeat(item.Time)} · {item.End - item.Time} ticks";
            if (UsesOf(s.Clip) > 1) text += $"\nShared by {UsesOf(s.Clip)} places: Make unique gives this place a clip of its own";
            text += part switch
            {
                BlockPart.LeftEdge => "\nDrag: trim the start",
                BlockPart.RightEdge => s.Loop ? "\nDrag: trim the end, or repeat the loop" : "\nDrag: trim the end",
                _ => "\nDrag: move · Ctrl/Cmd-drag: copy · Alt-drag: linked copy · Shift: no snap",
            };
            return text;
        }

        string shownTip;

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
                kind = PointerUpdateKind.RightButtonPressed;

            if (kind == PointerUpdateKind.RightButtonPressed)
            {
                var (hit, _) = ClipAt(p);
                if (hit != null)
                {
                    Select(hit);
                    MoveCursor(Snap(geo.TimeAt(p.X), mods.HasFlag(KeyModifiers.Shift)), hit.Sequence);
                }
                else if (LaneRowAt(p.Y) is { } lr) MoveCursor(Snap(geo.TimeAt(p.X), true), lr.Lane);
                return;
            }
            if (kind != PointerUpdateKind.LeftButtonPressed) return;

            if (SequenceGeometry.InLoopLane(p))
            {
                var hit = HitLoopBrace(p);
                if (e.ClickCount == 2 && hit != LoopHit.None)
                {
                    TransportEdits.SetLooping(core, !core.Looping);
                    InvalidateVisual();
                    Overlay.InvalidateVisual();
                    return;
                }
                pressPoint = p;
                loopDragStart = Song.LoopStart;
                loopDragEnd = Song.LoopEnd;
                loopDragSpan = Math.Max(1, Song.LoopEnd - Song.LoopStart);
                loopDragMoved = false;
                if (hit == LoopHit.Start) drag = Drag.LoopStart;
                else if (hit == LoopHit.End) drag = Drag.LoopEnd;
                else if (hit == LoopHit.Body)
                {
                    drag = Drag.LoopMove;
                    loopDragAnchor = geo.TimeAt(p.X) - Song.LoopStart;
                }
                else
                {
                    drag = Drag.LoopDraw;
                    loopDragAnchor = Snap(geo.TimeAt(p.X), mods.HasFlag(KeyModifiers.Shift));
                    loopDragStart = loopDragAnchor;
                    loopDragEnd = loopDragAnchor;
                }
                e.Pointer.Capture(this);
                InvalidateVisual();
                Overlay.InvalidateVisual();
                return;
            }
            if (SequenceGeometry.InSeekLane(p))
            {
                Song.PlayPosition = Snap(geo.TimeAt(p.X), mods.HasFlag(KeyModifiers.Shift));
                drag = Drag.Seek;
                e.Pointer.Capture(this);
                Overlay.InvalidateVisual();
                return;
            }
            if (!SequenceGeometry.InTracks(p)) return;

            if (ParameterRowAt(p.Y) is { } paramRow)
            {
                Select(null);
                ParameterPressed(e, paramRow, p, mods);
                return;
            }
            var (item, part) = ClipAt(p);
            var laneRow = LaneRowAt(p.Y);
            bool fine = mods.HasFlag(KeyModifiers.Shift);
            if (e.ClickCount == 2 && !mods.HasFlag(CommandKey) && !mods.HasFlag(KeyModifiers.Alt))
            {
                if (item != null)
                {
                    Select(item);
                    if (TryOpenEnvelope(item, p)) return;
                    ClipOpened?.Invoke(item.Clip);
                }
                else if (laneRow?.Lane != null)
                {
                    DrawAt(laneRow.Lane, Snap(geo.TimeAt(p.X), fine));
                }
                return;
            }

            pressPoint = p;
            if (item != null && HandleAt(item, p) is var audioHandle && audioHandle != AudioHandle.None)
            {
                // An audio clip's fade corners and gain handle.
                BeginAudioHandleDrag(item, audioHandle, p, e);
                return;
            }
            if (item != null && fine && core.Arrangement?.RoleOf(item.Sequence) == LaneRole.Take && core.Arrangement.Takes.MainLaneOf(item.Sequence.Machine) is { } mainLane && RowOf(mainLane) != null)
            {
                // Daw-modes.md §4.4, AR5: Shift-drag on a take lane picks a range of the take (a click, the bar) to comp onto the main lane.
                Select(item);
                dragItem = item;
                compFrom = Snap(geo.TimeAt(p.X), false);
                compMoved = false;
                var (barStart, barEnd) = BarAround(compFrom);
                ghostTime = Math.Max(barStart, item.Time);
                ghostLength = Math.Max(1, Math.Min(barEnd, item.End) - ghostTime);
                ghostLane = mainLane;
                drag = Drag.Comp;
                e.Pointer.Capture(this);
                Overlay.InvalidateVisual();
                return;
            }
            if (item != null)
            {
                Select(item);
                MoveCursor(Snap(geo.TimeAt(p.X), fine), item.Sequence);     // where the click was: what Split cuts at
                dragItem = item;
                ghostTime = item.Time;
                ghostLength = item.End - item.Time;
                ghostLane = item.Sequence;
                ghostMode = ClipEditor.CopyMode.Move;
                grabOffset = geo.TimeAt(p.X) - item.Time;
                // Alt on the right edge of an audio clip stretches it (warps the audio to fill); on its loop's edge it repeats the loop, as for any clip.
                bool stretch = part == BlockPart.RightEdge && mods.HasFlag(KeyModifiers.Alt) && IsAudioItem(item) && !item.Spec.Loop;
                drag = stretch ? Drag.Stretch : part switch { BlockPart.LeftEdge => Drag.TrimLeft, BlockPart.RightEdge => Drag.TrimRight, _ => Drag.PendingMove };
                e.Pointer.Capture(this);
                Overlay.InvalidateVisual();
                return;
            }
            Select(null);
            if (laneRow?.Lane != null) MoveCursor(Snap(geo.TimeAt(p.X), true), laneRow.Lane);
            InvalidateVisual();
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            var p = e.GetPosition(this);
            var mods = e.KeyModifiers;
            if (ParameterMoved(p, mods)) return;
            if (drag == Drag.None)
            {
                string tip = TipAt(p);
                if (tip != shownTip)
                {
                    shownTip = tip;
                    ToolTip.SetTip(this, tip);
                }
                var (over, part) = ClipAt(p);
                if (!ReferenceEquals(over, hover) && !(over != null && over.Equals(hover)))
                {
                    hover = over;
                    InvalidateVisual();
                }
                Cursor = SequenceGeometry.InLoopLane(p)
                    ? HitLoopBrace(p) switch
                    {
                        LoopHit.Start or LoopHit.End => new Cursor(StandardCursorType.SizeWestEast),
                        LoopHit.Body => new Cursor(StandardCursorType.Hand),
                        _ => new Cursor(StandardCursorType.Cross),
                    }
                    : SequenceGeometry.InSeekLane(p)
                        ? new Cursor(StandardCursorType.Hand)
                        : HandleAt(over, p) switch
                        {
                            AudioHandle.Gain => new Cursor(StandardCursorType.SizeNorthSouth),
                            AudioHandle.FadeIn or AudioHandle.FadeOut => new Cursor(StandardCursorType.SizeWestEast),
                            _ => part is BlockPart.LeftEdge or BlockPart.RightEdge ? new Cursor(StandardCursorType.SizeWestEast) : Cursor.Default,
                        };
                return;
            }
            bool fine = mods.HasFlag(KeyModifiers.Shift);
            switch (drag)
            {
                case Drag.Seek:
                    Song.PlayPosition = Snap(geo.TimeAt(p.X), fine);
                    Overlay.InvalidateVisual();
                    return;
                case Drag.LoopStart:
                    {
                        int minStep = fine ? 1 : TicksPerBeat;
                        int maxStart = Math.Max(0, Song.LoopEnd - minStep);
                        int t = Math.Clamp(Snap(geo.TimeAt(p.X), fine), 0, maxStart);
                        if (t != loopDragStart) loopDragMoved = true;
                        loopDragStart = t;
                        loopDragEnd = Song.LoopEnd;
                        InvalidateVisual();
                        Overlay.InvalidateVisual();
                        return;
                    }
                case Drag.LoopEnd:
                    {
                        int minStep = fine ? 1 : TicksPerBeat;
                        int t = Math.Max(Song.LoopStart + minStep, Snap(geo.TimeAt(p.X), fine));
                        if (t != loopDragEnd) loopDragMoved = true;
                        loopDragStart = Song.LoopStart;
                        loopDragEnd = t;
                        InvalidateVisual();
                        Overlay.InvalidateVisual();
                        return;
                    }
                case Drag.LoopMove:
                    {
                        if (!loopDragMoved && Math.Abs(p.X - pressPoint.X) < 3) return;
                        int t = Math.Max(0, Snap(geo.TimeAt(p.X) - loopDragAnchor, fine));
                        loopDragMoved = true;
                        loopDragStart = t;
                        loopDragEnd = t + loopDragSpan;
                        InvalidateVisual();
                        Overlay.InvalidateVisual();
                        return;
                    }
                case Drag.LoopDraw:
                    {
                        if (!loopDragMoved && Math.Abs(p.X - pressPoint.X) < 3) return;
                        loopDragMoved = true;
                        int cur = Snap(geo.TimeAt(p.X), fine);
                        int minStep = fine ? 1 : TicksPerBeat;
                        int a = Math.Min(loopDragAnchor, cur), b = Math.Max(loopDragAnchor, cur);
                        loopDragStart = Math.Max(0, a);
                        loopDragEnd = Math.Max(loopDragStart + minStep, b);
                        InvalidateVisual();
                        Overlay.InvalidateVisual();
                        return;
                    }
                case Drag.PendingMove:
                    if (Math.Abs(p.X - pressPoint.X) < 3 && Math.Abs(p.Y - pressPoint.Y) < 3) return;
                    drag = Drag.Move;
                    goto case Drag.Move;
                case Drag.Move:
                    ghostTime = Snap(geo.TimeAt(p.X) - grabOffset, fine);
                    // An audio clip may go to the lane of another Neo Audio track too (it gets a clip there); Alt copies it, as Ctrl/Cmd does.
                    bool audioClip = IsAudioItem(dragItem);
                    if (LaneRowAt(p.Y)?.Lane is { } lane && (lane.Machine == dragItem.Sequence.Machine ||
                        (audioClip && lane.Machine != null && ReBuzz.Core.Session.SessionLayout.IsClipPlayer(lane.Machine) && core.Arrangement?.RoleOf(lane) != LaneRole.Automation))) ghostLane = lane;
                    ghostMode = mods.HasFlag(CommandKey) || (audioClip && mods.HasFlag(KeyModifiers.Alt)) ? ClipEditor.CopyMode.Independent : mods.HasFlag(KeyModifiers.Alt) ? ClipEditor.CopyMode.Linked : ClipEditor.CopyMode.Move;
                    ghostLength = dragItem.Spec.Segments().Sum(s => s.Length);
                    break;
                case Drag.Comp:
                    {
                        if (!compMoved && Math.Abs(p.X - pressPoint.X) < 3) return;
                        compMoved = true;
                        int t = Snap(geo.TimeAt(p.X), false);
                        int from = Math.Max(Math.Min(compFrom, t), dragItem.Time), to = Math.Min(Math.Max(compFrom, t), dragItem.End);
                        ghostTime = from;
                        ghostLength = Math.Max(TicksPerBeat, to - from);
                        break;
                    }
                case Drag.TrimLeft:
                    {
                        int t = Snap(geo.TimeAt(p.X), fine);
                        t = Math.Min(t, dragItem.End - 1);
                        if (t < dragItem.Time) t = Math.Max(t, dragItem.Time - dragItem.Spec.Start);
                        ghostTime = Math.Max(0, t);
                        ghostLength = dragItem.End - ghostTime;
                        break;
                    }
                case Drag.TrimRight:
                    {
                        int t = Math.Max(dragItem.Time + 1, Snap(geo.TimeAt(p.X), fine));
                        ghostTime = dragItem.Time;
                        ghostLength = Math.Min(t - dragItem.Time, dragItem.Spec.MaxLength);
                        break;
                    }
                case Drag.Stretch:
                    {
                        int t = Math.Max(dragItem.Time + 1, Snap(geo.TimeAt(p.X), fine));
                        ghostTime = dragItem.Time;
                        ghostLength = t - dragItem.Time;
                        break;
                    }
                case Drag.FadeIn:
                case Drag.FadeOut:
                case Drag.Gain:
                    MoveAudioHandle(p, fine);
                    return;
            }
            Overlay.InvalidateVisual();
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            var p = e.GetPosition(this);
            var button = e.InitialPressMouseButton;
            bool macRight = OperatingSystem.IsMacOS() && button == MouseButton.Left && e.KeyModifiers.HasFlag(KeyModifiers.Control) && drag == Drag.None && pdrag == PDrag.None;
            if (pdrag != PDrag.None)
            {
                if (button != MouseButton.Left) return;
                ParameterReleased(true);
                e.Pointer.Capture(null);
                e.Handled = true;
                return;
            }
            if (drag != Drag.None)
            {
                if (button != MouseButton.Left) return;
                EndDrag(true);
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
            if (pdrag != PDrag.None) ParameterReleased(false);
            if (drag != Drag.None) EndDrag(false);
        }

        void EndDrag(bool commit)
        {
            var d = drag;
            drag = Drag.None;
            var item = dragItem;
            dragItem = null;
            if (d is Drag.LoopStart or Drag.LoopEnd or Drag.LoopMove or Drag.LoopDraw)
            {
                if (commit && loopDragMoved && loopDragEnd > loopDragStart)
                    CommitLoop(loopDragStart, loopDragEnd, enableLoop: d == Drag.LoopDraw);
                InvalidateVisual();
                Overlay.InvalidateVisual();
                return;
            }
            if (d == Drag.Seek)
            {
                Overlay.InvalidateVisual();
                return;
            }
            if (commit && item != null)
            {
                string why = d switch
                {
                    Drag.Move => ghostTime != item.Time || ghostLane != item.Sequence || ghostMode != ClipEditor.CopyMode.Move
                        ? editor.Move(item, ghostLane ?? item.Sequence, ghostTime, ghostMode) : null,
                    Drag.TrimLeft => editor.TrimLeft(item, ghostTime),
                    Drag.TrimRight => editor.TrimRight(item, ghostTime + ghostLength),
                    Drag.Stretch => editor.Stretch(item, ghostTime + ghostLength),
                    Drag.FadeIn => editor.Fade(item, (int)dragFade, null),
                    Drag.FadeOut => editor.Fade(item, null, (int)dragFade),
                    Drag.Gain => editor.SetGain(item, dragDb),
                    Drag.Comp => editor.Comp(item.Sequence, ghostTime, ghostTime + ghostLength, ghostLane),
                    _ => null,
                };
                SetStatus(why);
                if (why == null && d == Drag.Move)
                {
                    Changed();
                    var moved = ItemsOf(ghostLane ?? item.Sequence).FirstOrDefault(i => i.Time == ghostTime);
                    if (moved != null) Select(moved);
                }
            }
            Changed();
        }

        /// <summary>A double click on an empty place: a clip and its clip (the session's clip length, shorter where the next clip starts).</summary>
        public void DrawAt(ISequence lane, int time)
        {
            int length = core.SessionLayout?.NewClipLength ?? TicksPerBeat * 4;
            SetStatus(editor.Draw(lane, time, length, out var made));
            Changed();
            if (made != null)
            {
                var item = ItemsOf(lane).FirstOrDefault(i => ReferenceEquals(i.Clip, made));
                if (item != null) Select(item);
            }
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            base.OnPointerWheelChanged(e);
            var p = e.GetPosition(this);
            if (e.KeyModifiers.HasFlag(CommandKey) || e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                wheelZoom += e.Delta.Y / 2;
                int steps = (int)Math.Truncate(wheelZoom / SequenceGeometry.TickWidthStep);
                if (steps != 0)
                {
                    wheelZoom -= steps * SequenceGeometry.TickWidthStep;
                    SetZoom(geo.TickWidth + steps * SequenceGeometry.TickWidthStep, Math.Max(SequenceGeometry.HeaderWidth, p.X));
                }
            }
            else
            {
                var d = e.Delta;
                if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && d.X == 0) d = new Vector(d.Y, 0);
                ScrollTo(geo.ScrollX - d.X * 50, geo.ScrollY - d.Y * ArrangementLayout.LaneHeight / 2);
            }
            e.Handled = true;
        }

        void OnPinch(object sender, PointerDeltaEventArgs e)
        {
            SetZoom(geo.TickWidth * (1 + e.Delta.X), Math.Max(SequenceGeometry.HeaderWidth, e.GetPosition(this).X));
            e.Handled = true;
        }

        // ------------------------------------------------------------------ the clip commands (menu and keys)

        ClipCopy clipboard;

        public bool HasClipboard => clipboard != null;

        bool Run(string why)
        {
            SetStatus(why);
            Changed();
            return why == null;
        }

        /// <summary>Re-selects the clip that starts at a time on a lane after an edit.</summary>
        void Reselect(ISequence lane, int time)
        {
            var item = ItemsOf(lane).FirstOrDefault(i => i.Time == time) ?? ItemsOf(lane).FirstOrDefault(i => i.Time < time && i.End > time);
            Select(item);
        }

        public bool SplitAtCursor()
        {
            if (selected == null || cursorTime <= selected.Time || cursorTime >= selected.End)
            {
                SetStatus("Put the cursor inside the clip to split it there (click in the lane, or the ruler).");
                return false;
            }
            var lane = selected.Sequence;
            int at = cursorTime;
            bool ok = Run(editor.Split(selected, at));
            if (ok) Reselect(lane, at);
            return ok;
        }

        public bool JoinWithNext()
        {
            if (selected == null) return false;
            var next = ItemsOf(selected.Sequence).FirstOrDefault(i => i.Time == selected.End);
            if (next == null) { SetStatus("There's no clip right after this one."); return false; }
            var lane = selected.Sequence;
            int time = selected.Time;
            bool ok = Run(editor.Join(selected, next));
            if (ok) Reselect(lane, time);
            return ok;
        }

        public bool ToggleLoop()
        {
            if (selected == null) return false;
            var lane = selected.Sequence;
            int time = selected.Time;
            bool ok = Run(editor.SetLoop(selected, !selected.Spec.Loop));
            if (ok) Reselect(lane, time);
            return ok;
        }

        public bool MakeUnique()
        {
            if (selected == null) return false;
            var lane = selected.Sequence;
            int time = selected.Time;
            bool ok = Run(editor.MakeUnique(selected));
            if (ok) Reselect(lane, time);
            return ok;
        }

        public bool DeleteSelected()
        {
            if (selected == null) return false;
            bool ok = Run(editor.Delete(selected));
            if (ok) Select(null);
            return ok;
        }

        public bool DuplicateSelected()
        {
            if (selected == null) return false;
            var lane = selected.Sequence;
            int at = selected.End;
            bool ok = Run(editor.Duplicate(selected));
            if (ok) Reselect(lane, at);
            return ok;
        }

        public bool CopySelected()
        {
            if (selected == null) return false;
            clipboard = editor.CopyOf(selected);
            return true;
        }

        /// <summary>Paste: an independent copy at the cursor, on the cursor's lane (or the clip's machine's first one).</summary>
        public bool PasteAtCursor()
        {
            if (clipboard == null) return false;
            bool audioClip = editor.IsAudio(clipboard.Clip);
            var lane = cursorLane?.Machine == clipboard.Clip.Machine || (audioClip && cursorLane?.Machine != null && ReBuzz.Core.Session.SessionLayout.IsClipPlayer(cursorLane.Machine))
                ? cursorLane : Song.Sequences.FirstOrDefault(s => s.Machine == clipboard.Clip.Machine);
            if (lane == null) { SetStatus("The clip's machine has no lane."); return false; }
            int at = Snap(cursorTime, false);
            bool ok = Run(editor.Paste(clipboard, lane, at));
            if (ok) Reselect(lane, at);
            return ok;
        }

        /// <summary>Puts an existing clip at the cursor as a clip (shared with its other places).</summary>
        public bool PlaceAtCursor(IClip clip)
        {
            var lane = cursorLane?.Machine == clip?.Machine ? cursorLane : Song.Sequences.FirstOrDefault(s => s.Machine == clip?.Machine);
            if (lane == null) { SetStatus("That clip's machine has no lane."); return false; }
            int at = Snap(cursorTime, false);
            bool ok = Run(editor.Place(lane, clip, at));
            if (ok) Reselect(lane, at);
            return ok;
        }

        /// <summary>The bar around a tick (start and end, in ticks).</summary>
        (int Start, int End) BarAround(int tick)
        {
            foreach (var (start, length) in core.SongMeter.GetBars(tick + 2048))
                if (tick >= start && tick < start + length) return (start, start + Math.Max(1, length));
            return (tick, tick + TicksPerBeat);
        }

        /// <summary>Comp (daw-modes.md §4.4, AR5): the bar at the cursor of the selected take (or the take under the cursor) goes on the machine's main lane.</summary>
        public bool CompAtCursor()
        {
            var take = selected != null && core.Arrangement.RoleOf(selected.Sequence) == LaneRole.Take
                ? selected
                : ItemsOf(cursorLane).FirstOrDefault(i => core.Arrangement.RoleOf(i.Sequence) == LaneRole.Take && i.Time <= cursorTime && cursorTime < i.End);
            if (take == null) { SetStatus("Select a take (on a take lane), or put the cursor on one, to comp its bar."); return false; }
            var main = core.Arrangement.Takes.MainLaneOf(take.Sequence.Machine);
            if (main == null) { SetStatus("The machine has no main lane."); return false; }
            var (start, end) = BarAround(Math.Clamp(cursorTime, take.Time, take.End - 1));
            return Run(editor.Comp(take.Sequence, Math.Max(start, take.Time), Math.Min(end, take.End), main));
        }

        /// <summary>Launches the selected clip in the Session View, on its lane's track.</summary>
        public bool LaunchSelected() => selected != null && Run(core.Arrangement.Links.Launch(selected));

        /// <summary>Gives the selected clip's clip to a slot of its machine's session track.</summary>
        public bool SendSelectedToSession()
        {
            if (selected == null) return false;
            return Run(core.Arrangement.Links.ToSlot(selected, out _, out _));
        }

        public void ClearSelection()
        {
            if (selected != null) Select(null);
        }

        public bool HandleKey(Key key, KeyModifiers mods)
        {
            bool none = mods == KeyModifiers.None, ctrl = mods == KeyModifiers.Control;
            if (PointKey(key, mods)) return true;
            if (none)
            {
                switch (key)
                {
                    case Key.Delete:
                    case Key.Back: return DeleteSelected();
                    case Key.S: return SplitAtCursor();
                    case Key.J: return JoinWithNext();
                    case Key.L: return ToggleLoop();
                    case Key.U: return MakeUnique();
                    case Key.R when IsAudioSelected: return ReverseSelected();
                    case Key.C: return CompAtCursor();
                    case Key.E: Envelopes = !Envelopes; return true;
                    case Key.A: AutomationMode = !AutomationMode; return true;
                    case Key.OemPlus or Key.Add: ZoomBy(1); return true;
                    case Key.OemMinus or Key.Subtract: ZoomBy(-1); return true;
                    case Key.Return when selected != null: ClipDoubleClicked?.Invoke(selected.Clip); return true;
                    case Key.P when selected != null: ClipOpened?.Invoke(selected.Clip); return true;
                    case Key.Escape: ClearSelection(); return true;
                    case Key.Right: MoveCursor(cursorTime + TicksPerBeat, null); return true;
                    case Key.Left: MoveCursor(cursorTime - TicksPerBeat, null); return true;
                    case Key.Down: return StepLane(1);
                    case Key.Up: return StepLane(-1);
                }
            }
            else if (ctrl)
            {
                switch (key)
                {
                    case Key.E: return SplitAtPlayhead();
                    case Key.J: return ConsolidateSelected();
                    case Key.D: return DuplicateSelected();
                    case Key.C: return CopySelected();
                    case Key.V: return PasteAtCursor();
                    case Key.X: return CopySelected() && DeleteSelected();
                }
            }
            return false;
        }

        bool StepLane(int delta)
        {
            var lanes = rows.Where(r => r.Lane != null).Select(r => r.Lane).ToList();
            int i = lanes.IndexOf(cursorLane);
            if (lanes.Count == 0) return false;
            cursorLane = lanes[Math.Clamp(i + delta, 0, lanes.Count - 1)];
            if (selected != null) Select(null);
            Overlay.InvalidateVisual();
            SelectionChanged?.Invoke();
            return true;
        }
    }

    /// <summary>The layer above the arrangement: the cursor, a drag's ghost, the loop and song end lines and the play position.</summary>
    internal sealed class ArrangementOverlay : Control
    {
        readonly ArrangementCanvas canvas;

        static SequenceLook Look => StudioTheme.Sequence;

        public ArrangementOverlay(ArrangementCanvas canvas)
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
            double hw = SequenceGeometry.HeaderWidth, rh = SequenceGeometry.RulerHeight;
            var tracks = new Rect(hw, rh, Math.Max(0, size.Width - hw), Math.Max(0, size.Height - rh));
            var timeline = new Rect(hw, 0, Math.Max(0, size.Width - hw), size.Height);
            var (loopStart, loopEnd) = canvas.EffectiveLoop();
            bool loopOn = canvas.IsLoopActive;

            using (ctx.PushClip(tracks))
            {
                if (loopOn && loopEnd > loopStart)
                {
                    double lx0 = geo.XOf(loopStart), lx1 = geo.XOf(loopEnd);
                    if (lx1 > tracks.X && lx0 < tracks.Right)
                    {
                        using var wash = ctx.PushOpacity(0.06);
                        ctx.FillRectangle(StudioTokens.AccentBrush, new Rect(lx0, tracks.Y, Math.Max(0, lx1 - lx0), tracks.Height));
                    }
                }
                if (canvas.CursorLane != null && canvas.RowOf(canvas.CursorLane) is { } row)
                {
                    double y = canvas.YOf(row);
                    ctx.FillRectangle(canvas.IsActive ? Look.Cursor : Look.CursorInactive, new Rect(tracks.X, y, tracks.Width, row.Height));
                    ctx.FillRectangle(Look.Param, new Rect(Math.Floor(geo.XOf(canvas.CursorTime)), y, 1, row.Height));
                }
                canvas.DrawRecording(ctx);
                canvas.DrawDrop(ctx, tracks);
                if (canvas.Ghost is { } g)
                {
                    ctx.DrawRectangle(Look.ResizeFill, Look.ResizePen, g.Rect.Deflate(0.5));
                    if (g.Label.Length > 0)
                        ctx.DrawText(new FormattedText(g.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI, Arial")), 12, Look.HeaderText), new Point(g.Rect.X + 4, g.Rect.Y + 2));
                }
            }

            using (ctx.PushClip(timeline))
            {
                var loopBrush = loopOn ? StudioTokens.AccentBrush : Look.Loop;
                double lineTop = SequenceGeometry.LoopLaneHeight;
                if (loopStart != 0 || loopOn) Line(ctx, geo.XOf(loopStart), loopBrush, lineTop, size.Height - lineTop);
                Line(ctx, geo.XOf(loopEnd), loopBrush, lineTop, size.Height - lineTop);
                Line(ctx, geo.XOf(song.SongEnd), Look.SongEnd, lineTop, size.Height - lineTop);
                double x = Math.Floor(canvas.PlayMarkerX);
                ctx.FillRectangle(Look.PlayEdge, new Rect(x - 1, lineTop, 4, size.Height - lineTop));
                ctx.FillRectangle(Look.Play, new Rect(x, lineTop, 2, size.Height - lineTop));
            }
        }

        static void Line(DrawingContext ctx, double x, IBrush brush, double top, double height) => ctx.FillRectangle(brush, new Rect(Math.Floor(x), top, 1, Math.Max(0, height)));
    }
}
