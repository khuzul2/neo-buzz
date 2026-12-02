// UX8 (#247, BP-5): the one tempo-time layout. The knob stands where a plain knob stands in the same row, one compact line hangs under
// it (the Free | Sync switch and, in Sync, the Feel), and the line has the same room whether the Feel shows or not, so the knob never
// moves. The geometry is the toolkit-free TempoTimeLayout (Core/TimingModel.cs), which the control lays itself out by.

using NeoBuzz.Editor;
using NUnit.Framework;

namespace NeoBuzz.MachineTests
{
    public class TempoTimeLayoutTests
    {
        // A row of controls gives each the row's height (the tallest's) and centres a plain control in it.
        static double PlainCentre(double rowHeight, double plainHeight) => (rowHeight - plainHeight) / 2 + plainHeight / 2;

        [TestCase(54.0, 46.0)]
        [TestCase(54.0, 40.0)]
        [TestCase(52.0, 46.0)]
        [TestCase(46.0, 46.0)]
        public void ATempoTimeKnobCentreIsAtTheSameYAsAPlainKnobsInOneRow(double tempoDiameter, double plainDiameter)
        {
            double knob = new KnobModel(tempoDiameter).Height;
            double plain = new KnobModel(plainDiameter).Height;
            foreach (bool hasFeel in new[] { false, true })
            {
                double tempo = TempoTimeLayout.Height(knob);
                double row = System.Math.Max(tempo, plain);
                double centre = TempoTimeLayout.KnobTop(row, knob) + knob / 2;
                Assert.That(centre, Is.EqualTo(PlainCentre(row, plain)).Within(1e-9), $"feel {hasFeel}");
                // The tempo-time control is the tallest of a row of knobs, so its own knob is centred in it.
                Assert.That(centre, Is.EqualTo(tempo / 2).Within(1e-9));
            }
        }

        [Test]
        public void ATallerNeighbourDoesNotMoveTheKnobOffTheRowsCentre()
        {
            double knob = new KnobModel(54).Height;
            double row = TempoTimeLayout.Height(knob) + 40;
            Assert.That(TempoTimeLayout.KnobTop(row, knob) + knob / 2, Is.EqualTo(row / 2).Within(1e-9));
        }

        [Test]
        public void TheLineHangsUnderTheKnobInsideTheControlAndNeverMovesIt()
        {
            double knob = new KnobModel(54).Height;
            double h = TempoTimeLayout.Height(knob);
            double top = TempoTimeLayout.KnobTop(h, knob);
            double line = TempoTimeLayout.LineTop(h, knob);
            Assert.That(line, Is.GreaterThanOrEqualTo(top + knob), "under the knob");
            Assert.That(line + TempoTimeLayout.LineHeight, Is.LessThanOrEqualTo(h + 1e-9), "inside the control");
            // The geometry has no input for Free or Sync: the knob's place and the control's size are the same in both.
            Assert.That(TempoTimeLayout.Height(knob), Is.EqualTo(h));
            Assert.That(TempoTimeLayout.LineWidth(true), Is.EqualTo(TempoTimeLayout.SwitchWidth + TempoTimeLayout.FeelGap + TempoTimeLayout.FeelWidth), "the Feel's room is kept when it is hidden in Free");
        }

        [Test]
        public void TheLineIsCentredAndTheControlIsAsWideAsItAndItsKnob()
        {
            double knobWidth = new KnobModel(54).Width;
            foreach (bool hasFeel in new[] { false, true })
            {
                double w = TempoTimeLayout.Width(knobWidth, hasFeel);
                Assert.That(w, Is.GreaterThanOrEqualTo(knobWidth));
                Assert.That(w, Is.GreaterThanOrEqualTo(TempoTimeLayout.LineWidth(hasFeel)));
                Assert.That(TempoTimeLayout.LineLeft(w, hasFeel) * 2 + TempoTimeLayout.LineWidth(hasFeel), Is.EqualTo(w).Within(1e-9), "centred");
                Assert.That(TempoTimeLayout.LineLeft(w, hasFeel), Is.GreaterThanOrEqualTo(0));
            }
            Assert.That(TempoTimeLayout.Width(0, true), Is.EqualTo(164), "the one-line width the wide layout had");
        }
    }
}
