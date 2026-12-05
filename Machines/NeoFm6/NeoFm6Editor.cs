#nullable disable
// Neo FM6's editor (docs/specs/machines.md §5): the algorithm as a live diagram (operators light
// up with their level), pitch envelope, LFO, voice, output and the six-operator FM bank on top; the six
// operators below, each with its frequency, level, envelope and keyboard scaling. WPF lays the
// editor out; the graphs draw on the kit's canvas (INeoCanvas), the algorithm with the kit's
// OperatorDiagram.

using System;
using System.Globalization;
using System.Linq;
#if !AVALONIA   // the studio's flavour takes these names from its kit (NeoBuzz.Editor.Avalonia/WpfNames.cs)
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
#endif
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.Fm6
{
    internal sealed class NeoFm6Editor : NeoEditor
    {
        // Fork (ux-overhaul.md P2a): the Synth identity in the studio, its own colour in the classic app.
        static readonly NeoColor AccentColor = Tokens.Identity(MachineCategory.Synth, NeoColor.FromRgb(0xFF, 0xC4, 0x3D));
        const double D = 34, Small = 24, SmallWidth = 46;

        protected override string Title => "Neo FM6";
        protected override NeoColor Accent => AccentColor;
        internal override ParamDef[] Table => Params.Table;

        internal override UIElement BuildBody(EditorContext ctx)
        {
            // Params.def's `label` lines (UX13): the full name a control wears in its panel ("Rate 1" in Pitch envelope), the name staying for automation.
            ctx.UseRules(ParamRules.Applies, ParamRules.Label, ParamRules.When);
            var machine = ctx.Machine?.ManagedMachine as NeoFm6Machine;
            Section S(string title, UIElement content) => new Section(title, AccentColor, content);

            // Algorithm.
            var algorithm = S("Algorithm", Layout.Column(
                new AlgorithmView(ctx, machine, 214, 132) { Stretch = true },
                Layout.Row(new ParamKnob(ctx, P.Algorithm, diameter: D), new ParamKnob(ctx, P.Feedback, diameter: D),
                           Layout.Gap(4), new ParamChoice(ctx, P.OscSync, cellWidth: 34))));

            // Pitch envelope.
            var pegLevels = Compact(ctx, 4, P.PegL1, P.PegL2, P.PegL3, P.PegL4);
            foreach (ParamKnob k in pegLevels.Children) Real(ctx, k, k.ParamIndex, Semitones);   // D9: a pitch level reads in semitones, its 0 to 99 step in the tooltip
            var peg = S("Pitch envelope", Layout.Column(
                EnvelopeView(ctx, P.PegR1, P.PegL1, 4 * 54, 52, true),
                Compact(ctx, 4, P.PegR1, P.PegR2, P.PegR3, P.PegR4),
                pegLevels));

            // LFO and controllers.
            // SYN1c: the speed is the tempo-time control (Free: the 0 to 99 speed, Sync: 8 bars to 1/64 with a Feel), beside the other four.
            var speed = ParamTempoTime.Create(ctx, new TempoTimeSpec { Division = P.LfoTime, Feel = P.LfoFeel, Rate = P.LfoSpeed, Hz = true, RateLabel = ctx.LabelOf(P.LfoSpeed), KnobDiameter = D });
            Real(ctx, speed.Knob, P.LfoSpeed, LfoHz, () => speed.Controller.IsFree);   // D9: "5.8 Hz", the step in the tooltip
            var lfoKnobs = Compact(ctx, 4, P.LfoDelay, P.PitchSens, P.LfoPmd, P.LfoAmd);
            Real(ctx, (ParamKnob)lfoKnobs.Children[0], P.LfoDelay, LfoDelay);
            // UX59: the speed (with its Free | Sync line) stands on the knobs' grid: its knob is centred over the second column of the
            // four-column rows under it (a knob cell is 64 wide), instead of beside a 2 by 2 block that fits no column.
            speed.HorizontalAlignment = HorizontalAlignment.Left;
            speed.Margin = new Thickness(Math.Max(0, 96 - speed.Width / 2), 0, 0, 0);
            var lfo = S("LFO", Layout.Column(
                Layout.Row(new ParamDropdown(ctx, P.LfoWave, width: 96), Layout.Gap(6), new ParamChoice(ctx, P.LfoSync, cellWidth: 34)),
                speed,
                lfoKnobs,
                Compact(ctx, 4, P.WheelPitch, P.WheelAmp, P.AtPitch, P.AtAmp)));

            var voice = S("Voice", Layout.Column(
                new ParamChoice(ctx, P.VoiceMode, cellWidth: 52),
                new ParamChoice(ctx, P.GlideMode, cellWidth: 52),
                Compact(ctx, 4, P.Polyphony, P.Unison, P.UniDetune, P.UniSpread, P.Glide, P.BendRange, P.Transpose)));

            var meter = new Meter("Output", () => machine?.Engine.OutMeter.Peak ?? 0, AccentColor, 118);
            var output = OutputSection.Create(ctx, extra: new UIElement[]
            {
                Layout.Column(
                    new ParamChoice(ctx, P.EngineMode, cellWidth: 56),
                    Layout.Row(new ParamKnob(ctx, P.Tone, diameter: D), new ParamKnob(ctx, P.Volume, diameter: D))),
            }, meters: new UIElement[] { meter });

            var bank = S("six-operator FM voices", BankPanel(ctx, machine));

            var ops = new UIElement[6];
            for (int op = 0; op < 6; op++) ops[op] = Operator(ctx, machine, op);

            // ux-overhaul.md P5a: the six operators are an overview (one tile each: role, frequency, level now) with one operator open
            // below it. UX27 (B-013): the tiles and the open operator take the width of the row above them (Layout.Rows).
            var overview = new OperatorOverview(ctx, machine);
            for (int op = 0; op < 6; op++) ops[op].IsVisible = op == overview.Selected;
            overview.SelectedChanged += op =>
            {
                for (int i = 0; i < ops.Length; i++) ops[i].IsVisible = i == op;
            };
            var tiles = new InteractiveGraph(OperatorOverview.MinTileWidth * 6, OperatorOverview.TileHeight,
                (g, r) => overview.Draw(g, r, AccentColor), overview, animate: true)
            {
                Stretch = true,
                ToolTip = "The six operators: click one (or use the arrow keys, or 1 to 6) to open it below. A tile shows its role in the algorithm, its frequency and its level now.",
            };
            Avalonia.Automation.AutomationProperties.SetName(tiles, "Operator overview");
            overview.SelectedChanged += _ => tiles.InvalidateVisual();
            ctx.Changed += tiles.InvalidateVisual;
            // The six operators share one place; the hidden ones take no room, so the open one is as wide as the row.
            return Layout.Rows(
                // The bank panel stands under Output (which is short): the row stays within a 1440 pt screen with the full labels.
                Layout.Row(algorithm, peg, lfo, voice, Layout.Column(output, bank)),
                S("Operators", tiles),
                Layout.Column(ops));
        }

        /// <summary>
        /// The operator overview (P5a): six tiles. Each names its operator and its role in the algorithm now (carrier or modulator),
        /// gives its frequency and shows its level now, dimmed while the operator is off. One tile is open (outlined); a click, the
        /// arrow keys, Home, End or the digits 1 to 6 choose it. It reads the engine's operator levels on the UI thread, as the
        /// operator's own meter does.
        /// </summary>
        sealed class OperatorOverview : IGraphInputPlus
        {
            /// <summary>The least a tile is wide (its text fits); the tiles share the width they are given.</summary>
            public const double MinTileWidth = 150, TileHeight = 64;
            readonly EditorContext ctx;
            readonly NeoFm6Machine machine;
            int hover = -1;
            double tileWidth = 196;   // a sixth of the width drawn last (the pointer asks after a draw)

            public OperatorOverview(EditorContext ctx, NeoFm6Machine machine)
            {
                this.ctx = ctx;
                this.machine = machine;
            }

            public int Selected { get; private set; }
            public event Action<int> SelectedChanged;
            public bool Capturing => false;
            public bool WantsText => false;

            public void Select(int op)
            {
                op = Math.Clamp(op, 0, 5);
                if (op == Selected) return;
                Selected = op;
                SelectedChanged?.Invoke(op);
            }

            public NeoRect Tile(int op) => new NeoRect(op * tileWidth + 2, 1, tileWidth - 4, TileHeight - 2);

            public void Draw(INeoCanvas c, NeoRect r, NeoColor accent)
            {
                tileWidth = Math.Max(MinTileWidth, r.Width / 6);
                var alg = Algorithms.Get(ctx.Raw(P.Algorithm) + 1);
                for (int op = 0; op < 6; op++)
                {
                    var t = Tile(op);
                    bool on = ctx.Raw(Op(op, P.O1On)) != 0;
                    var dim = on ? Palette.Text : Palette.DimText;
                    c.Rect(t, Palette.Panel, new NeoStroke(op == Selected ? accent : op == hover ? Palette.DimText : Palette.PanelEdge, op == Selected ? 2 : 1), 5);
                    c.Text("Operator " + (op + 1), t.X + 8, t.Y + 6, 12, dim, bold: true);
                    c.Text(on ? (alg.IsCarrier(op) ? "Carrier" : "Modulator") : "Off", t.Right - 74, t.Y + 7, 11, Palette.DimText);
                    c.Text(FmText.Frequency(ctx.Raw(Op(op, P.O1Mode)) == 1, ctx.Raw(Op(op, P.O1Coarse)), ctx.Raw(Op(op, P.O1Fine)), ctx.Raw(Op(op, P.O1Detune))),
                        t.X + 8, t.Y + 24, 13, on ? accent : Palette.DimText, bold: true, maxWidth: t.Width - 16);
                    // The level now, over the operator's set level (a thin track).
                    var track = new NeoRect(t.X + 8, t.Bottom - 12, t.Width - 16, 5);
                    c.Rect(track, Palette.Track, NeoStroke.None, 2);
                    float g = on ? machine?.Engine.OpLevel(op) ?? 0 : 0;
                    double db = DspMath.GainToDb(Math.Max(1e-9f, g / 2f));
                    double w = Math.Clamp((db + 60) / 60, 0, 1) * track.Width;
                    if (w > 0.5) c.Rect(new NeoRect(track.X, track.Y, w, track.Height), accent, NeoStroke.None, 2);
                }
            }

            public bool Down(double x, double y, int clicks, bool fine)
            {
                int op = (int)(x / tileWidth);
                if (x < 0 || y < 0 || op > 5) return false;
                Select(op);
                return true;
            }

            public bool Move(double x, double y, bool fine)
            {
                int op = x < 0 || y < 0 || y >= TileHeight ? -1 : Math.Min(5, (int)(x / tileWidth));
                if (op == hover) return false;
                hover = op;
                return true;
            }

            public bool Up() => false;

            public bool Wheel(double x, double y, int delta, bool fine) => false;

            public bool Leave()
            {
                if (hover < 0) return false;
                hover = -1;
                return true;
            }

            public bool RightDown(double x, double y) => false;

            public bool Text(string text) => false;

            public bool Key(string key, bool ctrl, bool shift)
            {
                switch (key)
                {
                    case "Left": case "Up": Select(Selected - 1); return true;
                    case "Right": case "Down": Select(Selected + 1); return true;
                    case "Home": Select(0); return true;
                    case "End": Select(5); return true;
                }
                if (key.Length == 2 && key[0] == 'D' && key[1] >= '1' && key[1] <= '6') { Select(key[1] - '1'); return true; }
                if (key.Length == 7 && key.StartsWith("NumPad") && key[6] >= '1' && key[6] <= '6') { Select(key[6] - '1'); return true; }
                return false;
            }
        }

        /// <summary>The widest a small knob's label goes on a line (a knob cell is 64 wide); a longer one takes a second line.</summary>
        const double LabelMax = 56;

        /// <summary>A small knob: its label wraps at <see cref="LabelMax"/> and it stands at the top of its cell, whatever its neighbours' labels take.</summary>
        static ParamKnob SmallKnob(EditorContext ctx, int index, string label, double diameter = Small)
            => new ParamKnob(ctx, index, label, diameter) { MaxLabelWidth = LabelMax, VerticalAlignment = VerticalAlignment.Top };

        /// <summary>Small knobs, <paramref name="columns"/> to a row, each with the label Params.def gives it.</summary>
        static UniformGrid Compact(EditorContext ctx, int columns, params int[] parameters)
        {
            var g = new UniformGrid { Columns = columns, HorizontalAlignment = HorizontalAlignment.Left };
            foreach (int index in parameters) g.Children.Add(SmallKnob(ctx, index, null));
            return g;
        }

        /// <summary>Small knobs in one row that spans its column (equal cells), under a picture that does the same: (parameter, label) pairs, or a knob already made.</summary>
        static UniformGrid Spread(EditorContext ctx, params object[] items)
        {
            var g = new UniformGrid { HorizontalAlignment = HorizontalAlignment.Stretch };
            for (int i = 0; i < items.Length;)
            {
                if (items[i] is UIElement made) { g.Children.Add(made); i++; }
                else { g.Children.Add(SmallKnob(ctx, (int)items[i], (string)items[i + 1])); i += 2; }
            }
            g.Columns = g.Children.Count;
            return g;
        }

        // ---- D9: a value that has a real unit reads in it ("5.8 Hz"); the 0 to 99 step goes in the tooltip.

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        static string LfoHz(int raw)
        {
            double hz = SixOp.LfoHz(raw);
            return hz.ToString(hz < 1 ? "F2" : "F1", Inv) + " Hz";
        }

        static string LfoDelay(int raw)
        {
            if (raw == 0) return "none";
            var (wait, fade) = SixOp.LfoDelay(raw);
            return (wait + fade).ToString("F2", Inv) + " s";
        }

        static readonly string[] CurveNames = { "\u2212Lin", "\u2212Exp", "+Exp", "+Lin" };

        static string Curve(int raw) => CurveNames[Math.Clamp(raw, 0, 3)];

        static string Semitones(int raw)
        {
            double st = SixOp.PitchLevelOctaves(raw) * 12;
            return (Math.Abs(st) < 0.05 ? "0" : (st > 0 ? "+" : "\u2212") + Math.Abs(st).ToString("F1", Inv)) + " st";
        }

        /// <summary>
        /// Makes <paramref name="knob"/> read <paramref name="text"/> of its parameter's value in place of the table's "5.8 Hz · 35", and its tooltip
        /// say the step (the 0 to 99 the machine stores, and the sound's patches quote). The table's own text stays for the Device panel and the agent.
        /// <paramref name="active"/>: false while the knob shows something else (the speed knob in Sync shows a division).
        /// </summary>
        static void Real(EditorContext ctx, Knob knob, int index, Func<int, string> text, Func<bool> active = null, bool step = true)
        {
            var def = ctx.Table[index];
            void Show()
            {
                if (active != null && !active()) return;
                int raw = ctx.Raw(index);
                string shown = ValueFormat.Normalize(text(raw));
                if (knob.ValueText == shown) return;
                knob.ValueText = shown;
                if (step) knob.ToolTip = $"{def.Description}\nStep {raw} of {def.Min}\u2013{def.Max}.";
                knob.Refresh();
            }
            Show();
            ctx.Changed += Show;   // after the knob's own binding has shown the table's text
            // A knob that restores its own text on its own clock (the speed knob when the song's tempo moves) gets ours back.
            if (active != null) Poll.Every(knob, 0.25, Show);
        }

        /// <summary>Children side by side; the width a row has beyond what they need is shared between them equally.</summary>
        sealed class ShareRow : Avalonia.Controls.Panel
        {
            /// <summary>A child marked with this Tag keeps its own width (a gap, a thin meter); the others share what is left.</summary>
            public const string Fixed = "fixed";

            protected override Avalonia.Size MeasureOverride(Avalonia.Size availableSize)
            {
                double w = 0, h = 0;
                foreach (var c in Children)
                {
                    if (!c.IsVisible) continue;
                    c.Measure(Avalonia.Size.Infinity);
                    w += c.DesiredSize.Width;
                    h = Math.Max(h, c.DesiredSize.Height);
                }
                return new Avalonia.Size(w, h);
            }

            protected override Avalonia.Size ArrangeOverride(Avalonia.Size finalSize)
            {
                var kids = Children.Where(c => c.IsVisible).ToList();
                double slack = Math.Max(0, finalSize.Width - kids.Sum(c => c.DesiredSize.Width)), x = 0;
                int share = Math.Max(1, kids.Count(c => c.Tag as string != Fixed));
                foreach (var c in kids)
                {
                    double w = c.DesiredSize.Width + (c.Tag as string == Fixed ? 0 : slack / share);
                    c.Arrange(new Avalonia.Rect(x, 0, w, Math.Max(finalSize.Height, c.DesiredSize.Height)));
                    x += w;
                }
                return finalSize;
            }
        }

        /// <summary>Stands a control at the top of the row it is in (a row of mixed heights would centre the short ones).</summary>
        static C Fix<C>(C control) where C : UIElement
        {
            control.Tag = ShareRow.Fixed;
            return control;
        }

        static C Top<C>(C control) where C : UIElement
        {
            control.VerticalAlignment = VerticalAlignment.Top;
            return control;
        }

        static int Op(int op, int op1Param) => FmEngine.OpParam(op, op1Param - P.O1On);

        UIElement Operator(EditorContext ctx, NeoFm6Machine machine, int op)
        {
            var freq = new TextBlock
            {
                Foreground = Theme.Brush(AccentColor),
                FontFamily = Theme.FontFamily,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Width = 76,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 22, 0, 0),   // on the buttons' line
                ToolTip = "Frequency: a ratio to the note, or fixed in Hz",
            };
            void ShowFreq() => freq.Text = FmText.Frequency(ctx.Raw(Op(op, P.O1Mode)) == 1, ctx.Raw(Op(op, P.O1Coarse)), ctx.Raw(Op(op, P.O1Fine)), ctx.Raw(Op(op, P.O1Detune)));
            ShowFreq();
            ctx.Changed += ShowFreq;

            var activity = new GraphView(10, 40, (c, r) =>
            {
                float g = machine?.Engine.OpLevel(op) ?? 0;
                double db = DspMath.GainToDb(Math.Max(1e-9f, g / 2f));
                double h = Math.Clamp((db + 60) / 60, 0, 1) * (r.Height - 4);
                if (h > 0.5) c.Rect(new NeoRect(r.X + 2, r.Bottom - 2 - h, r.Width - 4, h), AccentColor, NeoStroke.None);
            }, animate: true) { ToolTip = "Operator level now", VerticalAlignment = VerticalAlignment.Top };

            // One row: what the operator is (on, mode, wave, frequency) and how it is tuned; every control at the top of the row.
            var coarse = Top(new ParamKnob(ctx, Op(op, P.O1Coarse), "Coarse", 28));
            var fine = Top(new ParamKnob(ctx, Op(op, P.O1Fine), "Fine", 28));
            bool Fixed() => ctx.Raw(Op(op, P.O1Mode)) == 1;
            // D9: the frequency's parts read as they sound (a ratio, Hz in Fixed mode), the 0 to 99 step in the tooltip.
            Real(ctx, coarse, Op(op, P.O1Coarse), raw => Fixed() ? FmText.Frequency(true, raw, 0, 7) : raw == 0 ? "×0.5" : "×" + raw);
            Real(ctx, fine, Op(op, P.O1Fine), raw => Fixed() ? "×" + SixOp.FixedHz(0, raw).ToString("F2", Inv) : raw == 0 ? "0%" : "+" + raw + "%");
            // UX59: the row spans the panel (the width beyond what the controls need is shared between them); the thin level meter keeps
            // its width and stands at the right edge.
            var controls = new ShareRow
            {
                Children =
                {
                    Fix(Top(new ParamChoice(ctx, Op(op, P.O1On), "On", 30))),
                    Fix(Layout.Gap(6)),
                    Fix(Top(new ParamChoice(ctx, Op(op, P.O1Mode), "Mode", 44))),
                    Fix(Layout.Gap(6)),
                    Fix(Top(new ParamDropdown(ctx, Op(op, P.O1Wave), "Wave", 84))),
                    freq,
                    Fix(Layout.Gap(10)),
                    Top(new ParamKnob(ctx, Op(op, P.O1Level), "Level", 40) { MaxLabelWidth = LabelMax }),
                    coarse,
                    fine,
                    Top(new ParamKnob(ctx, Op(op, P.O1Detune), "Detune", 28) { MaxLabelWidth = LabelMax }),
                    Top(new ParamKnob(ctx, Op(op, P.O1VelSens), "Velocity sensitivity", 28) { MaxLabelWidth = LabelMax }),
                    Top(new ParamKnob(ctx, Op(op, P.O1AmpSens), "Amp sensitivity", 28) { MaxLabelWidth = LabelMax }),
                    Fix(Layout.Gap(4)),
                    Fix(activity),
                },
            };

            // The two pictures side by side, each over its knobs in one row; they share the width the panel has.
            var envelope = Layout.Column(
                EnvelopeView(ctx, Op(op, P.O1R1), Op(op, P.O1L1), 4 * SmallWidth, 64, false),
                Spread(ctx, Op(op, P.O1R1), "Rate 1", Op(op, P.O1R2), "Rate 2", Op(op, P.O1R3), "Rate 3", Op(op, P.O1R4), "Rate 4",
                            Op(op, P.O1L1), "Level 1", Op(op, P.O1L2), "Level 2", Op(op, P.O1L3), "Level 3", Op(op, P.O1L4), "Level 4"));

            var breakPoint = SmallKnob(ctx, Op(op, P.O1Break), "Break point");
            Real(ctx, breakPoint, Op(op, P.O1Break), raw => FmText.Note(raw + 21));
            // UX59: the curve names read with the true minus ("−Lin"); the table's names (Params.def) keep the hyphen the saved data and the agent use.
            var leftCurve = SmallKnob(ctx, Op(op, P.O1LCurve), "Left curve");
            var rightCurve = SmallKnob(ctx, Op(op, P.O1RCurve), "Right curve");
            Real(ctx, leftCurve, Op(op, P.O1LCurve), Curve, step: false);
            Real(ctx, rightCurve, Op(op, P.O1RCurve), Curve, step: false);
            var scaling = Layout.Column(
                ScalingView(ctx, op, 3 * SmallWidth, 64),
                Spread(ctx, breakPoint, Op(op, P.O1LDepth), "Left depth", Op(op, P.O1RDepth), "Right depth",
                            Op(op, P.O1RateSc), "Rate scaling", leftCurve, rightCurve));
            scaling.Margin = new Thickness(12, 0, 0, 0);

            return new Section($"Operator {op + 1}", AccentColor, Layout.Column(
                controls,
                Layout.Gap(1, 6),
                new ShareRow { Children = { envelope, scaling } }));
        }

        /// <summary>A six-operator rate and level envelopes: four rates and four levels; pitch envelopes centre on level 50.</summary>
        static GraphView EnvelopeView(EditorContext ctx, int rate1, int level1, double width, double height, bool pitch)
        {
            var view = new GraphView(width, height, (c, r) =>
            {
                double left = r.Left + 5, top = r.Top + 5, h = r.Height - 10, w = r.Width - 10;
                double Y(int level) => top + h - level / 99.0 * h;
                if (pitch) c.Line(left, Y(50), left + w, Y(50), new NeoStroke(Palette.Grid, 1, false));
                // Segment widths: slower rates are wider (about the log of the time); the sustain gets a fixed width.
                var widths = new double[5];
                for (int i = 0; i < 4; i++) widths[i < 3 ? i : 4] = 0.15 + Math.Pow((99 - ctx.Raw(rate1 + i)) / 99.0, 1.5) * 1.6;
                widths[3] = 0.5;
                double total = 0;
                foreach (var x in widths) total += x;
                double X(double t) => left + t / total * w;
                int l4 = ctx.Raw(level1 + 3);
                var env = new NeoPath();
                {
                    double t = 0;
                    env.MoveTo(X(0), Y(l4));
                    for (int i = 0; i < 3; i++)
                    {
                        t += widths[i];
                        env.LineTo(X(t), Y(ctx.Raw(level1 + i)), smoothJoin: true);
                    }
                    t += widths[3];
                    env.LineTo(X(t), Y(ctx.Raw(level1 + 2)), smoothJoin: true);
                    t += widths[4];
                    env.LineTo(X(t), Y(l4), smoothJoin: true);
                }
                c.Path(env, NeoFill.None, new NeoStroke(ctx.Accent, 1.5));
                // Key-off marker.
                double off = X(widths[0] + widths[1] + widths[2] + widths[3]);
                c.Line(off, top, off, top + h, new NeoStroke(ctx.Accent.WithAlpha(0x50), 1, false));
            })
            { Stretch = true };   // the size given is the least: the picture fills its column
            ctx.Changed += view.InvalidateVisual;
            return view;
        }

        /// <summary>Keyboard level scaling across the keys: the level offset each note gets.</summary>
        static GraphView ScalingView(EditorContext ctx, int op, double width, double height)
        {
            var view = new GraphView(width, height, (c, r) =>
            {
                int bp = ctx.Raw(Op(op, P.O1Break)), ld = ctx.Raw(Op(op, P.O1LDepth)), rd = ctx.Raw(Op(op, P.O1RDepth));
                int lc = ctx.Raw(Op(op, P.O1LCurve)), rc = ctx.Raw(Op(op, P.O1RCurve));
                double left = r.Left + 4, w = r.Width - 8, mid = r.Top + r.Height / 2, h = r.Height / 2 - 4;
                c.Line(left, mid, left + w, mid, new NeoStroke(Palette.Grid, 1, false));
                double bx = left + (bp + 21 - 21) / 99.0 * w;
                c.Line(bx, r.Top + 3, bx, r.Bottom - 3, new NeoStroke(ctx.Accent.WithAlpha(0x50), 1, false));
                var curve = new NeoPath();
                for (int note = 21; note <= 120; note++)
                {
                    int s = SixOp.ScaleLevel(note, bp, ld, rd, lc, rc);
                    curve.LineTo(left + (note - 21) / 99.0 * w, mid - Math.Clamp(s / 127.0, -1, 1) * h);
                }
                c.Path(curve, NeoFill.None, new NeoStroke(ctx.Accent, 1.5));
            }) { Stretch = true, ToolTip = "Keyboard level scaling: level offset from the lowest to the highest key" };
            ctx.Changed += view.InvalidateVisual;
            return view;
        }

        /// <summary>Loads a six-operator FM bank (.syx), lists its voices, and exports the current sound as a six-operator FM voice.</summary>
        static UIElement BankPanel(EditorContext ctx, NeoFm6Machine machine)
        {
            var name = new TextBlock
            {
                Foreground = Theme.Text,
                FontFamily = Theme.FontFamily,
                FontSize = 11.5,
                Width = 132,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var voices = new ActionButton("Voices ▾", AccentColor, 132);
            void Show()
            {
                int count = machine?.Bank.Count ?? 0;
                string label = count == 0 ? "No bank loaded" : $"{machine.BankName} ({count})";
                if (name.Text == label) return;
                name.Text = label;
                voices.Text = count == 0 ? "Voices ▾" : "Choose a voice ▾";
                voices.InvalidateVisual();
            }
            Show();
            Poll.Every(name, 0.5, Show);   // a bank can also arrive with the song or a preset

            var load = new ActionButton("Load bank…", AccentColor, 132);
            load.Click += () =>
            {
                if (machine == null) return;
                EditorFiles.Open(load, "Load a six-operator FM bank or voice", "six-operator FM SysEx (*.syx)|*.syx|All files (*.*)|*.*", file =>
                {
                    try
                    {
                        // One history step: the bank, and the voice's parameters when it holds a single voice.
                        StateEdit.Run(ctx, "Load bank", machine, m => m.MachineState, (m, s) => m.MachineState = s, () =>
                        {
                            machine.LoadBank(file);
                            Show();
                            if (machine.Bank.Count == 1) Apply(ctx, machine.Bank[0]);
                        });
                    }
                    catch (Exception e)
                    {
                        MessageBox.Show($"Couldn't load {System.IO.Path.GetFileName(file)}: {e.Message}", "Neo FM6", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                });
            };

            voices.Click += () =>
            {
                if (machine == null || machine.Bank.Count == 0) return;
                var menu = new ContextMenu();
                for (int i = 0; i < machine.Bank.Count; i++)
                {
                    var v = machine.Bank[i];
                    var item = new MenuItem { Header = $"{i + 1,2}  {v.Name}" };
                    item.Click += (s, a) => Apply(ctx, v);
                    menu.Items.Add(item);
                }
                menu.PlacementTarget = voices;
                menu.Placement = PlacementMode.Bottom;
#if AVALONIA
                menu.Open(voices);
#else
                menu.IsOpen = true;
#endif
            };

            var export = new ActionButton("Export voice…", AccentColor, 132);
            export.Click += () =>
            {
                if (machine == null) return;
                EditorFiles.Save(export, "Export as a six-operator FM voice", "six-operator FM SysEx (*.syx)|*.syx", "Neo FM6 voice.syx", file =>
                {
                    try
                    {
                        machine.ExportVoice(file, System.IO.Path.GetFileNameWithoutExtension(file).ToUpperInvariant());
                    }
                    catch (Exception e)
                    {
                        MessageBox.Show($"Couldn't write {file}: {e.Message}", "Neo FM6", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                });
            };

            var hint = new TextBlock
            {
                Foreground = Theme.DimText,
                FontFamily = Theme.FontFamily,
                FontSize = 10.5,
                Width = 132,
                TextWrapping = TextWrapping.Wrap,
                Text = "32-voice banks or single voices. The bank is saved with the song.",
            };
            return Layout.Column(name, Layout.Gap(1, 6), load, Layout.Gap(1, 4), voices, Layout.Gap(1, 4), export, Layout.Gap(1, 6), hint);
        }

        static void Apply(EditorContext ctx, Sysex.Voice voice)
        {
            foreach (var (p, value) in Sysex.ToParams(voice.Data)) ctx.Set(p, value);
            ctx.RaiseChanged();
        }

        /// <summary>
        /// The algorithm: operators as boxes, modulators above what they modulate, carriers on the
        /// bottom line to the output, the feedback loop; each box lights with its operator's level.
        /// Mouse wheel or click: next / previous algorithm.
        /// </summary>
        sealed class AlgorithmView : GraphView
        {
            readonly EditorContext ctx;

            public AlgorithmView(EditorContext ctx, NeoFm6Machine machine, double width, double height)
                : base(width, height, (c, r) => Draw(c, r, ctx, machine), animate: true)
            {
                this.ctx = ctx;
                Cursor = Cursors.Hand;
                ToolTip = "Algorithm: wheel or click to change (right click: back)";
            }

            void Step(int delta) => ctx.Set(P.Algorithm, (ctx.Raw(P.Algorithm) + delta + 32) % 32);

            protected override void OnMouseWheel(MouseWheelEventArgs e)
            {
                Step(e.Delta < 0 ? 1 : -1);
                e.Handled = true;
            }

            protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
            {
                Step(1);
                e.Handled = true;
            }

            protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
            {
                Step(-1);
                e.Handled = true;
            }

            /// <summary>The diagram of algorithm 1 … 32 (Engine/Algorithms.cs), laid out by the kit.</summary>
            internal static OperatorDiagram Diagram(int number)
            {
                var alg = Algorithms.Get(number);
                return new OperatorDiagram(alg.Number, Algorithms.Layout(alg), alg.Carriers, alg.Modulators, alg.FeedbackFrom, alg.FeedbackTo);
            }

            /// <summary>
            /// UX27 (B-015): the diagram writes "Algorithm 5" over itself, and the Algorithm knob under it says it again. The kit's diagram sits on
            /// the bottom of the rectangle it is given, so drawing it on one that starts higher than the picture moves nothing; the picture's clip
            /// cuts the title off.
            /// </summary>
            const double TitleRoom = 20;

            static void Draw(INeoCanvas c, NeoRect r, EditorContext ctx, NeoFm6Machine machine) =>
                Diagram(ctx.Raw(P.Algorithm) + 1).Draw(c, new NeoRect(r.X, r.Y - TitleRoom, r.Width, r.Height + TitleRoom), ctx.Accent, ctx.Raw(P.Feedback),
                    op => ctx.Raw(Op(op, P.O1On)) != 0,
                    op => machine?.Engine.OpLevel(op) ?? 0);
        }
    }
}
