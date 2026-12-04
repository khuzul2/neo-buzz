#nullable disable
// Neo Harmony's editor (docs/specs/neo-harmony.md section 7): the mode, key and scale along the top, a four-octave keyboard that shows the sung note and each voice's
// note live (the scale shaded, or the chord held on the note input outlined), the four voices as columns of controls, and the glide, expression, dry level, tracker range,
// Amount and Mix. The editor lays out in Layout.Rows (UX29): the keyboard takes the editor's width, the voice panels share it, and each voice's color is a dot in its
// panel that the keyboard repeats on its notes. One source for WPF and Avalonia (the Neo editor kit); the keyboard draws on the kit's canvas (INeoCanvas), light and dark theme safe.

using System;
using System.Globalization;
#if !AVALONIA   // the studio's flavour takes these names from its kit (NeoBuzz.Editor.Avalonia/WpfNames.cs)
using System.Windows;
#endif
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.Harmony
{
    internal sealed class NeoHarmonyEditor : NeoEditor
    {
        static readonly NeoColor AccentColor = Tokens.Identity(MachineCategory.Modulation, NeoColor.FromRgb(0xB0, 0x7C, 0xE0));
        static readonly NeoColor[] VoiceColors =
        {
            NeoColor.FromRgb(0xE0, 0x8A, 0x4F), NeoColor.FromRgb(0x4F, 0xB0, 0xE0), NeoColor.FromRgb(0x6C, 0xC0, 0x6C), NeoColor.FromRgb(0xD8, 0x6C, 0x9C),
        };
        static readonly bool[] IsBlack = { false, true, false, true, false, false, true, false, true, false, true, false };

        const double D = 40;
        const double KeysW = 872, KeysH = 96;
        const int Octaves = 4;

        double firstNote = 36;

        protected override string Title => "Neo Harmony";
        protected override NeoColor Accent => AccentColor;
        internal override ParamDef[] Table => Params.Table;

        static string NoteName(double midi) => NoteText.Name((int)Math.Round(midi));

        internal override UIElement BuildBody(EditorContext ctx)
        {
            var machine = ctx.Machine?.ManagedMachine as NeoHarmonyMachine;
            var engine = machine?.Engine;
            Section S(string title, UIElement content) => new Section(title, AccentColor, content);

            var source = S("Harmonies", Layout.Row(
                new ParamChoice(ctx, P.Mode, "Mode", 56), Layout.Gap(10),
                new ParamDropdown(ctx, P.Key, "Key", 60), Layout.Gap(6),
                new ParamDropdown(ctx, P.Scale, "Scale", 132), Layout.Gap(10),
                new ParamChoice(ctx, P.NoChord, "No chord", 62), Layout.Gap(6),
                new ParamDropdown(ctx, P.Channel, "Note channel", 74)));
            var tracker = S("Tracker", Layout.Row(
                new ParamChoice(ctx, P.Range, "Range", 78), Layout.Gap(8),
                new ParamKnob(ctx, P.LowNote, "Lowest", D), new ParamKnob(ctx, P.HighNote, "Highest", D)));
            // Amount and Mix first, then the machine's own (the kit's Output section).
            var output = OutputSection.Create(ctx, extra: new UIElement[]
            {
                new ParamKnob(ctx, P.Glide, diameter: D), new ParamKnob(ctx, P.Expression, diameter: D), new ParamKnob(ctx, P.DryLevel, diameter: D),
            });

            var keys = new GraphView(KeysW, KeysH, (g, r) => DrawKeys(g, r, ctx, engine), animate: true) { Stretch = true };
            var keyboard = new Section("Notes", AccentColor, keys) { Stretch = true };

            var voices = new Section[4];
            for (int v = 0; v < 4; v++)
            {
                int b = P.V1On + v * (P.V2On - P.V1On);
                string n = (v + 1).ToString(CultureInfo.InvariantCulture);
                int vi = v;
                // One accent for every title; the voice's color is a dot in its panel, and the keyboard's markers are that color.
                var dot = new GraphView(18, 18, (g, r) => g.Ellipse(new NeoPoint(r.X + r.Width / 2, r.Y + r.Height / 2), 5.5, 5.5, VoiceColors[vi], NeoStroke.None))
                {
                    ToolTip = "The color of voice " + n + " on the keyboard.",
                };
                voices[v] = new Section("Voice " + n, AccentColor, Layout.Column(
                    Layout.Row(dot, Layout.Gap(8), new ParamChoice(ctx, b, "On", 0), Layout.Gap(6), new ParamChoice(ctx, b + 7, "Formant", 52)),
                    Layout.Gap(1, 4),
                    Layout.Row(new ParamKnob(ctx, b + 1, "Interval", D), new ParamKnob(ctx, b + 2, "Octave", D), new ParamKnob(ctx, b + 3, "Level", D)),
                    Layout.Row(new ParamKnob(ctx, b + 4, "Pan", D), new ParamKnob(ctx, b + 5, "Detune", D), new ParamKnob(ctx, b + 6, "Delay", D))));
            }

            foreach (var voice in voices) voice.Stretch = true;           // the four share the row's width
            return Layout.Rows(
                Layout.Row(source, tracker, output),
                keyboard,
                Layout.Row(voices[0], voices[1], voices[2], voices[3]));
        }

        // ------------------------------------------------------------------------------------------------ the keyboard

        void DrawKeys(INeoCanvas g, NeoRect r, EditorContext ctx, HarmonyEngine e)
        {
            int key = ctx.Raw(P.Key), scale = ctx.Raw(P.Scale), mode = ctx.Raw(P.Mode);
            int smask = NoteScale.Mask(key, scale);
            double sung = e?.SungNote ?? 0;
            // The keyboard follows the voice by whole octaves: four octaves, the sung note in the lower half.
            double refNote = sung > 0 ? sung : 60;
            double want = Math.Clamp(Math.Floor((refNote - 18) / 12) * 12, 12, 84);
            if (Math.Abs(want - firstNote) > 0.5 && (sung > 0 || firstNote < 12)) firstNote = want;
            int lo = (int)firstNote, hi = lo + 12 * Octaves;      // C to the C above, exclusive
            int held = e?.HeldMask ?? 0;
            bool chords = mode == 1;

            double top = r.Y + 16, h = r.Height - 22;
            int whites = Octaves * 7 + 1;
            double ww = (r.Width - 8) / whites, x0 = r.X + 4;
            double X(int midi)
            {
                int oct = (midi - lo) / 12, pc = (midi - lo) % 12;
                int wi = oct * 7 + new[] { 0, 0, 1, 1, 2, 3, 3, 4, 4, 5, 5, 6 }[pc];
                return x0 + wi * ww + (IsBlack[(midi % 12 + 12) % 12] ? ww * 0.7 : 0);
            }

            // white keys, then black keys over them
            for (int m = lo; m <= hi; m++)
            {
                int pc = (m % 12 + 12) % 12;
                if (IsBlack[pc]) continue;
                bool lit = chords ? (held >> pc & 1) != 0 : scale != 0 && (smask >> pc & 1) != 0;
                var fill = lit ? AccentColor.WithAlpha(chords ? (byte)0x90 : (byte)0x40) : Palette.Panel;
                g.Rect(new NeoRect(X(m), top, ww - 1, h), fill, new NeoStroke(chords && lit ? AccentColor : Palette.PanelEdge, chords && lit ? 1.5 : 1));
                if (pc == 0) g.Text(NoteName(m), X(m) + 2, top + h - 13, 8, Palette.DimText, false, NeoAlign.Left);
            }
            for (int m = lo; m <= hi; m++)
            {
                int pc = (m % 12 + 12) % 12;
                if (!IsBlack[pc]) continue;
                bool lit = chords ? (held >> pc & 1) != 0 : scale != 0 && (smask >> pc & 1) != 0;
                var fill = lit ? AccentColor.WithAlpha(chords ? (byte)0xC0 : (byte)0x70) : Palette.Track;
                g.Rect(new NeoRect(X(m), top, ww * 0.62, h * 0.6), fill, new NeoStroke(chords && lit ? AccentColor : Palette.PanelEdge, 1));
            }

            // the voices' notes (below the sung one) and the sung note: a marker on its key
            for (int v = 0; v < 4; v++)
            {
                double vn = e?.VoiceNote(v) ?? 0;
                if (vn <= 0) continue;
                MarkNote(g, vn, X, lo, hi, top, h, ww, VoiceColors[v], (v + 1).ToString(CultureInfo.InvariantCulture), false);
            }
            if (sung > 0) MarkNote(g, sung, X, lo, hi, top, h, ww, Palette.Text, "S", true);

            string status = sung > 0 ? "Sung " + NoteName(sung) : "Waiting for a sung note";
            for (int v = 0; v < 4; v++)
            {
                double vn = e?.VoiceNote(v) ?? 0;
                if (vn > 0) status += "   " + (v + 1) + ": " + NoteName(vn);
            }
            if (chords) status += held != 0 ? "   chord held" : "   no chord held";
            g.Text(status, r.X + 6, r.Y + 1, 10, Palette.DimText, false, NeoAlign.Left);
        }

        static void MarkNote(INeoCanvas g, double midi, Func<int, double> x, int lo, int hi, double top, double h, double ww, NeoColor color, string label, bool sung)
        {
            int m = (int)Math.Round(midi);
            if (m < lo || m > hi) return;
            bool black = IsBlack[(m % 12 + 12) % 12];
            double cx = x(m) + (black ? ww * 0.31 : ww * 0.5 - 0.5);
            double cy = sung ? top + (black ? h * 0.18 : h * 0.78) : top + (black ? h * 0.42 : h * 0.58);
            double rad = sung ? 7 : 6;
            g.Ellipse(new NeoPoint(cx, cy), rad, rad, color, new NeoStroke(Palette.Background, 1));
            g.Text(label, cx, cy - 5, 9, Palette.Background, true, NeoAlign.Center);
        }
    }
}
