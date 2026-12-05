#nullable disable
// Neo Chord's editor (docs/specs/neo-chord.md): the chord type and the mode (Fixed or Diatonic, with its key and scale) on top, a keyboard as wide as the editor
// that lights the notes of the last chord sent (brighter while they sound; three octaves at least, more where there is room), then Voicing, Velocity and Strum.
// The editor lays out in Layout.Rows, and a button is as wide as its text plus 12 pt or more (UX29). One source for WPF and Avalonia (the Neo editor kit);
// everything draws through INeoCanvas.

using System;
#if !AVALONIA   // the studio's flavour takes these names from its kit (NeoBuzz.Editor.Avalonia/WpfNames.cs)
using System.Windows;
#endif
using NeoBuzz.Dsp;
using NeoBuzz.Editor;

namespace NeoBuzz.Chord
{
    internal sealed class NeoChordEditor : NeoEditor
    {
        // The Control identity in the studio, its own periwinkle in the classic app.
        static readonly NeoColor AccentColor = Tokens.Identity(MachineCategory.Control, NeoColor.FromRgb(0x8C, 0x9C, 0xF0));
        static readonly NeoColor WhiteKey = NeoColor.FromRgb(0xE6, 0xE8, 0xEE), BlackKey = NeoColor.FromRgb(0x23, 0x25, 0x2B), KeyEdge = NeoColor.FromRgb(0x6A, 0x70, 0x7E);
        static readonly bool[] IsBlack = { false, true, false, true, false, false, true, false, true, false, true, false };

        static readonly NeoColor LabelOnKey = NeoColor.FromRgb(0x44, 0x4A, 0x58);
        // The keys are ivory and ebony in both themes.
        static NeoChordEditor() => Tokens.KeepAsIs(WhiteKey, BlackKey, KeyEdge, LabelOnKey);

        const int MinOctaves = 3, MaxOctaves = 6;
        const double MinKeyW = 19, WantedKeyW = 24, KeyboardHeight = 84, BlackH = 50;

        /// <summary>The octaves a keyboard <paramref name="width"/> wide shows: three at the least width, one more for each 7 keys of the wanted width that fit.</summary>
        internal static int OctavesAt(double width) => (int)Math.Clamp(Math.Floor((width - 2) / (7 * WantedKeyW)), MinOctaves, MaxOctaves);

        /// <summary>
        /// The lit colours of the keys (UX29, B-035): the accent moved lighter or darker until a lit white key is 3:1 or more against the ivory and a lit black key against
        /// the ebony, in both themes; the sounding ones further the same way, so a held note and a sounding one differ on either key.
        /// </summary>
        internal static (NeoColor White, NeoColor Black, NeoColor SoundingWhite, NeoColor SoundingBlack) KeyColors(NeoColor accent)
        {
            double Floor(NeoColor key, double ratio) => ratio * (Contrast.Luminance(key) + 0.05) - 0.05;     // the lightest a colour can be on a dark key
            double Ceiling(NeoColor key, double ratio) => (Contrast.Luminance(key) + 0.05) / ratio - 0.05;   // the darkest it can be on a light key
            var white = AtLuminance(accent, Ceiling(WhiteKey, 3.4));
            var black = AtLuminance(accent, Floor(BlackKey, 3.4));
            return (white, black, AtLuminance(accent, Ceiling(WhiteKey, 7)), AtLuminance(accent, Floor(BlackKey, 7)));
        }

        /// <summary>The accent's hue and saturation as far as they go, mixed with black or white until its luminance is <paramref name="target"/>.</summary>
        static NeoColor AtLuminance(NeoColor c, double target)
        {
            bool darker = Contrast.Luminance(c) > target;
            double lo = 0, hi = 1;
            NeoColor Mix(double t) => darker
                ? NeoColor.FromRgb((byte)Math.Round(c.R * (1 - t)), (byte)Math.Round(c.G * (1 - t)), (byte)Math.Round(c.B * (1 - t)))
                : NeoColor.FromRgb((byte)Math.Round(c.R + (255 - c.R) * t), (byte)Math.Round(c.G + (255 - c.G) * t), (byte)Math.Round(c.B + (255 - c.B) * t));
            for (int i = 0; i < 20; i++)
            {
                double mid = (lo + hi) / 2;
                bool enough = darker ? Contrast.Luminance(Mix(mid)) <= target : Contrast.Luminance(Mix(mid)) >= target;
                if (enough) hi = mid; else lo = mid;
            }
            return Mix(hi);
        }

        static readonly System.Collections.Generic.Dictionary<uint, (NeoColor White, NeoColor Black, NeoColor SoundingWhite, NeoColor SoundingBlack)> litCache = new();

        /// <summary>The lit colours for the theme in use. They are the same in both themes' keys (the ivory and ebony do not change), so the theme does not adapt them again.</summary>
        static (NeoColor White, NeoColor Black, NeoColor SoundingWhite, NeoColor SoundingBlack) LitColors()
        {
            var accent = Tokens.Resolve(AccentColor);
            lock (litCache)
            {
                uint key = accent.Argb ^ (Tokens.IsLight ? 0u : 0x01000000u);
                if (!litCache.TryGetValue(key, out var c))
                {
                    c = KeyColors(accent);
                    // UX49: in the dark theme the editor is dark around ivory keys, and the darkened accent read as an olive smudge on white. The lit white key
                    // takes the accent itself, brighter again while it sounds (its edge, the darkened accent, keeps it 3:1 against the ivory); the lit black key is unchanged.
                    if (!Tokens.IsLight) c = (accent, c.Black, accent.Tint(0.35), c.SoundingBlack);
                    Tokens.KeepAsIs(c.White, c.Black, c.SoundingWhite, c.SoundingBlack);
                    litCache[key] = c;
                }
                return c;
            }
        }

        protected override string Title => "Neo Chord";
        protected override NeoColor Accent => AccentColor;
        internal override ParamDef[] Table => Params.Table;

        internal override UIElement BuildBody(EditorContext ctx)
        {
            var machine = ctx.Machine?.ManagedMachine as NeoChordMachine;
            var engine = machine?.Engine;
            Section S(string title, UIElement content) => new Section(title, AccentColor, content);
            // Params.def's `label` lines (UX13): the Strum and Velocity knobs lose the word their panel already says.
            ctx.UseRules(ParamRules.Applies, ParamRules.Label, ParamRules.When);

            // Chord type and mode on top; the Diatonic key and scale and the Custom intervals beside them.
            var chord = S("Chord", Layout.Row(
                new ParamDropdown(ctx, P.Chord, "Chord", 150),
                Layout.Gap(10),
                new ParamChoice(ctx, P.Mode, "Mode")));
            var diatonic = S("Diatonic", Layout.Row(
                new ParamDropdown(ctx, P.Key, "Key", 66),
                Layout.Gap(6),
                new ParamDropdown(ctx, P.Scale, "Scale", 130),
                Layout.Gap(6),
                new ParamChoice(ctx, P.DiaSize, "Chord")));
            var custom = S("Custom Chord", Build.Knobs(ctx, 4, 40, P.Custom1, P.Custom2, P.Custom3, P.Custom4));

            // The keyboard takes the editor's width: its octaves from the C below the lowest note of the last chord.
            var keys = new GraphView(7 * MinOctaves * MinKeyW + 2, KeyboardHeight + 16, (g, r) => DrawKeys(g, r, engine), animate: true) { Stretch = true };
            var board = new Section("Chord Sent", AccentColor, keys) { Stretch = true };

            var voicing = S("Voicing", Layout.Column(
                Layout.Row(new ParamChoice(ctx, P.Spread, "Spread"), Layout.Gap(10), new ParamChoice(ctx, P.Bass, "Bass Note")),
                Layout.Gap(1, 6),
                Layout.Row(new ParamKnob(ctx, P.Inversion, diameter: 44), new ParamKnob(ctx, P.Octave, diameter: 44), new ParamKnob(ctx, P.Voices, diameter: 44))));
            var velocity = S("Velocity", Layout.Row(
                new ParamKnob(ctx, P.VelTop, diameter: 44), new ParamKnob(ctx, P.VelBass, diameter: 44), new ParamKnob(ctx, P.VelSpread, diameter: 44)));
            var strum = S("Strum", Layout.Column(
                new ParamChoice(ctx, P.Strum, "Direction"),
                Layout.Gap(1, 6),
                Layout.Row(new ParamKnob(ctx, P.StrumTime, diameter: 44), new ParamKnob(ctx, P.StrumCurve, diameter: 44),
                    new ParamKnob(ctx, P.HumTime, diameter: 44), new ParamKnob(ctx, P.HumVel, diameter: 44), new ParamKnob(ctx, P.Seed, diameter: 44))));

            return Layout.Rows(
                Layout.Row(chord, diatonic, custom),
                board,
                Layout.Row(voicing, velocity, strum));
        }

        /// <summary>The first note shown: the C at or below the lowest note of the last chord (and the window kept on the keyboard), the C below middle C when nothing has been sent.</summary>
        static int FirstKey(ChordEngine e, int octaves)
        {
            int lowest = -1;
            if (e != null)
            {
                for (int n = 0; n < 128 && lowest < 0; n++) if (Lit(e, n)) lowest = n;
            }
            if (lowest < 0) return 48;
            return Math.Clamp(lowest / 12 * 12, 0, 128 - 12 * octaves);
        }

        static bool Lit(ChordEngine e, int note) => note < 64 ? (e.LastLow >> note & 1UL) != 0 : (e.LastHigh >> (note - 64) & 1UL) != 0;

        static void DrawKeys(INeoCanvas g, NeoRect r, ChordEngine e)
        {
            int octaves = OctavesAt(r.Width);
            double keyW = (r.Width - 2) / (7 * octaves);
            int first = FirstKey(e, octaves);
            var (litWhite, litBlack, soundingWhite, soundingBlack) = LitColors();
            var litBlack0 = KeyColors(Tokens.Resolve(AccentColor)).White;   // the darkened accent: the lit white key's edge in the dark theme
            double top = r.Y + 14, height = r.Height - 16, blackH = Math.Min(height * 0.62, BlackH * height / KeyboardHeight);
            int index = 0;
            // White keys first.
            for (int note = first; note < first + 12 * octaves; note++)
            {
                int pc = note % 12;
                if (IsBlack[pc]) continue;
                var cell = new NeoRect(r.X + 1 + index * keyW, top, keyW - 1, height);
                bool on = e != null && Lit(e, note), ring = e != null && e.IsSounding(note);
                var fill = on ? (ring ? soundingWhite : litWhite) : WhiteKey;
                g.Rect(cell, fill, new NeoStroke(on && !Tokens.IsLight ? litBlack0 : KeyEdge, on && !Tokens.IsLight ? 1.5 : 1, false), 2);
                if (pc == 0) g.Text(NoteText.Name(note), cell.X + keyW / 2, cell.Bottom - 14, 8, on ? Tokens.TextOn(fill) : LabelOnKey, false, NeoAlign.Center);
                index++;
            }
            // Then the black ones across them.
            index = 0;
            for (int note = first; note < first + 12 * octaves; note++)
            {
                int pc = note % 12;
                if (!IsBlack[pc]) { index++; continue; }
                var cell = new NeoRect(r.X + 1 + index * keyW - keyW * 0.3, top, keyW * 0.6, blackH);
                bool on = e != null && Lit(e, note), ring = e != null && e.IsSounding(note);
                g.Rect(cell, on ? (ring ? soundingBlack : litBlack) : BlackKey, new NeoStroke(KeyEdge, 1, false), 2);
            }
            // The notes of the chord, as names, above the keys.
            string text = "";
            if (e != null)
                for (int n = 0; n < 128; n++)
                    if (Lit(e, n)) text += (text.Length > 0 ? " " : "") + NoteText.Name(n);
            g.Text(text.Length > 0 ? text : "play a note: the chord it makes lights here", r.X + 2, r.Y, 10, Palette.DimText, false, NeoAlign.Left, r.Width - 4);
        }
    }
}
