// Fork (docs/specs/ui-gallery.md section 8): the two checks every gallery shot is run through (UX1), reported per shot in the
// index (the Checks column) and hard failures on a Mac (UX51 deleted their baselines):
//   - trimmed text: a Button or ComboBox whose text is cut off (its text block is narrower than the text, or sticks out of the control);
//   - the default accent: a pixel of exactly #0078D7, the colour a control shows when it was never given the house style.
// A violation fails the test method at its end. The checks are drawn with the Mac gallery's fonts (macOS), so they fail only on a Mac;
// elsewhere they only report.

using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;

namespace ReBuzz.Studio.Tests
{
    using Control = Avalonia.Controls.Control;

    public partial class GalleryTests
    {
        /// <summary>What the checks found on one shot.</summary>
        sealed record ShotChecks(List<string> Trimmed, int AccentPixels, string AccentAt);

        static readonly Dictionary<string, ShotChecks> checkResults = new();
        static readonly List<string> ratchetNew = new();
        static int ratchetBefore;

        /// <summary>The checks fail only where their fonts are: the Mac's gallery (macOS fonts), in the default Mac naming.</summary>
        static bool RatchetOn => System.OperatingSystem.IsMacOS() && Prefix == "mac";

        /// <summary>The text of a text block. Only reads Text: asking for Inlines makes a text block that has none, which changes how it is drawn.</summary>
        static string TextOf(TextBlock tb) => tb.Text ?? "";

        /// <summary>The Buttons and ComboBoxes of a window whose text does not fit ("Button 'Add Machine…'"), and the knobs whose label is drawn cut ("Knob 'Accent level'").</summary>
        internal static List<string> TrimmedTexts(TopLevel top)
        {
            var found = new List<string>();
            var window = new Rect(top.ClientSize);
            foreach (var c in top.GetVisualDescendants().OfType<Control>())
            {
                if (c is not (Button or ComboBox) || !c.IsEffectivelyVisible || c.Bounds.Width < 1 || c.Bounds.Height < 1) continue;
                if (c.TranslatePoint(new Point(0, 0), top) is not { } origin) continue;
                var box = new Rect(origin, c.Bounds.Size);
                if (!window.Intersects(box)) continue;
                string kind = c is ComboBox ? "ComboBox" : "Button";
                foreach (var tb in c.GetVisualDescendants().OfType<TextBlock>())
                {
                    string text = TextOf(tb);
                    if (string.IsNullOrWhiteSpace(text) || !tb.IsEffectivelyVisible || tb.Bounds.Width < 1) continue;
                    double room = tb.Bounds.Width - tb.Padding.Left - tb.Padding.Right;
                    bool cut;
                    // UX55: measured by laying out a text block just like this one (same fonts and the same glyph fallback), not by FormattedText: that
                    // one measured "▾", "∿" and "M" wider than the control draws them, so whole buttons were reported as trimmed (shot 037).
                    var probe = new TextBlock
                    {
                        Text = text, FontFamily = tb.FontFamily, FontSize = tb.FontSize, FontStyle = tb.FontStyle, FontWeight = tb.FontWeight,
                        FontStretch = tb.FontStretch, LetterSpacing = tb.LetterSpacing, TextWrapping = tb.TextWrapping,
                    };
                    if (tb.TextWrapping == TextWrapping.NoWrap)
                    {
                        probe.Measure(Size.Infinity);
                        cut = probe.DesiredSize.Width > room + 0.5;
                    }
                    else
                    {
                        probe.Measure(new Size(System.Math.Max(1, room), double.PositiveInfinity));
                        cut = probe.DesiredSize.Height > tb.Bounds.Height - tb.Padding.Top - tb.Padding.Bottom + 0.5;
                    }
                    if (!cut && tb.TranslatePoint(new Point(0, 0), top) is { } at)
                        cut = at.X + tb.Bounds.Width > box.Right + 0.5 || at.X < box.X - 0.5;
                    if (cut)
                    {
                        string item = $"{kind} '{text.Replace('\n', ' ').Replace('|', '/')}'";
                        if (!found.Contains(item)) found.Add(item);
                    }
                }
            }
            foreach (var knob in top.GetVisualDescendants().OfType<NeoBuzz.Editor.Knob>())
            {
                if (!knob.IsEffectivelyVisible || knob.Bounds.Width < 1 || knob.Bounds.Height < 1) continue;
                if (knob.TranslatePoint(new Point(0, 0), top) is not { } origin || !window.Intersects(new Rect(origin, knob.Bounds.Size))) continue;
                if (CutKnobLabel(knob) is { } label)
                {
                    string item = $"Knob '{label.Replace('|', '/')}'";
                    if (!found.Contains(item)) found.Add(item);
                }
            }
            return found;
        }

        /// <summary>
        /// The label of a knob that is drawn cut with an ellipsis (UX55): a line wider than the room the knob gives it (KnobModel's own rule: its
        /// MaxLabelWidth, and two points less than its width); null when every line fits. A knob without a MaxLabelWidth is as wide as its label.
        /// </summary>
        internal static string CutKnobLabel(NeoBuzz.Editor.Knob knob)
        {
            if (double.IsPositiveInfinity(knob.MaxLabelWidth)) return null;
            double cut = System.Math.Max(1, System.Math.Min(knob.MaxLabelWidth, knob.Bounds.Width - 2));
            var canvas = new NeoBuzz.Editor.AvaloniaCanvas(knob);
            var lines = knob.LabelLines.Length > 1 || knob.LabelLines[0] == knob.Label ? knob.LabelLines : new[] { knob.Label ?? "" };
            return lines.Any(l => canvas.MeasureText(l, NeoBuzz.Editor.KnobModel.LabelSize) > cut + 0.05) ? knob.Label : null;       // no wider tolerance: the draw cuts at the width itself, even by a fraction of a point
        }

        /// <summary>How many pixels of the frame are exactly #0078D7 (opaque), and where the first is.</summary>
        internal static (int Count, string At) AccentPixels(Bitmap frame)
        {
            if (frame is not WriteableBitmap wb) return (0, "");
            using var fb = wb.Lock();
            int w = fb.Size.Width, h = fb.Size.Height;
            bool bgra = fb.Format == PixelFormat.Bgra8888;
            if (!bgra && fb.Format != PixelFormat.Rgba8888) return (0, "");
            byte first = bgra ? (byte)0xD7 : (byte)0x00, last = bgra ? (byte)0x00 : (byte)0xD7;
            var row = new byte[fb.RowBytes];
            int count = 0;
            string at = "";
            for (int y = 0; y < h; y++)
            {
                Marshal.Copy(fb.Address + y * fb.RowBytes, row, 0, fb.RowBytes);
                for (int x = 0; x < w; x++)
                {
                    int i = x * 4;
                    if (row[i] == first && row[i + 1] == 0x78 && row[i + 2] == last && row[i + 3] == 0xFF)
                    {
                        if (count == 0) at = $"{x / (double)Scale:0},{y / (double)Scale:0}";
                        count++;
                    }
                }
            }
            return (count, at);
        }

        /// <summary>Runs both checks on a shot's window(s) and frame(s), records the result, ratchets it, and returns the index's text for it.</summary>
        static string Check(string id, params (TopLevel Top, Bitmap Frame)[] parts)
        {
            var trimmed = new List<string>();
            int pixels = 0;
            string at = "";
            foreach (var (top, frame) in parts)
            {
                foreach (var t in TrimmedTexts(top)) if (!trimmed.Contains(t)) trimmed.Add(t);
                var (n, where) = AccentPixels(frame);
                if (n > 0 && pixels == 0) at = where;
                pixels += n;
            }
            checkResults[id] = new ShotChecks(trimmed, pixels, at);
            if (RatchetOn)
            {
                foreach (var t in trimmed) ratchetNew.Add($"{Prefix}-{id}: trimmed text, {t}");
                if (pixels > 0) ratchetNew.Add($"{Prefix}-{id}: {pixels} pixel(s) of #0078D7, the first at {at} pt");
            }
            return Describe(checkResults[id]);
        }

        static string Describe(ShotChecks c)
        {
            string trimmed = c.Trimmed.Count == 0 ? "trimmed text: none" : $"trimmed text: {c.Trimmed.Count} ({string.Join("; ", c.Trimmed.Take(6))}{(c.Trimmed.Count > 6 ? "; …" : "")})";
            string accent = c.AccentPixels == 0 ? "#0078D7: none" : $"#0078D7: {c.AccentPixels} px, first at {c.AccentAt} pt";
            return trimmed + ". " + accent + ".";
        }
    }
}
