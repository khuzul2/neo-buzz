using System.Diagnostics;
using NeoBuzz.Amp;
using NeoBuzz.Dsp;
using NeoBuzz.MachineTests.AmpReference;
using static NeoBuzz.MachineTests.AmpRig;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// AMP2p (issue #231): the Circuit engine is never slower than the wave-80 solvers (the renamed copy in AmpReferenceCore.cs), at 1, 2, 3 and 4 Tube stages, with the Simple and the
    /// Push-pull power amp, and on every factory preset as saved. Both engines render the same material in the same process, alternating, each chunk at its fastest of several
    /// reps; the figure is the product's time over the reference's, so it holds on any processor. The gate is 1.03: 3 % for timing noise.
    /// </summary>
    [TestFixture]
    public class NeoAmpStageCostTests
    {
        const int Block = 256;
        const int ChunkBlocks = 16;
        const int Reps = 9;
        const double Allowed = 1.03;

        static AmpEngine EngineWith(ParamValues v, bool reference)
        {
            var e = reference ? new AmpEngine(v, null, () => new ReferenceCircuitCore()) : new AmpEngine(v, null);
            e.SetSampleRate(Rate);
            e.BuildNow();
            return e;
        }

        /// <summary>The product's time over the reference's for the same settings (below 1: the product is faster).</summary>
        static double Ratio(Func<ParamValues> make, float[] x)
        {
            var eNew = EngineWith(make(), false);
            var eOld = EngineWith(make(), true);
            var l = new float[Block]; var r = new float[Block];
            int blocks = (x.Length - Block) / Block;
            blocks -= blocks % ChunkBlocks;
            int chunks = blocks / ChunkBlocks;
            void Chunk(AmpEngine e, int c)
            {
                for (int b = 0; b < ChunkBlocks; b++)
                {
                    int pos = (c * ChunkBlocks + b) * Block;
                    Array.Copy(x, pos, l, 0, Block); Array.Copy(x, pos, r, 0, Block);
                    e.Process(l, r, Block);
                }
            }
            for (int c = 0; c < Math.Min(chunks, 96); c++) { Chunk(eNew, c); Chunk(eOld, c); }   // warm: both settled, caches and the tiers of the JIT
            var bestNew = new double[chunks]; var bestOld = new double[chunks];
            Array.Fill(bestNew, double.MaxValue); Array.Fill(bestOld, double.MaxValue);
            for (int rep = 0; rep < Reps; rep++)
                for (int c = 0; c < chunks; c++)
                {
                    long t0, t1, t2;
                    if (((rep + c) & 1) == 0) { t0 = Stopwatch.GetTimestamp(); Chunk(eNew, c); t1 = Stopwatch.GetTimestamp(); Chunk(eOld, c); t2 = Stopwatch.GetTimestamp(); bestNew[c] = Math.Min(bestNew[c], t1 - t0); bestOld[c] = Math.Min(bestOld[c], t2 - t1); }
                    else { t0 = Stopwatch.GetTimestamp(); Chunk(eOld, c); t1 = Stopwatch.GetTimestamp(); Chunk(eNew, c); t2 = Stopwatch.GetTimestamp(); bestOld[c] = Math.Min(bestOld[c], t1 - t0); bestNew[c] = Math.Min(bestNew[c], t2 - t1); }
                }
            return bestNew.Sum() / bestOld.Sum();
        }

        static ParamValues Settings(int power, int stages) => Values(s =>
        {
            Voicing(s, 4); Cabinet(s, 3); Set(s, P.Gain, 30); s.Set(P.Quality, 1); s.Set(P.Mic2, 1);
            s.Set(P.Preamp, 1); s.Set(P.PowerAmp, power); s.Set(P.CabModel, 0); s.Set(P.TubeStages, stages);
        });

        [Test]
        public void EveryTubeStageCountIsNeverSlowerThanTheWave80SolversWithBothPowerAmps()
        {
            var x = AmpSources.Chords(2.0, 0.25);
            var lines = new List<string>();
            double worst = 0;
            for (int power = 0; power < 2; power++)
                for (int stages = 0; stages < 4; stages++)
                {
                    int p = power, s = stages;
                    double ratio = Ratio(() => Settings(p, s), x);
                    worst = Math.Max(worst, ratio);
                    lines.Add($"{s + 1} stage{(s == 0 ? "" : "s")} {(p == 0 ? "Simple" : "Push-pull")} {ratio:0.000}");
                }
            Measure.Report($"Neo Amp cost against the wave-80 solvers (product time over reference time, Lead at 4x, two microphones, Tube preamp; gate {Allowed}): {string.Join("; ", lines)}; worst {worst:0.000}");
            Assert.That(worst, Is.LessThan(Allowed), string.Join("; ", lines));
        }

        [Test]
        public void EveryFactoryPresetAsSavedIsNeverSlowerThanTheWave80Solvers()
        {
            var presets = PresetTests.AllPresets().Where(q => q.Machine == "Neo Amp").Select(q => q.Preset).ToList();
            var lines = new List<string>();
            double worst = 0;
            foreach (var preset in presets)
            {
                var x = AmpSources.ForPreset(preset, 2.0);
                double ratio = Ratio(() =>
                {
                    var p = PresetTests.AllPresets().First(q => q.Machine == "Neo Amp" && q.Preset == preset);
                    var v = new ParamValues(Params.Table);
                    foreach (var kv in p.Values) if (kv.Key >= 0) v.Set(kv.Key, kv.Value);
                    return v;
                }, x);
                worst = Math.Max(worst, ratio);
                lines.Add($"{preset} {ratio:0.000}");
            }
            Measure.Report($"Neo Amp cost against the wave-80 solvers on every factory preset as saved (product time over reference time; gate {Allowed}): {string.Join("; ", lines)}; worst {worst:0.000}");
            Assert.That(worst, Is.LessThan(Allowed), string.Join("; ", lines));
        }
    }
}
