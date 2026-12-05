#nullable disable
// Neo Wave's editor (docs/specs/machines.md §5): the two oscillators, each with a 3-D view of its
// table (the frame playing now drawn bright, warp applied, following modulation while notes
// sound), the user-table loader, then filter, voice, envelopes, LFOs and the modulation matrix.
// WPF lays the editor out; the table views draw on the kit's canvas (INeoCanvas).

using System;
#if !AVALONIA   // the studio's flavour takes these names from its kit (NeoBuzz.Editor.Avalonia/WpfNames.cs)
using System.Windows;
using System.Windows.Controls;
#endif
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.Wave
{
    internal sealed class NeoWaveEditor : NeoEditor
    {
        static NeoColor AccentColor => Tokens.Identity(MachineCategory.Synth, NeoColor.FromRgb(0x3D, 0xD6, 0x8C));
        const double D = 36;

        protected override string Title => "Neo Wave";
        protected override NeoColor Accent => AccentColor;
        internal override ParamDef[] Table => Params.Table;

        internal override UIElement BuildBody(EditorContext ctx)
        {
            // Params.def's `when` and `label` lines (UX62): a warp's amount, the glide time, the filter's knobs and a matrix slot's destination and
            // amount are dimmed (still editable) while what they act on is off; the labels do not repeat their panel's title.
            ctx.UseRules(ParamRules.Applies, ParamRules.Label, ParamRules.When);
            var machine = ctx.Machine?.ManagedMachine as NeoWaveMachine;
            Section S(string title, UIElement content) => new Section(title, AccentColor, content);

            UIElement Osc(string title, int osc, int table, int pos, int warp, int warpAmt, int oct, int semi, int fine, int level)
            {
                var section = S(title, Layout.Column(
                    Layout.Row(new ParamDropdown(ctx, table, width: 120), Layout.Gap(8), new ParamDropdown(ctx, warp, width: 110)),
                    Layout.Gap(1, 6),
                    TableView(ctx, machine, osc, 6 * 64, 112),
                    Layout.Gap(1, 4),
                    Build.Knobs(ctx, 6, D, pos, warpAmt, oct, semi, fine, level)));
                section.Stretch = true;
                return section;
            }

            var oscA = Osc("Osc A", 0, P.ATable, P.APos, P.AWarp, P.AWarpAmt, P.AOct, P.ASemi, P.AFine, P.ALevel);
            var oscB = Osc("Osc B", 1, P.BTable, P.BPos, P.BWarp, P.BWarpAmt, P.BOct, P.BSemi, P.BFine, P.BLevel);
            var sub = S("Sub and Noise", Layout.Column(
                Layout.Row(new ParamChoice(ctx, P.SubShape, cellWidth: 56), Layout.Gap(8), new ParamChoice(ctx, P.SubOct, cellWidth: 40)),
                Layout.Gap(1, 4),
                Build.Knobs(ctx, 2, D, P.SubLevel, P.NoiseLevel)));

            var userName = new TextBlock
            {
                Foreground = Theme.Text,
                FontFamily = Theme.FontFamily,
                FontSize = 11.5,
                Width = 128,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Text = UserLabel(machine),
            };
            Poll.Every(userName, 0.5, () =>
            {
                string label = UserLabel(machine);
                if (userName.Text != label) userName.Text = label;
            });
            var load = new ActionButton("Load Table…", AccentColor, 128);
            load.Click += () =>
            {
                if (machine == null) return;
                EditorFiles.Open(load, "Load a wavetable", "Wavetables (*.wav)|*.wav|All files (*.*)|*.*", file =>
                {
                    try
                    {
                        StateEdit.Run(ctx, "Load wavetable", machine, m => m.MachineState, (m, s) => m.MachineState = s, () =>
                        {
                            machine.LoadUserTable(file);
                            userName.Text = UserLabel(machine);
                            // Play it right away: put osc A on "User" unless an oscillator already is.
                            int user = Tables.Names.Length;
                            if (ctx.Raw(P.ATable) != user && ctx.Raw(P.BTable) != user) ctx.Set(P.ATable, user);
                        });
                        ctx.RaiseChanged();
                    }
                    catch (Exception e)
                    {
                        MessageBox.Show($"Couldn't load {System.IO.Path.GetFileName(file)}: {e.Message}", "Neo Wave", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                });
            };
            var hint = new TextBlock
            {
                Foreground = Theme.DimText,
                FontFamily = Theme.FontFamily,
                FontSize = 10.5,
                Width = 128,
                TextWrapping = TextWrapping.Wrap,
                Text = "A wavetable WAV in the common 2048-samples-per-frame layout, or one cycle. Saved with the song.",
            };
            var user = S("User Table", Layout.Column(userName, Layout.Gap(1, 6), load, Layout.Gap(1, 6), hint));

            var filter = S("Filter", Layout.Column(
                new ParamDropdown(ctx, P.FType, width: 120),
                Layout.Gap(1, 4),
                Build.Knobs(ctx, 6, D, P.FCutoff, P.FReso, P.FDrive, P.FEnv, P.FKey, P.FVel)));
            var voice = S("Voice", Layout.Column(
                Layout.Row(new ParamChoice(ctx, P.VoiceMode, cellWidth: 50), Layout.Gap(6), new ParamChoice(ctx, P.GlideMode, cellWidth: 50)),
                Layout.Gap(1, 4),
                Build.Knobs(ctx, 4, D, P.Polyphony, P.Unison, P.UniDetune, P.UniSpread, P.Glide, P.BendRange, P.VelAmp)));
            // The Output section the kit builds for every machine: Volume, then the level meter at the section's right edge.
            var output = OutputSection.Create(ctx, new UIElement[] { new ParamKnob(ctx, P.Volume, diameter: OutputSection.KnobSize) },
                new UIElement[] { new Meter("Output", () => machine?.Engine.OutMeter.Peak ?? 0, AccentColor, 96) });

            UIElement MakeEnv(string title, int a, int d, int s, int r)
            {
                var picture = Build.Envelope(ctx, a, d, s, r, 4 * 64, 46);
                picture.Stretch = true;
                return new Section(title, AccentColor, Layout.Column(picture, Build.Knobs(ctx, 4, D, a, d, s, r))) { Stretch = true };
            }
            UIElement MakeLfo(string title, int shape, int rate, int sync, int feel, int retrig, int fade) => S(title, Layout.Column(
                new ParamDropdown(ctx, shape, width: 100),
                Layout.Row(ParamTempoTime.Create(ctx, new TempoTimeSpec { Division = sync, Feel = feel, Rate = rate, Hz = true, KnobDiameter = D }), new ParamKnob(ctx, fade, diameter: D)),
                new ParamChoice(ctx, retrig, "Retrig", 30)));

            var matrix = new Grid();
            for (int c = 0; c < 6; c++) matrix.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (int r = 0; r < 4; r++) matrix.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int m = 0; m < 8; m++)
            {
                int b = P.M1Src + 3 * m;
                int row = m % 4, col = (m / 4) * 3;
                var src = new ParamDropdown(ctx, b, $"Source {m + 1}", 100) { Margin = new Thickness(0, 0, 4, 2) };
                var dst = new ParamDropdown(ctx, b + 1, $"Destination {m + 1}", 110) { Margin = new Thickness(0, 0, 4, 2) };
                var amt = new ParamKnob(ctx, b + 2, $"Amount {m + 1}", 30) { Margin = new Thickness(0, 0, 14, 0) };
                Grid.SetRow(src, row); Grid.SetColumn(src, col);
                Grid.SetRow(dst, row); Grid.SetColumn(dst, col + 1);
                Grid.SetRow(amt, row); Grid.SetColumn(amt, col + 2);
                matrix.Children.Add(src);
                matrix.Children.Add(dst);
                matrix.Children.Add(amt);
            }

            // Layout.Rows: every row is as wide as the widest, the stretching sections take the slack (UX62: no ragged row).
            return Layout.Rows(
                Layout.Row(oscA, oscB, user),
                Layout.Row(filter, voice, sub, output),
                Layout.Row(MakeEnv("Amp Envelope", P.AmpA, P.AmpD, P.AmpS, P.AmpR),
                           MakeEnv("Filter Envelope", P.FltA, P.FltD, P.FltS, P.FltR),
                           MakeEnv("Mod Envelope", P.ModA, P.ModD, P.ModS, P.ModR)),
                Layout.Row(MakeLfo("LFO 1", P.L1Shape, P.L1Rate, P.L1Sync, P.L1Feel, P.L1Retrig, P.L1Fade),
                           MakeLfo("LFO 2", P.L2Shape, P.L2Rate, P.L2Sync, P.L2Feel, P.L2Retrig, P.L2Fade),
                           S("Modulation Matrix", matrix)));
        }

        static string UserLabel(NeoWaveMachine machine) =>
            string.IsNullOrEmpty(machine?.UserTableName) ? "No table loaded" : machine.UserTableName;

        /// <summary>The strip at the top of a table's picture that holds its caption (the traces stay below it).</summary>
        internal const double CaptionHeight = 20;

        /// <summary>
        /// A table in perspective: up to 20 of its frames from front (first) to back (last), and the
        /// frame playing now (modulated position and warp of the loudest voice, else the knobs), under
        /// its caption and clipped to the picture below it, so the traces never run over the caption.
        /// </summary>
        static GraphView TableView(EditorContext ctx, NeoWaveMachine machine, int osc, double width, double height)
        {
            int tableParam = osc == 0 ? P.ATable : P.BTable;
            int posParam = osc == 0 ? P.APos : P.BPos;
            int warpParam = osc == 0 ? P.AWarp : P.BWarp;
            int warpAmtParam = osc == 0 ? P.AWarpAmt : P.BWarpAmt;
            Wavetable cached = null;
            var back = new NeoPath();   // kept while the table and size stay: the backend builds it once
            double cachedWidth = 0, cachedHeight = 0;
            const int Shown = 20, Points = 128, NowPoints = 256;

            return new GraphView(width, height, (g, r) =>
            {
                int choice = ctx.Raw(tableParam);
                bool isUser = choice >= Tables.Names.Length;
                var table = isUser ? machine?.Engine.UserTable : Tables.Get(choice);
                if (table == null)
                {
                    g.Text(isUser ? "No user table: load a WAV" : "Building…", r.Width / 2, r.Height / 2 - 8, 11.5, Palette.DimText, align: NeoAlign.Center);
                    return;
                }
                // The traces' area: below the caption's strip.
                var plot = new NeoRect(r.Left, r.Top + CaptionHeight, r.Width, Math.Max(1, r.Height - CaptionHeight));
                double depthX = plot.Width * 0.24, depthY = plot.Height * 0.36;
                double frameWidth = plot.Width - depthX - 12;
                double amp = (plot.Height - depthY - 14) * 0.45;
                NeoPoint At(double depth, double t, double y) =>
                    new NeoPoint(plot.Left + 6 + depth * depthX + t * frameWidth, plot.Bottom - 7 - amp - depth * depthY - y * amp);

                if (!ReferenceEquals(table, cached) || cachedWidth != r.Width || cachedHeight != r.Height)
                {
                    back.Clear();
                    int shown = Math.Min(Shown, table.FrameCount);
                    for (int k = 0; k < shown; k++)
                    {
                        int frame = shown == 1 ? 0 : (int)Math.Round(k * (table.FrameCount - 1) / (double)(shown - 1));
                        double depth = table.FrameCount == 1 ? 0 : frame / (double)(table.FrameCount - 1);
                        var samples = table.FrameSamples(frame, 4);
                        for (int i = 0; i <= Points; i++)
                        {
                            double t = i / (double)Points;
                            var p = At(depth, t, samples[Math.Min(samples.Length - 1, (int)(t * samples.Length))]);
                            if (i == 0) back.MoveTo(p);
                            else back.LineTo(p);
                        }
                    }
                    cached = table;
                    cachedWidth = r.Width;
                    cachedHeight = r.Height;
                }

                float pos = (float)ctx.Value(posParam);
                float warp = (float)ctx.Value(warpAmtParam);
                var mode = (Warp)ctx.Raw(warpParam);
                if (machine != null && machine.Engine.Live(osc, out float livePos, out float liveWarp))
                {
                    pos = livePos;
                    warp = liveWarp;
                }
                float framePos = pos * (table.FrameCount - 1);
                var now = new NeoPath();
                for (int i = 0; i <= NowPoints; i++)
                {
                    double t = i / (double)NowPoints;
                    double phase = mode == Warp.PhaseMod ? t : WaveVoice.WarpPhase(mode, warp, Math.Min(t, 0.999999));
                    float y = table.Read(framePos, phase, 3);
                    if (mode == Warp.WindowSync) y *= (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * t));
                    now.LineTo(At(pos, t, y));
                }
                GraphFrame.Clipped(g, plot, () =>
                {
                    g.Path(back, NeoFill.None, new NeoStroke(ctx.Accent.WithAlpha(0x48), 1));
                    g.Path(now, NeoFill.None, new NeoStroke(ctx.Accent, 2));
                });
                g.Text($"{table.Name} · frame {(int)Math.Round(framePos) + 1} of {table.FrameCount}", r.Left + 7, r.Top + 4, 10.5, Palette.DimText);
            }, animate: true) { Stretch = true };
        }
    }
}
