using NeoBuzz.Dsp;
using NeoBuzz.Split;
using static NeoBuzz.MachineTests.SplitRig;

namespace NeoBuzz.MachineTests
{
    [TestFixture]
    public class NeoSplitGatingTable
    {
        // Prints the pad-alone check for the three Transient presets at three rates and three detector floors (run on any commit that has the engine's SplitGain).
        [Test, Explicit("prints the pad-alone gating table")]
        public void Print()
        {
            foreach (var preset in SplitGating.TransientPresets)
                foreach (int rate in new[] { 44100, 48000, 96000 })
                {
                    var cells = new List<string>();
                    foreach (double floor in new[] { 0.02, 0.005, 0.002 })
                    {
                        var (a, b) = SplitGating.PadAloneClicks(preset, rate, null, floor);
                        cells.Add($"{a}/{b}");
                    }
                    TestContext.Out.WriteLine($"TABLE|{preset}|{rate}|{string.Join("|", cells)}");
                }
        }
    }
}
