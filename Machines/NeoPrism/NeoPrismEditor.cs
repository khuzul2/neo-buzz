#nullable disable
// Neo Prism's editor (docs/specs/neo-prism.md): the live spectrum (what comes in, what goes out) over 30 Hz – 20 kHz with the spectral
// delay's time curve drawn over it; one strip of five tabs, one for each section in the order they run, each with its own on/off dot
// (the dot switches the section, the name opens its page, a section that is off is dimmed; the first page shown is the first section that
// is on); and Output last (OutputSection: Amount, Mix, FFT size, the meters). It lays out in Layout.Rows. One source for WPF and Avalonia (the
// Neo editor kit); the picture draws on the kit's canvas (INeoCanvas) from a lock-free snapshot, with no allocation per frame. The delay's curve
// and legend are Tokens.Overlay and are drawn only while the Delay section is on.

using System;
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.Prism
{
    internal sealed class NeoPrismEditor : NeoEditor
    {
        // Violet in the classic app; the Modulation identity in the studio (ux-overhaul.md P2a).
        static NeoColor AccentColor => Tokens.Identity(MachineCategory.Modulation, NeoColor.FromRgb(0x9B, 0x7B, 0xFF));
        // The delay's time curve and its legend are Tokens.Overlay (UX7, UX30): 4.5:1 or more on the picture in both themes. They show only while the
        // Delay section is on (B-009): a dimmed legend read 1.54:1 in the light theme.
        static readonly double[] DbLines = { 0.0, -30.0, -60.0, -90.0 };
        // Through ValueFormat (UX10): a real minus, and a no-break space before the unit.
        static readonly string[] DbLabels = { ValueFormat.Number(0, 0), ValueFormat.Number(-30, 0), ValueFormat.Number(-60, 0), ValueFormat.Number(-90, 0) };
        static readonly double[] HzLines = { 100.0, 1000.0, 10000.0 };
        static readonly string[] HzLabels = { ValueFormat.Hz(100, 0, 0), ValueFormat.Hz(1000, 0, 0), ValueFormat.Hz(10000, 0, 0) };
        static readonly string TopLabel = ValueFormat.Seconds(2, 0, 0);   // the delay axis's top: 2 s
        // The delay's label, rebuilt only when its numbers change (the picture is drawn 30 times a second).
        static double labelLow = double.NaN, labelHigh = double.NaN;
        static string label = "";

        protected override string Title => "Neo Prism";
        protected override NeoColor Accent => AccentColor;
        internal override ParamDef[] Table => Params.Table;

        internal override UIElement BuildBody(EditorContext ctx)
        {
            var machine = ctx.Machine?.ManagedMachine as NeoPrismMachine;

            var view = new PrismView();
            var inPath = new NeoPath();
            var outPath = new NeoPath();
            var curve = new NeoPath();
            var graph = new GraphView(520, 160, (g, r) => DrawSpectrum(g, r, ctx, machine, view, inPath, outPath, curve), animate: true) { Stretch = true };

            var pitch = Layout.Row(
                Layout.Row(new ParamKnob(ctx, P.Semi), new ParamKnob(ctx, P.Cents)),
                Layout.Gap(8),
                new ParamChoice(ctx, P.FormantKeep, "Formant Keep", 90));

            var scramble = Layout.Row(
                ParamTempoTime.Create(ctx, new TempoTimeSpec { Division = P.ScrSync, Feel = P.ScrFeel, Rate = P.ScrRate, Hz = true, RateLabel = "Rate" }),
                Layout.Gap(8),
                Layout.Row(new ParamKnob(ctx, P.ScrAmount), new ParamKnob(ctx, P.ScrWidth), new ParamKnob(ctx, P.ScrSeed)));

            var freeze = Layout.Row(
                Layout.Column(
                    new ParamChoice(ctx, P.FreezeTrig, "Trigger", 56),
                    Layout.Gap(1, 4),
                    Layout.Row(new ParamDropdown(ctx, P.FreezeEvery, "Every", 92), Layout.Gap(6), new ParamDropdown(ctx, P.FreezeLen, "Length", 92))),
                Layout.Gap(8),
                new ParamKnob(ctx, P.Hold));

            var blur = Layout.Row(new ParamKnob(ctx, P.BlurTime), new ParamKnob(ctx, P.Smear));

            // The delay's time is the standard tempo-time control (Free | Sync, and the Feel in Sync), named "Time" like the others. Free leaves Low and High time as
            // they are; Sync rounds both to a multiple of the note (a grid longer than the longest delay is greyed out). The delay has no time of its own for a knob
            // to be, so its knob is the division's (UX49): it steps through the notes, reads "1/8" (the Feel beside it says "Dotted") and, in Free, "Free", dimmed.
            // In Sync Low time and High time read what the engine rounds them to, a count of that note ("1/8×3"), not milliseconds.
            var time = ParamTempoTime.Create(ctx, new TempoTimeSpec { Division = P.DelSync, Feel = P.DelFeel, RateLabel = "Time", MaxSeconds = 2 });
            ParamKnob Rounded(int p)
            {
                var knob = new ParamKnob(ctx, p);
                var c = time.Controller;
                knob.ValueTextOf = raw => c.IsFree ? null : c.Model.RoundedText(ctx.Table[p].Value(raw), c.DivisionRaw, c.FeelRaw, c.Tempo);
                time.Refreshed += knob.Reshow;
                knob.Reshow();
                return knob;
            }
            var delay = Layout.Row(
                time,
                Layout.Gap(8),
                Layout.Row(Rounded(P.DelLow), Rounded(P.DelHigh), new ParamKnob(ctx, P.DelFeedback), new ParamKnob(ctx, P.DelDamping)));

            // Amount and Mix first and at one size (OutputSection, machines.md "Mix and Amount"), then the frame size; the captioned meters at the section's edge.
            var output = OutputSection.Create(ctx,
                extra: new UIElement[] { new ParamDropdown(ctx, P.FftSize, "FFT Size", 80) },
                meters: new UIElement[]
                {
                    new Meter("Input", () => machine?.Engine.InMeter.Peak ?? 0, Palette.DimText, 96),
                    new Meter("Output", () => machine?.Engine.OutMeter.Peak ?? 0, AccentColor, 96),
                });

            // The pages are as wide as the widest, and each as tall as it is: the window sizes to the section shown.
            var pages = new Pages(AccentColor, PageWidth(pitch, scramble, freeze, blur, delay), 0, "Neo Prism");
            pages.Add("Pitch", pitch, ctx, P.PitchOn);
            pages.Add("Scramble", scramble, ctx, P.ScrOn);
            pages.Add("Freeze", freeze, ctx, P.FreezeOn);
            pages.Add("Blur", blur, ctx, P.BlurOn);
            pages.Add("Delay", delay, ctx, P.DelayOn);
            pages.ShowFirstOn();
            return Layout.Rows(
                new Section("Spectrum", AccentColor, graph),
                new Section("Sections", AccentColor, pages),
                output);
        }

        /// <summary>The spectrum in and out (dB, −90 … 0) over 30 Hz – 20 kHz, with the delay's time curve over it (0 … 2000 ms on the right).</summary>
        static void DrawSpectrum(INeoCanvas g, NeoRect r, EditorContext ctx, NeoPrismMachine machine, PrismView view, NeoPath inPath, NeoPath outPath, NeoPath curve)
        {
            var plot = new NeoRect(r.X + 30, r.Y + 8, r.Width - 66, r.Height - 28);
            var grid = new NeoStroke(Palette.Grid, 1, false);
            const double top = 0, bottom = -90;
            double Y(double db) => plot.Top + (top - Math.Clamp(db, bottom, top)) / (top - bottom) * plot.Height;
            double X(double hz) => plot.Left + Math.Log(Math.Clamp(hz, 30, 20000) / 30.0) / Math.Log(20000.0 / 30.0) * plot.Width;
            for (int i = 0; i < DbLines.Length; i++)
            {
                double db = DbLines[i];
                g.Line(plot.Left, Y(db), plot.Right, Y(db), grid);
                g.Text(DbLabels[i], plot.Left - 4, Y(db) - 5, 9, Palette.DimText, align: NeoAlign.Right);
            }
            for (int i = 0; i < HzLines.Length; i++)
            {
                double hz = HzLines[i];
                g.Line(X(hz), plot.Top, X(hz), plot.Bottom, grid);
                g.Text(HzLabels[i], X(hz), plot.Bottom + 4, 9, Palette.DimText, align: NeoAlign.Center);
            }

            if (machine != null) machine.Engine.ReadView(view);
            else
            {
                // No machine behind the editor (the gallery): a plain shape so the picture reads.
                for (int b = 0; b < PrismView.Bands; b++)
                {
                    double f = 30 * Math.Pow(20000.0 / 30.0, (b + 0.5) / PrismView.Bands);
                    view.In[b] = (float)(-18 - 22 * Math.Log10(f / 100.0 + 1) - 14 * Math.Abs(Math.Sin(b * 0.37)));
                    view.Out[b] = view.In[b] - 6;
                }
            }
            const int bands = PrismView.Bands;
            inPath.Clear();
            outPath.Clear();
            outPath.MoveTo(plot.Left, plot.Bottom);
            for (int b = 0; b < bands; b++)
            {
                double x = plot.Left + (b + 0.5) / bands * plot.Width;
                inPath.LineTo(x, Y(view.In[b]));
                outPath.LineTo(x, Y(view.Out[b]));
            }
            outPath.LineTo(plot.Right, plot.Bottom);
            outPath.Close();
            g.Path(inPath, NeoFill.None, new NeoStroke(Palette.DimText, 1));
            g.Path(outPath, AccentColor.WithAlpha(0x55), new NeoStroke(AccentColor, 1.5));

            // The delay's time curve: Low time at 20 Hz to High time at 20 kHz, straight on the log-frequency axis (what the engine runs).
            // With the Delay section off there is no curve and no legend: nothing to read, so nothing drawn (B-009).
            if (ctx.Value(P.DelayOn) <= 0) return;
            var eff = machine?.Engine.Effective;
            double lowMs = eff != null ? eff.Value(P.DelLow) : ctx.Value(P.DelLow), highMs = eff != null ? eff.Value(P.DelHigh) : ctx.Value(P.DelHigh);
            double TimeY(double ms) => plot.Bottom - Math.Clamp(ms, 0, 2000) / 2000.0 * plot.Height;
            var cc = Tokens.Overlay;
            curve.Clear();
            for (int i = 0; i <= 48; i++)
            {
                double hz = 30 * Math.Pow(20000.0 / 30.0, i / 48.0);
                double pos = Math.Clamp(Math.Log(Math.Max(hz, 20.0) / 20.0, 2) / Math.Log(1000.0, 2), 0, 1);
                curve.LineTo(X(hz), TimeY(lowMs + (highMs - lowMs) * pos));
            }
            g.Path(curve, NeoFill.None, new NeoStroke(cc, 2));
            if (lowMs != labelLow || highMs != labelHigh)
            {
                labelLow = lowMs;
                labelHigh = highMs;
                label = "Delay " + ValueFormat.Scaled(lowMs, "ms", 0, -1) + " → " + ValueFormat.Scaled(highMs, "ms", 0, -1);
            }
            g.Text(label, plot.Right - 4, plot.Top + 2, 9, cc, align: NeoAlign.Right);
            g.Text(TopLabel, plot.Right + 4, plot.Top, 9, cc);
        }

        // A page is as wide as the widest of the five, so that the tabs do not move from page to page.
        static double PageWidth(params UIElement[] pages)
        {
            double w = 0;
            foreach (var p in pages) { p.Measure(Avalonia.Size.Infinity); w = Math.Max(w, p.DesiredSize.Width); }
            return Math.Ceiling(w);
        }
    }
}
