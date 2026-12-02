// UX9 (#247, BP-13, B-006): the strip over an editor's pages. A tab may carry an on/off dot: a click on the dot is the dot's, a click on
// the name opens the page; a tab that is off is drawn dimmed with an open dot; the first page shown is the first that is on; and the
// strip's rule runs the whole width it is given. Layout, hit-testing and drawing are the toolkit-free PageStrip.

using System.Collections.Generic;
using System.Linq;
using NeoBuzz.Editor;
using NUnit.Framework;

namespace NeoBuzz.MachineTests
{
    public class PageStripTests
    {
        static readonly string[] Names = { "Stutter", "Repeat", "Gate" };

        sealed class Recorder : INeoCanvas
        {
            public readonly List<(NeoPoint From, NeoPoint To)> Lines = new();
            public readonly List<(string Text, NeoColor Color)> Texts = new();
            public readonly List<(NeoPoint Centre, NeoFill Fill, NeoStroke Stroke)> Dots = new();
            public double MeasureText(string text, double size, bool bold = false) => text.Length * size * 0.55;
            public void Line(NeoPoint from, NeoPoint to, NeoStroke stroke) => Lines.Add((from, to));
            public void Rect(NeoRect rect, NeoFill fill, NeoStroke stroke, double radius = 0) { }
            public void Ellipse(NeoPoint centre, double radiusX, double radiusY, NeoFill fill, NeoStroke stroke) => Dots.Add((centre, fill, stroke));
            public void Arc(NeoPoint centre, double radius, double fromDegrees, double toDegrees, NeoStroke stroke) { }
            public void Path(NeoPath path, NeoFill fill, NeoStroke stroke) { }
            public void Text(string text, double x, double y, double size, NeoColor color, bool bold = false, NeoAlign align = NeoAlign.Left, double maxWidth = 0) => Texts.Add((text, color));
            public void PushClip(NeoRect rect, double radius = 0) { }
            public void PopClip() { }
        }

        static PageStrip Strip(params bool[] dots) => new PageStrip(Names, new Recorder(), dots);

        [Test]
        public void AClickOnATabsDotSwitchesItAndAClickOnItsNameOpensIt()
        {
            var s = Strip(true, true, true);
            for (int i = 0; i < Names.Length; i++)
            {
                var t = s.Tab(i);
                double y = t.Y + t.Height / 2;
                Assert.That(s.DotAt(s.DotCentre(i).X, y), Is.EqualTo(i), "the dot switches tab " + i);
                Assert.That(s.TabAt(s.DotCentre(i).X, y), Is.EqualTo(i), "and is in the tab");
                double nameX = t.X + PageStrip.DotZone + (t.Width - PageStrip.DotZone) / 2;
                Assert.That(s.DotAt(nameX, y), Is.EqualTo(-1), "the name is not the dot");
                Assert.That(s.TabAt(nameX, y), Is.EqualTo(i), "the name opens tab " + i);
            }
        }

        [Test]
        public void ATabWithoutADotHasNoDotToHitAndIsNarrower()
        {
            var plain = new PageStrip(Names, new Recorder());
            var mixed = Strip(false, true, false);
            Assert.That(mixed.HasDot(1), Is.True);
            Assert.That(mixed.HasDot(0), Is.False);
            Assert.That(mixed.DotAt(mixed.Tab(0).X + 3, 10), Is.EqualTo(-1), "no dot on a plain tab");
            Assert.That(mixed.Tab(0).Width, Is.EqualTo(plain.Tab(0).Width));
            Assert.That(mixed.Tab(1).Width, Is.GreaterThan(plain.Tab(1).Width), "a dot takes room");
            Assert.That(plain.DotAt(plain.Tab(1).X + 3, 10), Is.EqualTo(-1));
        }

        [Test]
        public void TheFirstPageShownIsTheFirstThatIsOn()
        {
            var dots = new[] { true, true, true };
            Assert.That(PageStrip.FirstOn(dots, new[] { false, false, true }), Is.EqualTo(2));
            Assert.That(PageStrip.FirstOn(dots, new[] { false, true, true }), Is.EqualTo(1));
            Assert.That(PageStrip.FirstOn(dots, new[] { true, false, false }), Is.EqualTo(0));
            Assert.That(PageStrip.FirstOn(dots, new[] { false, false, false }), Is.EqualTo(0), "none on: the first");
            Assert.That(PageStrip.FirstOn(new[] { true, false, true }, new[] { false, false, false }), Is.EqualTo(1), "a page without a dot is always on");
            Assert.That(PageStrip.FirstOn(null, new[] { false, false }), Is.EqualTo(0), "no dots: all on");
        }

        [Test]
        public void ATabThatIsOffIsDimmedAndItsDotIsOpen()
        {
            var s = Strip(true, true, true);
            var c = new Recorder();
            s.Draw(c, 400, 0, -1, NeoColor.FromRgb(0x4F, 0xC3, 0xA1), new[] { true, false, true });
            var text = c.Texts.ToDictionary(t => t.Text, t => t.Color);
            Assert.That(text["Repeat"].A, Is.LessThan(text["Gate"].A), "off is dimmed");
            Assert.That(text["Repeat"].A, Is.EqualTo((byte)System.Math.Round(255 * Tokens.DimmedOpacity)));
            Assert.That(text["Gate"].A, Is.EqualTo(255), "on is not");
            Assert.That(c.Dots.Count, Is.EqualTo(3));
            Assert.That(c.Dots[0].Fill.IsVisibleFill(), Is.True, "an on dot is filled");
            Assert.That(c.Dots[1].Fill.IsVisibleFill(), Is.False, "an off dot is open");
            Assert.That(c.Dots[1].Stroke.Width, Is.GreaterThan(0));
        }

        [Test]
        public void ATabWithoutADotIsNeverDimmedWhateverTheStateSays()
        {
            var s = Strip(false, false, false);
            var c = new Recorder();
            s.Draw(c, 400, 0, -1, NeoColor.FromRgb(0x4F, 0xC3, 0xA1), new[] { false, false, false });
            Assert.That(c.Texts.All(t => t.Color.A == 255), Is.True);
            Assert.That(c.Dots, Is.Empty);
        }

        [Test]
        public void TheStripsRuleSpansTheWidthItIsGiven()
        {
            var s = Strip(true, true, true);
            foreach (double width in new[] { 900.0, 640.0 })
            {
                var c = new Recorder();
                s.Draw(c, width, 0, -1, NeoColor.FromRgb(0x4F, 0xC3, 0xA1), new[] { true, true, true });
                var rule = c.Lines.Single();
                Assert.That(rule.From.X, Is.EqualTo(0));
                Assert.That(rule.To.X, Is.EqualTo(width), "the rule runs under the whole page");
                Assert.That(rule.From.Y, Is.EqualTo(rule.To.Y));
            }
            var narrow = new Recorder();
            s.Draw(narrow, 10, 0, -1, NeoColor.FromRgb(0x4F, 0xC3, 0xA1));
            Assert.That(narrow.Lines.Single().To.X, Is.EqualTo(s.Width), "never shorter than the tabs");
        }
    }

    static class FillExtensions
    {
        public static bool IsVisibleFill(this NeoFill f) => f.Color.IsVisible;
    }
}
