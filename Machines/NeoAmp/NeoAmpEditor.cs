#nullable disable
// Neo Amp's editor (docs/specs/neo-amp.md §9): Input (channel, Trim, the gate, a level meter), Amp (the Preamp and Power amp switches, voicing, Quality, the knobs of the amp),
// Cabinet (the cabinet, its picture with the mic and the cuts drawn on it, the cuts), Tuner (a switch, the reference and a
// display: the note, its cents, a needle) and Output; below them Mic (the first microphone), Mic 2 and Waves (AMP2a). The Circuit engine's
// controls (distance, angle, type, the second microphone) are dimmed and out of reach on Classic, as the waves' are unless the cabinet is Wave. One source for WPF and Avalonia (the Neo editor kit); the pictures draw on the kit's
// canvas (INeoCanvas).

using System;
using System.Collections.Generic;
#if !AVALONIA   // the studio's flavour takes these names from its kit (NeoBuzz.Editor.Avalonia/WpfNames.cs)
using System.Windows;
using System.Windows.Controls;
#endif
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.Amp
{
    internal sealed class NeoAmpEditor : NeoEditor
    {
        // Fork (ux-overhaul.md P2a): the Distortion identity in the studio, its own colour in the classic app.
        static readonly NeoColor AccentColor = Tokens.Identity(MachineCategory.Distortion, NeoColor.FromRgb(0xFF, 0x8A, 0x3D));
        static readonly NeoColor WarnColor = NeoColor.FromRgb(0xE0, 0xA0, 0x40);
        static readonly NeoColor GoodColor = NeoColor.FromRgb(0x4C, 0xC9, 0x7A);

        protected override string Title => "Neo Amp";
        protected override NeoColor Accent => AccentColor;
        internal override ParamDef[] Table => Params.Table;

        internal override UIElement BuildBody(EditorContext ctx)
        {
            var machine = ctx.Machine?.ManagedMachine as NeoAmpMachine;
            // UX58: the controls that do nothing in the current setup (the Tube preamp on the Shaped one, the speaker and the microphones off a Physical cabinet,
            // the second microphone with one, the waves off a Wave cabinet) are Params.def `when` lines: they dim and say so in their tooltip (Applies when ...).
            ctx.UseRules(ParamRules.Applies, ParamRules.Label, ParamRules.When);

            var input = Layout.Row(
                Layout.Column(
                    new ParamChoice(ctx, P.InputCh, "Channel", 40),
                    Layout.Row(new ParamKnob(ctx, P.Trim), new ParamKnob(ctx, P.GateThresh)),
                    new ParamKnob(ctx, P.GateRelease)),
                Layout.Gap(4),
                new Meter("Input", () => machine?.Engine.InMeter.Peak ?? 0, Palette.DimText, 190));

            // The Mid knob belongs to the three-band stack; the two-knob stacks of some voicings on the Tube preamp (AMP2c) have none, so it dims there.
            var midKnob = new ParamKnob(ctx, P.Mid);

            // AMP2d: one engine with a switch per section. The preamp and the power amp are here, the cabinet's model with the cabinet.
            var voicing = new ParamDropdown(ctx, P.Voicing, width: 130);
            var amp = Layout.Column(
                Layout.Row(new ParamChoice(ctx, P.Preamp, "Preamp", 56), Layout.Gap(8), new ParamChoice(ctx, P.PowerAmp, "Power Amp", 66)),
                Layout.Row(voicing, Layout.Gap(10), new ParamChoice(ctx, P.Quality, "Quality", 34)),
                Layout.Row(new ParamKnob(ctx, P.Gain, diameter: 52), new ParamKnob(ctx, P.Bass), midKnob, new ParamKnob(ctx, P.Treble)),
                Layout.Row(new ParamKnob(ctx, P.Sag), new ParamKnob(ctx, P.Presence), new ParamKnob(ctx, P.Resonance), new ParamKnob(ctx, P.Master)));

            var picture = new CabinetPicture(ctx, machine);
            var cabDropdown = new ParamDropdown(ctx, P.Cabinet, width: 130);
            var cabinet = Layout.Column(
                Layout.Row(cabDropdown, Layout.Gap(10), new ParamChoice(ctx, P.CabModel, "Model", 74)),
                picture.View,
                Layout.Row(new ParamKnob(ctx, P.LowCut), new ParamKnob(ctx, P.HighCut)));

            // The Tube preamp (AMP2d): the voicing's own values when it is picked, then bent. Dimmed on the Shaped preamp.
            var tubeStages = new ParamChoice(ctx, P.TubeStages, "Stages", 34);
            var tubeTriode = new ParamDropdown(ctx, P.Triode, width: 120);
            var tubeBypass = new ParamChoice(ctx, P.CathodeBypass, "Cathode Bypass", 54);
            var tubeBright = new ParamChoice(ctx, P.TubeBright, "Bright", 52);
            var tubeKnobs = new UIElement[] { new ParamKnob(ctx, P.TubeBias), new ParamKnob(ctx, P.TubeSupply), new ParamKnob(ctx, P.Coupling), new ParamKnob(ctx, P.StageCut) };
            var tubeAll = new List<UIElement> { tubeStages, tubeTriode, tubeBypass, tubeBright };
            tubeAll.AddRange(tubeKnobs);
            var tube = Layout.Column(
                Layout.Row(tubeStages, Layout.Gap(10), tubeTriode),
                Layout.Row(tubeBypass, Layout.Gap(10), tubeBright),
                Layout.Row(tubeKnobs));
            var tubeSection = new Section("Tube Preamp", AccentColor, tube) { Stretch = true };

            // The speaker (AMP2d): the cabinet's own values when it is picked, then bent. Dimmed on the Designed cabinets.
            var spkSize = new ParamChoice(ctx, P.SpkSize, "Size", 40);
            var spkCount = new ParamChoice(ctx, P.SpkCount, "Speakers", 30);
            var spkBack = new ParamChoice(ctx, P.SpkBack, "Back", 54);
            var spkKnobs = new UIElement[] { new ParamKnob(ctx, P.BoxFreq), new ParamKnob(ctx, P.BoxQ), new ParamKnob(ctx, P.BrkAmount), new ParamKnob(ctx, P.BrkTone) };
            var spkAll = new List<UIElement> { spkSize, spkCount, spkBack };
            spkAll.AddRange(spkKnobs);
            var speaker = Layout.Column(
                Layout.Row(spkSize, Layout.Gap(10), spkCount),
                Layout.Row(spkBack),
                Layout.Row(spkKnobs));
            var speakerSection = new Section("Speaker", AccentColor, speaker) { Stretch = true };

            // The microphones (AMP2a, AMP2d, UX57): the Mics choice with the blend and Align, then one row per microphone under its caption (Mic 1, Mic 2) with the same
            // short labels. Position also works on the Designed cabinets (a tone shelf); the rest belongs to the Physical cabinet (dimmed for Designed, Off and a wave:
            // a recording has its microphone in it).
            UIElement RowCaption(string text) => new TextBlock
            {
                Text = text,
                Foreground = Theme.DimText,
                FontFamily = Theme.FontFamily,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Width = 44,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var mics = new ParamChoice(ctx, P.Mic2, "Mics", 30);
            var micBlend = new ParamKnob(ctx, P.MicBlend, "Blend");
            var mic2Align = new ParamChoice(ctx, P.Mic2Align, "Align", 54);
            var micType = new ParamDropdown(ctx, P.MicType, "Type", 130);
            var micPos = new ParamKnob(ctx, P.MicPos, "Position");
            var micDist = new ParamKnob(ctx, P.MicDist, "Distance");
            var micAngle = new ParamKnob(ctx, P.MicAngle, "Angle");
            var mic2Type = new ParamDropdown(ctx, P.Mic2Type, "Type", 130);
            var mic2Pos = new ParamKnob(ctx, P.Mic2Pos, "Position");
            var mic2Dist = new ParamKnob(ctx, P.Mic2Dist, "Distance");
            var mic2Angle = new ParamKnob(ctx, P.Mic2Angle, "Angle");
            var mic2Rest = new UIElement[] { mic2Type, mic2Pos, mic2Dist, mic2Angle, micBlend, mic2Align };
            var microphones = Layout.Column(
                Layout.Row(Layout.Gap(44), mics, Layout.Gap(14), micBlend, Layout.Gap(8), mic2Align),
                Layout.Row(RowCaption("Mic 1"), micType, micPos, micDist, micAngle),
                Layout.Row(RowCaption("Mic 2"), mic2Type, mic2Pos, mic2Dist, mic2Angle));
            var micSection = new Section("Microphones", AccentColor, microphones) { Stretch = true };

            var wave1 = WaveSlotPicker.CreateWithLoad(ctx, P.CabWave, out _, "Wave", 116, 54);
            var wave2 = WaveSlotPicker.CreateWithLoad(ctx, P.Wave2, out _, "Wave 2", 116, 54);
            var waveBlend = new ParamKnob(ctx, P.WaveBlend);
            var wavesSection = new Section("Waves", AccentColor, Layout.Column(wave1, Layout.Gap(1, 2), wave2, Layout.Gap(1, 2), waveBlend));

            // Dim only (the kit's rule): the control keeps its pointer and its tooltip, and its text stays at 3:1 in both themes (Tokens.DimmedOpacity).
            void Dim(UIElement e, bool on) => AppliesDim.Apply(e, on);
            void ShowMics()
            {
                bool tubePre = ctx.Raw(P.Preamp) == 1;
                Dim(midKnob, !tubePre || CircuitVoicing.All[Math.Clamp(ctx.Raw(P.Voicing), 0, CircuitVoicing.All.Length - 1)].Stack.HasMid);
                int cab = ctx.Raw(P.Cabinet);
                bool builtIn = cab >= AmpCabs.FirstBuiltIn && cab <= AmpCabs.LastBuiltIn;
                bool physical = ctx.Raw(P.CabModel) == 1;
                bool circuitMic = physical && builtIn;
                Dim(micPos, builtIn || (!physical && cab == AmpCabs.WaveCab));   // the Designed shelf also shapes a wave
                AppliesDim.ApplyInactive(speakerSection.ContentControl, physical && builtIn);
                AppliesDim.ApplyInactive(wavesSection.ContentControl, cab == AmpCabs.WaveCab);
            }

            // A pick is the user's: picking a voicing sets the Tube preamp's parameters to its own values, picking a cabinet sets the speaker's. A preset or an automation
            // that moves the same parameter does not (a preset stores its own values), and a switch to the Tube preamp or the Physical cabinet over parameters nobody ever
            // touched (the defaults) shows the picked voicing's and cabinet's own values.
            int lastVoicing = ctx.Raw(P.Voicing), lastCabinet = ctx.Raw(P.Cabinet), lastPre = ctx.Raw(P.Preamp), lastModel = ctx.Raw(P.CabModel);
            bool inChange = false;
            bool AtDefaults(params int[] ps) { foreach (int p in ps) if (ctx.Raw(p) != Params.Table[p].Default) return false; return true; }
            void Follow()
            {
                if (inChange) return;
                inChange = true;
                try
                {
                    int vc = ctx.Raw(P.Voicing), cb = ctx.Raw(P.Cabinet), pre = ctx.Raw(P.Preamp), model = ctx.Raw(P.CabModel);
                    if (vc != lastVoicing && voicing.Menu != null) TubeOwn.Apply(vc, (p, x) => ctx.Set(p, x));
                    if (cb != lastCabinet && cabDropdown.Menu != null) SpeakerOwn.Apply(cb, (p, x) => ctx.Set(p, x));
                    if (pre == 1 && lastPre == 0 && AtDefaults(P.TubeStages, P.TubeBias, P.TubeSupply, P.Coupling, P.StageCut, P.CathodeBypass, P.TubeBright, P.Triode)) TubeOwn.Apply(vc, (p, x) => ctx.Set(p, x));
                    if (model == 1 && lastModel == 0 && AtDefaults(P.SpkSize, P.SpkCount, P.SpkBack, P.BoxFreq, P.BoxQ, P.BrkAmount, P.BrkTone)) SpeakerOwn.Apply(cb, (p, x) => ctx.Set(p, x));
                    lastVoicing = vc; lastCabinet = cb; lastPre = pre; lastModel = model;
                }
                finally { inChange = false; }
            }
            ctx.Changed += () => { Follow(); ShowMics(); };
            ShowMics();

            var tunerView = new GraphView(210, 150, (g, r) => DrawTuner(g, r, ctx, machine), animate: true);
            ctx.Changed += tunerView.InvalidateVisual;
            var tuner = Layout.Column(
                Layout.Row(new ParamChoice(ctx, P.Tuner, "Tuner", 60), Layout.Gap(8), new ParamKnob(ctx, P.Reference)),
                tunerView);

            // The Output section every effect shows (UX6, machines.md "Mix and Amount"): Amount, Mix, Output, the level meter at its right edge.
            var output = OutputSection.Create(ctx, meters: new Avalonia.Controls.Control[] { new Meter("Output", () => machine?.Engine.OutMeter.Peak ?? 0, AccentColor, 190) });

            // Rows of panels as one block (Layout.Rows): every row ends at the widest row's edge, the last panel of a row takes what is left.
            return Layout.Rows(
                Layout.Row(
                    new Section("Input", AccentColor, input),
                    new Section("Amp", AccentColor, amp),
                    new Section("Cabinet", AccentColor, cabinet),
                    new Section("Tuner", AccentColor, tuner),
                    output),
                Layout.Row(tubeSection, speakerSection, micSection, wavesSection));
        }

        // ---- the tuner

        /// <summary>The note, its cents and a needle: the scale runs from −50 to +50 cents, green within 5 cents of the note.</summary>
        static void DrawTuner(INeoCanvas g, NeoRect r, EditorContext ctx, NeoAmpMachine machine)
        {
            bool on = ctx.Value(P.Tuner) > 0;
            var reading = machine?.Engine.Tuner ?? default;
            bool valid = on && reading.Valid;
            double ref0 = 415 + ctx.Raw(P.Reference);
            var plot = new NeoRect(r.X + 10, r.Y + 78, r.Width - 20, 42);
            double X(double cents) => plot.Left + (Math.Clamp(cents, -50, 50) + 50) / 100.0 * plot.Width;
            // The scale: ticks every 10 cents, the centre and the in-tune zone.
            g.Rect(new NeoRect(X(-5), plot.Top, X(5) - X(-5), plot.Height - 12), new NeoFill(GoodColor.WithAlpha(0x30), default, false), NeoStroke.None);
            var grid = new NeoStroke(Palette.Grid, 1, false);
            for (int c = -50; c <= 50; c += 10)
            {
                double len = c == 0 ? plot.Height - 12 : (c % 50 == 0 ? 20 : 12);
                g.Line(X(c), plot.Top, X(c), plot.Top + len, c == 0 ? new NeoStroke(Palette.DimText, 1.5) : grid);
                if (c % 50 == 0 || c == 0) g.Text(c == 0 ? "0" : ValueFormat.Number(c, 0, signed: true), X(c), plot.Bottom - 11, 9, Palette.DimText, align: NeoAlign.Center);
            }
            if (!on)
            {
                g.Text("Tuner off", r.X + r.Width / 2, r.Y + 30, 14, Palette.DimText, align: NeoAlign.Center);
                g.Text("Switch it on to mute the output", r.X + r.Width / 2, r.Y + 52, 9, Palette.DimText, align: NeoAlign.Center, maxWidth: r.Width - 12);
                g.Text("and read the pitch", r.X + r.Width / 2, r.Y + 64, 9, Palette.DimText, align: NeoAlign.Center, maxWidth: r.Width - 12);
                g.Text("A4 = " + ValueFormat.Hz(ref0, 0), r.X + r.Width / 2, r.Bottom - 16, 10, Palette.DimText, align: NeoAlign.Center);
                return;
            }
            if (!valid)
            {
                g.Text("-", r.X + r.Width / 2, r.Y + 14, 40, Palette.DimText, align: NeoAlign.Center);
                g.Text("Play a note", r.X + r.Width / 2, r.Y + 62, 10, Palette.DimText, align: NeoAlign.Center);
                g.Text("A4 = " + ValueFormat.Hz(ref0, 0), r.X + r.Width / 2, r.Bottom - 16, 10, Palette.DimText, align: NeoAlign.Center);
                return;
            }
            bool inTune = Math.Abs(reading.Cents) <= 5;
            var colour = inTune ? GoodColor : Math.Abs(reading.Cents) <= 20 ? AccentColor : WarnColor;
            g.Text(reading.NoteName, r.X + r.Width / 2, r.Y + 8, 40, colour, bold: true, align: NeoAlign.Center);
            g.Text(ValueFormat.Join(ValueFormat.Number(reading.Cents, 0, signed: true), "cents") + "    " + ValueFormat.Hz(reading.Hz, 1), r.X + r.Width / 2, r.Y + 58, 11, Palette.Text, align: NeoAlign.Center);
            // The needle.
            double nx = X(reading.Cents);
            g.Line(nx, plot.Top - 2, nx, plot.Bottom - 12, new NeoStroke(colour, 3));
            g.Ellipse(new NeoPoint(nx, plot.Top - 2), 3.5, 3.5, new NeoFill(colour, default, false), NeoStroke.None);
            g.Text(reading.Cents < -5 ? "flat" : reading.Cents > 5 ? "sharp" : "in tune", r.X + r.Width / 2, r.Bottom - 16, 10, colour, align: NeoAlign.Center);
            g.Text("A4 = " + ValueFormat.Hz(ref0, 0), r.X + 8, r.Bottom - 16, 9, Palette.DimText);
        }

        // ---- the cabinet

        /// <summary>
        /// The cabinet's response (dB over frequency, 40 Hz to 16 kHz): the impulse response that plays, with the mic position's shelf and the two cuts
        /// on top of it as the signal gets them. The response is read from the impulse response once per cabinet.
        /// </summary>
        sealed class CabinetPicture
        {
            const int Points = 120;
            readonly EditorContext ctx;
            readonly NeoAmpMachine machine;
            CabBuilt shown;
            readonly double[] curve = new double[Points];
            public GraphView View { get; }

            public CabinetPicture(EditorContext ctx, NeoAmpMachine machine)
            {
                this.ctx = ctx;
                this.machine = machine;
                View = new GraphView(260, 130, Draw, animate: true);
                ctx.Changed += View.InvalidateVisual;
            }

            static double Hz(int i) => 40.0 * Math.Pow(400.0, i / (double)(Points - 1));

            void Measure(CabBuilt built)
            {
                shown = built;
                var ir = built?.Ir;
                if (ir == null) { Array.Clear(curve, 0, curve.Length); return; }
                double rate = built.Rate;
                int n = ir.Length;
                for (int i = 0; i < Points; i++)
                {
                    double w = 2 * Math.PI * Hz(i) / rate, re = 0, im = 0;
                    // A recurrence for the cosine and sine (no libm per sample).
                    double c = PortableMath.Cos(w), s = PortableMath.Sin(w), cr = 1, ci = 0;
                    for (int k = 0; k < n; k++)
                    {
                        re += ir[k] * cr; im -= ir[k] * ci;
                        double t = cr * c - ci * s; ci = cr * s + ci * c; cr = t;
                    }
                    curve[i] = 20 * Math.Log10(Math.Sqrt(re * re + im * im) + 1e-9);
                }
            }

            void Draw(INeoCanvas g, NeoRect r)
            {
                var built = machine?.Engine.CurrentCab;
                var status = machine?.Engine.Status ?? AmpCabStatus.Preparing;
                if (!ReferenceEquals(built, shown)) Measure(built);
                bool classic = built == null || built.Key.Engine == 0;
                string note = AmpCabs.WaveNote(status, machine?.Engine.MissingWaves ?? 0, ctx.Raw(P.CabWave) + 1, ctx.Raw(P.Wave2));
                if (note == null && !classic && ctx.Raw(P.Cabinet) == AmpCabs.WaveCab) note = "A wave is a recording: its microphone is in it";
                // A long note ("Waves 5 and 6 are not in the song: the closed 4x12 plays") is two lines, cut after the colon, never cut off.
                string note2 = null;
                if (note != null && note.Length > 38 && note.IndexOf(": ", StringComparison.Ordinal) is int colon and > 0) { note2 = note.Substring(colon + 2); note = note.Substring(0, colon + 1); }
                var plot = new NeoRect(r.X + 8, r.Y + 10, r.Width - 16, r.Height - (note2 != null ? 40 : 28));
                double X(double hz) => plot.Left + Math.Log(hz / 40.0) / Math.Log(400.0) * plot.Width;
                double Y(double db) => plot.Top + (12 - Math.Clamp(db, -30, 12)) / 42.0 * plot.Height;
                var grid = new NeoStroke(Palette.Grid, 1, false);
                for (int d = 0; d >= -30; d -= 10) g.Line(plot.Left, Y(d), plot.Right, Y(d), grid);
                foreach (double f in new[] { 100.0, 1000.0, 10000.0 }) g.Line(X(f), plot.Top, X(f), plot.Bottom, grid);
                // Mic position and cuts, as the signal gets them (the same shapes the engine uses). On Circuit the microphones are in the
                // response itself: only the cuts are drawn on top.
                double pos = ctx.Value(P.MicPos) / 100.0;
                bool lowOn = ctx.Raw(P.LowCut) > Params.Table[P.LowCut].Min, highOn = ctx.Raw(P.HighCut) < Params.Table[P.HighCut].Max;
                double low = ctx.Value(P.LowCut), high = ctx.Value(P.HighCut);
                bool cabOn = built != null;
                var path = new NeoPath();
                for (int i = 0; i < Points; i++)
                {
                    double hz = Hz(i);
                    double db = cabOn ? curve[i] : 0.0;
                    if (cabOn && classic)
                    {
                        double shelfDb = 2.5 - 11.0 * pos;
                        double s = 1.0 / (1.0 + Math.Pow(2800.0 / hz, 2.0 * 1.0));
                        db += shelfDb * s;
                        double lpHz = Math.Min(16000, 20000) * (1.0 - 0.45 * pos);
                        db -= 10 * Math.Log10(1 + Math.Pow(hz / lpHz, 4));
                    }
                    if (lowOn) db -= 10 * Math.Log10(1 + Math.Pow(low / hz, 4));
                    if (highOn) db -= 10 * Math.Log10(1 + Math.Pow(hz / high, 4));
                    if (i == 0) path.MoveTo(X(hz), Y(db)); else path.LineTo(X(hz), Y(db));
                }
                g.Path(path, NeoFill.None, new NeoStroke(AccentColor, 2));
                bool warn = status == AmpCabStatus.WaveMissing;
                if (note2 != null)
                {
                    g.Text(note, r.X + 8, r.Bottom - 27, 10, warn ? WarnColor : Palette.DimText, maxWidth: r.Width - 12);
                    g.Text(note2, r.X + 8, r.Bottom - 15, 10, warn ? WarnColor : Palette.DimText, maxWidth: r.Width - 12);
                }
                else if (note != null) g.Text(note, r.X + 8, r.Bottom - 15, 10, warn ? WarnColor : Palette.DimText, maxWidth: r.Width - 12);
                else g.Text("40 Hz", plot.Left, r.Bottom - 15, 9, Palette.DimText);
                if (note == null) g.Text("16 kHz", plot.Right, r.Bottom - 15, 9, Palette.DimText, align: NeoAlign.Right);
            }
        }
    }
}
