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
        readonly NeoElement owner;
        ParamEdits open, wheel;
        DispatcherTimer timer;

        public EditGesture(NeoElement owner)
        {
            this.owner = owner;
        }

        public void Begin()
        {
            EndWheel();
            open?.End();
            open = owner.Edits;
            open?.Begin();
        }

        public void End()
        {
            open?.End();
            open = null;
        }

        public void Wheel()
        {
            if (wheel == null)
            {
                wheel = owner.Edits;
                wheel?.Begin();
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
            Label = label ?? ctx.LabelOf(index);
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

        void Show(int raw)
        {
            Value = Binding.Normalized(raw);
            ValueText = Binding.Def.Describe(raw);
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

        public ParamChoice(EditorContext ctx, int index, string label = null, double cellWidth = 0, bool vertical = false, string[] names = null, int[] raws = null)
        {
            this.ctx = ctx;
            this.raws = raws;   // for a parameter that is not an enum: names and the raw value each button sets; the button nearest the value is lit
            canvas = new AvaloniaCanvas(this);
            gesture = new EditGesture(this);
            var def = ctx.Table[index];
            strip = new ChoiceStrip(label ?? ctx.LabelOf(index), names ?? ParamMapping.ChoiceNames(def), cellWidth, vertical, canvas);
            if (names == null && ParamMapping.IsToggle(def)) toggle = new ToggleFace(strip.Label, strip.Width, canvas);
            Width = toggle?.Width ?? strip.Width;
            Height = toggle?.Height ?? strip.Height;
            Binding = ctx.Bind(index, Show);
            ToolTip = def.Description;
            Cursor = Cursors.Hand;
            AutomationProperties.SetName(this, strip.Label);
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
        public Section(string title, NeoColor accent, Control content)
        {
            Title = title;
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
            body.Children.Add(content);
            Child = body;
        }

        public string Title { get; }

        /// <summary>Marks the Section that takes the slack of its row, in place of the last one (several marked ones share it).</summary>
        public bool Stretch { get; set; }
    }

    /// <summary>
    /// A Section's inside: the title, then the content. In a justified layout a content that takes slack
    /// (a picture marked Stretch, a row or column with a Section in it) gets the height the Section has left.
    /// </summary>
    internal sealed class SectionBody : Panel
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            double w = 0, h = 0;
            foreach (var c in Children)
            {
                c.Measure(new Size(availableSize.Width, double.PositiveInfinity));
                w = Math.Max(w, c.DesiredSize.Width);
                h += c.DesiredSize.Height;
            }
            return new Size(w, h);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double y = 0;
            bool justified = GetValue(JustifiedRows.JustifiedProperty);
            for (int i = 0; i < Children.Count; i++)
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
            if (!GetValue(JustifiedRows.JustifiedProperty)) return base.ArrangeOverride(finalSize);
            var kids = Children.Where(c => c.IsVisible).ToList();
            double slack = Math.Max(0, finalSize.Width - kids.Sum(c => c.DesiredSize.Width + Spacing) + (kids.Count > 0 ? Spacing : 0));
            var takers = Layout.SlackTakers(kids);
            double x = 0;
            foreach (var c in kids)
            {
                double w = c.DesiredSize.Width + (takers.Contains(c) ? slack / takers.Count : 0);
                c.Arrange(new Rect(x, 0, w, Math.Max(finalSize.Height, c.DesiredSize.Height)));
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
    /// A surface redrawn by a callback, on demand and (when <c>animate</c>) about 30 times a
    /// second while shown: curves, envelopes, waves, meters. The callback draws on an INeoCanvas,
    /// inside the frame (Core/Graphs.cs: GraphFrame).
    /// </summary>
    internal class GraphView : NeoElement, IStretch
    {
        readonly Action<INeoCanvas, NeoRect> draw;
        readonly AvaloniaCanvas canvas;
        readonly DispatcherTimer timer;
        readonly double width, height;
        bool stretch;

        public GraphView(double width, double height, Action<INeoCanvas, NeoRect> draw, bool animate = false)
        {
            this.width = width;
            this.height = height;
            Width = width;
            Height = height;
            this.draw = draw;
            canvas = new AvaloniaCanvas(this);
            if (animate)
            {
                timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
                timer.Tick += (s, e) => { if (IsEffectivelyVisible) InvalidateVisual(); };
                Loaded += (s, e) => timer.Start();
                Unloaded += (s, e) => timer.Stop();
            }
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
        public bool Animating => timer?.IsEnabled == true;

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (timer == null || change.Property != IsVisibleProperty) return;
            if (IsVisible && IsLoaded) timer.Start();
            else timer.Stop();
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

        public ParamDropdown(EditorContext ctx, int index, string label = null, double width = 110)
        {
            this.ctx = ctx;
            var def = ctx.Table[index];
            names = def.Names ?? new[] { "Off", "On" };
            Label = label ?? ctx.LabelOf(index);
            Width = width;
            Height = DropdownFace.Height;
            canvas = new AvaloniaCanvas(this);
            gesture = new EditGesture(this);
            Binding = ctx.Bind(index, raw => { selected = raw - def.Min; InvalidateVisual(); });
            selected = Binding.Value - def.Min;
            ToolTip = def.Description;
            Cursor = Cursors.Hand;
            AutomationProperties.SetName(this, Label);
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
        bool hover;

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

        protected override void OnMouseEnter(MouseEventArgs e) { hover = true; InvalidateVisual(); }
        protected override void OnMouseLeave(MouseEventArgs e) { hover = false; InvalidateVisual(); }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            Click?.Invoke();
            e.Handled = true;
        }

        protected override void OnRender(DrawingContext dc) =>
            ButtonFace.Draw(canvas.On(dc), Bounds.Width > 0 ? Bounds.Width : Width, Bounds.Height > 0 ? Bounds.Height : Height, Text, hover, accent);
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
