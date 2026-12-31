// AUD3-04 (#350): Multi-instance memory footprint and zero audio-thread allocation gates for Dye Essence and all 13 Neo Learn machines.

using System;
using System.Collections.Generic;
using NeoBuzz.Dsp;
using NeoBuzz.DyeEssence;
using NeoBuzz.Learn;
using NeoBuzz.TestSupport;
using NUnit.Framework;
using DyeP = NeoBuzz.DyeEssence.P;

namespace NeoBuzz.MachineTests
{
    [TestFixture]
    public class Aud3DyeMemoryTests
    {
        static void WarmSharedTables()
        {
            for (int i = 0; i < TableBank.Count; i++) TableBank.GetNow(i);
            for (int i = 0; i < SampleSources.Count; i++) SampleSources.GetNow(i);
            for (int i = 0; i < SpectralSources.Count; i++) SpectralSources.GetNow(i);
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(ModalBodies).TypeHandle);
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(HarmonicSets).TypeHandle);
        }

        static long MeasureRetainedBytes<T>(Func<T> factory, out T keepAlive)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            keepAlive = factory();
            long after = GC.GetAllocatedBytesForCurrentThread();
            return Math.Max(0, after - before);
        }

        static bool AllFinite(float[] buf)
        {
            for (int i = 0; i < buf.Length; i++) if (!float.IsFinite(buf[i])) return false;
            return true;
        }

        [Test]
        public void TenDefaultDyeEssenceInstancesStayUnder120Mb()
        {
            WarmSharedTables();
            // Pre-warm one discarded instance so one-time static Params.Table / JIT init is excluded.
            {
                var warmV = new ParamValues(NeoBuzz.DyeEssence.Params.Table);
                var warmE = new DyeEngine(warmV);
                warmE.Bank.EnableAsyncSlabs();
                warmE.SetSampleRate(48000);
            }

            long bytes = MeasureRetainedBytes(() =>
            {
                var list = new DyeEngine[10];
                for (int i = 0; i < list.Length; i++)
                {
                    var v = new ParamValues(NeoBuzz.DyeEssence.Params.Table);
                    var e = new DyeEngine(v);
                    e.Bank.EnableAsyncSlabs();
                    list[i] = e;
                }
                return list;
            }, out var engines);

            double mb = bytes / (1024.0 * 1024.0);
            TestContext.Out.WriteLine($"10 default Dye Essence instances allocated: {mb:F2} MB ({bytes:N0} B)");
            Assert.That(mb, Is.LessThan(120.0), $"10 default Dye Essence instances must stay < 120 MB (measured {mb:F2} MB)");

            // Verify every instance renders clean audio.
            var l = new float[256];
            var r = new float[256];
            foreach (var e in engines)
            {
                e.NoteOn(0, 60, 0.8f);
                e.Process(l, r, 256);
                Assert.That(AllFinite(l) && AllFinite(r), Is.True);
            }
            GC.KeepAlive(engines);
        }

        static IEnumerable<(string Name, Func<LearnHost> Factory)> AllNeoLearnFactories()
        {
            yield return ("Neo Learn Subtractive", () => new LearnHost(new SubtractiveMap(NeoBuzz.LearnSub.Params.Table), new ParamValues(NeoBuzz.LearnSub.Params.Table)));
            yield return ("Neo Learn FM", () => new LearnHost(new FmMap(NeoBuzz.LearnFm.Params.Table), new ParamValues(NeoBuzz.LearnFm.Params.Table)));
            yield return ("Neo Learn Wavetable", () => new LearnHost(new WavetableMap(NeoBuzz.LearnWt.Params.Table), new ParamValues(NeoBuzz.LearnWt.Params.Table)));
            yield return ("Neo Learn Phase Distortion", () => new LearnHost(new PhaseDistortionMap(NeoBuzz.LearnPd.Params.Table), new ParamValues(NeoBuzz.LearnPd.Params.Table)));
            yield return ("Neo Learn Vector", () => new LearnHost(new VectorMap(NeoBuzz.LearnVector.Params.Table), new ParamValues(NeoBuzz.LearnVector.Params.Table)));
            yield return ("Neo Learn Wavefolder", () => new LearnHost(new WavefolderMap(NeoBuzz.LearnFold.Params.Table), new ParamValues(NeoBuzz.LearnFold.Params.Table)));
            yield return ("Neo Learn Formant", () => new LearnHost(new FormantMap(NeoBuzz.LearnFormant.Params.Table), new ParamValues(NeoBuzz.LearnFormant.Params.Table)));
            yield return ("Neo Learn Sampler", () => new LearnHost(new SamplerMap(NeoBuzz.LearnSampler.Params.Table), new ParamValues(NeoBuzz.LearnSampler.Params.Table)));
            yield return ("Neo Learn Granular", () => new LearnHost(new GranularMap(NeoBuzz.LearnGrain.Params.Table), new ParamValues(NeoBuzz.LearnGrain.Params.Table)));
            yield return ("Neo Learn Additive", () => new LearnHost(new AdditiveMap(NeoBuzz.LearnAdd.Params.Table), new ParamValues(NeoBuzz.LearnAdd.Params.Table)));
            yield return ("Neo Learn Physical", () => new LearnHost(new PhysicalMap(NeoBuzz.LearnPhys.Params.Table), new ParamValues(NeoBuzz.LearnPhys.Params.Table)));
            yield return ("Neo Learn Spectral", () => new LearnHost(new SpectralMap(NeoBuzz.LearnSpectral.Params.Table), new ParamValues(NeoBuzz.LearnSpectral.Params.Table)));
            yield return ("Neo Learn String", () => new LearnHost(new StringMap(NeoBuzz.LearnString.Params.Table), new ParamValues(NeoBuzz.LearnString.Params.Table)));
        }

        [Test]
        public void EachOfTheThirteenNeoLearnInstancesStaysUnder4Mb()
        {
            WarmSharedTables();
            var l = new float[256];
            var r = new float[256];
            const int count = 4;
            foreach (var (name, factory) in AllNeoLearnFactories())
            {
                // Pre-warm one discarded instance so one-time static Params.Table / JIT init is excluded.
                {
                    var warm = factory();
                    warm.SetSampleRate(48000);
                }

                long bytes = MeasureRetainedBytes(() =>
                {
                    var list = new LearnHost[count];
                    for (int i = 0; i < count; i++)
                    {
                        // LearnHost ctor already initializes at 48 kHz and builds chosen slabs.
                        list[i] = factory();
                    }
                    return list;
                }, out var hosts);

                double perInstanceBytes = bytes / (double)count;
                double mb = perInstanceBytes / (1024.0 * 1024.0);
                TestContext.Out.WriteLine($"{name,-28}: {mb:F2} MB ({perInstanceBytes:N0} B/inst, {bytes:N0} B for {count})");
                Assert.That(mb, Is.LessThan(4.0), $"{name} instance must stay < 4 MB (measured {mb:F2} MB)");

                var host = hosts[0];
                host.Engine.NoteOn(0, 60, 0.85f);
                for (int b = 0; b < 8; b++) host.Process(l, r, 256);
                Assert.That(AllFinite(l) && AllFinite(r), Is.True, $"{name} renders finite samples");
                GC.KeepAlive(hosts);
            }
        }

        /// <summary>exported: as the plug-in runs it, with every slab made at the start and no background builder.</summary>
        [TestCase(false)]
        [TestCase(true)]
        public void LazySlabsAllocateZeroBytesOnTheAudioThreadAcrossModeTransitions(bool exported)
        {
            WarmSharedTables();
            var v = new ParamValues(NeoBuzz.DyeEssence.Params.Table);
            var engine = new DyeEngine(v);
            if (exported) engine.Bank.BuildAllSlabs();
            else engine.Bank.EnableAsyncSlabs();
            engine.SetSampleRate(48000);

            var l = new float[256];
            var r = new float[256];
            engine.NoteOn(0, 60, 0.8f);
            for (int i = 0; i < 8; i++) engine.Process(l, r, 256);

            int[] oscModes =
            {
                (int)SlotType.Wavetable,
                (int)SlotType.Harmonic,
                (int)SlotType.Modal,
                (int)SlotType.Spectral,
                (int)SlotType.Granular,
                (int)SlotType.Sample,
            };
            int[] filterModes =
            {
                (int)FilterType.Ladder24,
                (int)FilterType.CombPlus,
                (int)FilterType.CombMinus,
            };

            var (allocated, why) = AllocationCheck.Run(600, i =>
            {
                v.Set(DyeP.AType, oscModes[(i / 50) % oscModes.Length]);
                v.Set(DyeP.F1Type, filterModes[(i / 100) % filterModes.Length]);
                engine.Process(l, r, 256);
            });

            Assert.That(allocated, Is.Zero, $"0 B allocated on the audio thread across mode switches ({why})");
            Assert.That(AllFinite(l) && AllFinite(r), Is.True);
        }

        [Test]
        public void NeoPatchEngineSleepsWhenIdleWithoutCuttingActiveTails()
        {
            var values = new ParamValues(NeoBuzz.Patch.Params.Table);
            using var engine = new NeoBuzz.Patch.PatchEngine(values, 48000f);
            var g = new NeoBuzz.Patch.PatchGraph { Name = "Basic" };
            var keys = g.Add(NeoBuzz.Patch.NodeKind.Keys);
            var osc = g.Add(NeoBuzz.Patch.NodeKind.Osc);
            var env = g.Add(NeoBuzz.Patch.NodeKind.Envelope);
            var vca = g.Add(NeoBuzz.Patch.NodeKind.Vca);
            var o = g.Add(NeoBuzz.Patch.NodeKind.Out);
            g.Connect(keys, 0, osc, NeoBuzz.Patch.NodeInfo.OscInPitch);
            g.Connect(keys, 1, env, NeoBuzz.Patch.NodeInfo.EnvInGate);
            g.Connect(osc, 0, vca, NeoBuzz.Patch.NodeInfo.VcaInAudio);
            g.Connect(env, 0, vca, NeoBuzz.Patch.NodeInfo.VcaInCv);
            g.Connect(vca, 0, o, 0);
            Assert.That(engine.SetGraph(g), Is.Null);
            var l = new float[256];
            var r = new float[256];
            while (engine.Busy) System.Threading.Thread.Sleep(5);

            // Note on -> stays awake.
            engine.NoteOn(0, 60, 0.8f);
            bool active = false;
            for (int b = 0; b < 20; b++) active = engine.Process(l, r, 256);
            Assert.That(active, Is.True, "PatchEngine stays awake while a note is held");

            // Note off -> sleeps once tail decays and 0.5 s quiet window passes.
            engine.NoteOff(0);
            bool stillAwake = true;
            for (int b = 0; b < 400 && stillAwake; b++) stillAwake = engine.Process(l, r, 256);
            Assert.That(stillAwake, Is.False, "PatchEngine returns false once idle voices settle to silence");
            Assert.That(engine.GraphLock, Is.Not.Null);
        }
    }
}
