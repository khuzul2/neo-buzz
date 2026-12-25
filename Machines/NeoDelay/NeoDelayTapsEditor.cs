#nullable disable
#if AVALONIA   // the taps page is the studio's (Avalonia) editor's; the machine's other flavours show no taps
// Neo Delay's Taps page (docs/specs/neo-delay.md): the second page of the editor's tab strip (kit Pages), in two panels at the page's width. "Timeline"
// shows where each tap sits (its time, as tall as its level, left of the picture in the accent colour and right in the other; taps at the same place
// share one label, "1·5"). "Taps" has one row for each tap (each track of the machine): On, Free | Sync, the note value and its Feel, the free time,
// Level, Pan, Feedback and Tone, each a value bar you drag, under headers in Sentence case. The page has the width of the Main page and at least its
// height, so the window does not change when the tab does; it shows only the tracks the machine has, and its Add and Remove buttons change the
// machine's track count (one tap each); with no tap, an empty state with an Add tap button.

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
            Opacity = active == null || active() ? 1 : Tokens.DimmedOpacity;   // dim, not faded: at least 3:1 (UX31)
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

    /// <summary>The Taps page: the shared time line over one row for each tap the machine has.</summary>
    internal sealed class TapsPage : StackPanel
    {
        // The fixed columns; Time, Level, Pan, Feedback and Tone share what is left of the panel's width.
        const double ColTap = 32, ColOn = 48, ColMode = 72, ColDiv = 92, ColFeel = 96, Gap = 4, MinValue = 72;
        /// <summary>What a Section takes of its width besides its content: margins 2 x 4, border 2 x 1, padding 2 x 10.</summary>
        const double SectionChrome = 30;
        readonly double colValue;
        readonly IMachine machine;
        readonly NeoColor accent, partner;
        readonly EditorContext main;
        readonly Func<double> tempo;
        readonly List<TapRow> rows = new List<TapRow>();
        readonly GraphView timeline;
        readonly Control none, bar, header;
        readonly StackPanel rowHost;
        readonly ActionButton add, remove, addFirst;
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

        /// <param name="width">The page's width (the Main page's).</param>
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
            double inner = width - SectionChrome;
            colValue = Math.Max(MinValue, Math.Floor((inner - (ColTap + ColOn + ColMode + ColDiv + ColFeel) - 9 * Gap) / 5));

            timeline = new GraphView(300, 56, DrawTimeline)
            {
                Stretch = true,
                ToolTip = "Where each tap sits in time (its delay), as tall as its level: left of center channels in the accent color, right in the other. The song's beats behind. Taps at the same time share one label",
            };
            add = new ActionButton("Add Tap", accent, 84);
            remove = new ActionButton("Remove Tap", accent, 96);
            addFirst = new ActionButton("Add Tap", accent, 84) { HorizontalAlignment = HorizontalAlignment.Center };
            add.Click += () => SetCount(machine.TrackCount + 1);
            addFirst.Click += () => SetCount(machine.TrackCount + 1);
            remove.Click += () => SetCount(machine.TrackCount - 1);
            var buttons = Layout.Row(add, Layout.Gap(4), remove);
            var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            DockPanel.SetDock(buttons, Dock.Right);
            bar.Children.Add(buttons);
            bar.Children.Add(new TextBlock
            {
                Text = "Each track of the machine is a tap: a delay of the dry input with its own time, level, pan, feedback and tone.",
                Foreground = KitTheme.Brush(Palette.DimText),
                FontFamily = KitTheme.FontFamily,
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            this.bar = bar;
            header = Header();

            rowHost = new StackPanel { Orientation = Orientation.Vertical, Spacing = 3 };
            var group = machine.ParameterGroups[2];
            for (int t = 0; t < TapBank.MaxTaps; t++)
            {
                var row = BuildRow(group, t);
                rows.Add(row);
                rowHost.Children.Add(row.Panel);
            }
            // With no tap: the message and the button, centred in the panel.
            var empty = new StackPanel { Orientation = Orientation.Vertical, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 22, 0, 22) };
            empty.Children.Add(new TextBlock
            {
                Text = "No taps yet",
                Foreground = KitTheme.Brush(Palette.Text),
                FontFamily = KitTheme.FontFamily,
                FontSize = 13,
                FontWeight = FontWeight.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            empty.Children.Add(new TextBlock
            {
                Text = "Each track of the machine is a tap, up to 8. Press Add tap, or add tracks to the machine.",
                Foreground = KitTheme.Brush(Palette.DimText),
                FontFamily = KitTheme.FontFamily,
                FontSize = 12,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            empty.Children.Add(addFirst);
            none = empty;

            var tapsBody = new StackPanel { Orientation = Orientation.Vertical };
            tapsBody.Children.Add(bar);
            tapsBody.Children.Add(header);
            tapsBody.Children.Add(rowHost);
            tapsBody.Children.Add(none);
            Children.Add(new Section("Timeline", accent, timeline));
            Children.Add(new Section("Taps", accent, tapsBody));

            // The page is as tall as it is with all eight taps, whatever number there are, so the window does not change as taps are added.
            foreach (var r in rows) r.Panel.IsVisible = true;
            bar.IsVisible = header.IsVisible = rowHost.IsVisible = true;
            none.IsVisible = false;
            Measure(new Size(width, double.PositiveInfinity));
            MinHeight = Math.Ceiling(DesiredSize.Height);
            foreach (var r in rows) r.Panel.IsVisible = false;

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

        /// <summary>The column headers: Sentence case, as the modulators' tables, an On header, the three timing columns under one.</summary>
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
            var row = Layout.Row(H("Tap", ColTap), H("On", ColOn), H("Timing", ColMode + Gap + ColDiv + Gap + ColFeel), H("Time", colValue), H("Level", colValue), H("Pan", colValue), H("Feedback", colValue), H("Tone", colValue));
            ((StackPanel)row).Spacing = Gap;
            row.Margin = new Thickness(0, 0, 0, 2);
            return row;
        }

        void SetCount(int count)
        {
            count = Math.Clamp(count, 0, TapBank.MaxTaps);
            int before = Math.Clamp(machine.TrackCount, 0, TapBank.MaxTaps);
            if (count == before) return;
            var group = machine.ParameterGroups[2];
            int[][] saved = null;
            if (count < before)
            {
                saved = new int[before - count][];
                for (int t = count; t < before; t++)
                {
                    var row = new int[TapP.Count];
                    for (int k = 0; k < TapP.Count; k++) row[k] = group.Parameters[k].GetValue(t);
                    saved[t - count] = row;
                }
            }
            if (machine.Graph != null)
                machine.Graph.Do(new TrackCountAction(machine, before, count, saved, Poll));
            else
            {
                machine.TrackCount = count;
                Poll();
            }
        }

        [BuzzGUI.Common.HistoryName("Edit taps")]
        sealed class TrackCountAction : IAction
        {
            readonly IMachine machine;
            readonly IMachineGraph graph;
            readonly string machineName;
            readonly int before, after;
            readonly int[][] saved;
            readonly Action refresh;

            public TrackCountAction(IMachine machine, int before, int after, int[][] saved, Action refresh)
            {
                this.machine = machine;
                graph = machine.Graph;
                machineName = machine.Name;
                this.before = before;
                this.after = after;
                this.saved = saved;
                this.refresh = refresh;
            }

            IMachine Resolve()
            {
                var list = graph?.Machines;
                if (list == null || list.Contains(machine)) return machine;
                foreach (var m in list) if (m.Name == machineName) return m;
                return null;
            }

            public void Do()
            {
                var m = Resolve();
                if (m == null) return;
                m.TrackCount = after;
                refresh?.Invoke();
            }

            public void Undo()
            {
                var m = Resolve();
                if (m == null) return;
                m.TrackCount = before;
                if (saved != null && m.ParameterGroups.Count > 2)
                {
                    var g = m.ParameterGroups[2];
                    for (int i = 0; i < saved.Length; i++)
                    {
                        int t = after + i;
                        if (t >= m.TrackCount) break;
                        for (int k = 0; k < saved[i].Length && k < g.Parameters.Count; k++)
                            g.Parameters[k].SetValue(t | (1 << 16), saved[i][k]);
                    }
                }
                refresh?.Invoke();
            }
        }

        TapRow BuildRow(IParameterGroup group, int t)
        {
            var slots = new List<ParamSlot>();
            for (int k = 0; k < TapP.Count; k++) slots.Add(new ParamSlot(group.Parameters[k], t));
            var edits = new ParamEdits(machine, Params.Taps, a => Dispatcher.UIThread.Post(a, DispatcherPriority.Background), slots);
            var ctx = new EditorContext(machine, Params.Taps, accent, slots) { Edits = edits };
            ctx.Changed += main.RaiseChanged;   // the preset bar marks the preset edited
            var r = new TapRow { Ctx = ctx, Values = new ParamValues(Params.Taps) };
            var spec = new TempoTimeSpec { Division = TapP.TapSync, Feel = TapP.TapFeel, Rate = TapP.TapTime, MaxSeconds = TapBank.MaxSeconds };
            r.Timing = new TempoTimeController(ctx, spec, _ => RefreshRow(r));
            var c = r.Timing;
            string n = (t + 1).ToString();
            r.On = new TapToggle(ctx.Bind(TapP.TapOn, _ => { r.On?.InvalidateVisual(); timeline.InvalidateVisual(); }), accent, ColOn, "Tap " + n + " on or off") { OwnEdits = edits };
            r.Mode = new TimingSwitch(c, accent, ColMode) { OwnEdits = edits };
            r.Division = new TimingDropdown("Tap " + n + " note value", ColDiv, accent, () => c.DivisionText, c.DivisionItems, () => !c.IsFree, "The note this tap's delay is, from 8 bars down to 1/64, at the song's tempo (Sync)") { OwnEdits = edits };
            r.Feel = new TimingDropdown("Tap " + n + " feel", ColFeel, accent, () => c.FeelText, c.FeelItems, () => !c.IsFree, "Straight, dotted (x 3/2), triplet (x 2/3) or quintuplet (x 4/5); in Sync") { OwnEdits = edits };
            var timeBinding = ctx.Bind(TapP.TapTime, _ => RefreshRow(r));
            r.Time = new TapSlider(timeBinding, accent, colValue, "Tap " + n + " time", Params.Taps[TapP.TapTime].Description,
                () => c.IsFree ? Params.Taps[TapP.TapTime].Describe(timeBinding.Value) : ParamDef.Time(Seconds(r)), () => c.IsFree) { OwnEdits = edits };
            r.Level = Slider(ctx, r, TapP.TapLevel, colValue, n, "level");
            r.Pan = Slider(ctx, r, TapP.TapPan, colValue, n, "pan");
            r.Feedback = Slider(ctx, r, TapP.TapFeedback, colValue, n, "feedback");
            r.Tone = Slider(ctx, r, TapP.TapTone, colValue, n, "tone");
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
            var b = ctx.Bind(index, _ => RefreshRow(r));
            return new TapSlider(b, accent, width, "Tap " + n + " " + what, Params.Taps[index].Description) { OwnEdits = ctx.Edits };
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

        /// <summary>Shows the rows of the tracks the machine has; refreshes what depends on the song's tempo or external undo/preset edits.</summary>
        internal void Poll()
        {
            int count = Math.Clamp(machine.TrackCount, 0, TapBank.MaxTaps);
            double bpm = tempo();
            for (int i = 0; i < count; i++) rows[i].Ctx.PollOutside();
            if (count != shownCount)
            {
                shownCount = count;
                for (int i = 0; i < rows.Count; i++)
                {
                    rows[i].Panel.IsVisible = i < count;
                    if (i < count) rows[i].Refresh();
                }
                none.IsVisible = count == 0;
                bar.IsVisible = header.IsVisible = rowHost.IsVisible = count > 0;
                add.Opacity = count < TapBank.MaxTaps ? 1 : Tokens.DimmedOpacity;
                remove.Opacity = count > 0 ? 1 : Tokens.DimmedOpacity;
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
            var labelled = new List<(double X, List<int> Taps, NeoColor Colour)>();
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
                // Taps that stand together share one label ("1·5"), so no number is drawn over another.
                int near = labelled.FindIndex(l => Math.Abs(l.X - x) < 14);
                if (near >= 0) labelled[near].Taps.Add(i + 1);
                else labelled.Add((x, new List<int> { i + 1 }, colour));
            }
            Labels = labelled.ConvertAll(l => JoinLabel(l.Taps)).ToArray();
            for (int i = 0; i < labelled.Count; i++) g.Text(Labels[i], labelled[i].X + 3, plot.Top - 3, 10, labelled[i].Colour);
        }

        /// <summary>The label of taps standing together: "1·5"; a run of three or more in a row is a range ("2–8").</summary>
        internal static string JoinLabel(List<int> taps)
        {
            var parts = new List<string>();
            for (int i = 0; i < taps.Count;)
            {
                int j = i;
                while (j + 1 < taps.Count && taps[j + 1] == taps[j] + 1) j++;
                if (j - i >= 2) parts.Add(taps[i] + "–" + taps[j]);
                else for (int k = i; k <= j; k++) parts.Add(taps[k].ToString());
                i = j + 1;
            }
            return string.Join("·", parts);
        }

        /// <summary>The tap labels the time line drew last, left to right ("1·5": taps 1 and 5 at one place) (tests).</summary>
        internal string[] Labels { get; private set; } = Array.Empty<string>();
    }
}
#endif
