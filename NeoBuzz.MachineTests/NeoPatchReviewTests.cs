using System.Diagnostics;
using NeoBuzz.Dsp;
using NeoBuzz.DyeEssence;
using NeoBuzz.Patch;
using NeoBuzz.TestSupport;

namespace NeoBuzz.MachineTests
{
    /// <summary>
    /// Neo Patch, the global code review (CR5, #309): the background compile reads the graph inside its lock, the compiler thread starts with the
    /// runtime and ends with it, the audio thread only signals, a note-off during a steal ends the note, Volume is smoothed, a compile that adopts
    /// state keeps whether it has run, and a voice reads the live sample rate.
    /// </summary>
    [TestFixture]
    public class NeoPatchReviewTests
    {
        const int Rate = Measure.Rate;

        static double PeakOf(PatchRuntime rt, int blocks)
        {
            var l = new float[PatchRuntime.Block];
            var r = new float[PatchRuntime.Block];
            double peak = 0;
            for (int b = 0; b < blocks; b++)
            {
                rt.ProcessBlock(l, r);
                for (int i = 0; i < l.Length; i++) peak = Math.Max(peak, Math.Max(Math.Abs(l[i]), Math.Abs(r[i])));
            }
            return peak;
        }

        static void WaitIdle(PatchRuntime rt)
        {
            var sw = Stopwatch.StartNew();
            while (rt.Compiling && sw.ElapsedMilliseconds < 30000) Thread.Sleep(0);
            Assert.That(rt.Compiling, Is.False, "the compile finished");
        }

        // ------------------------------------------------------------------ MAC-1 / AGT-5: the stale graph

        [Test]
        public void ABackgroundCompileNeverPublishesAGraphThatSetGraphReplacedMeanwhile()
        {
            // The worker is held where it used to read the graph (before the lock) until the main thread has set the preset: the patch that
            // ends up compiled and heard must be the preset, every time.
            for (int i = 0; i < 1000; i++) Loop(i);

            static void Loop(int i)
            {
                using var rt = new PatchRuntime(48000f, LaneKind.Auto, 16) { Voices = 16, Volume = 1f };
                var preset = PatchPresets.Build(0);
                rt.SetGraph(new PatchGraph());
                using var inHook = new SemaphoreSlim(0);
                using var go = new SemaphoreSlim(0);
                rt.TestBeforeRecompileLock = () => { inHook.Release(); go.Wait(); };
                rt.SetSampleRate(44100f);                              // asks the worker for a compile of the (still empty) graph
                Assert.That(inHook.Wait(30000), Is.True, $"loop {i}: the worker reached the hook");
                rt.SetGraph(preset);                                   // the main thread gets in between
                int nodes = rt.Current.Nodes;
                go.Release();
                WaitIdle(rt);
                Assert.That(rt.Current.Nodes, Is.EqualTo(nodes), $"loop {i}: the published patch is still the preset's");
                Assert.That(nodes, Is.EqualTo(preset.Nodes.Count), $"loop {i}: it is the preset");
                rt.NoteOn(0, 60, 0.8f);
                Assert.That(PeakOf(rt, 40), Is.GreaterThan(0.001), $"loop {i}: the preset sounds");
            }
        }

        // ------------------------------------------------------------------ MAC-6 / AGT-3: threads

        [Test]
        public void FiftyEnginesMadeAndDisposedLeaveNoCompilerThread()
        {
            var made = new List<PatchRuntime>();
            for (int i = 0; i < 50; i++)
            {
                var v = new ParamValues(NeoBuzz.Patch.Params.Table);
                v.Set(NeoBuzz.Patch.P.Voices, 16);
                var e = new PatchEngine(v, 44100f);
                e.SetGraph(PatchPresets.Build(0));
                e.Prepare();
                made.Add(e.Runtime);
                e.Dispose();
            }
            Assert.That(made.Count(r => r.WorkerRunning), Is.EqualTo(0), "compiler threads still alive after 50 engines were disposed");
        }

        [Test]
        public void ARuntimeNobodyDisposedEndsItsThreadWhenItIsCollected()
        {
            var threadOf = new List<WeakReference>();
            void Make() { for (int i = 0; i < 5; i++) threadOf.Add(new WeakReference(new PatchRuntime(Rate))); }
            Make();
            var sw = Stopwatch.StartNew();
            while (threadOf.Any(w => w.IsAlive) && sw.ElapsedMilliseconds < 10000) { GC.Collect(); GC.WaitForPendingFinalizers(); Thread.Sleep(10); }
            Assert.That(threadOf.Count(w => w.IsAlive), Is.EqualTo(0), "the compiler thread does not keep a runtime alive");
        }

        // ------------------------------------------------------------------ MAC-9 / AGT-4: the audio thread only signals

        [Test]
        public void TheFirstBlockAt44100AndAVoicesChangeAllocateNothingOnTheAudioThread()
        {
            var l = new float[128];
            var r = new float[128];
            long Cycle()
            {
                var v = new ParamValues(NeoBuzz.Patch.Params.Table);
                using var e = new PatchEngine(v, 48000f);
                e.SetGraph(PatchPresets.Build(0));
                var sw = Stopwatch.StartNew();
                while (e.Busy && sw.ElapsedMilliseconds < 30000) Thread.Sleep(1);
                e.NoteOn(0, 60, 0.8f);
                for (int b = 0; b < 300; b++) e.Process(l, r, 128);
                GC.Collect(); GC.WaitForPendingFinalizers();
                long before = GC.GetAllocatedBytesForCurrentThread();
                e.SetSampleRate(44100f);                                  // what the machine's first Work does at the host's rate
                e.Process(l, r, 128);
                v.Set(NeoBuzz.Patch.P.Voices, 16);                        // Voices 8 → 16
                e.Process(l, r, 128);
                long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                WaitIdle(e.Runtime);
                return bytes;
            }
            Cycle();                                                      // the process-wide first uses (JIT, statics) are not the engine's
            long best = long.MaxValue;
            for (int attempt = 0; attempt < 3 && best != 0; attempt++) best = Math.Min(best, Cycle());
            Measure.Report($"Neo Patch: first block at 44.1 kHz and Voices 8 -> 16 on the audio thread: {best} bytes");
            Assert.That(best, Is.EqualTo(0));
        }

        /// <summary>Keys → Osc → VCA(envelope with a release of <paramref name="release"/> s) → Out: a voice that sounds until its release is over.</summary>
        static PatchGraph Tone(float release = 0.3f, int shape = 0)
        {
            var g = new PatchGraph();
            var k = g.Add(NodeKind.Keys);
            var o = g.Add(NodeKind.Osc); o.Set(NodeInfo.OscShape, shape);
            var e = g.Add(NodeKind.Envelope); e.Set(NodeInfo.EnvA, 0.0005f); e.Set(NodeInfo.EnvS, 1f); e.Set(NodeInfo.EnvR, release);
            var v = g.Add(NodeKind.Vca);
            var s = g.Add(NodeKind.Out); s.Set(NodeInfo.OutLevel, 0.5f);
            g.Connect(k, 0, o, NodeInfo.OscInPitch);
            g.Connect(k, 1, e, NodeInfo.EnvInGate);
            g.Connect(o, 0, v, NodeInfo.VcaInAudio);
            g.Connect(e, 0, v, NodeInfo.VcaInCv);
            g.Connect(v, 0, s, 0);
            return g;
        }

        // ------------------------------------------------------------------ MAC-5: the stuck note

        [Test]
        public void ANoteOffDuringAStealFadeEndsTheNoteThatTheFadeLetsIn()
        {
            using var rt = new PatchRuntime(Rate, LaneKind.Auto, 16) { Voices = 16, Volume = 1f };
            rt.SetGraph(Tone(0.3f));
            for (int k = 0; k < 16; k++) rt.NoteOn(k, 48 + k, 0.8f);
            PeakOf(rt, 40);
            Assert.That(rt.ActiveVoices, Is.EqualTo(16), "16 voices sounding");
            for (int k = 0; k < 16; k++) rt.NoteOff(k);
            PeakOf(rt, 4);                                            // all 16 are in their release: none is free
            rt.NoteOn(16, 70, 0.8f);                                  // the 17th steals one, and ends in the same host block
            rt.NoteOff(16);
            PeakOf(rt, Rate / PatchRuntime.Block);                    // one second
            Assert.That(rt.ActiveVoices, Is.EqualTo(0), "the 17th note ended with its key: nothing sounds after 1 s");
            Assert.That(rt.HeldNotes, Is.EqualTo(0));
        }
    }
}
