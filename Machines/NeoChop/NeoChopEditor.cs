#nullable disable
// Neo Chop's editor (docs/specs/neo-chop.md): one strip of six tabs, one for each mode, each with its own on/off dot (the dot switches
// the mode, the name opens its page, a mode that is off is dimmed; the first page shown is the first mode that is on), the sixteen
// steps of the gate in a row of their own (one cell for each step that cycles Off, On, Accent; dimmed while Gate is off: Params.def's
// `when`), and Output last (OutputSection: Amount, Mix, Smoothness, Note picks slice, the meters). It lays out in Layout.Rows.
// The studio's editor (the Neo editor kit's Avalonia flavour).

using System;
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.Chop
{
    internal sealed class NeoChopEditor : NeoEditor
    {
        // Fork (ux-overhaul.md P2a): the Modulation identity in the studio, its own colour in the classic app.
        static NeoColor AccentColor => Tokens.Identity(MachineCategory.Modulation, NeoColor.FromRgb(0x4F, 0xC3, 0xA1));

        static readonly string[] LockNames = { "Song", "Off" };   // the Lock's two buttons (Params.def's values: Song, Free)

        protected override string Title => "Neo Chop";
        protected override NeoColor Accent => AccentColor;
        internal override ParamDef[] Table => Params.Table;

        internal override UIElement BuildBody(EditorContext ctx)
        {
            // Params.def's `when` lines (UX13): the sixteen steps do nothing while Gate is off, so they are dimmed (still editable; the tooltip says when they apply).
            ctx.UseRules(ParamRules.Applies, ParamRules.Label, ParamRules.When);
            var machine = ctx.Machine?.ManagedMachine as NeoChopMachine;

            var stutter = Layout.Row(
                Layout.Column(
                    new ParamChoice(ctx, P.StutterTrig, "Trigger", 56),
                    Layout.Gap(1, 4),
                    Layout.Row(new ParamDropdown(ctx, P.StutterEvery, "Every", 92), Layout.Gap(6), new ParamDropdown(ctx, P.Repeats, "Repeats", 70))),
                Layout.Gap(8),
                Layout.Column(
                    Layout.Row(new ParamChoice(ctx, P.Slice, "Slice", 40)),
                    Layout.Gap(1, 4),
                    new ParamChoice(ctx, P.SliceFeel, "Feel", 72)),
                Layout.Gap(8),
                Layout.Row(new ParamKnob(ctx, P.StutterPitch), new ParamKnob(ctx, P.StutterDecay), new ParamKnob(ctx, P.StutterFilter)));

            var repeat = Layout.Row(
                Layout.Column(
                    new ParamChoice(ctx, P.RepeatTrig, "Trigger", 56),
                    Layout.Gap(1, 4),
                    Layout.Row(new ParamDropdown(ctx, P.RepeatInterval, "Interval", 92), Layout.Gap(6), new ParamDropdown(ctx, P.RepeatLength, "Length", 92))),
                Layout.Gap(8),
                Layout.Column(
                    new ParamChoice(ctx, P.RepeatGrid, "Grid", 40),
                    Layout.Gap(1, 4),
                    new ParamChoice(ctx, P.RepeatFeel, "Feel", 72)),
                Layout.Gap(8),
                Layout.Row(new ParamKnob(ctx, P.RepeatChance), new ParamKnob(ctx, P.Variation)));

            var retrig = Layout.Row(
                Layout.Column(
                    new ParamChoice(ctx, P.RetrigTrig, "Trigger", 56),
                    Layout.Gap(1, 4),
                    Layout.Row(new ParamDropdown(ctx, P.RetrigEvery, "Every", 92), Layout.Gap(6), new ParamDropdown(ctx, P.RetrigLength, "Length", 92))),
                Layout.Gap(8),
                Layout.Column(
                    new ParamChoice(ctx, P.RetrigGrid, "Grid", 40),
                    Layout.Gap(1, 4),
                    new ParamChoice(ctx, P.RetrigFeel, "Feel", 72)),
                Layout.Gap(8),
                new ParamChoice(ctx, P.RetrigBack, "Back to", 50));

            var tape = Layout.Row(
                Top(Layout.Column(
                    new ParamChoice(ctx, P.TapeTrig, "Trigger", 56),
                    Layout.Gap(1, 4),
                    new ParamDropdown(ctx, P.TapeEvery, "Every", 92))),
                Layout.Gap(8),
                Layout.Row(
                    ParamTempoTime.Create(ctx, new TempoTimeSpec { Division = P.StopSync, Feel = P.StopFeel, Rate = P.StopTime, RateLabel = "Stop time" }),
                    new ParamKnob(ctx, P.TapeCurve),
                    ParamTempoTime.Create(ctx, new TempoTimeSpec { Division = P.StartSync, Feel = P.StartFeel, Rate = P.StartTime, RateLabel = "Start time" })));

            var gate = Layout.Row(
                Top(new ParamChoice(ctx, P.GateLock, "Lock", 50, names: LockNames)),
                Layout.Gap(8),
                ParamTempoTime.Create(ctx, new TempoTimeSpec { Division = P.GateRate, Feel = P.GateFeel, Rate = P.GateHz, Hz = true, RateLabel = "Rate" }),
                Layout.Gap(8),
                Layout.Row(new ParamKnob(ctx, P.GateAttack), new ParamKnob(ctx, P.GateRelease), new ParamKnob(ctx, P.GateDepth), new ParamKnob(ctx, P.GateAccent)));

            var pan = Layout.Row(
                ParamTempoTime.Create(ctx, new TempoTimeSpec { Division = P.PanSync, Feel = P.PanFeel, Rate = P.PanRate, Hz = true, RateLabel = "Rate" }),
                Layout.Gap(8),
                Top(new ParamChoice(ctx, P.PanShape, "Shape", 56)),
                Layout.Gap(8),
                Layout.Row(new ParamKnob(ctx, P.PanDepth), new ParamKnob(ctx, P.PanPhase)));

            // The sixteen steps of the gate: one cell for each, in the order they play; a click cycles it Off, On, Accent.
            var stepInput = new ChopStepInput(ctx);
            var steps = new InteractiveGraph(ChopStepInput.MinWidth, ChopStepInput.Height, (g, r) => stepInput.Draw(g, r), stepInput)
            {
                ToolTip = "Click a step to cycle it Off, On, Accent (Shift-click goes back; so does the wheel). Off cuts the sound, On lets it through, Accent pushes it.",
                Stretch = true,
            };
            Avalonia.Automation.AutomationProperties.SetName(steps, "Gate steps");
            for (int i = 0; i < ChopStepInput.Steps; i++) ctx.Bind(P.Step1 + i, _ => steps.InvalidateVisual());   // a preset, automation or undo shows at once
            ctx.Changed += steps.InvalidateVisual;
            AppliesDim.Follow(steps, ctx, P.Step1);

            // Amount (the strength of the whole effect) and Mix (dry/wet) first, the same size as on every Neo effect (machines.md, "Mix and Amount");
            // the crossfade time and the note's choice of slice beside them, the meters at the section's edge.
            var output = OutputSection.Create(ctx,
                extra: new UIElement[] { new ParamKnob(ctx, P.Smoothness), new ParamChoice(ctx, P.NotePick, "Note picks slice", 100) },
                meters: new UIElement[]
                {
                    new Meter("Input", () => machine?.Engine.InMeter.Peak ?? 0, Palette.DimText, 96),
                    new Meter("Output", () => machine?.Engine.OutMeter.Peak ?? 0, AccentColor, 96),
                });

            // The pages are as wide as the widest, and each as tall as it is: the window sizes to the mode shown.
            var pages = new Pages(AccentColor, PageWidth(stutter, repeat, retrig, tape, gate, pan), 0, "Neo Chop");
            pages.Add("Stutter", stutter, ctx, P.StutterOn);
            pages.Add("Repeat", repeat, ctx, P.RepeatOn);
            pages.Add("Retrigger", retrig, ctx, P.RetrigOn);
            pages.Add("Tape", tape, ctx, P.TapeOn);
            pages.Add("Gate", gate, ctx, P.GateOn);
            pages.Add("Pan", pan, ctx, P.PanOn);
            pages.ShowFirstOn();
            return Layout.Rows(
                new Section("Modes", AccentColor, pages),
                new Section("Gate steps", AccentColor, steps),
                output);
        }

        // A page is as wide as the widest of the six, so that the tabs do not move from page to page.
        static double PageWidth(params UIElement[] pages)
        {
            double w = 0;
            foreach (var p in pages) { p.Measure(Avalonia.Size.Infinity); w = Math.Max(w, p.DesiredSize.Width); }
            return Math.Ceiling(w);
        }

        // A control that is not a knob stands at the top of its page, as the Stutter page's do (B-066), not in the middle of a row the tempo-time knob makes tall.
        static T Top<T>(T control) where T : Avalonia.Controls.Control
        {
            control.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
            return control;
        }
    }

    /// <summary>
    /// The gate's sixteen steps as one picture: a number over each cell (centred on it, the beats in the text colour) and in the cell the step's state,
    /// Off, On or Acc, cycled by a click (UX30, B-042). A step is an enum parameter (Off, On, Accent); the kit's button strips drew each as three buttons.
    /// </summary>
    internal sealed class ChopStepInput : IGraphInput
    {
        public const int Steps = 16;
        public const double MinWidth = 560, Height = 54;
        const double Pad = 2, Gap = 3, BeatGap = 7, NumberRow = 16, CellHeight = 30;
        /// <summary>The accent's tint over the panel for each state, as the choice buttons' selected segment has it (the text reads 4.5:1 on it in both themes).</summary>
        public static readonly byte[] TintAlpha = { 0x00, 0x38, 0x58 };
        static readonly string[] Words = { "Off", "On", "Acc" };

        readonly EditorContext ctx;
        double cell = 30;
        double left = Pad;
        int hover = -1;

        public ChopStepInput(EditorContext ctx) => this.ctx = ctx;

        /// <summary>The cell's width and the first cell's left edge for a picture <paramref name="width"/> wide (the cells are centred as a block).</summary>
        public static void Geometry(double width, out double cellWidth, out double firstLeft)
        {
            double room = width - 2 * Pad - 3 * BeatGap - (Steps - 4) * Gap;
            cellWidth = Math.Clamp(Math.Floor(room / Steps), 28, 64);
            double used = cellWidth * Steps + 3 * BeatGap + (Steps - 4) * Gap;
            firstLeft = Math.Max(Pad, Math.Floor((width - used) / 2));
        }

        /// <summary>The cell's left edge, in the picture.</summary>
        public static double CellLeft(int i, double cellWidth, double firstLeft) => firstLeft + i * cellWidth + (i / 4) * BeatGap + (i - i / 4) * Gap;

        /// <summary>The cell's middle, in the picture of the given width (the number's too: it is centred over the cell).</summary>
        public static double CellCentre(int i, double width)
        {
            Geometry(width, out double w, out double l);
            return CellLeft(i, w, l) + w / 2;
        }

        /// <summary>The middle of the cell's row, from the picture's top.</summary>
        public const double CellMiddleY = NumberRow + CellHeight / 2;

        int StepAt(double x, double y)
        {
            if (y < NumberRow - 2 || y > NumberRow + CellHeight + 2) return -1;
            for (int i = 0; i < Steps; i++)
            {
                double l = CellLeft(i, cell, left);
                if (x >= l && x < l + cell) return i;
            }
            return -1;
        }

        /// <summary>The state a click moves a step to: Off to On to Accent and round again (<paramref name="back"/>: the other way).</summary>
        public static int Next(int raw, bool back = false) => (raw + (back ? 2 : 1)) % 3;

        void Cycle(int step, bool back) => ctx.Set(P.Step1 + step, Next(ctx.Raw(P.Step1 + step), back));

        public bool Down(double x, double y, int clicks, bool fine)
        {
            int i = StepAt(x, y);
            if (i < 0) return false;
            Cycle(i, fine);
            return true;
        }

        public bool Move(double x, double y, bool fine)
        {
            int i = StepAt(x, y);
            if (i == hover) return false;
            hover = i;
            return true;
        }

        public bool Up() => false;

        public bool Wheel(double x, double y, int delta, bool fine)
        {
            int i = StepAt(x, y);
            if (i < 0) return false;
            Cycle(i, delta < 0);
            return true;
        }

        public bool Leave()
        {
            if (hover < 0) return false;
            hover = -1;
            return true;
        }

        public bool Capturing => false;

        public void Draw(INeoCanvas g, NeoRect r)
        {
            Geometry(r.Width, out cell, out left);
            var accent = Tokens.Identity(MachineCategory.Modulation, NeoColor.FromRgb(0x4F, 0xC3, 0xA1));
            for (int i = 0; i < Steps; i++)
            {
                double x = r.X + CellLeft(i, cell, left);
                int raw = Math.Clamp(ctx.Raw(P.Step1 + i), 0, 2);
                g.Text((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), x + cell / 2, r.Y + 1, 10, i % 4 == 0 ? Palette.Text : Palette.DimText, align: NeoAlign.Center);
                var box = new NeoRect(x, r.Y + NumberRow, cell, CellHeight);
                bool on = raw > 0;
                var face = on ? accent.WithAlpha(TintAlpha[raw]) : (i == hover ? Palette.Track : Palette.Panel);
                var edge = on ? accent : i == hover ? Palette.DimText : Palette.KnobTrack;   // an Off cell's outline: 3:1 on the panel, as a knob's track
                g.Rect(box, face, new NeoStroke(edge, raw == 2 ? 2 : 1), 3);
                g.Text(Words[raw], x + cell / 2, box.Y + (CellHeight - 14) / 2, 11, on ? Palette.Text : Palette.DimText, raw == 2, NeoAlign.Center);
            }
        }
    }
}

