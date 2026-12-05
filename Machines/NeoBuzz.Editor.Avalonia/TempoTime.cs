// Fork (docs/sdk/tempo-sync.md, SYN1): the one tempo-time control every Neo editor shows for a musical timing. It is the rate or time knob,
// one compact line under it (a Free | Sync switch and, in Sync, the Feel picker: Straight, Dotted, Triplet, Quintuplet). In Free the knob reads Hz or ms as it
// always did; in Sync the same knob steps through the divisions from long to short (8 bars to 1/64) and reads the division with its feel
// ("1/8 dotted"). What it shows and writes is the toolkit-free TimingModel (Core/TimingModel.cs); this file draws it and routes the
// input, as the kit's other controls do.

using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using NeoBuzz.Dsp;

namespace NeoBuzz.Editor
{
    /// <summary>Where one timing's parameters are in the machine's table (-1: it has none).</summary>
    internal sealed class TempoTimeSpec
    {
        /// <summary>The Sync list (it holds Free as its first entry) or, with <see cref="Mode"/>, the Rate list of divisions.</summary>
        public int Division;
        public int Feel = -1;
        /// <summary>The Song tempo / Free time switch of Neo Arp's shape; -1 when Free is an entry of the Division list.</summary>
        public int Mode = -1;
        /// <summary>The knob that sets the free value (Hz, or ms). -1: the timing has no value of its own to turn (SYN1b: Neo Prism's delay, whose Free leaves its own
        /// times alone and whose Sync rounds them to a note); the knob then is the division's (UX49): it steps through the divisions, long to short, reads the
        /// division ("1/8") and, in Free, reads "Free" and is dimmed; turning it in Free picks that division, as the drop-down it replaces did.</summary>
        public int Rate = -1;
        /// <summary>The free value and the synced one are shown in Hz (an LFO), otherwise as a time.</summary>
        public bool Hz;
        /// <summary>The longest time the machine runs (s); divisions that do not fit at the song's tempo are greyed out and clamp. 0: none.</summary>
        public double MaxSeconds;
        /// <summary>The label over the knob when it differs from the parameter's name.</summary>
        public string RateLabel;
        public double KnobDiameter = 54;
        /// <summary>Kept for the editors that set it: there is one layout now (the Free | Sync switch and the Feel on one line under the knob), so it changes nothing.</summary>
        public bool Wide;
    }

    /// <summary>One entry of a picker's menu.</summary>
    internal readonly struct TimingItem
    {
        public TimingItem(string text, bool enabled, bool selected, Action pick)
        {
            Text = text; Enabled = enabled; Selected = selected; Pick = pick;
        }

        public string Text { get; }
        public bool Enabled { get; }
        public bool Selected { get; }
        public Action Pick { get; }
    }

    /// <summary>The state the pieces of one control share: the bindings, the model, and the writes.</summary>
    internal sealed class TempoTimeController
    {
        readonly EditorContext ctx;
        readonly TempoTimeSpec spec;
        readonly ParamBinding division, feel, mode, rate;
        int lastDivision = int.MinValue;

        public TempoTimeController(EditorContext ctx, TempoTimeSpec spec, Action<int> changed)
        {
            this.ctx = ctx;
            this.spec = spec;
            Model = new TimingModel(ctx.Table[spec.Division], spec.Feel >= 0 ? ctx.Table[spec.Feel] : null, spec.Mode >= 0 ? ctx.Table[spec.Mode] : null, spec.Hz, spec.MaxSeconds);
            division = ctx.Bind(spec.Division, v => { Remember(); changed(v); });
            if (spec.Feel >= 0) feel = ctx.Bind(spec.Feel, changed);
            if (spec.Mode >= 0) mode = ctx.Bind(spec.Mode, v => { Remember(); changed(v); });
            if (spec.Rate >= 0) rate = ctx.Bind(spec.Rate, changed);
            Remember();
        }

        public TimingModel Model { get; }
        public TempoTimeSpec Spec => spec;
        public EditorContext Context => ctx;
        /// <summary>The free rate or time parameter (what the knob is in Free); null for a timing with no value of its own.</summary>
        public ParamBinding Rate => rate;

        public int DivisionRaw => division.Value;
        public int FeelRaw => feel?.Value ?? 0;
        public int ModeRaw => mode?.Value ?? 0;
        public bool IsFree => Model.IsFree(DivisionRaw, ModeRaw);
        public double Tempo => ctx.SongTempo();

        void Remember()
        {
            if (!Model.IsFree(division.Value, mode?.Value ?? 0)) lastDivision = division.Value;
        }

        public void Apply(TimingWrite w)
        {
            if (w.Division is int d) division.Set(d);
            if (w.Feel is int f && feel != null) feel.Set(f);
            if (w.Mode is int m && mode != null) mode.Set(m);
        }

        public void PickFree() => Apply(Model.PickFree());
        public void PickSync() => Apply(Model.PickSync(DivisionRaw, lastDivision));

        /// <summary>The knob moved in Sync: to step <paramref name="step"/> of the divisions, long to short.</summary>
        public void PickStep(int step) => Apply(Model.PickStep(DivisionRaw, FeelRaw, step, Tempo));

        public int Step => Model.StepOf(DivisionRaw, FeelRaw);

        /// <summary>What the time comes to at the song's tempo ("1/8 dotted = 352 ms at 128 BPM"); the knob's tooltip in Sync.</summary>
        public string Readout() => Model.Readout(DivisionRaw, FeelRaw, ModeRaw, Tempo, "");

        public string KnobText => Model.KnobText(DivisionRaw, FeelRaw, ModeRaw, Tempo);

        /// <summary>
        /// What the knob of a timing with no value of its own says: "Free", or the division alone ("1/8"; the Feel beside it says "Dotted", so the knob does not say it
        /// twice), with "(clamped)" after a division the machine cannot run at this tempo.
        /// </summary>
        public string DivisionText => IsFree ? "Free" : Model.DivisionText(DivisionRaw, FeelRaw, ModeRaw) + (Model.Clamped(DivisionRaw, FeelRaw, ModeRaw, Tempo) ? " (clamped)" : "");

        /// <summary>The step the knob of a timing with no value of its own shows in Free: the last division it had, or a quarter note.</summary>
        public int RememberedStep
        {
            get
            {
                if (lastDivision != int.MinValue) return Model.StepOf(lastDivision, FeelRaw);
                for (int i = 0; i < Model.Steps.Count; i++) if (Model.Steps[i].Beats == 1) return i;
                return 0;
            }
        }

        /// <summary>The divisions the drop-down of a timing with no knob lists, longest first; the ones that cannot fit the machine's longest time at this tempo are greyed out.</summary>
        public IEnumerable<TimingItem> DivisionItems()
        {
            int shown = Model.Shown(DivisionRaw, FeelRaw, out _).Index;
            foreach (var e in Model.Steps)
            {
                var pick = e;
                yield return new TimingItem(TempoSync.Label(e.DivisionBeats, 0), Model.Fits(e, FeelRaw, Tempo), !IsFree && e.Index == shown,
                    () => Apply(Model.PickDivision(DivisionRaw, FeelRaw, pick)));
            }
        }

        public IEnumerable<TimingItem> FeelItems()
        {
            var names = Model.FeelNames;
            int shown = Model.ShownFeel(DivisionRaw, FeelRaw);
            for (int i = 0; i < names.Length; i++)
            {
                int pick = i;
                yield return new TimingItem(names[i], true, i == shown, () => Apply(Model.PickFeel(DivisionRaw, FeelRaw, ctx.Table[spec.Feel].Min + pick)));
            }
        }

        public string FeelText => Model.FeelNames[Math.Clamp(Model.ShownFeel(DivisionRaw, FeelRaw), 0, Model.FeelNames.Length - 1)];
    }

    /// <summary>
    /// The rate or time knob of a timing. In Free it is the machine's own parameter knob (Hz or ms); in Sync it steps through the divisions
    /// from long to short and reads the division with its feel.
    /// </summary>
    internal sealed class TimingKnob : Knob
    {
        readonly TempoTimeController c;
        readonly string freeLabel;

        public TimingKnob(EditorContext ctx, TempoTimeController controller, double diameter, string label)
            : base(ctx.Accent, diameter)
        {
            c = controller;
            // A timing with no value of its own (Neo Prism's delay) is its division's knob: it has no free value to bind, and its parameter is the division.
            var def = c.Rate?.Def ?? ctx.Table[c.Spec.Division];
            freeLabel = label ?? def.Name;
            Label = freeLabel;
            Origin = 0;
            if (c.Rate != null)
            {
                Origin = ParamMapping.ArcOrigin(def);
                Default = c.Rate.Normalized(def.Default);
                BindModulation(ctx.Machine, c.Rate.Parameter, c.Rate.Track, c.Rate.Normalized);
            }
            else
            {
                int n = c.Model.Steps.Count;
                Default = n > 1 ? c.RememberedStep / (double)(n - 1) : 0;
            }
            UserChanged += t =>
            {
                if (c.Rate != null && c.IsFree) c.Rate.Set(c.Rate.RawFromNormalized(t));
                else c.PickStep((int)Math.Round(t * Math.Max(1, c.Model.Steps.Count - 1)));
            };
            int index = c.Spec.Rate >= 0 ? c.Spec.Rate : c.Spec.Division;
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
            Show();
        }

        /// <summary>What the label says in Sync: the knob does not run on a free time then, so "Free time" reads "Time" (UX49: it read "Free time 1/16" beside a lit Sync).</summary>
        internal static string SyncLabel(string label) =>
            label != null && label.StartsWith("Free ", StringComparison.Ordinal) && label.Length > 5 ? char.ToUpperInvariant(label[5]) + label.Substring(6) : label;

        /// <summary>Shows what the timing is now (the free value, or the division); called when any of its parameters or the tempo change.</summary>
        public void Show()
        {
            var def = c.Rate?.Def;
            string label = c.IsFree ? freeLabel : SyncLabel(freeLabel);
            if (label != Label) Label = label;
            if (c.Rate == null)
            {
                // The division's knob: in Sync it is on its division, in Free it rests on the last one, dimmed, and says "Free".
                int n = c.Model.Steps.Count;
                Steps = Math.Max(1, n - 1);
                Value = n > 1 ? (c.IsFree ? c.RememberedStep : c.Step) / (double)(n - 1) : 0;
                ValueText = c.DivisionText;
                Opacity = c.IsFree ? Tokens.DimmedOpacity : 1;
                ToolTip = c.IsFree ? "Free: the times stay as set. Turn to round them to a note of the song's tempo." : c.Readout() + ". Turn to step through the divisions, long to short.";
            }
            else if (c.IsFree)
            {
                Steps = def.Max - def.Min;
                Value = c.Rate.Normalized(c.Rate.Value);
                ValueText = def.Describe(c.Rate.Value);
                ToolTip = def.Description;
            }
            else
            {
                int n = c.Model.Steps.Count;
                Steps = Math.Max(1, n - 1);
                Value = n > 1 ? c.Step / (double)(n - 1) : 0;
                ValueText = c.KnobText;
                ToolTip = c.Readout() + ". Turn to step through the divisions, long to short.";
            }
            Refresh();
        }
    }

    /// <summary>The Free | Sync switch, in the house style of the choice buttons (a row of two, the lit one in the accent).</summary>
    internal sealed class TimingSwitch : NeoElement
    {
        const double Row = 22;
        readonly TempoTimeController c;
        readonly AvaloniaCanvas canvas;
        readonly EditGesture gesture;
        readonly NeoColor accent;
        int hover = -1;

        public TimingSwitch(TempoTimeController controller, NeoColor accent, double width)
        {
            c = controller;
            this.accent = accent;
            Width = width;
            Height = Row;
            canvas = new AvaloniaCanvas(this);
            gesture = new EditGesture(this);
            Cursor = Cursors.Hand;
            ToolTip = "Free runs on the knob's own value; Sync locks to the song's tempo";
            AutomationProperties.SetName(this, "Timing");
        }

        /// <summary>0 when Free is lit, 1 when Sync is (for tests).</summary>
        public int Selected => c.IsFree ? 0 : 1;

        double CellWidth => (Bounds.Width > 0 ? Bounds.Width : Width) / 2;

        /// <summary>The middle of a button (for tests).</summary>
        public Point CellCentre(int i) => new Point(CellWidth * i + CellWidth / 2, Row / 2);

        int CellAt(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            return p.X < 0 || p.X >= CellWidth * 2 || p.Y < 0 || p.Y > Row ? -1 : (int)(p.X / CellWidth);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = CellAt(e);
            if (h != hover) { hover = h; InvalidateVisual(); }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            hover = -1;
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            int i = CellAt(e);
            if (i < 0) return;
            gesture.Begin();
            if (i == 0) c.PickFree(); else c.PickSync();
            gesture.End();
            e.Handled = true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var cv = (INeoCanvas)canvas.On(dc);
            double cw = CellWidth;
            string[] names = { "Free", "Sync" };
            int selected = Selected;
            var accentFill = accent.WithAlpha(0x38);
            for (int i = 0; i < 2; i++)
            {
                var r = new NeoRect(i * cw, 0, cw - 2, Row);
                bool on = i == selected;
                cv.Rect(r, on ? accentFill : i == hover ? Palette.Track : Palette.Panel, new NeoStroke(on ? accent : Palette.PanelEdge, 1), 3);
                cv.Text(names[i], r.X + r.Width / 2, r.Y + (r.Height - 15) / 2, 11, on ? accent : Palette.Text, on, NeoAlign.Center);
            }
        }
    }

    /// <summary>A compact drop-down over a list a callback makes (the picker's content follows the tempo and the other values).</summary>
    internal sealed class TimingDropdown : NeoElement
    {
        const double CompactHeight = 22;
        readonly string label;
        readonly Func<string> text;
        readonly Func<IEnumerable<TimingItem>> items;
        readonly Func<bool> active;
        readonly AvaloniaCanvas canvas;
        readonly EditGesture gesture;
        readonly NeoColor accent;

        public TimingDropdown(string label, double width, NeoColor accent, Func<string> text, Func<IEnumerable<TimingItem>> items, Func<bool> active, string tip)
        {
            this.label = label; this.text = text; this.items = items; this.active = active; this.accent = accent;
            Width = width;
            Height = CompactHeight;
            canvas = new AvaloniaCanvas(this);
            gesture = new EditGesture(this);
            ToolTip = tip;
            Cursor = Cursors.Hand;
            AutomationProperties.SetName(this, label);
        }

        /// <summary>The list, while it is open (for tests).</summary>
        public ContextMenu Menu { get; private set; }

        /// <summary>The text it shows now (for tests).</summary>
        public string Text => text();

        /// <summary>The entries it would list now (for tests).</summary>
        public IEnumerable<TimingItem> Items => items();

        public void Refresh()
        {
            Opacity = active() ? 1 : Tokens.DimmedOpacity;
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            var menu = new ContextMenu();
            foreach (var it in items())
            {
                var item = it;
                var mi = new MenuItem { Header = item.Text, ToggleType = MenuItemToggleType.Radio, IsChecked = item.Selected, IsEnabled = item.Enabled };
                mi.Click += (s, a) =>
                {
                    gesture.Begin();
                    item.Pick();
                    gesture.End();
                };
                menu.Items.Add(mi);
            }
            menu.Closed += (s, a) => { if (Menu == menu) Menu = null; };
            menu.PlacementTarget = this;
            menu.Placement = PlacementMode.Bottom;
            Menu = menu;
            menu.Open(this);
            e.Handled = true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var cv = (INeoCanvas)canvas.On(dc);
            double w = Bounds.Width > 0 ? Bounds.Width : Width;
            cv.Rect(new NeoRect(0, 0, w, CompactHeight), Palette.Background, new NeoStroke(Palette.PanelEdge, 1), 3);
            cv.Text(text(), 6, 3, 11.5, Palette.Text, maxWidth: Math.Max(10, w - 22));
            cv.Text("▾", w - 14, 3, 11, accent);
        }
    }

    /// <summary>
    /// The control itself: build it with <see cref="Create"/> where an editor shows a timing. One layout for every timing (UX8): the knob
    /// stands in the middle of the control's height, as a plain knob stands in its row, and one compact line hangs under it: the Free | Sync
    /// switch and, in Sync, the Feel beside it. The line has the same room in Free and in Sync (<see cref="TempoTimeLayout"/>), so the knob
    /// never moves, and it sits on the row's grid with the other knobs.
    /// </summary>
    internal sealed class ParamTempoTime : Panel
    {
        readonly DispatcherTimer timer;
        readonly Control slot;
        readonly bool hasFeel;
        double shownTempo = double.NaN;

        public ParamTempoTime(EditorContext ctx, TempoTimeSpec spec)
        {
            Controller = new TempoTimeController(ctx, spec, _ => Refresh());
            var c = Controller;
            hasFeel = spec.Feel >= 0;
            // The knob stands in every timing (UX49): the free value's, or, with no value of its own, the division's.
            Knob = new TimingKnob(ctx, c, spec.KnobDiameter, spec.RateLabel);
            slot = Knob;
            double slotWidth = Knob.Width;
            Switch = new TimingSwitch(c, ctx.Accent, TempoTimeLayout.SwitchWidth);
            Children.Add(slot);
            Children.Add(Switch);
            if (hasFeel)
            {
                Feel = new TimingDropdown("Feel", TempoTimeLayout.FeelWidth, ctx.Accent, () => c.FeelText, c.FeelItems, () => !c.IsFree, "Straight, dotted (x 3/2), triplet (x 2/3) or quintuplet (x 4/5); in Sync");
                Children.Add(Feel);
            }
            Width = TempoTimeLayout.Width(slotWidth, hasFeel);
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += (s, e) => { if (IsEffectivelyVisible && c.Tempo != shownTempo) Refresh(); };
            AttachedToVisualTree += (s, e) => timer.Start();
            DetachedFromVisualTree += (s, e) => timer.Stop();
            Refresh();
        }

        public TempoTimeController Controller { get; }

        /// <summary>The names of the parameters this control binds (the division, the Feel, the Timing switch and the rate knob): what a test asks to see that every parameter has a control.</summary>
        public IReadOnlyList<string> BoundNames
        {
            get
            {
                var t = Controller.Context.Table;
                var s = Controller.Spec;
                var r = new List<string> { t[s.Division].Name };
                if (s.Rate >= 0) r.Add(t[s.Rate].Name);
                if (s.Feel >= 0) r.Add(t[s.Feel].Name);
                if (s.Mode >= 0) r.Add(t[s.Mode].Name);
                return r;
            }
        }

        public TimingKnob Knob { get; }
        public TimingSwitch Switch { get; }
        public TimingDropdown Feel { get; }

        /// <summary>The knob's middle, from the control's top, as laid out now (for tests).</summary>
        public double KnobCentreY => slot.Bounds.Y + slot.Bounds.Height / 2;

        protected override Size MeasureOverride(Size availableSize)
        {
            foreach (var child in Children) child.Measure(Size.Infinity);
            return new Size(Width, TempoTimeLayout.Height(slot.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            double h = Math.Max(finalSize.Height, TempoTimeLayout.Height(slot.DesiredSize.Height));
            double sh = slot.DesiredSize.Height;
            double top = TempoTimeLayout.KnobTop(h, sh);
            slot.Arrange(new Rect((finalSize.Width - slot.DesiredSize.Width) / 2, top, slot.DesiredSize.Width, sh));
            double x = TempoTimeLayout.LineLeft(finalSize.Width, hasFeel), y = TempoTimeLayout.LineTop(h, sh);
            Switch.Arrange(new Rect(x, y, TempoTimeLayout.SwitchWidth, TempoTimeLayout.LineHeight));
            if (Feel != null)
                Feel.Arrange(new Rect(x + TempoTimeLayout.SwitchWidth + TempoTimeLayout.FeelGap, y, TempoTimeLayout.FeelWidth, TempoTimeLayout.LineHeight));
            return new Size(finalSize.Width, h);
        }

        void Refresh()
        {
            shownTempo = Controller.Tempo;
            Knob?.Show();
            Switch.InvalidateVisual();
            if (Feel != null)
            {
                // The Feel only means something in Sync: in Free it is not shown, and its room stays, so nothing else moves.
                Feel.IsVisible = !Controller.IsFree;
                Feel.Refresh();
            }
            Refreshed?.Invoke();
        }

        /// <summary>Raised after the control has shown what its timing is now: a value, the Free | Sync switch, or the song's tempo changed (Neo Prism's Low time and High time follow it).</summary>
        public event Action Refreshed;

        /// <summary>The control for a timing: the knob, the Free | Sync switch under it and, in Sync, the Feel beside the switch.</summary>
        public static ParamTempoTime Create(EditorContext ctx, TempoTimeSpec spec) => new ParamTempoTime(ctx, spec);
    }
}
