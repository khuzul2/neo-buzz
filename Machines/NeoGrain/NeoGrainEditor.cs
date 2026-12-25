#nullable disable
// Neo Grain's editor (docs/specs/neo-grain.md): the source picker over a drawing of the source (its waveform with the Position and the Spray range on
// it, and a dot for every grain playing, drawn from the engine's published snapshot with no allocation per frame), then the Grain, Pitch, Envelope and
// Output sections. With Grains from set to Live (AI1b) the drawing is the last four seconds of the input, now at the right edge, and Position counts
// back from it; the Source and Wave controls, Scan and Align stand dimmed (they are for a wave) and the Live section (Freeze, Live stereo, Mix, Amount, Bloom) is lit. One
// source for WPF and Avalonia (the Neo editor kit).

using System;
#if !AVALONIA   // the studio's flavour takes these names from its kit (NeoBuzz.Editor.Avalonia/WpfNames.cs)
using System.Windows;
#endif
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.Grain
{
    internal sealed class NeoGrainEditor : NeoEditor
    {
        // Fork (ux-overhaul.md P2a): the Synth identity in the studio, its own colour in the classic app.
        static readonly NeoColor AccentColor = Tokens.Identity(MachineCategory.Synth, NeoColor.FromRgb(0x5F, 0xB8, 0x9A));
        const double D = 44, SourceWidth = 546, SourceHeight = 138, CaptionHeight = 18;   // the picture is the wave's height under a caption strip

        protected override string Title => "Neo Grain";
        protected override NeoColor Accent => AccentColor;
        internal override ParamDef[] Table => Params.Table;

        // What the drawing keeps between frames: the outline's path, rebuilt when the source or the width changes; the grains' snapshot.
        readonly NeoPath outline = new NeoPath();
        GrainSource outlined;
        double outlinedWidth, outlinedHeight;
        readonly float[] dotPos = new float[GrainEngine.MaxGrains], dotWeight = new float[GrainEngine.MaxGrains];
        readonly float[] liveOverview = new float[LiveBuffer.OverviewColumns];

        internal override UIElement BuildBody(EditorContext ctx)
        {
            // Params.def's `when` lines (UX13, UX28): the wave's controls apply when the grains come from a wave, the Live ones when they come from the input;
            // each stands dimmed (still editable, its tooltip says when it applies) in the other mode.
            ctx.UseRules(ParamRules.Applies, ParamRules.Label, ParamRules.When);
            var machine = ctx.Machine?.ManagedMachine as NeoGrainMachine;
            Section S(string title, UIElement content) => new Section(title, AccentColor, content);

            var source = new GraphView(SourceWidth, SourceHeight + CaptionHeight, (g, r) => DrawSource(g, r, ctx, machine), animate: true) { Stretch = true };
            ctx.Changed += source.InvalidateVisual;

            var wavePickerRow = WaveSlotPicker.CreateWithLoad(ctx, P.Wave, out _, "Wave", 118, 54);
            var waveControls = Layout.Row(new ParamDropdown(ctx, P.Source, width: 130), Layout.Gap(10), wavePickerRow);
            var src = S("Source", Layout.Column(
                Layout.Row(new ParamDropdown(ctx, P.Origin, "Grains From", 90), Layout.Gap(14), waveControls),
                Layout.Gap(1, 4),
                source));
            src.Stretch = true;

            var scanAlign = Build.Knobs(ctx, 2, D, P.Scan, P.Align);
            var grain = S("Grain", Layout.Column(
                Build.Knobs(ctx, 4, D, P.Size, P.Density, P.Position, P.Spray),
                Layout.Row(scanAlign, Build.Knobs(ctx, 1, D, P.Seed)),
                Layout.Gap(1, 2),
                new ParamDropdown(ctx, P.Window, width: 130)));

            // Live input: Freeze, Live stereo, Amount, Mix and Bloom act only when the grains are cut from the input, so they stand dimmed in Wave mode.
            var liveControls = Layout.Column(
                Layout.Row(new ParamChoice(ctx, P.Freeze, "Freeze", 56), Layout.Gap(8), new ParamDropdown(ctx, P.LiveStereo, "Live Stereo", 78)),
                Layout.Gap(1, 4),
                Layout.Row(new ParamKnob(ctx, P.Amount, diameter: D), new ParamKnob(ctx, P.Mix, diameter: D), new ParamKnob(ctx, P.Bloom, diameter: D)));
            var liveSection = S("Live Input", liveControls);

            var pitch = S("Pitch", Layout.Column(
                Build.Knobs(ctx, 2, D, P.Pitch, P.PitchSpray),
                Build.Knobs(ctx, 2, D, P.Reverse, P.PanSpread)));

            var envelope = S("Envelope", Layout.Column(
                Build.Envelope(ctx, P.Attack, P.Decay, P.Sustain, P.Release, 190, 56),
                Build.Knobs(ctx, 4, D, P.Attack, P.Decay, P.Sustain, P.Release)));

            var meter = new Meter("Output", () => machine?.Engine.OutMeter.Peak ?? 0, AccentColor, 100);
            var output = S("Output", Layout.Row(
                Layout.Column(new ParamKnob(ctx, P.Volume, diameter: 50), Layout.Gap(1, 4), new ParamChoice(ctx, P.Drone, "Drone", 44)),
                Layout.Gap(6),
                meter));

            return Layout.Rows(
                Layout.Row(src, grain),
                Layout.Row(pitch, envelope, liveSection, output));
        }

        /// <summary>
        /// Live: the last four seconds of the input as an outline (the oldest at the left, now at the right edge), the Position line that many seconds back
        /// from now, the Spray range around it and a dot for every grain sounding.
        /// </summary>
        void DrawLive(INeoCanvas g, NeoRect r, EditorContext ctx, NeoGrainMachine machine, double x0, double x1, double top, double bottom, double mid, double half)
        {
            double width = x1 - x0;
            bool frozen = ctx.Raw(P.Freeze) == 1;
            if (machine != null) machine.Engine.Live.CopyOverview(liveOverview); else Array.Clear(liveOverview, 0, liveOverview.Length);
            float top2 = 0.05f, loudest = 0f;
            for (int c = 0; c < liveOverview.Length; c++) { top2 = Math.Max(top2, liveOverview[c]); loudest = Math.Max(loudest, liveOverview[c]); }
            // An empty buffer draws no outline: its flat centre line would run through the hint text.
            if (loudest > 0f)
            {
                outline.Clear();
                for (int c = 0; c < liveOverview.Length; c++) outline.LineTo(x0 + width * (c + 0.5) / liveOverview.Length, mid - Math.Max(0.6, half * liveOverview[c] / top2));
                for (int c = liveOverview.Length - 1; c >= 0; c--) outline.LineTo(x0 + width * (c + 0.5) / liveOverview.Length, mid + Math.Max(0.6, half * liveOverview[c] / top2));
                outline.Close();
                outlined = null;
                g.Path(outline, AccentColor.WithAlpha((byte)(frozen ? 70 : 120)), new NeoStroke(AccentColor.WithAlpha(200), 1, false));
            }

            double spanMs = LiveBuffer.Seconds * 1000.0;
            double back = ctx.Value(P.Position), sprayMs = ctx.Value(P.Spray);
            double px = x1 - width * back, sx = width * (sprayMs / spanMs);
            double sa = Math.Max(x0, px - sx), sb = Math.Min(x1, px + sx);
            if (sb - sa > 1) g.Rect(new NeoRect(sa, top, sb - sa, bottom - top), AccentColor.WithAlpha(46), new NeoStroke(AccentColor.WithAlpha(120), 1, false), 2);
            g.Line(new NeoPoint(px, top - 2), new NeoPoint(px, bottom + 2), new NeoStroke(Palette.Text, 2));

            int n = machine?.Engine.Dots(dotPos, dotWeight) ?? 0;
            for (int i = 0; i < n; i++)
            {
                double w = dotWeight[i];
                double y = top + 6 + (bottom - top - 12) * (((i * 0.6180339887) % 1.0));
                g.Ellipse(new NeoPoint(x0 + width * dotPos[i], y), 2 + 3 * w, 2 + 3 * w, Palette.Text.WithAlpha((byte)(70 + 160 * w)), NeoStroke.None);
            }
            Caption(g, r, frozen ? "Live input, frozen" : "Live input: the last 4 s");
            g.Text("Now", x1 - 2, bottom - 10, 10.5, Palette.DimText, false, NeoAlign.Right);
            if (machine != null && machine.Engine.Live.Edge == 0) g.Text("Wire audio into Neo Grain to fill it", r.X + 0.5 * r.Width, mid - 7, 13, Palette.DimText, false, NeoAlign.Center);
        }

        /// <summary>The caption strip above the wave: what it shows (a built-in source's name, the song wave, the live input).</summary>
        static void Caption(INeoCanvas g, NeoRect r, string text) =>
            g.Text(text, r.X + 8, r.Y + 2, 10.5, Palette.DimText, false, NeoAlign.Left, Math.Max(1, r.Width - 16));

        /// <summary>The source's outline, the Position and Spray on it, and a dot for every grain sounding.</summary>
        void DrawSource(INeoCanvas g, NeoRect r, EditorContext ctx, NeoGrainMachine machine)
        {
            // The picture sits on the kit's graph background; the source's name has a strip of its own above the wave (UX28), not the wave's first peak.
            double x0 = r.X + 6, x1 = r.X + r.Width - 6, top = r.Y + CaptionHeight + 6, bottom = r.Y + r.Height - 6, mid = 0.5 * (top + bottom), half = 0.5 * (bottom - top);
            double width = x1 - x0;
            g.Line(new NeoPoint(r.X + 1, r.Y + CaptionHeight), new NeoPoint(r.X + r.Width - 1, r.Y + CaptionHeight), new NeoStroke(Palette.Grid, 1, false));
            // The hint of an empty live buffer sits on the middle, so no centre line there.
            bool emptyLive = ctx.Raw(P.Origin) == 1 && machine != null && machine.Engine.Live.Edge == 0;
            if (!emptyLive) g.Line(new NeoPoint(x0, mid), new NeoPoint(x1, mid), new NeoStroke(Palette.Grid, 1, false));

            if (ctx.Raw(P.Origin) == 1) { DrawLive(g, r, ctx, machine, x0, x1, top, bottom, mid, half); return; }

            // A built-in source is chosen by the Source parameter, so the outline and the name follow it even when no audio has run (the gallery);
            // a song wave is the engine's loaded one.
            int kind = ctx.Raw(P.Source);
            bool wave = kind == 3;
            var src = wave ? machine?.Engine.CurrentSource : GrainSource.BuiltIn(kind);
            if (src == null)
            {
                string why = !wave ? "Source not ready" : machine == null ? "Song wave" : machine.Waves.Status switch
                {
                    GrainWaveSource.Loading => "Reading wave " + (ctx.Raw(P.Wave) + 1) + "...",
                    _ => "Wave " + (ctx.Raw(P.Wave) + 1) + " is empty: the cloud is silent",
                };
                g.Text(why, r.X + 0.5 * r.Width, mid - 7, 13, Palette.DimText, false, NeoAlign.Center);
                return;
            }

            // The outline: the largest value in each of 256 parts, mirrored about the middle.
            if (!ReferenceEquals(outlined, src) || outlinedWidth != width || outlinedHeight != half)
            {
                outline.Clear();
                var ov = src.Overview;
                for (int c = 0; c < ov.Length; c++) outline.LineTo(x0 + width * (c + 0.5) / ov.Length, mid - Math.Max(0.6, half * ov[c]));
                for (int c = ov.Length - 1; c >= 0; c--) outline.LineTo(x0 + width * (c + 0.5) / ov.Length, mid + Math.Max(0.6, half * ov[c]));
                outline.Close();
                outlined = src; outlinedWidth = width; outlinedHeight = half;
            }
            g.Path(outline, AccentColor.WithAlpha(120), new NeoStroke(AccentColor.WithAlpha(200), 1, false));

            // Position and the Spray range around it (Spray is milliseconds of the source).
            double seconds = src.Length / src.Rate;
            double pos = ctx.Value(P.Position), sprayMs = ctx.Value(P.Spray);
            double px = x0 + width * pos, sx = width * (sprayMs * 0.001 / Math.Max(0.001, seconds));
            double sa = Math.Max(x0, px - sx), sb = Math.Min(x1, px + sx);
            if (sb - sa > 1) g.Rect(new NeoRect(sa, top, sb - sa, bottom - top), AccentColor.WithAlpha(46), new NeoStroke(AccentColor.WithAlpha(120), 1, false), 2);
            g.Line(new NeoPoint(px, top - 2), new NeoPoint(px, bottom + 2), new NeoStroke(Palette.Text, 2));

            // The grains: a dot at each one's place in the source, bigger and brighter in the middle of its window.
            int n = machine.Engine.Dots(dotPos, dotWeight);
            for (int i = 0; i < n; i++)
            {
                double w = dotWeight[i];
                double y = top + 6 + (bottom - top - 12) * (((i * 0.6180339887) % 1.0));
                g.Ellipse(new NeoPoint(x0 + width * dotPos[i], y), 2 + 3 * w, 2 + 3 * w, Palette.Text.WithAlpha((byte)(70 + 160 * w)), NeoStroke.None);
            }
            Caption(g, r, GrainSource.Label(kind, src.Name));
        }
    }
}
