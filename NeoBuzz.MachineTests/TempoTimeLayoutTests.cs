// UX8 (#247, BP-5): the one tempo-time layout (UX33: the line's room only under the knob, +24 px). One compact line hangs under
// the knob (the Free | Sync switch and, in Sync, the Feel), and the line has the same room whether the Feel shows or not, so the knob never
// moves. The geometry is the toolkit-free TempoTimeLayout (Core/TimingModel.cs), which the control lays itself out by.

using NeoBuzz.Editor;
using NUnit.Framework;

namespace NeoBuzz.MachineTests
{
    public class TempoTimeLayoutTests
    {
        [Test]
        public void TheControlCostsTheLineUnderTheKnobAndNothingAbove()
        {
            // UX33: +24 px of height over a plain knob (it was +48 with the line's room reserved above the knob as well).
            double knob = new KnobModel(54).Height;
            Assert.That(TempoTimeLayout.Height(knob) - knob, Is.EqualTo(24).Within(1e-9));
            Assert.That(TempoTimeLayout.KnobTop(TempoTimeLayout.Height(knob), knob), Is.EqualTo(0).Within(1e-9), "the knob stands at the top");
        }

        [Test]
        public void ATallerNeighbourKeepsTheKnobAndItsLineTogetherAndCentred()
        {
            double knob = new KnobModel(54).Height;
            double row = TempoTimeLayout.Height(knob) + 40;
            double top = TempoTimeLayout.KnobTop(row, knob);
            Assert.That(top, Is.EqualTo(20).Within(1e-9));
            Assert.That(TempoTimeLayout.LineTop(row, knob) + TempoTimeLayout.LineHeight, Is.EqualTo(row - 20).Within(1e-9));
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
