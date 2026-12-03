// Fork (docs/specs/ui-gallery.md section 8): the gallery's two checks find what they say they find, and leave the rest alone (UX1).

using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Threading;

namespace ReBuzz.Studio.Tests
{
    using Control = Avalonia.Controls.Control;

    public class GalleryChecksTests
    {
        static Window Show(params Control[] content)
        {
            var panel = new StackPanel { Spacing = 8, Margin = new Thickness(10) };
            foreach (var c in content) panel.Children.Add(c);
            var w = new Window { Width = 400, Height = 300, Content = panel };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            return w;
        }

        [AvaloniaTest]
        public void TrimmedButtonAndComboBoxTextIsFound_FittingTextIsNot()
        {
            var cramped = new Button { Width = 30, Content = "A caption far too long for it" };
            var roomy = new Button { Content = "OK" };
            var combo = new ComboBox { Width = 50, ItemsSource = new[] { "A wide choice of text" }, SelectedIndex = 0 };
            var w = Show(cramped, roomy, combo);
            try
            {
                var found = GalleryTests.TrimmedTexts(w);
                Assert.That(found.Any(f => f.StartsWith("Button 'A caption")), Is.True, "the cramped button: " + string.Join(", ", found));
                Assert.That(found.Any(f => f.StartsWith("ComboBox 'A wide choice")), Is.True, "the narrow combo box: " + string.Join(", ", found));
                Assert.That(found.Any(f => f.Contains("'OK'")), Is.False, "a button with room is not reported");
            }
            finally { w.Close(); }
        }

        [AvaloniaTest]
        public void FittingButtonsAndComboBoxesReportNothing()
        {
            var w = Show(new Button { Content = "Add machine" }, new ComboBox { Width = 200, ItemsSource = new[] { "Any" }, SelectedIndex = 0 });
            try { Assert.That(GalleryTests.TrimmedTexts(w), Is.Empty); }
            finally { w.Close(); }
        }

        [AvaloniaTest]
        public void AButtonWhoseTextHasGlyphsFromAnotherFontAndFitsItsOwnWidthIsNotReported_OneJustNarrowerIs()
        {
            // UX55 (shot 037): "Convert to MIDI ▾", "▾", "∿" and "M" are whole buttons. The check lays the text out as the control does.
            var texts = new[] { "Convert to MIDI ▾", "Choose a parameter ▾", "▾", "∿", "M" };
            var natural = texts.Select(x => new Button { Content = x, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left }).ToArray();
            var w = Show(natural);
            try { Assert.That(GalleryTests.TrimmedTexts(w), Is.Empty, "buttons at their natural width"); }
            finally { w.Close(); }
            var probe = new Button { Content = "Convert to MIDI ▾" };
            probe.Measure(Size.Infinity);
            var tight = new Button { Content = "Convert to MIDI ▾", Width = probe.DesiredSize.Width - 14, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
            w = Show(tight);
            try { Assert.That(GalleryTests.TrimmedTexts(w), Has.Some.StartsWith("Button 'Convert to MIDI"), "14 points too narrow is reported"); }
            finally { w.Close(); }
        }

        [AvaloniaTest]
        public void AKnobLabelDrawnCutIsReported_AWrappedOrFittingOneIsNot()
        {
            // UX55 (shot 450): "Accent level" at 63 of 64 points was kept on one line by the wrap and then cut by the draw ("Accent le…").
            NeoBuzz.Editor.Knob Make(string label, double max, double width)
            {
                var k = new NeoBuzz.Editor.Knob(new NeoBuzz.Editor.NeoColor(0xFFFF8040)) { MaxLabelWidth = max, Label = label };
                k.Width = width;
                return k;
            }
            var canvas = new NeoBuzz.Editor.AvaloniaCanvas(new Border());
            double wide = canvas.MeasureText("Accent level", NeoBuzz.Editor.KnobModel.LabelSize);
            var old = Make("Accent level", wide + 1, wide + 2);            // the old rule: wraps only above the width, draws cut at two points less
            var fixedKnob = Make("Accent level", wide - 1, wide + 1);       // the rule now: wraps before it would be cut
            var shortOne = Make("Gain", 62, 64);
            var w = Show(old, fixedKnob, shortOne);
            try
            {
                var found = GalleryTests.TrimmedTexts(w);
                Assert.That(GalleryTests.CutKnobLabel(old), Is.EqualTo("Accent level"), "cut on one line");
                Assert.That(found, Has.Some.EqualTo("Knob 'Accent level'"));
                Assert.That(fixedKnob.LabelLines, Has.Length.EqualTo(2), "it wraps instead");
                Assert.That(GalleryTests.CutKnobLabel(fixedKnob), Is.Null);
                Assert.That(GalleryTests.CutKnobLabel(shortOne), Is.Null);
            }
            finally { w.Close(); }
        }

        [AvaloniaTest]
        public void TheDefaultAccentPixelIsFound_OtherBluesAreNot()
        {
            var accent = Show(new Border { Width = 40, Height = 40, Background = new SolidColorBrush(Color.FromRgb(0x00, 0x78, 0xD7)) });
            var other = Show(new Border { Width = 40, Height = 40, Background = new SolidColorBrush(Color.FromRgb(0x1F, 0x5F, 0xA8)) });
            try
            {
                Assert.That(GalleryTests.AccentPixels(accent.CaptureRenderedFrame()!).Count, Is.GreaterThan(0), "#0078D7 is found");
                Assert.That(GalleryTests.AccentPixels(other.CaptureRenderedFrame()!).Count, Is.EqualTo(0), "#1F5FA8 is not");
            }
            finally { accent.Close(); other.Close(); }
        }
    }
}
