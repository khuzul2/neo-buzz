#nullable disable
#if AVALONIA   // the taps page is the studio's (Avalonia) editor's; the machine's other flavours show no taps
// Neo Delay's Taps page (docs/specs/neo-delay.md): a Main | Taps switch in the editor's header, and under it one row for each tap (each track of the
// machine): On, Free | Sync, the note value and its Feel, the free time, Level, Pan, Feedback and Tone, each a value bar you drag. Above the rows a
// shared time line shows where each tap sits (its time, as tall as its level, left of the picture in the accent colour and right in the other).
// The page has the size of the Main page, so the window does not change when the tab does; it shows only the tracks the machine has, and its
// Add and Remove buttons change the machine's track count (one tap each).

using System;
using System.Collections.Generic;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;
using NeoBuzz.Editor;
using KitTheme = NeoBuzz.Editor.Theme;

namespace NeoBuzz.Delay
{
    /// <summary>A value bar for one parameter of a tap: drag along it, wheel, double-click for the default.</summary>
    internal sealed class TapSlider : NeoElement
    {
        public const double Row = 22;
        readonly ParamBinding binding;
        readonly NeoColor accent;
        readonly Func<string> text;
        readonly Func<bool> active;
        readonly AvaloniaCanvas canvas;
        readonly EditGesture gesture;
        bool dragging;

        public TapSlider(ParamBinding binding, NeoColor accent, double width, string name, string tip, Func<string> text = null, Func<bool> active = null)
        {
            this.binding = binding;
            this.accent = accent;
            this.text = text;
            this.active = active;
            Width = width;
            Height = Row;
            canvas = new AvaloniaCanvas(this);
            gesture = new EditGesture(this);
            Cursor = Cursors.SizeWE;
            ToolTip = tip;
            AutomationProperties.SetName(this, name);
        }

        public ParamBinding Binding => binding;

        /// <summary>What it shows now (tests).</summary>
        public string Shown => text?.Invoke() ?? binding.Def.Describe(binding.Value);

        public void Refresh()
        {
            Opacity = active == null || active() ? 1 : 0.45;
            InvalidateVisual();
        }

        double W => Bounds.Width > 0 ? Bounds.Width : Width;

        void SetFrom(MouseEventArgs e)
        {
            double t = Math.Clamp(e.GetPosition(this).X / W, 0, 1);
            binding.Set(binding.RawFromNormalized(t));
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            if (e.ClickCount >= 2)
            {
                gesture.Begin();
                binding.Set(binding.Def.Default);
                gesture.End();
                e.Handled = true;
                return;
            }
            gesture.Begin();
            dragging = true;
            CaptureMouse();
            SetFrom(e);
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging) SetFrom(e);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!dragging) return;
            dragging = false;
            ReleaseMouseCapture();
            gesture.End();
            e.Handled = true;
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            int span = binding.Def.Max - binding.Def.Min;
            int step = Math.Max(1, span / 100) * (e.Delta > 0 ? 1 : -1);
            gesture.Wheel();
            binding.Set(binding.Value + step);
            e.Handled = true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var cv = (INeoCanvas)canvas.On(dc);
            double w = W;
            var def = binding.Def;
            cv.Rect(new NeoRect(0, 0, w, Row), Palette.Background, new NeoStroke(Palette.PanelEdge, 1), 3);
            double t = binding.Normalized(binding.Value);
            bool bipolar = def.Kind == MapKind.Bipolar;
            double x0 = bipolar ? w / 2 : 1, x1 = 1 + t * (w - 2);
            if (bipolar && x1 < x0) (x0, x1) = (x1, x0);
            if (x1 - x0 > 0.5) cv.Rect(new NeoRect(x0, 1, x1 - x0, Row - 2), accent.WithAlpha(0x50), new NeoStroke(accent.WithAlpha(0), 0), 2);
            cv.Text(Shown, w / 2, 3, 11, Palette.Text, align: NeoAlign.Center, maxWidth: w - 6);
        }
    }

    /// <summary>A tap's On switch.</summary>
    internal sealed class TapToggle : NeoElement
    {
        readonly ParamBinding binding;
        readonly NeoColor accent;
        readonly AvaloniaCanvas canvas;
        readonly EditGesture gesture;

        public TapToggle(ParamBinding binding, NeoColor accent, double width, string tip)
        {
            this.binding = binding;
            this.accent = accent;
            Width = width;
            Height = TapSlider.Row;
            canvas = new AvaloniaCanvas(this);
            gesture = new EditGesture(this);
            Cursor = Cursors.Hand;
            ToolTip = tip;
            AutomationProperties.SetName(this, "Tap on");
        }

        public bool IsOn => binding.Value > binding.Def.Min;

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            gesture.Begin();
            binding.Set(IsOn ? binding.Def.Min : binding.Def.Max);
            gesture.End();
            e.Handled = true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var cv = (INeoCanvas)canvas.On(dc);
            double w = Bounds.Width > 0 ? Bounds.Width : Width;
            bool on = IsOn;
            cv.Rect(new NeoRect(0, 0, w, TapSlider.Row), on ? accent.WithAlpha(0x38) : Palette.Background, new NeoStroke(on ? accent : Palette.PanelEdge, 1), 3);
            cv.Text(on ? "On" : "Off", w / 2, 3, 11, on ? accent : Palette.DimText, on, NeoAlign.Center);
        }
    }

    /// <summary>The Main | Taps switch in the editor's header.</summary>
    internal sealed class TapTabs : NeoElement
    {
        readonly NeoColor accent;
        readonly AvaloniaCanvas canvas;
        static readonly string[] Names = { "Main", "Taps" };
        int selected, hover = -1;

        public TapTabs(NeoColor accent, int selected)
        {
            this.accent = accent;
            this.selected = selected;
            Width = 128;
            Height = 22;
            canvas = new AvaloniaCanvas(this);
            Cursor = Cursors.Hand;
            VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetName(this, "Pages");
            ToolTip = "Main: the delay. Taps: one extra delay for each track of the machine";
        }

        public int Selected
        {
            get => selected;
            set
            {
                if (value == selected) return;
                selected = value;
                InvalidateVisual();
                SelectedChanged?.Invoke(value);
            }
        }

        public event Action<int> SelectedChanged;

        int At(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            return p.X < 0 || p.X >= 128 || p.Y < 0 || p.Y > 22 ? -1 : (int)(p.X / 64);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = At(e);
            if (h != hover) { hover = h; InvalidateVisual(); }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            hover = -1;
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            int i = At(e);
            if (i >= 0) Selected = i;
            e.Handled = true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var cv = (INeoCanvas)canvas.On(dc);
            for (int i = 0; i < 2; i++)
            {
                var r = new NeoRect(i * 64, 0, 62, 22);
                bool on = i == selected;
                cv.Rect(r, on ? accent.WithAlpha(0x38) : i == hover ? Palette.Track : Palette.Panel, new NeoStroke(on ? accent : Palette.PanelEdge, 1), 3);
                cv.Text(Names[i], r.X + r.Width / 2, 3, 12, on ? accent : Palette.Text, on, NeoAlign.Center);
            }
        }
    }

    /// <summary>The Taps page: the shared time line over one row for each tap the machine has.</summary>
    internal sealed class TapsPage : StackPanel
    {
        const double ColTap = 44, ColOn = 44, ColMode = 72, ColDiv = 92, ColFeel = 96, ColTime = 96, ColValue = 100, Gap = 4;
        readonly IMachine machine;
        readonly NeoColor accent, partner;
        readonly EditorContext main;
        readonly Func<double> tempo;
        readonly List<TapRow> rows = new List<TapRow>();
        readonly GraphView timeline;
        readonly TextBlock none;
        readonly StackPanel rowHost;
        readonly ActionButton add, remove;
        readonly DispatcherTimer timer;
        int shownCount = -1;
        double shownTempo = double.NaN;

        sealed class TapRow
        {
            public EditorContext Ctx;
            public StackPanel Panel;
            public ParamValues Values;
            public TempoTimeController Timing;
            public TapToggle On;
            public TimingSwitch Mode;
            public TimingDropdown Division, Feel;
            public TapSlider Time, Level, Pan, Feedback, Tone;

            public void Refresh()
            {
                Division.Refresh();
                Feel.Refresh();
                foreach (var s in new[] { Time, Level, Pan, Feedback, Tone }) s.Refresh();
                Mode.InvalidateVisual();
                On.InvalidateVisual();
            }
        }

        public TapsPage(IMachine machine, EditorContext main, NeoColor accent, NeoColor partner, double width)
        {
            this.machine = machine;
            this.main = main;
            this.accent = accent;
            this.partner = partner;
            Orientation = Orientation.Vertical;
            Width = width;
            tempo = () => main.SongTempo();
            AutomationProperties.SetName(this, "Page: Taps");

            timeline = new GraphView(width - 24, 52, DrawTimeline)
            {
                ToolTip = "Where each tap sits in time (its delay), as tall as its level: left of centre channels in the accent colour, right in the other. The song's beats behind",
            };
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
            add = new ActionButton("Add tap", accent, 84);
            remove = new ActionButton("Remove tap", accent, 96);
            add.Click += () => SetCount(machine.TrackCount + 1);
            remove.Click += () => SetCount(machine.TrackCount - 1);
            var buttons = Layout.Row(add, Layout.Gap(4), remove);
            DockPanel.SetDock(buttons, Dock.Right);
            head.Children.Add(buttons);
            head.Children.Add(new TextBlock
            {
                Text = "Each track of the machine is a tap: a delay of the dry input with its own time, level, pan, feedback and tone.",
                Foreground = KitTheme.Brush(Palette.DimText),
                FontFamily = KitTheme.FontFamily,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
            });
            Children.Add(Pad(head));
            Children.Add(Pad(timeline));
            Children.Add(Pad(Header()));

            rowHost = new StackPanel { Orientation = Orientation.Vertical, Spacing = 3, Margin = new Thickness(12, 0, 12, 0) };
            var group = machine.ParameterGroups[2];
            for (int t = 0; t < TapBank.MaxTaps; t++)
            {
                var row = BuildRow(group, t);
                rows.Add(row);
                rowHost.Children.Add(row.Panel);
            }
            none = new TextBlock
            {
                Text = "No taps yet. Press Add tap, or add tracks to the machine (up to 8), and each track is a tap.",
                Foreground = KitTheme.Brush(Palette.DimText),
                FontFamily = KitTheme.FontFamily,
                FontSize = 12,
                Margin = new Thickness(12, 18, 12, 0),
            };
            Children.Add(rowHost);
            Children.Add(none);

            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            timer.Tick += (s, e) => Poll();
            AttachedToVisualTree += (s, e) => { timer.Start(); Poll(); };
            DetachedFromVisualTree += (s, e) => timer.Stop();
            Poll();
        }

        /// <summary>How many tap rows are showing (tests).</summary>
        public int ShownRows { get { int n = 0; foreach (var r in rows) if (r.Panel.IsVisible) n++; return n; } }

        /// <summary>The control of a row's column by name (tests).</summary>
        public Control Cell(int tap, string column) => column switch
        {
            "On" => rows[tap].On,
            "Mode" => rows[tap].Mode,
            "Division" => rows[tap].Division,
            "Feel" => rows[tap].Feel,
            "Time" => rows[tap].Time,
            "Level" => rows[tap].Level,
            "Pan" => rows[tap].Pan,
            "Feedback" => rows[tap].Feedback,
            "Tone" => rows[tap].Tone,
            _ => null,
        };

        public ActionButton AddButton => add;
        public ActionButton RemoveButton => remove;
        public GraphView Timeline => timeline;

        static Control Pad(Control c)
        {
            c.Margin = new Thickness(12, c.Margin.Top, 12, c.Margin.Bottom);
            return c;
        }

        Control Header()
        {
            Control H(string text, double w) => new TextBlock
            {
                Text = text,
                Width = w,
                Foreground = KitTheme.Brush(Palette.DimText),
                FontFamily = KitTheme.FontFamily,
                FontSize = 10.5,
                FontWeight = FontWeight.SemiBold,
                TextAlignment = TextAlignment.Center,
            };
            var row = Layout.Row(H("TAP", ColTap), H("", ColOn), H("TIMING", ColMode + Gap + ColDiv + Gap + ColFeel), H("TIME", ColTime), H("LEVEL", ColValue), H("PAN", ColValue), H("FEEDBACK", ColValue), H("TONE", ColValue));
            for (int i = 0; i < row.Children.Count; i++) row.Children[i].Margin = new Thickness(0, 0, i == 0 || i == 1 ? Gap : Gap, 0);
            row.Margin = new Thickness(0, 2, 0, 1);
            return row;
        }

        void SetCount(int count)
        {
            count = Math.Clamp(count, 0, TapBank.MaxTaps);
            if (count != machine.TrackCount) machine.TrackCount = count;
            Poll();
        }

        TapRow BuildRow(IParameterGroup group, int t)
        {
            var slots = new List<ParamSlot>();
            for (int k = 0; k < TapP.Count; k++) slots.Add(new ParamSlot(group.Parameters[k], t));
            var ctx = new EditorContext(machine, Params.Taps, accent, slots);
            ctx.Changed += main.RaiseChanged;   // the preset bar marks the preset edited
            var r = new TapRow { Ctx = ctx, Values = new ParamValues(Params.Taps) };
            var spec = new TempoTimeSpec { Division = TapP.TapSync, Feel = TapP.TapFeel, Rate = TapP.TapTime, MaxSeconds = TapBank.MaxSeconds };
            r.Timing = new TempoTimeController(ctx, spec, _ => RefreshRow(r));
            var c = r.Timing;
            string n = (t + 1).ToString();
            r.On = new TapToggle(ctx.Bind(TapP.TapOn, _ => r.On?.InvalidateVisual()), accent, ColOn, "Tap " + n + " on or off");
            r.Mode = new TimingSwitch(c, accent, ColMode);
            r.Division = new TimingDropdown("Tap " + n + " note value", ColDiv, accent, () => c.DivisionText, c.DivisionItems, () => !c.IsFree, "The note this tap's delay is, from 8 bars down to 1/64, at the song's tempo (Sync)");
            r.Feel = new TimingDropdown("Tap " + n + " feel", ColFeel, accent, () => c.FeelText, c.FeelItems, () => !c.IsFree, "Straight, dotted (x 3/2), triplet (x 2/3) or quintuplet (x 4/5); in Sync");
            var timeBinding = ctx.Bind(TapP.TapTime, _ => RefreshRow(r));
            r.Time = new TapSlider(timeBinding, accent, ColTime, "Tap " + n + " time", Params.Taps[TapP.TapTime].Description,
                () => c.IsFree ? Params.Taps[TapP.TapTime].Describe(timeBinding.Value) : ParamDef.Time(Seconds(r)), () => c.IsFree);
            r.Level = Slider(ctx, r, TapP.TapLevel, ColValue, n, "level");
            r.Pan = Slider(ctx, r, TapP.TapPan, ColValue, n, "pan");
            r.Feedback = Slider(ctx, r, TapP.TapFeedback, ColValue, n, "feedback");
            r.Tone = Slider(ctx, r, TapP.TapTone, ColValue, n, "tone");
            var label = new TextBlock
            {
                Text = n,
                Width = ColTap,
                Foreground = KitTheme.Brush(accent),
                FontFamily = KitTheme.FontFamily,
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            r.Panel = Layout.Row(label, r.On, r.Mode, r.Division, r.Feel, r.Time, r.Level, r.Pan, r.Feedback, r.Tone);
            r.Panel.Spacing = Gap;
            AutomationProperties.SetName(r.Panel, "Tap " + n);
            r.Panel.IsVisible = false;
            return r;
        }

        TapSlider Slider(EditorContext ctx, TapRow r, int index, double width, string n, string what)
        {
            var b = ctx.Bind(index, _ => r.Refresh());
            return new TapSlider(b, accent, width, "Tap " + n + " " + what, Params.Taps[index].Description);
        }

        void RefreshRow(TapRow r)
        {
            r.Refresh();
            timeline.InvalidateVisual();
        }

        double Seconds(TapRow r)
        {
            for (int k = 0; k < TapP.Count; k++) r.Values.Set(k, r.Ctx.Raw(k));
            return TapBank.Seconds(r.Values, tempo());
        }

        /// <summary>Shows the rows of the tracks the machine has; refreshes what depends on the song's tempo.</summary>
        internal void Poll()
        {
            int count = Math.Clamp(machine.TrackCount, 0, TapBank.MaxTaps);
            double bpm = tempo();
            if (count != shownCount)
            {
                shownCount = count;
                for (int i = 0; i < rows.Count; i++) rows[i].Panel.IsVisible = i < count;
                none.IsVisible = count == 0;
                add.Opacity = count < TapBank.MaxTaps ? 1 : 0.45;
                remove.Opacity = count > 0 ? 1 : 0.45;
                timeline.InvalidateVisual();
            }
            if (bpm != shownTempo)
            {
                shownTempo = bpm;
                for (int i = 0; i < count; i++) rows[i].Refresh();
                timeline.InvalidateVisual();
            }
        }

        void DrawTimeline(INeoCanvas g, NeoRect r)
        {
            int count = Math.Clamp(machine.TrackCount, 0, TapBank.MaxTaps);
            double bpm = tempo();
            var seconds = new double[count];
            double longest = 0.25;
            for (int i = 0; i < count; i++)
            {
                seconds[i] = Seconds(rows[i]);
                longest = Math.Max(longest, seconds[i]);
            }
            double span = longest * 1.12;
            var plot = new NeoRect(r.X + 6, r.Y + 6, r.Width - 12, r.Height - 12);
            double X(double t) => plot.X + t / span * plot.Width;
            double beat = 60.0 / bpm;
            int beats = (int)Math.Floor(span / beat);
            int every = beats > 32 ? 4 : 1;
            var grid = new NeoStroke(Palette.Grid, 1, false);
            for (int b = every; b <= beats; b += every) g.Line(X(b * beat), plot.Top, X(b * beat), plot.Bottom, grid);
            double mid = plot.Y + plot.Height / 2;
            g.Line(plot.Left, mid, plot.Right, mid, new NeoStroke(Palette.Track, 1));
            g.Line(X(0) + 1, plot.Top, X(0) + 1, plot.Bottom, new NeoStroke(Palette.Text.WithAlpha(0x70), 2));
            g.Text(ParamDef.Time(span), plot.Right - 2, plot.Bottom - 11, 9, Palette.DimText, align: NeoAlign.Right);
            for (int i = 0; i < count; i++)
            {
                var row = rows[i];
                bool on = row.Ctx.Raw(TapP.TapOn) > 0;
                double level = Params.Taps[TapP.TapLevel].Value(row.Ctx.Raw(TapP.TapLevel));
                double pan = Params.Taps[TapP.TapPan].Value(row.Ctx.Raw(TapP.TapPan));
                double h = double.IsNegativeInfinity(level) ? 0 : Math.Clamp(1 + level / 48, 0, 1) * (plot.Height / 2 - 3);
                var colour = (on ? (pan > 0.05 ? partner : accent) : Palette.DimText);
                double x = X(seconds[i]);
                double fb = Params.Taps[TapP.TapFeedback].Value(row.Ctx.Raw(TapP.TapFeedback)) / 100;
                // The repeats of its loop, fainter, up to the end of the line.
                for (int k = 2; fb > 0.05 && k < 40; k++)
                {
                    double xr = X(seconds[i] * k);
                    if (xr > plot.Right) break;
                    double hr = h * Math.Pow(fb, k - 1);
                    if (hr < 1) break;
                    g.Line(xr, mid - hr, xr, mid + hr, new NeoStroke(colour.WithAlpha(0x40), 1.5));
                }
                g.Line(x, mid - h, x, mid + h, new NeoStroke(colour, 2.5));
                g.Text((i + 1).ToString(), x + 3, plot.Top - 3, 10, colour);
            }
        }
    }
}
#endif
