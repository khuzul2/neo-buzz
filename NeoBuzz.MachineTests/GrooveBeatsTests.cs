#nullable disable
using NeoBuzz.Dsp;
using NeoBuzz.Groove;

namespace NeoBuzz.MachineTests
{
    /// <summary>Neo Groove, "Grid from: Beats" (docs/specs/neo-groove.md §5): the template of a recording found with auto-warp's beat model.</summary>
    [TestFixture]
    public class GrooveBeatsTests
    {
        const int Rate = 48000;

        /// <summary>A drum loop of our own: kick on beats 1 and 3, snare on 2 and 4 (each its own sound), hat on every sixteenth with the offbeats late by <c>swingStep</c> and a level pattern, 4 bars.</summary>
        static float[] Kit(double bpm, int bars, double swingStep, double[] hatDb, out int length, int leadSamples = 0, bool drums = true)
        {
            double step = 60.0 / bpm * Rate / 4;
            length = (int)Math.Round(step * 16 * bars) + leadSamples;
            var x = new float[length + 8000];
            var rnd = new Random(21);
            var hat = new float[2000];
            for (int i = 0; i < hat.Length; i++) hat[i] = (float)((rnd.NextDouble() * 2 - 1) * Math.Exp(-i / 500.0));
            for (int s = 0; s < 16 * bars; s++)
            {
                int at = leadSamples + (int)Math.Round((s + ((s & 1) == 1 ? swingStep : 0)) * step);
                double amp = 0.25 * PortableMath.Exp10(hatDb[s % 16] / 20);
                for (int i = 0; i < hat.Length && at + i < x.Length; i++) x[at + i] += (float)(amp * hat[i]);
                int pos = s % 16;
                int on = leadSamples + (int)Math.Round(s * step);
                if (drums && (pos == 0 || pos == 8))          // kick: a falling sine
                    for (int i = 0; i < 9000 && on + i < x.Length; i++)
                    {
                        double t = i / (double)Rate, f = 50 + 90 * Math.Exp(-t * 30);
                        x[on + i] += (float)(0.8 * Math.Exp(-t * 14) * Math.Sin(2 * Math.PI * f * t));
                    }
                if (drums && (pos == 4 || pos == 12))         // snare: noise and a 190 Hz body
                    for (int i = 0; i < 7000 && on + i < x.Length; i++)
                    {
                        double t = i / (double)Rate;
                        x[on + i] += (float)(0.5 * Math.Exp(-t * 22) * ((rnd.NextDouble() * 2 - 1) * 0.7 + 0.5 * Math.Sin(2 * Math.PI * 190 * t)));
                    }
            }
            return x;
        }

        static readonly double[] HatDb = { 0, -9, -5, -9, 0, -9, -5, -9, 0, -9, -5, -9, 0, -9, -5, -9 };

        [TestCase(90.0)]
        [TestCase(120.0)]
        public void Beats_ARecordingWithALeadInGivesTheKnownSwingAndAccents(double bpm)
        {
            int lead = (int)(0.37 * Rate);                            // a recording doesn't start on a bar line
            var x = Kit(bpm, 4, 0.2, HatDb, out int length, lead, drums: false);
            var t = GrooveBeats.Analyse(x, length, Rate, 1, 0, 0, out string why);
            Assert.That(t, Is.Not.Null, why);
            double stepMs = 60000.0 / bpm / 4, mean = HatDb.Average();
            for (int s = 0; s < t.Steps; s++)
            {
                double wantMs = (s & 1) == 1 ? 0.2 * stepMs : 0, gotMs = t.Offset[s] / 10000.0 * stepMs;
                Assert.That(Math.Abs(gotMs - wantMs), Is.LessThanOrEqualTo(2.0), $"step {s} offset at {bpm} BPM: {gotMs:0.00} ms against {wantMs:0.00} ms");
                double wantDb = HatDb[s] - mean, gotDb = t.Level[s] / 100.0;
                Assert.That(Math.Abs(gotDb - wantDb), Is.LessThanOrEqualTo(1.0), $"step {s} level at {bpm} BPM: {gotDb:0.00} dB against {wantDb:0.00} dB");
            }
        }

        [TestCase(90.0)]
        [TestCase(120.0)]
        public void Beats_AFullKitKeepsTheOffbeatTiming(double bpm)
        {
            // A kick, a snare and the hats: the hits that fall together are one onset, so their levels are the kit's, but the swung offbeats are where they were.
            var x = Kit(bpm, 4, 0.2, HatDb, out int length, (int)(0.21 * Rate));
            var t = GrooveBeats.Analyse(x, length, Rate, 1, 0, 0, out string why);
            Assert.That(t, Is.Not.Null, why);
            double stepMs = 60000.0 / bpm / 4;
            int checkedSteps = 0;
            for (int s = 1; s < t.Steps; s += 2)
            {
                if (t.Offset[s] == 0 && t.Level[s] == 0) continue;           // a hat the detector merged with the hit before it
                Assert.That(Math.Abs(t.Offset[s] / 10000.0 * stepMs - 0.2 * stepMs), Is.LessThanOrEqualTo(2.0), $"step {s} at {bpm} BPM");
                checkedSteps++;
            }
            Assert.That(checkedSteps, Is.GreaterThanOrEqualTo(6));
        }

        [Test]
        public void Beats_AWaveWithNoBeatsSaysSo()
        {
            var t = GrooveBeats.Analyse(new float[Rate * 5], Rate * 5, Rate, 1, 0, 0, out string why);
            Assert.That(t, Is.Null);
            Assert.That(why, Is.Not.Empty);
        }
    }
}
