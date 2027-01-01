using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Buzz.MachineInterface;
using NeoBuzz.Dsp;
using NeoBuzz.Eq;
using NeoBuzz.Looper;
using NeoBuzz.Prism;
using NeoBuzz.Space;
using NeoBuzz.Tune;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// AUD3-03 (#349): NeoTune bounds &amp; SIMD, NeoEq Delta+Mix &amp; zero-alloc linear-phase DesignTouches,
    /// NeoLooper first-block playback / 192 kHz MemoryCap / lazy multi-instance RAM / thread safety,
    /// NeoPrism zero-alloc Periodic Freeze &amp; active-FFT-only lazy RAM, and shared FxStage / StereoConvolver / SpaceEngine / NeoMachineBase / NeoModulator hygiene.
    /// </summary>
    [TestFixture]
    public class Aud3DspTests
    {
        static string RepoFile(params string[] parts)
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "ReBuzz.sln"))) d = d.Parent;
            return Path.Combine(new[] { d!.FullName }.Concat(parts).ToArray());
        }

        // ================================================================================== 1. NeoTune

        [Test]
        public void NeoTuneLowPitchOctaveBlipRunsWithoutExceptionAndAllocatesZeroBytes()
        {
            var v = new ParamValues(NeoBuzz.Tune.Params.Table);
            // Range = Full (down to bass), Chromatic scale, fast retune, test both Auto/Splice and PSOLA.
            v.Set(NeoBuzz.Tune.P.Range, 2);
            v.Set(NeoBuzz.Tune.P.Scale, 0);
            v.Set(NeoBuzz.Tune.P.Retune, NeoBuzz.Tune.Params.Table[NeoBuzz.Tune.P.Retune].Raw(5));

            foreach (int method in new[] { 0, 1, 2 })
            {
                v.Set(NeoBuzz.Tune.P.Method, method);
                var engine = new TuneEngine(v);
                engine.SetSampleRate(Measure.Rate);

                // Low-pitch signal (~21 Hz alternating abruptly with ~42 Hz octave blips + sub-20 Hz glides) to trigger octave-blip period doubling in GenerateMarks/Refine/AlignedJump.
                int total = Measure.Rate * 4;
                var sig = new float[total];
                double phase = 0;
                for (int i = 0; i < total; i++)
                {
                    int seg = (i / 2200) % 4;
                    double hz = seg == 0 ? 41.5 : seg == 1 ? 20.8 : seg == 2 ? 43.0 : 21.2;
                    phase += 2.0 * Math.PI * hz / Measure.Rate;
                    sig[i] = (float)(0.6 * Math.Sin(phase) + 0.25 * Math.Sin(2 * phase) + 0.1 * Math.Sin(3 * phase));
                }

                var bl = new float[256];
                var br = new float[256];
                int blocks = total / 256;
                var (bytes, why) = AllocationCheck.Run(blocks, b =>
                {
                    int off = (b % blocks) * 256;
                    Array.Copy(sig, off, bl, 0, 256);
                    Array.Copy(sig, off, br, 0, 256);
                    engine.Process(bl, br, 256);
                    for (int i = 0; i < 256; i++)
                    {
                        if (!float.IsFinite(bl[i]) || !float.IsFinite(br[i]))
                            Assert.Fail($"Non-finite output at method={method}, block={b}, sample={i}");
                    }
                });
                Assert.That(bytes, Is.EqualTo(0), $"method {method}: {why}");
            }
        }

        [Test]
        public void NeoTuneSincSimdDotProductIsBitIdenticalToScalarAcrossAllPhases()
        {
            var ring = new float[64];
            var rng = new Random(349);
            for (int i = 0; i < ring.Length; i++) ring[i] = (float)(rng.NextDouble() * 2.0 - 1.0);
            var tab = TuneSinc.Table;

            for (int idx = 0; idx <= ring.Length - TuneSinc.Taps; idx++)
            {
                for (int phase = 0; phase < TuneSinc.Phases; phase += 7)
                {
                    int b0 = phase * TuneSinc.Taps, b1 = b0 + TuneSinc.Taps;
                    float u = (phase * 17 % 100) / 100f;
                    float s0 = 0f, s1 = 0f;
                    for (int k = 0; k < TuneSinc.Taps; k++)
                    {
                        float x = ring[idx + k];
                        s0 += tab[b0 + k] * x;
                        s1 += tab[b1 + k] * x;
                    }
                    float scalar = s0 + u * (s1 - s0);
                    float simd = TuneSinc.Interp16(ref MemoryMarshal.GetArrayDataReference(ring), idx, b0, b1, u);
                    Assert.That(BitConverter.SingleToInt32Bits(simd), Is.EqualTo(BitConverter.SingleToInt32Bits(scalar)),
                        $"idx={idx}, phase={phase}");
                }
            }
        }

        [Test]
        public void NeoTuneEditorExposesMidiOctaveWhenTargetUsesMidiNotes()
        {
            string src = File.ReadAllText(RepoFile("Machines", "NeoTune", "NeoTuneEditor.cs"));
            Assert.That(src, Does.Contain("P.MidiOctave"), "NeoTuneEditor binds P.MidiOctave");
            Assert.That(src, Does.Contain("\"MIDI Octave\""));
            Assert.That(src, Does.Contain("ctx.Raw(P.Target) == 1"), "Shown when Target is MIDI");
        }

        // ================================================================================== 2. NeoEq

        [Test]
        public void NeoEqDeltaWithMixAtFiftyPercentNullsOnFlatAndScalesBandDifferenceByHalf()
        {
            var l = Measure.PinkNoise(Measure.Rate, 0.25, 3491);
            var r = Measure.PinkNoise(Measure.Rate, 0.25, 3492);

            // 1. Pass-through (0 dB flat) EQ with Delta = On and Mix = 50% must null to silence (< -120 dBFS), both min-phase and linear-phase.
            foreach (int phase in new[] { 0, 1 })
            {
                var vFlat = new ParamValues(NeoBuzz.Eq.Params.Table);
                for (int b = 0; b < EqDesign.Bands; b++) vFlat.Set(EqDesign.On(b), 0);
                vFlat.Set(NeoBuzz.Eq.P.Phase, phase);
                vFlat.Set(NeoBuzz.Eq.P.Delta, 1);
                vFlat.Set(NeoBuzz.Eq.P.Mix, NeoBuzz.Eq.Params.Table[NeoBuzz.Eq.P.Mix].Raw(0.5));
                var eFlat = new EqEngine(vFlat);
                eFlat.SetSampleRate(Measure.Rate);

                double peak = 0;
                var bl = new float[256];
                var br = new float[256];
                int skip = eFlat.Latency + 512;
                for (int pos = 0; pos + 256 <= l.Length; pos += 256)
                {
                    Array.Copy(l, pos, bl, 0, 256);
                    Array.Copy(r, pos, br, 0, 256);
                    eFlat.Process(bl, br, 256);
                    if (pos >= skip)
                    {
                        for (int i = 0; i < 256; i++)
                            peak = Math.Max(peak, Math.Max(Math.Abs(bl[i]), Math.Abs(br[i])));
                    }
                }
                double peakDb = 20.0 * Math.Log10(peak + 1e-30);
                TestContext.Out.WriteLine($"NeoEq flat Delta=On Mix=50% (phase={phase}): peak {peakDb:F1} dBFS");
                Assert.That(peakDb, Is.LessThan(-120.0), $"phase={phase}: flat EQ in Delta mode at Mix=50% must null to silence");
            }

            // 2. +6 dB bell at 1 kHz: Delta = On with Mix = 50% outputs 0.5 * (wet - dry).
            void SetupBell(ParamValues p, bool deltaOn, double mix)
            {
                for (int b = 0; b < EqDesign.Bands; b++) p.Set(EqDesign.On(b), 0);
                EqTests.Band(p, 2, BandType.Bell, 1000, 6, 1.0);
                p.Set(NeoBuzz.Eq.P.Delta, deltaOn ? 1 : 0);
                p.Set(NeoBuzz.Eq.P.Mix, NeoBuzz.Eq.Params.Table[NeoBuzz.Eq.P.Mix].Raw(mix));
            }

            var vWet = new ParamValues(NeoBuzz.Eq.Params.Table);
            SetupBell(vWet, deltaOn: false, mix: 1.0);
            var eWet = new EqEngine(vWet);
            eWet.SetSampleRate(Measure.Rate);

            var vDeltaHalf = new ParamValues(NeoBuzz.Eq.Params.Table);
            SetupBell(vDeltaHalf, deltaOn: true, mix: 0.5);
            var eDeltaHalf = new EqEngine(vDeltaHalf);
            eDeltaHalf.SetSampleRate(Measure.Rate);

            double worstErr = 0;
            var wl = new float[256]; var wr = new float[256];
            var dl = new float[256]; var dr = new float[256];
            for (int pos = 0; pos + 256 <= l.Length; pos += 256)
            {
                Array.Copy(l, pos, wl, 0, 256); Array.Copy(r, pos, wr, 0, 256);
                Array.Copy(l, pos, dl, 0, 256); Array.Copy(r, pos, dr, 0, 256);
                eWet.Process(wl, wr, 256);
                eDeltaHalf.Process(dl, dr, 256);
                for (int i = 0; i < 256; i++)
                {
                    float wantL = 0.5f * (wl[i] - l[pos + i]);
                    float wantR = 0.5f * (wr[i] - r[pos + i]);
                    worstErr = Math.Max(worstErr, Math.Max(Math.Abs(dl[i] - wantL), Math.Abs(dr[i] - wantR)));
                }
            }
            TestContext.Out.WriteLine($"NeoEq +6 dB bell Delta=On Mix=50% vs 0.5*(wet-dry): worst error {worstErr:E2}");
            Assert.That(worstErr, Is.LessThan(1e-6));
        }

        [Test]
        public void NeoEqFirstLinearPhaseParameterChangeAllocatesZeroBytes()
        {
            // Warm JIT on a separate throwaway engine so we measure the VERY FIRST parameter change on a fresh EqEngine instance.
            {
                var vw = new ParamValues(NeoBuzz.Eq.Params.Table);
                vw.Set(NeoBuzz.Eq.P.Phase, 1);
                var ew = new EqEngine(vw);
                ew.SetSampleRate(Measure.Rate);
                var tmpL = new float[256]; var tmpR = new float[256];
                ew.Process(tmpL, tmpR, 256);
                vw.Set(EqDesign.Gain(2), NeoBuzz.Eq.Params.Table[EqDesign.Gain(2)].Raw(3.0));
                ew.Process(tmpL, tmpR, 256);
            }

            var v = new ParamValues(NeoBuzz.Eq.Params.Table);
            v.Set(NeoBuzz.Eq.P.Phase, 1);
            var e = new EqEngine(v);
            e.SetSampleRate(Measure.Rate);
            var bl = new float[256];
            var br = new float[256];
            e.Process(bl, br, 256); // initial steady block before any parameter change

            int newRaw = NeoBuzz.Eq.Params.Table[EqDesign.Gain(2)].Raw(4.5);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long before = GC.GetAllocatedBytesForCurrentThread();
            v.Set(EqDesign.Gain(2), newRaw);
            e.Process(bl, br, 256);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            TestContext.Out.WriteLine($"First linear-phase parameter change on fresh EqEngine allocated: {allocated} B");
            Assert.That(allocated, Is.EqualTo(0));
        }

        [Test]
        public void NeoEqEditorDimsInactiveSlopeAndDynamicControlsAndExposesFlattenMatch()
        {
            string src = File.ReadAllText(RepoFile("Machines", "NeoEq", "NeoEqEditor.cs"));
            Assert.That(src, Does.Contain("Tokens.DimmedOpacity"), "NeoEqEditor dims inactive controls with Tokens.DimmedOpacity");
            Assert.That(src, Does.Contain("BandType.LowCut or BandType.HighCut"), "Slope dims unless Type is a Cut filter");
            Assert.That(src, Does.Contain("ctx.Raw(EqDesign.Dynamic(b)) != 0"), "Dynamic controls dim when Dynamic is Off");
            Assert.That(src, Does.Contain("\"Flatten Match\""), "Exposes Flatten Match button when match curve is non-zero");
            Assert.That(src, Does.Contain("EqLinearDesign.CurvePoints"), "Resets all 32 match-curve bins");
        }

        // ================================================================================== 3. NeoLooper

        [TestCase(48000)]
        [TestCase(192000)]
        public void TwentyIdleNeoLooperInstancesStayUnderTwentyFiveMegabytesAndEnforceMemoryCap(int sampleRate)
        {
            // Verify Plan enforces MemoryCap even at 192 kHz across all MaxLoop and UndoLevels combinations.
            for (int choice = 0; choice < 4; choice++)
            {
                for (int levels = 1; levels <= 8; levels++)
                {
                    LooperEngine.Plan(sampleRate, choice, levels, out int frames, out int inForce);
                    long bytes = (long)(inForce + 2) * frames * 8 + frames;
                    Assert.That(bytes, Is.LessThanOrEqualTo(LooperEngine.MemoryCap),
                        $"rate={sampleRate}, choice={choice}, levels={levels}: {bytes} > MemoryCap");
                    Assert.That(frames, Is.GreaterThan(0));
                }
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long before = GC.GetTotalMemory(true);

            var engines = new LooperEngine[20];
            var silenceL = new float[256];
            var silenceR = new float[256];
            try
            {
                for (int i = 0; i < engines.Length; i++)
                {
                    var v = new ParamValues(NeoBuzz.Looper.Params.Table); // full 30 s, 4 undo levels default!
                    var e = new LooperEngine(v);
                    e.SetSampleRate(sampleRate);
                    e.StartWorker();
                    e.ArmTriggers();
                    e.SetTransport(false, 0, sampleRate * 0.5, 4);
                    e.Process(silenceL, silenceR, 256); // run idle block
                    engines[i] = e;
                }

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                long totalBytes = Math.Max(0, GC.GetTotalMemory(true) - before);
                double mb = totalBytes / (1024.0 * 1024.0);
                TestContext.Out.WriteLine($"20 idle NeoLooper instances at {sampleRate} Hz: {mb:F2} MB");
                Assert.That(mb, Is.LessThan(25.0), $"20 idle NeoLooper instances at {sampleRate} Hz allocated {mb:F2} MB");
                GC.KeepAlive(engines);
            }
            finally
            {
                foreach (var e in engines) e?.Dispose();
            }
        }

        [Test]
        public void NeoLooperPlayFromStoppedWithSilentInputOutputsAudioInBlockZeroAndChunks512Samples()
        {
            var v = LooperRig.Fresh(p =>
            {
                LooperRig.Choice(p, NeoBuzz.Looper.P.Sync, "Free");
                LooperRig.Switch(p, NeoBuzz.Looper.P.Monitor, false);
            });
            var e = LooperRig.Engine(v);
            var loop = new float[4800];
            for (int i = 0; i < loop.Length; i++) loop[i] = 0.5f * MathF.Sin(2f * MathF.PI * 440f * i / Measure.Rate);
            e.Load(loop, loop, loop.Length, 0);
            Assert.That(e.State, Is.EqualTo(LooperState.Stopped));

            // Press Play with completely silent input: block 0 must transition to Playing and emit non-zero loop audio!
            v.Set(NeoBuzz.Looper.P.Play, 1);
            var block0L = new float[256];
            var block0R = new float[256];
            e.SetTransport(false, 0, 24000, 4);
            e.Process(block0L, block0R, 256);
            v.Set(NeoBuzz.Looper.P.Play, 0);

            Assert.That(e.State, Is.EqualTo(LooperState.Playing));
            float peak0 = 0f;
            for (int i = 0; i < 256; i++) peak0 = Math.Max(peak0, Math.Abs(block0L[i]));
            TestContext.Out.WriteLine($"NeoLooper Play from Stopped block 0 peak: {peak0:F4}");
            Assert.That(peak0, Is.GreaterThan(0.1f), "Block 0 must output non-zero loop attack audio");

            // Also verify NeoLooper.cs Work() re-checks Engine.State after Process and chunks > MaxBlock before Clear/Split.
            string machineSrc = File.ReadAllText(RepoFile("Machines", "NeoLooper", "NeoLooper.cs"));
            Assert.That(machineSrc, Does.Contain("offset += LooperEngine.MaxBlock"), "NeoLooper.Work chunks n > MaxBlock before Clear/Split");
            Assert.That(machineSrc, Does.Contain("bool nowIdle = Engine.State == LooperState.Empty || Engine.State == LooperState.Stopped"),
                "NeoLooper.Work re-checks Engine.State after Process so block 0 playback is joined and returned");

            // Block size 512 (> MaxBlock = 256) processes cleanly without throwing and matches two 256-sample blocks.
            var v512 = LooperRig.Fresh(p => { LooperRig.Choice(p, NeoBuzz.Looper.P.Sync, "Free"); LooperRig.Switch(p, NeoBuzz.Looper.P.Monitor, false); });
            var e512 = LooperRig.Engine(v512);
            e512.Load(loop, loop, loop.Length, 0);
            e512.Enqueue(LooperCmd.Play);
            var out512L = new float[512];
            var out512R = new float[512];
            Assert.DoesNotThrow(() => e512.Process(out512L, out512R, 512));

            var v256 = LooperRig.Fresh(p => { LooperRig.Choice(p, NeoBuzz.Looper.P.Sync, "Free"); LooperRig.Switch(p, NeoBuzz.Looper.P.Monitor, false); });
            var e256 = LooperRig.Engine(v256);
            e256.Load(loop, loop, loop.Length, 0);
            e256.Enqueue(LooperCmd.Play);
            var out256A = new float[256]; var out256AR = new float[256];
            var out256B = new float[256]; var out256BR = new float[256];
            e256.Process(out256A, out256AR, 256);
            e256.Process(out256B, out256BR, 256);

            for (int i = 0; i < 256; i++)
            {
                Assert.That(out512L[i], Is.EqualTo(out256A[i]).Within(1e-6f));
                Assert.That(out512L[256 + i], Is.EqualTo(out256B[i]).Within(1e-6f));
            }
        }

        [Test]
        public void NeoLooperConcurrentAudioUiSnapshotWaveLoadAndStagedRecordAreThreadSafeAndZeroAlloc()
        {
            var v = LooperRig.Fresh(p => LooperRig.Choice(p, NeoBuzz.Looper.P.Sync, "Free"));
            var e = LooperRig.Engine(v);
            e.StartWorker();
            try
            {
                // 1. Live audio-thread trigger into staged recording allocates 0 bytes on the audio thread and seamlessly adopts worker pool.
                var inL = Measure.Sine(330, 256, 0.4);
                var inR = (float[])inL.Clone();
                var workL = new float[256];
                var workR = new float[256];
                e.SetTransport(false, 0, 24000, 4);
                e.Process(workL, workR, 256); // warm method

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                long a0 = GC.GetAllocatedBytesForCurrentThread();
                v.Set(NeoBuzz.Looper.P.Record, 1);
                Array.Copy(inL, workL, 256);
                Array.Copy(inR, workR, 256);
                e.Process(workL, workR, 256);
                long recAlloc = GC.GetAllocatedBytesForCurrentThread() - a0;
                Assert.That(e.State, Is.EqualTo(LooperState.Recording));
                Assert.That(recAlloc, Is.EqualTo(0), "Audio thread allocates 0 bytes even when entering Recording from an unmaterialized idle pool");

                // Wait briefly for background worker to materialize pool, keep recording, then close take.
                Thread.Sleep(40);
                v.Set(NeoBuzz.Looper.P.Record, 0);
                for (int b = 0; b < 8; b++)
                {
                    Array.Copy(inL, workL, 256);
                    Array.Copy(inR, workR, 256);
                    e.Process(workL, workR, 256);
                }
                v.Set(NeoBuzz.Looper.P.Record, 1);
                e.Process(workL, workR, 256);
                v.Set(NeoBuzz.Looper.P.Record, 0);
                Assert.That(e.State, Is.EqualTo(LooperState.Playing));
                Assert.That(e.Snapshot(out var snapL, out _, out int snapCount, out _), Is.True);
                Assert.That(snapCount, Is.EqualTo(9 * 256));
                Assert.That(snapL.Max(Math.Abs), Is.GreaterThan(0.3f), "First block staged samples survived adoption into full pool");

                // 2. Multi-threaded hammer across Process, Wave, Snapshot, Enqueue, and Load.
                Exception failure = null;
                int stop = 0;
                var uiThread = new Thread(() =>
                {
                    var min = new float[64];
                    var max = new float[64];
                    var loadBuf = Measure.Sine(220, 4096, 0.3);
                    int iter = 0;
                    try
                    {
                        while (Volatile.Read(ref stop) == 0)
                        {
                            e.Wave(0, 64, min, max);
                            e.Wave(1, 64, min, max);
                            e.Snapshot(out _, out _, out _, out _);
                            LooperCmd[] cmds = { LooperCmd.Record, LooperCmd.Undo, LooperCmd.Redo, LooperCmd.Multiply, LooperCmd.Stop, LooperCmd.Play, LooperCmd.Clear };
                            e.Enqueue(cmds[iter % cmds.Length]);
                            if (++iter % 25 == 0) e.Load(loadBuf, loadBuf, loadBuf.Length, 4);
                        }
                    }
                    catch (Exception ex) { Interlocked.CompareExchange(ref failure, ex, null); }
                }) { IsBackground = true };

                uiThread.Start();
                for (int b = 0; b < 600 && Volatile.Read(ref failure) == null; b++)
                {
                    Array.Copy(inL, workL, 256);
                    Array.Copy(inR, workR, 256);
                    e.Process(workL, workR, 256);
                }
                Volatile.Write(ref stop, 1);
                uiThread.Join(5000);
                Assert.That(failure, Is.Null, $"Concurrent Looper thread failure: {failure}");
            }
            finally
            {
                e.Dispose();
            }
        }

        // ================================================================================== 4. NeoPrism

        [Test]
        public void TwentyDefaultNeoPrismInstancesStayUnderFiftyMegabytes()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long before = GC.GetTotalMemory(true);

            var engines = new PrismEngine[20];
            for (int i = 0; i < engines.Length; i++)
            {
                var v = new ParamValues(NeoBuzz.Prism.Params.Table);
                var e = new PrismEngine(v);
                e.SetSampleRate(Measure.Rate); // must not double-allocate chains when sr == 48000!
                engines[i] = e;
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            long totalBytes = Math.Max(0, GC.GetTotalMemory(true) - before);
            double mb = totalBytes / (1024.0 * 1024.0);
            TestContext.Out.WriteLine($"20 default NeoPrism instances at 48 kHz: {mb:F2} MB");
            Assert.That(mb, Is.LessThan(50.0), $"20 default NeoPrism instances allocated {mb:F2} MB");
            GC.KeepAlive(engines);
        }

        [Test]
        public void AnExportedNeoPrismChangesSizeAndDelayWithoutAllocating()
        {
            var (allocated, why) = FirstUses(e => e.BuildAll());
            Assert.That(allocated, Is.Zero, $"0 B allocated on the audio thread ({why})");
        }

        [Test]
        public void ANeoPrismPlayingLiveUsesEverySizeAndTheDelayForTheFirstTimeWithoutAllocating()
        {
            var (allocated, why) = FirstUses(_ => { });
            Assert.That(allocated, Is.Zero, $"0 B allocated on the audio thread ({why})");
        }

        /// <summary>
        /// The bytes this thread allocates while a new engine goes through every size, with Delay switched on part of the way through each. The engine is
        /// new for every attempt: one that has used its sizes would allocate nothing the second time, whatever it did the first.
        /// </summary>
        static (long Bytes, string Why) FirstUses(Action<PrismEngine> prepare)
        {
            (long, string) Once(Action<PrismEngine> prep)
            {
                var v = new ParamValues(NeoBuzz.Prism.Params.Table);
                var e = new PrismEngine(v);
                e.SetSampleRate(48000);
                prep(e);
                var l = new float[256];
                var r = new float[256];
                int sizes = NeoBuzz.Prism.Params.Table[NeoBuzz.Prism.P.FftSize].Max + 1;
                long total = 0;
                string why = "";
                for (int step = 0; step < sizes * 2; step++)
                {
                    v.Set(NeoBuzz.Prism.P.FftSize, (step / 2 + 3) % sizes);
                    if (step == 1) v.Set(NeoBuzz.Prism.P.DelayOn, 1);
                    // Until the size runs with its delay and nothing is asked of the builder any more (real time: it has as long as it takes).
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    for (int b = 0; b < 100 || !Arrived(e, v); b++)
                    {
                        Assert.That(clock.Elapsed.TotalSeconds, Is.LessThan(60), $"step {step}: the size and the delay arrive");
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        e.Process(l, r, 256);
                        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                        total += bytes;
                        if (bytes > 0) why += $"step {step} block {b}: {bytes} bytes; ";
                        if (b >= 100) System.Threading.Thread.Sleep(1);
                    }
                }
                Assert.That(e.Built, Is.EqualTo((sizes, sizes)), "every size and its delay were used");
                return (total, why);
            }
            Once(e => e.BuildAll());    // the code is compiled before it is measured
            return GuardPolicy.Allocation(() => Once(prepare));
        }

        static bool Arrived(PrismEngine e, ParamValues v)
        {
            bool delay = v.On(NeoBuzz.Prism.P.DelayOn);
            return !e.Changing && e.Size == PrismEngine.Sizes[v.Choice(NeoBuzz.Prism.P.FftSize)] && ((e.Lights & 16) != 0) == delay;
        }

        [Test]
        public void AnOfflineNeoPrismMakesASizeOrADelayOnTheSpotAndSoundsAsIfItHadThemAll()
        {
            float[] Render(Action<PrismEngine> prepare)
            {
                var v = new ParamValues(NeoBuzz.Prism.Params.Table);
                var e = new PrismEngine(v);
                e.SetSampleRate(48000);
                prepare(e);
                var x = Measure.Sine(440, 256 * 600, 0.4);
                return PrismRig.Render(e, x, (float[])x.Clone(), 256, pos =>
                {
                    int b = pos / 256;
                    if (b == 100) v.Set(NeoBuzz.Prism.P.DelayOn, 1);
                    if (b == 200) v.Set(NeoBuzz.Prism.P.FftSize, 0);
                    if (b == 350) v.Set(NeoBuzz.Prism.P.FftSize, 3);
                }).L;
            }
            Assert.That(Render(e => e.BuildInline = true), Is.EqualTo(Render(e => e.BuildAll())), "bit for bit");
        }

        [Test]
        public void ANeoPrismThatStaysAtItsSizeWithoutDelayHoldsOneSizeAndNoDelayMemory()
        {
            var v = new ParamValues(NeoBuzz.Prism.Params.Table);
            var e = new PrismEngine(v);
            e.SetSampleRate(48000);
            var l = new float[256];
            var r = new float[256];
            for (int b = 0; b < 200; b++) e.Process(l, r, 256);
            Assert.That(e.Built, Is.EqualTo((1, 0)));
        }

        [Test]
        public void NeoPrismPeriodicFreezeAllocatesZeroBytesPerAudioBlock()
        {
            var v = new ParamValues(NeoBuzz.Prism.Params.Table);
            v.Set(NeoBuzz.Prism.P.FreezeTrig, 2); // Periodic
            v.Set(NeoBuzz.Prism.P.FreezeEvery, 0); // 1 beat
            v.Set(NeoBuzz.Prism.P.FreezeLen, 1); // 1/8
            var e = new PrismEngine(v);
            e.SetSampleRate(Measure.Rate);

            var src = Measure.Sine(440, 256, 0.4);
            var l = new float[256];
            var r = new float[256];
            double spb = 24000.0;
            var (bytes, why) = AllocationCheck.Run(1000, b =>
            {
                Array.Copy(src, l, 256);
                Array.Copy(src, r, 256);
                e.SetTransport(true, b * 256.0 / spb, spb);
                e.Process(l, r, 256);
            });
            Assert.That(bytes, Is.EqualTo(0), why);
        }

        // ================================================================================== 5. Shared DSP & Framework

        [Test]
        public void FxStageCrossfadesDynamicLatencyJumpsSmoothlyAndPreservesExactConstantLatencyMath()
        {
            // Use UtilityEngine's table (Amount + Mix) to drive FxStage directly.
            var v = new ParamValues(NeoBuzz.Utility.Params.Table);
            int mixIdx = Array.FindIndex(NeoBuzz.Utility.Params.Table, p => p.Id == "Mix");
            int amtIdx = Array.FindIndex(NeoBuzz.Utility.Params.Table, p => p.Id == "Amount");
            v.Set(mixIdx, NeoBuzz.Utility.Params.Table[mixIdx].Raw(0.5));
            var stage = new FxStage(v, amtIdx, mixIdx, null, maxLatency: 2048, maxBlock: 256);
            stage.SetSampleRate(Measure.Rate);

            // 1. Constant latency settled fast path: exact dry * (1 - mix) + wet * mix across vector and scalar tail lengths.
            var dry = Measure.Sine(370, 512, 0.6);
            for (int n = 1; n <= 255; n += 51)
            {
                stage.Reset();
                var l = new float[n];
                var r = new float[n];
                Array.Copy(dry, 0, l, 0, n);
                Array.Copy(dry, 0, r, 0, n);
                stage.Begin(l, r, n);
                var wetL = new float[n];
                var wetR = new float[n];
                for (int i = 0; i < n; i++) { wetL[i] = l[i] * 0.4f; wetR[i] = r[i] * -0.3f; l[i] = wetL[i]; r[i] = wetR[i]; }
                stage.End(l, r, n, latency: 0);
                for (int i = 0; i < n; i++)
                {
                    float wantL = dry[i] * (1f - 0.5f) + wetL[i] * 0.5f;
                    float wantR = dry[i] * (1f - 0.5f) + wetR[i] * 0.5f;
                    Assert.That(BitConverter.SingleToInt32Bits(l[i]), Is.EqualTo(BitConverter.SingleToInt32Bits(wantL)), $"n={n}, i={i}");
                    Assert.That(BitConverter.SingleToInt32Bits(r[i]), Is.EqualTo(BitConverter.SingleToInt32Bits(wantR)), $"n={n}, i={i}");
                }
            }

            // 2. Dynamic latency jump at Mix = 50% on a steady DC signal (dry = 0.8, wet = 0):
            // Without tap crossfading on a tone, jumping latency by half a cycle of 500 Hz (48 samples at 48 kHz) creates a ~0.8 step;
            // with ~5 ms crossfading, the maximum sample-to-sample step at the jump stays smooth.
            stage.Reset();
            int total = 256 * 20;
            var tone = Measure.Sine(500, total, 0.8);
            var outJump = new float[total];
            var bl = new float[256];
            var br = new float[256];
            for (int pos = 0; pos + 256 <= total; pos += 256)
            {
                Array.Copy(tone, pos, bl, 0, 256);
                Array.Copy(tone, pos, br, 0, 256);
                stage.Begin(bl, br, 256);
                Array.Clear(bl, 0, 256); // wet = 0 so output is 0.5 * dryTap
                Array.Clear(br, 0, 256);
                int lat = pos < 2048 ? 10 : 58; // jump by 48 samples (half a 500 Hz period: opposite sign!)
                stage.End(bl, br, 256, lat);
                Array.Copy(bl, 0, outJump, pos, 256);
            }
            float maxStep = 0f;
            for (int i = 1024; i < total; i++)
                maxStep = Math.Max(maxStep, Math.Abs(outJump[i] - outJump[i - 1]));
            // Nominal 0.4-amplitude 500 Hz sine max step is 0.4 * 2*pi*500/48000 = 0.0262; uncrossfaded jump would be ~0.80!
            TestContext.Out.WriteLine($"FxStage dynamic 48-sample latency jump max step: {maxStep:F4} (uncrossfaded would be ~0.80)");
            Assert.That(maxStep, Is.LessThan(0.08f), "Dry tap jump is smoothly crossfaded over ~5 ms");
        }

        [Test]
        public void StereoConvolverSimdOverlapAddMatchesDirectConvolutionAndSpaceTailSamplesIsSafe()
        {
            var irL = new float[300];
            var irR = new float[300];
            var rng = new Random(89);
            for (int i = 0; i < irL.Length; i++)
            {
                float env = MathF.Exp(-i / 90f);
                irL[i] = (float)(rng.NextDouble() * 2 - 1) * env * 0.2f;
                irR[i] = (float)(rng.NextDouble() * 2 - 1) * env * 0.2f;
            }
            var conv = new StereoConvolver(irL, irR);
            var xL = Measure.PinkNoise(2048, 0.4, 101);
            var xR = Measure.PinkNoise(2048, 0.4, 102);
            var yL = new float[xL.Length];
            var yR = new float[xR.Length];
            var cInL = new float[128]; var cInR = new float[128];
            for (int pos = 0; pos < yL.Length; pos += 128)
            {
                Array.Copy(xL, pos, cInL, 0, 128);
                Array.Copy(xR, pos, cInR, 0, 128);
                conv.Process(cInL, cInR, 128);
                Array.Copy(cInL, 0, yL, pos, 128);
                Array.Copy(cInR, 0, yR, pos, 128);
            }

            double worst = 0;
            for (int n = 0; n < yL.Length; n++)
            {
                double refL = 0, refR = 0;
                int maxK = Math.Min(n, irL.Length - 1);
                for (int k = 0; k <= maxK; k++)
                {
                    refL += (double)xL[n - k] * irL[k];
                    refR += (double)xR[n - k] * irR[k];
                }
                worst = Math.Max(worst, Math.Max(Math.Abs(yL[n] - refL), Math.Abs(yR[n] - refR)));
            }
            Assert.That(worst, Is.LessThan(1e-4));

            // SpaceEngine.TailSamples local capture + NeoModulator / NeoMachineBase hygiene checks.
            var sv = new ParamValues(NeoBuzz.Space.Params.Table);
            var se = new SpaceEngine(sv);
            se.SetSampleRate(Measure.Rate);
            Assert.That(se.TailSamples, Is.GreaterThanOrEqualTo(2 * SpaceEngine.MaxBlock));

            string modSrc = File.ReadAllText(RepoFile("Machines", "NeoBuzz.Machine", "NeoModulator.cs"));
            int runCoreIdx = modSrc.IndexOf("void RunCore()", StringComparison.Ordinal);
            int runCoreEnd = modSrc.IndexOf("protected float ListenedLevel()", runCoreIdx, StringComparison.Ordinal);
            string runCoreBody = modSrc.Substring(runCoreIdx, runCoreEnd - runCoreIdx);
            Assert.That(runCoreBody, Does.Not.Contain("maintenance.Change"), "RunCore() on the audio thread must never call Timer.Change");

            string baseSrc = File.ReadAllText(RepoFile("Machines", "NeoBuzz.Machine", "NeoMachineBase.cs"));
            Assert.That(baseSrc, Does.Contain("MemoryMarshal.Cast<Sample, float>"));
            Assert.That(baseSrc, Does.Contain("Vector128"));
        }
    }
}
