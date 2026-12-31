#nullable disable
// Neo FM6's drawn envelopes in the editor (issue #360): an operator's envelope or the pitch's for the kit's envelope surface (Core/EnvelopeDrawing.cs),
// the undo step of an edit, the shapes to start from, and the large view with its tools.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
#if !AVALONIA
using System.Windows;
using System.Windows.Controls;
#endif
using BuzzGUI.Interfaces;
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.Fm6
{
    /// <summary>
    /// One envelope for the drawing surface: the drawn one, or while none was drawn (or it is set to Classic) the classic one's four stages, which an
    /// edit starts from. An edit sets the envelope to Drawn.
    /// </summary>
    internal sealed class Fm6EnvelopeShape : IEnvelopeShape
    {
        static readonly double[] OperatorLines = { DrawnEnvelope.Silence, -72, -48, -24, 0 }, PitchLines = { 0, -24, -12, -2, 2, 12, 24 };

        readonly EditorContext ctx;
        readonly NeoFm6Machine machine;
        readonly Func<int> which;
        readonly DrawnEnvelope[] classic = new DrawnEnvelope[FmEngine.Envelopes];
        DrawnEnvelope before;
        int beforeMode, editing = -1;

        /// <param name="which">The envelope: an operator's (0 … 5) or the pitch's (6). The large view's changes.</param>
        public Fm6EnvelopeShape(EditorContext ctx, NeoFm6Machine machine, Func<int> which)
        {
            this.ctx = ctx;
            this.machine = machine;
            this.which = which;
            ctx.Changed += () => Array.Clear(classic);
        }

        public int Which => editing >= 0 ? editing : which();
        public bool Pitch => Which == FmEngine.PitchEnvelope;

        /// <summary>The classic envelope of the parameters now, as points.</summary>
        public DrawnEnvelope Classic(int envelope) => classic[envelope] ??= NeoFm6Machine.ClassicDrawn(ctx.Raw, envelope);

        /// <summary>What an envelope plays now, as points.</summary>
        public DrawnEnvelope Playing(int envelope) => (Mode(envelope) == 1 ? machine?.Drawn(envelope) : null) ?? Classic(envelope);

        int Mode(int envelope) => ctx.Raw(FmEngine.EnvelopeParam(envelope));

        DrawnEnvelope Shown => Playing(Which);

        public int Count => Shown.Count;
        public double Time(int i) => Shown.Time(i);
        public double Level(int i) => Shown.Level(i);
        public double Curve(int i) => Shown.Curve(i);
        public int Hold => Shown.Hold;
        public int Loop => Shown.Loop;
        public double Value(double seconds) => Shown.Value(seconds);
        public int MaxPoints => DrawnEnvelope.MaxPoints;
        public double MaxSeconds => DrawnEnvelope.MaxSeconds;
        public bool Live => Mode(Which) == 1;

        public void MakeLive()
        {
            if (machine == null) return;
            int e = Which;
            if (Live && machine.Drawn(e) != null) return;
            machine.SetDrawn(e, Classic(e));
            // Not through the editor's undo history: this gesture's step (Fm6EnvelopeAction) holds it with the envelope.
            int at = FmEngine.EnvelopeParam(e);
            if (!Live) ctx.Parameter(at)?.SetValue(ctx.TrackOf(at), 1);
        }

        public void Set(IReadOnlyList<(double Time, double Level, double Curve)> points, int hold, int loop) =>
            machine?.SetDrawn(Which, DrawnEnvelope.From(points, hold, loop, Pitch));

        public void BeginEdit()
        {
            editing = which();
            before = machine?.Drawn(editing);
            beforeMode = Mode(editing);
        }

        public void EndEdit()
        {
            int e = editing;
            editing = -1;
            if (machine == null || e < 0) return;
            var after = machine.Drawn(e);
            int mode = Mode(e);
            if (mode == beforeMode && (after == null ? before == null : after.SameAs(before))) return;
            var m = ctx.Machine;
            try
            {
                m?.Graph?.Do(new Fm6EnvelopeAction(m, e, before, after, beforeMode, mode));
            }
            catch (Exception)
            {
                // A host without an undo history: the edit stands.
            }
        }

        // The pitch: a square root either way of no change, so that a vibrato and a drop of four octaves both have room.
        public double ToHeight(double level) => HeightOf(level, Pitch);

        public static double HeightOf(double level, bool pitch) => pitch
            ? 0.5 + Math.Sign(level) * Math.Sqrt(Math.Abs(level) / DrawnEnvelope.PitchRange) / 2
            : 1 - level / DrawnEnvelope.Silence;

        public double FromHeight(double height)
        {
            height = Math.Clamp(height, 0, 1);
            if (!Pitch) return (1 - height) * DrawnEnvelope.Silence;
            double off = 2 * height - 1;
            return Math.Sign(off) * off * off * DrawnEnvelope.PitchRange;
        }

        public double LevelStep => 1;
        public IReadOnlyList<double> Lines => Pitch ? PitchLines : OperatorLines;

        public string LevelText(double level) => LevelText(level, Pitch);

        public static string LevelText(double level, bool pitch)
        {
            var c = CultureInfo.InvariantCulture;
            if (!pitch && level <= DrawnEnvelope.Silence) return "silent";
            string number = Math.Abs(level).ToString(Math.Abs(level - Math.Round(level)) < 0.005 && pitch ? "0" : pitch ? "0.00" : "0.0", c);
            string sign = Math.Abs(level) < 0.005 ? "" : level < 0 ? "\u2212" : pitch ? "+" : "";
            return sign + number + (pitch ? " st" : " dB");
        }
    }

    /// <summary>
    /// One undo step for a drawn envelope: the envelope and its Classic/Drawn parameter before and after. It finds its machine when it runs (the same
    /// one while it is in the song, else one of its name), as parameter steps do.
    /// </summary>
    internal sealed class Fm6EnvelopeAction : IAction
    {
        readonly IMachine machine;
        readonly IMachineGraph graph;
        readonly string name;
        readonly int envelope, beforeMode, afterMode;
        readonly DrawnEnvelope before, after;

        public Fm6EnvelopeAction(IMachine machine, int envelope, DrawnEnvelope before, DrawnEnvelope after, int beforeMode, int afterMode)
        {
            this.machine = machine;
            graph = machine.Graph;
            name = machine.Name;
            this.envelope = envelope;
            this.before = before;
            this.after = after;
            this.beforeMode = beforeMode;
            this.afterMode = afterMode;
        }

        public void Do() => Apply(after, afterMode);

        public void Undo() => Apply(before, beforeMode);

        void Apply(DrawnEnvelope shape, int mode)
        {
            var machines = graph?.Machines;
            var m = machines == null || machines.Contains(machine) ? machine : machines.FirstOrDefault(x => x.Name == name);
            if (m?.ManagedMachine is not NeoFm6Machine fm) return;
            fm.SetDrawn(envelope, shape);
            var p = m.ParameterGroups.FirstOrDefault(g => g.Type == ParameterGroupType.Global)?.Parameters;
            int index = FmEngine.EnvelopeParam(envelope);
            // Not recorded into patterns or session automation while the song records (as parameter steps).
            if (p != null && index < p.Count && p[index].GetValue(0) != mode) p[index].SetValue(0 | 1 << 16, mode);
        }
    }

    /// <summary>The surface, its buttons and the large view.</summary>
    internal static class Fm6Drawing
    {
        const string Help = "Click to add a point, drag points to move them (Ctrl takes the later ones along, Shift is fine).\n"
            + "Hold Alt and drag to bend a segment, or drag its diamond; a double-click straightens it.\n"
            + "Double-click a point to remove it. Drag the Hold flag to where the note waits for the key's release.\n"
            + "The wheel zooms, Shift and the wheel scroll; F shows everything, L turns the loop on or off.";

        /// <summary>The shapes to start from.</summary>
        static readonly (string Name, string Text)[] OperatorShapes =
        {
            ("Pluck", "0,-96 0.002,0,-0.35 1.6,-96 1.7,-96 hold:2"),
            ("Bell", "0,-96 0.002,0,-0.2 0.3,-14,-0.1 5,-96 5.5,-96 hold:3"),
            ("Organ", "0,-96 0.006,0 0.1,0 0.14,-96 hold:2"),
            ("Pad", "0,-96 0.03,-30,-0.3 0.9,0 2,-4 4,-96 hold:3"),
            ("Swell", "0,-96 0.05,-40 2.5,0,0.2 3.2,-96 hold:2"),
            ("Echoes", "0,-96 0.003,0,-0.2 0.24,-40 0.25,-9,-0.2 0.49,-46 0.5,-18,-0.2 0.74,-60 0.75,-27,-0.2 1.1,-96 1.2,-96 hold:8"),
            ("Pulses (Loop)", "0,-96 0.005,0 0.12,-6 0.13,-48 0.245,-48 0.25,0 0.45,-96 hold:5 loop:1"),
        };

        static readonly (string Name, string Text)[] PitchShapes =
        {
            ("Flat", "0,0 0.1,0 0.2,0 hold:1"),
            ("Drop In", "0,24,-0.5 0.12,0 0.3,0 hold:1"),
            ("Rise In", "0,-12,-0.4 0.18,0 0.4,0 hold:1"),
            ("Fall on Release", "0,0 0.1,0,0.4 0.9,-24 hold:1"),
            ("Vibrato (Loop)", "0,0 0.35,0 0.3925,0.3 0.4775,-0.3 0.52,0 0.7,0 hold:4 loop:1"),
            ("Steps (Loop)", "0,0 0.125,0 0.125,4 0.25,4 0.25,7 0.375,7 0.375,12 0.5,12 0.501,0 0.6,0 hold:8 loop:0"),
        };

        internal static IEnumerable<(string Name, DrawnEnvelope Shape)> Shapes(bool pitch) =>
            (pitch ? PitchShapes : OperatorShapes).Select(s => (s.Name, DrawnEnvelope.Parse(s.Text, pitch)));

        // What Copy took, for any Neo FM6 editor of the session: an operator's and the pitch's apart, since their levels are not the same thing.
        static DrawnEnvelope copiedOperator, copiedPitch;

        public static InteractiveGraph View(EditorContext ctx, Fm6EnvelopeShape shape, EnvelopeInput input, string name, double width, double height, bool compact, Func<IEnumerable<Func<double, double>>> others = null)
        {
            var view = new InteractiveGraph(width, height, (c, r) => DrawnEnvelopePainter.Draw(c, r, input, ctx.Accent, compact, others?.Invoke()), input) { Stretch = true, ToolTip = Help };
            Avalonia.Automation.AutomationProperties.SetName(view, name);
            ctx.Changed += view.InvalidateVisual;
            // An envelope also changes with the song, a preset, an undo step or another view of it.
            DrawnEnvelope seen = null;
            Poll.Every(view, 0.1, () =>
            {
                var now = shape.Playing(shape.Which);
                if (ReferenceEquals(now, seen)) return;
                seen = now;
                view.InvalidateVisual();
            });
            return view;
        }

        public static void Put(EnvelopeInput input, DrawnEnvelope shape) => input.Replace(shape.Points(), shape.Hold, shape.Loop);

        static void Open(ContextMenu menu, UIElement at)
        {
            menu.PlacementTarget = at;
            menu.Placement = PlacementMode.Bottom;
#if AVALONIA
            menu.Open(at);
#else
            menu.IsOpen = true;
#endif
        }

        static MenuItem Item(string text, Action click, bool enabled = true)
        {
            var item = new MenuItem { Header = text, IsEnabled = enabled };
            item.Click += (s, a) => click();
            return item;
        }

        /// <summary>The menu of shapes to start from; the classic stages first.</summary>
        public static ActionButton ShapesButton(EditorContext ctx, Fm6EnvelopeShape shape, EnvelopeInput input, Action changed, double width)
        {
            var button = new ActionButton("Shapes ▾", ctx.Accent, width) { ToolTip = "Start from a shape" };
            button.Click += () =>
            {
                var menu = new ContextMenu();
                void Add(string name, DrawnEnvelope s) => menu.Items.Add(Item(name, () => { Put(input, s); changed(); }));
                Add("From the Rates and Levels", shape.Classic(shape.Which));
                foreach (var (name, s) in Shapes(shape.Pitch)) Add(name, s);
                Open(menu, button);
            };
            return button;
        }

        /// <summary>A button that is lit while <paramref name="on"/>; a click on one lights and dims the whole <paramref name="group"/> at once.</summary>
        static ActionButton Toggle(EditorContext ctx, string text, double width, string help, Func<bool> on, Action click, List<Action> group = null)
        {
            var button = new ActionButton(text, ctx.Accent, width) { ToolTip = help };
            void Show() => button.Lit = on();
            group?.Add(Show);
            button.Click += () =>
            {
                click();
                if (group == null) Show(); else foreach (var show in group) show();
            };
            Show();
            Poll.Every(button, 0.15, Show);
            return button;
        }

        /// <summary>Where times snap to: off, milliseconds or parts of a whole note at the song's tempo.</summary>
        static readonly (string Name, double Ms, double Beats)[] Grids =
        {
            ("Off", 0, 0), ("1 ms", 1, 0), ("10 ms", 10, 0), ("50 ms", 50, 0), ("100 ms", 100, 0),
            ("1/32", 0, 0.125), ("1/16T", 0, 1 / 6.0), ("1/16", 0, 0.25), ("1/8T", 0, 1 / 3.0), ("1/8", 0, 0.5), ("1/4", 0, 1),
        };

        /// <summary>
        /// The large view: one envelope over the whole row, the others faint behind it, and all the tools. <paramref name="which"/> and
        /// <paramref name="choose"/>: the envelope it shows.
        /// </summary>
        public static UIElement Large(EditorContext ctx, NeoFm6Machine machine, Func<int> which, Action<int> choose, Action close, double height)
        {
            var shape = new Fm6EnvelopeShape(ctx, machine, which);
            var input = new EnvelopeInput(shape);
            int grid = 0;
            input.Grid = () => Grids[grid].Ms > 0 ? Grids[grid].Ms / 1000 : Grids[grid].Beats * 60 / ctx.SongTempo();
            IEnumerable<Func<double, double>> Others()
            {
                if (shape.Pitch) yield break;
                for (int op = 0; op < 6; op++)
                {
                    if (op == shape.Which || ctx.Raw(FmEngine.OpParam(op, 0)) == 0) continue;
                    var e = shape.Playing(op);
                    yield return t => Fm6EnvelopeShape.HeightOf(e.Value(t), false);
                }
            }
            var view = View(ctx, shape, input, "Large envelope", 600, height, false, Others);
            void Redraw() => view.InvalidateVisual();

            var chooser = Layout.Row();
            var lights = new List<Action>();
            for (int i = 0; i < FmEngine.Envelopes; i++)
            {
                int e = i;
                chooser.Children.Add(Toggle(ctx, e == FmEngine.PitchEnvelope ? "Pitch" : "Op " + (e + 1), 46, e == FmEngine.PitchEnvelope ? "The pitch envelope" : $"Operator {e + 1}'s envelope",
                    () => which() == e, () => { choose(e); input.Fit(); Redraw(); }, lights));
            }
            var snap = new ActionButton("Snap: Off ▾", ctx.Accent, 96) { ToolTip = "Times snap to a grid (Shift: not)" };
            snap.Click += () =>
            {
                var menu = new ContextMenu();
                for (int i = 0; i < Grids.Length; i++)
                {
                    int g = i;
                    menu.Items.Add(Item(ValueFormat.Normalize(Grids[g].Name), () =>
                    {
                        grid = g;
                        snap.Text = $"Snap: {ValueFormat.Normalize(Grids[g].Name)} ▾";
                        snap.InvalidateVisual();
                        Redraw();
                    }));
                }
                Open(menu, snap);
            };
            var copy = new ActionButton("Copy", ctx.Accent, 52) { ToolTip = "Copies this envelope, to paste it into another operator or another Neo FM6" };
            copy.Click += () =>
            {
                var e = shape.Playing(shape.Which);
                if (shape.Pitch) copiedPitch = e; else copiedOperator = e;
            };
            var paste = new ActionButton("Paste", ctx.Accent, 52) { ToolTip = "Puts the copied envelope here (an operator's into an operator, the pitch's into the pitch)" };
            paste.Click += () =>
            {
                var e = shape.Pitch ? copiedPitch : copiedOperator;
                if (e == null) return;
                Put(input, e);
                Redraw();
            };
            var fit = new ActionButton("Fit", ctx.Accent, 40) { ToolTip = "Shows the whole envelope (F, or a double-click on the times)" };
            fit.Click += () => { input.Fit(); Redraw(); };
            var done = new ActionButton("Done", ctx.Accent, 60) { ToolTip = "Closes the large view" };
            done.Click += close;

            var tools = Layout.Row(chooser, Layout.Gap(16),
                ShapesButton(ctx, shape, input, Redraw, 80),
                Freehand(ctx, input, Redraw, 76, lights),
                LoopButton(ctx, shape, input, Redraw, 52, lights), Layout.Gap(16),
                snap, fit, Layout.Gap(16), copy, paste, Layout.Gap(16), done);
            foreach (var b in tools.Children.Concat(chooser.Children).OfType<ActionButton>()) b.Margin = new Thickness(0, 0, 4, 0);
            return Layout.Column(tools, Layout.Gap(1, 6), view);
        }

        public static ActionButton Freehand(EditorContext ctx, EnvelopeInput input, Action changed, double width, List<Action> group = null) =>
            Toggle(ctx, "Freehand", width, "Draw the envelope with one drag; it becomes up to 16 points", () => input.Freehand, () => { input.Freehand = !input.Freehand; changed(); }, group);

        public static ActionButton LoopButton(EditorContext ctx, Fm6EnvelopeShape shape, EnvelopeInput input, Action changed, double width, List<Action> group = null) =>
            Toggle(ctx, "Loop", width, "Goes round from the Loop flag to the Hold flag while the key is held", () => shape.Loop >= 0, () => { input.ToggleLoop(); changed(); }, group);
    }
}
