#nullable disable
// Neo Groove's editor (docs/specs/neo-groove.md §8): the source (a built-in groove or a wave of the song, with what the analysis is doing), the template as a bar of
// steps (each step's offset drawn as a nudge left or right of its grid line, its accent as a height), and the amounts. One source for WPF and Avalonia (the Neo
// editor kit); everything draws through INeoCanvas.

using System;
using System.Linq;
#if !AVALONIA   // the studio's flavour takes these names from its kit (NeoBuzz.Editor.Avalonia/WpfNames.cs)
using System.Windows;
#endif
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.Groove
{
    internal sealed class NeoGrooveEditor : NeoEditor
    {
        // The Control identity in the studio, its own amber in the classic app (Neo Notes is green, Neo Chord periwinkle, Neo Arp orange).
        static readonly NeoColor AccentColor = Tokens.Identity(MachineCategory.Control, NeoColor.FromRgb(0xE0, 0xA8, 0x4C));

        static NeoColor WarnColor => Tokens.Warning;

        const double D = 44;
        const double ViewWidth = 956, ViewHeight = 190, StatusHeight = 34;

        protected override string Title => "Neo Groove";
        protected override NeoColor Accent => AccentColor;
        internal override ParamDef[] Table => Params.Table;

        internal override UIElement BuildBody(EditorContext ctx)
        {
            var machine = ctx.Machine?.ManagedMachine as NeoGrooveMachine;
            var engine = machine?.Engine;
            Section S(string title, UIElement content) => new Section(title, AccentColor, content);

            ctx.UseRules(ParamRules.Applies, ParamRules.Label, ParamRules.When);   // Wave dims unless the room (the source) is a wave (Params.def `when`)
            var wave = WaveSlotPicker.CreateWithLoad(ctx, P.Wave, out var wavePicker, "Wave", 116, 54, () => machine?.Wavetable);
            var analyse = new ActionButton("Analyze the Wave", AccentColor, 140);
            analyse.Click += () => machine?.Analyse();
            var status = new GraphView(ViewWidth - 560, StatusHeight, (g, r) => { wavePicker.RefreshReadout(); DrawStatus(g, r, ctx, machine); }, animate: true);

            var source = S("Groove", Layout.Column(
                Layout.Row(
                    new ParamChoice(ctx, P.Source, "Source", 124), Layout.Gap(8),
                    new ParamDropdown(ctx, P.Groove, "Built-in Groove", 160), Layout.Gap(8),
                    wave, Layout.Gap(6),
                    new ParamDropdown(ctx, P.GridFrom, "Grid From", 80), Layout.Gap(8), analyse),
                status));
            var grid = S("Grid", Layout.Row(
                new ParamDropdown(ctx, P.Grid, "Grid", 70), Layout.Gap(6),
                new ParamDropdown(ctx, P.Feel, "Feel", 90), Layout.Gap(6),
                new ParamDropdown(ctx, P.Bars, "Bars", 60)));
            var view = new GraphView(ViewWidth, ViewHeight, (g, r) => DrawTemplate(g, r, ctx, engine), animate: true);
            view.ToolTip = "Each step's nudge from its line, and its accent: a bar's width is a step's, and a nudge to the right is late, to the left early.";
            var template = S("Template", view);
            var amounts = S("Amounts", Layout.Row(
                new ParamKnob(ctx, P.Timing, diameter: D), new ParamKnob(ctx, P.Velocity, diameter: D), Layout.Gap(8),
                new ParamDropdown(ctx, P.LengthMode, "Length", 112), Layout.Gap(8),
                new ParamKnob(ctx, P.Lookahead, diameter: D), Layout.Gap(8),
                new GraphView(380, 44, (g, r) => DrawLookaheadNote(g, r, ctx), animate: false)));

            return Layout.Column(Layout.Row(source, grid), template, amounts);
        }

        /// <summary>
        /// UX32: the Wave knob reads the slot and the wave's name ("01 Bells"), or "None" when the slot holds no wave, in place of "1 wave".
        /// The readout follows the song's wavetable: <paramref name="update"/> is called whenever the picture redraws.
        /// </summary>
        static ParamKnob WaveKnob(EditorContext ctx, NeoGrooveMachine machine, out Action update, double diameter = 46)
        {
            var knob = new ParamKnob(ctx, P.Wave, diameter: diameter);
            string shown = null;
            void Update()
            {
                string text = WaveReadout(machine, ctx.Raw(P.Wave) + 1);
                if (text == shown) return;
                shown = text;
                knob.ValueText = text;
                knob.Refresh();
            }
            ctx.Changed += Update;
            Update();
            update = Update;
            return knob;
        }

        /// <summary>The slot (two digits) and the name of the wave in it, cut to fit the knob, or "None" for an empty slot.</summary>
        internal static string WaveReadout(NeoGrooveMachine machine, int slot)
        {
            string name = null;
            bool found = false;
            try
            {
                var waves = machine?.Wavetable?.Waves;
                var w = waves != null && slot >= 1 && slot <= waves.Count ? waves[slot - 1] : null;
                var layer = w?.Layers?.FirstOrDefault(l => l != null && l.SampleCount > 0);
                if (layer != null) { found = true; name = w.Name; }
            }
            catch (Exception) { }
            if (!found) return "None";
            string number = slot.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
            name = (name ?? "").Trim();
            if (name.Length > 8) name = name.Substring(0, 7).TrimEnd() + "…";
            return name.Length == 0 ? number : number + " " + name;
        }

        static void DrawLookaheadNote(INeoCanvas g, NeoRect r, EditorContext ctx)
        {
            int ms = ctx.Raw(P.Lookahead);
            g.Text(ms == 0 ? "No lookahead: notes are not delayed, so only on-time and late shifts work." : $"Every note leaves {ms} ms after it arrives; the track is compensated by that.", r.X + 4, r.Y + 6, 10, Palette.DimText, false, NeoAlign.Left);
            g.Text(ms == 0 ? "" : $"Live MIDI played through it is {ms} ms late.", r.X + 4, r.Y + 22, 10, Palette.DimText, false, NeoAlign.Left);
        }

        static void DrawStatus(INeoCanvas g, NeoRect r, EditorContext ctx, NeoGrooveMachine m)
        {
            string a = "", b = "";
            NeoColor c = Palette.DimText;
            if (m != null)
            {
                bool wave = ctx.Raw(P.Source) == 1;
                m.TemplateOrigin(out int slot, out string name, out bool missing, out bool differs);
                switch (m.Status)
                {
                    case GrooveStatus.Reading: a = $"Reading wave {ctx.Raw(P.Wave) + 1}..."; break;
                    case GrooveStatus.Analysing: a = "Analyzing the wave…"; break;
                    case GrooveStatus.Failed: a = "The analysis failed: " + m.Reason; b = "The template it had keeps playing."; c = WarnColor; break;
                    default:
                        if (!wave) a = "Built-in groove: it needs no wave.";
                        else if (m.Stored == null) a = "No template yet: pick a wave slot or press Analyze the Wave.";
                        else
                        {
                            a = $"Template from wave {slot} '{name}', {m.Stored.Bars} bar(s) at 1/{(new[] { 8, 16, 32 })[m.Stored.Grid]}{(m.Stored.Feel == 1 ? " triplets" : "")}. It is saved in the song.";
                            if (missing) { b = "The wave is missing from the song: the saved template plays."; c = WarnColor; }
                            else if (differs) { b = "The wave has changed since: the saved template plays."; c = WarnColor; }
                        }
                        break;
                }
            }
            g.Text(a, r.X + 4, r.Y + 2, 10.5, Palette.Text, false, NeoAlign.Left);
            if (b.Length > 0) g.Text(b, r.X + 4, r.Y + 18, 10, c, false, NeoAlign.Left);
        }

        /// <summary>The template as a bar of steps: a grid line per step, the hit's nudge left or right of it, and its accent as the height of the bar.</summary>
        static void DrawTemplate(INeoCanvas g, NeoRect r, EditorContext ctx, GrooveEngine e)
        {
            // A built-in groove is drawn from the parameters as they are now (the engine reads them a block at a time, and not at all while no block runs).
            var t = ctx.Raw(P.Source) == 0 ? BuiltInGrooves.Get(ctx.Raw(P.Groove), ctx.Raw(P.Grid), ctx.Raw(P.Feel), ctx.Raw(P.Bars)) : e?.Active;
            if (t == null)
            {
                g.Text("The template appears here.", r.X + 8, r.Y + 8, 10, Palette.DimText, false, NeoAlign.Left);
                return;
            }
            double w = (r.Width - 12) / (t.Steps + 0.3), x0 = r.X + 6 + 0.15 * w, top = r.Y + 8, bottom = r.Bottom - 16, mid = (top + bottom) / 2;
            int spb = t.StepsPerBeat;
            int look = ctx.Raw(P.Lookahead);
            double stepMs = e.SamplesPerBeat / spb / 48.0;                         // ms of a step at 48 kHz (the picture only)
            double lookSteps = stepMs > 0 ? look / stepMs : 0;
            int now = e.Playing ? (int)(((long)Math.Floor(e.Beat * spb) % t.Steps + t.Steps) % t.Steps) : -1;
            var line = new NeoStroke(Palette.PanelEdge, 1);
            for (int i = 0; i < t.Steps; i++)
            {
                double cx = x0 + (i + 0.5) * w;
                bool bar = i % (spb * 4) == 0, beat = i % spb == 0;
                if (i == now) g.Rect(new NeoRect(x0 + i * w, top - 4, w, bottom - top + 8), AccentColor.WithAlpha(0x26), default, 0);
                g.Line(new NeoPoint(cx, top), new NeoPoint(cx, bottom), bar ? new NeoStroke(Palette.DimText, 1.5) : beat ? new NeoStroke(Palette.DimText, 1) : line);
                if (look > 0) g.Line(new NeoPoint(cx - lookSteps * w, bottom + 1), new NeoPoint(cx - lookSteps * w, bottom + 5), new NeoStroke(Palette.DimText.WithAlpha(0x80), 1));
                double nudge = t.Offset[i] / 10000.0 * w;
                if (Math.Abs(nudge) > Math.Max(0.4, w * 0.004) || t.Level[i] != 0)
                {
                    double db = t.Level[i] / 100.0;
                    double hgt = Math.Clamp((bottom - top) * 0.42 + db * 4.2, 3, bottom - top - 2);
                    double half = Math.Max(1.5, w * 0.22);
                    double bx = Math.Clamp(cx + nudge, r.X + 3 + half, r.Right - 3 - half);                  // the bar stays inside the panel
                    g.Line(new NeoPoint(cx, mid + 2), new NeoPoint(bx, mid + 2), new NeoStroke(AccentColor.Tint(0.5), 1));
                    g.Rect(new NeoRect(bx - half, bottom - hgt, Math.Max(3, half * 2), hgt), AccentColor, default, 1);
                }
                else
                    g.Line(new NeoPoint(cx, bottom - 9), new NeoPoint(cx, bottom), new NeoStroke(AccentColor, 2));       // a step with no nudge and no accent: a short marker on its line
            }
            g.Text(t.Steps + " steps, " + t.Bars + " bar" + (t.Bars > 1 ? "s" : ""), x0, r.Bottom - 12, 9, Palette.DimText, false, NeoAlign.Left);
            g.Text("a bar's width is a step's: a nudge to the right is late, to the left early", r.Right - 8, r.Bottom - 12, 9, Palette.DimText, false, NeoAlign.Right);
        }
    }
}
