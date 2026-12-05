#nullable disable
// Neo Poly's editor (docs/specs/machines.md §4). One strip of two views, Full | Acid; inside Full a segmented switch, Synth | Modulation.
// Synth is three rows (the oscillators and the mixer, the filters, the voice and the output, then the envelopes beside the accent and the slide)
// so that nothing sits under the machine keyboard on a 900 pt screen; Modulation is the mod envelope and the two LFOs over the matrix, a table with
// one header row; Acid is the six big knobs and the limits. Every page is laid out with Layout.Rows at one width, the window's, and its
// controls wear the labels of Params.def (`label`), so no knob repeats its panel's title; Filter 2's controls dim while its type is Off (`when`).

#if !AVALONIA   // the studio's flavour takes these names from its kit (NeoBuzz.Editor.Avalonia/WpfNames.cs)
using System.Windows;
using System.Windows.Controls;
#endif
using System;
using System.Collections.Generic;
using NeoBuzz.Dsp;
using NeoBuzz.Editor;
using KitTheme = NeoBuzz.Editor.Theme;   // inside a control, Theme is Avalonia's (StyledElement.Theme)

namespace NeoBuzz.Poly
{
    internal sealed class NeoPolyEditor : NeoEditor
    {
        // Fork (ux-overhaul.md P2a): the Synth identity in the studio, its own colour in the classic app.
        static readonly NeoColor AccentColor = Tokens.Identity(MachineCategory.Synth, NeoColor.FromRgb(0xFF, 0x5C, 0x8A));
        const double D = 34;

        protected override string Title => "Neo Poly";
        protected override NeoColor Accent => AccentColor;
        internal override ParamDef[] Table => Params.Table;

        /// <summary>The Synth | Modulation page each machine last showed.</summary>
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, System.Runtime.CompilerServices.StrongBox<int>> LastPage = new();

        /// <summary>The views' strip and the Synth | Modulation switch (tests).</summary>
        internal static string[] ViewNames => new[] { "Full", "Acid" };
        internal static string[] PageNames => new[] { "Synth", "Modulation" };

        internal override UIElement BuildBody(EditorContext ctx)
        {
            // Params.def's `label` lines drop the "O1", "F1", "Flt", "Amp", "LFO1" and "Mod" prefixes; its `when` lines dim Filter 2 while it is Off.
            ctx.UseRules(ParamRules.Applies, ParamRules.Label, ParamRules.When);
            var machine = ctx.Machine?.ManagedMachine as NeoPolyMachine;
            Section S(string title, UIElement content, bool stretch = false) => new Section(title, AccentColor, content) { Stretch = stretch };

            // ------------------------------------------------------------------ Synth: three rows
            var osc1 = S("Osc 1", Build.Knobs(ctx, 3, D, P.O1Shape, P.O1PW, P.O1Level, P.O1Oct, P.O1Semi, P.O1Fine));
            var osc2Grid = Build.Knobs(ctx, 4, D, P.O2Shape, P.O2PW, P.O2Level, P.O2Fm, P.O2Oct, P.O2Semi, P.O2Fine);
            // The hard sync is the eighth cell of the grid, level with the knobs, so Osc 2 is as tall as Osc 1.
            var sync = new ParamChoice(ctx, P.O2Sync, cellWidth: 34) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 12, 0, 0) };
            osc2Grid.Children.Add(sync);
            var osc2 = S("Osc 2", osc2Grid);
            var osc3 = S("Osc 3", Build.Knobs(ctx, 3, D, P.O3Shape, P.O3Level, P.O3Oct, P.O3Semi, P.O3Fine));
            var mixer = S("Mixer", Build.Knobs(ctx, 3, D, P.RingLevel, P.NoiseLevel, P.NoiseColor));

            var f1 = S("Filter 1", Layout.Column(
                new ParamDropdown(ctx, P.F1Type, width: 124),
                Layout.Gap(1, 2),
                Build.Knobs(ctx, 3, 42, P.F1Cutoff, P.F1Reso, P.F1Drive),
                Build.Knobs(ctx, 3, D, P.F1Env, P.F1Key, P.F1Vel)));
            var f2 = S("Filter 2", Layout.Column(
                Layout.Row(new ParamDropdown(ctx, P.F2Type, width: 80), Layout.Gap(6), new ParamChoice(ctx, P.Routing, cellWidth: 56)),
                Layout.Gap(1, 2),
                Build.Knobs(ctx, 3, 42, P.F2Cutoff, P.F2Reso, P.F2Env)));
            var voice = S("Voice", Layout.Column(
                Layout.Row(new ParamChoice(ctx, P.VoiceMode, cellWidth: 50), Layout.Gap(6), new ParamChoice(ctx, P.GlideMode, cellWidth: 50)),
                Layout.Gap(1, 2),
                Build.Knobs(ctx, 5, D, P.Polyphony, P.Unison, P.UniDetune, P.UniSpread, P.Glide, P.BendRange, P.Drift, P.VelAmp, P.Accent)));
            // The output: Volume (it was in Voice) and the meter, the way every other machine has an Output section.
            var output = OutputSection.Create(ctx,
                extra: new UIElement[] { new ParamKnob(ctx, P.Volume, diameter: OutputSection.KnobSize) },
                meters: new UIElement[] { new Meter("Output", () => machine?.Engine.OutMeter.Peak ?? 0, AccentColor, 120) });

            UIElement MakeEnv(string title, int a, int d, int s, int r, bool stretch = false)
            {
                var picture = Build.Envelope(ctx, a, d, s, r, 4 * 64, 46);
                picture.Stretch = true;
                return S(title, Layout.Column(picture, Build.Knobs(ctx, 4, D, a, d, s, r)), stretch);
            }
            UIElement MakeLfo(string title, int shape, int rate, int sync2, int feel, int retrig, int fade) => S(title, Layout.Column(
                new ParamDropdown(ctx, shape, width: 100),
                Layout.Row(ParamTempoTime.Create(ctx, new TempoTimeSpec { Division = sync2, Feel = feel, Rate = rate, Hz = true, KnobDiameter = D, RateLabel = ctx.LabelOf(rate) }), new ParamKnob(ctx, fade, diameter: D)),
                new ParamChoice(ctx, retrig, cellWidth: 30)));

            var ampEnv = MakeEnv("Amp Envelope", P.AmpA, P.AmpD, P.AmpS, P.AmpR);
            var fltEnv = MakeEnv("Filter Envelope", P.FltA, P.FltD, P.FltS, P.FltR);
            // Accent and slide beside the two envelopes they belong to: eight knobs in two rows, the slide switch and the filter quality under them.
            var acid = S("Accent and Slide", Layout.Column(
                Build.Knobs(ctx, 4, D, P.AccentThr, P.AccentDecay, P.AccentSweep, P.AccentLevel, P.SlideTime, P.AcidRange, P.AcidSweepMax, P.AcidSoft),
                Layout.Row(new ParamChoice(ctx, P.Slide, cellWidth: 40), Layout.Gap(8), new ParamChoice(ctx, P.AcidQuality, cellWidth: 52))));

            var synth = Layout.Rows(
                Layout.Row(osc1, osc2, osc3, mixer),
                Layout.Row(f1, f2, voice, output),
                Layout.Row(ampEnv, fltEnv, acid));
            synth.Measure(Avalonia.Size.Infinity);
            double width = Math.Ceiling(synth.DesiredSize.Width);

            // ------------------------------------------------------------------ Modulation: the mod envelope and the LFOs over a table
            var modEnv = MakeEnv("Mod Envelope", P.ModA, P.ModD, P.ModS, P.ModR, stretch: true);
            var lfo1 = MakeLfo("LFO 1", P.L1Shape, P.L1Rate, P.L1Sync, P.L1Feel, P.L1Retrig, P.L1Fade);
            var lfo2 = MakeLfo("LFO 2", P.L2Shape, P.L2Rate, P.L2Sync, P.L2Feel, P.L2Retrig, P.L2Fade);
            var modulation = Layout.Rows(
                Layout.Row(modEnv, lfo1, lfo2),
                Layout.Row(S("Modulation Matrix", MatrixTable(ctx))),
                Layout.Gap(width, 0));   // the page is as wide as Synth's
            modulation.Measure(Avalonia.Size.Infinity);

            // ------------------------------------------------------------------ Acid: six big knobs, the line and the limits, at the window's width
            // The same parameters as the Full view's (no copies), so every knob has the same right-click menu, MIDI map and automation.
            const double Big = 88, Cell = Big + 18;
            double gap = Math.Max(18, Math.Floor((width - 50 - 6 * Cell) / 5));
            var acidKnobs = Layout.Row(
                new ParamKnob(ctx, P.O1Fine, "Tuning", Big), Layout.Gap(gap),
                new ParamKnob(ctx, P.F1Cutoff, "Cutoff", Big), Layout.Gap(gap),
                new ParamKnob(ctx, P.F1Reso, "Resonance", Big), Layout.Gap(gap),
                new ParamKnob(ctx, P.F1Env, "Env Mod", Big), Layout.Gap(gap),
                new ParamKnob(ctx, P.FltD, "Decay", Big), Layout.Gap(gap),
                new ParamKnob(ctx, P.Accent, "Accent", Big));
            var acidLine = Layout.Row(
                new ParamChoice(ctx, P.O1Shape, "Waveform", 62, false, new[] { "Saw", "Square" }, new[] { 667, 1000 }), Layout.Gap(18),
                new ParamKnob(ctx, P.SlideTime, "Slide Time", 56), Layout.Gap(14),
                new ParamChoice(ctx, P.Slide, "Slide", 56));
            var acidLimits = Layout.Row(
                new ParamKnob(ctx, P.AcidRange, "Filter Range", 52), Layout.Gap(14),
                new ParamKnob(ctx, P.AcidSweepMax, "Sweep Limit", 52), Layout.Gap(14),
                new ParamKnob(ctx, P.AcidSoft, "Soft Start", 52), Layout.Gap(18),
                new ParamChoice(ctx, P.AcidQuality, "Filter Quality", 62));
            var acidView = Layout.Rows(
                Layout.Row(S("Acid", acidKnobs)),
                Layout.Row(S("Waveform and Slide", acidLine), S("Limits", acidLimits)),
                Layout.Gap(width, 0));
            acidView.Measure(Avalonia.Size.Infinity);

            // ------------------------------------------------------------------ the pages: one strip, and a segmented switch inside Full
            double fullHeight = Math.Ceiling(Math.Max(synth.DesiredSize.Height, modulation.DesiredSize.Height));
            var pages = new Grid { MinHeight = fullHeight, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            var switcher = new PageSwitch(AccentColor, PageNames) { Margin = new Thickness(4, 0, 4, 4), HorizontalAlignment = HorizontalAlignment.Left };
            Avalonia.Automation.AutomationProperties.SetName(synth, "Page: Synth");
            Avalonia.Automation.AutomationProperties.SetName(modulation, "Page: Modulation");
            foreach (var page in new UIElement[] { synth, modulation })
            {
                page.HorizontalAlignment = HorizontalAlignment.Left;
                page.VerticalAlignment = VerticalAlignment.Top;
                pages.Children.Add(page);
            }
            // The page last shown stays (UX49): closing the editor and opening it again, or the window being rebuilt, lands on the same page.
            var last = LastPage.GetValue(ctx.Machine ?? (object)LastPage, _ => new System.Runtime.CompilerServices.StrongBox<int>(0));
            synth.IsVisible = last.Value == 0;
            modulation.IsVisible = last.Value == 1;
            switcher.Selected = last.Value;
            switcher.Changed += i => { last.Value = i; synth.IsVisible = i == 0; modulation.IsVisible = i == 1; };
            var full = Layout.Column(switcher, pages);
            full.Measure(Avalonia.Size.Infinity);

            // Full | Acid: the full editor, or the Acid view, which a patch that uses the acid controls opens with. The window follows the page shown.
            bool acidDefault = machine?.Engine.S.Acid ?? false;
            var views = new Pages(AccentColor, Math.Ceiling(Math.Max(full.DesiredSize.Width, acidView.DesiredSize.Width)), 0, null);
            views.Add("Full", full);
            views.Add("Acid", acidView);
            views.Selected = acidDefault ? 1 : 0;
            return views;
        }

        /// <summary>
        /// The matrix as a table: one header row (Source, Destination, Amount) over eight slots in two halves of four; the columns share the width
        /// the section has, so the table reaches the page's edge.
        /// </summary>
        static Grid MatrixTable(EditorContext ctx)
        {
            var table = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
            // Per half: the slot's number, Source and Destination (they share the width), Amount; a gap between the halves.
            string[] columns = { "Auto", "*", "*", "Auto", "28", "Auto", "*", "*", "Auto" };
            foreach (var c in columns)
                table.ColumnDefinitions.Add(new ColumnDefinition { Width = c == "*" ? new GridLength(1, Avalonia.Controls.GridUnitType.Star) : c == "Auto" ? GridLength.Auto : new GridLength(double.Parse(c)) });
            for (int r = 0; r < 5; r++) table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBlock Head(string text, int row, int col, Thickness margin)
            {
                var t = new TextBlock { Text = text, FontFamily = KitTheme.FontFamily, FontSize = 11, Foreground = KitTheme.DimText, Margin = margin };
                Grid.SetRow(t, row); Grid.SetColumn(t, col);
                table.Children.Add(t);
                return t;
            }
            for (int half = 0; half < 2; half++)
            {
                int c0 = half * 5;
                Head("Source", 0, c0 + 1, new Thickness(2, 0, 0, 2));
                Head("Destination", 0, c0 + 2, new Thickness(2, 0, 0, 2));
                Head("Amount", 0, c0 + 3, new Thickness(4, 0, 0, 2)).HorizontalAlignment = HorizontalAlignment.Center;
            }
            for (int m = 0; m < 8; m++)
            {
                int b = P.M1Src + 3 * m;
                int row = 1 + m % 4, c0 = (m / 4) * 5;
                var number = new TextBlock { Text = (m + 1).ToString(), FontFamily = KitTheme.FontFamily, FontSize = 11, Foreground = KitTheme.DimText, Margin = new Thickness(2, 12, 8, 0) };
                Grid.SetRow(number, row); Grid.SetColumn(number, c0);
                table.Children.Add(number);
                // The table has its header: the cells carry no label (the drop-downs keep the line the label would take, so they sit up to line up with the knob, which has none).
                var src = Cell(new ParamDropdown(ctx, b, "", 100), $"Slot {m + 1} source", row, c0 + 1);
                var dst = Cell(new ParamDropdown(ctx, b + 1, "", 110), $"Slot {m + 1} destination", row, c0 + 2);
                // A knob cell with no label line (UX49): the header says "Amount", so the row is as tall as the knob and its value.
                var amt = ParamKnob.Cell(ctx, b + 2, 30);
                amt.HorizontalAlignment = HorizontalAlignment.Center;
                amt.VerticalAlignment = VerticalAlignment.Top;
                amt.Margin = new Thickness(4, 0, 0, 0);
                Avalonia.Automation.AutomationProperties.SetName(amt, $"Slot {m + 1} amount");
                Grid.SetRow(amt, row); Grid.SetColumn(amt, c0 + 3);
                table.Children.Add(amt);
            }
            return table;

            ParamDropdown Cell(ParamDropdown d, string name, int row, int col)
            {
                d.Width = double.NaN;
                d.MinWidth = 96;
                d.HorizontalAlignment = HorizontalAlignment.Stretch;
                d.VerticalAlignment = VerticalAlignment.Top;
                d.Margin = new Thickness(0, -10, 6, 0);
                Avalonia.Automation.AutomationProperties.SetName(d, name);
                Grid.SetRow(d, row); Grid.SetColumn(d, col);
                table.Children.Add(d);
                return d;
            }
        }
    }

    /// <summary>
    /// The second level of the Full view: a segmented switch (Synth | Modulation), the same look as an enumeration's choice buttons. Left and Right
    /// (Home, End) change the page when it has the keyboard.
    /// </summary>
    internal sealed class PageSwitch : NeoElement
    {
        const double CellWidth = 104, CellHeight = 22, TextSize = 11;
        readonly string[] names;
        readonly NeoColor accent;
        readonly AvaloniaCanvas canvas;
        int selected, hover = -1;

        public PageSwitch(NeoColor accent, string[] names)
        {
            this.accent = accent;
            this.names = names;
            canvas = new AvaloniaCanvas(this);
            Width = CellWidth * names.Length;
            Height = CellHeight;
            Cursor = Cursors.Hand;
            Focusable = true;
            ToolTip = "Pages";
            Avalonia.Automation.AutomationProperties.SetName(this, "Page switch");
        }

        public IReadOnlyList<string> Names => names;

        public event Action<int> Changed;

        /// <summary>The page shown; setting it shows that page.</summary>
        public int Selected
        {
            get => selected;
            set
            {
                if (value < 0 || value >= names.Length || value == selected) return;
                selected = value;
                InvalidateVisual();
                Changed?.Invoke(selected);
            }
        }

        /// <summary>Where segment <paramref name="i"/> is (tests).</summary>
        public Avalonia.Rect CellBounds(int i) => new Avalonia.Rect(i * CellWidth, 0, CellWidth - 2, CellHeight);

        int CellAt(double x) => x >= 0 && x < CellWidth * names.Length ? (int)(x / CellWidth) : -1;

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            int i = CellAt(e.GetPosition(this).X);
            if (i >= 0) Selected = i;
            Focus();
            e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int i = CellAt(e.GetPosition(this).X);
            if (i == hover) return;
            hover = i;
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            hover = -1;
            InvalidateVisual();
        }

        protected override void OnKeyDown(Avalonia.Input.KeyEventArgs e)
        {
            base.OnKeyDown(e);
            int to = selected;
            switch (e.Key)
            {
                case Avalonia.Input.Key.Left: to = Math.Max(0, to - 1); break;
                case Avalonia.Input.Key.Right: to = Math.Min(names.Length - 1, to + 1); break;
                case Avalonia.Input.Key.Home: to = 0; break;
                case Avalonia.Input.Key.End: to = names.Length - 1; break;
                default: return;
            }
            Selected = to;
            e.Handled = true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var c = canvas.On(dc);
            var fill = accent.WithAlpha(0x38);
            for (int i = 0; i < names.Length; i++)
            {
                bool on = i == selected;
                var r = new NeoRect(i * CellWidth, 0, CellWidth - 2, CellHeight);
                // As the choice buttons draw a selection: the theme's text on the accent's tint, with the accent border.
                c.Rect(r, on ? fill : i == hover ? Palette.Track : Palette.Panel, new NeoStroke(on ? accent : Palette.PanelEdge, 1), 3);
                c.Text(names[i], r.X + r.Width / 2, r.Y + (r.Height - 15) / 2, TextSize, Palette.Text, on, NeoAlign.Center);
            }
            DrawFocusRing(dc, new Avalonia.Rect(0, 0, CellWidth * names.Length, CellHeight));
        }
    }
}
