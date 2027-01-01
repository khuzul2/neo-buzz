// Fork (docs/specs/studio-mvp.md S1): the Neo editor kit's controls on Avalonia, ported from the
// WPF kit's Controls.cs with the same API: controls bound to ReBuzz parameters, and the frames,
// meters and graph surfaces editors are built from. Avalonia does the layout and routes input;
// layout maths, hit-testing and drawing are toolkit-free (Core/), drawn through AvaloniaCanvas.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using NeoBuzz.Dsp;
using KitTheme = NeoBuzz.Editor.Theme;   // inside controls, Theme is Avalonia's (StyledElement.Theme)

namespace NeoBuzz.Editor
{
    /// <summary>
    /// Brackets a control's edits into one undo step of the editor it is in (ParamEdits): what a
    /// drag changes between Begin and End, and wheel turns until they pause.
    /// </summary>
    internal sealed class EditGesture
    {
        static readonly TimeSpan WheelPause = TimeSpan.FromMilliseconds(600);
        static readonly List<EditGesture> activeWheel = new List<EditGesture>();
        static int activeDrags;
        readonly NeoElement owner;
        ParamEdits open, wheel;
        DispatcherTimer timer;

        public EditGesture(NeoElement owner)
        {
            this.owner = owner;
            if (owner != null) owner.DetachedFromVisualTree += (s, e) => Flush();
        }

        /// <summary>True while any drag or mouse-wheel undo gesture is currently open on this UI thread.</summary>
        public static bool IsAnyActive => activeDrags > 0 || activeWheel.Count > 0;

        /// <summary>True while at least one mouse-wheel coalescing timer is active.</summary>
        public static bool IsWheelActive => activeWheel.Count > 0;

        /// <summary>Flushes all active wheel-coalescing timers immediately, committing their undo steps; returns the count flushed.</summary>
        public static int FlushPending()
        {
            if (activeWheel.Count == 0) return 0;
            var snapshot = activeWheel.ToArray();
            foreach (var g in snapshot) g.EndWheel();
            return snapshot.Length;
        }

        public static int FlushAll() => FlushPending();

        /// <summary>Flushes this gesture's pending wheel timer immediately if one is open.</summary>
        public void Flush() => EndWheel();

        public void Begin()
        {
            EndWheel();
            if (open != null)
            {
                open.End();
                activeDrags = Math.Max(0, activeDrags - 1);
            }
            open = owner.Edits;
            if (open != null)
            {
                open.Begin();
                activeDrags++;
            }
        }

        public void End()
        {
            if (open != null)
            {
                open.End();
                open = null;
                activeDrags = Math.Max(0, activeDrags - 1);
            }
        }

        public void Wheel()
        {
            if (wheel == null)
            {
                wheel = owner.Edits;
                wheel?.Begin();
                if (!activeWheel.Contains(this)) activeWheel.Add(this);
            }
            if (timer == null)
            {
                timer = new DispatcherTimer { Interval = WheelPause };
                timer.Tick += (s, e) => EndWheel();
            }
            timer.Stop();
            timer.Start();
        }

        void EndWheel()
        {
            timer?.Stop();
            activeWheel.Remove(this);
            wheel?.End();
            wheel = null;
        }
    }

    /// <summary>A knob for a parameter.</summary>
    internal sealed class ParamKnob : Knob
    {
        /// <summary>The parameter's index in the machine's table (the plug-in export's tests drag the first knob that has a slot).</summary>
        public int ParamIndex { get; }

        public ParamKnob(EditorContext ctx, int index, string label = null, double diameter = 46)
            : base(ctx.Accent, diameter)
        {
            var def = ctx.Table[index];
            ParamIndex = index;
            Label = LabelCase.Format(label ?? ctx.LabelOf(index));
            Origin = ParamMapping.ArcOrigin(def);
            Steps = def.Max - def.Min;
            Binding = ctx.Bind(index, Show);
            Default = Binding.Normalized(def.Default);
            UserChanged += t => Binding.Set(Binding.RawFromNormalized(t));
            BindModulation(ctx.Machine, Binding.Parameter, Binding.Track, Binding.Normalized);
            ToolTip = def.Description;
            // Explain (neo-learn.md §5.3): hovering and dragging the knob show it in the strip.
            if (ctx.Explain is { } explain)
                Phase += ph =>
                {
                    switch (ph)
                    {
                        case KnobPhase.Enter: explain.Hover(index); break;
                        case KnobPhase.Leave: explain.Unhover(index); break;
                        case KnobPhase.Touch: explain.BeginDrag(index); break;
                        case KnobPhase.Release: explain.EndDrag(index); break;
                    }
                };
            Show(Binding.Value);
            AppliesDim.Follow(this, ctx, index);
        }

        public ParamBinding Binding { get; }

        /// <summary>
        /// UX49: the knob's own text for a raw value (null from it: the parameter's, as ever); for a value that reads by something else while another setting
        /// is on (Neo Prism's Low time and High time in Sync read as notes). Call <see cref="Reshow"/> when what it depends on changes.
        /// </summary>
        public Func<int, string> ValueTextOf { get; set; }

        /// <summary>Reads the value text again (see <see cref="ValueTextOf"/>).</summary>
        public void Reshow() => Show(Binding.Value);

        /// <summary>
        /// UX49: a knob for a table's cell, with no label line (the table's header names the column): the knob and its value. The parameter's label
        /// stays its accessible name.
        /// </summary>
        public static ParamKnob Cell(EditorContext ctx, int index, double diameter = 30, string name = null)
        {
            var k = new ParamKnob(ctx, index, name, diameter);
            k.ShowLabel = false;
            return k;
        }

        void Show(int raw)
        {
            Value = Binding.Normalized(raw);
            ValueText = ValueTextOf?.Invoke(raw) ?? Binding.Def.Describe(raw);
            Refresh();
        }
    }

    /// <summary>
    /// A row of buttons, one per choice, for an enum parameter; an Off/On switch is one toggle named for its function,
    /// lit when on (ToggleFace).
    /// </summary>
    internal sealed class ParamChoice : NeoElement
    {
        readonly EditorContext ctx;
        readonly ChoiceStrip strip;
        readonly ToggleFace toggle;
        readonly AvaloniaCanvas canvas;
        readonly EditGesture gesture;
        readonly int[] raws;
        int selected;
        int hover = -1;

        public int ParamIndex { get; }

        /// <param name="compact">UX49: an Off/On switch drawn as its button alone, with no label line over it (a Section's header slot).</param>
        public ParamChoice(EditorContext ctx, int index, string label = null, double cellWidth = 0, bool vertical = false, string[] names = null, int[] raws = null, bool compact = false)
        {
            this.ctx = ctx;
            ParamIndex = index;
            this.raws = raws;   // for a parameter that is not an enum: names and the raw value each button sets; the button nearest the value is lit
            canvas = new AvaloniaCanvas(this);
            gesture = new EditGesture(this);
            var def = ctx.Table[index];
            strip = new ChoiceStrip(LabelCase.Format(label ?? ctx.LabelOf(index)), names ?? ParamMapping.ChoiceNames(def), cellWidth, vertical, canvas);
            if (names == null && ParamMapping.IsToggle(def)) toggle = new ToggleFace(strip.Label, strip.Width, canvas, compact);
            Width = toggle?.Width ?? strip.Width;
            Height = toggle?.Height ?? strip.Height;
            Binding = ctx.Bind(index, Show);
            ToolTip = def.Description;
            Cursor = Cursors.Hand;
            AutomationProperties.SetName(this, strip.Label);
            if (ctx.Explain is { } explain)
            {
                PointerEntered += (s, e) => explain.Hover(index);
                PointerExited += (s, e) => explain.Unhover(index);
            }
            Show(Binding.Value);
            AppliesDim.Follow(this, ctx, index);
        }

        public ParamBinding Binding { get; }
        public string Label => strip.Label;
        public bool Vertical => strip.Vertical;

        /// <summary>An Off/On switch, drawn as one toggle (a click switches it).</summary>
        public bool IsToggle => toggle != null;

        /// <summary>Whether a toggle is on (lit).</summary>
        public bool IsOn => toggle != null && selected == 1;

        /// <summary>Where choice <paramref name="i"/>'s button is (for tests); a toggle's one button for either.</summary>
        public Rect CellBounds(int i)
        {
            var r = toggle?.Button ?? strip.Cell(i);
            return new Rect(r.X, r.Y, r.Width, r.Height);
        }

        void Show(int raw)
        {
            selected = raw - Binding.Def.Min;
            if (raws != null)
            {
                selected = 0;
                for (int k = 1; k < raws.Length; k++) if (System.Math.Abs(raws[k] - raw) < System.Math.Abs(raws[selected] - raw)) selected = k;
            }
            InvalidateVisual();
        }

        int CellAt(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            if (toggle != null) return toggle.Hit(p.X, p.Y) ? 0 : -1;
            return strip.CellAt(p.X, p.Y);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            int i = CellAt(e);
            if (i >= 0)
            {
                gesture.Begin();
                // A toggle switches; a row picks the button.
                Binding.Set(raws != null ? raws[i] : toggle != null ? (selected == 1 ? Binding.Def.Min : Binding.Def.Max) : Binding.Def.Min + i);
                gesture.End();
            }
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int i = CellAt(e);
            if (i != hover)
            {
                hover = i;
                InvalidateVisual();
            }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            hover = -1;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (toggle != null) toggle.Draw(canvas.On(dc), selected == 1, hover >= 0, ctx.Accent);
            else strip.Draw(canvas.On(dc), selected, hover, ctx.Accent);
        }
    }

    /// <summary>A control that can take the slack of a justified row or column (Layout.Rows).</summary>
    internal interface IStretch
    {
        /// <summary>True: it takes the width left in its row (or the height left in its column) when the row is justified.</summary>
        bool Stretch { get; }
    }

    /// <summary>
    /// A titled panel holding controls. In a justified layout (Layout.Rows) it is as tall as its row, and the last Section of a
    /// row, or every one marked <see cref="Stretch"/>, takes the width the row has left; its content stays top left.
    /// </summary>
    internal sealed class Section : Border, IStretch
    {
        /// <param name="header">
        /// UX49: a control in the title's line at the right, the Section's On switch (<see cref="ParamChoice"/> with <c>compact</c>) and/or a
        /// <see cref="ColorDot"/>. The title stays at the left; the line is as tall as the control needs.
        /// </param>
        public Section(string title, NeoColor accent, Control content, Control header = null)
        {
            Title = title;
            ContentControl = content;
            Background = KitTheme.Panel;
            BorderBrush = KitTheme.PanelEdge;
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(6);
            Padding = new Thickness(10, 6, 10, 8);
            Margin = new Thickness(4);
            AutomationProperties.SetName(this, title);
            var body = new SectionBody();
            body.Children.Add(new TextBlock
            {
                Text = title.ToUpperInvariant(),
                Foreground = KitTheme.Brush(accent),
                FontFamily = KitTheme.FontFamily,
                FontSize = 10.5,
                FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(0, 0, 0, 4),
            });
            if (header != null) body.Children.Add(header);
            body.Children.Add(content);
            body.HasHeader = header != null;
            Header = header;
            Child = body;
        }

        public string Title { get; }

        /// <summary>The control in the title's line, or null.</summary>
        public Control Header { get; }

        /// <summary>The section's body content (below the title/header).</summary>
        public Control ContentControl { get; }

        /// <summary>Dims this Section's body content when <paramref name="active"/> is false while leaving its header toggle undimmed.</summary>
        public Section DimWhenOff(EditorContext ctx, Func<bool> active, double inactiveOpacity = AppliesDim.InactiveOpacity)
        {
            AppliesDim.Follow(ContentControl, ctx, active, inactiveOpacity);
            return this;
        }

        /// <summary>Marks the Section that takes the slack of its row, in place of the last one (several marked ones share it).</summary>
        public bool Stretch { get; set; }
    }

    /// <summary>
    /// UX49: a small filled dot in a color a panel or voice goes by (Neo Harmony's voices, whose keyboard markers wear the same color). It is a mark, not a
    /// control: it takes no input, has a tooltip and an accessible name, and is the size of a text line so it sits in a Section's header slot.
    /// </summary>
    internal sealed class ColorDot : NeoElement
    {
        readonly AvaloniaCanvas canvas;
        NeoColor color;

        public ColorDot(NeoColor color, string tooltip = null, double size = 16)
        {
            this.color = color;
            canvas = new AvaloniaCanvas(this);
            Width = size;
            Height = size;
            IsHitTestVisible = tooltip != null;
            if (tooltip != null)
            {
                ToolTip = tooltip;
                AutomationProperties.SetName(this, tooltip);
            }
        }

        /// <summary>The dot's color.</summary>
        public NeoColor Color
        {
            get => color;
            set
            {
                color = value;
                InvalidateVisual();
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = Bounds.Width > 0 ? Bounds.Width : Width, h = Bounds.Height > 0 ? Bounds.Height : Height;
            double r = Math.Min(w, h) * 0.34;
            canvas.On(dc).Ellipse(new NeoPoint(w / 2, h / 2), r, r, color, NeoStroke.None);
        }
    }

    /// <summary>
    /// A Section's inside: the title, then the content. In a justified layout a content that takes slack
    /// (a picture marked Stretch, a row or column with a Section in it) gets the height the Section has left.
    /// </summary>
    internal sealed class SectionBody : Panel
    {
        /// <summary>The line the title stands on has a control at its right (the second child); the content is the last.</summary>
        public bool HasHeader { get; set; }

        /// <summary>The least gap between the title and its header control.</summary>
        const double HeaderGap = 12;

        /// <summary>The space under a header control (the title's own margin is 4).</summary>
        const double HeaderBelow = 2;

        protected override Size MeasureOverride(Size availableSize)
        {
            double w = 0, h = 0;
            int first = HasHeader ? 2 : 1;
            for (int i = first; i < Children.Count; i++)
            {
                var c = Children[i];
                c.Measure(new Size(availableSize.Width, double.PositiveInfinity));
                w = Math.Max(w, c.DesiredSize.Width);
            }
            var title = Children[0];
            title.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            double line = title.DesiredSize.Height;
            double titleWidth = title.DesiredSize.Width;
            if (HasHeader)
            {
                var header = Children[1];
                header.Measure(Size.Infinity);
                line = Math.Max(line, header.DesiredSize.Height + HeaderBelow);
                titleWidth += HeaderGap + header.DesiredSize.Width;
            }
            w = Math.Max(w, titleWidth);
            h = line;
            for (int i = first; i < Children.Count; i++) h += Children[i].DesiredSize.Height;
            return new Size(w, h);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var title = Children[0];
            double line = title.DesiredSize.Height;
            if (HasHeader)
            {
                var header = Children[1];
                line = Math.Max(line, header.DesiredSize.Height + HeaderBelow);
                // The title's text is centred on the control's height (its own bottom margin is not part of the text).
                double text = title.DesiredSize.Height - 4;
                title.Arrange(new Rect(0, Math.Max(0, (line - HeaderBelow - text) / 2), title.DesiredSize.Width, title.DesiredSize.Height));
                header.Arrange(new Rect(Math.Max(title.DesiredSize.Width + HeaderGap, finalSize.Width - header.DesiredSize.Width), 0, header.DesiredSize.Width, header.DesiredSize.Height));
            }
            else title.Arrange(new Rect(0, 0, title.DesiredSize.Width, line));
            double y = line;
            bool justified = GetValue(JustifiedRows.JustifiedProperty);
            int first = HasHeader ? 2 : 1;
            for (int i = first; i < Children.Count; i++)
            {
                var c = Children[i];
                double h = c.DesiredSize.Height;
                if (justified && i == Children.Count - 1 && Layout.Fills(c)) h = Math.Max(h, finalSize.Height - y);
                c.Arrange(new Rect(0, y, Math.Max(finalSize.Width, c.DesiredSize.Width), h));
                y += h;
            }
            return finalSize;
        }
    }

    /// <summary>
    /// What <see cref="Layout.Rows"/> returns: its rows, one under the other, every row as wide as the widest. Inside it, a row
    /// gives the width it has left to its stretching child (or its last Section) and a column the height, and a Section is as
    /// tall as its row. A row that is not in one (Layout.Row on its own) is laid out as it always was.
    /// </summary>
    internal sealed class JustifiedRows : Panel
    {
        /// <summary>True inside <see cref="Layout.Rows"/> (inherited by everything in it): rows, columns and Sections justify.</summary>
        public static readonly AttachedProperty<bool> JustifiedProperty =
            AvaloniaProperty.RegisterAttached<JustifiedRows, Control, bool>("Justified", false, inherits: true);

        public JustifiedRows()
        {
            SetValue(JustifiedProperty, true);
        }

        /// <summary>The width every row has: the widest row's (after measuring).</summary>
        public double RowWidth { get; private set; }

        protected override Size MeasureOverride(Size availableSize)
        {
            double w = 0, h = 0;
            foreach (var c in Children)
            {
                if (!c.IsVisible) continue;
                c.Measure(Size.Infinity);
                w = Math.Max(w, c.DesiredSize.Width);
                h += c.DesiredSize.Height;
            }
            RowWidth = w;
            return new Size(w, h);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double y = 0;
            foreach (var c in Children)
            {
                if (!c.IsVisible) continue;
                bool wide = c is RowPanel || c is ColumnPanel || c is Section || c is IStretch { Stretch: true };
                // Content that does not stretch stays at its size, at the left.
                c.Arrange(new Rect(0, y, wide ? RowWidth : Math.Min(c.DesiredSize.Width, RowWidth), c.DesiredSize.Height));
                y += c.DesiredSize.Height;
            }
            return new Size(RowWidth, y);
        }
    }

    /// <summary>A row of controls (Layout.Row): a horizontal stack that, inside Layout.Rows, gives its slack to a stretching child.</summary>
    internal sealed class RowPanel : StackPanel
    {
        public RowPanel()
        {
            Orientation = Orientation.Horizontal;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            bool justified = GetValue(JustifiedRows.JustifiedProperty);
            // UX49: a row with a tempo-time control in it stands its knobs on one line. The control is the row's tallest child (its Free | Sync line hangs under
            // its knob), so the knobs beside it, centred in the row, stood 12 pt lower than its own; they all stand at the row's top instead.
            bool align = Children.Any(c => c.IsVisible && c is ParamTempoTime);
            if (!justified && !align) return base.ArrangeOverride(finalSize);
            var kids = Children.Where(c => c.IsVisible).ToList();
            double slack = justified ? Math.Max(0, finalSize.Width - kids.Sum(c => c.DesiredSize.Width + Spacing) + (kids.Count > 0 ? Spacing : 0)) : 0;
            var takers = justified ? Layout.SlackTakers(kids) : new List<Control>();
            double x = 0;
            foreach (var c in kids)
            {
                double w = c.DesiredSize.Width + (takers.Contains(c) ? slack / takers.Count : 0);
                // The knobs' centres stand on one line: the tempo control's knob is at the top, so a smaller knob (or a row of them) is lowered by the difference of the radii.
                double lineD = align ? Children.OfType<ParamTempoTime>().First(t => t.IsVisible).Knob.Diameter : 0;
                double d = c is Knob k ? k.Diameter : c is RowPanel inner && inner.Children.Count > 0 && inner.Children.All(g => g is Knob || !g.IsVisible || g.Height == 1) && inner.Children.OfType<Knob>().Any() ? inner.Children.OfType<Knob>().First().Diameter : c is UniformGrid ug && ug.Children.Count > 0 && ug.Children.All(g => g is Knob) ? ((Knob)ug.Children[0]).Diameter : -1;
                if (align && c is ParamTempoTime) c.Arrange(new Rect(x, 0, w, c.DesiredSize.Height));
                else if (align && d >= 0) c.Arrange(new Rect(x, Math.Max(0, (lineD - d) / 2), w, c.DesiredSize.Height));
                else c.Arrange(new Rect(x, 0, w, Math.Max(finalSize.Height, c.DesiredSize.Height)));
                x += w + Spacing;
            }
            return finalSize;
        }
    }

    /// <summary>A column of controls (Layout.Column): a vertical stack that, inside Layout.Rows, gives its slack to a stretching child.</summary>
    internal sealed class ColumnPanel : StackPanel
    {
        public ColumnPanel()
        {
            Orientation = Orientation.Vertical;
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (!GetValue(JustifiedRows.JustifiedProperty)) return base.ArrangeOverride(finalSize);
            var kids = Children.Where(c => c.IsVisible).ToList();
            double slack = Math.Max(0, finalSize.Height - kids.Sum(c => c.DesiredSize.Height + Spacing) + (kids.Count > 0 ? Spacing : 0));
            var takers = Layout.SlackTakers(kids);
            double y = 0;
            foreach (var c in kids)
            {
                double h = c.DesiredSize.Height + (takers.Contains(c) ? slack / takers.Count : 0);
                c.Arrange(new Rect(0, y, Math.Max(finalSize.Width, c.DesiredSize.Width), h));
                y += h + Spacing;
            }
            return finalSize;
        }
    }

    /// <summary>Lays controls out in a row.</summary>
    internal static class Layout
    {
        public static StackPanel Row(params Control[] items)
        {
            var p = new RowPanel();
            foreach (var i in items) if (i != null) p.Children.Add(i);
            return p;
        }

        public static StackPanel Column(params Control[] items)
        {
            var p = new ColumnPanel();
            foreach (var i in items) if (i != null) p.Children.Add(i);
            return p;
        }

        /// <summary>
        /// Rows of panels as one block: every row gets the width of the widest row; the last Section of a row (or each one marked
        /// <see cref="Section.Stretch"/>) takes what the row has left; a Section is as tall as its row; content is left-aligned.
        /// Each item is a row (Layout.Row of Sections) or a single Section.
        /// </summary>
        public static Panel Rows(params Control[] rows)
        {
            var p = new JustifiedRows();
            foreach (var r in rows) if (r != null) p.Children.Add(r);
            return p;
        }

        public static Control Gap(double w, double h = 1) => new Control { Width = w, Height = h };

        /// <summary>Controls in a grid of <paramref name="columns"/> columns.</summary>
        public static UniformGrid Grid(int columns, params Control[] items)
        {
            var g = new UniformGrid { Columns = columns };
            foreach (var i in items) if (i != null) g.Children.Add(i);
            return g;
        }

        /// <summary>Whether a control can take slack: a Section, anything marked Stretch, or a row or column with such a child.</summary>
        internal static bool Fills(Control c) => c switch
        {
            Section => true,
            IStretch s => s.Stretch,
            RowPanel r => r.Children.Any(k => k.IsVisible && Fills(k)),
            ColumnPanel col => col.Children.Any(k => k.IsVisible && Fills(k)),
            _ => false,
        };

        /// <summary>Who shares a row's (or column's) slack: the children marked Stretch, else the last that can take it.</summary>
        internal static List<Control> SlackTakers(List<Control> kids)
        {
            var marked = kids.Where(k => k is IStretch { Stretch: true }).ToList();
            if (marked.Count > 0) return marked;
            var last = kids.LastOrDefault(Fills);
            return last == null ? new List<Control>() : new List<Control> { last };
        }
    }

    /// <summary>
    /// The one 33 ms timer every animated <see cref="GraphView"/> shares (as MixerTicker does for the mixers): it runs while at least
    /// one graph is shown, and stops with the last.
    /// </summary>
    internal static class GraphTicker
    {
        static readonly List<GraphView> graphs = new();
        static DispatcherTimer timer;

        /// <summary>The graphs the timer redraws (tests).</summary>
        internal static int Count => graphs.Count;

        /// <summary>The timers running: 0 or 1, however many graphs there are (tests).</summary>
        internal static int Timers => timer?.IsEnabled == true ? 1 : 0;

        internal static void Add(GraphView graph)
        {
            if (graphs.Contains(graph)) return;
            graphs.Add(graph);
            if (timer == null)
            {
                timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
                timer.Tick += (s, e) => Tick();
            }
            timer.Start();
        }

        internal static void Remove(GraphView graph)
        {
            graphs.Remove(graph);
            if (graphs.Count == 0) timer?.Stop();
        }

        /// <summary>One tick: every shown graph redraws unless it says nothing changed (the timer's; tests call it).</summary>
        internal static void Tick()
        {
            foreach (var g in graphs.ToArray()) g.Tick();
        }
    }

    /// <summary>
    /// A surface redrawn by a callback, on demand and (when <c>animate</c>) about 30 times a
    /// second while shown: curves, envelopes, waves, meters. The callback draws on an INeoCanvas,
    /// inside the frame (Core/Graphs.cs: GraphFrame).
    /// </summary>
    internal class GraphView : NeoElement, IStretch
    {
        readonly Action<INeoCanvas, NeoRect> draw;
        readonly AvaloniaCanvas canvas;
        readonly bool animate;
        readonly Func<long> revision;
        long drawn = -1;
        bool stretch;
        readonly double width, height;

        /// <param name="revision">Optional: a number that changes whenever the picture would. The graph then redraws on the shared tick only when it differs from the one last drawn (a static curve: on a parameter change only); without it, every tick.</param>
        public GraphView(double width, double height, Action<INeoCanvas, NeoRect> draw, bool animate = false, Func<long> revision = null)
        {
            this.animate = animate;
            this.revision = revision;
            this.width = width;
            this.height = height;
            Width = width;
            Height = height;
            this.draw = draw;
            canvas = new AvaloniaCanvas(this);
            if (animate)
            {
                Loaded += (s, e) => GraphTicker.Add(this);
                Unloaded += (s, e) => GraphTicker.Remove(this);
            }
        }

        /// <summary>How many redraws the shared tick has asked for (tests).</summary>
        internal int Redraws { get; private set; }

        /// <summary>The shared tick: a redraw when shown, and when the revision (if there is one) has moved.</summary>
        internal void Tick()
        {
            if (!IsEffectivelyVisible) return;
            if (revision != null)
            {
                long now = revision();
                if (now == drawn) return;
                drawn = now;
            }
            Redraws++;
            InvalidateVisual();
        }

        /// <summary>
        /// True: the size given is a minimum and the picture fills the room it is given (a Section's width, the height a row
        /// has left); false (the default): exactly that size.
        /// </summary>
        public bool Stretch
        {
            get => stretch;
            set
            {
                if (stretch == value) return;
                stretch = value;
                Width = value ? double.NaN : width;
                Height = value ? double.NaN : height;
                MinWidth = value ? width : 0;
                MinHeight = value ? height : 0;
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch;
                InvalidateMeasure();
            }
        }

        /// <summary>True while it redraws on its own (shown, and animated).</summary>
        public bool Animating => animate && IsVisible && IsLoaded;

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (!animate || change.Property != IsVisibleProperty) return;
            if (IsVisible && IsLoaded) GraphTicker.Add(this);
            else GraphTicker.Remove(this);
        }

        protected override void OnRender(DrawingContext dc)
        {
            var r = new NeoRect(0, 0, Bounds.Width > 0 ? Bounds.Width : width, Bounds.Height > 0 ? Bounds.Height : height);
            var c = canvas.On(dc);
            GraphFrame.Draw(c, Plot(r), draw);
            DrawBelow(c, r);
        }

        /// <summary>The part of the surface the frame and the graph fill (all of it unless a subclass keeps a strip).</summary>
        protected virtual NeoRect Plot(NeoRect whole) => whole;

        /// <summary>Draws outside the frame, after the graph (a caption).</summary>
        protected virtual void DrawBelow(INeoCanvas c, NeoRect whole)
        {
        }
    }

    /// <summary>
    /// The Explain strip (neo-learn.md §5.3): the control you touch, its value and who set it (Manual, Agent or Automation),
    /// what it does and what you will hear. State and drawing are the kit's core (Core/Explain.cs).
    /// </summary>
    internal sealed class ExplainStrip : GraphView
    {
        readonly EditorContext ctx;

        public ExplainStrip(EditorContext ctx, double width)
            : base(width, ExplainPainter.Height, (c, r) => ExplainPainter.Draw(c, r, ctx.Explain?.Current, ctx.Accent), animate: true)
        {
            this.ctx = ctx;
        }

        /// <summary>What it shows now (null: nothing touched yet).</summary>
        public ExplainLine Line => ctx.Explain?.Current;
    }

    /// <summary>Vertical level meter in dB (−60 … +6), reading a value 30 times a second, with a short caption under its bar.</summary>
    internal sealed class Meter : GraphView
    {
        /// <summary>The height of the strip under the bar that holds the caption.</summary>
        public const double CaptionHeight = 12;

        const double CaptionSize = 8.5;

        /// <param name="level">The level as a gain; with <paramref name="reduction"/>, the gain applied (≤ 1), drawn as a bar growing down from 0 dB.</param>
        /// <param name="height">The meter's whole height, caption included.</param>
        /// <param name="caption">The word under the bar; null: from the label ("Input" is "In", "Output" is "Out", a reduction bar "GR"); "": none.</param>
        public Meter(string label, Func<float> level, NeoColor color, double height = 120, bool reduction = false, string caption = null)
            : base(16, height, (c, r) => MeterPainter.Draw(c, r, level(), color, reduction), animate: true)
        {
            Caption = caption ?? CaptionFor(label, reduction);
            ToolTip = label;
            AutomationProperties.SetName(this, label);
        }

        /// <summary>The word drawn under the bar (empty: none).</summary>
        public string Caption { get; }

        /// <summary>The caption a meter gets from its label: In, Out, GR; L and R for a stereo pair; none for a label that is neither.</summary>
        public static string CaptionFor(string label, bool reduction)
        {
            if (reduction) return "GR";
            if (string.IsNullOrEmpty(label)) return "";
            if (label.EndsWith(" L", StringComparison.Ordinal)) return "L";
            if (label.EndsWith(" R", StringComparison.Ordinal)) return "R";
            if (label.StartsWith("Input", StringComparison.Ordinal)) return "In";
            if (label.StartsWith("Output", StringComparison.Ordinal)) return "Out";
            return "";
        }

        protected override NeoRect Plot(NeoRect whole) =>
            Caption.Length == 0 ? whole : new NeoRect(whole.X, whole.Y, whole.Width, Math.Max(0, whole.Height - CaptionHeight));

        protected override void DrawBelow(INeoCanvas c, NeoRect whole)
        {
            if (Caption.Length == 0) return;
            c.Text(Caption, whole.X + whole.Width / 2, whole.Bottom - CaptionHeight + 2, CaptionSize, Palette.DimText, align: NeoAlign.Center);
        }
    }

    /// <summary>A compact drop-down for an enum parameter with many choices (click for the list).</summary>
    internal sealed class ParamDropdown : NeoElement
    {
        readonly EditorContext ctx;
        readonly string[] names;
        readonly AvaloniaCanvas canvas;
        readonly EditGesture gesture;
        int selected;

        public int ParamIndex { get; }

        /// <param name="names">UX49: the words to show for the choices, in the parameter's order, where its own names are not the editor's (Neo Pulse's "1x" reads "1×"); null: the parameter's.</param>
        public ParamDropdown(EditorContext ctx, int index, string label = null, double width = 110, string[] names = null)
        {
            this.ctx = ctx;
            ParamIndex = index;
            var def = ctx.Table[index];
            this.names = names ?? LabelCase.FormatAll(def.Names) ?? new[] { "Off", "On" };
            Label = LabelCase.Format(label ?? ctx.LabelOf(index));
            Width = width;
            Height = DropdownFace.Height;
            canvas = new AvaloniaCanvas(this);
            gesture = new EditGesture(this);
            Binding = ctx.Bind(index, raw => { selected = raw - def.Min; InvalidateVisual(); });
            selected = Binding.Value - def.Min;
            ToolTip = def.Description;
            Cursor = Cursors.Hand;
            AutomationProperties.SetName(this, Label);
            if (ctx.Explain is { } explain)
            {
                PointerEntered += (s, e) => explain.Hover(index);
                PointerExited += (s, e) => explain.Unhover(index);
            }
            AppliesDim.Follow(this, ctx, index);
        }

        public ParamBinding Binding { get; }
        public string Label { get; }

        /// <summary>The list, while it is open (for tests).</summary>
        public ContextMenu Menu { get; private set; }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            var menu = new ContextMenu();
            for (int i = 0; i < names.Length; i++)
            {
                int choice = i;
                var item = new MenuItem { Header = names[i], ToggleType = MenuItemToggleType.Radio, IsChecked = i == selected };
                item.Click += (s, a) =>
                {
                    gesture.Begin();
                    Binding.Set(Binding.Def.Min + choice);
                    gesture.End();
                };
                menu.Items.Add(item);
            }
            menu.Closed += (s, a) => { if (Menu == menu) Menu = null; };
            menu.PlacementTarget = this;
            menu.Placement = PlacementMode.Bottom;
            Menu = menu;
            menu.Open(this);
            e.Handled = true;
        }

        protected override void OnRender(DrawingContext dc) =>
            DropdownFace.Draw(canvas.On(dc), Bounds.Width > 0 ? Bounds.Width : Width, Label, DropdownFace.TextOf(names, selected), ctx.Accent);
    }

    /// <summary>
    /// A compact stepped picker for a song-wavetable slot parameter (1..200, or 0 = None + 1..200): arrows and wheel step
    /// through filled song wave slots, clicking the middle opens the slot menu, and <see cref="CreateWithLoad"/> pairs it
    /// with a "Load…" button that loads an audio file into the song's wavetable and selects its slot.
    /// </summary>
    internal sealed class WaveSlotPicker : NeoElement
    {
        const double Arrow = 20;
        const int MaxSongSlots = 200;
        readonly EditorContext ctx;
        readonly Func<BuzzGUI.Interfaces.IWavetable> wavetable;
        readonly AvaloniaCanvas canvas;
        readonly EditGesture gesture;
        readonly int slotOffset;
        readonly bool allowNone;
        string cachedText;

        public int ParamIndex { get; }
        public ParamBinding Binding { get; }
        public string Label { get; }
        public ContextMenu Menu { get; private set; }

        public WaveSlotPicker(EditorContext ctx, int index, string label = null, double width = 128, Func<BuzzGUI.Interfaces.IWavetable> wavetable = null)
        {
            this.ctx = ctx;
            this.wavetable = wavetable;
            ParamIndex = index;
            var def = ctx.Table[index];
            slotOffset = (int)System.Math.Round(def.A);
            allowNone = slotOffset == 0 && def.Min == 0;
            Label = LabelCase.Format(label ?? ctx.LabelOf(index));
            Width = width;
            Height = DropdownFace.Height;
            canvas = new AvaloniaCanvas(this);
            gesture = new EditGesture(this);
            Binding = ctx.Bind(index, _ => RefreshReadout());
            ToolTip = def.Description;
            Cursor = Cursors.Hand;
            AutomationProperties.SetName(this, Label);
            if (ctx.Explain is { } explain)
            {
                PointerEntered += (s, e) => explain.Hover(index);
                PointerExited += (s, e) => explain.Unhover(index);
            }
            AppliesDim.Follow(this, ctx, index);
            Poll.Every(this, 0.4, RefreshReadout);
            RefreshReadout();
        }

        BuzzGUI.Interfaces.IWavetable Table() => wavetable?.Invoke() ?? ctx.Machine?.Graph?.Buzz?.Song?.Wavetable;

        int SlotOf(int raw) => raw + slotOffset;

        int RawOf(int slot) => System.Math.Clamp(slot - slotOffset, Binding.Def.Min, Binding.Def.Max);

        /// <summary>The two-digit slot and wave name ("01 Bells"), or "None" when no wave is loaded in the slot.</summary>
        public string ValueText => cachedText ?? FormatReadout(Table(), SlotOf(Binding.Value));

        public void RefreshReadout()
        {
            string next = FormatReadout(Table(), SlotOf(Binding.Value));
            if (next == cachedText) return;
            cachedText = next;
            InvalidateVisual();
        }

        public static string FormatReadout(BuzzGUI.Interfaces.IWavetable table, int slot, int maxNameChars = 12)
        {
            if (slot <= 0) return "None";
            string name = null;
            bool found = false;
            try
            {
                var waves = table?.Waves;
                var w = waves != null && slot >= 1 && slot <= waves.Count ? waves[slot - 1] : null;
                var layer = w?.Layers?.FirstOrDefault(l => l != null && l.SampleCount > 0);
                if (layer != null) { found = true; name = w.Name; }
            }
            catch (Exception) { }
            if (!found) return "None";
            string number = slot.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
            name = (name ?? "").Trim();
            if (name.Length > maxNameChars) name = name.Substring(0, maxNameChars - 1).TrimEnd() + "…";
            return name.Length == 0 ? number : number + " " + name;
        }

        List<int> FilledSlots()
        {
            var list = new List<int>();
            if (allowNone) list.Add(0);
            try
            {
                var waves = Table()?.Waves;
                if (waves != null)
                    for (int i = 0; i < waves.Count && i < MaxSongSlots; i++)
                        if (waves[i]?.Layers?.Any(l => l != null && l.SampleCount > 0) == true) list.Add(i + 1);
            }
            catch (Exception) { }
            return list;
        }

        public void Step(int dir, bool fromWheel = false)
        {
            int curSlot = SlotOf(Binding.Value);
            var choices = FilledSlots();
            int nextSlot;
            if (choices.Count == 0 || (choices.Count == 1 && choices[0] == 0))
            {
                int minSlot = allowNone ? 0 : 1;
                nextSlot = System.Math.Clamp(curSlot + dir, minSlot, MaxSongSlots);
            }
            else
            {
                int idx = choices.IndexOf(curSlot);
                if (idx >= 0) nextSlot = choices[System.Math.Clamp(idx + dir, 0, choices.Count - 1)];
                else if (dir > 0)
                {
                    int after = choices.FindIndex(c => c > curSlot);
                    nextSlot = after >= 0 ? choices[after] : choices[choices.Count - 1];
                }
                else
                {
                    int before = choices.FindLastIndex(c => c < curSlot);
                    nextSlot = before >= 0 ? choices[before] : choices[0];
                }
            }
            int nextRaw = RawOf(nextSlot);
            if (nextRaw == Binding.Value) return;
            if (fromWheel) gesture.Wheel();
            else gesture.Begin();
            Binding.Set(nextRaw);
            if (!fromWheel) gesture.End();
            RefreshReadout();
        }

        void OpenMenu()
        {
            var menu = new ContextMenu();
            int curSlot = SlotOf(Binding.Value);
            var filled = FilledSlots();
            if (filled.Count == 0)
            {
                for (int s = 1; s <= 8; s++) filled.Add(s);
            }
            else if (!filled.Contains(curSlot) && curSlot >= 0)
            {
                filled.Add(curSlot);
                filled.Sort();
            }
            foreach (int slot in filled)
            {
                int pick = slot;
                string readout = slot == 0 ? "None" : FormatReadout(Table(), slot, 24);
                string header = slot > 0 && readout == "None" ? $"{slot:00} (empty)" : readout;
                var item = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio, IsChecked = slot == curSlot };
                item.Click += (s, a) =>
                {
                    gesture.Begin();
                    Binding.Set(RawOf(pick));
                    gesture.End();
                    RefreshReadout();
                };
                menu.Items.Add(item);
            }
            menu.Closed += (s, a) => { if (Menu == menu) Menu = null; };
            menu.PlacementTarget = this;
            menu.Placement = PlacementMode.Bottom;
            Menu = menu;
            menu.Open(this);
        }

        /// <summary>Loads an audio file into the current empty slot (or first empty slot) of the song wavetable and selects it.</summary>
        public bool LoadFromFile(string path)
        {
            try
            {
                var table = Table();
                if (table == null || string.IsNullOrEmpty(path)) return false;
                int slot = SlotOf(Binding.Value);
                var waves = table.Waves;
                bool emptyHere = slot >= 1 && slot <= waves.Count && (waves[slot - 1] == null || waves[slot - 1].Layers.Count == 0);
                if (!emptyHere)
                {
                    slot = -1;
                    for (int i = 0; i < waves.Count && i < MaxSongSlots; i++)
                        if (waves[i] == null || waves[i].Layers.Count == 0) { slot = i + 1; break; }
                    if (slot < 0)
                    {
                        MessageBox.Show("The song's wavetable is full.", Label);
                        return false;
                    }
                }
                table.LoadWave(slot - 1, path, System.IO.Path.GetFileNameWithoutExtension(path), false);
                gesture.Begin();
                Binding.Set(RawOf(slot));
                gesture.End();
                cachedText = null;
                RefreshReadout();
                ctx.RaiseChanged();
                return true;
            }
            catch (Exception e)
            {
                MessageBox.Show($"Couldn't load {System.IO.Path.GetFileName(path)}: {e.Message}", Label);
                return false;
            }
        }

        /// <summary>Builds a row holding a <see cref="WaveSlotPicker"/> and a "Load…" button aligned with its box.</summary>
        public static Control CreateWithLoad(EditorContext ctx, int index, out WaveSlotPicker picker, string label = null, double pickerWidth = 124, double loadWidth = 56, Func<BuzzGUI.Interfaces.IWavetable> wavetable = null)
        {
            var p = new WaveSlotPicker(ctx, index, label, pickerWidth, wavetable);
            picker = p;
            var load = new ActionButton("Load…", ctx.Accent, loadWidth)
            {
                ToolTip = "Load an audio file into the song's wavetable and select its slot",
            };
            AppliesDim.Follow(load, ctx, index);
            load.Click += () => EditorFiles.Open(load, "Load a wave",
                "Audio (*.wav;*.aif;*.aiff;*.flac;*.ogg)|*.wav;*.aif;*.aiff;*.flac;*.ogg|All files (*.*)|*.*",
                file => p.LoadFromFile(file));
            return Layout.Row(p, Layout.Gap(4), Layout.Column(Layout.Gap(1, 18), load));
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            double x = e.GetPosition(this).X;
            double w = Bounds.Width > 0 ? Bounds.Width : Width;
            if (x < Arrow) Step(-1);
            else if (x > w - Arrow) Step(1);
            else OpenMenu();
            e.Handled = true;
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            Step(e.Delta > 0 ? -1 : 1, fromWheel: true);
            e.Handled = true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var c = canvas.On(dc);
            double w = Bounds.Width > 0 ? Bounds.Width : Width;
            c.Text(Label, 1, 0, Tokens.FontCaption, Palette.DimText);
            var r = new NeoRect(0, 18, w, 22);
            c.Rect(r, Palette.Background, new NeoStroke(Palette.PanelEdge, 1), Tokens.RadiusSmall);
            c.Text("◀", Arrow / 2, 21, 10, ctx.Accent, align: NeoAlign.Center);
            c.Text("▶", w - Arrow / 2, 21, 10, ctx.Accent, align: NeoAlign.Center);
            int slot = SlotOf(Binding.Value);
            string readout = ValueText;
            string face = readout == "None" && slot > 1 ? $"{slot:00} · Empty" : readout;
            c.Text(face, Arrow + 3, 21, 11.5, readout == "None" ? Palette.DimText : Palette.Text, maxWidth: System.Math.Max(10, w - 2 * Arrow - 6));
        }
    }

    /// <summary>Shortcuts editors use to lay out many parameters.</summary>
    internal static class Build
    {
        /// <summary>Knobs for parameters in a grid of <paramref name="columns"/> columns.</summary>
        public static UniformGrid Knobs(EditorContext ctx, int columns, double diameter, params int[] indices)
        {
            var g = new UniformGrid { Columns = columns };
            foreach (int i in indices) g.Children.Add(new ParamKnob(ctx, i, diameter: diameter));
            return g;
        }

        /// <summary>A picture of an ADSR envelope from four parameters (times in seconds, sustain 0 … 1).</summary>
        public static GraphView Envelope(EditorContext ctx, int attack, int decay, int sustain, int release, double width = 150, double height = 56)
        {
            var view = new GraphView(width, height, (c, r) =>
            {
                double a = ctx.Value(attack), d = ctx.Value(decay), s = ctx.Value(sustain), rl = ctx.Value(release);
                EnvelopePainter.Adsr(c, r, a, d, s, rl, ctx.Accent);
            });
            ctx.Changed += view.InvalidateVisual;
            return view;
        }
    }

    /// <summary>A small button drawn in the theme.</summary>
    internal sealed class ActionButton : NeoElement
    {
        readonly NeoColor accent;
        readonly AvaloniaCanvas canvas;
        string text;
        bool hover, lit;

        public ActionButton(string text, NeoColor accent, double width = 90)
        {
            Text = text;
            this.accent = accent;
            canvas = new AvaloniaCanvas(this);
            Width = width;
            Height = ButtonFace.Height;
            Cursor = Cursors.Hand;
        }

        public string Text
        {
            get => text;
            set
            {
                text = value;
                AutomationProperties.SetName(this, value);
            }
        }

        public event Action Click;

        /// <summary>Drawn as on (a button that turns something on and off, or chooses one of a row).</summary>
        public bool Lit
        {
            get => lit;
            set
            {
                if (lit == value) return;
                lit = value;
                InvalidateVisual();
            }
        }

        protected override void OnMouseEnter(MouseEventArgs e) { hover = true; InvalidateVisual(); }
        protected override void OnMouseLeave(MouseEventArgs e) { hover = false; InvalidateVisual(); }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            Click?.Invoke();
            e.Handled = true;
        }

        protected override void OnRender(DrawingContext dc) =>
            ButtonFace.Draw(canvas.On(dc), Bounds.Width > 0 ? Bounds.Width : Width, Bounds.Height > 0 ? Bounds.Height : Height, Text, hover || lit, accent);
    }

    /// <summary>
    /// Runs an action now and then while an element is shown: for state that changes without a
    /// parameter changing (a table or bank loaded with the song or a preset).
    /// </summary>
    internal static class Poll
    {
        public static void Every(Control owner, double seconds, Action action)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            timer.Tick += (s, e) => action();
            owner.Loaded += (s, e) => timer.Start();
            owner.Unloaded += (s, e) => timer.Stop();
        }
    }
}
