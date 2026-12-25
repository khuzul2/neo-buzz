// Fork (docs/specs/studio-mvp.md S6): the clip grid on Avalonia, a port of the WPF editor's
// ClipControl.xaml and its code-drawn ColumnRenderer (BeatVisual): column set headers, row
// numbers, the beats of each column set side by side, and on top of them the cursor row, the
// selection, the cursor and the play position. Drawn in layers, as WPF does: the beats redraw when
// values change or the view scrolls, the overlay when the cursor moves or the song plays. Only the
// beats and column sets in view are drawn. Input goes to the toolkit-free ClipControl.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BuzzGUI.Interfaces;
using WDE.ModernPatternEditor.ColumnRenderer;
using Control = Avalonia.Controls.Control;

namespace WDE.ModernPatternEditor.AvaloniaView
{
    // Avalonia's, not the portable editor's stand-in (PortableShims.cs).
    using Color = Avalonia.Media.Color;

    /// <summary>The grid: header, row numbers, and the scrolled beats with their overlay.</summary>
    public sealed partial class ClipGridView : Grid
    {
        internal const double SetLabelHeight = 34;
        internal const double ColumnLabelHeight = 32;        // two lines of 11 pt (ux-overhaul.md P3c)
        internal const double LaneToggleHeight = 16;         // the row under the column names that holds each column's lane toggle (T2)

        internal readonly ClipEditor Editor;
        internal readonly ClipControl Controller;
        internal ClipFont Font { get; private set; } = new ClipFont();
        internal GridLayout Layout { get; private set; }

        internal readonly ScrollViewer Scroller;
        public ClipBody Body { get; }
        readonly OverlayLayer overlay;
        readonly RowNumberStrip rowNumbers;
        readonly HeaderStrip header;
        readonly Panel content;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        readonly HashSet<ParameterColumnSet> watched = new();
        readonly List<Visual> watchedAncestors = new();
        bool attached;
        bool released;

        /// <summary>Whether the 50 Hz playhead timer is currently enabled (for tests).</summary>
        public bool IsPlayTimerEnabled => timer.IsEnabled;

        /// <summary>How many timer ticks ran while attached (for tests).</summary>
        public int TimerTicks { get; private set; }

        /// <summary>The clip position the play cursor shows (clip time; int.MinValue: none).</summary>
        internal int PlayPosition { get; private set; } = int.MinValue;

        /// <summary>
        /// Fork (ux-overhaul.md P3c): the clip ticks in a bar of the song at this clip's place, for the bar rules (the studio
        /// sets it from the song's time signatures); null: four beats.
        /// </summary>
        public Func<int> BarTicksSource { get; set; }

        internal int BarTicks => Math.Max(1, BarTicksSource?.Invoke() ?? 4 * ClipControl.BUZZ_TICKS_PER_BEAT);

        /// <summary>
        /// Fork (ux-overhaul.md P3c, decision 54): with Centered scrolling the beats have half the view of empty room above and
        /// below, so the first and the last row can reach the middle; <see cref="Offset"/> leaves it out.
        /// </summary>
        double pad;

        public ClipGridView(ClipEditor editor)
        {
            Editor = editor;
            Controller = editor.Control;
            ColumnDefinitions = new ColumnDefinitions("Auto,*");
            RowDefinitions = new RowDefinitions("Auto,*");
            ClipToBounds = true;

            Body = new ClipBody(this);
            overlay = new OverlayLayer(this) { IsHitTestVisible = false };
            content = new Panel { Children = { Body, overlay }, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            Scroller = new ScrollViewer
            {
                Content = content,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Visible,
                VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
                Background = ClipTheme.ElementBackground,
            };
            rowNumbers = new RowNumberStrip(this);
            header = new HeaderStrip(this);

            var headerBorder = Element(header, new Thickness(4, 1, 4, 0));
            SetRow(headerBorder, 0);
            SetColumn(headerBorder, 1);
            var rowBorder = Element(rowNumbers, new Thickness(4, 1, 0, 1));
            SetRow(rowBorder, 1);
            SetColumn(rowBorder, 0);
            var bodyBorder = Element(Scroller, new Thickness(4, 1, 4, 1));
            SetRow(bodyBorder, 1);
            SetColumn(bodyBorder, 1);
            Children.Add(headerBorder);
            Children.Add(rowBorder);
            Children.Add(bodyBorder);

            Scroller.ScrollChanged += (s, e) =>
            {
                UpdatePad();
                RaiseLaneView();
                if (Controller.Clip != null) Controller.Clip.ScrollPosition = Offset.Y;
                Body.InvalidateVisual();
                header.InvalidateVisual();
                rowNumbers.InvalidateVisual();
            };

            Scroller.SizeChanged += (s, e) => UpdatePad();
            Scroller.PropertyChanged += (s, e) =>
            {
                if (e.Property != ScrollViewer.ViewportProperty) return;
                UpdatePad();
                // The view's size changed (first layout, a resize): the cursor row goes back to the middle.
                if (Centered && Layout != null && Controller.Clip != null && PlayPosition == int.MinValue && Scroller.Viewport.Height > 0)
                    Dispatcher.UIThread.Post(() => CenterOn(Layout.GetFieldRect(Controller.Clip.CursorPosition)));
            };
            Controller.ClipShown += Relayout;
            Controller.CursorMoved += OnCursorMoved;
            Controller.SelectionChanged += overlay.InvalidateVisual;
            Controller.Invalidated += InvalidateAll;
            ClipEditor.Settings.PropertyChanged += Settings_PropertyChanged;
            BuzzGUI.Common.NoteNames.Changed += OnNoteNames;
            BuzzGUI.Common.ValueDisplay.Changed += OnValueDisplay;

            timer.Tick += (s, e) =>
            {
                if (!IsEffectivelyVisible) { timer.Stop(); return; }
                TimerTicks++;
                TimerUpdate();
            };
            AttachedToVisualTree += (s, e) =>
            {
                attached = true;
                WatchAncestors();
                UpdateTimer();
            };
            DetachedFromVisualTree += (s, e) =>
            {
                attached = false;
                UnwatchAncestors();
                timer.Stop();
            };

            Relayout();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsVisibleProperty) UpdateTimer();
        }

        void OnAncestorPropertyChanged(object sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == IsVisibleProperty) UpdateTimer();
        }

        void WatchAncestors()
        {
            UnwatchAncestors();
            for (var v = this.GetVisualParent(); v != null; v = v.GetVisualParent())
            {
                v.PropertyChanged += OnAncestorPropertyChanged;
                watchedAncestors.Add(v);
            }
        }

        void UnwatchAncestors()
        {
            foreach (var v in watchedAncestors) v.PropertyChanged -= OnAncestorPropertyChanged;
            watchedAncestors.Clear();
        }

        void UpdateTimer()
        {
            bool want = attached && !released && IsEffectivelyVisible;
            if (want)
            {
                if (!timer.IsEnabled)
                {
                    TimerUpdate();
                    timer.Start();
                }
            }
            else if (timer.IsEnabled)
            {
                timer.Stop();
            }
        }

        static Border Element(Control child, Thickness margin) => new Border
        {
            Child = child,
            Margin = margin,
            BorderBrush = ClipTheme.ElementBorder,
            BorderThickness = new Thickness(1),
            Background = ClipTheme.ElementBackground,
        };

        void Settings_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case "FontFamily":
                case "FontSize":
                case "FontStyle":
                case "FontWeight":
                    Font = new ClipFont();
                    Relayout();
                    break;
                default:
                    Relayout();
                    break;
            }
        }

        internal void Release()
        {
            released = true;
            UnwatchAncestors();
            timer.Stop();
            Controller.ClipShown -= Relayout;
            Controller.CursorMoved -= OnCursorMoved;
            Controller.SelectionChanged -= overlay.InvalidateVisual;
            Controller.Invalidated -= InvalidateAll;
            ClipEditor.Settings.PropertyChanged -= Settings_PropertyChanged;
            BuzzGUI.Common.NoteNames.Changed -= OnNoteNames;
            BuzzGUI.Common.ValueDisplay.Changed -= OnValueDisplay;
            Unwatch();
        }

        /// <summary>Fork (ux-overhaul.md §3.5): Preferences name notes another way: draw them again.</summary>
        void OnNoteNames() => Dispatcher.UIThread.Post(InvalidateAll);

        /// <summary>Fork (ux-overhaul.md P3c): the value base changed: the columns' widths (the digits) and the values again.</summary>
        void OnValueDisplay() => Dispatcher.UIThread.Post(Relayout);

        void Unwatch()
        {
            foreach (var cs in watched) cs.BeatsInvalidated -= OnBeatsInvalidated;
            watched.Clear();
        }

        /// <summary>A clip is shown, or its columns or length changed: lay out again (ClipControl.CreateAllElements).</summary>
        internal void Relayout()
        {
            Unwatch();
            var clip = Controller.Clip;
            Layout = clip != null && clip.ColumnSets != null && clip.ColumnSets.Count > 0 ? new GridLayout(clip, Font) : null;
            if (Layout != null)
            {
                foreach (var cs in clip.ColumnSets)
                {
                    cs.BeatsInvalidated += OnBeatsInvalidated;
                    watched.Add(cs);
                }
                content.Width = Layout.ExtentWidth;
                content.Height = Layout.ExtentHeight;
                SyncLanes();
                rowNumbers.Width = Math.Ceiling(Font.Width(RowDigits(clip)));
                header.Height = HeaderHeight;
            }
            else
            {
                content.Width = content.Height = 0;
                SyncLanes();
                rowNumbers.Width = Math.Ceiling(Font.Width(4));
                header.Height = HeaderHeight;
            }
            IsEnabled = Layout != null;
            PlayPosition = int.MinValue;
            InvalidateAll();
            if (clip != null)
                Dispatcher.UIThread.Post(() =>
                {
                    UpdatePad();
                    Scroller.UpdateLayout();
                    if (Centered && Layout != null && PlayPosition == int.MinValue && clip.CursorPosition.ColumnSet < Layout.SetCount) CenterOn(Layout.GetFieldRect(clip.CursorPosition));
                    else ScrollTo(Scroller.Offset.X, clip.ScrollPosition);
                });
        }

        /// <summary>
        /// Whether the cursor row is kept in the middle: the Centered scrolling setting, unless the whole clip fits in the view (UX20, A-047):
        /// then there is nothing to scroll, the rows start at the top and no blank band sits above row 0.
        /// </summary>
        internal bool Centered => ClipEditor.Settings.CenteredScrolling && !ClipFits && RowsInView >= MinRowsToCenter;

        /// <summary>A view that shows fewer rows than this (the docked panel at its default height) is not centred: half of it would be blank.</summary>
        internal const double MinRowsToCenter = 12;

        /// <summary>The clip's rows all fit in the view's height now (not known before the view has a size: then it is taken as not fitting).</summary>
        public bool ClipFits
        {
            get
            {
                double view = Scroller.Viewport.Height > 0 ? Scroller.Viewport.Height : Scroller.Bounds.Height;
                return Layout != null && view > 0 && Layout.ExtentHeight <= view;
            }
        }

        /// <summary>The padding above and below the beats for the view's height now (none unless centred).</summary>
        void UpdatePad()
        {
            double want = Centered ? Math.Floor((Scroller.Viewport.Height > 0 ? Scroller.Viewport.Height : Scroller.Bounds.Height) / 2) : 0;
            if (Math.Abs(want - pad) < 0.5) return;
            double shift = want - pad;
            pad = want;
            content.Margin = new Thickness(0, pad);
            var o = Scroller.Offset;
            Dispatcher.UIThread.Post(() =>
            {
                Scroller.UpdateLayout();        // the new padding is in the extent before the offset is set
                // Centred: the cursor row goes to the middle (a clip just opened, a window resized); else the beats stay where they were.
                if (Centered && Layout != null && Controller.Clip != null && PlayPosition == int.MinValue)
                    CenterOn(Layout.GetFieldRect(Controller.Clip.CursorPosition));
                else
                    Scroller.Offset = new Vector(o.X, Math.Max(0, o.Y + shift));
                InvalidateAll();
            });
        }

        /// <summary>Scrolls the beats so that their coordinate <paramref name="y"/> is at the view's top.</summary>
        void ScrollTo(double x, double y) => Scroller.Offset = new Vector(Math.Max(0, x), Math.Max(0, y + pad));

        internal double HeaderHeight => SetLabelHeight + (ClipEditor.Settings.ColumnLabels ? ColumnLabelHeight : 0) + (HasToggleRow ? LaneToggleHeight : 0);

        /// <summary>The header has a row of lane toggles: the studio supplies lanes and a column of the clip can have one.</summary>
        internal bool HasToggleRow => Layout?.AnyLaneSupport == true;

        static int RowDigits(ClipVM clip) => clip.RowNumberColumnSet.Columns[0].DigitCount;

        void OnBeatsInvalidated(HashSet<int> beats)
        {
            Body.InvalidateVisual();
            overlay.InvalidateVisual();
            RaiseLaneData();
        }

        void InvalidateAll()
        {
            RaiseLaneData();
            Body.InvalidateVisual();
            overlay.InvalidateVisual();
            header.InvalidateVisual();
            rowNumbers.InvalidateVisual();
        }

        void OnCursorMoved()
        {
            overlay.InvalidateVisual();
            rowNumbers.InvalidateVisual();
            Body.InvalidateVisual();        // the status of values under the cursor may change too
            if (Layout == null) return;
            var r = Layout.GetFieldRect(Controller.Clip.CursorPosition);
            UpdatePad();
            if (Centered && PlayPosition == int.MinValue)
                CenterOn(r);            // Fork (ux-overhaul.md P3c, decision 54): the cursor row in the middle; while it plays the view follows the play row
            else if (Centered || ClipEditor.Settings.CursorScrollMode == CursorScrollMode.Standard)
                MakeVisible(r);
            else
                ScrollTo(Offset.X, r.Top - Math.Floor(Scroller.Viewport.Height / 2 + r.Height / 2));
            if (r.Left < Offset.X || r.Right > Offset.X + Scroller.Viewport.Width)
                MakeVisible(r);
        }

        /// <summary>Scrolls so that the middle of a rectangle of the clip is the middle of the view.</summary>
        internal void CenterOn(Rect r) => ScrollTo(Offset.X, Math.Round(r.Center.Y - Scroller.Viewport.Height / 2));

        /// <summary>The middle of the view as a y of the beats (what the centred row is).</summary>
        public double CenterY => Offset.Y + Scroller.Viewport.Height / 2;

        /// <summary>The clip's tick at the middle of the view (for tests).</summary>
        public double CenterRow => Layout == null ? 0 : CenterY / Layout.LineHeight;

        /// <summary>The cursor's row, as its y in the beats (for tests).</summary>
        public double CursorY => Layout == null ? 0 : Layout.GetFieldRect(Controller.Clip.CursorPosition).Center.Y;

        /// <summary>The top of the view as a y of the beats (for tests).</summary>
        public double ScrollY => Offset.Y;

        /// <summary>Scrolls to a y of the beats (for tests).</summary>
        public void ScrollBeatsTo(double y) => ScrollTo(Offset.X, y);

        /// <summary>The y of a beat's top in the beats' coordinates, and the beats in a bar (for tests).</summary>
        public double BeatTop(int beat) => beat * Layout.BeatHeight;
        public double BarBeats => BarTicks / (double)ClipControl.BUZZ_TICKS_PER_BEAT;

        /// <summary>The header label, grid, beat rule and bar rule colours (for the contrast tests).</summary>
        public static (Avalonia.Media.Color Label, Avalonia.Media.Color Background, Avalonia.Media.Color BeatRule, Avalonia.Media.Color BarRule) ThemeColours =>
            (ClipTheme.ColumnLabel.Color, ClipTheme.ElementBackground.Color, ClipTheme.BeatRule.Color, ClipTheme.BarRule.Color);

        public double Pad => pad;
        public double RawY => Scroller.Offset.Y;

        /// <summary>How many rows of the clip the view shows at once (for tests).</summary>
        public double RowsInView => Layout == null ? 0 : Scroller.Viewport.Height / Layout.LineHeight;

        /// <summary>The view's height (for tests).</summary>
        public double ViewHeight => Scroller.Viewport.Height;

        /// <summary>Scrolls so a rectangle of the clip is in view (WPF: BringIntoView).</summary>
        public void MakeVisible(Rect r)
        {
            var o = Offset;
            var v = Scroller.Viewport;
            if (v.Width <= 0 || v.Height <= 0) return;
            double x = o.X, y = o.Y;
            if (r.Left < x) x = r.Left;
            else if (r.Right > x + v.Width) x = r.Right - v.Width;
            if (r.Top < y) y = r.Top;
            else if (r.Bottom > y + v.Height) y = r.Bottom - v.Height;
            if (x != o.X || y != o.Y)
                ScrollTo(x, y);
        }

        /// <summary>The 20 ms timer (ClipEditor.SetTimer, ClipControl.TimerUpdate): the playing clip and the play cursor.</summary>
        public void TimerUpdate()
        {
            Editor.TimerUpdate();
            Editor.DrainChangedClips();
            var clip = Controller.Clip;
            int p = clip?.Clip != null ? clip.Clip.PlayPosition : int.MinValue;
            if (p < 0) p = int.MinValue;
            if (p == PlayPosition) return;
            PlayPosition = p;
            overlay.InvalidateVisual();
            rowNumbers.InvalidateVisual();
            RaiseLaneView();
            if (p != int.MinValue && Layout != null && (Centered || ClipEditor.Settings.FollowPlayPositioninClip))
            {
                double y = PlayY(p);
                UpdatePad();
                ScrollTo(Offset.X, Math.Round(y + (Centered ? Layout.LineHeight / 2 : 0) - Scroller.Viewport.Height / 2.0));
            }
        }

        /// <summary>Where a clip time is drawn (y of the play cursor).</summary>
        internal double PlayY(int time) => time / (double)ClipEvent.TimeBase * Layout.RPB / ClipControl.BUZZ_TICKS_PER_BEAT * Font.LineHeight * ClipControl.Scale;

        internal Vector Offset => new Vector(Scroller.Offset.X, Scroller.Offset.Y - pad);
        internal Size Viewport => Scroller.Viewport;

        /// <summary>Gives the beats the keyboard (the editor's Activate).</summary>
        public void FocusGrid() => Body.Focus();

        /// <summary>The centre of a field (column set, column, beat, row in beat) in the beats' coordinates (for tests).</summary>
        public Point FieldCenter(int columnSet, int column, int beat, int row)
        {
            var r = Layout.GetFieldRect(new Digit(Controller.CurrentClip, columnSet, column, beat, row, 0));
            return r.Center;
        }

        /// <summary>The cursor (for tests).</summary>
        public Digit Cursor => Controller.CurrentClip.CursorPosition;

        // For tests: the header's labels where they're drawn, in the header's own coordinates (the
        // beats' x minus the sideways scroll), and the part of a set or column in view.
        public Rect SetLabelBounds(int columnSet) => header.SetLabel(columnSet).Bounds.Translate(new Vector(-Offset.X, 0));
        public Rect ColumnLabelBounds(int columnSet, int column) => header.ColumnLabel(columnSet, column).Bounds.Translate(new Vector(-Offset.X, 0));
        public double HeaderWidth => header.Bounds.Width;
        public (double Left, double Right) SetSpan(int columnSet) => (Layout.SetX(columnSet) - Offset.X, Layout.SetX(columnSet) + Layout.SetWidth(columnSet) - Offset.X);
        public void ScrollSideways(double x) => Scroller.Offset = new Vector(x, Scroller.Offset.Y);
        public double SidewaysOffset => Offset.X;
        public int ColumnSetCount => Layout.Clip.ColumnSets.Count;
        public int ColumnCount(int columnSet) => Layout.Clip.ColumnSets[columnSet].Columns.Count;
        public double ColumnX(int columnSet, int column) => Layout.ColumnX(columnSet, column) - Offset.X;
        public double ColumnWidth(int columnSet, int column) => Layout.ColumnWidthAt(columnSet, column);

        /// <summary>How long the last drawing of the beats took (for tests: the grid redraws a lot).</summary>
        public TimeSpan LastRenderTime => Body.LastRenderTime;

        // ------------------------------------------------------------------ drawing a beat (BeatVisual)

        /// <summary>
        /// Fork (ux-overhaul.md P3c): the beat and bar rules over the beats <paramref name="first"/> to <paramref name="last"/>,
        /// <paramref name="width"/> wide: a 1 px line at each beat's start, a 2 px brighter one at each bar's (the song's bar
        /// at this clip's place), both at least 3:1 against the grid behind them (a test measures it).
        /// </summary>
        internal void DrawRules(DrawingContext dc, double width, int first, int last)
        {
            if (Layout == null || width <= 0) return;
            int h = Layout.BeatHeight;
            for (int b = first; b <= last; b++)
                dc.FillRectangle(ClipTheme.BeatRule, new Rect(0, b * h, width, 1));
            double barBeats = BarTicks / (double)ClipControl.BUZZ_TICKS_PER_BEAT;
            if (barBeats <= 0) return;
            for (int k = (int)Math.Ceiling(first / barBeats); k * barBeats < last + 1; k++)
                dc.FillRectangle(ClipTheme.BarRule, new Rect(0, Math.Round(k * barBeats * h), width, 2));
        }

        /// <summary>
        /// BeatVisual.RenderVisual: a beat of a column set at (x, y), its background and each column's rows.
        /// Fork (docs/specs/dye-essence.md §5.2): only the columns between <paramref name="visibleFrom"/>
        /// and <paramref name="visibleTo"/> (the view, in the same coordinates as <paramref name="x0"/>)
        /// are fetched and drawn. A machine's globals are one set: with hundreds of parameters every
        /// frame laid out text for all of them, 1.2 s a frame at 704.
        /// </summary>
        internal void DrawBeat(DrawingContext dc, IColumnSet set, int[] widths, int index, double x0, double y0, int h,
            double visibleFrom = double.NegativeInfinity, double visibleTo = double.PositiveInfinity, double[] lanes = null)
        {
            // T2: a column with an open lane has its strip after its digits; the digits are drawn as always.
            double Lane(int i) => lanes == null ? 0 : lanes[i];
            int c0 = 0;
            double x = x0;
            while (c0 < widths.Length && x + widths[c0] + Lane(c0) < visibleFrom) { x += widths[c0] + Lane(c0); c0++; }
            int c1 = c0;
            for (double end = x; c1 < widths.Length && end <= visibleTo; c1++) end += widths[c1] + Lane(c1);
            var beats = new IBeat[c1 - c0];
            for (int i = 0; i < beats.Length; i++) beats[i] = set.Columns[c0 + i].FetchBeat(index);
            double total = widths.Sum() + (lanes?.Sum() ?? 0);
            if (ClipEditor.Settings.BeatHighlight == BeatHighlightMode.Block)
            {
                dc.FillRectangle((index & 1) == 0 ? ClipTheme.BeatDark : ClipTheme.Beat, new Rect(x0, y0, total, h));
            }
            else if (set.Columns.Count > 0)
            {
                var rows = (beats.Length > 0 ? beats[0] : set.Columns[0].FetchBeat(index)).Rows;
                double rowHeight = Math.Floor(h / (double)rows.Count);
                dc.FillRectangle(ClipTheme.BeatDark, new Rect(x0, y0, total, rowHeight));
                dc.FillRectangle(ClipTheme.Beat, new Rect(x0, y0 + rowHeight, total, h - rowHeight));
            }

            for (int i = 0; i < beats.Length; i++)
            {
                int c = c0 + i;
                double xoffset = set.Columns[c].TiedToNext ? Math.Ceiling(Font.Width(0)) / 2 : 0;
                if (ClipEditor.Settings.TextDropShadow)
                    DrawColumn(dc, beats[i], x + xoffset + 1, y0, 1, widths[c], h, true);
                DrawColumn(dc, beats[i], x + xoffset, y0, 0, widths[c], h, false);
                x += widths[c] + Lane(c);
            }
        }

        /// <summary>BeatVisual.DrawColumn: a column's rows in a beat, squeezed when it has more rows than the grid.</summary>
        void DrawColumn(DrawingContext dc, IBeat beat, double x, double y0, double yoffs, int w, int h, bool shadow)
        {
            var rows = beat.Rows;
            double lineheight = Font.LineHeight;
            double scaling = h / (lineheight * rows.Count) * 0.999;
            lineheight *= Math.Max(scaling, 1.0);
            double sy = Math.Min(scaling, 1.0);

            using (dc.PushTransform(Matrix.CreateScale(1, sy) * Matrix.CreateTranslation(0, y0)))
            {
                for (int row = 0; row < rows.Count; row++)
                {
                    var r = rows[row];
                    IBrush brush;
                    if (r.Type == BeatValueType.RowNumber)
                        brush = shadow ? ClipTheme.RowNumberShadow : ClipTheme.RowNumber;
                    else if (r.Type == BeatValueType.NoValue)
                    {
                        if (shadow) continue;           // NoValueDropShadowBrush is transparent
                        brush = ClipTheme.NoValue;
                    }
                    else if (r.Type == BeatValueType.Note)
                    {
                        if (shadow)
                            brush = ClipTheme.TextShadow;
                        else if (ClipEditor.Settings.ColorNote != ColorNoteMode.None && r.Value != BuzzGUI.Common.BuzzNote.Off)
                            brush = ClipTheme.NoteBrushes[(((r.Value & 15) - 1) * 7 % 12 + 12) % 12];
                        else
                            brush = ClipTheme.Text;
                    }
                    else
                        brush = shadow ? ClipTheme.TextShadow : ClipTheme.Text;

                    var ft = Font.Text(r.ValueString ?? "", brush);
                    double tx = x + (w - ft.WidthIncludingTrailingWhitespace) / 2;
                    dc.DrawText(ft, new Point(tx, row * lineheight + yoffs));
                }
            }
        }
    }

    /// <summary>The beats of the column sets in view (the WPF ColumnSetElements), and the mouse.</summary>
    public sealed class ClipBody : Control
    {
        readonly ClipGridView grid;
        bool dragSelects, dragging;

        internal ClipBody(ClipGridView grid)
        {
            this.grid = grid;
            Focusable = true;
            ClipToBounds = true;
            Background = Brushes.Transparent;
            ContextMenu = ClipMenus.Create(grid.Controller);
        }

        public IBrush Background { get; set; }

        protected override void OnGotFocus(FocusChangedEventArgs e)
        {
            base.OnGotFocus(e);
            grid.Controller.IsKeyboardFocused = true;
            BuzzGUI.Common.Global.Buzz.EditContext = grid.Editor.EditContext;     // WPF: PreviewGotKeyboardFocus
            InvalidateOverlay();
        }

        protected override void OnLostFocus(FocusChangedEventArgs e)
        {
            base.OnLostFocus(e);
            grid.Controller.IsKeyboardFocused = false;
            InvalidateOverlay();
        }

        void InvalidateOverlay() => (grid.Scroller.Content as Panel)?.Children.OfType<OverlayLayer>().FirstOrDefault()?.InvalidateVisual();

        internal TimeSpan LastRenderTime { get; private set; }

        public override void Render(DrawingContext dc)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            dc.FillRectangle(Background, new Rect(Bounds.Size));
            var layout = grid.Layout;
            if (layout == null) return;
            var o = grid.Offset;
            var v = grid.Viewport;
            if (v.Width <= 0 || v.Height <= 0) v = Bounds.Size;
            int h = layout.BeatHeight;
            int first = Math.Max(0, (int)Math.Floor(o.Y / h));
            int last = Math.Min(layout.BeatCount - 1, (int)Math.Floor((o.Y + v.Height) / h));
            var sets = layout.Clip.ColumnSets;
            for (int s = 0; s < sets.Count; s++)
            {
                double x = layout.SetX(s);
                if (x > o.X + v.Width || x + layout.SetWidth(s) < o.X) continue;
                var widths = sets[s].Columns.Select(layout.ColumnWidth).ToArray();
                var laneWidths = layout.LaneWidthsOf(s);
                for (int b = first; b <= last; b++)
                    grid.DrawBeat(dc, sets[s], widths, b, x, b * h, h, o.X, o.X + v.Width, laneWidths);
            }
            grid.DrawRules(dc, Bounds.Width, first, last);
            LastRenderTime = clock.Elapsed;
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var point = e.GetCurrentPoint(this);
            if (!point.Properties.IsLeftButtonPressed || grid.Layout == null) return;
            Focus();
            var d = grid.Layout.GetDigitAtPoint(point.Position);
            grid.Controller.PressAt(d, e.ClickCount, out dragSelects);
            dragging = true;
            e.Pointer.Capture(this);
            e.Handled = true;
        }

        /// <summary>
        /// What the machine calls the note under a point, for the tooltip (docs/specs/daw-modes.md §8.9, NM1): "Kick · C2" on a note cell of a
        /// machine that names its keys (Neo Sampler's kit, Neo Drums, a plug-in's drum names). Null: not a note cell, or no name.
        /// </summary>
        internal string NoteTipAt(Point p)
        {
            try
            {
                var layout = grid.Layout;
                if (layout == null || layout.Clip.ColumnSets.Count == 0 || p.Y < 0 || p.X < 0) return null;
                var d = layout.GetDigitAtPoint(p);
                var pcol = d.ParameterColumn;
                if (pcol == null || pcol.Type != ColumnType.Note) return null;
                var clip = layout.Clip;
                if (clip.GetValueType(d) == BeatValueType.NoValue) return null;
                int v = clip.GetValue(d);
                if (v == BuzzGUI.Common.BuzzNote.Off) return null;
                string name = pcol.NoteFullName(v);
                return string.IsNullOrEmpty(name) ? null : name + " · " + BuzzGUI.Common.NoteNames.Name(BuzzGUI.Common.BuzzNote.ToMIDINote(v));
            }
            catch (Exception) { return null; }
        }

        string tip;

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (!dragging)
            {
                string now = NoteTipAt(e.GetPosition(this));
                if (now != tip) { tip = now; ToolTip.SetTip(this, now); }
            }
            if (!dragging || grid.Layout == null) return;
            var p = e.GetPosition(this);
            if (dragSelects)
                grid.Controller.DragTo(grid.Layout.GetDigitAtPoint(p));
            grid.MakeVisible(new Rect(p, new Size(1, 1)));
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            if (!dragging) return;
            dragging = false;
            e.Pointer.Capture(null);
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            // Outside the standard scroll mode the wheel moves the cursor (four rows a notch), as in WPF.
            if (ClipEditor.Settings.CursorScrollMode != CursorScrollMode.Standard && grid.Layout != null)
            {
                grid.Controller.MoveCursorDelta(0, e.Delta.Y > 0 ? -4 : 4);
                e.Handled = true;
                return;
            }
            base.OnPointerWheelChanged(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled) return;
            var key = EditorKeys.Key(e.Key);
            if (key == EditorKey.Other) return;
            if (grid.Controller.KeyDown(key, EditorKeys.Modifiers(e.KeyModifiers), EditorKeys.ScanCode(e.PhysicalKey)))
                e.Handled = true;
        }

        protected override void OnTextInput(TextInputEventArgs e)
        {
            base.OnTextInput(e);
            if (!e.Handled && grid.Controller.TextInput(e.Text))
                e.Handled = true;
        }
    }

    /// <summary>The cursor row, the selection, the cursor and the play position, over the beats.</summary>
    internal sealed class OverlayLayer : Control
    {
        readonly ClipGridView grid;

        public OverlayLayer(ClipGridView grid)
        {
            this.grid = grid;
        }

        public override void Render(DrawingContext dc)
        {
            var layout = grid.Layout;
            var clip = grid.Controller.Clip;
            if (layout == null || clip == null) return;
            double width = Math.Max(Bounds.Width, layout.ExtentWidth);

            var cursor = clip.CursorPosition;
            var r = layout.GetCursorRect(cursor);
            if (ClipEditor.Settings.CursorRowHighlight)
                dc.FillRectangle(ClipTheme.CursorLine, new Rect(0, r.Top, width, r.Height));

            var selection = clip.Selection;
            if (selection.Active)
            {
                var bounds = selection.Bounds;
                var sr = layout.GetFieldRect(bounds.Item1).Union(layout.GetFieldRect(bounds.Item2));
                dc.DrawRectangle(ClipTheme.SelectionFill, ClipTheme.SelectionStroke, sr.Deflate(0.5));
            }

            bool active = grid.Controller.IsKeyboardFocused;
            dc.FillRectangle(active ? ClipTheme.Cursor : ClipTheme.CursorInactive, r);
            if (active)
                dc.DrawRectangle(new Pen(ClipTheme.CursorBorder, 1), r.Deflate(0.5));

            if (grid.PlayPosition != int.MinValue)
                PlayRow(dc, grid, layout, width);
        }

        /// <summary>The play cursor (playPosRectangle): a row's height, cut at the clip's end.</summary>
        internal static void PlayRow(DrawingContext dc, ClipGridView grid, GridLayout layout, double width)
        {
            double line = grid.Font.LineHeight;
            double y = grid.PlayY(grid.PlayPosition) / ClipControl.Scale;
            double clipHeight = layout.Clip.Clip.Length * layout.RPB / (double)ClipControl.BUZZ_TICKS_PER_BEAT * line;
            double diff = y + line - clipHeight;
            double height = diff > 0 && line - diff >= 0 ? line - diff : line;
            dc.FillRectangle(ClipTheme.PlayPosition, new Rect(0, y * ClipControl.Scale, width, height * ClipControl.Scale));
        }
    }

    /// <summary>The row numbers beside the beats (the WPF rowNumberGrid), scrolled with them.</summary>
    internal sealed class RowNumberStrip : Control
    {
        readonly ClipGridView grid;
        bool dragSelects, dragging;

        public RowNumberStrip(ClipGridView grid)
        {
            this.grid = grid;
            ClipToBounds = true;
        }

        public override void Render(DrawingContext dc)
        {
            dc.FillRectangle(ClipTheme.ElementBackground, new Rect(Bounds.Size));
            var layout = grid.Layout;
            if (layout == null) return;
            var set = layout.Clip.RowNumberColumnSet;
            int[] widths = { (int)Math.Ceiling(Bounds.Width) };
            double oy = grid.Offset.Y;
            int h = layout.BeatHeight;
            int first = Math.Max(0, (int)Math.Floor(oy / h));
            int last = Math.Min(layout.BeatCount - 1, (int)Math.Floor((oy + Bounds.Height) / h));
            using (dc.PushTransform(Matrix.CreateTranslation(0, -oy)))
            {
                for (int b = first; b <= last; b++)
                    grid.DrawBeat(dc, set, widths, b, 0, b * h, h);
                grid.DrawRules(dc, Bounds.Width, first, last);

                if (ClipEditor.Settings.CursorRowHighlight && grid.Controller.Clip != null)
                {
                    var r = layout.GetCursorRect(grid.Controller.Clip.CursorPosition);
                    dc.FillRectangle(ClipTheme.CursorLine, new Rect(0, r.Top, Bounds.Width, r.Height));
                }
                if (grid.PlayPosition != int.MinValue)
                    OverlayLayer.PlayRow(dc, grid, layout, Bounds.Width);
            }
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var point = e.GetCurrentPoint(this);
            if (!point.Properties.IsLeftButtonPressed || grid.Layout == null) return;
            grid.FocusGrid();
            var d = grid.Layout.GetDigitAtPoint(new Point(0, point.Position.Y + grid.Offset.Y));
            grid.Controller.PressRowAt(d, e.ClickCount, out dragSelects);
            dragging = true;
            e.Pointer.Capture(this);
            e.Handled = true;
        }

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            if (!dragging || !dragSelects || grid.Layout == null) return;
            var p = e.GetPosition(this);
            var d = grid.Layout.GetDigitAtPoint(new Point(grid.Layout.ExtentWidth - 1, p.Y + grid.Offset.Y));
            grid.Controller.DragTo(d);
        }

        protected override void OnPointerReleased(PointerReleasedEventArgs e)
        {
            base.OnPointerReleased(e);
            dragging = false;
            e.Pointer.Capture(null);
        }

        protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
        {
            e.Handled = true;       // as in WPF, the row numbers don't scroll on their own
        }
    }

    /// <summary>
    /// The column set headers (ClipControl.CreateHeaders): each set's label (a click mutes the set
    /// while playing), and each column's name, turned upright (clicks: go to the column, select it,
    /// select the set). Scrolled sideways with the beats. The WPF header's parameter knobs aren't here.
    /// </summary>
    internal sealed class HeaderStrip : Control
    {
        readonly ClipGridView grid;
        Point? hover;

        public HeaderStrip(ClipGridView grid)
        {
            this.grid = grid;
            ClipToBounds = true;
        }

        public override void Render(DrawingContext dc)
        {
            dc.FillRectangle(ClipTheme.ElementBackground, new Rect(Bounds.Size));
            var layout = grid.Layout;
            if (layout == null) return;
            double ox = grid.Offset.X;
            var sets = layout.Clip.ColumnSets;
            using (dc.PushTransform(Matrix.CreateTranslation(-ox, 0)))
            {
                for (int s = 0; s < sets.Count; s++)
                {
                    double x = layout.SetX(s), w = layout.SetWidth(s);
                    if (x > ox + Bounds.Width || x + w < ox) continue;
                    var cs = sets[s];
                    var labelRect = new Rect(x, 0, w, ClipGridView.SetLabelHeight);
                    if (hover is Point h && labelRect.Contains(new Point(h.X + ox, h.Y)))
                        dc.DrawRectangle(ClipTheme.LabelHover, null, labelRect, 3, 3);
                    var set = SetLabel(s);
                    using (dc.PushClip(labelRect))
                    using (dc.PushTransform(Matrix.CreateScale(set.Scale, set.Scale) * Matrix.CreateTranslation(set.Bounds.X, set.Bounds.Y)))
                        dc.DrawText(set.Text, new Point(0, 0));

                    double cx = x;
                    for (int c = 0; c < cs.Columns.Count; c++)
                    {
                        int cw = layout.ColumnWidthAt(s, c);
                        double slot = layout.SlotWidthAt(s, c);
                        // Fork (docs/specs/dye-essence.md §5.2): the labels in view only.
                        if (cx + slot < ox || cx > ox + Bounds.Width)
                        {
                            cx += slot;
                            continue;
                        }
                        if (cs.Columns[c] is ParameterColumn { LaneSupported: true } lanePc)
                            DrawLaneToggle(dc, layout, s, c, lanePc, cx, cw);
                        if (ClipEditor.Settings.ColumnLabels)
                        {
                            var col = new Rect(cx, ClipGridView.SetLabelHeight, cw, ClipGridView.ColumnLabelHeight);
                            if (hover is Point hp && col.Contains(new Point(hp.X + ox, hp.Y)))
                                dc.DrawRectangle(ClipTheme.LabelHover, null, col, 3, 3);
                            var name = ColumnLabel(s, c);
                            using (dc.PushClip(col))
                                dc.DrawText(name.Text, name.Bounds.TopLeft);
                        }
                        cx += slot;
                    }
                }
            }
        }

        /// <summary>Where a column's lane toggle is (the beats' x, the header's y): centred over the column's digits, in the row under the names.</summary>
        internal Rect ToggleRect(GridLayout layout, int s, int c)
        {
            double cx = layout.ColumnX(s, c), cw = layout.ColumnWidthAt(s, c);
            double top = ClipGridView.SetLabelHeight + (ClipEditor.Settings.ColumnLabels ? ClipGridView.ColumnLabelHeight : 0);
            double w = Math.Min(18, Math.Max(10, cw - 2));
            return new Rect(cx + (cw - w) / 2, top + 1, w, ClipGridView.LaneToggleHeight - 3);
        }

        static readonly IPen ToggleOutline = new Pen(ClipTheme.ColumnLabel, 1);
        static readonly IPen ToggleCurve = new Pen(ClipTheme.ColumnLabel, 1.25);
        static readonly IPen ToggleCurveOn = new Pen(ClipTheme.Text, 1.25);

        /// <summary>The toggle: a small button with an envelope curve on it, filled in the accent while the lane is open.</summary>
        void DrawLaneToggle(DrawingContext dc, GridLayout layout, int s, int c, ParameterColumn column, double cx, int cw)
        {
            var r = ToggleRect(layout, s, c);
            bool open = column.LaneOpen;
            bool over = hover is Point h && r.Contains(new Point(h.X + grid.Offset.X, h.Y));
            if (open) dc.DrawRectangle(ClipTheme.SelectionFill, ClipTheme.SelectionStroke, r, 3, 3);
            else dc.DrawRectangle(over ? ClipTheme.LabelHover : null, ToggleOutline, r, 3, 3);
            var pen = open ? ToggleCurveOn : ToggleCurve;
            double l = r.X + 3, rr = r.Right - 3, t = r.Y + 2.5, b = r.Bottom - 2.5;
            // A ramp up and a step down: the lane's own shapes.
            dc.DrawLine(pen, new Point(l, b), new Point(l + (rr - l) * 0.45, t));
            dc.DrawLine(pen, new Point(l + (rr - l) * 0.45, t), new Point(l + (rr - l) * 0.45, (t + b) / 2));
            dc.DrawLine(pen, new Point(l + (rr - l) * 0.45, (t + b) / 2), new Point(rr, (t + b) / 2));
        }

        static readonly Typeface LabelFont = new Typeface(FontFamily.Default);

        /// <summary>
        /// A column set's label and where it goes (the beats' coordinates): shrunk to fit its set
        /// (a Viewbox, DownOnly), centred over the part of the set in view, so a set wider than the
        /// view keeps its label on screen while it scrolls (gallery mac-052 cut "Pad / Track" at
        /// the right); never outside its set.
        /// </summary>
        static readonly System.Text.RegularExpressions.Regex trackLine = new(@"(?<=^|\n)Track (\d+)$");

        /// <summary>
        /// A column set's label as the header shows it (UX20, PA-4): its track counted from 1 ("Track 1" for the first, as the rest of
        /// the studio counts voices and scenes), the engine's own numbering (from 0) left as it is.
        /// </summary>
        internal static string OneBased(string label) =>
            string.IsNullOrEmpty(label) ? "" : trackLine.Replace(label, m => "Track " + (int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));

        internal (FormattedText Text, Rect Bounds, double Scale) SetLabel(int s)
        {
            var layout = grid.Layout;
            var cs = layout.Clip.ColumnSets[s];
            double x = layout.SetX(s), w = layout.SetWidth(s);
            var label = new FormattedText(OneBased(cs.Label), System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, LabelFont, 12,
                cs.Muted ? ClipTheme.ColumnSetLabelMuted : ClipTheme.ColumnSetLabel);
            double natural = Math.Max(1, label.WidthIncludingTrailingWhitespace);
            label.MaxTextWidth = natural;
            label.TextAlignment = TextAlignment.Center;
            double scale = Math.Min(1.0, Math.Min((w - 4) / natural, (ClipGridView.SetLabelHeight - 4) / Math.Max(1, label.Height)));
            double width = natural * scale, height = label.Height * scale;
            double left = Stick(x, w, width, 2);
            return (label, new Rect(left, ClipGridView.SetLabelHeight / 2 - height / 2, width, height), scale);
        }

        /// <summary>
        /// A column's name and where it goes (the beats' coordinates): horizontal, 11 pt, on two lines at most, centred in its
        /// column and in the header's height (ux-overhaul.md P3c).
        /// </summary>
        internal (FormattedText Text, Rect Bounds) ColumnLabel(int s, int c)
        {
            var layout = grid.Layout;
            var cs = layout.Clip.ColumnSets[s];
            double cx = layout.ColumnX(s, c);
            int cw = layout.ColumnWidthAt(s, c);
            var label = cs.Columns[c].Label;
            double width = Math.Ceiling(Math.Min(cw - 2, HeaderText.Make(label, cw - 2, ClipTheme.ColumnLabel).WidthIncludingTrailingWhitespace)) + 1;
            var name = HeaderText.Make(label, width, ClipTheme.ColumnLabel);
            double left = Stick(cx, cw, width, 1);      // a column half scrolled out keeps its name in view where it fits
            return (name, new Rect(left, ClipGridView.SetLabelHeight + (ClipGridView.ColumnLabelHeight - name.Height) / 2, width, name.Height));
        }

        /// <summary>
        /// Where something <paramref name="width"/> wide goes across a span (start, width): centred in
        /// the span's part in view when it fits there, else as far into view as the span allows.
        /// </summary>
        double Stick(double start, double span, double width, double pad)
        {
            double ox = grid.Offset.X, view = Bounds.Width > 0 ? Bounds.Width : double.PositiveInfinity;
            double lo = Math.Max(start, ox), hi = Math.Min(start + span, ox + view);
            double first = start + pad, last = start + span - pad - width;      // inside the span
            if (last < first) return start + span / 2 - width / 2;              // wider than the span: centred, clipped by it
            double left = hi > lo ? (lo + hi) / 2 - width / 2 : start + span / 2 - width / 2;
            if (hi - lo >= width + 2 * pad) left = Math.Clamp(left, lo + pad, hi - pad - width);
            else left = Math.Clamp(lo + pad, first, last);
            return Math.Clamp(left, first, last);
        }

        string tip;

        protected override void OnPointerMoved(PointerEventArgs e)
        {
            base.OnPointerMoved(e);
            hover = e.GetPosition(this);
            string now = ToggleTipAt(hover.Value);
            if (now != tip) { tip = now; ToolTip.SetTip(this, now); }
            InvalidateVisual();
        }

        /// <summary>The tooltip of the lane toggle under a point of the header, or null.</summary>
        string ToggleTipAt(Point p)
        {
            var layout = grid.Layout;
            if (layout == null || !layout.AnyLaneSupport) return null;
            double x = p.X + grid.Offset.X;
            int s = layout.SetAt(x);
            var cs = layout.Clip.ColumnSets[s];
            for (int c = 0; c < cs.Columns.Count; c++)
                if (cs.Columns[c] is ParameterColumn { LaneSupported: true } pc && ToggleRect(layout, s, c).Contains(new Point(x, p.Y)))
                    return pc.LaneOpen ? "Hide this parameter's envelope lane" : "Show this parameter's envelope lane beside the column";
            return null;
        }

        protected override void OnPointerExited(PointerEventArgs e)
        {
            base.OnPointerExited(e);
            hover = null;
            InvalidateVisual();
        }

        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            base.OnPointerPressed(e);
            var layout = grid.Layout;
            var point = e.GetCurrentPoint(this);
            // CU6b: a right click on a header opens the note columns' menu (chords).
            if (layout != null && point.Properties.IsRightButtonPressed)
            {
                var menu = NoteColumnMenu.Create(grid.Controller);
                menu.Open(this);
                e.Handled = true;
                return;
            }
            if (layout == null || !point.Properties.IsLeftButtonPressed) return;
            var p = point.Position;
            double x = p.X + grid.Offset.X;
            int s = layout.SetAt(x);
            if (x > layout.SetX(s) + layout.SetWidth(s)) return;
            var cs = layout.Clip.ColumnSets[s];
            if (p.Y < ClipGridView.SetLabelHeight)
            {
                if (e.ClickCount == 1)
                {
                    cs.Muted = !cs.Muted;
                    grid.Editor.MPEClipsDB.SetColumnsMuteFlag(cs);
                    InvalidateVisual();
                }
            }
            else if (p.Y >= ClipGridView.SetLabelHeight + (ClipEditor.Settings.ColumnLabels ? ClipGridView.ColumnLabelHeight : 0))
            {
                // T2: the toggle row under the names: a click on a column's toggle shows or hides its lane.
                double cx = layout.SetX(s);
                for (int c = 0; c < cs.Columns.Count; c++)
                {
                    cx += layout.SlotWidthAt(s, c);
                    if (x < cx)
                    {
                        if (cs.Columns[c] is ParameterColumn { LaneSupported: true } pc && e.ClickCount == 1 && ToggleRect(layout, s, c).Contains(new Point(x, p.Y))) grid.ToggleLane(pc);
                        break;
                    }
                }
            }
            else if (ClipEditor.Settings.ColumnLabels)
            {
                double cx = layout.SetX(s);
                for (int c = 0; c < cs.Columns.Count; c++)
                {
                    cx += layout.SlotWidthAt(s, c);
                    if (x < cx)
                    {
                        var column = cs.Columns[c];
                        if (e.ClickCount == 1) grid.Controller.GoToColumn(column);
                        else if (e.ClickCount == 2) grid.Controller.SelectColumn(column);
                        else if (e.ClickCount == 3) grid.Controller.SelectColumnSet(cs);
                        grid.FocusGrid();
                        break;
                    }
                }
            }
            e.Handled = true;
        }
    }
}
