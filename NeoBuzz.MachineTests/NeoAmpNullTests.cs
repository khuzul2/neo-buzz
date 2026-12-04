using NeoBuzz.Amp;
using NeoBuzz.Dsp;
using NeoBuzz.MachineTests.AmpReference;
using static NeoBuzz.MachineTests.AmpRig;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// AMP2p (issue #231): the Circuit engine's solvers were made cheaper without changing the sound. The old solvers (the Circuit core of wave 80, AmpReferenceCore.cs and
    /// AmpReferenceTubes.cs: a renamed copy, never edited) render the same engine beside the product's: every factory preset, every one of the 8 section mixes, at 2x, 4x
    /// and 8x, on the preset's own source. The difference must be under -80 dB of the signal (difference energy over signal energy) and its peak under -90 dBFS. No audio is stored.
    /// </summary>
    [TestFixture]
    public class NeoAmpNullTests
    {
        const double Seconds = 1.5;
        static readonly string[] MixNames = { "Shaped + Simple + Designed", "Tube + Simple + Designed", "Shaped + Push-pull + Designed", "Tube + Push-pull + Designed",
            "Shaped + Simple + Physical", "Tube + Simple + Physical", "Shaped + Push-pull + Physical", "Tube + Push-pull + Physical" };

        static AmpEngine EngineWith(ParamValues v, bool reference)
        {
            var e = reference ? new AmpEngine(v, null, () => new ReferenceCircuitCore()) : new AmpEngine(v, null);
            e.SetSampleRate(Rate);
            e.BuildNow();
            return e;
        }

        /// <summary>Energy ratio in dB of the difference over the signal, the difference's peak in dBFS, and whether every sample is the same.</summary>
        static (double RatioDb, double PeakDb, bool Same) Compare(float[] a, float[] b)
        {
            double es = 0, ed = 0, peak = 0;
            bool same = true;
            for (int i = 0; i < a.Length; i++)
            {
                double d = (double)a[i] - b[i];
                es += (double)b[i] * b[i]; ed += d * d;
                peak = Math.Max(peak, Math.Abs(d));
                if (a[i] != b[i]) same = false;
            }
            return (10 * Math.Log10((ed + 1e-300) / (es + 1e-300)), 20 * Math.Log10(peak + 1e-300), same);
        }

        [Test]
        public void EveryFactoryPresetInEveryMixAt2x4xAnd8xRendersAsTheWave80SolversDid()
        {
            var presets = PresetTests.AllPresets().Where(q => q.Machine == "Neo Amp").Select(q => q.Preset).ToList();
            Assert.That(presets.Count, Is.EqualTo(8));
            var lines = new List<string>();
            double worst = -400, worstPeak = -400;
            int same = 0, total = 0;
            var bit = new List<string>();
            foreach (var preset in presets)
            {
                var x = AmpSources.ForPreset(preset, Seconds);
                for (int mix = 0; mix < 8; mix++)
                    for (int q = 0; q < 3; q++)
                    {
                        ParamValues Make() { var v = NeoAmpLabD.PresetValues(preset, mix); v.Set(P.Quality, q); return v; }
                        var now = Run(EngineWith(Make(), false), x);
                        var old = Run(EngineWith(Make(), true), x);
                        var (ratio, peak, same1) = Compare(now, old);
                        total++;
                        if (same1) { same++; bit.Add($"{preset} / {MixNames[mix]} / {2 << q}x"); }
                        if (ratio > worst) worst = ratio;
                        if (peak > worstPeak) worstPeak = peak;
                        Assert.That(ratio, Is.LessThan(-80), $"{preset}, {MixNames[mix]}, {2 << q}x: the difference over the signal, dB");
                        Assert.That(peak, Is.LessThan(-90), $"{preset}, {MixNames[mix]}, {2 << q}x: the difference's peak, dBFS");
                    }
            }
            Measure.Report($"Neo Amp null against the wave-80 solvers: {total} renders (8 presets x 8 mixes x 2x/4x/8x), {same} bit-identical; worst difference {worst:F1} dB of the signal, worst peak {worstPeak:F1} dBFS (gates -80 dB, -90 dBFS)");
            if (bit.Count > 0 && bit.Count < total) Measure.Report("Bit-identical: " + string.Join("; ", bit));
        }
    }
}
