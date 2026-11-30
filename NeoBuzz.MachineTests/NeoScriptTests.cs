// Neo Script's gates (docs/specs/neo-script.md §9).
using NeoBuzz.Dsp;
using NeoBuzz.Script;

namespace NeoBuzz.MachineTests
{
    [TestFixture]
    public class NeoScriptTests
    {
        const string Floor = @"
grid: 1/16
on_step:
  - every: 4
    do:
      - note: {pitch: C1, vel: 110, len: 0.5}
";

        [Test]
        public void ASimpleScriptPlaysOnTheGrid()
        {
            var rig = new ScriptRig(Floor);
            rig.RunBars(2);
            var ons = rig.Ons.ToList();
            Assert.That(ons.Count, Is.EqualTo(8));
            Assert.That(ons.Select(o => o.Note).Distinct(), Is.EqualTo(new[] { 36 }));
            // 120 bpm at 48 kHz: a beat is 24000 samples; every fourth sixteenth is a beat
            Assert.That(ons.Select(o => o.At), Is.EqualTo(Enumerable.Range(0, 8).Select(i => (long)i * 24000)));
            Assert.That(ScriptRig.Balance(rig.Log), Is.Empty);
        }
    }
}
