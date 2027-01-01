using NeoBuzz.Dsp;
using NeoBuzz.Fm6;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// Factory presets named for a tone with overtones keep it while a note is held (issue #363): their modulators once fell so far after the first
    /// moment that a saw lead or a growl went on as a plain sine.
    /// </summary>
    [TestFixture]
    public class Fm6PresetCharacterTests
    {
        [TestCase("Lead — Saw Lead", 64)]
        [TestCase("Lead — FM Bright Hook", 64)]
        [TestCase("Bass — FM Growl Mono", 36)]
        [TestCase("Bass — FM Wide Growl Unison", 36)]
        public void AHeldNoteKeepsItsOvertones(string preset, int note)
        {
            var v = Fm6WavesPack.Presets().Single(p => p.Name == preset).Values;
            // 1.5 s held at 110 BPM; the overtones over 0.5 to 1.5 s, so a slow movement of the tone counts as a whole.
            var (l, _) = Fm6WavesPack.Play(new FmEngine(v), new[] { (0.0, 2.75, note, 0.8f) }, 2.75);
            double hz = 440 * Math.Pow(2, (note - 69) / 12.0), below = 0, above = 0;
            for (int h = 1; h <= 10; h++)
            {
                double p = 0;
                for (int start = 24000; start + 4800 <= l.Length; start += 4800) p += Power(l, start, 4800, hz * h);
                if (h == 1) below = p; else above += p;
            }
            double db = 10 * Math.Log10(above / below);
            Measure.Report($"{preset}: overtones {db:F1} dB against the fundamental while held");
            Assert.That(db, Is.GreaterThan(-9));
        }

        static double Power(float[] x, int start, int n, double hz)
        {
            double re = 0, im = 0, w = 2 * Math.PI * hz / 48000;
            for (int i = 0; i < n; i++)
            {
                double h = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / n);
                re += x[start + i] * h * Math.Cos(w * i);
                im += x[start + i] * h * Math.Sin(w * i);
            }
            return re * re + im * im;
        }
    }
}
