#nullable disable
// Neo editor kit, toolkit-free core (docs/specs/cross-platform.md §8.3): the tabs over an editor's
// pages (Pages.cs on WPF and Avalonia), for a machine whose controls don't fit one screen with its
// keyboard under them (Dye Essence, docs/specs/dye-essence.md §8). Layout, hit-testing and drawing;
// the toolkit controls hold the selection and route the pointer here.
//
// UX9 (BP-13): the strip is the one way an editor's pages are switched, and its rule runs the whole width of the page under it. A tab
// may carry its own on/off dot (a mode or a section that can be switched off, as in Neo Chop and Neo Prism): the dot switches it, the
// name opens its page, and a tab that is off is dimmed.

using System;

namespace NeoBuzz.Editor
{
    /// <summary>A row of tabs, one per page, named; the page shown lit in the accent and underlined; a tab may have a dot that switches its page on and off.</summary>
    internal sealed class PageStrip
    {
        public const double Height = 28, TextSize = 12, Padding = 14, Gap = 2;
        /// <summary>The room a tab's dot takes at its left (the dot, and a margin each side): clicks in it switch the page, clicks on the rest open it.</summary>
        public const double DotZone = 24, DotRadius = 4;
        readonly string[] names;
        readonly bool[] dots;
        readonly double[] lefts, widths;

        /// <param name="dots">Which tabs carry an on/off dot; null: none.</param>
        public PageStrip(string[] names, INeoTextMeasure measure, bool[] dots = null)
        {
            this.names = names ?? Array.Empty<string>();
            this.dots = new bool[this.names.Length];
            if (dots != null) Array.Copy(dots, this.dots, Math.Min(dots.Length, this.dots.Length));
            lefts = new double[this.names.Length];
            widths = new double[this.names.Length];
            double x = 0;
            for (int i = 0; i < this.names.Length; i++)
            {
                // Measured bold, as the page shown draws it, so a tab keeps its width when it lights.
                widths[i] = Math.Ceiling(measure.MeasureText(this.names[i], TextSize, bold: true)) + 2 * Padding + (this.dots[i] ? DotZone - Padding : 0);
                lefts[i] = x;
                x += widths[i] + Gap;
            }
            Width = Math.Max(0, x - Gap);
        }

        public int Count => names.Length;

        /// <summary>The tabs' width together.</summary>
        public double Width { get; }

        public string Name(int i) => names[i];

        public bool HasDot(int i) => dots[i];

        public NeoRect Tab(int i) => new NeoRect(lefts[i], 0, widths[i], Height - 2);

        /// <summary>The dot's middle in tab <paramref name="i"/> (meaningful when it has one).</summary>
        public NeoPoint DotCentre(int i) => new NeoPoint(lefts[i] + DotZone / 2, (Height - 2) / 2);

        /// <summary>The tab under a point, or −1.</summary>
        public int TabAt(double x, double y)
        {
            if (y < 0 || y >= Height) return -1;
            for (int i = 0; i < names.Length; i++)
                if (x >= lefts[i] && x < lefts[i] + widths[i]) return i;
            return -1;
        }

        /// <summary>The tab whose dot is under a point, or −1 (a point on a tab's name, or on a tab without a dot, is not on a dot).</summary>
        public int DotAt(double x, double y)
        {
            int i = TabAt(x, y);
            return i >= 0 && dots[i] && x < lefts[i] + DotZone ? i : -1;
        }

        /// <summary>The first page that is on (the one an editor opens first), or 0 when none is or no tab has a dot. A tab without a dot is always on.</summary>
        public static int FirstOn(bool[] hasDot, bool[] on)
        {
            for (int i = 0; i < on.Length; i++)
                if (!(hasDot != null && i < hasDot.Length && hasDot[i]) || on[i]) return i;
            return 0;
        }

        /// <param name="width">The strip's width (its line runs under the whole of it, so it is the width of the page under the strip).</param>
        /// <param name="on">Whether each tab's page is on (read for the tabs with a dot); null: all on.</param>
        public void Draw(INeoCanvas c, double width, int selected, int hover, NeoColor accent, bool[] on = null)
        {
            c.Line(new NeoPoint(0, Height - 0.5), new NeoPoint(Math.Max(width, Width), Height - 0.5), new NeoStroke(Palette.PanelEdge, 1));
            byte dim = (byte)Math.Round(255 * Tokens.DimmedOpacity);
            for (int i = 0; i < names.Length; i++)
            {
                var r = Tab(i);
                bool shown = i == selected;
                bool off = dots[i] && on != null && i < on.Length && !on[i];
                if (shown) c.Rect(r, accent.WithAlpha(0x26), NeoStroke.None, 4);
                else if (i == hover) c.Rect(r, Palette.Track, NeoStroke.None, 4);
                if (shown) c.Rect(new NeoRect(r.X, Height - 2, r.Width, 2), accent, NeoStroke.None);
                var text = shown ? accent : Palette.Text;
                if (off) text = text.WithAlpha(dim);
                double textX = r.X + (dots[i] ? DotZone + (r.Width - DotZone) / 2 : r.Width / 2);
                c.Text(names[i], textX, (Height - 2 - 17) / 2, TextSize, text, shown, NeoAlign.Center);
                if (dots[i])
                {
                    var d = DotCentre(i);
                    if (off) c.Ellipse(d, DotRadius, DotRadius, NeoFill.None, new NeoStroke(Palette.DimText, 1.5));
                    else c.Ellipse(d, DotRadius, DotRadius, accent, NeoStroke.None);
                }
            }
        }
    }
}
