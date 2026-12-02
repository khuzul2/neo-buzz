// Fork (docs/specs/studio-mvp.md S6): the clip editor's colours and font on Avalonia: the WPF
// editor's default theme (RunTime/Themes/Default/ModernPatternEditor/ModernPatternEditor.xaml, and the
// note colours of ClipEditor.xaml's HSPAColorProvider) as data, and its font metrics
// (ColumnRenderer/Font.cs) measured with Avalonia's text.

using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using System.Globalization;

namespace WDE.ModernPatternEditor.AvaloniaView
{
    // Avalonia's, not the portable editor's stand-in (PortableShims.cs).
    using Color = Avalonia.Media.Color;

    internal static class ClipTheme
    {
        // Fork (UX20, ux-overhaul.md §3.1): every colour is a design token of the theme in use, as the studio gives it (BuzzGUI.Common.
        // ClipEditorHost: the tracker is a machine loaded in its own context and can't see StudioTokens). Without the studio (the engine's
        // tests, the portable build) the tracker keeps copies of the same ramp, dark and light. The brushes are kept (a view holds one as its
        // background) and take the theme's colour in place when it changes (BuzzGUI.Common.StudioLook).
        static readonly System.Collections.Generic.Dictionary<string, (uint Dark, uint Light)> ramp = new()
        {
            ["SurfaceBase"] = (0xFF141416, 0xFFE8E8ED), ["SurfaceView"] = (0xFF1B1B1E, 0xFFF4F4F7), ["SurfacePanel"] = (0xFF242428, 0xFFFCFCFD),
            ["SurfaceControl"] = (0xFF2E2E34, 0xFFE4E4EA), ["SurfaceBorder"] = (0xFF37373F, 0xFFC8C8D1), ["GridLine"] = (0xFF2A2A30, 0xFFDCDCE3),
            ["ControlTrack"] = (0xFF6E6E7A, 0xFF7F7F8C), ["TextPrimary"] = (0xFFE8E8EC, 0xFF1B1B20), ["TextSecondary"] = (0xFFA0A0AA, 0xFF505059),
            ["TextPlaceholder"] = (0xFF8C8C96, 0xFF626270), ["TextDisabled"] = (0xFF6E6E78, 0xFF8E8E99),
            ["Accent"] = (0xFF4C8DF6, 0xFF0064C7), ["SelectionFill"] = (0xFF1F5FA8, 0xFF2B6CC4), ["Play"] = (0xFF34C759, 0xFF008A20),
        };

        /// <summary>A token's colour (ARGB) in the theme in use: the studio's, else this table's.</summary>
        internal static uint Token(string name)
        {
            var host = BuzzGUI.Common.ClipEditorHost.Provider;
            if (host != null) return host.Token(name);
            var (dark, light) = ramp[name];
            return BuzzGUI.Common.StudioLook.Light ? light : dark;
        }

        static uint WithAlpha(uint argb, byte alpha) => ((uint)alpha << 24) | (argb & 0x00FFFFFF);

        static readonly System.Collections.Generic.List<(SolidColorBrush Brush, Func<uint> Source)> table = new();

        static SolidColorBrush B(Func<uint> source)
        {
            var brush = new SolidColorBrush(Color.FromUInt32(source()));
            lock (table) table.Add((brush, source));
            return brush;
        }

        static SolidColorBrush B(string token) => B(() => Token(token));

        static SolidColorBrush B(string token, byte alpha) => B(() => WithAlpha(Token(token), alpha));

        /// <summary>The brightness of the note colours (the editor's 0.6 on dark, 0.4 on light, lifted so that a note is 4.5:1 on the grid in both).</summary>
        internal static double PitchBrightness => BuzzGUI.Common.StudioLook.Light ? 0.36 : 0.76;

        static ClipTheme()
        {
            BuzzGUI.Common.StudioLook.Changed += Refresh;
        }

        /// <summary>Takes the colours of the theme in use (the theme changed, or the studio's host arrived after the first brush).</summary>
        internal static void Refresh()
        {
            lock (table)
                foreach (var (brush, source) in table) brush.Color = Color.FromUInt32(source());
            for (int i = 0; i < NoteBrushes.Length; i++) ((SolidColorBrush)NoteBrushes[i]).Color = Hspa(0.916667 * i / 11.0, 0.7, PitchBrightness);
        }

        public static readonly SolidColorBrush Background = B("SurfaceView");                       // PatEdBackgroundBrush
        public static readonly SolidColorBrush ElementBackground = B("SurfacePanel");               // PatEdElementBackgroundSolidColorBrush: the grid
        public static readonly SolidColorBrush ElementBorder = B("SurfaceBorder");                  // PatEdBorderBrush
        public static readonly SolidColorBrush ToolbarBackground = B("SurfacePanel");               // ToolbarBackgroundBrush
        public static readonly SolidColorBrush BeatDark = B(() => BuzzGUI.Common.StudioLook.Light ? 0x16000000u : 0x50000000u);                     // ThemeColorOverride_PE_BG_Dark
        public static readonly SolidColorBrush Beat = B(() => BuzzGUI.Common.StudioLook.Light ? 0x0A000000u : 0x30000000u);                         // ThemeColorOverride_PE_BG
        public static readonly SolidColorBrush Text = B("TextPrimary");                             // ThemeColorOverride_PE_Text
        public static readonly SolidColorBrush TextShadow = B(() => 0x00000000u);                   // TextDropShadowBrush: no shadow
        public static readonly SolidColorBrush NoValue = B("ControlTrack");                         // NoValueBrush: the empty cell's dots, 3:1 on the grid
        public static readonly SolidColorBrush RowNumber = B("TextSecondary");                      // RowNumberBrush
        public static readonly SolidColorBrush RowNumberShadow = B(() => 0x00000000u);              // RowNumberDropShadowBrush
        public static readonly SolidColorBrush Cursor = B("Accent", 0x30);                          // CursorBrush
        public static readonly SolidColorBrush CursorBorder = B("Accent", 0xCC);                    // CursorBorderBrush
        public static readonly SolidColorBrush CursorInactive = B("TextSecondary", 0x30);           // CursorInactiveBrush
        public static readonly SolidColorBrush CursorLine = B("Accent", 0x22);                      // CursorLineBrush: the cursor's row
        public static readonly SolidColorBrush ColumnSetLabel = B("TextPrimary");                   // ColumnSetLabelBrush
        public static readonly SolidColorBrush ColumnSetLabelMuted = B("TextDisabled");             // the muted set's label
        public static readonly SolidColorBrush ColumnLabel = B("TextSecondary");                    // ColumnLabelBrush
        // Fork (ux-overhaul.md P3c): the beat and bar rules, 3:1 and 7:1 on the grid.
        public static readonly SolidColorBrush BeatRule = B("ControlTrack");
        public static readonly SolidColorBrush BarRule = B("TextSecondary");
        public static readonly SolidColorBrush LabelHover = B("TextPrimary", 0x18);                 // ClipControl's highlight
        public static readonly SolidColorBrush PlayPosition = B("Play", 0x38);                      // playPosRectangle: the play colour, as everywhere
        // Fork (ux-overhaul.md §3.1, UX review mac-052): the block selection in the studio's accent at 35 % with an accent
        // outline. WPF's SelectionRectangleStyle (#20400000, a 1.06:1 tint) couldn't be seen on the dark grid.
        public static readonly SolidColorBrush SelectionFill = B("Accent", 0x59);
        public static readonly IPen SelectionStroke = new Pen(B("Accent"), 1.5);
        public static readonly SolidColorBrush HelpTitleBackground = B("SurfaceControl");           // the help panel's title
        public static readonly SolidColorBrush StatusText = B("TextPrimary");

        /// <summary>The note colours (ClipNoteColors: 12 colours, hue 0 → 0.916667, saturation 0.7, perceived brightness <see cref="PitchBrightness"/>).</summary>
        public static readonly IBrush[] NoteBrushes = Enumerable.Range(0, 12)
            .Select(i => (IBrush)new SolidColorBrush(Hspa(0.916667 * i / 11.0, 0.7, PitchBrightness))).ToArray();

        /// <summary>BuzzGUI.Common.HSPA.ToColor: hue, saturation and perceived brightness to RGB.</summary>
        static Color Hspa(double h, double s, double p)
        {
            const double Pr = 0.299, Pg = 0.587, Pb = 0.114;
            double R, G, B, part, minOverMax = 1.0 - s;
            if (minOverMax > 0.0)
            {
                if (h < 1.0 / 6.0) { h = 6.0 * h; part = 1.0 + h * (1.0 / minOverMax - 1.0); B = p / Math.Sqrt(Pr / minOverMax / minOverMax + Pg * part * part + Pb); R = B / minOverMax; G = B + h * (R - B); }
                else if (h < 2.0 / 6.0) { h = 6.0 * (-h + 2.0 / 6.0); part = 1.0 + h * (1.0 / minOverMax - 1.0); B = p / Math.Sqrt(Pg / minOverMax / minOverMax + Pr * part * part + Pb); G = B / minOverMax; R = B + h * (G - B); }
                else if (h < 3.0 / 6.0) { h = 6.0 * (h - 2.0 / 6.0); part = 1.0 + h * (1.0 / minOverMax - 1.0); R = p / Math.Sqrt(Pg / minOverMax / minOverMax + Pb * part * part + Pr); G = R / minOverMax; B = R + h * (G - R); }
                else if (h < 4.0 / 6.0) { h = 6.0 * (-h + 4.0 / 6.0); part = 1.0 + h * (1.0 / minOverMax - 1.0); R = p / Math.Sqrt(Pb / minOverMax / minOverMax + Pg * part * part + Pr); B = R / minOverMax; G = R + h * (B - R); }
                else if (h < 5.0 / 6.0) { h = 6.0 * (h - 4.0 / 6.0); part = 1.0 + h * (1.0 / minOverMax - 1.0); G = p / Math.Sqrt(Pb / minOverMax / minOverMax + Pr * part * part + Pg); B = G / minOverMax; R = G + h * (B - G); }
                else { h = 6.0 * (-h + 1.0); part = 1.0 + h * (1.0 / minOverMax - 1.0); G = p / Math.Sqrt(Pr / minOverMax / minOverMax + Pb * part * part + Pg); R = G / minOverMax; B = G + h * (R - G); }
            }
            else
            {
                if (h < 1.0 / 6.0) { h = 6.0 * h; R = Math.Sqrt(p * p / (Pr + Pg * h * h)); G = R * h; B = 0.0; }
                else if (h < 2.0 / 6.0) { h = 6.0 * (-h + 2.0 / 6.0); G = Math.Sqrt(p * p / (Pg + Pr * h * h)); R = G * h; B = 0.0; }
                else if (h < 3.0 / 6.0) { h = 6.0 * (h - 2.0 / 6.0); G = Math.Sqrt(p * p / (Pg + Pb * h * h)); B = G * h; R = 0.0; }
                else if (h < 4.0 / 6.0) { h = 6.0 * (-h + 4.0 / 6.0); B = Math.Sqrt(p * p / (Pb + Pg * h * h)); G = B * h; R = 0.0; }
                else if (h < 5.0 / 6.0) { h = 6.0 * (h - 4.0 / 6.0); B = Math.Sqrt(p * p / (Pb + Pr * h * h)); R = B * h; G = 0.0; }
                else { h = 6.0 * (-h + 1.0); R = Math.Sqrt(p * p / (Pr + Pb * h * h)); B = R * h; G = 0.0; }
            }
            static byte C(double v) => (byte)Math.Min(255, v * 255);
            return Color.FromRgb(C(R), C(G), C(B));
        }
    }

    /// <summary>
    /// The clip font (ColumnRenderer/Font.cs): the settings' family (Consolas by default) with
    /// monospaced fallbacks for macOS and Linux, its line height, and the width of a character. Text
    /// is cached by string and brush, as the WPF editor cached whole beats.
    /// </summary>
    internal sealed class ClipFont
    {
        public Typeface Typeface { get; }
        public double Size { get; }
        public double LineHeight { get; }
        public double CharWidth { get; }

        readonly Dictionary<(string, IBrush), FormattedText> cache = new();

        public ClipFont()
        {
            var s = ClipEditor.Settings;
            string family = string.IsNullOrEmpty(s.FontFamily) ? "Consolas" : s.FontFamily;
            var weight = Enum.TryParse<FontWeight>(s.FontWeight, true, out var w) ? w : FontWeight.Bold;
            var style = Enum.TryParse<FontStyle>(s.FontStyle, true, out var st) ? st : FontStyle.Normal;
            Typeface = new Typeface(new FontFamily(family + ", Menlo, DejaVu Sans Mono, Courier New, monospace"), style, weight);
            Size = s.FontSize > 0 ? s.FontSize : 13;
            var sample = Make("A", Brushes.Black);
            CharWidth = sample.WidthIncludingTrailingWhitespace;
            LineHeight = Math.Round(sample.Height);
        }

        FormattedText Make(string text, IBrush brush) =>
            new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface, Size, brush);

        public FormattedText Text(string text, IBrush brush)
        {
            if (!cache.TryGetValue((text, brush), out var ft))
            {
                if (cache.Count > 4000) cache.Clear();
                ft = Make(text, brush);
                cache[(text, brush)] = ft;
            }
            return ft;
        }

        /// <summary>A column's width for a number of digits (Font.GetWidth: a character more than the digits).</summary>
        public double Width(int digits) => CharWidth * (digits + 1);

        /// <summary>The advance of each character (monospaced: the same for all).</summary>
        public double[] AdvanceWidths(string text) => Enumerable.Repeat(CharWidth, text?.Length ?? 0).ToArray();
    }
}
