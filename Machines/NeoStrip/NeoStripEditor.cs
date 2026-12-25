#nullable disable
// Neo Strip's editor (docs/specs/mastering-tools.md §5.10): one window for the five stages, in the order the audio takes them: gate, EQ (with its
// response drawn), compressor, drive, then the clipper and limiter at one ceiling, the output with Delta and Match, and meters.
// One source for WPF and Avalonia (the Neo editor kit); the response draws on the kit's canvas (INeoCanvas).

using System;
#if !AVALONIA   // the studio's flavour takes these names from its kit (NeoBuzz.Editor.Avalonia/WpfNames.cs)
using System.Windows;
#endif
using NeoBuzz.Dsp;
using NeoBuzz.Editor;
using NeoBuzz.Eq;

namespace NeoBuzz.Strip
{
    internal sealed class NeoStripEditor : NeoEditor
    {
        // Warm grey-green: neutral across five stages, clear of the meters' red.
        static NeoColor AccentColor => Tokens.Identity(MachineCategory.Dynamics, NeoColor.FromRgb(0x9C, 0xC9, 0x6B));

        protected override string Title => "Neo Strip";
        protected override NeoColor Accent => AccentColor;
        internal override ParamDef[] Table => Params.Table;

        internal override UIElement BuildBody(EditorContext ctx)
        {
            var machine = ctx.Machine?.ManagedMachine as NeoStripMachine;
            const double k = 38;

            var gate = Layout.Row(
                new ParamKnob(ctx, P.GateThresh, "Threshold", k),
                new ParamKnob(ctx, P.GateRange, "Range", k),
                new ParamKnob(ctx, P.GateAttack, "Attack", k),
                new ParamKnob(ctx, P.GateHold, "Hold", k),
                new ParamKnob(ctx, P.GateRelease, "Release", k));

            var graph = new GraphView(250, 112, (g, r) => DrawEq(g, r, ctx), animate: false) { Stretch = true };
            var loCutFreq = new ParamKnob(ctx, P.LoCutFreq, "Low Cut", k);
            var hiCutFreq = new ParamKnob(ctx, P.HiCutFreq, "High Cut", k);
            AppliesDim.Follow(loCutFreq, ctx, () => ctx.Value(P.LoCutOn) > 0);
            AppliesDim.Follow(hiCutFreq, ctx, () => ctx.Value(P.HiCutOn) > 0);
            var eq = Layout.Column(
                Layout.Row(
                    Layout.Column(Layout.Gap(1, 14), new ParamChoice(ctx, P.LoCutOn, "Low Cut", compact: true)),
                    loCutFreq,
                    new ParamKnob(ctx, P.LoShelfFreq, "Low Shelf", k),
                    new ParamKnob(ctx, P.LoShelfGain, "Low Gain", k),
                    new ParamKnob(ctx, P.LmFreq, "Low Mid Freq", k),
                    new ParamKnob(ctx, P.LmGain, "Low Mid Gain", k),
                    new ParamKnob(ctx, P.LmQ, "Low Mid Q", k),
                    new ParamKnob(ctx, P.HmFreq, "High Mid Freq", k),
                    new ParamKnob(ctx, P.HmGain, "High Mid Gain", k),
                    new ParamKnob(ctx, P.HmQ, "High Mid Q", k),
                    new ParamKnob(ctx, P.HiShelfFreq, "High Shelf", k),
                    new ParamKnob(ctx, P.HiShelfGain, "High Gain", k),
                    hiCutFreq,
                    Layout.Column(Layout.Gap(1, 14), new ParamChoice(ctx, P.HiCutOn, "High Cut", compact: true))),
                Layout.Gap(1, 4),
                graph);

            var comp = Layout.Row(
                Layout.Column(Layout.Gap(1, 6), new ParamDropdown(ctx, P.CompMode, "Mode", 74)),
                Layout.Gap(4),
                new ParamKnob(ctx, P.CompThresh, "Threshold", k),
                new ParamKnob(ctx, P.CompRatio, "Ratio", k),
                new ParamKnob(ctx, P.CompAttack, "Attack", k),
                new ParamKnob(ctx, P.CompRelease, "Release", k),
                new ParamKnob(ctx, P.CompMakeup, "Makeup", k));

            var drive = Layout.Row(
                Layout.Column(Layout.Gap(1, 6), new ParamDropdown(ctx, P.DriveMode, "Mode", 92)),
                Layout.Gap(4),
                new ParamKnob(ctx, P.DriveAmount, "Amount", k),
                new ParamKnob(ctx, P.DriveMix, "Mix", k));

            var ceilingKnob = new ParamKnob(ctx, P.Ceiling, "Ceiling", k);
            var limRelease = new ParamKnob(ctx, P.LimRelease, "Release", k);
            AppliesDim.Follow(ceilingKnob, ctx, () => ctx.Value(P.ClipOn) > 0 || ctx.Value(P.LimitOn) > 0);
            AppliesDim.Follow(limRelease, ctx, () => ctx.Value(P.LimitOn) > 0);
            var ceiling = Layout.Row(ceilingKnob, limRelease);
            var ceilingHeader = Layout.Row(
                new ParamChoice(ctx, P.ClipOn, "Clip", compact: true),
                Layout.Gap(4),
                new ParamChoice(ctx, P.LimitOn, "Limit", compact: true));

            var match = new ActionButton("Match", AccentColor, 96) { ToolTip = "Output takes back the loudness the strip added (the gain-match reading, 3 s): one undo step" };
            match.Click += () =>
            {
                double db = machine?.Engine.GainMatchDb ?? double.NaN;
                if (!double.IsFinite(db)) return;
                double to = NeoBuzz.Analysis.GainMatch.Match(ctx.Value(P.Output), db, -24, 24);
                ctx.Set(P.Output, Params.Table[P.Output].Raw(to));
                ctx.RaiseChanged();
            };
            Poll.Every(match, 0.25, () =>
            {
                double db = machine?.Engine.GainMatchDb ?? double.NaN;
                string text = double.IsFinite(db) ? $"Match {(-db).ToString("+0.0;−0.0;0.0")} dB" : "Match";
                if (text != match.Text)
                {
                    match.Text = text;
                    match.InvalidateVisual();
                }
            });

            // UX35: the Output section every effect shows (UX6): Amount, Mix, Output, Delta and Match, the meters at its right edge.
            var extras = Layout.Column(new ParamChoice(ctx, P.Delta, "Delta", 40), Layout.Gap(1, 4), match);
            var output = OutputSection.Create(ctx, new UIElement[] { extras }, meters: new UIElement[]
            {
                new Meter("Input", () => machine?.Engine.InMeter.Peak ?? 0, Palette.DimText, 126),
                new Meter("Output", () => machine?.Engine.OutMeter.Peak ?? 0, AccentColor, 126),
            });

            var gateSection = new Section("Gate", AccentColor, gate, new ParamChoice(ctx, P.GateOn, "On", compact: true))
                .DimWhenOff(ctx, () => ctx.Value(P.GateOn) > 0);
            var compSection = new Section("Compressor", AccentColor, comp, new ParamChoice(ctx, P.CompOn, "On", compact: true))
                .DimWhenOff(ctx, () => ctx.Value(P.CompOn) > 0);
            var eqSection = new Section("EQ", AccentColor, eq, new ParamChoice(ctx, P.EqOn, "On", compact: true))
                .DimWhenOff(ctx, () => ctx.Value(P.EqOn) > 0);
            var driveSection = new Section("Drive", AccentColor, drive, new ParamChoice(ctx, P.DriveOn, "On", compact: true))
                .DimWhenOff(ctx, () => ctx.Value(P.DriveOn) > 0);
            var ceilingSection = new Section("Clipper and Limiter", AccentColor, ceiling, ceilingHeader);

            // Three rows as one block: every row ends at the same edge (the widest's); the compressor, the EQ and the output take the slack.
            return Layout.Rows(
                Layout.Row(gateSection, compSection),
                eqSection,
                Layout.Row(driveSection, ceilingSection, output));
        }

        /// <summary>The EQ stage's response, 20 Hz … 20 kHz, ±18 dB, from the six bands' settings.</summary>
        static void DrawEq(INeoCanvas g, NeoRect r, EditorContext ctx)
        {
            const double lo = -18, hi = 18;
            var plot = new NeoRect(r.X + 30, r.Y + 6, r.Width - 38, r.Height - 12);
            double Y(double db) => plot.Bottom - (Math.Clamp(db, lo, hi) - lo) / (hi - lo) * plot.Height;
            var grid = new NeoStroke(Palette.Grid, 1, false);
            for (double d = -12; d <= 12; d += 12)
            {
                g.Line(plot.Left, Y(d), plot.Right, Y(d), grid);
                g.Text(d.ToString("+0;−0;0"), plot.Left - 4, Y(d) - 7, 9.5, Palette.DimText, align: NeoAlign.Right);
            }
            var bands = new BandSettings[6];
            bool[] on = new bool[6];
            bands[0] = new BandSettings { Type = BandType.LowCut, Hz = ctx.Value(P.LoCutFreq), Q = 0.7071, Slope = 0 };
            bands[1] = new BandSettings { Type = BandType.LowShelf, Hz = ctx.Value(P.LoShelfFreq), GainDb = ctx.Value(P.LoShelfGain), Q = 0.7071 };
            bands[2] = new BandSettings { Type = BandType.Bell, Hz = ctx.Value(P.LmFreq), GainDb = ctx.Value(P.LmGain), Q = ctx.Value(P.LmQ) };
            bands[3] = new BandSettings { Type = BandType.Bell, Hz = ctx.Value(P.HmFreq), GainDb = ctx.Value(P.HmGain), Q = ctx.Value(P.HmQ) };
            bands[4] = new BandSettings { Type = BandType.HighShelf, Hz = ctx.Value(P.HiShelfFreq), GainDb = ctx.Value(P.HiShelfGain), Q = 0.7071 };
            bands[5] = new BandSettings { Type = BandType.HighCut, Hz = ctx.Value(P.HiCutFreq), Q = 0.7071, Slope = 0 };
            on[0] = ctx.Value(P.LoCutOn) > 0;
            on[5] = ctx.Value(P.HiCutOn) > 0;
            for (int b = 1; b < 5; b++) on[b] = bands[b].GainDb != 0;
            bool active = ctx.Value(P.EqOn) > 0;
            var path = new NeoPath();
            const int Points = 140;
            for (int i = 0; i <= Points; i++)
            {
                double f = 20 * Math.Pow(1000, i / (double)Points), db = 0;
                for (int b = 0; b < 6; b++)
                    if (on[b]) db += 20 * Math.Log10(Math.Max(1e-9, EqDesign.Magnitude(bands[b], f, 48000)));
                double x = plot.Left + i / (double)Points * plot.Width;
                if (i == 0) path.MoveTo(x, Y(db));
                else path.LineTo(x, Y(db));
            }
            g.Path(path, NeoFill.None, new NeoStroke(active ? AccentColor : Palette.DimText, 2));
        }
    }
}
