#nullable disable
// Neo Chop's editor (docs/specs/neo-chop.md): one strip of six tabs, one for each mode, each with its own on/off dot (the dot switches
// the mode, the name opens its page, a mode that is off is dimmed; the first page shown is the first mode that is on), the sixteen
// steps of the gate in a row of their own, and Output last (Amount, Mix, Smoothness, the meters). One source for WPF and Avalonia
// (the Neo editor kit); the tabs are the studio's, the classic app keeps its mode row.

using System;
#if !AVALONIA   // the studio's flavour takes these names from its kit (NeoBuzz.Editor.Avalonia/WpfNames.cs)
using System.Windows;
#endif
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.Chop
{
    internal sealed class NeoChopEditor : NeoEditor
    {
        // Fork (ux-overhaul.md P2a): the Modulation identity in the studio, its own colour in the classic app.
        static readonly NeoColor AccentColor = Tokens.Identity(MachineCategory.Modulation, NeoColor.FromRgb(0x4F, 0xC3, 0xA1));

        static readonly string[] StepNames = { "Off", "On", "Acc" };   // short enough for a 30 px cell

        protected override string Title => "Neo Chop";
        protected override NeoColor Accent => AccentColor;
        internal override ParamDef[] Table => Params.Table;

        internal override UIElement BuildBody(EditorContext ctx)
        {
            var machine = ctx.Machine?.ManagedMachine as NeoChopMachine;
            Section S(string title, UIElement content) => new Section(title, AccentColor, content);

#if !AVALONIA
            // The classic app's mode row: one light-up toggle per mode, in the order the spec gives. The studio's tabs carry these lights.
            var modes = Layout.Row(
                new ParamChoice(ctx, P.StutterOn, "Stutter", 70), Layout.Gap(4),
                new ParamChoice(ctx, P.RepeatOn, "Repeat", 70), Layout.Gap(4),
                new ParamChoice(ctx, P.RetrigOn, "Retrigger", 70), Layout.Gap(4),
                new ParamChoice(ctx, P.TapeOn, "Tape", 70), Layout.Gap(4),
                new ParamChoice(ctx, P.GateOn, "Gate", 70), Layout.Gap(4),
                new ParamChoice(ctx, P.PanOn, "Pan", 70));
#endif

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
                Top(new ParamChoice(ctx, P.GateLock, "Lock", 50)),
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

            // The sixteen steps of the gate: a small off / on / accent strip for each, in the order they play.
            var stepRow = new UIElement[31];
            for (int i = 0; i < 16; i++)
            {
                stepRow[i * 2] = new ParamChoice(ctx, P.Step1 + i, (i + 1).ToString(), 30, vertical: true, names: StepNames);
                if (i < 15) stepRow[i * 2 + 1] = Layout.Gap(2);
            }
            var steps = Layout.Row(stepRow);

            var meters = Layout.Row(
                new Meter("Input", () => machine?.Engine.InMeter.Peak ?? 0, Palette.DimText, 96),
                Layout.Gap(4),
                new Meter("Output", () => machine?.Engine.OutMeter.Peak ?? 0, AccentColor, 96));

            // Amount (the strength of the whole effect) and Mix (dry/wet) side by side, Amount first, the same size as on every Neo
            // effect (machines.md, "Mix and Amount"); the crossfade time and the note's choice of slice beside them.
            var output = Layout.Row(
                new ParamKnob(ctx, P.Amount, diameter: 40),
                new ParamKnob(ctx, P.Mix, diameter: 40),
                Layout.Gap(6),
                new ParamKnob(ctx, P.Smoothness),
                Layout.Gap(6),
                new ParamChoice(ctx, P.NotePick, "Note picks slice", 100),
                Layout.Gap(10),
                meters);

#if AVALONIA
            // The pages are as wide as the widest, and each as tall as it is: the window sizes to the mode shown.
            var pages = new Pages(AccentColor, PageWidth(stutter, repeat, retrig, tape, gate, pan), 0, "Neo Chop");
            pages.Add("Stutter", stutter, ctx, P.StutterOn);
            pages.Add("Repeat", repeat, ctx, P.RepeatOn);
            pages.Add("Retrigger", retrig, ctx, P.RetrigOn);
            pages.Add("Tape", tape, ctx, P.TapeOn);
            pages.Add("Gate", gate, ctx, P.GateOn);
            pages.Add("Pan", pan, ctx, P.PanOn);
            pages.ShowFirstOn();
            return Layout.Column(
                S("Modes", pages),
                S("Gate steps", steps),
                S("Output", output));
#else
            return Layout.Column(
                S("Modes", modes),
                Layout.Row(S("Stutter", stutter), S("Repeat", repeat)),
                Layout.Row(S("Retrigger", retrig), S("Tape", tape)),
                Layout.Row(S("Gate", gate), S("Pan", pan)),
                S("Gate steps", steps),
                S("Output", output));
#endif
        }

#if AVALONIA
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
#else
        static T Top<T>(T control) => control;
#endif
    }
}
